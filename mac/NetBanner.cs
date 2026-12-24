using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Hallway
{
    /// The "can't reach your colleagues" banner: we hear their presence broadcasts, but every connection to them
    /// fails with "no route to host". On macOS 15+ that's Local Network privacy blocking the app.
    public partial class MainWindow
    {
        public const string SignCommand = "codesign --force --deep --sign - \"/Applications/Pejvak Messenger.app\"";

        void InitNetBanner()
        {
            NetBannerText.Text = Platform.IsMac
                ? "macOS is blocking " + Brand.Name + " from the local network, so people show as offline and your messages wait. " +
                  "Turn on " + Brand.Name + " under Privacy & Security → Local Network, then quit (⌘Q) and reopen the app."
                : "Colleagues can be heard on the network but connections to them are blocked. A firewall on this computer is the usual cause: " +
                  "allow UDP port 47800 and TCP ports 47801–47840.";
            NetBannerFix.IsVisible = Platform.IsMac;
            NetBannerFix.Click += (s, e) => Platform.OpenLocalNetworkSettings();
            NetBannerHelp.Click += async (s, e) => await ShowNetworkHelp();
            svc.NetworkBlockedChanged += UpdateNetBanner;
            UpdateNetBanner();
        }

        void UpdateNetBanner() => NetBanner.IsVisible = svc.NetworkBlocked && !demo;
        internal void DemoNetBanner() => NetBanner.IsVisible = true;

        async System.Threading.Tasks.Task ShowNetworkHelp()
        {
            var d = new Dlg("Can't reach your colleagues", "Done", 520, cancelText: null);
            if (Platform.IsMac)
            {
                d.Body.Children.Add(UI.Text("1. Open System Settings → Privacy & Security → Local Network and make sure " + Brand.Name +
                                            " is switched on. Then quit it (⌘Q) and open it again from Applications."));
                d.Body.Children.Add(Spaced(UI.Text("2. If it isn't in that list, or it's on and still nothing works: quit " + Brand.Name +
                                                   ", open Terminal (Applications → Utilities) and run this once:")));
                var cmd = new SelectableTextBlock { Text = SignCommand, FontFamily = new FontFamily("Menlo, Consolas, monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
                var copy = UI.Btn("Copy command", "secondary");
                copy.Classes.Add("small");
                copy.Click += async (s, e) => { try { await Clipboard.SetTextAsync(SignCommand); copy.Content = "Copied"; } catch { } };
                d.Body.Children.Add(Spaced(new Border
                {
                    CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8),
                    Child = new DockPanel { Children = { DockRight(copy), cmd } }
                }.Res(Border.BackgroundProperty, "Hover")));
                d.Body.Children.Add(Spaced(UI.Hint("It gives the app a proper (local, free) signature so macOS can ask for and remember the " +
                                                   "Local Network permission. Then open the app from Applications (not from Terminal) and click Allow.")));
                d.Body.Children.Add(Spaced(UI.Text("3. If colleagues still can't message you: System Settings → Network → Firewall. Either turn it off, or under " +
                                                   "Options set " + Brand.Name + " to \"Allow incoming connections\".")));
                d.Body.Children.Add(Spaced(UI.Text("4. A VPN that's connected can also hide the office network. Disconnect it and try again.")));
            }
            else
            {
                d.Body.Children.Add(UI.Text("Allow " + Brand.Name + " through this computer's firewall (UDP 47800 and TCP 47801–47840). For example:"));
                d.Body.Children.Add(Spaced(new SelectableTextBlock
                {
                    Text = "sudo ufw allow 47800/udp && sudo ufw allow 47801:47840/tcp\nsudo firewall-cmd --permanent --add-port=47800/udp --add-port=47801-47840/tcp && sudo firewall-cmd --reload",
                    FontFamily = new FontFamily("monospace"), FontSize = 12, TextWrapping = TextWrapping.Wrap
                }));
                d.Body.Children.Add(Spaced(UI.Text("A connected VPN can also hide the office network.")));
            }
            await d.Show(this);
        }

        static Control Spaced(Control c) { c.Margin = new Thickness(0, 10, 0, 0); return c; }
        static Control DockRight(Control c) { DockPanel.SetDock(c, Dock.Right); c.Margin = new Thickness(8, 0, 0, 0); c.VerticalAlignment = VerticalAlignment.Top; return c; }
    }
}
