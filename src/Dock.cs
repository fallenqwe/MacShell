// The Dock: a blurred panel window with a transparent, per-pixel-alpha icon window above it.
// Window scans and icon loading run on one background STA thread; drawing runs only while something moves.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    // GetAsyncKeyState clears the low bit even when checking only for a held button.
    // Each Dock, Launchpad and menu on the UI thread must see short clicks once.
    struct DockButtons
    {
        static int serial;
        int seen; bool down;
        static int Read(int key) { return DockNative.GetAsyncKeyState(key) & 0x8001; }
        public static bool Held() { return Record(Read(1) | Read(2) | Read(4)); }
        internal static bool Record(int state)
        {
            if ((state & 1) != 0) serial++;
            return (state & 0x8000) != 0;
        }
        public bool Poll(bool newOnly = false) { return Since(Held(), newOnly); }
        internal bool Since(bool held, bool newOnly = false)
        {
            bool hit = seen != serial || held && (!newOnly || !down);
            seen = serial; down = held; return hit;
        }
    }

    public partial class DockModule : IModule
    {
        // Sizes in dock units (1 unit = 1 px at 100 % scale).
        const double Icon = 52, Cell = 60, SepCell = 17, PadX = 8, PadTop = 8, PanelH = 72, Margin = 8, Radius = Theme.PanelRadius;
        const double Peak = 1.62, Reach = 150, ReserveExtra = 4, Out = PanelH + Margin + 8; // Out: how far down the Dock goes when it hides
        const double Overflow = (Peak - 1) / 2 * Reach; // how far one end can move out while magnified
        const double BouncePeriod = 0.62, BounceHeight = 30, BounceMax = 8;

        enum Kind { Start, View, Games, Wallpapers, App, Sep, Bin }

        class Item
        {
            public object Token = new object();
            public Kind Kind; public DockPin Pin; public string Key, Name, Exe, Aumid, Args, Icon; // Args, Icon: of a browser profile
            public List<DockWin> Wins = new List<DockWin>();
            public object Of; public int All; public string Tip;  // "dockEach": the Token of the first icon of the same app, null for the first itself; how many windows the app has; what to write above the icon
            public BitmapSource Rest, Big; public bool IconAsked;
            public double X = double.NaN, Target, Grow = 1;     // left edge at rest, eased
            public double Bounce = -1, Land; public int BounceWins;
            public void Jump(double now, bool once)
            {
                Bounce = now; BounceWins = All;
                Land = now + (once ? 1 : Math.Ceiling(BounceMax / BouncePeriod)) * BouncePeriod;
            }
            public void FinishJump(double now)
            {
                // Stop at the next landing, even when the rendering thread misses that exact frame.
                if (Bounce >= 0) Land = Math.Min(Land, Bounce + Math.Max(1, Math.Ceiling((now - Bounce) / BouncePeriod)) * BouncePeriod);
            }
            public double L, R, Top, Press;                      // last drawn cell
            public MacLine Label; public string LabelFor;
            public StreamGeometry Bubble; public double Arrow;
            public string Count; public bool Attention;         // unread count from a window title; the app asked for attention
            public double Width { get { return (Kind == Kind.Sep ? SepCell : Cell) * Grow; } }
        }

        readonly Item start = new Item { Kind = Kind.Start, Name = "Launchpad" };
        readonly Item overview = new Item { Kind = Kind.View, Name = "Все окна" };
        readonly Item games = new Item { Kind = Kind.Games, Name = "Игровая библиотека" };
        readonly Item wallpapers = new Item { Kind = Kind.Wallpapers, Name = "Wallpaper Engine" };
        ShelfWindow shelf;
        readonly Item sep = new Item { Kind = Kind.Sep }, mid = new Item { Kind = Kind.Sep }; // mid: between the programs that stay and those that are only open, as on a Mac
        readonly Item bin = new Item { Kind = Kind.Bin, Name = "Корзина" };
        readonly List<Item> apps = new List<Item>();            // pinned first, then running
        BitmapSource[] binEmpty, binFull; bool binHasFiles, binLate;

        DockWorker worker; Dispatcher ui; bool stopped, visible, loaded, ready, asked;
        MonitorInfo mon; AppBar bar; DockBack back; Window win; IntPtr hwnd; DockView view;
        DockGlass glass; double unitPx = 1, winW, winH = 152, size = 1; int winPxW, iconPx; RECT granted; // size: the user's choice, 1 = 100 %
        uint shellHook; DispatcherTimer scanTimer, binTimer, hoverTimer, placeTimer, noticeTimer, iconTimer; uint binNotify;
        bool called, calledFrom; int calledAt; DispatcherTimer callTimer; // calledFrom: the mouse was on the Dock
        bool hide, shown = true, watching; double away; int edge, leftAt;       // hiding: away is 0 in place, 1 below the screen
        bool sizing; double sizeFrom; int sizeY;                                // the separator is being dragged

        // Animation state
        bool running; TimeSpan? lastFrame; double startedAt, amp, ampTarget, mouse, panelL, panelR; bool over;
        double ampVelocity, awayVelocity;
        internal const double ZoomRate = 42, SlideRate = 34;
        readonly Stopwatch clock = Stopwatch.StartNew();
        Item hovered, pressed, dropOn; Point pressAt; bool dragging; double dragX; List<DockWin> pending; string notice;
        DockMenu menu; bool swallowClick;

        // ---------------------------------------------------------------- for the other modules, UI thread only
        static DockModule current;
        // The icon that window h belongs to, at rest, in physical pixels. False when there is none or the Dock is hidden.
        public static bool IconRect(IntPtr h, out RECT r)
        {
            r = new RECT(); var d = ForWindow(h); if (d == null || d.stopped || !d.visible || !d.loaded) return false;
            var i = d.apps.FirstOrDefault(a => a.Wins.Any(w => w.Handle == h)); RECT b;
            if (i == null || !Native.GetWindowRect(d.hwnd, out b)) return false;
            double s = Icon * d.unitPx, cx = b.Left + (d.winW / 2 + i.Target + Cell / 2) * d.unitPx, floor = b.Bottom - (Margin + PanelH - PadTop - Icon) * d.unitPx;
            if (!d.shown) { r.Left = (int)Math.Round(cx - s / 2); r.Right = r.Left + (int)Math.Round(s); r.Bottom = b.Bottom; r.Top = b.Bottom - 8; return true; } // the edge below which it hides
            r.Left = (int)Math.Round(cx - s / 2); r.Right = r.Left + (int)Math.Round(s); r.Bottom = (int)Math.Round(floor); r.Top = r.Bottom - (int)Math.Round(s); return true;
        }
        // Loaded and showing its icons.
        public static bool Ready { get { return current != null && current.ready; } }
        // The room at the screen edge has changed.
        public static void Replace() { current?.SyncScreens(); }
        // The menu of the Windows key brings the Dock along on its monitor: out of hiding, and over a full-screen program.
        public static DockModule Call(MonitorInfo m, IntPtr game = default(IntPtr))
        {
            var d = OnScreen(m); if (d == null) return null;
            d.stay = game == IntPtr.Zero ? null : new Lingering(game); d.flyout = false;
            d.called = true; d.peek = false; d.Cover(false); d.callTimer.Stop(); d.SetVisible(true); if (d.hide) d.Show(true);
            return d;
        }
        // The Dock without the menu, over a full-screen program that stays in front. The same key sends it away, and so does a press anywhere else.
        bool peek; IntPtr below; Veil veil;
        public static bool Peek(MonitorInfo m)
        {
            var d = OnScreen(m); if (d == null) return false;
            if (d.peek) { d.Unpeek(false); return true; }
            d.below = Native.GetForegroundWindow();
            Call(m); d.peek = true; d.Pressing(); d.callTimer.Start();
            try { d.Cover(true); }
            catch (Exception e) { d.Unpeek(false); Log.Error("game pointer", e); return false; }
            return true;
        }
        DockButtons buttons;
        bool Pressing() { return buttons.Poll(); }
        void Unpeek(bool allowClick)
        {
            peek = false; below = IntPtr.Zero; Cover(false);
            if (allowClick) LeaveCalled();
            else EndCall();
        }
        // The arrow over the game while its Dock is out (Veil.cs).
        void Cover(bool on)
        {
            if (!on) { if (veil != null) veil.Hide(); return; }
            if (win == null || back == null || below == IntPtr.Zero) return;
            if (veil == null) veil = new Veil(Outside);
            veil.Show(back.Handle, mon.Bounds);
        }
        // A press beside the Dock is not one in the game. A window or a menu of ours that has the focus gives it back.
        void Outside()
        {
            var front = Native.GetForegroundWindow(); uint pid;
            Native.GetWindowThreadProcessId(front, out pid);
            if (peek && front != below && pid == GapsNative.GetCurrentProcessId() && !IslandWindow.BackToGame() &&
                Native.IsWindowVisible(below) && !Native.IsIconic(below)) { Shell.Claim(); Native.SetForegroundWindow(below); }
            if (peek) Unpeek(false); else Cover(false);
        }
        internal static bool Stays(bool pressed, bool near, bool same, bool ours) { return ours || same && (!pressed || near); }
        void Peeking()
        {
            if (!Native.IsWindowVisible(below) || Native.IsIconic(below) || !Shell.IsFullscreen(mon))
            { Unpeek(false); return; }
            POINT p; Native.GetCursorPos(out p); IntPtr f = Native.GetForegroundWindow(); uint pid; Native.GetWindowThreadProcessId(f, out pid);
            if (!Stays(Pressing(), Near(p) || Island.Captured(this) || IslandWindow.Holds(mon, p), f == below || f == IntPtr.Zero, pid == GapsNative.GetCurrentProcessId()))
                Unpeek(menu != null || Island.Busy(this)); // only a menu still needs to receive the release
        }
        // Where this Dock is now, for the islands beside it (Widgets.cs). Pixels; Down: how far it has slid out of sight; RestLeft, RestRight: not magnified.
        public class Place_ { public bool Visible; public double Left, Right, RestLeft, RestRight, Down, Unit = 1; public int Bottom; public MonitorInfo Monitor; }
        public static event Action Moved;                          // also when one has gone
        internal Place_ Here
        {
            get
            {
                if (stopped || mon == null || winPxW == 0) return new Place_(); double c = winX + winW / 2 * unitPx, u = unitPx;
                return new Place_ { Visible = visible && ready && away < 1, Left = c + Map(panelL) * u, Right = c + Map(panelR) * u, RestLeft = c + (start.Target - PadX) * u, RestRight = c + (bin.Target + Cell + PadX) * u, Down = away * Out * u, Unit = u, Bottom = winBottom, Monitor = mon };
            }
        }
        Place_ previous;
        void Tell()
        {
            if (Moved == null || owner != null && !Features.Active("widgetsAll")) return;
            var p = Here;
            if (previous != null && previous.Visible == p.Visible && previous.Monitor == p.Monitor && previous.Unit == p.Unit &&
                previous.Bottom == p.Bottom && previous.RestLeft == p.RestLeft && previous.RestRight == p.RestRight &&
                Math.Round(previous.Left) == Math.Round(p.Left) && Math.Round(previous.Right) == Math.Round(p.Right) &&
                Math.Round(previous.Down) == Math.Round(p.Down)) return;
            previous = p;
            try { Moved(); } catch (Exception e) { Log.Error("islands", e); }
        }
        int winX, winBottom;
        // How much of the monitor, from its lower edge, the Dock covers when it shows. In physical pixels.
        public static int Room(MonitorInfo m) { var d = OnScreen(m); return d == null ? 0 : (int)Math.Ceiling((PanelH + Margin) * d.unitPx); }

        // ---------------------------------------------------------------- start and stop
        public void Start()
        {
            current = this;
            ui = Dispatcher.CurrentDispatcher;
            worker = new DockWorker();
            StartPanel(Primary());
            Shell.WindowsChanged += QueueScan; Shell.DisplaysChanged += SyncScreens;
            Shell.ExplorerRestarted += OnExplorer;
            Features.Changed += OnFeatures;
            RegisterBin();
            shellHook = Native.RegisterWindowMessage("SHELLHOOK"); DockNative.RegisterShellHookWindow(back.Handle);
            LoadApps();
            ShelfWindow.PrepareGames(Features.Active("games")); Pairs.Start();
        }

        void StartPanel(MonitorInfo display)
        {
            mon = display;
            back = new DockBack(mon, BackMessage);
            DockNative.SetLayeredWindowAttributes(back.Handle, 0, 255, 2);
            glass = DockGlass.Create(back.Handle);

            view = new DockView();
            win = new Window
            {
                Title = "Dock", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, AllowDrop = true, Content = view, Width = 10, Height = 10
            };
            var h = new WindowInteropHelper(win) { Owner = back.Handle };
            hwnd = h.EnsureHandle();
            Native.MakeOverlay(hwnd, false);
            HwndSource.FromHwnd(hwnd).AddHook(NoActivate);
            win.MouseMove += OnMove; win.MouseLeave += delegate { if (!dragging) Leave(); };
            win.PreviewMouseDown += OnDown; win.PreviewMouseUp += OnUp; win.LostMouseCapture += delegate { if (dragging) EndDrag(); if (sizing) EndSizing(); };
            win.DragEnter += OnDrag; win.DragOver += OnDrag; win.DragLeave += delegate { SetDrop(null); Carry(null); NoPinHere(); }; win.Drop += OnDrop;

            scanTimer = Timer(350, delegate { scanTimer.Stop(); Scan(); });
            binTimer = Timer(500, delegate { binTimer.Stop(); CheckBin(); if (binLate) { binLate = false; binTimer.Interval = TimeSpan.FromSeconds(4); binTimer.Start(); } else binTimer.Interval = TimeSpan.FromMilliseconds(500); });
            hoverTimer = Timer(250, CheckHover);
            placeTimer = Timer(1500, delegate { placeTimer.Stop(); Place(); });
            callTimer = Timer(50, Uncall);
            noticeTimer = Timer(3000, delegate { noticeTimer.Stop(); notice = null; Kick(); });

            iconTimer = Timer(200, delegate { iconTimer.Stop(); ReloadIcons(); });

            bar = new AppBar(back.Handle, AppBar.Bottom); size = Features.Config.DockSize / 100.0; hide = Features.Active("hide"); if (hide) { shown = false; away = 1; }
            Relayout(); PlaceOn(mon); SetVisible(!Covered());

            Shell.ForegroundChanged += OnForeground; Shell.FullscreenChanged += OnFullscreen;
            launchpad = Features.Active("start"); start.Name = launchpad ? "Launchpad" : "Пуск"; macIcons = Features.Active("icons");
        }

        void LoadApps()
        {
            int rest = iconPx, big = (int)Math.Round(rest * Peak);
            worker.Post(delegate
            {
                var s = launchpad ? DockIcons.Launchpad(rest, big) : DockIcons.StartButton(rest, big); var o = DockIcons.Overview(rest, big);
                var gamesIcon = ShelfArt.Icon(false, rest, big); var wallsIcon = ShelfArt.Icon(true, rest, big);
                var e = DockIcons.Stock(31, rest, big); var f = DockIcons.Stock(32, rest, big);
                var pins = DockPins.Load(); bool full = DockShell.BinHasFiles();
                Post(delegate
                {
                    start.Rest = s[0]; start.Big = s[1]; overview.Rest = o[0]; overview.Big = o[1]; SetShelfIcons(gamesIcon, wallsIcon); binEmpty = e; binFull = f; binHasFiles = full; SetBinIcon();
                    foreach (var p in pins) apps.Add(NewItem(p));
                    loaded = true; Relayout(); Scan();
                    if (Features.Active("dockAll")) SyncScreens();
                });
            });
        }

        public void Stop()
        {
            if (stopped) return; stopped = true; Interlocked.Increment(ref orders); if (current == this) current = null; Look(false);
            foreach (var d in mirrors) d.Stop();
            mirrors.Clear();
            Try(delegate { if (Moved != null) Moved(); }); // the islands beside it go too
            if (walk != null) Try(EndWalk);
            Shell.WindowsChanged -= QueueScan; Shell.ForegroundChanged -= OnForeground; Shell.DisplaysChanged -= SyncScreens;
            Shell.ExplorerRestarted -= OnExplorer; Shell.FullscreenChanged -= OnFullscreen;
            Features.Changed -= OnFeatures;
            foreach (var t in new[] { scanTimer, binTimer, hoverTimer, placeTimer, noticeTimer, iconTimer, callTimer, carryTimer, progressTimer, walkTimer }) if (t != null) t.Stop();
            Rest();
            // Each step on its own: a failure must not leave a window or reserved space behind.
            Try(delegate { if (shelf != null) { shelf.Dispose(); shelf = null; } });
            Try(delegate { if (tilesTimer != null) tilesTimer.Stop(); if (tiles != null) tiles.Dispose(); tiles = null; });
            Try(delegate { if (menu != null) menu.Dismiss(); });
            Try(delegate { if (binNotify != 0) DockNative.SHChangeNotifyDeregister(binNotify); if (shellHook != 0 && back != null) DockNative.DeregisterShellHookWindow(back.Handle); });
            Try(delegate { if (bar != null) bar.Release(); });
            Try(delegate { if (win != null) win.Close(); });
            Try(delegate { if (glass != null) glass.Dispose(); });
            Try(delegate { if (back != null) back.DestroyHandle(); });
            Try(delegate { if (veil != null) veil.DestroyHandle(); });
            if (owner == null)
            {
                ShelfWindow.PrepareGames(false); Pairs.Stop();
                Try(delegate { if (worker != null) worker.Stop(); }); Try(DockPins.Flush);
            }
        }
        static void Try(Action a) { try { a(); } catch (Exception e) { Log.Error("dock stop", e); } }

        bool launchpad, macIcons;
        void ApplySettings()
        {
            bool l = Features.Active("start"), m = Features.Active("icons"); if (stopped) return;
            if (peek && !Features.Active("winDock")) Unpeek(false);
            if (l != launchpad || m != macIcons) { launchpad = l; macIcons = m; start.Name = l ? "Launchpad" : "Пуск"; ReloadIcons(); }
            if (hovered == overview || hovered == games || hovered == wallpapers) hovered = null;
            if (shelf != null && (shelf.Light != Theme.Light || !Features.Active(shelf.Wallpapers ? "wallpapers" : "games")))
            { shelf.Dispose(); shelf = null; }
            bool h = Features.Active("hide"); double z = Features.Config.DockSize / 100.0;
            if (h != hide && Features.Config.On("dock")) { hide = h; if (!sizing) size = z; // while the Dock itself is being switched off it stays as it is
                Show(!h); Look(h && visible); if (h) leftAt = Environment.TickCount; Place(); return; }
            if (z != size && !sizing) Resize(z); else Relayout();
        }
        // The new size shows at once; the room for the windows follows when the size has stayed the same for a moment.
        void Resize(double z) { size = z; winPxW = 0; Relayout(); placeTimer.Stop(); placeTimer.Interval = TimeSpan.FromMilliseconds(350); placeTimer.Start(); }

        // ---------------------------------------------------------------- hiding
        void Look(bool on) { if (on == watching) return; watching = on; edge = 0; if (on) Pointer.Moved += OnPointer; else Pointer.Moved -= OnPointer; }
        void Show(bool on)
        {
            if (shown == on) return;
            shown = on; leftAt = Environment.TickCount; edge = 0;
            if (!on) Leave();
            else if (away == 1) SettleLayout();
            Kick();
        }
        // App changes that finished out of sight must not replay when the Dock returns.
        void SettleLayout()
        {
            foreach (var i in cells) { i.X = i.Target; i.Grow = 1; i.Press = 0; }
            panelL = start.Target - PadX; panelR = bin.Target + Cell + PadX;
        }
        // Twenty times a second while hiding is on. Works while a file is dragged, too.
        void OnPointer(POINT p)
        {
            if (stopped || !visible) return; int bottom = mon.Bounds.Bottom, now = Environment.TickCount;
            if (!shown)
            {
                int side = (int)(48 * mon.Scale); bool at = !Taskbar.Peeking && p.Y >= bottom - 1 && p.Y < bottom && p.X >= mon.Bounds.Left + side && p.X < mon.Bounds.Right - side; // the corners have their own meaning
                edge = at ? edge + 1 : 0; if (edge >= 2 || Kept()) Show(true); return;
            }
            if (Near(p) || Kept() || Island.Captured(this) || IslandWindow.Holds(mon, p)) leftAt = now; else if (unchecked(now - leftAt) > 400) Show(false);
        }
        bool Near(POINT p)
        {
            if (Island.Under(this, p) || (Tiled && tiles.Holds(p))) return true;
            RECT r; Native.GetWindowRect(hwnd, out r); double c = r.Left + winW / 2 * unitPx, pad = 24 * mon.Scale;
            return p.X >= c + Map(panelL) * unitPx - pad && p.X < c + Map(panelR) * unitPx + pad && p.Y < mon.Bounds.Bottom && p.Y >= r.Bottom - (Margin + PanelH + (over ? 30 : 6)) * unitPx;
        }
        // The Launchpad goes at the first press on an island, and the game is in front again. The Dock stays while the mouse is on it: one presses
        // "next" more than once. A press anywhere else ends that at once, and so does a mouse left lying there.
        internal sealed class Lingering
        {
            internal const int Off = 1500, Idle = 8000;
            internal readonly IntPtr Game;
            int seen, touched;
            public bool Started { get; private set; }
            public bool Ended { get; private set; }
            public Lingering(IntPtr game) { Game = game; }
            public void Press(int now) { Started = true; seen = touched = now; }
            public void LeaveLaunchpad(int now) { if (Started && !Ended) seen = touched = now; }
            public void End() { Ended = true; }
            public bool Keep(int now, bool near, bool pressed, bool moved, bool captured)
            {
                if (!Started || Ended) return false;
                if (captured || near) { seen = now; if (captured || pressed || moved) touched = now; }
                if (pressed && !near && !captured || unchecked(now - seen) >= Off || unchecked(now - touched) >= Idle) End();
                return !Ended;
            }
        }
        Lingering stay; POINT stayAt; bool flyout;
        internal void IslandPressed()
        {
            if (stay == null || stay.Ended || flyout) return;
            stay.Press(Environment.TickCount); Native.GetCursorPos(out stayAt); Pressing();
        }
        // Record the hand-off even when a window opens and closes between two timer ticks.
        internal static void WindowOpened(MonitorInfo m)
        {
            var d = OnScreen(m); if (d == null || !d.peek && d.stay == null) return;
            d.flyout = true; d.Pressing();
        }
        bool OverGame { get { return !stopped && (peek || flyout || stay?.Started == true); } }
        internal static bool ReturnToGame()
        {
            var root = current; if (root == null || root.stopped) return false;
            var d = root.OverGame ? root : root.mirrors.FirstOrDefault(q => q.OverGame);
            if (d == null) return false;
            IslandWindow.BackToGame();
            if (d.peek) d.Unpeek(false); else d.EndCall();
            return true;
        }
        bool Lingers()
        {
            if (stay.Ended) return false;
            POINT p; Native.GetCursorPos(out p); bool moved = p.X != stayAt.X || p.Y != stayAt.Y; stayAt = p;
            bool hit = Pressing(), near = Near(p);
            if (hit && near && DockNative.WindowFromPoint(p) == stay.Game) near = false; // gaps count for hover only
            return stay.Keep(Environment.TickCount, near, hit, moved, Island.Captured(this));
        }
        // The menu has closed. When that was a click on the Dock, the click still has to arrive.
        void Uncall()
        {
            if (stopped || !called) { callTimer.Stop(); return; }
            if (walk != null) return;
            if (flyout)
            {
                // Using covers the brief return to the game while Front is retrying.
                POINT p;
                bool gameClick = stay != null && buttons.Poll(newOnly: true) && !Island.Captured(this) &&
                    Native.GetCursorPos(out p) && DockNative.WindowFromPoint(p) == stay.Game;
                if (!gameClick && (shelf?.Using == true || Island.UsingWindow(this))) return;
                shelf?.Close();
                if (peek) Unpeek(false); else EndCall();
                return;
            }
            if (peek) { Peeking(); return; }
            if (shelf?.Using == true || Island.UsingWindow(this)) return;
            if (stay?.Started == true)
            {
                if (Lingers()) return;
            }
            else if (Island.Recent(this) || calledFrom && (unchecked(Environment.TickCount - calledAt) < 700 || DockButtons.Held())) return;
            if (Tiled || Island.Busy(this) || dragging || sizing || menu != null || notice != null) return;
            EndCall();
        }
        void EndCall()
        {
            callTimer.Stop(); called = calledFrom = flyout = false; stay = null;
            SetVisible(!Covered()); if (hide && !visible) { shown = false; away = 1; edge = 0; } // else it would come out when the game ends
        }
        bool Kept() { return walk != null || called || Tiled || Island.Busy(this) || dragging || sizing || menu != null || notice != null || MissionModule.IsOpen; }

        static DispatcherTimer Timer(int ms, Action a) { var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += delegate { a(); }; return t; }
        void Post(Action a) { ui.BeginInvoke(new Action(delegate { if (!stopped) a(); })); }
        static MonitorInfo Primary() { var all = MonitorInfo.All(); return all.FirstOrDefault(m => m.Primary) ?? all.FirstOrDefault() ?? new MonitorInfo { Bounds = new RECT { Right = 1920, Bottom = 1080 }, Primary = true, Device = "", Scale = 1 }; } // none while displays switch; DisplaysChanged follows

        // ---------------------------------------------------------------- placement
        void Place()
        {
            if (stopped) return;
            var display = MonitorInfo.All().FirstOrDefault(m => m.Device == mon.Device);
            if (display != null) PlaceOn(display);
        }
        void PlaceOn(MonitorInfo display)
        {
            if (peek && !mon.Same(display)) Unpeek(false);
            mon = display;
            GapsModule.ForDock(mon);
            int px = Reservation(mon, hide, size, AppBar.Gap);
            if (px > 0) granted = bar.Reserve(mon, px);
            else { bar.Release(); granted = mon.Bounds; }
            winPxW = 0; Relayout(); SetVisible(!Covered());
        }
        // Sizes both windows for the current number of icons. Grows in steps, so it rarely moves.
        internal Island.Layout Widgets { get; private set; }
        bool HasWidgets { get { return owner == null || Features.Active("widgetsAll"); } }
        internal void AlignWidgets() { if (!stopped && cells.Count != 0 && granted.Width > 0) Relayout(); }
        void Fit(double restW)
        {
            if (granted.Width == 0) return;
            double compact = HasWidgets && Features.Config.CenterPanel ? Island.Minimum : 0;
            double room = (mon.Bounds.Width - 16 * mon.Scale) / (restW + 2 * Overflow + compact), unit = Math.Min(mon.Scale * size, room);
            int px = Math.Max(16, (int)(Icon * unit + (unit < room ? 0.5 : 0))); unit = px / Icon; // whole pixels: icons at rest are drawn as they are, not scaled
            int space = (int)Math.Floor(mon.Bounds.Width - (restW + 2 * Overflow) * unit - 8 * mon.Scale);
            Widgets = HasWidgets ? Island.Measure(space, unit) : null;
            // Keep the transparent drawing window centred. All hit tests, icons,
            // menus and animations use the same translated cell targets.
            int shift = Math.Abs(Widgets?.Shift ?? 0);
            int need = (int)Math.Ceiling(((restW + 2 * Overflow) * unit + 2 * shift + 260 * mon.Scale) / 400) * 400;
            int w = Math.Min(mon.Bounds.Width, Math.Max(need, winPxW)) & ~1;
            if (w == winPxW && unit == unitPx) return;
            // Reserve vertical room for the tooltip above a magnified icon at the top of its jump.
            winPxW = w; unitPx = unit; winW = w / unitPx; winH = PanelH + Margin + 26 + BounceHeight + 48 * LabelZoom;
            if (px != iconPx) { bool first = iconPx == 0; iconPx = px; if (!first && loaded) { iconTimer.Stop(); iconTimer.Start(); } }
            int x = mon.Bounds.Left + (mon.Bounds.Width - w) / 2, hh = (int)Math.Ceiling(winH * unitPx), ph = (int)Math.Round((PanelH + Margin) * unitPx);
            CloseTiles();
            // A hidden taskbar may still hold its strip; the Dock belongs at the screen edge then.
            int bottom = Native.IsWindowVisible(Native.TrayWindow()) ? granted.Bottom : mon.Bounds.Bottom;
            winX = x; winBottom = bottom;
            Native.SetWindowPos(back.Handle, Native.HWND_TOPMOST, x, bottom - ph, w, ph, Native.SWP_NOACTIVATE); // down to the edge, because it slides there
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, bottom - hh, w, hh, Native.SWP_NOACTIVATE);
            double k = HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11;
            view.SetScale(unitPx / k);
        }
        double LabelZoom { get { return mon.Scale / unitPx; } }     // the names stay as large as the other text on this monitor
        double Snap(double v) { return Math.Round(v * unitPx) / unitPx; } // to whole pixels
        void SetVisible(bool v)
        {
            if (v == visible) return; visible = v; Look(v && hide);
            if (v)
            {
                // A fullscreen overlay can disappear before its last hide frame. Clear both
                // the icon layer and the glass before showing their windows again.
                if (!shown && away == 1) { SettleLayout(); Draw(clock.Elapsed.TotalSeconds); }
                Native.ShowWindow(back.Handle, Native.SW_SHOWNA); win.Show();
                Native.SetWindowPos(back.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
                Kick();
            }
            else
            {
                if (menu != null) menu.Dismiss(); CloseTiles();
                Leave(); amp = ampVelocity = awayVelocity = 0; Rest(); win.Hide(); Native.ShowWindow(back.Handle, Native.SW_HIDE);
            }
            Tell();
        }
        void OnFullscreen()
        {
            if (stopped) return;
            if (peek && !Shell.IsFullscreen(mon)) Unpeek(false);
            if (stay != null && !Shell.IsFullscreen(mon)) stay.End();
            SetVisible(!Covered());
        }
        bool Covered() { return !called && Shell.IsFullscreen(mon); }
        void OnExplorer() { if (stopped) return; bar.Forget(); foreach (var d in mirrors) d.bar.Forget(); SyncScreens(); RegisterBin(); }

        void BackMessage(int msg, IntPtr w, IntPtr l)
        {
            if (stopped || granted.Width == 0) return; // still starting
            if (msg == 0x8000 + 77 && w.ToInt64() == 1) { if (!placeTimer.IsEnabled) { placeTimer.Interval = TimeSpan.FromSeconds(1.5); placeTimer.Start(); } } // ABN_POSCHANGED
            else if (shellHook != 0 && msg == (int)shellHook) { if (w.ToInt64() == 0x8006) OnFlash(l); } // HSHELL_FLASH
            else if (msg == 0x8000 + 78) { binLate = true; binTimer.Stop(); binTimer.Interval = TimeSpan.FromMilliseconds(500); binTimer.Start(); } // and once more later: a large bin is still being emptied
        }
        IntPtr NoActivate(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x21) { handled = true; return new IntPtr(3); } // WM_MOUSEACTIVATE: MA_NOACTIVATE
            return IntPtr.Zero;
        }

        // ---------------------------------------------------------------- items
        Item NewItem(DockPin p) { return new Item { Kind = Kind.App, Pin = p, Name = p.Name, Exe = p.Target, Aumid = p.Aumid, Key = "pin" }; }
        readonly List<Item> cells = new List<Item>();

        void Relayout()
        {
            cells.Clear(); cells.Add(start); if (Features.Active("mission")) cells.Add(overview);
            if (Features.Active("games")) cells.Add(games);
            if (Features.Active("wallpapers")) cells.Add(wallpapers);
            cells.AddRange(apps); int kept = apps.Count(i => First(i).Pin != null) + (dragging && pulled ? 1 : 0); bool loose = dragging && pressed != null && First(pressed).Pin == null;
            if (kept > 0 && (kept < apps.Count || loose)) cells.Insert(cells.Count - apps.Count + kept, mid); else { mid.L = mid.R = 0; mid.X = double.NaN; }
            cells.Add(sep); cells.Add(bin); double w = cells.Sum(i => i.Kind == Kind.Sep ? SepCell : Cell);
            Fit(w + 2 * PadX);
            double x = ((Widgets?.Shift ?? 0) - Math.Floor(w * unitPx / 2)) / unitPx;
            foreach (var i in cells)
            {
                i.Target = x; if (double.IsNaN(i.X)) i.X = x;
                x += i.Kind == Kind.Sep ? SepCell : Cell;
            }
            Kick();
        }

        void QueueScan() { if (owner != null) { owner.QueueScan(); return; } if (!scanTimer.IsEnabled) scanTimer.Start(); }
        bool scanning, scanAgain;
        void Scan()
        {
            if (!loaded) return; if (scanning) { scanAgain = true; return; } scanning = true;
            worker.Post(delegate
            {
                List<DockWin> l = null;
                try { l = DockShell.Scan(); }
                finally { Post(delegate { scanning = false; if (scanAgain) { scanAgain = false; QueueScan(); } if (l != null) Apply(l); }); }
            });
        }
        void OnForeground()
        {
            if (stopped) return;
            if (stay != null && Shell.Behind != stay.Game) stay.End();
            SetVisible(!Covered()); IntPtr front = Native.GetAncestor(Shell.Foreground, 3);
            foreach (var i in apps)
            {
                int n = i.Wins.FindIndex(x => x.Handle == Shell.Foreground);
                if (n > 0) { var w = i.Wins[n]; i.Wins.RemoveAt(n); i.Wins.Insert(0, w); }
                if (i.Attention && (n >= 0 || i.Wins.Any(x => x.Handle == front))) { i.Attention = false; Kick(); }
            }
        }

        // A window flashes: one bounce and a red mark until the user goes there.
        void OnFlash(IntPtr h)
        {
            foreach (var d in mirrors) d.OnFlash(h);
            h = Native.GetAncestor(h, 3); if (h == Native.GetAncestor(Native.GetForegroundWindow(), 3)) return;
            var i = apps.FirstOrDefault(a => a.Wins.Any(w => w.Handle == h)); if (i == null || i.Attention) return;
            i.Attention = true; if (i.Bounce < 0) i.Jump(clock.Elapsed.TotalSeconds, true);
            Kick();
        }
        // Messengers put the unread count in the title: "(3) Chat", or "Telegram (3)". Only known ones: "(2) report.docx - Word" is a file name.
        static readonly HashSet<string> Messengers = new HashSet<string> { "telegram", "discord", "discordptb", "discordcanary", "slack", "whatsapp", "whatsapp.root", "viber", "pachca", "ms-teams", "teams", "signal", "skype", "vk", "vk messenger", "element", "mattermost", "thunderbird", "olk", "kakaotalk", "line", "wechat", "qq", "max", "yandexmessenger" };
        static string UnreadIn(Item i)
        {
            string exe = i.Exe == null ? "" : Path.GetFileNameWithoutExtension(i.Exe).ToLowerInvariant();
            if (!Messengers.Contains(exe) && !(i.Aumid ?? "").Contains("_crx_")) return null;
            foreach (var w in i.Wins)
            {
                string t = w.Title ?? "", n; var m = Regex.Match(t, @"^\((\d{1,5}\+?)\)(\s|$)");
                if (m.Success) n = m.Groups[1].Value;
                else { m = Regex.Match(t, @"^(.+) \((\d{1,5}\+?)\)$"); if (!m.Success || !Same(m.Groups[1].Value, i.Name)) continue; n = m.Groups[2].Value; }
                if (n != "0") return n.Length > 3 ? "999+" : n;
            }
            return null;
        }

        void Apply(List<DockWin> list)
        {
            var drag = dragging ? this : mirrors.FirstOrDefault(d => d.dragging);
            if (drag != null) { drag.pending = list; return; }
            bool changed = false, each = Features.Active("dockEach"); var before = apps.ToDictionary(i => i, i => i.Wins); var order = new Dictionary<IntPtr, int>(); int slot = 0;
            foreach (var i in apps) { for (int n = 0; n < i.Wins.Count; n++) order[i.Wins[n].Handle] = each ? slot++ : n; i.Wins = new List<DockWin>(); }
            foreach (var w in list)
            {
                Item hit = apps.FirstOrDefault(i => i.Pin != null && Same(i.Pin.Aumid, w.Aumid) && SameProfile(i.Pin, w)) ?? apps.FirstOrDefault(i => i.Pin != null && Match(i.Pin, w));
                if (hit == null)
                {
                    string key = w.Key;
                    hit = apps.FirstOrDefault(i => i.Pin == null && i.Of == null && i.Key == key);
                    if (hit == null)
                    {
                        hit = new Item { Kind = Kind.App, Key = key, Name = w.Name, Exe = w.Exe, Aumid = w.Aumid, Args = w.Args, Icon = w.Icon, Grow = 0 };
                        apps.Add(hit); changed = true;
                    }
                }
                hit.Wins.Add(w); StartNew.Ran(w.Exe, w.Aumid);
            }
            foreach (var i in apps)
            {
                // Keep the most-recently-used order; new windows go first. With an icon for each window nothing changes its place, new ones go last.
                i.Wins = i.Wins.OrderBy(w => { int n; return order.TryGetValue(w.Handle, out n) ? n : each ? int.MaxValue : -1; }).ToList(); i.All = i.Wins.Count; i.Tip = i.Name;
                if (i.Of != null) continue;
                List<DockWin> was; int old = before.TryGetValue(i, out was) ? was.Count : 0;
                if ((old == 0) != (i.Wins.Count == 0)) changed = true;
                if (i.Bounce >= 0 && i.All > i.BounceWins) i.FinishJump(clock.Elapsed.TotalSeconds);
            }
            if (each) changed |= Spread(before);
            // Another window under the same icon changes its dots and may carry its own progress or badge.
            if (!changed && apps.Any(i => WindowsChanged(before[i], i.Wins, each && (i == hovered || i == walk || i == dropOn)))) Kick();
            if (apps.RemoveAll(i => i.Pin == null && i.Wins.Count == 0) > 0) changed = true;
            foreach (var i in apps) if (!i.IconAsked) AskIcon(i);
            IntPtr front = Native.GetAncestor(Native.GetForegroundWindow(), 3); // GA_ROOTOWNER: a dialog counts as its app
            foreach (var i in apps)
            {
                string n = UnreadIn(i); if (n != i.Count) { if (n == null) i.Attention = false; i.Count = n; Kick(); } // read elsewhere, for example on the phone
                if (i.Attention && (i.Wins.Count == 0 || i.Wins.Any(w => w.Handle == front))) { i.Attention = false; Kick(); }
            }
            MarkReady();
            foreach (var d in mirrors) d.CopyItems(this, changed);
            if (changed) { if (hovered != null && hovered.Kind == Kind.App && !apps.Contains(hovered)) hovered = null; Relayout(); WidgetClients.ProgramsChanged(); }
            RefreshTiles(); foreach (var d in mirrors) d.RefreshTiles();
        }

        static bool WindowsChanged(List<DockWin> was, List<DockWin> now, bool title)
        {
            if (was.Count != now.Count) return true;
            for (int n = 0; n < now.Count; n++) if (was[n].Handle != now[n].Handle || (title && was[n].Title != now[n].Title)) return true;
            return false;
        }
        // An icon for each window, as in the taskbar of Windows when it does not combine them. The first icon of an app keeps the pin, the others stand behind it.
        bool Spread(Dictionary<Item, List<DockWin>> before)
        {
            bool changed = false;
            foreach (var first in apps.Where(i => i.Of == null && i.Wins.Count > 1).ToList())
            {
                var l = first.Wins; first.Wins = new List<DockWin> { l[0] }; first.Tip = l[0].Title; int at = apps.IndexOf(first);
                for (int n = 1; n < l.Count; n++)
                {
                    var w = l[n]; var i = apps.FirstOrDefault(a => a.Of == first.Token && before.ContainsKey(a) && before[a].Count > 0 && before[a][0].Handle == w.Handle);
                    if (i == null) { i = new Item { Kind = Kind.App, Of = first.Token, Grow = 0, Rest = first.Rest, Big = first.Big, IconAsked = first.Rest != null }; changed = true; } else apps.Remove(i);
                    i.Key = "of"; i.Name = first.Name; i.Exe = w.Exe; i.Aumid = w.Aumid; i.Args = w.Args; i.Icon = w.Icon; i.Wins = new List<DockWin> { w }; i.All = 1; i.Tip = w.Title; at = apps.IndexOf(first); apps.Insert(at + n, i);
                }
            }
            return changed;
        }
        Item First(Item i) { return i.Of == null ? i : apps.FirstOrDefault(a => a.Token == i.Of) ?? i; }

        static bool Same(string a, string b) { return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        // A shortcut may have only the generic browser ID and a profile switch.
        static string ProfileDirectory(string args)
        {
            if (args == null || args.IndexOf("--profile-directory", StringComparison.OrdinalIgnoreCase) < 0) return null;
            var m = Regex.Match(args, "(?:^|\\s)(?:\"--profile-directory=([^\"]+)\"|--profile-directory(?:=|\\s+)(?:\"([^\"]+)\"|(\\S+)))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            return m.Success ? m.Groups[1].Value + m.Groups[2].Value + m.Groups[3].Value : null;
        }
        static bool SameProfile(DockPin p, DockWin w)
        {
            bool pin = Profile(p.Aumid), window = Profile(w.Aumid);
            if (pin && window) return Same(p.Aumid, w.Aumid);
            string a = ProfileDirectory(p.Args), b = ProfileDirectory(w.Args);
            if (a != null && b != null) return Same(a, b);
            if (pin || window) return false;
            // Chrome's primary window normally has no relaunch arguments.
            return (a == null || Same(a, "Default")) && (b == null || Same(b, "Default"));
        }
        static bool Match(DockPin p, DockWin w)
        {
            // Packaged apps and installed web apps have their own identity, whatever the exe is.
            if (w.Aumid != null && (w.Aumid.Contains("!") || w.Aumid.Contains("_crx_"))) return false;
            if (p.Target == null) return false;
            if (!SameProfile(p, w)) return false;
            string file = Path.GetFileName(p.Target);
            if (Same(file, "Update.exe") && p.Args != null)
            {
                var m = Regex.Match(p.Args, "--processStart\\s+\"?([^\"]+?\\.exe)", RegexOptions.IgnoreCase); if (m.Success) file = m.Groups[1].Value;
            }
            if (w.Exe == null) return Same(w.Proc, Path.GetFileNameWithoutExtension(file));
            if (Same(w.Exe, p.Target)) return true;
            // blender-launcher.exe starts blender.exe beside it.
            const string starter = "-launcher.exe"; if (file.EndsWith(starter, StringComparison.OrdinalIgnoreCase) && Same(w.Exe, Path.Combine(Path.GetDirectoryName(p.Target), file.Substring(0, file.Length - starter.Length) + ".exe"))) return true;
            // Launcher in the app folder, the real program in a versioned subfolder (Discord and other updaters).
            return Same(Path.GetFileName(w.Exe), file) && w.Exe.StartsWith(Path.GetDirectoryName(p.Target) + "\\", StringComparison.OrdinalIgnoreCase);
        }

        void AskIcon(Item i)
        {
            i.IconAsked = true;
            int rest = iconPx, big = (int)Math.Round(rest * Peak);
            var names = new List<string>(); var pin = First(i).Pin;
            if (pin != null && pin.Launch != null) names.Add(pin.LaunchPath);
            if (i.Aumid != null && (i.Aumid.Contains("!") || i.Aumid.Contains("_crx_"))) names.Add("shell:AppsFolder\\" + i.Aumid);
            string own = pin != null ? pin.Icon : i.Icon;
            if (i.Exe != null) names.Add(i.Exe);
            IntPtr h = i.Wins.Count > 0 ? i.Wins[0].Handle : IntPtr.Zero;
            worker.Post(delegate
            {
                if (own != null && File.Exists(own)) names.Insert(0, own);
                var b = DockIcons.App(names, h, rest, big);
                Post(delegate { i.Rest = b[0]; i.Big = b[1]; Kick(); });
            });
        }
        void ReloadIcons()
        {
            int rest = iconPx, big = (int)Math.Round(rest * Peak);
            foreach (var i in apps) AskIcon(i);
            worker.Post(delegate
            {
                var s = launchpad ? DockIcons.Launchpad(rest, big) : DockIcons.StartButton(rest, big); var o = DockIcons.Overview(rest, big);
                var gamesIcon = ShelfArt.Icon(false, rest, big); var wallsIcon = ShelfArt.Icon(true, rest, big); var e = DockIcons.Stock(31, rest, big); var f = DockIcons.Stock(32, rest, big);
                Post(delegate { start.Rest = s[0]; start.Big = s[1]; overview.Rest = o[0]; overview.Big = o[1]; SetShelfIcons(gamesIcon, wallsIcon); binEmpty = e; binFull = f; SetBinIcon(); });
            });
        }

        // ---------------------------------------------------------------- recycle bin
        void RegisterBin()
        {
            if (binNotify != 0) { DockNative.SHChangeNotifyDeregister(binNotify); binNotify = 0; }
            IntPtr pidl; if (DockNative.SHGetSpecialFolderLocation(IntPtr.Zero, 10, out pidl) != 0) return;
            try
            {
                var e = new DockNative.SHCHANGENOTIFYENTRY { Pidl = pidl, Recursive = true };
                binNotify = DockNative.SHChangeNotifyRegister(back.Handle, 3, 0x7FFFFFFF, 0x8000 + 78, 1, ref e);
            }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        void CheckBin() { worker.Post(delegate { bool f = DockShell.BinHasFiles(); Post(delegate { if (f != binHasFiles) { binHasFiles = f; SetBinIcon(); foreach (var d in mirrors) { d.binHasFiles = f; d.SetBinIcon(); } } }); }); }
        void SetBinIcon() { var b = binHasFiles ? binFull : binEmpty; if (b != null) { bin.Rest = b[0]; bin.Big = b[1]; } Kick(); }

        // ---------------------------------------------------------------- animation
        void Kick()
        {
            if (running || stopped || !visible || view == null || (!shown && away == 1)) return;
            running = true; lastFrame = null; startedAt = clock.Elapsed.TotalSeconds;
            CompositionTarget.Rendering += Frame;
        }
        void Rest() { if (running) { CompositionTarget.Rendering -= Frame; running = false; } }
        // Position after magnification. The point under the cursor stays where it is.
        double Map(double x)
        {
            double d = x - mouse, k = amp * (Peak - 1) / 2;
            if (d >= Reach) return x + k * Reach;
            if (d <= -Reach) return x - k * Reach;
            return x + k * (d + Reach / Math.PI * Math.Sin(Math.PI * d / Reach));
        }
        static bool Ease(ref double v, double to, double dt, double tau, double eps)
        {
            if (v == to) return false;
            v += (to - v) * (1 - Math.Exp(-dt / tau));
            if (Math.Abs(v - to) < eps) v = to;
            return v != to;
        }
        void Frame(object s, EventArgs e)
        {
            if (!running) return;
            var t = ((RenderingEventArgs)e).RenderingTime; if (t == lastFrame) return;
            double now = clock.Elapsed.TotalSeconds;
            double dt = Math.Min(0.1, Math.Max(0, lastFrame.HasValue ? (t - lastFrame.Value).TotalSeconds : now - startedAt));
            lastFrame = t;
            if (over && !dragging) mouse = CursorUnits().X;
            bool busy = Advance(now, dt, Motion.Enabled);
            if (dragging) { busy = true; if (!win.IsMouseCaptured || Mouse.LeftButton == MouseButtonState.Released) ReleaseDrag(); }
            if (!busy || (!shown && away == 1)) Rest();
            Draw(now); Tell();
        }
        internal bool Advance(double now, double dt, bool animate)
        {
            bool busy = false;
            if (animate)
            {
                busy |= Motion.Approach(ref amp, ref ampVelocity, ampTarget, ZoomRate, dt);
                busy |= Motion.Approach(ref away, ref awayVelocity, shown ? 0 : 1, SlideRate, dt);
            }
            else
            {
                amp = ampVelocity = awayVelocity = 0; away = shown ? 0 : 1;
                SettleLayout();
            }
            foreach (var i in cells)
            {
                busy |= Ease(ref i.X, i.Target, dt, 0.058, 0.2);
                busy |= Ease(ref i.Grow, 1, dt, 0.052, 0.005);
                bool push = i == pressed && over && !dragging;
                if (animate) busy |= Ease(ref i.Press, push ? 1 : 0, dt, push ? 0.018 : 0.029, 0.008);
                else i.Press = push ? 1 : 0;
                if (i.Bounce >= 0)
                {
                    if (!animate || now >= i.Land) i.Bounce = -1; else busy = true;
                }
            }
            double l = start.Target - PadX, r = bin.Target + Cell + PadX;
            if (panelL == panelR) { panelL = l; panelR = r; }
            busy |= Ease(ref panelL, l, dt, 0.058, 0.2); busy |= Ease(ref panelR, r, dt, 0.058, 0.2);
            return busy;
        }

        static readonly Tone Dot = Theme.Duo(0xD9FFFFFF, 0xB3000000), Line = Theme.Duo(0x40FFFFFF, 0x38000000), Bubble = Theme.Duo(0xF02A2A2D, 0xF5F7F7F9);
        static readonly Brush Catch = Theme.Frozen(1, 0, 0, 0), Blank = Theme.Frozen(0x40, 0x8E, 0x8E, 0x93);
        static readonly Pen[] Hairs = { FrozenPen(Theme.DockStroke.Dark), FrozenPen(Theme.DockStroke.Light) }, BubbleEdges = { FrozenPen(Theme.Stroke.Dark), FrozenPen(Theme.Stroke.Light) };
        static readonly Brush[] Reflections = { Reflection(21), Reflection(58) }, Lights = { Halo(62, 255), Halo(37, 255) };
        static readonly Brush Contact = Halo(95, 0);
        static readonly Pen BadgeEdge = FrozenPen(Theme.Frozen(95, 255, 255, 255));
        static Brush Reflection(byte alpha)
        {
            var b = new LinearGradientBrush(Color.FromArgb(alpha, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);
            b.Freeze(); return b;
        }
        static Brush Halo(byte alpha, byte value)
        {
            var b = new RadialGradientBrush(Color.FromArgb(alpha, value, value, value), Color.FromArgb(0, value, value, value));
            b.Freeze(); return b;
        }
        static Pen Hair { get { return Hairs[Theme.Light ? 1 : 0]; } } static Pen BubbleEdge { get { return BubbleEdges[Theme.Light ? 1 : 0]; } }
        static Pen FrozenPen(Brush ink) { var p = new Pen(ink, 1); p.Freeze(); return p; }

        void Draw(double now)
        {
            double h = Math.Ceiling(winH * unitPx) / unitPx, c = winW / 2, top = Snap(h - Margin - PanelH), floor = top + PadTop + Icon, line = 1 / unitPx * Math.Max(1, Math.Round(mon.Scale)), down = Snap(away * Out); // h: the window, whole pixels
            double pl = Map(panelL), pr = Map(panelR);
            if (amp == 0) { pl = Snap(pl); pr = Snap(pr); }
            using (var dc = view.Open())
            if (away < 1)
            {
                if (away > 0) dc.PushTransform(new TranslateTransform(0, down));
                var plate = new Rect(c + pl + 0.5, top + 0.5, pr - pl - 1, PanelH - 1);
                dc.DrawRoundedRectangle(glass != null ? Theme.DockTint : Theme.DockSolid, Hair, plate, Radius, Radius);
                dc.DrawRoundedRectangle(Reflections[Theme.Light ? 1 : 0], null, plate, Radius, Radius);
                if (over && !dragging && !sizing && menu == null)
                {
                    double lit = Math.Max(pl + 48, Math.Min(pr - 48, mouse));
                    dc.DrawEllipse(Lights[Theme.Light ? 1 : 0], null, new Point(c + lit, top + 36), 46, 34);
                }
                dc.DrawRectangle(Catch, null, new Rect(c + pl, h - Margin, pr - pl, Margin)); // the screen edge under the Dock is clickable too
                Item moving = null;
                foreach (var i in cells)
                {
                    double l = Map(i.X), r = Map(i.X + i.Width), s = (r - l) / (i.Kind == Kind.Sep ? SepCell : Cell);
                    i.L = l; i.R = r;
                    if (i.Kind == Kind.Sep) { dc.DrawRectangle(Catch, null, new Rect(c + l, top, r - l, PanelH)); dc.DrawRectangle(Line, null, new Rect(c + Snap((l + r) / 2), top + 12, line, PanelH - 24)); i.Top = top; continue; }
                    double size = Icon * s, x = (l + r) / 2 - size / 2, y = floor - size;
                    if (dragging && i == pressed) { moving = i; continue; }
                    if (amp > 0 && y < top) dc.DrawRectangle(Catch, null, new Rect(c + l, y, r - l, top - y + 1)); // no flicker between raised icons
                    double lift = 0;
                    if (i.Bounce >= 0) { double p = ((now - i.Bounce) % BouncePeriod) / BouncePeriod; lift = BounceHeight * 4 * p * (1 - p); y -= lift; }
                    i.Top = y;
                    if (size >= 8 && (lift > 0 || s > 1.02))
                        dc.DrawEllipse(Contact, null, new Point(c + (l + r) / 2, floor - 0.5), (0.48 - 0.13 * lift / BounceHeight) * size, 4.5);
                    if (i == dropOn || i == walk) dc.DrawRoundedRectangle(Theme.Hover, null, new Rect(c + l, floor - Icon - 4, r - l, Icon + 8), Theme.CardRadius, Theme.CardRadius);
                    if (i.Press > 0) { double inset = size * 0.034 * i.Press; x += inset; y += inset; size -= 2 * inset; }
                    DrawIcon(dc, i, c + x, y, size, i.Grow * (1 - 0.28 * i.Press));
                    int dots = Math.Min(3, i.Wins.Count); for (int n = 0; n < dots; n++) dc.DrawEllipse(Dot, null, new Point(c + (l + r) / 2 + (n - (dots - 1) / 2.0) * 6, floor + 6.5), 2, 2); // one for each window, up to three
                }
                if (moving != null) DrawIcon(dc, moving, c + dragX - Icon / 2, floor - Icon - 8, Icon, 0.9);
                if (pinAt >= 0) { double at = c + PinEdge(); dc.DrawRoundedRectangle(Theme.AccentText, null, new Rect(at - 1.5, floor - Icon - 2, 3, Icon + 4), 1.5, 1.5); }
                if (over && !dragging && !sizing) hovered = Hit(mouse);
                Item tip = notice != null ? bin : dropOn ?? walk ?? (over && !dragging && !sizing && menu == null && !(Tiled && hovered == tilesOf) ? hovered : null);
                if (tip != null && tip.Name != null) DrawLabel(dc, tip, notice ?? (string.IsNullOrEmpty(tip.Tip) ? tip.Name : tip.Tip), c + (tip.L + tip.R) / 2, tip.Top);
            }
            if (glass != null)
                try { glass.Shape((c + pl) * unitPx, (c + pr) * unitPx, PanelH * unitPx, Radius * unitPx, away < 1 ? down * unitPx : Out * unitPx); }
                catch (Exception e) { Log.Error("dock blur lost, plain fill is used", e); var g = glass; glass = null; g.Dispose(); }
        }
        void DrawIcon(DrawingContext dc, Item i, double x, double y, double size, double opacity)
        {
            if (size < 8) return; // just appearing
            bool exact = Math.Abs(size - Icon) < 0.01; var b = exact ? i.Rest : i.Big;
            if (exact) { x = Snap(x); y = Snap(y); }
            if (opacity < 1) dc.PushOpacity(opacity);
            if (b != null) dc.DrawImage(b, new Rect(x, y, size, size));
            else dc.DrawRoundedRectangle(Blank, null, new Rect(x + 3, y + 3, size - 6, size - 6), 11, 11);
            if (i.Kind == Kind.App && i.Wins.Count > 0) DrawProgress(dc, i, x, y, size);
            string told = null, unread = CountOf(i); var mark = i.Kind == Kind.App && unread == null ? MarkOf(i, out told) : null; if (told != null) DrawBadge(dc, told == "" ? null : told, x + size, y, size / Icon); else if (mark != null) DrawMark(dc, mark, x + size, y, size / Icon);
            else if (unread != null || i.Attention && !Counted(i)) DrawBadge(dc, unread, x + size, y, size / Icon);
            if (opacity < 1) dc.Pop();
        }
        readonly Dictionary<string, MacLine> badges = new Dictionary<string, MacLine>();
        // Red mark at the top right corner, scaled with the icon. No number: the app only asked for attention.
        void DrawBadge(DrawingContext dc, string n, double right, double y, double s)
        {
            if (n == null) { dc.DrawEllipse(Theme.Badge, null, new Point(right - 7 * s, y + 7 * s), 6 * s, 6 * s); return; }
            MacLine t;
            if (!badges.TryGetValue(n, out t))
            {
                if (badges.Count > 200) badges.Clear();
                badges[n] = t = new MacLine(n, Theme.Font, 12, FontWeights.SemiBold, Brushes.White);
            }
            double h = 19, w = Math.Max(h, t.Width + 11);
            dc.PushTransform(new MatrixTransform(s, 0, 0, s, right + 3 * s, y - 3 * s));
            dc.DrawRoundedRectangle(Theme.Badge, BadgeEdge, new Rect(-w, 0, w, h), h / 2, h / 2);
            t.Draw(dc, new Point(-w / 2 - t.Width / 2, (h - t.Height) / 2));
            dc.Pop();
        }
        void DrawLabel(DrawingContext dc, Item item, string text, double x, double iconTop)
        {
            if (item.Label == null || item.LabelFor != text)
            {
                item.Label = new MacLine(text.Replace('\n', ' '), Theme.Font, 13, FontWeights.Normal, null, 320);
                item.LabelFor = text; item.Bubble = null;
            }
            // Build the outline in local coordinates. Only a label against the edge needs a moving arrow.
            var label = item.Label;
            double f = LabelZoom, wide = winW / f; x /= f; iconTop /= f;
            double w = Math.Ceiling(label.Width) + 22, h = 26, centre = x - w / 2;
            double l = Math.Max(2, Math.Min(wide - w - 2, centre)), t = Math.Max(1, Math.Round(iconTop - h - 11)) + 0.5;
            double arrow = l == centre ? w * 0.5 : Math.Max(14, Math.Min(w - 14, Math.Round(x - l)));
            if (item.Bubble == null || item.Arrow != arrow)
            {
                item.Arrow = arrow; item.Bubble = Outline(w, h, arrow);
            }
            dc.PushTransform(new MatrixTransform(f, 0, 0, f, (Math.Round(l) + 0.5) * f, t * f));
            dc.DrawGeometry(Bubble, BubbleEdge, item.Bubble);
            label.Draw(dc, new Point(11, (h - label.Height) / 2 - 0.5), Theme.Text, 0, TextAlignment.Left, mon.Scale);
            dc.Pop();
        }
        static StreamGeometry Outline(double w, double h, double x)
        {
            const double l = 0, t = 0;
            var g = new StreamGeometry();
            using (var q = g.Open())
            {
                const double a = 9; Size z = new Size(a, a);
                q.BeginFigure(new Point(l + a, t), true, true);
                q.LineTo(new Point(l + w - a, t), true, true); q.ArcTo(new Point(l + w, t + a), z, 0, false, SweepDirection.Clockwise, true, true);
                q.LineTo(new Point(l + w, t + h - a), true, true); q.ArcTo(new Point(l + w - a, t + h), z, 0, false, SweepDirection.Clockwise, true, true);
                q.LineTo(new Point(x + 6, t + h), true, true); q.LineTo(new Point(x, t + h + 6), true, true); q.LineTo(new Point(x - 6, t + h), true, true);
                q.LineTo(new Point(l + a, t + h), true, true); q.ArcTo(new Point(l, t + h - a), z, 0, false, SweepDirection.Clockwise, true, true);
                q.LineTo(new Point(l, t + a), true, true); q.ArcTo(new Point(l + a, t), z, 0, false, SweepDirection.Clockwise, true, true);
            }
            g.Freeze(); return g;
        }
        // ---------------------------------------------------------------- mouse
        Point CursorUnits()
        {
            POINT p; RECT r; Native.GetCursorPos(out p); Native.GetWindowRect(hwnd, out r);
            return new Point((p.X - r.Left) / unitPx - winW / 2, (p.Y - r.Top) / unitPx);
        }
        Item Hit(double x) { foreach (var i in cells) if (x >= i.L && x < i.R) return i.Kind == Kind.Sep ? null : i; return null; }

        bool OnSep(Point p) { return (p.X >= sep.L && p.X < sep.R) || (p.X >= mid.L && p.X < mid.R); }
        void EndSizing()
        {
            sizing = false; if (stopped) return;
            int n = (int)Math.Round(size * 20) * 5; if (n / 100.0 != size) Resize(n / 100.0); /* the steps of the settings window */ CheckHoverNow(); Kick();
            if (n != Features.Config.DockSize) Features.Change(c => c.DockSize = n);
        }
        void OnMove(object s, MouseEventArgs e)
        {
            Point p = CursorUnits();
            if (sizing)
            {
                POINT q; Native.GetCursorPos(out q); double z = Math.Round(Math.Max(0.5, Math.Min(1.5, sizeFrom + (sizeY - q.Y) / (PanelH * mon.Scale))), 2); if (z != size) Resize(z); return;
            }
            win.Cursor = OnSep(p) && !dragging ? Cursors.SizeNS : null;
            if (pressed != null && pressed.Kind == Kind.App && !dragging && e.LeftButton == MouseButtonState.Pressed && Math.Abs(p.X - pressAt.X) > 7)
            {
                if (!win.CaptureMouse() || !win.IsMouseCaptured) { pressed = null; Kick(); return; }
                if (pressed == null) { win.ReleaseMouseCapture(); return; }
                dragging = true; pulled = false; ampTarget = 0; Relayout();
            }
            if (dragging) { dragX = p.X; DragTo(p.X); Kick(); return; }
            WatchTiles();
            if (!over) { over = true; hoverTimer.Start(); binTimer.Stop(); binTimer.Start(); }
            if (amp == 0) mouse = p.X;
            hovered = Hit(p.X); ampTarget = menu == null ? 1 : 0; Kick();
        }
        void Leave()
        {
            if (!over) return;
            over = false; hovered = null; pressed = null; ampTarget = 0; hoverTimer.Stop(); Kick();
        }
        // Safety net for a missed "mouse left" message; runs only while the mouse is over the Dock.
        void CheckHover()
        {
            if (dragging) return;
            POINT p; Native.GetCursorPos(out p); if (DockNative.WindowFromPoint(p) != hwnd) Leave();
        }
        void OnDown(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (dragging || sizing) return;
            swallowClick = menu != null; if (menu != null) { menu.Dismiss(); return; }
            pressAt = CursorUnits(); pressed = Hit(pressAt.X); Kick();
            if (e.ChangedButton == MouseButton.Left && OnSep(pressAt)) { POINT q; Native.GetCursorPos(out q); sizing = true; sizeFrom = size; sizeY = q.Y; ampTarget = 0; if (!win.CaptureMouse()) sizing = false; }
        }
        void OnUp(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (dragging || sizing) { if (e.ChangedButton == MouseButton.Left) ReleaseDrag(); return; }
            Item i = pressed; pressed = null; Kick();
            if (swallowClick) { swallowClick = false; return; }
            if (e.ChangedButton == MouseButton.Right && i == null && !sizing && OnSep(pressAt) && OnSep(CursorUnits())) { OpenMenu(pressAt.X >= mid.L && pressAt.X < mid.R ? mid : sep); return; }
            if (i == null || Hit(CursorUnits().X) != i) return;
            if (e.ChangedButton == MouseButton.Left) { if (!Modified(i)) Click(i); }
            else if (e.ChangedButton == MouseButton.Middle) { if (i.Kind == Kind.App) Launch(i); }
            else if (e.ChangedButton == MouseButton.Right) OpenMenu(i);
        }

        void DragTo(double x)
        {
            bool pin = First(pressed).Pin != null, was = pulled; int kept = apps.Count(i => i != pressed && First(i).Pin != null);
            double from = x - start.Target - cells.FindIndex(i => i.Kind == Kind.App || i == mid) * Cell, edge = kept * Cell; // counted from the first program; edge: where the programs that stay end
            // Behind the line a program is only open, in front of it it is kept. The line gives way when the icon crosses it, so it goes back over another place than it came.
            pulled = !pin && kept > 0 && pressed.Of == null && CanPin(pressed) && from < (was ? edge + Cell : edge) + SepCell / 2;
            int to = pin || pulled ? Math.Min(kept, (int)Math.Floor(from / Cell)) : kept + (int)Math.Floor((from - (kept > 0 ? edge + SepCell : 0)) / Cell);
            to = Math.Max(pin || pulled ? 0 : kept, Math.Min(pin || pulled ? kept : apps.Count - 1, to)); // the slot under the cursor
            if (apps.IndexOf(pressed) == to && was == pulled) return;
            apps.Remove(pressed); apps.Insert(to, pressed); Relayout();
        }
        bool pulled; // the dragged program is only open, but it is held among those that stay
        void ReleaseDrag()
        {
            if (win.IsMouseCaptured) win.ReleaseMouseCapture();
            if (dragging) EndDrag(); if (sizing) EndSizing(); // LostMouseCapture normally did this already
        }
        void EndDrag()
        {
            dragging = false; Item i = pressed; pressed = null; bool keep = pulled; pulled = false;
            if (stopped) { pending = null; return; }
            if (i != null)
            {
                i.X = dragX - Cell / 2;
                if (keep && i.Pin == null) SetPin(i); // dropped among those that stay
                Normalize(); Save();
            }
            if (pending != null) { var l = pending; pending = null; (owner ?? this).Apply(l); }
            CheckHoverNow(); Kick();
        }
        void CheckHoverNow() { over = true; CheckHover(); if (over) { ampTarget = 1; hoverTimer.Start(); } }
        // Pinned apps first, the order otherwise kept. The windows of one app stay together.
        void Normalize() { var l = apps.Where(i => i.Of == null).OrderBy(i => i.Pin == null ? 1 : 0).SelectMany(i => new[] { i }.Concat(apps.Where(a => a.Of == i.Token))).ToList(); apps.Clear(); apps.AddRange(l); Relayout(); }

        // ---------------------------------------------------------------- pins
        static bool CanPin(Item i) { return (i.Aumid != null && i.Aumid.Contains("!")) || (i.Exe != null && !(i.Aumid ?? "").Contains("_crx_")); }
        static void SetPin(Item i)
        {
            i.Pin = PinOf(i);
            // Discord-style updaters replace the versioned folder, so pin the launcher next to it.
            var m = i.Exe == null ? null : Regex.Match(i.Exe, @"^(.+)\\app-[\d.]+\\([^\\]+\.exe)$", RegexOptions.IgnoreCase);
            if (m != null && m.Success && File.Exists(m.Groups[1].Value + "\\Update.exe")) { i.Pin.Target = m.Groups[1].Value + "\\Update.exe"; i.Pin.Args = "--processStart \"" + m.Groups[2].Value + "\""; }
        }
        void Unpin(Item i)
        {
            if (i.Pin != null) { i.Args = i.Pin.Args; i.Icon = i.Pin.Icon; }
            i.Pin = null;
            if (i.Wins.Count == 0) apps.Remove(i); else i.Key = i.Wins[0].Key;
            Normalize(); Save();
        }
        void Save() { if (stopped) return; BroadcastPins(); DockPins.Queue(apps.Where(i => i.Pin != null).Select(i => i.Pin).ToList()); }

        // ---------------------------------------------------------------- actions
        void SetShelfIcons(BitmapSource[] pad, BitmapSource[] landscape)
        {
            games.Rest = pad[0]; games.Big = pad[1];
            wallpapers.Rest = landscape[0]; wallpapers.Big = landscape[1];
        }
        void OpenShelf(Item i)
        {
            bool walls = i == wallpapers;
            if (!Features.Active(walls ? "wallpapers" : "games")) return;
            var root = owner ?? this;
            foreach (var d in root.mirrors.Concat(new[] { root }))
                if (d != this && d.shelf != null) d.shelf.Close();
            if (shelf != null && shelf.Wallpapers != walls) { shelf.Dispose(); shelf = null; }
            if (shelf == null) shelf = new ShelfWindow(walls);
            if (shelf.IsOpen) { shelf.Close(); return; }
            var place = new RECT { Left = winX + (int)((winW / 2 + i.Target) * unitPx),
                Top = winBottom - (int)((PanelH + Margin) * unitPx) };
            shelf.Open(new IslandSpot { At = place, Monitor = mon }, true);
        }
        void Click(Item i)
        {
            if (i.Kind == Kind.Start) { if (launchpad) StartModule.Toggle(); else StartModule.Windows_(); return; }
            if (i.Kind == Kind.View) { MissionModule.Toggle(); return; }
            if (i == games || i == wallpapers) { OpenShelf(i); return; }
            if (i.Kind == Kind.Bin) { OpenBin(); return; }
            i.Wins.RemoveAll(w => !Native.IsWindow(w.Handle));
            // Several windows: their pictures come at once, whether the app is in front or not; the second click takes them away.
            if (i.Wins.Count > 1 && Features.Active("peek") && !MissionModule.IsOpen && !(Tiled && tilesOf == i && tilesClicked)) { ShowTiles(i, true); return; }
            bool shut = Tiled && tilesOf == i && tilesClicked; CloseTiles(); tilesOff = i; if (shut) return;
            if (i.Wins.Count == 0) { Launch(i); return; }
            if (Features.Active("wins") && !Features.Active("dockEach")) { Front(i, true); return; } // an icon of its own brings its window and minimises it, as a button of the taskbar
            Next(i);
        }
        // As on a Mac: all windows of the app come forward and keep their order. Only the window of an app that has no other goes down
        // when it is in front, as on the taskbar. If all of them are minimised,
        // the ones that went together with "Hide" come back together, otherwise only the one used last.
        // The app is in front already and has several windows: its list opens, for one can hide all the others or they are minimised.
        void Front(Item i, bool click = false)
        {
            bool front = click && !MissionModule.IsOpen && i.Wins.Any(w => w.Handle == Native.GetAncestor(Native.GetForegroundWindow(), 3)), choose = front && i.Wins.Count > 1;
            if (front && i.All == 1 && i.Wins.Count == 1 && !Native.IsIconic(i.Wins[0].Handle) && Native.IsWindowEnabled(i.Wins[0].Handle)) { Interlocked.Increment(ref orders); Shell.Show(i.Wins[0].Handle, Native.SW_MINIMIZE, 0xF020); return; } // a window that a dialog blocks stays
            var mine = new HashSet<IntPtr>(i.Wins.Select(w => w.Handle)); var up = Shell.Windows().Select(w => w.Handle).Where(h => mine.Contains(h) && !Native.IsIconic(h)).ToList(); // from top to bottom
            Interlocked.Increment(ref orders); // an older click has nothing to say any more
            // A window needs a moment to go down after "Hide".
            foreach (IntPtr h in hiddenWins.Keys.ToList()) if (!Native.IsWindow(h) || (!Native.IsIconic(h) && unchecked(Environment.TickCount - hiddenWins[h]) > 2000)) hiddenWins.Remove(h);
            if (up.Count > 0)
            {
                // Always-on-top windows are above the others anyway; they only get the focus when the app has nothing else.
                var normal = up.Where(h => !OnTop(h)).ToList(); if (normal.Count == 0) normal.Add(up[0]);
                if (!choose) Shell.Activate(normal[0]); Order(normal, false); if (choose && !(menuOf == i && unchecked(Environment.TickCount - menuGone) < 700)) OpenMenu(i, true); return; // the click that has just closed the list does not open it again
            }
            var back = i.Wins.Select(w => w.Handle).Where(hiddenWins.ContainsKey).ToList(); if (back.Count == 0) back.Add(i.Wins[0].Handle);
            foreach (IntPtr h in back) hiddenWins.Remove(h);
            if (back.Count == 1) { Raise(back[0]); return; }
            Shell.Activate(back[0]); Order(back, true); // the others after it: showing them before can cost it the focus
        }
        void Raise(IntPtr h) { Interlocked.Increment(ref orders); if (!Genie.Restore(h)) Shell.Activate(h); }
        static bool OnTop(IntPtr h) { return (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & 8) != 0; }
        // Puts each window right below the one before it. One after the other and with waiting, because windows of different programs
        // would otherwise be placed below a window that has not moved yet; so on a thread of its own, which a slow program may hold up.
        int orders;
        void Order(List<IntPtr> l, bool show, Action done = null)
        {
            if (l.Count < 2) return; int me = Interlocked.Increment(ref orders);
            var t = new Thread(delegate ()
            {
                var w = Stopwatch.StartNew(); while (w.ElapsedMilliseconds < 400 && Volatile.Read(ref orders) == me && (Native.IsIconic(l[0]) || Native.GetAncestor(Native.GetForegroundWindow(), 3) != Native.GetAncestor(l[0], 3))) Thread.Sleep(5); // GA_ROOTOWNER
                IntPtr above = l[0];
                for (int n = 1; n < l.Count; n++)
                {
                    IntPtr h = l[n]; if (Volatile.Read(ref orders) != me)
                    {
                        // A newer click. What this one has not shown yet still counts as hidden.
                        if (show) { var rest = l.Skip(n).ToList(); Post(delegate { foreach (IntPtr x in rest) if (Native.IsIconic(x)) hiddenWins[x] = Environment.TickCount; }); }
                        return;
                    }
                    if (!Native.IsWindow(h) || GenieNative.IsHungAppWindow(h)) continue;
                    if (show && Native.IsIconic(h) && !Native.ShowWindow(h, 4) && Native.IsIconic(h)) Shell.Show(h, 4, 0xF120); // SW_SHOWNOACTIVATE; a window at the edge of the screen that is up already would lose its place by it
                    if (OnTop(h) || OnTop(above)) { if (!OnTop(h)) above = h; continue; }
                    Native.SetWindowPos(h, above, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); above = h;
                }
                if (done != null && Volatile.Read(ref orders) == me) try { done(); } catch (Exception e) { Log.Error("dock order", e); }
            }) { IsBackground = true, Name = "Order" }; t.Start();
        }
        readonly Dictionary<IntPtr, int> hiddenWins = new Dictionary<IntPtr, int>(); // and when
        void Hide(IEnumerable<Item> items)
        {
            Interlocked.Increment(ref orders);
            // The one with the focus goes last and in the way that hands the focus to the next window.
            IntPtr front = Native.GetForegroundWindow(); var l = items.SelectMany(i => i.Wins).Select(w => w.Handle).Where(h => !Native.IsIconic(h)).OrderBy(h => h == front ? 1 : 0).ToList();
            Genie.Vanish(l); foreach (IntPtr h in l) { hiddenWins[h] = Environment.TickCount; Shell.Show(h, h == front ? Native.SW_MINIMIZE : 7, 0xF020); } // 7: SW_SHOWMINNOACTIVE
        }
        void Launch(Item i)
        {
            i = First(i); i.Jump(clock.Elapsed.TotalSeconds, false); Kick();
            var pin = PinOf(i);
            Run(delegate { DockShell.Launch(pin); }, delegate { i.FinishJump(clock.Elapsed.TotalSeconds); });
        }
        static void OpenBin() { Run(delegate { DockShell.Start("explorer.exe", "shell:RecycleBinFolder"); }, null); }
        // Shell calls can wait on dialogs, so each gets its own short-lived thread.
        static void Run(Action a, Action failed)
        {
            var d = Dispatcher.CurrentDispatcher;
            var t = new Thread(delegate () { try { a(); } catch (Exception e) { Log.Error("dock action", e); if (failed != null) d.BeginInvoke(failed); } });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
        }

        // ---------------------------------------------------------------- dropped files
        void SetDrop(Item i) { if (dropOn != i) { dropOn = i; Kick(); } }
        void OnDrag(object s, DragEventArgs e)
        {
            Item i = Hit(CursorUnits().X); Carry(i); if (PinHere(i, e)) return; if (!e.Data.GetDataPresent(DataFormats.FileDrop)) i = null; // anything can be carried on into a window, only files can be dropped here
            if (i != null && (i.Kind == Kind.Start || i.Kind == Kind.View || i == games || i == wallpapers)) i = null;
            SetDrop(i); e.Handled = true;
            if (i == null) e.Effects = DragDropEffects.None;
            else if (i.Kind == Kind.Bin) e.Effects = DragDropEffects.Move & e.AllowedEffects;
            else e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy & e.AllowedEffects;
        }
        void OnDrop(object s, DragEventArgs e)
        {
            Item i = dropOn; int slot = pinAt; SetDrop(null); Carry(null); NoPinHere(); e.Handled = true;
            var files = e.Data.GetData(DataFormats.FileDrop) as string[];
            e.Effects = DragDropEffects.None; // never report "moved": the source would then delete its files for good
            if (slot >= 0 && files != null) { PinFiles(files, slot); return; }
            if (i == null || files == null || files.Length == 0) return;
            if (i.Kind == Kind.Bin)
                Run(delegate { string err = DockShell.Recycle(files); if (err != null) Post(delegate { Notice(err); }); }, delegate { Notice("Не удалось переместить в Корзину"); });
            else
            {
                var pin = PinOf(First(i));
                if (i.Wins.Count == 0) { i.Jump(clock.Elapsed.TotalSeconds, false); Kick(); }
                string real = i.Wins.Count > 0 ? i.Wins[0].Exe : null;
                Run(delegate { DockShell.OpenFiles(pin, real, files); }, delegate { i.FinishJump(clock.Elapsed.TotalSeconds); });
            }
        }
        void Notice(string text) { notice = text; noticeTimer.Stop(); noticeTimer.Start(); Kick(); }

        // ---------------------------------------------------------------- menus
        Item menuOf; int menuGone; // whose list of windows was closed last, and when
        // windows: only the windows of the app, to choose from.
        void OpenMenu(Item i, bool windows = false)
        {
            CloseTiles(); if (windows && menu != null) menu.Dismiss(); var m = new List<DockMenu.Entry>();
            if (i.Kind == Kind.Sep)
            {
                m.Add(new DockMenu.Entry("Скрывать автоматически", delegate { bool on = !hide; Features.Change(c => c.Set("hide", on)); }) { Mark = hide ? "\u2713" : null });
                m.Add(new DockMenu.Entry("Обычный размер", delegate { Features.Change(c => c.DockSize = 100); }) { Enabled = size != 1 });
                m.Add(null);
                m.Add(new DockMenu.Entry("Настройки Dock…", delegate { Program.Open("--settings"); }));
            }
            else if (i.Kind == Kind.Start || i.Kind == Kind.View || i == games || i == wallpapers)
            {
                m.Add(new DockMenu.Entry("Открыть", delegate { Click(i); }));
                m.Add(null);
                if (i.Kind == Kind.Start && launchpad) m.Add(new DockMenu.Entry("Пуск Windows", StartModule.Windows_));
                if (Taskbar.Managed) m.Add(new DockMenu.Entry(Taskbar.Peeking ? "Скрыть панель Windows" : "Показать панель Windows", Taskbar.TogglePeek)); // the only way to the tray without the top bar
                m.Add(new DockMenu.Entry("Настройки MacShell…", delegate { Program.Open("--settings"); }));
                m.Add(new DockMenu.Entry("Выключить MacShell…", delegate { Program.Open("--off"); }));
            }
            else if (i.Kind == Kind.Bin)
            {
                m.Add(new DockMenu.Entry("Открыть", OpenBin));
                m.Add(null);
                // No "skip confirmation" flags: Windows asks before anything is deleted.
                m.Add(new DockMenu.Entry("Очистить корзину…", delegate { Run(delegate { DockNative.SHEmptyRecycleBin(IntPtr.Zero, null, 0); }, null); }) { Enabled = binHasFiles });
            }
            else
            {
                i.Wins.RemoveAll(w => !Native.IsWindow(w.Handle)); if (!windows) Jumps(i, m);
                foreach (var w in i.Wins.Take(windows ? 24 : 12))
                {
                    var x = w; string t = Native.Text(w.Handle); if (t.Length == 0) t = w.Title;
                    m.Add(new DockMenu.Entry(t, delegate { Raise(x.Handle); }) { Mark = Native.IsIconic(w.Handle) ? "\u25C7" : w.Handle == Shell.Foreground ? "\u2713" : null });
                }
                if (!windows) Commands(i, m);
            }
            RECT r; Native.GetWindowRect(hwnd, out r);
            // The menu sits above the icon's resting place, because the magnification eases out under it.
            double x0 = i.Target + (i.Kind == Kind.Sep ? SepCell : Cell) / 2;
            int px = r.Left + (int)((winW / 2 + x0) * unitPx), py = r.Bottom - (int)((Margin + PanelH + 8) * unitPx);
            ampTarget = 0; Kick();
            menu = new DockMenu(m, hwnd, px, py, mon, delegate { menu = null; if (windows) { menuOf = i; menuGone = Environment.TickCount; } if (over) { CheckHover(); if (over) ampTarget = 1; } Kick(); });
        }
        void Commands(Item i, List<DockMenu.Entry> m)
        {
            var first = First(i); if (i.Wins.Count > 0) m.Add(null);
            m.Add(new DockMenu.Entry(i.Wins.Count > 0 ? "Новое окно" : "Открыть", delegate { Launch(i); }));
            m.Add(null);
            if (first.Pin != null) m.Add(new DockMenu.Entry("Убрать из Dock", delegate { Unpin(first); }));
            else if (CanPin(first)) m.Add(new DockMenu.Entry("Оставить в Dock", delegate { SetPin(first); Normalize(); Save(); }));
            string exe = i.Exe;
            if (exe != null && exe.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) < 0 && File.Exists(exe))
                m.Add(new DockMenu.Entry("Показать в Проводнике", delegate { Run(delegate { DockShell.Start("explorer.exe", "/select,\"" + exe + "\""); }, null); }));
            if (i.Wins.Count > 0)
            {
                m.Add(null); bool mac = Features.Active("wins") && !Features.Active("dockEach"); var group = apps.Where(a => First(a) == first).SelectMany(a => a.Wins).ToList();
                if (mac)
                {
                    bool up = i.Wins.Any(w => !Native.IsIconic(w.Handle));
                    if (Features.Active("mission")) m.Add(new DockMenu.Entry("Показать все окна", delegate { MissionModule.Toggle(new HashSet<IntPtr>(i.Wins.Select(w => w.Handle))); }) { Enabled = up });
                    m.Add(new DockMenu.Entry("Скрыть", delegate { Hide(new[] { i }); }) { Enabled = up });
                    m.Add(new DockMenu.Entry("Скрыть остальные", delegate { Hide(apps.Where(a => a != i)); Front(i); }));
                    m.Add(null);
                }
                m.Add(new DockMenu.Entry(mac ? "Завершить" : i.Wins.Count == 1 ? "Закрыть окно" : "Закрыть все окна", delegate { foreach (var w in i.Wins) Shell.Close(w.Handle); }));
                bool shift = (DockNative.GetAsyncKeyState(0x10) & 0x8000) != 0;
                if (CanForce(i, shift)) m.Add(new DockMenu.Entry("Завершить принудительно", delegate { Force(i, shift); }));
                if (group.Count > i.Wins.Count) m.Add(new DockMenu.Entry("Закрыть все окна", delegate { foreach (var w in group) Shell.Close(w.Handle); }));
            }
        }
    }

    // The window under the icons. Not a WPF window: WPF removes the layered style, and without it clicks beside the panel would stop here.
    class DockBack : System.Windows.Forms.NativeWindow
    {
        readonly Action<int, IntPtr, IntPtr> message;
        public DockBack(MonitorInfo m, Action<int, IntPtr, IntPtr> message)
        {
            this.message = message;
            CreateHandle(new System.Windows.Forms.CreateParams
            {
                Caption = "MacShellDockBack", X = m.Bounds.Left, Y = m.Bounds.Bottom - 10, Width = 10, Height = 10, Style = unchecked((int)0x80000000),
                // no-activate, no redirection bitmap (drawn by the compositor only), layered + transparent (click-through), tool window, topmost
                ExStyle = 0x08000000 | 0x00200000 | 0x00080000 | 0x20 | 0x80 | 8
            });
        }
        protected override void WndProc(ref System.Windows.Forms.Message m) { base.WndProc(ref m); message(m.Msg, m.WParam, m.LParam); }
    }

    // ==================================================================== blur
    // Real blur with smooth round corners, from the Windows compositor (Windows.UI.Composition, reached by reflection, so no
    // extra build reference). SetWindowRgn does not clip Native.EnableAcrylic on Windows 11, and DWM rounds corners by 8 px only.
    class DockGlass
    {
        static dynamic comp; object target; dynamic root, clip; Type vec; double l = double.NaN, r, h, t, corner = double.NaN;
        public static DockGlass Create(IntPtr hwnd)
        {
            try { return new DockGlass(hwnd); } catch (Exception e) { Log.Error("dock: no blur, plain fill is used", e); return null; }
        }
        DockGlass(IntPtr hwnd)
        {
            IntPtr queue; DockNative.CreateDispatcherQueueController(new DockNative.QUEUEOPTIONS { Size = 12, ThreadType = 2 }, out queue); // fails harmlessly if the thread has one
            if (comp == null) comp = Activator.CreateInstance(Type.GetType("Windows.UI.Composition.Compositor, Windows.UI, Version=255.255.255.255, Culture=neutral, PublicKeyToken=null, ContentType=WindowsRuntime", true)); // one for all starts of the Dock
            int on = 1; Marshal.ThrowExceptionForHR(Native.DwmSetWindowAttribute(hwnd, 17, ref on, 4)); // DWMWA_USE_HOSTBACKDROPBRUSH
            Marshal.ThrowExceptionForHR(((DockNative.ICompositorDesktopInterop)(object)comp).CreateDesktopWindowTarget(hwnd, true, out target));
            root = comp.CreateSpriteVisual(); vec = ((object)root).GetType().GetProperty("Size").PropertyType;
            root.Brush = comp.CreateHostBackdropBrush(); clip = comp.CreateRectangleClip(); root.Clip = clip; ((dynamic)target).Root = root;
        }
        // Physical pixels. Half a pixel inside the outline that the icon window draws.
        public void Shape(double left, double right, double height, double radius, double top = 0)
        {
            if (left == l && right == r && height == h && top == t && radius == corner) return;
            if (corner != radius)
            {
                dynamic c = Activator.CreateInstance(vec, (float)radius, (float)radius);
                clip.TopLeftRadius = c; clip.TopRightRadius = c; clip.BottomLeftRadius = c; clip.BottomRightRadius = c;
                corner = radius;
            }
            if (top != t || double.IsNaN(l)) clip.Top = (float)top + 0.5f;
            if (top != t || height != h) clip.Bottom = (float)(top + height) - 0.5f;
            if (right != r || height != h || top != t) root.Size = (dynamic)Activator.CreateInstance(vec, (float)right, (float)(top + height));
            if (left != l) clip.Left = (float)left + 0.5f;
            if (right != r) clip.Right = (float)right - 0.5f;
            l = left; r = right; h = height; t = top;
        }
        public void Dispose() { try { ((dynamic)target).Root = null; ((IDisposable)target).Dispose(); } catch (Exception e) { Log.Error("dock blur", e); } }
    }

    // ==================================================================== drawing surface
    class DockView : FrameworkElement
    {
        readonly DrawingVisual v = new DrawingVisual();
        public DockView() { RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.Linear); AddVisualChild(v); }
        public void SetScale(double s) { v.Transform = s == 1 ? null : new ScaleTransform(s, s); }
        public DrawingContext Open() { return v.RenderOpen(); }
        protected override int VisualChildrenCount { get { return 1; } }
        protected override Visual GetVisualChild(int i) { return v; }
        // Windows already sends no mouse messages for fully transparent pixels.
        protected override HitTestResult HitTestCore(PointHitTestParameters p) { return new PointHitTestResult(this, p.HitPoint); }
    }

    // ==================================================================== context menu
    // Never takes focus. Closes when a mouse button or Esc is pressed elsewhere (key state is read only while it is open).
    class DockMenu
    {
        public class Entry
        {
            public string Text, Mark; public Action Do; public bool Enabled = true, Head; // Head: the title of a group
            public Entry(string text, Action a) { Text = text; Do = a; }
        }
        readonly Window w; readonly IntPtr h; readonly DispatcherTimer poll; readonly Action closed; bool done;
        DockButtons buttons;
        readonly List<KeyValuePair<Action<bool>, Action>> rows = new List<KeyValuePair<Action<bool>, Action>>(); int row_ = -1; // for the arrow keys (DockExtras.cs)
        public void Move(int step) { if (rows.Count == 0) return; if (row_ >= 0) rows[row_].Key(false); row_ = row_ < 0 ? step > 0 ? 0 : rows.Count - 1 : (row_ + step + rows.Count) % rows.Count; rows[row_].Key(true); }
        public void Run() { if (row_ < 0) return; var a = rows[row_].Value; Dismiss(); a(); }

        // below: under that point instead of above it.
        public DockMenu(List<Entry> entries, IntPtr owner, int cx, int bottom, MonitorInfo mon, Action closed, bool below = false)
        {
            this.closed = closed;
            var list = new StackPanel { Margin = new Thickness(5) };
            bool marks = entries.Any(e => e != null && e.Mark != null);
            foreach (var e in entries)
            {
                if (e == null) { list.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(10, 5, 10, 5) }); continue; }
                if (e.Head) { list.Children.Add(new MacText { Text = e.Text, FontFamily = Theme.Font, FontSize = Theme.CaptionSize, FontWeight = FontWeights.SemiBold, Foreground = Theme.SubText, Margin = new Thickness(marks ? 28 : 10, 5, 14, 3), MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis }); continue; }
                var x = e;
                var row = new Grid { Opacity = e.Enabled ? 1 : Theme.DisabledOpacity }; Action<Brush> ink = delegate (Brush c) { foreach (MacText t in row.Children) t.Foreground = c; };
                row.Children.Add(new MacText { Text = e.Mark ?? "", FontFamily = Theme.Font, FontSize = 12, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center });
                row.Children.Add(new MacText { Text = e.Text, FontFamily = Theme.Font, FontSize = 13, Foreground = Theme.Text, Margin = new Thickness(marks ? 18 : 0, 0, 0, 0), MaxWidth = 340, TextTrimming = TextTrimming.CharacterEllipsis, TipWhenTrimmed = true, VerticalAlignment = VerticalAlignment.Center });
                var b = new Border { Child = row, CornerRadius = new CornerRadius(5), Padding = new Thickness(10, 4, 14, 4), Background = Brushes.Transparent };
                if (e.Enabled)
                {
                    b.MouseEnter += delegate { b.Background = Theme.Selection; ink(Theme.OnAccent); }; b.MouseLeave += delegate { b.Background = Brushes.Transparent; ink(Theme.Text); };
                    b.MouseLeftButtonDown += delegate { b.Background = MenuBarModule.FlatButton.Deeper(Theme.Selection); };
                    b.MouseLeftButtonUp += delegate { Dismiss(); x.Do(); };
                    rows.Add(new KeyValuePair<Action<bool>, Action>(delegate (bool on) { b.Background = on ? Theme.Selection : Brushes.Transparent; ink(on ? Theme.OnAccent : Theme.Text); if (on) b.BringIntoView(); }, x.Do));
                }
                list.Children.Add(b);
            }
            // A long list on a low screen is scrolled.
            var room = new ScrollViewer { Content = list, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = Math.Max(120, ((below ? mon.Bounds.Bottom : bottom) - mon.Bounds.Top) / mon.Scale - 12) }; room.Resources[typeof(System.Windows.Controls.Primitives.ScrollBar)] = SettingsWindow.ScrollStyle();
            var root = new Border
            {
                Child = room, Background = Theme.Menu, BorderBrush = Theme.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Theme.CardRadius), MinWidth = 180, Margin = new Thickness(14),
                Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Direction = 270, Opacity = Theme.Pick(0.36, 0.22) }
            };
            w = new Window
            {
                Title = "Dock menu", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false, ShowActivated = false, Topmost = true, SizeToContent = SizeToContent.WidthAndHeight, Content = root, UseLayoutRounding = true
            };
            var wih = new WindowInteropHelper(w) { Owner = owner }; h = wih.EnsureHandle(); Native.MakeOverlay(h, false);
            HwndSource.FromHwnd(h).AddHook(delegate (IntPtr a, int msg, IntPtr b, IntPtr c, ref bool handled) { if (msg == 0x21) { handled = true; return new IntPtr(3); } return IntPtr.Zero; });
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double k = mon.Scale; // it is made on the main monitor and takes the scale of this one when it gets there
            int pw = (int)Math.Ceiling(root.DesiredSize.Width * k), ph = (int)Math.Ceiling(root.DesiredSize.Height * k), pad = (int)(14 * k);
            int left = Math.Max(mon.Bounds.Left, Math.Min(mon.Bounds.Right - pw, cx - pw / 2));
            Native.SetWindowPos(h, Native.HWND_TOPMOST, left, below ? Math.Min(bottom - pad, mon.Bounds.Bottom - ph + pad) : bottom - ph + pad, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            w.Show();
            buttons.Poll(); DockNative.GetAsyncKeyState(0x1B); // forget earlier presses
            Shell.ForegroundChanged += Dismiss;
            poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) }; poll.Tick += delegate { Poll(); }; poll.Start();
        }
        void Poll()
        {
            if (DockNative.GetAsyncKeyState(0x1B) != 0 || buttons.Poll() && !Inside()) Dismiss();
        }
        bool Inside() { POINT p; RECT r; Native.GetCursorPos(out p); Native.GetWindowRect(h, out r); return p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom && DockNative.WindowFromPoint(p) == h; }
        public void Dismiss()
        {
            if (done) return; done = true;
            poll.Stop(); Shell.ForegroundChanged -= Dismiss; w.Close(); closed();
        }
    }

    // ==================================================================== background thread
    class DockWorker
    {
        readonly BlockingCollection<Action> q = new BlockingCollection<Action>(); readonly Thread thread;
        public DockWorker()
        {
            var t = new Thread(delegate ()
            {
                foreach (var a in q.GetConsumingEnumerable()) try { a(); } catch (Exception e) { Log.Error("dock worker", e); }
                Dispatcher.CurrentDispatcher.InvokeShutdown(); // icon rendering creates a dispatcher here
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Name = "Dock"; t.Start(); thread = t;
        }
        public bool Join(int ms) { return thread.Join(ms); }
        public void Post(Action a) { try { q.Add(a); } catch (InvalidOperationException) { } }
        public void Stop() { q.CompleteAdding(); }
    }

    class DockWin
    {
        public IntPtr Handle; public string Title, Exe, Aumid, Proc, Name, Args, Icon;
        public string Key
        {
            get
            {
                if (Aumid != null && (Aumid.Contains("!") || Aumid.Contains("_crx_"))) return "a:" + Aumid.ToLowerInvariant();
                if (DockModule.Profile(Aumid)) return "u:" + Aumid.ToLowerInvariant();
                return Exe != null ? "e:" + Exe.ToLowerInvariant() : "p:" + (Proc ?? Handle.ToString());
            }
        }
    }

    // ==================================================================== pins and dock.json
    class DockPin
    {
        public string Name, Launch, Target, Args, Aumid, Icon;
        public string LaunchPath { get { return Path.Combine(Log.Dir, Launch); } }
    }

    static class DockPins
    {
        static string FileName { get { return Path.Combine(Log.Dir, "dock.json"); } }

        // A slow window scan must not delay a pin change. Only the last order matters, even across a quick restart of the Dock.
        static readonly object files = new object(); static readonly ManualResetEventSlim saved = new ManualResetEventSlim(true); static List<DockPin> latest;
        public static void Queue(List<DockPin> pins)
        {
            lock (saved) { latest = pins; if (!saved.IsSet) return; saved.Reset(); }
            ThreadPool.QueueUserWorkItem(delegate
            {
                for (;;)
                {
                    List<DockPin> l; lock (saved) { l = latest; latest = null; if (l == null) { saved.Set(); return; } }
                    try { lock (files) Save(l); } catch (Exception e) { Log.Error("dock pins", e); }
                }
            });
        }
        public static void Flush() { saved.Wait(1500); }
        public static List<DockPin> Load()
        {
            saved.Wait();
            lock (files)
            {
                string data = null;
                for (int n = 0; ; n++)
                {
                    try { data = File.ReadAllText(FileName, Encoding.UTF8); break; }
                    catch (FileNotFoundException) { break; }
                    catch (Exception e) when (n < 12 && (e is IOException || e is UnauthorizedAccessException)) { Thread.Sleep(250); }
                }
                if (data != null)
                {
                    try { return Parse(data); }
                    catch (Exception e) when (e is FormatException || e is IndexOutOfRangeException || e is ArgumentOutOfRangeException)
                    {
                        Log.Error("dock pins", e); File.Copy(FileName, FileName + ".bad", true);
                    }
                }
                var l = Import(); Save(l); return l;
            }
        }

        // A program or a shortcut to one, dropped on the Dock. null: it is neither. On a worker thread.
        public static DockPin FromFile(string f)
        {
            string name = Path.GetFileNameWithoutExtension(f), id;
            if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                if (!File.Exists(f)) return null; try { string s = FileVersionInfo.GetVersionInfo(f).FileDescription; if (!string.IsNullOrWhiteSpace(s)) name = s.Trim(); } catch (Exception) { } return new DockPin { Name = name, Target = f };
            }
            if (!f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return null; var e = JumpList.Shortcut(f, out id); if (e == null) return null;
            if (id != null && id.Contains("!")) return new DockPin { Name = name, Aumid = id };
            if (e.Path == null || !e.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(e.Path)) return null;
            string copies = Path.Combine(Log.Dir, "pins"), file = name + ".lnk"; Directory.CreateDirectory(copies); for (int n = 2; File.Exists(Path.Combine(copies, file)); n++) file = name + " " + n + ".lnk"; // the file of another pin stays as it is
            File.Copy(f, Path.Combine(copies, file)); return new DockPin { Name = name, Target = e.Path, Args = e.Args, Aumid = id, Launch = "pins\\" + file };
        }

        // The user's taskbar pins, in taskbar order, File Explorer first. Read only; shortcuts are copied next to the exe.
        static List<DockPin> Import()
        {
            var found = new List<KeyValuePair<int, DockPin>>();
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            string[] order = new string[2];
            try
            {
                var b = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband", "Favorites", null) as byte[];
                if (b != null) for (int o = 0; o < 2; o++) order[o] = Encoding.Unicode.GetString(b, o, (b.Length - o) & ~1);
            }
            catch (Exception e) { Log.Error("taskband", e); }
            Func<string, int> at = delegate (string s)
            {
                int best = int.MaxValue; foreach (string t in order) { int n = t == null ? -1 : t.IndexOf(s, StringComparison.OrdinalIgnoreCase); if (n >= 0) best = Math.Min(best, n); }
                return best;
            };
            if (Directory.Exists(dir))
            {
                dynamic sh = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")); dynamic folder = sh.NameSpace(dir);
                string copies = Path.Combine(Log.Dir, "pins"); Directory.CreateDirectory(copies);
                foreach (string f in Directory.GetFiles(dir, "*.lnk"))
                {
                    try
                    {
                        dynamic i = folder.ParseName(Path.GetFileName(f));
                        var p = new DockPin { Name = Path.GetFileNameWithoutExtension(f), Target = i.ExtendedProperty("System.Link.TargetParsingPath") as string, Args = i.ExtendedProperty("System.Link.Arguments") as string, Aumid = i.ExtendedProperty("System.AppUserModel.ID") as string };
                        if (p.Aumid == "Microsoft.Windows.Explorer") { p = Explorer(); found.Add(new KeyValuePair<int, DockPin>(-1, p)); continue; }
                        if (p.Target != null && p.Target.IndexOf('\\') < 0) p.Target = null;
                        if (p.Target != null && !File.Exists(p.Target)) { Log.Write("dock: pin skipped, no file"); continue; }
                        File.Copy(f, Path.Combine(copies, Path.GetFileName(f)), true); p.Launch = "pins\\" + Path.GetFileName(f); // relative to the exe
                        found.Add(new KeyValuePair<int, DockPin>(at(Path.GetFileName(f)), p));
                    }
                    catch (Exception e) { Log.Error("pin", e); }
                }
            }
            if (!found.Any(x => x.Key == -1)) found.Add(new KeyValuePair<int, DockPin>(-1, Explorer()));
            // Packaged apps are pinned without a shortcut file.
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string t in order.Where(x => x != null))
                foreach (Match m in Regex.Matches(t, @"[A-Za-z0-9.\-]+_[a-z0-9]{13}![A-Za-z0-9.\-_]+"))
                {
                    if (!seen.Add(m.Value)) continue;
                    string name = DockShell.DisplayName("shell:AppsFolder\\" + m.Value); if (name == null) continue; // not installed
                    found.Add(new KeyValuePair<int, DockPin>(at(m.Value), new DockPin { Name = name, Aumid = m.Value }));
                }
            return found.OrderBy(x => x.Key).Select(x => x.Value).ToList();
        }
        static DockPin Explorer() { return new DockPin { Name = "Проводник", Target = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), Aumid = "Microsoft.Windows.Explorer" }; }

        public static void Save(List<DockPin> pins)
        {
            var s = new StringBuilder("{ \"pins\": [\r\n");
            for (int i = 0; i < pins.Count; i++)
            {
                var p = pins[i]; var f = new List<string>();
                Action<string, string> add = delegate (string k, string v) { if (!string.IsNullOrEmpty(v)) f.Add(Quote(k) + ": " + Quote(v)); };
                add("name", p.Name); add("launch", p.Launch); add("target", p.Target); add("args", p.Args); add("aumid", p.Aumid); add("icon", p.Icon);
                s.Append("  { ").Append(string.Join(", ", f)).Append(i + 1 < pins.Count ? " },\r\n" : " }\r\n");
            }
            string tmp = FileName + ".tmp"; var bytes = new UTF8Encoding(false).GetBytes(s.Append("] }\r\n").ToString());
            using (var o = new FileStream(tmp, FileMode.Create)) { o.Write(bytes, 0, bytes.Length); o.Flush(true); } // on disk before the old file goes
            if (File.Exists(FileName)) File.Replace(tmp, FileName, null); else File.Move(tmp, FileName);
        }
        static string Quote(string v)
        {
            var s = new StringBuilder("\"");
            foreach (char c in v) { if (c == '"' || c == '\\') s.Append('\\').Append(c); else if (c < 32) s.Append("\\u").Append(((int)c).ToString("x4")); else s.Append(c); }
            return s.Append('"').ToString();
        }
        // Reads what Save writes: a list of flat objects with string values.
        static List<DockPin> Parse(string s)
        {
            var list = new List<DockPin>(); DockPin p = null; string key = null; bool value = false; int depth = 0;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '{') { if (++depth == 2) p = new DockPin(); key = null; value = false; }
                else if (c == '}') { if (depth-- == 2) { if (p.Target != null || p.Aumid != null || p.Launch != null) list.Add(p); p = null; } }
                else if (c == ':') value = true;
                else if (c == ',') { key = null; value = false; }
                else if (c == '"')
                {
                    var b = new StringBuilder();
                    for (i++; s[i] != '"'; i++)
                    {
                        if (s[i] != '\\') { b.Append(s[i]); continue; }
                        c = s[++i];
                        if (c == 'u') { b.Append((char)int.Parse(s.Substring(i + 1, 4), NumberStyles.HexNumber)); i += 4; }
                        else b.Append(c == 'n' ? '\n' : c == 't' ? '\t' : c == 'r' ? '\r' : c);
                    }
                    if (!value) { key = b.ToString(); continue; }
                    if (p == null) continue;
                    string v = b.ToString();
                    if (key == "name") p.Name = v; else if (key == "launch") p.Launch = v; else if (key == "target") p.Target = v; else if (key == "args") p.Args = v; else if (key == "aumid") p.Aumid = v; else if (key == "icon") p.Icon = v;
                }
            }
            if (depth != 0 || !s.Contains("\"pins\"")) throw new FormatException("damaged");
            return list;
        }
    }

    // ==================================================================== icons
    static class DockIcons
    {
        // Window handles and process IDs are short-lived keys. Drop both the picture and its request.
        internal static void Retain(Dictionary<string, BitmapSource> icons, HashSet<string> asked, IEnumerable<string> keys)
        {
            if (asked.Count == 0) return;
            var keep = new HashSet<string>(keys);
            asked.RemoveWhere(k => { if (keep.Contains(k)) return false; icons.Remove(k); return true; });
        }
        // Each request builds its own key. A reopened window can have an equal one.
        internal static bool Current(HashSet<string> asked, string key)
        {
            string request; return asked.TryGetValue(key, out request) && ReferenceEquals(request, key);
        }
        public static BitmapSource[] App(List<string> names, IntPtr window, int rest, int big)
        {
            BitmapSource b = null;
            foreach (string n in names)
            {
                b = Icons.Load(n, 256, 4); if (b == null) continue;
                Int32Rect r = Content(b);
                if (r.Width == 0) { b = null; continue; }
                // Icons without a large image come back as a small picture on a 256 px canvas.
                // Some have a thin frame at its edge, so the frame does not count.
                if (Math.Max(r.Width, r.Height) > 100 && b.PixelWidth == 256 && b.PixelHeight == 256) { var q = Content(new CroppedBitmap(b, new Int32Rect(16, 16, 224, 224))); if (q.Width > 0 && Math.Max(q.Width, q.Height) <= 100) r = q; }
                if (Math.Max(r.Width, r.Height) <= 100) b = Icons.Load(n, 48, 4) ?? b;
                break;
            }
            if (b == null && window != IntPtr.Zero)
            {
                IntPtr h = DockNative.GetClassLongPtr(window, -14); // GCLP_HICON, for windows whose file we cannot see
                if (h != IntPtr.Zero) try { b = Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); } catch { }
            }
            return b == null ? new BitmapSource[2] : Pair(b, rest, big);
        }
        public static BitmapSource[] Stock(int id, int rest, int big)
        {
            var i = new DockNative.SHSTOCKICONINFO { Size = Marshal.SizeOf(typeof(DockNative.SHSTOCKICONINFO)) }; IntPtr h; uint n;
            if (DockNative.SHGetStockIconInfo(id, 0, ref i) == 0 && DockNative.PrivateExtractIcons(i.Path, i.Icon, 256, 256, out h, out n, 1, 0) > 0 && h != IntPtr.Zero)
                try { return Pair(Imaging.CreateBitmapSourceFromHIcon(h, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), rest, big, true); }
                finally { DockNative.DestroyIcon(h); }
            return App(new List<string> { "shell:RecycleBinFolder" }, IntPtr.Zero, rest, big);
        }
        // Bounds of the visible pixels, so every icon can be drawn at the same visual size.
        static Int32Rect Content(BitmapSource b)
        {
            if (b.Format != PixelFormats.Pbgra32 && b.Format != PixelFormats.Bgra32) return new Int32Rect(0, 0, b.PixelWidth, b.PixelHeight);
            int w = b.PixelWidth, h = b.PixelHeight, l = w, t = h, r = -1, m = -1; var px = new byte[w * h * 4]; b.CopyPixels(px, w * 4, 0);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (px[(y * w + x) * 4 + 3] > 24) { if (x < l) l = x; if (x > r) r = x; if (y < t) t = y; m = y; }
            return r < 0 ? Int32Rect.Empty : new Int32Rect(l, t, r - l + 1, m - t + 1);
        }
        static BitmapSource[] Pair(BitmapSource b, int rest, int big, bool asIs = false)
        {
            Int32Rect r = Content(b); if (r.Width == 0) return new BitmapSource[2];
            BitmapSource c = new CroppedBitmap(b, r), small;
            if (asIs || !Features.Active("icons")) { small = Scale(c, rest); return new[] { small, big == rest ? small : Scale(c, big) }; }
            var look = Look(c); if (look == Form.Round) { var f = Spread(c); if (f != null) { c = f; look = Form.Square; } else look = Pale(c) ? Form.FreeOnDark : look; }
            small = Tile(c, look, rest); return new[] { small, big == rest ? small : Tile(c, look, big) };
        }

        // ---------------------------------------------------------------- Mac shape
        // Every icon becomes the same rounded square. A picture that is one already fills it. So does a disc with a ground of its own
        // (Telegram, Discord, Spotify): the ground goes on into the corners. Anything else lies on a plate, light or dark, whichever it stands out from.
        static bool Pale(BitmapSource c)
        {
            var b = new FormatConvertedBitmap(c, PixelFormats.Pbgra32, null, 0); var p = new byte[b.PixelWidth * b.PixelHeight * 4]; b.CopyPixels(p, b.PixelWidth * 4, 0); double sum = 0, light = 0;
            for (int i = 0; i < p.Length; i += 4) { sum += p[i + 3] / 255.0; light += 0.0722 * p[i] + 0.7152 * p[i + 1] + 0.2126 * p[i + 2]; } return light / (Math.Max(1, sum) * 255) > 0.80;
        }
        // The disc as a full square, or null when its edge has no single ground (Chrome). The ground may be a gradient: a plane is laid
        // through the colours along the edge, and what does not fit it (the arm in the sign of Steam) is left out.
        static BitmapSource Spread(BitmapSource s)
        {
            var b = new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0); int w = b.PixelWidth, h = b.PixelHeight; var p = new byte[w * h * 4]; b.CopyPixels(p, w * 4, 0); double cx = (w - 1) / 2.0, cy = (h - 1) / 2.0, rx = w / 2.0, ry = h / 2.0;
            const int N = 360; var at = new double[N][]; var use = new bool[N]; var edge = new double[N + 1]; // edge: how far the shape reaches in this direction; 1 all around for a disc, more in the corners of a rounded square
            for (int i = 0; i < N; i++)
            {
                double a = i * 2 * Math.PI / N, x = Math.Cos(a), y = Math.Sin(a), e = Math.Min(1 / Math.Max(1e-9, Math.Abs(x)), 1 / Math.Max(1e-9, Math.Abs(y))); Func<double, int> spot = d => (Math.Max(0, Math.Min(h - 1, (int)Math.Round(cy + y * ry * d))) * w + Math.Max(0, Math.Min(w - 1, (int)Math.Round(cx + x * rx * d)))) * 4;
                while (e > 0.9 && p[spot(e) + 3] < 200) e -= 0.01; if (e <= 0.9) return null; edge[i] = e; int k = spot(e * 0.92); if (p[k + 3] < 200) return null;
                at[i] = new[] { x * e * 0.92, y * e * 0.92, p[k], p[k + 1], p[k + 2] }; use[i] = true;
            }
            edge[N] = edge[0];
            var m = new double[3, 3]; // for each colour: middle, slope along x, slope along y
            // The first guess is the median, so that a sign at the edge does not pull it away.
            for (int c = 0; c < 3; c++) { var v = at.Select(q => q[2 + c]).OrderBy(q => q).ToArray(); m[c, 0] = v[N / 2]; }
            for (int round = 0; round < 6; round++)
            {
                double limit = round == 0 ? 90 : round < 3 ? 48 : 26; int n = 0; for (int i = 0; i < N; i++) { double d = 0; for (int c = 0; c < 3; c++) d = Math.Max(d, Math.Abs(m[c, 0] + m[c, 1] * at[i][0] + m[c, 2] * at[i][1] - at[i][2 + c])); use[i] = d < limit; if (use[i]) n++; }
                if (n < N * 0.7) return null;
                double sx = 0, sy = 0, xx = 0, yy = 0, xy = 0; for (int i = 0; i < N; i++) if (use[i]) { sx += at[i][0]; sy += at[i][1]; } sx /= n; sy /= n; for (int i = 0; i < N; i++) if (use[i]) { double x = at[i][0] - sx, y = at[i][1] - sy; xx += x * x; yy += y * y; xy += x * y; }
                double det = xx * yy - xy * xy; if (det < 1e-6) return null;
                for (int c = 0; c < 3; c++) { double mean = 0, xv = 0, yv = 0; for (int i = 0; i < N; i++) if (use[i]) mean += at[i][2 + c]; mean /= n; for (int i = 0; i < N; i++) if (use[i]) { double v = at[i][2 + c] - mean; xv += (at[i][0] - sx) * v; yv += (at[i][1] - sy) * v; } double p1 = (xv * yy - yv * xy) / det, p2 = (yv * xx - xv * xy) / det; m[c, 0] = mean - p1 * sx - p2 * sy; m[c, 1] = p1; m[c, 2] = p2; }
            }
            if (0.0722 * m[0, 0] + 0.7152 * m[1, 0] + 0.2126 * m[2, 0] > 200 && !Pale(s)) return null; // a coloured disc in a white ring (OBS): that is a plate again
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                double u = (x - cx) / rx, v = (y - cy) / ry, r = Math.Sqrt(u * u + v * v), turn = Math.Atan2(v, u) / (2 * Math.PI) * N; if (turn < 0) turn += N; int j = Math.Min(N - 1, (int)turn); r /= edge[j] + (edge[j + 1] - edge[j]) * (turn - j); int k = (y * w + x) * 4; double keep = (r < 0.90 ? 1 : r > 0.96 ? 0 : (0.96 - r) / 0.06) * p[k + 3] / 255; if (keep >= 1) continue; double g = r > 1 ? 1 / r : 1; // beyond the edge the gradient stops
                for (int c = 0; c < 3; c++) p[k + c] = (byte)Math.Max(0, Math.Min(255, Math.Round(keep * p[k + c] + (1 - keep) * (m[c, 0] + (m[c, 1] * u + m[c, 2] * v) * g)))); p[k + 3] = 255;
            }
            var o = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, p, w * 4); o.Freeze(); return o;
        }
        enum Form { Square, Round, Free, FreeOnDark }
        static Form Look(BitmapSource c)
        {
            var b = new FormatConvertedBitmap(c, PixelFormats.Pbgra32, null, 0); int w = b.PixelWidth, h = b.PixelHeight; var p = new byte[w * h * 4]; b.CopyPixels(p, w * 4, 0);
            Func<double, double, bool> solid = (x, y) => p[((int)(y * (h - 1)) * w + (int)(x * (w - 1))) * 4 + 3] > 200;
            double full = 0, light = 0, sum = 0; for (int i = 0; i < p.Length; i += 4) { double a = p[i + 3] / 255.0; if (a > 0.78) full++; sum += a; light += 0.0722 * p[i] + 0.7152 * p[i + 1] + 0.2126 * p[i + 2]; }
            full /= w * h; double aspect = w / (double)h; light /= Math.Max(1, sum) * 255;
            // The outline is a rounded square: all of it is filled except the very corners.
            bool sides = true; for (double t = 0.24; t <= 0.77; t += 0.13) sides &= solid(t, 0.03) && solid(t, 0.97) && solid(0.03, t) && solid(0.97, t);
            if (aspect > 0.94 && aspect < 1.06 && full > 0.88 && sides) return Form.Square;
            bool round = aspect > 0.95 && aspect < 1.05 && full > 0.74 && solid(0.5, 0.02) && solid(0.5, 0.98) && solid(0.02, 0.5) && solid(0.98, 0.5) && solid(0.16, 0.16) && solid(0.84, 0.84);
            return round ? Form.Round : light > 0.80 ? Form.FreeOnDark : Form.Free;
        }
        static readonly Brush Light = Plate(0xFF, 0xFF, 0xFF, 0xDF, 0xE1, 0xE7), Dark = Plate(0x4A, 0x4A, 0x50, 0x1F, 0x1F, 0x24);
        static readonly Pen Rim = RimPen();
        static Brush Plate(byte r, byte g, byte b, byte r2, byte g2, byte b2) { var x = new LinearGradientBrush(Color.FromRgb(r, g, b), Color.FromRgb(r2, g2, b2), 90); x.Freeze(); return x; }
        static Pen RimPen() { var p = new Pen(Theme.Frozen(0x2E, 0xFF, 0xFF, 0xFF), 1.2); p.Freeze(); return p; }
        static BitmapSource Tile(BitmapSource b, Form form, int size)
        {
            var v = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality); double u = size / 100.0; var box = new Rect(3.5, 3.5, 93, 93);
            using (var dc = v.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(u, u));
                if (form == Form.Square)
                {
                    // A little larger than the outline, so that soft or differently rounded edges do not show.
                    int e = (int)Math.Floor(size * 0.02), n = size - 2 * e;
                    dc.Pop(); dc.PushClip(new RectangleGeometry(new Rect(3.5 * u, 3.5 * u, 93 * u, 93 * u), 21 * u, 21 * u)); dc.DrawImage(Resize(b, n, n), new Rect(e, e, n, n)); dc.Pop(); dc.PushTransform(new ScaleTransform(u, u));
                }
                else
                {
                    dc.DrawRoundedRectangle(form == Form.FreeOnDark ? Dark : Light, null, box, 21, 21);
                    dc.Pop(); Centre(dc, b, size, (form == Form.Round ? 0.76 : 0.70) * size); dc.PushTransform(new ScaleTransform(u, u));
                }
                if (form == Form.FreeOnDark) dc.DrawRoundedRectangle(null, Rim, new Rect(4.1, 4.1, 91.8, 91.8), 20.4, 20.4); // a picture that fills the shape gets no line around it
            }
            return Render(v, size);
        }
        static BitmapSource Scale(BitmapSource b, int size)
        {
            var v = new DrawingVisual(); using (var dc = v.RenderOpen()) Centre(dc, b, size, size * 0.93); return Render(v, size);
        }
        // Largest side "side", in the middle of a square of the given size, on whole pixels.
        static void Centre(DrawingContext dc, BitmapSource b, int size, double side)
        {
            double k = side / Math.Max(b.PixelWidth, b.PixelHeight); Func<int, int> even = n => { int r = Math.Max(1, (int)Math.Round(n * k)); return (r - size) % 2 == 0 ? r : r + (n * k > r ? 1 : -1); };
            int w = Math.Max(1, even(b.PixelWidth)), h = Math.Max(1, even(b.PixelHeight)); dc.DrawImage(Resize(b, w, h), new Rect((size - w) / 2, (size - h) / 2, w, h));
        }
        // WPF skips pixels when it makes a picture several times smaller: circles get corners and thin edges vanish.
        // Here every source pixel counts (Lanczos filter, on premultiplied colour).
        internal static BitmapSource Resize(BitmapSource s, int w, int h)
        {
            var b = new FormatConvertedBitmap(s, PixelFormats.Pbgra32, null, 0); int sw = b.PixelWidth, sh = b.PixelHeight; if (sw == w && sh == h) { b.Freeze(); return b; }
            if (src == null || src.Length < sw * sh * 4) src = new byte[sw * sh * 4]; if (half == null || half.Length < w * sh * 4) half = new float[w * sh * 4]; // large arrays: used again, or hundreds of icons leave the memory full of holes
            var p = src; var mid = half; b.CopyPixels(p, sw * 4, 0); var o = new byte[w * h * 4]; int[] at; float[][] f;
            Filter(sw, w, out at, out f);
            for (int y = 0; y < sh; y++) for (int x = 0; x < w; x++) for (int c = 0; c < 4; c++) { float v = 0; var q = f[x]; int i = (y * sw + at[x]) * 4 + c; for (int j = 0; j < q.Length; j++, i += 4) v += q[j] * p[i]; mid[(y * w + x) * 4 + c] = v; }
            Filter(sh, h, out at, out f); var t = new float[4];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                var q = f[y]; for (int c = 0; c < 4; c++) { float v = 0; int i = (at[y] * w + x) * 4 + c; for (int j = 0; j < q.Length; j++, i += w * 4) v += q[j] * mid[i]; t[c] = v; }
                float a = Math.Max(0, Math.Min(255, t[3])); int k = (y * w + x) * 4; for (int c = 0; c < 3; c++) o[k + c] = (byte)(Math.Max(0, Math.Min(a, t[c])) + 0.5f); o[k + 3] = (byte)(a + 0.5f);
            }
            var r = BitmapSource.Create(w, h, 96, 96, PixelFormats.Pbgra32, null, o, w * 4); r.Freeze(); return r;
        }
        [ThreadStatic] static byte[] src; [ThreadStatic] static float[] half;
        static void Filter(int from, int to, out int[] at, out float[][] f)
        {
            const double lobes = 2; double k = from / (double)to, wide = Math.Max(1, k); at = new int[to]; f = new float[to][];
            for (int i = 0; i < to; i++)
            {
                double m = (i + 0.5) * k - 0.5; int a = Math.Max(0, (int)Math.Ceiling(m - lobes * wide)), b = Math.Min(from - 1, (int)Math.Floor(m + lobes * wide)); var q = new double[b - a + 1]; double sum = 0;
                for (int j = a; j <= b; j++) { double x = Math.Abs(j - m) / wide * Math.PI, v = x < 1e-6 ? 1 : x >= lobes * Math.PI ? 0 : Math.Sin(x) / x * Math.Sin(x / lobes) / (x / lobes); q[j - a] = v; sum += v; }
                at[i] = a; f[i] = q.Select(v => (float)(v / sum)).ToArray();
            }
        }
        static BitmapSource Render(Visual v, int size) { var t = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32); t.Render(v); t.Freeze(); return t; }

        public static BitmapSource[] Overview(int rest, int big)
        {
            Func<int, BitmapSource> make = delegate (int size)
            {
                var v = new DrawingVisual(); double u = size / 100.0;
                using (var dc = v.RenderOpen())
                {
                    dc.PushTransform(new ScaleTransform(u, u));
                    dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0x4A, 0x4A, 0x58), Color.FromRgb(0x1E, 0x1E, 0x28), 90), null, new Rect(3.5, 3.5, 93, 93), 21, 21);
                    dc.DrawRoundedRectangle(Theme.Frozen(255, 0x64, 0xD2, 0xFF), null, new Rect(17, 23, 38, 27), 5, 5);
                    dc.DrawRoundedRectangle(Theme.Frozen(255, 0xFF, 0xFF, 0xFF), null, new Rect(60, 23, 23, 27), 5, 5);
                    dc.DrawRoundedRectangle(Theme.Frozen(255, 0xFF, 0xFF, 0xFF), null, new Rect(17, 55, 23, 22), 5, 5);
                    dc.DrawRoundedRectangle(Theme.Frozen(255, 0x0A, 0x84, 0xFF), null, new Rect(45, 55, 38, 22), 5, 5);
                }
                return Render(v, size);
            };
            return new[] { make(rest), make(big) };
        }
        // The first button when Launchpad is off: four squares, it opens the Windows Start menu.
        public static BitmapSource[] StartButton(int rest, int big)
        {
            Func<int, BitmapSource> make = delegate (int size)
            {
                var v = new DrawingVisual(); double u = size / 100.0;
                using (var dc = v.RenderOpen())
                {
                    dc.PushTransform(new ScaleTransform(u, u));
                    dc.DrawRoundedRectangle(new LinearGradientBrush(Color.FromRgb(0xF7, 0xF9, 0xFC), Color.FromRgb(0xCF, 0xD6, 0xE2), 90), null, new Rect(3.5, 3.5, 93, 93), 21, 21);
                    for (int i = 0; i < 4; i++) dc.DrawRoundedRectangle(Theme.Frozen(255, 0x0A, 0x78, 0xD4), null, new Rect(25 + i % 2 * 26, 25 + i / 2 * 26, 24, 24), 2, 2);
                }
                return Render(v, size);
            };
            return new[] { make(rest), make(big) };
        }
        public static BitmapSource[] Launchpad(int rest, int big)
        {
            return new[] { Resize(AppMark.Source, rest, rest), Resize(AppMark.Source, big, big) };
        }
    }

    // ==================================================================== shell operations
    static class DockShell
    {
        static readonly ConcurrentDictionary<string, string> packages = new ConcurrentDictionary<string, string>(), names = new ConcurrentDictionary<string, string>();

        public static List<DockWin> Scan()
        {
            var list = new List<DockWin>();
            foreach (var w in Shell.Windows())
            {
                // Windows puts a picture of its own in the place of a window that does not answer.
                if (Native.Class(w.Handle) == "Ghost") { IntPtr real = DockNative.HungWindowFromGhostWindow(w.Handle); if (real == IntPtr.Zero) continue; uint owner; Native.GetWindowThreadProcessId(real, out owner); w.Pid = owner; w.ExePath = Native.ProcessPath(owner); w.Aumid = Shell.WindowAumid(real); }
                var d = new DockWin { Handle = w.Handle, Title = w.Title, Exe = w.ExePath, Aumid = string.IsNullOrEmpty(w.Aumid) ? null : w.Aumid };
                if (d.Exe == null) d.Proc = ProcessName(w.Pid);
                else if (d.Exe.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase) >= 0) d.Aumid = PackageAumid(w.Pid, d.Exe) ?? d.Aumid;
                bool host = d.Exe != null && d.Exe.EndsWith("\\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase);
                if (host) { if (d.Aumid == null) continue; d.Exe = null; } // the frame of a UWP app that is starting
                d.Name = Name(d) ?? d.Title; if (DockModule.Profile(d.Aumid)) Profile(d); list.Add(d);
            }
            return list;
        }
        // A browser tells Windows how to start this profile again, its picture and its name. Only taken when that starts the same program.
        static void Profile(DockWin d)
        {
            string command = Shell.WindowText(d.Handle, 2), icon = Shell.WindowText(d.Handle, 3), name = Shell.WindowText(d.Handle, 4); if (command == null || d.Exe == null) return;
            var m = Regex.Match(command, "^\\s*(?:\"([^\"]+)\"|(\\S+))\\s*(.*)$"); if (!m.Success || !string.Equals(m.Groups[1].Value + m.Groups[2].Value, d.Exe, StringComparison.OrdinalIgnoreCase)) return;
            d.Args = m.Groups[3].Value; if (!string.IsNullOrWhiteSpace(name)) d.Name = name;
            if (icon != null) { icon = Regex.Replace(icon, ",-?\\d+$", ""); if (icon.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) d.Icon = icon; }
        }
        static string Name(DockWin d)
        {
            string key = d.Key, n; if (names.TryGetValue(key, out n)) return n;
            if (key[0] == 'a') n = DisplayName("shell:AppsFolder\\" + d.Aumid);
            if (n == null && d.Exe != null)
            {
                try { n = FileVersionInfo.GetVersionInfo(d.Exe).FileDescription; } catch { }
                if (string.IsNullOrWhiteSpace(n)) n = Path.GetFileNameWithoutExtension(d.Exe);
            }
            return names[key] = n ?? d.Proc;
        }
        // Name only, from the system process list; no handle to the (possibly elevated) process.
        static string ProcessName(uint pid) { try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return null; } }
        // Same access right as Core.ProcessPath: PROCESS_QUERY_LIMITED_INFORMATION.
        static string PackageAumid(uint pid, string exe)
        {
            string key = pid + "|" + exe, r; if (packages.TryGetValue(key, out r)) return r;
            IntPtr p = Native.OpenProcess(0x1000, false, pid);
            if (p != IntPtr.Zero)
                try { int n = 512; var s = new StringBuilder(n); if (DockNative.GetApplicationUserModelId(p, ref n, s) == 0) r = s.ToString(); }
                finally { Native.CloseHandle(p); }
            return packages[key] = r;
        }
        public static string DisplayName(string parsing)
        {
            Guid iid = typeof(DockNative.IShellItem).GUID; DockNative.IShellItem i;
            if (DockNative.SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref iid, out i) != 0 || i == null) return null;
            try
            {
                IntPtr p; if (i.GetDisplayName(0, out p) != 0) return null;
                try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
            }
            finally { Marshal.ReleaseComObject(i); }
        }

        public static void Start(string file, string args, string verb = null)
        {
            string dir = null; try { if (Path.IsPathRooted(file)) dir = Path.GetDirectoryName(file); } catch (ArgumentException) { }
            Native.Open(file, args, dir, verb);
        }
        public static void Launch(DockPin p, string verb = null)
        {
            if (p.Launch != null && File.Exists(p.LaunchPath)) Start(p.LaunchPath, null, verb);
            else if (p.Aumid != null && p.Aumid.Contains("!")) Start("shell:AppsFolder\\" + p.Aumid, null, verb);
            else if (p.Target != null) Start(p.Target, p.Args, verb);
            else throw new FileNotFoundException("nothing to launch for " + p.Name);
        }
        // An entry of the program's own list (JumpList.cs).
        public static void Jump(DockPin p, string runningExe, JumpEntry e)
        {
            if (e.File != null) { OpenFiles(p, runningExe, new[] { e.File }); return; }
            if (e.Path != null) { Native.Open(e.Path, e.Args, e.Dir != null && Directory.Exists(e.Dir) ? e.Dir : null); return; }
            var m = (DockNative.IApplicationActivationManager)new DockNative.ApplicationActivationManager(); uint pid;
            try { Marshal.ThrowExceptionForHR(m.ActivateApplication(p.Aumid, e.Args, 0, out pid)); }
            finally { Marshal.ReleaseComObject(m); }
        }
        public static void OpenFiles(DockPin p, string runningExe, string[] files)
        {
            string quoted = string.Join(" ", files.Select(f => "\"" + f + "\""));
            if (p.Aumid != null && p.Aumid.Contains("!"))
            {
                var m = (DockNative.IApplicationActivationManager)new DockNative.ApplicationActivationManager(); uint pid;
                try
                {
                    foreach (string f in files)
                    {
                        Guid ii = typeof(DockNative.IShellItem).GUID, ia = new Guid("b63ea76d-1f85-456f-a19c-48159efa858b"); DockNative.IShellItem item; IntPtr arr;
                        Marshal.ThrowExceptionForHR(DockNative.SHCreateItemFromParsingName(f, IntPtr.Zero, ref ii, out item));
                        try { Marshal.ThrowExceptionForHR(DockNative.SHCreateShellItemArrayFromShellItem(item, ref ia, out arr)); }
                        finally { Marshal.ReleaseComObject(item); }
                        int hr; try { hr = m.ActivateForFile(p.Aumid, arr, null, out pid); } finally { Marshal.Release(arr); }
                        // The app has not registered this file type: pass the path as an argument instead.
                        if (hr != 0) Marshal.ThrowExceptionForHR(m.ActivateApplication(p.Aumid, "\"" + f + "\"", 0, out pid));
                    }
                }
                finally { Marshal.ReleaseComObject(m); }
                return;
            }
            string exe = runningExe ?? p.Target; if (exe == null) throw new FileNotFoundException("no program for " + p.Name);
            if (Path.GetFileName(exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
                foreach (string f in files) Start(exe, Directory.Exists(f) ? "\"" + f + "\"" : "/select,\"" + f + "\"");
            else Start(exe, DockModule.Profile(p.Aumid) && p.Args != null ? p.Args + " " + quoted : quoted);
        }

        // Looks for a first item only, so a large bin costs nothing.
        public static bool BinHasFiles()
        {
            string sid; using (var me = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = me.User.Value;
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string dir = d.Name + "$Recycle.Bin\\" + sid;
                    if (HasFiles(dir)) return true;
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            return false;
        }
        // Each deleted item is two files: $Iname says where it was, $Rname is the item itself. Windows can leave a lone $I behind and does not show it.
        internal static bool HasFiles(string dir)
        {
            return Directory.Exists(dir) && Directory.EnumerateFiles(dir, "$I*").Any(f => { string item = Path.Combine(dir, "$R" + Path.GetFileName(f).Substring(2)); return File.Exists(item) || Directory.Exists(item); });
        }
        // Moves files to the Recycle Bin. Returns a message when something was refused; never deletes for good.
        public static string Recycle(string[] files)
        {
            const string No = "Удаляется только навсегда, поэтому отменено";
            foreach (string f in files)
            {
                string root = Path.GetPathRoot(f);
                if (string.IsNullOrEmpty(root) || root.StartsWith("\\\\") || new DriveInfo(root).DriveType != DriveType.Fixed || string.Equals(root, f, StringComparison.OrdinalIgnoreCase)) return No;
            }
            var op = (DockNative.IFileOperation)new DockNative.FileOperation(); var sink = new RecycleSink(); uint cookie;
            try
            {
                Marshal.ThrowExceptionForHR(op.Advise(sink, out cookie));
                try
                {
                    // ALLOWUNDO, NOCONFIRMATION, WANTNUKEWARNING, RECYCLEONDELETE, ADDUNDORECORD
                    Marshal.ThrowExceptionForHR(op.SetOperationFlags(0x40 | 0x10 | 0x4000 | 0x00080000 | 0x20000000));
                    foreach (string f in files)
                    {
                        Guid iid = typeof(DockNative.IShellItem).GUID; DockNative.IShellItem i;
                        Marshal.ThrowExceptionForHR(DockNative.SHCreateItemFromParsingName(f, IntPtr.Zero, ref iid, out i));
                        try { Marshal.ThrowExceptionForHR(op.DeleteItem(i, null)); } finally { Marshal.ReleaseComObject(i); }
                    }
                    int hr = op.PerformOperations(); if (sink.Refused) return No;
                    Marshal.ThrowExceptionForHR(hr); return null;
                }
                finally { op.Unadvise(cookie); }
            }
            finally { Marshal.ReleaseComObject(op); }
        }
        [ClassInterface(ClassInterfaceType.None)]
        class RecycleSink : DockNative.IFileOperationProgressSink
        {
            public bool Refused;
            // TSF_DELETE_RECYCLE_IF_POSSIBLE is missing when Windows would delete permanently: stop that.
            public int PreDeleteItem(uint flags, IntPtr item) { if ((flags & 0x80) != 0) return 0; Refused = true; return unchecked((int)0x80004004); }
            public int StartOperations() { return 0; }
            public int FinishOperations(int hr) { return 0; }
            public int PreRenameItem(uint f, IntPtr i, IntPtr n) { return 0; }
            public int PostRenameItem(uint f, IntPtr i, IntPtr n, int hr, IntPtr c) { return 0; }
            public int PreMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n) { return 0; }
            public int PostMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n, int hr, IntPtr c) { return 0; }
            public int PreCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n) { return 0; }
            public int PostCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n, int hr, IntPtr c) { return 0; }
            public int PostDeleteItem(uint f, IntPtr i, int hr, IntPtr c) { return 0; }
            public int PreNewItem(uint f, IntPtr d, IntPtr n) { return 0; }
            public int PostNewItem(uint f, IntPtr d, IntPtr n, IntPtr t, uint a, int hr, IntPtr c) { return 0; }
            public int UpdateProgress(uint total, uint done) { return 0; }
            public int ResetTimer() { return 0; }
            public int PauseTimer() { return 0; }
            public int ResumeTimer() { return 0; }
        }
    }

    // ==================================================================== native declarations
    static class DockNative
    {
        [StructLayout(LayoutKind.Sequential)] public struct QUEUEOPTIONS { public int Size, ThreadType, Apartment; }
        [DllImport("CoreMessaging.dll")] public static extern int CreateDispatcherQueueController(QUEUEOPTIONS o, out IntPtr controller);
        [ComImport, Guid("29E691FA-4567-4DCA-B319-D0F207EB6807"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ICompositorDesktopInterop { [PreserveSig] int CreateDesktopWindowTarget(IntPtr h, [MarshalAs(UnmanagedType.Bool)] bool topmost, [MarshalAs(UnmanagedType.IInspectable)] out object target); }
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, uint key, byte alpha, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] public static extern IntPtr HungWindowFromGhostWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] public static extern bool RegisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool DeregisterShellHookWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "GetClassLongPtrW")] public static extern IntPtr GetClassLongPtr(IntPtr h, int i);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")] public static extern uint PrivateExtractIcons(string file, int index, int cx, int cy, out IntPtr icon, out uint id, uint n, uint flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern int GetApplicationUserModelId(IntPtr p, ref int n, StringBuilder s);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHGetStockIconInfo(int id, uint flags, ref SHSTOCKICONINFO i);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHEmptyRecycleBin(IntPtr h, string root, uint flags);
        [DllImport("shell32.dll")] public static extern int SHGetSpecialFolderLocation(IntPtr h, int csidl, out IntPtr pidl);
        [DllImport("shell32.dll")] public static extern uint SHChangeNotifyRegister(IntPtr h, int sources, int events, uint msg, int n, ref SHCHANGENOTIFYENTRY e);
        [DllImport("shell32.dll")] public static extern bool SHChangeNotifyDeregister(uint id);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHCreateItemFromParsingName(string name, IntPtr bc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem i);
        [DllImport("shell32.dll")] public static extern int SHCreateShellItemArrayFromShellItem(IShellItem i, ref Guid iid, out IntPtr a);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHSTOCKICONINFO { public int Size; public IntPtr HIcon; public int SysIndex, Icon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Path; }
        [StructLayout(LayoutKind.Sequential)] public struct SHCHANGENOTIFYENTRY { public IntPtr Pidl; [MarshalAs(UnmanagedType.Bool)] public bool Recursive; }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem
        {
            [PreserveSig] int BindToHandler(IntPtr bc, ref Guid h, ref Guid iid, out IntPtr p);
            [PreserveSig] int GetParent(out IntPtr p);
            [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
        }
        [ComImport, Guid("45BA127D-10A8-46EA-8AB7-56EA9078943C")] public class ApplicationActivationManager { }
        [ComImport, Guid("2e941141-7f97-4756-ba1d-9decde894a3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IApplicationActivationManager
        {
            [PreserveSig] int ActivateApplication([MarshalAs(UnmanagedType.LPWStr)] string aumid, [MarshalAs(UnmanagedType.LPWStr)] string args, int options, out uint pid);
            [PreserveSig] int ActivateForFile([MarshalAs(UnmanagedType.LPWStr)] string aumid, IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string verb, out uint pid);
        }
        [ComImport, Guid("3ad05575-8857-4850-9277-11b85bdb8e09")] public class FileOperation { }
        [ComImport, Guid("947aab5f-0a5c-4c13-b4d6-4bf7836fc9f8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileOperation
        {
            [PreserveSig] int Advise(IFileOperationProgressSink s, out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
            [PreserveSig] int SetOperationFlags(uint flags);
            void _SetProgressMessage(); void _SetProgressDialog(); void _SetProperties(); void _SetOwnerWindow(); void _ApplyPropertiesToItem(); void _ApplyPropertiesToItems();
            void _RenameItem(); void _RenameItems(); void _MoveItem(); void _MoveItems(); void _CopyItem(); void _CopyItems();
            [PreserveSig] int DeleteItem(IShellItem i, IFileOperationProgressSink s);
            void _DeleteItems(); void _NewItem();
            [PreserveSig] int PerformOperations();
        }
        [ComImport, Guid("04b0f1a7-9490-44bc-96e1-4296a31252e2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IFileOperationProgressSink
        {
            [PreserveSig] int StartOperations();
            [PreserveSig] int FinishOperations(int hr);
            [PreserveSig] int PreRenameItem(uint f, IntPtr i, IntPtr n);
            [PreserveSig] int PostRenameItem(uint f, IntPtr i, IntPtr n, int hr, IntPtr c);
            [PreserveSig] int PreMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n);
            [PreserveSig] int PostMoveItem(uint f, IntPtr i, IntPtr d, IntPtr n, int hr, IntPtr c);
            [PreserveSig] int PreCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n);
            [PreserveSig] int PostCopyItem(uint f, IntPtr i, IntPtr d, IntPtr n, int hr, IntPtr c);
            [PreserveSig] int PreDeleteItem(uint f, IntPtr i);
            [PreserveSig] int PostDeleteItem(uint f, IntPtr i, int hr, IntPtr c);
            [PreserveSig] int PreNewItem(uint f, IntPtr d, IntPtr n);
            [PreserveSig] int PostNewItem(uint f, IntPtr d, IntPtr n, IntPtr t, uint a, int hr, IntPtr c);
            [PreserveSig] int UpdateProgress(uint total, uint done);
            [PreserveSig] int ResetTimer();
            [PreserveSig] int PauseTimer();
            [PreserveSig] int ResumeTimer();
        }
    }
}
