// A window shown for a moment where it stands on the monitor, while the mouse rests on its picture above the Dock. Windows calls it "peek".
// Only a live picture of it in a surface of our own is shown: the window itself, the order of the windows and the focus are not touched, and
// clicks go through.
using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;

namespace MacShell
{
    class WindowPeek : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)] struct PLACE { public int Length, Flags, Show; public POINT Min, Max; public RECT Normal; }
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref PLACE p);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint what);
        const int After = 350, Fade = 120; // ms

        SpotPlate plate; IntPtr target, thumb, want; int since; double from, to, now; readonly Stopwatch run = new Stopwatch(); bool moving;
        internal IntPtr Target { get { return target; } } internal double Shown { get { return now; } } internal RECT At { get; private set; } internal IntPtr Handle { get { return plate == null ? IntPtr.Zero : plate.Handle; } }

        // h: the window whose picture is under the mouse, or zero. Called again and again while the pictures are there.
        public void Look(IntPtr h)
        {
            if (h != want) { want = h; since = Environment.TickCount; }
            if (h == IntPtr.Zero) { Hide(); return; } if (h == target && to > 0) return;
            if (to > 0 || now > 0.5 || unchecked(Environment.TickCount - since) >= After) Show(h); // going on to the next picture needs no waiting
        }
        void Show(IntPtr h)
        {
            if (!Native.IsWindow(h)) { Leave(); return; } Drop(); RECT at; if (plate == null) { plate = new SpotPlate(); int on = 1, square = 1; Native.DwmSetWindowAttribute(plate.Handle, 3, ref on, 4); Native.DwmSetWindowAttribute(plate.Handle, 12, ref on, 4); Native.DwmSetWindowAttribute(plate.Handle, 33, ref square, 4); MissionNative.SetProp(plate.Handle, "NonRudeHWND", new IntPtr(1)); }
            SIZE z; if (MissionNative.DwmRegisterThumbnail(plate.Handle, h, out thumb) != 0) { thumb = IntPtr.Zero; Leave(); return; }
            if (MissionNative.DwmQueryThumbnailSourceSize(thumb, out z) != 0 || z.W < 8 || z.H < 8 || !Place(h, z, out at) || Playing(at)) { Drop(); Leave(); return; }
            target = h; At = at; double was = now; now = Motion.Enabled ? was : 1; Paint(); if (thumb == IntPtr.Zero) return;
            Native.SetWindowPos(plate.Handle, Lowest(), at.Left, at.Top, at.Right - at.Left, at.Bottom - at.Top, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW); Go(1);
        }
        // Nothing comes over a game.
        static bool Playing(RECT r) { int x = (r.Left + r.Right) / 2, y = (r.Top + r.Bottom) / 2; return MonitorInfo.All().Any(m => x >= m.Bounds.Left && x < m.Bounds.Right && y >= m.Bounds.Top && y < m.Bounds.Bottom && Shell.IsFullscreen(m)); }
        // Under all the windows that are always in front, among them the Dock, the bar and the pictures; above all the others.
        IntPtr Lowest()
        {
            IntPtr last = Native.HWND_TOPMOST; int n = 0;
            for (IntPtr h = GetWindow(plate.Handle, 0); h != IntPtr.Zero && n++ < 5000; h = GetWindow(h, 2)) { if (h == plate.Handle) continue; if ((Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & 8) == 0) break; last = h; }
            return last;
        }
        // Where the picture of this size belongs. A minimised window: where it would come back.
        internal static bool Place(IntPtr h, SIZE z, out RECT at)
        {
            at = new RECT(); RECT r;
            if (!Native.IsIconic(h)) { if (MissionNative.DwmGetWindowAttribute(h, 9, out r, 16) != 0 && !Native.GetWindowRect(h, out r)) return false; if (Math.Abs(r.Right - r.Left - z.W) > 2) { RECT whole; if (Native.GetWindowRect(h, out whole) && Math.Abs(whole.Right - whole.Left - z.W) <= 2) r = whole; } }
            else
            {
                var p = new PLACE(); p.Length = Marshal.SizeOf(p); if (!GetWindowPlacement(h, ref p)) return false; r = p.Normal;
                var s = System.Windows.Forms.Screen.FromRectangle(System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, Math.Max(r.Left + 1, r.Right), Math.Max(r.Top + 1, r.Bottom)));
                if ((p.Flags & 2) != 0) { var a = s.WorkingArea; r = new RECT { Left = a.Left, Top = a.Top, Right = a.Right, Bottom = a.Bottom }; } // it was maximised
                else if ((Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOOLWINDOW) == 0) { int dx = s.WorkingArea.Left - s.Bounds.Left, dy = s.WorkingArea.Top - s.Bounds.Top; r.Left += dx; r.Right += dx; r.Top += dy; r.Bottom += dy; } // counted from the work area
            }
            // The invisible frame is at the sides and below, never above.
            int w = r.Right - r.Left, x = r.Left + (w - z.W) / 2; if (w < 8) return false; at = new RECT { Left = x, Top = r.Top, Right = x + z.W, Bottom = r.Top + z.H }; return true;
        }
        void Paint()
        {
            if (thumb == IntPtr.Zero) return; var p = new MissionNative.THUMB { Flags = 1 | 4 | 8, Opacity = (byte)Math.Round(255 * now), Visible = 1 }; p.Dest.Right = At.Right - At.Left; p.Dest.Bottom = At.Bottom - At.Top;
            if (MissionNative.DwmUpdateThumbnailProperties(thumb, ref p) != 0) Leave(); // the window is gone
        }
        void Go(double target) { from = now; to = target; if (!Motion.Enabled || from == to) { now = to; Paint(); if (to == 0) Leave(); return; } run.Restart(); if (!moving) CompositionTarget.Rendering += Frame; moving = true; }
        void Frame(object s, EventArgs e)
        {
            double t = Math.Min(1, run.Elapsed.TotalMilliseconds / Fade); now = from + (to - from) * Theme.EaseOut(t); if (t >= 1) Still(); Paint(); if (t >= 1 && to == 0) Leave();
        }
        void Still() { if (moving) CompositionTarget.Rendering -= Frame; moving = false; }
        // It fades away; when the window was chosen it is there itself by then.
        public void Hide() { want = IntPtr.Zero; if (to > 0) Go(0); }
        void Leave() { Still(); now = to = 0; Drop(); if (plate != null) Native.ShowWindow(plate.Handle, Native.SW_HIDE); }
        void Drop() { if (thumb != IntPtr.Zero) MissionNative.DwmUnregisterThumbnail(thumb); thumb = target = IntPtr.Zero; }
        public void Dispose() { Leave(); if (plate != null) plate.DestroyHandle(); plate = null; }
    }
}
