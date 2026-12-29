using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Hallway
{
    public partial class MainWindow
    {
        public readonly Window W;
        readonly ChatService svc;
        readonly bool demo;
        readonly ListCollectionView view;
        readonly Tray tray;
        readonly DrawingImage badge;
        readonly ContextMenu msgMenu;
        readonly Dictionary<Conversation, string> drafts = new Dictionary<Conversation, string>();
        readonly DispatcherTimer searchTimer, chatSearchTimer, highlightTimer, toastTimer, mediaTimer;
        Conversation current;
        ChatMessage highlighted;
        List<SearchHit> chatHits = new List<SearchHit>();
        int chatHitIndex = -1;
        bool quitting, suppressSelection, restoringDraft;

        readonly ListBox convList, hitList, mediaList, photoGrid;
        readonly TextBox searchBox, composer, chatSearchBox, mediaSearch;
        readonly CheckBox showOffline;
        readonly FrameworkElement chatPane, emptyState, dropOverlay, chatSearchBar, mediaPanel, toast;
        readonly ScrollViewer msgScroll;
        ItemsControl msgList; // the current chat's list (see ShowMessageList)
        readonly Dictionary<Conversation, ItemsControl> msgLists = new Dictionary<Conversation, ItemsControl>();
        readonly List<Conversation> msgListOrder = new List<Conversation>();
        readonly StackPanel msgContent;
        readonly RowDefinition listRow, hitsRow;
        readonly TextBlock meName, meStatus, meInitials, emptyHint, dropText, hitsHeader, chatSearchCount, toastText,
                           mediaTitle, mediaEmpty, mediaCount;
        readonly Ellipse meAvatar, meDot, mePhoto;
        readonly Button meButton, settingsButton, newButton, mediaAllButton, convMenuButton, attachButton, sendButton,
                        chatSearchButton, mediaButton, olderButton, leaveChannelButton;
        readonly RadioButton scopeThis, scopeAll;
        readonly RadioButton[] kindChips;
        readonly Button buzzButton, unpinButton, pinOpenButton, replyCancel;
        readonly FrameworkElement replyBar;
        readonly TextBlock replyNameText, replyTextText;
        readonly Popup mentionPopup;
        readonly ListBox mentionList;
        ChatMessage replyTo;
        int mentionStart = -1;
        readonly Dictionary<string, string> mentionIds = new Dictionary<string, string>(); // inserted "@Name" → person id
        readonly FrameworkElement selectBar;
        readonly TextBlock selCount;
        readonly Button selSave;
        readonly List<ChatMessage> selected = new List<ChatMessage>();
        bool selectMode;

        T Find<T>(string name) where T : class
        {
            var o = W.FindName(name) as T;
            if (o == null) throw new InvalidOperationException("Missing element " + name);
            return o;
        }

        public MainWindow(ChatService svc, bool demo)
        {
            this.svc = svc;
            this.demo = demo;
            W = (Window)Res.Xaml("MainWindow.xaml");
            msgMenu = (ContextMenu)Application.Current.Resources["MsgMenu"];

            convList = Find<ListBox>("ConvList");
            hitList = Find<ListBox>("HitList");
            mediaList = Find<ListBox>("MediaList");
            photoGrid = Find<ListBox>("PhotoGrid");
            searchBox = Find<TextBox>("SearchBox");
            composer = Find<TextBox>("Composer");
            chatSearchBox = Find<TextBox>("ChatSearchBox");
            mediaSearch = Find<TextBox>("MediaSearch");
            showOffline = Find<CheckBox>("ShowOffline");
            chatPane = Find<FrameworkElement>("ChatPane");
            emptyState = Find<FrameworkElement>("EmptyState");
            dropOverlay = Find<FrameworkElement>("DropOverlay");
            chatSearchBar = Find<FrameworkElement>("ChatSearchBar");
            mediaPanel = Find<FrameworkElement>("MediaPanel");
            toast = Find<FrameworkElement>("Toast");
            msgScroll = Find<ScrollViewer>("MsgScroll");
            msgList = Find<ItemsControl>("MsgList");
            msgList.ItemsSource = null;
            msgContent = Find<StackPanel>("MsgContent");
            listRow = Find<RowDefinition>("ListRow");
            hitsRow = Find<RowDefinition>("HitsRow");
            meName = Find<TextBlock>("MeName");
            meStatus = Find<TextBlock>("MeStatus");
            meInitials = Find<TextBlock>("MeInitials");
            emptyHint = Find<TextBlock>("EmptyHint");
            dropText = Find<TextBlock>("DropText");
            hitsHeader = Find<TextBlock>("HitsHeader");
            chatSearchCount = Find<TextBlock>("ChatSearchCount");
            toastText = Find<TextBlock>("ToastText");
            mediaTitle = Find<TextBlock>("MediaTitle");
            mediaEmpty = Find<TextBlock>("MediaEmpty");
            mediaCount = Find<TextBlock>("MediaCount");
            meAvatar = Find<Ellipse>("MeAvatar");
            meDot = Find<Ellipse>("MeDot");
            mePhoto = Find<Ellipse>("MePhoto");
            meButton = Find<Button>("MeButton");
            settingsButton = Find<Button>("SettingsButton");
            newButton = Find<Button>("NewButton");
            mediaAllButton = Find<Button>("MediaAllButton");
            convMenuButton = Find<Button>("ConvMenuButton");
            attachButton = Find<Button>("AttachButton");
            sendButton = Find<Button>("SendButton");
            chatSearchButton = Find<Button>("ChatSearchButton");
            mediaButton = Find<Button>("MediaButton");
            olderButton = Find<Button>("OlderButton");
            leaveChannelButton = Find<Button>("LeaveChannelButton");
            scopeThis = Find<RadioButton>("ScopeThis");
            scopeAll = Find<RadioButton>("ScopeAll");
            kindChips = new[] { "KindAll", "KindPhoto", "KindVideo", "KindDoc", "KindAudio", "KindLink" }.Select(n => Find<RadioButton>(n)).ToArray();
            buzzButton = Find<Button>("BuzzButton");
            unpinButton = Find<Button>("UnpinButton");
            pinOpenButton = Find<Button>("PinOpenButton");
            replyCancel = Find<Button>("ReplyCancel");
            replyBar = Find<FrameworkElement>("ReplyBar");
            replyNameText = Find<TextBlock>("ReplyName");
            replyTextText = Find<TextBlock>("ReplyText");
            mentionPopup = Find<Popup>("MentionPopup");
            mentionList = Find<ListBox>("MentionList");
            selectBar = Find<FrameworkElement>("SelectBar");
            selCount = Find<TextBlock>("SelCount");
            selSave = Find<Button>("SelSave");

            // ---- multiple selection
            msgContent.PreviewMouseLeftButtonDown += OnMessagesMouseDown;
            Find<Button>("SelCancel").Click += (s, e) => ExitSelect();
            Find<Button>("SelCopy").Click += (s, e) => CopySelected();
            Find<Button>("SelForward").Click += (s, e) => ForwardSelected();
            selSave.Click += (s, e) => SaveSelected();
            Find<Button>("SelDelete").Click += (s, e) => DeleteSelected();

            // ---- buzz, pins, replies, mentions
            buzzButton.Click += (s, e) => Buzz();
            svc.Buzzed += OnBuzzed;
            InitScreenShare();
            InitUpdates();
            InitGifs();
            InitLinks();
            EmojiText.OpenLink = OpenLink;
            InitEmoji();
            InitSocial();
            // Reaching the top of a chat loads the earlier messages by itself.
            msgScroll.ScrollChanged += (s, e) =>
            {
                if (current != null && current.HasOlder && e.VerticalChange < 0 && msgScroll.VerticalOffset < 40) ShowOlder();
            };
            pinOpenButton.Click += (s, e) => OpenPin();
            unpinButton.Click += (s, e) =>
            {
                if (current == null || current.CurrentPin == null) return;
                var pin = current.CurrentPin;
                svc.SetPin(current, pin.MsgId, pin.Text, false);
            };
            replyCancel.Click += (s, e) => { if (editing != null) CancelEdit(); else ClearReply(); };
            mentionPopup.PlacementTarget = composer;
            mentionList.PreviewMouseLeftButtonUp += (s, e) =>
            {
                var p = ItemFrom<Peer>(e.OriginalSource);
                if (p != null) InsertMention(p);
            };

            searchTimer = Timer(250, RunGlobalSearch);
            chatSearchTimer = Timer(250, RunChatSearch);
            mediaTimer = Timer(200, RefreshMedia);
            highlightTimer = Timer(2600, () => { if (highlighted != null) highlighted.Highlight = false; highlighted = null; });
            toastTimer = Timer(1800, () => toast.Visibility = Visibility.Collapsed);

            // ---- sidebar
            view = new ListCollectionView(svc.Conversations);
            view.CustomSort = new ConvSorter();
            view.GroupDescriptions.Add(new PropertyGroupDescription("SectionTitle"));
            view.Filter = FilterConv;
            convList.ItemsSource = view;
            convList.PreviewMouseRightButtonUp += OnConvListRightClick;
            Find<System.Windows.Documents.Hyperlink>("IpLink").Click += (s, e) => OpenShares(current);
            convList.SelectionChanged += (s, e) =>
            {
                if (suppressSelection) return;
                var c = convList.SelectedItem as Conversation;
                if (c != null && c != current) Open(c);
            };
            searchBox.TextChanged += (s, e) =>
            {
                AutoDirection(searchBox);
                RefreshList();
                searchTimer.Stop();
                searchTimer.Start();
            };
            searchBox.PreviewKeyDown += OnSearchKey;
            hitList.PreviewMouseLeftButtonUp += (s, e) =>
            {
                var h = ItemFrom<SearchHit>(e.OriginalSource);
                if (h != null) { Open(h.Conv); JumpTo(h.Msg); }
            };
            hitList.KeyDown += (s, e) =>
            {
                var h = hitList.SelectedItem as SearchHit;
                if (e.Key == Key.Enter && h != null) { Open(h.Conv); JumpTo(h.Msg); }
            };
            showOffline.Checked += (s, e) => RefreshList();
            showOffline.Unchecked += (s, e) => RefreshList();
            meButton.Click += (s, e) => ShowStatusMenu();
            settingsButton.Click += (s, e) => OpenSettings();
            newButton.Click += (s, e) => ShowNewMenu();
            mediaAllButton.Click += (s, e) => ShowMedia(true);

            // ---- chat
            sendButton.Click += (s, e) => SendComposer();
            attachButton.Click += (s, e) => ShowAttachMenu();
            composer.PreviewKeyDown += OnComposerKey;
            composer.TextChanged += (s, e) =>
            {
                AutoDirection(composer);
                if (!restoringDraft && current != null && composer.Text.Length > 0) svc.UserTyping(current);
                if (!restoringDraft) UpdateMentionPopup();
            };
            // Read-only text boxes inside bubbles swallow the mouse wheel; scroll the chat ourselves.
            msgScroll.PreviewMouseWheel += (s, e) =>
            {
                msgScroll.ScrollToVerticalOffset(msgScroll.VerticalOffset - e.Delta * 0.6);
                e.Handled = true;
            };
            msgContent.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnMessageButton));
            msgContent.ContextMenuOpening += OnMessageMenu;
            olderButton.Click += (s, e) => ShowOlder();
            convMenuButton.Click += (s, e) => ShowConvMenu();
            leaveChannelButton.Click += (s, e) => { if (current != null) LeaveChannel(current); };

            chatPane.PreviewDragEnter += OnDragOver;
            chatPane.PreviewDragOver += OnDragOver;
            chatPane.PreviewDragLeave += (s, e) =>
            {
                var p = e.GetPosition(chatPane);
                if (p.X <= 1 || p.Y <= 1 || p.X >= chatPane.ActualWidth - 1 || p.Y >= chatPane.ActualHeight - 1) HideDropOverlay();
            };
            chatPane.PreviewDrop += OnDrop;
            // A normal mouse move means no drag is going on: never leave the overlay up.
            W.PreviewMouseMove += (s, e) => { if (dropOverlay.Visibility == Visibility.Visible) HideDropOverlay(); };

            // ---- per-chat search
            chatSearchButton.Click += (s, e) => OpenChatSearch();
            Find<Button>("ChatSearchClose").Click += (s, e) => CloseChatSearch();
            Find<Button>("ChatSearchPrev").Click += (s, e) => StepChatHit(-1);
            Find<Button>("ChatSearchNext").Click += (s, e) => StepChatHit(1);
            chatSearchBox.TextChanged += (s, e) => { AutoDirection(chatSearchBox); chatSearchTimer.Stop(); chatSearchTimer.Start(); };
            chatSearchBox.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { CloseChatSearch(); e.Handled = true; }
                else if (e.Key == Key.Enter || e.Key == Key.Up || e.Key == Key.Down)
                {
                    if (chatSearchTimer.IsEnabled) RunChatSearch();
                    else StepChatHit(e.Key == Key.Down || (e.Key == Key.Enter && Keyboard.Modifiers == ModifierKeys.Shift) ? 1 : -1);
                    e.Handled = true;
                }
            };

            // ---- media browser
            mediaButton.Click += (s, e) => ShowMedia(false);
            Find<Button>("MediaClose").Click += (s, e) => mediaPanel.Visibility = Visibility.Collapsed;
            scopeThis.Checked += (s, e) => RefreshMedia();
            scopeAll.Checked += (s, e) => RefreshMedia();
            foreach (var chip in kindChips) chip.Checked += (s, e) => RefreshMedia();
            mediaSearch.TextChanged += (s, e) => { AutoDirection(mediaSearch); mediaTimer.Stop(); mediaTimer.Start(); };
            mediaList.PreviewMouseLeftButtonUp += (s, e) => OpenMedia(ItemFrom<MediaItem>(e.OriginalSource));
            photoGrid.PreviewMouseLeftButtonUp += (s, e) => OpenMedia(ItemFrom<MediaItem>(e.OriginalSource));
            mediaList.ContextMenu = new ContextMenu();
            photoGrid.ContextMenu = new ContextMenu();
            mediaList.ContextMenuOpening += OnMediaMenu;
            photoGrid.ContextMenuOpening += OnMediaMenu;

            // ---- service events
            svc.ProfileChanged += UpdateMe;
            svc.PeersChanged += () => { RefreshList(); UpdateEmptyHint(); };
            svc.ActivityChanged += RefreshList;
            svc.Notify += OnNotify;

            // ---- window
            if (svc.Settings.WindowWidth >= 780 && svc.Settings.WindowHeight >= 500)
            {
                W.Width = Math.Min(svc.Settings.WindowWidth, SystemParameters.WorkArea.Width);
                W.Height = Math.Min(svc.Settings.WindowHeight, SystemParameters.WorkArea.Height);
            }
            W.SourceInitialized += (s, e) => Theme.ApplyTitleBar(W);
            W.Activated += (s, e) =>
            {
                svc.AppActive = true;
                if (current != null) { current.Unread = 0; svc.MarkRead(current); }
                UpdateUnreadBadge();
            };
            W.Deactivated += (s, e) => { svc.AppActive = false; CloseMention(); };
            W.LocationChanged += (s, e) => CloseMention();
            W.Closing += OnClosing;
            W.StateChanged += (s, e) => { if (W.WindowState != WindowState.Minimized) restoreState = W.WindowState; };
            W.PreviewKeyDown += OnWindowKey;

            badge = MakeBadge();
            W.TaskbarItemInfo = new TaskbarItemInfo();

            if (!demo)
            {
                tray = new Tray(Res.TrayIcon());
                tray.PeopleProvider = () => svc.OnlinePeers.ToList();
                tray.StatusProvider = () => svc.Settings.Status;
                tray.OpenRequested += ShowFromTray;
                tray.QuitRequested += Quit;
                tray.StatusRequested += st => svc.SetStatus(st);
                tray.PersonRequested += p => { ShowFromTray(); Open(svc.ConversationWith(p)); };
                tray.BalloonClicked += tag =>
                {
                    ShowFromTray();
                    var c = tag as Conversation;
                    if (c != null && svc.Conversations.Contains(c)) Open(c);
                };
            }

            UpdateMe();
            UpdateEmptyHint();
        }

        DispatcherTimer Timer(int ms, Action tick)
        {
            var t = new DispatcherTimer(DispatcherPriority.Background, W.Dispatcher) { Interval = TimeSpan.FromMilliseconds(ms) };
            t.Tick += (s, e) => { t.Stop(); tick(); };
            return t;
        }

        static void AutoDirection(TextBox box)
        {
            var dir = Util.IsRtl(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            if (box.FlowDirection != dir) box.FlowDirection = dir;
        }

        void OnWindowKey(object s, KeyEventArgs e)
        {
            var mods = Keyboard.Modifiers;
            if (selectMode && e.Key == Key.Escape)
            {
                ExitSelect();
                e.Handled = true;
                return;
            }
            if (e.Key == Key.F && mods == ModifierKeys.Control)
            {
                if (current != null) OpenChatSearch();
                else FocusGlobalSearch();
                e.Handled = true;
            }
            else if ((e.Key == Key.K && mods == ModifierKeys.Control) || (e.Key == Key.F && mods == (ModifierKeys.Control | ModifierKeys.Shift)))
            {
                FocusGlobalSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && mediaPanel.Visibility == Visibility.Visible && !mediaSearch.IsKeyboardFocused)
            {
                mediaPanel.Visibility = Visibility.Collapsed;
                e.Handled = true;
            }
        }

        void FocusGlobalSearch()
        {
            searchBox.Focus();
            searchBox.SelectAll();
        }

        void ShowToast(string text)
        {
            EmojiText.SetInline(toastText, text);
            toast.Visibility = Visibility.Visible;
            toastTimer.Stop();
            toastTimer.Start();
        }

        // ---------------------------------------------------------------- sidebar

        class ConvSorter : IComparer
        {
            public int Compare(object a, object b)
            {
                return ChatService.CompareForList((Conversation)a, (Conversation)b);
            }
        }

        bool FilterConv(object o)
        {
            var c = (Conversation)o;
            var q = Util.Normalize(searchBox.Text.Trim());
            if (q.Length > 0)
            {
                return Util.Normalize(c.Title).Contains(q)
                    || (c.Peer != null && Util.Normalize(c.Peer.Host).Contains(q));
            }
            if (showOffline.IsChecked != true && !c.IsOnline && c != current && !c.HasUnread) return false;
            return true;
        }

        void RefreshList()
        {
            suppressSelection = true;
            try
            {
                view.Refresh();
                convList.SelectedItem = current;
            }
            finally { suppressSelection = false; }
        }

        void RunGlobalSearch()
        {
            var q = searchBox.Text.Trim();
            if (q.Length < 2)
            {
                hitList.ItemsSource = null;
                listRow.Height = new GridLength(1, GridUnitType.Star);
                hitsRow.Height = new GridLength(0);
                convList.MaxHeight = double.PositiveInfinity;
                return;
            }
            var hits = svc.Search(q, null, 200);
            hitList.ItemsSource = hits;
            hitsHeader.Text = hits.Count == 0 ? "No messages found"
                            : hits.Count >= 200 ? "Messages · showing the latest 200"
                            : "Messages · " + hits.Count;
            listRow.Height = GridLength.Auto;
            convList.MaxHeight = 220;
            hitsRow.Height = new GridLength(1, GridUnitType.Star);
        }

        void OnSearchKey(object s, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                searchBox.Clear();
                RunGlobalSearch();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                var first = view.Cast<Conversation>().FirstOrDefault();
                if (first != null) { Open(first); composer.Focus(); }
                e.Handled = true;
            }
            else if (e.Key == Key.Down && hitList.Items.Count > 0)
            {
                hitList.SelectedIndex = 0;
                var item = hitList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem;
                if (item != null) item.Focus();
                e.Handled = true;
            }
        }

        void UpdateMe()
        {
            var s = svc.Settings;
            meName.Text = s.Name;
            meInitials.Text = Util.Initials(s.Name);
            meAvatar.Fill = Brush(Util.AvatarColor(s.Id));
            meDot.Fill = Brush(Util.StatusColor(s.Status));
            meStatus.Text = string.IsNullOrEmpty(s.Note) ? Util.StatusLabel(s.Status) : Util.StatusLabel(s.Status) + " · " + s.Note;
            var photo = svc.MyAvatarPath;
            var conv = (IValueConverter)Application.Current.Resources["ThumbConv"];
            var img = photo != null ? conv.Convert(photo, typeof(ImageSource), "96", null) as ImageSource : null;
            mePhoto.Fill = img != null ? new ImageBrush(img) { Stretch = Stretch.UniformToFill } : null;
            mePhoto.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed;
            UpdateUnreadBadge();
        }

        void ChangePhoto()
        {
            var data = Dialogs.ChoosePhoto(W);
            if (data != null) svc.SetAvatar(data);
        }

        void UpdateEmptyHint()
        {
            int n = svc.OnlineCount;
            emptyHint.Text = n == 0
                ? "No one else is online yet. Colleagues running Pejvak Messenger on this network appear on the left automatically, usually within a second."
                : (n == 1 ? "1 colleague is" : n + " colleagues are") + " online right now. Pick someone on the left, or post to Everyone.";
        }

        void ShowStatusMenu()
        {
            var menu = new ContextMenu();
            foreach (var st in new[] { "available", "away", "busy" })
            {
                var status = st;
                var item = new MenuItem { Header = Util.StatusLabel(st), Icon = Dot(st) };
                if (svc.Settings.Status == st) item.FontWeight = FontWeights.SemiBold;
                item.Click += (s, e) => svc.SetStatus(status);
                menu.Items.Add(item);
            }
            menu.Items.Add(new Separator());
            AddItem(menu, string.IsNullOrEmpty(svc.Settings.Note) ? "Set a status message…" : "Change status message…", EditNote);
            if (!string.IsNullOrEmpty(svc.Settings.Note))
                AddItem(menu, "Clear status message", () => svc.UpdateProfile(svc.Settings.Name, ""));
            menu.Items.Add(new Separator());
            AddItem(menu, svc.MyAvatarPath == null ? "Add a profile photo…" : "Change profile photo…", ChangePhoto);
            if (svc.MyAvatarPath != null) AddItem(menu, "Remove profile photo", () => svc.SetAvatar(null));
            menu.PlacementTarget = meButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        void ShowNewMenu()
        {
            var menu = new ContextMenu();
            AddItem(menu, "New group…", NewGroup);
            AddItem(menu, "New channel…", NewChannel);
            menu.PlacementTarget = newButton;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        }

        // Menu icons, picked by how the item's label starts (first match wins).
        static readonly string[,] MenuGlyphs =
        {
            { "Block", "" }, { "Unblock", "" }, { "Unpin chat", "" }, { "Pin chat", "" },
            { "Share my screen","" }, { "Stop sharing", "" }, { "Watch screen", "" }, { "Ask to see", "" },
            { "Edit", "" },
            { "Reply", "" }, { "Forward", "" }, { "Unpin", "" }, { "Pin", "" },
            { "Select", "" }, { "Copy link", "" }, { "Copy", "" }, { "Open link", "" },
            { "Open received", "" }, { "Open", "" }, { "Show in folder", "" }, { "Show in chat", "" },
            { "Save to Saved", "" }, { "Remove from Saved", "" }, { "Delete", "" },
            { "Search", "" }, { "Shared media", "" }, { "Send a file", "" }, { "Save a file", "" },
            { "Send files", "" }, { "Save files", "" }, { "Send a folder", "" }, { "Save a folder", "" },
            { "Buzz", "" }, { "Export", "" }, { "Clear", "" }, { "Leave", "" }, { "Close channel", "" },
            { "New group", "" }, { "New channel", "" }, { "Set a status", "" }, { "Change status", "" },
            { "Add a profile photo", "" }, { "Change profile photo", "" }, { "Remove profile photo", "" }
        };
        static readonly string[] DangerPrefixes = { "Delete", "Remove", "Clear", "Leave", "Close channel", "Block" };

        static MenuItem AddItem(ItemsControl menu, string header, Action click)
        {
            var item = new MenuItem { Header = header };
            for (int i = 0; i < MenuGlyphs.GetLength(0); i++)
            {
                if (!header.StartsWith(MenuGlyphs[i, 0], StringComparison.Ordinal)) continue;
                var icon = new TextBlock { Text = MenuGlyphs[i, 1], FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
                icon.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
                bool danger = DangerPrefixes.Any(p => header.StartsWith(p, StringComparison.Ordinal));
                icon.SetResourceReference(TextBlock.ForegroundProperty, danger ? "Danger" : "SubText");
                item.Icon = icon;
                break;
            }
            if (DangerPrefixes.Any(p => header.StartsWith(p, StringComparison.Ordinal))) item.Tag = "danger";
            item.Click += (s, e) => click();
            menu.Items.Add(item);
            return item;
        }

        void EditNote()
        {
            var r = Dialogs.Prompt(W, "Status message", "Let colleagues know what you're up to, e.g. \"Working from home\" or \"Back at 2\".", svc.Settings.Note, "Save");
            if (r != null) svc.UpdateProfile(svc.Settings.Name, r);
        }

        void OpenSettings()
        {
            if (Dialogs.ShowSettings(W, svc, updater))
            {
                Theme.Apply(svc.Settings.Dark);
                Theme.ApplyFont(svc.Settings.FontName, svc.Settings.FontSize);
                UpdateMe();
            }
        }

        void NewGroup()
        {
            var r = Dialogs.NewConversation(W, svc, false);
            if (r != null) Open(svc.CreateGroup(r.Name, r.People));
        }

        void NewChannel()
        {
            var r = Dialogs.NewConversation(W, svc, true);
            if (r != null) Open(svc.CreateChannel(r.Name, r.Everyone, r.People));
        }

        // ---------------------------------------------------------------- conversation

        public void Open(Conversation c)
        {
            if (current != null)
            {
                current.Messages.CollectionChanged -= OnMessagesChanged;
                drafts[current] = composer.Text;
            }
            bool switched = current != c;
            current = c;
            svc.ActiveConversation = c;
            svc.EnsureHistory(c);
            c.Unread = 0;
            chatPane.DataContext = c;
            UpdateScreenButton();
            ShowMessageList(c);
            OnChatOpened(c);
            c.Messages.CollectionChanged += OnMessagesChanged;
            emptyState.Visibility = Visibility.Collapsed;
            chatPane.Visibility = Visibility.Visible;
            if (switched)
            {
                CloseChatSearch(false);
                ClearReply();
                CloseMention();
                mentionIds.Clear();
                ExitSelect();
            }
            if (W.IsActive) svc.MarkRead(c);

            string draft;
            restoringDraft = true;
            composer.Text = drafts.TryGetValue(c, out draft) ? draft : "";
            composer.CaretIndex = composer.Text.Length;
            restoringDraft = false;

            if (convList.SelectedItem != c)
            {
                suppressSelection = true;
                convList.SelectedItem = c;
                suppressSelection = false;
            }
            ScrollToEndLater();
            if (!demo && c.CanPost) composer.Focus();
            UpdateUnreadBadge();
            if (mediaPanel.Visibility == Visibility.Visible && scopeThis.IsChecked == true) RefreshMedia();
            scopeThis.IsEnabled = true;
        }

        /// Each recently viewed chat keeps its own ready-made message list, so switching back to it is instant
        /// instead of rebuilding every bubble (which took about a second in long chats).
        const int KeepLists = 15;

        void ShowMessageList(Conversation c)
        {
            ItemsControl list;
            if (!msgLists.TryGetValue(c, out list))
            {
                if (msgLists.Count == 0) msgContent.Children.Remove(msgList); // the empty placeholder from the layout
                list = new MessageList { ItemTemplate = (DataTemplate)W.FindResource("MsgTemplate"), Focusable = false, ItemsSource = c.Messages };
                msgLists[c] = list;
                msgContent.Children.Add(list);
            }
            msgListOrder.Remove(c);
            msgListOrder.Add(c);
            while (msgListOrder.Count > KeepLists)
            {
                var old = msgListOrder[0];
                msgListOrder.RemoveAt(0);
                ItemsControl gone;
                if (msgLists.TryGetValue(old, out gone))
                {
                    msgLists.Remove(old);
                    msgContent.Children.Remove(gone);
                    gone.ItemsSource = null;
                }
            }
            foreach (var kv in msgLists) kv.Value.Visibility = kv.Key == c ? Visibility.Visible : Visibility.Collapsed;
            msgList = list;
        }

        void CloseConversation()
        {
            if (current != null) current.Messages.CollectionChanged -= OnMessagesChanged;
            current = null;
            svc.ActiveConversation = null;
            chatPane.DataContext = null;
            chatPane.Visibility = Visibility.Collapsed;
            emptyState.Visibility = Visibility.Visible;
            scopeThis.IsEnabled = false;
            if (mediaPanel.Visibility == Visibility.Visible) { scopeAll.IsChecked = true; RefreshMedia(); }
        }

        void OnMessagesChanged(object s, NotifyCollectionChangedEventArgs e)
        {
            if (e.Action != NotifyCollectionChangedAction.Add || current == null) return;
            if (e.NewStartingIndex != current.Messages.Count - 1) return; // older history being inserted at the top
            var m = e.NewItems != null && e.NewItems.Count > 0 ? e.NewItems[0] as ChatMessage : null;
            bool nearBottom = msgScroll.ScrollableHeight - msgScroll.VerticalOffset < 90;
            if (nearBottom || (m != null && m.Mine)) ScrollToEndLater();
        }

        void ScrollToEndLater()
        {
            W.Dispatcher.BeginInvoke(new Action(() => msgScroll.ScrollToEnd()), DispatcherPriority.Background);
        }

        void ShowOlder()
        {
            if (current == null) return;
            double before = msgScroll.ExtentHeight, offset = msgScroll.VerticalOffset;
            svc.RevealOlder(current, ChatService.PageSize);
            msgScroll.UpdateLayout();
            msgScroll.ScrollToVerticalOffset(offset + (msgScroll.ExtentHeight - before));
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
            W.Dispatcher.BeginInvoke(new Action(() =>
            {
                msgScroll.UpdateLayout();
                var el = msgList.ItemContainerGenerator.ContainerFromItem(m) as FrameworkElement;
                if (el == null) return;
                var pos = el.TransformToAncestor(msgContent).Transform(new Point(0, 0));
                double target = pos.Y + msgContent.Margin.Top - Math.Max(0, (msgScroll.ViewportHeight - el.ActualHeight) / 2);
                msgScroll.ScrollToVerticalOffset(Math.Max(0, target));
            }), DispatcherPriority.Background);
        }

        void SendComposer()
        {
            if (current == null || !current.CanPost || composer.Text.Trim().Length == 0) return;
            var text = composer.Text;
            var mentions = mentionIds.Where(kv => text.Contains("@" + kv.Key)).Select(kv => kv.Value).ToList();
            if (editing != null) { svc.EditMessage(current, editing, text); CancelEdit(); return; }
            svc.SendText(current, text, replyTo, mentions, null, mustReadOn);
            SetMustRead(false);
            composer.Clear();
            mentionIds.Clear();
            ClearReply();
            composer.Focus();
        }

        // ---------------------------------------------------------------- multiple selection

        /// Ctrl+click starts selecting; while selecting, a plain click ticks/unticks a message.
        void OnMessagesMouseDown(object s, MouseButtonEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (!selectMode && !ctrl) return;
            var m = ItemFrom<ChatMessage>(e.OriginalSource);
            if (m == null || m.IsSystem) return;
            ToggleSelect(m);
            e.Handled = true;
        }

        void ToggleSelect(ChatMessage m)
        {
            if (current == null || m == null || m.IsSystem) return;
            m.Selected = !m.Selected;
            if (m.Selected) selected.Add(m);
            else selected.Remove(m);
            if (selected.Count == 0) { ExitSelect(); return; }
            selectMode = true;
            selCount.Text = selected.Count == 1 ? "1 selected" : selected.Count + " selected";
            selSave.Visibility = current.IsSaved ? Visibility.Collapsed : Visibility.Visible;
            UpdateDeleteAll();
            selectBar.Visibility = Visibility.Visible;
        }

        void ExitSelect()
        {
            foreach (var m in selected) m.Selected = false;
            selected.Clear();
            selectMode = false;
            selectBar.Visibility = Visibility.Collapsed;
        }

        List<ChatMessage> SelectedInOrder()
        {
            if (current == null) return new List<ChatMessage>();
            return selected.Where(m => current.Messages.Contains(m)).OrderBy(m => current.Messages.IndexOf(m)).ToList();
        }

        void CopySelected()
        {
            var list = SelectedInOrder();
            if (list.Count == 0) return;
            string text;
            if (list.Count == 1 && list[0].IsText) text = list[0].Text;
            else
                text = string.Join(Environment.NewLine + Environment.NewLine, list.Select(m =>
                    "[" + m.TimeText + "] " + (m.Mine ? svc.Settings.Name : m.FromName) + ":" + Environment.NewLine +
                    (m.IsFile ? "📎 " + m.FileTitle : m.Text)));
            try { Clipboard.SetText(text); }
            catch { ShowToast("Couldn't copy. Try again"); return; }
            ShowToast(list.Count == 1 ? "Copied" : "Copied " + list.Count + " messages");
            ExitSelect();
        }

        void ForwardSelected()
        {
            var list = SelectedInOrder();
            if (list.Count == 0) return;
            var targets = Dialogs.Forward(W, svc, list, current);
            if (targets == null) return;
            int sent = 0;
            foreach (var m in list) if (svc.Forward(m, targets) > 0) sent++;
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

        void DeleteSelected()
        {
            var list = SelectedInOrder();
            if (list.Count == 0) return;
            var q = "Delete " + (list.Count == 1 ? "this message" : list.Count + " messages") + " from this PC?\n\nOther people keep their copy.";
            if (MessageBox.Show(W, q, Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var c = current;
            ExitSelect();
            foreach (var m in list) svc.DeleteMessage(c, m);
        }

        // ---------------------------------------------------------------- reply

        void SetReply(ChatMessage m)
        {
            if (current == null || !current.CanPost || m == null) return;
            replyTo = m;
            replyNameText.Text = "Replying to " + (m.Mine ? "yourself" : m.FromName);
            replyTextText.Text = ChatService.SnippetOf(m);
            replyTextText.FlowDirection = Util.IsRtl(replyTextText.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            replyBar.Visibility = Visibility.Visible;
            composer.Focus();
        }

        void ClearReply()
        {
            replyTo = null;
            replyBar.Visibility = Visibility.Collapsed;
        }

        void GoToMessage(string id)
        {
            var m = svc.FindMessage(current, id);
            if (m != null) JumpTo(m);
            else ShowToast("The original message isn't on this PC");
        }

        // ---------------------------------------------------------------- @mentions

        void UpdateMentionPopup()
        {
            if (current == null || current.Kind == ConvKind.Person || current.Kind == ConvKind.Saved) { CloseMention(); return; }
            var text = composer.Text;
            int caret = composer.CaretIndex;
            int at = caret > 0 ? text.LastIndexOf('@', caret - 1) : -1;
            if (at < 0 || (at > 0 && !char.IsWhiteSpace(text[at - 1])) || caret - at > 32) { CloseMention(); return; }
            var typed = text.Substring(at + 1, caret - at - 1);
            if (typed.Contains('\n')) { CloseMention(); return; }
            var q = Util.Normalize(typed);
            var people = svc.MentionCandidates(current).Where(p => q.Length == 0 || Util.Normalize(p.Name).Contains(q)).Take(8).ToList();
            if (people.Count == 0) { CloseMention(); return; }
            mentionStart = at;
            mentionList.ItemsSource = people;
            mentionList.SelectedIndex = 0;
            mentionPopup.IsOpen = true;
        }

        void CloseMention()
        {
            if (mentionPopup.IsOpen) mentionPopup.IsOpen = false;
            mentionStart = -1;
        }

        void InsertMention(Peer p)
        {
            if (mentionStart < 0) return;
            var text = composer.Text;
            int caret = Math.Max(composer.CaretIndex, mentionStart);
            var insert = "@" + p.Name + " ";
            restoringDraft = true;
            composer.Text = text.Substring(0, mentionStart) + insert + text.Substring(caret);
            composer.CaretIndex = mentionStart + insert.Length;
            restoringDraft = false;
            mentionIds[p.Name] = p.Id;
            CloseMention();
            composer.Focus();
        }

        void OnComposerKey(object s, KeyEventArgs e)
        {
            if (mentionPopup.IsOpen)
            {
                int n = mentionList.Items.Count;
                if (e.Key == Key.Down) { mentionList.SelectedIndex = (mentionList.SelectedIndex + 1) % n; mentionList.ScrollIntoView(mentionList.SelectedItem); e.Handled = true; return; }
                if (e.Key == Key.Up) { mentionList.SelectedIndex = (mentionList.SelectedIndex - 1 + n) % n; mentionList.ScrollIntoView(mentionList.SelectedItem); e.Handled = true; return; }
                if (e.Key == Key.Enter || e.Key == Key.Tab)
                {
                    var p = mentionList.SelectedItem as Peer;
                    if (p != null) InsertMention(p);
                    e.Handled = true;
                    return;
                }
                if (e.Key == Key.Escape) { CloseMention(); e.Handled = true; return; }
            }
            if (e.Key == Key.Escape && editing != null) { CancelEdit(); e.Handled = true; return; }
            if (e.Key == Key.Escape && replyTo != null) { ClearReply(); e.Handled = true; return; }
            if (e.Key == Key.Up && composer.Text.Length == 0 && editing == null && EditLast()) { e.Handled = true; return; }
            if (e.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
            {
                e.Handled = true;
                SendComposer();
            }
            else if (e.Key == Key.V && Keyboard.Modifiers == ModifierKeys.Control && current != null && current.CanSendFiles)
            {
                try
                {
                    if (Clipboard.ContainsFileDropList())
                    {
                        e.Handled = true;
                        SendFiles(Clipboard.GetFileDropList().Cast<string>().ToArray());
                    }
                    else if (!Clipboard.ContainsText())
                    {
                        // A screenshot (Win+Shift+S, Print Screen) or "Copy image" from a browser or app.
                        // Copied text wins: Excel and Word put a picture on the clipboard next to the text.
                        var path = SaveClipboardImage();
                        if (path != null)
                        {
                            e.Handled = true;
                            SendFiles(new[] { path });
                        }
                    }
                }
                catch (Exception ex) { Log.Write("paste: " + ex.Message); }
            }
        }

        /// Saves the picture on the clipboard as a PNG in "Pasted images" (in the received-files folder), or returns null.
        string SaveClipboardImage()
        {
            byte[] png = null;
            // Prefer the PNG format (keeps transparency); otherwise convert the bitmap.
            var data = System.Windows.Forms.Clipboard.GetDataObject();
            if (data != null && data.GetDataPresent("PNG"))
            {
                var s = data.GetData("PNG") as Stream;
                if (s != null) using (var ms = new MemoryStream()) { s.CopyTo(ms); png = ms.ToArray(); }
            }
            if (png == null || !Util.LooksLikeImage(png))
            {
                if (!System.Windows.Forms.Clipboard.ContainsImage()) return null;
                using (var img = System.Windows.Forms.Clipboard.GetImage())
                {
                    if (img == null) return null;
                    using (var ms = new MemoryStream()) { img.Save(ms, System.Drawing.Imaging.ImageFormat.Png); png = ms.ToArray(); }
                }
            }
            var dir = System.IO.Path.Combine(svc.DownloadDir(), "Pasted images");
            Directory.CreateDirectory(dir);
            var path = System.IO.Path.Combine(dir, "Pasted image " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture) + ".png");
            for (int i = 2; File.Exists(path); i++) path = System.IO.Path.Combine(dir, System.IO.Path.GetFileNameWithoutExtension(path).Split('(')[0].TrimEnd() + " (" + i + ").png");
            File.WriteAllBytes(path, png);
            return path;
        }

        void ShowConvMenu()
        {
            if (current == null) return;
            var c = current;
            var menu = new ContextMenu();
            AddItem(menu, "Search in this chat", OpenChatSearch);
            AddItem(menu, "Shared media, files and links", () => ShowMedia(false));
            if (c.CanSendFiles && c.CanPost)
            {
                AddItem(menu, c.IsSaved ? "Save a file…" : "Send a file…", PickFiles);
                AddItem(menu, c.IsSaved ? "Save a folder…" : "Send a folder…", PickFolder);
            }
            if (c.Kind == ConvKind.Person) AddItem(menu, "Buzz", Buzz);
            AddScreenItems(menu, c);
            AddChatItems(menu, c);
            AddItem(menu, "Open received files folder", () =>
            {
                try
                {
                    var dir = svc.DownloadDir();
                    Directory.CreateDirectory(dir);
                    Process.Start("explorer.exe", "\"" + dir + "\"");
                }
                catch (Exception ex) { MessageBox.Show(W, ex.Message, Brand.Name); }
            });
            AddItem(menu, "Export chat as text…", () => ExportChat(c));
            menu.Items.Add(new Separator());
            AddItem(menu, c.IsSaved ? "Clear all saved messages…" : "Clear chat history on this PC…", () =>
            {
                var q = c.IsSaved ? "Delete everything in Saved messages?"
                                  : "Delete the chat history with " + c.Title + " from this PC?\n\nOther people keep their copy.";
                if (MessageBox.Show(W, q, "Clear history", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    svc.ClearHistory(c);
            });
            if (c.Kind == ConvKind.Group)
            {
                AddItem(menu, "Leave group…", () =>
                {
                    if (MessageBox.Show(W, "Leave " + c.Title + "? You'll stop getting its messages and its history will be removed from this PC.",
                                        "Leave group", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                    CloseConversation();
                    svc.LeaveGroup(c);
                });
            }
            if (c.Kind == ConvKind.Channel)
                AddItem(menu, c.IsAdmin ? "Close channel…" : "Leave channel…", () => LeaveChannel(c));
            menu.PlacementTarget = convMenuButton;
            menu.Placement = PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        void LeaveChannel(Conversation c)
        {
            var q = c.IsAdmin
                ? "Close " + c.Title + "? Followers who are online will be told it's closed, and it will be removed from this PC."
                : "Leave " + c.Title + "? You'll stop receiving its posts and its history will be removed from this PC.";
            if (MessageBox.Show(W, q, c.IsAdmin ? "Close channel" : "Leave channel", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;
            CloseConversation();
            svc.LeaveChannel(c);
        }

        void ExportChat(Conversation c)
        {
            var name = string.Join("_", c.Title.Split(System.IO.Path.GetInvalidFileNameChars()));
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Export chat",
                FileName = Brand.Name + " - " + name + ".txt",
                Filter = "Text file (*.txt)|*.txt"
            };
            if (dlg.ShowDialog(W) != true) return;
            try
            {
                File.WriteAllText(dlg.FileName, svc.ExportText(c), new System.Text.UTF8Encoding(true));
                ShowToast("Chat exported");
            }
            catch (Exception ex) { MessageBox.Show(W, ex.Message, Brand.Name); }
        }

        // ---------------------------------------------------------------- per-chat search

        void OpenChatSearch()
        {
            if (current == null) return;
            chatSearchBar.Visibility = Visibility.Visible;
            chatSearchBox.Focus();
            chatSearchBox.SelectAll();
        }

        void CloseChatSearch() { CloseChatSearch(true); }

        void CloseChatSearch(bool focusComposer)
        {
            chatSearchTimer.Stop();
            chatSearchBar.Visibility = Visibility.Collapsed;
            chatSearchBox.Text = "";
            chatSearchCount.Text = "";
            chatHits = new List<SearchHit>();
            if (highlighted != null) { highlighted.Highlight = false; highlighted = null; }
            if (focusComposer && current != null && current.CanPost) composer.Focus();
        }

        void RunChatSearch()
        {
            chatSearchTimer.Stop();
            if (current == null) return;
            var q = chatSearchBox.Text.Trim();
            if (q.Length == 0)
            {
                chatHits = new List<SearchHit>();
                chatSearchCount.Text = "";
                return;
            }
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
            if (chatHits.Count == 0) { chatSearchCount.Text = "No results"; return; }
            chatSearchCount.Text = (chatHitIndex + 1) + " of " + chatHits.Count;
            JumpTo(chatHits[chatHitIndex].Msg);
        }

        // ---------------------------------------------------------------- message actions

        static T ItemFrom<T>(object source) where T : class
        {
            var d = source as DependencyObject;
            while (d != null)
            {
                var fe = d as FrameworkElement;
                if (fe != null && fe.DataContext is T) return (T)fe.DataContext;
                var fce = d as FrameworkContentElement;
                if (fce != null && fce.DataContext is T) return (T)fce.DataContext;
                d = Parent(d);
            }
            return null;
        }

        static DependencyObject Parent(DependencyObject d)
        {
            if (d is Visual || d is System.Windows.Media.Media3D.Visual3D) return VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
            return LogicalTreeHelper.GetParent(d);
        }

        static T Ancestor<T>(object source) where T : DependencyObject
        {
            var d = source as DependencyObject;
            while (d != null && !(d is T)) d = Parent(d);
            return d as T;
        }

        void OnMessageMenu(object s, ContextMenuEventArgs e)
        {
            var m = ItemFrom<ChatMessage>(e.OriginalSource);
            if (m == null || m.IsSystem || current == null) { e.Handled = true; return; }
            var c = current;
            var box = Ancestor<TextBox>(e.OriginalSource);
            var rich = Ancestor<RichTextBox>(e.OriginalSource);
            var selection = box != null && box.SelectionLength > 0 ? box.SelectedText : rich != null ? EmojiText.SelectedText(rich) : "";
            msgMenu.Items.Clear();
            if (m.IsDeleted)
            {
                AddItem(msgMenu, "Delete for me", () => svc.DeleteMessage(c, m));
                return;
            }
            if (m.IsScreen)
            {
                if (m.CanWatch) AddItem(msgMenu, "Watch screen", () => WatchScreen(m));
                if (m.CanStopShare) AddItem(msgMenu, "Stop sharing", svc.StopShare);
                if (msgMenu.Items.Count > 0) msgMenu.Items.Add(new Separator());
                AddItem(msgMenu, "Delete for me", () => svc.DeleteMessage(c, m));
                return;
            }
            AddReactionRow(c, m);
            if (c.CanPost) AddItem(msgMenu, "Reply", () => SetReply(m));
            if (svc.CanEdit(c, m)) AddItem(msgMenu, "Edit", () => StartEdit(m));
            AddItem(msgMenu, "Forward…", () =>
            {
                var targets = Dialogs.Forward(W, svc, new List<ChatMessage> { m }, c);
                if (targets == null) return;
                int n = svc.Forward(m, targets);
                ShowToast(n == 0 ? "Nothing was forwarded" : "Forwarded to " + (n == 1 ? targets[0].Title : n + " chats"));
            });
            AddItem(msgMenu, "Select", () => { if (!m.Selected) ToggleSelect(m); });
            if (c.CanPin)
            {
                bool pinned = c.Pins.Any(p => p.MsgId == m.Id);
                AddItem(msgMenu, pinned ? "Unpin" : "Pin", () => svc.PinMessage(c, m, !pinned));
            }
            if (m.IsText)
            {
                AddItem(msgMenu, selection.Length > 0 ? "Copy selection" : "Copy text", () =>
                {
                    try { Clipboard.SetText(selection.Length > 0 ? selection : m.Text); } catch { }
                });
                var link = Util.FindLinks(m.Text).FirstOrDefault();
                if (link != null) AddItem(msgMenu, "Open link", () => OpenLink(link));
            }
            if (m.ShowGif) AddGifItems(msgMenu, m);
            if (m.ShowGif && m.CanCancel && m.FileState != "shared") AddItem(msgMenu, "Cancel sending", () => svc.CancelFile(m));
            if (m.IsFile && m.CanOpen)
            {
                AddItem(msgMenu, "Open", () => OpenFile(m.LocalPath, false));
                AddItem(msgMenu, "Show in folder", () => OpenFile(m.LocalPath, true));
            }
            if (!c.IsSaved)
                AddItem(msgMenu, "Save to Saved messages", () => { svc.SaveToSaved(c, m); ShowToast("Saved to Saved messages"); });
            msgMenu.Items.Add(new Separator());
            AddItem(msgMenu, c.IsSaved ? "Remove from Saved messages" : "Delete for me", () => svc.DeleteMessage(c, m));
            if (svc.CanDeleteForEveryone(c, m))
                AddItem(msgMenu, "Delete for everyone…", () =>
                {
                    var who = c.Kind == ConvKind.Person ? c.Title : "everyone in " + c.Title;
                    if (MessageBox.Show(W, "Delete this message for you and " + who + "?\n\nThey'll see \"This message was deleted\" instead." +
                                        (c.Kind == ConvKind.Everyone ? "\n\nPeople who are offline now may keep their copy." : ""),
                                        Brand.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                        svc.DeleteForEveryone(c, m);
                });
        }

        /// Pin / block, from the chat's ⋯ menu or a right-click in the chat list.
        void AddChatItems(ItemsControl menu, Conversation c)
        {
            AddItem(menu, c.IsPinned ? "Unpin chat" : "Pin chat to the top", () => svc.SetPinned(c, !c.IsPinned));
            if (c.Kind == ConvKind.Person && c.Peer != null)
            {
                var p = c.Peer;
                if (c.IsBlocked) AddItem(menu, "Unblock " + p.Name, () => svc.SetBlocked(p, false));
                else AddItem(menu, "Block " + p.Name + "…", () =>
                {
                    if (MessageBox.Show(W, "Block " + p.Name + "?\n\nThey won't be able to message you one-to-one, send you files, buzz you or ask for your screen. " +
                                        "They aren't told. You can unblock them at any time.", Brand.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) == MessageBoxResult.OK)
                        svc.SetBlocked(p, true);
                });
            }
        }

        /// Opens \\their-IP in File Explorer: the folders they share on the network (Windows asks for a password if needed).
        void OnSharesFailed(string ip, Exception ex)
        {
            MessageBox.Show(W, "Couldn't open \\\\" + ip + ".\n\n" + ex.Message, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        void OpenShares(Conversation c)
        {
            var ip = c != null ? c.HeaderIp : null;
            if (ip == null) return;
            try { Process.Start("explorer.exe", "\\\\" + ip); }
            catch (Exception ex) { OnSharesFailed(ip, ex); }
        }

        void OnConvListRightClick(object s, MouseButtonEventArgs e)
        {
            var c = ItemFrom<Conversation>(e.OriginalSource);
            if (c == null) return;
            var menu = new ContextMenu();
            AddChatItems(menu, c);
            menu.PlacementTarget = convList;
            menu.Placement = PlacementMode.MousePoint;
            menu.IsOpen = true;
            e.Handled = true;
        }

        void OnMessageButton(object s, RoutedEventArgs e)
        {
            var b = e.OriginalSource as Button;
            if (b == null) return;
            var chip = b.DataContext as ReactionChip;
            if (chip != null && current != null) { svc.ToggleReaction(current, chip.Msg, chip.Emoji); return; }
            var m = b.DataContext as ChatMessage;
            if (m == null) return;
            if ((b.Tag as string) == "ack") { svc.ConfirmRead(current, m); return; }
            switch (b.Tag as string)
            {
                case "copy": CopyMessage(m); break;
                case "card": if (m.Card != null) OpenLink(m.Card.Url); break;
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

        void CopyMessage(ChatMessage m)
        {
            if (m == null || string.IsNullOrEmpty(m.Text)) return;
            try { Clipboard.SetText(m.Text); }
            catch { ShowToast("Couldn't copy. Try again"); return; }
            m.Copied = true;
            var t = new DispatcherTimer(DispatcherPriority.Background, W.Dispatcher) { Interval = TimeSpan.FromSeconds(1.6) };
            t.Tick += (s, e) => { t.Stop(); m.Copied = false; };
            t.Start();
        }

        void OpenFile(string path, bool inFolder)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Process.Start("explorer.exe", inFolder ? "/select,\"" + path + "\"" : "\"" + path + "\"");
                    return;
                }
                if (!File.Exists(path))
                {
                    MessageBox.Show(W, "That file has been moved or deleted.", Brand.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }
                if (inFolder)
                {
                    Process.Start("explorer.exe", "/select,\"" + path + "\"");
                    return;
                }
                if (Util.IsRisky(path) &&
                    MessageBox.Show(W, System.IO.Path.GetFileName(path) + " is a program or script.\n\nOnly open it if you were expecting it and trust the sender. Open anyway?",
                                    Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                    return;
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch (Exception ex) { MessageBox.Show(W, ex.Message, Brand.Name); }
        }

        void OpenLink(string link)
        {
            var url = link.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "http://" + link : link;
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https")) return;
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show(W, ex.Message, Brand.Name); }
        }

        // ---------------------------------------------------------------- files

        void PickFiles()
        {
            if (current == null || !current.CanSendFiles) return;
            var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = current.IsSaved ? "Save files to Saved messages" : "Send files to " + current.Title };
            if (dlg.ShowDialog(W) == true) SendFiles(dlg.FileNames);
        }

        void SendFiles(string[] paths)
        {
            if (current == null || !current.CanSendFiles || paths == null || paths.Length == 0) return;
            if (!current.IsOnline)
            {
                MessageBox.Show(W, current.Title + " is offline. Files can only be sent while they're online.", Brand.Name,
                                MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            foreach (var p in paths) svc.SendFile(current, p); // folders are zipped and unpacked automatically
        }

        void ShowAttachMenu()
        {
            if (current == null || !current.CanSendFiles) return;
            var menu = new ContextMenu();
            AddItem(menu, current.IsSaved ? "Save files…" : "Send files…", PickFiles);
            AddItem(menu, current.IsSaved ? "Save a folder…" : "Send a folder…", PickFolder);
            menu.PlacementTarget = attachButton;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        }

        void PickFolder()
        {
            if (current == null || !current.CanSendFiles) return;
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = current.IsSaved ? "Pick a folder to keep in Saved messages" : "Pick a folder to send to " + current.Title,
                ShowNewFolderButton = false
            })
            {
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) SendFiles(new[] { dlg.SelectedPath });
            }
        }

        // ---------------------------------------------------------------- buzz & pins

        void Buzz()
        {
            if (current == null || current.Kind != ConvKind.Person) return;
            if (!current.IsOnline) { ShowToast(current.Title + " is offline"); return; }
            if (!svc.SendBuzz(current))
            {
                ShowToast("You can buzz " + current.Title + " again in " + svc.BuzzWait(current) + " s");
                return;
            }
            Shake(6, null);
        }

        void OnBuzzed(Conversation c, Peer p)
        {
            UpdateUnreadBadge();
            if (demo || svc.Settings.Status == "busy") return; // Busy: the buzz is logged in the chat, but no shaking
            ShowQuietly();
            if (W.WindowState == WindowState.Minimized) W.WindowState = restoreState;
            Open(c); // show the chat the buzz came from
            W.Topmost = true;
            Sound.Buzz();
            if (!W.IsActive) Native.Flash(W);
            Shake(14, () => W.Topmost = false);
            if (svc.Settings.Popups && tray != null && !W.IsActive) tray.Show(p.Name + " buzzed you", "⚡ Buzz!", c);
        }

        /// Shakes the window contents (works maximised too).
        void Shake(double strength, Action done)
        {
            var root = W.Content as FrameworkElement;
            if (root == null) { if (done != null) done(); return; }
            var tt = new TranslateTransform();
            root.RenderTransform = tt;
            double[] f = { -1, 1, -0.85, 0.85, -0.7, 0.7, -0.5, 0.5, -0.3, 0.3, -0.15, 0.15, 0 };
            int i = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Render, W.Dispatcher) { Interval = TimeSpan.FromMilliseconds(32) };
            timer.Tick += (s, e) =>
            {
                if (i >= f.Length)
                {
                    timer.Stop();
                    tt.X = 0; tt.Y = 0;
                    if (done != null) done();
                    return;
                }
                tt.X = f[i] * strength;
                tt.Y = (i % 3 == 0 ? 1 : -1) * Math.Abs(f[i]) * strength * 0.3;
                i++;
            };
            timer.Start();
        }

        void OpenPin()
        {
            if (current == null || current.CurrentPin == null) return;
            GoToMessage(current.CurrentPin.MsgId);
            current.NextPin(); // the next click shows the previous pin, like a carousel
        }

        DateTime lastDragOver;
        DispatcherTimer dropWatch;

        void OnDragOver(object s, DragEventArgs e)
        {
            bool files = e.Data.GetDataPresent(DataFormats.FileDrop);
            bool ok = files && current != null && current.CanSendFiles;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            if (files)
            {
                dropText.Text = ok ? (current.IsSaved ? "Drop to save" : "Drop to send to " + current.Title)
                                   : "Files can only be sent in one-to-one chats";
                ShowDropOverlay();
            }
            e.Handled = true;
        }

        /// While a file is dragged over the chat, Windows reports it several times a second. When those reports stop
        /// (it was dragged out and dropped elsewhere, or the drag was cancelled), hide the overlay: "leaving" alone
        /// isn't reliable, since a quick move out reports a last position well inside the window.
        void ShowDropOverlay()
        {
            lastDragOver = DateTime.UtcNow;
            dropOverlay.Visibility = Visibility.Visible;
            if (dropWatch == null)
            {
                dropWatch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
                dropWatch.Tick += (s, e) => { if ((DateTime.UtcNow - lastDragOver).TotalMilliseconds > 500) HideDropOverlay(); };
            }
            dropWatch.Start();
        }

        void HideDropOverlay()
        {
            dropOverlay.Visibility = Visibility.Collapsed;
            if (dropWatch != null) dropWatch.Stop();
        }

        void OnDrop(object s, DragEventArgs e)
        {
            HideDropOverlay();
            e.Handled = true;
            if (current == null || !current.CanSendFiles || !e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            SendFiles(e.Data.GetData(DataFormats.FileDrop) as string[]);
        }

        // ---------------------------------------------------------------- media browser

        void ShowMedia(bool allChats)
        {
            scopeThis.IsEnabled = current != null;
            if (allChats || current == null) scopeAll.IsChecked = true;
            else scopeThis.IsChecked = true;
            mediaPanel.Visibility = Visibility.Visible;
            RefreshMedia();
        }

        void RefreshMedia()
        {
            mediaTimer.Stop();
            if (mediaPanel.Visibility != Visibility.Visible) return;
            bool all = scopeAll.IsChecked == true || current == null;
            var chip = kindChips.FirstOrDefault(k => k.IsChecked == true);
            var kind = chip != null ? (string)chip.Tag : "all";
            var q = Util.Normalize(mediaSearch.Text.Trim());
            var items = svc.Media(all ? null : current)
                .Where(i => (kind == "all" || i.Kind == kind) && (q.Length == 0 || Util.Normalize(i.Title + " " + i.Subtitle).Contains(q)))
                .ToList();
            bool photos = kind == "photo";
            photoGrid.Visibility = photos ? Visibility.Visible : Visibility.Collapsed;
            mediaList.Visibility = photos ? Visibility.Collapsed : Visibility.Visible;
            photoGrid.ItemsSource = photos ? items : null;
            mediaList.ItemsSource = photos ? null : items;
            mediaTitle.Text = all ? "Shared media · all chats" : "Shared media · " + current.Title;
            mediaCount.Text = items.Count == 0 ? "" : items.Count + (items.Count == 1 ? " item" : " items");
            mediaEmpty.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            mediaEmpty.Text = q.Length > 0 ? "Nothing matches \"" + mediaSearch.Text.Trim() + "\"."
                            : "Nothing here yet. Files you send or receive, and links shared in messages, will show up here.";
        }

        void OpenMedia(MediaItem item)
        {
            if (item == null) return;
            if (item.Kind == "link") OpenLink(item.Url);
            else OpenFile(item.Path, false);
        }

        void OnMediaMenu(object s, ContextMenuEventArgs e)
        {
            var item = ItemFrom<MediaItem>(e.OriginalSource);
            var list = (ListBox)s;
            if (item == null) { e.Handled = true; return; }
            var menu = list.ContextMenu;
            menu.Items.Clear();
            AddItem(menu, item.Kind == "link" ? "Open link" : "Open", () => OpenMedia(item));
            if (item.Kind == "link") AddItem(menu, "Copy link", () => { try { Clipboard.SetText(item.Url); } catch { } });
            else AddItem(menu, "Show in folder", () => OpenFile(item.Path, true));
            AddItem(menu, "Show in chat", () =>
            {
                if (!svc.Conversations.Contains(item.Conv)) return;
                Open(item.Conv);
                JumpTo(item.Msg);
            });
        }

        // ---------------------------------------------------------------- notifications & window

        void OnNotify(Conversation c, ChatMessage m)
        {
            UpdateUnreadBadge();
            if (demo) return;
            bool visible = W.IsVisible && W.WindowState != WindowState.Minimized;
            if (visible && W.IsActive && current == c) return;
            // Closed to the tray? Put it back on the taskbar (minimised, without taking focus) so the
            // unread badge and flashing button show there.
            if (!W.IsVisible && (svc.Settings.TaskbarOnMessage ?? true)) ShowInTaskbar();
            if (svc.Settings.Status == "busy") return;
            bool popup = svc.Settings.Popups && !(visible && W.IsActive);
            if (popup && tray != null)
            {
                var title = c.Kind == ConvKind.Person ? m.FromName : m.FromName + " in " + c.Title;
                var body = m.NotifyText;
                tray.Show(title, body, c);
            }
            else if (svc.Settings.Sounds) Sound.Play();
            if (W.IsVisible && !W.IsActive) Native.Flash(W);
        }

        void ShowInTaskbar()
        {
            if (W.IsVisible) return;
            W.WindowState = WindowState.Minimized;
            ShowQuietly();
            UpdateUnreadBadge();
        }

        /// The window size to go back to after being minimised (Normal or Maximized).
        WindowState restoreState = WindowState.Normal;

        /// Shows the window without taking the keyboard focus. WPF refuses to do that for a maximised window
        /// ("Cannot show Window when ShowActivated is false and WindowState is set to Maximized"), so a maximised
        /// one is shown normally. ShowActivated is always put back, or every later Show() would fail the same way.
        void ShowQuietly()
        {
            if (W.IsVisible) return;
            W.ShowActivated = W.WindowState == WindowState.Maximized;
            try { W.Show(); }
            finally { W.ShowActivated = true; }
        }

        void UpdateUnreadBadge()
        {
            int total = svc.Conversations.Sum(c => c.Unread);
            W.Title = total > 0 ? "(" + total + ") " + Brand.Name : Brand.Name;
            if (W.TaskbarItemInfo != null) W.TaskbarItemInfo.Overlay = total > 0 ? badge : null;
            if (tray != null)
                tray.SetTooltip(total > 0 ? Brand.Name + " · " + total + " unread" : Brand.Name + " · " + Util.StatusLabel(svc.Settings.Status));
        }

        void OnClosing(object s, CancelEventArgs e)
        {
            if (W.WindowState == WindowState.Normal && W.ActualWidth > 0)
            {
                svc.Settings.WindowWidth = W.ActualWidth;
                svc.Settings.WindowHeight = W.ActualHeight;
                svc.SaveSettings();
            }
            if (quitting || demo) return;
            e.Cancel = true;
            W.Hide();
            svc.AppActive = false;
            if (!svc.Settings.TrayHintShown && tray != null)
            {
                svc.Settings.TrayHintShown = true;
                svc.SaveSettings();
                tray.Show(Brand.Name + " is still running", "You'll keep getting messages. To quit, right-click its icon next to the clock.", null);
            }
        }

        public void ShowFromTray()
        {
            W.ShowActivated = true;
            W.Show();
            if (W.WindowState == WindowState.Minimized) W.WindowState = restoreState;
            W.Activate();
            W.Topmost = true;
            W.Topmost = false;
            W.Focus();
        }

        public void PrepareForExit()
        {
            quitting = true;
            if (tray != null) tray.Dispose();
        }

        void Quit()
        {
            PrepareForExit();
            W.Close();
            Application.Current.Shutdown();
        }

        public void FirstRun()
        {
            if (!W.IsVisible) return;
            var name = Dialogs.Prompt(W, "Welcome to " + Brand.Name, "This is the name your colleagues will see. You can change it later in Settings.",
                                      svc.Settings.Name, "Continue");
            if (!string.IsNullOrWhiteSpace(name)) svc.UpdateProfile(name, svc.Settings.Note);
        }

        // ---------------------------------------------------------------- screenshot helpers

        internal void DemoReply(ChatMessage m) { SetReply(m); }

        internal void DemoSelect(IEnumerable<ChatMessage> list) { foreach (var m in list) ToggleSelect(m); }

        /// The message right-click menu with typical items, for screenshots.
        internal static ContextMenu DemoMessageMenu()
        {
            var menu = new ContextMenu();
            Action none = () => { };
            AddItem(menu, "Reply", none);
            AddItem(menu, "Forward…", none);
            AddItem(menu, "Select", none);
            AddItem(menu, "Pin", none);
            AddItem(menu, "Copy text", none);
            AddItem(menu, "Save to Saved messages", none);
            menu.Items.Add(new Separator());
            AddItem(menu, "Delete for me", none);
            return menu;
        }

        internal void DemoSearch(string q)
        {
            searchBox.Text = q;
            RunGlobalSearch();
        }

        internal void DemoChatSearch(string q)
        {
            OpenChatSearch();
            chatSearchBox.Text = q;
            RunChatSearch();
        }

        internal void DemoMedia(bool all, string kind)
        {
            foreach (var k in kindChips) if ((string)k.Tag == kind) k.IsChecked = true;
            ShowMedia(all);
        }

        // ---------------------------------------------------------------- helpers

        static SolidColorBrush Brush(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        static Ellipse Dot(string status)
        {
            return new Ellipse { Width = 10, Height = 10, Fill = Brush(Util.StatusColor(status)) };
        }

        static DrawingImage MakeBadge()
        {
            var g = new DrawingGroup();
            g.Children.Add(new GeometryDrawing(Brush("#E5484D"), new Pen(Brushes.White, 1.5), new EllipseGeometry(new Point(8, 8), 7, 7)));
            var img = new DrawingImage(g);
            img.Freeze();
            return img;
        }
    }

    /// A chat's message list. Recently viewed chats keep their list in the window (hidden) so switching back is
    /// instant, but hidden lists must not be part of the accessibility (UI Automation) tree: whenever any program
    /// on the PC listens to accessibility events (Windows text input, screen readers, mouse tools…), WPF walks the
    /// whole tree after every layout pass and waits on that program for each change. With 15 kept chats that was
    /// thousands of elements and froze the window for seconds, mostly when clicking a chat.
    sealed class MessageList : ItemsControl
    {
        public MessageList()
        {
            IsVisibleChanged += (s, e) =>
            {
                var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(this);
                if (peer != null) peer.InvalidatePeer();
            };
        }

        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer()
        {
            return new ListPeer(this);
        }

        sealed class ListPeer : System.Windows.Automation.Peers.FrameworkElementAutomationPeer
        {
            Dictionary<FrameworkElement, MessagePeer> peers = new Dictionary<FrameworkElement, MessagePeer>();

            public ListPeer(MessageList owner) : base(owner) { }

            /// One accessible item per message (read out as "sender: text, time") instead of the ~20 elements each
            /// bubble is drawn with. Files, screen shares and must-read notes keep their inner buttons.
            protected override List<System.Windows.Automation.Peers.AutomationPeer> GetChildrenCore()
            {
                var list = (MessageList)Owner;
                if (!list.IsVisible) { peers.Clear(); return null; }
                var result = new List<System.Windows.Automation.Peers.AutomationPeer>();
                var next = new Dictionary<FrameworkElement, MessagePeer>();
                for (int i = 0; i < list.Items.Count; i++)
                {
                    var box = list.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement;
                    var m = list.Items[i] as ChatMessage;
                    if (box == null || m == null) continue;
                    MessagePeer p;
                    if (!peers.TryGetValue(box, out p) || p.Message != m) p = new MessagePeer(box, m);
                    next[box] = p;
                    result.Add(p);
                }
                peers = next;
                return result;
            }

            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore()
            {
                return System.Windows.Automation.Peers.AutomationControlType.List;
            }

            protected override string GetClassNameCore() { return "MessageList"; }
        }

        sealed class MessagePeer : System.Windows.Automation.Peers.FrameworkElementAutomationPeer
        {
            public readonly ChatMessage Message;

            public MessagePeer(FrameworkElement box, ChatMessage m) : base(box) { Message = m; }

            bool Interactive { get { return Message.IsFile || Message.IsScreen || Message.IsMustRead; } }

            protected override List<System.Windows.Automation.Peers.AutomationPeer> GetChildrenCore()
            {
                return Interactive ? base.GetChildrenCore() : null;
            }

            protected override string GetNameCore()
            {
                var m = Message;
                if (m.IsSystem) return m.Text ?? "";
                var who = m.Mine ? "You" : m.FromName;
                var what = m.IsDeleted ? "This message was deleted" : m.IsGif ? "GIF " + m.FileName : m.IsFile ? "File " + m.FileName : m.Text;
                return who + ": " + what + ", " + m.TimeText;
            }

            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore()
            {
                return System.Windows.Automation.Peers.AutomationControlType.ListItem;
            }

            protected override string GetClassNameCore() { return "Message"; }
        }
    }
}
