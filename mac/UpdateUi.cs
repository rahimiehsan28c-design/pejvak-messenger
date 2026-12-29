using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace Hallway
{
    /// Updates on Mac and Linux: new versions are copied from colleagues and checked by themselves, and installed by the person
    /// (macOS has to approve the new app, and a .deb needs an administrator), so the last step opens the package.
    public partial class MainWindow
    {
        Updater updater;
        DispatcherTimer updateTimer;
        DateTime nextUpdateCheck;
        bool showUpdated;

        /// The key in update.json, or null when this build doesn't update itself (running on Windows for testing).
        static string UpdatePlatform
        {
            get
            {
                var cpu = RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
                if (Platform.IsMac) return "mac-" + cpu;
                if (Platform.IsLinux) return "linux-" + (AppContext.BaseDirectory.StartsWith("/opt/", StringComparison.Ordinal) ? "deb-" : "") + cpu;
                return null;
            }
        }

        void InitUpdates()
        {
            UpdateOpen.Click += async (s, e) => await InstallUpdate();
            UpdateNotes.Click += async (s, e) =>
                await WhatsNew.Show(this, updater?.State == UpdateState.Ready
                    ? updater.Update.Notes.Where(n => UpdateInfo.IsNewer(n.Version, Brand.Version)).ToList()
                    : Changelog.BuiltIn());
            UpdateClose.Click += (s, e) => { showUpdated = false; ShowUpdateBanner(); };
            if (demo) return;

            if (svc.Settings.LastVersion != Brand.Version)
            {
                showUpdated = !svc.Store.IsNew;
                svc.Settings.LastVersion = Brand.Version;
                svc.SaveSettings();
            }
            if (UpdatePlatform != null)
            {
                updater = new Updater(svc.Store.Dir, UpdatePlatform, Brand.Version, a => Dispatcher.UIThread.Post(a));
                updater.Changed += ShowUpdateBanner;
                svc.Updates = updater;
                nextUpdateCheck = DateTime.UtcNow.AddSeconds(10 + Random.Shared.Next(60));
                updateTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
                updateTimer.Tick += (s, e) =>
                {
                    if (DateTime.UtcNow < nextUpdateCheck) return;
                    nextUpdateCheck = DateTime.UtcNow.AddSeconds(20 + Random.Shared.Next(60));
                    var sources = svc.UpdateSources();
                    if (!(svc.Settings.AutoUpdate ?? true)) sources = sources.Where(x => x.Push).ToList(); // switched off: only what's pushed to everyone
                    if (updater.Wants(sources)) updater.Check(sources, false);
                };
                updateTimer.Start();
            }
            ShowUpdateBanner();
        }

        void ShowUpdateBanner()
        {
            bool ready = updater?.State == UpdateState.Ready;
            UpdateBanner.IsVisible = ready || showUpdated;
            UpdateOpen.IsVisible = ready;
            UpdateClose.IsVisible = !ready;
            UpdateTitle.Text = ready ? "Version " + updater.Update.Version + " is ready" : "Updated to version " + Brand.Version;
            UpdateText.Text = ready ? (updater.Update.Push ? "Please install it now: it was pushed to everyone. It" : "It's copied and checked. Installing it") + " takes a minute; your chats stay as they are." : "See what changed in this version.";
        }

        internal void DemoUpdate()
        {
            UpdateBanner.IsVisible = true;
            UpdateClose.IsVisible = false;
            UpdateTitle.Text = "Version " + Brand.Version + " is ready";
            UpdateText.Text = "It's downloaded and checked. Installing takes a minute; your chats stay as they are.";
        }

        async Task InstallUpdate()
        {
            if (updater?.State != UpdateState.Ready) return;
            string copy;
            try
            {
                var folder = svc.DownloadDir();
                Directory.CreateDirectory(folder);
                copy = Path.Combine(folder, updater.Update.Files[UpdatePlatform].Name);
                File.Copy(updater.FilePath, copy, true);
            }
            catch (Exception ex) { await Dialogs.Info(this, Brand.Name, "The update couldn't be saved: " + ex.Message); return; }
            Platform.Reveal(copy);
            var name = Path.GetFileName(copy);
            await Dialogs.Info(this, "Install version " + updater.Update.Version, Platform.IsMac
                ? "1. Double-click " + name + " (shown in Finder) to unpack it.\n2. Quit " + Brand.Name + " (⌘Q).\n" +
                  "3. Right-click “Install Pejvak Messenger.command” → Open. It replaces the old version and opens the new one."
                : name.EndsWith(".deb", StringComparison.Ordinal)
                    ? "Double-click " + name + " (shown in your file manager), or run:\n\nsudo apt install \"" + copy + "\"\n\nThen quit " + Brand.Name + " (Ctrl+Q) and open it again."
                    : "Unpack " + name + " (shown in your file manager), quit " + Brand.Name + " (Ctrl+Q), run ./install.sh from the unpacked folder, and open it again.");
        }
    }

    /// The changelog, in Persian.
    static class WhatsNew
    {
        public static async Task Show(Window owner, List<ChangeEntry> entries)
        {
            var d = new Dlg("What's new", "بستن", 560, scroll: true, cancelText: null);
            d.Body.FlowDirection = FlowDirection.RightToLeft;
            if (entries.Count == 0) d.Body.Children.Add(UI.Text("برای این نسخه توضیحی ثبت نشده است."));
            foreach (var e in entries)
            {
                var date = UI.Hint(e.DateText);
                date.VerticalAlignment = VerticalAlignment.Bottom;
                d.Body.Children.Add(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 14, 0, 4),
                    Children = { UI.Text(e.Title, 15, true).Res(TextBlock.ForegroundProperty, "Accent"), date }
                });
                foreach (var item in e.Items)
                {
                    var dot = UI.Text("•").Res(TextBlock.ForegroundProperty, "SubText");
                    dot.Margin = new Thickness(2, 0, 8, 0);
                    DockPanel.SetDock(dot, Dock.Left);
                    var text = UI.Text(item.Replace("\u200C", Dates.HalfSpace));
                    text.LineHeight = 23;
                    text.Margin = new Thickness(0, 0, 24, 0); // long Persian lines come out slightly wider than measured
                    d.Body.Children.Add(new DockPanel { Margin = new Thickness(0, 5, 0, 0), Children = { dot, text } });
                }
            }
            await d.Show(owner);
        }
    }
}
