using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;

namespace Hallway
{
    /// Message text whose emoji are drawn a bit larger than the letters, and whose links can be clicked.
    public static class BigEmoji
    {
        public static readonly AttachedProperty<string> TextProperty =
            AvaloniaProperty.RegisterAttached<SelectableTextBlock, string>("Text", typeof(BigEmoji));
        public static string GetText(SelectableTextBlock b) { return b.GetValue(TextProperty); }
        public static void SetText(SelectableTextBlock b, string v) { b.SetValue(TextProperty, v); }

        static BigEmoji()
        {
            TextProperty.Changed.AddClassHandler<SelectableTextBlock>((b, e) => Fill(b));
            TextBlock.FontSizeProperty.Changed.AddClassHandler<SelectableTextBlock>((b, e) => { if (Emoji.Contains(GetText(b))) Fill(b); });
        }

        /// Opens a link that was clicked in a message.
        public static Action<string> OpenLink;

        static readonly AttachedProperty<bool> HasLinksProperty = AvaloniaProperty.RegisterAttached<SelectableTextBlock, bool>("HasLinks", typeof(BigEmoji));
        static readonly Cursor Hand = new Cursor(StandardCursorType.Hand);

        /// The link at this place, or null.
        internal static string LinkAt(SelectableTextBlock b, Point p)
        {
            var hit = b.TextLayout.HitTestPoint(new Point(p.X - b.Padding.Left, p.Y - b.Padding.Top));
            if (!hit.IsInside) return null;
            int at = 0;
            foreach (var part in Util.SplitLinks(GetText(b)))
            {
                if (hit.TextPosition >= at && hit.TextPosition < at + part.Key.Length) return part.Value ? part.Key : null;
                at += part.Key.Length;
            }
            return null;
        }

        static void HandleLinks(SelectableTextBlock b)
        {
            if (b.GetValue(HasLinksProperty)) return;
            b.SetValue(HasLinksProperty, true);
            string pressed = null;
            Point at = default;
            // On the way down, so a click that selects messages (handled by the list) doesn't count.
            b.AddHandler(InputElement.PointerPressedEvent, (s, e) =>
            {
                at = e.GetPosition(b);
                pressed = e.GetCurrentPoint(b).Properties.IsLeftButtonPressed ? LinkAt(b, at) : null;
            }, RoutingStrategies.Tunnel);
            b.AddHandler(InputElement.PointerReleasedEvent, (s, e) =>
            {
                var link = pressed;
                pressed = null;
                // Not looked up again here: pressing changed the selection, and the text's layout is empty until it's redone.
                var moved = e.GetPosition(b) - at;
                if (link != null && string.IsNullOrEmpty(b.SelectedText) && Math.Abs(moved.X) < 5 && Math.Abs(moved.Y) < 5) OpenLink?.Invoke(link);
            }, RoutingStrategies.Bubble, true);
            b.PointerMoved += (s, e) =>
            {
                if (!b.IsMeasureValid) return;
                if (LinkAt(b, e.GetPosition(b)) != null) b.Cursor = Hand; else b.ClearValue(InputElement.CursorProperty);
            };
        }

        static void Fill(SelectableTextBlock b)
        {
            var text = GetText(b);
            b.Inlines?.Clear();
            bool links = Util.HasLink(text);
            if (!links && !Emoji.Contains(text)) { b.Text = text; return; }
            b.Text = null;
            if (links) HandleLinks(b);
            foreach (var piece in Util.SplitLinks(text))
            {
                if (!piece.Value) { AddText(b, piece.Key); continue; }
                var link = new Avalonia.Controls.Documents.Run(piece.Key) { TextDecorations = TextDecorations.Underline };
                if (!(b.DataContext is ChatMessage m && m.AccentBubble)) link.Bind(Avalonia.Controls.Documents.TextElement.ForegroundProperty, b.GetResourceObservable("Accent"));
                b.Inlines.Add(link);
            }
        }

        static void AddText(SelectableTextBlock b, string text)
        {
            foreach (var part in Emoji.Split(text))
            {
                var run = new Avalonia.Controls.Documents.Run(part.Key);
                if (part.Value) run.FontSize = b.FontSize * 1.3;
                b.Inlines.Add(run);
            }
        }
    }

    /// A heading in the chat list ("Online · 5").
    public sealed class ListSection : Bindable
    {
        string text;
        public string Text { get { return text; } set { Set(ref text, value); } }
    }

    public partial class MainWindow : Window
    {
        readonly ChatService svc;
        readonly bool demo;
        readonly ObservableCollection<object> visible = new ObservableCollection<object>(); // chats, with a ListSection above each group
        readonly Dictionary<Conversation, string> drafts = new Dictionary<Conversation, string>();
        readonly Dictionary<string, string> mentionIds = new Dictionary<string, string>();
        readonly List<ChatMessage> selected = new List<ChatMessage>();
        DispatcherTimer searchTimer, chatSearchTimer, mediaTimer, highlightTimer, toastTimer;
        RadioButton[] kindChips;
        Conversation current;
        ChatMessage highlighted, replyTo;
        List<SearchHit> chatHits = new List<SearchHit>();
        int chatHitIndex = -1, mentionStart = -1;
        bool quitting, suppressSelection, restoringDraft, selectMode;

        public MainWindow() : this(null, false) { }

        public MainWindow(ChatService svc, bool demo = false)
        {
            this.svc = svc;
            this.demo = demo;
            InitializeComponent();
            if (svc == null) return;

            try { LogoImage.Source = new Bitmap(App.Res("logo-512.png")); } catch { }
            if (!Platform.IsMac) try { Icon = new WindowIcon(App.Res("logo-512.png")); } catch { }
            kindChips = new[] { KindAll, KindPhoto, KindVideo, KindDoc, KindAudio, KindLink };
            searchTimer = Timer(250, RunGlobalSearch);
            chatSearchTimer = Timer(250, RunChatSearch);
            mediaTimer = Timer(200, RefreshMedia);
            highlightTimer = Timer(2600, () => { if (highlighted != null) highlighted.Highlight = false; highlighted = null; });
            toastTimer = Timer(1800, () => Toast.IsVisible = false);

            // ---- sidebar
            ConvList.ItemsSource = visible;
            ConvList.ContainerPrepared += (s, e) =>
            {
                bool chat = e.Index < visible.Count && visible[e.Index] is Conversation;
                e.Container.IsEnabled = chat; // headings can't be clicked or reached with the arrow keys
                e.Container.Focusable = chat;
            };
            ConvList.ContextRequested += OnConvListMenu;
            IpLink.Click += (s, e) => { var ip = current?.HeaderIp; if (ip != null) Platform.OpenShares(ip); };
            ConvList.SelectionChanged += (s, e) =>
            {
                if (suppressSelection) return;
                if (ConvList.SelectedItem is Conversation c && c != current) Open(c);
            };
            SearchBox.TextChanged += (s, e) => { AutoDirection(SearchBox); RefreshList(); searchTimer.Stop(); searchTimer.Start(); };
            SearchBox.AddHandler(KeyDownEvent, OnSearchKey, RoutingStrategies.Tunnel);
            HitList.SelectionChanged += (s, e) =>
            {
                if (HitList.SelectedItem is SearchHit h)
                {
                    Open(h.Conv);
                    JumpTo(h.Msg);
                    Dispatcher.UIThread.Post(() => HitList.SelectedItem = null);
                }
            };
            ShowOffline.IsCheckedChanged += (s, e) => RefreshList();
            MeButton.Click += (s, e) => ShowStatusMenu();
            SettingsButton.Click += (s, e) => OpenSettings();
            NewButton.Click += (s, e) => ShowNewMenu();
            MediaAllButton.Click += (s, e) => ShowMedia(true);

            // ---- chat
            SendButton.Click += (s, e) => SendComposer();
            AttachButton.Click += (s, e) => ShowAttachMenu();
            Composer.AddHandler(KeyDownEvent, OnComposerKey, RoutingStrategies.Tunnel);
            Composer.TextChanged += (s, e) =>
            {
                AutoDirection(Composer);
                if (!restoringDraft && current != null && !string.IsNullOrEmpty(Composer.Text)) svc.UserTyping(current);
                if (!restoringDraft) UpdateMentionPopup();
            };
            MsgList.AddHandler(Button.ClickEvent, OnMessageButton);
            MsgList.AddHandler(PointerPressedEvent, OnMessagesPointerPressed, RoutingStrategies.Tunnel);
            MsgList.ContextRequested += OnMessageMenu;
            OlderButton.Click += (s, e) => ShowOlder();
            ConvMenuButton.Click += (s, e) => ShowConvMenu();
            LeaveChannelButton.Click += async (s, e) => { if (current != null) await LeaveChannel(current); };
            BuzzButton.Click += (s, e) => Buzz();
            PinOpenButton.Click += (s, e) => OpenPin();
            UnpinButton.Click += (s, e) =>
            {
                var pin = current?.CurrentPin;
                if (pin != null) svc.SetPin(current, pin.MsgId, pin.Text, false);
            };
            ReplyCancel.Click += (s, e) => { if (editing != null) CancelEdit(); else ClearReply(); };
            MentionList.SelectionChanged += (s, e) =>
            {
                // Mouse click picks a person; arrow keys only move the highlight.
                if (MentionList.SelectedItem is Peer p && mentionPicking) InsertMention(p);
            };
            MentionList.AddHandler(PointerPressedEvent, (s, e) => mentionPicking = true, RoutingStrategies.Tunnel);

            ChatPane.AddHandler(DragDrop.DragEnterEvent, OnDragOver);
            ChatPane.AddHandler(DragDrop.DragOverEvent, OnDragOver);
            ChatPane.AddHandler(DragDrop.DragLeaveEvent, (s, e) => HideDropOverlay());
            AddHandler(PointerMovedEvent, (s, e) => { if (DropOverlay.IsVisible) HideDropOverlay(); }, RoutingStrategies.Tunnel);
            ChatPane.AddHandler(DragDrop.DropEvent, OnDrop);

            // ---- per-chat search
            ChatSearchButton.Click += (s, e) => OpenChatSearch();
            ChatSearchClose.Click += (s, e) => CloseChatSearch(true);
            ChatSearchPrev.Click += (s, e) => StepChatHit(-1);
            ChatSearchNext.Click += (s, e) => StepChatHit(1);
            ChatSearchBox.TextChanged += (s, e) => { AutoDirection(ChatSearchBox); chatSearchTimer.Stop(); chatSearchTimer.Start(); };
            ChatSearchBox.AddHandler(KeyDownEvent, (s, e) =>
            {
                if (e.Key == Key.Escape) { CloseChatSearch(true); e.Handled = true; }
                else if (e.Key == Key.Enter || e.Key == Key.Up || e.Key == Key.Down)
                {
                    if (chatSearchTimer.IsEnabled) RunChatSearch();
                    else StepChatHit(e.Key == Key.Down || (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Shift)) ? 1 : -1);
                    e.Handled = true;
                }
            }, RoutingStrategies.Tunnel);

            // ---- multi-select
            SelCancel.Click += (s, e) => ExitSelect();
            SelCopy.Click += async (s, e) => await CopySelected();
            SelForward.Click += async (s, e) => await ForwardSelected();
            SelSave.Click += (s, e) => SaveSelected();
            SelDelete.Click += async (s, e) => await DeleteSelected();

            // ---- media browser
            MediaButton.Click += (s, e) => ShowMedia(false);
            MediaClose.Click += (s, e) => MediaPanel.IsVisible = false;
            ScopeThis.IsCheckedChanged += (s, e) => { if (ScopeThis.IsChecked == true) RefreshMedia(); };
            ScopeAll.IsCheckedChanged += (s, e) => { if (ScopeAll.IsChecked == true) RefreshMedia(); };
            foreach (var chip in kindChips) chip.IsCheckedChanged += (s, e) => { if (((RadioButton)s).IsChecked == true) RefreshMedia(); };
            MediaSearch.TextChanged += (s, e) => { AutoDirection(MediaSearch); mediaTimer.Stop(); mediaTimer.Start(); };
            MediaList.SelectionChanged += (s, e) => OpenMediaSelection(MediaList);
            PhotoGrid.SelectionChanged += (s, e) => OpenMediaSelection(PhotoGrid);
            MediaList.ContextRequested += OnMediaMenu;
            PhotoGrid.ContextRequested += OnMediaMenu;

            // ---- service & window
            svc.Conversations.CollectionChanged += (s, e) => RefreshList();
            svc.ProfileChanged += UpdateMe;
            svc.PeersChanged += () => { RefreshList(); UpdateEmptyHint(); };
            svc.ActivityChanged += RefreshList;
            svc.Notify += OnNotify;
            svc.Buzzed += OnBuzzed;
            InitScreenShare();
            InitNetBanner();
            InitUpdates();
            InitEmoji();
            InitGifs();
            InitLinks();
            BigEmoji.OpenLink = OpenLink;
            InitSocial();
            if (svc.Settings.WindowWidth >= 780 && svc.Settings.WindowHeight >= 500)
            {
                Width = svc.Settings.WindowWidth;
                Height = svc.Settings.WindowHeight;
            }
            Activated += (s, e) =>
            {
                svc.AppActive = true;
                if (current != null) { current.Unread = 0; svc.MarkRead(current); }
                UpdateUnreadBadge();
            };
            Deactivated += (s, e) => { svc.AppActive = false; CloseMention(); };
            Closing += OnClosing;
            AddHandler(KeyDownEvent, OnWindowKey, RoutingStrategies.Tunnel);

            RefreshList();
            UpdateMe();
            UpdateEmptyHint();
        }

        bool mentionPicking;

        DispatcherTimer Timer(int ms, Action tick)
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); tick(); };
            return t;
        }

        static void AutoDirection(TextBox box)
        {
            var dir = Util.IsRtl(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            if (box.FlowDirection != dir) box.FlowDirection = dir;
        }

        static bool CommandKey(KeyModifiers m) => m.HasFlag(KeyModifiers.Meta) || m.HasFlag(KeyModifiers.Control);

        void OnWindowKey(object s, KeyEventArgs e)
        {
            if (selectMode && e.Key == Key.Escape) { ExitSelect(); e.Handled = true; return; }
            if (e.Key == Key.F && CommandKey(e.KeyModifiers) && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                if (current != null) OpenChatSearch(); else FocusGlobalSearch();
                e.Handled = true;
            }
            else if ((e.Key == Key.K && CommandKey(e.KeyModifiers)) || (e.Key == Key.F && CommandKey(e.KeyModifiers) && e.KeyModifiers.HasFlag(KeyModifiers.Shift)))
            {
                FocusGlobalSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Q && e.KeyModifiers == KeyModifiers.Control && !Platform.IsMac)
            {
                (Application.Current as App)?.Quit();
                e.Handled = true;
            }
            else if (e.Key == Key.OemComma && CommandKey(e.KeyModifiers))
            {
                OpenSettings();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && MediaPanel.IsVisible && !MediaSearch.IsFocused)
            {
                MediaPanel.IsVisible = false;
                e.Handled = true;
            }
        }

        void FocusGlobalSearch()
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        void ShowToast(string text)
        {
            ToastText.Text = text;
            Toast.IsVisible = true;
            toastTimer.Stop();
            toastTimer.Start();
        }

        static T ItemFrom<T>(object source) where T : class
        {
            for (var e = source as StyledElement; e != null; e = e.Parent)
                if (e.DataContext is T t) return t;
            return null;
        }

        // ================================================================ sidebar

        static int Rank(Conversation c)
        {
            switch (c.Kind)
            {
                case ConvKind.Everyone: return 0;
                case ConvKind.Saved: return 1;
                case ConvKind.Channel: return 2;
                case ConvKind.Group: return 3;
                default: return c.IsOnline ? 4 : 5;
            }
        }

        bool Filter(Conversation c, string q)
        {
            if (q.Length > 0)
                return Util.Normalize(c.Title).Contains(q) || (c.Peer != null && Util.Normalize(c.Peer.Host).Contains(q));
            return ShowOffline.IsChecked == true || c.IsOnline || c == current || c.HasUnread;
        }

        readonly Dictionary<string, ListSection> sections = new Dictionary<string, ListSection>();

        void RefreshList()
        {
            var q = Util.Normalize((SearchBox.Text ?? "").Trim());
            var chats = svc.Conversations.Where(c => Filter(c, q)).ToList();
            chats.Sort(ChatService.CompareForList);
            var list = new List<object>();
            foreach (var g in chats.GroupBy(c => c.SectionTitle))
            {
                if (!sections.TryGetValue(g.Key, out var head)) sections[g.Key] = head = new ListSection();
                head.Text = g.Key + " · " + g.Count();
                list.Add(head);
                list.AddRange(g);
            }
            suppressSelection = true;
            try
            {
                for (int i = visible.Count - 1; i >= 0; i--) if (!list.Contains(visible[i])) visible.RemoveAt(i);
                for (int i = 0; i < list.Count; i++)
                {
                    int at = visible.IndexOf(list[i]);
                    if (at == i) continue;
                    if (at >= 0) visible.Move(at, i); else visible.Insert(i, list[i]);
                }
                ConvList.SelectedItem = current != null && visible.Contains(current) ? current : null;
            }
            finally { suppressSelection = false; }
        }

        void RunGlobalSearch()
        {
            var q = (SearchBox.Text ?? "").Trim();
            if (q.Length < 2)
            {
                HitList.ItemsSource = null;
                SideGrid.RowDefinitions[0].Height = new GridLength(1, GridUnitType.Star);
                SideGrid.RowDefinitions[1].Height = new GridLength(0);
                ConvList.MaxHeight = double.PositiveInfinity;
                return;
            }
            var hits = svc.Search(q, null, 200);
            HitList.ItemsSource = hits;
            HitsHeader.Text = hits.Count == 0 ? "No messages found"
                            : hits.Count >= 200 ? "Messages · showing the latest 200" : "Messages · " + hits.Count;
            SideGrid.RowDefinitions[0].Height = GridLength.Auto;
            ConvList.MaxHeight = 220;
            SideGrid.RowDefinitions[1].Height = new GridLength(1, GridUnitType.Star);
        }

        void OnSearchKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape) { SearchBox.Text = ""; RunGlobalSearch(); e.Handled = true; }
            else if (e.Key == Key.Enter)
            {
                if (visible.OfType<Conversation>().FirstOrDefault() is Conversation first) { Open(first); Composer.Focus(); }
                e.Handled = true;
            }
        }

        void UpdateMe()
        {
            var st = svc.Settings;
            MeName.Text = st.Name;
            MeInitials.Text = Util.Initials(st.Name);
            MeAvatar.Fill = new SolidColorBrush(Color.Parse(Util.AvatarColor(st.Id)));
            MeDot.Fill = new SolidColorBrush(Color.Parse(Util.StatusColor(st.Status)));
            MeStatus.Text = string.IsNullOrEmpty(st.Note) ? Util.StatusLabel(st.Status) : Util.StatusLabel(st.Status) + " · " + st.Note;
            var photo = svc.MyAvatarPath;
            Bitmap bmp = null;
            if (photo != null) try { using (var fs = File.OpenRead(photo)) bmp = Bitmap.DecodeToWidth(fs, 96); } catch { }
            MePhoto.Source = bmp;
            MePhotoBox.IsVisible = bmp != null;
            UpdateUnreadBadge();
        }

        void UpdateEmptyHint()
        {
            int n = svc.OnlineCount;
            EmptyHint.Text = n == 0
                ? "No one else is online yet. Colleagues running Pejvak Messenger on this network appear on the left automatically, usually within a second."
                : (n == 1 ? "1 colleague is" : n + " colleagues are") + " online right now. Pick someone on the left, or post to Everyone.";
        }

        // ---------------------------------------------------------------- menus

        static readonly string[] DangerPrefixes = { "Delete", "Remove", "Clear", "Leave", "Close channel", "Block" };

        static MenuItem Item(string header, string icon, Action click)
        {
            bool danger = DangerPrefixes.Any(p => header.StartsWith(p, StringComparison.Ordinal));
            var item = new MenuItem { Header = header };
            if (icon != null)
            {
                var ic = new Hallway.Icon { Kind = icon, Width = 16, Height = 16 };
                if (danger) ic[!Hallway.Icon.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Danger");
                item.Icon = ic;
            }
            if (danger) item[!MenuItem.ForegroundProperty] = new Avalonia.Markup.Xaml.MarkupExtensions.DynamicResourceExtension("Danger");
            item.Click += (s, e) => click();
            return item;
        }

        static void ShowMenu(Control target, bool atPointer, params Control[] items)
        {
            var f = new MenuFlyout();
            foreach (var i in items) f.Items.Add(i);
            f.Placement = atPointer ? PlacementMode.Pointer : PlacementMode.BottomEdgeAlignedLeft;
            f.ShowAt(target, atPointer);
        }

        void ShowStatusMenu()
        {
            var items = new List<Control>();
            foreach (var st in new[] { "available", "away", "busy" })
            {
                var status = st;
                var item = new MenuItem
                {
                    Header = Util.StatusLabel(st),
                    Icon = new Avalonia.Controls.Shapes.Ellipse { Width = 10, Height = 10, Fill = new SolidColorBrush(Color.Parse(Util.StatusColor(st))) },
                    FontWeight = svc.Settings.Status == st ? FontWeight.SemiBold : FontWeight.Normal
                };
                item.Click += (s, e) => svc.SetStatus(status);
                items.Add(item);
            }
            items.Add(new Separator());
            items.Add(Item(string.IsNullOrEmpty(svc.Settings.Note) ? "Set a status message…" : "Change status message…", "edit", async () => await EditNote()));
            if (!string.IsNullOrEmpty(svc.Settings.Note)) items.Add(Item("Clear status message", "clear", () => svc.UpdateProfile(svc.Settings.Name, "")));
            items.Add(new Separator());
            items.Add(Item(svc.MyAvatarPath == null ? "Add a profile photo…" : "Change profile photo…", "camera", async () => await ChangePhoto()));
            if (svc.MyAvatarPath != null) items.Add(Item("Remove profile photo", "trash", () => svc.SetAvatar(null)));
            if (!Platform.IsMac)
            {
                // Linux desktops without a tray (plain GNOME) need a way to quit; the Mac has ⌘Q in its app menu.
                items.Add(new Separator());
                items.Add(Item("Quit " + Brand.Name + " (Ctrl+Q)", "leave", () => (Application.Current as App)?.Quit()));
            }
            ShowMenu(MeButton, false, items.ToArray());
        }

        void ShowNewMenu()
        {
            ShowMenu(NewButton, false,
                Item("New group…", "users", async () => await NewConversation(false)),
                Item("New channel…", "megaphone", async () => await NewConversation(true)));
        }

        async Task EditNote()
        {
            var r = await Dialogs.Prompt(this, "Status message", "Let colleagues know what you're up to, e.g. \"Working from home\" or \"Back at 2\".", svc.Settings.Note, "Save");
            if (r != null) svc.UpdateProfile(svc.Settings.Name, r);
        }

        async Task ChangePhoto()
        {
            var data = await Dialogs.ChoosePhoto(this);
            if (data != null) svc.SetAvatar(data);
        }

        public async void OpenSettings()
        {
            if (await Dialogs.Settings(this, svc, updater))
            {
                MacTheme.Apply(svc.Settings.Dark);
                MacTheme.ApplyFont(svc.Settings.FontName, svc.Settings.FontSize);
                Platform.SetStartAtLogin(svc.Settings.StartWithWindows ?? true);
                UpdateMe();
            }
        }

        async Task NewConversation(bool channel)
        {
            var r = await Dialogs.NewConversation(this, svc, channel);
            if (r == null) return;
            Open(channel ? svc.CreateChannel(r.Name, r.Everyone, r.People) : svc.CreateGroup(r.Name, r.People));
        }

        // ================================================================ conversation

        public void Open(Conversation c)
        {
            if (c == null) return;
            if (current != null)
            {
                current.Messages.CollectionChanged -= OnMessagesChanged;
                drafts[current] = Composer.Text ?? "";
            }
            bool switched = current != c;
            current = c;
            svc.ActiveConversation = c;
            svc.EnsureHistory(c);
            c.Unread = 0;
            ChatPane.DataContext = c;
            UpdateScreenButton();
            OnChatOpened(c);
            c.Messages.CollectionChanged += OnMessagesChanged;
            EmptyState.IsVisible = false;
            ChatPane.IsVisible = true;
            if (switched)
            {
                CloseChatSearch(false);
                ClearReply();
                CloseMention();
                mentionIds.Clear();
                ExitSelect();
            }
            if (IsActive) svc.MarkRead(c);
            restoringDraft = true;
            Composer.Text = drafts.TryGetValue(c, out var draft) ? draft : "";
            Composer.CaretIndex = (Composer.Text ?? "").Length;
            restoringDraft = false;
            if (ConvList.SelectedItem != c)
            {
                suppressSelection = true;
                ConvList.SelectedItem = visible.Contains(c) ? c : null;
                suppressSelection = false;
            }
            ScrollToEndLater();
            if (!demo && c.CanPost) Composer.Focus();
            UpdateUnreadBadge();
            ScopeThis.IsEnabled = true;
            if (MediaPanel.IsVisible && ScopeThis.IsChecked == true) RefreshMedia();
        }

        void CloseConversation()
        {
            if (current != null) current.Messages.CollectionChanged -= OnMessagesChanged;
            current = null;
            svc.ActiveConversation = null;
            ChatPane.DataContext = null;
            ChatPane.IsVisible = false;
            EmptyState.IsVisible = true;
            ScopeThis.IsEnabled = false;
            if (MediaPanel.IsVisible) { ScopeAll.IsChecked = true; RefreshMedia(); }
            RefreshList();
        }

        void OnMessagesChanged(object s, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add || current == null) return;
            if (e.NewStartingIndex != current.Messages.Count - 1) return; // older history inserted at the top
            var m = e.NewItems?.Count > 0 ? e.NewItems[0] as ChatMessage : null;
            bool nearBottom = MsgScroll.Extent.Height - MsgScroll.Viewport.Height - MsgScroll.Offset.Y < 90;
            if (nearBottom || (m != null && m.Mine)) ScrollToEndLater();
        }

        void ScrollToEndLater() => Dispatcher.UIThread.Post(() => MsgScroll.ScrollToEnd(), DispatcherPriority.Background);

        void ShowOlder()
        {
            if (current == null) return;
            double before = MsgScroll.Extent.Height, offset = MsgScroll.Offset.Y;
            svc.RevealOlder(current, ChatService.PageSize);
            Dispatcher.UIThread.Post(() => MsgScroll.Offset = new Vector(0, offset + (MsgScroll.Extent.Height - before)), DispatcherPriority.Background);
        }

        /// Scrolls to a message (loading older history if needed) and briefly highlights it.
        void JumpTo(ChatMessage m)
        {
            if (current == null || m == null) return;
            svc.RevealUntil(current, m);
            if (highlighted != null) highlighted.Highlight = false;
            highlighted = m;
            m.Highlight = true;
            highlightTimer.Stop();
            highlightTimer.Start();
            Dispatcher.UIThread.Post(() =>
            {
                var el = MsgList.ContainerFromItem(m) as Control;
                var p = el?.TranslatePoint(new Point(0, 0), MsgContent);
                if (p == null) return;
                double target = p.Value.Y + MsgContent.Margin.Top - Math.Max(0, (MsgScroll.Viewport.Height - el.Bounds.Height) / 2);
                MsgScroll.Offset = new Vector(0, Math.Max(0, target));
            }, DispatcherPriority.Background);
        }

        void SendComposer()
        {
            var text = Composer.Text ?? "";
            if (current == null || !current.CanPost || text.Trim().Length == 0) return;
            var mentions = mentionIds.Where(kv => text.Contains("@" + kv.Key)).Select(kv => kv.Value).ToList();
            if (editing != null) { svc.EditMessage(current, editing, text); CancelEdit(); return; }
            svc.SendText(current, text, replyTo, mentions, null, mustReadOn);
            SetMustRead(false);
            restoringDraft = true;
            Composer.Text = "";
            restoringDraft = false;
            mentionIds.Clear();
            ClearReply();
            Composer.Focus();
        }

        void OnComposerKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.V && CommandKey(e.KeyModifiers) && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                e.Handled = true;
                _ = PasteIntoComposer();
                return;
            }
            if (MentionPopup.IsOpen)
            {
                int n = MentionList.ItemCount;
                if (e.Key == Key.Down) { MentionList.SelectedIndex = (MentionList.SelectedIndex + 1) % n; e.Handled = true; return; }
                if (e.Key == Key.Up) { MentionList.SelectedIndex = (MentionList.SelectedIndex - 1 + n) % n; e.Handled = true; return; }
                if (e.Key == Key.Enter || e.Key == Key.Tab)
                {
                    if (MentionList.SelectedItem is Peer p) InsertMention(p);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Escape) { CloseMention(); e.Handled = true; return; }
            }
            if (e.Key == Key.Escape && editing != null) { CancelEdit(); e.Handled = true; return; }
            if (e.Key == Key.Escape && replyTo != null) { ClearReply(); e.Handled = true; return; }
            if (e.Key == Key.Up && string.IsNullOrEmpty(Composer.Text) && editing == null && EditLast()) { e.Handled = true; return; }
            if (e.Key == Key.Enter && !e.KeyModifiers.HasFlag(KeyModifiers.Shift) && !e.KeyModifiers.HasFlag(KeyModifiers.Alt))
            {
                e.Handled = true;
                SendComposer();
            }
        }

        // ---------------------------------------------------------------- reply

        void SetReply(ChatMessage m)
        {
            if (current == null || !current.CanPost || m == null) return;
            replyTo = m;
            ReplyName.Text = "Replying to " + (m.Mine ? "yourself" : m.FromName);
            ReplyText.Text = ChatService.SnippetOf(m);
            ReplyText.FlowDirection = Util.IsRtl(ReplyText.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            ReplyBar.IsVisible = true;
            Composer.Focus();
        }

        void ClearReply()
        {
            replyTo = null;
            ReplyBar.IsVisible = false;
        }

        void GoToMessage(string id)
        {
            var m = svc.FindMessage(current, id);
            if (m != null) JumpTo(m);
            else ShowToast("The original message isn't on this " + Platform.Device + "");
        }

        // ---------------------------------------------------------------- @mentions

        void UpdateMentionPopup()
        {
            if (current == null || current.Kind == ConvKind.Person || current.Kind == ConvKind.Saved) { CloseMention(); return; }
            var text = Composer.Text ?? "";
            int caret = Math.Min(Composer.CaretIndex, text.Length);
            int at = caret > 0 ? text.LastIndexOf('@', caret - 1) : -1;
            if (at < 0 || (at > 0 && !char.IsWhiteSpace(text[at - 1])) || caret - at > 32) { CloseMention(); return; }
            var typed = text.Substring(at + 1, caret - at - 1);
            if (typed.Contains('\n')) { CloseMention(); return; }
            var q = Util.Normalize(typed);
            var people = svc.MentionCandidates(current).Where(p => q.Length == 0 || Util.Normalize(p.Name).Contains(q)).Take(8).ToList();
            if (people.Count == 0) { CloseMention(); return; }
            mentionStart = at;
            mentionPicking = false;
            MentionList.ItemsSource = people;
            MentionList.SelectedIndex = 0;
            MentionPopup.IsOpen = true;
        }

        void CloseMention()
        {
            if (MentionPopup.IsOpen) MentionPopup.IsOpen = false;
            mentionStart = -1;
            mentionPicking = false;
        }

        void InsertMention(Peer p)
        {
            if (mentionStart < 0) return;
            var text = Composer.Text ?? "";
            int caret = Math.Max(Math.Min(Composer.CaretIndex, text.Length), mentionStart);
            var insert = "@" + p.Name + " ";
            restoringDraft = true;
            Composer.Text = text.Substring(0, mentionStart) + insert + text.Substring(caret);
            Composer.CaretIndex = mentionStart + insert.Length;
            restoringDraft = false;
            mentionIds[p.Name] = p.Id;
            CloseMention();
            Composer.Focus();
        }

        // ---------------------------------------------------------------- per-chat search

        void OpenChatSearch()
        {
            if (current == null) return;
            ChatSearchBar.IsVisible = true;
            ChatSearchBox.Focus();
            ChatSearchBox.SelectAll();
        }

        void CloseChatSearch(bool focusComposer)
        {
            chatSearchTimer?.Stop();
            ChatSearchBar.IsVisible = false;
            ChatSearchBox.Text = "";
            ChatSearchCount.Text = "";
            chatHits = new List<SearchHit>();
            if (highlighted != null) { highlighted.Highlight = false; highlighted = null; }
            if (focusComposer && current != null && current.CanPost) Composer.Focus();
        }

        void RunChatSearch()
        {
            chatSearchTimer.Stop();
            if (current == null) return;
            var q = (ChatSearchBox.Text ?? "").Trim();
            if (q.Length == 0) { chatHits = new List<SearchHit>(); ChatSearchCount.Text = ""; return; }
            chatHits = svc.Search(q, current, 0);
            chatHitIndex = chatHits.Count - 1;
            ShowChatHit();
        }

        void StepChatHit(int delta)
        {
            if (chatHits.Count == 0) return;
            chatHitIndex = (chatHitIndex + delta + chatHits.Count) % chatHits.Count;
            ShowChatHit();
        }

        void ShowChatHit()
        {
            if (chatHits.Count == 0) { ChatSearchCount.Text = "No results"; return; }
            ChatSearchCount.Text = (chatHitIndex + 1) + " of " + chatHits.Count;
            JumpTo(chatHits[chatHitIndex].Msg);
        }

        // ---------------------------------------------------------------- message actions

        void OnMessageMenu(object s, ContextRequestedEventArgs e)
        {
            var m = ItemFrom<ChatMessage>(e.Source);
            if (m == null || m.IsSystem || current == null) return;
            e.Handled = true;
            var c = current;
            if (m.IsDeleted)
            {
                ShowMenu(e.Source as Control ?? MsgList, true, Item("Delete for me", "trash", () => svc.DeleteMessage(c, m)));
                return;
            }
            if (m.IsScreen)
            {
                var screenItems = new List<Control>();
                if (m.CanWatch) screenItems.Add(Item("Watch screen", "monitor", () => WatchScreen(m)));
                if (m.CanStopShare) screenItems.Add(Item("Stop sharing", "stop", svc.StopShare));
                if (screenItems.Count > 0) screenItems.Add(new Separator());
                screenItems.Add(Item("Delete for me", "trash", () => svc.DeleteMessage(c, m)));
                ShowMenu(e.Source as Control ?? MsgList, true, screenItems.ToArray());
                return;
            }
            string selection = null;
            for (var el = e.Source as StyledElement; el != null; el = el.Parent)
                if (el is SelectableTextBlock stb) { selection = stb.SelectedText; break; }
            var items = new List<Control>();
            var reactions = ReactionRow(c, m);
            if (reactions != null) { items.Add(reactions); items.Add(new Separator()); }
            if (c.CanPost) items.Add(Item("Reply", "reply", () => SetReply(m)));
            if (svc.CanEdit(c, m)) items.Add(Item("Edit", "edit", () => StartEdit(m)));
            items.Add(Item("Forward…", "forward", async () =>
            {
                var targets = await Dialogs.Forward(this, svc, new List<ChatMessage> { m }, c);
                if (targets == null) return;
                int n = svc.Forward(m, targets);
                ShowToast(n == 0 ? "Nothing was forwarded" : "Forwarded to " + (n == 1 ? targets[0].Title : n + " chats"));
            }));
            items.Add(Item("Select", "select", () => { if (!m.Selected) ToggleSelect(m); }));
            if (c.CanPin)
            {
                bool pinned = c.Pins.Any(p => p.MsgId == m.Id);
                items.Add(Item(pinned ? "Unpin" : "Pin", pinned ? "unpin" : "pin", () => svc.PinMessage(c, m, !pinned)));
            }
            if (m.IsText)
            {
                items.Add(Item(string.IsNullOrEmpty(selection) ? "Copy text" : "Copy selection", "copy",
                    async () => await Clipboard.SetTextAsync(string.IsNullOrEmpty(selection) ? m.Text : selection)));
                var link = Util.FindLinks(m.Text).FirstOrDefault();
                if (link != null) items.Add(Item("Open link", "link", () => OpenLink(link)));
            }
            if (m.ShowGif) items.Add(GifItem(m));
            if (m.ShowGif && m.CanCancel && m.FileState != "shared") items.Add(Item("Cancel sending", "stop", () => svc.CancelFile(m)));
            if (m.IsFile && m.CanOpen)
            {
                items.Add(Item("Open", "open", () => OpenFile(m.LocalPath, false)));
                items.Add(Item(Platform.RevealLabel, "folder", () => OpenFile(m.LocalPath, true)));
            }
            if (!c.IsSaved) items.Add(Item("Save to Saved messages", "star", () => { svc.SaveToSaved(c, m); ShowToast("Saved to Saved messages"); }));
            items.Add(new Separator());
            items.Add(Item(c.IsSaved ? "Remove from Saved messages" : "Delete for me", "trash", () => svc.DeleteMessage(c, m)));
            if (svc.CanDeleteForEveryone(c, m))
                items.Add(Item("Delete for everyone…", "trash", async () =>
                {
                    var who = c.Kind == ConvKind.Person ? c.Title : "everyone in " + c.Title;
                    if (await Dialogs.Confirm(this, "Delete for everyone", "Delete this message for you and " + who + "?\n\nThey'll see \"This message was deleted\" instead." +
                                              (c.Kind == ConvKind.Everyone ? "\n\nPeople who are offline now may keep their copy." : ""), "Delete", true))
                        svc.DeleteForEveryone(c, m);
                }));
            ShowMenu(e.Source as Control ?? MsgList, true, items.ToArray());
        }

        /// Pin / block, from the chat's ⋯ menu or a right-click in the chat list.
        List<Control> ChatItems(Conversation c)
        {
            var items = new List<Control> { Item(c.IsPinned ? "Unpin chat" : "Pin chat to the top", c.IsPinned ? "unpin" : "pin", () => svc.SetPinned(c, !c.IsPinned)) };
            if (c.Kind == ConvKind.Person && c.Peer != null)
            {
                var p = c.Peer;
                if (c.IsBlocked) items.Add(Item("Unblock " + p.Name, "check", () => svc.SetBlocked(p, false)));
                else items.Add(Item("Block " + p.Name + "…", "x", async () =>
                {
                    if (await Dialogs.Confirm(this, "Block " + p.Name, "They won't be able to message you one-to-one, send you files, buzz you or ask for your screen. " +
                                              "They aren't told. You can unblock them at any time.", "Block", true))
                        svc.SetBlocked(p, true);
                }));
            }
            return items;
        }

        void OnConvListMenu(object s, ContextRequestedEventArgs e)
        {
            var c = ItemFrom<Conversation>(e.Source);
            if (c == null) return;
            e.Handled = true;
            ShowMenu(e.Source as Control ?? ConvList, true, ChatItems(c).ToArray());
        }

        void OnMessageButton(object s, RoutedEventArgs e)
        {
            Button b = null;
            for (var el = e.Source as StyledElement; el != null && b == null; el = el.Parent) b = el as Button;
            if (b?.DataContext is ReactionChip chip && current != null) { svc.ToggleReaction(current, chip.Msg, chip.Emoji); return; }
            if (b?.DataContext is LinkCard card) { OpenLink(card.Url); return; }
            if (b?.DataContext is not ChatMessage m) return;
            if ((b.Tag as string) == "ack") { svc.ConfirmRead(current, m); return; }
            switch (b.Tag as string)
            {
                case "copy": CopyMessage(m); break;
                case "gotoreply": GoToMessage(m.ReplyId); break;
                case "accept": svc.AcceptFile(m); break;
                case "decline": svc.DeclineFile(m); break;
                case "cancel": svc.CancelFile(m); break;
                case "open": OpenFile(m.LocalPath, false); break;
                case "folder": OpenFile(m.LocalPath, true); break;
                case "watch": WatchScreen(m); break;
                case "stopshare": svc.StopShare(); break;
            }
        }

        async void CopyMessage(ChatMessage m)
        {
            if (string.IsNullOrEmpty(m?.Text)) return;
            try { await Clipboard.SetTextAsync(m.Text); }
            catch { ShowToast("Couldn't copy. Try again"); return; }
            m.Copied = true;
            var t = Timer(1600, () => m.Copied = false);
            t.Start();
        }

        async void OpenFile(string path, bool reveal)
        {
            if (string.IsNullOrEmpty(path) || (!File.Exists(path) && !Directory.Exists(path)))
            {
                await Dialogs.Info(this, Brand.Name, "That file has been moved or deleted.");
                return;
            }
            if (reveal) { Platform.Reveal(path); return; }
            if (File.Exists(path) && Util.IsRisky(path) &&
                !await Dialogs.Confirm(this, Brand.Name, Path.GetFileName(path) + " is a program or script.\n\nOnly open it if you were expecting it and trust the sender.", "Open anyway", true))
                return;
            Platform.Open(path);
        }

        void OpenLink(string link)
        {
            var url = link.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + link : link;
            if (Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == "http" || uri.Scheme == "https")) Platform.Open(uri.AbsoluteUri);
        }

        // ---------------------------------------------------------------- multiple selection

        void OnMessagesPointerPressed(object s, PointerPressedEventArgs e)
        {
            if (!selectMode && !CommandKey(e.KeyModifiers)) return;
            if (!e.GetCurrentPoint(MsgList).Properties.IsLeftButtonPressed) return;
            var m = ItemFrom<ChatMessage>(e.Source);
            if (m == null || m.IsSystem) return;
            ToggleSelect(m);
            e.Handled = true;
        }

        void ToggleSelect(ChatMessage m)
        {
            if (current == null || m == null || m.IsSystem) return;
            m.Selected = !m.Selected;
            if (m.Selected) selected.Add(m); else selected.Remove(m);
            if (selected.Count == 0) { ExitSelect(); return; }
            selectMode = true;
            SelCount.Text = selected.Count == 1 ? "1 selected" : selected.Count + " selected";
            SelSave.IsVisible = !current.IsSaved;
            UpdateDeleteAll();
            SelectBar.IsVisible = true;
        }

        void ExitSelect()
        {
            foreach (var m in selected) m.Selected = false;
            selected.Clear();
            selectMode = false;
            SelectBar.IsVisible = false;
        }

        List<ChatMessage> SelectedInOrder() =>
            current == null ? new List<ChatMessage>()
                            : selected.Where(m => current.Messages.Contains(m)).OrderBy(m => current.Messages.IndexOf(m)).ToList();

        async Task CopySelected()
        {
            var list = SelectedInOrder();
            if (list.Count == 0) return;
            var text = list.Count == 1 && list[0].IsText ? list[0].Text
                : string.Join("\n\n", list.Select(m => "[" + m.TimeText + "] " + (m.Mine ? svc.Settings.Name : m.FromName) + ":\n" + (m.IsFile ? "📎 " + m.FileTitle : m.Text)));
            await Clipboard.SetTextAsync(text);
            ShowToast(list.Count == 1 ? "Copied" : "Copied " + list.Count + " messages");
            ExitSelect();
        }

        async Task ForwardSelected()
        {
            var list = SelectedInOrder();
            if (list.Count == 0) return;
            var targets = await Dialogs.Forward(this, svc, list, current);
            if (targets == null) return;
            int sent = list.Count(m => svc.Forward(m, targets) > 0);
            ShowToast(sent == 0 ? "Nothing was forwarded"
                      : "Forwarded " + (sent == 1 ? "1 message" : sent + " messages") + " to " + (targets.Count == 1 ? targets[0].Title : targets.Count + " chats"));
            ExitSelect();
        }

        void SaveSelected()
        {
            var list = SelectedInOrder();
            foreach (var m in list) svc.SaveToSaved(current, m);
            ShowToast("Saved " + (list.Count == 1 ? "1 message" : list.Count + " messages") + " to Saved messages");
            ExitSelect();
        }

        async Task DeleteSelected()
        {
            var list = SelectedInOrder();
            if (list.Count == 0) return;
            if (!await Dialogs.Confirm(this, "Delete messages",
                    "Delete " + (list.Count == 1 ? "this message" : list.Count + " messages") + " from this " + Platform.Device + "?\n\nOther people keep their copy.", "Delete", true))
                return;
            var c = current;
            ExitSelect();
            foreach (var m in list) svc.DeleteMessage(c, m);
        }

        // ---------------------------------------------------------------- conversation menu

        void ShowConvMenu()
        {
            if (current == null) return;
            var c = current;
            var items = new List<Control>
            {
                Item("Search in this chat", "search", OpenChatSearch),
                Item("Shared media, files and links", "image", () => ShowMedia(false))
            };
            if (c.CanSendFiles && c.CanPost)
            {
                items.Add(Item(c.IsSaved ? "Save files…" : "Send files…", "paperclip", PickFiles));
                items.Add(Item(c.IsSaved ? "Save a folder…" : "Send a folder…", "folder", PickFolder));
            }
            if (c.Kind == ConvKind.Person) items.Add(Item("Buzz", "zap", Buzz));
            items.AddRange(ScreenItems(c));
            items.AddRange(ChatItems(c));
            items.Add(Item("Open received files folder", "download", () =>
            {
                var dir = svc.DownloadDir();
                try { Directory.CreateDirectory(dir); } catch { }
                Platform.Open(dir);
            }));
            items.Add(Item("Export chat as text…", "upload", async () => await ExportChat(c)));
            items.Add(new Separator());
            items.Add(Item(c.IsSaved ? "Clear all saved messages…" : "Clear chat history on this " + Platform.Device + "…", "clear", async () =>
            {
                var q = c.IsSaved ? "Delete everything in Saved messages?" : "Delete the chat history with " + c.Title + " from this " + Platform.Device + "?\n\nOther people keep their copy.";
                if (await Dialogs.Confirm(this, "Clear history", q, "Clear", true)) svc.ClearHistory(c);
            }));
            if (c.Kind == ConvKind.Group)
                items.Add(Item("Leave group…", "leave", async () =>
                {
                    if (!await Dialogs.Confirm(this, "Leave group", "Leave " + c.Title + "? You'll stop getting its messages and its history will be removed from this " + Platform.Device + ".", "Leave", true)) return;
                    CloseConversation();
                    svc.LeaveGroup(c);
                }));
            if (c.Kind == ConvKind.Channel)
                items.Add(Item(c.IsAdmin ? "Close channel…" : "Leave channel…", "leave", async () => await LeaveChannel(c)));
            ShowMenu(ConvMenuButton, false, items.ToArray());
        }

        async Task LeaveChannel(Conversation c)
        {
            var q = c.IsAdmin
                ? "Close " + c.Title + "? Followers who are online will be told it's closed, and it will be removed from this " + Platform.Device + "."
                : "Leave " + c.Title + "? You'll stop receiving its posts and its history will be removed from this " + Platform.Device + ".";
            if (!await Dialogs.Confirm(this, c.IsAdmin ? "Close channel" : "Leave channel", q, c.IsAdmin ? "Close" : "Leave", true)) return;
            CloseConversation();
            svc.LeaveChannel(c);
        }

        async Task ExportChat(Conversation c)
        {
            var name = string.Join("_", c.Title.Split(Path.GetInvalidFileNameChars()));
            var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export chat",
                SuggestedFileName = Brand.Name + " - " + name + ".txt",
                DefaultExtension = "txt"
            });
            var path = file?.TryGetLocalPath();
            if (path == null) return;
            try { File.WriteAllText(path, svc.ExportText(c), new System.Text.UTF8Encoding(true)); ShowToast("Chat exported"); }
            catch (Exception ex) { await Dialogs.Info(this, Brand.Name, ex.Message); }
        }

        // ---------------------------------------------------------------- files

        void ShowAttachMenu()
        {
            if (current == null || !current.CanSendFiles) return;
            ShowMenu(AttachButton, false,
                Item(current.IsSaved ? "Save files…" : "Send files…", "file", PickFiles),
                Item(current.IsSaved ? "Save a folder…" : "Send a folder…", "folder", PickFolder));
        }

        async void PickFiles()
        {
            if (current == null || !current.CanSendFiles) return;
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                AllowMultiple = true,
                Title = current.IsSaved ? "Save files to Saved messages" : "Send files to " + current.Title
            });
            await SendFiles(files.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray());
        }

        async void PickFolder()
        {
            if (current == null || !current.CanSendFiles) return;
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                AllowMultiple = false,
                Title = current.IsSaved ? "Pick a folder to keep in Saved messages" : "Pick a folder to send to " + current.Title
            });
            await SendFiles(folders.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray());
        }

        async Task SendFiles(string[] paths)
        {
            if (current == null || !current.CanSendFiles || paths == null || paths.Length == 0) return;
            if (!current.IsOnline)
            {
                await Dialogs.Info(this, Brand.Name, current.Title + " is offline. Files can only be sent while they're online.");
                return;
            }
            foreach (var p in paths) svc.SendFile(current, p); // folders are zipped and unpacked automatically
        }

        void OnDragOver(object s, DragEventArgs e)
        {
            bool files = e.Data.Contains(DataFormats.Files);
            bool ok = files && current != null && current.CanSendFiles;
            e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (files)
            {
                DropText.Text = ok ? (current.IsSaved ? "Drop to save" : "Drop to send to " + current.Title) : "Files can only be sent in one-to-one chats";
                ShowDropOverlay();
            }
            e.Handled = true;
        }

        DateTime lastDragOver;
        DispatcherTimer dropWatch;

        /// The system keeps reporting a drag over the window several times a second; once that stops (dragged
        /// out and dropped elsewhere, or cancelled), hide the overlay even if "leave" never arrived.
        void ShowDropOverlay()
        {
            lastDragOver = DateTime.UtcNow;
            DropOverlay.IsVisible = true;
            if (dropWatch == null)
            {
                dropWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                dropWatch.Tick += (s, e) => { if ((DateTime.UtcNow - lastDragOver).TotalMilliseconds > 500) HideDropOverlay(); };
            }
            dropWatch.Start();
        }

        void HideDropOverlay()
        {
            DropOverlay.IsVisible = false;
            dropWatch?.Stop();
        }

        async void OnDrop(object s, DragEventArgs e)
        {
            HideDropOverlay();
            e.Handled = true;
            if (current == null || !current.CanSendFiles) return;
            var items = e.Data.GetFiles();
            if (items == null) return;
            await SendFiles(items.Select(f => f.TryGetLocalPath()).Where(p => p != null).ToArray());
        }

        // ---------------------------------------------------------------- buzz & pins

        void Buzz()
        {
            if (current == null || current.Kind != ConvKind.Person) return;
            if (!current.IsOnline) { ShowToast(current.Title + " is offline"); return; }
            if (!svc.SendBuzz(current)) { ShowToast("You can buzz " + current.Title + " again in " + svc.BuzzWait(current) + " s"); return; }
            Shake(6, null);
        }

        void OnBuzzed(Conversation c, Peer p)
        {
            UpdateUnreadBadge();
            if (demo || svc.Settings.Status == "busy") return; // Busy: logged in the chat, no shaking
            if (!IsVisible) Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Open(c); // show the chat the buzz came from
            Platform.BounceDock();
            Platform.PlaySound("Funk");
            Shake(14, null);
            if (svc.Settings.Popups && !IsActive) Platform.Notify(p.Name + " buzzed you", "⚡ Buzz!", false);
        }

        /// Shakes the window contents.
        void Shake(double strength, Action done)
        {
            if (Content is not Control root) { done?.Invoke(); return; }
            var tt = new TranslateTransform();
            root.RenderTransform = tt;
            double[] f = { -1, 1, -0.85, 0.85, -0.7, 0.7, -0.5, 0.5, -0.3, 0.3, -0.15, 0.15, 0 };
            int i = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(32) };
            timer.Tick += (s, e) =>
            {
                if (i >= f.Length) { timer.Stop(); tt.X = 0; tt.Y = 0; done?.Invoke(); return; }
                tt.X = f[i] * strength;
                tt.Y = (i % 3 == 0 ? 1 : -1) * Math.Abs(f[i]) * strength * 0.3;
                i++;
            };
            timer.Start();
        }

        void OpenPin()
        {
            if (current?.CurrentPin == null) return;
            GoToMessage(current.CurrentPin.MsgId);
            current.NextPin();
        }

        // ---------------------------------------------------------------- media browser

        void ShowMedia(bool allChats)
        {
            ScopeThis.IsEnabled = current != null;
            if (allChats || current == null) ScopeAll.IsChecked = true; else ScopeThis.IsChecked = true;
            MediaPanel.IsVisible = true;
            RefreshMedia();
        }

        void RefreshMedia()
        {
            mediaTimer.Stop();
            if (!MediaPanel.IsVisible) return;
            bool all = ScopeAll.IsChecked == true || current == null;
            var kind = (string)(kindChips.FirstOrDefault(k => k.IsChecked == true)?.Tag ?? "all");
            var q = Util.Normalize((MediaSearch.Text ?? "").Trim());
            var items = svc.Media(all ? null : current)
                .Where(i => (kind == "all" || i.Kind == kind) && (q.Length == 0 || Util.Normalize(i.Title + " " + i.Subtitle).Contains(q)))
                .ToList();
            bool photos = kind == "photo";
            PhotoGrid.IsVisible = photos;
            MediaList.IsVisible = !photos;
            PhotoGrid.ItemsSource = photos ? items : null;
            MediaList.ItemsSource = photos ? null : items;
            MediaTitle.Text = all ? "Shared media · all chats" : "Shared media · " + current.Title;
            MediaCount.Text = items.Count == 0 ? "" : items.Count + (items.Count == 1 ? " item" : " items");
            MediaEmpty.IsVisible = items.Count == 0;
            MediaEmpty.Text = q.Length > 0 ? "Nothing matches \"" + MediaSearch.Text.Trim() + "\"."
                            : "Nothing here yet. Files you send or receive, and links shared in messages, will show up here.";
        }

        void OpenMediaSelection(ListBox list)
        {
            if (list.SelectedItem is not MediaItem item) return;
            Dispatcher.UIThread.Post(() => list.SelectedItem = null);
            OpenMedia(item);
        }

        void OpenMedia(MediaItem item)
        {
            if (item == null) return;
            if (item.Kind == "link") OpenLink(item.Url); else OpenFile(item.Path, false);
        }

        void OnMediaMenu(object s, ContextRequestedEventArgs e)
        {
            var item = ItemFrom<MediaItem>(e.Source);
            if (item == null) return;
            e.Handled = true;
            var items = new List<Control> { Item(item.Kind == "link" ? "Open link" : "Open", "open", () => OpenMedia(item)) };
            if (item.Kind == "link") items.Add(Item("Copy link", "link", async () => await Clipboard.SetTextAsync(item.Url)));
            else items.Add(Item(Platform.RevealLabel, "folder", () => OpenFile(item.Path, true)));
            items.Add(Item("Show in chat", "message", () =>
            {
                if (!svc.Conversations.Contains(item.Conv)) return;
                Open(item.Conv);
                JumpTo(item.Msg);
            }));
            ShowMenu(e.Source as Control ?? (Control)s, true, items.ToArray());
        }

        // ================================================================ notifications & window

        void OnNotify(Conversation c, ChatMessage m)
        {
            UpdateUnreadBadge();
            if (demo) return;
            bool visibleNow = IsVisible && WindowState != WindowState.Minimized;
            if (visibleNow && IsActive && current == c) return;
            if (svc.Settings.Status == "busy") return;
            if (!IsActive && (svc.Settings.TaskbarOnMessage ?? true)) Platform.BounceDock();
            if (svc.Settings.Popups && !(visibleNow && IsActive))
            {
                var title = c.Kind == ConvKind.Person ? m.FromName : m.FromName + " in " + c.Title;
                var body = m.NotifyText;
                Platform.Notify(title, body, svc.Settings.Sounds);
            }
            else if (svc.Settings.Sounds) Platform.PlaySound("Glass");
        }

        void UpdateUnreadBadge()
        {
            int total = svc.Conversations.Sum(c => c.Unread);
            Title = total > 0 ? "(" + total + ") " + Brand.Name : Brand.Name;
            Platform.SetDockBadge(total > 0 ? (total > 99 ? "99+" : total.ToString()) : null);
        }

        void OnClosing(object s, WindowClosingEventArgs e)
        {
            if (WindowState == WindowState.Normal && Bounds.Width > 0)
            {
                svc.Settings.WindowWidth = Bounds.Width;
                svc.Settings.WindowHeight = Bounds.Height;
                svc.SaveSettings();
            }
            if (quitting || demo) return;
            e.Cancel = true; // keep running so messages still arrive; the Dock or menu-bar icon brings it back
            Hide();
            svc.AppActive = false;
            if (Platform.IsLinux && !svc.Settings.TrayHintShown)
            {
                svc.Settings.TrayHintShown = true;
                svc.SaveSettings();
                Platform.Notify(Brand.Name + " is still running",
                    "So messages keep arriving. Open it again from your apps menu or the tray icon. To quit, press Ctrl+Q or use Quit in the tray menu.", false);
            }
        }

        public void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Platform.ActivateApp();
        }

        public void PrepareForExit() => quitting = true;

        public async void FirstRun()
        {
            if (!IsVisible) return;
            var name = await Dialogs.Prompt(this, "Welcome to " + Brand.Name, "This is the name your colleagues will see. You can change it later in Settings.",
                                            svc.Settings.Name, "Continue");
            if (!string.IsNullOrWhiteSpace(name)) svc.UpdateProfile(name, svc.Settings.Note);
        }

        // ---------------------------------------------------------------- screenshot helpers

        internal void DemoSearch(string q) { SearchBox.Text = q; RunGlobalSearch(); }
        internal void DemoSelect(IEnumerable<ChatMessage> list) { foreach (var m in list) ToggleSelect(m); }
        internal void DemoReply(ChatMessage m) => SetReply(m);
        internal void DemoMedia(bool all, string kind)
        {
            foreach (var k in kindChips) if ((string)k.Tag == kind) k.IsChecked = true;
            ShowMedia(all);
        }
    }
}
