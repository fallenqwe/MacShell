// Alt+Tab as a row of large icons, as on a Mac, and Win+Tab for our own overview. The keys are those of Windows:
// Tab and the arrows choose, Shift goes back, letting Alt go opens, Esc leaves everything as it was, Del closes a window.
//   TabKey       notices the keys; on its own thread, nothing is loaded into other programs and nothing is kept.
//   SwitchModule what to show, in the order in which the windows were used.
//   SwitchWindow the panel. It never takes the focus.
// With an administrator program in front the keys do not come to us, then the ones of Windows open.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    enum SwitchKey { Next, Back, Left, Right, Up, Down, Cancel, Close, Go, Overview }

    class TabKey : IDisposable
    {
        readonly Action<SwitchKey, bool> told; readonly LookNative.HookProc proc; readonly Thread thread; readonly Dispatcher ui = Dispatcher.CurrentDispatcher; Dispatcher disp; DispatcherTimer again; IntPtr handle;
        bool tab, deleting; int active, serial, taken, ended; volatile int beat; readonly DispatcherTimer pulse;
        bool on { get { return Volatile.Read(ref active) != 0; } }
        public TabKey(Action<SwitchKey, bool> told)
        {
            this.told = told; proc = Proc; var ready = new ManualResetEvent(false);
            thread = new Thread(delegate ()
            {
                disp = Dispatcher.CurrentDispatcher; Set();
                // Windows takes a hook away without a word when it was once too slow, for example after sleep.
                again = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Normal, delegate { if (!on && !Is(0x12)) { Off(); Set(); } }, disp);
                ready.Set(); Dispatcher.Run(); again.Stop(); Off();
            }) { IsBackground = true, Name = "TabKey", Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.WaitOne(); ready.Dispose();
            beat = Environment.TickCount; pulse = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Send, delegate { beat = Environment.TickCount; }, ui);
        }
        void Set() { handle = LookNative.SetWindowsHookEx(13, proc, LookNative.GetModuleHandle(null), 0); if (handle == IntPtr.Zero) Log.Write("switch: no hook, error " + Marshal.GetLastWin32Error()); }
        void Off() { if (handle != IntPtr.Zero) LookNative.UnhookWindowsHookEx(handle); handle = IntPtr.Zero; }
        public void Dispose() { pulse.Stop(); disp.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(1500); }
        static bool Is(int k) { return (DockNative.GetAsyncKeyState(k) & 0x8000) != 0; }
        // While the UI thread does not answer, the keys go to Windows: they are never dead.
        bool Stuck { get { return unchecked((uint)(Environment.TickCount - beat)) > 700; } }
        // A click or display change can end the panel before Alt comes up. Leave a later press alone.
        public void End() { ended = taken; Interlocked.CompareExchange(ref active, 0, taken); }
        void Tell(SwitchKey k, bool repeat)
        {
            int mine = serial, at = Environment.TickCount;
            ui.BeginInvoke(DispatcherPriority.Send, new Action(delegate
            {
                if (mine == ended) return; taken = mine;
                if (unchecked(Environment.TickCount - at) > 700) { End(); told(SwitchKey.Cancel, false); return; }
                told(k, repeat);
            }));
        }
        IntPtr Proc(int code, IntPtr w, IntPtr l)
        {
            if (code == 0) try { if (Marshal.ReadIntPtr(l, 16).ToInt64() != WinKey.Mark && Handle(w.ToInt32(), Marshal.ReadInt32(l))) return new IntPtr(1); } catch { }
            return LookNative.CallNextHookEx(IntPtr.Zero, code, w, l);
        }
        bool Handle(int msg, int vk)
        {
            bool down = msg == 0x100 || msg == 0x104;
            if (vk == 0x2E && deleting) { if (!down) deleting = false; return true; } // one close per press
            if (!down && DockModule.Key(vk, false)) return true;
            if (Stuck || (vk == 0x09 && down && Is(0x11)))
            {
                if (Interlocked.Exchange(ref active, 0) != 0) Tell(SwitchKey.Cancel, false);
                if (vk == 0x09) tab = false; return false;
            }
            if (DockModule.Key(vk, down)) return true;
            if (vk == 0x09)
            {
                if (!down) { bool ours = tab; tab = false; return ours; }
                bool repeat = tab; if (repeat && !on) return true; // Win+Tab held down
                bool win = Is(0x5B) || Is(0x5C);
                if (!on && (win || Is(0x12)) && GenieNative.Foreign(Native.GetForegroundWindow())) return false;
                if (win) { if (on || Is(0x12) || Is(0x10) || !Features.Active("mission")) return false; if (!WinKey.Blank()) return false; WinKey.Used = true; tab = true; serial++; Tell(SwitchKey.Overview, false); return true; }
                if (!Is(0x12)) return false;
                if (!on && !WinKey.Blank()) return false; // without another key in between, letting Alt go would open the menu of the program in front
                if (!on) Volatile.Write(ref active, ++serial); tab = true; Tell(Is(0x10) ? SwitchKey.Back : SwitchKey.Next, repeat); return true;
            }
            if (!on) return false;
            if (vk == 0x12 || vk == 0xA4 || vk == 0xA5) { if (!down && !Is(vk == 0xA4 ? 0xA5 : 0xA4)) { Volatile.Write(ref active, 0); Tell(SwitchKey.Go, false); } return false; }
            SwitchKey k; switch (vk) { case 0x25: k = SwitchKey.Left; break; case 0x27: k = SwitchKey.Right; break; case 0x26: k = SwitchKey.Up; break; case 0x28: k = SwitchKey.Down; break; case 0x1B: k = SwitchKey.Cancel; break; case 0x2E: k = SwitchKey.Close; break; default: return false; }
            if (!down) return true; if (!Is(0x12)) { Volatile.Write(ref active, 0); return false; } // the release did not come to us
            if (k == SwitchKey.Cancel) Volatile.Write(ref active, 0); if (k == SwitchKey.Close) deleting = true; Tell(k, true); return true;
        }
    }

    public class SwitchModule : IModule
    {
        internal static Func<List<AppWindow>> Source = Shell.Windows; // tests show only their own windows
        internal static SwitchModule current; internal SwitchWindow window; TabKey key; bool stopped, macIcons = Features.Active("icons"); DispatcherTimer show, watch, warm; DockWorker worker; readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        readonly List<IntPtr> used = new List<IntPtr>(); // the window used last comes first
        internal List<AppWindow> list = new List<AppWindow>(); internal int at; internal bool open; int loose; MonitorInfo monitor; bool over;
        readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>(); readonly HashSet<string> asked = new HashSet<string>();
        public static bool IsOpen { get { return current != null && current.open; } }

        public void Start()
        {
            current = this; foreach (var w in Source()) used.Add(w.Handle); OnFront();
            show = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(70) }; show.Tick += delegate { show.Stop(); if (open) Guard(Show); }; // a quick tap goes to the last window without any panel
            watch = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(50) }; watch.Tick += delegate { Guard(Watch); };
            warm = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) }; warm.Tick += delegate { warm.Stop(); Guard(delegate { if (window == null) window = new SwitchWindow(this); LoadIcons(Source()); }); }; warm.Start();
            Shell.ForegroundChanged += OnFront; Shell.WindowsChanged += OnWindows; Shell.DisplaysChanged += Cancel; Features.Changed += OnFeatures;
            key = new TabKey((k, r) => { if (!stopped) Guard(delegate { Do(k, r); }); });
        }
        public void Stop()
        {
            if (stopped) return; stopped = true; if (current == this) current = null; if (key != null) key.Dispose(); // first: the keys are Windows' own again
            Shell.ForegroundChanged -= OnFront; Shell.WindowsChanged -= OnWindows; Shell.DisplaysChanged -= Cancel; Features.Changed -= OnFeatures;
            foreach (var t in new[] { show, watch, warm }) if (t != null) t.Stop(); Drop(); if (worker != null) worker.Stop();
        }
        void Guard(Action a) { try { a(); } catch (Exception e) { Log.Error("switch", e); Drop(); } }
        void Drop() { if (key != null) key.End(); open = false; if (show != null) show.Stop(); if (watch != null) watch.Stop(); var w = window; window = null; if (w != null) try { w.Dispose(); } catch (Exception e) { Log.Error("switch stop", e); } }
        void OnFront() { IntPtr h = Native.GetAncestor(Shell.Foreground, 3); if (h == IntPtr.Zero) return; used.Remove(h); used.Insert(0, h); if (used.Count > 200) used.RemoveAll(x => !Native.IsWindow(x)); } // GA_ROOTOWNER: a dialog counts as its program
        void OnWindows() { if (open) Guard(Again); else if (!warm.IsEnabled) warm.Start(); }
        void OnFeatures() { if (macIcons != Features.Active("icons")) { macIcons = !macIcons; icons.Clear(); asked.Clear(); warm.Start(); } if (window != null && window.Light != Theme.Light) { Guard(Drop); warm.Start(); } }

        void Do(SwitchKey k, bool repeat)
        {
            if (k == SwitchKey.Overview) { Cancel(); StartModule.Dismiss(); NotesModule.Dismiss(); MenuBarModule.Dismiss(); Shell.Claim(); MissionModule.Toggle(true); return; }
            if (k == SwitchKey.Go) { if (open && window != null && window.IsOpen && window.Outside()) Cancel(); else Go(); return; } if (k == SwitchKey.Cancel) { Cancel(); return; }
            if (!open) { if (k == SwitchKey.Next || k == SwitchKey.Back) { Open(k == SwitchKey.Back); if (!open) key.End(); } return; } if (list.Count == 0) return;
            if (k == SwitchKey.Close) { if (at < list.Count && Alive(list[at])) Shell.Close(list[at].Handle); return; }
            int row = window != null && window.IsOpen ? window.Columns : list.Count, to = at;
            if (k == SwitchKey.Up || k == SwitchKey.Down) { to += k == SwitchKey.Up ? -row : row; if (to < 0 || to >= list.Count) return; }
            else { to += k == SwitchKey.Next || k == SwitchKey.Right ? 1 : -1; if (to < 0 || to >= list.Count) { if (repeat) return; to = (to + list.Count) % list.Count; } } // held down it stops at the end
            Select(to);
        }
        // Used last first; minimised ones at the end, as Windows has it.
        List<AppWindow> Gather() { var l = Source(); return l.Select((w, i) => new { w, r = used.IndexOf(w.Handle), i }).OrderBy(x => Native.IsIconic(x.w.Handle)).ThenBy(x => x.r < 0 ? int.MaxValue : x.r).ThenBy(x => x.i).Select(x => x.w).ToList(); }
        void Open(bool back)
        {
            IntPtr f = Native.GetForegroundWindow(), front = Native.GetAncestor(f, 3); list = Gather(); if (list.Count == 0) { return; }
            var all = MonitorInfo.All(); IntPtr mon = Native.MonitorFromWindow(f, 2); monitor = all.FirstOrDefault(m => m.Handle == mon) ?? all.FirstOrDefault(m => m.Primary) ?? all.FirstOrDefault(); if (monitor == null) return;
            at = back ? list.Count - 1 : list[0].Handle == front && list.Count > 1 ? 1 : 0; over = Shell.IsFullscreen(monitor); open = true; loose = 0; LoadIcons(list); show.Stop(); show.Start(); watch.Start();
        }
        void Show()
        {
            StartModule.Dismiss(); SpotlightModule.Dismiss(); NotesModule.Dismiss(); MenuBarModule.Dismiss();
            if (window == null) window = new SwitchWindow(this); window.Open(monitor, list, at);
        }
        // Windows were opened or closed meanwhile. The choice stays where it is.
        void Again()
        {
            var now = Gather(); if (now.Count == 0) { Cancel(); return; }
            var keep = new List<AppWindow>(); var choice = list[at]; bool changed = false;
            foreach (var w in list)
            {
                var n = now.Find(x => x.Handle == w.Handle && x.Pid == w.Pid);
                if (n == null) { changed = true; continue; }
                now.Remove(n); keep.Add(w); if (w.Title != n.Title) { w.Title = n.Title; changed = true; }
            }
            if (now.Count > 0) { keep.AddRange(now); changed = true; }
            if (keep.Count != list.Count || now.Count > 0) LoadIcons(keep);
            if (!changed) return; list = keep; int i = list.IndexOf(choice); at = i >= 0 ? i : Math.Min(at, list.Count - 1);
            if (window != null && window.IsOpen) window.Open(monitor, list, at);
        }
        internal void Select(int i) { if (i == at || i < 0 || i >= list.Count) return; at = i; if (window != null && window.IsOpen) window.Select(i); }
        void Cancel() { if (!open) return; Hide(); }
        void Hide() { key.End(); open = false; show.Stop(); watch.Stop(); if (window != null) window.Close(); }
        static bool Alive(AppWindow w) { uint pid; return Native.GetWindowThreadProcessId(w.Handle, out pid) != 0 && pid == w.Pid; }
        internal void Go()
        {
            if (!open) return; var w = at < list.Count ? list[at] : null; Hide(); if (w == null || !Alive(w)) return;
            IntPtr h = w.Handle, was = Native.GetForegroundWindow(); if (Front(h) && !Native.IsIconic(h)) return; Shell.Claim(); if (Genie.Restore(h)) return; Shell.Activate(h);
            int n = 0; var t = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(60) }; uint input = LookNative.LastInput(); // Windows may refuse the first time
            t.Tick += delegate { if (stopped || open || Front(h) || ++n > 3 || !Alive(w) || Native.GetForegroundWindow() != was || Shell.Activated != h || input != LookNative.LastInput()) { t.Stop(); return; } Shell.Claim(); Native.SetForegroundWindow(Native.IsWindowEnabled(h) ? h : Native.GetLastActivePopup(h)); input = LookNative.LastInput(); }; t.Start();
        }
        static bool Front(IntPtr h) { return Native.GetAncestor(Native.GetForegroundWindow(), 3) == Native.GetAncestor(h, 3); }
        void Watch()
        {
            if (!open) { watch.Stop(); return; }
            if (window != null && window.IsOpen && window.Outside()) { Cancel(); return; }
            if ((DockNative.GetAsyncKeyState(0x12) & 0x8000) == 0) { if (++loose >= 3) Go(); return; } loose = 0; // the release did not come to us
        }

        // ---------------------------------------------------------------- icons, in the background
        internal const double Big = 96;
        int iconPx;
        static string KeyOf(AppWindow w) { return string.IsNullOrEmpty(w.Aumid) && string.IsNullOrEmpty(w.ExePath) ? "|" + w.Handle : w.Aumid + "|" + w.ExePath; }
        internal BitmapSource Icon(AppWindow w) { BitmapSource b; icons.TryGetValue(KeyOf(w), out b); return b; }
        void LoadIcons(List<AppWindow> l)
        {
            int px = (int)Math.Round(Big * MonitorInfo.All().Select(m => m.Scale).DefaultIfEmpty(1).Max());
            if (iconPx != px) { iconPx = px; icons.Clear(); asked.Clear(); }
            else DockIcons.Retain(icons, asked, l.Select(KeyOf));
            foreach (var w in l)
            {
                string k = KeyOf(w); if (!asked.Add(k)) continue; if (worker == null) worker = new DockWorker(); var one = w; bool mac = macIcons;
                worker.Post(delegate
                {
                    BitmapSource b = null; try { var names = new List<string>(); if (!string.IsNullOrEmpty(one.Aumid)) names.Add("shell:AppsFolder\\" + one.Aumid); if (one.ExePath != null) names.Add(one.ExePath); b = DockIcons.App(names, one.Handle, px, px)[0]; } catch (Exception e) { Log.Error("switch icon", e); }
                    ui.BeginInvoke(new Action(delegate { if (stopped || mac != macIcons || px != iconPx || !DockIcons.Current(asked, k)) return; if (b == null) { asked.Remove(k); return; } icons[k] = b; if (open && window != null && window.IsOpen) Guard(window.Pictures); }));
                });
            }
        }
    }

    // As the menu: SpotPlate (blur) and above it a WPF window. Both are kept, hidden.
    class SwitchWindow : IDisposable
    {
        const double Radius = 28, Room = 60, Side = 18, Name_ = 34, Least = 380;
        class Cell { public AppWindow W; public Border View; public Image Icon; public FrameworkElement Blank; }
        readonly SwitchModule owner; readonly Window win; readonly IntPtr hwnd; readonly SpotPlate plate; readonly DockGlass glass; readonly ScaleTransform zoom = new ScaleTransform(1, 1); readonly SpotShadow shadow; readonly Border panel; readonly Canvas canvas = new Canvas(); readonly Border mark; readonly MacText name;
        List<Cell> cells = new List<Cell>(); MonitorInfo monitor; double wide, tall, cell; int frames, shownAt; bool hidden = true, disposed; POINT rest, origin;
        public bool IsOpen { get; private set; } public int Columns { get; private set; } internal readonly bool Light = Theme.Light;

        public SwitchWindow(SwitchModule owner)
        {
            this.owner = owner; plate = new SpotPlate(); glass = DockGlass.Create(plate.Handle);
            mark = new Border { Background = Theme.Duo(0x42FFFFFF, 0x2E000000), IsHitTestVisible = false };
            name = new MacText { FontFamily = Theme.Font, FontSize = 14, FontWeight = FontWeights.Medium, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis, IsHitTestVisible = false };
            panel = new Border { Child = canvas, CornerRadius = new CornerRadius(Radius), Background = glass != null ? Theme.Glass : Theme.Solid, BorderBrush = Theme.Rim, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            shadow = new SpotShadow(Radius) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            var root = new Grid { Margin = new Thickness(Room), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, LayoutTransform = Transform.Identity }; root.Children.Add(shadow); root.Children.Add(panel); var outer = new Grid { LayoutTransform = zoom }; outer.Children.Add(root);
            win = new Window { Title = "MacShell Alt+Tab", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Focusable = false, Topmost = true, Content = outer, UseLayoutRounding = true, Width = 10, Height = 10, Left = -30000, Top = -30000 };
            TextOptions.SetTextRenderingMode(win, TextRenderingMode.Grayscale); hwnd = new WindowInteropHelper(win).EnsureHandle();
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE)); int on = 1; foreach (var h in new[] { hwnd, plate.Handle }) Native.DwmSetWindowAttribute(h, 3, ref on, 4); // no transitions
            HwndSource.FromHwnd(hwnd).AddHook(Proc);
        }
        IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x21) { handled = true; return new IntPtr(3); } // WM_MOUSEACTIVATE: MA_NOACTIVATE
            if (msg == 0x10 && !disposed) handled = true; return IntPtr.Zero; // WM_CLOSE: it is used again
        }

        // Also called while it is open, when the windows have changed.
        public void Open(MonitorInfo mon, List<AppWindow> list, int at)
        {
            bool first = !IsOpen; double k = mon.Scale; Lay(mon, list, at);
            if (first) { MissionStage.Cloak(hwnd, true); MissionStage.Cloak(plate.Handle, true); Native.GetCursorPos(out rest); shownAt = Environment.TickCount; foreach (int b in new[] { 1, 2, 4 }) DockNative.GetAsyncKeyState(b); }
            int pw = (int)Math.Round(wide * k), ph = (int)Math.Round(tall * k), x = mon.Bounds.Left + (mon.Bounds.Width - pw) / 2, y = mon.Bounds.Top + (mon.Bounds.Height - ph) / 2, pad = (int)Math.Round(Room * k), w = (int)Math.Ceiling((wide + 2 * Room) * k), h = (int)Math.Ceiling((tall + 2 * Room) * k); origin = new POINT { X = x, Y = y };
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x - pad, y - pad, w, h, Native.SWP_NOACTIVATE);
            double unit = k / HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11; zoom.ScaleX = zoom.ScaleY = unit; // WPF may already count in the pixels of that monitor
            if (first) win.Show(); shadow.Fit(wide, tall); win.UpdateLayout(); Native.SetWindowPos(plate.Handle, IntPtr.Zero, x, y, pw, ph, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER); if (glass != null) glass.Shape(0, pw, ph, Radius * k);
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x - pad, y - pad, w, h, Native.SWP_NOACTIVATE); Native.SetWindowPos(plate.Handle, hwnd, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            if (first) { hidden = true; frames = 0; CompositionTarget.Rendering -= Drawn; CompositionTarget.Rendering += Drawn; }
        }
        void Lay(MonitorInfo mon, List<AppWindow> list, int at)
        {
            monitor = mon; double k = mon.Scale, max = mon.Bounds.Width / k * 0.92 - 2 * Side, high = mon.Bounds.Height / k * 0.8; int n = list.Count, cols = 0, rows = 1;
            for (cell = 120; ; cell -= 8) { cols = Math.Max(1, (int)(max / cell)); rows = (n + cols - 1) / cols; if (rows == 1 || (cell <= 80 && rows * cell <= high) || cell <= 48) break; }
            cols = (n + rows - 1) / rows; Columns = cols; double inner = cols * cell, icon = Math.Round(cell * 0.8); wide = Math.Max(Least, inner + 2 * Side); tall = rows * cell + 2 * Side - 4 + Name_; double left = Math.Round((wide - inner) / 2);
            canvas.Children.Clear(); cells = new List<Cell>(); mark.Width = mark.Height = cell - 4; mark.CornerRadius = new CornerRadius(Math.Round(cell * 0.19)); canvas.Children.Add(mark);
            for (int i = 0; i < n; i++)
            {
                // An app may never supply an icon. An empty tile looks like a second selection.
                var glyph = MenuBarModule.Glyph("\uE71D", Math.Round(icon * 0.42)); glyph.HorizontalAlignment = HorizontalAlignment.Center;
                var blank = new Border { Width = icon * 0.8, Height = icon * 0.8, CornerRadius = new CornerRadius(icon * 0.18), Background = Theme.Hover, Child = glyph };
                var c = new Cell { W = list[i], Icon = new Image { Width = icon, Height = icon, Stretch = Stretch.Uniform }, Blank = blank };
                RenderOptions.SetBitmapScalingMode(c.Icon, BitmapScalingMode.HighQuality); var g = new Grid(); g.Children.Add(c.Blank); g.Children.Add(c.Icon);
                c.View = new Border { Width = cell, Height = cell, Background = Brushes.Transparent, Child = g, Opacity = Native.IsIconic(c.W.Handle) ? 0.6 : 1 }; AutomationProperties.SetName(c.View, c.W.Title); int me = i; // minimised ones are paler
                int row = i / cols, inRow = row == rows - 1 ? n - row * cols : cols; Canvas.SetLeft(c.View, left + (i % cols) * cell + Math.Round((cols - inRow) * cell / 2)); Canvas.SetTop(c.View, Side - 4 + row * cell);
                c.View.MouseMove += delegate { POINT p; Native.GetCursorPos(out p); if (p.X == rest.X && p.Y == rest.Y) return; rest = p; owner.Select(me); }; // Windows also tells of a mouse that rests
                c.View.MouseLeftButtonDown += delegate { if (c.View.CaptureMouse()) g.Opacity = Theme.PressOpacity; }; c.View.LostMouseCapture += delegate { g.Opacity = 1; };
                c.View.MouseLeftButtonUp += delegate { if (!c.View.IsMouseCaptured) return; c.View.ReleaseMouseCapture(); if (!new Rect(c.View.RenderSize).Contains(Mouse.GetPosition(c.View)) || c.View.Parent != canvas) return; owner.Select(me); owner.Go(); };
                canvas.Children.Add(c.View); cells.Add(c);
            }
            canvas.Children.Add(name); panel.Width = wide; panel.Height = tall; Pictures(); IsOpen = true; Select(at);
        }
        void Drawn(object s, EventArgs e) { if (++frames >= 2) Reveal(); }
        void Reveal() { CompositionTarget.Rendering -= Drawn; if (!hidden || !IsOpen) return; hidden = false; MissionStage.Cloak(plate.Handle, false); MissionStage.Cloak(hwnd, false); }
        public void Close() { if (!IsOpen) return; IsOpen = false; CompositionTarget.Rendering -= Drawn; win.Hide(); Native.ShowWindow(plate.Handle, Native.SW_HIDE); canvas.Children.Clear(); cells.Clear(); }
        public void Pictures() { foreach (var c in cells) { var b = owner.Icon(c.W); if (c.Icon.Source != b) c.Icon.Source = b; c.Blank.Visibility = b == null ? Visibility.Visible : Visibility.Hidden; } }
        // The name stands under the chosen icon, as far as the panel leaves room.
        public void Select(int i)
        {
            if (i < 0 || i >= cells.Count) return; var c = cells[i]; double x = Canvas.GetLeft(c.View), y = Canvas.GetTop(c.View); Canvas.SetLeft(mark, x + 2); Canvas.SetTop(mark, y + 2);
            name.Text = c.W.Title; name.MaxWidth = wide - 2 * Side; name.Measure(new Size(name.MaxWidth, 100)); double w = name.DesiredSize.Width;
            Canvas.SetLeft(name, Math.Round(Math.Max(Side, Math.Min(wide - Side - w, Columns >= cells.Count ? x + (cell - w) / 2 : (wide - w) / 2)))); Canvas.SetTop(name, tall - Name_ - 4);
        }
        // A click somewhere else.
        public bool Outside()
        {
            if (hidden && unchecked(Environment.TickCount - shownAt) > 120) Reveal();
            bool now = false; foreach (int b in new[] { 1, 2, 4 }) now |= (DockNative.GetAsyncKeyState(b) & 0x8001) != 0; if (!now) return false; POINT p; Native.GetCursorPos(out p); double k = monitor.Scale;
            return p.X < origin.X || p.Y < origin.Y || p.X >= origin.X + wide * k || p.Y >= origin.Y + tall * k;
        }
        public void Dispose() { if (disposed) return; disposed = true; try { Close(); } catch (Exception e) { Log.Error("switch", e); } if (glass != null) glass.Dispose(); plate.DestroyHandle(); win.Close(); }
    }
}
