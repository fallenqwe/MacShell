// Does the library of Spotify come from a Chromium window that was never drawn? A Chrome of our own with an empty profile, on a hidden desktop:
// nothing appears on the screen and the real Spotify is not touched. Run: tests\cold\run.ps1
using System; using System.Diagnostics; using System.IO; using System.Linq; using System.Runtime.InteropServices; using System.Threading;
namespace MacShell
{
    static class Cold
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateDesktopW(string n, IntPtr a, IntPtr b, int f, uint access, IntPtr s);
        [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr d);
        [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr d, Native.EnumWindowsProc p, IntPtr a);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int c);
        [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string r, desk, title; public int x, y, w, h, cx, cy, fa, flags; public short show, r2; public IntPtr r3, i, o, e; }
        [StructLayout(LayoutKind.Sequential)] struct PI { public IntPtr p, t; public int pid, tid; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool CreateProcessW(string a, string c, IntPtr s, IntPtr t, bool i, int f, IntPtr e, string d, ref SI si, out PI pi);
        static int bad;
        static void Check(bool ok, string what) { if (!ok) { bad++; Console.WriteLine("  FAIL " + what); } }

        static int Main(string[] a)
        {
            string dir = Path.Combine(Path.GetTempPath(), "macshell-cold-" + Process.GetCurrentProcess().Id); Directory.CreateDirectory(dir);
            File.WriteAllText(dir + "\\full.html", "<!doctype html><title>t</title><main><div role=grid aria-label='Your Library'><div role=row><div role=gridcell><div role=group aria-label='Mix'></div><button>Mix Playlist • Example</button></div></div></div></main>", new System.Text.UTF8Encoding(true));
            File.WriteAllText(dir + "\\login.html", "<!doctype html><title>t</title><main>" + string.Concat(Enumerable.Range(0, 9).Select(i => "<p>Line " + i + "</p>")) + "<button>Log in</button></main>");
            foreach (var mode in new[] { "minimised", "maximised-minimised", "tray", "tray-maximised", "behind", "behind-maximised", "open", "login" })
            {
                var t = new Thread(() => { try { Go(mode, dir); } catch (Exception e) { bad++; Console.WriteLine(e); } }); t.SetApartmentState(ApartmentState.MTA); t.Start(); t.Join();
            }
            for (int i = 0; i < 20; i++) try { Directory.Delete(dir, true); break; } catch (Exception) { Thread.Sleep(200); }
            Console.WriteLine(bad == 0 ? "PASS" : "FAIL " + bad); return bad;
        }
        static void Go(string mode, string dir)
        {
            string name = "cold-" + mode; var d = CreateDesktopW(name, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); SetThreadDesktop(d);
            var si = new SI { desk = name, flags = 1, show = (short)(mode == "minimised" || mode == "login" ? 7 : 1) }; si.cb = Marshal.SizeOf(si); PI pi; bool max = mode.Contains("maximised");
            CreateProcessW(null, "\"C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe\" --user-data-dir=\"" + dir + "\\" + mode + "\" --no-first-run --no-default-browser-check --disable-background-networking --disable-sync " +
                "--app=\"file:///" + dir.Replace('\\', '/') + (mode == "login" ? "/login.html" : "/full.html") + "\"", IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi);
            IntPtr cover = IntPtr.Zero;
            try
            {
                IntPtr h = IntPtr.Zero; var w = Stopwatch.StartNew();
                while (h == IntPtr.Zero && w.ElapsedMilliseconds < 15000) { Thread.Sleep(50); EnumDesktopWindows(d, (x, y) => { uint pid; Native.GetWindowThreadProcessId(x, out pid); if (pid == pi.pid && Native.Class(x) == "Chrome_WidgetWin_1" && Native.IsWindowVisible(x)) h = x; return true; }, IntPtr.Zero); }
                if (h == IntPtr.Zero) throw new Exception("no window");
                if (max) ShowWindow(h, 3); if (mode == "maximised-minimised") ShowWindow(h, 7); if (mode.StartsWith("tray")) ShowWindow(h, 0);
                if (mode.StartsWith("behind"))
                {
                    RECT r; Native.GetWindowRect(h, out r); var f = new System.Windows.Forms.Form { FormBorderStyle = System.Windows.Forms.FormBorderStyle.None, StartPosition = System.Windows.Forms.FormStartPosition.Manual, Bounds = new System.Drawing.Rectangle(r.Left - 50, r.Top - 50, r.Width + 100, r.Height + 100) }; f.Show(); cover = f.Handle; Native.SetWindowPos(cover, IntPtr.Zero, 0, 0, 0, 0, 3);
                }
                for (int i = 0; i < 30; i++) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(100); }
                bool iconic = Native.IsIconic(h), shown = Native.IsWindowVisible(h); long ex = Native.GetWindowLongPtr(h, -20).ToInt64(); RECT was, now; Native.GetWindowRect(h, out was); IntPtr above = Native.GetWindow(h, 3);
                var desktop = new SpotifyDesktop(); desktop.Window = h; w.Restart(); SpotifyPage page = null; string said = "";
                int gone = 0; if (mode == "open") { var eye = new Thread(() => { SetThreadDesktop(d); while (page == null && said == "") { if (Native.IsIconic(h) || (Native.GetWindowLongPtr(h, -20).ToInt64() & 0x80000) != 0) gone++; Thread.Sleep(2); } }); eye.IsBackground = true; eye.Start(); }
                var work = System.Threading.Tasks.Task.Run(delegate { SetThreadDesktop(d); try { page = desktop.Run(SpotifyAction.Read, null, null, CancellationToken.None); } catch (SpotifyNotice e) { said = e.Message; } });
                while (!work.IsCompleted) { System.Windows.Forms.Application.DoEvents(); Thread.Sleep(5); } work.Wait(); long ms = w.ElapsedMilliseconds; Thread.Sleep(400); Native.GetWindowRect(h, out now);
                Console.WriteLine("{0}: {1} ms, {2}", mode, ms, page == null ? said : page.Picks.Count + " playlists");
                if (mode == "login") Check(page == null && said.Contains("аккаунт"), "a page without music"); else Check(page != null && page.Picks.Count == 1, "no library");
                Check(Native.IsIconic(h) == iconic && Native.IsWindowVisible(h) == shown, "left in another state"); Check(now.Left == was.Left && now.Top == was.Top && now.Right == was.Right && now.Bottom == was.Bottom, "moved");
                Check(gone == 0, "a window in full view was touched"); long ex2 = Native.GetWindowLongPtr(h, -20).ToInt64(); Check((ex2 | 0x100) == (ex | 0x100), "another style: " + ex.ToString("X") + " " + ex2.ToString("X")); if (mode.StartsWith("behind")) { IntPtr x = h; while (x != IntPtr.Zero && x != cover) x = Native.GetWindow(x, 3); Check(x == cover, "came before the window over it"); }
                if (max) { ShowWindow(h, iconic ? 9 : 5); Thread.Sleep(300); Check(IsZoomed(h), "no longer maximised"); }
            }
            finally { Process.Start(new ProcessStartInfo("taskkill", "/T /F /PID " + pi.pid) { UseShellExecute = false, RedirectStandardOutput = true }).WaitForExit(); }
        }
    }
}
