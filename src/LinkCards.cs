using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Hallway
{
    /// The box under a message with a link: a Jira job, or a page's own title, description and picture.
    /// The sender's app looks it up and sends it along, so nobody else's computer contacts the site.
    public sealed class LinkCard
    {
        /// Settings → Show previews of links.
        public static bool Enabled = true;

        public string Url, Key, Image; // Image: file name in the previews folder
        public bool Jira;
        public string Title { get; set; }
        public string Desc { get; set; }
        public string Project { get; set; }
        public string Status { get; set; }
        public string Assignee { get; set; }
        /// Full path of the picture, or null.
        public string ImagePath { get; set; }

        public string Address { get { return Url; } }
        /// The site's real address, never a name the page or the sender made up.
        public string Host { get { Uri u; return Uri.TryCreate(LinkLookup.Absolute(Url), UriKind.Absolute, out u) ? u.Host : ""; } }
        public string Heading { get { return !Jira ? Host : HasDetails ? Key + (string.IsNullOrEmpty(Project) ? "" : "  ·  " + Project) : "Jira"; } }
        public string TitleText { get { return HasDetails ? Title : Jira ? Key : Host; } }
        public bool HasDetails { get { return !string.IsNullOrEmpty(Title); } }
        public bool HasDesc { get { return !string.IsNullOrEmpty(Desc); } }
        public bool HasStatus { get { return !string.IsNullOrEmpty(Status); } }
        public bool HasAssignee { get { return !string.IsNullOrEmpty(Assignee); } }
        public bool HasImage { get { return ImagePath != null; } }
        public bool TitleRtl { get { return Util.IsRtl(TitleText); } }
        public bool DescRtl { get { return Util.IsRtl(Desc); } }
        public string ButtonText { get { return Jira ? "Open in Jira" : "Open link"; } }

        public Dictionary<string, object> ToDict()
        {
            var d = new Dictionary<string, object> { { "url", Url } };
            if (Jira) d["jira"] = true;
            if (HasDetails) d["title"] = Title;
            if (HasDesc) d["desc"] = Desc;
            if (!string.IsNullOrEmpty(Project)) d["project"] = Project;
            if (HasStatus) d["status"] = Status;
            if (HasAssignee) d["who"] = Assignee;
            if (Image != null) d["img"] = Image;
            return d;
        }

        /// From history or from someone else: lengths are limited, and a Jira card needs a link that looks like a job.
        public static LinkCard FromDict(Dictionary<string, object> d)
        {
            var url = d == null ? null : Json.Str(d, "url");
            if (string.IsNullOrEmpty(url) || url.Length > 4000) return null;
            var c = new LinkCard { Url = url, Title = Text(d, "title", 300), Desc = Text(d, "desc", 300) };
            string site, key;
            if (Json.Bool(d, "jira") && LinkLookup.JiraJob(url, out site, out key))
            {
                c.Jira = true;
                c.Key = key;
                c.Project = Text(d, "project", 100);
                c.Status = Text(d, "status", 60);
                c.Assignee = Text(d, "who", 80);
            }
            else if (!c.HasDetails) return null;
            var img = Json.Str(d, "img");
            if (img != null && Regex.IsMatch(img, "^[0-9a-f]{8,64}\\.jpg$")) c.Image = img;
            return c;
        }

        static string Text(Dictionary<string, object> d, string key, int max)
        {
            var s = Util.Clean(Json.Str(d, key), max);
            return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        }
    }

    public static class LinkUiText
    {
        /// Where Jira 8.14 and later keeps personal access tokens.
        public const string TokenPage = "/secure/ViewProfile.jspa?selectedTab=com.atlassian.pats.pats-plugin:jira-user-personal-access-tokens";
        public const string JiraHint = "Job links you send get a card with the title, number, project and status. That needs a personal access token: get one in Jira, paste it here, and check it. Everyone in the chat sees the card.";
    }

    /// Reads Jira and web pages. All of it runs in the background.
    public static class LinkLookup
    {
        const int MaxPage = 1024 * 1024, MaxImage = 6 * 1024 * 1024;

        public static string Absolute(string url)
        {
            return url != null && url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + url : url;
        }

        static readonly Regex JobRx = new Regex(@"^(https?://[^/?#\s@]+(?:/[^/?#\s]+)*?)/browse/([A-Z][A-Z0-9_]{0,30}-\d{1,9})(?:[/?#].*)?$", RegexOptions.IgnoreCase);

        /// "http://jira:8080/browse/ABC-268?…" → "http://jira:8080" and "ABC-268".
        public static bool JiraJob(string url, out string site, out string key)
        {
            var m = JobRx.Match(url ?? "");
            site = m.Success ? m.Groups[1].Value : null;
            key = m.Success ? m.Groups[2].Value.ToUpperInvariant() : null;
            return m.Success;
        }

        /// What someone typed as the Jira address, tidied up; null when it isn't one.
        public static string CleanSite(string s)
        {
            s = (s ?? "").Trim();
            if (s.Length == 0) return null;
            if (s.IndexOf("://", StringComparison.Ordinal) < 0) s = "http://" + s;
            string site, key;
            if (JiraJob(s, out site, out key)) s = site;
            Uri u;
            if (!Uri.TryCreate(s, UriKind.Absolute, out u) || (u.Scheme != "http" && u.Scheme != "https") || u.UserInfo.Length > 0 || u.Host.Length == 0) return null;
            var path = u.AbsolutePath;
            foreach (var part in new[] { "/secure/", "/projects/", "/login.jsp", "/issues/", "/browse", "/rest/" })
            {
                int i = path.IndexOf(part, StringComparison.OrdinalIgnoreCase);
                if (i >= 0) path = path.Substring(0, i);
            }
            return u.GetLeftPart(UriPartial.Authority) + path.TrimEnd('/');
        }

        public static bool SameSite(string a, string b)
        {
            return a != null && b != null && string.Equals(a.TrimEnd('/'), b.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        }

        /// An address inside the office or on this computer.
        public static bool IsLocal(Uri u)
        {
            IPAddress ip;
            if (!IPAddress.TryParse(u.Host.Trim('[', ']'), out ip)) return u.IsLoopback || u.Host.IndexOf('.') < 0;
            if (IPAddress.IsLoopback(ip) || ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal) return true;
            var b = ip.GetAddressBytes();
            if (b.Length == 16) return ip.IsIPv4MappedToIPv6 || (b[0] & 0xFE) == 0xFC || ip.Equals(IPAddress.IPv6Any);
            return b[0] == 10 || b[0] == 0 || b[0] == 127 || (b[0] == 172 && b[1] >= 16 && b[1] < 32) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254) || (b[0] == 100 && b[1] >= 64 && b[1] < 128);
        }

        // ---------------------------------------------------------------- Jira

        /// Asks Jira with the person's own token, only ever at the address they set. problem: null, "token" or "other".
        static Dictionary<string, object> Ask(string site, string token, string path, out string problem)
        {
            problem = null;
            try
            {
                var rq = Request(new Uri(site + path));
                rq.AllowAutoRedirect = false; // the token must not follow a redirect to somewhere else
                rq.Accept = "application/json";
                rq.Headers["Authorization"] = "Bearer " + token;
                using (var rs = (HttpWebResponse)rq.GetResponse())
                {
                    if (rs.StatusCode != HttpStatusCode.OK) { problem = "other"; return null; }
                    return Json.Read(Encoding.UTF8.GetString(ReadUpTo(rs, MaxPage, null)));
                }
            }
            catch (WebException ex)
            {
                var rs = ex.Response as HttpWebResponse;
                problem = rs != null && (rs.StatusCode == HttpStatusCode.Unauthorized || rs.StatusCode == HttpStatusCode.Forbidden) ? "token" : "other";
                if (rs != null) rs.Close();
            }
            catch (Exception) { problem = "other"; }
            return null;
        }

        /// Checks an address and token. Returns the person's name in Jira, or null and what's wrong.
        public static string CheckJira(string site, string token, out string error)
        {
            string problem;
            var d = Ask(site, token, "/rest/api/2/myself", out problem);
            var name = d == null ? null : Util.Clean(Json.Str(d, "displayName") ?? Json.Str(d, "name"), 80);
            error = name != null ? null : problem == "token" ? "Jira didn't accept this token." : "Couldn't reach Jira at " + site + ".";
            return name;
        }

        public static LinkCard Job(string url, string site, string key, string token, out string problem)
        {
            var d = Ask(site, token, "/rest/api/2/issue/" + key + "?fields=summary,project,status,assignee", out problem);
            var f = d == null ? null : Json.Obj(d, "fields");
            if (f == null) return null;
            Func<string, string, string> inner = (a, b) => { var o = Json.Obj(f, a); return o == null ? "" : Json.Str(o, b) ?? ""; };
            return LinkCard.FromDict(new Dictionary<string, object>
            {
                { "url", url }, { "jira", true }, { "title", Json.Str(f, "summary") ?? "" }, { "project", inner("project", "name") },
                { "status", inner("status", "name") }, { "who", inner("assignee", "displayName") }
            });
        }

        // ---------------------------------------------------------------- web pages

        /// A page's preview, or null when it has none (or wants a sign-in). imageUrl: its picture, if it names one.
        public static LinkCard Page(string url, out Uri imageUrl)
        {
            imageUrl = null;
            Uri at;
            if (!Uri.TryCreate(Absolute(url), UriKind.Absolute, out at)) return null;
            string type;
            var data = Get(ref at, MaxPage, true, out type);
            if (data == null || type.IndexOf("html", StringComparison.OrdinalIgnoreCase) < 0) return null;
            return ReadPage(url, at, Decode(data, type), out imageUrl);
        }

        public static byte[] Picture(Uri url)
        {
            string type;
            var data = Get(ref url, MaxImage, false, out type);
            return data != null && data.Length < MaxImage ? data : null;
        }

        static HttpWebRequest Request(Uri u)
        {
#pragma warning disable 618, SYSLIB0014
            try { ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; } catch (NotSupportedException) { } // off by default in older Windows programs
            var rq = (HttpWebRequest)WebRequest.Create(u);
#pragma warning restore 618, SYSLIB0014
            rq.Timeout = 8000;
            rq.ReadWriteTimeout = 8000;
            rq.UserAgent = "Mozilla/5.0 (compatible; LinkPreview/1.0)";
            rq.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            return rq;
        }

        /// Downloads at most max bytes. Follows redirects itself: a page outside may not send us to an address inside.
        static byte[] Get(ref Uri at, int max, bool page, out string type)
        {
            type = "";
            for (int hop = 0; hop < 6; hop++)
            {
                if (at.Scheme != "http" && at.Scheme != "https") return null;
                try
                {
                    var rq = Request(at);
                    rq.AllowAutoRedirect = false;
                    rq.Accept = page ? "text/html,application/xhtml+xml" : "image/*";
                    using (var rs = (HttpWebResponse)rq.GetResponse())
                    {
                        int code = (int)rs.StatusCode;
                        if (code >= 300 && code < 400)
                        {
                            Uri to;
                            if (!Uri.TryCreate(at, rs.Headers["Location"] ?? "", out to) || (IsLocal(to) && !IsLocal(at))) return null;
                            at = to;
                            continue;
                        }
                        if (code != 200) return null;
                        type = rs.ContentType ?? "";
                        if (page && type.IndexOf("html", StringComparison.OrdinalIgnoreCase) < 0) return null;
                        return ReadUpTo(rs, max, page ? "</head" : null);
                    }
                }
                catch (Exception) { return null; } // offline, not found, bad certificate…: no preview
            }
            return null;
        }

        static byte[] ReadUpTo(WebResponse rs, int max, string stopAt)
        {
            var until = DateTime.UtcNow.AddSeconds(12);
            using (var s = rs.GetResponseStream())
            using (var ms = new MemoryStream())
            {
                var buf = new byte[16384];
                int n;
                var tail = "";
                while (ms.Length < max && (n = s.Read(buf, 0, Math.Min(buf.Length, max - (int)ms.Length))) > 0)
                {
                    ms.Write(buf, 0, n);
                    if (DateTime.UtcNow > until) break;
                    if (stopAt == null) continue;
                    var chunk = tail + Encoding.ASCII.GetString(buf, 0, n);
                    if (chunk.IndexOf(stopAt, StringComparison.OrdinalIgnoreCase) >= 0) break;
                    tail = chunk.Substring(Math.Max(0, chunk.Length - 8));
                }
                return ms.ToArray();
            }
        }

        static string Decode(byte[] data, string type)
        {
            var rx = new Regex("charset\\s*=\\s*[\"']?([\\w-]+)", RegexOptions.IgnoreCase);
            var m = rx.Match(type);
            if (!m.Success) m = rx.Match(Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 4096)));
            var enc = Encoding.UTF8;
            if (m.Success) try { enc = Encoding.GetEncoding(m.Groups[1].Value); } catch (ArgumentException) { }
            return enc.GetString(data);
        }

        /// The page's meta tags. By hand, so that a page made for it can't keep us busy.
        static IEnumerable<string> MetaTags(string html)
        {
            int at = 0;
            for (int n = 0; n < 400; n++)
            {
                int i = html.IndexOf("<meta", at, StringComparison.OrdinalIgnoreCase);
                if (i < 0) yield break;
                char quote = '\0';
                int e = i + 5, stop = Math.Min(html.Length, i + 6000);
                for (; e < stop; e++)
                {
                    char c = html[e];
                    if (quote != '\0') { if (c == quote) quote = '\0'; }
                    else if (c == '"' || c == '\'') quote = c;
                    else if (c == '>') break;
                }
                if (e < stop) { yield return html.Substring(i, e - i); at = e; }
                else at = i + 5;
            }
        }

        static readonly Regex AttrRx = new Regex("(?<![a-z:-])([a-z:-]+)\\s*=\\s*(?:\"([^\"]*)\"|'([^']*)'|([^\\s\"'>]+))", RegexOptions.IgnoreCase);
        static readonly Regex LoginRx = new Regex("/(log-?in|sign-?in|sso|auth|authorize)(\\b|[./?_])", RegexOptions.IgnoreCase);

        public static LinkCard ReadPage(string url, Uri at, string html, out Uri imageUrl)
        {
            imageUrl = null;
            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tag in MetaTags(html))
            {
                string name = null, content = null;
                foreach (Match a in AttrRx.Matches(tag))
                {
                    var k = a.Groups[1].Value.ToLowerInvariant();
                    var v = a.Groups[2].Success ? a.Groups[2].Value : a.Groups[3].Success ? a.Groups[3].Value : a.Groups[4].Value;
                    if (k == "property" || (k == "name" && name == null)) name = v.Trim();
                    else if (k == "content") content = WebUtility.HtmlDecode(v).Trim();
                }
                if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(content) && !meta.ContainsKey(name)) meta[name] = content;
            }
            Func<string[], string> first = names => names.Where(meta.ContainsKey).Select(n => Regex.Replace(meta[n], "\\s+", " ")).FirstOrDefault();
            var title = first(new[] { "og:title", "twitter:title" });
            Uri asked;
            // Sent to a sign-in page instead of what the link is about: its title says nothing.
            if (title == null && LoginRx.IsMatch(at.PathAndQuery) && Uri.TryCreate(Absolute(url), UriKind.Absolute, out asked) && asked.AbsolutePath != at.AbsolutePath) return null;
            if (title == null)
            {
                int i = html.IndexOf("<title", StringComparison.OrdinalIgnoreCase), from = i < 0 ? -1 : html.IndexOf('>', i), to = from < 0 ? -1 : html.IndexOf('<', from);
                if (to > 0) title = Regex.Replace(WebUtility.HtmlDecode(html.Substring(from + 1, Math.Min(to - from - 1, 2000))), "\\s+", " ").Trim();
            }
            var pic = first(new[] { "og:image:secure_url", "og:image", "og:image:url", "twitter:image", "twitter:image:src" });
            Uri iu;
            if (pic != null && Uri.TryCreate(at, pic, out iu) && (iu.Scheme == "http" || iu.Scheme == "https") && (IsLocal(at) || !IsLocal(iu))) imageUrl = iu;
            return LinkCard.FromDict(new Dictionary<string, object>
            {
                { "url", url }, { "title", title ?? "" }, { "desc", first(new[] { "og:description", "twitter:description", "description" }) ?? "" }
            });
        }
    }

    public partial class ChatService
    {
        /// Makes a small JPEG of a downloaded picture, or returns null. Set by the app.
        public Func<byte[], byte[]> MakePreviewPicture;
        /// Keeps the Jira token unreadable on disk. Set by the app.
        public Func<string, string> ProtectSecret, UnprotectSecret;
        /// Jira turned the token down (raised once until it's changed).
        public event Action JiraTokenRefused;
        bool refusedTold;

        const int MaxPreviewPicture = 200 * 1024;
        readonly Dictionary<string, KeyValuePair<string, Dictionary<string, object>>> earlyCards = new Dictionary<string, KeyValuePair<string, Dictionary<string, object>>>();

        string JiraToken
        {
            get
            {
                if (string.IsNullOrEmpty(Settings.JiraToken) || UnprotectSecret == null) return null;
                try { return UnprotectSecret(Settings.JiraToken); } catch (Exception) { return null; }
            }
        }

        public bool HasJiraToken { get { return !string.IsNullOrEmpty(Settings.JiraToken); } }

        /// token: null keeps the one there is, "" removes it.
        public void SetJira(string site, string token)
        {
            // A token belongs to one address: never send it to a different one.
            if (token == null && !LinkLookup.SameSite(site, Settings.JiraUrl)) token = "";
            Settings.JiraUrl = site;
            if (token != null) Settings.JiraToken = token.Length == 0 || ProtectSecret == null ? null : ProtectSecret(token);
            refusedTold = false;
            SaveSettings();
        }

        string PreviewDir { get { return Path.Combine(Store.Dir, "previews"); } }

        /// The full path of a card's picture, if it's here.
        LinkCard WithPicture(LinkCard card)
        {
            if (card == null || card.Image == null) return card;
            var path = Path.Combine(PreviewDir, card.Image);
            card.ImagePath = File.Exists(path) ? path : null;
            return card;
        }

        string SavePicture(byte[] jpeg)
        {
            if (jpeg == null || jpeg.Length > MaxPreviewPicture || !Util.LooksLikeImage(jpeg)) return null;
            try
            {
                Directory.CreateDirectory(PreviewDir);
                var name = Util.ShortHash(jpeg) + ".jpg";
                var path = Path.Combine(PreviewDir, name);
                if (!File.Exists(path)) File.WriteAllBytes(path, jpeg);
                return name;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        static string FirstLink(string text) { return Util.FindLinks(text).FirstOrDefault(); }

        /// Background: the card for a link, as good as we can make it.
        LinkCard BuildCard(string url, string mySite, string token, bool pages)
        {
            string site, key, problem;
            bool job = LinkLookup.JiraJob(url, out site, out key);
            if (job && token != null && LinkLookup.SameSite(site, mySite))
            {
                var card = LinkLookup.Job(url, mySite, key, token, out problem);
                if (card != null) return card;
                if (problem == "token")
                    Post(() => { if (refusedTold) return; refusedTold = true; var h = JiraTokenRefused; if (h != null) h(); });
            }
            var bare = job ? LinkCard.FromDict(new Dictionary<string, object> { { "url", url }, { "jira", true } }) : null;
            Uri u;
            if (!pages || (job && (LinkLookup.SameSite(site, mySite) || (Uri.TryCreate(url, UriKind.Absolute, out u) && LinkLookup.IsLocal(u))))) return bare;
            Uri image;
            var page = LinkLookup.Page(url, out image);
            if (page == null) return bare;
            if (image != null && MakePreviewPicture != null)
            {
                var data = LinkLookup.Picture(image);
                try { if (data != null) page.Image = SavePicture(MakePreviewPicture(data)); }
                catch (Exception) { } // a picture we can't read
            }
            return page;
        }

        /// Looks up the first link in a message I sent, then adds the card here and for everyone who got it.
        void LookUpCard(Conversation c, ChatMessage m)
        {
            var url = FirstLink(m.Text);
            if (url == null || !(Settings.LinkPreviews ?? true) || (m.RawCard != null && m.RawCard.Url == url)) return;
            string site, key;
            // The address for Settings, so nobody has to type it: only from links you sent yourself.
            if (string.IsNullOrEmpty(Settings.JiraUrl) && LinkLookup.JiraJob(url, out site, out key)) { Settings.JiraUrl = LinkLookup.CleanSite(site); SaveSettings(); }
            string my = Settings.JiraUrl, token = JiraToken;
            Task.Factory.StartNew(() =>
            {
                var card = BuildCard(url, my, token, true);
                if (card != null) Post(() => { if (FirstLink(m.Text) == url && m.Kind == "text") ShareCard(c, m, card); });
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }

        void SetCard(Conversation c, ChatMessage m, LinkCard card)
        {
            m.RawCard = WithPicture(card);
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "card", card.ToDict() } });
        }

        void ShareCard(Conversation c, ChatMessage m, LinkCard card)
        {
            SetCard(c, m, card);
            if (c.Kind == ConvKind.Saved) return;
            var frame = new Dictionary<string, object> { { "t", "card" }, { "msg", m.Id }, { "card", card.ToDict() } };
            if (card.ImagePath != null) try { frame["pic"] = Convert.ToBase64String(File.ReadAllBytes(card.ImagePath)); } catch (IOException) { }
            Scope(c, frame);
            SendToChat(c, frame);
        }

        void OnCard(Peer p, Dictionary<string, object> f)
        {
            var c = ScopeOf(p, f);
            var id = Json.Str(f, "msg");
            if (c == null || !Util.ValidId(id)) return;
            EnsureHistory(c);
            var m = FindMessage(c, id);
            if (m == null)
            {
                // It overtook its message: keep it for a moment.
                if (earlyCards.Count >= 20) earlyCards.Clear();
                earlyCards[id] = new KeyValuePair<string, Dictionary<string, object>>(p.Id, f);
                return;
            }
            if (m.Mine || m.FromId != p.Id || m.Kind != "text") return;
            var card = LinkCard.FromDict(Json.Obj(f, "card"));
            if (card == null || FirstLink(m.Text) != card.Url) return; // it may only describe the link that's in the message
            if (m.RawCard != null && m.RawCard.Url == card.Url && m.RawCard.HasDetails && !card.HasDetails) return;
            card.Image = null;
            var pic = Json.Str(f, "pic");
            if (pic != null && pic.Length <= MaxPreviewPicture * 4 / 3 + 8)
                try { card.Image = SavePicture(Convert.FromBase64String(pic)); } catch (FormatException) { }
            SetCard(c, m, card);
        }

        /// After a message with a link to my Jira arrives: a card that came early, and my own look at the job when the
        /// sender's app couldn't get the details (no token, or an older version).
        void CardArrived(Peer p, Conversation c, ChatMessage m)
        {
            KeyValuePair<string, Dictionary<string, object>> early;
            if (earlyCards.TryGetValue(m.Id, out early))
            {
                earlyCards.Remove(m.Id);
                if (early.Key == p.Id) OnCard(p, early.Value);
            }
            var url = FirstLink(m.Text);
            string site, key, my = Settings.JiraUrl, token = JiraToken;
            if (token == null || !(Settings.LinkPreviews ?? true) || !LinkLookup.JiraJob(url, out site, out key) || !LinkLookup.SameSite(site, my)) return;
            Task.Factory.StartNew(() =>
            {
                Thread.Sleep(4000);
                Post(() =>
                {
                    if (m.Kind != "text" || FirstLink(m.Text) != url || (m.RawCard != null && m.RawCard.HasDetails)) return;
                    Task.Factory.StartNew(() =>
                    {
                        var card = BuildCard(url, my, token, false);
                        if (card != null && card.HasDetails) Post(() => { if (FirstLink(m.Text) == url && m.Kind == "text") SetCard(c, m, card); });
                    }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
                });
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        }
    }
}
