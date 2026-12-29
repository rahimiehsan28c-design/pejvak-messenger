using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Sockets;
using System.Threading;

namespace Hallway
{
    /// Puts a remote viewer's mouse and keyboard into this computer. Each app supplies its own.
    public interface IScreenInput
    {
        /// x and y are 0–1 across the shared screen. action: move, down, up or wheel; button: 0 left, 1 right, 2 middle.
        void Mouse(int monitor, double x, double y, string action, int button, int delta);
        /// Windows virtual-key code, pressed (down) or released.
        void Key(int vk, bool down);
        string GetClipboardText();
        void SetClipboardText(string text);
    }

    /// The viewer's side of a screen share: cancel it, or send mouse, keys and clipboard while in control.
    public sealed class ScreenWatch
    {
        internal readonly CancellationTokenSource Cts = new CancellationTokenSource();
        internal volatile NetworkStream Stream;
        readonly object writeLock = new object();

        public void Cancel() { Cts.Cancel(); }
        public bool IsCancelled { get { return Cts.IsCancellationRequested; } }

        public bool Send(Dictionary<string, object> message)
        {
            var s = Stream;
            if (s == null || Cts.IsCancellationRequested) return false;
            try { lock (writeLock) NetCore.WriteMessage(s, message); return true; }
            catch { return false; }
        }

        public void Mouse(double x, double y, string action, int button, int delta)
        {
            Send(new Dictionary<string, object> { { "t", "mouse" }, { "a", action }, { "x", Math.Round(x, 5) }, { "y", Math.Round(y, 5) }, { "b", button }, { "d", delta } });
        }

        public void Key(int vk, bool down) { Send(new Dictionary<string, object> { { "t", "key" }, { "vk", vk }, { "down", down } }); }
        public void Clipboard(string text) { Send(new Dictionary<string, object> { { "t", "clip" }, { "s", text ?? "" } }); }
    }

    /// Remote control: a viewer asks, the person sharing allows it (every time), and can take it back at any moment.
    /// Control ends when the share stops or the viewer leaves.
    public partial class ChatService
    {
        /// Set by the app; null means this computer can't be controlled remotely.
        public IScreenInput ScreenInput;
        /// A viewer asks to control my screen.
        public event Action<Peer> ControlAsked;
        /// Answer to my request (screen id, allowed, reason when not).
        public event Action<string, bool, string> ControlAnswered;

        readonly Dictionary<string, DateTime> controlAskReceived = new Dictionary<string, DateTime>();

        // ---------------------------------------------------------------- one-step remote control
        // The asker sends one request; the other person says yes or no once. Yes starts sharing their screen and allows
        // control for that share only. With an older version on their side it turns into the two-step way by itself.

        /// Someone asked to see and control this computer in one go.
        public event Action<Peer> RemoteAsked;
        /// The screen I asked to control is now shared with me: open it and ask for control.
        public event Action<ChatMessage> RemoteReady;

        readonly Dictionary<string, DateTime> remoteWanted = new Dictionary<string, DateTime>();
        string grantPeer, grantShare;
        DateTime grantUntil;

        /// False for Macs and Linux PCs, which can't be controlled yet.
        public static bool CanBeControlled(Peer p)
        {
            return p != null && (p.Version == null || (p.Version.IndexOf("Mac", StringComparison.Ordinal) < 0 && p.Version.IndexOf("Linux", StringComparison.Ordinal) < 0));
        }

        /// A screen this person is already sharing with me, or null.
        public ChatMessage LiveScreenFrom(Peer p)
        {
            return p == null ? null : liveScreens.Values.FirstOrDefault(m => m.FromId == p.Id && m.ScreenLive);
        }

        /// False when offline or asked less than 30 seconds ago (see ScreenAskWait).
        public bool AskForRemote(Conversation c)
        {
            if (!AskForScreen(c, true)) return false;
            remoteWanted[c.Peer.Id] = DateTime.UtcNow;
            return true;
        }

        void RemoteShareArrived(Peer p, ChatMessage m)
        {
            DateTime asked;
            if (!remoteWanted.TryGetValue(p.Id, out asked)) return;
            remoteWanted.Remove(p.Id);
            if ((DateTime.UtcNow - asked).TotalMinutes > 5) return;
            var h = RemoteReady;
            if (h != null) h(m);
        }

        /// I said yes to a one-step request: this person may take control of this share once without asking again.
        public void AllowRemote(Peer p, ScreenShare s)
        {
            if (p == null || s == null) return;
            grantPeer = p.Id;
            grantShare = s.Id;
            grantUntil = DateTime.UtcNow.AddMinutes(2);
        }

        bool UseGrant(Peer p, ScreenShare s)
        {
            if (grantPeer != p.Id || grantShare != s.Id) return false;
            grantPeer = grantShare = null;
            return DateTime.UtcNow <= grantUntil;
        }

        // ---------------------------------------------------------------- viewer

        public bool AskControl(ChatMessage screen)
        {
            Peer p;
            if (screen == null || !screen.ScreenLive || !peers.TryGetValue(screen.FromId ?? "", out p)) return false;
            Send(p.Id, new Dictionary<string, object> { { "t", "controlask" }, { "sid", screen.ScreenId } }, null);
            return true;
        }

        public void StopControlling(ChatMessage screen)
        {
            Peer p;
            if (screen == null || !peers.TryGetValue(screen.FromId ?? "", out p)) return;
            Send(p.Id, new Dictionary<string, object> { { "t", "controlstop" }, { "sid", screen.ScreenId } }, null);
        }

        void OnControlAnswer(Peer p, Dictionary<string, object> f)
        {
            var sid = Json.Str(f, "sid");
            ChatMessage m;
            if (sid == null || !liveScreens.TryGetValue(sid, out m) || m.FromId != p.Id) return;
            var h = ControlAnswered;
            if (h != null) h(sid, Json.Bool(f, "ok"), Json.Str(f, "why"));
        }

        // ---------------------------------------------------------------- sharer

        void OnControlAsk(Peer p, Dictionary<string, object> f)
        {
            var s = share;
            var sid = Json.Str(f, "sid");
            if (s == null || s.Stopped || s.Id != sid) return;
            bool watching;
            lock (s.Gate) watching = s.ViewerIds.Contains(p.Id);
            if (!watching) return;
            if (ScreenInput != null && UseGrant(p, s)) { AnswerControl(p, true); return; }
            var now = DateTime.UtcNow;
            DateTime last;
            if (controlAskReceived.TryGetValue(p.Id, out last) && (now - last).TotalSeconds < 10) return;
            controlAskReceived[p.Id] = now;
            string why = null;
            if (ScreenInput == null) why = "unsupported";
            else if (Settings.Status == "busy") why = "busy";
            if (why != null) { AnswerControlTo(p, s, false, why); return; }
            if (s.ControlledBy == p.Id) { AnswerControlTo(p, s, true, null); return; }
            var h = ControlAsked;
            if (h != null) h(p);
        }

        /// Let them control my screen (true) or say no.
        public void AnswerControl(Peer p, bool allow)
        {
            var s = share;
            if (p == null || s == null || s.Stopped) return;
            if (!allow) { AnswerControlTo(p, s, false, "declined"); return; }
            if (s.ControlledBy != null && s.ControlledBy != p.Id) EndControl(s, null);
            s.ControlledBy = p.Id;
            s.ControlledByName = p.Name;
            AnswerControlTo(p, s, true, null);
            AddSystem(s.Conv, "🖱 You let " + p.Name + " control your screen");
            RaiseShareChanged();
        }

        /// Take control back (the bar's button, or automatically when they stop watching).
        public void TakeBackControl()
        {
            var s = share;
            if (s == null || s.ControlledBy == null) return;
            EndControl(s, "You took back control of your screen");
        }

        void EndControl(ScreenShare s, string note)
        {
            var id = s.ControlledBy;
            if (id == null) return;
            var name = s.ControlledByName;
            s.ControlledBy = null;
            s.ControlledByName = null;
            ReleaseHeld();
            Peer p;
            if (peers.TryGetValue(id, out p)) AnswerControlTo(p, s, false, "revoked");
            AddSystem(s.Conv, note ?? (name + " no longer controls your screen"));
            RaiseShareChanged();
        }

        void OnControlStop(Peer p, Dictionary<string, object> f)
        {
            var s = share;
            if (s != null && s.Id == Json.Str(f, "sid") && s.ControlledBy == p.Id) EndControl(s, p.Name + " stopped controlling your screen");
        }

        void AnswerControlTo(Peer p, ScreenShare s, bool ok, string why)
        {
            var frame = new Dictionary<string, object> { { "t", "controlanswer" }, { "sid", s.Id }, { "ok", ok } };
            if (why != null) frame["why"] = why;
            Send(p.Id, frame, null);
        }

        // ---------------------------------------------------------------- input from the controlling viewer

        readonly HashSet<int> heldKeys = new HashSet<int>();
        readonly HashSet<int> heldButtons = new HashSet<int>();
        readonly object inputLock = new object();
        string clipFromViewer, clipSent;

        /// Runs on a network thread per viewer; input is used only while that viewer has control.
        void InputLoop(NetworkStream stream, ScreenShare s, Peer viewer)
        {
            try
            {
                stream.ReadTimeout = Timeout.Infinite;
                while (!s.Stopped)
                {
                    var m = NetCore.ReadMessage(stream);
                    if (m == null) break;
                    if (s.ControlledBy != viewer.Id || ScreenInput == null) continue;
                    try { ApplyInput(s, m); }
                    catch (Exception ex) { L("remote input: " + ex.Message); }
                }
            }
            catch { } // the connection closed
        }

        void ApplyInput(ScreenShare s, Dictionary<string, object> m)
        {
            switch (Json.Str(m, "t"))
            {
                case "mouse":
                {
                    double x = Math.Max(0, Math.Min(1, Num(m, "x"))), y = Math.Max(0, Math.Min(1, Num(m, "y")));
                    var action = Json.Str(m, "a") ?? "move";
                    int button = (int)Json.Long(m, "b", 0), delta = (int)Json.Long(m, "d", 0);
                    if (button < 0 || button > 2) return;
                    if (action != "move" && action != "down" && action != "up" && action != "wheel") return;
                    lock (inputLock)
                    {
                        if (action == "down") heldButtons.Add(button);
                        if (action == "up") heldButtons.Remove(button);
                    }
                    ScreenInput.Mouse(s.Monitor, x, y, action, button, Math.Max(-2400, Math.Min(2400, delta)));
                    break;
                }
                case "key":
                {
                    int vk = (int)Json.Long(m, "vk", 0);
                    if (vk <= 0 || vk > 254) return;
                    bool down = Json.Bool(m, "down");
                    lock (inputLock) { if (down) heldKeys.Add(vk); else heldKeys.Remove(vk); }
                    ScreenInput.Key(vk, down);
                    break;
                }
                case "clip":
                {
                    var text = Json.Str(m, "s");
                    if (text == null || text.Length > 1000000) return;
                    clipFromViewer = text;
                    clipSent = text;
                    ScreenInput.SetClipboardText(text);
                    break;
                }
            }
        }

        /// New clipboard text on this computer since we last sent it (so copying on the remote screen reaches the viewer).
        string ClipboardChanged(string viewerId)
        {
            if (ScreenInput == null) return null;
            string now;
            try { now = ScreenInput.GetClipboardText(); } catch { return null; }
            if (string.IsNullOrEmpty(now) || now == clipSent || now == clipFromViewer || now.Length > 1000000) return null;
            clipSent = now;
            return now;
        }

        /// Lets go of any key or button the viewer was holding when control ended (so Ctrl or Shift doesn't stay stuck).
        void ReleaseHeld()
        {
            int[] keys, buttons;
            lock (inputLock)
            {
                keys = heldKeys.ToArray();
                buttons = heldButtons.ToArray();
                heldKeys.Clear();
                heldButtons.Clear();
            }
            if (ScreenInput == null) return;
            foreach (var k in keys) { try { ScreenInput.Key(k, false); } catch { } }
            var s = share;
            foreach (var b in buttons) { try { ScreenInput.Mouse(s != null ? s.Monitor : 0, -1, -1, "up", b, 0); } catch { } }
        }

        static double Num(Dictionary<string, object> d, string key)
        {
            object v;
            if (d == null || !d.TryGetValue(key, out v) || v == null) return 0;
            try { return Convert.ToDouble(v, System.Globalization.CultureInfo.InvariantCulture); } catch { return 0; }
        }
    }
}
