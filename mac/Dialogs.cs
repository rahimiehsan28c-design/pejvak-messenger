using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Path = System.IO.Path;

namespace Hallway
{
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

    /// Small helpers for building the dialogs in code.
    static class UI
    {
        public static T Res<T>(this T c, AvaloniaProperty p, string key) where T : StyledElement
        {
            c.Bind(p, c.GetResourceObservable(key));
            return c;
        }

        public static TextBlock Text(string s, double size = 0, bool bold = false, string cls = null)
        {
            var t = new TextBlock { Text = s, TextWrapping = TextWrapping.Wrap };
            if (size > 0) t.FontSize = size;
            if (bold) t.FontWeight = FontWeight.SemiBold;
            if (cls != null) t.Classes.Add(cls);
            return t;
        }

        public static TextBlock Label(string s) => Text(s, cls: "label");
        public static TextBlock Hint(string s) => Text(s, cls: "hint");

        public static TextBox Box(string text, string watermark = null)
        {
            var b = new TextBox { Text = text ?? "", Watermark = watermark };
            b.TextChanged += (s, e) => b.FlowDirection = Util.IsRtl(b.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            return b;
        }

        public static CheckBox Check(string text, bool on, string hint = null)
        {
            var c = new CheckBox { IsChecked = on, Margin = new Thickness(0, 3) };
            if (hint == null) c.Content = text;
            else c.Content = new StackPanel { Children = { Text(text), Hint(hint) } };
            return c;
        }

        public static RadioButton Chip(string text, string tag, string group)
        {
            var r = new RadioButton { Content = text, Tag = tag, GroupName = group };
            r.Classes.Add("chip");
            return r;
        }

        public static WrapPanel Chips(params RadioButton[] chips)
        {
            var w = new WrapPanel();
            foreach (var c in chips) w.Children.Add(c);
            return w;
        }

        public static Button Btn(string text, string cls)
        {
            var b = new Button { Content = text };
            b.Classes.Add(cls);
            return b;
        }

        /// Round avatar with initials (and a photo on top when there is one).
        public static Control Avatar(string id, string name, string photoPath, double size, bool online = true)
        {
            var g = new Grid { Width = size, Height = size, Opacity = online ? 1 : 0.55 };
            g.Children.Add(new Ellipse { Fill = new SolidColorBrush(Color.Parse(Util.AvatarColor(id))) });
            g.Children.Add(new TextBlock
            {
                Text = Util.Initials(name), Foreground = Brushes.White, FontWeight = FontWeight.SemiBold, FontSize = size * 0.38,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            });
            if (photoPath != null)
            {
                try
                {
                    using (var fs = File.OpenRead(photoPath))
                        g.Children.Add(new Ellipse { Fill = new ImageBrush(Bitmap.DecodeToWidth(fs, (int)(size * 2))) { Stretch = Stretch.UniformToFill } });
                }
                catch { }
            }
            return g;
        }
    }

    /// A simple modal dialog: title, body, error line and Cancel / OK buttons.
    sealed class Dlg
    {
        public readonly Window W;
        public readonly StackPanel Body = new StackPanel();
        public readonly Button OkButton, CancelButton;
        public readonly TextBlock Error;
        public bool Ok;

        public Dlg(string title, string okText, double width, bool scroll = false, bool danger = false, string cancelText = "Cancel")
        {
            W = new Window
            {
                Title = title, Width = width, CanResize = false, ShowInTaskbar = false,
                SizeToContent = scroll ? SizeToContent.Manual : SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            if (scroll) W.Height = 640;
            var root = new DockPanel { Margin = new Thickness(24, 20, 24, 18) };
            var head = UI.Text(title, 19, true);
            head.Margin = new Thickness(0, 0, 0, 6);
            DockPanel.SetDock(head, Dock.Top);
            root.Children.Add(head);

            var foot = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8, Margin = new Thickness(0, 18, 0, 0) };
            DockPanel.SetDock(foot, Dock.Bottom);
            if (cancelText != null)
            {
                CancelButton = UI.Btn(cancelText, "secondary");
                CancelButton.IsCancel = true;
                CancelButton.Click += (s, e) => W.Close();
                foot.Children.Add(CancelButton);
            }
            OkButton = UI.Btn(okText, "primary");
            OkButton.IsDefault = true;
            if (danger) OkButton.Res(Button.BackgroundProperty, "Danger");
            OkButton.Click += (s, e) => { if (Validate == null || Validate()) Accept(); };
            foot.Children.Add(OkButton);
            root.Children.Add(foot);

            Error = UI.Text("", 12.5).Res(TextBlock.ForegroundProperty, "Danger");
            Error.IsVisible = false;
            Error.Margin = new Thickness(0, 10, 0, 0);
            DockPanel.SetDock(Error, Dock.Bottom);
            root.Children.Add(Error);

            if (scroll) root.Children.Add(new ScrollViewer { Content = Body, Padding = new Thickness(0, 0, 14, 0) });
            else root.Children.Add(Body);
            W.Content = root;
            W.KeyDown += (s, e) => { if (e.Key == Key.Escape) { W.Close(); e.Handled = true; } };
        }

        /// Return false to keep the dialog open (after calling Fail).
        public Func<bool> Validate;

        public bool Fail(string message)
        {
            Error.Text = message;
            Error.IsVisible = true;
            return false;
        }

        public void Accept()
        {
            Ok = true;
            W.Close();
        }

        public async Task<bool> Show(Window owner)
        {
            if (Dialogs.RenderTo != null)
            {
                var path = Dialogs.RenderTo;
                Dialogs.RenderTo = null;
                await Snapshot.RenderWindow(W, path);
                return false;
            }
            if (owner != null && owner.IsVisible) await W.ShowDialog(owner);
            else
            {
                var done = new TaskCompletionSource<bool>();
                W.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                W.Closed += (s, e) => done.TrySetResult(true);
                W.Show();
                await done.Task;
            }
            return Ok;
        }
    }

    static class Dialogs
    {
        /// Screenshots only: render the next dialog to this file instead of showing it.
        internal static string RenderTo;

        // ---------------------------------------------------------------- simple prompts

        public static async Task<string> Prompt(Window owner, string title, string message, string initial, string okText)
        {
            var d = new Dlg(title, okText, 420);
            d.Body.Children.Add(UI.Text(message).Res(TextBlock.ForegroundProperty, "SubText"));
            var box = UI.Box(initial);
            box.Margin = new Thickness(0, 12, 0, 0);
            d.Body.Children.Add(box);
            d.W.Opened += (s, e) => { box.Focus(); box.SelectAll(); };
            return await d.Show(owner) ? box.Text ?? "" : null;
        }

        public static async Task<bool> Confirm(Window owner, string title, string message, string okText, bool danger)
        {
            var d = new Dlg(title, okText, 420, danger: danger);
            d.Body.Children.Add(UI.Text(message));
            return await d.Show(owner);
        }

        public static async Task Info(Window owner, string title, string message)
        {
            var d = new Dlg(title, "OK", 400, cancelText: null);
            d.Body.Children.Add(UI.Text(message));
            await d.Show(owner);
        }

        // ---------------------------------------------------------------- profile photo

        static readonly FilePickerFileType Pictures = new FilePickerFileType("Pictures")
        {
            Patterns = new[] { "*.jpg", "*.jpeg", "*.png", "*.bmp", "*.gif", "*.webp", "*.heic" },
            AppleUniformTypeIdentifiers = new[] { "public.image" }
        };

        /// Lets the user pick a picture and returns it as a square 160 px profile photo (null if cancelled).
        public static async Task<byte[]> ChoosePhoto(Window owner)
        {
            var files = await owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "Choose a profile photo", AllowMultiple = false, FileTypeFilter = new[] { Pictures, FilePickerFileTypes.All }
            });
            var path = files.FirstOrDefault()?.TryGetLocalPath();
            if (path == null) return null;
            try { return SquarePhoto(path); }
            catch
            {
                await Info(owner, Brand.Name, Brand.Name + " couldn't read that picture. Try a JPG or PNG file.");
                return null;
            }
        }

        public static byte[] SquarePhoto(string path)
        {
            const int size = 160;
            using (var src = new Bitmap(path))
            {
                double side = Math.Min(src.Size.Width, src.Size.Height);
                var crop = new Rect((src.Size.Width - side) / 2, (src.Size.Height - side) / 2, side, side);
                using (var rtb = new RenderTargetBitmap(new PixelSize(size, size), new Vector(96, 96)))
                {
                    using (var ctx = rtb.CreateDrawingContext())
                    {
                        ctx.FillRectangle(Brushes.White, new Rect(0, 0, size, size));
                        ctx.DrawImage(src, crop, new Rect(0, 0, size, size));
                    }
                    using (var ms = new MemoryStream())
                    {
                        rtb.Save(ms);
                        return ms.ToArray();
                    }
                }
            }
        }

        // ---------------------------------------------------------------- settings

        public static async Task<bool> Settings(Window owner, ChatService svc, Updater updater)
        {
            var st = svc.Settings;
            var d = new Dlg("Settings", "Save", 560, scroll: true);
            var body = d.Body;
            body.Children.Add(UI.Hint("Version " + Brand.Version));

            // Profile photo: applied when Save is clicked.
            byte[] newPhoto = null;
            bool removePhoto = false;
            var photoHolder = new ContentControl();
            var photoRemove = UI.Btn("Remove", "secondary");
            photoRemove.Classes.Add("small");
            Action<string> showPhoto = p =>
            {
                photoHolder.Content = UI.Avatar(st.Id, st.Name, p, 64);
                photoRemove.IsEnabled = p != null;
            };
            showPhoto(svc.MyAvatarPath);
            var photoButton = UI.Btn("Choose a photo…", "secondary");
            photoButton.Classes.Add("small");
            string tempPhoto = null;
            photoButton.Click += async (s, e) =>
            {
                var data = await ChoosePhoto(d.W);
                if (data == null) return;
                newPhoto = data;
                removePhoto = false;
                tempPhoto = Path.Combine(Path.GetTempPath(), "pejvak-photo-" + Util.NewId() + ".png");
                File.WriteAllBytes(tempPhoto, data);
                showPhoto(tempPhoto);
            };
            photoRemove.Click += (s, e) => { newPhoto = null; removePhoto = true; showPhoto(null); };
            body.Children.Add(UI.Label("Profile photo"));
            body.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 14,
                Children =
                {
                    photoHolder,
                    new StackPanel
                    {
                        VerticalAlignment = VerticalAlignment.Center, Spacing = 6,
                        Children =
                        {
                            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { photoButton, photoRemove } },
                            UI.Hint("Any picture works; it's cropped to a square.")
                        }
                    }
                }
            });

            var name = UI.Box(st.Name);
            var note = UI.Box(st.Note, "e.g. Working from home");
            body.Children.Add(UI.Label("Your name"));
            body.Children.Add(name);
            body.Children.Add(UI.Label("Status message"));
            body.Children.Add(note);

            // Appearance
            var dark = UI.Check("Dark mode", st.Dark);
            body.Children.Add(UI.Label("Appearance"));
            body.Children.Add(dark);

            var def = MacTheme.DefaultFontName();
            var fonts = new List<FontChoice> { new FontChoice { Name = null, Display = "Default (" + (def ?? "system font") + ")", Family = FontFamily.Default } };
            fonts.AddRange(MacTheme.InstalledFonts().Where(f => !f.StartsWith(".")).Select(f => new FontChoice { Name = f, Display = f, Family = new FontFamily(f) }));
            var fontFilter = UI.Box("", "Search fonts installed on this " + Platform.Device + "");
            fontFilter.Classes.Add("search");
            var fontList = new ListBox
            {
                Height = 170, Margin = new Thickness(0, 6, 0, 0), CornerRadius = new CornerRadius(8),
                ItemTemplate = new FuncDataTemplate<FontChoice>((fc, ns) => new DockPanel
                {
                    Children =
                    {
                        new TextBlock { [DockPanel.DockProperty] = Dock.Right, Text = "Aa سلام ۱۲۳", FontFamily = fc?.Family ?? FontFamily.Default, FontSize = 15, Opacity = 0.8 },
                        new TextBlock { Text = fc?.Display, VerticalAlignment = VerticalAlignment.Center }
                    }
                })
            };
            fontList.ItemsSource = fonts;
            fontFilter.TextChanged += (s, e) =>
            {
                var q = (fontFilter.Text ?? "").Trim();
                var sel = fontList.SelectedItem;
                fontList.ItemsSource = fonts.Where(f => q.Length == 0 || f.Name == null || f.Display.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0).ToList();
                fontList.SelectedItem = sel;
            };
            var sizes = new[] { UI.Chip("Small", "12.5", "size"), UI.Chip("Normal", "13.5", "size"), UI.Chip("Large", "15", "size"), UI.Chip("Extra large", "17", "size") };
            var previewFa = UI.Text("سلام! پیام‌های شما این شکلی نمایش داده می‌شوند. ۱۲۳۴");
            previewFa.FlowDirection = FlowDirection.RightToLeft;
            var previewEn = UI.Text("Hello! This is how your messages will look. 1234");
            previewEn.Margin = new Thickness(0, 6, 0, 0);
            Func<double> selectedSize = () =>
            {
                var rb = sizes.FirstOrDefault(x => x.IsChecked == true);
                return rb != null ? double.Parse((string)rb.Tag, CultureInfo.InvariantCulture) : 13.5;
            };
            Action preview = () =>
            {
                var fam = (fontList.SelectedItem as FontChoice)?.Family ?? FontFamily.Default;
                foreach (var t in new[] { previewFa, previewEn }) { t.FontFamily = fam; t.FontSize = selectedSize(); }
            };
            fontList.SelectionChanged += (s, e) => preview();
            foreach (var rb in sizes) rb.IsCheckedChanged += (s, e) => preview();
            fontList.SelectedItem = fonts.FirstOrDefault(f => string.Equals(f.Name, st.FontName, StringComparison.OrdinalIgnoreCase)) ?? fonts[0];
            double cur = st.FontSize > 0 ? st.FontSize : 13.5;
            sizes.OrderBy(rb => Math.Abs(double.Parse((string)rb.Tag, CultureInfo.InvariantCulture) - cur)).First().IsChecked = true;
            body.Children.Add(UI.Label("Font"));
            body.Children.Add(fontFilter);
            body.Children.Add(fontList);
            body.Children.Add(UI.Label("Text size"));
            body.Children.Add(UI.Chips(sizes));
            body.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10), Margin = new Thickness(0, 4, 0, 0),
                Child = new StackPanel { Children = { previewFa, previewEn } }
            }.Res(Border.BackgroundProperty, "Hover"));
            preview();

            // Dates, with today as the example
            bool persianNow = Dates.Persian;
            Dates.Persian = true;
            var datesPersian = UI.Chip("Persian (" + Dates.Full(DateTime.Today) + ")", "persian", "dates");
            Dates.Persian = false;
            var datesWestern = UI.Chip("Western (" + Dates.Full(DateTime.Today) + ")", "western", "dates");
            Dates.Persian = persianNow;
            (persianNow ? datesPersian : datesWestern).IsChecked = true;
            body.Children.Add(UI.Label("Dates"));
            body.Children.Add(UI.Chips(datesPersian, datesWestern));

            // Notifications & presence
            var popups = UI.Check("Show notifications for new messages", st.Popups);
            var sounds = UI.Check("Play sounds", st.Sounds);
            var dock = UI.Check(Platform.IsMac ? "Bounce the Dock icon when a message arrives" : "Highlight the app icon when a message arrives", st.TaskbarOnMessage ?? true);
            var autoAway = UI.Check("Set me to Away when I'm not using the " + Platform.Device, st.AutoAway);
            var receipts = UI.Check("Send read receipts", st.ReadReceipts ?? true, "When off, people won't see \"Seen\" on their messages to you (and you won't see theirs).");
            var startup = UI.Check("Open " + Brand.Name + " when I log in", st.StartWithWindows ?? true);
            body.Children.Add(UI.Label("Notifications and presence"));
            foreach (var c in new[] { popups, sounds, dock, autoAway, receipts, startup }) body.Children.Add(c);

            // Files
            var dir = UI.Box(svc.DownloadDir());
            var browse = UI.Btn("Choose…", "secondary");
            browse.Margin = new Thickness(8, 0, 0, 0);
            browse.Click += async (s, e) =>
            {
                var picked = await d.W.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Where should received files be saved?" });
                var p = picked.FirstOrDefault()?.TryGetLocalPath();
                if (p != null) dir.Text = p;
            };
            var dirRow = new DockPanel();
            DockPanel.SetDock(browse, Dock.Right);
            dirRow.Children.Add(browse);
            dirRow.Children.Add(dir);
            body.Children.Add(UI.Label("Save received files to"));
            body.Children.Add(dirRow);

            var autoAccept = UI.Check("Accept incoming files automatically", st.AutoAcceptFiles);
            var autoChips = new[] { UI.Chip("Any size", "0", "aa"), UI.Chip("Up to 100 MB", "100", "aa"), UI.Chip("Up to 1 GB", "1024", "aa") };
            int limit = st.AutoAcceptMaxMB ?? 1024;
            (autoChips.FirstOrDefault(rb => (string)rb.Tag == limit.ToString(CultureInfo.InvariantCulture)) ?? autoChips[2]).IsChecked = true;
            var autoOptions = new StackPanel
            {
                Margin = new Thickness(26, 4, 0, 0),
                Children = { UI.Chips(autoChips), UI.Hint("Bigger files, and apps or scripts (.app, .pkg, .command, .sh…), still ask first.") }
            };
            Action syncAuto = () => { autoOptions.IsEnabled = autoAccept.IsChecked == true; autoOptions.Opacity = autoAccept.IsChecked == true ? 1 : 0.45; };
            autoAccept.IsCheckedChanged += (s, e) => syncAuto();
            syncAuto();
            var autoGifs = UI.Check("Receive GIFs up to 10 MB without asking", st.AutoGifs ?? true);
            var playGifs = UI.Check("Play GIFs automatically (otherwise only under the pointer)", st.PlayGifs ?? true);
            body.Children.Add(autoAccept);
            body.Children.Add(autoOptions);
            body.Children.Add(autoGifs);
            body.Children.Add(playGifs);

            var saveLinks = LinkUi.AddSettings(body, svc);

            // Screen sharing
            body.Children.Add(UI.Label("Screen sharing"));
            body.Children.Add(UI.Hint("Nothing is shared until you click Share my screen in a chat, and you can stop at any time. A bar at the top of the shared screen shows who's watching." +
                                      (Platform.IsMac ? " The first time, macOS asks you to allow Screen Recording for " + Brand.Name + " (System Settings → Privacy & Security)." : "")));
            var monitorChips = new List<RadioButton> { UI.Chip("Ask each time", "ask", "mon") };
            foreach (var scr in svc.Screens()) monitorChips.Add(UI.Chip(scr.LongLabel, scr.Index.ToString(CultureInfo.InvariantCulture), "mon"));
            var monTag = st.ScreenMonitor.HasValue ? st.ScreenMonitor.Value.ToString(CultureInfo.InvariantCulture) : "ask";
            (monitorChips.FirstOrDefault(rb => (string)rb.Tag == monTag) ?? monitorChips[0]).IsChecked = true;
            var fpsChips = new[] { UI.Chip("Light (4 fps)", "4", "fps"), UI.Chip("Normal (8 fps)", "8", "fps"), UI.Chip("Smooth (15 fps)", "15", "fps") };
            int fps = st.ScreenFps ?? 8;
            fpsChips.OrderBy(rb => Math.Abs(int.Parse((string)rb.Tag, CultureInfo.InvariantCulture) - fps)).First().IsChecked = true;
            var qChips = new[] { UI.Chip("Data saver", "1", "q"), UI.Chip("Balanced", "2", "q"), UI.Chip("Sharp (full resolution)", "3", "q") };
            var qTag = (st.ScreenQuality ?? 2).ToString(CultureInfo.InvariantCulture);
            (qChips.FirstOrDefault(rb => (string)rb.Tag == qTag) ?? qChips[1]).IsChecked = true;
            var cursorBox = UI.Check("Show my mouse pointer to viewers", st.ScreenCursor ?? true);
            var requestsBox = UI.Check("Let colleagues ask to see my screen (I still choose each time)", st.ScreenRequests ?? true);
            Func<string, TextBlock> sublabel = t => { var tb = UI.Text(t, 12.5).Res(TextBlock.ForegroundProperty, "SubText"); tb.Margin = new Thickness(0, 8, 0, 6); return tb; };
            body.Children.Add(sublabel("Screen to share"));
            body.Children.Add(UI.Chips(monitorChips.ToArray()));
            body.Children.Add(sublabel("Smoothness" + (Platform.IsMac ? " (Macs manage about 2–5 frames a second)" : "")));
            body.Children.Add(UI.Chips(fpsChips));
            body.Children.Add(sublabel("Picture quality"));
            body.Children.Add(UI.Chips(qChips));
            body.Children.Add(cursorBox);
            body.Children.Add(requestsBox);

            // Network
            var extra = UI.Box(string.Join("\n", st.ExtraAddresses));
            extra.AcceptsReturn = true;
            extra.TextWrapping = TextWrapping.NoWrap;
            extra.Height = 80;
            extra.Watermark = "192.168.2.0/24";
            body.Children.Add(UI.Label("Other network segments (optional)"));
            body.Children.Add(UI.Hint("Only needed if colleagues are on a different IP range (subnet or VLAN). One per line: a computer's IP (192.168.2.15) or a whole range (192.168.2.0/24 or 192.168.2.10-80). One computer per range is enough: it introduces everyone it finds to each other."));
            extra.Margin = new Thickness(0, 6, 0, 0);
            body.Children.Add(extra);

            // Updates
            var autoUpdate = UI.Check("Get new versions automatically", st.AutoUpdate ?? true,
                                      "From other computers on your network, not the internet. You're told when one is ready to install.");
            var updateCheck = UI.Btn("Check for updates", "secondary");
            var whatsNew = UI.Btn("What's new", "secondary");
            var updateStatus = UI.Hint("");
            Action showUpdate = () =>
            {
                var s = updater?.State ?? UpdateState.Idle;
                updateCheck.IsEnabled = updater != null && Updater.Enabled && s != UpdateState.Downloading && s != UpdateState.Ready;
                updateStatus.Text = "Version " + Brand.Version + (updater?.StatusText ?? "");
            };
            showUpdate();
            if (updater != null)
            {
                updater.Changed += showUpdate;
                d.W.Closed += (s, e) => updater.Changed -= showUpdate;
                updateCheck.Click += (s, e) => updater.Check(svc.UpdateSources(), true);
            }
            whatsNew.Click += async (s, e) => await WhatsNew.Show(d.W, Changelog.BuiltIn());
            body.Children.Add(UI.Label("Updates"));
            body.Children.Add(autoUpdate);
            body.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 6, 0, 6), Children = { updateCheck, whatsNew } });
            body.Children.Add(updateStatus);

            var ips = svc.Net != null ? string.Join(", ", svc.Net.LocalAddresses()) : "";
            var info = UI.Hint("This " + Platform.Device + ": " + Environment.MachineName + (ips.Length > 0 ? " · " + ips : "") +
                               (svc.Net != null ? " · port " + svc.Net.TcpPort : "") +
                               (svc.SharedTargets.Count > 0 ? "\nAlso using " + svc.SharedTargets.Count + " office-wide address(es) from networks.txt" : "") +
                               "\nChat history is kept on this " + Platform.Device + " in " + svc.Store.Dir);
            info.Margin = new Thickness(0, 18, 0, 0);
            body.Children.Add(info);

            d.Validate = () =>
            {
                if (string.IsNullOrWhiteSpace(name.Text)) { name.Focus(); return d.Fail("Your name can't be empty."); }
                var bad = Lines(extra.Text).Where(x => !Util.IsValidTarget(x)).ToList();
                if (bad.Count > 0)
                    return d.Fail("These aren't valid addresses or ranges: " + string.Join(", ", bad) +
                                  ". Use an IP (192.168.2.15) or a range (192.168.2.0/24 or 192.168.2.10-80), at most 1024 addresses each.");
                var links = saveLinks();
                if (links != null) return d.Fail(links);
                return true;
            };
            d.W.Opened += (s, e) => { name.Focus(); fontList.ScrollIntoView(fontList.SelectedItem); };

            bool ok = await d.Show(owner);
            if (tempPhoto != null) try { File.Delete(tempPhoto); } catch { }
            if (!ok) return false;

            var downloads = (dir.Text ?? "").Trim();
            if (string.Equals(downloads, ChatService.DefaultDownloadDir(), StringComparison.Ordinal)) downloads = null;
            st.ReadReceipts = receipts.IsChecked == true;
            st.TaskbarOnMessage = dock.IsChecked == true;
            st.AutoAcceptFiles = autoAccept.IsChecked == true;
            st.AutoGifs = autoGifs.IsChecked == true;
            st.PlayGifs = GifView.AutoPlay = playGifs.IsChecked == true;
            var chip = autoChips.FirstOrDefault(rb => rb.IsChecked == true);
            st.AutoAcceptMaxMB = chip != null ? int.Parse((string)chip.Tag, CultureInfo.InvariantCulture) : 1024;
            st.StartWithWindows = startup.IsChecked == true;
            var mon = monitorChips.FirstOrDefault(rb => rb.IsChecked == true);
            st.ScreenMonitor = mon == null || (string)mon.Tag == "ask" ? (int?)null : int.Parse((string)mon.Tag, CultureInfo.InvariantCulture);
            st.ScreenFps = int.Parse((string)(fpsChips.FirstOrDefault(rb => rb.IsChecked == true) ?? fpsChips[1]).Tag, CultureInfo.InvariantCulture);
            st.ScreenQuality = int.Parse((string)(qChips.FirstOrDefault(rb => rb.IsChecked == true) ?? qChips[1]).Tag, CultureInfo.InvariantCulture);
            st.ScreenCursor = cursorBox.IsChecked == true;
            st.ScreenRequests = requestsBox.IsChecked == true;
            st.AutoUpdate = autoUpdate.IsChecked == true;
            bool wantPersian = datesPersian.IsChecked == true;
            if (wantPersian != Dates.Persian) svc.SetDateStyle(wantPersian ? "persian" : "western");
            if (newPhoto != null) svc.SetAvatar(newPhoto);
            else if (removePhoto) svc.SetAvatar(null);
            svc.ApplySettings(name.Text, note.Text, downloads, sounds.IsChecked == true, popups.IsChecked == true,
                              autoAway.IsChecked == true, dark.IsChecked == true, Lines(extra.Text),
                              (fontList.SelectedItem as FontChoice)?.Name, selectedSize());
            return true;
        }

        static List<string> Lines(string text) =>
            (text ?? "").Split(new[] { '\r', '\n', ',', ';', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => x.Trim()).Where(x => x.Length > 0).Distinct().ToList();

        // ---------------------------------------------------------------- pick lists

        /// A checkable row with an avatar, a title and a subtitle.
        static CheckBox PickRow(string id, string title, string sub, string photo, bool online, Control glyph = null)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { UI.Text(title, bold: true) } };
            if (!string.IsNullOrEmpty(sub)) text.Children.Add(UI.Hint(sub));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Children = { glyph ?? UI.Avatar(id, title, photo, 32, online), text } };
            return new CheckBox { Content = row, Margin = new Thickness(4, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
        }

        static Border ListFrame(Control content, double height) =>
            new Border
            {
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(6), Height = height, Margin = new Thickness(0, 6, 0, 0),
                Child = new ScrollViewer { Content = content }
            }.Res(Border.BorderBrushProperty, "Line");

        /// Picks the chats to forward messages to.
        public static async Task<List<Conversation>> Forward(Window owner, ChatService svc, List<ChatMessage> msgs, Conversation from)
        {
            bool allFiles = msgs.All(x => x.Kind == "file");
            bool anyFile = msgs.Any(x => x.Kind == "file");
            var convs = svc.Conversations
                .Where(c => c != from && c.CanPost && (!allFiles || (c.CanSendFiles && (c.IsSaved || c.IsOnline))))
                .OrderBy(c => c.Kind == ConvKind.Saved ? 0 : c.Kind == ConvKind.Person ? (c.IsOnline ? 1 : 3) : 2)
                .ThenBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var d = new Dlg("Forward", "Forward", 440);
            var preview = UI.Hint((msgs.Count == 1 ? ChatService.SnippetOf(msgs[0]) : msgs.Count + " messages") +
                                  (anyFile ? "   (files can go to people who are online, or to Saved messages)" : ""));
            preview.MaxLines = 3;
            preview.TextTrimming = TextTrimming.CharacterEllipsis;
            d.Body.Children.Add(preview);
            var filter = UI.Box("", "Search chats");
            filter.Classes.Add("search");
            filter.Margin = new Thickness(0, 12, 0, 0);
            d.Body.Children.Add(filter);
            var rows = new StackPanel();
            var picks = new List<(Conversation conv, CheckBox box)>();
            foreach (var c in convs)
            {
                Control glyph = c.Kind == ConvKind.Person ? null : new Border
                {
                    Width = 32, Height = 32, CornerRadius = new CornerRadius(16),
                    Child = new Icon { Kind = c.GlyphKind ?? "users", Width = 16, Height = 16, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
                }.Res(Border.BackgroundProperty, "AccentSoft");
                var sub = c.Kind == ConvKind.Person ? (c.IsOnline ? "Online" : "Offline") : c.Kind == ConvKind.Saved ? "Only you" : c.Kind == ConvKind.Channel ? "Channel" : "Group";
                var box = PickRow(c.Peer?.Id ?? c.Id, c.Title, sub, c.Peer?.AvatarPath, c.Kind != ConvKind.Person || c.IsOnline, glyph);
                picks.Add((c, box));
                rows.Children.Add(box);
            }
            if (convs.Count == 0) rows.Children.Add(UI.Hint("There's nowhere to forward this right now."));
            filter.TextChanged += (s, e) =>
            {
                var q = Util.Normalize((filter.Text ?? "").Trim());
                foreach (var p in picks) p.box.IsVisible = q.Length == 0 || p.box.IsChecked == true || Util.Normalize(p.conv.Title).Contains(q);
            };
            d.Body.Children.Add(ListFrame(rows, 300));
            d.Validate = () => picks.Any(p => p.box.IsChecked == true) || d.Fail("Pick at least one chat.");
            d.W.Opened += (s, e) => filter.Focus();
            if (!await d.Show(owner)) return null;
            return picks.Where(p => p.box.IsChecked == true).Select(p => p.conv).ToList();
        }

        /// New group (channel = false) or new channel (channel = true).
        public static async Task<PickResult> NewConversation(Window owner, ChatService svc, bool channel)
        {
            var d = new Dlg(channel ? "New channel" : "New group", channel ? "Create channel" : "Create group", 440);
            if (channel) d.Body.Children.Add(UI.Hint("Only you can post in a channel; everyone else follows along. Good for announcements."));
            var name = UI.Box("");
            d.Body.Children.Add(UI.Label(channel ? "Channel name" : "Group name"));
            d.Body.Children.Add(name);

            RadioButton audAll = null, audSome = null;
            if (channel)
            {
                audAll = UI.Chip("Everyone on the network", "all", "aud");
                audSome = UI.Chip("Only people I pick", "some", "aud");
                audAll.IsChecked = true;
                d.Body.Children.Add(UI.Label("Who can follow it"));
                d.Body.Children.Add(UI.Chips(audAll, audSome));
            }
            d.Body.Children.Add(UI.Label(channel ? "Pick people" : "Members"));
            var rows = new StackPanel();
            var picks = new List<(Peer peer, CheckBox box)>();
            foreach (var p in svc.KnownPeers.OrderByDescending(p => p.Online).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var box = PickRow(p.Id, p.Name, p.Online ? Util.StatusLabel(p.Status) : "Offline", p.AvatarPath, p.Online);
                picks.Add((p, box));
                rows.Children.Add(box);
            }
            if (picks.Count == 0) rows.Children.Add(UI.Hint("No one else has been seen on the network yet."));
            var frame = ListFrame(rows, 260);
            d.Body.Children.Add(frame);
            if (channel)
            {
                Action sync = () => { bool all = audAll.IsChecked == true; frame.IsEnabled = !all; frame.Opacity = all ? 0.45 : 1; };
                audAll.IsCheckedChanged += (s, e) => sync();
                sync();
            }
            d.Validate = () =>
            {
                bool everyone = channel && audAll.IsChecked == true;
                if (string.IsNullOrWhiteSpace(name.Text)) return d.Fail(channel ? "Give the channel a name." : "Give the group a name.");
                if (!everyone && !picks.Any(p => p.box.IsChecked == true)) return d.Fail("Pick at least one person.");
                return true;
            };
            d.W.Opened += (s, e) => name.Focus();
            if (!await d.Show(owner)) return null;
            return new PickResult
            {
                Name = name.Text.Trim(),
                Everyone = channel && audAll.IsChecked == true,
                People = picks.Where(p => p.box.IsChecked == true).Select(p => p.peer).ToList()
            };
        }
    }
}
