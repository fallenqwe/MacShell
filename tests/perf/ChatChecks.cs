#if CURRENT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        static Dictionary<string, object> User(string json)
        {
            return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(json);
        }
        static void ChatWidgetOptions()
        {
            string dir = Directory.CreateDirectory(Path.Combine(Log.Dir, "consent-" + Guid.NewGuid().ToString("N"))).FullName;
            try
            {
                string path = Path.Combine(dir, "fixture.dat"); var old = new byte[] { 1, 2, 3 }; var next = new byte[] { 4, 5 };
                DiscordLink.SaveConsent(path, old);
                using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    try { DiscordLink.SaveConsent(path, next); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Check(File.ReadAllBytes(path).SequenceEqual(old) && Directory.GetFiles(dir).Length == 1, "failed replacement lost the old consent");
                DiscordLink.SaveConsent(path, next);
                Check(File.ReadAllBytes(path).SequenceEqual(next), "consent did not refresh");
            }
            finally { Directory.Delete(dir, true); }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(10) };
            try
            {
                TelegramWindow.Idle(timer, false, true, true); Check(!timer.IsEnabled, "signed-in notifications should stay live");
                TelegramWindow.Idle(timer, false, true, false); Check(timer.IsEnabled, "a hidden signed-out page would stay forever");
                TelegramWindow.Idle(timer, true, false, false); Check(!timer.IsEnabled, "visible chats are not idle");
                TelegramWindow.Idle(timer, false, false, true); Check(timer.IsEnabled, "hidden chats without notifications were retained");
            }
            finally { timer.Stop(); }
            var icon = Features.Config.DiscordIcon;
            try
            {
                Features.Config.DiscordIcon = true;
                var chat = new DiscordModule();
                Set(chat, "now", new DiscordState { Stage = DiscordStage.Ready, InChannel = true, Channel = "Voice", Guild = "Blue Bay", GuildId = "12" });
                var tile = Tile(chat, false, true); Layout(tile, 400, 90);
                Check(Children<ChatLabel>(tile).Any(t => t.Text == "BB"), "full widget lacks server initials");
            }
            finally { Features.Config.DiscordIcon = icon; }
        }
        static void ChatModels()
        {
            Check(TelegramModule.State(null, null, false, false) == TelegramMode.Checking, "unknown marked closed");
            Check(TelegramModule.State(false, null, false, false) == TelegramMode.Closed, "closed Telegram");
            Check(TelegramModule.State(false, null, true, false) == TelegramMode.Starting, "web loading");
            Check(TelegramModule.State(false, false, false, false) == TelegramMode.SignIn, "web signed out");
            Check(TelegramModule.State(false, true, true, false) == TelegramMode.Web, "live chats marked closed");
            Check(TelegramModule.State(true, null, false, true) == TelegramMode.Desktop, "WebView error hid Desktop");
            Check(TelegramModule.State(false, null, false, true) == TelegramMode.Failed, "failed web session");
            var sample = User(@"{""guild_id"":""999"",""voice_states"":[
                {""user"":{""id"":""12"",""avatar"":""a_abcdef0123"",""global_name"":""Вера""},""nick"":""Космос ☄️"",""voice_state"":{""self_mute"":true}},
                {""user"":{""id"":""80"",""discriminator"":""1452"",""username"":""Маяк""}},
                {""user"":{""id"":""4194304"",""discriminator"":""0"",""global_name"":""Аврора""},""voice_state"":{""self_deaf"":true}},
                {""member"":{""user"":{""id"":""37"",""username"":""Tab""},""avatar"":""0123456789""}},
                {""user"":{""id"":""#?"",""username"":""Гость""}},{}]}");
            var roster = DiscordLink.Roster(sample);
            Check(roster.Count == 5 && roster[0].Name == "Космос ☄️" && roster[0].Mute && roster[2].Deaf, "voice RPC shape");
            Check(roster[0].Icon.EndsWith("/avatars/12/a_abcdef0123.png") && roster[1].Icon.EndsWith("/embed/avatars/2.png") &&
                roster[2].Icon.EndsWith("/embed/avatars/1.png") && roster[3].Icon.EndsWith("/guilds/999/users/37/avatars/0123456789.png") &&
                roster[4].Icon == null, "voice picture path");
            foreach (var p in roster.Take(4)) Check(DiscordFaces.Address(p.Icon) != null, "avatar rejected");
            Check(DiscordFaces.Address("https://cdn.discordapp.com/icons/7/aa.webp?size=512") == "https://cdn.discordapp.com/icons/7/aa.png?size=128", "avatar conversion");
            foreach (var url in new[] { "http://cdn.discordapp.com/avatars/1/a.png", "https://u@cdn.discordapp.com/avatars/2/a.png",
                "https://cdn.discordapp.com:444/icons/1/a.png", "https://discord.com/icons/1/a.png", "https://cdn.discordapp.com/channels/1/a.png" })
                Check(DiscordFaces.Address(url) == null, "untrusted avatar source");
            var urlMember = DiscordLink.Person(User(@"{""user"":{""id"":""123"",""avatar"":""https://cdn.discordapp.com/avatars/123/x.webp?size=256""},""self_deaf"":true}"), "1");
            Check(urlMember.Deaf && urlMember.Icon == "https://cdn.discordapp.com/avatars/123/x.png?size=128", "voice URL in avatar field");
            var departed = DiscordLink.Person(User(@"{""voice_state"":{""user_id"":""80""}}"), "1");
            Check(DiscordLink.ChangeMember(roster, departed, true).Count == 4, "partial voice leave");
            Check(DiscordLink.MayShare(User(@"{""scopes"":[""rpc"",""rpc.screenshare.write"",""rpc.voice.read"",""rpc.screenshare.read""]}")), "permission to show the screen not seen");
            foreach (var none in new[] { "{}", @"{""scopes"":null}", @"{""scopes"":[""rpc"",""rpc.voice.write""]}", @"{""scopes"":[""rpc"",""rpc.screenshare.read""]}" }) Check(!DiscordLink.MayShare(User(none)), "screen without permission: " + none);
            Check(DiscordLink.Shares(User(@"{""active"":true,""pid"":1}")) == true && DiscordLink.Shares(User(@"{""active"":false}")) == false && DiscordLink.Shares(User(@"{""active"":""yes""}")) == null && DiscordLink.Shares(null) == null, "state of the screen");
            var requests = new DiscordLink.PendingReplies();
            using (var expired = new ManualResetEvent(false))
            {
                int callbacks = 0;
                requests.Add("a0", d => Interlocked.Increment(ref callbacks));
                requests.Take("a0")(sample);
                Check(requests.Take("a0") == null && callbacks == 1, "duplicate RPC response");
                requests.Add("a1", d => { if (d == null) { Interlocked.Increment(ref callbacks); expired.Set(); } }, 25);
                Check(expired.WaitOne(1500) && requests.Take("a1") == null && callbacks == 2, "missing RPC timeout or accepted late answer");
                requests.Add("a2", d => Interlocked.Increment(ref callbacks));
                requests.Clear(); Check(requests.Take("a2") == null && callbacks == 2, "callback retained on disconnect");
            }
            var before = roster.ToList();
            Check(DiscordLink.ChangeMember(roster, DiscordLink.Roster(sample)[0], false) == roster, "redundant roster copy");
            var left = DiscordLink.ChangeMember(roster, roster[0], true);
            var back = DiscordLink.ChangeMember(left, roster[0], false);
            Check(left.Count == 4 && back.Count == 5 && before.SequenceEqual(roster), "voice event mutated old snapshot");
            Check(ChatLabel.EmojiLength("👩‍💻 👋", 0) == 5 && ChatLabel.EmojiLength("👍🏽!", 0) == 4 && ChatLabel.EmojiLength("1️⃣", 0) == 3 &&
                ChatLabel.EmojiLength("❤️", 0) == 2 && ChatLabel.EmojiLength("7", 0) == 0 && ChatLabel.EmojiLength("комната", 0) == 0, "emoji cluster");
        }
        // Only synthetic people and generated in-memory pictures. No network or chat sessions.
        static List<DiscordMember> DemoPeople()
        {
            var result = new List<DiscordMember>();
            int i = 0;
            foreach (string label in new[] { "Аврора 🌙", "Никита", "Мира 👩‍💻", "Alex • 🎮", "Саша", "Лев", "Участник с длинным именем 🥳" })
            {
                var person = new DiscordMember { Name = label, Id = (101 + i).ToString(), Mute = i == 1, Deaf = i == 4 };
                if (i != 3)
                {
                    person.Icon = "https://cdn.discordapp.com/avatars/" + person.Id + "/sample1234.png";
                    var visual = new DrawingVisual();
                    using (var dc = visual.RenderOpen())
                    {
                        var c = new[] { Colors.DarkOrchid, Colors.RoyalBlue, Colors.Teal, Colors.Sienna, Colors.Salmon, Colors.DarkOrange, Colors.SteelBlue }[i];
                        dc.DrawRectangle(new LinearGradientBrush(c, Colors.MediumPurple, 65), null, new Rect(0, 0, 96, 96));
                        dc.DrawEllipse(new SolidColorBrush(c), null, new Point(48, 110), 40, 42);
                        dc.DrawEllipse(Brushes.Bisque, null, new Point(48, 43), 30, 32);
                        var hair = i % 2 == 0 ? Brushes.Indigo : Brushes.SaddleBrown;
                        dc.DrawEllipse(hair, null, new Point(37, 21), 23, 12);
                        dc.DrawEllipse(hair, null, new Point(65, 25), 19, 11);
                        dc.DrawEllipse(Brushes.Black, null, new Point(36, 43), 4, 5);
                        dc.DrawEllipse(Brushes.Black, null, new Point(60, 43), 4, 5);
                        dc.DrawGeometry(null, new Pen(Brushes.Brown, 3), Geometry.Parse("M 40,58 Q 48,65 56,58"));
                    }
                    var icon = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32); icon.Render(visual); icon.Freeze();
                    DiscordFaces.Remember(DiscordFaces.Address(person.Icon), icon);
                }
                result.Add(person); i++;
            }
            return result;
        }
        static void SettleEmoji()
        {
            int i = 0; while (EmojiCache.Pending > 0 && i++ < 140) Pump(15);
            Check(EmojiCache.Pending == 0, "pending emoji"); Pump(30);
        }
        // Explicit opt-in. This exercises the real async loader using only the public
        // built-in Discord default, without a token, user id or connection to the client.
        static void PublicAvatar()
        {
            const string url = "https://cdn.discordapp.com/embed/avatars/2.png";
            var people = DiscordLink.Roster(User(@"{""voice_states"":[{""user"":{""id"":""12"",""discriminator"":""1452"",""username"":""Пример""}}]}"));
            Check(people.Count == 1 && people[0].Icon == url, "unexpected CDN target");
            Theme.Set("dark");
            var roster = new StackPanel { Margin = new Thickness(20, 6, 0, 8) };
            DiscordWindow.ShowPeople(roster, people);
            var chat = new DiscordModule();
            Set(chat, "now", new DiscordState { Stage = DiscordStage.Ready, InChannel = true, Channel = "Голосовой", Members = people, Guild = "Тест" });
            var widget = Tile(chat, false, true);
            var pane = new StackPanel { Background = Theme.DockSolid, Children = { widget, roster } };
            var w = new Window { Title = "MacShell avatar test", ShowInTaskbar = false, ShowActivated = false, Left = -26000, Top = -23000,
                Width = 370, Height = 144, ResizeMode = ResizeMode.NoResize, WindowStyle = WindowStyle.None, Content = pane };
            try
            {
                w.Show(); w.UpdateLayout(); var clock = Stopwatch.StartNew();
                var first = Children<Border>(roster).Single(b => b.Width == 23);
                var second = Children<Border>(widget).Single(b => b.Width == 19);
                while (!(first.Background is ImageBrush) && clock.ElapsedMilliseconds < 8500) Pump(40);
                var brush = first.Background as ImageBrush;
                Check(brush != null && second.Background is ImageBrush, "public default image unavailable");
                var third = DiscordFaces.Tile("Test", url, 24, 12);
                Check(brush.ImageSource.IsFrozen && brush.ImageSource == ((ImageBrush)second.Background).ImageSource &&
                    brush.ImageSource == ((ImageBrush)third.Background).ImageSource, "cached image not shared");
                Check(first.Child == null && second.Child == null && first.IsVisible && second.IsVisible, "avatar did not replace initials");
                Console.WriteLine("One default avatar shared by channel, widget and new tile, {0}ms", clock.ElapsedMilliseconds);
                Pump(90); Snapshot(pane, "discord-avatar", 2);
            }
            finally { w.Close(); }
        }

        sealed class TestTelegram : TelegramModule
        {
            public int Starts;
            protected override void OpenApp() { Starts++; }
            public void CheckStates()
            {
                var panel = Plate(this);
                var type = typeof(TelegramModule);
                var refresh = (Action)Delegate.CreateDelegate(typeof(Action), this, type.GetMethod("Refresh", Fields));
                Action<bool, int> set = (running, count) =>
                {
                    type.GetField("there", Fields).SetValue(this, running);
                    type.GetField("desktop", Fields).SetValue(this, count);
                    refresh();
                };
                var unread = type.GetField("unread", Fields);
                Check(Coming(true, true, false) && !Coming(false, true, false) && !Coming(true, false, false) && !Coming(true, true, true), "when to wait for the page");
                set(true, 5);
                Check((int)unread.GetValue(this) == 5 && !(panel.Child is Button), "desktop count missing");
                Layout(panel, 72, 72);
                Check(Span(false) == 72 && Children<Button>(panel).Count() == 1 && Children<MacText>(panel).Any(x=>x.Text == "5"), "Telegram should default to the icon with a count");
                Features.Config.TelegramExpanded = true;
                try
                {
                    var tile = Build(); Layout(tile, 206, 72);
                    Check(Span(false) == 206 && Span(true) == 72 && Children<MacText>(tile).Any(x => x.Text == "Telegram"), "expanded Telegram");
                }
                finally { Features.Config.TelegramExpanded = false; }
                set(false, 5);
                Check((int)unread.GetValue(this) == -1 && panel.Child is Button, "stale Telegram count after exit");
                panel.Child.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(Starts == 1, "Telegram launch action");
                set(true, -1);
                Check(!(panel.Child is Button) && (int)unread.GetValue(this) == -1, "Telegram controls absent after restart");
                set(true, 0);
                Check((int)unread.GetValue(this) == 0, "no messages not distinguished from unknown");
            }
        }
        // Our side of the talk with Discord, with a pipe of our own instead of the real one.
        static void ScreenTalk()
        {
            string file = System.IO.Path.Combine(Log.Dir, "discord.dat"), name = "macshell-test-" + Guid.NewGuid().ToString("N"); const string id = "123456789012345678", old = "[\"rpc\",\"rpc.voice.read\",\"rpc.voice.write\"]";
            Check(!Log.Dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) + "\\MacShell", StringComparison.OrdinalIgnoreCase) && !System.IO.File.Exists(file), "the test would touch the user's own consent");
            DiscordState last = null; var link = new DiscordLink("", s => last = s);
            using (var server = new System.IO.Pipes.NamedPipeServerStream(name, System.IO.Pipes.PipeDirection.InOut, 1, System.IO.Pipes.PipeTransmissionMode.Byte, System.IO.Pipes.PipeOptions.Asynchronous, 65536, 65536))
            using (var ours = new System.IO.Pipes.NamedPipeClientStream(".", name, System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous))
            try
            {
                for (int i = 0; i < 200 && (last == null || last.Stage != DiscordStage.NoId); i++) Thread.Sleep(10);
                ours.Connect(2000); server.WaitForConnection(); Set(link, "client", id); Set(link, "pipe", ours);
                System.IO.File.WriteAllBytes(file, System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes("{\"access\":\"before\",\"refresh\":\"r\",\"id\":\"" + id + "\",\"until\":\"" + DateTime.UtcNow.AddDays(5).Ticks + "\"}"), null, System.Security.Cryptography.DataProtectionScope.CurrentUser));
                var handle = (Action<Dictionary<string, object>>)Delegate.CreateDelegate(typeof(Action<Dictionary<string, object>>), link, typeof(DiscordLink).GetMethod("Handle", Fields));
                Func<int, byte[]> bytes = n => { var b = new byte[n]; for (int at = 0; at < n;) { var r = server.ReadAsync(b, at, n - at); if (!r.Wait(3000) || r.Result == 0) return null; at += r.Result; } return b; };
                Func<string> sent = () => { var h = bytes(8); return h == null ? "nothing" : System.Text.Encoding.UTF8.GetString(bytes(BitConverter.ToInt32(h, 4))); };
                Action<string, string> next = (what, wrong) => { string s = sent(); Check(s.Contains(what), wrong + ": " + s); };
                const string ready = "{\"cmd\":\"DISPATCH\",\"evt\":\"READY\",\"data\":{}}";

                handle(User(ready)); next("\"AUTHENTICATE\"", "Discord asks by itself");
                Set(link, "wantedAt", Environment.TickCount); Set(link, "wanted", true); handle(User(ready)); string ask = sent();
                Check(ask.Contains("\"AUTHORIZE\"") && ask.Contains("rpc.voice.write") && ask.Contains("rpc.screenshare.read") && ask.Contains("rpc.screenshare.write") && last.Stage == DiscordStage.Asking, "the question does not come before signing in: " + ask);
                handle(User("{\"cmd\":\"AUTHORIZE\",\"evt\":\"ERROR\",\"data\":{\"code\":5000}}")); next("\"before\"", "a refusal costs the microphone");
                handle(User("{\"cmd\":\"AUTHENTICATE\",\"data\":{\"scopes\":" + old + "}}")); Check(last.Stage == DiscordStage.Ready && last.NoShare && !last.CanShare, "a refusal is not told"); for (int i = 0; i < 4; i++) { string s = sent(); Check(!s.Contains("SCREENSHARE"), "listens to the screen without permission"); }

                const string started = "{\"cmd\":\"DISPATCH\",\"evt\":\"SCREENSHARE_STATE_UPDATE\",\"data\":{\"active\":true,\"pid\":7}}";
                const string voice = "{\"cmd\":\"GET_SELECTED_VOICE_CHANNEL\",\"data\":{\"id\":\"123456789012345678\",\"name\":\"channel\"}}";
                handle(User(voice)); for (int i = 0; i < 3; i++) next("SUBSCRIBE", "voice subscription missing");
                handle(User(started)); Check(!last.Sharing, "screen event accepted after permission was denied");
                Check(typeof(DiscordLink).GetField("unanswered", Fields).GetValue(link) == null, "authorization timer still running after refusal");
                link.Share(77, last);
                handle(User(ready)); next("\"AUTHENTICATE\"", "asked again without a click");
                handle(User("{\"cmd\":\"AUTHENTICATE\",\"data\":{\"scopes\":" + old.Replace("]", ",\"rpc.screenshare.read\",\"rpc.screenshare.write\"]") + "}}")); Check(last.CanShare && !last.NoShare && !last.Sharing, "the permission is not seen");
                for (int i = 0; i < 4; i++) sent(); next("SCREENSHARE_STATE_UPDATE", "does not listen to the screen");
                handle(User(started)); Check(!last.Sharing, "stale screen state outside the voice channel");
                handle(User(voice)); Check(last.InChannel, "missing voice channel");
                handle(User(started)); Check(last.Sharing, "the screen being shown is not seen");
                handle(User("{\"cmd\":\"DISPATCH\",\"evt\":\"SCREENSHARE_STATE_UPDATE\",\"data\":{\"active\":false}}")); Check(!last.Sharing, "the end is not seen");
                link.Share(77, last); string go = sent(); Check(go.Contains("TOGGLE_SCREENSHARE") && go.Contains("\"pid\":77"), "the game is not named: " + go); link.Share(0, last); go = sent(); Check(go.Contains("TOGGLE_SCREENSHARE") && !go.Contains("pid"), "no choice left to Discord: " + go);
                var before = last;
                handle(User(started));
                link.Share(88, before); // This start request would now stop an existing broadcast.
                var widget = new DiscordModule(); Set(widget, "link", link); Set(widget, "now", last);
                var stop = Children<Button>(Tile(widget, false, true)).Single(b => AutomationProperties.GetName(b).StartsWith("Остановить показ"));
                Set(widget, "now", before); stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // Already stopped before release.
                Check(typeof(DiscordModule).GetField("sharing", Fields).GetValue(widget) == null, "stale button would start a broadcast");
                Set(widget, "now", last);
                stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); stop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                go = sent(); Check(go.Contains("TOGGLE_SCREENSHARE") && !go.Contains("pid"), "stale request or missing stop");
                handle(User("{\"cmd\":\"DISPATCH\",\"evt\":\"VOICE_CHANNEL_SELECT\",\"data\":{\"channel_id\":null}}"));
                Check(!last.InChannel && !last.Sharing, "screen state leaked after leaving voice");
                for (int i = 0; i < 3; i++) next("UNSUBSCRIBE", "voice subscription leaked");
                link.Share(77, last); link.AllowShare(); go = sent(); Check(go == "nothing", "asks on a connection that is signed in: " + go);
            }
            finally { link.Stop(); try { System.IO.File.Delete(file); } catch (System.IO.IOException) { } }
        }
        static void ScreenButton(DiscordState state, string theme)
        {
            var root = new StackPanel { Background = Theme.Pick(Brushes.DimGray, Brushes.LightSteelBlue) }; TextElementFontForTiles(root);
            for (int i = 0; i < 6; i++)
            {
                var s = state.Copy(); s.CanShare = i > 0; s.Sharing = i == 2; s.InChannel = i != 3 && i != 4; if (i == 4) s.Stage = DiscordStage.Joining;
                var chat = new DiscordModule(); Set(chat, "now", s); var tile = Tile(chat, i == 5, true); root.Children.Add(tile); Layout(root, 480, 90 * (i + 1));
                var buttons = Children<Button>(tile).Where(b => AutomationProperties.GetName(b).Contains("экран")).ToList();
                Check(buttons.Count == (s.InChannel ? 1 : 0), "button for the screen, case " + i);
                if (s.InChannel) { var b = buttons[0]; Check(AutomationProperties.GetName(b).StartsWith(i == 2 ? "Остановить" : "Показать"), "name of the button, case " + i); Check(b.TranslatePoint(new Point(b.ActualWidth, 0), tile).X <= tile.ActualWidth - 6, "button beyond the plate, case " + i); }
                Check(tile.ActualWidth == (i < 3 ? 383 : i == 5 ? 177 : 72), "a wide plate without need, case " + i);
                if (i == 5) Check(Children<Button>(tile).Count() == 4 && Children<ChatLabel>(tile).Count() <= 1, "compact channel needs just its cover and three controls");
                if (!s.InChannel) Check(Children<Button>(tile).Count() == 1, "voice controls outside of channel");
            }
            Layout(root, 480, 540); SettleEmoji(); Layout(root, 480, 540);
            foreach (var b in Children<Button>(root)) b.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent)); // no window here: buttons paint their plates on this
            var on = Children<Button>(root).Single(b => AutomationProperties.GetName(b).StartsWith("Остановить"));
            Check(Children<Border>(on).Any(p => p.Background == (Brush)Theme.Accent) && Children<MacText>(on).All(t => t.Foreground == Theme.OnAccent), "the screen being shown is not marked");
            var said = new DiscordModule(); var no = state.Copy(); no.NoShare = true; Set(said, "now", no);
            Check(Children<Button>(Tile(said, false, true)).Any(b => AutomationProperties.GetName(b).Contains("не дал разрешения")), "a refusal is not told");
            Layout(root, 480, 540); Snapshot(root, "discord-screen-" + theme, 1.5);
            Features.Config.DiscordCompact = true;
            try
            {
                var test = new DiscordModule(); Set(test, "now", state);
                var compact = Tile(test, false, true); Layout(compact, 380, 84);
                Check(compact.Width == 177 && Children<Button>(compact).Count() == 4 && Children<ChatLabel>(compact).Count() <= 1, "compact Discord setting ignored");
            }
            finally { Features.Config.DiscordCompact = false; }
            var other = state.Copy(); Check(other.SameCard(state), "copy differs"); other.Sharing = true; Check(!other.SameCard(state), "the button would not follow Discord");
        }
        static void ChatPreview(DiscordState voice)
        {
            var chips = new StackPanel();
            var sample = new Border { Background = new LinearGradientBrush(Color.FromRgb(16, 89, 104), Color.FromRgb(50, 36, 92), 18),
                Padding = new Thickness(10), Child = chips };
            TextElementFontForTiles(sample);
            var tg = new TelegramModule(); Set(tg, "mode", TelegramMode.Desktop); Set(tg, "unread", 12);
            var player = new TestPlayer();
            try
            {
                Set(player, "music", new CcMusic { Title = "После дождя", Artist = "Вечерний город", Playing = true, CanPrevious = true,
                    CanPlay = true, CanNext = true, CanShuffle = true, CanRepeat = true, Shuffle = true, Repeat = Windows.Media.MediaPlaybackAutoRepeatMode.Track });
                Set(player, "heard", true); Set(player, "level", .65);
                for (int i = 0; i < 3; i++)
                {
                    var line = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    var chat = new DiscordModule(); var state = voice.Copy();
                    state.InChannel = i != 2; state.Sharing = state.Mute = i == 1; state.CanShare = true;
                    Set(chat, "now", state);
                    Features.Config.DiscordCompact = Features.Config.TelegramExpanded = i == 1;
                    line.Children.Add(Tile(chat, false, true));
                    line.Children.Add(i == 2 ? Tile(player, false, true) : Tile(tg, false, true));
                    chips.Children.Add(line);
                }
                Layout(sample, 500, 272);
                foreach (var b in Children<Button>(sample)) b.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                SettleEmoji(); Layout(sample, 500, 272);
                Snapshot(sample, "chat-modes", 2);
            }
            finally
            {
                Features.Config.DiscordCompact = Features.Config.TelegramExpanded = false;
                ((DockWorker)Get(player, "worker")).Stop();
            }
        }
        static void ChatChecks()
        {
            ChatModels(); ScreenTalk();
            new TestTelegram().CheckStates();
            foreach (var theme in new[] { "dark", "light" })
            {
                Theme.Set(theme);
                var all = DemoPeople();
                var state = new DiscordState { Stage = DiscordStage.Ready, InChannel = true, Channel = "🎧  Голосовой", ChannelId = "11",
                    Guild = "Пиксель", GuildId = "1", Members = all.Take(4).ToList() };
                using (var w = new DiscordWindow(null, state, delegate { }))
                {
                    var v = w.ChannelTest(all, Check, Pump);
                    SettleEmoji(); Layout(v, 410, 674);
                    Check(Children<Image>(v).Count(i => i.Source is BitmapSource) >= 5, "colour emoji not rendered");
                    Snapshot(v, "discord-" + theme, 1.5);
                    w.FilterTest(Check, Pump);
                }
                var root = new StackPanel { Background = Theme.Pick(Brushes.DimGray, Brushes.LightSteelBlue) };
                TextElementFontForTiles(root);
                for (int i = 0; i < 6; i++)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    var chat = new DiscordModule();
                    Set(chat, "now", i == 0 || i == 4 ? state : new DiscordState { Stage = i == 1 ? DiscordStage.Off : i == 2 ? DiscordStage.NoConsent : DiscordStage.NoId });
                    var tg = new TelegramModule();
                    Set(tg, "mode", new[] { TelegramMode.Web, TelegramMode.Desktop, TelegramMode.Starting, TelegramMode.Closed, TelegramMode.Web, TelegramMode.Closed }[i]);
                    Set(tg, "unread", i == 0 || i == 4 ? 12 : i == 1 ? 0 : -1);
                    row.Children.Add(Tile(chat, i > 3, i != 3 && i != 5));
                    row.Children.Add(Tile(tg, i > 3, i == 0 || i == 1 || i == 2 || i == 4));
                    root.Children.Add(row);
                }
                Layout(root, 584, 504); SettleEmoji(); Layout(root, 584, 504);
                Snapshot(root, "chat-widgets-" + theme, 1.5);
                Check(Children<Button>(root).Any(t => AutomationProperties.GetName(t).Contains("Telegram Web")) &&
                    Children<Button>(root).Any(t => AutomationProperties.GetName(t).Contains("Нет новых")), "Telegram source lost");
                Check(Children<Border>(root).Count(v => v.Background is ImageBrush) >= 3, "island members missing");
                ScreenButton(state, theme);
                if (pictures && theme == "dark") ChatPreview(state);
            }
            Theme.Set("dark");
        }
    }

    partial class DiscordWindow
    {
        internal FrameworkElement ChannelTest(List<DiscordMember> all, Action<bool, string> check, Action<int> pump)
        {
            server = "1";
            servers = new List<DiscordServer> { new DiscordServer { Id = "1", Name = "Пиксель" }, new DiscordServer { Id = "2", Name = "Студия" },
                new DiscordServer { Id = "3", Name = "Кино клуб" }, new DiscordServer { Id = "4", Name = "Гильдия" } };
            channels = new List<DiscordChannel> {
                new DiscordChannel { Id = "11", Name = "🎧  Голосовой", Type = 2, People = all.Take(4).ToList() },
                new DiscordChannel { Id = "12", Name = "Вечерняя игра 🎲", Type = 2, People = all.Skip(4).ToList() },
                new DiscordChannel { Id = "13", Name = "Тихая комната", Type = 2 },
                new DiscordChannel { Id = "14", Name = "новости  🚀" },
                new DiscordChannel { Id = "15", Name = "общий-чат" },
                new DiscordChannel { Id = "16", Name = "идеи-и-предложения  ✨" },
                new DiscordChannel { Id = "17", Name = "помощь-с-настройками-звука-и-видео" }
            };
            Servers(); Arrange(); Rows();
            var root = (Grid)win.Content; root.Background = win.Background;
            var v = views["12"].Button;
            check(views["11"].Roster.Children.Count == 4 && views["12"].Roster.Children.Count == 3, "roster layout");
            var stable = views["11"].Roster.Children[1];
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 1000; i++) UpdatePeople(channels[0], all.Take(4).ToList());
            Console.WriteLine("1000 unchanged voice rosters: {0:0.00} ms", timer.Elapsed.TotalMilliseconds);
            check(stable == views["11"].Roster.Children[1], "rebuilt identical member list");
            UpdatePeople(channels[0], all.Take(2).ToList()); check(views["11"].Roster.Children.Count == 2 && views["12"].Button == v, "changed unrelated channels");
            check(stable == views["11"].Roster.Children[1], "untouched user was rebuilt on leave");
            UpdatePeople(channels[0], all.Take(4).ToList());
            check(stable == views["11"].Roster.Children[1], "untouched user was rebuilt on join");
            var changed = all.Take(4).ToList();
            changed[0] = new DiscordMember { Id = all[0].Id, Name = all[0].Name, Icon = all[0].Icon, Mute = true };
            var first = views["11"].Roster.Children[0];
            UpdatePeople(channels[0], changed);
            check(first != views["11"].Roster.Children[0] && stable == views["11"].Roster.Children[1], "mute rebuilt other users");
            UpdatePeople(channels[0], all.Take(4).ToList());
            return root;
        }
        internal void FilterTest(Action<bool, string> check, Action<int> pump)
        {
            var v = views["11"].Button; find.Text = "игра"; pump(60);
            check(rows.Children.Count == 2 && rows.Children[1] == views["12"].Button, "channel filter");
            find.Text = ""; pump(60); check(v == views["11"].Button, "button not retained");
            ResetChannels();
            channels = Enumerable.Range(0, 320).Select(i => new DiscordChannel { Id = (i + 300).ToString(),
                Name = (i % 8 == 0 ? "📌 " : "") + "канал-" + i, Type = i < 45 ? 2 : 0 }).ToList();
            var root = (Grid)win.Content;
            Action layout = () => { root.Measure(new Size(410, 674)); root.Arrange(new Rect(0, 0, 410, 674)); root.UpdateLayout(); };
            var timer = Stopwatch.StartNew(); Rows(); layout(); double cold = timer.Elapsed.TotalMilliseconds;
            timer.Restart(); for (int i = 0; i < 15; ++i) { Rows(); layout(); }
            Console.WriteLine("320 channels: cold {0:0.0}ms, warm {1:0.00}ms, built rows {2}", cold, timer.Elapsed.TotalMilliseconds / 15, views.Values.Count(x => x.Button.Child != null));
            check(views.Count == 320 && views.Values.Count(x => x.Button.Child != null) < 50, "channel list not virtualized");
            scroll.ScrollToVerticalOffset(1050); layout(); pump(55); layout();
            check(InView(channels[35]) && !InView(channels[0]), "voice scroll priority");
            scroll.ScrollToEnd(); layout(); pump(55); layout();
            check(views["619"].Button.Child != null && views["300"].Button.Child == null, "last channel or release on scroll");
            scroll.ScrollToTop(); layout(); pump(55); layout();
            check(views["300"].Button.Child != null, "first channel missing on reversal");
            State(new DiscordState()); check(views.Count == 0 && channels == null && rail.Children.Count == 0, "stale channels after exit");
        }
    }
}
#endif
