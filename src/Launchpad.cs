// Launchpad grid and native compositor shared by the two sizes of StartWindow.
// All input, search, pins and system actions belong to the same menu in Start.cs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    // Discrete notches stay responsive in both directions. Small touchpad deltas are one
    // gesture until they stop or reverse, including the coasting events after release.
    struct PageWheel
    {
        int stamp, direction, partial;
        bool consumed;
        internal int Step(int delta, int tick)
        {
            if (delta == 0) return 0;
            int sign = Math.Sign(delta);
            if (delta % 120 == 0) { this = new PageWheel(); return delta / 120; }
            if (direction != sign || unchecked(tick - stamp) >= 125)
            {
                partial = 0; consumed = false; direction = sign;
            }
            stamp = tick;
            if (consumed) return 0;
            partial += delta;
            if (Math.Abs(partial) < 120) return 0;
            consumed = true; return sign;
        }
    }

    // ==================================================================== sizes
    // Physical pixels from the corner of the monitor.
    class PadLayout
    {
        public readonly MonitorInfo Monitor; public readonly double K; public readonly int Width, Height, Icon, Cols, Rows, CellW, CellH; public readonly Int32Rect Grid, Search; public readonly double DotsY;
        // The continuous launcher caches one strip per row. The full-page renderer also
        // serves the standalone compositor and gesture tests.
        public bool Continuous { get { return Footer.Width != 0; } }
        public int PerPage { get { return Continuous ? Cols : Cols * Rows; } }
        public int SurfaceHeight { get { return Continuous ? CellH : Grid.Height; } }
        public int HeadingHeight { get { return Px(Compact ? 38 : 44); } }
        public int SectionGap { get { return Px(Compact ? 9 : 14); } }

        public static int IconFor(MonitorInfo m) { return (int)Math.Round(Math.Max(44 * m.Scale, Math.Min(128 * m.Scale, Math.Min(m.Bounds.Height * 0.086, m.Bounds.Width * 0.075)))); }
        // top, bottom: the free part, on the screen.
        public PadLayout(MonitorInfo m, int top, int bottom)
        {
            Monitor = m; K = m.Scale; Width = m.Bounds.Width; Height = m.Bounds.Height; Icon = IconFor(m); top -= m.Bounds.Top; bottom -= m.Bounds.Top;
            int sw = (int)(260 * K), sh = (int)(34 * K), sy = top + (int)((bottom - top) * 0.035 + 6 * K); Search = new Int32Rect((Width - sw) / 2, sy, sw, sh);
            DotsY = bottom - Math.Round((bottom - top) * 0.02 + 12 * K);
            int y0 = sy + sh + (int)((bottom - top) * 0.025 + 4 * K), h = (int)(DotsY - 18 * K) - y0, label = (int)(44 * K), least = Icon + label + (int)(14 * K);
            Cols = Math.Max(2, Math.Min(7, (int)(Width * 0.80 / Math.Max(Icon * 1.35, 118 * K)))); Rows = Math.Max(1, Math.Min(Height > Width ? 7 : 5, h / least)); // names need their room, too
            CellW = (int)Math.Min(Width * 0.80 / Cols, Icon * 2.35); CellH = (int)Math.Min(h / (double)Rows, Icon * 1.95 + 10 * K);
            Grid = new Int32Rect((Width - CellW * Cols) / 2, y0 + (h - CellH * Rows) / 2, CellW * Cols, CellH * Rows);
        }
        // The same physical-pixel grid for both launcher sizes. The monitor passed here
        // is the window's rectangle; top and bottom exclude the menu bar and Dock.
        public readonly bool Compact, Light;
        public readonly Int32Rect Footer;
        public PadLayout(MonitorInfo m, int top, int bottom, bool compact)
        {
            Monitor = m; K = m.Scale; Width = m.Bounds.Width; Height = m.Bounds.Height;
            Compact = compact; Light = compact && Theme.Light;
            top -= m.Bounds.Top; bottom -= m.Bounds.Top;
            double space = (bottom - top) / K;
            bool shortPanel = space < 570;
            int sw = Math.Min(Width - Px(38), Px(compact ? 404 : 452)), sh = Px(shortPanel ? 36 : compact ? 40 : 44);
            int sy = top + Px(shortPanel ? 10 : compact ? 18 : Math.Min(46, space * 0.032));
            Search = new Int32Rect((Width - sw) / 2, sy, sw, sh);
            int fw = Math.Min(Width - Px(20), Px(compact ? 702 : 578)), fh = Px(shortPanel ? 44 : 52);
            Footer = new Int32Rect((Width - fw) / 2, bottom - fh - Px(shortPanel ? 6 : compact ? 10 : 18), fw, fh);
            int y0 = sy + sh + Px(shortPanel ? 6 : compact ? 10 : 16);
            int h = Footer.Y - Px(shortPanel ? 6 : compact ? 10 : 16) - y0;
            int room = compact ? Width - Px(44) : Math.Min(Px(1580), (int)(Width * .82));
            Icon = Px(compact ? (shortPanel ? 40 : 48) : Math.Max(44, Math.Min(88, space * .07)));
            Cols = Math.Max(2, Math.Min(compact ? 7 : 10, room / Math.Max(Px(compact ? 87 : 112), (int)(Icon * 1.6))));
            CellW = Math.Min(room / Cols, compact ? Px(102) : (int)(Icon * 2.28));
            // Fit whole rows under the three headings in the initial view. At smaller
            // heights the list scrolls instead of compressing the two-line labels.
            int roomForRows = h - HeadingHeight * 3 - SectionGap * 2;
            int preferred = Icon + Px(compact ? 48 : 55);
            int fit = Math.Min(roomForRows / (Icon + Px(compact ? 45 : 47)), (int)Math.Round(roomForRows / (double)preferred));
            CellH = fit < 3 ? preferred : Math.Min(roomForRows / fit, preferred + Px(18));
            Rows = Math.Max(1, (h + CellH - 1) / CellH);
            Grid = new Int32Rect((Width - CellW * Cols) / 2, y0, CellW * Cols, h);
        }
        int Px(double value) { return (int)Math.Round(value * K); }
        // Inside the grid.
        public Rect IconAt(int slot) { double x = slot % Cols * CellW + (CellW - Icon) / 2, y = slot / Cols * CellH + Math.Round((CellH - Icon - 30 * K) / 2); return new Rect(x, y, Icon, Icon); }
        public Rect CellAt(int slot)
        {
            var r = IconAt(slot); double side = Math.Min(CellW - 6 * K, Icon + 44 * K);
            double y = Math.Max(r.Y - 10 * K, slot / Cols * CellH + 2 * K);
            return new Rect(r.X + (r.Width - side) / 2, y, side, Math.Min((slot / Cols + 1) * CellH - 2 * K, r.Bottom + 47 * K) - y);
        }
        internal int Hit(Point point, double offset, int count)
        {
            // A click can land on either of the two pages that are currently sliding past.
            double x = point.X + offset;
            if (x < 0 || Width <= 0) return -1;
            int page = (int)(x / Width);
            var local = new Point(x - page * Width - Grid.X, point.Y - Grid.Y);
            for (int slot = 0; slot < PerPage && page * PerPage + slot < count; slot++)
                if (CellAt(slot).Contains(local)) return page * PerPage + slot;
            return -1;
        }
    }

    // ==================================================================== drawing, also used by the tests
    static class PadArt
    {
        static readonly Brush Shade = Theme.Frozen(0xA6, 0, 0, 0), Field = Theme.Frozen(0x80, 0x1C, 0x1C, 0x20), Empty = Theme.Hover.Dark, Dim = Theme.Frozen(0x66, 0xFF, 0xFF, 0xFF);
        static readonly Pen Edge = MakePen();
        static Pen MakePen() { var p = new Pen(Theme.Rim.Dark, 1); p.Freeze(); return p; }
        public static MacLine Text(string s, double size, Brush b, FontWeight weight, double max, double k)
        {
            return new MacLine(s.Replace('\n', ' '), Theme.Font, size, weight, b, max, scale: k);
        }
        static void Label(DrawingContext dc, string s, double size, Brush b, double cx, double y, double max, double k, bool light, bool wrap = false)
        {
            var t = wrap ? new MacLine(s.Replace('\n', ' '), Theme.Font, size, FontWeights.Medium, b, max,
                wrap: true, high: Math.Round(15 * k), most: 2, scale: k) : Text(s, size, b, FontWeights.Medium, max, k); double x = Math.Round(cx - t.Width / 2);
            if (wrap) x = Math.Round(cx - max / 2);
            if (!light) t.Draw(dc, new Point(x, y + k), Shade, wrap ? max : 0, TextAlignment.Center, directGlyphs: true);
            t.Draw(dc, new Point(x, y), null, wrap ? max : 0, TextAlignment.Center, directGlyphs: true);
        }
        public static void Page(DrawingContext dc, PadLayout l, List<AppEntry> items, int page, string note)
        {
            double k = l.K;
            var ink = l.Light ? Theme.Text.Light : Theme.Text.Dark;
            if (items.Count == 0) { var t = Text(note, (l.Compact ? 15 : 19) * k, ink, FontWeights.Medium, l.Grid.Width - 28 * k, k); t.Draw(dc, new Point(Math.Round((l.Grid.Width - t.Width) / 2), Math.Round(l.Grid.Height * 0.4))); return; }
            for (int s = 0; s < l.PerPage && page * l.PerPage + s < items.Count; s++)
            {
                var a = items[page * l.PerPage + s];
                if (a.Name == null) continue; // Unoccupied slot at the end of a section.
                var r = l.IconAt(s); var b = a.Big ?? a.Small;
                if (b != null) dc.DrawImage(b, r); else { var e = r; e.Inflate(-r.Width * 0.035, -r.Width * 0.035); dc.DrawRoundedRectangle(l.Light ? Theme.Hover.Light : Empty, null, e, r.Width * 0.21, r.Width * 0.21); }
                if (a.New) { double d = Math.Round(6 * k); var p = new Point(r.Right - d * 0.5, r.Top + d * 0.5); dc.DrawEllipse(l.Light ? Theme.Frozen(255, 255, 255, 255) : Theme.Frozen(255, 0x1C, 0x1C, 0x20), null, p, d + 1.5 * k, d + 1.5 * k); dc.DrawEllipse(l.Light ? Theme.Accent.Light : Theme.Accent.Dark, null, p, d, d); } // not started yet
                double cx = r.X + r.Width / 2, y = Math.Round(r.Bottom + (l.Compact ? 5 : 7) * k), max = l.CellW - (l.Compact ? 10 : 20) * k;
                Label(dc, a.Name, (l.Compact ? 12.5 : 13.5) * k, ink, cx, y, max, k, l.Light, l.Continuous && a.Note == null);
                if (a.Note != null) Label(dc, a.Note, 11.5 * k, ink, cx, y + Math.Round((l.Compact ? 15 : 18) * k), max, k, l.Light);
            }
        }
        // Returns where the caret goes.
        public static double Search(DrawingContext dc, PadLayout l, string query)
        {
            double k = l.K, w = l.Search.Width, h = l.Search.Height, pad = 12 * k; dc.DrawRoundedRectangle(Field, Edge, new Rect(0.5, 0.5, w - 1, h - 1), Theme.CardRadius * k, Theme.CardRadius * k);
            var g = new FormattedText("\uE721", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Theme.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), 13 * k, Theme.SubText.Dark, 1);
            if (query.Length == 0)
            {
                var t = Text("Поиск", 14 * k, Theme.SubText.Dark, FontWeights.Normal, 0, k); double all = g.Width + 7 * k + t.Width, x = Math.Round((w - all) / 2);
                dc.DrawText(g, new Point(x, Math.Round((h - g.Height) / 2))); t.Draw(dc, new Point(Math.Round(x + g.Width + 7 * k), Math.Round((h - t.Height) / 2))); return -1;
            }
            dc.DrawText(g, new Point(pad, Math.Round((h - g.Height) / 2))); double left = Math.Round(pad + g.Width + 8 * k), room = w - left - pad;
            var q = Text(query, 14 * k, Theme.Text.Dark, FontWeights.Normal, 0, k); double full = q.WidthIncludingTrailingWhitespace, shift = Math.Max(0, full - room);
            dc.PushClip(new RectangleGeometry(new Rect(left, 0, room, h))); q.Draw(dc, new Point(left - shift, Math.Round((h - q.Height) / 2))); dc.Pop();
            return left + full - shift + k;
        }
        public static void Dots(DrawingContext dc, PadLayout l, double width, double height, int count, int page)
        {
            double r = Math.Min(3.3 * l.K, 0.31 * Step(l, width, count));
            for (int i = 0; i < count; i++)
            {
                double x = DotX(l, width, count, i), y = height / 2;
                if (i == page) dc.DrawRoundedRectangle(l.Light ? Theme.Text.Light : Theme.Text.Dark, null, new Rect(x - 2 * r, y - r, 4 * r, 2 * r), r, r);
                else dc.DrawEllipse(l.Light ? Theme.SwitchOff.Light : Dim, null, new Point(x, y), r, r);
            }
        }
        public static double DotX(PadLayout l, double width, int count, int i) { return Math.Round(width / 2 + (i - (count - 1) / 2.0) * Step(l, width, count)); }
        static double Step(PadLayout l, double width, int count) { return Math.Min(18 * l.K, width / Math.Max(1, count)); }
        // What lies over an icon while the mouse button is down.
        public static void Press(DrawingContext dc, BitmapSource icon, int size) { if (icon == null) return; var b = new ImageBrush(icon); dc.PushOpacityMask(b); dc.DrawRectangle(Theme.Frozen(0x66, 0, 0, 0), null, new Rect(0, 0, size, size)); dc.Pop(); }
    }

    // What has actually been painted. AppEntry.Big is populated in batches on another thread.
    // Remember the bitmap reference as well as the strings, not the mutable AppEntry.
    sealed class PadContents
    {
        struct Tile { public string Name, Note; public BitmapSource Icon; public bool New; }
        Tile[] tiles;
        string empty;
        internal static List<AppEntry> Snapshot(List<AppEntry> items, int page, int per)
        {
            int first = page * per, count = Math.Min(per, items.Count - first);
            var snapshot = new List<AppEntry>(count);
            for (int j = first; j < first + count; ++j)
            {
                var app = items[j];
                snapshot.Add(new AppEntry { Name = app.Name, Note = app.Note, Big = app.Big ?? app.Small, New = app.New });
            }
            return snapshot;
        }
        public void Clear() { tiles = null; empty = null; }
        public void Capture(List<AppEntry> items, int page, int per, string note)
        {
            int start = page * per, n = Math.Min(per, Math.Max(0, items.Count - start));
            if (tiles == null || tiles.Length != n) tiles = new Tile[n];
            empty = note;
            for (int i = 0; i < n; i++)
            {
                var a = items[start + i];
                tiles[i] = new Tile { Name = a.Name, Note = a.Note, Icon = a.Big ?? a.Small, New = a.New };
            }
        }
        public bool Matches(List<AppEntry> items, int page, int per, string note)
        {
            int start = page * per, n = Math.Min(per, Math.Max(0, items.Count - start));
            if (tiles == null || tiles.Length != n) return false;
            if (n == 0) return note == empty;
            for (int i = 0; i < n; i++)
            {
                var a = items[start + i];
                if (tiles[i].Name != a.Name || tiles[i].Note != a.Note || tiles[i].Icon != (a.Big ?? a.Small) || tiles[i].New != a.New) return false;
            }
            return true;
        }
    }

    // One worker, one raster and one transfer buffer for this layout. The WPF bitmap stays
    // on its STA, the UI copies the completed rows before another job may be scheduled.
    sealed class PadPainter : DockWorker
    {
        readonly PadLayout layout;
        RenderTargetBitmap image;
        byte[] pixels;
        public PadPainter(PadLayout layout) { this.layout = layout; }
        public void Raster(List<AppEntry> snapshot)
        {
            int w = layout.Grid.Width, h = layout.SurfaceHeight;
            if (image == null)
            {
                image = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                pixels = new byte[checked(w * h * 4)];
            }
            else image.Clear();
            PadGpu.Render(image, delegate (DrawingContext dc) { PadArt.Page(dc, layout, snapshot, 0, ""); });
            image.CopyPixels(pixels, w * 4, 0);
        }
        public void CopyTo(IntPtr address, int pitch)
        {
            int stride = layout.Grid.Width * 4;
            if (pitch < stride) throw new ArgumentOutOfRangeException("pitch");
            if (pitch == stride) Marshal.Copy(pixels, 0, address, pixels.Length);
            else for (int row = 0; row < layout.SurfaceHeight; row++)
                Marshal.Copy(pixels, row * stride, IntPtr.Add(address, row * pitch), stride);
        }
    }

    // ==================================================================== the three windows and what the compositor shows in them
    partial class PadStage : IDisposable
    {
        class Page { public int At = -1; public dynamic Box, Sprite; public PadSurface Pic; public bool Drawn; public PadContents Contents = new PadContents(); }
        readonly MissionPlate back; readonly PadWindow front; MissionGlass blur; IntPtr desktop; bool shown;
        readonly object target; readonly dynamic root, dim, body, strip, top, search, caretBox, dots, sel, press; PadSurface searchPic, dotsPic, pressPic;
        static PadGpu gpu; // one for all starts, like the compositor: the driver leaves 7-9 MB behind for every device that is closed
        readonly List<Page> pages = new List<Page>(); List<AppEntry> items = new List<AppEntry>(); string note = ""; string key; int pressed = -1; bool placing, caretShown;
        double from, to, turnMs; readonly Stopwatch turning = new Stopwatch();
        string drawnSearch; int dotCount, dotPage, resident;
        PadPainter painter;
        bool warmFailed;
        internal bool Warming { get; private set; }
        int firstVisible, lastVisible = -1;
        // Always keep the visible rows plus room for a partially visible row and prefetch.
        internal int SurfaceLimit
        {
            get
            {
                int budget = (int)((48L << 20) / Math.Max(1, 4L * L.Grid.Width * L.SurfaceHeight));
                return L.Continuous ? Math.Max(L.Rows + 3, Math.Min(L.Rows + 10, budget)) : Math.Max(3, Math.Min(6, budget));
            }
        }
        internal bool Turning { get { return turning.IsRunning && turning.Elapsed.TotalMilliseconds < turnMs; } }
        public PadLayout L { get; private set; }
        public IntPtr Handle { get { return front.Handle; } }
        public IntPtr[] Handles { get { return blur == null ? new[] { front.Handle } : new[] { front.Handle, blur.Handle, back.Handle }; } }
        public bool Owns(IntPtr h) { return h == front.Handle || h == back.Handle || (blur != null && h == blur.Handle); }

        public PadStage(RECT r, Func<int, IntPtr, IntPtr, bool> message)
        {
            back = new MissionPlate("MacShellPadBase", r, 0x00200000); // no picture of its own: only the thumbnail is seen
            try
            {
                front = new PadWindow(r, delegate (int msg, IntPtr w, IntPtr l)
                {
                    if (placing && msg == 0x2E0) return true; // WM_DPICHANGED: Use already laid out the destination monitor
                    // WM_WINDOWPOSCHANGING: getting the focus must not lift it over the Dock
                    if (msg == 0x46) { if (!placing) { int off = IntPtr.Size * 2 + 16; Marshal.WriteInt32(l, off, Marshal.ReadInt32(l, off) | (int)Native.SWP_NOZORDER); } return false; }
                    return message(msg, w, l);
                });
                foreach (var h in new[] { back.Handle, front.Handle })
                {
                    int on = 1; Native.DwmSetWindowAttribute(h, 3, ref on, 4); Native.DwmSetWindowAttribute(h, 12, ref on, 4); Native.DwmSetWindowAttribute(h, 33, ref on, 4); // no transitions, not part of "peek at desktop", square
                    MissionNative.SetProp(h, "NonRudeHWND", new IntPtr(1)); // not a fullscreen program: Windows keeps its own panels as they are
                }
                target = PadComp.Target(front.Handle); var c = PadComp.C;
                root = c.CreateContainerVisual(); dim = c.CreateSpriteVisual(); body = c.CreateContainerVisual(); strip = c.CreateContainerVisual(); top = c.CreateContainerVisual();
                search = c.CreateSpriteVisual(); caretBox = c.CreateSpriteVisual(); dots = c.CreateSpriteVisual(); sel = c.CreateSpriteVisual(); press = c.CreateSpriteVisual();
                var caret = Theme.AccentText.Dark.Color;
                dim.Brush = PadComp.Colour(255, 0, 0, 0); caretBox.Brush = PadComp.Colour(255, caret.R, caret.G, caret.B); sel.Brush = PadComp.Colour(72, 255, 255, 255);
                foreach (var v in new[] { dim, body, top }) root.Children.InsertAtTop(v); body.Children.InsertAtTop(strip); foreach (var v in new[] { search, caretBox, dots }) top.Children.InsertAtTop(v);
                sel.IsVisible = press.IsVisible = false; ((dynamic)target).Root = root;
            }
            catch { ReleaseTarget(); throw; }
        }

        // ---------------------------------------------------------------- content
        public void Use(MonitorInfo m, PadLayout l)
        {
            bool same = L != null && L.Grid.Equals(l.Grid) && L.Search.Equals(l.Search) && L.DotsY == l.DotsY &&
                L.Width == l.Width && L.Height == l.Height && L.K == l.K && L.Icon == l.Icon && L.PerPage == l.PerPage &&
                L.Compact == l.Compact && L.Light == l.Light && L.CellH == l.CellH && L.Continuous == l.Continuous;
            if (gpu != null && gpu.Lost) { Log.Write("launchpad: the graphics device was restarted"); Cool(); gpu.Dispose(); gpu = null; }
            if (gpu == null) gpu = new PadGpu(); if (L == null) same = false;
            L = l; if (same) return; StopPainter(); key = null; ClearSections(); foreach (var p in pages) Drop(p); pages.Clear(); resident = 0;
            root.Clip = l.Compact ? PadComp.Round(l.Width, l.Height, Theme.PanelRadius * l.K) : null;
            var tint = l.Compact ? ((SolidColorBrush)Theme.Glass).Color : Colors.Black;
            dim.Brush = PadComp.Colour(255, tint.R, tint.G, tint.B);
            sel.Brush = l.Light ? PadComp.Colour(50, 10, 110, 244) : PadComp.Colour(55, 255, 255, 255);
            root.Size = PadComp.V2(l.Width, l.Height); dim.Size = PadComp.V2(l.Width, l.Height); body.Size = PadComp.V2(l.Width, l.Height); body.CenterPoint = PadComp.V3(l.Width / 2.0, l.Grid.Y + l.Grid.Height / 2.0);
            if (searchPic != null) searchPic.Dispose(); if (dotsPic != null) dotsPic.Dispose(); if (pressPic != null) pressPic.Dispose();
            drawnSearch = null; dotCount = 0; dotPage = -1;
            searchPic = dotsPic = null;
            search.IsVisible = dots.IsVisible = !l.Continuous; caretBox.IsVisible = false;
            body.Clip = l.Continuous ? PadComp.C.CreateInsetClip((float)l.Grid.X, (float)l.Grid.Y,
                (float)(l.Width - l.Grid.X - l.Grid.Width), (float)(l.Height - l.Grid.Y - l.Grid.Height)) : null;
            if (!l.Continuous)
            {
                searchPic = gpu.Surface(l.Search.Width, l.Search.Height); Put(search, searchPic, l.Search.X, l.Search.Y);
                dotsPic = gpu.Surface(DotsW, DotsH); Put(dots, dotsPic, (l.Width - DotsW) / 2, (int)l.DotsY - DotsH / 2);
            }
            pressPic = gpu.Surface(l.Icon, l.Icon); Put(press, pressPic, 0, 0); pressed = -1;
            caretBox.Size = PadComp.V2(Math.Max(1, Math.Round(1.5 * l.K)), Math.Round(18 * l.K));
            sel.Size = PadComp.V2(l.CellAt(0).Width, l.CellAt(0).Height); sel.Clip = PadComp.Round(l.CellAt(0).Width, l.CellAt(0).Height, 16 * l.K);
        }
        int DotsW { get { return Math.Min(L.Width, (int)(420 * L.K)) & ~1; } } int DotsH { get { return (int)(20 * L.K) & ~1; } }
        static void Put(dynamic v, PadSurface s, double x, double y) { v.Brush = s.Brush; v.Size = PadComp.V2(s.W, s.H); v.Offset = PadComp.V3(x, y); }
        public void SetItems(List<AppEntry> l, string query, bool ready, int version, string emptyMessage = null, IList<int> rowTops = null)
        {
            string k = version + "|" + ready + "|" + query; if (k == key) return; key = k; items = l; note = ready ? (emptyMessage ?? "Программы не найдены") : "Загрузка программ…"; pressed = -1;
            int n = rowTops == null ? Math.Max(1, (l.Count + L.PerPage - 1) / L.PerPage) : rowTops.Count;
            while (pages.Count < n)
            {
                var p = new Page { Box = PadComp.C.CreateContainerVisual(), Sprite = PadComp.C.CreateSpriteVisual() };
                p.Box.IsVisible = false; p.Box.Children.InsertAtTop(p.Sprite); strip.Children.InsertAtTop(p.Box); pages.Add(p);
            }
            for (int i = 0; i < pages.Count; i++)
            {
                var p = pages[i];
                if (i < n)
                {
                    int at = rowTops == null ? i * L.Width : rowTops[i];
                    if (at != p.At) { p.Box.Offset = rowTops == null ? PadComp.V3(at, 0) : PadComp.V3(0, at); p.At = at; }
                }
                bool reuse = i < n && p.Pic != null && p.Contents.Matches(items, i, L.PerPage, note);
                if (p.Drawn != reuse) p.Box.IsVisible = reuse;
                p.Drawn = reuse;
            }
        }
        sealed class Band
        {
            public dynamic Sprite;
            public PadSurface Pic;
            public DrawingGroup Art;
        }
        readonly Band[] bands = new Band[4];
        public void Section(int index, int y, int height, DrawingGroup art)
        {
            var b = bands[index];
            if (b == null)
            {
                b = bands[index] = new Band { Sprite = PadComp.C.CreateSpriteVisual() };
                strip.Children.InsertAtTop(b.Sprite);
            }
            if (b.Pic == null || b.Pic.W != L.Grid.Width || b.Pic.H != height)
            {
                if (b.Pic != null) b.Pic.Dispose();
                b.Pic = gpu.Surface(L.Grid.Width, height); b.Art = null;
            }
            Put(b.Sprite, b.Pic, L.Grid.X, L.Grid.Y + y);
            if (art == b.Art) return;
            gpu.Paint(b.Pic, dc => dc.DrawDrawing(art));
            b.Art = art;
        }
        void ClearSections()
        {
            for (int i = 0; i < bands.Length; i++) NoSection(i);
        }
        public void NoSection(int index)
        {
            var b = bands[index]; if (b == null) return;
            strip.Children.Remove(b.Sprite); b.Sprite.Dispose();
            if (b.Pic != null) b.Pic.Dispose();
            bands[index] = null;
        }
        public void ScrollRows(int y, int first, int last)
        {
            firstVisible = first; lastVisible = last;
            for (int i = first; i <= last; i++) Draw(i);
            strip.Offset = PadComp.V3(0, -y);
        }
        PadSurface Acquire(int near)
        {
            if (resident < SurfaceLimit)
            {
                var s = gpu.Surface(L.Grid.Width, L.SurfaceHeight); resident++; return s;
            }
            // During a reversal both halves of the old viewport must survive until the new frame.
            double visible = Position / L.Width;
            int left = (int)Math.Floor(visible), right = (int)Math.Ceiling(visible);
            Page victim = null; int best = -1;
            for (int i = 0; i < pages.Count; i++)
            {
                var p = pages[i]; if (p.Pic == null || (L.Continuous ? i >= firstVisible && i <= lastVisible : i == left || i == right)) continue;
                int score = Math.Abs(i - near) + (p.Drawn ? 0 : pages.Count);
                if (score > best) { best = score; victim = p; }
            }
            var picture = victim.Pic;
            victim.Box.IsVisible = false; victim.Sprite.Brush = null;
            victim.Pic = null; victim.Contents.Clear(); victim.Drawn = false;
            return picture;
        }
        // A direct request always wins, even if a different page is being prepared.
        public void Draw(int i)
        {
            if (i < 0 || i >= pages.Count || pages[i].Drawn || i > 0 && i * L.PerPage >= items.Count) return;
            Paint(i, i, null);
        }
        void Paint(int i, int near, PadPainter prepared)
        {
            var p = pages[i];
            if (p.Pic == null) { p.Pic = Acquire(near); Put(p.Sprite, p.Pic, L.Grid.X, L.Grid.Y); }
            try
            {
                if (prepared == null)
                {
                    p.Contents.Capture(items, i, L.PerPage, note);
                    gpu.Paint(p.Pic, delegate (DrawingContext dc) { PadArt.Page(dc, L, items, i, note); });
                }
                else gpu.Upload(p.Pic, prepared.CopyTo);
                p.Box.IsVisible = true; p.Drawn = true;
            }
            catch { p.Contents.Clear(); throw; }
        }
        int NextToDraw(int near)
        {
            int count = (items.Count + L.PerPage - 1) / L.PerPage;
            int radius = (SurfaceLimit - 1) / 2;
            for (int d = 0; d <= radius; d++)
            {
                if (near + d < count && !pages[near + d].Drawn) return near + d;
                if (near - d >= 0 && near - d < count && !pages[near - d].Drawn) return near - d;
            }
            return -1;
        }
        public bool CanPreload(int near) { return !Warming && !warmFailed && NextToDraw(near) >= 0; }
        void StopPainter()
        {
            if (painter != null) painter.Stop();
            painter = null; Warming = warmFailed = false;
        }
        public void DrawNext(int near, Func<bool> idle)
        {
            if (Warming || warmFailed) return;
            int i = NextToDraw(near); if (i < 0) return;
            var layout = L;
            // AppIndex mutates Big on its own thread. Paint an immutable snapshot on a
            // separate STA. Only the UI thread touches the D3D device and compositor.
            var snapshot = PadContents.Snapshot(items, i, layout.PerPage);
            var ui = Dispatcher.CurrentDispatcher;
            if (painter == null) painter = new PadPainter(layout);
            var worker = painter; Warming = true;
            worker.Post(delegate
            {
                bool ready = false;
                try { worker.Raster(snapshot); ready = true; }
                catch (Exception e) { Log.Error("launchpad preload", e); }
                if (ui.HasShutdownStarted) return;
                ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (worker != painter) return;
                    try
                    {
                        if (!ready) { warmFailed = true; return; }
                        if (L != layout || !idle() || NextToDraw(near) != i) return;
                        var stamp = new PadContents(); stamp.Capture(snapshot, 0, layout.PerPage, "");
                        if (!stamp.Matches(items, i, layout.PerPage, note)) return;
                        Paint(i, near, worker);
                        pages[i].Contents = stamp;
                    }
                    catch (Exception e) { warmFailed = true; Log.Error("launchpad upload", e); }
                    finally { if (worker == painter) Warming = false; }
                }));
            });
        }
        public void Search(string q, bool caret)
        {
            if (drawnSearch == q) { Caret(caret); return; }
            double x = -1; gpu.Paint(searchPic, delegate (DrawingContext dc) { x = PadArt.Search(dc, L, q); });
            drawnSearch = q;
            caretShown = x >= 0; caretBox.Offset = PadComp.V3(L.Search.X + Math.Round(x), L.Search.Y + Math.Round((L.Search.Height - 18 * L.K) / 2)); Caret(caret);
        }
        public void Caret(bool on) { caretBox.IsVisible = on && caretShown; }
        public void Dots(int count, int page)
        {
            if (dotCount == count && dotPage == page) return;
            gpu.Paint(dotsPic, delegate (DrawingContext dc) { if (count > 1) PadArt.Dots(dc, L, DotsW, DotsH, count, page); });
            dotCount = count; dotPage = page;
        }
        public void Select(int chosen, int hot)
        {
            Attach(sel, chosen, chosen < 0 ? new Rect() : L.CellAt(chosen % L.PerPage), false);
            if (hot >= 0 && hot != pressed && hot < items.Count) { gpu.Paint(pressPic, delegate (DrawingContext dc) { PadArt.Press(dc, items[hot].Big ?? items[hot].Small, L.Icon); }); pressed = hot; }
            Attach(press, hot, hot < 0 ? new Rect() : L.IconAt(hot % L.PerPage), true);
        }
        void Attach(dynamic v, int i, Rect r, bool above)
        {
            if (v.Parent != null) v.Parent.Children.Remove(v); int p = i < 0 ? -1 : i / L.PerPage; if (p < 0 || p >= pages.Count) { v.IsVisible = false; return; }
            v.Offset = PadComp.V3(L.Grid.X + r.X, L.Grid.Y + r.Y); if (above) pages[p].Box.Children.InsertAtTop(v); else pages[p].Box.Children.InsertAtBottom(v); v.IsVisible = true;
        }

        // ---------------------------------------------------------------- turning pages. Position grows to the right.
        public double Position { get { return Turning ? from + (to - from) * Theme.EaseOut(Math.Min(1, turning.Elapsed.TotalMilliseconds / turnMs)) : to; } }
        public void MoveTo(double x)
        {
            if (turning.IsRunning) { turning.Reset(); strip.StopAnimation("Offset.X"); }
            from = to = x; strip.Offset = PadComp.V3(-x, 0);
        }
        // Keep the icon under the pointer until release. A drag can take over from this exact frame.
        public bool Hold()
        {
            if (!Turning) return false;
            MoveTo(Position); return true;
        }
        public void DragTo(double x)
        {
            MoveTo(x);
            double page = x / L.Width;
            Draw((int)Math.Floor(page)); Draw((int)Math.Ceiling(page));
        }
        public void Turn(int page, bool glide)
        {
            double x = (double)page * L.Width;
            if (!glide || !Motion.Enabled) { MoveTo(x); return; }
            if (x == to && turning.IsRunning) return;
            double start = Position, distance = Math.Abs(x - start) / L.Width;
            if (distance < 0.001) { MoveTo(x); return; }
            // A distant jump (Home, End, fast wheel) may cross pages which have no surface yet.
            // Land directly and soften the change rather than sweeping through blank screens.
            var c = PadComp.C;
            var ease = c.CreateCubicBezierEasingFunction(PadComp.V2(1.0 / 3, 1), PadComp.V2(2.0 / 3, 1));
            var a = c.CreateScalarKeyFrameAnimation();
            int middle = page + Math.Sign(start - x);
            if (distance > 1.65 || (distance > 1 && (middle < 0 || middle >= pages.Count || !pages[middle].Drawn)))
            {
                MoveTo(x);
                a.Duration = TimeSpan.FromMilliseconds(110); a.InsertKeyFrame(0f, 0.7f); a.InsertKeyFrame(1f, 1f, ease);
                strip.StartAnimation("Opacity", a); return;
            }
            from = start; to = x;
            turnMs = 120 + 118 * Math.Min(1, distance);
            // With Bezier x(t) = t and y(t) = 1 - (1 - t)^3, hit testing and dragging
            // follow the compositor curve without a 25-keyframe approximation.
            a.Duration = TimeSpan.FromMilliseconds(turnMs);
            a.InsertKeyFrame(0f, (float)-from); a.InsertKeyFrame(1f, (float)-to, ease);
            strip.StartAnimation("Offset.X", a); turning.Restart();
        }

        // ---------------------------------------------------------------- appearing
        public void Crossfade()
        {
            if (!Motion.Enabled) return;
            var a = PadComp.C.CreateScalarKeyFrameAnimation(); a.Duration = TimeSpan.FromMilliseconds(105);
            a.InsertKeyFrame(0f, .55f); a.InsertKeyFrame(1f, 1f); strip.StartAnimation("Opacity", a);
        }
        public void Catalogue(bool visible)
        {
            body.IsVisible = top.IsVisible = visible;
            if (!visible) StopPainter();
        }
        public void Appear(bool show, double ms)
        {
            float shade = !show ? 0f : L.Compact ? ((SolidColorBrush)Theme.Glass).Color.A / 255f :
                (blur != null && blur.Blurred ? Theme.DesktopShade : Theme.DesktopShadePlain);
            if (ms <= 0)
            {
                body.StopAnimation("Opacity"); top.StopAnimation("Opacity"); body.StopAnimation("Scale"); dim.StopAnimation("Opacity");
                body.Opacity = show ? 1f : 0f; top.Opacity = show ? 1f : 0f;
                body.Scale = PadComp.V3(1, 1, 1); dim.Opacity = shade; return;
            }
            var c = PadComp.C; var e = c.CreateCubicBezierEasingFunction(PadComp.V2(1.0 / 3, 1), PadComp.V2(2.0 / 3, 1)); var time = TimeSpan.FromMilliseconds(ms);
            var o = c.CreateScalarKeyFrameAnimation(); o.InsertKeyFrame(1f, show ? 1f : 0f, e); o.Duration = time;
            var z = c.CreateVector3KeyFrameAnimation(); z.InsertKeyFrame(1f, PadComp.V3(show ? 1 : 1.1, show ? 1 : 1.1, 1), e); z.Duration = time;
            var d = c.CreateScalarKeyFrameAnimation(); d.InsertKeyFrame(1f, shade, e); d.Duration = time;
            body.StartAnimation("Opacity", o); top.StartAnimation("Opacity", o); body.StartAnimation("Scale", z); dim.StartAnimation("Opacity", d);
        }
        public void SetFade(double t)
        {
            if (blur != null) blur.SetOpacity(t);
            if (desktop != IntPtr.Zero) { var p = new MissionNative.THUMB { Flags = 4, Opacity = (byte)Math.Round(255 * t) }; MissionNative.DwmUpdateThumbnailProperties(desktop, ref p); }
        }
        // Shows the windows, still empty, right below "after".
        public void Show(IntPtr after)
        {
            var b = L.Monitor.Bounds;
            if (!L.Compact) { blur = MissionGlass.Get(b); Desktop(b); }
            foreach (var v in new[] { body, top, dim }) { v.StopAnimation("Opacity"); v.Opacity = 0f; }
            if (L.Compact)
            {
                body.StopAnimation("Scale"); body.Scale = PadComp.V3(1.025, 1.025, 1);
                MissionStage.Cloak(front.Handle, false);
                placing = true;
                try { Native.SetWindowPos(front.Handle, after, b.Left, b.Top, b.Width, b.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW); }
                finally { placing = false; }
                shown = true; return;
            }
            body.StopAnimation("Scale"); body.Scale = PadComp.V3(1.1, 1.1, 1); foreach (var h in Handles) MissionStage.Cloak(h, false);
            int square = 1, on = 1; Native.DwmSetWindowAttribute(blur.Handle, 33, ref square, 4); Native.DwmSetWindowAttribute(blur.Handle, 3, ref on, 4); MissionNative.SetProp(blur.Handle, "NonRudeHWND", new IntPtr(1));
            placing = true; foreach (var h in Handles) { Native.SetWindowPos(h, after, b.Left, b.Top, b.Width, b.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW); after = h; } placing = false; shown = true;
        }
        // Live picture of the desktop, with its icons and an animated wallpaper.
        void Desktop(RECT b)
        {
            IntPtr p = Native.FindWindow("Progman", null); if (p == IntPtr.Zero || MissionNative.DwmRegisterThumbnail(back.Handle, p, out desktop) != 0) { desktop = IntPtr.Zero; return; }
            RECT w; Native.GetWindowRect(p, out w); var t = new MissionNative.THUMB { Flags = 1 | 2 | 4 | 8, Opacity = 0, Visible = 1 };
            t.Dest.Right = b.Width; t.Dest.Bottom = b.Height; t.Src.Left = b.Left - w.Left; t.Src.Top = b.Top - w.Top; t.Src.Right = t.Src.Left + b.Width; t.Src.Bottom = t.Src.Top + b.Height;
            MissionNative.DwmUpdateThumbnailProperties(desktop, ref t);
        }
        // Without the Dock the Windows taskbar is there, and it lifts itself now and then: stay above it.
        public void Above()
        {
            if (L.Compact) return;
            IntPtr bar = Native.TrayWindow(); if (bar == IntPtr.Zero || !Native.IsWindowVisible(bar) || Taskbar.Peeking) return;
            for (IntPtr h = back.Handle; h != IntPtr.Zero; h = Native.GetWindow(h, 3)) // GW_HWNDPREV: what lies above our lowest window
            {
                string c = h == bar ? "Shell_TrayWnd" : Native.Class(h); if (c != "Shell_TrayWnd" && c != "Shell_SecondaryTrayWnd") continue;
                IntPtr after = Native.GetWindow(front.Handle, 3); uint pid; Native.GetWindowThreadProcessId(after, out pid); if (after == IntPtr.Zero || pid != MissionNative.GetCurrentProcessId()) after = Native.HWND_TOPMOST;
                placing = true; foreach (var x in Handles) { Native.SetWindowPos(x, after, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); after = x; } placing = false; return;
            }
        }
        public void Hide()
        {
            StopPainter();
            if (!shown && blur == null && desktop == IntPtr.Zero) return;
            shown = false; Native.ShowWindow(front.Handle, Native.SW_HIDE); Native.ShowWindow(back.Handle, Native.SW_HIDE);
            if (desktop != IntPtr.Zero) MissionNative.DwmUnregisterThumbnail(desktop); desktop = IntPtr.Zero;
            if (blur != null) { MissionNative.RemoveProp(blur.Handle, "NonRudeHWND"); blur.Free(); } blur = null;
        }

        // ---------------------------------------------------------------- where the mouse is
        public int Hit(Point p, int count) { return L.Hit(p, Position, count); }
        public bool InSearch(Point p) { return new Rect(L.Search.X, L.Search.Y, L.Search.Width, L.Search.Height).Contains(p); }
        public int DotAt(Point p, int count)
        {
            if (count < 2 || Math.Abs(p.Y - L.DotsY) > 11 * L.K) return -1; double x = p.X - (L.Width - DotsW) / 2;
            double best = 9 * L.K; int hit = -1;
            for (int i = 0; i < count; i++)
            {
                double d = Math.Abs(PadArt.DotX(L, DotsW, count, i) - x);
                if (d <= best) { hit = i; best = d; }
            }
            return hit;
        }

        void Drop(Page p) { strip.Children.Remove(p.Box); if (p.Pic != null) p.Pic.Dispose(); p.Sprite.Dispose(); p.Box.Dispose(); }
        // Frees the pictures; the next Use makes them again.
        public void Cool()
        {
            StopPainter();
            foreach (var v in new[] { sel, press }) { if (v.Parent != null) v.Parent.Children.Remove(v); v.IsVisible = false; }
            ClearSections(); foreach (var p in pages) Drop(p); pages.Clear(); resident = 0; key = null; items = new List<AppEntry>();
            foreach (var s in new[] { searchPic, dotsPic, pressPic }) if (s != null) s.Dispose(); searchPic = dotsPic = pressPic = null;
            if (gpu != null) gpu.Rest(); L = null;
        }
        void ReleaseTarget()
        {
            try { if (target != null) ((IDisposable)target).Dispose(); }
            finally { if (front != null) front.DestroyHandle(); back.DestroyHandle(); }
        }
        public void Dispose() { try { Hide(); Cool(); ((dynamic)target).Root = null; } finally { ReleaseTarget(); } }
    }

    // Non-activating compositor surface. The shared WPF window above it owns input.
    class PadWindow : System.Windows.Forms.NativeWindow
    {
        readonly Func<int, IntPtr, IntPtr, bool> message;
        public PadWindow(RECT r, Func<int, IntPtr, IntPtr, bool> message)
        {
            this.message = message; CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellPad", X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height, Style = unchecked((int)0x80000000), ExStyle = 0x08000000 | 0x00200000 | 0x80 | 8 }); // no redirection bitmap, tool window, topmost
        }
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x14) { m.Result = new IntPtr(1); return; }
            if (m.Msg == 0x20) { PadNative.SetCursor(PadNative.LoadCursor(IntPtr.Zero, 32512)); m.Result = new IntPtr(1); return; } // WM_SETCURSOR: the arrow
            if (message != null && message(m.Msg, m.WParam, m.LParam)) { m.Result = IntPtr.Zero; return; }
            base.WndProc(ref m);
        }
    }

    // ==================================================================== compositor and pictures
    // Windows.UI.Composition, reached like in DockGlass: its vector types have no counterpart in the references of this program.
    static class PadComp
    {
        static dynamic comp; static Type v2, v3;
        public static dynamic C
        {
            get
            {
                if (comp != null) return comp;
                IntPtr queue; DockNative.CreateDispatcherQueueController(new DockNative.QUEUEOPTIONS { Size = 12, ThreadType = 2 }, out queue); // fails harmlessly if the thread has one
                comp = Activator.CreateInstance(Type.GetType("Windows.UI.Composition.Compositor, Windows.UI, Version=255.255.255.255, Culture=neutral, PublicKeyToken=null, ContentType=WindowsRuntime", true)); // one for all starts
                object s = comp.CreateSpriteVisual(); v2 = s.GetType().GetProperty("Size").PropertyType; v3 = s.GetType().GetProperty("Offset").PropertyType; ((IDisposable)s).Dispose(); return comp;
            }
        }
        public static object Target(IntPtr h) { object t; Marshal.ThrowExceptionForHR(((DockNative.ICompositorDesktopInterop)(object)C).CreateDesktopWindowTarget(h, true, out t)); return t; }
        public static dynamic V2(double x, double y) { return Activator.CreateInstance(v2, (float)x, (float)y); }
        public static dynamic V3(double x, double y, double z = 0) { return Activator.CreateInstance(v3, (float)x, (float)y, (float)z); }
        public static dynamic Colour(byte a, byte r, byte g, byte b) { return C.CreateColorBrush(global::Windows.UI.Color.FromArgb(a, r, g, b)); }
        public static dynamic Round(double w, double h, double r)
        {
            var c = C.CreateRectangleClip(); var v = V2(r, r); c.Right = (float)w; c.Bottom = (float)h; c.TopLeftRadius = v; c.TopRightRadius = v; c.BottomLeftRadius = v; c.BottomRightRadius = v; return c;
        }
    }

    class PadSurface : IDisposable
    {
        public int W, H; public object Pic; public dynamic Brush;
        public void Dispose() { try { Brush.Dispose(); ((IDisposable)Pic).Dispose(); } catch (Exception e) { Log.Error("launchpad picture", e); } }
    }

    // A small Direct3D device, only to carry WPF pictures over to the compositor.
    class PadGpu : IDisposable
    {
        IntPtr device, context, bridge; readonly object graphics; readonly PadNative.GetDeviceRemovedReason reason; readonly PadNative.CreateTexture2D create; readonly PadNative.Map map; readonly PadNative.Unmap unmap; readonly PadNative.CopySubresourceRegion copy; RenderTargetBitmap canvas; int bridgeW, bridgeH;
        public bool Lost { get { return reason(device) != 0; } }
        public PadGpu()
        {
            // BGRA support; no extra threads of the driver. The software device is the way out when the real one refuses.
            int level, hr = PadNative.D3D11CreateDevice(IntPtr.Zero, 1, IntPtr.Zero, 0x20 | 8, IntPtr.Zero, 0, 7, out device, out level, out context);
            if (hr != 0) Marshal.ThrowExceptionForHR(PadNative.D3D11CreateDevice(IntPtr.Zero, 5, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out device, out level, out context));
            try
            {
                map = Method<PadNative.Map>(context, 14); unmap = Method<PadNative.Unmap>(context, 15); copy = Method<PadNative.CopySubresourceRegion>(context, 46); create = Method<PadNative.CreateTexture2D>(device, 5); reason = Method<PadNative.GetDeviceRemovedReason>(device, 39);
                Marshal.ThrowExceptionForHR(((PadNative.ICompositorInterop)(object)PadComp.C).CreateGraphicsDevice(device, out graphics));
            }
            catch { Marshal.Release(context); Marshal.Release(device); throw; }
        }
        static T Method<T>(IntPtr o, int n) { return Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), n * IntPtr.Size)); }
        public PadSurface Surface(int w, int h)
        {
            object s = ((dynamic)graphics).CreateDrawingSurface(new global::Windows.Foundation.Size(w, h), global::Windows.Graphics.DirectX.DirectXPixelFormat.B8G8R8A8UIntNormalized, global::Windows.Graphics.DirectX.DirectXAlphaMode.Premultiplied);
            try { return new PadSurface { W = w, H = h, Pic = s, Brush = PadComp.C.CreateSurfaceBrush((dynamic)s) }; }
            catch { ((IDisposable)s).Dispose(); throw; }
        }
        internal static void Render(RenderTargetBitmap image, Action<DrawingContext> draw)
        {
            var v = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality); using (var dc = v.RenderOpen()) draw(dc);
            image.Render(v);
        }
        public void Paint(PadSurface s, Action<DrawingContext> draw)
        {
            // The big picture is kept while the grid is in use: a new one for every page and opening adds up faster than it is collected.
            var t = canvas != null && canvas.PixelWidth == s.W && canvas.PixelHeight == s.H ? canvas : new RenderTargetBitmap(s.W, s.H, 96, 96, PixelFormats.Pbgra32); if (t == canvas) t.Clear(); else if (s.W > 800) canvas = t;
            Render(t, draw);
            Upload(s, (address, pitch) => t.CopyPixels(new Int32Rect(0, 0, s.W, s.H), address, pitch * s.H, pitch));
        }
        public void Upload(PadSurface s, Action<IntPtr, int> transfer)
        {
            if (s.W > bridgeW || s.H > bridgeH) Bridge(Math.Max(s.W, bridgeW), Math.Max(s.H, bridgeH));
            PadNative.MAPPED p; Marshal.ThrowExceptionForHR(map(context, bridge, 0, 2, 0, out p));
            try { transfer(p.Data, (int)p.Row); } finally { unmap(context, bridge, 0); }
            var i = (PadNative.ICompositionDrawingSurfaceInterop)s.Pic; Guid iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); IntPtr tex; POINT at; Marshal.ThrowExceptionForHR(i.BeginDraw(IntPtr.Zero, ref iid, out tex, out at));
            try { var box = new PadNative.BOX { Right = s.W, Bottom = s.H, Back = 1 }; copy(context, tex, 0, (uint)at.X, (uint)at.Y, 0, bridge, 0, ref box); }
            finally { Marshal.Release(tex); Marshal.ThrowExceptionForHR(i.EndDraw()); }
        }
        // One texture that both sides can reach. Handing the pixels over directly makes the driver keep copies of the pictures.
        void Bridge(int w, int h)
        {
            if (bridge != IntPtr.Zero) Marshal.Release(bridge); bridge = IntPtr.Zero; bridgeW = bridgeH = 0;
            var d = new PadNative.TEXTURE { Width = w, Height = h, Mips = 1, Array = 1, Format = 87, Samples = 1, Usage = 3, Access = 0x10000 }; Marshal.ThrowExceptionForHR(create(device, ref d, IntPtr.Zero, out bridge)); bridgeW = w; bridgeH = h; // BGRA, staging, written by the processor
        }
        public void Rest() { canvas = null; if (bridge != IntPtr.Zero) Marshal.Release(bridge); bridge = IntPtr.Zero; bridgeW = bridgeH = 0; }
        public void Dispose() { Rest(); try { ((IDisposable)graphics).Dispose(); } catch (Exception e) { Log.Error("launchpad device", e); } Marshal.Release(context); Marshal.Release(device); }
    }

    static class PadNative
    {
        [StructLayout(LayoutKind.Sequential)] public struct BOX { public int Left, Top, Front, Right, Bottom, Back; }
        [StructLayout(LayoutKind.Sequential)] public struct TEXTURE { public int Width, Height, Mips, Array, Format, Samples, Quality, Usage, Bind, Access, Misc; }
        [StructLayout(LayoutKind.Sequential)] public struct MAPPED { public IntPtr Data; public uint Row, Depth; }
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int CreateTexture2D(IntPtr device, ref TEXTURE d, IntPtr data, out IntPtr texture);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int Map(IntPtr context, IntPtr resource, uint sub, int type, uint flags, out MAPPED m);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void Unmap(IntPtr context, IntPtr resource, uint sub);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate void CopySubresourceRegion(IntPtr context, IntPtr to, uint sub, uint x, uint y, uint z, IntPtr from, uint fromSub, ref BOX box);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] public delegate int GetDeviceRemovedReason(IntPtr device);
        [DllImport("d3d11.dll")] public static extern int D3D11CreateDevice(IntPtr adapter, int type, IntPtr software, uint flags, IntPtr levels, uint n, uint sdk, out IntPtr device, out int level, out IntPtr context);
        [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern IntPtr SetCursor(IntPtr c);
        [DllImport("user32.dll", EntryPoint = "LoadCursorW")] public static extern IntPtr LoadCursor(IntPtr inst, int id);
        [DllImport("user32.dll")] public static extern short GetKeyState(int vk);
        [ComImport, Guid("25297D5C-3AD4-4C9C-B5CF-E36A38512330"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ICompositorInterop { void _ForHandle(); void _ForSwapChain(); [PreserveSig] int CreateGraphicsDevice(IntPtr device, [MarshalAs(UnmanagedType.IInspectable)] out object graphics); }
        [ComImport, Guid("FD04E6E3-FE0C-4C3C-AB19-A07601A576EE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ICompositionDrawingSurfaceInterop { [PreserveSig] int BeginDraw(IntPtr rect, ref Guid iid, out IntPtr o, out POINT offset); [PreserveSig] int EndDraw(); }
    }
}
