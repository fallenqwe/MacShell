// Islands beside the Dock. The order in settings includes the Dock itself.
//   Island         what one of them knows and shows. Beside a Dock it has an IslandPlate: same glass, height and corners; goes where that Dock goes (DockModule.Moved). Never takes the focus.
//   PlayerModule   what one player plays, from the media sessions of Windows: SpotifyModule with its library, YandexModule without.
//   DiscordModule  the voice channel, microphone and sound, through DiscordLink.cs.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Media.Control;

namespace MacShell
{
    abstract class Island : IModule
    {
        internal const double High = 72, Gap = 10, Radius = Theme.PanelRadius, Pic = 52;
        static readonly List<Island> all = new List<Island>();
        // For a Dock: the mouse is on an island beside it, or the menu of one is open.
        public static bool Under(DockModule d, POINT p)
        {
            // Keep the gap to the bottom edge active, stopping at the next monitor.
            if (!d.Contains(p)) return false;
            foreach (var i in all)
                foreach (var q in i.plates)
                    if (q.Dock == d && q.Shown && p.Y >= q.At.Top &&
                        p.X >= q.At.Left - (i.OnLeft ? 0 : q.GapPx) &&
                        p.X < q.At.Right + (i.OnLeft ? q.GapPx : 0)) return true;
            return false;
        }
        public static bool Busy(DockModule d) { return all.Any(i => i.menu != null && i.used != null && i.used.Dock == d); }
        // Over a full-screen game the Dock stays while the user is in a window that belongs to an island, and goes with it when the game is in front again.
        // A press counts too: the menu of the Windows key goes at the press already, and the island has to be there for the release.
        public static bool Used(DockModule d) { return UsingWindow(d) || Recent(d); }
        internal static bool UsingWindow(DockModule d) { return all.Any(i => i.home?.Dock == d && i.Using); }
        internal static bool Recent(DockModule d) { return all.Any(i => i.plates.Any(p => p.Dock == d && unchecked((uint)(Environment.TickCount - p.Pressed)) < 700)); }
        internal static bool Captured(DockModule d)
        {
            foreach (var i in all) foreach (var p in i.plates)
                if (p.Dock == d && p.Shown && p.Panel.IsMouseCaptureWithin) return true;
            return false;
        }
        protected virtual bool Using { get { return false; } }

        // One island, one connection to its program, and a plate beside the main Dock or, with "widgetsAll", beside every one.
        protected readonly List<IslandPlate> plates = new List<IslandPlate>();
        IslandPlate used, home, making;                             // used: pressed last; home: its window was opened there; making: Build runs for it
        protected bool small; protected object parts;               // while Build runs: the plate is a narrow one; what of the content changes later by itself
        protected readonly Dispatcher ui = Dispatcher.CurrentDispatcher; protected volatile bool stopped; bool light; DockMenu menu;

        protected abstract string Id { get; }
        protected abstract string Title { get; }
        protected virtual string Whom { get { return Title; } }     // "Открыть …", "Запустить …"
        protected virtual string Closed { get { return "Не запущен"; } }
        int Position { get { return Features.Config.Position(Id); } }
        bool OnLeft { get { return Position < 0; } }
        protected abstract double Wide(bool small);
        protected virtual bool Off { get { return false; } }        // the program is closed: only its icon stays, the others get the room
        protected double Span(bool small) { return Off ? High : Wide(small); }
        protected abstract FrameworkElement Build();                // the content for the present state
        protected abstract void Begin();
        protected abstract void End();
        protected abstract void OpenApp();
        protected virtual void More(List<DockMenu.Entry> l) { }
        protected virtual void Seen(bool on) { }                    // the first plate has come, or the last one has gone
        protected virtual void Beside(bool on) { }                  // the plate where the window was opened has come or gone
        protected virtual void Wheel(double notches) { }
        protected virtual void Entered() { }
        // Where the window opens: above the plate that the user has pressed, else where it was before.
        protected IslandSpot Stand(bool user)
        {
            if (user && used != null && used.Shown) home = used;
            else if (home == null || !home.Shown) home = plates.FirstOrDefault(p => p.Shown) ?? home ?? plates.FirstOrDefault();
            return home == null ? new IslandSpot() : new IslandSpot { At = home.At, Monitor = home.Dock.Here.Monitor };
        }
        // The user has pressed another plate than the one the window stands above: it moves there.
        protected bool Elsewhere { get { return used != null && used.Shown && used != home; } }
        protected bool Covered { get { var m = home == null ? null : home.Dock.Here.Monitor; return m != null && Shell.IsFullscreen(m); } }

        // The two sides share a budget only when the complete row is centred.
        // Allocate whole compact plates first, then expand from the Dock out.
        // Work in physical pixels, rounding each independent HWND exactly once.
        internal sealed class Layout
        {
            readonly Dictionary<Island, int> widths = new Dictionary<Island, int>();
            public int Left, Right, Shift;
            public int Width(Island island) { int w; return widths.TryGetValue(island, out w) ? w : 0; }
            public Layout(IEnumerable<Island> widgets, int space, double unit, bool centered)
            {
                var ordered = widgets.OrderBy(i => Math.Abs(i.Position)).ToArray();
                int gap = (int)Math.Round(Gap * unit);
                foreach (bool full in new[] { false, true })
                foreach (var item in ordered)
                {
                    int current = Width(item);
                    if (full && current == 0) continue;
                    int next = (int)Math.Round(item.Span(!full) * unit);
                    int need = next - current + (full ? 0 : gap);
                    int free = centered ? space - Left - Right : space / 2 - (item.OnLeft ? Left : Right);
                    if (need <= 0 || need > free) continue;
                    widths[item] = next;
                    if (item.OnLeft) Left += need; else Right += need;
                }
                Shift = centered ? (Left - Right) / 2 : 0;
            }
        }
        internal static double Minimum { get { return all.Sum(i => Gap + i.Span(true)); } }
        internal static Layout Measure(int space, double unit) { return new Layout(all, space, unit, Features.Config.CenterPanel); }

        bool observing;
        protected virtual void Clients(ClientPresence apps) { }
        void Observe(bool on)
        {
            if (observing == on) return;
            observing = on;
            if (on) WidgetClients.Changed += Clients;
            else WidgetClients.Changed -= Clients;
        }
        static bool placing, repeat, everywhere;
        static string order;
        // All rows: a Dock has moved, come or gone, or an island needs another width.
        protected static void Reflow()
        {
            all.Sort((a, b) => Math.Abs(a.Position).CompareTo(Math.Abs(b.Position)));
            foreach (var dock in DockModule.WithWidgets) dock.AlignWidgets();
            MovePlates();
        }
        // Animation frames only move plates. The allocation is stable throughout hover and bounce.
        static void MovePlates()
        {
            if (placing) { repeat = true; return; }
            placing = true;
            try
            {
                do
                {
                    repeat = false; var docks = DockModule.WithWidgets; var rows = docks.Select(d => d.Here).ToList(); bool any = rows.Any(d => d.Visible);
                    // A temporarily crowded row must still learn when a program exits.
                    foreach (var i in all) { i.Gather(docks); i.Observe(any); }
                    for (int n = 0; n < rows.Count; n++)
                    {
                        int left = 0, right = 0;
                        foreach (var i in all)
                        {
                            var p = i.plates.First(q => q.Dock == docks[n]);
                            if (i.OnLeft) left += i.Place(p, rows[n], left);
                            else right += i.Place(p, rows[n], right);
                        }
                    }
                } while (repeat);
            }
            finally { placing = false; }
        }
        // A plate beside each of these Docks, and no other.
        void Gather(List<DockModule> docks)
        {
            foreach (var p in plates.Where(q => !docks.Contains(q.Dock)).ToList())
            {
                Hide(p); plates.Remove(p); p.Close(); if (used == p) used = null; if (home == p) home = null;
            }
            foreach (var d in docks) if (!plates.Any(p => p.Dock == d)) { var p = Make(d); plates.Add(p); Fill(p); }
        }
        IslandPlate Make(DockModule d)
        {
            var p = new IslandPlate(d); p.Open("MacShell " + Title, () => stopped);
            p.Panel.PreviewMouseLeftButtonDown += delegate { used = p; p.Press(); }; p.Panel.MouseRightButtonUp += delegate { Menu(p); }; p.Panel.MouseWheel += (s, e) => { e.Handled = true; Wheel(e.Delta / 120.0); }; p.Panel.MouseEnter += delegate { Entered(); };
            return p;
        }

        public void Start()
        {
            light = Theme.Light; everywhere = Features.Active("widgetsAll"); order = Features.Config.WidgetKey;
            all.Add(this);
            if (all.Count == 1) DockModule.Moved += MovePlates;
            Begin(); Features.Changed += OnFeatures; Reflow();
        }
        public void Stop()
        {
            if (stopped) return; stopped = true; Observe(false); all.Remove(this);
            if (all.Count == 0) DockModule.Moved -= MovePlates;
            Features.Changed -= OnFeatures; if (menu != null) menu.Dismiss();
            try { End(); } catch (Exception e) { Log.Error("island " + Id, e); }
            foreach (var p in plates) p.Close(); Reflow();
        }
        void OnFeatures()
        {
            if (stopped) return; if (light != Theme.Light) { light = Theme.Light; foreach (var p in plates) p.Dress(); Fill(); } Changed();
            if (everywhere != Features.Active("widgetsAll") || order != Features.Config.WidgetKey)
            {
                everywhere = Features.Active("widgetsAll"); order = Features.Config.WidgetKey; Reflow();
            }
        }
        protected virtual void Changed() { }
        protected void Fill() { foreach (var p in plates) Fill(p); }
        void Fill(IslandPlate p) { if (stopped) return; small = p.Small; parts = null; making = p; try { p.Panel.Child = Build(); } finally { making = null; } p.Parts = parts; }
        // A button of this plate also without the mouse, by a screen reader: the window opens here.
        protected Action From(Action click) { var p = making; return delegate { if (p != null) used = p; click(); }; }
        protected void ClientChanged()
        {
            Fill(); Reflow(); // a closed program takes less room
            if (!stopped) foreach (var p in plates) if (p.Shown && p.Panel.IsVisible) Motion.Card.Play(p.Panel.Child);
        }

        int Place(IslandPlate p, DockModule.Place_ d, int before)
        {
            if (!d.Visible) { Hide(p); return 0; }
            double u = d.Unit;
            int g = (int)Math.Round(Gap * u);
            int pw = p.Dock.Widgets?.Width(this) ?? 0;
            if (pw == 0) { Hide(p); return 0; }
            bool less = pw < (int)Math.Round(Span(false) * u);
            if (less != p.Small) { p.Small = less; p.Wide = 0; Fill(p); }
            double w = Span(p.Small); int ph = (int)Math.Round(High * u), x = OnLeft ? (int)Math.Round(d.Left) - g - pw - before : (int)Math.Round(d.Right) + g + before, y = d.Bottom - (int)Math.Round((High + 8) * u) + (int)Math.Round(d.Down);
            p.GapPx = g; bool size = !p.Shown || p.At.Right - p.At.Left != pw || p.At.Bottom - p.At.Top != ph || w != p.Wide;
            if (p.Shown && !size && p.At.Left == x && p.At.Top == y) return pw + g; p.Wide = w; p.At = new RECT { Left = x, Top = y, Right = x + pw, Bottom = y + ph };
            p.Move(size, u); if (p.Shown) return pw + g;
            bool first = !plates.Any(q => q.Shown); p.Show(u); if (first) Seen(true); if (home == p) Beside(true); return pw + g;
        }
        void Hide(IslandPlate p)
        {
            if (!p.Shown) return; if (menu != null && used == p) menu.Dismiss(); p.Hide();
            if (home == p) Beside(false); if (!plates.Any(q => q.Shown)) Seen(false);
        }

        void Menu(IslandPlate p)
        {
            if (menu != null) { menu.Dismiss(); return; } used = p; var l = new List<DockMenu.Entry> { new DockMenu.Entry("Открыть " + Whom, OpenApp) }; More(l); l.Add(null);
            l.Add(new DockMenu.Entry("Убрать виджет", delegate { ui.BeginInvoke(new Action(delegate { Features.Change(c => c.Set(Id, false)); })); }));
            var d = p.Dock.Here; menu = new DockMenu(l, p.Handle, (p.At.Left + p.At.Right) / 2, p.At.Top - (int)(8 * d.Unit), d.Monitor, delegate { menu = null; });
        }

        // ---------------------------------------------------------------- parts
        protected static MenuBarModule.FlatButton Round(string name, UIElement face, double size, Action click)
        {
            var b = new MenuBarModule.FlatButton(face, new Thickness(0), size / 2) { Width = size, Height = size, VerticalAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(b, name); b.ToolTip = name; b.Click += delegate { click(); }; return b;
        }
        protected static MacText Sign(string glyph, double size, Brush ink = null) { var t = MenuBarModule.Glyph(glyph, size); t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; if (ink != null) t.Foreground = ink; return t; }
        protected static StackPanel Lines(string first, string second)
        {
            var a = MenuBarModule.Label(first, 13, FontWeights.SemiBold); a.TextTrimming = TextTrimming.CharacterEllipsis; a.TipWhenTrimmed = true; a.HorizontalAlignment = HorizontalAlignment.Left; var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { a } };
            if (!string.IsNullOrEmpty(second)) { var b = MenuBarModule.Label(second, Theme.CaptionSize); b.Foreground = Theme.DockDetail; b.TextTrimming = TextTrimming.CharacterEllipsis; b.TipWhenTrimmed = true; b.HorizontalAlignment = HorizontalAlignment.Left; b.Margin = new Thickness(0, 2, 0, 0); p.Children.Add(b); } return p;
        }
        protected MenuBarModule.FlatButton Plain(string name, UIElement face, double width, Action click)
        {
            var b = new MenuBarModule.FlatButton(face, new Thickness(0), 10) { Width = width, Height = Pic, HoverBrush = Brushes.Transparent, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch }; AutomationProperties.SetName(b, name); click = From(click); b.Click += delegate { click(); }; return b;
        }
        // The icon alone, with an arrow: it starts the program.
        protected FrameworkElement ClosedClient(FrameworkElement icon)
        {
            var b = ClientStatus(icon, Closed, "Запустить", delegate { OpenApp(); WidgetClients.ProgramsChanged(); });
            AutomationProperties.SetName(b, Title + " " + Closed.ToLowerInvariant() + ". Запустить " + Whom);
            b.ToolTip = "Запустить " + Whom;
            return b;
        }
        protected MenuBarModule.FlatButton ClientStatus(FrameworkElement icon, string state, string action, Action click)
        {
            bool tiny = Span(small) < 100, narrow = Span(small) < 260;
            var row = new DockPanel { Margin = new Thickness(9, 0, 9, 0), VerticalAlignment = VerticalAlignment.Center };
            if (tiny)
            {
                var go = Sign("\uE72A", 11, Brushes.White);
                row.Children.Add(new Grid { Children = { icon, new Border { Width = 22, Height = 22, Background = Theme.Selection,
                    BorderBrush = Theme.DockSolid, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(11),
                    VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 0, -4, -4), Child = go } } });
            }
            else
            {
                row.Children.Add(icon);
                if (action != null)
                {
                    var key = new Border { Background = Theme.Hover, CornerRadius = new CornerRadius(14),
                        Padding = new Thickness(narrow ? 6 : 12, 6, narrow ? 6 : 12, 6), VerticalAlignment = VerticalAlignment.Center,
                        Child = narrow ? Sign("\uE72A", 13) : MenuBarModule.Label(action, 12, FontWeights.SemiBold) };
                    DockPanel.SetDock(key, Dock.Right); row.Children.Add(key);
                }
                var words = Lines(Title, state); words.Margin = new Thickness(small ? 8 : 12, 0, 2, 0); row.Children.Add(words);
            }
            var button = new MenuBarModule.FlatButton(row, new Thickness(0), Radius - 1)
            {
                HoverBrush = Brushes.Transparent, // the plate itself answers
                HorizontalContentAlignment = HorizontalAlignment.Stretch, ToolTip = Title + " · " + state + (action == null ? "" : " · " + action)
            };
            AutomationProperties.SetName(button, (string)button.ToolTip);
            click = From(click); button.Click += delegate { click(); };
            return button;
        }
        // The program's window comes to the front; without one the program is started.
        protected static void Bring(string exe, Action start)
        {
            var w = Shell.Windows(true).FirstOrDefault(x => string.Equals(Path.GetFileNameWithoutExtension(x.ExePath ?? ""), exe, StringComparison.OrdinalIgnoreCase)); if (w != null) Shell.Activate(w.Handle); else start();
        }
        protected static void StartApp(string name, string address)
        {
            var a = AppIndex.All.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)); if (a != null) AppIndex.Launch(a); else MenuBarModule.Launch(address);
        }
    }

    struct IslandSpot { public RECT At; public MonitorInfo Monitor; }

    // The plate of an island beside one Dock: its two windows, the glass and the content above it.
    sealed class IslandPlate
    {
        public readonly DockModule Dock; public IslandPlate(DockModule dock) { Dock = dock; }
        public int Pressed = Environment.TickCount - 100000;
        public void Press() { Pressed = Environment.TickCount; Dock.IslandPressed(); }
        public Border Panel; public object Parts; public bool Shown, Small; public RECT At; public int GapPx; public double Wide;
        public IntPtr Handle { get; private set; }
        Window win; SpotPlate back; DockGlass glass; readonly ScaleTransform zoom = new ScaleTransform(1, 1);

        // Under the mouse the plate gets lighter and a little larger, a press takes that back and more. Both windows are larger than the plate
        // by Room on every side, so they never move for it, and nothing beside the plate does. Without animations only the light changes.
        const double Room = 5, Grow = 0.025, Down = -0.6; double unit = 1; // units of the Dock
        readonly ScaleTransform lift = new ScaleTransform(1, 1); SolidColorBrush fill; bool over, press, moving; double at, speed; TimeSpan last;
        int Edge { get { return (int)Math.Ceiling(Room * unit); } }
        double Target { get { return !Motion.Enabled ? 0 : press ? Down : over ? 1 : 0; } }
        void Feel(bool isOver, bool isPress)
        {
            if (isOver == over && isPress == press) return; over = isOver; press = isPress; Light(true); if (!Motion.Enabled) { Rest(); return; }
            if (!moving && at != Target) { moving = true; last = TimeSpan.Zero; CompositionTarget.Rendering += Frame; }
        }
        void Frame(object s, EventArgs e)
        {
            var now = ((RenderingEventArgs)e).RenderingTime; if (now == last) return; double dt = last == TimeSpan.Zero ? 1.0 / 60 : Math.Min(0.05, (now - last).TotalSeconds); last = now;
            if (!Motion.Approach(ref at, ref speed, Target, 38, dt)) Still(); Draw();
        }
        void Still() { if (moving) CompositionTarget.Rendering -= Frame; moving = false; }
        void Rest() { Still(); at = speed = 0; Draw(); }
        void Draw()
        {
            double w = At.Right - At.Left, h = At.Bottom - At.Top, k = Math.Min(Grow, Wide > 0 ? 2 * (Room - 0.5) / Wide : Grow) * at, x = w * k / 2, y = h * k / 2; lift.ScaleX = lift.ScaleY = 1 + k;
            if (glass != null && w > 0) glass.Shape(Edge - x, Edge + w + x, h + 2 * y, Island.Radius * unit * (1 + k), Edge - y);
        }
        void Light(bool soft)
        {
            SolidColorBrush b = glass != null ? Theme.DockTint : Theme.DockSolid; var c = b.Color;
            if (over) { double a = Theme.Light ? 0.28 : 0.09, under = c.A / 255.0 * (1 - a), all = a + under; Func<byte, byte> mix = v => (byte)Math.Round((255 * a + v * under) / all); c = Color.FromArgb((byte)Math.Round(all * 255), mix(c.R), mix(c.G), mix(c.B)); }
            if (fill == null) Panel.Background = fill = new SolidColorBrush(c); Motion.Tint(fill, c, soft && Motion.Enabled ? 150 : 0);
        }

        // Never active, and not closed from outside.
        public void Open(string title, Func<bool> stopped)
        {
            back = new SpotPlate(); glass = DockGlass.Create(back.Handle);
            Panel = new Border { Height = Island.High, CornerRadius = new CornerRadius(Island.Radius), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = lift, RenderTransformOrigin = new Point(0.5, 0.5) }; Dress();
            Panel.MouseEnter += delegate { Feel(true, false); }; Panel.MouseLeave += delegate { Feel(false, false); }; Panel.PreviewMouseLeftButtonDown += delegate { Feel(true, true); }; Panel.PreviewMouseLeftButtonUp += delegate { Feel(over, false); };
            var outer = new Grid { LayoutTransform = zoom }; outer.Children.Add(Panel);
            win = new Window { Title = title, WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Focusable = false, Content = outer, UseLayoutRounding = true, SnapsToDevicePixels = true, Width = 10, Height = 10, Left = -32000, Top = -32000 };
            TextOptions.SetTextRenderingMode(win, TextRenderingMode.Grayscale); Handle = new WindowInteropHelper(win).EnsureHandle(); Native.MakeOverlay(Handle, false);
            int on = 1; foreach (var h in new[] { Handle, back.Handle }) { Native.DwmSetWindowAttribute(h, 3, ref on, 4); Native.DwmSetWindowAttribute(h, 12, ref on, 4); }
            HwndSource.FromHwnd(Handle).AddHook(delegate (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) { if (msg == 0x21) { handled = true; return new IntPtr(3); } if (msg == 0x10 && !closing && !stopped()) handled = true; return IntPtr.Zero; });
        }
        bool closing;
        public void Close() { closing = true; Still(); Shown = false; if (glass != null) glass.Dispose(); if (back != null) back.DestroyHandle(); if (win != null) win.Close(); }
        public void Dress()
        {
            Light(false); Panel.BorderBrush = Theme.DockStroke;
        }
        // To At, in pixels; u: pixels for one unit of the Dock.
        public void Move(bool size, double u)
        {
            unit = u; int e = Edge, w = At.Right - At.Left + 2 * e, h = At.Bottom - At.Top + 2 * e;
            Native.SetWindowPos(back.Handle, IntPtr.Zero, At.Left - e, At.Top - e, w, h, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER); Native.SetWindowPos(Handle, IntPtr.Zero, At.Left - e, At.Top - e, w, h, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
            if (!size) return;
            Panel.Width = Wide; Panel.Margin = new Thickness(e / u); Zoom(u); Draw();
        }
        void Zoom(double u) { zoom.ScaleX = zoom.ScaleY = u / HwndSource.FromHwnd(Handle).CompositionTarget.TransformToDevice.M11; }
        public void Show(double u)
        {
            Shown = true; win.Show();
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, At.Left - Edge, At.Top - Edge, At.Right - At.Left + 2 * Edge, At.Bottom - At.Top + 2 * Edge, Native.SWP_NOACTIVATE); Native.SetWindowPos(back.Handle, Handle, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Zoom(u); // the monitor may have another scale than the one before
        }
        public void Hide() { Shown = false; over = press = false; Light(false); Rest(); win.Hide(); Native.ShowWindow(back.Handle, Native.SW_HIDE); }
    }

    // ==================================================================== music players
    // One desktop player: its media session, the volume of its program and the buttons. What the cover opens is up to the player.
    abstract class PlayerModule : Island
    {
        protected override double Wide(bool small) { return small ? 196 : 336; }
        protected override bool Off { get { return there == false; } }
        protected abstract string Program { get; }                  // its EXE, for the mixer and the window
        protected abstract string Address { get; }                  // starts it when it is not among the programs
        protected abstract string Cover { get; }                    // what a click on the cover does, for screen readers
        protected virtual string Whose { get { return Title; } }    // "Громкость …", "Включить звук …"
        protected abstract bool Owns(string app);                   // a media session, by its app id
        protected abstract bool Runs(ClientPresence apps);
        protected abstract FrameworkElement Logo(double size);
        protected abstract void Choose();                           // a click on the cover or the title, or on play when there is no song
        protected virtual void Song(CcMusic m) { }                  // another song, or none
        protected virtual void Gone() { }                           // the program was closed

        protected readonly DockWorker worker = new DockWorker(); GlobalSystemMediaTransportControlsSessionManager manager; GlobalSystemMediaTransportControlsSession session; DispatcherTimer again; protected CcMusic music; protected bool? there; int asked, tries;
        internal static Func<CcMusic> Fake;                         // for the tests

        protected override void Begin()
        {
            hear = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) }; hear.Tick += delegate { hear.Stop(); Hear(); };
            AppIndex.Acquire(); again = new DispatcherTimer(); again.Tick += delegate { again.Stop(); Ask(); }; worker.Post(Connect);
        }
        protected override void End()
        {
            again.Stop(); hear.Stop(); AppIndex.Release();
            worker.Post(Disconnect); worker.Stop();
        }
        protected override void Clients(ClientPresence apps)
        {
            bool runs = Runs(apps);
            if (stopped || there == runs || Fake != null) return;
            bool restart = there == false && runs;
            there = runs;
            if (!runs)
            {
                Gone(); music = null; heard = late = false; turn++; hear.Stop();
            }
            ClientChanged();
            if (restart) worker.Post(delegate { try { Find(); } catch (Exception e) { Lost(e); } });
        }
        // On the worker from here on.
        void Connect()
        {
            if (stopped) return;
            try { manager = CcSystem.Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync()); manager.SessionsChanged += OnSessions; Find(); }
            catch (Exception e) { Disconnect(); if (tries++ == 0) Log.Error(Id, e); Post(delegate { if (tries < 20) { again.Interval = TimeSpan.FromSeconds(5); again.Start(); } }); }
        }
        void Post(Action a) { ui.BeginInvoke(new Action(delegate { if (!stopped) a(); })); }
        void OnSessions(GlobalSystemMediaTransportControlsSessionManager m, SessionsChangedEventArgs e) { worker.Post(delegate { try { Find(); } catch (Exception x) { Lost(x); } }); }
        void OnPlayback(GlobalSystemMediaTransportControlsSession s, PlaybackInfoChangedEventArgs e) { Ask(); }
        void OnSong(GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs e) { Ask(); }
        void Drop()
        {
            var old = session; session = null; if (old == null) return;
            try { old.PlaybackInfoChanged -= OnPlayback; } catch (Exception) { }
            try { old.MediaPropertiesChanged -= OnSong; } catch (Exception) { }
        }
        void Disconnect()
        {
            last = null; Drop();
            try { if (manager != null) manager.SessionsChanged -= OnSessions; } catch (Exception) { }
            manager = null;
        }
        void Find()
        {
            if (stopped || manager == null) return; Drop(); session = manager.GetSessions().FirstOrDefault(s => Owns(s.SourceAppUserModelId ?? ""));
            if (session != null) { session.PlaybackInfoChanged += OnPlayback; session.MediaPropertiesChanged += OnSong; } Read();
        }
        // Several notices come for one song: one reading is enough.
        void Ask()
        {
            if (stopped || System.Threading.Interlocked.Exchange(ref asked, 1) != 0) return;
            worker.Post(delegate
            {
                System.Threading.Interlocked.Exchange(ref asked, 0); if (stopped) return;
                if (manager == null) { Connect(); return; }
                try { Read(); } catch (Exception e) { Lost(e); }
            });
        }
        CcMusic last;
        void Read()
        {
            CcMusic m = Fake != null ? Fake() : session == null ? null : CcSystem.Of(session, last);
            // A second read may reuse the cover before the UI has painted the first one.
            if (m != null && m.Pixels != null) { var b = BitmapSource.Create(m.Width, m.Height, 96, 96, PixelFormats.Bgr32, null, m.Pixels, m.Width * 4); b.Freeze(); var i = new ImageBrush(b) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality); i.Freeze(); m.Image = i; m.Pixels = null; }
            last = m;
            Post(delegate
            {
                if ((music != null && m == null) || (there == false && m != null)) WidgetClients.ProgramsChanged();
                music = m; Song(m); if (Held) late = true; else Fill();
                if (there == false) return;
                lates = 0; Hear(); if (m != null && m.Image == null && m.Reads < 3) { again.Interval = TimeSpan.FromMilliseconds(600); again.Start(); }
            });
        }
        void Lost(Exception e) { Log.Write(Id + ": " + e.GetBaseException().GetType().Name); Disconnect(); Post(delegate { music = null; Song(null); Fill(); again.Interval = TimeSpan.FromSeconds(2); again.Start(); }); }

        // UI thread. The volume of this program alone, as in the mixer of Windows. Another program may change it too: it is read again with every song, and when the mouse comes.
        sealed class Knobs { public MenuBarModule.VolumeSlider Slider; public MacText Loud; public MenuBarModule.FlatButton Mute; }
        IEnumerable<Knobs> Sounds { get { return plates.Select(p => p.Parts).OfType<Knobs>(); } }
        bool Held { get { return Sounds.Any(k => k.Slider.IsMouseCaptured); } }
        protected DispatcherTimer hear; protected double level = 1; protected bool heard; bool late; volatile bool muted, setting; int lates, turn;
        void Hear()
        {
            int t = turn; worker.Post(delegate
            {
                double l = 1; bool m = false, any = false; try { any = AppVolume.Get(Program, out l, out m); } catch (Exception e) { Log.Write(Id + " volume: " + e.GetType().Name); }
                Post(delegate { if (t != turn) return; heard = any; if (any) { level = l; muted = m; } Paint(); if (!any && music != null && music.Playing && lates++ < 4) { hear.Stop(); hear.Start(); } }); // the session comes a moment after the song
            });
        }
        void Paint() { foreach (var k in Sounds) Paint(k); }
        void Paint(Knobs k)
        {
            var slider = k.Slider; var loud = k.Loud; var mute = k.Mute; slider.IsEnabled = mute.IsEnabled = heard; slider.Show(heard ? level : 0, muted); loud.Text = muted || level < 0.005 ? "\uE74F" : level < 0.34 ? "\uE993" : level < 0.67 ? "\uE994" : "\uE995";
            AutomationProperties.SetName(mute, (muted ? "Включить звук " : "Выключить звук ") + Whose); mute.ToolTip = heard ? muted ? "Включить звук" : "Выключить звук" : null; slider.ToolTip = heard ? "Громкость " + Whose + ": " + Math.Round(level * 100) + " %" : "Громкость появится, когда заиграет музыка";
        }
        void Loud(double to, bool quiet)
        {
            if (!heard) return; level = Math.Max(0, Math.Min(1, to)); muted = quiet; turn++; Paint(); if (setting) return; setting = true; // only the newest value counts
            worker.Post(delegate { double l = 0; bool m = false; try { setting = false; l = level; m = muted; AppVolume.Set(Program, l, m); } catch (Exception e) { Log.Write(Id + " volume: " + e.GetType().Name); } });
        }
        protected override void Wheel(double notches) { if (there != false) Loud(level + notches * 0.05, false); }
        protected override void Entered() { if (there != false && !Held) { lates = 4; Hear(); } }
        FrameworkElement Sound()
        {
            var loud = Sign("\uE995", 12); var mute = Round("Выключить звук " + Whose, loud, 20, delegate { Loud(level, !muted); });
            var slider = new MenuBarModule.VolumeSlider { Width = 92, Height = 12, Margin = new Thickness(3, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Colour = Theme.Duo(0xFFE8E8ED, 0xFF55555B) }; AutomationProperties.SetName(slider, "Громкость " + Whose); slider.Changed += l => Loud(l, false);
            slider.LostMouseCapture += delegate { if (late) { late = false; ui.BeginInvoke(new Action(Fill)); } };
            var p = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Children = { mute, slider } }; var k = new Knobs { Slider = slider, Loud = loud, Mute = mute }; parts = k; Paint(k); return p;
        }
        bool modes;
        protected override void Changed() { if (modes != Features.Config.PlayerModes) Fill(); }
        protected void Mode(bool shuffle)
        {
            var m = music;
            if (m == null || !m.Supports(shuffle)) return;
            worker.Post(delegate
            {
                if (m.Session != session || session == null) return;
                try { m.Toggle(shuffle); Ask(); }
                catch (Exception e) { Log.Write(Id + " mode: " + e.GetType().Name); }
            });
        }
        protected void Step(int n)
        {
            var m = music; if (m == null) { Choose(); return; }
            worker.Post(delegate { try { var s = m.Session as GlobalSystemMediaTransportControlsSession; if (s != null) CcSystem.Wait(n < 0 ? s.TrySkipPreviousAsync() : n > 0 ? s.TrySkipNextAsync() : s.TryTogglePlayPauseAsync()); } catch (Exception e) { Lost(e); } });
        }
        protected override void OpenApp() { Bring(Program, delegate { StartApp(Title, Address); }); }
        protected override FrameworkElement Build()
        {
            if (there == false) return ClosedClient(Logo(Pic));
            var m = music; var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            FrameworkElement cover = m != null && m.Image != null ? (FrameworkElement)new Border { Width = Pic, Height = Pic, CornerRadius = new CornerRadius(Theme.CardRadius), Background = m.Image } : Logo(Pic);
            var art = Plain(Cover, cover, Pic, Choose); if (small && m != null) art.ToolTip = string.IsNullOrEmpty(m.Artist) ? m.Title : m.Title + ", " + m.Artist; row.Children.Add(art); // no room for the title there
            if (!small) { var t = Lines(m == null ? there == true ? "Выбрать музыку" : Title : m.Title, m != null ? m.Artist : there == true ? "Ничего не играет" : "Проверка…"); var b = Plain(m == null ? "Выбрать музыку" : m.Title + ", " + m.Artist, t, 128, Choose); b.Margin = new Thickness(11, 0, 6, 0); row.Children.Add(b); } else row.Children.Add(new Border { Width = 8 });
            var keys = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 1) }; var right = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { keys, Sound() } }; row.Children.Add(right);
            // Without shuffle and repeat the other three take their room.
            modes = Features.Config.PlayerModes; double step = modes ? 24 : 36, sign = modes ? 14 : 16;
            if (modes) { var random = new ModeButton(true, 23, Mode); random.Show(m); keys.Children.Add(random.View); }
            var back = Round("Назад", Sign("\uE892", sign), step, delegate { Step(-1); }); back.IsEnabled = m != null && m.CanPrevious; keys.Children.Add(back);
            var play = Round(m == null ? "Выбрать музыку" : m.Playing ? "Пауза" : "Воспроизвести", Sign(m != null && m.Playing ? "\uE769" : "\uE768", modes ? 18 : 20), modes ? 28 : 36, From(delegate { Step(0); })); if (!modes) play.Margin = new Thickness(4, 0, 4, 0); play.IsEnabled = m == null || m.CanPlay; keys.Children.Add(play);
            var next = Round("Вперёд", Sign("\uE893", sign), step, delegate { Step(1); }); next.IsEnabled = m != null && m.CanNext; keys.Children.Add(next);
            if (modes) { var repeat = new ModeButton(false, 23, Mode); repeat.Show(m); keys.Children.Add(repeat.View); }
            return row;
        }
    }

    // ==================================================================== Spotify
    class SpotifyModule : PlayerModule
    {
        protected override string Id { get { return "spotify"; } }
        protected override string Title { get { return "Spotify"; } }
        protected override string Program { get { return "Spotify"; } }
        protected override string Address { get { return "spotify:"; } }
        protected override string Cover { get { return "Медиатека Spotify"; } }
        protected override bool Owns(string app) { return app.IndexOf("spotify", StringComparison.OrdinalIgnoreCase) >= 0; }
        protected override bool Runs(ClientPresence apps) { return apps.Spotify; }
        protected override FrameworkElement Logo(double size) { return WidgetArt.Spotify(size); }
        protected override void Choose() { ToggleLibrary(); }

        SpotifyWindow browser;
        protected override bool Using { get { return browser != null && browser.Using; } }
        protected override void End() { CloseBrowser(); base.End(); }
        protected override void Beside(bool on) { if (!on) browser?.Close(); }
        protected override void Song(CcMusic m) { if (browser != null && browser.IsOpen) browser.Music(m); }
        protected override void Gone() { CloseBrowser(); }
        void CloseBrowser() { var w = browser; browser = null; w?.Dispose(); }
        protected override void Changed()
        {
            base.Changed();
            if (browser == null || browser.Light == Theme.Light) return;
            bool open = browser.IsOpen; CloseBrowser(); if (open) ToggleLibrary();
        }
        internal virtual void ToggleLibrary()
        {
            try
            {
                if (browser == null) browser = new SpotifyWindow(Step, Mode);
                if (browser.IsOpen) { browser.Close(); if (!Elsewhere) return; }
                Shell.Claim(); browser.Music(music); browser.Open(Stand(true), true);
            }
            catch (Exception e) { Log.Error("spotify window", e); CloseBrowser(); }
        }
        protected override void More(List<DockMenu.Entry> entries)
        {
            if (there != false) entries.Add(new DockMenu.Entry(browser != null && browser.IsOpen && !Elsewhere ? "Скрыть медиатеку" : "Показать медиатеку", ToggleLibrary));
        }
    }

    // ==================================================================== Yandex Music
    // Its window tells UI Automation nothing about playlists and songs, so there is no library here: the cover opens the program.
    class YandexModule : PlayerModule
    {
        internal const string Exe = "Яндекс Музыка";
        protected override string Id { get { return "yandex"; } }
        protected override string Title { get { return "Яндекс Музыка"; } }
        protected override string Whom { get { return "Яндекс Музыку"; } }
        protected override string Whose { get { return "Яндекс Музыки"; } }
        protected override string Closed { get { return "Не запущена"; } }
        protected override string Program { get { return Exe; } }
        protected override string Address { get { return "yandexmusic:"; } }
        protected override string Cover { get { return "Открыть Яндекс Музыку"; } }
        protected override bool Owns(string app) { return app.IndexOf("yandex.desktop.music", StringComparison.OrdinalIgnoreCase) >= 0; }
        protected override bool Runs(ClientPresence apps) { return apps.Yandex; }
        protected override FrameworkElement Logo(double size) { return WidgetArt.Yandex(size); }
        protected override void Choose() { OpenApp(); }
    }

    // ==================================================================== Discord
    class DiscordModule : Island
    {
        protected override string Id { get { return "discord"; } }
        protected override string Title { get { return "Discord"; } }
        protected override double Wide(bool small)
        {
            if (!Screen) return High;
            return small || Features.Config.DiscordCompact ? 177 : Features.Config.DiscordIcon ? 383 : 325;
        }
        bool Screen { get { return now.Stage == DiscordStage.Ready && now.InChannel; } } // room for the button that shows the screen
        protected override bool Off { get { return there == false; } }

        DiscordLink link; DiscordState now = new DiscordState(); string id; internal static DiscordState Fake; // for the tests
        bool? there;
        protected override void Begin()
        {
            AppIndex.Acquire(); id = Features.Config.DiscordId;
            link = new DiscordLink(id, s => ui.BeginInvoke(new Action(delegate
            {
                if (stopped) return;
                s = Fake ?? s;
                if (s.Stage == DiscordStage.Ready && Fake == null) there = true;
                if (now.Same(s)) return;
                bool membersOnly = now.SameCard(s), screen = Screen;
                if (now.ChannelId != s.ChannelId || now.Sharing != s.Sharing || !s.CanShare) StopWaiting();
                now = s;
                if (now.Stage == DiscordStage.Off || there == false) WidgetClients.ProgramsChanged();
                if (window != null) window.State(now);
                if (membersOnly) { RefreshStrip(); return; }
                Fill(); if (screen != Screen) Reflow();
            })));
        }
        protected override void End() { StopWaiting(); Drop(); link.Stop(); AppIndex.Release(); }
        protected override void Clients(ClientPresence apps)
        {
            if (stopped || there == apps.Discord || Fake != null) return;
            there = apps.Discord;
            if (!apps.Discord)
            {
                StopWaiting(); wanted = false;
                now = new DiscordState { Stage = id == "" ? DiscordStage.NoId : DiscordStage.Off };
                if (window != null) window.State(now);
            }
            else if (link != null) link.Wake();
            ClientChanged();
        }
        // Shows the screen in the channel, or ends that. A game in front is named to Discord, which takes one that it knows at once, and the game keeps the
        // focus. For anything else Discord asks in its own window what to show, so that window comes to the front: over a game only at a second click.
        void Share(DiscordState shown)
        {
            if (stopped || link == null || !Screen || sharing != null) return;
            if (shown.ChannelId != now.ChannelId || shown.Sharing != now.Sharing || shown.CanShare != now.CanShare) return;
            if (!now.CanShare) { link.AllowShare(); return; }
            if (now.Sharing) { Await(3000, null); link.Share(0, now); return; }
            uint game = 0; var front = Native.GetForegroundWindow();
            if (StartModule.InFront() != null && front == Native.GetForegroundWindow()) Native.GetWindowThreadProcessId(front, out game);
            if (game == 0 || game == strange) { strange = 0; Await(900, OpenApp); link.Share(0, now); return; }
            var pending = Await(5000, delegate { strange = game; Fill(); });
            link.Share(game, now, () => ui.BeginInvoke(new Action(delegate
            {
                if (sharing == pending) { StopWaiting(); strange = game; Fill(); }
            })));
        }
        uint strange;
        DispatcherTimer sharing;
        void StopWaiting()
        {
            strange = 0;
            if (sharing != null) { sharing.Stop(); sharing = null; }
        }
        // Suppress repeated clicks until Discord changes state or the request times out.
        DispatcherTimer Await(int ms, Action late)
        {
            var timer = sharing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
            timer.Tick += delegate
            {
                timer.Stop();
                if (timer != sharing) return;
                sharing = null;
                if (!stopped && Screen && late != null) late();
            };
            timer.Start(); return timer;
        }
        string ShareName { get { return now.Sharing ? "Остановить показ экрана" : now.NoShare ? "Показать экран. Discord не дал разрешения, нажмите, чтобы спросить ещё раз" : strange != 0 ? "Показать экран. Discord не узнал игру, нажмите ещё раз и выберите окно" : now.CanShare ? "Показать экран" : "Показать экран. Discord один раз спросит разрешение"; } }
        DiscordWindow window; bool wanted, icon = Features.Config.DiscordIcon, compact = Features.Config.DiscordCompact;
        void Drop() { var w = window; window = null; if (w != null) w.Dispose(); }
        protected override bool Using { get { return window != null && window.Using; } }
        // With the Dock the window goes and comes, but not again by itself after a game has covered it.
        protected override void Beside(bool on)
        {
            if (on) { if (wanted) { wanted = false; List(false); } }
            else if (window != null) { wanted = window.IsOpen && !Covered; window.Close(); }
        }
        void List(bool focus)
        {
            try { if (window == null) window = new DiscordWindow(link, now, OpenApp); if (window.IsOpen) { window.Close(); if (!focus || !Elsewhere) return; } if (focus) Shell.Claim(); window.Open(Stand(focus), focus); } catch (Exception e) { Log.Error("discord", e); Drop(); }
        }
        protected override void Changed()
        {
            if (window != null && window.Light != Theme.Light) { bool open = window.IsOpen; Drop(); if (open) List(false); }
            if (icon != Features.Config.DiscordIcon || compact != Features.Config.DiscordCompact)
            {
                icon = Features.Config.DiscordIcon; compact = Features.Config.DiscordCompact;
                Fill(); Reflow();
            }
            if (Features.Config.DiscordId == id) return;
            id = Features.Config.DiscordId; link.Use(id);
        }
        protected override void OpenApp() { Bring("Discord", delegate { StartApp("Discord", "discord:"); }); }
        protected override void More(List<DockMenu.Entry> l)
        {
            var displayed = now;
            if (there != false && now.Stage == DiscordStage.Ready)
                l.Add(new DockMenu.Entry(window != null && window.IsOpen && !Elsewhere ? "Скрыть каналы" : "Показать каналы", delegate { List(true); }));
            if (there != false && Screen)
                l.Add(new DockMenu.Entry(displayed.Sharing ? "Остановить показ экрана" : "Показать экран", () => Share(displayed)));
            l.Add(new DockMenu.Entry("Настройка…", delegate { Program.Open("--settings"); }));
        }

        void Click()
        {
            switch (now.Stage) { case DiscordStage.NoId: Program.Open("--settings"); break; case DiscordStage.NoConsent: case DiscordStage.Refused: link.Consent(); break; case DiscordStage.Ready: List(true); break; default: if (window != null && window.IsOpen) window.Close(); else OpenApp(); break; }
        }
        protected override FrameworkElement Build()
        {
            if (there == false) return ClosedClient(WidgetArt.Discord(Pic));
            var s = now; bool ready = s.Stage == DiscordStage.Ready; string first, second;
            switch (s.Stage)
            {
                case DiscordStage.NoId: first = "Discord"; second = "Укажите Client ID"; break;
                case DiscordStage.Off: first = "Discord"; second = there == true ? "Нет связи с Discord" : "Проверка…"; break;
                case DiscordStage.NoConsent: first = "Discord"; second = "Войти в Discord"; break;
                case DiscordStage.Asking: first = "Discord"; second = "Разрешите доступ"; break;
                case DiscordStage.Refused: first = "Нет доступа"; second = s.Error ?? "Повторить вход"; break;
                case DiscordStage.Joining: first = "Discord"; second = "Подключение…"; break;
                default: first = s.InChannel ? (string.IsNullOrEmpty(s.Channel) ? "Звонок" : s.Channel) : "Не в канале"; second = s.InChannel ? s.Guild ?? "" : "Discord"; break;
            }
            if (!Screen)
            {
                string status = ready ? "Не в канале" : second;
                string action = s.Stage == DiscordStage.NoId ? "Настроить" :
                    s.Stage == DiscordStage.NoConsent || s.Stage == DiscordStage.Refused ? "Подключить" :
                    ready ? "Показать каналы" : "Открыть Discord";
                var face = new Grid { Width = Pic, Height = Pic, Children = { WidgetArt.Discord(Pic) } };
                if (!ready)
                {
                    bool issue = s.Stage == DiscordStage.NoConsent || s.Stage == DiscordStage.Refused || s.Stage == DiscordStage.NoId;
                    face.Children.Add(new Border { Width = 22, Height = 22, Background = issue ? Theme.Selection : Theme.DockSolid,
                        BorderBrush = Theme.DockSolid, BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(11),
                        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, -4, -4),
                        Child = Sign(issue ? "\uE713" : "\uE895", 12, issue ? Brushes.White : Theme.SubText) });
                }
                var open = Plain("Discord · " + status + " · " + action, face, Pic, Click);
                open.ToolTip = AutomationProperties.GetName(open);
                return new Grid { Children = { open } };
            }
            bool narrow = small || Features.Config.DiscordCompact;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(narrow ? 9 : 15, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center };
            var card = new Card(); parts = card;
            if (narrow || Features.Config.DiscordIcon)
            {
                card.Quick = Plain(first + ", " + second, Face(s, narrow), Pic, Click);
                card.Quick.Margin = new Thickness(narrow ? 0 : -6, 0, narrow ? 6 : 12, 0); row.Children.Add(card.Quick);
            }
            if (!narrow)
            {
                card.Strip = new DockPanel { Margin = new Thickness(0, 3, 0, 0), Height = 23 };
                var label = new ChatLabel(first, 13.5, FontWeights.SemiBold) { ToolTip = first };
                var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { label, card.Strip } };
                var b = Plain(first + ", " + second, info, 144, Click);
                b.Margin = new Thickness(0, 0, 8, 0); row.Children.Add(b);
            }
            RefreshStrip(card);
            bool off = s.Mute || s.Deaf;
            double size = narrow ? 32 : 42;
            var gap = new Thickness(narrow ? 3 : 8, 0, 0, 0);
            row.Children.Add(Toggle(off ? "Включить микрофон" : "Выключить микрофон", "\uE720", off, size,
                delegate { if (s.Deaf) link.Set(false, false); else link.Set(!s.Mute, null); }));
            var ear = Toggle(s.Deaf ? "Включить звук" : "Выключить звук", "\uE7F6", s.Deaf, size, delegate { link.Set(null, !s.Deaf); });
            ear.Margin = gap; row.Children.Add(ear);
            var tv = Round(ShareName, Sign("\uE7F4", narrow ? 16 : 18, s.Sharing ? Theme.OnAccent : null), size, From(() => Share(s)));
            tv.NormalBrush = s.Sharing ? (Brush)Theme.Accent : Theme.Duo(0x1FFFFFFF, 0x12000000);
            if (s.Sharing) tv.HoverBrush = MenuBarModule.FlatButton.Deeper(tv.NormalBrush);
            tv.Margin = gap; row.Children.Add(tv);
            return row;
        }
        sealed class Card { public DockPanel Strip; public MenuBarModule.FlatButton Quick; }
        void RefreshStrip() { foreach (var c in plates.Select(p => p.Parts).OfType<Card>()) RefreshStrip(c); }
        void RefreshStrip(Card card)
        {
            var strip = card.Strip; var quick = card.Quick;
            var people = now.InChannel ? now.Members : null;
            string guild = now.InChannel ? now.Guild ?? "" : "Discord";
            if (quick != null) quick.ToolTip = (now.Channel ?? "Discord") + (people != null && people.Count > 0 ?
                Environment.NewLine + string.Join(", ", people.Take(8).Select(p => p.Name)) + (people.Count > 8 ? "…" : "") : "");
            if (strip == null) return;
            strip.Children.Clear();
            if (people != null && people.Count > 0)
            {
                var icons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 6, 0) };
                foreach (var member in people.Take(3))
                {
                    var avatar = DiscordFaces.Tile(member.Name, member.Icon, 19, 9.5);
                    var item = new Border { BorderBrush = Theme.DockSolid, BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(11),
                        ToolTip = member.Name, Margin = new Thickness(icons.Children.Count > 0 ? -4 : 0, 0, 0, 0), Child = avatar };
                    AutomationProperties.SetName(item, member.Name);
                    icons.Children.Add(item);
                }
                if (people.Count > 3) icons.Children.Add(new ChatLabel("+" + (people.Count - 3), 11, FontWeights.SemiBold) { Margin = new Thickness(3, 0, 0, 0) });
                DockPanel.SetDock(icons, Dock.Left); strip.Children.Add(icons);
            }
            strip.Children.Add(new ChatLabel(guild, 12, FontWeights.Normal, Theme.DockDetail) { ToolTip = guild });
        }
        FrameworkElement Face(DiscordState s, bool narrow)
        {
            if (s.InChannel && s.GuildId != null && s.Guild != null && (narrow || Features.Config.DiscordIcon))
            {
                var image = DiscordFaces.Tile(s.Guild, s.Icon, Pic, Theme.CardRadius);
                var badge = new Border { Background = Theme.DockSolid, Padding = new Thickness(1.5), CornerRadius = new CornerRadius(6),
                    HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(0, 0, -3, -3), Child = WidgetArt.Discord(19) };
                return new Grid { Children = { image, badge } };
            }
            return WidgetArt.Discord(Pic);
        }
        // Off is red with a line through it.
        static MenuBarModule.FlatButton Toggle(string name, string glyph, bool off, double size, Action click)
        {
            Brush red = Theme.ErrorText; var g = new Grid { Width = 26, Height = 26 }; g.Children.Add(Sign(glyph, size < 36 ? 16 : 18, off ? red : null));
            if (off) g.Children.Add(new System.Windows.Shapes.Line { X1 = 4, Y1 = 4, X2 = 22, Y2 = 22, Stroke = red, StrokeThickness = 2, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            var b = Round(name, g, size, click); b.NormalBrush = off ? Theme.Duo(0x4D350605, 0x66FFF4F3) : Theme.Duo(0x1FFFFFFF, 0x12000000); if (off) b.HoverBrush = MenuBarModule.FlatButton.Deeper(b.NormalBrush); return b;
        }
    }
}
