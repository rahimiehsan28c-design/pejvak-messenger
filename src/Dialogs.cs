using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace Hallway
{
    public class PickItem : Bindable
    {
        bool selected;
        public Peer Peer { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class ConvPick : Bindable
    {
        bool selected;
        public Conversation Conv { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class PickResult
    {
        public string Name;
        public bool Everyone;
        public List<Peer> People;
    }

    public class FontChoice
    {
        public string Name { get; set; }      // null = default
        public string Display { get; set; }
        public FontFamily Family { get; set; }
    }

    static class Dialogs
    {
        /// Screenshots only: render the next dialog to this file instead of showing it.
        internal static string RenderTo;

        static Window Load(string name, Window owner)
        {
            var w = (Window)Res.Xaml(name);
            if (RenderTo != null)
            {
                var path = RenderTo;
                RenderTo = null;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Left = -20000;
                w.ShowActivated = false;
                w.ContentRendered += (s, e) => w.Dispatcher.BeginInvoke(new Action(() =>
                {
                    Snapshot.Render(w, path);
                    w.Close();
                }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);
                return w;
            }
            if (owner != null && owner.IsVisible) w.Owner = owner;
            else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            w.SourceInitialized += (s, e) => Theme.ApplyTitleBar(w);
            return w;
        }

        static T F<T>(Window w, string name) where T : class { return (T)w.FindName(name); }

        static void AutoDirection(TextBox box)
        {
            box.TextChanged += (s, e) => box.FlowDirection = Util.IsRtl(box.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }

        public static string Prompt(Window owner, string title, string message, string initial, string okText)
        {
            var w = Load("Prompt.xaml", owner);
            w.Title = title;
            F<TextBlock>(w, "TitleText").Text = title;
            F<TextBlock>(w, "MessageText").Text = message;
            var box = F<TextBox>(w, "InputBox");
            AutoDirection(box);
            box.Text = initial ?? "";
            var ok = F<Button>(w, "OkButton");
            ok.Content = okText;
            ok.Click += (s, e) => w.DialogResult = true;
            w.Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
            return w.ShowDialog() == true ? box.Text : null;
        }

        /// Lets the user pick a picture and returns it as a square profile photo (null if cancelled or unreadable).
        public static byte[] ChoosePhoto(Window owner)
        {
            var dlg = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Choose a profile photo",
                Filter = "Pictures|*.jpg;*.jpeg;*.jfif;*.png;*.bmp;*.gif;*.tif;*.tiff|All files|*.*"
            };
            if (dlg.ShowDialog(owner) != true) return null;
            try { return AvatarImage.FromFile(dlg.FileName); }
            catch
            {
                MessageBox.Show(owner, Brand.Name + " couldn't read that picture. Try a JPG or PNG file.", Brand.Name,
                                MessageBoxButton.OK, MessageBoxImage.Information);
                return null;
            }
        }

        public static bool ShowSettings(Window owner, ChatService svc, Updater updater)
        {
            var w = Load("Settings.xaml", owner);
            var st = svc.Settings;

            // Profile photo: changes apply when Save is clicked.
            byte[] newPhoto = null;
            bool removePhoto = false;
            var photoPreview = F<System.Windows.Shapes.Ellipse>(w, "PhotoPreview");
            F<System.Windows.Shapes.Ellipse>(w, "PhotoBg").Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(Util.AvatarColor(st.Id)));
            F<TextBlock>(w, "PhotoInitials").Text = Util.Initials(st.Name);
            var photoRemove = F<Button>(w, "PhotoRemove");
            Action<ImageSource> showPhoto = img =>
            {
                photoPreview.Fill = img != null ? new ImageBrush(img) { Stretch = Stretch.UniformToFill } : null;
                photoPreview.Visibility = img != null ? Visibility.Visible : Visibility.Collapsed;
                photoRemove.IsEnabled = img != null;
            };
            var currentPhoto = svc.MyAvatarPath;
            showPhoto(currentPhoto != null ? AvatarImage.ToImage(System.IO.File.ReadAllBytes(currentPhoto)) : null);
            F<Button>(w, "PhotoButton").Click += (s, e) =>
            {
                var data = ChoosePhoto(w);
                if (data == null) return;
                newPhoto = data;
                removePhoto = false;
                showPhoto(AvatarImage.ToImage(data));
            };
            photoRemove.Click += (s, e) =>
            {
                newPhoto = null;
                removePhoto = true;
                showPhoto(null);
            };
            var name = F<TextBox>(w, "NameBox");
            var note = F<TextBox>(w, "NoteBox");
            var dir = F<TextBox>(w, "DirBox");
            var sounds = F<CheckBox>(w, "SoundsBox");
            var popups = F<CheckBox>(w, "PopupsBox");
            var autoAway = F<CheckBox>(w, "AutoAwayBox");
            var startup = F<CheckBox>(w, "StartupBox");
            var dark = F<CheckBox>(w, "DarkBox");
            var extra = F<TextBox>(w, "ExtraBox");
            var fontFilter = F<TextBox>(w, "FontFilter");
            var fontList = F<ListBox>(w, "FontList");
            var previewFa = F<TextBlock>(w, "PreviewFa");
            var previewEn = F<TextBlock>(w, "PreviewEn");
            var sizes = new[] { F<RadioButton>(w, "SizeS"), F<RadioButton>(w, "SizeM"), F<RadioButton>(w, "SizeL"), F<RadioButton>(w, "SizeXL") };
            AutoDirection(name);
            AutoDirection(note);

            name.Text = st.Name;
            note.Text = st.Note ?? "";
            dir.Text = svc.DownloadDir();
            sounds.IsChecked = st.Sounds;
            popups.IsChecked = st.Popups;
            autoAway.IsChecked = st.AutoAway;
            dark.IsChecked = st.Dark;
            startup.IsChecked = st.StartWithWindows ?? true;
            var receipts = F<CheckBox>(w, "ReceiptsBox");
            receipts.IsChecked = st.ReadReceipts ?? true;
            var taskbar = F<CheckBox>(w, "TaskbarBox");
            taskbar.IsChecked = st.TaskbarOnMessage ?? true;
            var autoAccept = F<CheckBox>(w, "AutoAcceptBox");
            var autoOptions = F<StackPanel>(w, "AutoAcceptOptions");
            var autoChips = new[] { F<RadioButton>(w, "AutoAny"), F<RadioButton>(w, "Auto100"), F<RadioButton>(w, "Auto1G") };
            autoAccept.IsChecked = st.AutoAcceptFiles;
            var autoGifs = F<CheckBox>(w, "AutoGifsBox");
            var playGifs = F<CheckBox>(w, "PlayGifsBox");
            autoGifs.IsChecked = st.AutoGifs ?? true;
            F<TextBlock>(w, "JiraHint").Text = LinkUiText.JiraHint;
            var saveLinks = LinkUi.InitSettings(w, svc, url => { try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception ex) { MessageBox.Show(w, ex.Message, Brand.Name); } });
            playGifs.IsChecked = st.PlayGifs ?? true;
            int limit = st.AutoAcceptMaxMB ?? 1024;
            (autoChips.FirstOrDefault(rb => (string)rb.Tag == limit.ToString(CultureInfo.InvariantCulture)) ?? autoChips[2]).IsChecked = true;
            Action syncAuto = () =>
            {
                autoOptions.IsEnabled = autoAccept.IsChecked == true;
                autoOptions.Opacity = autoAccept.IsChecked == true ? 1 : 0.45;
            };
            autoAccept.Checked += (s, e) => syncAuto();
            autoAccept.Unchecked += (s, e) => syncAuto();
            syncAuto();
            extra.Text = string.Join(Environment.NewLine, st.ExtraAddresses);

            // Screen sharing
            var monitorChips = new List<RadioButton>();
            var monitorPanel = F<WrapPanel>(w, "MonitorChips");
            Func<string, string, RadioButton> addMonitorChip = (text, tag) =>
            {
                var rb = new RadioButton { Content = text, Tag = tag, GroupName = "mon" };
                rb.SetResourceReference(FrameworkElement.StyleProperty, "Chip");
                monitorChips.Add(rb);
                monitorPanel.Children.Add(rb);
                return rb;
            };
            addMonitorChip("Ask each time", "ask");
            foreach (var scr in svc.Screens()) addMonitorChip(scr.LongLabel, scr.Index.ToString(CultureInfo.InvariantCulture));
            var monTag = st.ScreenMonitor.HasValue ? st.ScreenMonitor.Value.ToString(CultureInfo.InvariantCulture) : "ask";
            (monitorChips.FirstOrDefault(rb => (string)rb.Tag == monTag) ?? monitorChips[0]).IsChecked = true;
            var fpsChips = new[] { F<RadioButton>(w, "Fps4"), F<RadioButton>(w, "Fps8"), F<RadioButton>(w, "Fps15") };
            int fps = st.ScreenFps ?? 8;
            fpsChips.OrderBy(rb => Math.Abs(int.Parse((string)rb.Tag, CultureInfo.InvariantCulture) - fps)).First().IsChecked = true;
            var qChips = new[] { F<RadioButton>(w, "Q1"), F<RadioButton>(w, "Q2"), F<RadioButton>(w, "Q3") };
            var qTag = (st.ScreenQuality ?? 2).ToString(CultureInfo.InvariantCulture);
            (qChips.FirstOrDefault(rb => (string)rb.Tag == qTag) ?? qChips[1]).IsChecked = true;
            var cursorBox = F<CheckBox>(w, "CursorBox");
            cursorBox.IsChecked = st.ScreenCursor ?? true;
            var requestsBox = F<CheckBox>(w, "ScreenRequestsBox");
            requestsBox.IsChecked = st.ScreenRequests ?? true;

            // Dates, with today as the example
            bool persianNow = Dates.Persian;
            var datesPersian = F<RadioButton>(w, "DatesPersian");
            var datesWestern = F<RadioButton>(w, "DatesWestern");
            Dates.Persian = true;
            datesPersian.Content = "Persian (" + Dates.Full(DateTime.Today) + ")";
            Dates.Persian = false;
            datesWestern.Content = "Western (" + Dates.Full(DateTime.Today) + ")";
            Dates.Persian = persianNow;
            (persianNow ? datesPersian : datesWestern).IsChecked = true;

            // Updates
            var autoUpdate = F<CheckBox>(w, "AutoUpdateBox");
            autoUpdate.IsChecked = st.AutoUpdate ?? true;
            var updateCheck = F<Button>(w, "UpdateCheck");
            F<TextBlock>(w, "VersionText").Text = "Version " + Brand.Version;
            var updateStatus = F<TextBlock>(w, "UpdateStatus");
            Action showUpdate = () =>
            {
                var s = updater != null ? updater.State : UpdateState.Idle;
                updateCheck.IsEnabled = updater != null && Updater.Enabled && s != UpdateState.Downloading && s != UpdateState.Ready;
                updateStatus.Text = "Version " + Brand.Version + (updater != null ? updater.StatusText : "");
            };
            showUpdate();
            if (updater != null)
            {
                updater.Changed += showUpdate;
                w.Closed += (s, e) => updater.Changed -= showUpdate;
                updateCheck.Click += (s, e) => updater.Check(svc.UpdateSources(), true);
                F<Button>(w, "PushUpdate").Click += (s, e) => PushDialog.Build(w, svc, updater).ShowDialog();
            }
            F<Button>(w, "WhatsNewButton").Click += (s, e) => WhatsNew.Show(w, Changelog.BuiltIn());

            // Fonts: the default first, then everything installed on this PC.
            var def = Theme.DefaultFontName();
            var fonts = new List<FontChoice> { new FontChoice { Name = null, Display = "Default (" + def + ")", Family = new FontFamily(def + ", Segoe UI") } };
            fonts.AddRange(Theme.InstalledFonts()
                .Where(f => !f.StartsWith("@"))
                .OrderBy(f => f, StringComparer.CurrentCultureIgnoreCase)
                .Select(f => new FontChoice { Name = f, Display = f, Family = new FontFamily(f + ", Segoe UI") }));
            var view = CollectionViewSource.GetDefaultView(fonts);
            view.Filter = o =>
            {
                var q = fontFilter.Text.Trim();
                var fc = (FontChoice)o;
                return q.Length == 0 || fc.Name == null || fc.Display.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0;
            };
            fontList.ItemsSource = view;
            fontFilter.TextChanged += (s, e) => view.Refresh();
            Action preview = () =>
            {
                var fc = fontList.SelectedItem as FontChoice;
                var fam = fc != null ? fc.Family : new FontFamily(def + ", Segoe UI");
                var size = SelectedSize(sizes);
                previewFa.FontFamily = fam; previewEn.FontFamily = fam;
                previewFa.FontSize = size; previewEn.FontSize = size;
            };
            fontList.SelectionChanged += (s, e) => preview();
            foreach (var rb in sizes) rb.Checked += (s, e) => preview();
            fontList.SelectedItem = fonts.FirstOrDefault(f => string.Equals(f.Name, st.FontName, StringComparison.OrdinalIgnoreCase)) ?? fonts[0];
            double current = st.FontSize > 0 ? st.FontSize : 13.5;
            var match = sizes.OrderBy(rb => Math.Abs(TagSize(rb) - current)).First();
            match.IsChecked = true;
            w.Loaded += (s, e) => { if (fontList.SelectedItem != null) fontList.ScrollIntoView(fontList.SelectedItem); preview(); };

            var ips = svc.Net != null ? string.Join(", ", svc.Net.LocalAddresses()) : "";
            F<TextBlock>(w, "InfoText").Text =
                "This PC: " + Environment.MachineName + (ips.Length > 0 ? " · " + ips : "") +
                (svc.Net != null ? " · port " + svc.Net.TcpPort : "") +
                (svc.SharedTargets.Count > 0 ? "\nAlso using " + svc.SharedTargets.Count + " office-wide address(es) from networks.txt" : "") +
                "\nChat history is kept on this PC in " + svc.Store.Dir;

            F<Button>(w, "BrowseButton").Click += (s, e) =>
            {
                using (var dlg = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Where should received files be saved?",
                    SelectedPath = dir.Text,
                    ShowNewFolderButton = true
                })
                {
                    if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK) dir.Text = dlg.SelectedPath;
                }
            };

            F<Button>(w, "SaveButton").Click += (s, e) =>
            {
                if (string.IsNullOrWhiteSpace(name.Text)) { name.Focus(); return; }
                var lines = extra.Text.Split(new[] { '\r', '\n', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                                      .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();
                var bad = lines.Where(x => !Util.IsValidTarget(x)).ToList();
                if (bad.Count > 0)
                {
                    MessageBox.Show(w, "These aren't valid addresses or ranges:\n\n" + string.Join("\n", bad) +
                                    "\n\nUse a PC's IP (192.168.2.15), a range (192.168.2.0/24 or 192.168.2.10-80), at most 1024 addresses each.",
                                    Brand.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                var linkProblem = saveLinks();
                if (linkProblem != null) { MessageBox.Show(w, linkProblem, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Information); return; }
                var d = dir.Text.Trim();
                if (string.Equals(d, ChatService.DefaultDownloadDir(), StringComparison.OrdinalIgnoreCase)) d = null;
                st.ReadReceipts = receipts.IsChecked == true;
                st.TaskbarOnMessage = taskbar.IsChecked == true;
                st.AutoAcceptFiles = autoAccept.IsChecked == true;
                st.AutoGifs = autoGifs.IsChecked == true;
                st.PlayGifs = GifView.AutoPlay = playGifs.IsChecked == true;
                var chip = autoChips.FirstOrDefault(rb => rb.IsChecked == true);
                st.AutoAcceptMaxMB = chip != null ? int.Parse((string)chip.Tag, CultureInfo.InvariantCulture) : 1024;
                var mon = monitorChips.FirstOrDefault(rb => rb.IsChecked == true);
                st.ScreenMonitor = mon == null || (string)mon.Tag == "ask" ? (int?)null : int.Parse((string)mon.Tag, CultureInfo.InvariantCulture);
                var fpsChip = fpsChips.FirstOrDefault(rb => rb.IsChecked == true);
                st.ScreenFps = fpsChip != null ? int.Parse((string)fpsChip.Tag, CultureInfo.InvariantCulture) : 8;
                var qChip = qChips.FirstOrDefault(rb => rb.IsChecked == true);
                st.ScreenQuality = qChip != null ? int.Parse((string)qChip.Tag, CultureInfo.InvariantCulture) : 2;
                st.ScreenCursor = cursorBox.IsChecked == true;
                st.ScreenRequests = requestsBox.IsChecked == true;
                if (newPhoto != null) svc.SetAvatar(newPhoto);
                else if (removePhoto) svc.SetAvatar(null);
                var fc = fontList.SelectedItem as FontChoice;
                svc.ApplySettings(name.Text, note.Text, d, sounds.IsChecked == true, popups.IsChecked == true,
                                  autoAway.IsChecked == true, dark.IsChecked == true, lines,
                                  fc != null ? fc.Name : null, SelectedSize(sizes));
                st.StartWithWindows = startup.IsChecked == true;
                st.AutoUpdate = autoUpdate.IsChecked == true;
                bool wantPersian = datesPersian.IsChecked == true;
                if (wantPersian != Dates.Persian) svc.SetDateStyle(wantPersian ? "persian" : "western");
                svc.SaveSettings();
                try { Startup.Set(Program.Profile, startup.IsChecked == true); }
                catch (Exception ex) { Log.Write("startup: " + ex.Message); }
                w.DialogResult = true;
            };
            w.Loaded += (s, e) => name.Focus();
            return w.ShowDialog() == true;
        }

        static double TagSize(RadioButton rb)
        {
            return double.Parse((string)rb.Tag, CultureInfo.InvariantCulture);
        }

        static double SelectedSize(RadioButton[] sizes)
        {
            var rb = sizes.FirstOrDefault(x => x.IsChecked == true);
            return rb != null ? TagSize(rb) : 13.5;
        }

        /// Picks the chats to forward a message to.
        public static List<Conversation> Forward(Window owner, ChatService svc, List<ChatMessage> msgs, Conversation from)
        {
            var w = Load("Forward.xaml", owner);
            // Only files: restrict to chats that can take files. Mixed: files go wherever they can.
            bool allFiles = msgs.All(x => x.Kind == "file");
            bool anyFile = msgs.Any(x => x.Kind == "file");
            var items = svc.Conversations
                .Where(c => c != from && c.CanPost && (!allFiles || (c.CanSendFiles && (c.IsSaved || c.IsOnline))))
                .OrderBy(c => c.Kind == ConvKind.Saved ? 0 : c.Kind == ConvKind.Person ? (c.IsOnline ? 1 : 3) : 2)
                .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                .Select(c => new ConvPick { Conv = c })
                .ToList();
            var list = F<ItemsControl>(w, "ChatList");
            var filter = F<TextBox>(w, "FilterBox");
            AutoDirection(filter);
            var view = CollectionViewSource.GetDefaultView(items);
            view.Filter = o =>
            {
                var q = Util.Normalize(filter.Text.Trim());
                var cp = (ConvPick)o;
                return q.Length == 0 || cp.Selected || Util.Normalize(cp.Conv.Title).Contains(q);
            };
            list.ItemsSource = view;
            filter.TextChanged += (s, e) => view.Refresh();
            EmojiText.SetInline(F<TextBlock>(w, "PreviewText"), (msgs.Count == 1 ? ChatService.SnippetOf(msgs[0]) : msgs.Count + " messages") +
                (anyFile ? "   (files can go to people who are online, or to Saved messages)" : ""));
            var err = F<TextBlock>(w, "ErrorText");
            List<Conversation> result = null;
            F<Button>(w, "SendButton").Click += (s, e) =>
            {
                var chosen = items.Where(i => i.Selected).Select(i => i.Conv).ToList();
                if (chosen.Count == 0)
                {
                    err.Text = "Pick at least one chat.";
                    err.Visibility = Visibility.Visible;
                    return;
                }
                result = chosen;
                w.DialogResult = true;
            };
            w.Loaded += (s, e) => filter.Focus();
            return w.ShowDialog() == true ? result : null;
        }

        /// New group (channel = false) or new channel (channel = true).
        public static PickResult NewConversation(Window owner, ChatService svc, bool channel)
        {
            var w = Load("Group.xaml", owner);
            var items = svc.KnownPeers
                .OrderByDescending(p => p.Online)
                .ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(p => new PickItem { Peer = p })
                .ToList();
            F<ItemsControl>(w, "PeopleList").ItemsSource = items;
            if (items.Count == 0) F<TextBlock>(w, "EmptyText").Visibility = Visibility.Visible;
            var name = F<TextBox>(w, "NameBox");
            AutoDirection(name);
            var err = F<TextBlock>(w, "ErrorText");
            var audAll = F<RadioButton>(w, "AudAll");
            var peopleBox = F<Border>(w, "PeopleBox");
            var membersLabel = F<TextBlock>(w, "MembersLabel");

            if (channel)
            {
                w.Title = "New channel";
                F<TextBlock>(w, "TitleText").Text = "New channel";
                F<TextBlock>(w, "IntroText").Visibility = Visibility.Visible;
                F<TextBlock>(w, "NameLabel").Text = "Channel name";
                F<StackPanel>(w, "AudiencePanel").Visibility = Visibility.Visible;
                F<Button>(w, "CreateButton").Content = "Create channel";
                membersLabel.Text = "Pick people";
                Action sync = () =>
                {
                    bool everyone = audAll.IsChecked == true;
                    peopleBox.IsEnabled = !everyone;
                    peopleBox.Opacity = everyone ? 0.45 : 1;
                };
                audAll.Checked += (s, e) => sync();
                F<RadioButton>(w, "AudSome").Checked += (s, e) => sync();
                sync();
            }

            PickResult result = null;
            F<Button>(w, "CreateButton").Click += (s, e) =>
            {
                bool everyone = channel && audAll.IsChecked == true;
                var chosen = items.Where(i => i.Selected).Select(i => i.Peer).ToList();
                string problem = null;
                if (string.IsNullOrWhiteSpace(name.Text)) problem = channel ? "Give the channel a name." : "Give the group a name.";
                else if (!everyone && chosen.Count == 0) problem = "Pick at least one person.";
                if (problem != null)
                {
                    err.Text = problem;
                    err.Visibility = Visibility.Visible;
                    return;
                }
                result = new PickResult { Name = name.Text.Trim(), Everyone = everyone, People = chosen };
                w.DialogResult = true;
            };
            w.Loaded += (s, e) => name.Focus();
            return w.ShowDialog() == true ? result : null;
        }
    }
}
