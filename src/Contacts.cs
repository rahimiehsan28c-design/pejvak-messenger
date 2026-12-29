using System;
using System.Collections.Generic;
using System.Linq;

namespace Hallway
{
    /// Chat-list previews, pinned and blocked contacts, versions, and deleting messages for everyone.
    public partial class ChatService
    {
        /// "Windows", "Mac" or "Linux": sent with the version so colleagues can see what you're running.
        public string PlatformName = "Windows";

        string VersionText { get { return Brand.Version + " · " + PlatformName; } }

        // ================================================================ chat list previews

        /// "You: see you at 2", "Priya: ok" in groups, or just the text in a one-to-one chat.
        public static string PreviewOf(Conversation c, ChatMessage m)
        {
            if (m == null) return "";
            var s = SnippetOf(m);
            if (m.Kind == "system" || m.Kind == "deleted") { }
            else if (m.Kind == "screen") s = m.Mine ? "You shared your screen" : m.FromName + " shared their screen";
            else if (m.Mine) s = "You: " + s;
            else if (c.Kind != ConvKind.Person && !string.IsNullOrEmpty(m.FromName)) s = m.FromName + ": " + s;
            return s.Length > 70 ? s.Substring(0, 70).TrimEnd() + "…" : s;
        }

        /// After a message is deleted or history is cleared: show the newest remaining message.
        void RefreshPreview(Conversation c)
        {
            var last = c.Messages.Count > 0 ? c.Messages[c.Messages.Count - 1] : c.Older.Count > 0 ? c.Older[c.Older.Count - 1] : null;
            c.Preview = last == null ? null : PreviewOf(c, last);
        }

        /// From the end of the history file, so the list shows previews without loading every chat.
        void LoadPreview(Conversation c)
        {
            var d = Store.LastMessage(c.Id);
            if (d == null) return;
            var m = ChatMessage.FromDict(d);
            if (m == null) return;
            c.Preview = PreviewOf(c, m);
            if (c.LastActivity == DateTime.MinValue) c.LastActivity = m.Time;
        }

        // ================================================================ pinned chats

        public void SetPinned(Conversation c, bool on)
        {
            if (c == null) return;
            var list = Settings.PinnedChats ?? new List<string>();
            list.Remove(c.Id);
            if (on) list.Insert(0, c.Id);
            Settings.PinnedChats = list;
            SaveSettings();
            ApplyPins();
            var h = ActivityChanged;
            if (h != null) h();
        }

        void ApplyPins()
        {
            var list = Settings.PinnedChats ?? new List<string>();
            foreach (var c in convs.Values)
            {
                int i = list.IndexOf(c.Id);
                c.PinRank = i;
                c.IsPinned = i >= 0;
            }
        }

        // ================================================================ blocked people

        public bool IsBlocked(string peerId)
        {
            return peerId != null && Settings.Blocked != null && Settings.Blocked.Contains(peerId);
        }

        /// Blocked people can't message you one-to-one, send files, buzz you or ask for your screen.
        /// (You still see them online, and their posts in groups and Everyone.)
        public void SetBlocked(Peer p, bool on)
        {
            if (p == null) return;
            var list = Settings.Blocked ?? new List<string>();
            list.Remove(p.Id);
            if (on) list.Add(p.Id);
            Settings.Blocked = list;
            SaveSettings();
            var c = PersonConv(p);
            c.IsBlocked = on;
            c.Typing = null;
            AddSystem(c, on ? "You blocked " + p.Name : "You unblocked " + p.Name);
        }

        /// Frames from a blocked person that are dropped: anything aimed at you personally.
        bool BlockedFrame(Peer p, Dictionary<string, object> f)
        {
            if (!IsBlocked(p.Id)) return false;
            var t = Json.Str(f, "t");
            bool shared = Json.Obj(f, "group") != null || Json.Obj(f, "channel") != null || Json.Bool(f, "everyone") ||
                          Json.Str(f, "gid") != null || Json.Str(f, "cid") != null;
            switch (t)
            {
                case "msg": case "typing": case "screen": case "unsend": case "pin": case "card": return !shared;
                case "fileoffer": case "buzz": case "screenask": case "controlask": return true;
                default: return false;
            }
        }

        // ================================================================ delete for everyone

        public bool CanDeleteForEveryone(Conversation c, ChatMessage m)
        {
            if (c == null || m == null || !m.Mine || c.Kind == ConvKind.Saved || c.IsBlocked) return false;
            if (m.Kind != "text" && m.Kind != "file") return false;
            return c.Kind != ConvKind.Channel || c.IsAdmin;
        }

        /// Replaces the message with "You deleted this message" here, and "This message was deleted" for everyone
        /// else (people who are offline get it when they're back, except in Everyone, which only reaches those online).
        public void DeleteForEveryone(Conversation c, ChatMessage m)
        {
            if (!CanDeleteForEveryone(c, m)) return;
            if (m.IsFile && m.CanCancel) CancelFile(m);
            // Not delivered yet? Then it never will be.
            pending.RemoveAll(x => x.MsgId == m.Id);
            SavePending();
            MarkDeleted(c, m);
            var frame = new Dictionary<string, object> { { "t", "unsend" }, { "msg", m.Id } };
            if (c.Kind == ConvKind.Group) frame["gid"] = c.Id;
            if (c.Kind == ConvKind.Channel) frame["cid"] = c.Id;
            if (c.Kind == ConvKind.Everyone) frame["everyone"] = true;
            foreach (var target in Targets(c))
            {
                var pid = target;
                Send(pid, frame, ok => { if (!ok && c.Kind != ConvKind.Everyone) QueueFrame(pid, c, frame); });
            }
        }

        void OnUnsend(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            var gid = Json.Str(f, "gid");
            var cid = Json.Str(f, "cid");
            if (gid != null) { if (!convs.TryGetValue(gid, out c) || c.Kind != ConvKind.Group) return; }
            else if (cid != null) { if (!convs.TryGetValue(cid, out c) || c.Kind != ConvKind.Channel) return; }
            else if (Json.Bool(f, "everyone")) c = Everyone;
            else c = PersonConv(p);
            var id = Json.Str(f, "msg");
            if (!Util.ValidId(id)) return;
            EnsureHistory(c);
            var m = FindMessage(c, id);
            // Only the sender can delete their message.
            if (m == null || m.Mine || m.FromId != p.Id || m.Kind == "deleted") return;
            if (m.IsFile && m.CanCancel) CancelFile(m);
            MarkDeleted(c, m);
        }

        /// Swaps the message for a "deleted" placeholder (same id, sender and time) and records it in the history.
        void MarkDeleted(Conversation c, ChatMessage m)
        {
            var d = new ChatMessage
            {
                Id = m.Id, ConvId = c.Id, Kind = "deleted", FromId = m.FromId, FromName = m.FromName, Time = m.Time, Mine = m.Mine,
                ShowSender = m.ShowSender, Origin = m.Origin
            };
            d.ShowDay = m.ShowDay;
            int i = c.Messages.IndexOf(m);
            if (i >= 0) c.Messages[i] = d;
            else
            {
                i = c.Older.IndexOf(m);
                if (i >= 0) c.Older[i] = d;
            }
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "kind", "deleted" }, { "text", "" } });
            RefreshPreview(c);
        }
    }
}
