// A program may need up to a quarter of a second to draw again after its window was restored (Chromium throws its picture away while it is
// minimised). DWM shows nothing or a plain rectangle in that time, and so does its live thumbnail, which the genie effect ends with. So while the
// window flows out of the Dock, a still picture of it is taken. It lies over the window, under the Dock, and goes when the window has its
// picture again. Nothing is asked from the program, the picture never leaves the memory of this process and is gone with the still.
using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;

namespace MacShell
{
    sealed class GenieStill : System.Windows.Forms.NativeWindow
    {
        // MinMs: the window may still show what Windows kept while it was minimised, and lose it a moment later.
        internal const int MinMs = 130, MaxMs = 900, SmallW = 160, SmallH = 100;
        readonly IntPtr source; readonly Genie.Place place; readonly RECT frame; readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        readonly double scale; int[] reference; volatile bool ready, over; bool shown;
        readonly object gate = new object(); bool painting; DispatcherTimer deadline;
        internal Action Ended;
        internal bool Ready { get { return ready && !over; } }
        internal IntPtr Source { get { return source; } }

        // UI thread. The picture is made by another one while the window is on its way.
        internal GenieStill(IntPtr h, Genie.Place w)
        {
            source = h; place = new Genie.Place { Outer = w.Outer, Frame = w.Frame }; frame = w.Frame; scale = 1;
            IntPtr mon = Native.MonitorFromWindow(h, 2); foreach (var m in MonitorInfo.All()) if (m.Handle == mon) scale = m.Scale;
            CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellStill", Style = unchecked((int)0x80000000), ExStyle = 0x08000000 | 0x00080000 | 0x80 | 0x20 | 8, // as the overlay of the effect
                X = frame.Left, Y = frame.Top, Width = frame.Width, Height = frame.Height });
            int on = 1; Native.DwmSetWindowAttribute(Handle, 3, ref on, 4); Native.DwmSetWindowAttribute(Handle, 12, ref on, 4);
            GenieNative.SetProp(Handle, "NonRudeHWND", new IntPtr(1));
            IntPtr mine = Handle;
            ThreadPool.QueueUserWorkItem(delegate
            {
                try
                {
                    reference = Small(h, place); if (reference == null || over) return;
                    using (var p = Picture.Take(h, place, frame.Width, frame.Height))
                    {
                        if (p == null || over) return;
                        p.Round((int)Math.Round(8 * scale));
                        lock (gate) { if (over) return; painting = true; }
                        bool ok = false;
                        try { ok = p.Show(mine); }
                        finally
                        {
                            // UpdateLayeredWindow can wait for the UI thread. Keep its hidden HWND alive without blocking that thread.
                            lock (gate) { painting = false; if (over) ui.BeginInvoke(new Action(Free)); else ready = ok; }
                        }
                    }
                }
                catch (Exception e) { Log.Error("genie still", e); }
            });
        }
        // Puts the still where the window will be: under the Dock, over the last frame of the effect.
        internal void Cover(IntPtr dock)
        {
            if (!Ready || shown) return; shown = true;
            Native.SetWindowPos(Handle, dock != IntPtr.Zero ? dock : Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            // A queued worker or a stalled DwmFlush must not prolong the cover.
            deadline = new DispatcherTimer(TimeSpan.FromMilliseconds(MaxMs), DispatcherPriority.Send, delegate { End(); }, ui);
            ThreadPool.QueueUserWorkItem(delegate
            {
                try { Watch(); } catch (Exception e) { Log.Error("genie still", e); }
                if (!over && !ui.HasShutdownStarted) ui.BeginInvoke(DispatcherPriority.Send, new Action(End));
            });
        }
        void Watch()
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); long back = -1; int good = 0;
            var pixels = new int[SmallW * SmallH]; var counts = new int[4096];
            while (!over && clock.ElapsedMilliseconds < MaxMs)
            {
                Thread.Sleep(12); if (over || !Native.IsWindow(source)) return;
                if (Native.IsIconic(source)) { if (back >= 0) return; continue; }
                if (back < 0) back = clock.ElapsedMilliseconds;
                RECT f; if (GenieNative.DwmGetWindowAttribute(source, 9, out f, 16) == 0 && Moved(f)) { if (clock.ElapsedMilliseconds - back > 60) return; continue; }
                if (Small(source, place, pixels) == null) return;
                good = Drawn(reference, pixels, counts) ? good + 1 : 0;
                if (good >= 2 && clock.ElapsedMilliseconds - back >= MinMs) break;
            }
            GenieNative.DwmFlush();
        }
        bool Moved(RECT f)
        {
            return Math.Abs(f.Left - frame.Left) > 2 || Math.Abs(f.Top - frame.Top) > 2 || Math.Abs(f.Right - frame.Right) > 2 || Math.Abs(f.Bottom - frame.Bottom) > 2;
        }
        // UI thread. May be called more than once.
        internal void End()
        {
            bool defer; lock (gate) { if (over) return; over = true; defer = painting; }
            if (deadline != null) deadline.Stop(); if (!defer) Free();
            var done = Ended; Ended = null; if (done != null) done();
        }
        void Free() { GenieNative.RemoveProp(Handle, "NonRudeHWND"); DestroyHandle(); }

        // Is there a picture in "now", and not just an empty window? "before": the same window as it was.
        internal static bool Drawn(int[] before, int[] now, int[] counts = null)
        {
            if (counts == null) counts = new int[4096];
            double plain = Plain(now, counts); if (plain < 0.9) return true;
            // One colour nearly everywhere: right only for a window that was like that, in that colour. A dark program without its text is not.
            double was = Plain(before, counts); if (plain > was + (1 - was) / 2) return false;
            int same = 0; for (int i = 0; i < now.Length; i++) if (Near(before[i], now[i])) same++;
            return same >= now.Length * 0.8;
        }
        static bool Near(int a, int b)
        {
            return Math.Abs((a >> 16 & 255) - (b >> 16 & 255)) <= 14 && Math.Abs((a >> 8 & 255) - (b >> 8 & 255)) <= 14 && Math.Abs((a & 255) - (b & 255)) <= 14;
        }
        // The share of the most frequent colour.
        static double Plain(int[] p, int[] n)
        {
            Array.Clear(n, 0, n.Length); int most = 0; foreach (int c in p) most = Math.Max(most, ++n[(c >> 12 & 0xF00) | (c >> 8 & 0xF0) | (c >> 4 & 15)]);
            return most / (double)p.Length;
        }
        static int[] Small(IntPtr h, Genie.Place w, int[] pixels = null)
        {
            using (var p = Picture.Take(h, w, SmallW, SmallH)) return p == null ? null : p.Pixels(pixels);
        }

        // What DWM has of a window, also of a minimised one, at any size. Any thread, but the whole life on one.
        internal sealed class Picture : IDisposable
        {
            [StructLayout(LayoutKind.Sequential)] struct HEADER { public int Size, Width, Height; public short Planes, Bits; public int Compression, Image, X, Y, Used, Important; }
            [StructLayout(LayoutKind.Sequential)] struct BLEND { public byte Op, Flags, Alpha, Format; }
            [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref HEADER h, int use, out IntPtr bits, IntPtr section, int offset);
            [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
            [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr o);
            [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, int flags);
            [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr pos, ref SIZE size, IntPtr src, ref POINT from, int key, ref BLEND b, int flags);
            [DllImport("dwmapi.dll")] static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr id);
            readonly int w, h; IntPtr dc, bitmap, old, bits;
            Picture(int w, int h)
            {
                this.w = w; this.h = h; var i = new HEADER { Size = 40, Width = w, Height = -h, Planes = 1, Bits = 32 };
                dc = CreateCompatibleDC(IntPtr.Zero); bitmap = CreateDIBSection(dc, ref i, 0, out bits, IntPtr.Zero, 0); if (bitmap != IntPtr.Zero) old = SelectObject(dc, bitmap);
            }
            // A window of ours outside of all screens shows the thumbnail, and Windows prints that window.
            sealed class Easel : System.Windows.Forms.NativeWindow
            {
                public Easel(int w, int h)
                {
                    CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellEasel", Style = unchecked((int)0x80000000), ExStyle = 0x08000000 | 0x80 | 0x20, X = -30000, Y = -30000, Width = w, Height = h });
                    int on = 1; Native.DwmSetWindowAttribute(Handle, 3, ref on, 4); Native.DwmSetWindowAttribute(Handle, 12, ref on, 4);
                    GenieNative.SetProp(Handle, "NonRudeHWND", new IntPtr(1));
                    Native.SetWindowPos(Handle, new IntPtr(1), 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                }
            }
            internal static Picture Take(IntPtr window, Genie.Place place, int w, int h)
            {
                Easel e = null; IntPtr id = IntPtr.Zero; Picture p = null; bool ok = false;
                try
                {
                    e = new Easel(w, h); SIZE z; RECT src;
                    if (DwmRegisterThumbnail(e.Handle, window, out id) != 0) { id = IntPtr.Zero; return null; }
                    if (GenieNative.DwmQueryThumbnailSourceSize(id, out z) != 0 || !GenieScene.Source(z, place, out src)) return null;
                    var t = new GenieNative.THUMB { Flags = 1 | 2 | 4 | 8, Dest = new RECT { Right = w, Bottom = h }, Src = src, Opacity = 255, Visible = 1 };
                    if (GenieNative.DwmUpdateThumbnailProperties(id, ref t) != 0) return null;
                    GenieNative.DwmFlush(); p = new Picture(w, h); if (p.old == IntPtr.Zero || p.bits == IntPtr.Zero) return null;
                    ok = PrintWindow(e.Handle, p.dc, 2); return ok ? p : null; // PW_RENDERFULLCONTENT
                }
                finally
                {
                    if (id != IntPtr.Zero) GenieNative.DwmUnregisterThumbnail(id);
                    if (e != null) { GenieNative.RemoveProp(e.Handle, "NonRudeHWND"); e.DestroyHandle(); }
                    if (!ok && p != null) p.Dispose();
                }
            }
            internal int[] Pixels(int[] a = null) { if (a == null) a = new int[w * h]; Marshal.Copy(bits, a, 0, w * h); return a; }
            // Windows cuts the corners of the picture; they came out black.
            internal void Round(int r)
            {
                for (int k = 0; k < 4; k++)
                {
                    int cx = (k & 1) == 0 ? 0 : w - 1, cy = (k & 2) == 0 ? 0 : h - 1, dx = cx == 0 ? 1 : -1, dy = cy == 0 ? 1 : -1;
                    if ((Marshal.ReadInt32(bits, (cy * w + cx) * 4) & 0xFFFFFF) != 0) continue; // a square one
                    for (int y = 0; y < r && y < h; y++)
                    for (int x = 0; x < r && x < w; x++)
                    {
                        double far = Math.Sqrt((r - x - 0.5) * (r - x - 0.5) + (r - y - 0.5) * (r - y - 0.5)), cover = Math.Max(0, Math.Min(1, r - far + 0.5)); if (cover >= 1) continue;
                        int at = ((cy + dy * y) * w + cx + dx * x) * 4, c = Marshal.ReadInt32(bits, at), a = (int)Math.Round(cover * 255);
                        Marshal.WriteInt32(bits, at, a << 24 | Math.Min(a, c >> 16 & 255) << 16 | Math.Min(a, c >> 8 & 255) << 8 | Math.Min(a, c & 255));
                    }
                }
            }
            internal bool Show(IntPtr window)
            {
                var size = new SIZE { W = w, H = h }; var from = new POINT(); var mix = new BLEND { Alpha = 255, Format = 1 };
                return UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc, ref from, 0, ref mix, 2);
            }
            public void Dispose()
            {
                if (old != IntPtr.Zero) SelectObject(dc, old); if (bitmap != IntPtr.Zero) DeleteObject(bitmap); if (dc != IntPtr.Zero) DeleteDC(dc);
                old = bitmap = dc = bits = IntPtr.Zero;
            }
        }
    }
}
