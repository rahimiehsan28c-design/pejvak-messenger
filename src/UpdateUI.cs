using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hallway
{
    // ================================================================ main window: updates

    public partial class MainWindow
    {
        internal const string UpdatePlatform = "windows";
        Updater updater;
        Border updateBanner;
        TextBlock updateTitle, updateText;
        Button updateRestart, updateNotes, updateClose;
        DispatcherTimer updateTimer;
        DateTime nextUpdateCheck;
        bool showUpdated, autoInstallFailed, installing;

        static string ExePath { get { return Assembly.GetExecutingAssembly().Location; } }

        void InitUpdates()
        {
            updateBanner = Find<Border>("UpdateBanner");
            updateTitle = Find<TextBlock>("UpdateTitle");
            updateText = Find<TextBlock>("UpdateText");
            updateRestart = Find<Button>("UpdateRestart");
            updateNotes = Find<Button>("UpdateNotes");
            updateClose = Find<Button>("UpdateClose");
            updateRestart.Click += (s, e) => InstallUpdate(false);
            updateNotes.Click += (s, e) => ShowWhatsNew();
            updateClose.Click += (s, e) => { showUpdated = false; UpdateBanner(); };
            if (demo) return;

            updater = new Updater(svc.Store.Dir, UpdatePlatform, Brand.Version, a => W.Dispatcher.BeginInvoke(a));
            updater.Changed += UpdateBanner;
            updater.Changed += ConsiderPush;
            svc.Updates = updater;
            RestoreDrafts();

            // First start of a new version: offer to show what changed.
            if (svc.Settings.LastVersion != Brand.Version)
            {
                showUpdated = !svc.Store.IsNew;
                svc.Settings.LastVersion = Brand.Version;
                svc.SaveSettings();
            }
            UpdateBanner();

            // Colleagues' computers say when they have a newer version. Not everyone fetches it in the same second.
            var random = new Random();
            nextUpdateCheck = DateTime.UtcNow.AddSeconds(10 + random.Next(60));
            bool cleaned = false;
            updateTimer = new DispatcherTimer(DispatcherPriority.Background, W.Dispatcher) { Interval = TimeSpan.FromSeconds(20) };
            updateTimer.Tick += (s, e) =>
            {
                if (!cleaned) { cleaned = true; ExeSwap.CleanOld(ExePath); } // this version runs fine: the previous one can go
                if (DateTime.UtcNow >= nextUpdateCheck)
                {
                    nextUpdateCheck = DateTime.UtcNow.AddSeconds(20 + random.Next(60));
                    var sources = svc.UpdateSources();
                    if (!AutoUpdate) sources = sources.Where(x => x.Push).ToList(); // switched off: only what's pushed to everyone
                    if (updater.Wants(sources)) updater.Check(sources, false);
                }
                ConsiderPush();
                if (CanInstallQuietly()) InstallUpdate(true);
            };
            updateTimer.Start();
#if UPDATE_TEST
            updater.Changed += () => { if (updater.State == UpdateState.Ready && !updater.Update.Push) W.Dispatcher.BeginInvoke(new Action(() => InstallUpdate(true))); };
            var test = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            test.Tick += (s, e) => { var found = svc.UpdateSources(); if (updater.Wants(found)) updater.Check(found, false); };
            test.Start();
            var share = Environment.GetEnvironmentVariable("PEJVAK_TEST_SHARE");
            if (share != null)
            {
                var once = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
                once.Tick += (s, e) => { once.Stop(); updater.Share(share, json => SigningKey.Sign(SigningKey.Unlock(System.IO.File.ReadAllText(SigningKey.Find(share)), Environment.GetEnvironmentVariable("PEJVAK_TEST_PASSWORD")), json), true, err => { Log.Write("test share: " + (err ?? "ok")); svc.AnnounceUpdate(); }); };
                once.Start();
            }
#endif
        }

        bool AutoUpdate { get { return svc.Settings.AutoUpdate ?? true; } }

        void UpdateBanner()
        {
            bool ready = updater != null && updater.State == UpdateState.Ready;
            updateBanner.Visibility = ready || showUpdated ? Visibility.Visible : Visibility.Collapsed;
            updateRestart.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
            updateClose.Visibility = ready ? Visibility.Collapsed : Visibility.Visible;
            updateTitle.Text = ready ? "Version " + updater.Update.Version + " is ready" : "Updated to version " + Brand.Version;
            updateText.Text = ready ? "Restarting takes a few seconds. Your chats stay as they are." : "See what changed in this version.";
        }

        internal void DemoUpdate()
        {
            updateBanner.Visibility = Visibility.Visible;
            updateClose.Visibility = Visibility.Collapsed;
            updateTitle.Text = "Version " + Brand.Version + " is ready";
            updateText.Text = "Restarting takes a few seconds. Your chats stay as they are.";
        }

        void ShowWhatsNew()
        {
            if (updater != null && updater.State == UpdateState.Ready)
                WhatsNew.Show(W, updater.Update.Notes.Where(n => UpdateInfo.IsNewer(n.Version, Brand.Version)).ToList());
            else WhatsNew.Show(W, Changelog.BuiltIn());
        }

        /// Things a restart would cut off.
        bool RestartInTheWay { get { return svc.HasTransfers || svc.ActiveShare != null || viewers.Count > 0; } }

        // ---- a version pushed to everyone: a minute's notice, then it installs

        PushCountdown countdown;
        DateTime pushReadyAt;

        void ConsiderPush()
        {
            if (updater.State != UpdateState.Ready || !updater.Update.Push || countdown != null || installing || autoInstallFailed) return;
            if (pushReadyAt == DateTime.MinValue) pushReadyAt = DateTime.UtcNow;
            if (!CanRestartForPush || !ExeSwap.CanWrite(ExePath)) return; // tried again every 20 seconds; without write access the card stays
            int seconds = 60;
#if UPDATE_TEST
            seconds = 5;
#endif
            countdown = new PushCountdown(updater.Update.Version, seconds, () => CanRestartForPush, () => { countdown = null; InstallUpdate(true); });
        }

        /// Waits for transfers and screen sharing, and up to ten minutes for an open dialog.
        bool CanRestartForPush
        {
            get { return !RestartInTheWay && (!ComponentDispatcher.IsThreadModal || (DateTime.UtcNow - pushReadyAt).TotalMinutes > 10); }
        }

        // ---- unsent text survives the restart

        const string DraftsFile = "drafts.json";

        void SaveDrafts()
        {
            if (current != null) drafts[current] = composer.Text;
            bool open = W.IsVisible && W.WindowState != WindowState.Minimized;
            var list = drafts.Where(d => !string.IsNullOrWhiteSpace(d.Value) || d.Key == current && open).Select(d => new Dictionary<string, object>
            {
                { "conv", d.Key.Id }, { "text", d.Value }, { "open", d.Key == current && open }, { "edit", d.Key == current && editing != null ? editing.Id : "" }
            }).ToList();
            svc.Store.SaveList(DraftsFile, list);
        }

        void RestoreDrafts()
        {
            var list = svc.Store.LoadList(DraftsFile);
            if (list.Count == 0) return;
            try { System.IO.File.Delete(Path.Combine(svc.Store.Dir, DraftsFile)); } catch { }
            foreach (var d in list)
            {
                var c = svc.FindConversation(Json.Str(d, "conv"));
                var text = Json.Str(d, "text") ?? "";
                if (c == null) continue;
                drafts[c] = text;
#if UPDATE_TEST
                Log.Write("test draft restored: " + text);
#endif
                if (!Json.Bool(d, "open")) continue;
                var edit = Json.Str(d, "edit");
                W.Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (current != null) return;
                    Open(c);
                    var m = string.IsNullOrEmpty(edit) ? null : svc.FindMessage(c, edit);
                    if (m == null) return;
                    StartEdit(m);
                    composer.Text = text;
                    composer.CaretIndex = text.Length;
                }), DispatcherPriority.Loaded);
            }
        }

        /// Nobody is using the app: closed to the tray (or minimised), five minutes without mouse or keyboard, nothing under way.
        bool CanInstallQuietly()
        {
            return updater.State == UpdateState.Ready && !installing && !autoInstallFailed && AutoUpdate &&
                   (!W.IsVisible || W.WindowState == WindowState.Minimized) && Util.IdleSeconds() >= 300 &&
                   !RestartInTheWay && !ComponentDispatcher.IsThreadModal &&
                   !Application.Current.Windows.Cast<Window>().Any(x => x != W && x.IsVisible) && ExeSwap.CanWrite(ExePath);
        }

        async void InstallUpdate(bool quiet)
        {
            if (installing || updater == null || updater.State != UpdateState.Ready) return;
            if (!quiet && RestartInTheWay &&
                MessageBox.Show(W, "Restarting now stops files that are being sent or received and screen sharing.\n\nRestart anyway?",
                                Brand.Name, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            installing = true;
            try
            {
                var version = updater.Update.Version;
                if (ExeSwap.CanWrite(ExePath)) ExeSwap.Install(ExePath, updater.FilePath, updater.Update.Files[UpdatePlatform]);
                else if (quiet) return;
                else
                {
                    updateRestart.IsEnabled = false;
                    var error = await InstallAsAdmin(updater.FilePath);
                    if (error != null) { MessageBox.Show(W, error, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Information); return; }
                }
                Log.Write("update: installed version " + version + ", restarting");
                SaveDrafts();
                bool hidden = !W.IsVisible || W.WindowState == WindowState.Minimized;
                var args = "--wait-pid " + Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture) +
                           (Program.Profile != null ? " --profile " + Program.Profile : "") + (hidden ? " --minimized" : "");
                Process.Start(new ProcessStartInfo(ExePath, args) { UseShellExecute = false });
                Quit();
            }
            catch (Exception ex)
            {
                Log.Write("update: install failed: " + ex);
                autoInstallFailed = true;
                if (!quiet) MessageBox.Show(W, "The update couldn't be installed.\n\n" + ex.Message, Brand.Name, MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally { installing = false; updateRestart.IsEnabled = true; }
        }

        /// For copies in C:\Program Files: the installed program (not the download) runs once as administrator and replaces itself.
        static Task<string> InstallAsAdmin(string file)
        {
            return Task.Run(() =>
            {
                try
                {
                    using (var p = Process.Start(new ProcessStartInfo(ExePath, "--install-update \"" + file + "\"") { UseShellExecute = true, Verb = "runas" }))
                    {
                        p.WaitForExit();
                        return p.ExitCode == 0 ? null : "The update couldn't be installed. The details are in messenger.log in your Pejvak Messenger data folder, or ask your IT person to replace PejvakMessenger.exe.";
                    }
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    return "Pejvak Messenger is in a folder that only an administrator can change, so installing the update needs an administrator's approval.";
                }
            });
        }

        /// Runs as administrator (see above). It trusts nothing it's given: the signature is checked again here with the key
        /// built into the installed program, only a newer version is accepted, and only this program's own file is replaced.
        internal static int InstallElevated(string file)
        {
            try
            {
                string json, signature;
                var info = Updater.ReadSigned(Path.GetDirectoryName(Path.GetFullPath(file)), out json, out signature);
                UpdateFile f;
                if (info == null || !UpdateInfo.IsNewer(info.Version, Brand.Version) || !info.Files.TryGetValue(UpdatePlatform, out f)) return 2;
                ExeSwap.Install(ExePath, file, f);
                return 0;
            }
            catch { return 1; }
        }
    }

    // ================================================================ pushing a version to everyone

    /// "Restarts in 60 seconds" in the corner of the screen. When the time is up it waits until nothing is in the way.
    sealed class PushCountdown
    {
        readonly DispatcherTimer timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        internal readonly Window W;

        public PushCountdown(string version, int seconds, Func<bool> clear, Action install, bool demo = false)
        {
            W = Ui.Dialog("Update", 380, null);
            W.Topmost = true;
            W.ShowActivated = false; // don't take the keyboard from whatever they're typing in
            var root = new StackPanel { Margin = new Thickness(22, 18, 22, 18) };
            root.Children.Add(new TextBlock { Text = "Version " + version + " is being installed", FontSize = 16, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) }.Res(TextBlock.ForegroundProperty, "SubText");
            root.Children.Add(text);
            var now = Ui.Btn("Restart now", "PrimaryButton");
            now.HorizontalAlignment = HorizontalAlignment.Right;
            root.Children.Add(now);
            W.Content = root;
            W.WindowStartupLocation = WindowStartupLocation.Manual;
            W.Loaded += (s, e) =>
            {
                var area = SystemParameters.WorkArea;
                W.Left = area.Right - W.ActualWidth - 16;
                W.Top = area.Bottom - W.ActualHeight - 16;
            };

            Action show = () => text.Text = seconds > 0
                ? Brand.Name + " restarts in " + seconds + (seconds == 1 ? " second" : " seconds") + ". Text you haven't sent is kept."
                : "Waiting for file transfers and screen sharing to finish, then it restarts.";
            Action finish = () => { timer.Stop(); W.Close(); install(); };
            timer.Tick += (s, e) =>
            {
                if (seconds > 0) seconds--;
                now.IsEnabled = clear();
                if (seconds == 0 && clear()) finish(); else show();
            };
            now.Click += (s, e) => { if (clear()) finish(); };
            show();
            if (demo) return;
            W.Show(); // closing it only hides it: the countdown goes on
            timer.Start();
        }
    }

    /// For the publisher: choose a release, type the password, send it to every computer.
    static class PushDialog
    {
        public static Window Build(Window owner, ChatService svc, Updater updater)
        {
            var w = Ui.Dialog("Push to everyone", 460, owner);
            var root = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            root.Children.Add(new TextBlock { Text = "Push an update to everyone", FontSize = 18, FontWeight = FontWeights.SemiBold });
            root.Children.Add(Hint("Sends a release made with release.cmd to every computer on the network. Ones that are off get it when they're switched on.", 4));

            root.Children.Add(Label("Release"));
            var pick = Ui.Btn("Choose update.json…", "SecondaryButton");
            pick.HorizontalAlignment = HorizontalAlignment.Left;
            root.Children.Add(pick);
            var chosen = Hint("", 6);
            chosen.Visibility = Visibility.Collapsed;
            root.Children.Add(chosen);

            root.Children.Add(Label("Update password"));
            var password = new PasswordBox { Padding = new Thickness(8, 7, 8, 7), BorderThickness = new Thickness(1) };
            password.Res(Control.BackgroundProperty, "InputBg").Res(Control.ForegroundProperty, "Text").Res(Control.BorderBrushProperty, "Line").Res(PasswordBox.CaretBrushProperty, "Text");
            root.Children.Add(password);
            root.Children.Add(Hint("The one you chose in release.cmd. It stays on this PC.", 6));

            var right = new CheckBox { Content = "Install right away", IsChecked = true, Margin = new Thickness(0, 16, 0, 0) };
            root.Children.Add(right);
            var how = Hint("", 4);
            how.Margin = new Thickness(27, 4, 0, 0);
            Action explain = () => how.Text = right.IsChecked == true
                ? "Everyone sees a one-minute countdown, then the app restarts. It waits for file transfers and screen sharing, and keeps unsent text."
                : "Each computer installs it when nobody is using it, or when someone clicks Restart to update.";
            right.Checked += (s, e) => explain();
            right.Unchecked += (s, e) => explain();
            explain();
            root.Children.Add(how);

            var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0), Visibility = Visibility.Collapsed }.Res(TextBlock.ForegroundProperty, "Danger");
            root.Children.Add(error);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var cancel = Ui.Btn("Cancel", "SecondaryButton");
            cancel.IsCancel = true;
            var ok = Ui.Btn("Push to everyone", "PrimaryButton");
            ok.IsDefault = true;
            ok.IsEnabled = false;
            ok.Margin = new Thickness(8, 0, 0, 0);
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);
            w.Content = root;

            string folder = null;
            Action<string> fail = t => { error.Text = t; error.Visibility = Visibility.Visible; };
            Action ready = () => ok.IsEnabled = folder != null && password.Password.Length > 0;
            password.PasswordChanged += (s, e) => ready();
            pick.Click += (s, e) =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog { Title = "Choose update.json in the release folder", Filter = "Release description|update.json" };
                if (dlg.ShowDialog(w) != true) return;
                error.Visibility = Visibility.Collapsed;
                folder = null;
                chosen.Visibility = Visibility.Collapsed;
                UpdateInfo info = null;
                try { info = UpdateInfo.Parse(File.ReadAllText(dlg.FileName)); } catch { }
                if (info == null) fail("That file isn't a release description.");
                else
                {
                    folder = Path.GetDirectoryName(dlg.FileName);
                    var kinds = new[] { "windows", "mac", "linux" }.Where(k => info.Files.Keys.Any(f => f.StartsWith(k, StringComparison.Ordinal)))
                        .Select(k => k == "windows" ? "Windows" : k == "mac" ? "Mac" : "Linux").ToArray();
                    chosen.Text = "Version " + info.Version + " for " + string.Join(", ", kinds);
                    chosen.Visibility = Visibility.Visible;
                    password.Focus();
                }
                ready();
            };
            ok.Click += async (s, e) =>
            {
                error.Visibility = Visibility.Collapsed;
                ok.IsEnabled = pick.IsEnabled = password.IsEnabled = right.IsEnabled = false;
                ok.Content = "Signing…";
                string typed = password.Password, problem = null, key = null, from = folder;
                bool push = right.IsChecked == true;
                try
                {
                    key = await Task.Run(() =>
                    {
                        var file = SigningKey.Find(from);
                        if (file == null) throw new FileNotFoundException("Your key file (" + SigningKey.FileName + ") wasn't found in the release folder or the project folder above it.");
                        return SigningKey.Unlock(File.ReadAllText(file), typed);
                    });
                    if (key == null) problem = "That password isn't right.";
                }
                catch (Exception ex) { problem = ex.Message; }
                Action<string> done = err =>
                {
                    ok.Content = "Push to everyone";
                    ok.IsEnabled = pick.IsEnabled = password.IsEnabled = right.IsEnabled = true;
                    if (err != null) { fail(err); password.SelectAll(); password.Focus(); return; }
                    svc.AnnounceUpdate();
                    if (!w.IsVisible) return;
                    var version = updater.Offer.Info.Version;
                    w.Close();
                    MessageBox.Show(owner, "Version " + version + " is on its way. Computers that are on get it within a couple of minutes, and pass it on to ones switched on later.\n\n" +
                                    "Keep " + Brand.Name + " running here until a few have it. The top of a chat shows which version that person has.",
                                    Brand.Name, MessageBoxButton.OK, MessageBoxImage.Information);
                };
                if (problem != null) { done(problem); return; }
                updater.Share(from, json => SigningKey.Sign(key, json), push, done);
            };
            return w;
        }

        static TextBlock Label(string text)
        {
            var t = new TextBlock { Text = text };
            t.SetResourceReference(FrameworkElement.StyleProperty, "FieldLabel");
            return t;
        }

        static TextBlock Hint(string text, double top)
        {
            var t = new TextBlock { Text = text, Margin = new Thickness(0, top, 0, 0), TextWrapping = TextWrapping.Wrap };
            t.SetResourceReference(FrameworkElement.StyleProperty, "Hint");
            return t;
        }
    }

    // ================================================================ what's new (Persian)

    static class WhatsNew
    {
        public static void Show(Window owner, List<ChangeEntry> entries) { Build(owner, entries).ShowDialog(); }

        internal static Window Build(Window owner, List<ChangeEntry> entries)
        {
            var w = Ui.Dialog("What's new", 540, owner);
            w.MaxHeight = 640;
            var root = new DockPanel();

            var close = Ui.Btn("بستن", "PrimaryButton");
            close.IsCancel = true;
            close.IsDefault = true;
            close.HorizontalAlignment = HorizontalAlignment.Left;
            close.Margin = new Thickness(0, 16, 0, 0);
            DockPanel.SetDock(close, Dock.Bottom);
            root.Children.Add(close);

            var list = new StackPanel { FlowDirection = FlowDirection.RightToLeft, Margin = new Thickness(12, 0, 0, 0) };
            list.Children.Add(new TextBlock { Text = "تازه‌های پژواک مسنجر", FontSize = 20, FontWeight = FontWeights.SemiBold });
            if (entries.Count == 0) list.Children.Add(new TextBlock { Text = "برای این نسخه توضیحی ثبت نشده است.", Margin = new Thickness(0, 12, 0, 0) });
            foreach (var e in entries)
            {
                var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 18, 0, 4) };
                head.Children.Add(new TextBlock { Text = e.Title, FontSize = 15, FontWeight = FontWeights.SemiBold }.Res(TextBlock.ForegroundProperty, "Accent"));
                if (e.DateText.Length > 0)
                    head.Children.Add(new TextBlock { Text = e.DateText, FontSize = 12, Margin = new Thickness(10, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom }
                        .Res(TextBlock.ForegroundProperty, "SubText"));
                list.Children.Add(head);
                foreach (var item in e.Items)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 5, 0, 0) };
                    var dot = new TextBlock { Text = "•", Margin = new Thickness(2, 0, 8, 0) }.Res(TextBlock.ForegroundProperty, "SubText");
                    DockPanel.SetDock(dot, Dock.Left);
                    row.Children.Add(dot);
                    row.Children.Add(new TextBlock { Text = item, TextWrapping = TextWrapping.Wrap, LineHeight = 23 });
                    list.Children.Add(row);
                }
            }
            root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false, Content = list });
            w.Content = new Border { Background = Brushes.Transparent, Padding = new Thickness(26, 20, 18, 20), Child = root };
            return w;
        }

        /// Screenshots only.
        internal static void Demo(string path)
        {
            Demo(Build(null, Changelog.BuiltIn()), path);
        }

        internal static void Demo(Window w, string path)
        {
            w.WindowStartupLocation = WindowStartupLocation.Manual;
            w.Left = -20000;
            w.ShowActivated = false;
            w.Show();
            Snapshot.Render(w, path);
            w.Close();
        }
    }
}
