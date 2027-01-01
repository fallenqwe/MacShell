#if CURRENT
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
namespace MacShell
{
    static partial class Perf
    {
        // The still under a living wallpaper: when it is made, and the picture without the icons. Nothing of Windows is changed here.
        static void StillChecks()
        {
            var turn = typeof(WallpaperStill).GetField("turn", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            int old = (int)turn.GetValue(null); WallpaperStill.Follow(null, new RECT());
            Check((int)turn.GetValue(null) != old, "a choice without a still left the previous capture running");
            Check(WallpaperStill.IsDesktop(@"C:\T\WallpaperEngineOverride_randomABC.jpg") && WallpaperStill.IsDesktop(@"C:\T\MacShell-wallpaper-1f.jpg") && !WallpaperStill.IsDesktop(@"C:\MacShell-wallpaper-1\cat.jpg") && !WallpaperStill.IsDesktop(@"C:\T\WallpaperEngineLockOverride.jpg") && !WallpaperStill.IsDesktop(null) && !WallpaperStill.IsDesktop(""), "whose picture of the desktop");
            Check(WallpaperStill.IsLock(@"C:\T\WallpaperEngineLockOverride_randomABC.jpg") && WallpaperStill.IsLock("C:/T/MacShell-lock-1f.jpg") && !WallpaperStill.IsLock(@"C:\T\WallpaperEngineOverride.jpg"), "whose picture of the lock screen");
            using (var a = Blend(640, 360, 0)) using (var clean = Blend(640, 360, 0)) using (var other = Blend(640, 360, 120)) using (var icons = new Bitmap(640, 360, PixelFormat.Format32bppRgb))
            {
                var all = new Rectangle(0, 0, 640, 360); var one = WallpaperStill.Grid(a, all);
                Check(!WallpaperStill.Changed(one, one) && WallpaperStill.Changed(one, WallpaperStill.Grid(other, all)) && WallpaperStill.Changed(new int[0], one) && !WallpaperStill.Changed(new int[0], new int[0]), "another wallpaper");
                using (var g = Graphics.FromImage(a)) g.FillEllipse(Brushes.Black, 200, 100, 60, 60); Check(!WallpaperStill.Changed(one, WallpaperStill.Grid(a, all)), "a wallpaper that moves");
                using (var g = Graphics.FromImage(a)) { g.DrawImageUnscaled(clean, 0, 0); DeskIcons(g); } using (var g = Graphics.FromImage(icons)) { g.Clear(Color.Black); DeskIcons(g); }
                WallpaperStill.Fill(a, icons); int worst = 0; for (int y = 0; y < 360; y++) for (int x = 0; x < 640; x++) { Color p = a.GetPixel(x, y), q = clean.GetPixel(x, y); worst = Math.Max(worst, Math.Max(Math.Abs(p.R - q.R), Math.Max(Math.Abs(p.G - q.G), Math.Abs(p.B - q.B)))); }
                Check(worst <= 6, "the icons are gone: " + worst);
                using (var g = Graphics.FromImage(icons)) g.Clear(Color.White); int was = a.GetPixel(300, 200).ToArgb(); WallpaperStill.Fill(a, icons); Check(a.GetPixel(300, 200).ToArgb() == was, "not a picture of icons");
                using (var big = Blend(4480, 1440, 0)) using (var many = new Bitmap(4480, 1440, PixelFormat.Format32bppRgb)) { using (var g = Graphics.FromImage(many)) for (int n = 0; n < 60; n++) g.FillRectangle(Brushes.Red, 20 + n / 12 * 90, 20 + n % 12 * 110, 60, 80); var clock = System.Diagnostics.Stopwatch.StartNew(); WallpaperStill.Fill(big, many); Check(clock.ElapsedMilliseconds < 4000, "time: " + clock.ElapsedMilliseconds); Console.WriteLine("  60 icons, " + clock.ElapsedMilliseconds + " ms"); }
            }
        }
        // In corners and at an edge as well.
        static void DeskIcons(Graphics g) { g.FillRectangle(Brushes.Red, 0, 0, 40, 40); g.DrawEllipse(Pens.White, 300, 150, 20, 20); g.FillRectangle(Brushes.Blue, 610, 200, 30, 40); g.FillRectangle(Brushes.Green, 400, 330, 50, 30); }
        static Bitmap Blend(int w, int h, int add)
        {
            var b = new Bitmap(w, h, PixelFormat.Format32bppRgb); var a = new System.Drawing.Drawing2D.LinearGradientBrush(new Rectangle(0, 0, w, h), Color.FromArgb(20 + add, 40, 60), Color.FromArgb(120 + add, 100 + add, 90), 0f);
            using (a) using (var g = Graphics.FromImage(b)) g.FillRectangle(a, 0, 0, w, h); return b;
        }
        // Really chooses a wallpaper: file, monitor. Only when the user has allowed it and is away.
        static void StillThere(string file, int monitor)
        {
            var c = new ShelfCatalog(() => false); WallpaperEngine.Scan(c); var item = new ShelfEntry { Target = file, Type = "scene" };
            Console.WriteLine("answer: " + (c.Engine.Apply(item, monitor) ?? "ok")); System.Threading.Thread.Sleep(50000);
        }
    }
}
#endif
