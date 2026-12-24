using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.ComponentModel;
using System.Net;

namespace Hallway
{
    public enum ConvKind { Everyone, Saved, Channel, Group, Person }

    public class Peer : Bindable
    {
        string name = "", host = "", user = "", status = "available", note = "";
        string version;
        /// Their app version and system, e.g. "1.7.0 · Mac" (null: version 1.6 or older, which didn't say).
        public string Version { get { return version; } set { Set(ref version, value); } }
        bool online;

        public string Id { get; set; }
        IPAddress address;
        /// Where we reach them: their own address, or (behind a router that rewrites addresses) whichever of
        /// their announced addresses actually answered.
        public IPAddress Address { get { return address; } set { if (!Equals(address, value)) Set(ref address, value); } }
        /// The addresses their computer says it has (one per network card).
        public List<IPAddress> Advertised = new List<IPAddress>();
        /// Where their messages last came from; differs from all Advertised ones when a router translates addresses.
        public IPAddress Observed;
        /// Address has been confirmed by a successful connection.
        public bool AddressVerified;
        public int Port { get; set; }
        public DateTime LastSeen { get; set; }
        /// Failed connections in a row (reset by a successful one).
        public int SendFailures;

        public string Name { get { return name; } set { if (Set(ref name, value ?? "")) Raise("Initials"); } }
        public string Host { get { return host; } set { Set(ref host, value ?? ""); } }
        public string User { get { return user; } set { Set(ref user, value ?? ""); } }
        public string Status { get { return status; } set { if (Set(ref status, value ?? "available")) Raise("StatusColor", "StatusLabel", "Subtitle"); } }
        public string Note { get { return note; } set { if (Set(ref note, value ?? "")) Raise("Subtitle"); } }
        public bool Online { get { return online; } set { if (Set(ref online, value)) Raise("StatusColor", "StatusLabel", "Subtitle"); } }

        string avatarPath;
        /// Version id of their profile photo (from presence), and the cached copy on this PC.
        public string AvatarHash { get; set; }
        public string AvatarPath { get { return avatarPath; } set { if (Set(ref avatarPath, value)) Raise("HasPhoto"); } }
        public bool HasPhoto { get { return !string.IsNullOrEmpty(avatarPath); } }

        public string Initials { get { return Util.Initials(name); } }
        public string AvatarColor { get { return Util.AvatarColor(Id); } }
        public string StatusColor { get { return Util.StatusColor(online ? status : "offline"); } }
        public string StatusLabel { get { return Util.StatusLabel(online ? status : "offline"); } }
        public string Subtitle { get { return online && note.Length > 0 ? StatusLabel + " · " + note : StatusLabel; } }
    }

    public class Conversation : Bindable
    {
        Peer peer;
        string groupName = "", typing, memberSummary = "", audience = "all";
        int unread, onlineCount, onlineMembers, olderCount;
        bool isAdmin, closed;

        public Conversation()
        {
            Messages = new ObservableCollection<ChatMessage>();
            Older = new List<ChatMessage>();
            Members = new List<string>();
            MemberNames = new Dictionary<string, string>();
            Admins = new List<string>();
            Unsubscribed = new HashSet<string>();
        }

        public string Id { get; set; }
        public ConvKind Kind { get; set; }
        /// Loaded messages currently shown.
        public ObservableCollection<ChatMessage> Messages { get; private set; }
        /// Older history not shown yet (oldest first); revealed a page at a time.
        public List<ChatMessage> Older { get; private set; }
        public List<string> Members { get; set; }
        public Dictionary<string, string> MemberNames { get; set; }
        public List<string> Admins { get; set; }
        public HashSet<string> Unsubscribed { get; set; }
        public bool HistoryLoaded { get; set; }
        public DateTime LastActivity { get; set; }
        public DateTime TypingUntil { get; set; }

        public Peer Peer
        {
            get { return peer; }
            set
            {
                if (peer != null) peer.PropertyChanged -= OnPeerChanged;
                peer = value;
                if (peer != null) peer.PropertyChanged += OnPeerChanged;
                Touch();
            }
        }

        void OnPeerChanged(object s, PropertyChangedEventArgs e) { Touch(); }

        public void Touch()
        {
            Raise("Title", "Subtitle", "HeaderSubtitle", "Initials", "StatusColor", "IsOnline", "ComposerHint",
                  "CanPost", "ShowReadOnly", "ReadOnlyText", "AvatarPath", "HasPhoto", "CanPin", "ListSubtitle", "CanSendFiles", "HeaderMain", "HeaderIp", "HasHeaderIp", "HeaderIpSep", "HeaderVersion");
        }

        public string AvatarPath { get { return Kind == ConvKind.Person && peer != null ? peer.AvatarPath : null; } }
        public bool HasPhoto { get { return !string.IsNullOrEmpty(AvatarPath); } }

        // ---- pinned messages (oldest first); the bar shows the newest and cycles on click
        readonly List<PinInfo> pins = new List<PinInfo>();
        int pinIndex;
        public List<PinInfo> Pins { get { return pins; } }
        public bool HasPin { get { return pins.Count > 0; } }
        public PinInfo CurrentPin { get { return pins.Count == 0 ? null : pins[pins.Count - 1 - Math.Min(pinIndex, pins.Count - 1)]; } }
        public string PinTitle { get { return pins.Count <= 1 ? "Pinned message" : "Pinned message " + (pins.Count - pinIndex) + " of " + pins.Count; } }
        public string PinText { get { var p = CurrentPin; return p == null ? "" : p.Text; } }
        public void NextPin() { if (pins.Count > 0) { pinIndex = (pinIndex + 1) % pins.Count; RaisePins(); } }
        public void RaisePins()
        {
            if (pinIndex >= pins.Count) pinIndex = 0;
            Raise("HasPin", "PinTitle", "PinText");
        }
        public bool CanPin { get { return Kind != ConvKind.Everyone && (Kind != ConvKind.Channel || isAdmin); } }
        public bool IsPerson { get { return Kind == ConvKind.Person; } }

        bool mentionUnread;
        /// Someone @mentioned me in an unread message here.
        public bool MentionUnread { get { return mentionUnread; } set { if (Set(ref mentionUnread, value)) Raise("UnreadText"); } }

        public string GroupName { get { return groupName; } set { if (Set(ref groupName, value ?? "")) Touch(); } }
        public string Audience { get { return audience; } set { if (Set(ref audience, value == "list" ? "list" : "all")) Touch(); } }
        public bool IsAdmin { get { return isAdmin; } set { if (Set(ref isAdmin, value)) Touch(); } }
        public bool Closed { get { return closed; } set { if (Set(ref closed, value)) Touch(); } }
        public int OnlineCount { get { return onlineCount; } set { if (Set(ref onlineCount, value)) Raise("Subtitle"); } }
        public int OnlineMembers { get { return onlineMembers; } set { if (Set(ref onlineMembers, value)) Raise("Subtitle"); } }
        public string MemberSummary { get { return memberSummary; } set { if (Set(ref memberSummary, value ?? "")) Raise("HeaderSubtitle", "Subtitle"); } }
        public int Unread
        {
            get { return unread; }
            set
            {
                if (!Set(ref unread, Math.Max(0, value))) return;
                if (unread == 0) MentionUnread = false;
                Raise("HasUnread", "UnreadText");
            }
        }
        public bool HasUnread { get { return unread > 0; } }
        public string UnreadText { get { return (mentionUnread ? "@ " : "") + (unread > 99 ? "99+" : unread.ToString()); } }
        public string Typing { get { return typing; } set { if (Set(ref typing, value)) Raise("Subtitle", "HasTyping", "ListSubtitle"); } }
        public bool HasTyping { get { return typing != null; } }
        public int OlderCount { get { return olderCount; } set { if (Set(ref olderCount, value)) Raise("HasOlder", "OlderText"); } }
        public bool HasOlder { get { return olderCount > 0; } }
        public string OlderText { get { return "Show earlier messages (" + olderCount + " more)"; } }

        public bool IsGroup { get { return Kind == ConvKind.Group; } }
        public bool IsChannel { get { return Kind == ConvKind.Channel; } }
        public bool IsSaved { get { return Kind == ConvKind.Saved; } }
        public bool CanPost { get { return !blocked && (Kind != ConvKind.Channel || (isAdmin && !closed)); } }
        public bool ShowReadOnly { get { return !CanPost; } }
        public string ReadOnlyText
        {
            get
            {
                if (blocked) return "You blocked " + Title + ". Unblock them to send messages.";
                return closed ? "This channel has been closed." : "Only the channel's admins can post here.";
            }
        }
        public bool CanSendFiles { get { return !blocked && (Kind == ConvKind.Person || Kind == ConvKind.Saved); } }

        // ---- chat list: last message, pinned and blocked
        string preview;
        bool pinned, blocked;
        /// Short start of the last message ("You: see you at 2"), shown under the name in the chat list.
        public string Preview { get { return preview; } set { if (Set(ref preview, value)) Raise("ListSubtitle"); } }
        public bool IsPinned { get { return pinned; } set { if (Set(ref pinned, value)) Raise("IsPinned"); } }
        /// Position among pinned chats (0 = top).
        public int PinRank { get; set; }
        public bool IsBlocked
        {
            get { return blocked; }
            set { if (Set(ref blocked, value)) Raise("CanPost", "ShowReadOnly", "ReadOnlyText", "CanSendFiles", "ListSubtitle", "IsBlocked"); }
        }
        public string ListSubtitle
        {
            get
            {
                if (typing != null) return typing;
                if (blocked) return "Blocked";
                return string.IsNullOrEmpty(preview) ? Subtitle : preview;
            }
        }

        public string Title
        {
            get
            {
                switch (Kind)
                {
                    case ConvKind.Person: return peer != null ? peer.Name : "";
                    case ConvKind.Saved: return "Saved messages";
                    case ConvKind.Everyone: return "Everyone";
                    default: return groupName;
                }
            }
        }

        public string Subtitle
        {
            get
            {
                if (typing != null) return typing;
                switch (Kind)
                {
                    case ConvKind.Person: return peer != null ? peer.Subtitle : "";
                    case ConvKind.Group: return Members.Count + " members · " + onlineMembers + " online";
                    case ConvKind.Channel:
                        if (closed) return "Channel · closed";
                        if (!isAdmin) return "Channel";
                        return "Your channel · " + (audience == "all" ? "everyone" : (Members.Count - 1) + " people");
                    case ConvKind.Saved: return "Notes and saved messages";
                    default: return onlineCount == 1 ? "1 person online" : onlineCount + " people online";
                }
            }
        }

        /// The header line split up, so the IP address can be a link: main part, then IP, then version.
        public string HeaderMain
        {
            get
            {
                if (Kind != ConvKind.Person) return HeaderSubtitle;
                if (peer == null) return "";
                return peer.Host.Length > 0 ? peer.Subtitle + " · " + peer.Host : peer.Subtitle;
            }
        }
        public string HeaderIp { get { return Kind == ConvKind.Person && peer != null && peer.Online && peer.Address != null ? peer.Address.ToString() : null; } }
        public bool HasHeaderIp { get { return HeaderIp != null; } }
        public string HeaderIpSep { get { return HeaderIp != null ? " · " : ""; } }
        public string HeaderVersion
        {
            get
            {
                if (Kind != ConvKind.Person || peer == null || !peer.Online) return "";
                return " · " + (peer.Version != null ? "v" + peer.Version : "version 1.6 or older");
            }
        }

        public string HeaderSubtitle
        {
            get
            {
                switch (Kind)
                {
                    case ConvKind.Person:
                        if (peer == null) return "";
                        var parts = new List<string> { peer.Subtitle };
                        if (peer.Host.Length > 0) parts.Add(peer.Host);
                        if (peer.Online && peer.Address != null) parts.Add(peer.Address.ToString());
                        if (peer.Online) parts.Add(peer.Version != null ? "v" + peer.Version : "version 1.6 or older");
                        return string.Join(" · ", parts);
                    case ConvKind.Group:
                    case ConvKind.Channel:
                        return memberSummary;
                    case ConvKind.Saved: return "Only you can see this. Save messages here or write notes to yourself.";
                    default: return "Messages here go to everyone who is online right now";
                }
            }
        }

        public string ComposerHint
        {
            get
            {
                switch (Kind)
                {
                    case ConvKind.Everyone: return "Message everyone online";
                    case ConvKind.Saved: return "Write a note to yourself";
                    case ConvKind.Channel: return "Post to " + Title;
                    default: return "Message " + Title;
                }
            }
        }

        public string Initials { get { return Kind == ConvKind.Person ? (peer != null ? peer.Initials : "?") : Util.Initials(groupName); } }

        public string AvatarColor
        {
            get
            {
                switch (Kind)
                {
                    case ConvKind.Person: return peer != null ? peer.AvatarColor : "#9AA0A6";
                    case ConvKind.Everyone: return "#F58220";
                    case ConvKind.Saved: return "#2C3E50";
                    default: return Util.AvatarColor(Id);
                }
            }
        }

        public bool ShowGlyph { get { return Kind == ConvKind.Everyone || Kind == ConvKind.Saved || Kind == ConvKind.Channel; } }
        /// Icon name for the Mac app's vector icons.
        public string GlyphKind { get { return Kind == ConvKind.Everyone ? "globe" : Kind == ConvKind.Saved ? "star" : "megaphone"; } }
        public bool ShowInitials { get { return !ShowGlyph; } }

        public string Glyph
        {
            get
            {
                switch (Kind)
                {
                    case ConvKind.Everyone: return "";  // globe
                    case ConvKind.Saved: return "";     // star
                    default: return "";                 // megaphone
                }
            }
        }

        public bool ShowStatus { get { return Kind == ConvKind.Person; } }
        public string StatusColor { get { return peer != null ? peer.StatusColor : "#9AA0A6"; } }
        public bool IsOnline { get { return Kind != ConvKind.Person || (peer != null && peer.Online); } }
    }

    public class ChatMessage : Bindable
    {
        string state, fileState, localPath, error, speedText = "";
        double progress;
        bool showDay, highlight;

        public string Id { get; set; }
        public string ConvId { get; set; }
        public string Kind { get; set; }          // text | file | system
        public string FromId { get; set; }
        public string FromName { get; set; }
        public string Text { get; set; }
        public DateTime Time { get; set; }
        public bool Mine { get; set; }
        public bool ShowSender { get; set; }
        /// For saved copies: where the message came from, e.g. "Priya Raman · Office move".
        public string Origin { get; set; }

        // file transfer
        public string XferId { get; set; }
        public string FileName { get; set; }
        long fileSize;
        public long FileSize { get { return fileSize; } set { if (Set(ref fileSize, value)) Raise("FileSizeText"); } }
        /// Sent folders are zipped first; this is the temporary zip (not saved).
        public string UploadPath { get; set; }
        public bool IsFolder { get; set; }
        /// Incoming file that's being accepted automatically (not saved).
        public bool AutoAccepting { get; set; }
        public string FileTitle
        {
            get
            {
                var n = FileName ?? "";
                return IsFolder && n.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
            }
        }
        public string FileGlyph { get { return IsFolder ? "" : ""; } }
        /// Icon names used by the Mac app's vector icons.
        public string FileIconKind { get { return IsFolder ? "folder" : "file"; } }

        // replies, forwards, mentions
        public string ReplyId { get; set; }
        public string ReplyName { get; set; }
        public string ReplyText { get; set; }
        public bool HasReply { get { return !string.IsNullOrEmpty(ReplyId); } }
        public bool ReplyRtl { get { return Util.IsRtl(ReplyText); } }
        public string Forwarded { get; set; }
        public bool HasForward { get { return !string.IsNullOrEmpty(Forwarded); } }
        public string ForwardLine { get { return "Forwarded from " + Forwarded; } }
        public bool MentionsMe { get; set; }

        // read receipts
        /// Incoming: we've told the sender we saw it.
        public bool SeenSent { get; set; }
        readonly List<string> seenIds = new List<string>();
        readonly List<string> seenNames = new List<string>();
        public List<string> SeenIds { get { return seenIds; } }
        public List<string> SeenNames { get { return seenNames; } }
        public bool AddSeen(string id, string name)
        {
            if (seenIds.Contains(id)) return false;
            seenIds.Add(id);
            seenNames.Add(name ?? "");
            Raise("Footer", "SeenTip");
            return true;
        }
        public string SeenTip { get { return seenNames.Count == 0 ? null : "Seen by " + string.Join(", ", seenNames); } }
        public string PeerId { get; set; }
        public string PeerName { get; set; }
        public DateTime TransferStarted { get; set; }

        // screen sharing
        public string ScreenId { get; set; }
        /// Which screen, e.g. "Screen 1 · 1920 × 1080".
        public string ScreenInfo { get; set; }
        bool screenLive;
        string screenViewers;
        /// The share is still running (not saved: shares never survive a restart).
        public bool ScreenLive { get { return screenLive; } set { if (Set(ref screenLive, value)) Raise("ScreenTitle", "ScreenStatus", "CanWatch", "CanStopShare"); } }
        /// Sharer only: who is watching right now.
        public string ScreenViewers { get { return screenViewers; } set { if (Set(ref screenViewers, value)) Raise("ScreenStatus"); } }
        public string ScreenTitle
        {
            get
            {
                if (Mine) return screenLive ? "You’re sharing your screen" : "You shared your screen";
                return FromName + (screenLive ? " is sharing their screen" : " shared their screen");
            }
        }
        public string ScreenStatus
        {
            get
            {
                if (!screenLive) return "Ended";
                if (Mine) return string.IsNullOrEmpty(screenViewers) ? "No one is watching yet" : screenViewers;
                return string.IsNullOrEmpty(ScreenInfo) ? "Live" : "Live · " + ScreenInfo;
            }
        }
        public bool CanWatch { get { return !Mine && screenLive; } }
        public bool CanStopShare { get { return Mine && screenLive; } }

        public ChatMessage() { Kind = "text"; }

        public string State { get { return state; } set { if (Set(ref state, value)) Raise("Footer", "IsFailed"); } }
        public string FileState
        {
            get { return fileState; }
            set { if (Set(ref fileState, value)) Raise("FileStatus", "FileStatusSep", "CanAccept", "CanCancel", "CanOpen", "ShowProgress", "HasActions", "ShowThumb"); }
        }
        public double Progress { get { return progress; } set { if (Set(ref progress, value)) Raise("FileStatus"); } }
        public string SpeedText { get { return speedText; } set { if (Set(ref speedText, value ?? "")) Raise("FileStatus"); } }
        public string LocalPath { get { return localPath; } set { if (Set(ref localPath, value)) Raise("CanOpen", "HasActions", "ShowThumb"); } }
        public string Error { get { return error; } set { if (Set(ref error, value)) Raise("FileStatus", "FileStatusSep"); } }
        public bool ShowDay { get { return showDay; } set { Set(ref showDay, value); } }
        public bool Highlight { get { return highlight; } set { Set(ref highlight, value); } }
        bool selected;
        /// Ticked in multi-select mode.
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
        bool copied;
        /// Briefly true after the copy button is clicked (shows a check mark).
        public bool Copied { get { return copied; } set { if (Set(ref copied, value)) Raise("CopyGlyph", "CopyTip", "CopyIconKind"); } }
        public string CopyIconKind { get { return copied ? "check" : "copy"; } }
        public string CopyGlyph { get { return copied ? "" : ""; } }
        public string CopyTip { get { return copied ? "Copied" : "Copy message"; } }

        public bool IsText { get { return Kind == "text"; } }
        public bool IsFile { get { return Kind == "file"; } }
        public bool IsSystem { get { return Kind == "system"; } }
        public bool IsScreen { get { return Kind == "screen"; } }
        /// Deleted for everyone by its sender: only a placeholder remains.
        public bool IsDeleted { get { return Kind == "deleted"; } }
        public string DeletedText { get { return Mine ? "You deleted this message" : "This message was deleted"; } }
        /// Text messages with emoji in them (the Windows app draws those in colour).
        public bool HasEmoji { get { return Kind == "text" && Emoji.Contains(Text); } }
        public bool IsPlainText { get { return Kind == "text" && !HasEmoji; } }
        public bool IsBubble { get { return Kind != "system"; } }
        public bool AccentBubble { get { return Mine && Kind == "text"; } }
        public bool IsRtl { get { return Util.IsRtl(Text); } }
        public bool IsImage { get { return Kind == "file" && Util.MediaKind(FileName) == "photo"; } }
        public bool ShowThumb { get { return IsImage && fileState == "done" && !string.IsNullOrEmpty(localPath); } }
        public string SenderColor { get { return Util.AvatarColor(FromId); } }
        public string SenderLine { get { return string.IsNullOrEmpty(Origin) ? FromName : Origin; } }
        public string TimeText { get { return Util.FormatTime(Time); } }
        public string DayText { get { return Util.FormatDay(Time); } }

        public string StateLabel
        {
            get
            {
                switch (state)
                {
                    case "sending": return "Sending…";
                    case "delivered": return "Delivered";
                    case "queued": return "Waiting · delivers when they're online";
                    case "partial": return "Delivered · some still waiting";
                    case "nobody": return "No one was online";
                    case "failed": return "Not delivered";
                    default: return "Sent";
                }
            }
        }

        public string Footer
        {
            get
            {
                if (!(Mine && Kind == "text" && state != null)) return TimeText;
                var label = StateLabel;
                if (seenIds.Count > 0) label = seenIds.Count == 1 && seenIds[0] == ConvId ? "Seen" : "Seen by " + seenIds.Count;
                return TimeText + "  ·  " + label;
            }
        }
        public bool IsFailed { get { return Mine && (state == "failed" || state == "nobody"); } }
        public string FileSizeText { get { return Util.FormatSize(FileSize); } }

        public string FileStatus
        {
            get
            {
                switch (fileState)
                {
                    case "offered": return Mine ? "" : "Wants to send you this";
                    case "waiting": return "Waiting for " + PeerName + " to accept";
                    case "accepted": return "Starting…";
                    case "preparing": return "Preparing folder…";
                    case "transferring": return progress.ToString("0") + "%" + (speedText.Length > 0 ? " · " + speedText : "");
                    case "done": return Mine ? (string.IsNullOrEmpty(PeerName) ? "" : "Sent") : "Saved";
                    case "declined": return Mine ? PeerName + " declined" : "Declined";
                    case "cancelled": return string.IsNullOrEmpty(error) ? "Cancelled" : error;
                    case "failed": return string.IsNullOrEmpty(error) ? "Failed" : "Failed: " + error;
                    case "expired": return "No longer available";
                    default: return "";
                }
            }
        }

        public string FileStatusSep { get { return FileStatus.Length > 0 ? "  ·  " : ""; } }
        public bool CanAccept { get { return !Mine && fileState == "offered"; } }
        public bool CanCancel { get { return fileState == "preparing" || fileState == "waiting" || fileState == "accepted" || fileState == "transferring"; } }
        public bool CanOpen { get { return fileState == "done" && !string.IsNullOrEmpty(localPath); } }
        public bool ShowProgress { get { return fileState == "transferring" || fileState == "accepted"; } }
        public bool HasActions { get { return CanAccept || CanCancel || CanOpen; } }

        public Dictionary<string, object> ToDict()
        {
            var d = new Dictionary<string, object>
            {
                { "id", Id }, { "kind", Kind }, { "from", FromId ?? "" }, { "fromName", FromName ?? "" },
                { "ts", Util.UnixMs(Time.ToUniversalTime()) }, { "mine", Mine }
            };
            if (Text != null) d["text"] = Text;
            if (state != null) d["state"] = state;
            if (!string.IsNullOrEmpty(Origin)) d["origin"] = Origin;
            if (HasReply) d["reply"] = new Dictionary<string, object> { { "id", ReplyId }, { "name", ReplyName ?? "" }, { "text", ReplyText ?? "" } };
            if (HasForward) d["fwd"] = Forwarded;
            if (MentionsMe) d["mention"] = true;
            if (IsFolder) d["folder"] = true;
            if (SeenSent) d["ss"] = true;
            if (seenIds.Count > 0) { d["seenIds"] = seenIds.ToList(); d["seenNames"] = seenNames.ToList(); }
            if (Kind == "screen") { d["sid"] = ScreenId ?? ""; d["info"] = ScreenInfo ?? ""; }
            if (Kind == "file")
            {
                d["xfer"] = XferId ?? ""; d["file"] = FileName; d["size"] = FileSize;
                d["peer"] = PeerId ?? ""; d["peerName"] = PeerName ?? "";
                d["fstate"] = fileState; d["path"] = localPath ?? ""; d["err"] = error ?? "";
            }
            return d;
        }

        public static ChatMessage FromDict(Dictionary<string, object> d)
        {
            var id = Json.Str(d, "id");
            if (id == null) return null;
            var m = new ChatMessage
            {
                Id = id,
                Kind = Json.Str(d, "kind") ?? "text",
                FromId = Json.Str(d, "from") ?? "",
                FromName = Json.Str(d, "fromName") ?? "",
                Text = Json.Str(d, "text"),
                Time = Util.FromUnixMs(Json.Long(d, "ts", 0)).ToLocalTime(),
                Mine = Json.Bool(d, "mine"),
                Origin = Json.Str(d, "origin"),
                Forwarded = Json.Str(d, "fwd"),
                MentionsMe = Json.Bool(d, "mention"),
                IsFolder = Json.Bool(d, "folder"),
                SeenSent = Json.Bool(d, "ss"),
            };
            var reply = Json.Obj(d, "reply");
            if (reply != null)
            {
                m.ReplyId = Json.Str(reply, "id");
                m.ReplyName = Json.Str(reply, "name");
                m.ReplyText = Json.Str(reply, "text");
            }
            var ids = Json.List(d, "seenIds");
            var names = Json.List(d, "seenNames");
            if (ids != null)
                for (int i = 0; i < ids.Count; i++)
                    m.AddSeen(Convert.ToString(ids[i]), names != null && i < names.Count ? Convert.ToString(names[i]) : "");
            m.state = Json.Str(d, "state");
            if (m.Kind == "screen") { m.ScreenId = Json.Str(d, "sid"); m.ScreenInfo = Json.Str(d, "info"); }
            if (m.Kind == "file")
            {
                m.XferId = Json.Str(d, "xfer");
                m.FileName = Json.Str(d, "file") ?? "file";
                m.FileSize = Json.Long(d, "size", 0);
                m.PeerId = Json.Str(d, "peer");
                m.PeerName = Json.Str(d, "peerName") ?? "";
                m.fileState = Json.Str(d, "fstate");
                var p = Json.Str(d, "path");
                m.localPath = string.IsNullOrEmpty(p) ? null : p;
                var e = Json.Str(d, "err");
                m.error = string.IsNullOrEmpty(e) ? null : e;
                if (m.fileState == "done") m.progress = 100;
            }
            return m;
        }
    }

    public class PinInfo
    {
        public string MsgId;
        public string Text;
        public string By;
        public long Time;
    }

    public class SearchHit
    {
        public Conversation Conv { get; set; }
        public ChatMessage Msg { get; set; }
        public string Snippet { get; set; }
        public string TimeText { get { return Util.FormatTime(Msg.Time); } }
        public bool IsRtl { get { return Util.IsRtl(Snippet); } }
    }

    public class MediaItem
    {
        public Conversation Conv { get; set; }
        public ChatMessage Msg { get; set; }
        public string Kind { get; set; }      // photo | video | audio | doc | link
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public string Path { get; set; }
        public string Url { get; set; }
        public DateTime Time { get; set; }
        public bool IsPhoto { get { return Kind == "photo"; } }
        /// Icon name for the Mac app's vector icons.
        public string IconKind
        {
            get
            {
                switch (Kind)
                {
                    case "photo": return "image";
                    case "video": return "video";
                    case "audio": return "music";
                    case "link": return "link";
                    default: return "file";
                }
            }
        }
        public string ThumbPath { get { return IsPhoto ? Path : null; } }
        public string TimeText { get { return Util.FormatTime(Time); } }
        public string Glyph
        {
            get
            {
                switch (Kind)
                {
                    case "photo": return "";
                    case "video": return "";
                    case "audio": return "";
                    case "link": return "";
                    default: return "";
                }
            }
        }
    }
}
