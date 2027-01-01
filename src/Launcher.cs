using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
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
    // One focus owner and one query for both window sizes. Its transparent input layer
    // sits above the compositor. The compact window also has a glass plate underneath.
    partial class StartWindow
    {
        const int All = 0, Pins = 1, Frequent = 2, Recent = 3;
        const double Wide = 750, Tall = 760, Radius = Theme.PanelRadius, Pad = 44;
        static readonly Brush InputSurface = Theme.Frozen(1, 0, 0, 0);
        DockButtons buttons;
        DockModule calledDock;
        readonly Window win;
        readonly IntPtr hwnd;
        readonly SpotPlate plate;
        readonly DockGlass glass;
        readonly SpotShadow shadow;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1);
        readonly Border panel, field, foot, answer;
        readonly Canvas middle = new Canvas { ClipToBounds = true }, layer = new Canvas { IsHitTestVisible = false };
        readonly Canvas plane = new Canvas { Background = Brushes.Transparent };
        readonly Border mark, drop;
        readonly TextBox box;
        readonly MacText hint;
        readonly ScrollViewer results;
        readonly SpotRows list;
        readonly MenuBarModule.FlatButton clear;
        readonly DispatcherTimer watch, cool;
        readonly Stopwatch opening = new Stopwatch();
        readonly bool preview, hardware;
        internal readonly bool Light = Theme.Light;
        internal readonly bool Full;
        internal static double LastOpen;
        bool disposed, hidden, held, leaving, focused, closing, noGpu;
        int frames, shownAt, away;
        int insist = Environment.TickCount - 100000;
        IntPtr before;
        double width, height, unit, fadeFrom, fadeMs;
        POINT rest;
        PadLayout layout;
        PadStage stage;
        public bool Above;
        public bool Old = true;
        public bool IsOpen { get; private set; }
        public MonitorInfo Monitor { get; private set; }

        public StartWindow() : this(Features.Config.Wanted("startFull"), false, true) { }
        internal StartWindow(bool full, bool sample, bool gpu)
        {
            preview = sample; hardware = gpu; Full = full;
            list = new SpotRows(Run, i => { moved = true; Select(i, false); }) { Margin = new Thickness(9, 2, 9, 10) };
            if (!full)
            {
                plate = new SpotPlate(); glass = DockGlass.Create(plate.Handle);
                shadow = new SpotShadow(Radius) { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            }
            box = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Theme.Text,
                CaretBrush = Theme.AccentText, SelectionBrush = Theme.Accent, FontFamily = Theme.Font, FontSize = 15,
                VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 200, ContextMenu = null, Padding = new Thickness(0), FocusVisualStyle = null };
            AutomationProperties.SetName(box, "Поиск");
            hint = new MacText { Text = "Поиск программ, файлов и параметров", FontFamily = Theme.Font, FontSize = 14,
                Foreground = Theme.SubText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 0, 0), IsHitTestVisible = false };
            var entry = new Grid { Margin = new Thickness(14, 0, 6, 0) };
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(27) });
            entry.ColumnDefinitions.Add(new ColumnDefinition());
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            entry.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            entry.Children.Add(new MacText { Text = "\uE721", FontFamily = Theme.Icons, FontSize = 15,
                Foreground = Theme.SubText, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(hint, 1); Grid.SetColumn(box, 1); entry.Children.Add(hint); entry.Children.Add(box);
            clear = Button("\uE711", "Очистить поиск"); clear.Width = clear.Height = 26; clear.Visibility = Visibility.Collapsed;
            clear.Click += delegate { box.Clear(); box.Focus(); };
            Grid.SetColumn(clear, 2); entry.Children.Add(clear);
            var expand = Button(Full ? "\uE73F" : "\uE740", Full ? "В компактном окне (F11)" : "На весь экран (F11)");
            expand.Width = expand.Height = 27; expand.Click += delegate { ChangeView(); };
            Grid.SetColumn(expand, 3); entry.Children.Add(expand);
            field = ShellBorder(entry, 13);
            field.MouseLeftButtonDown += delegate { box.Focus(); };
            foot = ShellBorder(Footer(), 17);
            if (!full)
            {
                field.Background = Theme.Duo(0x1CFFFFFF, 0xBCFFFFFF);
                field.BorderBrush = foot.BorderBrush = Theme.CardStroke;
                foot.Background = Theme.Duo(0x37000000, 0x78FFFFFF);
            }
            results = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false };
            answer = ShellBorder(results, 18); answer.Background = Theme.Menu; answer.Visibility = Visibility.Collapsed;
            cover = new Grid { Visibility = Visibility.Collapsed, Background = Theme.Duo(0x8C000000, 0x60000000) };
            cover.MouseLeftButtonDown += delegate (object sender, MouseButtonEventArgs e) { if (e.OriginalSource == cover) { e.Handled = true; Shut(); } };
            mark = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Theme.AccentText, Visibility = Visibility.Collapsed };
            drop = new Border { CornerRadius = new CornerRadius(16), Background = Theme.FocusFill, BorderBrush = Theme.AccentText,
                BorderThickness = new Thickness(1.5), Visibility = Visibility.Collapsed };
            layer.Children.Add(drop); layer.Children.Add(mark);
            InitCatalogue();
            foreach (var child in new FrameworkElement[] { plane, field, foot, answer, cover, layer }) middle.Children.Add(child);
            panel = new Border { Child = middle, Background = InputSurface, CornerRadius = new CornerRadius(Full ? 0 : Radius) };
            var root = new Grid { Margin = new Thickness(Full ? 0 : Pad), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            if (shadow != null) root.Children.Add(shadow);
            root.Children.Add(panel);
            var outer = new Grid { LayoutTransform = zoom }; outer.Children.Add(root);
            win = new Window { Title = "Launchpad", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent,
                ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Content = outer,
                UseLayoutRounding = true, Width = 10, Height = 10, Left = -32000, Top = -32000 };
            TextOptions.SetTextRenderingMode(win, TextRenderingMode.Grayscale); hwnd = new WindowInteropHelper(win).EnsureHandle();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW));
            int on = 1;
            Native.DwmSetWindowAttribute(hwnd, 3, ref on, 4);
            if (Full)
            {
                MissionNative.SetProp(hwnd, "NonRudeHWND", new IntPtr(1));
                Native.DwmSetWindowAttribute(hwnd, 33, ref on, 4);
            }
            else Native.DwmSetWindowAttribute(plate.Handle, 3, ref on, 4);
            HwndSource.FromHwnd(hwnd).AddHook(Proc);
            box.TextChanged += delegate
            {
                bool empty = box.Text.Length == 0;
                hint.Visibility = empty ? Visibility.Visible : Visibility.Hidden;
                clear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
                if (IsOpen) { moved = false; Find(); }
            };
            HookGrid();
            win.PreviewKeyDown += OnKey;
            watch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
            watch.Tick += delegate { try { Watch(); } catch (Exception e) { Log.Error("launcher", e); Close(false); } };
            cool = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(10) };
            cool.Tick += delegate { cool.Stop(); if (!IsOpen && !closing && stage != null) stage.Cool(); };
            if (!preview) files.Warm(); Person();
        }

        void ChangeView()
        {
            if (preview || !IsOpen || down || dragging || Config.Only != null) return;
            ui.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (!disposed && IsOpen) Features.Change(c => c.Set("startFull", !Full));
            }));
        }
        // Settings can recreate the chrome for a different theme or view while it is open.
        // Anchor the first visible item when a change of size redistributes the rows.
        internal Action<StartWindow> Reopen()
        {
            string query = box.Text; var folder = open; var previous = before;
            var recent = usedList; var files = keptFiles ? fileList : null; var source = shown; var anchor = Anchor();
            bool used = expandedUsed, more = expandedFiles;
            return delegate (StartWindow w)
            {
                if (!w.IsOpen) return;
                w.before = previous;
                if (w.shown == source) w.usedList = recent;
                if (w.WithFiles && w.keptFiles && files != null) w.fileList = files;
                w.expandedUsed = used; w.expandedFiles = more; w.RefreshGrid(false);
                w.Restore(anchor);
                if (query.Length != 0) { w.box.Text = query; w.box.CaretIndex = query.Length; }
                else if (folder != null && StartPins.List != null && StartPins.List.Contains(folder)) w.Folder(folder);
            };
        }
        static Border ShellBorder(UIElement content, double radius)
        {
            return new Border { Background = Theme.Glass, BorderThickness = new Thickness(1), BorderBrush = Theme.Rim,
                CornerRadius = new CornerRadius(radius), Child = content };
        }

        static MonitorInfo Target(out POINT p)
        {
            var all = MonitorInfo.All(); POINT at; Native.GetCursorPos(out at); p = at;
            return all.FirstOrDefault(m => at.X >= m.Bounds.Left && at.X < m.Bounds.Right && at.Y >= m.Bounds.Top && at.Y < m.Bounds.Bottom)
                ?? all.FirstOrDefault(m => m.Primary) ?? all.FirstOrDefault();
        }

        internal static PadLayout Arrange(MonitorInfo mon, bool full, int dock)
        {
            var r = mon.Inner;
            r.Bottom = Math.Min(r.Bottom, mon.Bounds.Bottom - dock);
            if (r.Width < 120 || r.Height < 120) r = mon.Bounds;
            double k = Math.Min(mon.Scale, Math.Min(r.Width / 580.0, r.Height / 420.0));
            var b = mon.Bounds;
            if (!full)
            {
                int gap = (int)Math.Round(10 * k);
                int w = Math.Min(r.Width - 2 * gap, (int)Math.Round(Wide * k)), h = Math.Min(r.Height - 2 * gap, (int)Math.Round(Tall * k));
                b.Left = r.Left + (r.Width - w) / 2; b.Right = b.Left + w;
                b.Bottom = r.Bottom - gap; b.Top = b.Bottom - h;
            }
            var screen = new MonitorInfo { Bounds = b, Work = b, Scale = k, Handle = mon.Handle, Device = mon.Device, Primary = mon.Primary };
            return new PadLayout(screen, full ? r.Top : b.Top, full ? r.Bottom : b.Bottom, !full);
        }
        void Fit(FrameworkElement child, Int32Rect r)
        {
            Canvas.SetLeft(child, r.X / unit); Canvas.SetTop(child, r.Y / unit);
            child.Width = r.Width / unit; child.Height = r.Height / unit;
        }
        void Setup(MonitorInfo mon)
        {
            Monitor = mon;
            var next = Arrange(mon, Full, preview ? 0 : DockModule.Room(mon));
            if (layout == null || next.Icon != layout.Icon || next.K != layout.K || !next.Grid.Equals(layout.Grid)) Old = true;
            layout = next; unit = layout.K; width = layout.Width / unit; height = layout.Height / unit;
            foreach (var part in new FrameworkElement[] { panel, plane, middle, cover, layer }) { part.Width = width; part.Height = height; }
            if (shadow != null) shadow.Fit(width, height);
            Fit(field, layout.Search); Fit(foot, layout.Footer); FitCatalogue();
            double y = (layout.Search.Y + layout.Search.Height) / unit + 10;
            answer.Width = Math.Min(width - 32, 660); answer.MaxHeight = layout.Footer.Y / unit - y - 12;
            Canvas.SetLeft(answer, (width - answer.Width) / 2); Canvas.SetTop(answer, y);
            if (hardware && !noGpu)
            {
                try
                {
                    if (stage == null) stage = new PadStage(layout.Monitor.Bounds, delegate { return false; });
                    stage.Use(layout.Monitor, layout);
                }
                catch (Exception e) { WithoutGpu(e); }
            }
            if (stage == null) panel.Background = Full ? Theme.Frozen(174, 16, 21, 30) : Theme.Glass;
            if (!preview) Files();
            if (Old || visibleWith != With || StartPins.List == null || shown != AppIndex.All) Fill();
            else Present();
            Used(); if (preview) Files();
        }
        void WithoutGpu(Exception e)
        {
            Log.Error("launcher surface", e); noGpu = true;
            var old = stage; stage = null; rail.Opacity = 1;
            if (old != null) try { old.Dispose(); } catch (Exception ex) { Log.Error("launcher dispose", ex); }
            panel.Background = Full ? Theme.Frozen(174, 16, 21, 30) : Theme.Glass;
        }
        public void Prepare()
        {
            if (disposed || closing || IsOpen) return;
            POINT p; var m = Target(out p); if (m == null) return;
            Setup(m); cool.Stop(); cool.Start();
        }
        public void Open()
        {
            OpenOn(Target(out rest));
        }
        void OpenOn(MonitorInfo mon)
        {
            if (closing) Hide();
            opening.Restart(); if (mon == null) return;
            cool.Stop(); Above = !preview && Shell.IsFullscreen(mon); before = Native.GetForegroundWindow();
            if (Native.Class(before) == "Windows.UI.Core.CoreWindow") before = Shell.Behind;
            focused = moved = leaving = held = false; away = 0;
            MissionStage.Cloak(hwnd, true); if (plate != null) MissionStage.Cloak(plate.Handle, true);
            box.Clear(); Home(); ResetCatalogue(); Setup(mon);
            IsOpen = true; hidden = true; frames = 0; shownAt = Environment.TickCount;
            var b = layout.Monitor.Bounds; int pad = Full ? 0 : (int)Math.Round(Pad * unit);
            panel.Opacity = 0;
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, b.Left - pad, b.Top - pad, b.Width + 2 * pad, b.Height + 2 * pad, Native.SWP_NOACTIVATE);
            zoom.ScaleX = zoom.ScaleY = unit / HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11;
            win.Show(); win.UpdateLayout();
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, b.Left - pad, b.Top - pad, b.Width + 2 * pad, b.Height + 2 * pad, Native.SWP_NOACTIVATE);
            if (plate != null)
            {
                Native.SetWindowPos(plate.Handle, hwnd, b.Left, b.Top, b.Width, b.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                if (glass != null) glass.Shape(0, b.Width, b.Height, Radius * unit);
            }
            if (stage != null)
            {
                try { stage.Show(hwnd); }
                catch (Exception e) { WithoutGpu(e); Present(); }
            }
            if (!preview)
            {
                Front(); buttons.Poll();
                calledDock = DockModule.Call(mon, Above ? before : IntPtr.Zero);
                if (Above) MenuBarModule.LauncherChanged(mon);
                files.Warm();
                if (Full) Sentry();
            }
            CompositionTarget.Rendering += Drawn; watch.Start();
        }
        public void Front()
        {
            Native.SetForegroundWindow(hwnd); box.Focus();
            if (!Full) return;
            // Keep our Dock, menu bars and their flyouts clickable above the full-screen input layer.
            var bars = new List<IntPtr>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr x)
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (pid == Me && h != hwnd && Native.IsWindowVisible(h) && (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & 8) != 0 &&
                    (stage == null || !stage.Owns(h)) && !Native.Text(h).StartsWith("MacShellMission")) bars.Add(h);
                return true;
            }, IntPtr.Zero);
            for (int i = bars.Count - 1; i >= 0; i--)
                Native.SetWindowPos(bars[i], Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        }
        public void Insist() { insist = Environment.TickCount; }
        readonly Stopwatch tween = new Stopwatch();
        void Animate(bool show)
        {
            fadeFrom = panel.Opacity; fadeMs = Motion.Enabled ? (show ? 160 : 110) : 0;
            if (stage != null) stage.Appear(show, fadeMs);
            tween.Restart(); CompositionTarget.Rendering -= Drawn;
            if (fadeMs > 0) CompositionTarget.Rendering += Drawn; else Frame(1);
        }
        void Drawn(object s, EventArgs e)
        {
            if (hidden) { if (++frames >= 2) Reveal(); return; }
            Frame(Math.Min(1, tween.Elapsed.TotalMilliseconds / fadeMs));
        }
        void Frame(double t)
        {
            double a = fadeFrom + ((closing ? 0 : 1) - fadeFrom) * Theme.EaseOut(t);
            panel.Opacity = a; if (stage != null && Full) stage.SetFade(a);
            if (t < 1) return;
            CompositionTarget.Rendering -= Drawn; tween.Stop(); if (closing) Hide();
        }
        void Reveal()
        {
            if (!hidden || !IsOpen) return; hidden = false;
            if (plate != null) MissionStage.Cloak(plate.Handle, false);
            MissionStage.Cloak(hwnd, false);
            LastOpen = opening.Elapsed.TotalMilliseconds;
            if (!preview) Keyboard.Focus(box);
            Animate(true);
        }
        public void Close(bool giveBack)
        {
            if (!IsOpen) { if (closing && !giveBack) Hide(); return; }
            calledDock?.LeaveCalled(giveBack); calledDock = null;
            if (Above) MenuBarModule.DismissPanel(Monitor);
            Rename(); IsOpen = false; serial++; StopScroll(); CancelGesture();
            if (Above) MenuBarModule.LauncherChanged(Monitor);
            if (menu != null) menu.Dismiss();
            if (!preview && giveBack && Native.GetForegroundWindow() == hwnd && Native.IsWindow(before) &&
                Native.IsWindowVisible(before) && !Native.IsIconic(before)) Native.SetForegroundWindow(before);
            if (!hidden && !disposed && giveBack && Motion.Enabled) { closing = true; Animate(false); }
            else Hide();
            files.Rest();
        }
        void Hide()
        {
            StopSentry(); closing = hidden = false; watch.Stop(); CompositionTarget.Rendering -= Drawn;
            win.Hide(); if (plate != null) Native.ShowWindow(plate.Handle, Native.SW_HIDE);
            if (stage != null) stage.Hide();
            box.Clear(); Home();
            if (!disposed) { cool.Stop(); cool.Start(); }
        }
        // If the UI thread stalls while the desktop is covered, give the user the desktop back.
        volatile int guards, beat;
        volatile bool stalled;
        System.Threading.Timer sentry;
        void StopSentry()
        {
            guards++;
            if (sentry != null) { sentry.Dispose(); sentry = null; }
        }
        void Sentry()
        {
            var all = new List<IntPtr> { hwnd }; if (stage != null) all.AddRange(stage.Handles);
            int run = ++guards; stalled = false; beat = Environment.TickCount;
            sentry = new System.Threading.Timer(delegate
            {
                if (run != guards || stalled || unchecked(Environment.TickCount - beat) < 2500) return;
                stalled = true;
                foreach (var h in all) if (run == guards) MissionStage.Cloak(h, true);
                Log.Write("launchpad: the program did not respond, grid hidden");
            }, null, 250, 250);
        }
        static readonly uint Me = (uint)Process.GetCurrentProcess().Id;
        int lastTopCheck = Environment.TickCount - 200;
        DispatcherOperation preload;
        bool Idle()
        {
            return IsOpen && !hidden && !down && !dragging && !Old && !filtered && open == null && menu == null &&
                stage != null && !scrolling.IsRunning && !tween.IsRunning;
        }
        void Preload()
        {
            preload = null; int current = middleRow;
            if (Idle()) stage.DrawNext(current, delegate { return current == middleRow && Idle(); });
        }
        void Watch()
        {
            beat = Environment.TickCount;
            if (stalled) { stalled = false; Close(false); return; }
            if (closing) { if (tween.Elapsed.TotalMilliseconds > fadeMs + 150) Hide(); return; }
            if (!IsOpen) return;
            int age = unchecked(Environment.TickCount - shownAt);
            if (hidden && age > 120) Reveal();
            if (!hidden && tween.IsRunning && tween.Elapsed.TotalMilliseconds > fadeMs + 150) Frame(1);
            if (Old) Again();
            if (preload == null && Idle() && stage.CanPreload(middleRow))
                preload = ui.BeginInvoke(DispatcherPriority.Background, new Action(Preload));
            if (preview) return;
            bool now = buttons.Poll();
            if (!now) held = false;
            if (leaving) { if (!now) Close(false); return; }
            if (now && !held)
            {
                held = true; POINT p; Native.GetCursorPos(out p);
                IntPtr hit = DockNative.WindowFromPoint(p);
                var b = layout.Monitor.Bounds;
                if (menu == null && !down && pressed == null && !(Above && MenuBarModule.OwnsInput(Monitor, hit)) &&
                    (p.X < b.Left || p.Y < b.Top || p.X >= b.Right || p.Y >= b.Bottom || (hit != hwnd && (stage == null || !stage.Owns(hit)))))
                {
                    uint pid; Native.GetWindowThreadProcessId(hit, out pid);
                    if (pid == Me) { leaving = true; return; }
                    Close(false); return;
                }
            }
            if (dragging) Edge();
            if (MissionModule.IsOpen || (SpotlightModule.IsOpen && !SpotlightModule.Hosted)) { Close(false); return; }
            if (SpotlightModule.Hosted) { away = 0; return; } // Spotlight owns the keyboard until it closes.
            if (stage != null && Full && unchecked(beat - lastTopCheck) >= 200)
            { lastTopCheck = beat; stage.Above(); }
            IntPtr f = Native.GetForegroundWindow();
            if (f == hwnd) { focused = true; away = 0; return; }
            if (!focused && age >= 1500) { Close(false); return; }
            bool waiting = !focused && (f == before || f == IntPtr.Zero);
            if (unchecked(Environment.TickCount - insist) < 1200 && (waiting || Native.Class(f) == "Windows.UI.Core.CoreWindow"))
            { away = 0; Shell.Claim(); Front(); return; }
            if (waiting) { away = 0; if (!hidden && age < 1200) { Shell.Claim(); Front(); } return; }
            if (++away >= (f == IntPtr.Zero ? 24 : 4)) Close(false);
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            try { Close(false); } catch (Exception e) { Log.Error("launcher close", e); }
            StopSentry(); StopScroll(); watch.Stop(); cool.Stop(); CompositionTarget.Rendering -= Drawn;
            files.Stop(); worker.Stop();
            try { if (stage != null) stage.Dispose(); }
            finally
            {
                try { if (glass != null) glass.Dispose(); }
                finally { if (plate != null) plate.DestroyHandle(); win.Close(); }
            }
        }
    }
}
