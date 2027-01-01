#if CURRENT
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Reflection;
using System.Threading;
using Forms = System.Windows.Forms;

namespace MacShell
{
    static partial class Perf
    {
        // A window outside of the screens that is never activated. Empty: a program that has not drawn yet.
        sealed class LateWindow : Forms.Form
        {
            public bool Empty;
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override Forms.CreateParams CreateParams { get { var c = base.CreateParams; c.ExStyle |= 0x08000080; return c; } }
            public LateWindow()
            {
                FormBorderStyle = Forms.FormBorderStyle.None; StartPosition = Forms.FormStartPosition.Manual; ShowInTaskbar = false;
                Bounds = new Rectangle(-9000, -9000, 1200, 800); BackColor = Color.FromArgb(24, 26, 27); DoubleBuffered = true;
            }
            [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, int flags);
            // Windows does not draw a window outside of the screens until somebody asks for its picture.
            public void Draw() { Invalidate(); using (var b = new Bitmap(Width, Height)) using (var g = Graphics.FromImage(b)) { IntPtr dc = g.GetHdc(); PrintWindow(Handle, dc, 2); g.ReleaseHdc(dc); } }
            protected override void OnPaint(Forms.PaintEventArgs e)
            {
                if (Empty) return;
                e.Graphics.FillRectangle(Brushes.Firebrick, 0, 0, 600, 400); e.Graphics.FillRectangle(Brushes.SeaGreen, 600, 400, 600, 400);
            }
        }
        static int Dot(int[] p, double x, double y) { return p[(int)(y * GenieStill.SmallH) * GenieStill.SmallW + (int)(x * GenieStill.SmallW)] & 0xFFFFFF; }
        static void GenieChecks()
        {
            int n = GenieStill.SmallW * GenieStill.SmallH;
            Func<Func<int, int>, int[]> make = f => { var a = new int[n]; for (int i = 0; i < n; i++) a[i] = f(i); return a; };
            var app = make(i => i % 160 < 40 ? 0x2A2C30 : i % 7 == 0 ? 0xE0E0E0 : 0x263334); var dark = make(i => i % 160 == 3 && i % 3 == 0 ? 0xFFFFFF : 0x263334);
            Check(GenieStill.Drawn(app, app), "same picture"); Check(!GenieStill.Drawn(app, make(i => 0)) && !GenieStill.Drawn(app, make(i => 0x263334)), "nothing or one colour is not drawn");
            Check(!GenieStill.Drawn(app, make(i => i < 160 * 4 ? 0x303030 : 0)), "a title bar alone is not enough"); Check(GenieStill.Drawn(app, make(i => i % 2 == 0 ? 0x101010 : 0x505050)), "another page is drawn");
            Check(GenieStill.Drawn(dark, dark) && !GenieStill.Drawn(dark, make(i => 0)), "a nearly plain program");
            var counts = new int[4096]; var empty = new int[n];
            for (int i = 0; i < 5; i++) Check(!GenieStill.Drawn(app, empty, counts) && GenieStill.Drawn(app, app, counts), "colours carried over from another frame");
            Check(Genie.Ease(0) == 0 && Genie.Ease(1) == 1 && Genie.Ease(0.34) < 0.17, "slow start covers the window Windows fades");

            using (var w = new LateWindow())
            {
                w.Show(); w.Draw(); ToastPump(150);
                var place = new Genie.Place { Outer = new RECT { Left = -9000, Top = -9000, Right = -7800, Bottom = -8200 }, Frame = new RECT { Left = -9000, Top = -9000, Right = -7800, Bottom = -8200 } };
                Func<int[]> see = () => { using (var p = GenieStill.Picture.Take(w.Handle, place, GenieStill.SmallW, GenieStill.SmallH)) return p == null ? null : p.Pixels(); };
                var live = see(); Check(live != null && Dot(live, 0.2, 0.2) == 0xB22222 && Dot(live, 0.8, 0.8) == 0x2E8B57 && Dot(live, 0.8, 0.2) == 0x181A1B, "picture of a window");
                using (var frame = GenieStill.Picture.Take(w.Handle, place, GenieStill.SmallW, GenieStill.SmallH))
                    Check(frame != null && ReferenceEquals(empty, frame.Pixels(empty)) && Dot(empty, 0.2, 0.2) == 0xB22222, "one pixel buffer for the whole watch");
                foreach (int late in new[] { 0, 300, 5000 })
                {
                    w.Empty = false; w.Draw(); Native.ShowWindow(w.Handle, 7); ToastPump(120); Check(Native.IsIconic(w.Handle), "minimised");
                    Check(Dot(see(), 0.2, 0.2) == 0xB22222, "picture of a minimised window");
                    var still = new GenieStill(w.Handle, place); bool ended = false; still.Ended = delegate { ended = true; };
                    var q = Stopwatch.StartNew(); while (!still.Ready && q.ElapsedMilliseconds < 1500) ToastPump(5); long made = q.ElapsedMilliseconds; Check(still.Ready, "still is ready");
                    w.Empty = late > 0; still.Cover(IntPtr.Zero); Native.ShowWindow(w.Handle, 4); w.Draw(); q.Restart(); IntPtr h = still.Handle;
                    var deadline = (System.Windows.Threading.DispatcherTimer)Get(still, "deadline");
                    Check(deadline.IsEnabled && deadline.Interval.TotalMilliseconds == GenieStill.MaxMs, "no deadline on the UI thread");
                    ToastPump(60); Check(Native.IsWindowVisible(h), "still is shown");
                    if (late == 5000) using (var p = GenieStill.Picture.Take(h, place, GenieStill.SmallW, GenieStill.SmallH)) { var a = p.Pixels(); Check(Dot(a, 0.2, 0.2) == 0xB22222 && Dot(a, 0.8, 0.8) == 0x2E8B57 && Dot(a, 0.8, 0.2) == 0x181A1B, "still shows the window as it was"); }
                    while (!ended && q.ElapsedMilliseconds < 2500) { ToastPump(5); if (w.Empty && q.ElapsedMilliseconds > late) { w.Empty = false; w.Draw(); } }
                    long gone = q.ElapsedMilliseconds; Console.WriteLine("still: made in " + made + " ms, drawn after " + late + " ms, gone after " + gone + " ms");
                    Check(ended && !Native.IsWindow(h) && !deadline.IsEnabled, "still is gone");
                    Check(late == 0 ? gone >= 100 && gone < 500 : late == 300 ? gone >= 300 && gone < 700 : gone >= 850 && gone < 1500, "still waits for the window: " + gone);
                }
                // Another program is asked for: at once.
                Native.ShowWindow(w.Handle, 7); ToastPump(100); var early = new GenieStill(w.Handle, place); early.End(); early.End(); ToastPump(200); Check(!early.Ready, "ended before it was ready");
            }
        }
    }
}
#endif
