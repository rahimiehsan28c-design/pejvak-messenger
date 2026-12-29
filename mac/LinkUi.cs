using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using SkiaSharp;

namespace Hallway
{
    /// Link cards on Mac and Linux: the pictures, keeping the Jira token, and its part of Settings.
    static class LinkUi
    {
        public static void Install(ChatService svc)
        {
            LinkCard.Enabled = svc.Settings.LinkPreviews ?? true;
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // older Persian pages use windows-1256
            svc.MakePreviewPicture = Shrink;
            // Encrypted with a key in a file only this user can read, so the token isn't in settings.json or a copy of it.
            // (Weaker than on Windows, where the system keeps the key: someone with this user's files has both.)
            svc.ProtectSecret = s =>
            {
                var data = Encoding.UTF8.GetBytes(s);
                byte[] nonce = RandomNumberGenerator.GetBytes(12), tag = new byte[16], o = new byte[data.Length];
                using (var aes = new AesGcm(Key(svc, true), 16)) aes.Encrypt(nonce, data, o, tag);
                var all = new byte[28 + o.Length];
                nonce.CopyTo(all, 0);
                tag.CopyTo(all, 12);
                o.CopyTo(all, 28);
                return Convert.ToBase64String(all);
            };
            svc.UnprotectSecret = s =>
            {
                var all = Convert.FromBase64String(s);
                var o = new byte[all.Length - 28];
                using (var aes = new AesGcm(Key(svc, false), 16)) aes.Decrypt(all.AsSpan(0, 12), all.AsSpan(28), all.AsSpan(12, 16), o);
                return Encoding.UTF8.GetString(o);
            };
        }

        static byte[] Key(ChatService svc, bool create)
        {
            var path = Path.Combine(svc.Store.Dir, "secret.key");
            if (File.Exists(path)) { var k = File.ReadAllBytes(path); if (k.Length == 32) return k; }
            if (!create) throw new FileNotFoundException("secret.key");
            var key = RandomNumberGenerator.GetBytes(32);
            File.Delete(path);
            var how = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows()) how.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            using (var fs = new FileStream(path, how)) fs.Write(key);
            return key;
        }

        /// Background thread.
        static byte[] Shrink(byte[] data)
        {
            using var codec = SKCodec.Create(new MemoryStream(data));
            if (codec == null) return null;
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w < 60 || h < 60 || (long)w * h > 40000000) return null; // a tracking dot or an icon; or absurdly large
            using var bmp = SKBitmap.Decode(codec);
            if (bmp == null) return null;
            double k = Math.Min(1, 640.0 / Math.Max(w, h));
            using var surface = SKSurface.Create(new SKImageInfo(Math.Max(1, (int)(w * k)), Math.Max(1, (int)(h * k))));
            surface.Canvas.Clear(SKColors.White); // JPEG has no see-through parts
            using (var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium }) surface.Canvas.DrawBitmap(bmp, new SKRect(0, 0, (int)(w * k), (int)(h * k)), paint);
            using var shot = surface.Snapshot();
            using var jpeg = shot.Encode(SKEncodedImageFormat.Jpeg, 80);
            return jpeg.ToArray();
        }

        /// Adds the part about links and Jira to the Settings window. Returns what to run on Save; it gives back a message
        /// when something's wrong.
        public static Func<string> AddSettings(StackPanel body, ChatService svc)
        {
            var previews = UI.Check("Show previews of links", svc.Settings.LinkPreviews ?? true, "When you send a link, this computer gets the page's title and picture and sends them along.");
            var site = UI.Box(svc.Settings.JiraUrl, "http://192.168.1.5:8080");
            var token = UI.Box("", "Paste it here");
            token.PasswordChar = '•';
            var status = UI.Text(svc.HasJiraToken ? "A token is saved. Paste a new one to replace it." : "", 12.5);
            status.Margin = new Thickness(0, 8, 0, 0);
            Action<string, bool> say = (s, bad) => { status.Text = s; status.IsVisible = s.Length > 0; status.Res(TextBlock.ForegroundProperty, bad ? "Danger" : "SubText"); };
            say(status.Text, false);
            var get = UI.Btn("Get a token in Jira", "secondary");
            var check = UI.Btn("Check", "secondary");
            var remove = UI.Btn("Remove token", "secondary");
            get.Margin = check.Margin = new Thickness(0, 0, 8, 0);
            remove.IsVisible = svc.HasJiraToken;
            bool removed = false;
            remove.Click += (s, e) => { removed = true; token.Text = ""; remove.IsVisible = false; say("The token will be removed when you save.", false); };
            get.Click += (s, e) =>
            {
                var url = LinkLookup.CleanSite(site.Text);
                if (url == null) say("Fill in the Jira address first.", true); else Platform.Open(url + LinkUiText.TokenPage);
            };
            check.Click += async (s, e) =>
            {
                var url = LinkLookup.CleanSite(site.Text);
                var t = (token.Text ?? "").Trim();
                if (url == null) { say("Fill in the Jira address first.", true); return; }
                if (t.Length == 0) { say("Paste a token first.", true); return; }
                check.IsEnabled = false;
                say("Checking…", false);
                string error = null;
                var name = await Task.Run(() => LinkLookup.CheckJira(url, t, out error));
                check.IsEnabled = true;
                say(name != null ? "Connected as " + name + ". Save to keep it." : error, name == null);
            };
            body.Children.Add(UI.Label("Links and Jira"));
            body.Children.Add(previews);
            body.Children.Add(UI.Label("Jira address"));
            body.Children.Add(site);
            body.Children.Add(UI.Label("Personal access token"));
            body.Children.Add(token);
            body.Children.Add(new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { get, check, remove } });
            body.Children.Add(status);
            body.Children.Add(UI.Hint(LinkUiText.JiraHint));
            return () =>
            {
                var url = LinkLookup.CleanSite(site.Text);
                if (url == null && !string.IsNullOrWhiteSpace(site.Text)) return "That Jira address doesn't look right. It should be like http://192.168.1.5:8080";
                var t = (token.Text ?? "").Trim();
                if (t.Length > 0 && url == null) return "Fill in the Jira address for that token.";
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
