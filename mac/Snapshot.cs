using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace Hallway
{
    /// Renders the main window with sample data to a PNG (used to check the design; no networking).
    /// Views: chat, persian, group, channel, saved, search, media, photos, select, reply, empty, settings, newchannel.
    static class Snapshot
    {
        public static void Run(IClassicDesktopStyleApplicationLifetime desktop, string outPath, bool dark, string view)
        {
            MacTheme.Apply(dark);
            MacTheme.ApplyFont(null, 0);
            var dir = Path.Combine(Path.GetTempPath(), "pejvak-snap-" + Util.NewId());
            var svc = new ChatService(new Store(dir), a => Dispatcher.UIThread.Post(a));
            svc.Load();
            svc.Settings.Name = "Jordan Lee";

            var today = DateTime.Today;
            var now = DateTime.Now;
            var yesterday = today.AddDays(-1).AddHours(9);

            var priya = svc.DemoPeer("Priya Raman", "available", "Reviewing contracts", true, "ACCT-PC07", "192.168.1.42");
            var marcus = svc.DemoPeer("Marcus Webb", "busy", "In a meeting until 3", true, "MWEBB-MBP", "192.168.1.18");
            marcus.Version = "1.7.0 · Windows";
            var maryam = svc.DemoPeer("مریم احمدی", "available", "حسابداری", true, "FINANCE-03", "192.168.1.27");
            var sofia = svc.DemoPeer("Sofia Alvarez", "away", "", true, "DESIGN-02", "192.168.1.33");
            var tom = svc.DemoPeer("Tom Becker", "available", "", true, "WAREHOUSE-1", "192.168.1.51");
            var reception = svc.DemoPeer("Reception", "available", "Front desk", true, "FRONTDESK", "192.168.1.10");
            svc.DemoPeer("Ana Kowalski", "available", "", false, "AK-LAPTOP", null);
            priya.AvatarPath = DemoImage(dir, "priya.png", 160, "#B4529A", "#F2A93B", true);
            sofia.AvatarPath = DemoImage(dir, "sofia.png", 160, "#2F6FDE", "#7FD1C7", true);
            maryam.AvatarPath = DemoImage(dir, "maryam.png", 160, "#0E7490", "#F58220", true);
            svc.SetAvatar(File.ReadAllBytes(DemoImage(dir, "me.png", 160, "#2C3E50", "#EA6E01", true)));
            var group = svc.DemoGroup("Office move", priya, sofia, tom);
            var news = svc.DemoChannel("Office news", reception);
            svc.DemoConv(marcus.Id).Unread = 2;

            var p = svc.DemoConv(priya.Id);
            svc.DemoAdd(p, Msg(priya, "Morning! Did the new floor plans come through?", yesterday));
            svc.DemoAdd(p, Mine(svc, "Yes, just got them from the architect. Sending now.", yesterday.AddMinutes(3)));
            svc.DemoAdd(p, FileMsg(svc, true, null, "Floor plan rev C.pdf", 4404019, "done", "/Users/jordan/Documents/Floor plan rev C.pdf", yesterday.AddMinutes(3), priya.Name));
            svc.DemoAdd(p, Msg(priya, "Perfect, thanks. Can we go over the plan at 2? Notes are on https://pejvakshop.ir/plans", now.AddMinutes(-48)));
            svc.DemoAdd(p, Mine(svc, "2 works. Meeting room B?", now.AddMinutes(-47)));
            var layout = FileMsg(svc, false, priya, "Desk layout.png", 812004, "done", DemoImage(dir, "Desk layout.png", 640, "#F58220", "#FFB500", false), now.AddMinutes(-20), priya.Name);
            svc.DemoAdd(p, layout);
            svc.MarkNewFile(layout);
            var zip = FileMsg(svc, false, priya, "Site photos.zip", 260046848, "transferring", "/tmp/x.zip", now.AddMinutes(-4), priya.Name);
            zip.Progress = 64; zip.SpeedText = "96.4 MB/s";
            svc.DemoAdd(p, zip);
            svc.DemoAdd(p, FileMsg(svc, false, priya, "Furniture quote.xlsx", 186368, "offered", null, now.AddMinutes(-1), priya.Name));

            var m = svc.DemoConv(maryam.Id);
            svc.DemoAdd(m, Msg(maryam, "سلام! گزارش فروش این ماه آماده است.", now.AddMinutes(-35)));
            svc.DemoAdd(m, Mine(svc, "ممنون مریم، لطفاً برام بفرستش 🙏", now.AddMinutes(-34)));
            svc.DemoAdd(m, FileMsg(svc, false, maryam, "گزارش فروش آذر.xlsx", 96256, "done", "/tmp/report.xlsx", now.AddMinutes(-33), maryam.Name));
            svc.DemoAdd(m, Msg(maryam, "فایل رو فرستادم. اگر سوالی بود بپرس.", now.AddMinutes(-33)));
            svc.DemoAdd(m, Mine(svc, "Got it, thanks! I'll check the numbers this afternoon.", now.AddMinutes(-30)));

            svc.DemoAdd(group, new ChatMessage { Id = Util.NewId(), Kind = "system", Text = "You created Office move with Priya Raman, Sofia Alvarez and Tom Becker", Time = yesterday });
            svc.DemoAdd(group, Msg(sofia, "Movers confirmed for Saturday 8am 🎉", now.AddMinutes(-55)));
            svc.DemoAdd(group, FileMsg(svc, false, tom, "Loading bay.png", 640512, "done", DemoImage(dir, "Loading bay.png", 640, "#2C3E50", "#5F6677", false), now.AddMinutes(-53), tom.Name));
            svc.DemoAdd(group, Msg(tom, "I'll have the loading bay clear by 7:30.", now.AddMinutes(-52)));
            svc.DemoAdd(group, Mine(svc, "Great. Everyone please label your boxes with your new desk number.", now.AddMinutes(-50)));
            svc.DemoAdd(group, Msg(priya, "Where do we get labels?", now.AddMinutes(-12)));
            svc.DemoAdd(group, Msg(sofia, "Stationery cupboard, second shelf. I put a stack there this morning.", now.AddMinutes(-11)));
            var mention = Msg(sofia, "@Jordan Lee can you sign for the delivery at 9? I'm out until 10.", now.AddMinutes(-6));
            mention.MentionsMe = true;
            svc.DemoAdd(group, mention);
            var label = group.Messages.First(x => x.Mine && x.IsText);
            label.AddSeen(priya.Id, priya.Name);
            label.AddSeen(tom.Id, tom.Name);
            group.Pins.Add(new PinInfo { MsgId = label.Id, Text = label.Text, By = "Jordan Lee" });
            group.RaisePins();

            var mc = svc.DemoConv(marcus.Id);
            var ask = Msg(marcus, "Can you send me the brand assets for the new brochure?", now.AddMinutes(-26));
            svc.DemoAdd(mc, ask);
            var here = Mine(svc, "Here you go, the whole folder:", now.AddMinutes(-25));
            here.ReplyId = ask.Id; here.ReplyName = marcus.Name; here.ReplyText = ask.Text;
            here.AddSeen(marcus.Id, marcus.Name);
            svc.DemoAdd(mc, here);
            var folderMsg = FileMsg(svc, true, null, "Brand assets.zip", 48234496, "done", "/Users/jordan/Documents/Brand assets", now.AddMinutes(-25), marcus.Name);
            folderMsg.IsFolder = true;
            svc.DemoAdd(mc, folderMsg);
            svc.DemoAdd(mc, new ChatMessage { Id = Util.NewId(), Kind = "system", Text = "⚡ Marcus Webb buzzed you", Time = now.AddMinutes(-9) });
            var fwd = Msg(marcus, "Reminder: the building is closed on Friday for maintenance. Please take laptops home on Thursday.", now.AddMinutes(-8));
            fwd.Forwarded = "Reception";
            svc.DemoAdd(mc, fwd);
            var thanks = Msg(marcus, "Thanks! Also, did you see this? We should move the shoot to Thursday.", now.AddMinutes(-8));
            thanks.ReplyId = here.Id; thanks.ReplyName = "Jordan Lee"; thanks.ReplyText = here.Text;
            svc.DemoAdd(mc, thanks);
            svc.DemoAdd(mc, new ChatMessage { Id = Util.NewId(), Kind = "deleted", FromId = marcus.Id, FromName = marcus.Name, Time = now.AddMinutes(-7) });
            svc.SetPinned(group, true);
            label.SetReaction("👍", priya.Id, priya.Name, true);
            label.SetReaction("👍", tom.Id, tom.Name, true);
            label.SetReaction("🎉", sofia.Id, sofia.Name, true);
            thanks.Edited = true;
            var notice = Msg(reception, "The office will close at 3pm on Thursday for the holiday. Please log off and take your laptops home.", now.AddMinutes(-3));
            notice.MustRead = true;
            svc.DemoAdd(news, notice);
            var ann = Mine(svc, "Please be in the main room at 10 for the monthly meeting.", now.AddMinutes(-2));
            ann.MustRead = true;
            ann.AudienceIds.AddRange(new[] { priya.Id, sofia.Id, tom.Id });
            ann.AudienceNames.AddRange(new[] { priya.Name, sofia.Name, tom.Name });
            ann.AddAck(priya.Id, priya.Name);
            ann.AddAck(tom.Id, tom.Name);
            svc.DemoAdd(group, ann);

            svc.DemoAdd(news, new ChatMessage { Id = Util.NewId(), Kind = "system", Text = "You're now following Office news, a channel by Reception", Time = yesterday });
            svc.DemoAdd(news, Msg(reception, "Reminder: the building is closed on Friday for maintenance. Please take laptops home on Thursday.", yesterday.AddHours(2)));
            svc.DemoAdd(news, Msg(reception, "The coffee machine on floor 2 is fixed ☕", now.AddMinutes(-90)));
            svc.DemoAdd(news, Msg(reception, "یادآوری: جلسه ماهانه پنجشنبه ساعت ۱۰ صبح در سالن اصلی برگزار می‌شود.", now.AddMinutes(-15)));
            news.Unread = 1;
            svc.DemoAdd(svc.Everyone, Msg(reception, "Lunch is here! 🍕", now.AddMinutes(-70)));

            var saved = svc.Saved;
            svc.DemoAdd(saved, new ChatMessage { Id = Util.NewId(), Kind = "text", Mine = true, Text = "Wifi password for guests: ask Reception", Time = yesterday.AddHours(1), FromId = svc.MyId });

            if (!Platform.IsMac) svc.ScreenCapture = new DemoCapture();
            if (view == "cards")
            {
                foreach (var x in m.Messages.ToList()) m.Messages.Remove(x);
                Func<ChatMessage, string, string, string, string, string, string, ChatMessage> with = (msg, title, desc, project, status, who, pic) =>
                {
                    var url = Util.FindLinks(msg.Text)[0];
                    msg.RawCard = LinkCard.FromDict(new System.Collections.Generic.Dictionary<string, object> { { "url", url }, { "jira", project != null }, { "title", title }, { "desc", desc }, { "project", project ?? "" }, { "status", status }, { "who", who } });
                    msg.RawCard.ImagePath = pic;
                    return msg;
                };
                svc.DemoAdd(m, with(Msg(maryam, "https://pejvakshop.ir/blog/new-office", now.AddMinutes(-10)), "Our new office is open", "Three floors, a real kitchen and enough meeting rooms for everyone. Come and see it on Saturday.", null, "", "", DemoImage(dir, "office.png", 640, "#F58220", "#FFB500", false)));
                svc.DemoAdd(m, with(Msg(maryam, "http://jira.office:8080/browse/SHOP-268?orderby=created", now.AddMinutes(-9)), "اصلاح نمایش قیمت در صفحه محصول", "", "فروشگاه پژواک", "In Progress", "مریم احمدی", null));
                svc.DemoAdd(m, with(Mine(svc, "This one next: http://jira.office:8080/browse/SHOP-271", now.AddMinutes(-8)), "Checkout button does nothing when the cart has more than one hundred items", "", "Pejvak Shop", "To Do", "", null));
                svc.DemoAdd(m, with(Msg(maryam, "http://jira.office:8080/browse/SHOP-280", now.AddMinutes(-7)), "", "", "", "", "", null));
            }

            if (view.StartsWith("gif"))
            {
                var gifs = Directory.GetFiles(Environment.GetEnvironmentVariable("PEJVAK_DEMO_GIFS"), "*.gif");
                foreach (var g in gifs) svc.Gifs.Add(g, null);
                svc.DemoAdd(m, FileMsg(svc, false, maryam, "party.gif", new FileInfo(gifs[0]).Length, "done", gifs[0], now.AddMinutes(-9), maryam.Name));
                svc.DemoAdd(m, FileMsg(svc, true, null, "ok.gif", new FileInfo(gifs[1]).Length, "waiting", gifs[1], now.AddMinutes(-8), maryam.Name));
                svc.DemoAdd(m, Msg(maryam, "نقشه اینجاست: https://pejvakshop.ir/plans، ممنون 🙏", now.AddMinutes(-7)));
                svc.DemoAdd(m, Mine(svc, "Thanks! See www.pejvakshop.ir/plans?floor=2 (page 3).", now.AddMinutes(-6)));
                svc.DemoAdd(m, Msg(maryam, "https://pejvakshop.ir/a/very/long/address/that/goes/on/and/on/and/on/and/needs/more/than/one/line/to/be/shown", now.AddMinutes(-5)));
            }
            ChatMessage liveScreen = null;
            bool screenView = view == "screen" || view == "viewer" || view == "picker" || view == "sharebar";
            if (screenView)
            {
                svc.DemoAdd(mc, new ChatMessage
                {
                    Id = Util.NewId(), Kind = "screen", Mine = true, FromId = svc.MyId, FromName = svc.Settings.Name, Time = now.AddMinutes(-7),
                    Text = "🖥 You shared your screen", ScreenId = Util.NewId(), ScreenInfo = "Screen 1 · 1920 × 1080"
                });
                liveScreen = new ChatMessage
                {
                    Id = Util.NewId(), Kind = "screen", FromId = marcus.Id, FromName = marcus.Name, Time = now.AddMinutes(-1),
                    Text = "🖥 Sharing their screen", ScreenId = Util.NewId(), ScreenInfo = "Screen 2 · 2560 × 1440"
                };
                liveScreen.ScreenLive = true;
                svc.DemoAdd(mc, liveScreen);
            }

            Conversation open;
            switch (screenView ? "reply" : view)
            {
                case "cards":
                case "gif":
                case "gifs":
                case "persian": open = m; break;
                case "group": open = group; break;
                case "select":
                case "reply": open = mc; mc.Unread = 0; break;
                case "channel": open = news; break;
                case "saved": open = saved; break;
                default: open = p; group.Unread = 5; p.Typing = "Priya Raman is typing…"; break;
            }

            var win = new MainWindow(svc, true)
            {
                Width = view == "media" || view == "photos" ? 1320 : 1120,
                Height = 740,
                ShowInTaskbar = false,
                ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Position = new PixelPoint(-20000, 0)
            };
            win.Show();
            if (view != "empty") win.Open(open);
            if (view == "netblocked") win.DemoNetBanner();
            if (view == "update") win.DemoUpdate();
            if (view == "search") win.DemoSearch("plan");
            if (view == "media") win.DemoMedia(true, "all");
            if (view == "photos") win.DemoMedia(true, "photo");
            if (view == "reply") win.DemoReply(open.Messages.Last(x => x.IsText && !x.Mine));
            if (view == "select") win.DemoSelect(open.Messages.Where(x => !x.IsSystem).Skip(1).Take(3).ToList());
            if (view == "persian") { var c = open.Messages.LastOrDefault(x => x.Mine && x.IsText); if (c != null) c.Copied = true; }

            Dispatcher.UIThread.Post(async () =>
            {
                try
                {
                    await Task.Delay(400);
                    if (view == "settings") { Dialogs.RenderTo = outPath; await Dialogs.Settings(win, svc, null); }
                    else if (view == "whatsnew") { Dialogs.RenderTo = outPath; await WhatsNew.Show(win, Changelog.BuiltIn()); }
                    else if (view == "newchannel") { Dialogs.RenderTo = outPath; await Dialogs.NewConversation(win, svc, true); }
                    else if (view == "gifs") await RenderWindow(new Window { Width = 384, SizeToContent = SizeToContent.Height, Content = new Border { Padding = new Thickness(14), Child = win.DemoGifContent() } }.Res(Window.BackgroundProperty, "Card") as Window, outPath);
                    else if (view == "emoji") await RenderWindow(new Window { Width = 380, SizeToContent = SizeToContent.Height, Content = new Border { Padding = new Thickness(14), Child = win.DemoEmojiContent() } }.Res(Window.BackgroundProperty, "Card") as Window, outPath);
                    else if (view == "picker") { Dialogs.RenderTo = outPath; await ScreenPicker.Pick(win, svc, svc.Screens(), mc); }
                    else if (view == "viewer")
                    {
                        var v = new ScreenViewer(svc, liveScreen);
                        v.ShowFrame(new Bitmap(new MemoryStream(svc.ScreenCapture.Capture(1, 1920, 80, true))));
                        await RenderWindow(v, outPath);
                    }
                    else if (view == "sharebar")
                    {
                        var msg = new ChatMessage { Kind = "screen", Mine = true, ScreenId = "x" };
                        msg.ScreenLive = true;
                        msg.ScreenViewers = "Marcus Webb is watching";
                        var share = new ScreenShare { Id = "x", Conv = mc, MonitorName = "Screen 1 · 1920 × 1080", Msg = msg };
                        var bar = new ShareBar(svc, share, null) { NoPlace = true };
                        bar.Update(share);
                        bar.Background = new SolidColorBrush(Color.Parse("#6B8CAE"));
                        await RenderWindow(bar, outPath);
                    }
                    else await RenderWindow(win, outPath, false);
                }
                catch (Exception ex) { Console.Error.WriteLine(ex); }
                finally
                {
                    try { Directory.Delete(dir, true); } catch { }
                    desktop.Shutdown();
                }
            }, DispatcherPriority.Background);
        }

        /// Shows a window off-screen, lets it lay out, saves it as a PNG and closes it.
        public static async Task RenderWindow(Window w, string path, bool show = true)
        {
            if (show)
            {
                w.ShowInTaskbar = false;
                w.ShowActivated = false;
                w.WindowStartupLocation = WindowStartupLocation.Manual;
                w.Position = new PixelPoint(-20000, 0);
                w.Show();
                await Task.Delay(400);
            }
            var content = (Control)w.Content;
            var size = w.ClientSize;
            const double scale = 1.5;
            using (var rtb = new RenderTargetBitmap(new PixelSize((int)(size.Width * scale), (int)(size.Height * scale)), new Vector(96 * scale, 96 * scale)))
            {
                using (var ctx = rtb.CreateDrawingContext())
                    ctx.FillRectangle(((ISolidColorBrush)Application.Current.Resources["Bg"]), new Rect(size));
                rtb.Render(w);
                rtb.Save(path);
            }
            w.Close();
        }

        /// Stand-in screens for previews on Windows: a desktop-like gradient with a couple of windows.
        sealed class DemoCapture : IScreenCapture
        {
            public System.Collections.Generic.List<ScreenInfo> Screens() => new System.Collections.Generic.List<ScreenInfo>
            {
                new ScreenInfo { Index = 0, Name = "Screen 1", Width = 2880, Height = 1800, Primary = true },
                new ScreenInfo { Index = 1, Name = "Screen 2", Width = 2560, Height = 1440 }
            };

            public byte[] Capture(int index, int maxWidth, int quality, bool cursor)
            {
                int w = maxWidth > 0 ? maxWidth : 1920, h = w * 9 / 16;
                using (var bmp = new SkiaSharp.SKBitmap(w, h))
                using (var c = new SkiaSharp.SKCanvas(bmp))
                {
                    using (var paint = new SkiaSharp.SKPaint
                    {
                        Shader = SkiaSharp.SKShader.CreateLinearGradient(new SkiaSharp.SKPoint(0, 0), new SkiaSharp.SKPoint(w, h),
                            new[] { SkiaSharp.SKColor.Parse(index == 0 ? "#2C3E50" : "#0E7490"), SkiaSharp.SKColor.Parse("#F58220") }, SkiaSharp.SKShaderTileMode.Clamp)
                    })
                        c.DrawRect(0, 0, w, h, paint);
                    using (var win = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(255, 255, 255, 235), IsAntialias = true })
                    {
                        c.DrawRoundRect(new SkiaSharp.SKRect(w * 0.08f, h * 0.12f, w * 0.58f, h * 0.8f), 14, 14, win);
                        c.DrawRoundRect(new SkiaSharp.SKRect(w * 0.62f, h * 0.2f, w * 0.92f, h * 0.62f), 14, 14, win);
                    }
                    using (var bar = new SkiaSharp.SKPaint { Color = new SkiaSharp.SKColor(30, 30, 30, 200) })
                        c.DrawRect(0, 0, w, h * 0.035f, bar);
                    using (var img = SkiaSharp.SKImage.FromBitmap(bmp))
                    using (var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, quality))
                        return data.ToArray();
                }
            }
        }

        static ChatMessage Msg(Peer p, string text, DateTime t) =>
            new ChatMessage { Id = Util.NewId(), Kind = "text", FromId = p.Id, FromName = p.Name, Text = text, Time = t };

        static ChatMessage Mine(ChatService svc, string text, DateTime t) =>
            new ChatMessage { Id = Util.NewId(), Kind = "text", FromId = svc.MyId, FromName = svc.Settings.Name, Text = text, Time = t, Mine = true, State = "delivered" };

        static ChatMessage FileMsg(ChatService svc, bool mine, Peer from, string name, long size, string state, string path, DateTime t, string peerName) =>
            new ChatMessage
            {
                Id = Util.NewId(), Kind = "file", Mine = mine, FromId = mine ? svc.MyId : from.Id, FromName = mine ? svc.Settings.Name : from.Name,
                Time = t, FileName = name, FileSize = size, FileState = state, LocalPath = path, PeerName = peerName
            };

        /// A gradient picture; "portrait" adds a simple head-and-shoulders shape.
        static string DemoImage(string dir, string name, int size, string c1, string c2, bool portrait)
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, name);
            int h = portrait ? size : size * 3 / 4;
            using (var rtb = new RenderTargetBitmap(new PixelSize(size, h), new Vector(96, 96)))
            {
                using (var ctx = rtb.CreateDrawingContext())
                {
                    var grad = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                        GradientStops = { new GradientStop(Color.Parse(c1), 0), new GradientStop(Color.Parse(c2), 1) }
                    };
                    ctx.FillRectangle(grad, new Rect(0, 0, size, h));
                    var fg = new SolidColorBrush(Color.FromArgb(225, 255, 255, 255));
                    if (portrait)
                    {
                        ctx.DrawEllipse(fg, null, new Point(size * 0.5, size * 0.4), size * 0.19, size * 0.2);
                        ctx.DrawEllipse(fg, null, new Point(size * 0.5, size * 1.05), size * 0.36, size * 0.33);
                    }
                    else
                    {
                        var soft = new SolidColorBrush(Color.FromArgb(70, 255, 255, 255));
                        ctx.FillRectangle(soft, new Rect(size * 0.08, h * 0.12, size * 0.38, h * 0.5), 12);
                        ctx.FillRectangle(soft, new Rect(size * 0.54, h * 0.12, size * 0.38, h * 0.3), 12);
                        ctx.FillRectangle(soft, new Rect(size * 0.54, h * 0.5, size * 0.38, h * 0.38), 12);
                    }
                }
                rtb.Save(path);
            }
            return path;
        }
    }
}
