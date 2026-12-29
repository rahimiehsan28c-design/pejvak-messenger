using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Hallway
{
    /// Editing messages, reactions, must-read announcements and deleting a selection for everyone.
    public partial class MainWindow
    {
        Button mustReadButton, selDeleteAll;
        bool mustReadOn;
        ChatMessage editing;

        void InitSocial()
        {
            mustReadButton = Find<Button>("MustReadButton");
            mustReadButton.Click += (s, e) => SetMustRead(!mustReadOn);
            selDeleteAll = Find<Button>("SelDeleteAll");
            selDeleteAll.Click += (s, e) => DeleteSelectedForEveryone();
            svc.MustReadArrived += OnMustRead;
        }

        void OnChatOpened(Conversation c)
        {
            CancelEdit();
            SetMustRead(false);
            mustReadButton.Visibility = svc.CanSendMustRead(c) ? Visibility.Visible : Visibility.Collapsed;
        }

        // ---------------------------------------------------------------- must-read announcements

        void SetMustRead(bool on)
        {
            mustReadOn = on && current != null && svc.CanSendMustRead(current);
            if (mustReadButton == null) return;
            if (mustReadOn) { mustReadButton.SetResourceReference(Control.ForegroundProperty, "Accent"); mustReadButton.SetResourceReference(Control.BackgroundProperty, "AccentSoft"); }
            else { mustReadButton.ClearValue(Control.ForegroundProperty); mustReadButton.ClearValue(Control.BackgroundProperty); }
            composer.Tag = mustReadOn ? "must" : null;
            if (mustReadOn) ShowToast("Your next message is a must-read announcement");
        }

        /// A must-read announcement arrived: show it in a small window until "Got it" (it also stays in the chat).
        void OnMustRead(Conversation c, ChatMessage m)
        {
            if (demo) return;
            if (svc.Settings.Sounds) Sound.Play();
            var w = Ui.Dialog("Announcement", 440, null);
            w.Topmost = true;
            w.ShowActivated = true;
            var root = new StackPanel { Margin = new Thickness(24, 18, 24, 20) };
            root.Children.Add(new TextBlock
            {
                Text = "📣 " + m.FromName + (c.Kind == ConvKind.Everyone ? " · Everyone" : " · " + c.Title), FontSize = 13, FontWeight = FontWeights.SemiBold
            }.Res(TextBlock.ForegroundProperty, "Accent"));
            var body = new TextBox { Text = m.Text, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                                     FontSize = 15, Margin = new Thickness(0, 10, 0, 0), MaxHeight = 360, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            body.Res(Control.ForegroundProperty, "Text");
            if (Util.IsRtl(m.Text)) body.FlowDirection = FlowDirection.RightToLeft;
            root.Children.Add(body);
            root.Children.Add(new TextBlock { Text = "Please confirm you've read this. " + m.FromName + " can see who has.", FontSize = 12, TextWrapping = TextWrapping.Wrap,
                                              Margin = new Thickness(0, 12, 0, 0) }.Res(TextBlock.ForegroundProperty, "SubText"));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            var open = Ui.Btn("Open chat", "SecondaryButton");
            open.Click += (s, e) => { ShowFromTray(); Open(c); };
            var ok = Ui.Btn("Got it", "PrimaryButton");
            ok.IsDefault = true;
            ok.Margin = new Thickness(8, 0, 0, 0);
            ok.Click += (s, e) => { svc.ConfirmRead(c, m); w.Close(); };
            buttons.Children.Add(open);
            buttons.Children.Add(ok);
            root.Children.Add(buttons);
            w.Content = root;
            w.Show();
            Native.Flash(W);
        }

        // ---------------------------------------------------------------- editing

        void StartEdit(ChatMessage m)
        {
            if (current == null || !svc.CanEdit(current, m)) return;
            ClearReply();
            editing = m;
            replyNameText.Text = "Editing message";
            EmojiText.SetInline(replyTextText, m.Text);
            replyBar.Visibility = Visibility.Visible;
            restoringDraft = true;
            composer.Text = m.Text;
            composer.CaretIndex = composer.Text.Length;
            restoringDraft = false;
            composer.Focus();
        }

        void CancelEdit()
        {
            if (editing == null) return;
            editing = null;
            replyBar.Visibility = Visibility.Collapsed;
            restoringDraft = true;
            composer.Clear();
            restoringDraft = false;
        }

        /// Up arrow in an empty message box edits your last message, like most chat apps.
        bool EditLast()
        {
            if (current == null) return false;
            var last = current.Messages.LastOrDefault(m => svc.CanEdit(current, m));
            if (last == null) return false;
            StartEdit(last);
            return true;
        }

        // ---------------------------------------------------------------- reactions

        /// A row of quick reactions at the top of a message's right-click menu.
        void AddReactionRow(Conversation c, ChatMessage m)
        {
            if (!svc.CanReact(c, m)) return;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (var e in ChatService.QuickReactions)
            {
                var emoji = e;
                bool mine = m.ReactionList.Any(r => r[0] == emoji && r[1] == svc.MyId);
                var b = new Button { Width = 34, Height = 32, Padding = new Thickness(0), Margin = new Thickness(0, 0, 2, 0), Focusable = false,
                                     Content = (object)ColorEmoji.Picture(emoji, 17) ?? emoji, ToolTip = mine ? "Remove your reaction" : null };
                b.SetResourceReference(FrameworkElement.StyleProperty, "IconButton");
                if (mine) b.SetResourceReference(Control.BackgroundProperty, "AccentSoft");
                b.Click += (s, ev) => { svc.ToggleReaction(c, m, emoji); msgMenu.IsOpen = false; };
                row.Children.Add(b);
            }
            msgMenu.Items.Add(new MenuItem { Header = row, StaysOpenOnClick = true, Focusable = false });
            msgMenu.Items.Add(new Separator());
        }

        // ---------------------------------------------------------------- delete a selection for everyone

        void UpdateDeleteAll()
        {
            if (selDeleteAll == null || current == null) return;
            var list = SelectedInOrder();
            selDeleteAll.Visibility = list.Count > 0 && list.All(m => svc.CanDeleteForEveryone(current, m)) ? Visibility.Visible : Visibility.Collapsed;
        }

        void DeleteSelectedForEveryone()
        {
            var c = current;
            var list = SelectedInOrder().Where(m => svc.CanDeleteForEveryone(c, m)).ToList();
            if (c == null || list.Count == 0) return;
            if (MessageBox.Show(W, "Delete " + (list.Count == 1 ? "this message" : list.Count + " messages") + " for you and everyone in " + c.Title + "?\n\n" +
                                   "They'll see \"This message was deleted\" instead.", Brand.Name, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            ExitSelect();
            foreach (var m in list) svc.DeleteForEveryone(c, m);
        }
    }
}
