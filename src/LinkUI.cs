using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Hallway
{
    /// Link cards on Windows: the pictures, keeping the Jira token safe, and its part of Settings.
    static class LinkUi
    {
        public static void Install(ChatService svc)
        {
            LinkCard.Enabled = svc.Settings.LinkPreviews ?? true;
            svc.MakePreviewPicture = Shrink;
            // Windows encrypts it for this Windows account: the file is useless on another computer or to someone else.
            svc.ProtectSecret = s => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(s), null, DataProtectionScope.CurrentUser));
            svc.UnprotectSecret = s => Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser));
        }

        /// Background thread.
        static byte[] Shrink(byte[] data)
        {
            int w, h;
            using (var ms = new MemoryStream(data))
            {
                var f = BitmapFrame.Create(ms, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
                w = f.PixelWidth;
                h = f.PixelHeight;
            }
            if (w < 60 || h < 60 || (long)w * h > 40000000) return null; // a tracking dot or an icon; or absurdly large
            using (var ms = new MemoryStream(data))
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                if (w > 640 || h > 640) { if (w >= h) bi.DecodePixelWidth = 640; else bi.DecodePixelHeight = 640; }
                bi.StreamSource = ms;
                bi.EndInit();
                bi.Freeze();
                // JPEG has no see-through parts: put them on white.
                var v = new DrawingVisual();
                using (var dc = v.RenderOpen())
                {
                    var all = new Rect(0, 0, bi.PixelWidth, bi.PixelHeight);
                    dc.DrawRectangle(Brushes.White, null, all);
                    dc.DrawImage(bi, all);
                }
                var flat = new RenderTargetBitmap(bi.PixelWidth, bi.PixelHeight, 96, 96, PixelFormats.Pbgra32);
                flat.Render(v);
                var enc = new JpegBitmapEncoder { QualityLevel = 80 };
                enc.Frames.Add(BitmapFrame.Create(flat));
                using (var o = new MemoryStream()) { enc.Save(o); return o.ToArray(); }
            }
        }

        /// The Jira part of the Settings window. Returns what to run on Save; it gives back a message when something's wrong.
        public static Func<string> InitSettings(Window w, ChatService svc, Action<string> open)
        {
            Func<string, FrameworkElement> find = n => (FrameworkElement)w.FindName(n);
            var previews = (CheckBox)find("PreviewsBox");
            var site = (TextBox)find("JiraUrlBox");
            var token = (PasswordBox)find("JiraTokenBox");
            var status = (TextBlock)find("JiraStatus");
            var check = (Button)find("JiraCheckButton");
            previews.IsChecked = svc.Settings.LinkPreviews ?? true;
            site.Text = svc.Settings.JiraUrl ?? "";
            bool removed = false;
            Action<string, bool> say = (s, bad) => { status.Text = s; status.SetResourceReference(TextBlock.ForegroundProperty, bad ? "Danger" : "SubText"); status.Visibility = s.Length > 0 ? Visibility.Visible : Visibility.Collapsed; };
            say(svc.HasJiraToken ? "A token is saved. Paste a new one to replace it." : "", false);
            var remove = (Button)find("JiraRemoveButton");
            remove.Visibility = svc.HasJiraToken ? Visibility.Visible : Visibility.Collapsed;
            remove.Click += (s, e) => { removed = true; token.Clear(); remove.Visibility = Visibility.Collapsed; say("The token will be removed when you save.", false); };
            ((Button)find("JiraGetButton")).Click += (s, e) =>
            {
                var url = LinkLookup.CleanSite(site.Text);
                if (url == null) { say("Fill in the Jira address first.", true); site.Focus(); return; }
                open(url + LinkUiText.TokenPage);
            };
            check.Click += async (s, e) =>
            {
                var url = LinkLookup.CleanSite(site.Text);
                var t = token.Password.Trim();
                if (url == null) { say("Fill in the Jira address first.", true); return; }
                if (t.Length == 0) { say("Paste a token first.", true); return; }
                check.IsEnabled = false;
                say("Checking…", false);
                string error = null;
                var name = await Task.Run(() => LinkLookup.CheckJira(url, t, out error));
                check.IsEnabled = true;
                say(name != null ? "Connected as " + name + ". Save to keep it." : error, name == null);
            };
            return () =>
            {
                var url = LinkLookup.CleanSite(site.Text);
                if (url == null && site.Text.Trim().Length > 0) { site.Focus(); return "That Jira address doesn't look right. It should be like http://192.168.1.5:8080"; }
                var t = token.Password.Trim();
                if (t.Length > 0 && url == null) { site.Focus(); return "Fill in the Jira address for that token."; }
                svc.Settings.LinkPreviews = LinkCard.Enabled = previews.IsChecked == true;
                svc.SetJira(url, t.Length > 0 ? t : removed ? "" : null);
                return null;
            };
        }
    }

    public partial class MainWindow
    {
        void InitLinks()
        {
            LinkUi.Install(svc);
            svc.JiraTokenRefused += () => ShowToast("Jira didn't accept your token. You can make a new one in Settings");
        }
    }
}
