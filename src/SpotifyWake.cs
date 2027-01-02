// Chromium describes a page to UI Automation from the moment somebody asks for it, but only if the page has been drawn since then. A client that
// was started minimised, went to the tray or lies behind other windows has nothing to tell, however long one asks. Once described, it stays so, also minimised.
// So its window comes up for a moment, fully transparent and without the focus, and goes back to exactly where it was.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace MacShell
{
    static class SpotifyWake
    {
        [StructLayout(LayoutKind.Sequential)] struct PLACE { public int Length, Flags, Show; public POINT Min, Max; public RECT Normal; }
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr h, ref PLACE p);
        [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref PLACE p);
        const int Style = -20, Layered = 0x80000, TopMost = 8, Longest = 3000; // ms
        const uint Stay = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;

        static bool Seen(IntPtr h)
        {
            RECT r; Native.GetWindowRect(h, out r);
            for (int y = 1; y < 12; y++) for (int x = 1; x < 12; x++)
            {
                IntPtr at = DockNative.WindowFromPoint(new POINT { X = r.Left + (r.Right - r.Left) * x / 12, Y = r.Top + (r.Bottom - r.Top) * y / 12 });
                if (at != IntPtr.Zero && Native.GetAncestor(at, 2) == h) return true;
            }
            return false;
        }
        // On a worker. ready: reads the page again; pause: waits, and throws when nobody needs the page any more. False: the window was left alone.
        internal static bool Run(IntPtr h, Func<bool> ready, Action<int> pause)
        {
            long ex = Native.GetWindowLongPtr(h, Style).ToInt64();
            if ((ex & (Layered | TopMost)) != 0 || GenieNative.IsHungAppWindow(h) || Native.GetForegroundWindow() == h) return false;
            bool iconic = Native.IsIconic(h), shown = Native.IsWindowVisible(h);
            if (shown && !iconic && Seen(h))
            {
                // On the screen: it is only slow. It must not vanish before the eyes of the user.
                for (int i = 0; i < 15 && !ready(); i++) pause(200);
                return false;
            }
            var place = new PLACE(); place.Length = Marshal.SizeOf(place); if (!GetWindowPlacement(h, ref place)) return false;
            IntPtr above = Native.GetWindow(h, 3); // GW_HWNDPREV
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => Genie.Vanish(new[] { h }))); // no funnel on the way back
            Native.SetWindowLongPtr(h, Style, new IntPtr(ex | Layered));
            try
            {
                if (!DockNative.SetLayeredWindowAttributes(h, 0, 0, 2)) return false;
                if (iconic || !shown) Native.ShowWindowAsync(h, iconic ? Native.SW_SHOWNOACTIVATE : Native.SW_SHOWNA); // the second keeps "maximised" by itself
                else
                {
                    // Behind others, where nobody sees it go. Only coming back from the taskbar makes Chromium draw.
                    Native.ShowWindowAsync(h, 7); pause(150); Native.ShowWindowAsync(h, Native.SW_SHOWNOACTIVATE);
                }
                Native.SetWindowPos(h, Native.HWND_TOPMOST, 0, 0, 0, 0, Stay);
                var w = Stopwatch.StartNew();
                do { pause(40); if (ready()) break; } while (w.ElapsedMilliseconds < Longest);
                return true;
            }
            finally
            {
                Native.SetWindowPos(h, new IntPtr(-2), 0, 0, 0, 0, Stay); // HWND_NOTOPMOST
                // Opened by the user in the meantime: then it stays open.
                if (Native.GetForegroundWindow() != h)
                {
                    if (!shown && !iconic) Native.ShowWindowAsync(h, Native.SW_HIDE);
                    else if (!shown) { place.Show = Native.SW_HIDE; SetWindowPlacement(h, ref place); }
                    else if (iconic) { place.Show = 7; SetWindowPlacement(h, ref place); } // SW_SHOWMINNOACTIVE; the placement also remembers "maximised"
                    else
                    {
                        if (Native.IsIconic(h)) Native.ShowWindowAsync(h, Native.SW_SHOWNOACTIVATE); // given up halfway
                        if (above != IntPtr.Zero) Native.SetWindowPos(h, above, 0, 0, 0, 0, Stay);
                    }
                    // Still transparent until it has gone.
                    for (int i = 0; i < 50 && (!shown ? Native.IsWindowVisible(h) : iconic && !Native.IsIconic(h)); i++) Thread.Sleep(10);
                }
                Native.SetWindowLongPtr(h, Style, new IntPtr(Native.GetWindowLongPtr(h, Style).ToInt64() & ~(long)Layered));
            }
        }
    }
}
