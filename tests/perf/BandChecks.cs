#if CURRENT
// The pictures and the buttons that programs put on their button in the taskbar, the pairs of windows and the Dock without the mouse. On the desktop that nobody sees.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct THUMBBUTTON { public uint Mask, Id, Bitmap; public IntPtr Icon; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Tip; public uint Flags; }
        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface TestBand
        {
            void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h); void Fullscreen(IntPtr h, bool on); void SetProgressValue(IntPtr h, ulong a, ulong b); void SetProgressState(IntPtr h, int f);
            void RegisterTab(IntPtr t, IntPtr m); void UnregisterTab(IntPtr t); void SetTabOrder(IntPtr t, IntPtr b); void SetTabActive(IntPtr t, IntPtr m, uint f); [PreserveSig] int ThumbBarAddButtons(IntPtr h, uint n, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] b);
            [PreserveSig] int ThumbBarUpdateButtons(IntPtr h, uint n, [MarshalAs(UnmanagedType.LPArray)] THUMBBUTTON[] b); [PreserveSig] int ThumbBarSetImageList(IntPtr h, IntPtr l); [PreserveSig] int SetOverlayIcon(IntPtr h, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string text);
        }
        [DllImport("kernel32.dll")] static extern bool GetProcessHandleCount(IntPtr p, out int n);
        static System.Drawing.Icon Sign(System.Drawing.Color c, bool two, int kind)
        {
            using (var b = new System.Drawing.Bitmap(32, 32)) using (var g = System.Drawing.Graphics.FromImage(b)) using (var ink = new System.Drawing.SolidBrush(c))
            {
                if (kind == 0) { g.FillRectangle(ink, 8, 6, 6, 20); g.FillRectangle(two ? System.Drawing.Brushes.Red : ink, 18, 6, 6, 20); } else if (kind == 1) { g.FillPolygon(ink, new[] { new System.Drawing.Point(8, 6), new System.Drawing.Point(22, 16), new System.Drawing.Point(8, 26) }); g.FillRectangle(ink, 22, 6, 4, 20); }
                else { g.FillEllipse(ink, 1, 1, 29, 29); g.FillRectangle(System.Drawing.Brushes.White, 8, 13, 16, 5); }
                return System.Drawing.Icon.FromHandle(b.GetHicon());
            }
        }
        // The "program", in a process of its own: within one process Windows' component passes plain pointers. It does what the lines on its input say.
        static void BandProgram()
        {
            var win = new Window { Title = "Плеер", Width = 300, Height = 200, ShowActivated = false }; win.Show(); IntPtr h = new WindowInteropHelper(win).Handle; HwndSource.FromHwnd(h).AddHook(delegate (IntPtr w, int msg, IntPtr wp, IntPtr lp, ref bool handled) { if (msg == 0x111 && (wp.ToInt64() >> 16) == 0x1800) Console.WriteLine("pressed " + (wp.ToInt64() & 0xFFFF)); return IntPtr.Zero; });
            var t = (TestBand)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))); t.HrInit(); var white = System.Drawing.Color.White; IntPtr dim = Sign(System.Drawing.Color.FromArgb(0x88, 0x88, 0x88), false, 2).Handle, busy = Sign(System.Drawing.Color.Crimson, false, 2).Handle, pause = Sign(white, false, 0).Handle, next = Sign(white, false, 1).Handle, flag = Sign(white, true, 0).Handle, small = new System.Drawing.Icon(System.Drawing.SystemIcons.Warning, 16, 16).Handle;
            Func<uint, IntPtr, string, uint, THUMBBUTTON> b = (id, icon, tip, flags) => new THUMBBUTTON { Mask = 14, Id = id, Icon = icon, Tip = tip, Flags = flags };
            var list = new System.Windows.Forms.ImageList { ColorDepth = System.Windows.Forms.ColorDepth.Depth32Bit, ImageSize = new System.Drawing.Size(16, 16) }; foreach (var i in new[] { System.Drawing.SystemIcons.Error, System.Drawing.SystemIcons.Warning }) list.Images.Add(i);
            var acts = new Dictionary<string, Func<int>> {
                { "pale", () => t.SetOverlayIcon(h, dim, "168 непрочитанных сообщений") }, { "loud", () => t.SetOverlayIcon(h, busy, "169 непрочитанных сообщений") },
                { "count", () => t.SetOverlayIcon(h, small, "10 unread notifications") }, { "silent", () => t.SetOverlayIcon(h, small, null) }, { "mark", () => t.SetOverlayIcon(h, busy, "Не беспокоить") }, { "bare", () => t.SetOverlayIcon(h, IntPtr.Zero, null) },
                { "add", () => t.ThumbBarAddButtons(h, 4, new[] { b(101, next, "Назад", 1), b(102, pause, "Пауза", 0), b(103, next, "Вперёд", 2), b(104, flag, "Нравится", 8) }) },
                { "play", () => t.ThumbBarUpdateButtons(h, 1, new[] { new THUMBBUTTON { Mask = 6, Id = 102, Icon = next, Tip = "Играть" } }) }, { "show", () => t.ThumbBarUpdateButtons(h, 1, new[] { new THUMBBUTTON { Mask = 8, Id = 104, Flags = 0 } }) },
                { "list", () => t.ThumbBarSetImageList(h, list.Handle) | t.ThumbBarUpdateButtons(h, 1, new[] { new THUMBBUTTON { Mask = 1, Id = 104, Bitmap = 1 } }) },
                { "round", () => { int r = 0; for (int n = 0; n < 50; n++) r |= t.SetOverlayIcon(h, busy, "x") | t.ThumbBarUpdateButtons(h, 1, new[] { b(102, pause, "Пауза", 0) }) | t.SetOverlayIcon(h, IntPtr.Zero, null); return r; } } };
            Console.WriteLine("window " + h.ToInt64()); var ui = Dispatcher.CurrentDispatcher; new System.Threading.Thread(delegate () { string s; while ((s = Console.ReadLine()) != null) { string x = s; ui.Invoke(new Action(delegate { Console.WriteLine("did " + acts[x]()); })); } ui.InvokeShutdown(); }) { IsBackground = true }.Start(); Dispatcher.Run();
        }
        static void BandSweep()
        {
            // An app cleared its last overlay before exiting. Neither a picture nor a toolbar remains.
            var seen = (HashSet<IntPtr>)typeof(TaskBand).GetField("heard", Hidden).GetValue(null);
            var muted = (HashSet<IntPtr>)typeof(TaskBand).GetField("grey", Hidden).GetValue(null);
            var lists = (IDictionary)typeof(TaskBand).GetField("lists", Hidden).GetValue(null);
            seen.Add(IntPtr.Zero); muted.Add(IntPtr.Zero); TaskBand.Tidy();
            Check(!seen.Contains(IntPtr.Zero) && !muted.Contains(IntPtr.Zero), "overlay history survived the window");
            lists[IntPtr.Zero] = new List<BitmapSource>(); TaskBand.Tidy();
            Check(!lists.Contains(IntPtr.Zero), "image list survived the window");
        }
        static void BandThere()
        {
            var start = new System.Diagnostics.ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "band-program") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true };
            using (var p = System.Diagnostics.Process.Start(start)) try
            {
                var lines = new System.Collections.Concurrent.ConcurrentQueue<string>(); p.OutputDataReceived += (s, e) => { if (e.Data != null) lines.Enqueue(e.Data); }; p.BeginOutputReadLine();
                Func<string, string> wait = head => { var w = System.Diagnostics.Stopwatch.StartNew(); string s; while (w.ElapsedMilliseconds < 8000) { while (lines.TryDequeue(out s)) if (s.StartsWith(head)) return s.Substring(head.Length); ToastPump(20); } return null; };
                var h = new IntPtr(long.Parse(wait("window "))); Action<string> say = s => { p.StandardInput.WriteLine(s); string r = wait("did "); Check(r == "0", s + " refused: " + r); ToastPump(60); }; BandSteps(h, say, wait);
            }
            finally { try { if (!p.HasExited) p.Kill(); } catch (InvalidOperationException) { } }
            PairsThere(); DesksThere(); WalkThere();
        }
        static void BandSteps(IntPtr h, Action<string> say, Func<string, string> wait)
        {
            foreach (var s in new[] { "5 ч", "10 с", "3 hrs left", "1 HR", "20 мс", "5 ч.", "10 seconds left", "5 минут", "2 нед.", "3 мес." })
                Check(TaskBand.Number(s) == null, "a duration became an unread count: " + s);
            Check(TaskBand.Number("5 сообщений") == "5" && TaskBand.Number("3 chats") == "3", "a count was mistaken for a duration");
            foreach (var s in new[] { "10 unread notifications|10", "1 Unread Notification|1", "Непрочитанных: 5|5", "Mail (12)|12", "99+|99+", "7|7", "3 messages|3", "1 новое письмо|1", "12345 новых сообщений|999+", "0 unread|", "Не беспокоить|", "10 minutes left|", "10 минут|", "2 из 5|", "Until 18:00|", "50%|", "Room 5|", "|" }) { var a = s.Split('|'); Check((TaskBand.Number(a[0]) ?? "") == a[1], "a number in words: " + a[0] + " gave " + TaskBand.Number(a[0])); }
            // Telegram: a grey number is about muted chats alone, and a red one may have them in it too.
            string told; var one = new[] { h }; const string tg = @"C:\Telegram Desktop\Telegram.exe";
            MarkPicture(h, "telegram-title", tg, "142"); say("loud"); Check(TaskBand.Mark(tg, one, out told) != null && told == "", "red number of Telegram: " + told);
            say("pale"); Check(TaskBand.Mark(tg, one, out told) == null && told == null, "muted chats of Telegram are counted"); MarkPicture(h, "telegram-muted", tg, "168");
            Check(TaskBand.Mark(@"C:\Mail\mail.exe", one, out told) != null && told == "168", "a grey number of another program is lost");
            say("loud"); Check(TaskBand.Mark(tg, one, out told) != null && told == "", "a number with muted chats in it: " + told); MarkPicture(h, "telegram-dot", tg, "169");
            var chosen = typeof(TelegramModule).GetProperty("Chosen", Hidden); var count = typeof(DockModule).GetMethod("CountOf", Hidden); var mark0 = typeof(DockModule).GetMethod("MarkOf", Hidden); var item = typeof(DockModule).GetNestedType("Item", BindingFlags.NonPublic); object entry = Activator.CreateInstance(item, true);
            Action<string, object> put = (f, v) => item.GetField(f).SetValue(entry, v); put("Exe", tg); put("Count", "142"); put("Wins", new List<DockWin> { new DockWin { Handle = h } }); Check(count.Invoke(null, new[] { entry }) == null, "the title of Telegram is believed");
            try
            {
                foreach (var s in new[] { "6|6", "0|", "-1|", "140|99+" })
                {
                    var a = s.Split('|'); chosen.SetValue(null, int.Parse(a[0]), null); Check(((string)count.Invoke(null, new[] { entry }) ?? "") == a[1] && mark0.Invoke(null, new object[] { entry, null }) == null, "the Dock and the island differ at " + a[0]);
                    if (a[0] == "6") MarkPicture(h, "telegram-chosen", tg, "142"); if (a[0] == "0") MarkPicture(h, "telegram-none", tg, "142");
                }
                chosen.SetValue(null, 6, null); put("Exe", @"C:\Mail\mail.exe"); Check((string)count.Invoke(null, new[] { entry }) == "142", "another program took the number of Telegram");
            }
            finally { chosen.SetValue(null, TelegramModule.Unsaid, null); }
            say("bare"); Check(TaskBand.Mark(tg, one, out told) == null && told == null, "all are read");
            say("count"); Check(TaskBand.CountOf(h) == "10", "the number of a program: " + TaskBand.CountOf(h)); MarkPicture(h, "count"); say("silent"); Check(TaskBand.CountOf(h) == null && TaskBand.MarkOf(h) != null, "a number without words"); MarkPicture(h, "small"); say("count"); say("bare"); Check(TaskBand.CountOf(h) == null && TaskBand.MarkOf(h) == null, "the number stays");
            say("mark"); Check(TaskBand.CountOf(h) == null, "a state became a number"); var mark = TaskBand.MarkOf(h); Check(mark != null && mark.PixelWidth >= 16, "no picture on the icon"); say("add");
            var l = TaskBand.ButtonsOf(h); Check(l != null && l.Count == 4 && l[1].Tip == "Пауза" && l[1].Icon != null && l[1].Plain && l[0].Off && l[2].Closes && l[3].Hidden && !l[3].Plain, "buttons of a player");
            say("play"); var m = TaskBand.ButtonsOf(h); Check(m.Count == 4 && m[1].Tip == "Играть" && m[1].Icon != l[1].Icon && m[0].Off && l[1].Tip == "Пауза", "a change of one button"); say("show"); Check(!TaskBand.ButtonsOf(h)[3].Hidden, "a hidden one does not come");
            say("list"); var i4 = TaskBand.ButtonsOf(h)[3].Icon; Check(i4 != null && i4.PixelWidth == 16 && i4 != l[3].Icon, "picture from a list");
            // nothing is left behind
            IntPtr me = new IntPtr(-1); int h0, h1; say("round"); GC.Collect(); GC.WaitForPendingFinalizers(); GetProcessHandleCount(me, out h0); int u0 = GetGuiResources(me, 1), a0 = Atoms();
            for (int n = 0; n < 4; n++) say("round"); GC.Collect(); GC.WaitForPendingFinalizers(); GetProcessHandleCount(me, out h1); int u1 = GetGuiResources(me, 1), a1 = Atoms(); Console.WriteLine("  200 changes: {0} handles, {1} objects, {2} atoms more", h1 - h0, u1 - u0, a1 - a0); Check(h1 - h0 < 40 && u1 - u0 < 40 && a1 - a0 < 40, "something is left behind"); Check(TaskBand.MarkOf(h) == null, "the picture stays");
            say("mark"); Check(TaskBand.MarkOf(h) != null, "the picture of the program was destroyed");

            // below the picture of the window, and a press
            foreach (string palette in new[] { "dark", "light" })
            {
                Theme.Set(palette); var mon = MonitorInfo.All()[0]; var peek = new DockPeek(delegate { }) { Pressed_ = TaskBand.Press }; var win = new DockWin { Handle = h, Title = "Плеер" }; var icon = Icons.Get(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"), 144);
                try
                {
                    peek.Open(new List<DockWin> { win }, icon, mon, 600, 700); ToastPump(200); Snapshot(peek.View, "band-" + palette, 2); var tile = (Border)((Canvas)((Border)peek.View).Child).Children[0]; var row = ((Grid)tile.Child).Children.OfType<StackPanel>().Single(); Check(row.Children.Count == 4, "buttons shown: " + row.Children.Count);
                    Action<int> press = n => ((Border)row.Children[n]).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseUpEvent }); press(0); press(1); string got = wait("pressed "); Check(got == "102", "the press: " + got);
                }
                finally { peek.Dispose(); }
            }
            MarkPicture(h, "mark");
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GlobalGetAtomNameW")] static extern uint AtomName(ushort a, System.Text.StringBuilder s, int n);
        static int Atoms() { int c = 0; var s = new System.Text.StringBuilder(64); for (int a = 0xC000; a <= 0xFFFF; a++) if (AtomName((ushort)a, s, 64) == 32) c++; return c; }
        static void MarkPicture(IntPtr h, string name, string exe = null, string title = null)
        {
            var d = new DockModule(); Set(d, "unitPx", 1.0); var row = new DrawingVisual(); var item = typeof(DockModule).GetNestedType("Item", BindingFlags.NonPublic); var icon = Icons.Get(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"), 144);
            using (var dc = row.RenderOpen()) for (int n = 0; n < 3; n++)
            {
                object i = Activator.CreateInstance(item, true); Action<string, object> set = (f, v) => item.GetField(f).SetValue(i, v); set("Kind", Enum.Parse(item.GetField("Kind").FieldType, "App")); set("Rest", icon); set("Big", icon); set("Wins", new List<DockWin> { new DockWin { Handle = h } }); if (n == 2) set("Aumid", "Chrome.UserData.Profile2"); if (exe != null) { set("Exe", exe); set("Count", title); }
                typeof(DockModule).GetMethod("DrawIcon", Fields).Invoke(d, new object[] { dc, i, n == 2 ? 210.0 : 10.0 + 70 * n, 10.0, n == 1 ? 112.0 : 56.0, 1.0 });
            }
            var b = new RenderTargetBitmap(280, 130, 96, 96, PixelFormats.Pbgra32); b.Render(row); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b)); using (var f = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Perf).Assembly.Location), name + ".png"))) png.Save(f);
        }
        static void PairsThere()
        {
            Func<int, int, int, int, RECT> r = (x, y, w, hh) => new RECT { Left = x, Top = y, Right = x + w, Bottom = y + hh }; var work = r(0, 28, 2560, 1324);
            Check(Pairs.Beside(r(0, 28, 1280, 1324), r(1280, 28, 1280, 1324), work, 1) == 1 && Pairs.Beside(r(1700, 36, 850, 1300), r(8, 36, 1680, 1300), work, 1) == -1 && Pairs.Beside(r(0, 28, 2560, 660), r(0, 690, 2560, 660), work, 1) == 1, "side by side");
            Check(Pairs.Beside(r(0, 28, 1280, 1324), r(1000, 28, 1560, 1324), work, 1) == 0 && Pairs.Beside(r(0, 28, 600, 1324), r(600, 28, 600, 1324), work, 1) == 0 && Pairs.Beside(r(0, 28, 1280, 1324), r(1280, 300, 1280, 700), work, 1) == 0, "not a pair");

            var a = MonitorInfo.All()[0].Work; int half = (a.Right - a.Left) / 2; Func<string, int, Window> make = (title, x) => { var w = new Window { Title = title, ShowActivated = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = x == 0 ? Brushes.SteelBlue : Brushes.IndianRed }; w.Show(); Native.SetWindowPos(new WindowInteropHelper(w).Handle, IntPtr.Zero, a.Left + x, a.Top, half, a.Bottom - a.Top, 0x10); return w; };
            var one = make("Слева", 0); var two = make("Справа", half); IntPtr l = new WindowInteropHelper(one).Handle, right = new WindowInteropHelper(two).Handle; var source = Pairs.Source; bool covered = false; Pairs.Source = n => new Dictionary<IntPtr, List<IntPtr>> { { Native.MonitorFromWindow(l, 2), covered ? new List<IntPtr> { new IntPtr(1), l } : new List<IntPtr> { right, l } } };
            try
            {
                ToastPump(300); Pairs.Look(); var p = Pairs.Of(l); Check(p != null && p.A == l && p.B == right && Pairs.Of(right) == p, "no pair"); covered = true; Pairs.Look(); Native.ShowWindow(l, Native.SW_MINIMIZE); ToastPump(300); Pairs.Look(); Pairs.Look(); Check(Pairs.Of(l) == p, "forgotten when covered or minimised");
                Theme.Set("dark"); IntPtr took = IntPtr.Zero; var peek = new DockPeek(delegate { }) { Both = (x, h) => took = x.Other(h) };
                try
                {
                    peek.Open(new List<DockWin> { new DockWin { Handle = l, Title = "Слева" } }, Icons.Get(System.IO.Path.Combine(Environment.SystemDirectory, "notepad.exe"), 144), MonitorInfo.All()[0], 600, 700); ToastPump(300); Check(peek.Count == 2, "no common picture"); Snapshot(peek.View, "pair", 2);
                    var tile = (Border)((Canvas)((Border)peek.View).Child).Children[1]; tile.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.MouseLeftButtonUpEvent }); Check(took == right, "a click on both");
                }
                finally { peek.Dispose(); }
                var d = new DockModule(); typeof(DockModule).GetMethod("ChoosePair", Fields).Invoke(d, new object[] { p, l }); ToastPump(900); Check(!Native.IsIconic(l) && !Native.IsIconic(right), "one of the two did not come"); Pairs.Look(); Pairs.Look(); Check(Pairs.Of(l) == p, "forgotten when it came back");
                two.WindowState = WindowState.Maximized; ToastPump(300); Pairs.Look(); Pairs.Look(); Check(Pairs.Of(l) == p, "forgotten when enlarged"); Pairs.Settle(p); ToastPump(400); RECT now; Pairs.Shown(right, out now); Check(Math.Abs(now.Left - p.AtB.Left) < 3 && Math.Abs(now.Right - p.AtB.Right) < 3, "not back at its place: " + now.Left + " instead of " + p.AtB.Left);
                Native.SetWindowPos(right, IntPtr.Zero, a.Left + 100, a.Top + 100, 500, 400, 0x10); ToastPump(100); Pairs.Look(); Check(Pairs.Of(l) == p, "forgotten at once"); Pairs.Look(); Check(Pairs.Of(l) == null, "remembered after it was moved"); Console.WriteLine("  a pair of windows is found, brought back and forgotten");
            }
            finally { Pairs.Source = source; one.Close(); two.Close(); Pairs.Stop(); }
        }
        // The strip of the desktops: names and order. The real ones are not touched.
        static void DesksThere()
        {
            var ready = typeof(Spaces).GetField("ready", Hidden); object was = ready.GetValue(null); var rename = Spaces.Rename; var place = Spaces.Place; string told = null; Spaces.Rename = (id, s, done) => told = id.ToString().Substring(0, 1) + ":" + s; Spaces.Place = (id, n, done) => told = id.ToString().Substring(0, 1) + ">" + n;
            var ids = "123".Select(c => new Guid(new string(c, 8) + "-0000-0000-0000-000000000000")).ToList(); var m = new MissionModule(); var mon = MonitorInfo.All()[0]; MissionStage stage = null;
            try
            {
                ready.SetValue(null, true); stage = new MissionStage(m, mon); ((IList)Get(m, "Stages")).Add(stage); var strip = stage.Strip = new MissionStrip(stage, mon.Bounds.Top + 28); strip.Set(ids, ids[1]); Set(m, "ids", ids); Set(m, "desk", ids[1]); Set(m, "spaces", true); Action<string, object[]> call = (n, a) => typeof(MissionModule).GetMethod(n, Fields).Invoke(m, a);
                var r = strip.Place(0); var name = new POINT { X = mon.Bounds.Left + (int)(r.X + r.Width / 2), Y = mon.Bounds.Top + (int)(r.Bottom + 12 * mon.Scale) }; Check(strip.Hit(name).Part == SpacePart.Name && strip.Hit(name).N == 0, "the name is not hit"); name.Y -= (int)(40 * mon.Scale); Check(strip.Hit(name).Part == SpacePart.Desk, "the picture is not hit");
                call("Name", new object[] { 0 }); Check(m.Typing && strip.Naming == 0 && strip.Fresh, "no typing"); Action<string> pic = n => { var v = new DrawingVisual(); using (var dc = v.RenderOpen()) { dc.DrawRectangle(Brushes.DimGray, null, new Rect(0, 0, mon.Bounds.Width, 200)); strip.Draw(dc); } var b = new RenderTargetBitmap(mon.Bounds.Width, 200, 96, 96, PixelFormats.Pbgra32); b.Render(v); var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(new CroppedBitmap(b, new Int32Rect(mon.Bounds.Width / 2 - 350, 20, 700, 170)))); using (var f = System.IO.File.Create(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Perf).Assembly.Location), n + ".png"))) png.Save(f); };
                pic("desks-fresh"); foreach (char c in "Работы\bа\u0001") m.Type(c); pic("desks-typed"); call("EndName", new object[] { true }); Check(told == "1:Работа" && !m.Typing, "name: " + told); told = null; call("Name", new object[] { 1 }); m.Type('x'); call("EndName", new object[] { false }); Check(told == null, "Esc keeps the name"); call("Name", new object[] { 1 }); call("EndName", new object[] { true }); Check(told == null, "nothing was typed"); call("Name", new object[] { 2 }); m.Type('\b'); call("EndName", new object[] { true }); Check(told == "3:", "the number does not come back: " + told);
                foreach (var t in new[] { new { From = 0, To = 2, Want = "1>2" }, new { From = 2, To = 0, Want = "3>0" }, new { From = 1, To = 1, Want = (string)null } })
                {
                    told = null; var a = strip.Place(t.From); var z = strip.Place(t.To); Set(m, "grip", new POINT { X = mon.Bounds.Left + (int)(a.X + 20), Y = mon.Bounds.Top + (int)(a.Y + 20) }); Set(m, "picked", new SpaceHit { Part = SpacePart.Desk, N = t.From });
                    call("Carry", new object[] { new POINT { X = mon.Bounds.Left + (int)(t.To > t.From ? z.Right - 5 : z.X + 5), Y = mon.Bounds.Top + (int)(z.Y + 20) } }); if (t.From == 0) pic("desks-carry"); call("EndCarry", new object[] { true }); Check(told == t.Want, "order: " + told + " instead of " + t.Want);
                }
                Console.WriteLine("  names and order of the desktops");
            }
            finally { ready.SetValue(null, was); Spaces.Rename = rename; Spaces.Place = place; if (stage != null) stage.Dispose(); }
        }
        static void WalkThere()
        {
            var starts = typeof(DockModule).GetMethod("StartsWalk", Hidden); Func<int, bool, bool, bool, bool, bool> t = (vk, win, shift, ctrl, alt) => (bool)starts.Invoke(null, new object[] { vk, win, shift, ctrl, alt });
            Check(t(0x54, true, false, false, false) && !t(0x54, true, true, false, false) && !t(0x54, true, false, true, false) && !t(0x54, true, false, false, true) && !t(0x54, false, false, false, false) && !t(0x53, true, false, false, false), "Win+T alone; Win+Shift+T stays with Windows");
            // Enter is still held when the walk has ended; much later it is a new press.
            var heldKeys = (HashSet<int>)typeof(DockModule).GetField("walkDown", Hidden).GetValue(null); var pressed = typeof(DockModule).GetField("walkKey", Hidden); Func<bool, bool> press = down => (bool)typeof(DockModule).GetMethod("WalkKey", Hidden).Invoke(null, new object[] { 0x0D, down });
            heldKeys.Add(0x0D); pressed.SetValue(null, Environment.TickCount - 500); Check(press(true) && press(true) && press(false) && !press(false), "the rest of a held key"); heldKeys.Add(0x0D); pressed.SetValue(null, Environment.TickCount - 5000); Check(!press(true) && !press(false), "a missed release");
            var d = new DockModule(); Set(d, "mon", MonitorInfo.All()[0]); var apps = (IList)Get(d, "apps"); for (int n = 0; n < 3; n++) apps.Add(typeof(DockModule).GetMethod("NewItem", Fields).Invoke(d, new object[] { new DockPin { Name = "P" + n } })); typeof(DockModule).GetMethod("Relayout", Fields).Invoke(d, null);
            Set(d, "visible", true); Set(d, "called", true); Set(d, "callTimer", new DispatcherTimer()); var on = typeof(DockModule).GetField("walking", Hidden); Action<int, char> go = (s, w) => { on.SetValue(null, w != 'x'); d.Walk(s, w, false); }; Func<object> at = () => Get(d, "walk"); var cells = ((IEnumerable)Get(d, "cells")).Cast<object>().Where(c => Get(c, "Kind").ToString() != "Sep").ToList();
            go(1, ' '); Check(at() == apps[0], "the first program"); go(1, ' '); Check(at() == apps[1], "to the right"); go(-1, ' '); go(-1, ' '); Check(at() == cells[cells.IndexOf(apps[0]) - 1], "to the left"); go(0, 'e'); Check(at() == cells.Last(), "the last one"); go(1, ' '); Check(at() == cells[0], "around"); go(0, 'h'); go(-1, ' '); Check(at() == cells.Last(), "around to the left"); go(0, 'x'); Check(at() == null && !(bool)on.GetValue(null), "the end");
            int ran = 0; var m = new DockMenu(new List<DockMenu.Entry> { new DockMenu.Entry("Заголовок", null) { Head = true }, new DockMenu.Entry("Первое", delegate { ran = 1; }), null, new DockMenu.Entry("Серое", null) { Enabled = false }, new DockMenu.Entry("Второе", delegate { ran = 2; }) }, IntPtr.Zero, 400, 600, MonitorInfo.All()[0], delegate { });
            m.Move(1); m.Move(1); Snapshot((FrameworkElement)((Window)Get(m, "w")).Content, "menu-keys", 2); m.Move(1); m.Move(-1); m.Run(); Check(ran == 2, "chosen with the keys: " + ran); Console.WriteLine("  the Dock without the mouse");
        }
    }
}
#endif
