// Maximised windows as on a Mac: they fill the space between the top bar and the Dock but keep a small distance from the edges.
// Windows itself puts a maximised window into the work area, so the work area is made a little smaller: the bar and the Dock reserve
// a bit more than they are high (AppBar.Gap), and where there is none, an invisible strip reserves the edge. The windows stay really
// maximised, nothing in them is touched, and full-screen programs, which take the whole monitor, are not affected.
// If the program dies, Windows removes the reservations by itself.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;

namespace MacShell
{
    public class GapsModule : IModule
    {
        const double Size = 8;                                      // at 100 % scale
        const int Changed = 0x8000 + 77;                            // the callback message Core registers
        static GapsModule current;
        // Not shown, only holds the reservation. Told by the shell when another bar came or went.
        class Holder : System.Windows.Forms.NativeWindow
        {
            public Action Moved;
            protected override void WndProc(ref System.Windows.Forms.Message m) { if (m.Msg == Changed && m.WParam.ToInt64() == 1 && Moved != null) Moved(); base.WndProc(ref m); }
        }
        class Strip { public string Device; public uint Edge; public int Px; public AppBar Bar; public Holder Window; }
        readonly List<Strip> strips = new List<Strip>(); DispatcherTimer settle, again; int left, still; bool paused, stopped; string area = "";
        readonly Dictionary<IntPtr, int> tries = new Dictionary<IntPtr, int>(); readonly Dictionary<IntPtr, int> last = new Dictionary<IntPtr, int>();
        IntPtr hook, watched; Native.WinEventProc proc; readonly Corners corners = new Corners(); DispatcherTimer order;

        public void Start()
        {
            current = this; proc = OnLocation;
            // The shell needs a moment for a new work area, and it does not move windows that are maximised already.
            settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; settle.Tick += delegate { Follow(); if (--left <= 0) settle.Stop(); };
            again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; again.Tick += delegate { again.Stop(); Fit(); };
            order = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
            order.Tick += delegate
            {
                // Foreground, visibility and location events are immediate. Only the fallback for
                // silent z-order changes can slow down when the desktop has been idle.
                bool idle = unchecked((uint)Environment.TickCount - LookNative.LastInput()) > 4000;
                order.Interval = TimeSpan.FromMilliseconds(idle ? 2000 : 500); Round();
            };
            Shell.WindowLayoutChanged += Round; Shell.DisplaysChanged += OnDisplays; Shell.ExplorerRestarted += OnExplorer; Shell.ForegroundChanged += Watch; Shell.FullscreenChanged += Watch;
            Features.Changed += Fit; Taskbar.PeekChanged += Fit; AppBar.Gap = Size; Bars(); Fit(); Watch();
        }
        public void Stop()
        {
            stopped = true; if (current == this) current = null; order.Stop(); corners.Free(); Shell.WindowLayoutChanged -= Round; Shell.DisplaysChanged -= OnDisplays; Shell.ExplorerRestarted -= OnExplorer; Shell.ForegroundChanged -= Watch; Shell.FullscreenChanged -= Watch;
            Features.Changed -= Fit; Taskbar.PeekChanged -= Fit; again.Stop(); Unhook();
            AppBar.Gap = 0; Clear(s => true); Bars(); Run(10); // the windows get the whole area back
        }
        // Around switching the bar or the Dock: they must not find a strip of ours at their edge.
        public static void Pause(bool on) { var c = current; if (c == null) return; c.paused = on; if (on) c.Clear(s => s.Edge == AppBar.Top || s.Edge == AppBar.Bottom); else c.Fit(); }

        // Give a newly enabled Dock the bottom edge before it reserves any space.
        internal static void ForDock(MonitorInfo m)
        {
            current?.Clear(s => s.Edge == AppBar.Bottom && s.Device == m.Device);
        }
        static void Bars() { MenuBarModule.Replace(); DockModule.Replace(); }
        void Clear(Func<Strip, bool> which) { foreach (var s in strips.Where(which).ToList()) { s.Bar.Release(); s.Window.Moved = null; s.Window.DestroyHandle(); strips.Remove(s); } }
        void OnDisplays() { corners.Free(); Fit(); } // the desktop window begins somewhere else now
        void OnExplorer() { corners.Free(); Clear(s => true); Fit(); }
        void Fit()
        {
            if (paused || stopped || Taskbar.Peeking) return; // the taskbar shows for a moment only: nothing moves for it
            var want = new List<Strip>(); var all = MonitorInfo.All();
            foreach (var m in all)
                foreach (uint e in new[] { AppBar.Left, AppBar.Right, AppBar.Top, AppBar.Bottom })
                    if (!(e == AppBar.Top && Features.Active("bar")) && !(e == AppBar.Bottom && DockModule.UsesEdge(m))) want.Add(new Strip { Device = m.Device, Edge = e, Px = (int)Math.Round(Size * m.Scale) });
            Clear(s => !want.Any(w => w.Device == s.Device && w.Edge == s.Edge && w.Px == s.Px));
            foreach (var m in all)
                foreach (var w in want.Where(x => x.Device == m.Device))
                {
                    var s = strips.FirstOrDefault(x => x.Device == w.Device && x.Edge == w.Edge);
                    if (s == null)
                    {
                        s = w; s.Window = new Holder { Moved = delegate { if (!again.IsEnabled && !stopped) again.Start(); } };
                        s.Window.CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellGap", Style = unchecked((int)0x80000000), ExStyle = 0x08000080 }); // popup, never shown; no-activate, tool window
                        s.Bar = new AppBar(s.Window.Handle, s.Edge); strips.Add(s);
                    }
                    s.Bar.Reserve(m, s.Px);
                }
            Run(30);
        }

        // When the program ends there is no timer any more: a moment for the shell, then the windows get the whole area back.
        public static void Finish()
        {
            var g = new GapsModule(); var w = System.Diagnostics.Stopwatch.StartNew();
            while (w.ElapsedMilliseconds < 700) { System.Threading.Thread.Sleep(60); var all = MonitorInfo.All(); string now = Area(all); if (now != g.area) { g.area = now; g.still = 0; continue; } if (++g.still >= 2) Native.EnumWindows(delegate (IntPtr h, IntPtr l) { g.Settle(h, all); return true; }, IntPtr.Zero); }
        }
        static string Area(List<MonitorInfo> all) { return string.Join("|", all.Select(m => m.Device + " " + m.Work.Left + " " + m.Work.Top + " " + m.Work.Right + " " + m.Work.Bottom)); }
        void Run(int ticks) { left = ticks; still = 0; tries.Clear(); last.Clear(); settle.Start(); }
        // Once the area has settled, the windows that are maximised already fill it.
        void Follow()
        {
            if (Taskbar.Peeking) return;
            var all = MonitorInfo.All(); string now = Area(all);
            if (now != area) { area = now; still = 0; return; }
            if (++still < 2) return;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l) { Settle(h, all); return true; }, IntPtr.Zero); Round();
        }
        // Brings the visible frame of a maximised window to the edges of the work area. The invisible borders differ between programs;
        // Explorer, for one, shows 8 px more at the top than others,
        // and goes back there unless it is asked to be strictly below the edge of the area: hence one more pixel.
        void Settle(IntPtr h, List<MonitorInfo> all)
        {
            int cloak; if (!Maximised(h, out cloak) || (cloak & ~2) != 0) return; // 2: on another virtual desktop
            IntPtr mon = Native.MonitorFromWindow(h, 2); var m = all.FirstOrDefault(x => x.Handle == mon); if (m == null) return;
            RECT r, f; if (!Native.GetWindowRect(h, out r) || GapsNative.DwmGetWindowAttribute(h, 9, out f, 16) != 0) return; // DWMWA_EXTENDED_FRAME_BOUNDS
            RECT w = m.Work; int a = w.Left - f.Left, b = w.Top - f.Top, c = w.Right - f.Right, d = w.Bottom - f.Bottom, most = (int)((StageModule.Wide + 36) * m.Scale); // the largest step there is: Stage Manager switched on or off
            var by = new[] { a, b, c, d }; if (by.All(x => Math.Abs(x) <= 1) || by.Any(x => Math.Abs(x) > most)) return; // right already, or a window with a size of its own
            int n, t, now = Environment.TickCount; if (last.TryGetValue(h, out t) && unchecked(now - t) > 2000) tries.Remove(h);
            tries.TryGetValue(h, out n); if (n >= 3) return; tries[h] = n + 1; last[h] = now; if (b > 0 && (n > 0 || (a | c | d) == 0)) b++; // it does not want to
            Native.SetWindowPos(h, IntPtr.Zero, r.Left + a, r.Top + b, r.Width - a + c, r.Height - b + d, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | 0x4000); // asynchronous
        }

        static bool Maximised(IntPtr h, out int cloak)
        {
            cloak = 0; if (!GapsNative.IsZoomed(h) || !Native.IsWindowVisible(h) || Native.IsIconic(h)) return false;
            if ((Native.GetWindowLongPtr(h, -16).ToInt64() & 0x40000) == 0) return false; // no sizing border: a full-screen program that calls itself maximised
            if (Native.DwmGetWindowAttribute(h, 14, out cloak, 4) != 0) cloak = 0; return true;
        }
        // Round corners on the windows that Windows leaves square: maximised ones and those side by side. None on the monitor of a full-screen program.
        void Round() { if (!stopped) RoundOn(MonitorInfo.All()); }
        void RoundOn(List<MonitorInfo> screens)
        {
            var open = screens.Where(m => !Shell.IsFullscreen(m)).ToList(); var all = new List<Corners.Win>(); uint me = GapsNative.GetCurrentProcessId();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true; long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64(); if ((ex & 0x20) != 0 || (ex & 0x8040080) == 0x8000080) return true; // the mouse goes through it, or a tool window that is never active: a picture over the screen, as NVIDIA's empty overlay, not a window
                uint pid; Native.GetWindowThreadProcessId(h, out pid); if (pid == me) return true; int cloak; if (Native.DwmGetWindowAttribute(h, 14, out cloak, 4) == 0 && cloak != 0) return true;
                RECT f, o; if (GapsNative.DwmGetWindowAttribute(h, 9, out f, 16) != 0 || !Native.GetWindowRect(h, out o) || f.Width < 40 || f.Height < 40) return true;
                IntPtr mon = Native.MonitorFromWindow(h, 2); var m = open.FirstOrDefault(x => x.Handle == mon); if (m == null) return true; string c = Native.Class(h); if (c == "Progman" || c == "WorkerW") return true;
                all.Add(new Corners.Win { H = h, F = f, O = o, Size = Corners.For(m), Square = Square(h, f, m) }); return true;
            }, IntPtr.Zero);
            corners.Update(all); if (corners.Shown != order.IsEnabled) order.IsEnabled = corners.Shown;
        }
        static bool Square(IntPtr h, RECT f, MonitorInfo m)
        {
            if ((Native.GetWindowLongPtr(h, -16).ToInt64() & 0x40000) == 0) return false; RECT w = m.Work; // no sizing border: see Maximised
            if (GapsNative.IsZoomed(h)) return Math.Abs(f.Left - w.Left) <= 2 && Math.Abs(f.Top - w.Top) <= 2 && Math.Abs(f.Right - w.Right) <= 2 && Math.Abs(f.Bottom - w.Bottom) <= 2;
            return GapsNative.IsWindowArranged(h);
        }

        // The active window being maximised: only its own thread is listened to, and nothing while a full-screen program is in front.
        void Watch()
        {
            if (stopped) return; IntPtr h = Native.GetForegroundWindow(); var screens = MonitorInfo.All(); RoundOn(screens);
            IntPtr mon = Native.MonitorFromWindow(h, 2); if (screens.Any(m => m.Handle == mon && Shell.IsFullscreen(m))) { Unhook(); return; }
            if (h == watched && hook != IntPtr.Zero) return; Unhook();
            uint pid, tid = Native.GetWindowThreadProcessId(h, out pid); if (h == IntPtr.Zero || tid == 0 || pid == GapsNative.GetCurrentProcessId()) return;
            watched = h; hook = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, proc, pid, tid, 0); tries.Remove(h); One();
        }
        void Unhook() { if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook); hook = watched = IntPtr.Zero; }
        void OnLocation(IntPtr k, uint e, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (h != watched || obj != 0 || child != 0) return;
            RECT f; if (GapsNative.DwmGetWindowAttribute(h, 9, out f, 16) != 0) return; bool snapped = GapsNative.IsWindowArranged(h);
            if (!GapsNative.IsZoomed(h)) { tries.Remove(h); if (snapped ? !corners.Holds(h, f) : corners.Holds(h)) Round(); return; }
            One(); if (!corners.Holds(h, f)) Round();
        }
        void One() { if (!stopped && !paused && !Taskbar.Peeking && !settle.IsEnabled && GapsNative.IsZoomed(watched)) Settle(watched, MonitorInfo.All()); }
    }

    static class GapsNative
    {
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [System.Runtime.InteropServices.DllImport("user32.dll")] public static extern bool IsWindowArranged(IntPtr h); // put beside others by Windows
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] public static extern uint GetCurrentProcessId();
        [System.Runtime.InteropServices.DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
    }
}
