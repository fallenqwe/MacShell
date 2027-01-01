#if CURRENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;

namespace MacShell
{
    // Which monitors get a Dock, and the plates of one widget beside several of them.
    static partial class Perf
    {
        static MonitorInfo Display(string name, int left, bool first) { return new MonitorInfo { Device = name, Scale = 1, Primary = first, Bounds = new RECT { Left = left, Right = left + 1920, Bottom = 1080 } }; }
        static void WidgetOptions()
        {
            ChatWidgetOptions();
            var original = Config.Only; Config.Only = null;
            try
            {
                var settings = new Config();
                settings.Set("games", true); settings.Set("discord", true); settings.Set("telegram", true);
                settings.Set("spotify", true); settings.Set("yandex", true); settings.Save();
                var win = new SettingsWindow(delegate { });
                try
                {
                    var view = (FrameworkElement)win.Content;
                    var root = new Border { Background = win.Background }; win.Content = null; root.Child = view;
                    TextElementFontForTiles(root);
                    Action draw = () => { Layout(root, 684, 381); Layout(root, 684, 381); };
                    win.Show(6); draw();
                    var mark = SettingsWindow.AppPicture();
                    Check(Children<Image>(root).Any(i => i.Width == 36 && i.Source == mark), "missing settings logo");
                    Check(Children<Image>((Panel)Get(win, "page")).Any(i => i.Source == mark), "missing Dock logo in widget placement");
                    win.Sync("dock on\nspotify on\ndiscord on\ntelegram on\ngames on\n"); draw();
                    Snapshot(root, "widget-options-compact");
                    Action<string> click = label => { Press(root, label); draw(); };
                    click("Центрировать всю панель");
                    win.Sync("dock on\nspotify on\ndiscord on\ntelegram on\ngames on\n"); Layout(root, 784, 561);
                    Snapshot(root, "placement", 1.5); draw();
                    click("Сдвинуть Discord вправо");
                    click("Развёрнутый Telegram"); click("Сокращённый Discord"); click("Включить повтор и перемешивание на виджетах"); Check(Config.Load().PlayerModes, "player buttons were not persisted");
                    var c = Config.Load();
                    Check(c.CenterPanel && c.Position("discord") == 1 && c.TelegramExpanded && c.DiscordCompact, "widget options were not persisted");
                    Check(c.Wanted("games") && c.On("discord") && c.On("spotify") && c.On("telegram"), "unrelated settings lost");
                    Layout(root, 784, 561); Snapshot(root, "widget-options-right");
                    click("Сдвинуть Discord влево"); click("Сдвинуть Spotify влево");
                    Check(Config.Load().Position("spotify") == -1, "wrong direction after moving a widget across the Dock");
                    click("Вернуть порядок по умолчанию");
                    Check(string.Join(",", Config.Load().WidgetOrder) == Config.DefaultWidgets && Config.Load().CenterPanel, "order reset changed centering");
                    Layout(root, 784, 561); Snapshot(root, "widget-options");
                    click("Выключить повтор и перемешивание на виджетах"); Check(!Config.Load().PlayerModes, "player buttons stay on"); click("Полный Discord"); click("Сжатый Telegram"); click("Центрировать Dock");
                    c = Config.Load(); Check(!c.CenterPanel && !c.DiscordCompact && !c.TelegramExpanded, "failed to restore defaults");
                }
                finally { win.Close(); }
            }
            finally { Config.Only = original; }
        }
        static void DockChecks()
        {
            Screens(); Plates(); StackedScreens(); OverGame(); Sheet();
            var c = new Config(); c.Set("dockAll", true); Check(Config.Ids.Contains("widgetsAll") && !c.On("widgetsAll"), "the widgets stay on the main monitor");
            c.Set("widgetsAll", true); Check(c.Wanted("widgetsAll"), "widgets on every monitor stay off"); c.Set("dockAll", false); Check(!c.Wanted("widgetsAll"), "widgets without a Dock");
        }
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")] static extern IntPtr Send(IntPtr h, int m, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);
        // The sheet between a game and the Dock, out of sight here.
        static void Sheet()
        {
            int pressed = 0; var veil = new Veil(delegate { pressed++; }); var made = new List<System.Windows.Forms.NativeWindow>(); IntPtr front = Native.GetForegroundWindow();
            Func<int, IntPtr> window = ex => { var w = new System.Windows.Forms.NativeWindow(); w.CreateHandle(new System.Windows.Forms.CreateParams { X = -30000, Y = -30000, Width = 300, Height = 200, Style = unchecked((int)0x90000000), ExStyle = 0x08000080 | ex }); made.Add(w); return w.Handle; };
            Func<IntPtr, IntPtr, bool> above = (a, b) => { for (IntPtr h = Native.GetWindow(a, 2); h != IntPtr.Zero; h = Native.GetWindow(h, 2)) if (h == b) return true; return false; };
            try
            {
                var at = new RECT { Left = -30000, Top = -30000, Right = -29700, Bottom = -29800 }; IntPtr dock = window(8), high = window(8), game = window(0);
                Native.SetWindowPos(dock, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                foreach (var g in new[] { game, high, game })
                {
                    veil.Show(dock, at); string which = g == high ? "topmost game" : "game"; RECT r; Native.GetWindowRect(veil.Handle, out r);
                    Check(Native.IsWindowVisible(veil.Handle) && r.Left == at.Left && r.Top == at.Top && r.Width == at.Width && r.Height == at.Height, "the sheet does not cover the " + which);
                    Check(above(veil.Handle, g), "the sheet is under the " + which); Check(above(dock, veil.Handle), "the sheet is over the Dock, " + which);
                    veil.Hide(); Check(!Native.IsWindowVisible(veil.Handle), "the sheet stays over the " + which);
                }
                uint key, flags; byte alpha; Check(GetLayeredWindowAttributes(veil.Handle, out key, out alpha, out flags) && alpha == 1, "the sheet can be seen, or the mouse goes through it");
                Check(Send(veil.Handle, 0x20, veil.Handle, new IntPtr(1)) == new IntPtr(1), "no arrow over the game"); Check(Send(veil.Handle, 0x21, IntPtr.Zero, IntPtr.Zero) == new IntPtr(3), "a press takes the focus from the game");
                Send(veil.Handle, 0x200, IntPtr.Zero, IntPtr.Zero); Check(pressed == 0, "a move taken for a press"); foreach (int m in new[] { 0x201, 0x204, 0x207 }) Send(veil.Handle, m, IntPtr.Zero, IntPtr.Zero); Check(pressed == 3, "a press beside the Dock is lost");
                Check(Native.GetForegroundWindow() == front || !made.Any(w => w.Handle == Native.GetForegroundWindow()) && Native.GetForegroundWindow() != veil.Handle, "the sheet took the focus");
            }
            finally { veil.DestroyHandle(); foreach (var w in made) w.DestroyHandle(); }
        }
        // The Windows key over a full-screen game.
        static void OverGame()
        {
            var at = Display("a", 0, true); at.Work = at.Bounds; var now = Display("a", 0, true); now.Work.Bottom = 900;
            var other = Display("b", 1920, false); now.Handle = new IntPtr(7);
            Check(MonitorInfo.Same(new List<MonitorInfo> { at, other }, new List<MonitorInfo> { other, now }), "a game that gives up full screen has the bars made anew and the menu closed");
            Check(!MonitorInfo.Same(new List<MonitorInfo> { at }, new List<MonitorInfo> { now, other }) && !MonitorInfo.Same(new List<MonitorInfo> { at, other }, new List<MonitorInfo> { now }), "no bar on a new monitor, or one on a monitor that has gone");
            now.Bounds.Right = 1280; Check(!at.Same(now), "the bar keeps the size of another resolution");
            now.Bounds.Right = at.Bounds.Right; now.Scale = 1.25; Check(!at.Same(now), "the bar keeps another scale"); now.Scale = at.Scale; now.Primary = false; Check(!at.Same(now), "the tray icons stay on the former main monitor");

            var c = new Config(); Check(Config.Ids.Contains("winDock") && !c.On("winDock"), "the menu over a game is still the default"); c.Set("winDock", true); Check(c.Wanted("winDock"), "the Dock alone stays off");
            c.Set("start", false); Check(!c.Wanted("winDock"), "the Windows key is not ours"); c.Set("start", true); c.Set("dock", false); Check(!c.Wanted("winDock"), "no Dock to show");

            Check(DockModule.Stays(false, false, true, false), "the Dock goes by itself"); Check(DockModule.Stays(true, true, true, false), "a press on the Dock closes it"); Check(!DockModule.Stays(true, false, true, false), "a press in the game leaves the Dock there");
            Check(!DockModule.Stays(false, true, false, false), "the Dock stays after another program has come to the front"); Check(DockModule.Stays(true, false, false, true), "the Dock goes while its own menu is in front");

            var dock = new DockButtons(); var menu = new DockButtons(); var mirror = new DockButtons();
            dock.Since(false); menu.Since(false); mirror.Since(false);
            Check(!DockButtons.Record(1) && dock.Since(false) && menu.Since(false) && mirror.Since(false), "a held-button check swallowed a short click");
            Check(!menu.Since(false) && !dock.Since(false) && !mirror.Since(false), "a short click was repeated");
            Check(menu.Since(DockButtons.Record(1)) && dock.Since(false) && mirror.Since(false), "the menu took the click from a Dock");
            Check(dock.Since(DockButtons.Record(0x8000)) && dock.Since(DockButtons.Record(0x8000)), "a held button was released");
            Check(!dock.Since(true, true) && !dock.Since(false, true) && dock.Since(true, true), "dragging out of a flyout counted as a second press");

            var game = new IntPtr(51); var stay = new DockModule.Lingering(game);
            stay.LeaveLaunchpad(100);
            Check(!stay.Keep(100, true, true, true, false), "the Dock stays over the game without a press on a widget");
            stay.Press(1000);
            Check(stay.Keep(3000, true, false, false, false), "the Dock goes between two presses on a widget");
            stay.Press(3050);
            Check(stay.Keep(9000, true, false, false, false) && stay.Keep(9500, true, false, true, false), "the Dock goes after the second press");
            Check(stay.Keep(10999, false, false, true, false) && !stay.Keep(11000, false, false, true, false), "time away from the Dock");
            Check(!stay.Keep(11050, true, false, true, false), "returning after the timeout revived a dismissed Dock");
            stay = new DockModule.Lingering(game); stay.Press(20000);
            Check(stay.Keep(20050, true, false, false, false) && !stay.Keep(20100, false, true, false, false) && !stay.Keep(20150, true, false, true, false), "a quick press in the game leaves the Dock there");
            stay = new DockModule.Lingering(game); stay.Press(30000);
            Check(stay.Keep(31000, false, true, true, true) && stay.Keep(40000, false, true, false, true), "the Dock goes while the volume is dragged");
            Check(stay.Keep(41499, false, false, true, false) && !stay.Keep(41500, false, false, false, false), "time away after releasing the volume");
            stay = new DockModule.Lingering(game); stay.Press(50000);
            Check(stay.Keep(57999, true, false, false, false) && !stay.Keep(58000, true, false, false, false), "idle mouse timeout");
            stay = new DockModule.Lingering(game); stay.Press(60000); stay.LeaveLaunchpad(70000);
            Check(stay.Keep(71499, false, false, false, false) && !stay.Keep(71500, false, false, false, false), "first volume drag outlasted Launchpad's wait for release");

            var slot = typeof(DockModule).GetField("current", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic); var before = slot.GetValue(null);
            var d = new DockModule(); at.Handle = new IntPtr(1); Set(d, "mon", at); Set(d, "visible", true); Set(d, "callTimer", new DispatcherTimer()); Func<string> state = () => (bool)Get(d, "called") + " " + (bool)Get(d, "peek");
            try
            {
                slot.SetValue(null, d);
                Action tick = () => typeof(DockModule).GetMethod("Uncall", Fields).Invoke(d, null);
                DockModule.Call(at, game); d.IslandPressed(); DockModule.WindowOpened(at);
                Set(d, "calledFrom", true); Set(d, "calledAt", Environment.TickCount);
                tick();
                Check(state() == "False False", "a closed flyout left the Dock over the game during the click grace period");
                DockModule.Call(at, game); d.IslandPressed();
                typeof(DockModule).GetMethod("OnForeground", Fields).Invoke(d, null); tick();
                Check(state() == "False False", "Alt+Tab to another screen left the Dock over the game");
                DockModule.Call(at, game); d.IslandPressed(); d.LeaveCalled(true);
                Check(state() == "False False", "Win while Launchpad was waiting for release left the Dock up");
                DockModule.Call(at, game); d.IslandPressed(); Check(DockModule.ReturnToGame() && state() == "False False" && !DockModule.ReturnToGame(), "Win did not dismiss the lingering Dock exactly once");
                DockModule.Call(at); d.IslandPressed(); Check(Get(d, "stay") == null, "ordinary auto-hide uses the game timeouts");
                Check(DockModule.Peek(at) && state() == "True True", "the key does not bring the Dock: " + state()); DockModule.Call(at); Check(state() == "True False", "the menu opened from the Dock goes with it: " + state());
                Check(DockModule.Peek(at), "peek after Launchpad"); d.IslandPressed();
                Check(DockModule.Peek(at) && state() == "False False", "a press on a widget kept peek after Win");
                Check(DockModule.Peek(at), "peek with a flyout"); DockModule.WindowOpened(at); tick();
                Check(state() == "False False", "peek outlived its flyout");
                Check(DockModule.Peek(at), "second peek");
                typeof(DockModule).GetMethod("OnFullscreen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(d, null);
                Check(state() == "False False", "Dock and pointer overlay survived the game leaving full screen");
                Set(d, "called", false); Check(!DockModule.Peek(Display("c", 9000, false)), "a Dock on a monitor that has none");
            }
            finally { ((DispatcherTimer)Get(d, "callTimer")).Stop(); slot.SetValue(null, before); }
        }
        static void Screens()
        {
            var main = Display("a", 0, true); var other = Display("b", 1920, false); var driver = Display("v", 3840, false); var all = new List<MonitorInfo> { driver, main, other };
            Func<string[], string> with = driven => string.Join(" ", DockModule.Others(all, new HashSet<string>(driven)).Select(m => m.Device));
            Check(with(new string[0]) == "v b", "every other monitor: " + with(new string[0])); Check(with(new[] { "v" }) == "b", "a Dock where nobody looks: " + with(new[] { "v" }));
            Check(with(new[] { "a", "b", "v" }) == "v b", "remote desktop: " + with(new[] { "a", "b", "v" })); Check(DockModule.Others(new List<MonitorInfo>(), new HashSet<string>()).Count == 0, "no monitor at all");

            const string card = @"\\?\PCI#VEN_10DE&DEV_2783#4&384b018&0&0009#{x}", driven_ = @"\\?\ROOT#DISPLAY#0001#{x}", remote = @"\\?\SWD#REMOTEDISPLAYENUM#RdpIdd#{x}", station = @"\\?\USB#VID_17E9&PID_6000#{x}";
            Check(!CcNative.Virtual(10, card) && !CcNative.Virtual(5, card) && !CcNative.Virtual(unchecked((int)0x80000000), card), "a real monitor taken for a virtual one");
            Check(CcNative.Virtual(5, driven_) && CcNative.Virtual(17, remote) && CcNative.Virtual(0, remote), "a virtual monitor taken for a real one");
            Check(!CcNative.Virtual(16, station) && !CcNative.Virtual(15, remote) && !CcNative.Virtual(5, ""), "a monitor on USB or in the air, or an unknown one, taken for a virtual one");
            Console.WriteLine("virtual screens here: " + string.Join(" ", CcNative.VirtualScreens().DefaultIfEmpty("none")));
        }

        // The content of a widget on one more monitor.
        static Border Plate(Island island, bool narrow = false, DockModule dock = null)
        {
            var p = new IslandPlate(dock ?? new DockModule()) { Panel = new Border(), Small = narrow }; ((List<IslandPlate>)typeof(Island).GetField("plates", Fields).GetValue(island)).Add(p); return p.Panel;
        }
        sealed class ScreenPlayer : SpotifyModule
        {
            public IslandSpot Last;
            public bool InLibrary;
            protected override bool Using { get { return InLibrary; } }
            internal override void ToggleLibrary() { Last = Stand(true); }
            public void Empty() { there = true; music = null; Fill(); }
        }
        static void StackedScreens()
        {
            var player = new ScreenPlayer();
            var top = new DockModule(); var bottom = new DockModule();
            var a = Display("upper", 0, true); var b = Display("lower", 0, false);
            b.Bounds = new RECT { Top = 1080, Bottom = 2160, Right = 1920 }; b.Scale = 1.25;
            Set(top, "mon", a); Set(bottom, "mon", b);
            Set(top, "winPxW", 600); Set(bottom, "winPxW", 750); Set(bottom, "unitPx", b.Scale);
            var first = Plate(player, false, top); var second = Plate(player, true, bottom);
            var plates = (List<IslandPlate>)typeof(Island).GetField("plates", Fields).GetValue(player);
            var islands = (List<Island>)typeof(Island).GetField("all", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).GetValue(null);
            islands.Add(player);
            try
            {
                plates[0].At = new RECT { Left = 1200, Right = 1536, Top = 1000, Bottom = 1072 };
                plates[1].At = new RECT { Left = 1200, Right = 1445, Top = 2060, Bottom = 2150 };
                plates[0].Shown = plates[1].Shown = true;
                player.Empty(); Layout(first, 336, 72); Layout(second, 196, 72);
                var p = new POINT { X = 1250, Y = 1079 };
                Check(Island.Under(top, p), "gap between plate and bottom edge");
                p.Y = 1080; Check(!Island.Under(top, p), "pointer left upper monitor");
                p.Y = 2100; Check(Island.Under(bottom, p) && !Island.Under(top, p), "one pointer keeps both Docks open");
                Press(first, "Медиатека Spotify"); Check(player.Last.Monitor == a, "cover on first monitor");
                plates[0].Press();
                // With no song the round play button opens the library, even without a mouse-down event.
                Press(second, "Выбрать музыку"); Check(player.Last.Monitor == b, "play on second monitor opens the wrong library");
                Check(Island.Recent(top) && !Island.Recent(bottom), "the press moved to a different monitor with the library");
                var slot = typeof(DockModule).GetField("current", Hidden); var saved = slot.GetValue(null);
                var timer = new DispatcherTimer();
                try
                {
                    ((List<DockModule>)Get(top, "mirrors")).Add(bottom); Set(bottom, "owner", top); slot.SetValue(null, top);
                    Set(bottom, "visible", true); Set(bottom, "callTimer", timer);
                    var invoked = DockModule.Call(b, new IntPtr(-51)); plates[1].Press();
                    Check(Get(top, "stay") == null && ((DockModule.Lingering)Get(bottom, "stay")).Started, "wrong Dock charged with the widget press");
                    DockModule.WindowOpened(b); player.InLibrary = true; invoked.LeaveCalled();
                    Check((bool)Get(bottom, "called") && timer.IsEnabled, "the Dock left during library focus retries");
                    player.InLibrary = false; typeof(DockModule).GetMethod("Uncall", Fields).Invoke(bottom, null);
                    Check(!(bool)Get(bottom, "called") && !timer.IsEnabled, "the last press kept the mirror after closing the library");
                    DockModule.Call(b, new IntPtr(-51)); plates[1].Press();
                    Check(DockModule.ReturnToGame() && !(bool)Get(bottom, "called"), "Win missed the lingering mirror");
                }
                finally { timer.Stop(); slot.SetValue(null, saved); }
                Press(first, "Медиатека Spotify"); Check(player.Last.Monitor == a, "return to first monitor");
            }
            finally { islands.Remove(player); ((DockWorker)Get(player, "worker")).Stop(); }
        }
        sealed class TestSound : YandexModule
        {
            protected override string Program { get { return "MacShell test, no such program"; } } // never the player that is running
            public void Fill_() { Fill(); }
            public int Pressed; protected override void OpenApp() { Pressed++; } // no window comes to the front
            public IslandSpot Stand_(bool user) { return Stand(user); }
            public bool Elsewhere_ { get { return Elsewhere; } }
        }
        static void Plates()
        {
            var player = new TestSound(); var wide = Plate(player, dock: new DockModule()); var narrow = Plate(player, true, new DockModule()); var third = Plate(player, dock: new DockModule()); var all = new[] { wide, narrow, third };
            try
            {
                Set(player, "hear", new DispatcherTimer()); Set(player, "music", new CcMusic { Title = "Песня", Artist = "Автор", CanPlay = true, Playing = true });
                Set(player, "heard", true); Set(player, "level", 0.4); Set(player, "there", true); player.Fill_();
                foreach (var p in all) Layout(p, p == narrow ? 196 : 336, 72);
                Check(Children<MacText>(wide).Any(t => t.Text == "Песня") && Children<MacText>(third).Any(t => t.Text == "Песня") && !Children<MacText>(narrow).Any(t => t.Text == "Песня"), "the song is not on every monitor");
                Check(Children<Button>(narrow).Any(b => b.ToolTip as string == "Песня, Автор"), "a narrow plate beside wide ones does not tell the song");

                Func<double[]> levels = () => all.Select(p => Math.Round(Children<MenuBarModule.VolumeSlider>(p).Single().Value, 2)).ToArray();
                Check(levels().All(v => v == 0.4), "volume: " + string.Join(" ", levels()));
                typeof(PlayerModule).GetMethod("Loud", Fields).Invoke(player, new object[] { 0.7, false }); Check(levels().All(v => v == 0.7), "volume changed on one monitor only: " + string.Join(" ", levels()));
                Press(third, "Выключить звук Яндекс Музыки");
                Check(all.All(p => Children<Button>(p).Count(b => AutomationProperties.GetName(b) == "Включить звук Яндекс Музыки") == 1), "sound switched off on one monitor only");

                var plates = (List<IslandPlate>)typeof(Island).GetField("plates", Fields).GetValue(player); var used = typeof(Island).GetField("used", Fields);
                for (int i = 0; i < 3; i++) { plates[i].Shown = true; plates[i].At = new RECT { Left = 1000 * i, Right = 1000 * i + 336, Bottom = 72 }; }
                Check(player.Stand_(false).At.Left == 0 && !player.Elsewhere_, "window without a press");
                used.SetValue(player, plates[2]); Check(player.Elsewhere_ && player.Stand_(false).At.Left == 0 && player.Stand_(true).At.Left == 2000 && !player.Elsewhere_, "window does not follow the user to another monitor");
                // Pressed without the mouse, as a screen reader does it.
                Children<Button>(wide).First(b => b.ToolTip as string == null || !((string)b.ToolTip).Contains("звук")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(player.Pressed == 1 && used.GetValue(player) == plates[0], "a press without the mouse is taken for another plate"); used.SetValue(player, plates[2]);
                plates[2].Shown = false; Check(player.Stand_(true).At.Left == 0, "window above a plate that is not there"); foreach (var p in plates) p.Shown = false; // they have no windows

                typeof(PlayerModule).GetMethod("Clients", Fields).Invoke(player, new object[] { new ClientPresence() });
                Check(all.All(p => p.Child is Button && AutomationProperties.GetName(p.Child).Contains("не запущена")), "closed on one monitor only");
            }
            finally { ((DockWorker)Get(player, "worker")).Stop(); }
        }
    }
}
#endif
