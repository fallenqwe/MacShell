// Notifications as on a Mac. Two independent parts:
//   NotesToasts moves the toasts of Windows, as they are, to the upper right corner;
//   NotesWindow is the notification centre with the calendar, opened by the clock.
// The text of notifications is private: it stays in the memory of this process and never gets into the log, not even in an error.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Windows.Foundation;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using Size = System.Windows.Size;

namespace MacShell
{
    public class NotesModule : IModule
    {
        static NotesModule current; internal static NotesSystem Source = new NotesSystem(); // tests replace it
        NotesWindow window; NotesToasts toasts; BannerStack banner; DispatcherTimer prewarm; bool stopped, mac; readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        // All toasts that are up, on the UI thread. Whatever goes wrong here, the toasts of Windows are shown.
        void Banner(List<Toast> l) { if (stopped) return; NotesMark.Look(); try { if (banner == null) banner = new BannerStack(toasts, t => window != null && window.Listed(t)); banner.Show(l); if (IsOpen) window.Refresh(); } catch (Exception e) { NotesSystem.Fail("banner window", e); NoBanner(); foreach (var t in l) toasts.Native(t); } }
        void Near() { if (banner == null) return; try { banner.Place(); } catch (Exception e) { NotesSystem.Fail("banner place", e); NoBanner(); } }
        void NoBanner() { var b = banner; banner = null; if (b != null) try { b.Dispose(); } catch (Exception e) { NotesSystem.Fail("banner stop", e); } }

        // ---------------------------------------------------------------- for the other modules, UI thread only
        internal static int Beside { get { return current == null || current.toasts == null ? 0 : current.toasts.Beside; } } // the width our panel takes at the right edge
        internal static Func<bool> OpenForTests;
        internal static bool Running { get { return current != null; } }
        public static bool IsOpen { get { return OpenForTests != null ? OpenForTests() : current != null && current.window != null && current.window.IsOpen; } }
        internal static bool HostedOn(MonitorInfo m) { return IsOpen && current.window.Hosted && current.window.Monitor.Device == m.Device; }
        internal static bool OwnsInput(IntPtr h) { return IsOpen && current.window.Hosted && (current.window.Handle == h || current.window.Plate == h); }
        public static void Toggle() { Toggle(null); }
        // m: the monitor whose clock was clicked; null: the one with the pointer.
        public static void Toggle(MonitorInfo m) { var c = current; if (c != null) c.Guard(delegate { c.ToggleNow(m); }); }
        // The card of an event, from its reminder.
        internal static void Show(CalEvent e) { var c = current; if (c != null) c.Guard(delegate { c.Make(); if (!c.window.IsOpen) c.ToggleNow(null); if (c.window != null && c.window.IsOpen) c.window.Event(e); }); }
        public static void Dismiss() { var m = current; if (m != null && m.window != null) m.Guard(delegate { m.window.Close(); }); }

        public void Start()
        {
            current = this; mac = Features.Active("icons"); toasts = new NotesToasts(l => ui.BeginInvoke(new Action(delegate { Banner(l); })), () => ui.BeginInvoke(new Action(delegate { BannerRow.Gone(); if (banner != null) banner.Gone(); })), () => ui.BeginInvoke(new Action(delegate { if (banner != null) banner.Out(); })));
            Shell.DisplaysChanged += OnDisplays; Shell.FullscreenChanged += OnFullscreen; Shell.ForegroundChanged += OnForeground; Shell.WindowsChanged += toasts.Check; Features.Changed += OnFeatures;
            CalendarService.Start(); NotesMark.Start();
            // Making the window and the first question to Windows take longer than the panel may need to appear.
            prewarm = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(2) }; prewarm.Tick += delegate { prewarm.Stop(); Guard(delegate { Make(); window.Warm(); }); }; prewarm.Start();
        }
        public void Stop()
        {
            if (stopped) return; stopped = true; if (current == this) current = null;
            prewarm.Stop(); Shell.DisplaysChanged -= OnDisplays; Shell.FullscreenChanged -= OnFullscreen; Shell.ForegroundChanged -= OnForeground; Shell.WindowsChanged -= toasts.Check; Features.Changed -= OnFeatures;
            Drop(); NotesMark.Stop(); CalendarService.Stop(); toasts.Stop(); NoBanner(); BannerRow.Gone(); ReplyBox.CloseCard();
        }
        void Guard(Action a) { try { a(); } catch (Exception e) { NotesSystem.Fail("panel", e); Drop(); } }
        void Drop() { var w = window; window = null; if (w != null) try { w.Dispose(); } catch (Exception e) { NotesSystem.Fail("stop", e); } }
        void Make() { if (window == null) window = new NotesWindow(delegate (int px) { toasts.Avoid(px); Near(); }) { Shown = Hush, Presented = Presented }; }
        void Hush(bool on) { NotesMark.Centre(on); try { BannerWindow.Hush(on); } catch (Exception e) { NotesSystem.Fail("banner hush", e); } }
        void Presented(List<Note> notes) { NotesMark.Presented(notes); try { if (banner != null) banner.Hush(); } catch (Exception e) { NotesSystem.Fail("banner list", e); } }
        void ToggleNow(MonitorInfo m)
        {
            Make(); if (window.IsOpen) { window.Close(); return; } if (window.JustClosed) return; // this very click has closed it
            if (MissionModule.IsOpen) MissionModule.Toggle();
            if (!StartModule.BarOn(m)) StartModule.Dismiss();
            SpotlightModule.Dismiss(); window.Open(m);
        }
        void OnDisplays() { Dismiss(); toasts.Check(); toasts.Again(); Near(); }
        void OnFullscreen() { if (IsOpen && !window.Hosted && Shell.IsFullscreen(window.Monitor)) Dismiss(); }
        void OnForeground() { if (IsOpen && window.Age > 500 && !NotesFocus.Ours) Dismiss(); } // closing the search or Launchpad gives the focus back a little later
        void OnFeatures() { if (mac != Features.Active("icons")) { mac = !mac; if (banner != null) banner.Forget(); } if (banner != null) banner.Themed(); if (window != null) window.Icons(); if (window != null && window.Light != Theme.Light) { Drop(); if (!prewarm.IsEnabled) prewarm.Start(); } }
    }

    // ==================================================================== toasts
    // ShellExperienceHost shows all toasts in one window at the lower right. Whenever Windows places that window, it is moved up.
    // Only that window is touched: the Win+N centre and the other panels of the same program have other titles.
    // On its own thread, so a busy interface does not leave a toast at the bottom for a moment.
    class NotesToasts
    {
        const string Class = "Windows.UI.Core.CoreWindow";
        static readonly string[] Titles = { "Новое уведомление", "New notification" }; // the two languages this Windows has
        internal static string TestClass, TestTitle;                // tests: a window of their own instead
        const int Gap = 10, Inside = 16;                            // distance to the bar and the edge; the empty rim that the window has around the toast
        readonly Thread thread; readonly TaskCompletionSource<bool> ready = new TaskCompletionSource<bool>(); volatile Dispatcher d; MacShell.Native.WinEventProc proc; readonly List<IntPtr> hooks = new List<IntPtr>();
        IntPtr host; bool scoped; volatile bool ended; int avoid, moves, since; DispatcherTimer later;
        internal static int Moved; // for the tests
        // Our banners are shown instead: the toasts wait beyond the right edge of the screens. Every list of toasts has a number, and it is
        // decided once for each, under the lock, who shows it: the banners (Claim, for each toast) or Windows, in our corner. All are in one
        // window, so it is one or the other for all of them. So none can come twice, and the clock makes sure that every one does come.
        public readonly ToastReader Reader = new ToastReader(); readonly object gate = new object(); int number, native; readonly HashSet<string> taken = new HashSet<string>(); List<Toast> up; HashSet<string> special; /* the places of those that need Windows; null: only something went wrong */ string brief; /* then: what was up; with the next change the banners get another chance */ bool seen; int height; DispatcherTimer limit, guard; readonly Action<List<Toast>> show; readonly Action gone, other;
        public int Beside { get { return avoid; } }
        // Any thread. The banner is ready; false: too late, Windows shows this one, or there is a newer list.
        public bool Claim(Toast t) { lock (gate) { if (t.Number != number || native == number) return false; taken.Add(t.Key); return true; } }
        public void Native(Toast t) { Post(delegate { if (!seen || up == null || !up.Any(i => i.Key == t.Key)) return; if (native == number && special != null) special.Add(t.View); else if (native == number) special = new HashSet<string> { t.View }; else Windows_(new[] { t.View }); }); }
        static string Views(List<Toast> l) { return l == null ? null : string.Join(" ", l.Select(t => t.View)); }
        public void Again() { Post(Place); }
        void Windows_(IEnumerable<string> views) { lock (gate) { native = number; taken.Clear(); } limit.Stop(); special = views == null ? null : new HashSet<string>(views); brief = Views(up); moves = 0; Place(); other(); }
        void Next() { lock (gate) { number++; taken.Clear(); } up = null; special = null; limit.Stop(); limit.Start(); }
        // What the reader has found; Hard: only Windows can show it.
        void Read(List<Toast> l)
        {
            if (ended || !seen) return; bool mine, theirs; List<string> kept; lock (gate) { theirs = native == number; mine = taken.Count > 0; kept = l.Select(t => t.Key).Where(taken.Contains).ToList(); }
            var hard = l.Where(t => t.Hard).Select(t => t.View).ToList();
            if (theirs)
            {
                if (special != null) special.UnionWith(hard); else if (hard.Count > 0) special = new HashSet<string>(hard); else if (brief == null) brief = Views(l);
                if (special == null ? brief == Views(l) : l.Any(t => special.Contains(t.View))) { up = l; return; } // the same toast with a changed text stays where it is
            }
            // The banner of one that was up before is still there: only the new ones run against the clock.
            if (mine || theirs) { Next(); lock (gate) taken.UnionWith(kept); Place(); }
            up = l; if (hard.Count > 0) { Windows_(hard); return; } foreach (var t in l) t.Number = number; show(l);
        }
        void Late()
        {
            limit.Stop(); if (up != null) lock (gate) if (up.All(t => taken.Contains(t.Key))) return;
            Log.Write("notes: no banner in time"); Windows_(null);
        }

        public NotesToasts(Action<List<Toast>> show, Action gone, Action other) { this.show = show; this.gone = gone; this.other = other; Reader.Found = t => Post(delegate { Read(t); }); Reader.Gone = delegate { Post(Place); }; thread = new Thread(Run) { IsBackground = true, Name = "Toasts", Priority = ThreadPriority.AboveNormal }; thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.Task.Wait(3000); }
        void Run()
        {
            try
            {
                d = Dispatcher.CurrentDispatcher; d.UnhandledException += delegate (object s, DispatcherUnhandledExceptionEventArgs e) { NotesSystem.Fail("toasts", e.Exception); e.Handled = true; };
                proc = OnEvent; later = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = TimeSpan.FromSeconds(1) }; later.Tick += delegate { later.Stop(); moves = 0; Place(); };
                limit = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = TimeSpan.FromMilliseconds(900) }; limit.Tick += delegate { Late(); };
                guard = new DispatcherTimer(DispatcherPriority.Normal, d) { Interval = TimeSpan.FromMilliseconds(500) }; guard.Tick += delegate { if (Reader.Stuck && native != number) { Log.Write("notes: the reader hangs"); Next(); Windows_(null); } };
                ready.TrySetResult(true); if (ended) return; Look(); Dispatcher.Run();
            }
            catch (Exception e) { NotesSystem.Fail("toasts", e); }
            finally { ready.TrySetResult(true); Unhook(); if (d != null && !d.HasShutdownStarted) d.InvokeShutdown(); }
        }
        void Post(Action a) { if (d != null && !d.HasShutdownStarted) d.BeginInvoke(DispatcherPriority.Send, a); }

        // Called when windows have come or gone: ShellExperienceHost may have started again.
        public void Check() { if (!MacShell.Native.IsWindow(host)) Post(Look); }
        // px: the width at the right edge that our panel takes; a toast then stands beside it.
        public void Avoid(int px) { Post(delegate { avoid = px; Place(); }); }

        void Look()
        {
            if (ended || (host != IntPtr.Zero && MacShell.Native.IsWindow(host))) return;
            if (seen) End(); host = Titles.Select(t => MacShell.Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, TestClass ?? Class, TestTitle ?? t)).FirstOrDefault(h => h != IntPtr.Zero);
            // Events of that one process only. While there is none, new windows of all programs are looked at, which is rare.
            uint pid = 0; if (host != IntPtr.Zero) MacShell.Native.GetWindowThreadProcessId(host, out pid); if (hooks.Count > 0 && !scoped && pid == 0) return;
            Unhook(); scoped = pid != 0;
            if (scoped) Hook(0x8001, 0x8018, pid); else { Hook(0x8000, 0x8002, 0); Hook(0x800C, 0x800C, 0); Hook(0x8018, 0x8018, 0); } // create, show, title, uncloak; a window can get its title later
            Place();
        }
        void Hook(uint a, uint b, uint pid) { IntPtr h = MacShell.Native.SetWinEventHook(a, b, IntPtr.Zero, proc, pid, 0, 0); if (h != IntPtr.Zero) hooks.Add(h); }
        void Unhook() { foreach (var h in hooks) MacShell.Native.UnhookWinEvent(h); hooks.Clear(); }
        void OnEvent(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (obj != 0 || child != 0 || h == IntPtr.Zero || ended) return;
            if (h == host) { if (ev == 0x8001) { host = IntPtr.Zero; Look(); } else Place(); return; }
            if (scoped ? MacShell.Native.IsWindow(host) : MacShell.Native.Class(h) != (TestClass ?? Class)) return;
            Look();
        }
        void End() { seen = false; up = null; height = 0; limit.Stop(); guard.Stop(); Reader.Look(host); gone(); }
        void Place()
        {
            RECT r; if (ended || host == IntPtr.Zero || !MacShell.Native.GetWindowRect(host, out r)) return;
            if (r.Height < 2 || r.Width < 2 || !ToastReader.Visible(host)) { if (seen) End(); if (r.Height < 2 || r.Width < 2) return; } // empty: Windows places it again when a toast comes
            else if (!seen) { seen = true; Next(); guard.Start(); }
            if (seen && r.Height != height) { height = r.Height; Reader.Look(host); } // another one in the same window, perhaps
            var screens = MonitorInfo.All(); var m = screens.FirstOrDefault(x => x.Primary); if (m == null) return; int rim = (int)Math.Round((Inside - Gap) * m.Scale);
            int x1 = m.Inner.Right - r.Width + (avoid > 0 ? -avoid : rim), y1 = m.Inner.Top - rim; if (!seen || native != number) x1 = screens.Max(i => i.Bounds.Right) + 200; if (r.Left == x1 && r.Top == y1) return;
            // Should Windows ever insist on its own place, the two must not push the toast back and forth without end.
            int now = Environment.TickCount; if (unchecked(now - since) > 1000) { since = now; moves = 0; }
            if (++moves > 90) { if (!later.IsEnabled) later.Start(); return; }
            if (Move(x1, y1)) Moved++;
            else if (seen && native != number) Windows_(null);
            else if (seen && !later.IsEnabled) later.Start();
        }
        // SWP_ASYNCWINDOWPOS: the fallback clock must still run while the host is busy building a toast.
        bool Move(int x, int y) { return MacShell.Native.SetWindowPos(host, IntPtr.Zero, x, y, 0, 0, MacShell.Native.SWP_NOSIZE | MacShell.Native.SWP_NOZORDER | MacShell.Native.SWP_NOACTIVATE | 0x200 | 0x400 | 0x4000); }

        // The next toast comes at the bottom again; one that is on the screen goes there now.
        public void Stop()
        {
            // Stop may precede the dispatcher's creation if startup timed out.
            if (ended) return; ended = true;
            Post(delegate
            {
                try
                {
                    later.Stop(); limit.Stop(); guard.Stop(); Unhook(); RECT r; var m = MonitorInfo.All().FirstOrDefault(x => x.Primary);
                    if (m != null && host != IntPtr.Zero && MacShell.Native.GetWindowRect(host, out r) && r.Height > 1)
                        for (int n = 0; n < 3 && !Move(m.Inner.Right - r.Width, m.Inner.Bottom - r.Height); n++) Thread.Sleep(50);
                }
                finally { d.InvokeShutdown(); }
            });
            thread.Join(1500); Reader.Stop();
        }
    }

    // ==================================================================== data
    class Note { public uint Id; public string App, Name, Title, Body; public DateTime Time; public NoteActs Acts; /* null: not known */ public int Tries; public Note Copy() { return (Note)MemberwiseClone(); } public Tuple<uint, DateTime> Record { get { return Tuple.Create(Id, Time); } } public string Key { get { return App ?? "?" + Name; } } }
    class NotesAnswer { public bool Allowed, Ask; public List<Note> List = new List<Note>(); }

    // Everything the centre asks from Windows. Called on pool threads. Tests replace it.
    class NotesSystem
    {
        // Only the kind of an error: its message could hold what we must not write down.
        public static void Fail(string where, Exception e) { Log.Error("notes, " + where, e); }
        static T Wait<T>(IAsyncOperation<T> op, int ms)
        {
            var t = op.AsTask(); if (t.Wait(ms)) return t.Result;
            t.ContinueWith(x => x.Exception, TaskContinuationOptions.OnlyOnFaulted); op.Cancel(); throw new TimeoutException();
        }
        // known: the answer before. A notification never changes, so only new ones are read.
        public virtual NotesAnswer Read(List<Note> known)
        {
            var l = UserNotificationListener.Current; var s = l.GetAccessStatus(); var a = new NotesAnswer { Allowed = s == UserNotificationListenerAccessStatus.Allowed, Ask = s == UserNotificationListenerAccessStatus.Unspecified }; if (!a.Allowed) return a;
            var old = known == null ? new Dictionary<uint, Note>() : known.ToDictionary(n => n.Id);
            foreach (var u in Wait(l.GetNotificationsAsync(NotificationKinds.Toast), 3000))
            {
                Note n; DateTime time = u.CreationTime.LocalDateTime; if (old.TryGetValue(u.Id, out n) && n.Time == time) { a.List.Add(n); continue; }
                n = new Note { Id = u.Id, Time = time, Title = "", Body = "", Name = "" };
                try { var i = u.AppInfo; n.App = i.AppUserModelId; n.Name = i.DisplayInfo.DisplayName ?? ""; } catch (Exception) { } // the program was removed meanwhile
                try
                {
                    var b = u.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric) ?? u.Notification.Visual.Bindings.FirstOrDefault();
                    if (b != null) { var t = b.GetTextElements().Select(x => (x.Text ?? "").Trim()).Where(x => x.Length > 0).ToList(); if (t.Count > 0) n.Title = Short(t[0].Replace('\r', ' ').Replace('\n', ' '), 200); n.Body = Short(string.Join("\n", t.Skip(1)), 600); }
                }
                catch (Exception) { }
                a.List.Add(n);
            }
            var ask = a.List.Where(n => n.Acts == null && n.Tries < 3).ToList(); if (ask.Count == 0) return a; // a new one may not be written yet
            foreach (var n in ask) n.Tries++;
            try { NoteActs x; var acts = NoteActs.Load(ask.Select(n => n.Id)); foreach (var n in ask) if (acts.TryGetValue(n.Id, out x))
                {
                    if (n.App == null || NoteActs.Activator(n.App) == Guid.Empty) x.LinksOnly(); if (n.Tries < 2) { n.Acts = x; continue; }
                    var c = n.Copy(); c.Acts = x; a.List[a.List.IndexOf(n)] = c; // it was in the list already: another object, so that the change is seen
                } } catch (Exception e) { Fail("buttons", e); }
            return a;
        }
        // b: null for the notification itself. False: it has not reached the program. Worker thread.
        public virtual bool Act(Note n, NoteButton b, string reply) { return n.Acts.Send(n.App, b == null ? n.Acts.Kind : b.Kind, b == null ? n.Acts.Launch : b.Args, reply); }
        static string Short(string s, int max) { return s.Length <= max ? s : s.Substring(0, char.IsHighSurrogate(s[max - 1]) ? max - 1 : max); }
        public virtual void Remove(List<uint> ids) { var l = UserNotificationListener.Current; foreach (uint i in ids) try { l.RemoveNotification(i); } catch (Exception e) { Fail("remove", e); } } // it may be gone already
        // UI thread: Windows can ask the user.
        public virtual void Ask(Action done) { var t = UserNotificationListener.Current.RequestAccessAsync().AsTask(); var ui = Dispatcher.CurrentDispatcher; t.ContinueWith(x => { var e = x.Exception; ui.BeginInvoke(done); }); }

        // UI thread, inside the click: brings the program to the front, or starts it.
        public virtual void Open(string app)
        {
            if (string.IsNullOrEmpty(app)) return;
            if (app.StartsWith("Windows.SystemToast.", StringComparison.OrdinalIgnoreCase)) // parts of Windows that are not programs
            {
                string p = app.Substring(20); p = p.StartsWith("SecurityAndMaintenance", StringComparison.OrdinalIgnoreCase) || p.StartsWith("SecurityCenter", StringComparison.OrdinalIgnoreCase) ? "windowsdefender:" : p.StartsWith("WindowsUpdate", StringComparison.OrdinalIgnoreCase) ? "ms-settings:windowsupdate" : p.StartsWith("Bth", StringComparison.OrdinalIgnoreCase) ? "ms-settings:bluetooth" : "ms-settings:notifications";
                MenuBarModule.Launch(p); return;
            }
            string exe = AppIndex.All.Where(a => a.IsFile && string.Equals(a.Id, app, StringComparison.OrdinalIgnoreCase)).Select(a => a.Target).FirstOrDefault();
            var w = DockShell.Scan(); var x = w.FirstOrDefault(i => string.Equals(i.Aumid, app, StringComparison.OrdinalIgnoreCase)) ?? (exe == null ? null : w.FirstOrDefault(i => i.Aumid == null && string.Equals(i.Exe, exe, StringComparison.OrdinalIgnoreCase)));
            if (x != null) { Shell.Activate(x.Handle); return; }
            AppIndex.Do(DockShell.DisplayName("shell:AppsFolder\\" + app) ?? "программу", delegate { Native.Open("shell:AppsFolder\\" + app, null, null); });
        }
        // Worker thread.
        public virtual BitmapSource Icon(string app, int px)
        {
            var names = new List<string> { "shell:AppsFolder\\" + app };
            // Programs that only registered themselves for notifications say here which picture they want.
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine }) using (var k = root.OpenSubKey("Software\\Classes\\AppUserModelId\\" + app)) { string f = k == null ? null : k.GetValue("IconUri") as string; if (f != null && File.Exists(f)) names.Add(f); }
            var b = DockIcons.App(names, IntPtr.Zero, px, px)[0]; if (b == null) return null;
            int w = b.PixelWidth, h = b.PixelHeight; var p = new byte[w * h * 4]; b.CopyPixels(p, w * 4, 0); var r = BitmapSource.Create(w, h, 96, 96, b.Format, null, p, w * 4); r.Freeze(); return r; // a render target keeps more than its pixels
        }
    }

    // ==================================================================== the panel
    // SpotPlate (blur, clicks go through) and above it a WPF window. Both are kept, hidden, and never take the focus.
    // They stand still at the edge of the screen; the panel slides inside them, so nothing shows on a monitor to the right.
    class NotesWindow : IDisposable
    {
        const double Wide = 372, Gap = 10, Pad = 40, Radius = Theme.PanelRadius, Side = 14, Travel = Wide + Gap; // Pad: room for the shadow
        const int InMs = Theme.SlideIn, OutMs = Theme.SlideOut;
        static readonly Tone Under = Theme.Duo(0x17FFFFFF, 0x80FFFFFF), Under2 = Theme.Duo(0x0EFFFFFF, 0x59FFFFFF);
        internal readonly bool Light = Theme.Light;                 // what it was made for

        readonly Window win; readonly IntPtr hwnd; readonly SpotPlate plate; readonly DockGlass glass; readonly SpotShadow shadow; readonly Action<int> avoid;
        readonly ScaleTransform zoom = new ScaleTransform(1, 1); readonly TranslateTransform slide = new TranslateTransform(Travel, 0);
        readonly Grid rows = new Grid(); readonly Border panel; readonly MacText day, date, message; readonly StackPanel list = new StackPanel(), content = new StackPanel(), notice = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(30, 0, 30, 20) }; readonly ScrollViewer scroll;
        readonly MenuBarModule.FlatButton clear, settings; readonly Border foot; readonly NotesMonth month; readonly MacText monthName;
        readonly DispatcherTimer watch; readonly Dispatcher ui = Dispatcher.CurrentDispatcher; readonly DockWorker worker = new DockWorker();

        NotesAnswer answer; bool failed, reading, asked, busy; int readNumber, tick, minute = -1; DateTime shown;
        readonly Dictionary<uint, int> gone = new Dictionary<uint, int>();      // removed by the user, and when; Windows may still list them for a moment
        readonly HashSet<string> open = new HashSet<string>();                  // stacks that are spread out
        readonly Dictionary<string, ImageSource> icons = new Dictionary<string, ImageSource>(); readonly HashSet<string> asking = new HashSet<string>(); readonly List<KeyValuePair<string, Border>> places = new List<KeyValuePair<string, Border>>(); int iconPx, iconRun; bool mac;
        readonly StackPanel agenda = new StackPanel(); readonly Border place = new Border(); readonly ScrollViewer agendaScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, MaxHeight = 176 }; bool low;
        bool hidden = true, disposed, held, suppress, hotkey; int openedAt, frames, released; double from, to, shift = Travel; readonly Stopwatch run = new Stopwatch(); POINT origin; int pxW, pxH;
        internal bool Hosted { get; private set; }
        ReplyBox writing; DockMenu menu; readonly StackPanel muted = new StackPanel(); bool mutedOpen;
        public bool IsOpen { get; private set; } public MonitorInfo Monitor { get; private set; } public int Age { get { return unchecked(Environment.TickCount - openedAt); } }
        public bool JustClosed { get { return suppress && (held || unchecked(Environment.TickCount - released) < 250); } }
        internal static double LastOpen, LastIn; internal static MonitorInfo Test; readonly Stopwatch opening = new Stopwatch(); // for the tests

        public Action<bool> Shown; // it opens or closes
        public Action<List<Note>> Presented;
        bool ShowingList { get { return IsOpen && !hidden && !busy && writing == null && answer != null && answer.Allowed; } }
        internal bool Listed(Toast t) { return ShowingList && BannerWindow.Find(t, answer.List) != null; }
        void PresentedList() { if (Presented != null && ShowingList) Presented(answer.List); }
        public void Refresh() { if (IsOpen) Read(); }
        public NotesWindow(Action<int> avoid)
        {
            this.avoid = avoid; plate = new SpotPlate(); glass = DockGlass.Create(plate.Handle); mac = Features.Active("icons");
            day = MenuBarModule.Label("", 13, FontWeights.SemiBold); day.Foreground = Theme.ErrorText; date = MenuBarModule.Label("", 26, FontWeights.SemiBold);
            clear = Button("Очистить", "Очистить все уведомления", ClearAll); clear.VerticalAlignment = VerticalAlignment.Bottom; clear.Margin = new Thickness(0, 0, 0, 5);
            var head = new DockPanel { Margin = new Thickness(Side + 4, 14, Side, 10) }; DockPanel.SetDock(clear, Dock.Right); head.Children.Add(clear); head.Children.Add(new StackPanel { Children = { day, date } });

            message = MenuBarModule.Label("", 13); message.Foreground = Theme.SubText; message.TextWrapping = TextWrapping.Wrap; message.TextAlignment = TextAlignment.Center; message.HorizontalAlignment = HorizontalAlignment.Center;
            settings = Button("Открыть параметры Windows", "Открыть параметры Windows", delegate { Close(); MenuBarModule.Launch("ms-settings:privacy-notifications"); }); settings.HorizontalAlignment = HorizontalAlignment.Center; settings.NormalBrush = settings.HoverBrush = Theme.Selection; settings.Margin = new Thickness(0, 14, 0, 0); notice.Children.Add(message); notice.Children.Add(settings);
            list.Margin = new Thickness(Side, 6, Side, 6); content.Children.Add(list); muted.Margin = new Thickness(Side, 2, Side, 8); content.Children.Add(muted); scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };

            monthName = MenuBarModule.Label("", 13, FontWeights.SemiBold); month = new NotesMonth();
            var name = new MenuBarModule.FlatButton(monthName, new Thickness(7, 0, 7, 0), 6) { Height = 24, HorizontalAlignment = HorizontalAlignment.Left }; name.Click += delegate { Month(0); };
            var arrows = new StackPanel { Orientation = Orientation.Horizontal, Children = { Arrow("\uE76B", "Предыдущий месяц", -1), Arrow("\uE76C", "Следующий месяц", 1) } }; DockPanel.SetDock(arrows, Dock.Right);
            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 4), Children = { arrows, name } };
            foot = new Border { Child = new StackPanel { Children = { top, month, place } }, Background = Theme.Card, BorderBrush = Theme.CardStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Theme.CardRadius), Padding = new Thickness(8, 8, 8, 8), Margin = new Thickness(Side, 8, Side, Side) };

            month.Pick += delegate (DateTime d) { chosen = null; month.Selected = d; if (d.Year != shown.Year || d.Month != shown.Month) Turn(new DateTime(d.Year, d.Month, 1)); else { month.InvalidateVisual(); Agenda(); } };
            CalendarService.Changed += Events;

            foreach (var h in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) rows.RowDefinitions.Add(new RowDefinition { Height = h });
            rows.Children.Add(head); Grid.SetRow(scroll, 1); rows.Children.Add(scroll); Grid.SetRow(notice, 1); rows.Children.Add(notice); Grid.SetRow(foot, 2); rows.Children.Add(foot);
            panel = new Border { Child = rows, Width = Wide, CornerRadius = new CornerRadius(Radius), Background = glass != null ? Theme.Glass : Theme.Solid, BorderBrush = Theme.Rim, BorderThickness = new Thickness(1) };
            shadow = new SpotShadow(Radius) { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            var root = new Grid { Margin = new Thickness(Pad, Gap, Gap, Gap), HorizontalAlignment = HorizontalAlignment.Left, RenderTransform = slide }; root.Children.Add(shadow); root.Children.Add(panel);
            var outer = new Grid { LayoutTransform = zoom, ClipToBounds = true }; outer.Children.Add(root);
            win = new Window { Title = "Центр уведомлений MacShell", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Content = outer, UseLayoutRounding = true, SnapsToDevicePixels = true, Width = 10, Height = 10, Left = -32000, Top = -32000 };
            TextOptions.SetTextRenderingMode(win, TextRenderingMode.Grayscale); hwnd = new WindowInteropHelper(win).EnsureHandle(); Native.MakeOverlay(hwnd, false);
            int on = 1; foreach (var h in new[] { hwnd, plate.Handle }) { Native.DwmSetWindowAttribute(h, 3, ref on, 4); Native.DwmSetWindowAttribute(h, 12, ref on, 4); } // no transitions; stays during "peek at desktop"
            HwndSource.FromHwnd(hwnd).CompositionTarget.RenderMode = RenderMode.SoftwareOnly; // the graphics card would take 100 MB for this window and be no faster
            HwndSource.FromHwnd(hwnd).AddHook(Proc);
            watch = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) }; watch.Tick += delegate { Watch(); };
            ReplyBox.DeliveryChanged += DeliveryChanged;
        }
        IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x21 && !NotesFocus.Held(hwnd)) { handled = true; return new IntPtr(3); }   // WM_MOUSEACTIVATE: MA_NOACTIVATE
            if (msg == 0x10 && !disposed) { handled = true; Close(); }                             // WM_CLOSE: the window is used again
            else if (msg == 0x312) { handled = true; ui.BeginInvoke(new Action(Escape)); }         // WM_HOTKEY, Esc
            return IntPtr.Zero;
        }

        // ---------------------------------------------------------------- open and close
        void Escape() { if (menu != null) menu.Dismiss(); else if (writing != null) Unwrite(); else Close(); }
        public void Open(MonitorInfo wanted)
        {
            opening.Restart();
            Hosted = StartModule.BarOn(wanted);
            var mon = Test ?? MenuBarModule.PanelMonitor(wanted, Hosted); if (mon == null) return;
            double k = mon.Scale; Monitor = mon; IsOpen = true; suppress = busy = false; openedAt = Environment.TickCount; tick = 0; open.Clear(); minute = -1; mutedOpen = false;
            pxW = (int)Math.Round((Wide + Gap + Pad) * k); pxH = mon.Inner.Height; origin = new POINT { X = mon.Inner.Right - (int)Math.Round((Wide + Gap) * k), Y = mon.Inner.Top + (int)Math.Round(Gap * k) };
            double high = Math.Floor(pxH / k) - 2 * Gap; panel.Height = high; shadow.Fit(Wide, high); list.RenderTransform = null; list.BeginAnimation(UIElement.OpacityProperty, null);
            // With little room the calendar scrolls away together with the notifications.
            low = high < (CalendarService.Connected ? 780 : 660); if (low != content.Children.Contains(foot)) { if (low) { rows.Children.Remove(foot); content.Children.Add(foot); } else { content.Children.Remove(foot); rows.Children.Add(foot); } }
            notice.VerticalAlignment = low ? VerticalAlignment.Top : VerticalAlignment.Center;
            if (Shown != null) Shown(true); answer = null; failed = false; readNumber++; // The user may have cleared the list or revoked access while the panel was closed.
            Clock(); Month(0); Show(); scroll.ScrollToTop(); Read(); CalendarService.Refresh();

            run.Reset(); CompositionTarget.Rendering -= Frame; MissionStage.Cloak(hwnd, true); MissionStage.Cloak(plate.Handle, true); // it would show the picture from the last time
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, mon.Inner.Right - pxW, mon.Inner.Top, pxW, pxH, Native.SWP_NOACTIVATE);
            double unit = k / HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11; zoom.ScaleX = zoom.ScaleY = unit; // WPF may already count in the pixels of that monitor
            Shift(Travel); win.Show(); win.UpdateLayout();
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            Native.SetWindowPos(plate.Handle, hwnd, origin.X, origin.Y, mon.Inner.Right - origin.X, (int)Math.Round(high * k), Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            if (!hotkey) hotkey = MenuBarModule.Win.RegisterHotKey(hwnd, 1, 0x4000, 0x1B); DockNative.GetAsyncKeyState(0x1B); // Esc closes the panel and does not reach the program below
            foreach (int key in Buttons) DockNative.GetAsyncKeyState(key); // forget earlier presses
            hidden = true; frames = 0; CompositionTarget.Rendering += Frame; watch.Start(); if (mon.Primary) avoid(mon.Inner.Right - origin.X);
        }
        static readonly int[] Buttons = { 1, 2, 4, 5, 6 };
        void Frame(object s, EventArgs e)
        {
            if (hidden) { if (++frames >= 2) Reveal(); return; }
            double t = Math.Min(1, run.Elapsed.TotalMilliseconds / (to == 0 ? InMs : OutMs)), q = to == 0 ? Theme.EaseOut(t) : t * t; Shift(from + (to - from) * q); if (t < 1) return;
            CompositionTarget.Rendering -= Frame; run.Reset(); if (to != 0) Vanish(); else LastIn = opening.Elapsed.TotalMilliseconds;
        }
        void Reveal() { if (!hidden || !IsOpen) return; hidden = false; MissionStage.Cloak(plate.Handle, false); MissionStage.Cloak(hwnd, false); LastOpen = opening.Elapsed.TotalMilliseconds; Go(0); PresentedList(); }
        void Go(double target) { from = shift; to = target; run.Restart(); CompositionTarget.Rendering -= Frame; CompositionTarget.Rendering += Frame; }
        void Shift(double x) { shift = x; slide.X = x; double k = Monitor.Scale; if (glass != null) glass.Shape(x * k, (x + Wide) * k, Math.Round(panel.Height * k), Radius * k); }
        public void Close()
        {
            if (!IsOpen) return; IsOpen = false; if (writing != null) Keep(); writing = null; if (menu != null) menu.Dismiss(); NotesFocus.Give(hwnd); answer = null; readNumber++; if (hotkey) MenuBarModule.Win.UnregisterHotKey(hwnd, 1); hotkey = false; avoid(0); if (!held) watch.Stop();
            if (hidden) { CompositionTarget.Rendering -= Frame; Vanish(); } else Go(Travel); if (Shown != null) Shown(false);
        }
        // Nothing of the notifications stays in the pictures of a hidden window.
        void Vanish() { win.Hide(); Native.ShowWindow(plate.Handle, Native.SW_HIDE); list.Children.Clear(); muted.Children.Clear(); places.Clear(); chosen = carded = null; month.Busy = null; agenda.Children.Clear(); agendaScroll.Content = null; }

        void Watch()
        {
            if (hidden && IsOpen && Age > 150) Reveal();
            bool now = false, hit = false; foreach (int key in Buttons) { int s = DockNative.GetAsyncKeyState(key); now |= (s & 0x8000) != 0; hit |= (s & 0x8001) != 0; } // the low bit catches clicks shorter than the interval
            if (held && !now) { held = false; released = Environment.TickCount; if (!IsOpen) watch.Stop(); return; }
            if (!IsOpen) return;
            if (menu != null) { held = now; released = Environment.TickCount; return; } // it takes its clicks itself, and one beside it only closes it
            if (hit && !held)
            {
                held = now; released = Environment.TickCount; POINT p; Native.GetCursorPos(out p); double k = Monitor.Scale;
                if (p.X < origin.X || p.Y < origin.Y || p.X >= origin.X + Wide * k || p.Y >= origin.Y + panel.Height * k) { suppress = true; Close(); return; }
            }
            if (MissionModule.IsOpen || (Hosted ? !StartModule.BarOn(Monitor) : StartModule.IsOpen) || SpotlightModule.IsOpen || (!hotkey && writing == null && (DockNative.GetAsyncKeyState(0x1B) & 0x8001) != 0)) { Close(); return; }
            if (++tick % 25 == 0) { Clock(); if (tick % 50 == 0) Read(); } // Windows tells programs like this one nothing about new notifications, so it is asked while the panel is open
        }
        public void Dispose()
        {
            if (disposed) return; if (IsOpen) Close(); disposed = true; ReplyBox.DeliveryChanged -= DeliveryChanged; CalendarService.Changed -= Events; agenda.Children.Clear(); watch.Stop(); CompositionTarget.Rendering -= Frame; iconRun++; worker.Stop(); answer = null; list.Children.Clear();
            avoid(0); if (glass != null) glass.Dispose(); plate.DestroyHandle(); win.Close();
        }

        // ---------------------------------------------------------------- date and calendar
        internal static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
        static string Big(string s) { return s.Length == 0 ? s : char.ToUpper(s[0], Ru) + s.Substring(1); }
        void Clock()
        {
            var n = DateTime.Now; if (n.Minute == minute) return; bool again = minute >= 0; minute = n.Minute;
            day.Text = Big(n.ToString("dddd", Ru)); date.Text = n.ToString("d MMMM", Ru); if (month.Today != n.Date) { month.Today = n.Date; Month(0); } if (again) Show(); // "5 мин" grows
        }
        void Month(int step)
        {
            chosen = null; var t = DateTime.Today; if (step == 0) month.Selected = t; Turn(step == 0 ? new DateTime(t.Year, t.Month, 1) : shown.AddMonths(step));
        }
        void Turn(DateTime first)
        {
            shown = first; month.Month = shown; month.Today = DateTime.Today;
            monthName.Text = Big(shown.ToString("MMMM yyyy", Ru)); AutomationProperties.SetName(month, monthName.Text); Events();
        }

        // ---------------------------------------------------------------- the events of Google Calendar
        void Events()
        {
            if (!IsOpen) return;
            try { month.Busy = CalendarService.Connected ? CalendarService.Page(month.First) : null; month.InvalidateVisual(); Agenda(); } catch (Exception e) { NotesSystem.Fail("calendar", e); }
        }
        CalEvent chosen, carded; // chosen: its card is there instead of the list
        internal void Event(CalEvent e) { chosen = e; month.Selected = e.Start.Date; Turn(new DateTime(e.Start.Year, e.Start.Month, 1)); if (low) scroll.ScrollToEnd(); }
        // Use the month already on screen unless the user has paged away from the selected day.
        List<CalEvent> Week(DateTime d) { return month.Busy != null && d >= month.First && d < month.First.AddDays(42) ? month.Busy : CalendarService.Page(d.AddDays(-(((int)d.DayOfWeek + 6) % 7))); }
        void Card()
        {
            // It may have been read again meanwhile, moved or deleted.
            var d = month.Selected; var e = Week(d).FirstOrDefault(x => x.Id == chosen.Id && x.Start == chosen.Start && x.Calendar == chosen.Calendar); if (e == null) { chosen = null; return; }
            double at = carded != null && carded.Id == e.Id && carded.Start == e.Start ? agendaScroll.VerticalOffset : 0; chosen = carded = e; agendaScroll.Content = null; agenda.Children.Clear(); place.Child = null; agenda.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(0, 6, 0, 5) });
            agendaScroll.MaxHeight = Math.Max(Few, Math.Min(340, panel.Height - 560)); agendaScroll.ScrollToVerticalOffset(at); var part = agendaScroll.Parent as Panel; if (part != null) part.Children.Remove(agendaScroll);
            agenda.Children.Add(CalendarCard.View(e, DateTime.Now, low ? null : agendaScroll, delegate { chosen = null; Agenda(); }, delegate { Google(e.Start.Date); }, delegate (string url) { Close(); CalendarCard.Browse(url); })); Put(agenda);
        }
        // What there is to do on the chosen day. Another month can be leafed to meanwhile.
        const double Few = 176; // the height of the list
        void Agenda()
        {
            if (chosen != null && CalendarService.Connected) { Card(); if (chosen != null) return; } var old = agendaScroll.Parent as Panel; if (old != null) old.Children.Remove(agendaScroll); agendaScroll.MaxHeight = Few; carded = null;
            agenda.Children.Clear(); var rule = new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(0, 6, 0, 5) }; agenda.Children.Add(rule);
            if (!CalendarService.Connected)
            {
                var add = Button("Подключить Google Календарь…", "Подключить Google Календарь", delegate { Close(); Program.Open("--calendar"); }); add.HorizontalAlignment = HorizontalAlignment.Center; add.Margin = new Thickness(0, 3, 0, 1); agenda.Children.Add(add); Put(agenda); return;
            }
            var d = month.Selected; var head = new DockPanel { Margin = new Thickness(7, 0, 0, 2) }; var g = MenuBarModule.Glyph("\uE8A7", 11); g.HorizontalAlignment = HorizontalAlignment.Center;
            var web = new MenuBarModule.FlatButton(g, new Thickness(0), 6) { Width = 26, Height = 22, ToolTip = "Открыть в Google Календаре" }; AutomationProperties.SetName(web, "Открыть этот день в Google Календаре"); web.Click += delegate { Google(d); }; DockPanel.SetDock(web, Dock.Right); head.Children.Add(web);
            var name = MenuBarModule.Label(CalendarView.DayName(d, DateTime.Today), 12.5, FontWeights.SemiBold); name.TextTrimming = TextTrimming.CharacterEllipsis; head.Children.Add(name); agenda.Children.Add(head);
            var l = CalendarView.Day(d, Week(d), DateTime.Now, e => { chosen = e; Agenda(); });
            if (l.Children.Count == 0) l.Children.Add(CalendarView.Say(CalendarService.Waiting ? "Загружаю события…" : "Событий нет")); agendaScroll.Content = null; place.Child = null;
            if (low) agenda.Children.Add(l); else
            {
                agendaScroll.Content = l; agenda.Children.Add(agendaScroll); int past = d == DateTime.Today ? l.Children.OfType<FrameworkElement>().TakeWhile(e => e.Opacity < 1).Count() : 0; Put(agenda); foot.UpdateLayout();
                agendaScroll.ScrollToVerticalOffset(past > 0 && past < l.Children.Count ? l.Children[past].TranslatePoint(new Point(), l).Y : past > 0 ? 100000 : 0); // what comes next first
            }
            if (CalendarService.Error != null) { var bad = CalendarView.Say(CalendarService.Error); bad.Foreground = Theme.ErrorText; agenda.Children.Add(bad); } Put(agenda);
        }
        void Put(UIElement e) { if (place.Child != e) place.Child = e; }
        void Google(DateTime d) { Close(); CalendarView.Open(d); }
        FrameworkElement Arrow(string glyph, string name, int step)
        {
            var g = MenuBarModule.Glyph(glyph, 10); g.HorizontalAlignment = HorizontalAlignment.Center; var b = new MenuBarModule.FlatButton(g, new Thickness(0), 6) { Width = 26, Height = 24 };
            AutomationProperties.SetName(b, name); b.Click += delegate { Month(step); }; return b;
        }
        static MenuBarModule.FlatButton Button(string text, string name, Action run)
        {
            var b = new MenuBarModule.FlatButton(MenuBarModule.Label(text, 12, FontWeights.Medium), new Thickness(11, 0, 11, 0), 12) { Height = 24, NormalBrush = Theme.Hover, HoverBrush = Theme.Pressed };
            AutomationProperties.SetName(b, name); b.Click += delegate { run(); }; return b;
        }

        // ---------------------------------------------------------------- reading
        // Warm up Windows and the icons, but always ask again on opening.
        public void Warm() { Read(); }
        async void Read()
        {
            if (reading) return; reading = true; int n = ++readNumber, start = Environment.TickCount; var known = answer == null ? null : answer.List.ToList(); NotesAnswer a = null; var sys = NotesModule.Source;
            try { a = await Task.Run(() => sys.Read(known)); } catch (Exception e) { if (!failed) NotesSystem.Fail("read", e); }
            reading = false; if (disposed) return; if (n != readNumber) { if (IsOpen) Read(); return; }
            try
            {
                bool was = failed; failed = a == null; if (a == null) { answer = null; if (!was && IsOpen) Show(); return; }
                // What was removed after the question was asked can still be in the answer. If Windows keeps it for longer, it was not removed.
                foreach (uint id in gone.Where(g => unchecked(start - g.Value) > 5000 || (unchecked(start - g.Value) > 0 && a.List.All(x => x.Id != g.Key))).Select(g => g.Key).ToList()) gone.Remove(id);
                ReplyBox.Tidy(a); a.List.RemoveAll(x => gone.ContainsKey(x.Id) || NotesMuted.Has(x.App)); a.List.Sort((x, y) => y.Time != x.Time ? y.Time.CompareTo(x.Time) : y.Id.CompareTo(x.Id));
                bool same = !was && answer != null && answer.Allowed == a.Allowed && answer.List.SequenceEqual(a.List); answer = a; if (IsOpen && !same) Show(); LoadIcons(); if (!IsOpen) answer = null;
                if (a.Ask && !asked && IsOpen) { asked = true; sys.Ask(delegate { if (!disposed && IsOpen) Read(); }); }
            }
            catch (Exception e) { NotesSystem.Fail("show", e); }
        }
        // first: what the program is told before that, because one that has been removed cannot be answered any more.
        void Remove(List<Note> l, Func<bool> first = null, Action failed = null)
        {
            foreach (var n in l) gone[n.Id] = Environment.TickCount; if (answer != null) answer.List.RemoveAll(x => gone.ContainsKey(x.Id));
            var ids = l.Select(n => n.Id).ToList(); var sys = NotesModule.Source; Task.Run(delegate { if (first != null) { bool ok = false; try { ok = first(); } catch (Exception e) { NotesSystem.Fail("press", e); } if (!ok && failed != null) ui.BeginInvoke(failed); } try { sys.Remove(ids); } catch (Exception e) { NotesSystem.Fail("remove", e); } });
        }

        // ---------------------------------------------------------------- icons
        public void Icons() { if (mac == Features.Active("icons")) return; mac = !mac; Forget(); LoadIcons(); }
        void Forget() { iconRun++; icons.Clear(); asking.Clear(); }
        void LoadIcons()
        {
            if (answer == null) return; int px = (int)Math.Round(36 * MonitorInfo.All().Max(m => m.Scale)); if (px != iconPx) { iconPx = px; Forget(); }
            int n = iconRun; var sys = NotesModule.Source;
            foreach (string app in answer.List.Select(x => x.App).Where(x => x != null).Distinct().ToList())
            {
                if (icons.ContainsKey(app) || !asking.Add(app)) continue; string a = app;
                worker.Post(delegate
                {
                    if (n != iconRun) return; ImageSource i = null; try { i = sys.Icon(a, px); } catch (Exception e) { NotesSystem.Fail("icon", e); }
                    ui.BeginInvoke(new Action(delegate { if (n != iconRun || disposed) return; icons[a] = i; foreach (var p in places) if (p.Key == a) p.Value.Child = Picture(a); }));
                });
            }
        }
        FrameworkElement Picture(string app)
        {
            ImageSource i; if (app != null && !icons.TryGetValue(app, out i)) return null; // it is coming
            if (app != null && (i = icons[app]) != null) { var m = new Image { Source = i, Width = 36, Height = 36 }; RenderOptions.SetBitmapScalingMode(m, BitmapScalingMode.HighQuality); return m; }
            var g = MenuBarModule.Glyph("\uEA8F", 17); g.HorizontalAlignment = HorizontalAlignment.Center; return new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(Theme.ControlRadius), Background = Theme.Dismiss, Child = g };
        }

        // ---------------------------------------------------------------- the list
        void Show()
        {
            if (busy || writing != null) return; // something is just sliding away, or being typed; the list is built again after that
            double at = scroll.VerticalOffset; list.Children.Clear(); places.Clear(); var l = answer == null ? new List<Note>() : answer.List; bool ok = answer != null && answer.Allowed;
            var stacks = l.GroupBy(n => n.Key).Select(g => g.ToList()).ToList(); foreach (var s in stacks) Stack(s); // sorted by time, so the program with the newest one comes first
            open.RemoveWhere(k => stacks.All(s => s[0].Key != k));
            clear.Visibility = l.Count > 0 ? Visibility.Visible : Visibility.Collapsed; notice.Visibility = l.Count == 0 && (answer != null || failed) ? Visibility.Visible : Visibility.Collapsed; settings.Visibility = answer != null && !ok && !answer.Ask ? Visibility.Visible : Visibility.Collapsed;
            message.Text = answer == null ? "Windows не отвечает" : ok ? "Нет уведомлений" : answer.Ask ? "Подтвердите доступ к уведомлениям в окне Windows." : "Разрешите MacShell доступ к уведомлениям в параметрах конфиденциальности Windows.";
            Muted(); content.UpdateLayout(); scroll.ScrollToVerticalOffset(at); PresentedList();
        }
        // The programs that were silenced here, below everything else, with the way back.
        void Muted()
        {
            muted.Children.Clear(); var l = NotesMuted.List; if (l.Count == 0 || answer == null || !answer.Allowed) return; int n = l.Count; string many = n % 10 == 1 && n % 100 != 11 ? " программа" : n % 10 >= 2 && n % 10 <= 4 && (n % 100 < 12 || n % 100 > 14) ? " программы" : " программ";
            var head = Button("Не показываются: " + n + many, "Программы, уведомления которых не показываются", delegate { mutedOpen = !mutedOpen; Show(); }); head.HorizontalAlignment = HorizontalAlignment.Center; muted.Children.Add(head); if (!mutedOpen) return;
            foreach (var p in l)
            {
                string app = p.Key, name = p.Value; var t = MenuBarModule.Label(name, 13); t.TextTrimming = TextTrimming.CharacterEllipsis; var back = Button("Показывать", "Снова показывать уведомления: " + name, delegate { NotesMuted.Set(app, name, false); Show(); Read(); NotesMark.Look(); }); DockPanel.SetDock(back, Dock.Right); back.Margin = new Thickness(8, 0, 0, 0);
                muted.Children.Add(new DockPanel { Margin = new Thickness(6, 8, 2, 0), Children = { back, t } });
            }
        }
        void Mute(string app, string name) { NotesMuted.Set(app, name, true); mutedOpen = true; if (answer != null) answer.List.RemoveAll(n => NotesMuted.Has(n.App)); NotesMark.Look(); Show(); scroll.ScrollToEnd(); }

        // ---- a reply in the list
        void DeliveryChanged(uint id) { if (IsOpen && answer != null && answer.List.Any(n => n.Id == id)) Show(); }
        Tuple<uint, DateTime> writingId; void Keep() { if (writing.Text.Trim().Length > 0 && !writing.Sending) ReplyBox.Drafts[writingId] = writing.Text; }
        void Unwrite() { if (writing == null) return; writing = null; NotesFocus.Give(hwnd); Show(); }
        void Write(Note n, string name, Panel into, FrameworkElement card)
        {
            if (busy || writing != null) return; var b = writing = new ReplyBox(n.Acts.Hint, name) { Margin = new Thickness(11, 0, 11, 11), Cancel = Unwrite, Grab = delegate { NotesFocus.Take(hwnd); } }; writingId = n.Record; string draft; if (ReplyBox.Drafts.TryGetValue(writingId, out draft)) { ReplyBox.Drafts.Remove(writingId); b.Box.Text = draft; b.Box.CaretIndex = draft.Length; } into.Children.Clear(); into.Children.Add(b);
            NotesFocus.Take(hwnd); b.Begin();
            b.Send = t => b.Deliver(n, t, () => writing == b, delegate { writing = null; NotesFocus.Give(hwnd); Leave(new List<FrameworkElement> { card }, new List<Note> { n }); });
        }
        void Menu(List<Note> s, bool stack, string name, FrameworkElement card)
        {
            if (busy || writing != null) return; if (menu != null) { menu.Dismiss(); return; } var n = s[0]; var l = new List<DockMenu.Entry> { new DockMenu.Entry(name, null) { Head = true } };
            if (!stack && n.Acts != null) foreach (var b in n.Acts.Buttons.Where(i => i.More)) { var x = b; l.Add(new DockMenu.Entry(b.Text, delegate { Press(n, x, card); })); }
            if (n.App != null) { l.Add(new DockMenu.Entry("Открыть программу", delegate { Close(); NotesModule.Source.Open(n.App); })); l.Add(null); l.Add(new DockMenu.Entry("Не показывать уведомления этой программы", delegate { Mute(n.App, name); })); }
            l.Add(new DockMenu.Entry("Уведомления в параметрах Windows…", delegate { Close(); MenuBarModule.Launch("ms-settings:notifications"); })); l.Add(null); l.Add(new DockMenu.Entry(stack ? "Убрать все" : "Убрать", delegate { Leave(new List<FrameworkElement> { card }, s); }));
            POINT p; Native.GetCursorPos(out p); menu = new DockMenu(l, hwnd, p.X, p.Y, Monitor, delegate { menu = null; held = true; }, true);
        }
        void Press(Note n, NoteButton b, FrameworkElement card)
        {
            if (busy || writing != null) return; var sys = NotesModule.Source; Shell.Claim(); Func<bool> run = () => sys.Act(n, b, null); Action other = delegate { if (n.App != null) sys.Open(n.App); };
            if (b.Kind == "background") Leave(new List<FrameworkElement> { card }, new List<Note> { n }, run, other); else { Close(); Remove(new List<Note> { n }, run, other); }
        }
        void Stack(List<Note> s)
        {
            string key = s[0].Key; string name = s[0].Name.Length > 0 ? s[0].Name : "Уведомления";
            if (s.Count == 1) { list.Children.Add(Item(s, false, name)); return; }
            if (!open.Contains(key)) { list.Children.Add(Item(s, true, name)); return; }
            var title = MenuBarModule.Label(name, 15, FontWeights.SemiBold); title.TextTrimming = TextTrimming.CharacterEllipsis; title.Margin = new Thickness(4, 0, 8, 0);
            var less = Button("Свернуть", "Свернуть: " + name, delegate { open.Remove(key); Show(); }); var x = CrossButton(24, name + ": убрать все", delegate { Leave(list.Children.Cast<FrameworkElement>().Where(e => (e.Tag as string) == key).ToList(), s); }); x.Margin = new Thickness(6, 0, 0, 0);
            var head = new DockPanel { Margin = new Thickness(0, 6, 0, 8), Tag = key }; DockPanel.SetDock(x, Dock.Right); DockPanel.SetDock(less, Dock.Right); head.Children.Add(x); head.Children.Add(less); head.Children.Add(title); list.Children.Add(head);
            foreach (var n in s) { var c = Item(new List<Note> { n }, false, name); c.Tag = key; list.Children.Add(c); }
            ((FrameworkElement)list.Children[list.Children.Count - 1]).Margin = new Thickness(0, 0, 0, 16);
        }
        FrameworkElement Item(List<Note> s, bool stack, string name)
        {
            var n = s[0]; string first = n.Title.Length > 0 ? n.Title : name;
            var when = MenuBarModule.Label(When(n.Time), Theme.CaptionSize); when.Foreground = Theme.SubText; when.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(when, Dock.Right);
            var title = MenuBarModule.Label(first, 13, FontWeights.SemiBold); title.TextTrimming = TextTrimming.CharacterEllipsis;
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new DockPanel { Children = { when, title } } } };
            if (n.Body.Length > 0) { int most = stack ? 2 : 4; var b = MenuBarModule.Label(n.Body, 12.5); b.TextWrapping = TextWrapping.Wrap; b.LineHeight = 16; b.MaxHeight = 16 * most; b.ClipToBounds = true; b.Margin = new Thickness(0, 2, 0, 0); b.HorizontalAlignment = HorizontalAlignment.Left; text.Children.Add(b); }
            if (stack) { var more = MenuBarModule.Label("Ещё " + (s.Count - 1), Theme.CaptionSize, FontWeights.Medium); more.Foreground = Theme.SubText; more.Margin = new Thickness(0, 4, 0, 0); text.Children.Add(more); }
            var place = new Border { Width = 36, Height = 36, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Child = Picture(n.App) }; places.Add(new KeyValuePair<string, Border>(n.App, place));
            DockPanel.SetDock(place, Dock.Left); var card = new MenuBarModule.FlatButton(new DockPanel { Children = { place, text } }, new Thickness(11, 10, 13, 10), Theme.CardRadius) { NormalBrush = Theme.Card, HoverBrush = Theme.CardHover, Outline = Theme.CardStroke, MinHeight = 58 };
            AutomationProperties.SetName(card, name + (stack ? ", уведомлений: " + s.Count + ", развернуть" : ", открыть программу"));

            var all = new Grid { Margin = new Thickness(0, 0, 0, stack ? 12 : 8), Background = Brushes.Transparent }; var body = new StackPanel(); body.Children.Add(card); all.Children.Add(body);
            if (stack) { body.Children.Add(Beneath(10, Under)); if (s.Count > 2) body.Children.Add(Beneath(20, Under2)); }
            if (!stack && n.Acts != null && (n.Acts.Reply != null || n.Acts.Buttons.Any(b => !b.More)))
            {
                // The buttons are no part of the button that the card is, but they stand on the same plate.
                card.NormalBrush = card.HoverBrush = Brushes.Transparent; card.Outline = null; body.Children.Remove(card); var plate = new Border { Background = Theme.Card, BorderBrush = Theme.CardStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Theme.CardRadius) }; card.MouseEnter += delegate { plate.Background = Theme.CardHover; }; card.MouseLeave += delegate { plate.Background = Theme.Card; };
                var part = new StackPanel(); var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(8, 0, 8, 10) }; part.Children.Add(row);
                if (n.Acts.Reply != null) { bool wait = ReplyBox.Under(n); var answer = Small(wait ? "Отправляется…" : "Ответить…", delegate { Write(n, name, part, all); }); answer.IsEnabled = !wait; row.Children.Add(answer); } foreach (var b in n.Acts.Buttons.Where(i => !i.More).Take(3)) { var act = b; row.Children.Add(Small(b.Text, delegate { Press(n, act, all); })); }
                plate.Child = new StackPanel { Children = { card, part } }; body.Children.Insert(0, plate);
            }
            string key = n.Key; card.Click += delegate
            {
                if (busy) return; if (stack) { open.Add(key); Show(); Spread(key); return; }
                // With a text of its own for that, the program opens what the notification is about, a chat for example.
                var sys = NotesModule.Source; if (writing != null) return; Close(); if (n.App == null) return; if (n.Acts != null && n.Acts.Launch != null) { Shell.Claim(); Remove(s, () => sys.Act(n, null, null), delegate { sys.Open(n.App); }); } else { Remove(s); sys.Open(n.App); }
            };
            var dots = CrossButton(20, name + ": ещё", delegate { Menu(s, stack, name, all); }, "\uE712"); dots.HorizontalAlignment = HorizontalAlignment.Right; dots.VerticalAlignment = VerticalAlignment.Top; dots.Margin = new Thickness(0, -6, -6, 0); dots.Opacity = 0; all.Children.Add(dots); all.MouseEnter += delegate { dots.Opacity = 1; }; all.MouseLeave += delegate { dots.Opacity = 0; };
            all.MouseRightButtonUp += delegate (object o, System.Windows.Input.MouseButtonEventArgs e) { e.Handled = true; Menu(s, stack, name, all); };
            var x = CrossButton(20, name + (stack ? ": убрать все" : ": убрать"), delegate { Leave(new List<FrameworkElement> { all }, s); }); x.HorizontalAlignment = HorizontalAlignment.Left; x.VerticalAlignment = VerticalAlignment.Top; x.Margin = new Thickness(-6, -6, 0, 0); x.Opacity = 0;
            all.Children.Add(x); all.MouseEnter += delegate { x.Opacity = 1; }; all.MouseLeave += delegate { x.Opacity = 0; }; return all;
        }
        static Border Beneath(double side, Brush b) { return new Border { Height = 6, Margin = new Thickness(side, 0, side, 0), CornerRadius = new CornerRadius(0, 0, 10, 10), Background = b }; }
        static MenuBarModule.FlatButton Small(string text, Action run)
        {
            var l = MenuBarModule.Label(text, 12, FontWeights.Medium); l.TextTrimming = TextTrimming.CharacterEllipsis; l.TipWhenTrimmed = true; l.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new MenuBarModule.FlatButton(l, new Thickness(7, 0, 7, 0), Theme.ControlRadius) { Height = 26, Margin = new Thickness(3, 0, 3, 0), NormalBrush = Theme.Hover, HoverBrush = Theme.Pressed }; AutomationProperties.SetName(b, text); b.Click += delegate { run(); }; return b;
        }
        MenuBarModule.FlatButton CrossButton(double size, string name, Action run, string glyph = "\uE711")
        {
            var g = MenuBarModule.Glyph(glyph, size * 0.42); g.HorizontalAlignment = HorizontalAlignment.Center; var b = new MenuBarModule.FlatButton(g, new Thickness(0), size / 2) { Width = size, Height = size, NormalBrush = Theme.Dismiss, HoverBrush = Theme.DismissHover, Outline = Theme.Stroke };
            AutomationProperties.SetName(b, name); b.Click += delegate { if (!busy) run(); }; return b;
        }
        static readonly string[] Months = { "янв.", "февр.", "мар.", "апр.", "мая", "июн.", "июл.", "авг.", "сент.", "окт.", "нояб.", "дек." };
        internal static string When(DateTime t)
        {
            var n = DateTime.Now; double min = (n - t).TotalMinutes; if (min < 1) return "сейчас"; if (min < 60) return (int)min + " мин";
            if (t.Date == n.Date) return t.ToString("HH:mm", CultureInfo.InvariantCulture); if (t.Date == n.Date.AddDays(-1)) return "вчера";
            return (n.Date - t.Date).TotalDays < 7 ? t.ToString("dddd", Ru) : t.Day + " " + Months[t.Month - 1];
        }

        // ---------------------------------------------------------------- small movements; they run only after a click
        static readonly IEasingFunction Out = new CubicEase { EasingMode = EasingMode.EaseOut }, In = new CubicEase { EasingMode = EasingMode.EaseIn }, InOut = new CubicEase { EasingMode = EasingMode.EaseInOut };
        static DoubleAnimation Slide(double a, double b, int ms, IEasingFunction e, int wait = 0) { return new DoubleAnimation(a, b, TimeSpan.FromMilliseconds(ms)) { EasingFunction = e, BeginTime = TimeSpan.FromMilliseconds(wait) }; }
        // The cards of a stack come out from under the first one.
        void Spread(string key)
        {
            int i = 0; foreach (FrameworkElement e in list.Children)
            {
                if ((e.Tag as string) != key || i++ == 0) continue; if (i > 14) break; // the rest is below the edge
                var t = new TranslateTransform(); e.RenderTransform = t; double up = -Math.Min(160, 26.0 * (i - 2)); t.BeginAnimation(TranslateTransform.YProperty, Slide(up, 0, 240, Out)); if (i > 2) e.BeginAnimation(UIElement.OpacityProperty, Slide(0, 1, 200, Out));
            }
        }
        // To the right and out; what is below moves up.
        void Leave(List<FrameworkElement> l, List<Note> s, Func<bool> first = null, Action failed = null)
        {
            if (writing != null)
            {
                if (!s.Any(n => n.Id == writingId.Item1 && n.Time == writingId.Item2)) Keep();
                writing = null; NotesFocus.Give(hwnd);
            }
            Remove(s, first, failed); busy = true; int left = l.Count;
            foreach (var x in l)
            {
                var e = x; e.IsHitTestVisible = false; var t = new TranslateTransform(); e.RenderTransform = t; t.BeginAnimation(TranslateTransform.XProperty, Slide(0, Wide, 190, In)); e.BeginAnimation(UIElement.OpacityProperty, Slide(1, 0, 190, In));
                double room = e.ActualHeight + e.Margin.Bottom + e.Margin.Top; e.Margin = new Thickness(e.Margin.Left, 0, e.Margin.Right, 0); e.MinHeight = 0; var h = Slide(room, 0, 170, InOut, 130); h.Completed += delegate { if (--left == 0) Finish(); }; e.VerticalAlignment = VerticalAlignment.Top; e.Height = room; e.BeginAnimation(FrameworkElement.HeightProperty, h);
            }
            if (left == 0) Finish();
        }
        void ClearAll()
        {
            if (busy || answer == null || answer.List.Count == 0) return; if (writing != null) Unwrite(); Remove(answer.List.ToList()); busy = true;
            var t = new TranslateTransform(); list.RenderTransform = t; t.BeginAnimation(TranslateTransform.XProperty, Slide(0, 60, 180, In)); var a = Slide(1, 0, 180, In); a.Completed += delegate { list.RenderTransform = null; list.BeginAnimation(UIElement.OpacityProperty, null); Finish(); }; list.BeginAnimation(UIElement.OpacityProperty, a);
        }
        void Finish() { busy = false; if (!disposed && IsOpen) Show(); }

        // ---------------------------------------------------------------- for the tests
        internal FrameworkElement Face { get { return (FrameworkElement)win.Content; } } internal IntPtr Handle { get { return hwnd; } } internal IntPtr Plate { get { return plate.Handle; } } internal StackPanel List { get { return list; } } internal bool Settled { get { return IsOpen && !hidden && !run.IsRunning && !busy && answer != null; } } internal MenuBarModule.FlatButton Clear { get { return clear; } } internal ScrollViewer Scroller { get { return scroll; } }
    }

    // One month, Monday first, always six weeks high so that the panel does not jump.
    class NotesMonth : FrameworkElement
    {
        const double Head = 24, Line = 28; public DateTime Month, Today, Selected; public List<CalEvent> Busy; public event Action<DateTime> Pick;
        public DateTime First { get { return Month.AddDays(-(((int)Month.DayOfWeek + 6) % 7)); } }
        // Without a calendar there is nothing to see on another day.
        protected override void OnMouseLeftButtonUp(System.Windows.Input.MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonUp(e); var p = e.GetPosition(this); if (Busy == null || p.X < 0 || p.X >= ActualWidth || p.Y < Head || p.Y >= Head + 6 * Line) return; Choose(First.AddDays((int)((p.Y - Head) / Line) * 7 + (int)(p.X / (ActualWidth / 7)))); e.Handled = true;
        }
        internal void Choose(DateTime d) { var x = Pick; if (x != null) x(d); }
        static readonly string[] Names = { "пн", "вт", "ср", "чт", "пт", "сб", "вс" }; static readonly Tone Other = Theme.Duo(0x78EBEBF5, 0x853C3C43);
        protected override Size MeasureOverride(Size a) { return new Size(double.IsInfinity(a.Width) ? 300 : a.Width, Head + 6 * Line); }
        protected override void OnRender(DrawingContext dc)
        {
            if (Month.Year < 2) return; double w = ActualWidth / 7, px = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            for (int i = 0; i < 7; i++) Put(dc, Names[i], 11, FontWeights.SemiBold, Theme.SubText, i * w, 0, w, Head, px);
            var d = First; dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, ActualWidth, ActualHeight)); // clicks between the numbers count as well
            for (int i = 0; i < 42; i++, d = d.AddDays(1))
            {
                double x = i % 7 * w, y = Head + i / 7 * Line; bool here = d.Month == Month.Month, now = d == Today;
                if (now) dc.DrawEllipse(Theme.Badge, null, new Point(x + w / 2, y + Line / 2), 12.5, 12.5); else if (Busy != null && d == Selected) dc.DrawEllipse(Theme.Selection, null, new Point(x + w / 2, y + Line / 2), 12.5, 12.5);
                // One dot for each calendar that has something on this day, three at most.
                var dots = Busy == null ? null : Busy.Where(e => e.On(d)).Select(e => e.Calendar).Distinct().OrderBy(c => c).Take(3).ToList();
                if (dots != null) for (int n = 0; n < dots.Count; n++) dc.DrawEllipse(now ? Theme.OnAccent : d == Selected ? Theme.Text : CalendarView.Colour(dots[n]), null, new Point(x + w / 2 + (n - (dots.Count - 1) / 2.0) * 4.5, y + 23), 1.6, 1.6);
                Put(dc, d.Day.ToString(CultureInfo.InvariantCulture), 13, now ? FontWeights.SemiBold : FontWeights.Normal, now ? Theme.OnAccent : !here ? Other : i % 7 > 4 ? Theme.SubText : Theme.Text, x, y, w, Line, px);
            }
        }
        static void Put(DrawingContext dc, string s, double size, FontWeight weight, Brush b, double x, double y, double w, double h, double px) { var t = new MacLine(s, Theme.Font, size, weight, b); t.Draw(dc, new Point(x + (w - t.Width) / 2, y + (h - t.Height) / 2), null, 0, TextAlignment.Left, px); }
    }
}
