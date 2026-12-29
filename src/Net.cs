using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Hallway
{
    public sealed class IncomingFile
    {
        public string Path;
        public long Size;
        public string FromId;
        public CancellationToken Token;
    }

    /// <summary>
    /// Wire protocol.
    ///  - Presence: small JSON packets broadcast over UDP (hello / here / bye). A "hello" is answered
    ///    directly over TCP so a newly started PC sees everyone within a fraction of a second.
    ///  - Everything else: TCP, one length-prefixed JSON frame per connection, answered with an ack.
    ///  - File data: its own TCP connection, a "filedata" frame followed by the raw bytes.
    /// </summary>
    public sealed class NetCore : IDisposable
    {
        public const int DefaultUdpPort = 47800;
        public const int DefaultTcpPort = 47801;
        public const string AppTag = "hallway";
        const int MaxFrame = 1 << 20;
        const int BufferSize = 256 * 1024;

        readonly string myId;
        readonly int udpPort;
        readonly int tcpBase;
        UdpClient udp;
        TcpListener listener;
        volatile bool running;
        readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new ConcurrentDictionary<string, SemaphoreSlim>();
        readonly object targetLock = new object();
        List<IPEndPoint> targets;
        List<uint[]> localNets = new List<uint[]>();   // {address, mask} of this PC's own subnets
        DateTime targetsAt;

        /// Tests only: no UDP at all, as if broadcasts couldn't reach this PC (another subnet).
        public bool NoUdp;
        /// Known PCs on other subnets; they get heartbeats directly since broadcasts don't reach them.
        public Func<IEnumerable<IPAddress>> UnicastTargets;

        public int TcpPort { get; private set; }
        public Func<Dictionary<string, object>> PresenceProvider;
        public Func<IEnumerable<string>> ExtraTargets;
        public Action<Dictionary<string, object>, IPAddress> PresenceReceived;
        public Action<Dictionary<string, object>, IPAddress> FrameReceived;
        public Func<string, string, IncomingFile> IncomingFileResolver;
        public Action<string, long, long> IncomingFileProgress;
        public Action<string, bool, string> IncomingFileCompleted;
        public Action NetworkChanged;
        /// A connection attempt failed with a socket error (e.g. "no route to host").
        public Action<IPAddress, SocketError> ConnectFailed;
        /// A viewer wants to watch my screen share (connection, stream, request frame, their address).
        public Action<TcpClient, NetworkStream, Dictionary<string, object>, IPAddress> ScreenWatchRequested;
        /// A colleague's computer asks for the new version we're passing on ("info" or a file's checksum).
        public Action<Stream, string> UpdateRequested;
        public static Action<string> Log;

        public NetCore(string myId, int udpPort = DefaultUdpPort, int tcpBase = DefaultTcpPort)
        {
            this.myId = myId;
            this.udpPort = udpPort;
            this.tcpBase = tcpBase;
        }

        static void L(string s) { var h = Log; if (h != null) h(s); }
        public static void Log2(string s) { L(s); }

        public void Start()
        {
            if (!NoUdp)
            {
                udp = new UdpClient(AddressFamily.InterNetwork);
                try { udp.ExclusiveAddressUse = false; } catch (PlatformNotSupportedException) { } // Windows-only option
                udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                udp.EnableBroadcast = true;
                // Stop ICMP "port unreachable" replies from surfacing as receive errors.
                try { udp.Client.IOControl(-1744830452, new byte[] { 0, 0, 0, 0 }, null); } catch { }
                udp.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));
            }

            for (int p = tcpBase; p < tcpBase + 40 && listener == null; p++)
            {
                try
                {
                    var l = new TcpListener(ListenOn ?? IPAddress.Any, p);
                    try { l.ExclusiveAddressUse = true; } catch (PlatformNotSupportedException) { } // Windows-only option
                    l.Start(64);
                    listener = l;
                }
                catch (SocketException) { }
            }
            if (listener == null) { listener = new TcpListener(IPAddress.Any, 0); listener.Start(64); }
            TcpPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            running = true;
            NetworkChange.NetworkAddressChanged += OnAddressChanged;
            if (udp != null) Task.Run(() => UdpLoop());
            Task.Run(() => AcceptLoop());
        }

        public void Dispose()
        {
            running = false;
            NetworkChange.NetworkAddressChanged -= OnAddressChanged;
            try { if (udp != null) udp.Close(); } catch { }
            try { if (listener != null) listener.Stop(); } catch { }
        }

        void OnAddressChanged(object sender, EventArgs e)
        {
            myAddresses = null;
            InvalidateTargets();
            var h = NetworkChanged;
            if (h != null) h();
        }

        public void InvalidateTargets() { lock (targetLock) targets = null; }

        // ---------------------------------------------------------------- presence (UDP)

        public Dictionary<string, object> BuildPresence(string type)
        {
            var d = PresenceProvider != null ? PresenceProvider() : new Dictionary<string, object>();
            d["app"] = AppTag;
            d["v"] = 1;
            d["t"] = type;
            d["id"] = myId;
            d["port"] = TcpPort;
            d["ips"] = MyAddresses();
            return d;
        }

        public void Announce(string type)
        {
            if (!running || udp == null) return;
            var bytes = Encoding.UTF8.GetBytes(Json.Write(BuildPresence(type)));
            var all = new List<IPEndPoint>(GetTargets());
            if (UnicastTargets != null)
            {
                foreach (var a in UnicastTargets())
                    if (!all.Any(ep => ep.Address.Equals(a))) all.Add(new IPEndPoint(a, udpPort));
            }
            foreach (var ep in all) SendUdp(bytes, ep);
        }

        void SendUdp(byte[] bytes, IPEndPoint ep)
        {
            try { udp.Send(bytes, bytes.Length, ep); }
            catch (Exception ex) { L("udp send " + ep + ": " + ex.Message); }
        }

        /// Reaches PCs listed in "other network segments": a direct TCP hello to each single address
        /// (works even where UDP is blocked between VLANs) and a UDP hello to every host in each range.
        public void Sweep()
        {
            if (!running || ExtraTargets == null) return;
            var hello = BuildPresence("hello");
            var bytes = Encoding.UTF8.GetBytes(Json.Write(hello));
            foreach (var s in ExtraTargets())
            {
                IPAddress ip;
                if (Util.TryParseIPv4(s, out ip))
                {
                    if (!ip.Equals(IPAddress.Broadcast) && !ip.GetAddressBytes().Last().Equals((byte)255)) HelloTcp(ip, tcpBase);
                    continue;
                }
                var range = Util.ExpandRange(s);
                if (range == null || udp == null) continue;
                foreach (var a in range) SendUdp(bytes, new IPEndPoint(a, udpPort));
            }
        }

        /// Introduces ourselves to one PC over TCP; it answers with its own presence.
        public void HelloTcp(IPAddress ip, int port)
        {
            if (!running) return;
            RequestAsync(ip, port, BuildPresence("hello"), 2000);
        }

        /// True for addresses on this PC's own subnets (reachable by broadcast).
        public bool IsLocal(IPAddress a)
        {
            if (a == null || a.AddressFamily != AddressFamily.InterNetwork) return true;
            if (IPAddress.IsLoopback(a)) return true;
            GetTargets();
            var b = a.GetAddressBytes();
            uint v = ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
            lock (targetLock) return localNets.Any(n => (v & n[1]) == (n[0] & n[1]));
        }

        List<IPEndPoint> GetTargets()
        {
            lock (targetLock)
            {
                if (targets != null && (DateTime.UtcNow - targetsAt).TotalSeconds < 60) return targets;
                var seen = new HashSet<string>();
                var list = new List<IPEndPoint>();
                var nets = new List<uint[]>();
                Action<IPAddress> add = a => { if (seen.Add(a.ToString())) list.Add(new IPEndPoint(a, udpPort)); };
                add(IPAddress.Broadcast);
                try
                {
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (ni.OperationalStatus != OperationalStatus.Up) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                        foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        {
                            if (ua.Address.AddressFamily != AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                            var ip = ua.Address.GetAddressBytes();
                            var mask = ua.IPv4Mask.GetAddressBytes();
                            if (mask.All(b => b == 0)) continue;
                            var bc = new byte[4];
                            for (int i = 0; i < 4; i++) bc[i] = (byte)(ip[i] | ~mask[i]);
                            add(new IPAddress(bc));
                            nets.Add(new[]
                            {
                                ((uint)ip[0] << 24) | ((uint)ip[1] << 16) | ((uint)ip[2] << 8) | ip[3],
                                ((uint)mask[0] << 24) | ((uint)mask[1] << 16) | ((uint)mask[2] << 8) | mask[3]
                            });
                        }
                    }
                }
                catch (Exception ex) { L("nic scan: " + ex.Message); }
                if (ExtraTargets != null)
                {
                    foreach (var s in ExtraTargets())
                    {
                        IPAddress a;
                        if (s != null && IPAddress.TryParse(s.Trim(), out a) && a.AddressFamily == AddressFamily.InterNetwork) add(a);
                    }
                }
                targets = list;
                localNets = nets;
                targetsAt = DateTime.UtcNow;
                return targets;
            }
        }

        // Test hooks: listen on one address only, and connect out from another (like a router rewriting addresses).
        public IPAddress ListenOn, SourceAddress;
        public List<string> AdvertiseOverride;

        List<string> myAddresses;
        DateTime myAddressesAt;

        /// This PC's own IPv4 addresses (sent along with presence and messages, so peers behind a router that
        /// rewrites addresses can still find the real one). Refreshed every 30 s.
        public List<string> MyAddresses()
        {
            if (AdvertiseOverride != null) return AdvertiseOverride;
            var now = DateTime.UtcNow;
            if (myAddresses == null || (now - myAddressesAt).TotalSeconds > 30)
            {
                myAddresses = LocalAddresses().Where(a => !a.StartsWith("169.254.", StringComparison.Ordinal) && !a.StartsWith("127.", StringComparison.Ordinal))
                                              .Distinct().Take(8).ToList();
                myAddressesAt = now;
            }
            return myAddresses;
        }

        public List<string> LocalAddresses()
        {
            var r = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork) r.Add(ua.Address.ToString());
                }
            }
            catch { }
            return r;
        }

        async Task UdpLoop()
        {
            while (running)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { break; }
                catch (SocketException) { continue; }
                catch (Exception ex) { L("udp recv: " + ex.Message); continue; }
                try
                {
                    if (r.Buffer.Length > 8192) continue;
                    var d = Json.Read(Encoding.UTF8.GetString(r.Buffer));
                    if (d == null || Json.Str(d, "app") != AppTag || Json.Str(d, "id") == myId) continue;
                    var h = PresenceReceived;
                    if (h != null) h(d, r.RemoteEndPoint.Address);
                }
                catch (Exception ex) { L("udp parse: " + ex.Message); }
            }
        }

        // ---------------------------------------------------------------- server (TCP)

        async Task AcceptLoop()
        {
            while (running)
            {
                TcpClient c;
                try { c = await listener.AcceptTcpClientAsync().ConfigureAwait(false); }
                catch (ObjectDisposedException) { break; }
                catch (InvalidOperationException) { break; }
                catch (SocketException) { if (!running) break; continue; }
                var client = c;
                var _ = Task.Run(() => HandleClient(client));
            }
        }

        void HandleClient(TcpClient c)
        {
            using (c)
            {
                try
                {
                    c.NoDelay = true;
                    var s = c.GetStream();
                    s.ReadTimeout = 15000;
                    s.WriteTimeout = 15000;
                    var from = ((IPEndPoint)c.Client.RemoteEndPoint).Address;
                    var f = ReadFrame(s);
                    if (f == null || Json.Str(f, "app") != AppTag) return;
                    var t = Json.Str(f, "t");
                    if (t == "filedata") { ReceiveFile(c, s, f); return; }
                    if (t == "screenwatch")
                    {
                        // The handler keeps this connection open and streams screen images until the viewer leaves.
                        var sw = ScreenWatchRequested;
                        if (sw != null) sw(c, s, f, from);
                        else WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "refused" } });
                        return;
                    }
                    if (t == "updateget")
                    {
                        var ur = UpdateRequested;
                        s.WriteTimeout = 30000;
                        if (ur != null) ur(s, Json.Str(f, "what")); else SendRefused(s);
                        return;
                    }
                    if (t == "presence" || t == "hello") { var h = PresenceReceived; if (h != null) h(f, from); }
                    else { var h = FrameReceived; if (h != null) h(f, from); }
                    WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "ack" }, { "id", Json.Str(f, "id") } });
                }
                catch (Exception ex) { L("tcp in: " + ex.Message); }
            }
        }

        void ReceiveFile(TcpClient c, NetworkStream s, Dictionary<string, object> f)
        {
            var xfer = Json.Str(f, "xfer");
            var r = IncomingFileResolver != null ? IncomingFileResolver(xfer, Json.Str(f, "from")) : null;
            if (r == null)
            {
                WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "refused" } });
                return;
            }
            WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "ready" } });

            var part = r.Path + ".part";
            bool ok = false;
            string err = null;
            long got = 0;
            try
            {
                s.ReadTimeout = 30000;
                using (r.Token.Register(() => { try { c.Close(); } catch { } }))
                using (var fs = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                {
                    var buf = new byte[BufferSize];
                    var sw = Stopwatch.StartNew();
                    long lastReport = 0;
                    while (got < r.Size)
                    {
                        r.Token.ThrowIfCancellationRequested();
                        int n = s.Read(buf, 0, (int)Math.Min(buf.Length, r.Size - got));
                        if (n <= 0) throw new IOException("The sender closed the connection");
                        fs.Write(buf, 0, n);
                        got += n;
                        if (sw.ElapsedMilliseconds - lastReport >= 150)
                        {
                            lastReport = sw.ElapsedMilliseconds;
                            var p = IncomingFileProgress;
                            if (p != null) p(xfer, got, r.Size);
                        }
                    }
                }
                if (File.Exists(r.Path)) File.Delete(r.Path);
                File.Move(part, r.Path);
                ok = true;
                try { WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "ack" }, { "ok", true } }); } catch { }
            }
            catch (Exception ex)
            {
                err = r.Token.IsCancellationRequested ? "Cancelled" : ex.Message;
                try { File.Delete(part); } catch { }
            }
            var pr = IncomingFileProgress;
            if (pr != null && ok) pr(xfer, got, r.Size);
            var done = IncomingFileCompleted;
            if (done != null) done(xfer, ok, err);
        }

        // ---------------------------------------------------------------- client (TCP)

        TcpClient Connect(IPAddress addr, int port, int timeoutMs)
        {
            var c = new TcpClient(AddressFamily.InterNetwork);
            try
            {
                if (SourceAddress != null) c.Client.Bind(new IPEndPoint(SourceAddress, 0)); // tests: pretend to be behind a router
                var ar = c.BeginConnect(addr, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(timeoutMs)) throw new TimeoutException("Couldn't connect in time");
                c.EndConnect(ar);
                c.NoDelay = true;
                return c;
            }
            catch
            {
                c.Close();
                throw;
            }
        }

        /// Sends one frame and waits for the reply. Returns null if the peer couldn't be reached.
        /// Frames to the same peer are sent one at a time so they arrive in order.
        public Task<Dictionary<string, object>> RequestAsync(IPAddress addr, int port, Dictionary<string, object> frame, int timeoutMs = 3000)
        {
            frame["app"] = AppTag;
            frame["from"] = myId;
            frame["port"] = TcpPort;
            frame["ips"] = MyAddresses();
            var sem = locks.GetOrAdd(addr + ":" + port, k => new SemaphoreSlim(1, 1));
            return Task.Run(async () =>
            {
                await sem.WaitAsync().ConfigureAwait(false);
                try
                {
                    using (var c = Connect(addr, port, timeoutMs))
                    {
                        var s = c.GetStream();
                        s.ReadTimeout = 10000;
                        s.WriteTimeout = 10000;
                        WriteFrame(s, frame);
                        return ReadFrame(s);
                    }
                }
                catch (Exception ex)
                {
                    L("tcp out " + addr + ":" + port + " " + Json.Str(frame, "t") + ": " + ex.Message);
                    var se = ex as SocketException ?? ex.InnerException as SocketException;
                    var h = ConnectFailed;
                    if (se != null && h != null) h(addr, se.SocketErrorCode);
                    return null;
                }
                finally { sem.Release(); }
            });
        }

        /// Streams a file to a peer that accepted it. Returns null on success, or an error message.
        public Task<string> SendFileAsync(IPAddress addr, int port, string xfer, string path, long size,
                                          CancellationToken ct, Action<long, long> progress)
        {
            return Task.Run(() =>
            {
                TcpClient c = null;
                try
                {
                    c = Connect(addr, port, 4000);
                    var client = c;
                    using (ct.Register(() => { try { client.Close(); } catch { } }))
                    {
                        var s = c.GetStream();
                        s.ReadTimeout = 30000;
                        s.WriteTimeout = 30000;
                        WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "filedata" }, { "xfer", xfer }, { "from", myId } });
                        var ready = ReadFrame(s);
                        if (ready == null || Json.Str(ready, "t") != "ready") return "The receiver refused the transfer";
                        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16))
                        {
                            var buf = new byte[BufferSize];
                            long sent = 0, lastReport = 0;
                            var sw = Stopwatch.StartNew();
                            while (sent < size)
                            {
                                ct.ThrowIfCancellationRequested();
                                int n = fs.Read(buf, 0, (int)Math.Min(buf.Length, size - sent));
                                if (n <= 0) return "The file got smaller while sending";
                                s.Write(buf, 0, n);
                                sent += n;
                                if (progress != null && sw.ElapsedMilliseconds - lastReport >= 150)
                                {
                                    lastReport = sw.ElapsedMilliseconds;
                                    progress(sent, size);
                                }
                            }
                            s.Flush();
                            if (progress != null) progress(sent, size);
                        }
                        var ack = ReadFrame(s);
                        return ack != null && Json.Bool(ack, "ok") ? null : "The receiver didn't confirm the file";
                    }
                }
                catch (Exception ex)
                {
                    return ct.IsCancellationRequested ? "Cancelled" : ex.Message;
                }
                finally
                {
                    if (c != null) c.Close();
                }
            });
        }

        // ---------------------------------------------------------------- updates

        /// Asks a computer for its new version: what is "info" or a file's checksum. read gets the reply and the stream.
        public void GetUpdate(IPAddress addr, int port, string what, Action<Dictionary<string, object>, Stream> read)
        {
            using (var c = Connect(addr, port, 4000))
            {
                var s = c.GetStream();
                s.ReadTimeout = 30000;
                s.WriteTimeout = 10000;
                WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "updateget" }, { "what", what }, { "from", myId } });
                var reply = ReadFrame(s);
                if (reply == null || Json.Str(reply, "t") != "ready") throw new IOException("They're busy or no longer have it");
                read(reply, s);
            }
        }

        // ---------------------------------------------------------------- screen sharing

        /// Opens a stream to watch a peer's screen. Returns null (with a reason) if they refuse or can't be reached.
        public TcpClient OpenScreen(IPAddress addr, int port, string sid, out string error)
        {
            error = null;
            TcpClient c = null;
            try
            {
                c = Connect(addr, port, 4000);
                var s = c.GetStream();
                s.ReadTimeout = 10000;
                s.WriteTimeout = 10000;
                WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "screenwatch" }, { "sid", sid }, { "from", myId } });
                var reply = ReadFrame(s);
                if (reply == null || Json.Str(reply, "t") != "ready")
                {
                    error = "refused";
                    c.Close();
                    return null;
                }
                return c;
            }
            catch (Exception ex)
            {
                if (c != null) c.Close();
                error = ex.Message;
                return null;
            }
        }

        public static void SendReady(Stream s)
        {
            WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "ready" } });
        }

        public static void SendRefused(Stream s)
        {
            WriteFrame(s, new Dictionary<string, object> { { "app", AppTag }, { "t", "refused" } });
        }

        public const int MaxImage = 24 * 1024 * 1024;

        /// One screen image (JPEG); an empty array is a keep-alive.
        public static void WriteImage(Stream s, byte[] img)
        {
            int n = img == null ? 0 : img.Length;
            s.Write(BitConverter.GetBytes(n), 0, 4);
            if (n > 0) s.Write(img, 0, n);
            s.Flush();
        }

        /// A small JSON message on the screen stream (e.g. clipboard text), sent with a negative length so it
        /// can't be mistaken for a picture.
        public static void WriteStreamMessage(Stream s, Dictionary<string, object> m)
        {
            var body = Encoding.UTF8.GetBytes(Json.Write(m));
            if (body.Length > MaxFrame) return;
            var buf = new byte[4 + body.Length];
            BitConverter.GetBytes(-body.Length).CopyTo(buf, 0);
            body.CopyTo(buf, 4);
            s.Write(buf, 0, buf.Length);
            s.Flush();
        }

        /// Next item on the screen stream: a picture (message = null), a message, an empty keep-alive, or null at the end.
        public static byte[] ReadStreamItem(Stream s, out Dictionary<string, object> message)
        {
            message = null;
            var hdr = ReadExact(s, 4);
            if (hdr == null) return null;
            int len = BitConverter.ToInt32(hdr, 0);
            if (len < 0)
            {
                if (-len > MaxFrame) throw new IOException("Bad message length");
                var body = ReadExact(s, -len);
                if (body == null) throw new IOException("Connection closed mid-message");
                message = Json.Read(Encoding.UTF8.GetString(body));
                return new byte[0];
            }
            if (len > MaxImage) throw new IOException("Bad image length");
            if (len == 0) return new byte[0];
            var img = ReadExact(s, len);
            if (img == null) throw new IOException("Connection closed mid-image");
            return img;
        }

        /// Viewer → sharer messages (mouse, keys, clipboard) use ordinary frames.
        public static void WriteMessage(Stream s, Dictionary<string, object> m) { WriteFrame(s, m); }
        public static Dictionary<string, object> ReadMessage(Stream s) { return ReadFrame(s); }

        /// Next image (empty for a keep-alive), or null when the sharer closed the stream.
        public static byte[] ReadImage(Stream s)
        {
            var hdr = ReadExact(s, 4);
            if (hdr == null) return null;
            int len = BitConverter.ToInt32(hdr, 0);
            if (len < 0 || len > MaxImage) throw new IOException("Bad image length");
            if (len == 0) return new byte[0];
            var body = ReadExact(s, len);
            if (body == null) throw new IOException("Connection closed mid-image");
            return body;
        }

        // ---------------------------------------------------------------- framing

        static Dictionary<string, object> ReadFrame(Stream s)
        {
            var hdr = ReadExact(s, 4);
            if (hdr == null) return null;
            int len = BitConverter.ToInt32(hdr, 0);
            if (len <= 0 || len > MaxFrame) throw new IOException("Bad frame length");
            var body = ReadExact(s, len);
            if (body == null) throw new IOException("Connection closed mid-frame");
            return Json.Read(Encoding.UTF8.GetString(body));
        }

        static byte[] ReadExact(Stream s, int n)
        {
            var b = new byte[n];
            int o = 0;
            while (o < n)
            {
                int r = s.Read(b, o, n - o);
                if (r <= 0)
                {
                    if (o == 0) return null;
                    throw new IOException("Connection closed mid-frame");
                }
                o += r;
            }
            return b;
        }

        static void WriteFrame(Stream s, Dictionary<string, object> frame)
        {
            var body = Encoding.UTF8.GetBytes(Json.Write(frame));
            if (body.Length > MaxFrame) throw new IOException("Frame too large");
            var buf = new byte[4 + body.Length];
            BitConverter.GetBytes(body.Length).CopyTo(buf, 0);
            body.CopyTo(buf, 4);
            s.Write(buf, 0, buf.Length);
            s.Flush();
        }
    }
}
