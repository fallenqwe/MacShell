// Wallpaper Engine can keep a still of its wallpaper as the ordinary picture of Windows and of the lock screen. Windows shows that picture when it
// asks for administrator rights, and when the engine is not running. The engine makes it only in its own window, not when a wallpaper is chosen
// through its command line, as we do. So the old picture stayed there. After a choice in our window the still is made here instead.
// Only when the picture in Windows is one of the engine or one of ours: that means the user has switched this on in the engine.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace MacShell
{
    static class WallpaperStill
    {
        const string Ours = "MacShell-wallpaper-", OurLock = "MacShell-lock-", Key = @"Control Panel\Desktop";
        internal const int GridW = 96, GridH = 54, Grow = 12;
        static int turn;
        static readonly object saving = new object();
        static Task setting;

        delegate bool Each(IntPtr h, IntPtr p);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Each e, IntPtr p);
        [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr h, IntPtr dc, int flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "SystemParametersInfoW")] static extern bool SetPicture(uint a, uint n, string file, uint f);

        internal static bool IsDesktop(string file) { return Named(file, "WallpaperEngineOverride", Ours); }
        internal static bool IsLock(string file) { return Named(file, "WallpaperEngineLockOverride", OurLock); }
        static bool Named(string file, params string[] starts)
        {
            if (string.IsNullOrEmpty(file)) return false; int at = file.LastIndexOfAny(new[] { '\\', '/' });
            return starts.Any(s => file.Substring(at + 1).StartsWith(s, StringComparison.OrdinalIgnoreCase));
        }
        static string Desktop() { using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key)) return k == null ? null : k.GetValue("WallPaper") as string; }
        static string Lock()
        {
            try { var u = Windows.System.UserProfile.LockScreen.OriginalImageFile; return u == null || !u.IsFile ? null : u.LocalPath; }
            catch (Exception) { return null; } // no picture of its own, or a policy
        }

        // Worker thread, before the engine gets the command. Null: the user does not want such a picture.
        internal static int[] Begin(RECT screen)
        {
            try
            {
                if (!IsDesktop(Desktop()) && !IsLock(Lock())) return null;
                RECT all; using (var b = Take(out all)) return b == null ? new int[0] : Grid(b, Inside(screen, all));
            }
            catch (Exception e) { Log.Error("wallpaper still", e); return null; }
        }
        // The engine has taken the command. It draws the new wallpaper some seconds later, over a full-screen program perhaps much later.
        internal static void Follow(int[] before, RECT screen)
        {
            int mine = Interlocked.Increment(ref turn); if (before == null) return;
            new Thread(() =>
            {
                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew(); bool early = false;
                    while (clock.Elapsed.TotalMinutes < 10)
                    {
                        Thread.Sleep(early ? 15000 : 2000); if (mine != Volatile.Read(ref turn)) return;
                        RECT all; bool changed; using (var b = Take(out all)) changed = b != null && Changed(before, Grid(b, Inside(screen, all)));
                        if (changed) { Thread.Sleep(3000); Put(mine); return; } // the old one fades out
                        // The same one again, or one that looks much like it.
                        if (!early && clock.Elapsed.TotalSeconds > 30) { early = true; Put(mine); }
                    }
                }
                catch (Exception e) { Log.Error("wallpaper still", e); }
            }) { IsBackground = true, Name = "wallpaper still", Priority = ThreadPriority.BelowNormal }.Start();
        }

        static Rectangle Inside(RECT r, RECT all) { return Rectangle.FromLTRB(r.Left - all.Left, r.Top - all.Top, r.Right - all.Left, r.Bottom - all.Top); }
        internal static int[] Grid(Bitmap b, Rectangle r)
        {
            r.Intersect(new Rectangle(0, 0, b.Width, b.Height)); if (r.Width < GridW || r.Height < GridH) return new int[0];
            var p = new int[GridW * GridH]; for (int y = 0; y < GridH; y++) for (int x = 0; x < GridW; x++) p[y * GridW + x] = b.GetPixel(r.X + (2 * x + 1) * r.Width / (2 * GridW), r.Y + (2 * y + 1) * r.Height / (2 * GridH)).ToArgb();
            return p;
        }
        // A living wallpaper changes in some places all the time; another one is different in many.
        internal static bool Changed(int[] a, int[] b)
        {
            if (a.Length != b.Length || a.Length == 0) return a.Length != b.Length; int n = 0;
            for (int i = 0; i < a.Length; i++) if (Math.Abs((a[i] >> 16 & 255) - (b[i] >> 16 & 255)) + Math.Abs((a[i] >> 8 & 255) - (b[i] >> 8 & 255)) + Math.Abs((a[i] & 255) - (b[i] & 255)) > 72) n++;
            return n > a.Length * 0.35;
        }

        // The window all wallpapers of the engine lie in: the size of all screens together.
        static IntPtr Host()
        {
            var tops = new List<IntPtr> { Native.FindWindow("Progman", null) }; IntPtr w = IntPtr.Zero;
            while ((w = Native.FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero) tops.Add(w);
            foreach (var t in tops)
            {
                if (t == IntPtr.Zero) continue; IntPtr found = IntPtr.Zero;
                EnumChildWindows(t, (h, p) => { if (!Native.Class(h).StartsWith("WPE", StringComparison.Ordinal) && !WallpaperEngine.Owns(h)) return true; found = LookNative.GetParent(h); return false; }, IntPtr.Zero);
                if (found != IntPtr.Zero) return found;
            }
            return IntPtr.Zero;
        }
        static Bitmap Print(IntPtr h, out RECT r)
        {
            if (!Native.GetWindowRect(h, out r) || r.Width < 200 || r.Height < 200) return null;
            var b = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppRgb); bool ok = false;
            try { using (var g = Graphics.FromImage(b)) { var dc = g.GetHdc(); try { ok = PrintWindow(h, dc, 2); } finally { g.ReleaseHdc(dc); } } } // PW_RENDERFULLCONTENT
            finally { if (!ok) b.Dispose(); }
            return ok ? b : null;
        }
        static Bitmap Take(out RECT all) { all = new RECT(); var h = Host(); return h == IntPtr.Zero ? null : Print(h, out all); }

        // Windows prints the icons of the desktop with the wallpaper. Alone they come on black: where they are, the picture is filled in from around.
        static void WithoutIcons(Bitmap b, RECT all)
        {
            IntPtr list = DesktopIcons.List(); if (list == IntPtr.Zero || !Native.IsWindowVisible(list)) return;
            RECT r; using (var icons = Print(list, out r)) if (icons != null && r.Left == all.Left && r.Top == all.Top && icons.Width == b.Width && icons.Height == b.Height) Fill(b, icons);
        }
        internal static void Fill(Bitmap b, Bitmap icons)
        {
            if (b.Width != icons.Width || b.Height != icons.Height) return;
            int w = b.Width, h = b.Height; var mark = new bool[w * h]; int[] p = new int[w * h], up = new int[w]; bool any = false;
            Read(icons, p);
            for (int i = 0; i < p.Length; i++) if ((p[i] & 0xF8F8F8) != 0) mark[i] = any = true; if (!any) return;
            mark = Wider(mark, w, h); int n = mark.Count(m => m); if (n > mark.Length * 0.6) return; // not icons on black
            Read(b, p); var below = new int[w]; // only unmarked pixels are sampled, so they never change
            for (int x = 0; x < w; x++) up[x] = below[x] = -1;
            for (int y = 0; y < h; y++)
            {
                int left = -1, right = -1;
                for (int x = 0; x < w; x++)
                {
                    int at = y * w + x; if (!mark[at]) { left = x; up[x] = y; continue; }
                    if (right <= x) { right = x; while (right < w && mark[y * w + right]) right++; }
                    if (below[x] < y) { int d = y; while (d < h && mark[d * w + x]) d++; below[x] = d; }
                    double sum = 0, red = 0, green = 0, blue = 0;
                    void add(int q, int far) { double k = 1.0 / far; int c = p[q]; sum += k; red += k * (c >> 16 & 255); green += k * (c >> 8 & 255); blue += k * (c & 255); }
                    if (left >= 0) add(y * w + left, x - left); if (right < w) add(y * w + right, right - x);
                    if (up[x] >= 0) add(up[x] * w + x, y - up[x]); if (below[x] < h) add(below[x] * w + x, below[x] - y);
                    if (sum > 0) p[at] = (int)(red / sum) << 16 | (int)(green / sum) << 8 | (int)(blue / sum);
                }
            }
            var data = b.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb); try { Marshal.Copy(p, 0, data.Scan0, p.Length); } finally { b.UnlockBits(data); }
        }
        static void Read(Bitmap b, int[] p)
        {
            var data = b.LockBits(new Rectangle(0, 0, b.Width, b.Height), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try { Marshal.Copy(data.Scan0, p, 0, p.Length); } finally { b.UnlockBits(data); }
        }
        // Closes the dark parts of an icon and takes the shadow of its name along.
        static bool[] Wider(bool[] m, int w, int h)
        {
            var a = new bool[m.Length]; var r = m; // widening only adds marks
            for (int y = 0; y < h; y++) { int last = -Grow - 1; for (int x = 0; x < w; x++) { if (m[y * w + x]) last = x; if (x - last <= Grow) a[y * w + x] = true; } last = w + Grow + 1; for (int x = w - 1; x >= 0; x--) { if (m[y * w + x]) last = x; if (last - x <= Grow) a[y * w + x] = true; } }
            for (int x = 0; x < w; x++) { int last = -Grow - 1; for (int y = 0; y < h; y++) { if (a[y * w + x]) last = y; if (y - last <= Grow) r[y * w + x] = true; } last = h + Grow + 1; for (int y = h - 1; y >= 0; y--) { if (a[y * w + x]) last = y; if (last - y <= Grow) r[y * w + x] = true; } }
            return r;
        }
        static bool Plain(Bitmap b) { var g = Grid(b, new Rectangle(0, 0, b.Width, b.Height)); return g.Length == 0 || g.All(c => c == g[0]); }

        static void Put(int mine)
        {
            if (mine != Volatile.Read(ref turn)) return;
            bool desktop = IsDesktop(Desktop()), locked = IsLock(Lock()); if (!desktop && !locked) return;
            RECT all; string stamp = DateTime.UtcNow.Ticks.ToString("x") + ".jpg"; // a new name each time: Windows does not read the same file again
            using (var b = Take(out all))
            {
                if (b == null || Plain(b)) { Log.Write("wallpaper still: no picture"); return; }
                WithoutIcons(b, all);
                // An older worker must never clean up the files a newer one is about to give to Windows.
                lock (saving)
                {
                    if (mine != Volatile.Read(ref turn)) return;
                    if (desktop)
                    {
                        string f = Path.Combine(Log.Dir, Ours + stamp); Save(b, f);
                        desktop = IsDesktop(Desktop()); // changed by the user during capture
                        if (mine != Volatile.Read(ref turn)) { File.Delete(f); return; }
                        if (!desktop) File.Delete(f);
                        else
                        {
                            using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(Key, true)) { k.SetValue("WallpaperStyle", "22"); k.SetValue("TileWallpaper", "0"); } // one picture over all screens
                            if (!SetPicture(20, 0, f, 3)) throw new System.ComponentModel.Win32Exception(); // SPI_SETDESKWALLPAPER, saved and announced
                            Clean(Ours, f);
                        }
                    }
                    if (locked)
                    {
                        // A timeout does not cancel the previous Windows operation.
                        if (setting != null && !setting.IsCompleted && Task.WaitAny(new[] { setting }, 10000) < 0) throw new TimeoutException();
                        if (mine != Volatile.Read(ref turn)) return;
                        var main = MonitorInfo.All().First(m => m.Primary); var r = Inside(main.Bounds, all); r.Intersect(new Rectangle(0, 0, b.Width, b.Height));
                        string f = Path.Combine(Log.Dir, OurLock + stamp); using (var part = b.Clone(r, PixelFormat.Format32bppRgb)) Save(part, f);
                        var file = Windows.Storage.StorageFile.GetFileFromPathAsync(f).AsTask(); if (!file.Wait(10000)) throw new TimeoutException();
                        if (!IsLock(Lock()) || mine != Volatile.Read(ref turn)) { File.Delete(f); return; }
                        setting = Windows.System.UserProfile.LockScreen.SetImageFileAsync(file.Result).AsTask();
                        if (!setting.Wait(10000)) throw new TimeoutException();
                        setting = null;
                        Clean(OurLock, f);
                    }
                }
            }
            Log.Write("wallpaper still: " + (desktop ? "desktop" : "") + (desktop && locked ? ", " : "") + (locked ? "lock screen" : ""));
        }
        static void Save(Bitmap b, string f)
        {
            using (var q = new EncoderParameters(1)) { q.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 95L); b.Save(f, ImageCodecInfo.GetImageEncoders().First(c => c.MimeType == "image/jpeg"), q); }
        }
        // Only our own older files.
        static void Clean(string start, string keep) { foreach (string f in Directory.GetFiles(Log.Dir, start + "*.jpg")) if (!f.Equals(keep, StringComparison.OrdinalIgnoreCase)) try { File.Delete(f); } catch (Exception) { } }
    }
}
