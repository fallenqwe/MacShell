// Round corners for maximised windows that keep a distance (Gaps.cs) and for windows put side by side (snapped). Windows does not round
// those, whatever it is asked, and other programs are not to be touched. So each corner is covered from outside by a tiny window that
// shows what lies behind it, the desktop or another window: strips of a live DWM thumbnail, one pixel high, the pixels on the arc half
// transparent. The mouse goes through it. It lies directly above its window, so everything above that window covers it too.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;

namespace MacShell
{
    class Corners
    {
        const double Radius = 10; const double Shade = 0.26, Faint = 0.2; // units; the shadow of the window that the desktop has next to it, and the part of it an inactive window has
        struct Strip { public int X, W, Y; public byte Alpha; }
        class Piece
        {
            readonly System.Windows.Forms.NativeWindow live = new System.Windows.Forms.NativeWindow(), shade = new System.Windows.Forms.NativeWindow();
            readonly List<KeyValuePair<IntPtr, Strip>> thumbs = new List<KeyValuePair<IntPtr, Strip>>(); readonly int n; readonly Bitmap dark; bool? active; RECT was; IntPtr source; readonly List<Strip> strips = new List<Strip>(); public readonly int Kind;
            public RECT Spot; public IntPtr Behind; public RECT Outer;              // where it is to be, and what is to be seen in it
            public IntPtr Top { get { return shade.Handle; } } public IntPtr Low { get { return live.Handle; } }
            public Piece(int size, int kind)
            {
                n = size; Kind = kind; bool right = (kind & 1) != 0, bottom = kind > 1; Make(live, 0x00200000); Make(shade, 0);
                dark = new Bitmap(n, n, PixelFormat.Format32bppPArgb);
                {
                    foreach (var s in Arc(n))
                    {
                        var t = new Strip { X = right ? n - s.X - s.W : s.X, W = s.W, Y = bottom ? n - 1 - s.Y : s.Y, Alpha = s.Alpha };
                        for (int i = 0; i < t.W; i++) dark.SetPixel(t.X + i, t.Y, Color.FromArgb((int)(t.Alpha * Shade), 0, 0, 0));
                        strips.Add(t);
                    }
                }
            }
            public void Active(bool on) { if (active == on) return; active = on; CornerNative.Paint(shade.Handle, dark, (byte)(on ? 255 : 255 * Faint)); }
            public int Size { get { return n; } }
            void Forget() { foreach (var t in thumbs) MissionNative.DwmUnregisterThumbnail(t.Key); thumbs.Clear(); source = IntPtr.Zero; }
            // A picture of the window behind. False when there is none to be had.
            public bool Look()
            {
                if (source == Behind && Same(was, Outer) && Same(at, Spot)) return true;
                if (source != Behind) { Forget(); foreach (var t in strips) { IntPtr id; if (MissionNative.DwmRegisterThumbnail(live.Handle, Behind, out id) != 0) { Forget(); return false; } thumbs.Add(new KeyValuePair<IntPtr, Strip>(id, t)); } source = Behind; }
                was = Outer; at = Spot;
                foreach (var t in thumbs)
                {
                    var s = t.Value; var p = new MissionNative.THUMB { Flags = 1 | 2 | 4 | 8, Opacity = s.Alpha, Visible = 1 };
                    p.Dest.Left = s.X; p.Dest.Top = s.Y; p.Dest.Right = s.X + s.W; p.Dest.Bottom = s.Y + 1;
                    p.Src.Left = Spot.Left + s.X - Outer.Left; p.Src.Top = Spot.Top + s.Y - Outer.Top; p.Src.Right = p.Src.Left + s.W; p.Src.Bottom = p.Src.Top + 1;
                    if (MissionNative.DwmUpdateThumbnailProperties(t.Key, ref p) != 0) { Forget(); return false; }
                }
                return true;
            }
            RECT at;
            // no-activate, layered, tool window, transparent for the mouse
            static void Make(System.Windows.Forms.NativeWindow w, int more)
            {
                w.CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellCorner", Width = 1, Height = 1, Style = unchecked((int)0x80000000), ExStyle = 0x08000000 | 0x00080000 | 0x80 | 0x20 | more });
                int square = 1; Native.DwmSetWindowAttribute(w.Handle, 33, ref square, 4);
            }
            public void Place(IntPtr after)
            {
                Native.SetWindowPos(shade.Handle, after, Spot.Left, Spot.Top, n, n, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                Native.SetWindowPos(live.Handle, shade.Handle, Spot.Left, Spot.Top, n, n, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            }
            public void Hide() { Forget(); Native.ShowWindow(shade.Handle, Native.SW_HIDE); Native.ShowWindow(live.Handle, Native.SW_HIDE); }
            public void Free() { Forget(); dark.Dispose(); live.DestroyHandle(); shade.DestroyHandle(); }
        }
        // What lies outside a quarter circle in the top left corner, row by row.
        static List<Strip> Arc(int n)
        {
            var l = new List<Strip>();
            for (int y = 0; y < n; y++)
            {
                int full = 0;
                for (int x = 0; x < n; x++)
                {
                    int hit = 0; for (int i = 0; i < 64; i++) { double dx = n - x - (i % 8 + 0.5) / 8, dy = n - y - (i / 8 + 0.5) / 8; if (dx * dx + dy * dy > n * n) hit++; }
                    if (hit == 64) { full++; continue; }
                    if (full > 0 && full == x) l.Add(new Strip { X = 0, W = full, Y = y, Alpha = 255 });
                    if (hit < 3) break; l.Add(new Strip { X = x, W = 1, Y = y, Alpha = (byte)(hit * 255 / 64) });
                }
            }
            return l;
        }

        public static int For(MonitorInfo m) { return (int)Math.Round(Radius * m.Scale); }
        // A window on the screen, as Round (Gaps.cs) finds them, the topmost first.
        public class Win { public IntPtr H; public RECT F, O; public bool Square; public int Size; } // F: the frame that is seen, O: with the invisible borders
        class Set { public List<Piece> P = new List<Piece>(); public RECT At; }
        readonly Dictionary<IntPtr, Set> sets = new Dictionary<IntPtr, Set>(); readonly List<Piece> spare = new List<Piece>(); // a spare one is hidden
        public bool Shown { get { return sets.Count > 0; } }
        public bool Holds(IntPtr h) { return sets.ContainsKey(h); }
        public bool Holds(IntPtr h, RECT f) { Set s; return sets.TryGetValue(h, out s) && Same(s.At, f); }
        public void Free() { foreach (var p in sets.Values.SelectMany(s => s.P).Concat(spare)) p.Free(); sets.Clear(); spare.Clear(); }

        static bool Same(RECT a, RECT b) { return a.Left == b.Left && a.Top == b.Top && a.Right == b.Right && a.Bottom == b.Bottom; }
        static bool Inside(RECT a, RECT b) { return a.Left >= b.Left && a.Top >= b.Top && a.Right <= b.Right && a.Bottom <= b.Bottom; }
        static bool Meet(RECT a, RECT b) { return a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom; }
        // The same corner of two windows lies in the same place: what is behind the one is behind the other as well.
        static bool Shared(RECT a, RECT b, int kind) { return Math.Abs((kind & 1) != 0 ? a.Right - b.Right : a.Left - b.Left) <= 2 && Math.Abs(kind > 1 ? a.Bottom - b.Bottom : a.Top - b.Top) <= 2; }

        public void Update(List<Win> all)
        {
            IntPtr desk = Native.FindWindow("Progman", null), front = Native.GetForegroundWindow(); RECT whole = new RECT(); if (desk != IntPtr.Zero) Native.GetWindowRect(desk, out whole);
            foreach (IntPtr h in sets.Keys.Where(k => desk == IntPtr.Zero || !all.Any(w => w.H == k && w.Square)).ToList()) { foreach (var p in sets[h].P) Rest(p); sets.Remove(h); }
            if (desk == IntPtr.Zero) return;
            for (int i = 0; i < all.Count; i++)
            {
                var w = all[i]; if (!w.Square) continue; var f = w.F; int n = w.Size; Set s; bool made = !sets.TryGetValue(w.H, out s), changed = made; if (made) s = new Set();
                var now = new List<Piece>();
                for (int k = 0; k < 4; k++)
                {
                    var b = new RECT { Left = (k & 1) != 0 ? f.Right - n : f.Left, Top = k > 1 ? f.Bottom - n : f.Top }; b.Right = b.Left + n; b.Bottom = b.Top + n;
                    var old = s.P.FirstOrDefault(p => p.Kind == k); bool hidden = false;
                    for (int j = 0; j < i && !hidden; j++) hidden = all[j].Square && Inside(b, all[j].F); // a loose window above may move away at any time, that does not count
                    if (hidden) { if (old != null) { Rest(old); changed = true; } continue; }
                    var behind = all.Skip(i + 1).FirstOrDefault(x => Meet(b, x.F) && !(x.Square && Shared(x.F, f, k)));
                    if (old != null && old.Size != n) { Rest(old); old = null; }
                    var q = old ?? Take(n, k); if (old == null || !Same(q.Spot, b)) changed = true;
                    q.Spot = b; q.Behind = behind == null ? desk : behind.H; q.Outer = behind == null ? whole : behind.O;
                    if (!q.Look()) { q.Behind = desk; q.Outer = whole; if (!q.Look()) { Rest(q); changed = true; continue; } }
                    q.Active(front == w.H); now.Add(q);
                }
                s.P = now; s.At = f; if (now.Count == 0) { sets.Remove(w.H); continue; } sets[w.H] = s;
                if (!changed && Native.GetWindow(w.H, 3) == now[now.Count - 1].Low) continue; // directly above it already
                IntPtr after = Above(w.H, now);
                if (after == new IntPtr(-2)) Native.SetWindowPos(now[0].Top, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); // a window that is not topmost stays where it is when asked not to be
                foreach (var p in now) { p.Place(after); after = p.Low; }
            }
            while (spare.Count > 16) { spare[0].Free(); spare.RemoveAt(0); }
        }
        void Rest(Piece p) { p.Hide(); spare.Add(p); }
        Piece Take(int n, int kind) { var p = spare.FirstOrDefault(x => x.Kind == kind && x.Size == n); if (p != null) spare.Remove(p); return p ?? new Piece(n, kind); }
        // The window that the pieces have to follow to lie directly above h.
        static IntPtr Above(IntPtr h, List<Piece> mine)
        {
            bool high = Topmost(h); IntPtr a = h; do a = Native.GetWindow(a, 3); while (a != IntPtr.Zero && mine.Any(p => p.Top == a || p.Low == a)); // GW_HWNDPREV
            if (a == IntPtr.Zero) return high ? Native.HWND_TOPMOST : IntPtr.Zero;
            return Topmost(a) && !high ? new IntPtr(-2) : a; // HWND_NOTOPMOST: the first below the topmost ones
        }
        static bool Topmost(IntPtr h) { return (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & 8) != 0; }
    }

    static class CornerNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)] struct BLEND { public byte Op, Flags, Alpha, Format; }
        [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pos, ref SIZE size, IntPtr src, ref POINT from, int key, ref BLEND b, int flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
        [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
        public static void Paint(IntPtr h, Bitmap b, byte alpha)
        {
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero), bmp = IntPtr.Zero, old = IntPtr.Zero; if (dc == IntPtr.Zero) return;
            try
            {
                bmp = b.GetHbitmap(Color.FromArgb(0)); old = SelectObject(dc, bmp); if (old == IntPtr.Zero) return;
                var size = new SIZE { W = b.Width, H = b.Height }; var from = new POINT(); var mix = new BLEND { Alpha = alpha, Format = 1 };
                UpdateLayeredWindow(h, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref from, 0, ref mix, 2);
            }
            finally { if (old != IntPtr.Zero) SelectObject(dc, old); if (bmp != IntPtr.Zero) DeleteObject(bmp); DeleteDC(dc); }
        }
    }
}
