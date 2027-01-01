#if CURRENT
// Several toasts at once, from the window of Windows to the cards. The window is a stand-in with the same UI Automation structure,
// and everything runs on a desktop of its own, so nothing of it is seen and no real notification is read.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, int flags, uint access, IntPtr security);
        [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr h);
        [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int n);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out int code);
        [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, int code);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcess(string app, System.Text.StringBuilder line, IntPtr a, IntPtr b, bool inherit, uint flags, IntPtr env, string dir, ref DeskStart start, out DeskProcess made);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct DeskStart { public int Size; public string Reserved, Desktop, Title; public int X, Y, W, H, CharsX, CharsY, Fill, Flags; public short Show, Extra; public IntPtr More, In, Out, Error; }
        struct DeskProcess { public IntPtr Process, Thread; public int Id, ThreadId; }
        static bool ToastFailed;

        class FakeToast : StackPanel
        {
            class Peer : FrameworkElementAutomationPeer
            {
                public Peer(FakeToast o) : base(o) { }
                protected override string GetClassNameCore() { return "FlexibleToastView"; }
                protected override string GetNameCore() { var t = (FakeToast)Owner; return t.title.Text + " " + t.body.Text; }
            }
            readonly TextBlock title = new TextBlock(), body = new TextBlock(); public int Dismissed;
            public FakeToast(string kind, string name, bool special = false)
            {
                AutomationProperties.SetAutomationId(this, kind); var sender = new TextBlock { Text = "Test" };
                foreach (var p in new[] { new { E = sender, Id = "SenderName" }, new { E = title, Id = "Title" }, new { E = body, Id = "MessageText" } }) { AutomationProperties.SetAutomationId(p.E, p.Id); Children.Add(p.E); }
                var b = new Button { Content = "x" }; AutomationProperties.SetAutomationId(b, "DismissButton"); b.Click += delegate { Dismissed++; }; Children.Add(b);
                if (special) Children.Add(new ProgressBar { Height = 10 }); Text(name);
            }
            public void Text(string s) { title.Text = s; body.Text = "Text of " + s; }
            protected override AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        }
        class NoNotes : NotesSystem { public override NotesAnswer Read(List<Note> known) { return new NotesAnswer { Allowed = true }; } }

        // The places of the cards, while the test runs on its own thread and desktop.
        static void ToastChecks()
        {
            foreach (var c in new[] { new { Have = new double[0], At = 0.0 }, new { Have = new double[] { 0, 200 }, At = 210.0 }, new { Have = new double[] { 210, 100 }, At = 0.0 }, new { Have = new double[] { 60, 100 }, At = 170.0 }, new { Have = new double[] { 0, 100, 110, 100 }, At = 220.0 }, new { Have = new double[] { 0, 950 }, At = 900.0 } })
                Check(BannerWindow.Free(Enumerable.Range(0, c.Have.Length / 2).Select(i => new KeyValuePair<double, double>(c.Have[i * 2], c.Have[i * 2 + 1])), 100, 1000) == c.At, "place of a card, expected " + c.At);
            BannerRow.Gone(); Check(BannerRow.Next("reminder", false, true) && !BannerRow.Many, "first card"); // a reminder alone is no row

            var reader = new ToastReader(); var wake = ((AutoResetEvent)Get(reader, "wake")).SafeWaitHandle;
            reader.Stop(); reader.Hush("closed"); reader.Look(IntPtr.Zero); reader.Stop();
            Check(wake.IsClosed && ((System.Collections.Concurrent.ConcurrentQueue<Action>)Get(reader, "jobs")).IsEmpty, "stopped reader still holds a handle or a job");
            There("toasts-there");
        }
        // This program once more, on a desktop that nobody sees.
        static void There(string mode)
        {
            IntPtr desk = CreateDesktop("MacShellToastTest", IntPtr.Zero, IntPtr.Zero, 0, 0x10000000, IntPtr.Zero); Check(desk != IntPtr.Zero, "no test desktop, error " + Marshal.GetLastWin32Error());
            try
            {
                // Only a process that starts there has all its threads there.
                var s = new DeskStart { Desktop = "MacShellToastTest", Flags = 0x100, In = GetStdHandle(-10), Out = GetStdHandle(-11), Error = GetStdHandle(-12) }; s.Size = Marshal.SizeOf(s); DeskProcess p; string exe = Assembly.GetExecutingAssembly().Location;
                Check(CreateProcess(exe, new System.Text.StringBuilder("\"" + exe + "\" " + mode), IntPtr.Zero, IntPtr.Zero, true, 0, IntPtr.Zero, null, ref s, out p), "no test process");
                int code = -1; if (WaitForSingleObject(p.Process, 90000) == 0) GetExitCodeProcess(p.Process, out code); else TerminateProcess(p.Process, 1); CloseHandle(p.Thread); CloseHandle(p.Process); Check(code == 0, mode + " failed");
            }
            finally { CloseDesktop(desk); }
        }
        static void ToastRun()
        {
            NotesModule.Source = new NoNotes(); var host = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "toasts-host") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true });
            Func<string, string> ask = s => { host.StandardInput.WriteLine(s); return host.StandardOutput.ReadLine(); }; host.StandardOutput.ReadLine(); // the version
            var about = ask("window").Split('|'); string cls = about[0]; var h = new IntPtr(long.Parse(about[1])); Action<string, string> put = (what, name) => ask("put " + what + " " + name); Action<string> take = what => ask("take " + what); Func<string, int> dismissed = what => int.Parse(ask("dismissed " + what));

            NotesToasts.TestClass = cls; NotesToasts.TestTitle = "MacShell toast test"; var ui = Dispatcher.CurrentDispatcher; BannerStack stack = null; int natives = 0; NotesToasts toasts = null;
            toasts = new NotesToasts(l => ui.BeginInvoke(new Action(delegate { try { stack.Show(l); } catch (Exception e) { Console.Error.WriteLine(e); ToastFailed = true; } })), () => ui.BeginInvoke(new Action(delegate { stack.Gone(); })), () => ui.BeginInvoke(new Action(delegate { natives++; stack.Out(); })));
            string listed = null;
            stack = new BannerStack(toasts, t => listed == t.Title);
            var cards = (List<BannerWindow>)typeof(BannerStack).GetField("cards", Fields).GetValue(stack);
            Func<BannerWindow, string> text = c => { var x = typeof(BannerWindow).GetField("now", Fields).GetValue(c) as Toast; return x == null ? "" : x.Title; };
            Func<BannerWindow, bool> shown = c => c.IsOpen && !(bool)typeof(BannerWindow).GetField("hidden", Fields).GetValue(c);
            Func<string> open = () => string.Join(",", cards.Where(shown).Select(text).OrderBy(x => x));
            Func<BannerWindow, RECT> place = c => { RECT r; Native.GetWindowRect(((SpotPlate)typeof(BannerWindow).GetField("plate", Fields).GetValue(c)).Handle, out r); return r; };
            Func<string, BannerWindow> card = n => cards.First(c => shown(c) && text(c) == n);
            Func<bool> away = () => { RECT r; Native.GetWindowRect(h, out r); return r.Left > MonitorInfo.All().Max(m => m.Bounds.Right); };
            Action<string, Func<bool>, int> wait = (what, ok, ms) => { var w = Stopwatch.StartNew(); while (!ok()) { if (w.ElapsedMilliseconds > ms) throw new Exception(what + ": cards [" + open() + "], native " + natives + ", last " + ToastReader.LastWhy); ToastPump(20); } Check(!ToastFailed, "cards failed"); Console.WriteLine("  {0}: {1} ms", what, w.ElapsedMilliseconds); };
            Action<string> press = n => { var b = (MenuBarModule.FlatButton)typeof(BannerWindow).GetField("cross", Fields).GetValue(card(n)); b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); };
            try
            {
                ToastPump(300);
                put("reminder", "Reminder"); wait("reminder", () => open() == "Reminder" && away(), 3000); ToastPump(1200); var first = place(card("Reminder"));
                put("message", "First"); wait("message beside it", () => open() == "First,Reminder" && away(), 3000); ToastPump(1200);
                var a = place(card("Reminder")); var b2 = place(card("First")); Check(a.Top == first.Top && a.Left == first.Left, "the reminder moved"); Check(b2.Top >= a.Bottom && b2.Left == a.Left, "the cards overlap"); Check(natives == 0 && away(), "Windows showed a toast");
                put("message", "Second"); wait("next message in the same place", () => open() == "Reminder,Second" && away(), 3000);
                press("Second"); wait("its cross", () => dismissed("message") == 1 && open() == "Reminder", 4000); Check(dismissed("reminder") == 0, "the wrong toast was closed"); ToastPump(1200); Check(open() == "Reminder" && natives == 0, "a closed card came back");
                take("message"); ToastPump(800); put("message", "Third"); wait("a later message", () => open() == "Reminder,Third", 3000);
                take("message"); wait("it goes, the reminder stays", () => open() == "Reminder", 5000); ToastPump(1200); Check(open() == "Reminder" && away() && natives == 0, "the reminder went too");
                put("special", "Special"); wait("one that needs Windows", () => natives > 0 && open() == "" && !away(), 3000); ToastPump(1200); Check(open() == "" && !away(), "shown twice");
                take("special"); wait("after it the card again", () => open() == "Reminder" && away(), 3000);
                ((Dispatcher)typeof(NotesToasts).GetField("d", Fields).GetValue(toasts)).Invoke(delegate { typeof(NotesToasts).GetMethod("Windows_", Fields).Invoke(toasts, new object[] { null }); });
                wait("a passing failure", () => open() == "" && !away(), 1000); ToastPump(1200); Check(!away(), "back without a change"); put("message", "Later"); wait("then both as cards", () => open() == "Later,Reminder" && away(), 3000); take("message"); wait("one left", () => open() == "Reminder" && away(), 5000);
                int before = natives; ((DispatcherTimer)typeof(BannerStack).GetField("hold", Fields).GetValue(stack)).Interval = TimeSpan.FromSeconds(2);
                put("message", "Fourth"); wait("both", () => open() == "Fourth,Reminder", 3000);
                typeof(BannerWindow).GetMethod("HideAll", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null); wait("hide all", () => open() == "", 1000); take("message"); ToastPump(900); Check(open() == "", "came back at once"); wait("the reminder returns as a card", () => open() == "Reminder" && away(), 4000); Check(natives == before, "it returned as that of Windows");
                ((DispatcherTimer)typeof(BannerStack).GetField("hold", Fields).GetValue(stack)).Interval = TimeSpan.FromSeconds(30);
                press("Reminder"); wait("cross of the reminder", () => dismissed("reminder") == 1 && open() == "", 4000); take("all"); ToastPump(5500); // the hidden row ends with a pause of five seconds
                bool centre = true; NotesModule.OpenForTests = () => centre; listed = "Listed"; put("reminder", "Call"); put("message", "Listed"); wait("in the open centre only what waits for an answer", () => open() == "Call" && away(), 3000); ToastPump(1200); Check(open() == "Call" && away() && natives == before, "a card beside the open centre");
                centre = false; listed = null; ToastPump(600); Check(open() == "Call", "a listed message came up after the centre was closed"); take("message"); ToastPump(700); put("message", "Next"); wait("after the centre", () => open() == "Call,Next", 3000);
                centre = true; stack.Hush(); ToastPump(500); Check(open() == "Call,Next", "opening the calendar hid a message before the list was shown");
                put("message", "Unseen"); wait("new message during editing or without access", () => open() == "Call,Unseen", 3000);
                listed = "Unseen"; stack.Hush(); wait("the centre shows the message", () => open() == "Call", 1500); ToastPump(1000); Check(open() == "Call" && natives == before, "hushed card came back");
                centre = false; take("all"); wait("nothing left", () => open() == "", 5000); NotesModule.OpenForTests = null; ToastPump(5500);
                put("message", "Alone"); wait("one alone", () => open() == "Alone" && away(), 3000); Check(Math.Abs(place(card("Alone")).Top - first.Top) < 2, "not in the first place");
                // A toast that stays up for hours is read again and again: nothing may be left behind by that.
                long left = Task.Run(delegate
                {
                    var reader = new ToastReader(); var step = typeof(ToastReader).GetMethod("Step", Fields); Func<long> mine = delegate { for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); } using (var self = Process.GetCurrentProcess()) return self.PrivateMemorySize64; };
                    try { for (int i = 0; i < 100; i++) step.Invoke(reader, new object[] { h }); long had = mine(); for (int i = 0; i < 1000; i++) step.Invoke(reader, new object[] { h }); return mine() - had; } finally { reader.Stop(); }
                }).Result; Console.WriteLine("a thousand readings leave " + left / 1024 + " KB"); Check(left < 2500000, "reading toasts leaves memory behind");
                take("all"); wait("all gone", () => open() == "", 5000); Check(natives == before, "Windows showed a toast at the end");
            }
            finally { NotesModule.OpenForTests = null; toasts.Stop(); stack.Dispose(); NotesToasts.TestClass = NotesToasts.TestTitle = null; NotesModule.Source = new NotesSystem(); BannerRow.Gone(); host.StandardInput.Close(); if (!host.WaitForExit(3000)) host.Kill(); }
        }
        // The stand-in for the window of Windows, in a process of its own as the real one: takes orders line by line.
        static void ToastHost()
        {
            var list = new StackPanel(); var host = new Window { Title = "MacShell toast test", WindowStyle = WindowStyle.None, ShowActivated = false, ShowInTaskbar = false, Width = 396, SizeToContent = SizeToContent.Height, Left = 800, Top = 700, Content = list }; var h = new WindowInteropHelper(host).EnsureHandle();
            var all = new Dictionary<string, FakeToast> { { "special", new FakeToast("NormalToastView", "", true) }, { "message", new FakeToast("NormalToastView", "") }, { "reminder", new FakeToast("PriorityToastView", "") }, { "reply", new FakeToast("NormalToastView", "") } }; var answer = new Button { Content = "r" }; AutomationProperties.SetAutomationId(answer, "BuddyButton"); all["reply"].Children.Add(answer); var ui = Dispatcher.CurrentDispatcher;
            var attribution = new TextBlock { Text = "через Chat" }; AutomationProperties.SetAutomationId(attribution, "AttributionText"); all["reply"].Children.Add(attribution);
            var typed = new FakeToast("NormalToastView", ""); var field = new TextBox { Height = 30 }; var go = new Button { Content = "s" }; AutomationProperties.SetAutomationId(go, "BuddyButton"); typed.Children.Add(field); typed.Children.Add(go); all["typed"] = typed; string got = ""; go.Click += delegate { got = field.Text; list.Children.Remove(typed); host.Hide(); };
            Func<string, string> run = line =>
            {
                var w = line.Split(' '); if (w[0] == "window") return Native.Class(h) + "|" + h.ToInt64(); if (w[0] == "dismissed") return all[w[1]].Dismissed.ToString(); if (w[0] == "text") { field.Text = w[1]; field.CaretIndex = int.Parse(w[2]); return "ok"; } if (w[0] == "got") return got; if (w[0] == "caret") return field.CaretIndex + " " + field.Text;
                if (w[0] == "put") { var t = all[w[1]]; t.Text(w[2]); if (!list.Children.Contains(t)) list.Children.Insert(w[1] == "reminder" ? list.Children.Count : 0, t); } else if (w[1] == "all") list.Children.Clear(); else list.Children.Remove(all[w[1]]);
                list.UpdateLayout(); if (list.Children.Count > 0) host.Show(); else host.Hide(); return "ok";
            };
            new Thread(delegate () { string line; while ((line = Console.In.ReadLine()) != null) Console.WriteLine(ui.Invoke(run, line)); ui.InvokeShutdown(); }) { IsBackground = true }.Start(); Dispatcher.Run();
        }
        static void ToastPump(int ms) { var f = new DispatcherFrame(); var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) }; t.Tick += delegate { t.Stop(); f.Continue = false; }; t.Start(); Dispatcher.PushFrame(f); }
    }
}
#endif
