// A second entry point, compiled only by run.ps1. Render genuine WPF views with synthetic content.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Threading;

namespace MacShell
{
    static partial class Perf
    {
        static bool pictures, quick, pulse;
#if CURRENT
        const int SettingsTabs = 10;
#else
        const int SettingsTabs = 8;
#endif
        [STAThread]
        static int Main(string[] args)
        {
            try
            {
                Check(Log.Test && !Startup.Installed, "Tests must run in build");
                pictures = args.Contains("pictures"); quick = args.Contains("quick");
                Console.WriteLine("MacShell {0}  /  CLR {1}", typeof(Perf).Assembly.GetName().Version, Environment.Version);
                new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                if (args.Contains("clients")) { Clients(); return 0; }
                if (args.Contains("pointer")) { PointerClock(); return 0; }
                if (args.Contains("compositor")) { Compositor(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("typing")) { Typing(); Console.WriteLine("PASS"); return 0; }
#if CURRENT
                if (args.Contains("calendar")) { CalendarChecks(); There("calendar-there"); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("calendar-there")) { pictures = true; CalendarPanel(); foreach (string palette in new[] { "light", "dark" }) { Theme.Set(palette); EventCard(MonitorInfo.All().First(m => m.Primary)); } GooglePage(); PlateChecks(); return 0; }
                if (args.Contains("taskbar")) { TaskbarChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("taskbar-there")) { TaskbarThere(); return 0; }
                if (args.Contains("jump-live")) { JumpLive(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("weather")) { WeatherChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("still")) { StillChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("still-there")) { StillThere(args[1], int.Parse(args[2])); return 0; }
                if (args.Contains("marks")) { MarkChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("marks-there")) { MarksThere(); return 0; }
                if (args.Contains("weather-there")) { WeatherThere(); return 0; }
                if (args.Contains("weather-live")) { WeatherLive(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("centre")) { CentreChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("brand")) { BrandChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("update-live") || args.Contains("update-download")) { UpdateLive(args.Contains("update-download")); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("update-package")) { UpdatePackage(args[1]); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("feedback")) { FeedbackChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("copies")) { There("copies-there"); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("copies-there")) { pictures = true; Copies(); return 0; }
                if (args.Contains("band-program")) { BandProgram(); return 0; }
                if (args.Contains("copies-host")) { new Window { Title = args[1], Width = 500, Height = 300, Left = 100, Top = 100, ShowActivated = false }.Show(); new Thread(delegate () { Console.In.ReadLine(); Environment.Exit(0); }) { IsBackground = true }.Start(); Dispatcher.Run(); return 0; }
                if (args.Contains("acts")) { ActsChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("acts-there")) { ActsThere(); return 0; }
                if (args.Contains("acts-program")) { ActsProgram(); return 0; }
                if (args.Contains("toasts")) { ToastChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("toasts-there")) { ToastRun(); return 0; }
                if (args.Contains("toasts-host")) { ToastHost(); return 0; }
                if (args.Contains("widget-options")) { WidgetOptions(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("players")) { YandexChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("shelves")) { ShelfChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("genie")) { GenieChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("shelves-live")) { ShelfLive(); Console.WriteLine("PASS"); return 0; }
                UpdateChecks();
                if (args.Contains("bar-above")) { BarChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("spotify-uia")) { SpotifyProviderChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("shot-key")) { ShotKeyChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("focus-probe")) { ProbeFocus(); return 0; }
                if (args.Contains("focus")) { FocusChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("emoji"))
                {
                    using (var batch = new EmojiRaster())
                    foreach (var sequence in new[] { "🚀", "🎧", "👩‍💻", "👍🏽", "🛠️", "❤️", "👨‍👩‍👧‍👦" })
                    {
                        var watch = Stopwatch.StartNew();
                        var icon = batch.Render(sequence);
                        Console.WriteLine("{0} {1} {2:0.00} ms", sequence, icon == null ? "plain" : "colour", watch.Elapsed.TotalMilliseconds);
                        Check(icon != null && icon.IsFrozen, "no color emoji " + sequence);
                    }
                    Console.WriteLine("PASS"); return 0;
                }
                TaskbarSpace();
                LauncherGeometry();
                MonitorChecks(); PowerChecks(); DesktopChecks(); DockChecks();
                if (args.Contains("spotify")) { SpotifyChecks(); Console.WriteLine("PASS"); return 0; }
                if (pictures || quick) { SpotifyChecks(); ShelfChecks(); BrandChecks(); CentreChecks(); }
                if (args.Contains("power")) { LivePower(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("avatar")) { PublicAvatar(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("docks")) { Console.WriteLine("PASS"); return 0; }
                if (args.Contains("chats")) { ChatChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("launcher-hidden")) { There("launcher pictures"); Console.WriteLine("PASS"); return 0; } // on a desktop of its own, the focus of the user stays
                if (args.Contains("launcher")) { LauncherChecks(args.Contains("gpu")); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("transitions")) { Transitions(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("raster")) { RasterChecks(); Console.WriteLine("PASS"); return 0; }
                if (args.Contains("padstress")) { PadStress(); Console.WriteLine("PASS"); return 0; }
#endif
                if (args.Contains("pulse")) { pulse = quick = true; Dock(); return 0; }
                if (args.Contains("stress")) { Stress(args.Contains("long") ? 200 : 60); return 0; }
                if (args.Contains("interactions")) { Interactions(); Console.WriteLine("PASS"); return 0; }
                Text(); Dock(); Pad(); Settings(); Tray(); WindowEvents(); Interactions();
                if (typeof(DiscordModule).GetField("there", Fields) != null) Widgets();
                Console.WriteLine("PASS"); return 0;
            }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }
        static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
        static void PointerClock()
        {
            // Count deliveries, without retaining coordinates or performing the hot-corner actions.
            var frame = new DispatcherFrame(); int first = 0, second = 0;
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timeout.Tick += delegate { frame.Continue = false; };
            Action<POINT> a = delegate { first++; };
            Action<POINT> b = delegate
            {
                if (++second == 6) Pointer.Moved -= a;
                if (second == 12) frame.Continue = false;
            };
            var watch = Stopwatch.StartNew();
            Pointer.Moved += a; Pointer.Moved += b; timeout.Start();
            try { Dispatcher.PushFrame(frame); }
            finally { timeout.Stop(); Pointer.Moved -= b; Pointer.Moved -= a; }
            Check(first == 6 && second == 12, "pointer timer delivery");
            var timer = typeof(Pointer).GetField("timer", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Check(timer == null || timer is DispatcherTimer && !((DispatcherTimer)timer).IsEnabled, "orphaned pointer timer");
            Console.WriteLine("Pointer: {0} ticks in {1} ms, stopped", second, watch.ElapsedMilliseconds);
        }
#if CURRENT
        static void Clients()
        {
            var apps = new ClientPresence();
            Measure("Client presence", 30, i => Check(WidgetClients.TryRead(out apps), "invalid snapshot"));
            Console.WriteLine("Spotify {0}, Yandex Music {1}, Discord {2}, Telegram {3}", apps.Spotify, apps.Yandex, apps.Discord, apps.Telegram);
            uint session; using (var self = Process.GetCurrentProcess()) session = (uint)self.SessionId;
            ClientPresence a, b;
            Check(WidgetClients.Toolhelp(session, out b), "Toolhelp failed");
            bool supported = WidgetClients.Basic(session, out a);
            Check(!supported || a.Equals(b), "client state changed or snapshots disagree");
            Console.WriteLine(supported ? "Basic and Toolhelp agree" : "Toolhelp fallback");
        }
#else
        delegate bool ReadClients(out bool spotify, out bool discord);
        delegate bool ReadSession(uint session, out bool spotify, out bool discord);
        delegate void MatchClient(string file, uint pid, uint session, ref bool spotify, ref bool discord);
        static void Clients()
        {
            var observer = typeof(Perf).Assembly.GetType("MacShell.WidgetClients");
            var read = (ReadClients)Delegate.CreateDelegate(typeof(ReadClients), observer.GetMethod("TryRead", BindingFlags.Static | BindingFlags.NonPublic));
            bool spotify = false, discord = false;
            Measure("Client presence", 30, i => Check(read(out spotify, out discord), "invalid snapshot"));
            Console.WriteLine("Spotify {0}, Discord {1}", spotify, discord);
            var flags = BindingFlags.NonPublic | BindingFlags.Static;
            var basic = (ReadSession)Delegate.CreateDelegate(typeof(ReadSession), observer.GetMethod("Basic", flags));
            var legacy = (ReadSession)Delegate.CreateDelegate(typeof(ReadSession), observer.GetMethod("Toolhelp", flags));
            uint session;
            using (var self = Process.GetCurrentProcess()) session = (uint)self.SessionId;
            bool a, b, c, d;
            Check(legacy(session, out c, out d), "Toolhelp failed");
            bool supported = basic(session, out a, out b);
            Check(!supported || (a == c && b == d), "client state changed or snapshots disagree");
            Console.WriteLine(supported ? "Basic and Toolhelp agree" : "Toolhelp fallback");
        }
#endif
        static void Measure(string name, int count, Action<int> action)
        {
            if (quick) { action(0); return; }
            for (int i = 0; i < Math.Min(120, count / 5); i++) action(i);
            var sample = new double[count];
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            long alloc = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < count; i++)
            {
                long start = Stopwatch.GetTimestamp(); action(i);
                sample[i] = (Stopwatch.GetTimestamp() - start) * 1000000.0 / Stopwatch.Frequency;
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - alloc;
            Array.Sort(sample);
            Console.WriteLine("{0,-24} n={1,5}  p50={2,8:F1} us  p95={3,8:F1} us  {4,8:F0} B/op",
                name, count, sample[count / 2], sample[(int)(count * 0.95)], bytes / (double)count);
        }
        static void Snapshot(FrameworkElement view, string name, double scale = 1)
        {
            if (!pictures) return;
            var b = new RenderTargetBitmap((int)Math.Ceiling(view.ActualWidth * scale), (int)Math.Ceiling(view.ActualHeight * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            b.Render(view);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b));
            using (var f = File.Create(Path.Combine(Log.Dir, name + ".png"))) png.Save(f);
        }

        static void Text()
        {
            const string title = "Уведомления как на Mac";
            var line = new MacLine(title, Theme.Font, 13, FontWeights.Normal, Theme.Text);
            var v = new DrawingVisual();
            Measure("Moving label", 3000, i => {
                using (var dc = v.RenderOpen()) line.Draw(dc, new Point(i % 65, i % 17));
            });
            Measure("Russian layout", 3000, i => {
                var t = new MacLine("Щелчок в Dock показывает все окна программы. Подсказки макетов Windows скрыты.", Theme.Font, 12, FontWeights.Normal, Theme.Text, 260 + i % 30, true);
                Check(t.Height > 13 && !t.Trimmed, "wrap");
            });
            foreach (double dpi in new[] { 1, 1.25, 1.5, 2 })
            {
                foreach (var s in new[] { "  ", "Ёжик\tв тумане", "Что нового…", "Settings", "Тест 👋", "عربي", "Первый\nВторой", "\uE8B7" })
                {
                    var t = new MacLine(s, Theme.Font, 13, FontWeights.Normal, Brushes.Black, 80, true);
                    using (var dc = v.RenderOpen()) t.Draw(dc, new Point(2, 3), px: dpi);
                    Check(t.Height > 0 && t.Width >= 0, "invalid text metrics");
#if CURRENT
                    if (s == "عربي") Check(((FormattedText)Get(t, "plain")).PixelsPerDip == dpi, "fallback text ignored the monitor DPI");
#endif
                }
                using (var dc = v.RenderOpen()) line.Draw(dc, new Point(0, 0), Brushes.White, px: dpi);
            }
            var label = new MacText { Text = title, TipWhenTrimmed = true, TextTrimming = TextTrimming.CharacterEllipsis,
                FontFamily = Theme.Font, FontSize = 13 };
            Layout(label, 73, 40);
            Check((string)label.ToolTip == title, "missing tooltip");
            label.Text = "Ёж"; Layout(label, 73, 40);
            Check(label.ToolTip == null, "cached tooltip after title change");
            double width = label.DesiredSize.Width;
            label.FontSize = 21; Layout(label, 73, 40);
            Check(label.DesiredSize.Width > width, "cached width after font change");
        }

        const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance;
        static object Get(object o, string key) { return o.GetType().GetField(key, Fields).GetValue(o); }
        static void Set(object o, string key, object value) { o.GetType().GetField(key, Fields).SetValue(o, value); }
        static void Dock()
        {
            var d = new DockModule(); var view = new DockView();
            Set(d, "mon", new MonitorInfo { Scale = 1 }); Set(d, "winW", 1200.0);
            var icons = new[] { DockIcons.Launchpad(52, 84), DockIcons.Overview(52, 84), DockIcons.StartButton(52, 84) };
            var apps = (IList)Get(d, "apps");
            for (int i = 0; i < 14; i++)
            {
                var a = typeof(DockModule).GetMethod("NewItem", Fields).Invoke(d, new object[] { new DockPin { Name = "Программа " + i } });
                apps.Add(a);
                if (i % 3 == 0) { for (int k = 0; k <= i / 3; k++) ((IList)Get(a, "Wins")).Add(new DockWin()); Set(a, "Count", "12"); }
            }
            int n = 0;
            foreach (var item in new[] { Get(d, "start") }.Concat(apps.Cast<object>()).Concat(new[] { Get(d, "bin") }))
            {
                var pair = icons[n++ % icons.Length]; Set(item, "Rest", pair[0]); Set(item, "Big", pair[1]);
            }
            // No HWND, taskbar, event subscription or mouse polling.
            typeof(DockModule).GetMethod("Relayout", Fields).Invoke(d, null);
            Set(d, "view", view); Set(d, "panelL", (double)Get(Get(d, "start"), "Target") - 8);
            Set(d, "panelR", (double)Get(Get(d, "bin"), "Target") + 68);
            var draw = (Action<double>)Delegate.CreateDelegate(typeof(Action<double>), d, "Draw");
            Set(d, "amp", 1.0); Set(d, "over", true); Set(d, "hovered", apps[7]);
            var mouse = typeof(DockModule).GetField("mouse", Fields);
            Measure("Dock draw + label", 3000, i => { mouse.SetValue(d, (i % 55) - 5.0); draw(i / 120.0); });
            Measure("Dock sweep", 1800, i => { mouse.SetValue(d, 425.0 - Math.Abs(i % 100 - 50) * 17); draw(i / 120.0); });
            Set(d, "mouse", 21.0); draw(0);
            if (pulse) { Pulse(view, draw, d, mouse); return; }
            var v = new Border { Child = view, Background = Theme.Solid };
            Layout(v, 1200, 152); Snapshot(v, "dock");
#if CURRENT
            DockResponse(d, v, draw);
#endif
            if (typeof(DockModule).GetMethod("Rest", Fields) != null) Animation(d, apps[0]);
        }
        static void Pulse(DockView view, Action<double> draw, DockModule d, FieldInfo mouse)
        {
            // Off-screen WPF compositor callbacks, not physical display frames. No Shell.Start or Dock.Start.
            var w = new Window { Width = 1200, Height = 152, Content = view, WindowStyle = WindowStyle.None, AllowsTransparency = true,
                Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Focusable = false, Left = -32000, Top = -32000 };
            var loop = new DispatcherFrame(); var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
            timeout.Tick += delegate { loop.Continue = false; }; var clock = Stopwatch.StartNew();
            int count = -24; var delta = new double[180]; var cost = new double[delta.Length]; double previous = 0;
            TimeSpan? last = null;
            EventHandler frame = delegate(object sender, EventArgs e)
            {
                var t = ((RenderingEventArgs)e).RenderingTime;
                if (t == last || count >= delta.Length) return;
                last = t; double at = clock.Elapsed.TotalMilliseconds;
                mouse.SetValue(d, 22.0 + 27 * Math.Sin(at / 95)); draw(at / 1000);
                if (count >= 0) { delta[count] = at - previous; cost[count] = (clock.Elapsed.TotalMilliseconds - at) * 1000; }
                previous = at;
                if (++count == delta.Length) loop.Continue = false;
            };
            w.Show(); CompositionTarget.Rendering += frame; timeout.Start();
            try { Dispatcher.PushFrame(loop); }
            finally { CompositionTarget.Rendering -= frame; timeout.Stop(); w.Close(); }
            Check(count == delta.Length, "insufficient WPF callbacks: " + count);
            Array.Sort(delta); Array.Sort(cost);
            Console.WriteLine("WPF tier {0}, n={1}, callback p50 {2:F2} / p95 {3:F2} ms, draw p50 {4:F1} / p95 {5:F1} us",
                RenderCapability.Tier >> 16, count, delta[count/2], delta[count*95/100], cost[count/2], cost[count*95/100]);
        }
        delegate bool Ease(ref double v, double to, double dt, double tau, double eps);
        static void Animation(DockModule d, object item)
        {
            var ease = (Ease)Delegate.CreateDelegate(typeof(Ease), typeof(DockModule).GetMethod("Ease", BindingFlags.NonPublic | BindingFlags.Static));
            foreach (int hz in new[] { 30, 60, 90, 120, 144, 165, 240 })
            {
                double x = 0;
                for (int n = 0; n < hz; n++)
                {
                    double before = x;
                    bool moving = ease(ref x, 1, 1.0 / hz, 0.07, 0.004);
                    Check(x >= before && x <= 1 && moving == (x != 1), "hover did not settle");
                }
                Check(x == 1, "hover remained active");
                for (int n = 0; n < hz; n++) ease(ref x, 0, 1.0 / hz, 0.06, 0.004);
                Check(x == 0, "hide did not settle");
            }
            var jump = item.GetType().GetMethod("Jump", Fields);
            jump.Invoke(item, new object[] { 0.0, true });
            Check((double)Get(item, "Land") == 0.62, "flash duration");
            jump.Invoke(item, new object[] { 0.0, false });
            item.GetType().GetMethod("FinishJump", Fields).Invoke(item, new object[] { 0.84 });
            Check((double)Get(item, "Land") == 1.24, "next landing");
            Set(d, "shown", false); Set(d, "visible", true); Set(d, "away", 1.0);
            typeof(DockModule).GetMethod("Kick", Fields).Invoke(d, null);
            Check(!(bool)Get(d, "running"), "hidden Dock started rendering");
            Set(d, "visible", false); Set(item, "Grow", 0.0); Set(item, "X", 999.0);
            typeof(DockModule).GetMethod("Show", Fields).Invoke(d, new object[] { true });
            Check((double)Get(item, "Grow") == 1 && (double)Get(item, "X") == (double)Get(item, "Target"), "stale hidden layout");
            typeof(DockModule).GetMethod("Kick", Fields).Invoke(d, null);
            Check(!(bool)Get(d, "running"), "covered Dock started rendering");
        }
        static void Layout(FrameworkElement v, double w, double h)
        {
            v.Measure(new Size(w, h)); v.Arrange(new Rect(0, 0, w, h)); v.UpdateLayout();
        }
        static void Pad()
        {
            if (pictures) GridSamples();
            var l = new PadLayout(new MonitorInfo { Scale = 1, Bounds = new RECT { Right = 1920, Bottom = 1080 } }, 28, 992);
            var apps = Enumerable.Range(0, l.PerPage).Select(i => new AppEntry { Name = "Программа " + i, Note = i % 5 == 0 ? "Папка" : null }).ToList();
            var v = new DrawingVisual();
            Measure("Launchpad page labels", 50, i => { using (var dc = v.RenderOpen()) PadArt.Page(dc, l, apps, 0, ""); });
        }
        static Border Tile(Island island, bool small, bool running)
        {
            Set(island, "small", small); Set(island, "there", running);
            var type = island.GetType();
            var content = (FrameworkElement)type.GetMethod("Build", Fields).Invoke(island, null);
#if CURRENT
            var width = (double)type.GetMethod("Span", Fields).Invoke(island, new object[] { small });
            Check(running || width == 72, "a closed program keeps only its icon");
#else
            var width = (double)type.GetMethod("Wide", Fields).Invoke(island, new object[] { small });
#endif
            if (!running) Check(content is Button && AutomationProperties.GetName(content).Contains("не запущен. Запустить "), "no launch action");
            else Check(!AutomationProperties.GetName(content).Contains("не запущен"), "tray client marked closed");
            return new Border { Width = width, Height = 72, Child = content, Background = Theme.DockSolid, CornerRadius = new CornerRadius(20),
                BorderBrush = Theme.DockStroke, BorderThickness = new Thickness(1), Margin = new Thickness(6) };
        }
        sealed class TestPlayer : SpotifyModule
        {
#if CURRENT
            public int Libraries;
            internal override void ToggleLibrary() { Libraries++; }
#endif
            public int Launches;
            protected override void OpenApp() { Launches++; }
        }
        sealed class TestChat : DiscordModule
        {
            public int Launches;
            protected override void OpenApp() { Launches++; }
        }
        static void ClientChanges()
        {
            var music = new TestPlayer(); var chat = new TestChat();
#if CURRENT
            var media = Plate(music); var voice = Plate(chat);
#else
            var media = new Border(); var voice = new Border();
            typeof(Island).GetField("panel", Fields).SetValue(music, media);
            typeof(Island).GetField("panel", Fields).SetValue(chat, voice);
#endif
            typeof(SpotifyModule).GetField("hear", Fields).SetValue(music, new DispatcherTimer());
            var state = typeof(SpotifyModule).GetField("music", Fields);
            state.SetValue(music, new CcMusic { Title = "На паузе", CanPlay = true });
#if CURRENT
            Func<Type, object, Action<bool, bool>> update = (type, target) =>
            {
                var send = (Action<ClientPresence>)Delegate.CreateDelegate(typeof(Action<ClientPresence>), target, type.GetMethod("Clients", Fields));
                return (s, d) => send(new ClientPresence { Spotify = s, Discord = d });
            };
            var updatePlayer = update(typeof(SpotifyModule), music);
            var updateChat = update(typeof(DiscordModule), chat);
            typeof(DiscordModule).GetField("now", Fields).SetValue(chat, new DiscordState { Stage = DiscordStage.Ready });
#else
            var updatePlayer = (Action<bool, bool>)Delegate.CreateDelegate(typeof(Action<bool, bool>), music, typeof(SpotifyModule).GetMethod("Clients", Fields));
            var updateChat = (Action<bool, bool>)Delegate.CreateDelegate(typeof(Action<bool, bool>), chat, typeof(DiscordModule).GetMethod("Clients", Fields));
#endif
            try
            {
                updatePlayer(true, true); updateChat(true, true);
                Check(!(media.Child is Button) && !(voice.Child is Button), "active widgets marked closed");
#if CURRENT
                Layout(media, 336, 72);
                foreach (var button in Children<Button>(media).Where(b => AutomationProperties.GetName(b) == "Медиатека Spotify" ||
                    AutomationProperties.GetName(b).StartsWith("На паузе"))) button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(music.Libraries == 2 && music.Launches == 0, "cover and title must open library, not Spotify");
#endif
                updatePlayer(false, true); updateChat(false, true);
                Check(media.Child is Button && !(voice.Child is Button) && state.GetValue(music) == null, "closing player changed chat or left a stale track");
                media.Child.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                updatePlayer(true, false); updateChat(true, false);
                Check(!(media.Child is Button) && voice.Child is Button, "restart did not restore media controls");
#if CURRENT
                Layout(media, 336, 72);
                var play = Children<Button>(media).Last(b => AutomationProperties.GetName(b) == "Выбрать музыку");
                play.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(music.Libraries == 3, "empty player should open music picker");
#endif
                voice.Child.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(music.Launches == 1 && chat.Launches == 1, "launch action missing or duplicated");
            }
            finally { ((DockWorker)typeof(SpotifyModule).GetField("worker", Fields).GetValue(music)).Stop(); }
        }
        static void Widgets()
        {
            ClientChanges();
#if CURRENT
            YandexChecks();
#endif
            var observer = typeof(Perf).Assembly.GetType("MacShell.WidgetClients");
#if CURRENT
            using (var self = Process.GetCurrentProcess())
            {
                uint pid = (uint)self.Id, session = (uint)self.SessionId;
                var apps = new ClientPresence();
                foreach (string file in new[] { "SpotifyHelper.exe", "Discord.exe.bak", "discord-updater.exe", "Spotify", "TelegramUpdater.exe", "telegram" })
                    WidgetClients.Match(file, pid, session, ref apps);
                foreach (string file in new[] { "Spotify.exe", "Discord.exe", "Telegram.exe" })
                    WidgetClients.Match(file, pid, session + 1, ref apps);
                Check(!apps.Spotify && !apps.Discord && !apps.Telegram, "false client match");
                foreach (string file in new[] { "Discord.exe", "discordPTB.exe", "DISCORDCANARY.EXE" })
                {
                    apps.Discord = false; WidgetClients.Match(file, pid, session, ref apps);
                    Check(!apps.Spotify && apps.Discord && !apps.Telegram, "missed " + file);
                }
                WidgetClients.Match("SPOTIFY.exe", pid, session, ref apps);
                WidgetClients.Match("tEleGram.exe", pid, session, ref apps);
                Check(apps.Spotify && apps.Discord && apps.Telegram, "missed running client");
            }
#else
            var match = (MatchClient)Delegate.CreateDelegate(typeof(MatchClient), observer.GetMethod("Match", BindingFlags.NonPublic | BindingFlags.Static));
            using (var self = Process.GetCurrentProcess())
            {
                uint id = (uint)self.Id, session = (uint)self.SessionId;
                bool player = false, chat = false;
                foreach (string file in new[] { "SpotifyHelper.exe", "Discord.exe.bak", "discord-updater.exe", "Spotify" })
                    match(file, id, session, ref player, ref chat);
                match("Spotify.exe", id, session + 1, ref player, ref chat);
                Check(!player && !chat, "false client match");
                foreach (string file in new[] { "Discord.exe", "discordPTB.exe", "DISCORDCANARY.EXE" })
                {
                    chat = false; match(file, id, session, ref player, ref chat);
                    Check(!player && chat, "missed " + file);
                }
                match("SPOTIFY.exe", id, session, ref player, ref chat);
                Check(player && chat, "missed player");
            }
#endif
            var spotify = new SpotifyModule(); var discord = new DiscordModule();
            foreach (var theme in new[] { "dark", "light" })
            {
                Theme.Set(theme);
                var root = new StackPanel { Background = Theme.Pick(Brushes.DimGray, Brushes.LightSteelBlue) };
                TextElementFontForTiles(root);
                for (int i = 0; i < 5; i++)
                {
                    var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                    Set(discord, "now", new DiscordState { Stage = i == 0 ? DiscordStage.NoId : i == 3 ? DiscordStage.Ready : DiscordStage.Off });
                    Set(spotify, "music", i == 3 ? new CcMusic { Title = "Пауза", Artist = "Исполнитель", CanPlay = true } : null);
                    Features.Config.DiscordIcon = i != 4;
                    row.Children.Add(Tile(discord, i == 1, i == 2 || i == 3));
                    row.Children.Add(Tile(spotify, i == 1, i == 2 || i == 3));
                    root.Children.Add(row);
                }
                Layout(root, 710, 420); Snapshot(root, "widgets-" + theme);
                var labels = Children<MacText>(root).ToArray();
#if CURRENT
                var closed = Children<Button>(root).Where(b => AutomationProperties.GetName(b).Contains("не запущен. Запустить ")).ToArray();
                Check(closed.Length == 6 && closed.All(b => b.ActualWidth > 0 && b.ActualWidth <= 72 && (b.ToolTip as string ?? "").StartsWith("Запустить ")), "closed program without a small launch button");
#else
                var status = labels.Where(t => t.Text == "Не запущен").ToArray();
                Check(status.Length == 6 && status.All(t => t.ToolTip == null && t.ActualWidth > 0), "missing or truncated status");
#endif
#if CURRENT
                Check(labels.Any(t => t.Text == "Ничего не играет") && Children<Button>(root).Any(b => AutomationProperties.GetName(b).Contains("Нет связи с Discord")) &&
#else
                Check(labels.Any(t => t.Text == "Ничего не играет") && labels.Any(t => t.Text == "Нет связи с Discord") &&
#endif
                      labels.Any(t => t.Text == "Пауза"), "playback or connection state lost");
                foreach (var b in Children<Button>(root).Where(b => AutomationProperties.GetName(b).Contains("не запущен")))
                    Check(!Children<Button>(b).Any() && !Children<Slider>(b).Any(), "hidden controls still interactive");
                if (pictures)
                {
                    var preview = new StackPanel { Background = root.Background }; TextElementFontForTiles(preview);
                    for (int i = 0; i < 2; i++) { var row = root.Children[0]; root.Children.RemoveAt(0); preview.Children.Add(row); }
                    Layout(preview, 710, 168); Snapshot(preview, "closed-" + theme);
                }
                Set(discord, "now", new DiscordState { Stage = DiscordStage.NoId });
                var missing = Tile(discord, false, true); Layout(missing, 380, 84);
#if CURRENT
                Check(Children<Button>(missing).Any(b => AutomationProperties.GetName(b).Contains("Укажите Client ID")), "missing setup hint");
#else
                Check(Children<MacText>(missing).Any(t => t.Text == "Укажите Client ID"), "missing setup hint");
#endif
            }
            ((DockWorker)Get(spotify, "worker")).Stop();
            Features.Config.DiscordIcon = true;
            // The real asynchronous check must complete even if neither client is installed.
            var frame = new DispatcherFrame(); bool answered = false;
            var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
            timeout.Tick += delegate { frame.Continue = false; }; timeout.Start();
            int other = 0;
#if CURRENT
            Action<ClientPresence> done = delegate { answered = true; frame.Continue = false; };
            Action<ClientPresence> second = delegate { other++; };
#else
            Action<bool, bool> done = delegate { answered = true; frame.Continue = false; };
            Action<bool, bool> second = delegate { other++; };
#endif
            var ev = observer.GetEvent("Changed"); ev.AddEventHandler(null, done);
            ev.AddEventHandler(null, second);
            Dispatcher.PushFrame(frame); timeout.Stop(); ev.RemoveEventHandler(null, done);
            var timer = (DispatcherTimer)observer.GetField("poll", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Check(answered && other == 1 && timer.IsEnabled && timer.Interval.TotalSeconds == 12, "two widgets did not share the check");
            ev.RemoveEventHandler(null, second);
            Check(!timer.IsEnabled, "polling with hidden widgets");
        }
        static System.Collections.Generic.IEnumerable<T> Children<T>(DependencyObject root) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T) yield return (T)child;
                foreach (var next in Children<T>(child)) yield return next;
            }
        }
        static void Settings()
        {
            File.WriteAllText(Path.Combine(Log.Dir, "state.txt"), "dock on\nbar on\n");
            new Config().Save();
#if CURRENT
            var onlyModes = new Config(); string old = onlyModes.Values; onlyModes.PlayerModes = true;
            Check(old != onlyModes.Values, "changing only player buttons does not notify the islands");
            string file = Path.Combine(Log.Dir, "settings.json");
            var original = new Config { DockSize = 85 }; original.Save(); original.DockSize = 90; original.Save();
            File.WriteAllText(file, "{"); var recovered = Config.Load(); Check(recovered.DockSize == 85, "settings backup not loaded");
            recovered.DockSize = 95; recovered.Save(); Check(Config.Load().DockSize == 95, "recovered settings not saved");
            File.WriteAllText(file, "{"); Check(Config.Load().DockSize == 85, "a damaged file replaced the good backup");
            new Config().Save();
            File.WriteAllText(DevicePower.ListFile, DevicePower.Format(PowerSample()));
#endif
            var win = new SettingsWindow(delegate { });
            var v = (FrameworkElement)win.Content;
            var root = new Border { Background = win.Background };
            win.Content = null; root.Child = v; root.UseLayoutRounding = true;
            TextElementFontForTiles(root);
            Measure("Settings tab + layout", 100, i => { win.Show(i % 2 == 0 ? 2 : 0); Layout(root, 784, 561); });
            Measure("Settings idle sync", 500, i => win.Sync());
            Measure("Bar / widgets + layout", 100, i => { win.Show(i % 2 == 0 ? 1 : 6); Layout(root, 784, 561); });
            for (int i = 0; i < SettingsTabs; i++)
            {
                win.Show(i); Layout(root, 784, 561); Snapshot(root, "dark-" + i);
                Layout(root, 684, 381); Snapshot(root, "compact-" + i);
#if CURRENT
                if (i == 1 && pictures) DeviceSettingsPicture(win, root, "dark");
                if (i == SettingsWindow.UpdatesTab) UpdatePictures(win, root, "dark");
#endif
            }
            var cfg = (Config)Get(win, "config"); cfg.Colours = "light";
            typeof(SettingsWindow).GetMethod("Dress", Fields).Invoke(win, null); root.Background = win.Background;
            for (int i = 0; i < SettingsTabs; i++)
            {
                win.Show(i); Layout(root, 784, 561); Snapshot(root, "light-" + i);
#if CURRENT
                if (i == 1 && pictures) DeviceSettingsPicture(win, root, "light");
                if (i == SettingsWindow.UpdatesTab) UpdatePictures(win, root, "light");
#endif
            }
            if (typeof(SettingsWindow).GetNestedType("ScrollTrack") != null) SettingsChecks(win, root);
            win.Close();
        }
        static void SettingsChecks(SettingsWindow win, Border root)
        {
            var tabs = ((Panel)Get(win, "side")).Children.OfType<RadioButton>().ToArray();
            Check(tabs.Length == SettingsTabs, "missing tabs");
            tabs[6].IsChecked = true; Layout(root, 684, 381);
            Check((int)Get(win, "shown") == 6 && tabs.Count(b => b.IsChecked == true) == 1, "sidebar navigation");
            var scroll = (ScrollViewer)Get(win, "scroll");
            var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
            var track = Children<Track>(bar).Single();
            Check(scroll.ScrollableHeight > 0 && track.Thumb.ActualHeight > 0 && track.Thumb.ActualHeight < bar.ActualHeight &&
                  track.ViewportSize == scroll.ViewportHeight, "scroll thumb size");
            ScrollBar.PageDownCommand.Execute(null, bar); Layout(root, 684, 381);
            Check(scroll.VerticalOffset > 0 && track.Value > 0, "scrolling failed");
            scroll.ScrollToBottom(); Layout(root, 684, 381); Snapshot(root, "compact-bottom");
            tabs[0].IsChecked = true; Layout(root, 684, 381);
            Check(scroll.VerticalOffset == 0, "page did not reset scroll");
            var page = (StackPanel)Get(win, "page");
            win.Sync("dock error Тест\n");
            Check(Children<MacText>(page).Any(t => t.Text.Contains("Не запустилось")), "error state");
            win.Sync("dock on\n");
            Check(!Children<MacText>(page).Any(t => t.Text.Contains("Не запустилось")), "error not cleared");
            Children<MenuBarModule.VolumeSlider>(page).Single().Value = 0.75;
            var change = (Action<Action<Config>>)Delegate.CreateDelegate(typeof(Action<Action<Config>>), win, "Change");
            Config.Edit(c => c.DiscordIcon = false);
            change(c => c.Set("hide", true));
            var config = Config.Load();
            Check(config.DockSize == 125 && config.On("hide") && !config.DiscordIcon, "lost simultaneous settings change");
            Check(!((DispatcherTimer)Get(win, "later")).IsEnabled, "extra deferred save");
            Layout(root, 684, 381); page = (StackPanel)Get(win, "page");
            var toggle = Children<Switch>(page).First();
            foreach (bool on in new[] { false, true })
            {
                toggle.IsChecked = on; toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Layout(root, 684, 381);
                Check(Config.Load().On("dock") == on && page == Get(win, "page") && Children<Switch>(page).First() == toggle &&
                      Children<MenuBarModule.VolumeSlider>(page).Single().IsEnabled == on, "Dock toggle rebuilt or stale");
            }
            DynamicSettings(win, root);
#if CURRENT
            MonitorSettings(win, root);
            UpdateSettings(win, root);
            FeedbackChecks();
#endif
            win.Show(4); Layout(root, 684, 381);
            foreach (var name in new[] { "Светлая", "Как в Windows", "Тёмная" })
            {
                var pick = Children<Button>((StackPanel)Get(win, "page")).Single(b => AutomationProperties.GetName(b) == name);
                pick.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Layout(root, 684, 381);
                Check(Children<Button>((StackPanel)Get(win, "page")).Any(b => AutomationProperties.GetName(b) == name + ", выбрана"), "theme not selected");
            }
            Check(!Theme.Light && Config.Load().Colours == "dark", "theme not saved");
        }
        static void DynamicSettings(SettingsWindow win, Border root)
        {
            Func<int, StackPanel> open = index => { win.Show(index); Layout(root, 684, 381); return (StackPanel)Get(win, "page"); };
            var widgets = open(6);
            Check(Children<Switch>(widgets).Single(x => AutomationProperties.GetName(x) == "Значок сервера на островке").IsChecked == false,
                "concurrent Discord icon change lost in cache");
            var draft = Children<TextBox>(widgets).Single();
            draft.Text = "123456";
            bool signed = (bool)Get(win, "telegramSigned");
            Set(win, "telegramSigned", !signed); // stale cached sign-in, no writes to a Telegram profile
            var file = Path.Combine(Log.Dir, "tray.txt");
            var saved = File.Exists(file) ? File.ReadAllBytes(file) : null;
            try
            {
                File.WriteAllText(file, "sample\t" + Startup.Exe + "\t1\r\n");
                var bar = open(1);
                Func<Switch> icon = () => Children<Switch>(bar).Single(x => AutomationProperties.GetName(x).EndsWith(": виден всегда"));
                var first = icon(); Check(first.IsChecked == true, "missing tray icon");
                Check(open(6) == widgets && (bool)Get(win, "telegramSigned") == signed, "stale Telegram status");
                Check(Children<TextBox>(widgets).Single() == draft && draft.Text == "123456" && Config.Load().DiscordId == "", "Discord draft");
                Check(open(1) == bar && first == icon(), "rebuilt unchanged tray");
                open(6);
                var before = File.GetLastWriteTimeUtc(file);
                File.WriteAllText(file, "sample\t" + Startup.Exe + "\t0\r\n");
                File.SetLastWriteTimeUtc(file, before.AddSeconds(2));
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Check(open(1) == bar && icon() == first, "discarded current tray on a sharing violation");
                open(6);
                Check(open(1) == bar && icon().IsChecked == false, "tray state did not refresh after the writer released it");
                open(6); File.Delete(file);
                Check(open(1) == bar && Children<MacText>(bar).Any(x => x.Text == "Сейчас значков нет."), "removed tray icon still shown");
            }
            finally
            {
                if (saved != null) File.WriteAllBytes(file, saved);
                else if (File.Exists(file)) File.Delete(file);
            }
        }
        delegate bool Refresh(List<TrayIcon> all, StackPanel hidden, StackPanel shown, bool more);
#if CURRENT
        static void TaskbarSpace()
        {
            // The primary display with a 110% Dock: 88 px of panel and margin, then an 8 px gap.
            // Only simulated work areas are used. Never switch the Windows taskbar in tests.
            var watch = new Taskbar.SpaceWatch();
            var m = new MonitorInfo { Primary = true, Bounds = new RECT { Bottom = 1440 }, Work = new RECT { Bottom = 1344 } };
            for (int i = 0; i < 100; i++) Check(!watch.Due(m, 96, i * 1000), "queried Explorer at rest");
            m.Work.Bottom = 1296;
            Check(!watch.Due(m, 96, 100000), "reacted to a transient work area");
            m.Work.Bottom = 1344;
            Check(!watch.Due(m, 96, 101000), "resize did not settle");
            m.Work.Bottom = 1296;
            Check(!watch.Due(m, 96, 102000) && watch.Due(m, 96, 103000) && watch.Extra == 48, "56 px gap not detected");
            Check(watch.NeedsAutoHide(48, AppBar.Bottom, 48, 0) && watch.NeedsAutoHide(48, AppBar.Bottom, 48, 2), "missing auto-hide repair");
            foreach (long state in new long[] { -1, 1, 3, 4 })
                Check(!watch.NeedsAutoHide(48, AppBar.Bottom, 48, state), "changed valid auto-hide or invalid shell state");
            Check(!watch.NeedsAutoHide(48, AppBar.Top, 48, 0) && !watch.NeedsAutoHide(48, AppBar.Bottom, 0, 0) &&
                !watch.NeedsAutoHide(48, AppBar.Bottom, 60, 0), "unrelated reservation mistaken for a taskbar");
            Check(!watch.Due(m, 96, 132999) && watch.Due(m, 96, 133000), "missing Explorer retry limit");
            m.Work.Bottom = 1344;
            Check(!watch.Due(m, 96, 134000) && !watch.NeedsAutoHide(48, AppBar.Bottom, 48, 0), "late repair after area recovered");
            // A 150% display with a negative origin, auto-hiding Dock and just a 12 px margin.
            watch = new Taskbar.SpaceWatch();
            m.Bounds.Bottom = -300; m.Work.Bottom = -312;
            Check(!watch.Due(m, 12, 0) && watch.Extra == 0, "scaled margin treated as excess");
            m.Work.Bottom -= 72;
            Check(!watch.Due(m, 12, int.MaxValue - 1010) && watch.Due(m, 12, int.MaxValue - 10) &&
                watch.NeedsAutoHide(72, AppBar.Bottom, 72, 0), "missed scaled taskbar");
            Check(!watch.Due(m, 12, int.MinValue + 1000) && watch.Due(m, 12, int.MinValue + 30000), "retry at tick wrap");
        }
#endif
        static void WindowEvents()
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Static;
            var changed = typeof(Shell).GetField("layoutChanged", flags);
            if (changed == null) return;
            var onEvent = (Native.WinEventProc)Delegate.CreateDelegate(typeof(Native.WinEventProc), typeof(Shell).GetMethod("OnEvent", flags));
            // Invalid synthetic handles are invisible. Deliver events directly, without hooks.
            Action<uint, int> send = (ev, id) => onEvent(IntPtr.Zero, ev, new IntPtr(-1000 - id), 0, 0, 0, 0);
            for (int i = 0; i < 63; i++) { send(0x8000, i); send(0x800C, i); send(0x8001, i); }
            Check(!(bool)changed.GetValue(null), "invisible windows triggered layout");
            send(0x8000, 0); send(0x8002, 0);
            Check((bool)changed.GetValue(null), "missed first show");
            changed.SetValue(null, false); send(0x8001, 0);
            Check((bool)changed.GetValue(null), "missed destruction after show");
            changed.SetValue(null, false); send(0x8001, 1);
            Check((bool)changed.GetValue(null), "missed existing window destruction");
            changed.SetValue(null, false);
        }
        static void Tray()
        {
            var nested = BindingFlags.NonPublic;
            var refreshMethod = typeof(MenuBarModule).GetNestedType("Bar", nested).GetMethod("RefreshIcons", nested | BindingFlags.Static);
            if (refreshMethod == null) return;
            var refresh = (Refresh)Delegate.CreateDelegate(typeof(Refresh), refreshMethod);
            var same = (Func<List<TrayIcon>, List<TrayIcon>, bool>)Delegate.CreateDelegate(typeof(Func<List<TrayIcon>, List<TrayIcon>, bool>),
                typeof(TrayModule).GetMethod("SameList", nested | BindingFlags.Static));
            var shown = new StackPanel(); var hidden = new StackPanel();
            var type = typeof(MenuBarModule).GetNestedType("TrayButton", nested);
            var before = new List<TrayIcon>();
            for (int i = 0; i < 20; i++)
            {
                var icon = new TrayIcon { Key = "id" + i, Exe = "test" + i + ".exe", Shown = i % 2 == 0 };
                before.Add(icon);
                (icon.Shown ? shown : hidden).Children.Add((UIElement)Activator.CreateInstance(type, icon));
            }
            var after = new List<TrayIcon>(before);
            after[2] = before[2].Copy(); after[2].Tip = "Подсказка";
            Check(same(before, after) && refresh(after, hidden, shown, true), "unchanged tray layout");
            Check(AutomationProperties.GetName(shown.Children[1]) == after[2].Tip, "stale tray tooltip");
            Check(!refresh(after, hidden, shown, false), "collapse hidden icons");
            hidden.Children.Clear();
            Check(!refresh(after, hidden, shown, true), "expand hidden icons");
            Check(refresh(after, hidden, shown, false), "stable collapsed tray");
            after[2] = after[2].Copy(); after[2].Shown = false;
            Check(!same(before, after) && !refresh(after, hidden, shown, false), "reposition tray icon");
            after[2] = before[4]; after[4] = before[2];
            Check(!same(before, after) && !refresh(after, hidden, shown, false), "reorder tray icons");
        }
        static void TextElementFontForTiles(FrameworkElement root)
        {
            root.SetValue(System.Windows.Documents.TextElement.FontFamilyProperty, Theme.Font);
            root.SetValue(System.Windows.Documents.TextElement.FontSizeProperty, 13.0);
        }
        // Revisit both static and dynamic pages. Let WPF and the finalizer release old trees.
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern int GetGuiResources(IntPtr process, int flag);
        static void Resources(Process app, Stopwatch clock)
        {
            app.Refresh();
            Console.WriteLine("  {0} ms, threads {1}, handles {2}, GDI {3}, USER {4}", clock.ElapsedMilliseconds, app.Threads.Count,
                app.HandleCount, GetGuiResources(app.Handle, 0), GetGuiResources(app.Handle, 1));
        }
        static void Stress(int passes)
        {
            var clock = Stopwatch.StartNew();
            File.WriteAllText(Path.Combine(Log.Dir, "state.txt"), "dock on\nbar on\n");
            new Config().Save();
            var win = new SettingsWindow(delegate { });
            var view = (FrameworkElement)win.Content; win.Content = null;
            var root = new Border { Background = win.Background, Child = view, UseLayoutRounding = true };
            TextElementFontForTiles(root);
            using (var app = Process.GetCurrentProcess())
            {
                long heap = 0, priv = 0; int handles = 0, windows = 0;
                Resources(app, clock);
                for (int i = 1; i <= passes; i++)
                {
                for (int j = 0; j < SettingsTabs; j++) { win.Show(j); Layout(root, 784, 561); }
                    win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                    if (i % 10 != 0) continue;
                    if (i == 10)
                    {
                        // Let delayed worker threads start with no additional tab changes.
                        Resources(app, clock);
                        var frame = new DispatcherFrame();
                        var dwell = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
                        dwell.Tick += delegate { dwell.Stop(); frame.Continue = false; }; dwell.Start(); Dispatcher.PushFrame(frame);
                    }
                    GC.Collect(); GC.WaitForPendingFinalizers();
                    win.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(delegate { }));
                    long used = GC.GetTotalMemory(true); Resources(app, clock);
                    if (i == 10)
                    {
                        heap = used; priv = app.PrivateMemorySize64; handles = app.HandleCount; windows = Application.Current.Windows.Count;
                    }
                    Console.WriteLine("{0} passes, managed {1:F2} MiB ({2:+0.00;-0.00;0}), private {3:F2} MiB ({4:+0.00;-0.00;0}), handles {5} ({6:+0;-0;0}), WPF windows {7}",
                        i, used / 1048576.0, (used - heap) / 1048576.0, app.PrivateMemorySize64 / 1048576.0,
                        (app.PrivateMemorySize64 - priv) / 1048576.0, app.HandleCount, app.HandleCount - handles, Application.Current.Windows.Count);
                    Check(Application.Current.Windows.Count == windows && used - heap < 10 * 1048576, "settings retention");
                    if (i == 60 || i == passes)
                    {
                        Check(app.PrivateMemorySize64 - priv <= 10000000, "private memory grew by more than 10 MB");
                        Check(app.HandleCount <= handles, "handle count grew after warm-up");
                    }
                }
            }
            win.Close();
        }
    }
}
