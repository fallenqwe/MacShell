// One Launchpad for Win, the Dock, the menu bar and hot corners. Native Start remains available through Ctrl+Esc.
//   WinKey      notices the Windows key pressed alone. Combinations such as Win+E go on to Windows untouched.
//   StartPins   what is pinned, in start.txt; taken over from Start once.
//   StartWindow the panel.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MacShell
{
    public class StartModule : IModule
    {
        static StartModule current; StartWindow window; WinKey key; DispatcherTimer prewarm; bool stopped; Launcher launcher;

        // ---------------------------------------------------------------- for the other modules, UI thread only
        public static bool IsOpen { get { return current != null && current.window != null && current.window.IsOpen; } }
        // Only the screen where Win was pressed over a full-screen application is borrowed.
        internal static bool BarOn(MonitorInfo m)
        {
            return m != null && IsOpen && current.window.Above && current.window.Monitor.Device == m.Device
                && Features.Active("bar") && Features.Active("barOnWin");
        }
        internal static void ReturnFromSearch()
        {
            if (IsOpen) current.Guard(current.window.Front);
        }
        public static void Toggle()
        {
            var m = current;
            if (m == null) { Windows_(); return; }
            m.Request();
        }
        // The Windows key. With "winDock" the Dock comes alone over a full-screen program, which keeps the focus: a game that loses it leaves full screen.
        void Pressed()
        {
            if (!IsOpen && DockModule.ReturnToGame()) return;
            var m = IsOpen || !Features.Active("winDock") ? null : InFront();
            if (m != null && (IslandWindow.BackToGame() || DockModule.Peek(m))) return;
            Request();
        }
        // The monitor that the program in front covers.
        internal static MonitorInfo InFront()
        {
            var front = Native.GetForegroundWindow();
            IntPtr on = Native.MonitorFromWindow(front, 0); uint pid;
            Native.GetWindowThreadProcessId(front, out pid);
            // A flyout or a newly focused window can be on the same screen as a
            // full-screen game. Only lend the Dock to the foreground game itself.
            return MonitorInfo.All().FirstOrDefault(m => m.Handle == on && Shell.IsFullscreen(m) && Shell.Covers(front, pid, m));
        }
        void Request()
        {
            Shell.Claim(); failed = false; Guard(ToggleNow); if (failed) Windows_();
        }
        public static void Windows_() { WinKey.Allow(); Native.KeyCombo(0x11, 0x1B); } // Ctrl+Esc: Start of Windows itself
        public static void Dismiss() { var m = current; if (m != null && m.window != null) m.Guard(delegate { m.window.Close(false); }); }

        public void Start()
        {
            current = this; AppIndex.Acquire(); AppIndex.Changed += OnApps; StartNew.Changed += OnApps; Shell.DisplaysChanged += OnDisplays; Shell.FullscreenChanged += OnFullscreen; Features.Changed += OnFeatures;
            // Making the panel takes longer than it may need to appear.
            prewarm = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(2) }; prewarm.Tick += delegate { prewarm.Stop(); Guard(delegate { Make(); if (!window.IsOpen) window.Prepare(); }); }; prewarm.Start();
            var ui = Dispatcher.CurrentDispatcher; key = new WinKey(delegate
            {
                int at = Environment.TickCount; ui.BeginInvoke(DispatcherPriority.Send, new Action(delegate
                {
                    key.Taken(); if (stopped || unchecked(Environment.TickCount - at) > 1500) return; // the user has long given up
                    Pressed();
                }));
            }); key.Arm(true); listen = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) }; listen.Tick += delegate { Listen(); }; Shell.ExplorerRestarted += Listen; Listen();
        }
        public void Stop()
        {
            if (stopped) return; stopped = true; if (current == this) current = null; key.Dispose(); // first: the key is Windows' own again
            listen.Stop(); Shell.ExplorerRestarted -= Listen; if (launcher != null) launcher.Dispose();
            prewarm.Stop(); Features.Changed -= OnFeatures; AppIndex.Changed -= OnApps; StartNew.Changed -= OnApps; Shell.DisplaysChanged -= OnDisplays; Shell.FullscreenChanged -= OnFullscreen;
            Drop(); if (!Features.Active("mission")) MissionGlass.Clear(); AppIndex.Release();
        }
        bool failed;
        void Guard(Action a) { try { a(); } catch (Exception e) { Log.Error("start menu", e); failed = true; Drop(); } }
        void Drop() { var w = window; window = null; if (w != null) try { w.Dispose(); } catch (Exception e) { Log.Error("start menu stop", e); } }
        void Make() { if (window == null) window = new StartWindow(); }
        void Later() { prewarm.Stop(); prewarm.Start(); }
        void ToggleNow()
        {
            Make(); if (window.IsOpen) { window.Close(true); return; } if (IslandWindow.BackToGame()) return;
            if (MissionModule.IsOpen) { MissionModule.Toggle(); if (MissionModule.IsOpen) return; } // it is only just opening
            SpotlightModule.Dismiss(); NotesModule.Dismiss(); MenuBarModule.Dismiss(); window.Open(); if (!window.IsOpen) failed = true; AppIndex.Refresh();
        }
        void OnApps() { if (window == null) { Later(); return; } window.Old = true; if (IsOpen) Guard(window.Again); else Later(); }
        void OnFeatures()
        {
            if (window != null) { window.Old = true; if (IsOpen) Guard(window.Again); }
            if (window == null || (window.Light == Theme.Light && window.Full == Features.Config.Wanted("startFull"))) return;
            var restore = IsOpen ? window.Reopen() : null;
            Guard(Drop);
            if (restore == null) Later();
            else Guard(delegate { ToggleNow(); if (window != null) restore(window); });
        }
        // Over a game the panel itself may have caused the change: the game gave up the focus and with it its own resolution.
        void OnDisplays()
        {
            // Nothing but that: closed, the panel would give the focus back, the game would become full-screen again, and so on without end.
            if (IsOpen && window.Above && MonitorInfo.All().Any(window.Monitor.Same)) { window.Old = true; return; }
            bool again = IsOpen && window.Above; if (window != null) Guard(delegate { window.Close(false); }); if (window != null) window.Old = true; Later();
            if (again) { Shell.Claim(); Guard(ToggleNow); }
        }
        // A program that has become full-screen under the panel closes it; over one that already was, the panel was asked for.
        void OnFullscreen() { if (IsOpen && !window.Above && Shell.IsFullscreen(window.Monitor)) Guard(delegate { window.Close(false); }); }
        // Start of Windows has opened although nobody asked for it: the key press did not come to us. That happens when a program that
        // runs as administrator is in front, or when Windows has taken the hook away. Our panel comes instead; Start closes by itself.
        bool granted; DispatcherTimer listen;
        void OnLauncher(bool visible)
        {
            if (stopped) return;
            if (visible)
            {
                if (granted || WinKey.Take()) { granted = true; return; } if (!launcher.Visible) return; // gone again
                // While Start is open, Windows gives the focus to nobody else. Esc closes it; our panel opens when it is gone.
                replace = Environment.TickCount; Native.KeyCombo(0x1B); return;
            }
            granted = false; if (unchecked(Environment.TickCount - replace) > 1500) return; replace = Environment.TickCount - 100000;
            Shell.Claim(); failed = false; Guard(delegate { if (!IsOpen) ToggleNow(); if (IsOpen) window.Insist(); });
        }
        int replace = Environment.TickCount - 100000;
        // Right after logon Windows may not be ready for this yet, and a new Explorer does not know us.
        void Listen() { if (stopped) return; if (launcher != null) launcher.Dispose(); granted = false; launcher = new Launcher(OnLauncher); if (launcher.Works) listen.Stop(); else listen.Start(); }
    }

    // ==================================================================== Start of Windows opens
    // IAppVisibility, documented: tells when Start becomes visible, whatever has opened it.
    class Launcher : Launcher.IEvents, IDisposable
    {
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher; readonly Action<bool> changed; IVisibility source; uint cookie; bool done;
        public bool Works { get { return source != null && cookie != 0; } }
        public bool Visible { get { int v; return source != null && source.IsLauncherVisible(out v) == 0 && v != 0; } }
        static bool told;
        public Launcher(Action<bool> changed)
        {
            this.changed = changed;
            try { source = (IVisibility)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("7E5FE3D9-985F-4908-91F9-EE19F9FD1514"))); int e = source.Advise(this, out cookie); if (e != 0 && !told) { told = true; Log.Write("start menu: no word of Start, " + e.ToString("X")); } }
            catch (Exception e) { if (!told) Log.Error("start menu", e); told = true; Dispose(); }
        }
        int IEvents.AppVisibilityOnMonitorChanged(IntPtr monitor, int before, int now) { return 0; }
        int IEvents.LauncherVisibilityChange(int visible) { ui.BeginInvoke(DispatcherPriority.Send, new Action(delegate { if (!done) changed(visible != 0); })); return 0; }
        public void Dispose()
        {
            if (done) return; done = true;
            if (source == null) return;
            try { if (cookie != 0) source.Unadvise(cookie); }
            catch (Exception e) { Log.Error("start menu stop", e); }
            finally { Marshal.ReleaseComObject(source); source = null; }
        }

        [ComImport, Guid("2246EA2D-CAEA-4444-A3C4-6DE827E44313"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IVisibility
        {
            [PreserveSig] int GetAppVisibilityOnMonitor(IntPtr monitor, out int mode);
            [PreserveSig] int IsLauncherVisible(out int visible);
            [PreserveSig] int Advise(IEvents to, out uint cookie);
            [PreserveSig] int Unadvise(uint cookie);
        }
        [ComImport, ComVisible(true), Guid("6584CE6B-7D82-49C2-89C9-C6BC02BA8C38"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IEvents
        {
            [PreserveSig] int AppVisibilityOnMonitorChanged(IntPtr monitor, int before, int now);
            [PreserveSig] int LauncherVisibilityChange(int visible);
        }
    }

    // ==================================================================== the Windows key
    // A keyboard hook of the system (nothing is loaded into other programs), on its own thread that does nothing else, so keys are
    // never held up. It looks only at whether a key is the Windows key; nothing is kept or written down.
    // Windows opens Start when the key is let go and no other key came in between. So the release is held back and sent again after an
    // empty key press, which Windows then takes for a combination.
    class WinKey : IDisposable
    {
        public const int Mark = 0x4D534B; const ushort Empty = 0xE8; // a key code that nothing uses
        // Win+Tab was taken by Switch.cs, so this hook did not see that another key came in between.
        public static volatile bool Used;
        public static bool Blank() { var i = new INPUT[2]; for (int n = 0; n < 2; n++) { i[n].Type = 1; i[n].Extra = new IntPtr(Mark); i[n].Key = Empty; i[n].Flags = n == 0 ? 0u : 2u; } return SendInput(2, i, Marshal.SizeOf(typeof(INPUT))) == 2; }
        readonly Action pressed; readonly LookNative.HookProc proc; readonly Thread thread; Dispatcher disp; DispatcherTimer again; IntPtr handle; bool on, alone; readonly int size = Marshal.SizeOf(typeof(INPUT));

        public WinKey(Action pressed)
        {
            this.pressed = pressed; proc = Proc; var ready = new ManualResetEvent(false);
            thread = new Thread(delegate ()
            {
                disp = Dispatcher.CurrentDispatcher;
                // Windows takes a hook away without a word when it was once too slow, for example after sleep.
                again = new DispatcherTimer(TimeSpan.FromMinutes(1), DispatcherPriority.Normal, delegate { if (on && !Down()) { Off(); Set(); } }, disp); again.Stop();
                ready.Set(); Dispatcher.Run(); Off();
            }) { IsBackground = true, Name = "WinKey", Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.WaitOne(); ready.Dispose();
        }
        public void Arm(bool want) { disp.BeginInvoke(DispatcherPriority.Send, new Action(delegate { if (on == want) return; on = want; if (on) { Set(); again.Start(); } else { again.Stop(); Off(); } })); }
        void Set() { alone = false; handle = LookNative.SetWindowsHookEx(13, proc, LookNative.GetModuleHandle(null), 0); if (handle == IntPtr.Zero) Log.Write("start menu: no hook, error " + Marshal.GetLastWin32Error()); }
        void Off() { if (handle != IntPtr.Zero) LookNative.UnhookWindowsHookEx(handle); handle = IntPtr.Zero; }
        public void Dispose() { on = false; disp.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(1500); }
        // The UI thread has taken the press. While it does not, further presses go to Windows: the key is never dead.
        public void Taken() { waiting = false; }
        // Ctrl+Esc, or our own request: Start of Windows may open now.
        static int allowed = Environment.TickCount - 100000; public static void Allow() { allowed = Environment.TickCount; }
        public static bool Take() { bool a = unchecked(Environment.TickCount - allowed) < 5000; allowed = Environment.TickCount - 100000; return a; } // good for one time
        volatile bool waiting; int lastDown = Environment.TickCount - 100000;
        static bool Is(int k) { return (DockNative.GetAsyncKeyState(k) & 0x8000) != 0; }
        static bool Down() { return Is(0x5B) || Is(0x5C); }

        IntPtr Proc(int code, IntPtr w, IntPtr l)
        {
            if (code == 0) try { if (Marshal.ReadIntPtr(l, 16).ToInt64() != Mark && Handle(w.ToInt32(), Marshal.ReadInt32(l))) return new IntPtr(1); } catch { }
            return LookNative.CallNextHookEx(IntPtr.Zero, code, w, l);
        }
        bool Handle(int msg, int vk)
        {
            bool win = vk == 0x5B || vk == 0x5C, down = msg == 0x100 || msg == 0x104;
            if (!win) { if (down) { alone = false; if (vk == 0x1B && Is(0x11)) Allow(); } return DockModule.Key(vk, down); }
            // Held down it repeats; that changes nothing. After Win+L Windows may still take it for held down, so the time counts too.
            if (down) { int now = Environment.TickCount; bool repeat = Down() && unchecked(now - lastDown) < 1200; lastDown = now; if (!repeat) { alone = !Is(0x10) && !Is(0x11) && !Is(0x12); Used = false; } return false; }
            if (Used) { Used = false; alone = false; }
            if (!alone) return false; alone = false; if (waiting) return false;
            var i = new INPUT[3]; for (int n = 0; n < 3; n++) { i[n].Type = 1; i[n].Extra = new IntPtr(Mark); i[n].Key = n < 2 ? Empty : (ushort)vk; i[n].Flags = n == 0 ? 0u : n == 1 ? 2u : 3u; } // the Windows keys are "extended" ones
            if (SendInput(3, i, size) != 3) return false; // then Start opens as always
            waiting = true; pressed(); return true;
        }
        [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public ushort Key; [FieldOffset(10)] public ushort Scan; [FieldOffset(12)] public uint Flags; [FieldOffset(16)] public uint Time; [FieldOffset(24)] public IntPtr Extra; }
        [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] i, int size);
    }

    // ==================================================================== pinned programs
    class StartPin { public string Id, Folder; public List<string> Items; public bool IsFolder { get { return Items != null; } } } // Id: as in AppEntry
    static class StartPins
    {
        // One line for each: a program, "+name" begins a folder and "-" ends it.
        static string FileName { get { return Path.Combine(Log.Dir, "start.txt"); } }
        public static List<StartPin> List; // null until read or taken over
        public static bool Failed;         // the file is there but cannot be read just now; tried again at the next opening
        static bool importing; static readonly List<Action> waiting = new List<Action>();
        const string Head = "# MacShell";  // so that an empty list differs from a file that was lost

        static string Whole(string s) { return s != null && s.IndexOf('\0') < 0 && s.Trim().Length > 0 ? s : null; }
        public static void Load(Action done)
        {
            if (List != null) return;
            try
            {
                string s = Exchange.Read(FileName); Failed = false; string w = Whole(s); if (s != null && w == null) { Log.Write("start pins damaged, taking the copy"); try { w = Whole(Exchange.Read(FileName + ".bak")); } catch (IOException) { } }
                if (w != null) { List = Parse(w); return; }
            }
            catch (Exception e) { Log.Error("start pins", e); Failed = true; return; }
            if (!AppIndex.Loaded) return; waiting.Add(done); if (importing) return; importing = true; var ui = Dispatcher.CurrentDispatcher; var apps = AppIndex.All;
            var t = new Thread(delegate ()
            {
                List<string> l = null; try { l = Import(apps); } catch (Exception e) { Log.Error("start menu import", e); }
                bool real = l != null && l.Count > 0; if (!real) try { l = StartUsed.Find(apps).Take(16).Select(a => a.Id).ToList(); } catch (Exception) { l = new List<string>(); }
                ui.BeginInvoke(new Action(delegate { importing = false; var w = waiting.ToList(); waiting.Clear(); if (List == null) { List = l.Select(i => new StartPin { Id = i }).ToList(); if (real) Save(); } foreach (var a in w) a(); })); // not real: Windows is asked again at the next start
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Start();
        }
        internal static List<StartPin> Parse(string s)
        {
            var l = new List<StartPin>(); StartPin f = null;
            foreach (string x in s.Split('\n').Select(i => i.TrimEnd('\r')).Where(i => i.Length > 0 && i[0] != '#'))
                if (x[0] == '+') { f = new StartPin { Folder = x.Substring(1), Items = new List<string>() }; l.Add(f); } else if (x == "-") f = null; else if (f != null) f.Items.Add(x); else l.Add(new StartPin { Id = x });
            return l;
        }
        internal static string Write(List<StartPin> l) { var b = new StringBuilder(Head + "\r\n"); foreach (var p in l) if (p.IsFolder) { b.Append("+" + Regex.Replace(p.Folder, @"[\r\n]", " ") + "\r\n"); foreach (string i in p.Items) b.Append(i + "\r\n"); b.Append("-\r\n"); } else b.Append(p.Id + "\r\n"); return b.ToString(); }
        public static void Save() { if (List == null) return; try { Exchange.Write(FileName, Write(List), true); } catch (Exception e) { Log.Error("start pins", e); } }

        // The list that Windows itself gives out. It has no folders: what was in one stands in its place.
        static List<string> Import(List<AppEntry> apps)
        {
            string f = Path.Combine(Log.Dir, "start-import.json"); try { File.Delete(f); } catch { }
            using (var p = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -Command \"Export-StartLayout -Path '" + f.Replace("'", "''") + "'\"") { UseShellExecute = false, CreateNoWindow = true })) if (!p.WaitForExit(30000)) { try { p.Kill(); } catch { } return null; }
            if (!File.Exists(f)) return null; string s = File.ReadAllText(f, Encoding.UTF8); File.Delete(f); var l = new List<string>(); dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try
            {
                foreach (Match m in Regex.Matches(s, "\"(packagedAppId|desktopAppId|desktopAppLink)\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\""))
                {
                    string v = Regex.Replace(m.Groups[2].Value, @"\\(u[0-9a-fA-F]{4}|.)", x => x.Groups[1].Length == 5 ? ((char)Convert.ToInt32(x.Groups[1].Value.Substring(1), 16)).ToString() : x.Groups[1].Value); AppEntry a;
                    if (m.Groups[1].Value != "desktopAppLink") a = apps.FirstOrDefault(i => string.Equals(i.Id, v, StringComparison.OrdinalIgnoreCase));
                    else
                    {
                        v = Environment.ExpandEnvironmentVariables(v); string name = Path.GetFileNameWithoutExtension(v), target = null;
                        object link = null;
                        try { if (File.Exists(v)) { link = shell.CreateShortcut(v); target = (string)((dynamic)link).TargetPath; } }
                        catch (Exception) { }
                        finally { if (link != null) Marshal.ReleaseComObject(link); }
                        var same = apps.Where(i => string.Equals(i.Name, name, StringComparison.CurrentCultureIgnoreCase)).ToList();
                        a = same.FirstOrDefault(i => string.Equals(i.Target, target, StringComparison.OrdinalIgnoreCase)) ?? same.FirstOrDefault() ?? (string.IsNullOrEmpty(target) ? null : apps.FirstOrDefault(i => string.Equals(i.Target, target, StringComparison.OrdinalIgnoreCase)));
                    }
                    if (a != null && !l.Contains(a.Id)) l.Add(a.Id);
                }
            }
            finally { Marshal.ReleaseComObject((object)shell); }
            return l;
        }
    }

    // What the user starts most, from the counters that Windows keeps for its own Start menu.
    static class StartUsed
    {
        public static List<AppEntry> Find(List<AppEntry> apps)
        {
            var by = new Dictionary<AppEntry, double>(); var ids = new Dictionary<string, AppEntry>(StringComparer.OrdinalIgnoreCase); foreach (var a in apps) { ids[a.Id] = a; if (a.IsFile && !ids.ContainsKey(a.Target)) ids[a.Target] = a; }
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count"))
                if (k != null) foreach (string n in k.GetValueNames())
                    {
                        var b = k.GetValue(n) as byte[]; if (b == null || b.Length < 68) continue; string s = Turn(n); AppEntry a; if (!ids.TryGetValue(s, out a) && !ids.TryGetValue(Full(s), out a)) continue;
                        long t = BitConverter.ToInt64(b, 60); if (t <= 0) continue; double days; try { days = Math.Max(0, (DateTime.UtcNow - DateTime.FromFileTimeUtc(t)).TotalDays); } catch (ArgumentOutOfRangeException) { continue; }
                        double v = (BitConverter.ToInt32(b, 4) * 3 + Math.Min(600, BitConverter.ToUInt32(b, 12) / 60000.0)) * Math.Exp(-days / 10), o; by[a] = by.TryGetValue(a, out o) ? o + v : v;
                    }
            return by.Where(x => x.Value > 0.5).OrderByDescending(x => x.Value).Select(x => x.Key).ToList();
        }
        static string Turn(string s) { return new string(s.Select(c => c >= 'a' && c <= 'z' ? (char)('a' + (c - 'a' + 13) % 26) : c >= 'A' && c <= 'Z' ? (char)('A' + (c - 'A' + 13) % 26) : c).ToArray()); }
        // {folder}\rest as a path
        static string Full(string s)
        {
            Guid g; if (s.Length < 39 || s[0] != '{' || s[37] != '}' || !Guid.TryParse(s.Substring(0, 38), out g)) return s;
            IntPtr p; int hr = SHGetKnownFolderPath(ref g, 0x4000, IntPtr.Zero, out p);
            try { return hr == 0 ? Marshal.PtrToStringUni(p) + s.Substring(38) : s; } finally { Marshal.FreeCoTaskMem(p); }
        }
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
    }


    // Shared folders, search and system actions. Launcher.cs owns both window geometries.
    partial class StartWindow : IDisposable
    {
        const double CellW = 88, CellH = 94, Pic = 48, Side = 22;
        class Cell
        {
            public AppEntry App;
            public StartPin Pin;
            public string Where;
            public int Index, Row, Column;
            public Border View;
            public FrameworkElement Art;
            public string Name { get { return App != null ? App.Name : Pin.Folder; } }
        }

        readonly Grid cover;
        Border card; WrapPanel inside; StartPin open; TextBox title;
        List<Cell> inner = new List<Cell>();
        readonly Dictionary<string, AppEntry> known = new Dictionary<string, AppEntry>();
        readonly SpotFiles files = new SpotFiles();
        readonly DockWorker worker = new DockWorker();
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        List<SpotHit> hits = new List<SpotHit>(), found = new List<SpotHit>();
        int selected = -1, serial;
        bool moved, searching, noIndex;
        DockMenu menu;

        void Put(Panel to, List<Cell> l, Cell c)
        {
            var pic = Picture(Pic); pic.Source = IconOf(c.App);
            c.Art = pic;
            string name = c.Name;
            var text = new MacText { Text = name, TipWhenTrimmed = c.App == null || c.App.Note == null, FontFamily = Theme.Font, FontSize = Theme.CaptionSize, Foreground = Theme.Text, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, LineHeight = 14.5, MaxHeight = 29, Width = CellW - 8, Margin = new Thickness(0, 3, 0, 0) };
            c.View = new Border { Width = CellW - 4, Height = CellH - 4, CornerRadius = new CornerRadius(Theme.CardRadius), Background = Brushes.Transparent, Child = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Children = { pic, text } } }; pic.HorizontalAlignment = HorizontalAlignment.Center;
            AutomationProperties.SetName(c.View, name); if (c.App != null && c.App.Note != null) c.View.ToolTip = c.App.Name + " (" + c.App.Note + ")"; to.Children.Add(c.View); l.Add(c);
            c.View.MouseMove += delegate (object s, MouseEventArgs e) { if (pressed == c) { Drag(e.GetPosition(layer)); return; } POINT p; Native.GetCursorPos(out p); if (p.X == rest.X && p.Y == rest.Y) return; rest = p; Choose(c, false); };
            c.View.MouseLeave += delegate { if (chosen == c && pressed == null && menu == null) Choose(null, false); };
            c.View.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; if (!c.View.CaptureMouse()) return; pressed = c; pressAt = e.GetPosition(layer); pic.Opacity = Theme.PressOpacity; };
            c.View.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; if (pressed != c) return; bool was = dragging, over = c.View.IsMouseOver; Release(true); if (!was && over) Run(c); };
            c.View.LostMouseCapture += delegate { pic.Opacity = 1; if (pressed == c) Release(false); };
            c.View.MouseRightButtonUp += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; Choose(c, false); Menu(c); };
        }
        static Image Picture(double size) { var i = new Image { Width = size, Height = size }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality); return i; }
        static BitmapSource IconOf(AppEntry a) { return a.Big ?? a.Small; }
        void Choose(Cell c, bool show)
        {
            if (chosen == c) return;
            if (chosen != null && chosen.View != null) { chosen.View.Background = Brushes.Transparent; Motion.Lift(chosen.Art, false); }
            chosen = c;
            if (c == null || c.View == null) { Mark(); return; }
            c.View.Background = show ? Theme.FocusFill : Theme.Hover;
            if (show) c.View.BringIntoView(); else Motion.Lift(c.Art, true);
        }
        void Run(Cell c)
        {
            if (c.App == null) { Folder(c.Pin); return; }
            if (c.Where == "recent") { string f = c.App.Target; AppIndex.Do(c.App.Name, delegate { Native.Open(f, null, Path.GetDirectoryName(f)); }); } else AppIndex.Launch(c.App);
            Close(false);
        }

        // ---------------------------------------------------------------- a folder
        void Folder(StartPin f)
        {
            Shut(); open = f; inner = new List<Cell>(); Choose(null, false); int n = f.Items.Count(known.ContainsKey), cols = Math.Max(2, Math.Min((int)((width - 44) / CellW), n > 12 ? 6 : 4));
            title = new TextBox { Text = f.Folder, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Theme.Text, CaretBrush = Theme.Accent, SelectionBrush = Theme.Accent, FontFamily = Theme.Font, FontSize = 17, FontWeight = FontWeights.SemiBold, TextAlignment = TextAlignment.Center, MaxLength = 40, ContextMenu = null, FocusVisualStyle = null, MinWidth = 120, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            AutomationProperties.SetName(title, "Название папки"); title.LostKeyboardFocus += delegate { Rename(); };
            inside = new WrapPanel { ItemWidth = CellW, ItemHeight = CellH, Width = cols * CellW }; foreach (var a in f.Items.Where(known.ContainsKey).Select(i => known[i]).ToList()) Put(inside, inner, new Cell { App = a, Pin = f, Where = "folder" });
            card = new Border { CornerRadius = new CornerRadius(Theme.PanelRadius), Background = Theme.Duo(0xFF2E2E31, 0xFFF7F7F9), BorderBrush = Theme.Stroke, BorderThickness = new Thickness(1), Padding = new Thickness(16, 14, 16, 12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MaxHeight = Math.Min(520, height - 54),
                Child = new DockPanel { Children = { title, new ScrollViewer { Content = inside, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Focusable = false } } } }; DockPanel.SetDock(title, Dock.Top);
            cover.Children.Add(card); cover.Visibility = Visibility.Visible; Motion.Card.Play(card);
        }
        void Rename()
        {
            if (open == null || title == null) return; string s = title.Text.Trim(); if (s.Length == 0 || s == open.Folder) return; open.Folder = s; StartPins.Save();
            if (!disposed) RefreshGrid(true);
        }
        void Shut()
        {
            Rename(); open = null; title = null; card = null; inside = null;
            if (chosen != null && inner.Contains(chosen)) chosen = null;
            inner.Clear(); cover.Children.Clear(); cover.Visibility = Visibility.Collapsed;
            if (IsOpen) box.Focus();
        }
        // app: what is moved, null for a folder; from: its pin or its folder; into, or beside (its pin or folder, and which program there), or out of the folder.
        internal static void Move(string app, StartPin from, StartPin into, StartPin beside, string besideApp, bool after, bool outside)
        {
            var l = StartPins.List;
            if (app == null) { if (beside == null || beside == from) return; l.Remove(from); l.Insert(l.IndexOf(beside) + (after ? 1 : 0), from); return; }
            if (beside != null && besideApp == app) return;
            if (beside != null && beside.IsFolder && besideApp != null) { int o = beside.Items.IndexOf(app); if (o < 0) return; beside.Items.RemoveAt(o); beside.Items.Insert(beside.Items.IndexOf(besideApp) + (after ? 1 : 0), app); return; } // inside one folder
            if (into != null && into.IsFolder && into.Items.Contains(app)) return;
            if (outside) { int at = l.IndexOf(from) + 1; from.Items.Remove(app); l.Insert(at, new StartPin { Id = app }); Tidy(); return; }
            foreach (var p in l.ToList()) if (p.IsFolder) p.Items.Remove(app); else if (p.Id == app) l.Remove(p); // a program is pinned once
            if (into != null) { if (into.IsFolder) into.Items.Add(app); else { int at = l.IndexOf(into); l[at] = new StartPin { Folder = "Новая папка", Items = new List<string> { into.Id, app } }; } }
            else { int at = l.IndexOf(beside); l.Insert(at < 0 ? l.Count : at + (after ? 1 : 0), new StartPin { Id = app }); }
            Tidy();
        }
        // A folder with one program is that program.
        static void Tidy() { var l = StartPins.List; for (int i = l.Count - 1; i >= 0; i--) if (l[i].IsFolder && l[i].Items.Count < 2) { if (l[i].Items.Count == 0) l.RemoveAt(i); else l[i] = new StartPin { Id = l[i].Items[0] }; } }
        static bool Pinned(string id) { return StartPins.List != null && StartPins.List.Any(p => p.IsFolder ? p.Items.Contains(id) : p.Id == id); }

        // ---------------------------------------------------------------- menus
        void Menu(Cell c, bool keyboard = false)
        {
            var m = new List<DockMenu.Entry>(); var a = c.App;
            if (a == null)
            {
                m.Add(new DockMenu.Entry("Открыть папку", delegate { Folder(c.Pin); })); m.Add(new DockMenu.Entry("Переименовать", delegate { Folder(c.Pin); title.Focus(); title.SelectAll(); }));
                m.Add(new DockMenu.Entry("Разобрать папку", delegate { var l = StartPins.List; int i = l.IndexOf(c.Pin); if (i < 0) return; l.RemoveAt(i); l.InsertRange(i, c.Pin.Items.Select(x => new StartPin { Id = x })); StartPins.Save(); Fill(); }));
            }
            else if (c.Where == "recent")
            {
                m.Add(new DockMenu.Entry("Открыть", delegate { Run(c); })); m.Add(new DockMenu.Entry("Показать в Проводнике", delegate { AppIndex.Reveal(a.Target); Close(false); }));
            }
            else
            {
                m.Add(new DockMenu.Entry("Открыть", delegate { Run(c); }));
                if (a.New) m.Add(new DockMenu.Entry("Убрать из новых", delegate { StartNew.Seen(a.Id); }));
                if (a.IsFile) m.Add(new DockMenu.Entry("Запустить от имени администратора", delegate { AppIndex.Do(a.Name, delegate { Native.Open(a.Target, a.Args, Path.GetDirectoryName(a.Target), "runas"); }); Close(false); }));
                m.Add(null);
                if (c.Where == "folder") m.Add(new DockMenu.Entry("Убрать из папки", delegate { Move(a.Id, c.Pin, null, null, null, false, true); StartPins.Save(); Fill(); }));
                if (StartPins.List != null) m.Add(Pinned(a.Id) ? new DockMenu.Entry("Открепить", delegate { foreach (var p in StartPins.List.ToList()) if (p.IsFolder) p.Items.Remove(a.Id); else if (p.Id == a.Id) StartPins.List.Remove(p); Tidy(); StartPins.Save(); Fill(); }) : new DockMenu.Entry("Закрепить", delegate { StartPins.List.Add(new StartPin { Id = a.Id }); StartPins.Save(); Fill(); RevealPin(a.Id); }));
                if (a.IsFile) m.Add(new DockMenu.Entry("Показать в Проводнике", delegate { AppIndex.Reveal(a.Target); Close(false); }));
                m.Add(new DockMenu.Entry("Удалить программу…", delegate { Go("Параметры", "ms-settings:appsfeatures"); }));
            }
            if (keyboard)
            {
                Rect target = Place(c); Point q = layer.PointToScreen(new Point(target.X + target.Width / 2, target.Bottom));
                Show(m, (int)q.X, (int)q.Y);
            }
            else { POINT q; Native.GetCursorPos(out q); Show(m, q.X, q.Y); }
        }
        void Show(List<DockMenu.Entry> m, int cx, int bottom) { if (menu != null) menu.Dismiss(); menu = new DockMenu(m, hwnd, cx, bottom, Monitor, delegate { menu = null; }); }
        void Go(string name, string what) { AppIndex.Do(name, delegate { Native.Open(what, null, null); }); Close(false); }

        readonly MacText who = MenuBarModule.Label("", 13); readonly Border face = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Margin = new Thickness(0, 0, 10, 0) };
        FrameworkElement Footer()
        {
            // Leave the six actions clear even with a long display name.
            who.MaxWidth = 215; who.TextTrimming = TextTrimming.CharacterEllipsis; who.TipWhenTrimmed = true;
            face.Background = Theme.Hover; var glyph = MenuBarModule.Glyph("\uE77B", 15); glyph.HorizontalAlignment = HorizontalAlignment.Center; face.Child = glyph;
            var user = new MenuBarModule.FlatButton(new StackPanel { Orientation = Orientation.Horizontal, Children = { face, who } }, new Thickness(8, 4, 14, 4), 10) { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(user, "Учётная запись");
            user.Click += delegate { Up(user, new List<DockMenu.Entry> { new DockMenu.Entry("Параметры учётной записи", delegate { Go("Параметры", "ms-settings:yourinfo"); }), null, new DockMenu.Entry("Заблокировать экран", delegate { Close(false); MenuBarModule.Power("lock"); }), new DockMenu.Entry("Завершить сеанс…", delegate { Close(false); MenuBarModule.Power("out"); }) }); };
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            Action<string, string, string> place = (icon, name, what) => { var b = Button(icon, name); b.Click += delegate { Go(name, what); }; row.Children.Add(b); };
            place("\uE8A5", "Документы", "shell:Personal"); place("\uE896", "Загрузки", "shell:Downloads"); place("\uE91B", "Изображения", "shell:My Pictures"); place("\uE8B7", "Личная папка", "shell:UsersFilesFolder"); place("\uE713", "Параметры Windows", "ms-settings:");
            var power = Button("\uE7E8", "Питание"); row.Children.Add(power);
            power.Click += delegate { Up(power, new List<DockMenu.Entry> { new DockMenu.Entry("Спящий режим", delegate { Close(false); MenuBarModule.Power("sleep"); }), new DockMenu.Entry("Перезагрузить…", delegate { Close(false); MenuBarModule.Power("restart"); }), new DockMenu.Entry("Выключить…", delegate { Close(false); MenuBarModule.Power("off"); }) }); };
            var g = new Grid { Margin = new Thickness(4, 0, 4, 0) }; g.Children.Add(user); g.Children.Add(row); return g;
        }
        static MenuBarModule.FlatButton Button(string icon, string name) { var t = MenuBarModule.Glyph(icon, 16); t.HorizontalAlignment = HorizontalAlignment.Center; var b = new MenuBarModule.FlatButton(t, new Thickness(0), Theme.ControlRadius) { Width = 38, Height = 38, Margin = new Thickness(2, 0, 2, 0), ToolTip = name }; AutomationProperties.SetName(b, name); return b; }
        void Up(FrameworkElement b, List<DockMenu.Entry> m) { var p = b.PointToScreen(new Point(b.ActualWidth / 2, 0)); Show(m, (int)p.X, (int)p.Y - 4); }
        // The name and the picture of the account.
        void Person()
        {
            if (preview) { who.Text = "Алексей"; return; }
            worker.Post(delegate
            {
                string name = Environment.UserName; BitmapSource b = null;
                try
                {
                    IntPtr p; if (NetUserGetInfo(null, name, 10, out p) == 0)
                        try { string s = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p, 3 * IntPtr.Size)); if (!string.IsNullOrWhiteSpace(s)) name = s; }
                        finally { NetApiBufferFree(p); }
                }
                catch (Exception e) { Log.Error("start menu", e); }
                try
                {
                    string sid, f; using (var user = System.Security.Principal.WindowsIdentity.GetCurrent()) sid = user.User.Value;
                    using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\AccountPicture\Users\" + sid)) f = k == null ? null : new[] { "Image96", "Image192", "Image208", "Image448" }.Select(n => k.GetValue(n) as string).FirstOrDefault(n => n != null && File.Exists(n));
                    if (f != null) { var i = new BitmapImage(); i.BeginInit(); i.CacheOption = BitmapCacheOption.OnLoad; i.UriSource = new Uri(f); i.EndInit(); i.Freeze(); b = DockIcons.Resize(i, 64, 64); }
                }
                catch (Exception e) { Log.Error("start menu picture", e); }
                ui.BeginInvoke(new Action(delegate { if (disposed) return; who.Text = name; if (b != null) { face.Child = null; var i = new ImageBrush(b); RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality); face.Background = i; } }));
            });
        }
        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)] static extern int NetUserGetInfo(string server, string user, int level, out IntPtr p);

        [DllImport("netapi32.dll")] static extern int NetApiBufferFree(IntPtr p);
        void Home()
        {
            Shut(); found.Clear(); noIndex = searching = false; hits.Clear(); selected = -1; list.ClearResults();
            Choose(null, false); SearchMode(false);
        }
        void Find()
        {
            string q = box.Text.Trim(); int n = ++serial; if (q.Length == 0) { Home(); return; } if (open != null) Shut();
            searching = !preview && SpotWindow.AsksFiles(q); if (!searching) found.Clear(); Show(q);
            if (searching) files.Find(q, delegate (List<SpotHit> l, bool failed)
            {
                if (n != serial || !IsOpen) return; searching = false; noIndex = failed; found = l; Show(q);
                files.Icons(l, (int)Math.Round(28 * Monitor.Scale), delegate { if (n == serial && IsOpen) SpotRows.Thumbnails(l); });
            });
        }
        void Show(string q)
        {
            string was = moved && selected >= 0 && selected < hits.Count ? hits[selected].Key : null;
            hits = SpotWindow.Gather(q, found, searching, noIndex);
            SearchMode(true);
            int at = was == null ? -1 : hits.FindIndex(h => h.Key == was); if (at < 0) moved = false;
            int next = at >= 0 ? at : hits.FindIndex(h => h.Auto);
            list.Update(hits, next);
            selected = -1; Select(next, at >= 0); if (at < 0) results.ScrollToTop();
        }
        void Select(int i, bool show)
        {
            if (i == selected) return; if (selected >= 0 && selected < hits.Count) SpotRows.Paint(hits[selected], false); selected = i; if (i < 0) return; SpotRows.Paint(hits[i], true); if (show) { if (i == 0) results.ScrollToTop(); else hits[i].Row.BringIntoView(); }
        }
        void Run(SpotHit h, bool reveal)
        {
            if (reveal) { if (h.File == null) { System.Media.SystemSounds.Beep.Play(); return; } AppIndex.Reveal(h.File); Close(false); return; }
            h.Run(); Close(h.Key == "="); // after the calculator the user goes on where he was
        }

        // ---------------------------------------------------------------- keys
        void OnKey(object s, KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key; bool plain = Keyboard.Modifiers == ModifierKeys.None;
            if (key == Key.Escape && Above && MenuBarModule.DismissPanel(Monitor)) { e.Handled = true; return; }
            if (key == Key.F11 && plain) { e.Handled = true; if (!e.IsRepeat) ChangeView(); return; }
            if (title != null && title.IsKeyboardFocused) { if (key == Key.Enter || key == Key.Escape) { e.Handled = true; if (key == Key.Escape) title.Text = open.Folder; Rename(); box.Focus(); } return; }
            if (key == Key.Escape) { e.Handled = true; if (menu != null) menu.Dismiss(); else if (pressed != null || down) CancelGesture(); else if (open != null) Shut(); else if (box.Text.Length > 0) box.Text = ""; else Close(true); return; }
            if (results.Visibility == Visibility.Visible)
            {
                if (key == Key.Down || (key == Key.Tab && plain)) { e.Handled = true; if (hits.Count > 0) { moved = true; Select(Math.Min(hits.Count - 1, selected + 1), true); } }
                else if (key == Key.Up || key == Key.Tab) { e.Handled = true; if (selected > 0) { moved = true; Select(selected - 1, true); } }
                else if (key == Key.Enter) { e.Handled = true; if (selected >= 0 && selected < hits.Count) Run(hits[selected], (Keyboard.Modifiers & ModifierKeys.Control) != 0); }
                return;
            }
            if (open == null) { BrowseKeys(e, key, plain); return; }
            var l = inner; int at = chosen == null ? -1 : l.IndexOf(chosen);
            if (key == Key.Enter) { e.Handled = true; if (at >= 0) Run(l[at]); return; }
            if (l.Count == 0 || !(key == Key.Left || key == Key.Right || key == Key.Up || key == Key.Down || key == Key.Tab)) return; e.Handled = true; if (at < 0) { Choose(l[0], true); return; }
            if (key == Key.Left || (key == Key.Tab && !plain)) { if (at > 0) Choose(l[at - 1], true); return; } if (key == Key.Right || key == Key.Tab) { if (at < l.Count - 1) Choose(l[at + 1], true); return; }
            // The nearest one in the next row, whatever section that is in.
            var r = Place(l[at]); var rows = l.Select(c => new { c, p = Place(c) }).Where(x => key == Key.Down ? x.p.Y > r.Y + 10 : x.p.Y < r.Y - 10).ToList(); if (rows.Count == 0) return;
            double y = key == Key.Down ? rows.Min(x => x.p.Y) : rows.Max(x => x.p.Y); Choose(rows.Where(x => Math.Abs(x.p.Y - y) < 2).OrderBy(x => Math.Abs(x.p.X - r.X)).First().c, true);
        }

        // ---------------------------------------------------------------- for the tests
        internal FrameworkElement Face { get { return panel; } } internal void Type(string s) { box.Text = s; } internal List<SpotHit> Hits { get { return hits; } } internal IntPtr Handle { get { return hwnd; } }
        internal string Where(string name)
        {
            var c = (open != null ? inner : cells).FirstOrDefault(i => i.Name == name);
            if (c == null) return "-";
            Rect r = Place(c); var p = layer.PointToScreen(new Point(r.Left + r.Width / 2, r.Top + r.Height / 2));
            return (int)p.X + "," + (int)p.Y + " " + c.Where;
        }
        internal void OpenFolder(string name) { Folder(StartPins.List.First(p => p.Folder == name)); }
    }
}
