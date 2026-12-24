using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace Hallway
{
    /// Editing messages, reactions, must-read announcements and deleting a selection for everyone.
    public partial class MainWindow
    {
        bool mustReadOn;
        ChatMessage editing;

        void InitSocial()
        {
            MustReadButton.Click += (s, e) => SetMustRead(!mustReadOn);
            SelDeleteAll.Click += async (s, e) =>
            {
                var c = current;
                var list = SelectedInOrder().Where(m => svc.CanDeleteForEveryone(c, m)).ToList();
                if (c == null || list.Count == 0) return;
                if (!await Dialogs.Confirm(this, "Delete for everyone", "Delete " + (list.Count == 1 ? "this message" : list.Count + " messages") +
                                           " for you and everyone in " + c.Title + "?\n\nThey'll see \"This message was deleted\" instead.", "Delete", true)) return;
                ExitSelect();
                foreach (var m in list) svc.DeleteForEveryone(c, m);
            };
            svc.MustReadArrived += OnMustRead;
            // Reaching the top of a chat loads the earlier messages by itself.
            MsgScroll.ScrollChanged += (s, e) =>
            {
                if (current != null && current.HasOlder && e.OffsetDelta.Y < 0 && MsgScroll.Offset.Y < 40) ShowOlder();
            };
        }

        void OnChatOpened(Conversation c)
        {
            CancelEdit();
            SetMustRead(false);
            MustReadButton.IsVisible = svc.CanSendMustRead(c);
        }

        void SetMustRead(bool on)
        {
            mustReadOn = on && current != null && svc.CanSendMustRead(current);
            MustReadIcon.Res(Hallway.Icon.ForegroundProperty, mustReadOn ? "Accent" : "SubText");
            if (mustReadOn) MustReadButton.Res(Button.BackgroundProperty, "AccentSoft"); else MustReadButton.ClearValue(Button.BackgroundProperty);
            if (mustReadOn) ShowToast("Your next message is a must-read announcement");
        }

        /// A must-read announcement arrived: show it until "Got it" (it also stays in the chat).
        async void OnMustRead(Conversation c, ChatMessage m)
        {
            if (demo) return;
            if (svc.Settings.Sounds) Platform.PlaySound("Glass");
            Platform.BounceDock();
            var d = new Dlg("📣 Announcement", "Got it", 440, cancelText: "Open chat");
            d.Body.Children.Add(UI.Text(m.FromName + (c.Kind == ConvKind.Everyone ? " · Everyone" : " · " + c.Title), 13, true).Res(TextBlock.ForegroundProperty, "Accent"));
            var body = new SelectableTextBlock { Text = m.Text, TextWrapping = TextWrapping.Wrap, FontSize = 15, Margin = new Thickness(0, 10, 0, 0) };
            if (Util.IsRtl(m.Text)) body.FlowDirection = FlowDirection.RightToLeft;
            d.Body.Children.Add(body);
            var hint = UI.Hint("Please confirm you've read this. " + m.FromName + " can see who has.");
            hint.Margin = new Thickness(0, 12, 0, 0);
            d.Body.Children.Add(hint);
            d.W.Topmost = true;
            if (await d.Show(null)) svc.ConfirmRead(c, m);
            else { ShowFromTray(); Open(c); }
        }

        void StartEdit(ChatMessage m)
        {
            if (current == null || !svc.CanEdit(current, m)) return;
            ClearReply();
            editing = m;
            ReplyName.Text = "Editing message";
            ReplyText.Text = m.Text;
            ReplyBar.IsVisible = true;
            restoringDraft = true;
            Composer.Text = m.Text;
            Composer.CaretIndex = (m.Text ?? "").Length;
            restoringDraft = false;
            Composer.Focus();
        }

        void CancelEdit()
        {
            if (editing == null) return;
            editing = null;
            ReplyBar.IsVisible = false;
            restoringDraft = true;
            Composer.Text = "";
            restoringDraft = false;
        }

        bool EditLast()
        {
            if (current == null) return false;
            var last = current.Messages.LastOrDefault(m => svc.CanEdit(current, m));
            if (last == null) return false;
            StartEdit(last);
            return true;
        }

        /// A row of quick reactions at the top of a message's right-click menu.
        Control ReactionRow(Conversation c, ChatMessage m)
        {
            if (!svc.CanReact(c, m)) return null;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
            var item = new MenuItem { Header = row };
            foreach (var e in ChatService.QuickReactions)
            {
                var emoji = e;
                bool mine = m.ReactionList.Any(r => r[0] == emoji && r[1] == svc.MyId);
                var b = new Button { Width = 34, Height = 32, Focusable = false,
                                     Content = new TextBlock { Text = emoji, FontFamily = EmojiFont, FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center } };
                b.Classes.Add("icon");
                if (mine) b.Res(Button.BackgroundProperty, "AccentSoft");
                b.Click += (s, ev) =>
                {
                    svc.ToggleReaction(c, m, emoji);
                    // Close the menu this row lives in.
                    for (var p = item.Parent as StyledElement; p != null; p = p.Parent)
                        if (p is MenuFlyoutPresenter mfp) { mfp.Close(); break; }
                };
                row.Children.Add(b);
            }
            return item;
        }

        void UpdateDeleteAll()
        {
            if (current == null) return;
            var list = SelectedInOrder();
            SelDeleteAll.IsVisible = list.Count > 0 && list.All(m => svc.CanDeleteForEveryone(current, m));
        }
    }
}
