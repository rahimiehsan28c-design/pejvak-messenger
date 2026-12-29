using System;
using System.Collections.Generic;
using System.Linq;

namespace Hallway
{
    /// Reactions, editing sent messages, and "must read" announcements.
    public partial class ChatService
    {
        /// An announcement that needs a "Got it" arrived (the app pops it up).
        public event Action<Conversation, ChatMessage> MustReadArrived;

        public static readonly string[] QuickReactions = { "👍", "❤️", "😂", "😮", "😢", "🙏" };

        /// Adds "gid"/"cid"/"everyone" so the receiver knows which chat a message-level frame belongs to.
        static void Scope(Conversation c, Dictionary<string, object> frame)
        {
            if (c.Kind == ConvKind.Group) frame["gid"] = c.Id;
            if (c.Kind == ConvKind.Channel) frame["cid"] = c.Id;
            if (c.Kind == ConvKind.Everyone) frame["everyone"] = true;
        }

        /// The chat a frame refers to, if the sender belongs to it.
        Conversation ScopeOf(Peer p, Dictionary<string, object> f)
        {
            Conversation c;
            var gid = Json.Str(f, "gid");
            var cid = Json.Str(f, "cid");
            if (gid != null) return convs.TryGetValue(gid, out c) && c.Kind == ConvKind.Group && c.Members.Contains(p.Id) ? c : null;
            if (cid != null) return convs.TryGetValue(cid, out c) && c.Kind == ConvKind.Channel ? c : null;
            if (Json.Bool(f, "everyone")) return Everyone;
            return PersonConv(p);
        }

        /// Sends to everyone in the chat; people who are offline get it later (not in Everyone, which is live only).
        void SendToChat(Conversation c, Dictionary<string, object> frame)
        {
            if (c.Kind == ConvKind.Saved) return;
            foreach (var target in Targets(c))
            {
                var pid = target;
                Send(pid, frame, ok => { if (!ok && c.Kind != ConvKind.Everyone) QueueFrame(pid, c, frame); });
            }
        }

        // ================================================================ reactions

        public bool CanReact(Conversation c, ChatMessage m)
        {
            return c != null && m != null && !c.IsBlocked && (m.Kind == "text" || m.Kind == "file") && Util.ValidId(m.Id);
        }

        /// Adds my reaction, or takes it away if I'd already reacted with that emoji.
        public void ToggleReaction(Conversation c, ChatMessage m, string emoji)
        {
            if (!CanReact(c, m) || string.IsNullOrEmpty(emoji) || emoji.Length > 16) return;
            bool on = !m.ReactionList.Any(r => r[0] == emoji && r[1] == MyId);
            m.SetReaction(emoji, MyId, Settings.Name, on);
            SaveReactions(c, m);
            var frame = new Dictionary<string, object> { { "t", "react" }, { "msg", m.Id }, { "e", emoji }, { "on", on } };
            Scope(c, frame);
            SendToChat(c, frame);
        }

        void OnReact(Peer p, Dictionary<string, object> f)
        {
            var c = ScopeOf(p, f);
            var id = Json.Str(f, "msg");
            var emoji = Json.Str(f, "e");
            if (c == null || !Util.ValidId(id) || string.IsNullOrEmpty(emoji) || emoji.Length > 16 || !Emoji.Contains(emoji)) return;
            EnsureHistory(c);
            var m = FindMessage(c, id);
            if (m == null || !CanReact(c, m)) return;
            if (m.SetReaction(emoji, p.Id, p.Name, Json.Bool(f, "on"))) SaveReactions(c, m);
        }

        void SaveReactions(Conversation c, ChatMessage m)
        {
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "react", m.ReactionList.Select(r => (object)r.ToList()).ToList() } });
        }

        // ================================================================ editing

        public bool CanEdit(Conversation c, ChatMessage m)
        {
            return c != null && m != null && m.Mine && m.Kind == "text" && !c.IsBlocked && (c.Kind != ConvKind.Channel || c.IsAdmin);
        }

        /// Changes the text of my message for everyone (it's marked "edited").
        public void EditMessage(Conversation c, ChatMessage m, string text)
        {
            text = (text ?? "").Trim();
            if (!CanEdit(c, m) || text.Length == 0 || text == m.Text) return;
            if (text.Length > 20000) text = text.Substring(0, 20000);
            ApplyEdit(c, m, text);
            // Not delivered yet? Then the waiting copy just carries the new text.
            foreach (var pend in pending.Where(x => x.MsgId == m.Id))
            {
                var fr = Json.Read(pend.Frame);
                if (fr == null) continue;
                fr["text"] = text;
                pend.Frame = Json.Write(fr);
            }
            SavePending();
            if (c.Kind == ConvKind.Saved) { LookUpCard(c, m); return; }
            var frame = new Dictionary<string, object> { { "t", "edit" }, { "msg", m.Id }, { "text", text } };
            Scope(c, frame);
            SendToChat(c, frame);
            LookUpCard(c, m);
        }

        void OnEdit(Peer p, Dictionary<string, object> f)
        {
            var c = ScopeOf(p, f);
            var id = Json.Str(f, "msg");
            var text = Json.Str(f, "text");
            if (c == null || !Util.ValidId(id) || string.IsNullOrWhiteSpace(text)) return;
            if (text.Length > 20000) text = text.Substring(0, 20000);
            EnsureHistory(c);
            var m = FindMessage(c, id);
            if (m == null || m.Mine || m.FromId != p.Id || m.Kind != "text") return; // only the sender can edit
            ApplyEdit(c, m, text);
        }

        void ApplyEdit(Conversation c, ChatMessage m, string text)
        {
            m.Text = text;
            m.Edited = true;
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "text", text }, { "edited", true } });
            var last = c.Messages.Count > 0 ? c.Messages[c.Messages.Count - 1] : null;
            if (last == m) c.Preview = PreviewOf(c, m);
        }

        // ================================================================ "must read" announcements

        public bool CanSendMustRead(Conversation c)
        {
            return c != null && c.CanPost && (c.Kind == ConvKind.Group || c.Kind == ConvKind.Channel || c.Kind == ConvKind.Everyone);
        }

        /// Records who a must-read announcement goes to, for "Read by 3 of 8".
        void SetAudience(Conversation c, ChatMessage m)
        {
            foreach (var id in Targets(c))
            {
                m.AudienceIds.Add(id);
                m.AudienceNames.Add(NameOf(c, id) == "Unknown" && peers.ContainsKey(id) ? peers[id].Name : NameOf(c, id));
            }
        }

        /// "Got it": tells the sender I've read their announcement.
        public void ConfirmRead(Conversation c, ChatMessage m)
        {
            if (c == null || m == null || !m.NeedsAck) return;
            m.Acked = true;
            Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "acked", true } });
            var frame = new Dictionary<string, object> { { "t", "ack" }, { "msg", m.Id } };
            Scope(c, frame);
            var to = m.FromId;
            Send(to, frame, ok => { if (!ok) QueueFrame(to, c, frame); });
        }

        void OnAck(Peer p, Dictionary<string, object> f)
        {
            var c = ScopeOf(p, f);
            var id = Json.Str(f, "msg");
            if (c == null || !Util.ValidId(id)) return;
            EnsureHistory(c);
            var m = FindMessage(c, id);
            if (m == null || !m.Mine || !m.MustRead) return;
            if (m.AddAck(p.Id, p.Name))
                Store.AppendHistory(c.Id, new Dictionary<string, object> { { "upd", m.Id }, { "ackIds", m.AckIds.ToList() }, { "ackNames", m.AckNames.ToList() } });
        }

        // ================================================================ files in groups, channels and Everyone

        /// Files I've offered to a whole chat: each person who accepts gets their own copy from me.
        readonly Dictionary<string, KeyValuePair<Conversation, ChatMessage>> groupFiles = new Dictionary<string, KeyValuePair<Conversation, ChatMessage>>();

        void OnGroupFileResp(Peer p, Dictionary<string, object> f, Conversation c, ChatMessage m)
        {
            if (!Json.Bool(f, "accept") || m.FileState != "shared") return;
            if (c.Kind != ConvKind.Everyone && !Targets(c).Contains(p.Id)) return; // only people in that chat
            var key = m.XferId + ":" + p.Id;
            if (transfers.ContainsKey(key)) return;
            var cts = new System.Threading.CancellationTokenSource();
            transfers[key] = cts;
            Net.SendFileAsync(p.Address, p.Port, m.XferId, m.UploadPath ?? m.LocalPath, m.FileSize, cts.Token, null)
               .ContinueWith(t => Post(() =>
               {
                   transfers.Remove(key);
                   if (t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion && t.Result == null) m.Downloads++;
                   else L("group file to " + p.Name + ": " + (t.Status == System.Threading.Tasks.TaskStatus.RanToCompletion ? t.Result : "failed"));
               }));
        }

        /// Stops offering a group file: running downloads stop and people who haven't accepted see it as cancelled.
        void StopGroupFile(ChatMessage m)
        {
            KeyValuePair<Conversation, ChatMessage> entry;
            if (!groupFiles.TryGetValue(m.XferId, out entry)) return;
            groupFiles.Remove(m.XferId);
            foreach (var key in transfers.Keys.Where(k => k.StartsWith(m.XferId + ":", StringComparison.Ordinal)).ToList())
            {
                System.Threading.CancellationTokenSource cts;
                if (transfers.TryGetValue(key, out cts)) { transfers.Remove(key); cts.Cancel(); }
            }
            SetFileState(m, "cancelled");
            var frame = new Dictionary<string, object> { { "t", "filecancel" }, { "xfer", m.XferId } };
            foreach (var id in Targets(entry.Key)) Send(id, frame, null);
        }

        /// Announcements in this chat still waiting for my "Got it".
        public List<ChatMessage> UnconfirmedAnnouncements(Conversation c)
        {
            return c == null ? new List<ChatMessage>() : c.Messages.Where(m => m.NeedsAck).ToList();
        }
    }
}
