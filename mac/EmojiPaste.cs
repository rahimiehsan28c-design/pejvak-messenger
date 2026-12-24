using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace Hallway
{
    /// Emoji picker (inserts only what you click: typed text like :) is never converted) and pasting
    /// pictures or files into the message box.
    public partial class MainWindow
    {
        Flyout emojiFlyout;
        WrapPanel emojiGrid;
        TextBlock emojiTitle;
        readonly List<Button> emojiTabs = new List<Button>();
        static readonly FontFamily EmojiFont = new FontFamily("Apple Color Emoji, Noto Color Emoji, Segoe UI Emoji, Segoe UI Symbol");

        void InitEmoji()
        {
            EmojiButton.Click += (s, e) =>
            {
                if (emojiFlyout == null) BuildEmojiFlyout();
                var recent = svc.Settings.RecentEmoji;
                ShowEmojiTab(recent != null && recent.Count > 0 ? -1 : 0);
                emojiFlyout.ShowAt(EmojiButton);
            };
        }

        void BuildEmojiFlyout()
        {
            emojiTitle = UI.Text("", 12, true).Res(TextBlock.ForegroundProperty, "SubText");
            emojiTitle.Margin = new Thickness(6, 8, 0, 4);
            emojiGrid = new WrapPanel();
            var tabs = new WrapPanel();
            var recentTab = TabButton(new Icon { Kind = "clock", Width = 15, Height = 15 }, "Recently used", -1);
            tabs.Children.Add(recentTab);
            for (int i = 0; i < Emoji.Categories.Length; i++)
                tabs.Children.Add(TabButton(new TextBlock { Text = Emoji.Categories[i].Icon, FontFamily = EmojiFont, FontSize = 17 }, Emoji.Categories[i].Name, i));
            var root = new DockPanel { Width = 340 };
            DockPanel.SetDock(tabs, Dock.Top);
            DockPanel.SetDock(emojiTitle, Dock.Top);
            root.Children.Add(tabs);
            root.Children.Add(emojiTitle);
            root.Children.Add(new ScrollViewer { Height = 236, Content = emojiGrid });
            emojiFlyout = new Flyout { Content = root, Placement = PlacementMode.TopEdgeAlignedRight };
            emojiFlyout.Closed += (s, e) => { if (current != null && current.CanPost) Composer.Focus(); };
        }

        Button TabButton(Control content, string tip, int index)
        {
            var b = new Button { Content = content, Width = 34, Height = 30, Focusable = false, Tag = index };
            b.Classes.Add("icon");
            ToolTip.SetTip(b, tip);
            b.Click += (s, e) => ShowEmojiTab(index);
            emojiTabs.Add(b);
            return b;
        }

        void ShowEmojiTab(int index)
        {
            IEnumerable<string> items;
            if (index < 0)
            {
                items = svc.Settings.RecentEmoji ?? new List<string>();
                emojiTitle.Text = items.Any() ? "Recently used" : "Recently used · emoji you pick show up here";
            }
            else
            {
                items = Emoji.Categories[index].Items;
                emojiTitle.Text = Emoji.Categories[index].Name;
            }
            foreach (var t in emojiTabs)
                if ((int)t.Tag == index) t.Res(Button.BackgroundProperty, "AccentSoft");
                else t.ClearValue(Button.BackgroundProperty);
            emojiGrid.Children.Clear();
            foreach (var e in items)
            {
                var emoji = e;
                var b = new Button
                {
                    Content = new TextBlock { Text = emoji, FontFamily = EmojiFont, FontSize = 21, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
                    Width = 37, Height = 37, Focusable = false
                };
                b.Classes.Add("icon");
                b.Click += (s, ev) => InsertEmoji(emoji);
                emojiGrid.Children.Add(b);
            }
        }

        internal Control DemoEmojiContent()
        {
            BuildEmojiFlyout();
            svc.Settings.RecentEmoji = new List<string> { "👍", "😂", "🙏", "❤️", "🎉", "☕", "✅", "😊" };
            ShowEmojiTab(0);
            var c = (Control)emojiFlyout.Content;
            emojiFlyout.Content = null;
            return c;
        }

        void InsertEmoji(string emoji)
        {
            if (current == null || !current.CanPost) return;
            var text = Composer.Text ?? "";
            int a = Math.Min(Composer.SelectionStart, Composer.SelectionEnd), b = Math.Max(Composer.SelectionStart, Composer.SelectionEnd);
            a = Math.Max(0, Math.Min(a, text.Length));
            b = Math.Max(a, Math.Min(b, text.Length));
            if (a == b) a = b = Math.Max(0, Math.Min(Composer.CaretIndex, text.Length));
            Composer.Text = text.Substring(0, a) + emoji + text.Substring(b);
            Composer.CaretIndex = a + emoji.Length;
            Composer.SelectionStart = Composer.SelectionEnd = Composer.CaretIndex;
            svc.Settings.RecentEmoji = Emoji.Remember(svc.Settings.RecentEmoji, emoji);
            svc.SaveSettings();
        }

        // ---------------------------------------------------------------- paste

        static readonly string[] ImageFormats = { "public.png", "image/png", "PNG", "public.jpeg", "image/jpeg", "public.tiff", "image/tiff" };
        static readonly string[] TextFormats = { "Text", "public.utf8-plain-text", "public.utf16-plain-text", "text/plain", "text/plain;charset=utf-8", "UTF8_STRING", "STRING", "UnicodeText" };

        /// ⌘V / Ctrl+V in the message box: copied files are sent, a copied picture or screenshot is sent as a photo,
        /// and anything with text in it pastes as text (spreadsheets also put a picture of the cells on the clipboard).
        async Task PasteIntoComposer()
        {
            try
            {
                var cb = Clipboard;
                var formats = cb == null ? new string[0] : await cb.GetFormatsAsync() ?? new string[0];
                if (current != null && current.CanSendFiles)
                {
                    if (formats.Contains(DataFormats.Files) && await cb.GetDataAsync(DataFormats.Files) is IEnumerable<IStorageItem> items)
                    {
                        var paths = items.Select(i => i.TryGetLocalPath()).Where(p => p != null).ToArray();
                        if (paths.Length > 0) { await SendFiles(paths); return; }
                    }
                    bool hasText = formats.Any(f => TextFormats.Contains(f) || f.StartsWith("text/plain", StringComparison.Ordinal));
                    var fmt = hasText ? null : ImageFormats.FirstOrDefault(f => formats.Contains(f));
                    if (fmt != null && await cb.GetDataAsync(fmt) is byte[] bytes && bytes.Length > 0)
                    {
                        var ext = fmt.Contains("png", StringComparison.OrdinalIgnoreCase) ? ".png" : fmt.Contains("tiff") ? ".tiff" : ".jpg";
                        await SendFiles(new[] { SavePastedImage(bytes, ext) });
                        return;
                    }
                }
            }
            catch (Exception ex) { MacLog.Write("paste: " + ex.Message); }
            Composer.Paste();
        }

        string SavePastedImage(byte[] data, string ext)
        {
            var dir = Path.Combine(svc.DownloadDir(), "Pasted images");
            Directory.CreateDirectory(dir);
            var name = "Pasted image " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss", System.Globalization.CultureInfo.InvariantCulture);
            var path = Path.Combine(dir, name + ext);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, name + " (" + i + ")" + ext);
            File.WriteAllBytes(path, data);
            return path;
        }
    }
}
