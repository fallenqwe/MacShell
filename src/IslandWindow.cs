// The window that opens over an island of the Dock: the chats of Telegram, the servers of Discord. It stays until it is closed, above the
// other windows: one answers while looking something up. Its edges can be pulled and the size is remembered.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    abstract class IslandWindow : IDisposable
    {
        protected const double Head = 42; readonly double least, low; readonly bool left; double wide, tall;
        protected readonly Window win; protected readonly IntPtr hwnd; protected readonly Border room = new Border(); protected readonly ChatLabel name; protected readonly Grid head; protected bool disposed; protected double scale = 1; protected readonly string log;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1); Grip grip; MonitorInfo at; static readonly List<IslandWindow> all = new List<IslandWindow>();
        public bool IsOpen { get; private set; } public readonly bool Light = Theme.Light;
        // Everything that belongs to one such window is kept here, for this Windows account only.
        protected static string Place(string of) { return Log.Test ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MacShell", new DirectoryInfo(Log.Dir).Name, of) : Path.Combine(Log.Dir, of); }
        protected abstract string Folder { get; }

        protected abstract void Opening();                          // it has its place and is about to be shown
        protected abstract void Opened();
        protected abstract void Closed();
        protected abstract void Fit();                              // the size has changed
        protected virtual void Moved() { }
        protected virtual void Focus() { }                          // the keyboard goes where one types

        // least, low: the smallest size; left: it stands over the left edge of its island and not the right one.
        protected IslandWindow(string title, string heading, string id, double wide, double tall, double least, double low, bool left, FrameworkElement start, params FrameworkElement[] ends)
        {
            log = id; this.wide = wide; this.tall = tall; this.least = least; this.low = low; this.left = left;
            name = new ChatLabel(heading, 13, FontWeights.SemiBold); name.HorizontalAlignment = HorizontalAlignment.Center; name.VerticalAlignment = VerticalAlignment.Center; name.IsHitTestVisible = false; name.TextTrimming = TextTrimming.CharacterEllipsis; name.Margin = new Thickness(46 + 36 * Math.Max(0, ends.Length), 0, 46 + 36 * Math.Max(0, ends.Length), 0);
            var close = Button("\uE711", "Закрыть", Close); var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right }; foreach (var e in ends) { e.Margin = new Thickness(0); right.Children.Add(e); } right.Children.Add(close); start.HorizontalAlignment = HorizontalAlignment.Left;
            head = new Grid { Height = Head, Background = Theme.WindowHeader }; head.Children.Add(name); head.Children.Add(start); head.Children.Add(right);
            head.Children.Add(new Border { Height = 1, VerticalAlignment = VerticalAlignment.Bottom, Background = Theme.Rule, IsHitTestVisible = false });
            head.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { if (e.ButtonState == MouseButtonState.Pressed) try { win.DragMove(); } catch (InvalidOperationException) { } };
            var inside = new DockPanel(); DockPanel.SetDock(head, Dock.Top); inside.Children.Add(head); inside.Children.Add(room); var outer = new Grid { LayoutTransform = zoom, Children = { inside } };
            win = new Window { Title = title, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Background = Theme.Duo(0xFF212121, 0xFFF4F4F6), Foreground = Theme.Text, FontFamily = Theme.Font, UseLayoutRounding = true, Content = outer, Width = 10, Height = 10, Left = -32000, Top = -32000 };
            hwnd = new WindowInteropHelper(win).EnsureHandle(); Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr(Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64() | Native.WS_EX_TOOLWINDOW)); MenuBarModule.RoundWindow(hwnd);
            HwndSource.FromHwnd(hwnd).AddHook(delegate (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) { if (msg == 0x10 && !disposed) { handled = true; Close(); } return IntPtr.Zero; });
            ReadSize(); Native.SetWindowPos(hwnd, IntPtr.Zero, -32000, -32000, (int)this.wide, (int)this.tall, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER); // a page can be loaded before the window is shown: it must not lay itself out for a window of nothing
            win.LocationChanged += delegate { Moved(); if (grip != null) grip.Moved(); }; win.SizeChanged += delegate { Fit(); if (grip != null) grip.Moved(); };
            win.Activated += delegate { win.Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { if (IsOpen && InFront) Focus(); })); }; all.Add(this);
        }
        protected bool InFront { get { return win.IsActive && Native.GetForegroundWindow() == hwnd; } }
        protected static MenuBarModule.FlatButton Button(string glyph, string name, Action click)
        {
            var g = MenuBarModule.Glyph(glyph, 13); g.HorizontalAlignment = HorizontalAlignment.Center; var b = new MenuBarModule.FlatButton(g, new Thickness(0), 14) { Width = 28, Height = 28, Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(b, name); b.ToolTip = name; b.Click += delegate { click(); }; return b;
        }
        // A sentence in the middle, with a button if there is something to do.
        protected static FrameworkElement Notice(string s, string verb = null, Action act = null)
        {
            var t = MenuBarModule.Label(s, 13); t.Foreground = Theme.SubText; t.TextWrapping = TextWrapping.Wrap; t.TextAlignment = TextAlignment.Center; var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(28, 0, 28, Head) }; p.Children.Add(t); if (act == null) return p;
            var b = new MenuBarModule.FlatButton(MenuBarModule.Label(verb, 13, FontWeights.Medium), new Thickness(14, 0, 14, 0), Theme.ControlRadius) { NormalBrush = Theme.Hover, HoverBrush = Theme.Selection, Height = 32, Margin = new Thickness(0, 12, 0, 0), HorizontalAlignment = HorizontalAlignment.Center }; AutomationProperties.SetName(b, verb); b.Click += delegate { act(); }; p.Children.Add(b); return p;
        }

        // ---------------------------------------------------------------- the size the user has given it, in units of 96 dpi, in a small file
        string SizeFile { get { return Path.Combine(Folder, "window-size"); } }
        void ReadSize()
        {
            try { if (!File.Exists(SizeFile)) return; var p = File.ReadAllText(SizeFile).Split(' '); int w, h; if (p.Length == 2 && int.TryParse(p[0], out w) && int.TryParse(p[1], out h)) { wide = Math.Max(least, Math.Min(4000, w)); tall = Math.Max(low, Math.Min(4000, h)); } }
            catch (Exception e) { Log.Error(log, e); }
        }
        void Resized(RECT r)
        {
            wide = r.Width / scale; tall = r.Height / scale;
            try { Directory.CreateDirectory(Folder); File.WriteAllText(SizeFile, Math.Round(wide).ToString(CultureInfo.InvariantCulture) + " " + Math.Round(tall).ToString(CultureInfo.InvariantCulture)); } catch (Exception e) { Log.Error(log, e); }
        }
        // For the moment at least this large, where it stands; 0, 0: as the user has it.
        protected void Stretch(double w, double h)
        {
            if (!IsOpen || at == null) return; var a = at.Inner; int gap = (int)Math.Round(10 * scale), pw = Math.Min((int)Math.Round(Math.Max(w, wide) * scale), a.Width - 2 * gap), ph = Math.Min((int)Math.Round(Math.Max(h, tall) * scale), a.Height - 2 * gap); RECT r; Native.GetWindowRect(hwnd, out r); if (r.Width == pw && r.Height == ph) return;
            int x = Math.Max(a.Left + gap, Math.Min(left ? r.Left : r.Right - pw, a.Right - gap - pw)), y = Math.Max(a.Top + gap, r.Bottom - ph); Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, pw, ph, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
        }

        // ---------------------------------------------------------------- who has the keyboard
        // The user is in this window, or it has just been opened and Windows has not brought it to the front yet.
        int openedAt; bool been;
        IntPtr returnTo;
        uint returnPid;
        DispatcherTimer retryFocus;

        // Hiding an active WPF flyout can give the keyboard to another topmost
        // overlay. Return it to the previous app only while this flyout still owns it.
        void RememberFocus()
        {
            var h = Native.GetForegroundWindow();
            if (h == hwnd) return;
            uint pid; Native.GetWindowThreadProcessId(h, out pid);
            if (h == IntPtr.Zero || pid == Me || Native.Class(h) == "Windows.UI.Core.CoreWindow")
                h = Shell.Behind;
            returnTo = h; Native.GetWindowThreadProcessId(h, out returnPid);
        }
        void StopRetry()
        {
            if (retryFocus != null) { retryFocus.Stop(); retryFocus = null; }
        }
        void ReleaseFocus()
        {
            StopRetry();
            var h = returnTo; returnTo = IntPtr.Zero;
            if (h == IntPtr.Zero || returnPid == 0 || returnPid == Me || Native.GetForegroundWindow() != hwnd) return;
            uint pid; Native.GetWindowThreadProcessId(h, out pid);
            if (pid != returnPid || !Native.IsWindowVisible(h) || !Native.IsWindowEnabled(h) ||
                Native.IsIconic(h) || Shell.Cloaked(h) ||
                (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_NOACTIVATE) != 0) return;
            Native.SetForegroundWindow(h);
        }
        public bool Using
        {
            get
            {
                if (!IsOpen) return false; IntPtr f = Native.GetForegroundWindow(); if (f == hwnd) { been = true; return true; } if (unchecked(Environment.TickCount - openedAt) < 600) return true; uint pid; Native.GetWindowThreadProcessId(f, out pid);
                return !been && unchecked(Environment.TickCount - openedAt) < 1500 || been && (f == IntPtr.Zero || pid == Me || Native.Class(f) == "Windows.UI.Core.CoreWindow"); // the emoji panel of Windows
            }
        }
        // The Dock that hides by itself stays while such a window is open on its screen. A click anywhere else ends that: it closes, and the Dock goes too.
        public static bool Holds(MonitorInfo m, POINT p)
        {
            bool any = false;
            foreach (var i in all.Where(i => i.IsOpen && i.at != null && i.at.Handle == m.Handle).ToList()) { RECT r; Native.GetWindowRect(i.hwnd, out r); if (i.Using || !i.been && p.X >= r.Left - 12 && p.X < r.Right + 12 && p.Y >= r.Top - 12 && p.Y < r.Bottom + 40) any = true; else if (!i.Mine()) i.Close(); else any = true; }
            return any;
        }
        // A window that belongs to this one, for example "Open file" of the page in it.
        bool Mine() { IntPtr f = Native.GetForegroundWindow(); return f != IntPtr.Zero && Native.GetAncestor(f, 3) == hwnd; }
        static readonly uint Me = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        // The menu of the Windows key closes at the same click, and Windows then gives the focus to the game behind it: ask again a few times.
        public void Front()
        {
            if (!IsOpen) return;
            StopRetry(); RememberFocus();
            been = false; openedAt = Environment.TickCount;
            var before = Native.GetForegroundWindow();
            bool game = at != null && Shell.IsFullscreen(at);
            if (before == hwnd) { been = true; Focus(); return; }
            Shell.Claim(); Native.SetForegroundWindow(hwnd);
            been = Native.GetForegroundWindow() == hwnd;
            if (been && !game) return; // Activated will focus the search or chat once.
            int n = 0;
            var timer = retryFocus = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(80) };
            timer.Tick += delegate
            {
                if (retryFocus != timer) return;
                if (disposed || !IsOpen || ++n > 10) { StopRetry(); return; }
                var f = Native.GetForegroundWindow();
                if (f == hwnd) { been = true; if (!game || n > 4) StopRetry(); return; }
                // Let a different window chosen by the user keep the focus.
                if ((been && (!game || n > 4)) || (f != IntPtr.Zero && f != before && f != returnTo))
                { StopRetry(); return; }
                Shell.Claim(); Native.SetForegroundWindow(hwnd);
            };
            timer.Start();
        }
        // The Windows key pressed in a window that stands over a full-screen game goes back to the game.
        public static bool BackToGame()
        {
            var w = all.FirstOrDefault(i => i.IsOpen && i.at != null && Shell.IsFullscreen(i.at) && i.Using); if (w == null) return false;
            var game = Shell.Behind; foreach (var i in all.Where(i => i.IsOpen && i.at != null && Shell.IsFullscreen(i.at)).ToList()) i.Close(); if (Native.IsWindow(game) && Native.IsWindowVisible(game) && !Native.IsIconic(game)) { Shell.Claim(); Native.SetForegroundWindow(game); } return true;
        }

        // above: the island, in pixels.
        public void Open(IslandSpot above, bool focus)
        {
            if (disposed || IsOpen) return; RememberFocus(); IsOpen = true; at = above.Monitor; var a = at.Inner; scale = at.Scale; int gap = (int)Math.Round(10 * scale); if (above.At.Top <= a.Top) above.At = left ? new RECT { Left = a.Left, Right = a.Left, Top = a.Bottom, Bottom = a.Bottom } : new RECT { Left = a.Right, Right = a.Right, Top = a.Bottom, Bottom = a.Bottom };
            int w = Math.Min((int)Math.Round(wide * scale), a.Width - 2 * gap), bottom = Math.Min(above.At.Top, a.Bottom) - gap, h = Math.Min((int)Math.Round(tall * scale), bottom - a.Top - gap);
            int x = Math.Max(a.Left + gap, Math.Min(left ? above.At.Left : above.At.Right - w, a.Right - gap - w)); Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, bottom - h, w, h, Native.SWP_NOACTIVATE);
            zoom.ScaleX = zoom.ScaleY = scale / HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11; Opening(); win.Show(); Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, bottom - h, w, h, Native.SWP_NOACTIVATE); Fit(); Opened(); been = false; openedAt = Environment.TickCount;
            DockModule.WindowOpened(at); if (focus) Front();
            if (grip == null) grip = new Grip(hwnd, Resized); grip.Show(scale, (int)Math.Round(least * scale), (int)Math.Round(low * scale));
        }
        public void Close()
        {
            if (!IsOpen) return; IsOpen = false; try { Closed(); } finally { ReleaseFocus(); if (grip != null) grip.Hide(); win.Hide(); }
        }
        protected abstract void Ended();
        public void Dispose() { if (disposed) return; disposed = true; all.Remove(this); IsOpen = false; ReleaseFocus(); Ended(); if (grip != null) grip.Close(); win.Close(); }
    }
}
