using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Hallway
{
    /// Emoji picker above the message box. It only inserts what you click; typed text is never converted.
    public partial class MainWindow
    {
        Popup emojiPopup;
        WrapPanel emojiGrid;
        TextBlock emojiTitle;
        readonly List<Button> emojiTabs = new List<Button>();
        static readonly FontFamily EmojiFont = new FontFamily("Segoe UI Emoji, Segoe UI Symbol, Segoe UI");

        void InitEmoji()
        {
            ((Grid)composer.Parent).Children.Add(new ComposerEmoji(composer, "InputBg"));
            var btn = Find<Button>("EmojiButton");
            btn.Click += (s, e) =>
            {
                if (emojiPopup == null) BuildEmojiPopup(btn);
                if (emojiPopup.IsOpen) { emojiPopup.IsOpen = false; return; }
                var recent = svc.Settings.RecentEmoji;
                ShowEmojiTab(recent != null && recent.Count > 0 ? -1 : 0);
                emojiPopup.IsOpen = true;
            };
        }

        void BuildEmojiPopup(Button anchor)
        {
            emojiTitle = new TextBlock { FontSize = 12, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 8, 0, 4) }
                .Res(TextBlock.ForegroundProperty, "SubText");
            emojiGrid = new WrapPanel();
            var tabs = new WrapPanel();
            tabs.Children.Add(Tab("", "Recently used", -1, true));
            for (int i = 0; i < Emoji.Categories.Length; i++) tabs.Children.Add(Tab(Emoji.Categories[i].Icon, Emoji.Categories[i].Name, i, false));
            var scroll = new ScrollViewer { Height = 236, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = emojiGrid, Focusable = false };
            var root = new DockPanel();
            DockPanel.SetDock(tabs, Dock.Top);
            DockPanel.SetDock(emojiTitle, Dock.Top);
            root.Children.Add(tabs);
            root.Children.Add(emojiTitle);
            root.Children.Add(scroll);
            var card = new Border
            {
                Width = 352, CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Padding = new Thickness(8), Margin = new Thickness(10),
                Child = root, Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 18, ShadowDepth = 3, Opacity = 0.22 }
            }.Res(Border.BackgroundProperty, "Card").Res(Border.BorderBrushProperty, "Line");
            // A popup doesn't inherit the window's font, and the system default may not draw these labels: use the app's font.
            card.SetResourceReference(TextElement.FontFamilyProperty, "UiFont");
            card.SetResourceReference(TextElement.ForegroundProperty, "Text");
            emojiPopup = new Popup
            {
                Child = card, PlacementTarget = anchor, Placement = PlacementMode.Top, StaysOpen = false, AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade, HorizontalOffset = -300
            };
            emojiPopup.Closed += (s, e) => { if (current != null && current.CanPost) composer.Focus(); };
        }

        Button Tab(string glyph, string tip, int index, bool iconFont)
        {
            object face = iconFont ? null : ColorEmoji.Picture(glyph, 15);
            var b = new Button { Content = face ?? glyph, ToolTip = tip, Width = 36, Height = 32, FontSize = iconFont ? 14 : 17, Focusable = false, Tag = index };
            b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
            if (iconFont) b.SetResourceReference(Control.FontFamilyProperty, "IconFont");
            else b.FontFamily = EmojiFont;
            b.Click += (s, e) => ShowEmojiTab(index);
            emojiTabs.Add(b);
            return b;
        }

        void ShowEmojiTab(int index)
        {
            if (emojiGrid == null) return;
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
                if ((int)t.Tag == index) t.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
                else t.ClearValue(Control.BackgroundProperty);
            emojiGrid.Children.Clear();
            foreach (var e in items)
            {
                var emoji = e;
                var b = new Button { Content = (object)ColorEmoji.Picture(emoji, 19) ?? emoji, ToolTip = null, Width = 37, Height = 37, FontSize = 21, FontFamily = EmojiFont, Focusable = false, Padding = new Thickness(0) };
                b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
                b.Click += (s, ev) => InsertEmoji(emoji);
                emojiGrid.Children.Add(b);
            }
        }

        /// Screenshots only: the picker's card, detached from its popup.
        internal FrameworkElement DemoEmojiCard(int tab = 0)
        {
            BuildEmojiPopup(Find<Button>("EmojiButton"));
            svc.Settings.RecentEmoji = new List<string> { "👍", "😂", "🙏", "❤️", "🎉", "☕", "✅", "😊" };
            ShowEmojiTab(tab);
            var card = (FrameworkElement)emojiPopup.Child;
            emojiPopup.Child = null;
            return card;
        }

        internal void DemoTyping(string text) { composer.Text = text; composer.Select(text.Length, 0); }

        void InsertEmoji(string emoji)
        {
            if (current == null || !current.CanPost) return;
            int at = composer.SelectionStart;
            composer.SelectedText = emoji;
            composer.SelectionLength = 0;
            composer.CaretIndex = at + emoji.Length;
            composer.Focus();
            svc.Settings.RecentEmoji = Emoji.Remember(svc.Settings.RecentEmoji, emoji);
            svc.SaveSettings();
        }
    }
}
