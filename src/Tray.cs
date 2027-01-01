// The icons of the notification area in the menu bar. Programs hand their icons to the window of class Shell_TrayWnd that comes first; ours,
// never visible, stands before Explorer's, passes every message on at once and keeps a copy. So Explorer knows everything it did before, and when
// this ends nothing has to be put back. A click goes to the program's own window, as from Explorer. Nothing is loaded into other programs.
// The formats are fixed by Windows for all programs and were checked on this version: build/st/cap.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MacShell
{
    // One icon. The host thread writes a new object for every change, so the bar can read without a lock.
    class TrayIcon
    {
        public string Key, Tip = "", Exe = ""; public IntPtr Window; public uint Id, Message, Version; public Guid Guid; public bool Hidden, Shown; public BitmapSource Image;
        public TrayIcon Copy() { return (TrayIcon)MemberwiseClone(); }
        // By this the user's choice is kept: the file name, because the folder changes with every update of some programs. Explorer has several icons of its own.
        public string Name { get { string n = Exe.Substring(Exe.LastIndexOf('\\') + 1); return n.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) ? n + "|" + (Guid != Guid.Empty ? Guid.ToString() : Id.ToString()) : n; } }

        void Send(uint what, POINT p)
        {
            bool four = Version >= 4; IntPtr w = four ? new IntPtr((p.X & 0xFFFF) | (p.Y << 16)) : new IntPtr((int)Id), l = four ? new IntPtr((int)(what | (Id << 16))) : new IntPtr((int)what);
            if (!TrayNative.SendNotifyMessage(Window, Message, w, l) && what != 0x200) Log.Write("tray: the program did not take the click, error " + Marshal.GetLastWin32Error());
        }
        public void Mouse(bool right, bool down, bool twice)
        {
            POINT p; Native.GetCursorPos(out p); uint pid; Native.GetWindowThreadProcessId(Window, out pid); TrayNative.AllowSetForegroundWindow(pid); // its menu must be able to come to the front
            uint b = right ? 0x204u : 0x201u; if (down) { Send(twice ? b + 2 : b, p); return; }
            Send(b + 1, p); if (Version >= 3) Send(right ? 0x7Bu : 0x400u, p); // WM_CONTEXTMENU, NIN_SELECT
        }
        public void Over() { POINT p; Native.GetCursorPos(out p); Send(0x200, p); }
    }

    public class TrayModule : IModule
    {
        static TrayHost host; internal static event Action<List<TrayIcon>> Changed; static string written, chosen;
        static List<TrayIcon> previous;
        // The user has moved an icon: beside the clock or behind the arrow.
        internal static void Move(TrayIcon i, bool shown) { if (i.Name == "" || i.Shown == shown) return; Features.Change(c => c.Tray[i.Name] = shown); }
        void OnFeatures() { string now = string.Join(";", Features.Config.Tray.Select(p => p.Key + p.Value)); if (now == chosen) return; chosen = now; Sort(); }
        // For the settings window, which is a process of its own: the programs that have an icon now, and where it is.
        internal static string ListFile { get { return System.IO.Path.Combine(Log.Dir, "tray.txt"); } }
        internal class Known { public string Name, Exe; public bool Shown; }
        internal static IEnumerable<Known> List(string text)
        {
            return (text ?? "").Split('\n').Select(l => l.TrimEnd('\r').Split('\t')).Where(a => a.Length == 3 && a[1].Length != 0).Select(a => new Known { Name = a[0], Exe = a[1], Shown = a[2] == "1" });
        }
        // The host publishes immutable copies. Animation and tooltip updates don't affect tray.txt.
        static bool SameList(List<TrayIcon> a, List<TrayIcon> b)
        {
            if (a == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
            {
                var x = a[i]; var y = b[i];
                if (x != y && (x.Key != y.Key || x.Exe != y.Exe || x.Shown != y.Shown || x.Name != y.Name)) return false;
            }
            return true;
        }
        static void Tell(List<TrayIcon> all)
        {
            bool same = SameList(previous, all); previous = all;
            if (same) return;
            string s = string.Join("\r\n", all.Where(i => i.Name != "").GroupBy(i => i.Name, StringComparer.OrdinalIgnoreCase).Select(g => g.Key + "\t" + g.First().Exe + "\t" + (g.Any(i => i.Shown) ? "1" : "0")));
            if (s == written) return;
            WidgetClients.ProgramsChanged();
            try { Exchange.Write(ListFile, s, false, durable: false); written = s; } catch (Exception e) { previous = null; Log.Error("tray, list", e); }
        }
        internal static List<TrayIcon> Icons { get { var h = host; return h == null ? new List<TrayIcon>() : h.All(); } }
        internal static void Place(string key, RECT r) { var h = host; if (h != null) h.Place(key, r); }
        internal static void Sort() { var h = host; if (h != null) h.Sort(); }
        public void Start()
        {
            var ui = Dispatcher.CurrentDispatcher; int waiting = 0;
            host = new TrayHost(delegate
            {
                if (Interlocked.Exchange(ref waiting, 1) != 0) return;
                ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    Interlocked.Exchange(ref waiting, 0);
                    if (host == null) return;
                    var all = host.All(); Tell(all); if (Changed != null) Changed(all);
                }));
            }, ui);
            host.Wait(); chosen = null; written = null; Features.Changed += OnFeatures; OnFeatures();
        }
        public void Stop() { Features.Changed -= OnFeatures; var h = host; host = null; previous = null; if (h != null) { h.Stop(); TaskBand.Greet(); } TaskBand.Clear(); if (TaskBand.Changed != null) TaskBand.Changed(); if (Changed != null) Changed(Icons); }
    }

    class TrayHost
    {
        const string Class = "Shell_TrayWnd"; public const string Title = "MacShell tray"; // the title tells it from Explorer's, see Native.TrayWindow
        readonly Action changed; readonly Thread thread; Dispatcher own; IntPtr me; TrayNative.Proc proc; uint created; volatile bool stopped; int lost, asked;
        readonly Dictionary<string, TrayIcon> icons = new Dictionary<string, TrayIcon>(); readonly List<string> order = new List<string>(); readonly Dictionary<string, RECT> places = new Dictionary<string, RECT>(); // all under lock (icons)
        readonly System.Threading.Tasks.TaskCompletionSource<bool> ready = new System.Threading.Tasks.TaskCompletionSource<bool>(); Exception failure;

        readonly Dispatcher ui; IntPtr band; TrayNative.Proc bandProc; const string BandClass = "MacShellTaskBand", BandName = "TaskbandHWND";
        public TrayHost(Action changed, Dispatcher ui) { this.changed = changed; this.ui = ui; thread = new Thread(Run) { IsBackground = true, Name = "Tray" }; thread.SetApartmentState(ApartmentState.STA); thread.Start(); }
        public void Wait() { if (!ready.Task.Wait(3000)) { stopped = true; throw new System.ComponentModel.Win32Exception(1460); } if (failure != null) throw failure; }
        public void Stop() { stopped = true; if (!ready.Task.IsCompleted) return; if (failure == null) own.BeginInvokeShutdown(DispatcherPriority.Send); if (!thread.Join(3000)) Log.Write("tray: the window did not close in time"); }
        public List<TrayIcon> All()
        {
            lock (icons)
            {
                var all = new List<TrayIcon>(order.Count);
                foreach (var key in order) { var i = icons[key]; if (!i.Hidden && i.Image != null) all.Add(i); }
                return all;
            }
        }
        public void Place(string key, RECT r) { lock (icons) places[key] = r; }
        public void Sort() { lock (icons) foreach (var k in order) { var i = icons[k].Copy(); i.Shown = Promoted(i); icons[k] = i; } changed(); }

        void Run()
        {
            IntPtr mod = IntPtr.Zero; bool registered = false, bandRegistered = false;
            try
            {
                own = Dispatcher.CurrentDispatcher; mod = TrayNative.GetModuleHandle(null);
                proc = Proc; created = Native.RegisterWindowMessage("TaskbarCreated"); if (created == 0) throw new InvalidOperationException(); var c = new TrayNative.WNDCLASS { Proc = proc, Instance = mod, Name = Class }; if (TrayNative.RegisterClass(ref c) == 0) throw new System.ComponentModel.Win32Exception(); registered = true;
                RECT r = new RECT(); IntPtr real = Native.TrayWindow(); if (real != IntPtr.Zero) Native.GetWindowRect(real, out r); // programs ask where the taskbar is
                me = TrayNative.CreateWindowEx(0x08000088, Class, Title, 0x80000000, r.Left, r.Top, r.Width, r.Height, IntPtr.Zero, IntPtr.Zero, mod, IntPtr.Zero); if (me == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(); // topmost, tool window, no-activate; never shown
                TrayNative.ChangeWindowMessageFilterEx(me, 0x4A, 1, IntPtr.Zero); // as Explorer's window: also from sandboxed programs
                // Programs look for the list of buttons by this name on the first taskbar they find, ours; without it their progress reaches nobody.
                bandProc = Band; var bc = new TrayNative.WNDCLASS { Proc = bandProc, Instance = mod, Name = BandClass }; bandRegistered = TrayNative.RegisterClass(ref bc) != 0;
                if (bandRegistered) band = TrayNative.CreateWindowEx(0x08000080, BandClass, BandClass, 0x80000000, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, mod, IntPtr.Zero);
                if (band == IntPtr.Zero) Log.Write("tray: no progress"); else { foreach (uint n in new uint[] { 0x43C, 0x440, 0x441 }.Concat(TaskBand.Extra)) TrayNative.ChangeWindowMessageFilterEx(band, n, 1, IntPtr.Zero); TrayNative.SetProp(me, BandName, band); }
                // Explorer lifts its window while the taskbar is being hidden. The programs are asked when ours has stood first for a while, and again if it did not stay first while they answered.
                First(); int calm = 0, calls = 0, since = 0, sweep = 0, warmup = 200;
                var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                lifted = delegate { if (!First()) { lost++; calm = 0; } }; Listen();
                t.Tick += delegate
                {
                    bool was = First(); calm = was ? calm + 1 : 0; since++; if (!was && calls > 0 && calls < 3 && since < 20) since = -1000; if (calm >= 15 && calls < 3 && (calls == 0 || since < 0)) { calls++; since = 0; Call(); }
                    if (!was) lost++;
                    if (warmup > 0 && --warmup == 0)
                        lock (icons) Log.Write("tray: " + icons.Count + " icons, asked " + calls + " times, " + asked + " windows, not first " + lost + " times");
                    // Explorer's events still call First immediately. Back off only the safety check
                    // once those events are hooked and the initial responses have arrived.
                    sweep += (int)t.Interval.TotalMilliseconds;
                    if (sweep >= 2000) { sweep = 0; Sweep(); Listen(); }
                    int interval = warmup == 0 && hook != IntPtr.Zero && calm >= 15 && since >= 20 ? 500 : 100;
                    if (interval != t.Interval.TotalMilliseconds) t.Interval = TimeSpan.FromMilliseconds(interval);
                };
                t.Start();
            }
            catch (Exception e) { failure = e; }
            ready.SetResult(true); if (!stopped && failure == null) Dispatcher.Run();
            if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook); if (me != IntPtr.Zero) { TrayNative.RemoveProp(me, BandName); TrayNative.DestroyWindow(me); } if (band != IntPtr.Zero) TrayNative.DestroyWindow(band); if (bandRegistered) TrayNative.UnregisterClass(BandClass, mod); if (registered) TrayNative.UnregisterClass(Class, mod);
            if (own != null && !own.HasShutdownStarted) own.InvokeShutdown(); // startup failed or was cancelled before Run
        }
        Native.WinEventProc lifted; IntPtr hook, heard;
        // Told at once when Explorer shows or lifts its taskbar; also after it was restarted.
        void Listen()
        {
            IntPtr real = Native.TrayWindow(); if (real == heard) return; if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook); heard = real; hook = IntPtr.Zero; if (real == IntPtr.Zero) return;
            uint pid, tid = Native.GetWindowThreadProcessId(real, out pid); hook = Native.SetWinEventHook(0x8002, 0x8004, IntPtr.Zero, lifted, pid, tid, 0);
        }
        bool First() { if (Native.FindWindow(Class, null) == me) return true; Native.SetWindowPos(me, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); return false; }
        void Sweep()
        {
            TaskBand.Tidy();
            bool any = false; lock (icons) foreach (var k in order.Where(k => !Native.IsWindow(icons[k].Window)).ToList()) { Drop(k); any = true; } if (any) changed();
        }
        void Drop(string k) { icons.Remove(k); order.Remove(k); places.Remove(k); }

        // The icons that are there already: their programs are told what Explorer tells them after a restart, and hand them over again. Only the
        // programs that have ever had an icon are asked. Not Explorer itself, and not Wallpaper Engine, which would start its wallpaper anew.
        void Call()
        {
            TaskBand.Greet();
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase); Settings(delegate (string exe, RegistryKey k) { known.Add(Name(exe)); return false; });
            foreach (string s in new[] { "", "explorer.exe", "wallpaper32.exe", "wallpaper64.exe" }) known.Remove(s);
            var yes = new Dictionary<uint, bool>(); uint mine = (uint)Process.GetCurrentProcess().Id;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid); if (pid == mine) return true; bool ok; if (!yes.TryGetValue(pid, out ok)) yes[pid] = ok = known.Contains(Name(Native.ProcessPath(pid)));
                if (ok) { asked++; Native.PostMessage(h, created, IntPtr.Zero, IntPtr.Zero); } return true;
            }, IntPtr.Zero);
        }
        static string Name(string path) { path = path ?? ""; return path.Substring(path.LastIndexOf('\\') + 1); }
        static void Settings(Func<string, RegistryKey, bool> each)
        {
            try
            {
                using (var all = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                    if (all != null) foreach (string n in all.GetSubKeyNames()) using (var k = all.OpenSubKey(n)) if (k != null && each(k.GetValue("ExecutablePath") as string, k)) return;
            }
            catch (Exception e) { Log.Error("tray, settings", e); }
        }
        // The user's own choice here or, without one, in Windows: beside the clock, or behind the arrow.
        static bool Promoted(TrayIcon i)
        {
            bool own; if (Features.Config.Tray.TryGetValue(i.Name, out own)) return own;
            bool yes = false; string exe = Name(i.Exe);
            Settings(delegate (string path, RegistryKey k)
            {
                if (!string.Equals(Name(path), exe, StringComparison.OrdinalIgnoreCase)) return false; Guid g; string s = k.GetValue("IconGuid") as string; object id = k.GetValue("UID"), on = k.GetValue("IsPromoted");
                bool same = i.Guid != Guid.Empty ? s != null && Guid.TryParse(s, out g) && g == i.Guid : id is int && (uint)(int)id == i.Id; if (same && on is int && (int)on == 1) yes = true; return yes;
            });
            return yes;
        }

        // ---------------------------------------------------------------- messages
        IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            try
            {
                if (m == 0x4A && l != IntPtr.Zero)
                {
                    long kind = Marshal.ReadIntPtr(l).ToInt64(); int size = Marshal.ReadInt32(l, 8); IntPtr p = Marshal.ReadIntPtr(l, 16);
                    if (kind == 0 && size >= 60) return Bar(w, l, size, p);
                    if (kind == 3 && size >= 40) { RECT r; if (Where(p, out r)) return new IntPtr(Marshal.ReadInt32(p, 4) == 1 ? (r.Left & 0xFFFF) | (r.Top << 16) : (r.Right & 0xFFFF) | (r.Bottom << 16)); }
                    IntPtr answer; bool sent = On(m, w, l, out answer);
                    if (sent && kind == 1 && size >= 964 && Marshal.ReadInt32(p) == 0x34753423)
                    {
                        // Asked by Call, a program adds an icon that Explorer still has; Explorer refuses, and takes the same as a change. Otherwise the program hears what Explorer said.
                        if (answer == IntPtr.Zero && Marshal.ReadInt32(p, 4) == 0) { Marshal.WriteInt32(p, 4, 1); try { sent = On(m, w, l, out answer); } finally { Marshal.WriteInt32(p, 4, 0); } }
                        if (sent && answer != IntPtr.Zero) Icon(p, size);
                    }
                    if (!First()) lost++; // Explorer can lift its window while it works on an icon, and the program sends the next message at once
                    return answer;
                }
                if (m == created && created != 0) { First(); return IntPtr.Zero; }
                if (m == 0x10) return IntPtr.Zero;                    // WM_CLOSE is not for us
                if (m == 0x111 || m == 0x112 || (m >= 0x400 && m < 0xC000)) return On(m, w, l); // meant for the taskbar
            }
            catch (Exception e) { Log.Error("tray message", e); }
            return TrayNative.DefWindowProc(h, m, w, l);
        }
        // What programs say to their button (ITaskbarList): 0x440 how far, 0x441 in what state. These and the other messages that carry only
        // numbers and windows go on to Explorer, so that its taskbar is right when it comes back. The rest carries memory made for one receiver and stays here.
        IntPtr Band(IntPtr h, uint m, IntPtr w, IntPtr l)
        {
            try
            {
                if (m == 0x440 || m == 0x441) TaskBand.Take(m, w, l.ToInt64(), ui);
                else if (Array.IndexOf(TaskBand.Extra, m) >= 0) { TaskBand.TakeExtra(m, w, l, ui); return IntPtr.Zero; }
                if (m >= 0x432 && m <= 0x448)
                {
                    IntPtr real = Native.TrayWindow(), to = real == IntPtr.Zero ? IntPtr.Zero : TrayNative.GetProp(real, BandName), r; if (to == IntPtr.Zero || to == band) return IntPtr.Zero;
                    if (m == 0x440 || m == 0x441) { Native.PostMessage(to, m, w, l); return IntPtr.Zero; }
                    return TrayNative.SendMessageTimeout(to, m, w, l, 2, 1000, out r) == IntPtr.Zero ? IntPtr.Zero : r;
                }
                if (m >= 0x400 && m < 0xC000) return IntPtr.Zero;
            }
            catch (Exception e) { Log.Error("tray, progress", e); }
            return TrayNative.DefWindowProc(h, m, w, l);
        }
        static IntPtr On(uint m, IntPtr w, IntPtr l) { IntPtr r; On(m, w, l, out r); return r; }
        // No reply is not a refusal: do not wait a second time or change our copy.
        static bool On(uint m, IntPtr w, IntPtr l, out IntPtr r)
        {
            IntPtr real = Native.TrayWindow(); if (real != IntPtr.Zero && TrayNative.SendMessageTimeout(real, m, w, l, 2, 4000, out r) != IntPtr.Zero) return true;
            r = IntPtr.Zero; return false;
        }

        // Reserving a screen edge and asking for the taskbar's place. The rectangle travels in memory made for one receiver: Explorer gets its own.
        //   0 size, 4 window, 8 callback, 12 edge, 16 rectangle, 32 parameter; 40 message, 48 shared memory, 56 the process it is for
        IntPtr Bar(IntPtr w, IntPtr l, int size, IntPtr p)
        {
            IntPtr shared = Marshal.ReadIntPtr(p, 48); if (shared == IntPtr.Zero) return On(0x4A, w, l);
            uint owner = (uint)Marshal.ReadInt32(p, 56), pid; IntPtr real = Native.TrayWindow(); if (real == IntPtr.Zero) return IntPtr.Zero; Native.GetWindowThreadProcessId(real, out pid);
            IntPtr from = TrayNative.SHLockShared(shared, owner); if (from == IntPtr.Zero) return On(0x4A, w, l);
            IntPtr theirs = IntPtr.Zero, body = IntPtr.Zero, head = IntPtr.Zero;
            try
            {
                var d = new byte[40]; Marshal.Copy(from, d, 0, 40); theirs = TrayNative.SHAllocShared(d, 40, pid); if (theirs == IntPtr.Zero) return On(0x4A, w, l);
                var b = new byte[size]; Marshal.Copy(p, b, 0, size); BitConverter.GetBytes(theirs.ToInt64()).CopyTo(b, 48); BitConverter.GetBytes(pid).CopyTo(b, 56);
                body = Marshal.AllocHGlobal(size); Marshal.Copy(b, 0, body, size); head = Marshal.AllocHGlobal(24); Marshal.WriteIntPtr(head, IntPtr.Zero); Marshal.WriteInt64(head, 8, size); Marshal.WriteIntPtr(head, 16, body);
                IntPtr answer = On(0x4A, w, head); IntPtr back = TrayNative.SHLockShared(theirs, pid); if (back != IntPtr.Zero) { Marshal.Copy(back, d, 0, 40); TrayNative.SHUnlockShared(back); Marshal.Copy(d, 0, from, 40); }
                return answer;
            }
            finally { TrayNative.SHUnlockShared(from); if (theirs != IntPtr.Zero) TrayNative.SHFreeShared(theirs, pid); Marshal.FreeHGlobal(body); Marshal.FreeHGlobal(head); }
        }

        static string Key(IntPtr window, uint id, Guid g) { return g != Guid.Empty ? g.ToString() : window + "/" + id; }
        static Guid Id(IntPtr p, int at) { var b = new byte[16]; Marshal.Copy(IntPtr.Add(p, at), b, 0, 16); return new Guid(b); }
        static string Words(IntPtr p, int at, int chars) { string s = Marshal.PtrToStringUni(IntPtr.Add(p, at), chars); int z = s.IndexOf('\0'); return z < 0 ? s : s.Substring(0, z); }
        static IntPtr Handle(IntPtr p, int at) { return new IntPtr(Marshal.ReadInt32(p, at)); }

        // Where an icon is: a program puts its window beside it.  0 magic, 4 question, 8 size, 16 window, 20 id, 24 guid
        bool Where(IntPtr p, out RECT r) { string k = Key(Handle(p, 16), (uint)Marshal.ReadInt32(p, 20), Id(p, 24)); lock (icons) return places.TryGetValue(k, out r); }

        // 0 magic, 4 what; 8 size, 12 window, 16 id, 20 flags, 24 message, 28 icon, 32 tip, 288 state, 292 its mask, 296 balloon, 808 version, 812 title, 940 kind, 944 guid, 960 its icon; 964 the program
        // Returns whether it is kept here.
        bool Icon(IntPtr p, int size)
        {
            if (Marshal.ReadInt32(p) != 0x34753423) return false; int what = Marshal.ReadInt32(p, 4); uint flags = (uint)Marshal.ReadInt32(p, 20); IntPtr window = Handle(p, 12); uint id = (uint)Marshal.ReadInt32(p, 16);
            Guid g = (flags & 0x20) != 0 ? Id(p, 944) : Guid.Empty; string k = Key(window, id, g); TrayIcon old; lock (icons) icons.TryGetValue(k, out old);
            if (old == null && g == Guid.Empty) lock (icons) { old = icons.Values.FirstOrDefault(i => i.Window == window && i.Id == id && window != IntPtr.Zero); if (old != null) k = old.Key; }
            if (what == 2) { if (old == null) return false; lock (icons) Drop(k); changed(); return true; }
            if (what == 4) { if (old == null) return false; var v = old.Copy(); v.Version = (uint)Marshal.ReadInt32(p, 808); lock (icons) icons[k] = v; changed(); return true; }
            if (what > 1 || (old == null && ((flags & 1) == 0 || !Native.IsWindow(window)))) return false;
            var n = old != null ? old.Copy() : new TrayIcon { Key = k, Guid = g }; n.Window = window; n.Id = id;
            if (old == null)
            {
                if (size >= 966) n.Exe = Words(p, 964, (size - 964) / 2); if (n.Exe == "") { uint pid; Native.GetWindowThreadProcessId(window, out pid); n.Exe = Native.ProcessPath(pid) ?? ""; }
                string s = g.ToString().ToUpperInvariant(); if (s.StartsWith("7820AE73") || s.StartsWith("7820AE74") || s.StartsWith("7820AE75") || s.StartsWith("7820AE76")) return false; // volume, network, battery, notifications: the bar has its own
                n.Shown = Promoted(n);
            }
            if ((flags & 1) != 0) n.Message = (uint)Marshal.ReadInt32(p, 24); if ((flags & 4) != 0) n.Tip = Words(p, 32, 128);
            if ((flags & 8) != 0 && (Marshal.ReadInt32(p, 292) & 1) != 0) n.Hidden = (Marshal.ReadInt32(p, 288) & 1) != 0;
            if ((flags & 2) != 0) n.Image = Picture(Handle(p, 28));
            lock (icons) { if (old == null) order.Add(k); icons[k] = n; } changed(); return true;
        }
        static BitmapSource Picture(IntPtr icon)
        {
            if (icon == IntPtr.Zero) return null; IntPtr mine = TrayNative.CopyIcon(icon); if (mine == IntPtr.Zero) return null; // the program may destroy it right after the call
            try { var b = Imaging.CreateBitmapSourceFromHIcon(mine, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); var c = new CachedBitmap(b, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); c.Freeze(); return c; }
            catch (Exception) { return null; } finally { TrayNative.DestroyIcon(mine); }
        }
    }

    static class TrayNative
    {
        public delegate IntPtr Proc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] public struct WNDCLASS { public uint Style; public Proc Proc; public int A, B; public IntPtr Instance, Icon, Cursor, Brush; public string Menu, Name; }
        [DllImport("user32.dll", EntryPoint = "RegisterClassW", CharSet = CharSet.Unicode, SetLastError = true)] public static extern ushort RegisterClass(ref WNDCLASS c);
        [DllImport("user32.dll", EntryPoint = "UnregisterClassW", CharSet = CharSet.Unicode)] public static extern bool UnregisterClass(string c, IntPtr mod);
        [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateWindowEx(uint ex, string c, string n, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr mod, IntPtr p);
        [DllImport("user32.dll")] public static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll", EntryPoint = "SetPropW", CharSet = CharSet.Unicode)] public static extern bool SetProp(IntPtr h, string n, IntPtr v);
        [DllImport("user32.dll", EntryPoint = "GetPropW", CharSet = CharSet.Unicode)] public static extern IntPtr GetProp(IntPtr h, string n);
        [DllImport("user32.dll", EntryPoint = "RemovePropW", CharSet = CharSet.Unicode)] public static extern IntPtr RemoveProp(IntPtr h, string n);
        [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] public static extern IntPtr DefWindowProc(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string n);
        [DllImport("user32.dll", EntryPoint = "SendMessageTimeoutW")] public static extern IntPtr SendMessageTimeout(IntPtr h, uint m, IntPtr w, IntPtr l, uint flags, uint ms, out IntPtr r);
        [DllImport("user32.dll", EntryPoint = "SendNotifyMessageW", SetLastError = true)] public static extern bool SendNotifyMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("user32.dll")] public static extern bool ChangeWindowMessageFilterEx(IntPtr h, uint m, uint action, IntPtr p);
        [DllImport("user32.dll")] public static extern IntPtr CopyIcon(IntPtr h);
        [DllImport("user32.dll")] public static extern bool DestroyIcon(IntPtr h);
        [DllImport("shlwapi.dll")] public static extern IntPtr SHAllocShared(byte[] d, uint size, uint pid);
        [DllImport("shlwapi.dll")] public static extern IntPtr SHLockShared(IntPtr h, uint pid);
        [DllImport("shlwapi.dll")] public static extern bool SHUnlockShared(IntPtr p);
        [DllImport("shlwapi.dll")] public static extern bool SHFreeShared(IntPtr h, uint pid);
    }
}
