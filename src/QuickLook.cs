// macOS Quick Look for File Explorer and the desktop.
// UI thread:        QuickLookModule, LookWindow.
// "LookHook":       owns the keyboard hook, which exists only while Explorer, the desktop or the preview is in front.
// "LookSelection":  STA, asks Explorer for the selected item through its documented COM interfaces.
// "LookLoad":       one short STA thread per previewed file.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32.SafeHandles;

namespace MacShell
{
    public class QuickLookModule : IModule
    {
        Dispatcher ui; LookHook hook; LookSelection selection; LookWindow window;
        DispatcherTimer poll, again, tidy; IntPtr armed, source, seen; uint lastInput; int settle, idle, pendingSince; bool pendingOpen, stopped;
        LookItem current;

        public void Start()
        {
            ui = Dispatcher.CurrentDispatcher;
            hook = new LookHook(ui) { Space = OnSpace, Escape = Close, Enter = OnEnter, Moved = delegate { settle = 3; Ask(); } };
            selection = new LookSelection(delegate (LookItem i) { ui.BeginInvoke(new Action(delegate { OnSelection(i); })); });
            poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            poll.Tick += delegate { Poll(); };
            again = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            again.Tick += delegate { again.Stop(); Evaluate(); };
            // Pictures and media live in unmanaged memory the garbage collector does not see, so ask it once after use.
            tidy = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            tidy.Tick += delegate { tidy.Stop(); if (window == null) ThreadPool.QueueUserWorkItem(delegate { GC.Collect(); GC.WaitForPendingFinalizers(); }); };
            Shell.ForegroundChanged += OnForeground;
            Shell.FullscreenChanged += OnFullscreen;
            Shell.WindowsChanged += OnWindows;
            Shell.DisplaysChanged += Close;
            Shell.ExplorerRestarted += OnExplorerRestarted; Features.Changed += OnFeatures;
            if (Application.Current != null) Application.Current.Activated += OnOwnActivated;
            Evaluate();
        }

        public void Stop()
        {
            if (stopped) return; stopped = true;
            Shell.ForegroundChanged -= OnForeground; if (again != null) again.Stop();
            Shell.FullscreenChanged -= OnFullscreen;
            Shell.WindowsChanged -= OnWindows;
            Shell.DisplaysChanged -= Close;
            Shell.ExplorerRestarted -= OnExplorerRestarted; Features.Changed -= OnFeatures;
            if (Application.Current != null) Application.Current.Activated -= OnOwnActivated;
            if (poll != null) poll.Stop();
            if (hook != null) hook.Dispose();
            if (window != null) { window.Destroy(); window = null; }
            if (selection != null) selection.Dispose();
            if (tidy != null) tidy.Stop();
        }

        void OnOwnActivated(object s, EventArgs e) { Evaluate(); }
        bool light = Theme.Light;
        void OnFeatures() { if (light == Theme.Light) return; light = Theme.Light; if (window != null) Close(); } // its colours are those of the moment it was opened
        void OnExplorerRestarted() { selection.Restart(); hook.HasSelection = pendingOpen = false; Evaluate(); Ask(); }

        void OnFullscreen()
        {
            Evaluate();
            if (window == null) return;
            var m = window.Handle == IntPtr.Zero ? window.Monitor : Screen(window.Handle, true);
            if (m == null || Shell.IsFullscreen(m)) window.Destroy();
        }

        // The event can come before the switch is complete, and restoring a minimized window may send none; hence the second look here and in OnWindows.
        void OnForeground() { Evaluate(); again.Stop(); again.Start(); }

        void OnWindows()
        {
            Evaluate();
            if (window != null && source != IntPtr.Zero && (!Native.IsWindow(source) || !Native.IsWindowVisible(source) || Native.IsIconic(source))) Close();
        }

        // Decides whether the hook may exist right now.
        void Evaluate()
        {
            if (stopped) return;
            IntPtr fg = seen = Native.GetForegroundWindow();
            bool preview = window != null && fg == window.Handle && fg != IntPtr.Zero;
            // Null happens for a moment during a switch: no hook then, but the preview keeps its place until the next real window.
            var m = preview || LookNative.IsExplorer(fg) ? Screen(fg, preview) : null;
            IntPtr target = m != null && !Shell.IsFullscreen(m) ? fg : IntPtr.Zero;
            if (target != armed || (target != IntPtr.Zero && hook.Dropped))
            {
                armed = target;
                hook.Arm(target, preview);
                if (target != IntPtr.Zero && !preview) { settle = 3; Ask(); }
                else if (target == IntPtr.Zero) { selection.Forget(); if (fg != IntPtr.Zero) pendingOpen = false; }
            }
            if (window != null && fg != IntPtr.Zero) window.SetTop(target != IntPtr.Zero, fg);
            if (m != null || fg == IntPtr.Zero) { if (!poll.IsEnabled) poll.Start(); } else poll.Stop();
        }

        // The desktop spans all monitors, so use the pointer there.
        static MonitorInfo Screen(IntPtr h, bool preview)
        {
            IntPtr mon;
            if (preview || Native.Class(h) == "CabinetWClass" || !Native.GetCursorPos(out POINT p)) mon = Native.MonitorFromWindow(h, 2);
            else { var r = new RECT { Left = p.X, Top = p.Y, Right = p.X + 1, Bottom = p.Y + 1 }; mon = LookNative.MonitorFromRect(ref r, 2); }
            foreach (var m in MonitorInfo.All()) if (m.Handle == mon) return m;
            return null;
        }

        // Runs only while Explorer is in front; does real work only after user input.
        void Poll()
        {
            uint t = LookNative.LastInput();
            if (Native.GetForegroundWindow() != seen || hook.Dropped || t != lastInput) Evaluate();
            if (t != lastInput) { lastInput = t; settle = 3; }
            if (armed == IntPtr.Zero) return;
            if (settle > 0) { idle = 0; settle--; Ask(); }
            else if (!hook.HasSelection && ++idle >= 20) { idle = 0; Ask(); } // "show in folder" selects a file without any input
            if (selection.Stuck) { Log.Write("look: selection query timed out"); selection.Restart(true); hook.HasSelection = false; pendingOpen = false; }
        }

        void Ask()
        {
            if (armed != IntPtr.Zero && (window == null || armed != window.Handle)) selection.Ask(armed);
        }

        void OnSelection(LookItem i)
        {
            if (stopped || i.Owner != armed) return;
            hook.HasSelection = i.Path != null;
            if (i.Path == null) { pendingOpen = false; return; }
            if (pendingOpen)
            {
                pendingOpen = false;
                if (unchecked(Environment.TickCount - pendingSince) < 2000) Open(i);
            }
            else if (window != null && (current == null || !string.Equals(current.Path, i.Path, StringComparison.OrdinalIgnoreCase)))
            {
                current = i; source = i.Owner; window.Show(i);
            }
        }

        void OnSpace()
        {
            if (stopped) return;
            if (window != null) { Close(); return; }
            pendingOpen = true; pendingSince = Environment.TickCount; Ask();
        }

        void OnEnter() { if (window != null) window.OpenFile(); }

        void Open(LookItem i)
        {
            var info = Screen(i.Owner, false); if (info == null || Shell.IsFullscreen(info)) return;
            current = i; source = i.Owner;
            var w = new LookWindow(info);
            w.Gone += delegate { if (window == w) { window = null; current = null; hook.PreviewOpen = false; tidy.Stop(); tidy.Start(); Evaluate(); } };
            window = w; hook.PreviewOpen = true; tidy.Stop();
            Log.Write("look: open");
            w.Show(i);
        }

        void Close()
        {
            if (window == null) return;
            var w = window; window = null; current = null; hook.PreviewOpen = false; pendingOpen = false;
            Log.Write("look: close");
            w.FadeOut();
            tidy.Stop(); tidy.Start();
            Evaluate();
        }
    }

    class LookItem { public IntPtr Owner; public string Path, Name; public bool FileSystem; }

    static class LookNative
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public RECT CaretRect; }
        [StructLayout(LayoutKind.Sequential)] struct LASTINPUTINFO { public int Size; public uint Time; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 4)]
        public struct FINDDATA
        {
            public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow, Reserved0, Reserved1;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string Alt;
        }
        [StructLayout(LayoutKind.Sequential, Pack = 4)] public struct FILEATTR { public uint Attributes; public long Created, Accessed, Written; public uint SizeHigh, SizeLow; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct SHFILEINFO { public IntPtr Icon; public int Index; public uint Attr; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string Type; }
        public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint tid, ref GUITHREADINFO i);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint f);
        [DllImport("user32.dll")] public static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
        [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LASTINPUTINFO i);
        [DllImport("user32.dll")] public static extern int GetMessagePos();
        [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll", SetLastError = true)] public static extern IntPtr SetWindowsHookEx(int id, HookProc p, IntPtr mod, uint tid);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string n);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern SafeFileHandle CreateFile(string n, uint access, uint share, IntPtr sec, uint disp, uint flags, IntPtr t);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool GetFileAttributesEx(string n, int level, out FILEATTR a);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr FindFirstFileEx(string n, int level, out FINDDATA d, int op, IntPtr filter, int flags);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern bool FindNextFile(IntPtr h, out FINDDATA d);
        [DllImport("kernel32.dll")] public static extern bool FindClose(IntPtr h);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SHGetFileInfo(string n, uint attr, ref SHFILEINFO i, int size, uint flags);
        [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int a, int b, int c, int d);
        [DllImport("dwmapi.dll")] static extern int DwmEnableBlurBehindWindow(IntPtr h, ref BLUR b);
        [StructLayout(LayoutKind.Sequential)] struct BLUR { public int Flags, Enable; public IntPtr Region; public int Max; }

        public static bool IsExplorer(IntPtr h)
        {
            if (h == IntPtr.Zero) return false;
            string c = Native.Class(h);
            return c == "CabinetWClass" || c == "Progman" || (c == "WorkerW" && Native.FindWindowEx(h, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero);
        }
        public static uint LastInput() { var i = new LASTINPUTINFO { Size = 8 }; GetLastInputInfo(ref i); return i.Time; }

        // Lets the window have real per-pixel transparency without being a layered window.
        public static void AllowTransparency(IntPtr h)
        {
            var b = new BLUR { Flags = 3, Enable = 1, Region = CreateRectRgn(0, 0, -1, -1) };
            try { DwmEnableBlurBehindWindow(h, ref b); } finally { Native.DeleteObject(b.Region); }
        }

        public static string Long(string p)
        {
            if (p.StartsWith(@"\\?\")) return p;
            return p.StartsWith(@"\\") ? @"\\?\UNC\" + p.Substring(2) : @"\\?\" + p;
        }
        public static bool Attributes(string path, out FILEATTR a) { return GetFileAttributesEx(Long(path), 0, out a); }
        // Shares everything, so the file can still be renamed or deleted, and never recalls cloud content.
        public static FileStream Open(string path)
        {
            var h = CreateFile(Long(path), 0x80000000, 7, IntPtr.Zero, 3, 0x00100000, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            try { return new FileStream(h, FileAccess.Read, 65536); } catch { h.Dispose(); throw; }
        }
        // WPF gives every thread that touches a bitmap a dispatcher, whose hidden window and atom outlive the thread unless shut down.
        public static void EndThread() { var d = Dispatcher.FromThread(Thread.CurrentThread); if (d != null) d.InvokeShutdown(); }
        public static string TypeName(string path, uint attr)
        {
            var i = new SHFILEINFO(); // by extension only, the file is not opened
            return SHGetFileInfo(path, attr, ref i, Marshal.SizeOf(typeof(SHFILEINFO)), 0x410) == IntPtr.Zero ? "" : i.Type;
        }
    }

    // ---------------------------------------------------------------- keyboard

    class LookHook : IDisposable
    {
        public Action Space, Escape, Enter, Moved;
        public volatile bool PreviewOpen, HasSelection;
        public volatile bool Dropped; // the hook thread removed the hook by itself
        readonly Dispatcher ui; readonly LookNative.HookProc proc; readonly Thread thread; Dispatcher disp;
        volatile IntPtr armed; volatile bool armedPreview, disposed;
        IntPtr handle; DispatcherTimer watch; bool spaceDown, spaceEaten, escEaten, enterEaten; int lastSpace, lastType;

        public LookHook(Dispatcher ui)
        {
            this.ui = ui; proc = Proc; lastType = Environment.TickCount - 100000;
            var ready = new ManualResetEvent(false);
            thread = new Thread(delegate () { disp = Dispatcher.CurrentDispatcher; watch = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Send, delegate { Watch(); }, disp); watch.Stop(); ready.Set(); Dispatcher.Run(); Remove(); }) { IsBackground = true, Name = "LookHook", Priority = ThreadPriority.Highest };
            thread.SetApartmentState(ApartmentState.STA); thread.Start(); ready.WaitOne(); ready.Dispose();
        }

        // Zero removes the hook. Handling stops at once; the hook itself goes a moment later.
        public void Arm(IntPtr h, bool preview)
        {
            HasSelection = false; armedPreview = preview; armed = h; Dropped = false;
            disp.BeginInvoke(DispatcherPriority.Send, new Action(Sync));
        }
        void Sync()
        {
            if (armed == IntPtr.Zero || disposed) { Remove(); return; }
            if (Native.GetForegroundWindow() != armed) { Remove(); Dropped = true; return; }
            if (handle != IntPtr.Zero) return;
            spaceDown = spaceEaten = escEaten = enterEaten = false;
            handle = LookNative.SetWindowsHookEx(13, proc, LookNative.GetModuleHandle(null), 0); // WH_KEYBOARD_LL
            if (handle != IntPtr.Zero) watch.Start();
            Log.Write(handle != IntPtr.Zero ? "look: hook installed" : "look: hook failed " + Marshal.GetLastWin32Error());
        }
        // Safety net for when the UI thread is busy: nothing else may be in front while the hook exists.
        void Watch()
        {
            if (handle == IntPtr.Zero || Native.GetForegroundWindow() == armed) return;
            Remove(); Dropped = true;
        }
        void Remove()
        {
            watch.Stop();
            if (handle == IntPtr.Zero) return;
            LookNative.UnhookWindowsHookEx(handle); handle = IntPtr.Zero; Log.Write("look: hook removed");
        }
        public void Dispose()
        {
            disposed = true; armed = IntPtr.Zero;
            disp.BeginInvokeShutdown(DispatcherPriority.Send); thread.Join(1500);
        }

        IntPtr Proc(int code, IntPtr w, IntPtr l)
        {
            if (code == 0) { try { if (Handle(w.ToInt32(), Marshal.ReadInt32(l))) return new IntPtr(1); } catch { } }
            return LookNative.CallNextHookEx(IntPtr.Zero, code, w, l);
        }

        // true = the key is ours and Explorer must not see it.
        bool Handle(int msg, int vk)
        {
            if (msg == 0x101 || msg == 0x105)
            {
                bool eaten = false;
                if (vk == 0x20) { eaten = spaceEaten; spaceDown = spaceEaten = false; }
                else if (vk == 0x1B) { eaten = escEaten; escEaten = false; }
                else if (vk == 0x0D) { eaten = enterEaten; enterEaten = false; }
                return eaten;
            }
            if (msg != 0x100) return false;
            IntPtr a = armed; if (a == IntPtr.Zero) return false;
            if (Native.GetForegroundWindow() != a) { disp.BeginInvoke(DispatcherPriority.Send, new Action(Watch)); return false; }
            if (vk == 0x71 || vk == 0x2E) LookLoader.StopScans(); // F2, Delete: an open folder scan would block them
            int now = Environment.TickCount;

            if (vk == 0x20)
            {
                bool repeat = spaceDown && unchecked(now - lastSpace) < 1200;
                lastSpace = now; spaceDown = true;
                if (repeat) return spaceEaten;
                spaceEaten = false;
                if (Mods()) return false;
                if (armedPreview) { Post(Space); return spaceEaten = true; }
                if (unchecked(now - lastType) < 1000) { lastType = now; return false; } // "my file" typed to select
                if (!PreviewOpen && !HasSelection) return false;
                if (!Free(a)) return false;
                Post(Space); return spaceEaten = true;
            }
            if (vk == 0x1B)
            {
                escEaten = false;
                if (!PreviewOpen || Mods() || (!armedPreview && !Free(a))) return false;
                Post(Escape); return escEaten = true;
            }
            if (vk == 0x0D)
            {
                // Explorer opens the selected file by itself on Enter; the preview only gets out of the way.
                enterEaten = false;
                if (!PreviewOpen || Mods()) return false;
                if (armedPreview) { Post(Enter); return enterEaten = true; }
                if (Free(a)) Post(Escape);
                return false;
            }
            if (IsText(vk) && !Mods(false)) lastType = now;
            if (PreviewOpen) Post(Moved);
            return false;
        }

        void Post(Action a) { ui.BeginInvoke(DispatcherPriority.Input, a); }
        static bool Down(int vk) { return LookNative.GetAsyncKeyState(vk) < 0; }
        static bool Mods(bool shift = true) { return Down(0x11) || Down(0x12) || Down(0x5B) || Down(0x5C) || (shift && Down(0x10)); }
        static bool IsText(int vk) { return (vk >= 0x30 && vk <= 0x5A) || (vk >= 0x60 && vk <= 0x6F) || (vk >= 0xBA && vk <= 0xC0) || (vk >= 0xDB && vk <= 0xE2) || vk == 0xE7; }

        // True only when the keyboard focus is certainly on the file list, judged by live Win32 state. Renaming focuses an Edit;
        // the address box, the search box, the toolbar and the Windows 11 context menu focus an InputSiteWindowClass; classic menus set a flag.
        bool Free(IntPtr top)
        {
            var g = new LookNative.GUITHREADINFO { Size = Marshal.SizeOf(typeof(LookNative.GUITHREADINFO)) };
            uint pid; uint tid = Native.GetWindowThreadProcessId(top, out pid);
            if (!LookNative.GetGUIThreadInfo(tid, ref g) || g.Focus == IntPtr.Zero) return false;
            if ((g.Flags & 0x1E) != 0 || g.Caret != IntPtr.Zero) return false; // menu, move/size, or a text caret
            string c = Native.Class(g.Focus);
            bool list = c == "DirectUIHWND" || c == "SysListView32";
            if (!list && !(PreviewOpen && c == "SysTreeView32")) return false;
            if (LookNative.GetAncestor(g.Focus, 2) != LookNative.GetAncestor(top, 2)) return false;
            if (list)
            {
                IntPtr p = g.Focus; int n = 0;
                while (p != IntPtr.Zero && Native.Class(p) != "SHELLDLL_DefView" && n++ < 8) p = LookNative.GetParent(p);
                if (p == IntPtr.Zero || n > 8) return false;
            }
            return true;
        }
    }

    // ---------------------------------------------------------------- selection

    class LookSelection : IDisposable
    {
        internal static T WithDesktop<T>(Func<IFolderView2, T> action) { return Worker.WithDesktop(action); }
        readonly Action<LookItem> done; Worker worker; int? timeout; static int running; bool disposed;
        public LookSelection(Action<LookItem> done) { this.done = done; }
        public void Ask(IntPtr h)
        {
            if (disposed) return; // a movement posted by the hook can arrive after Stop
            if (worker == null)
            {
                // A thread stuck inside Explorer cannot see Quit. Count it even across feature switches.
                if (Volatile.Read(ref running) >= 2 || (timeout.HasValue && unchecked(Environment.TickCount - timeout.Value) < 3000)) return;
                worker = new Worker(done); timeout = null;
            }
            worker.Ask(h);
        }
        public void Forget() { if (worker != null) worker.Forget(); }
        public bool Stuck { get { int s = worker == null ? 0 : worker.BusySince; return s != 0 && unchecked(Environment.TickCount - s) > 3000; } }
        public void Restart(bool failed = false) { if (worker != null) worker.Quit(); worker = null; timeout = failed ? (int?)Environment.TickCount : null; }
        public void Dispose() { disposed = true; Restart(); } // never wait for Explorer on the UI thread

        class Worker
        {
            readonly Action<LookItem> done; readonly AutoResetEvent wake = new AutoResetEvent(false); readonly Thread thread;
            IntPtr request; volatile bool quit; bool forget; public volatile int BusySince;
            IShellBrowser browser; IntPtr browserTop, browserTab;

            public Worker(Action<LookItem> done)
            {
                this.done = done; thread = new Thread(delegate () { try { Run(); } finally { lock (wake) wake.Dispose(); Interlocked.Decrement(ref running); } }) { IsBackground = true, Name = "LookSelection" };
                thread.SetApartmentState(ApartmentState.STA); Interlocked.Increment(ref running);
                try { thread.Start(); } catch { wake.Dispose(); Interlocked.Decrement(ref running); throw; }
            }
            public void Ask(IntPtr h) { lock (wake) { request = h; wake.Set(); } }
            public void Forget() { lock (wake) { request = IntPtr.Zero; forget = true; wake.Set(); } }
            public void Quit() { lock (wake) { quit = true; wake.Set(); } }

            void Run()
            {
                while (true)
                {
                    wake.WaitOne();
                    IntPtr h; bool drop;
                    lock (wake) { h = request; request = IntPtr.Zero; drop = forget; forget = false; }
                    if (quit) { Drop(); return; }
                    if (drop && h == IntPtr.Zero) Drop();
                    if (h == IntPtr.Zero) continue;
                    BusySince = Environment.TickCount | 1;
                    var item = new LookItem { Owner = h };
                    try { Read(h, item); }
                    catch (Exception e) { item.Path = null; Drop(); if (!(e is COMException) && !(e is InvalidCastException)) Log.Error("look selection", e); }
                    BusySince = 0;
                    if (!quit) done(item);
                }
            }
            void Drop() { Free(browser); browser = null; browserTop = browserTab = IntPtr.Zero; }
            static void Free(object o) { if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }

            void Read(IntPtr top, LookItem item)
            {
                bool desktop = Native.Class(top) != "CabinetWClass";
                IntPtr tab = desktop ? IntPtr.Zero : Native.FindWindowEx(top, IntPtr.Zero, "ShellTabWindowClass", null); // the active tab is first
                if (browser == null || browserTop != top || browserTab != tab)
                {
                    Drop(); browser = Find(top, tab, desktop); browserTop = top; browserTab = tab;
                }
                if (browser == null) return;
                object view = null, array = null, chosen = null, focused = null, candidate = null;
                try
                {
                    if (browser.QueryActiveShellView(out view) != 0 || view == null) { Drop(); return; }
                    var fv = view as IFolderView2; if (fv == null) return;
                    Guid iid = typeof(IShellItemArray).GUID;
                    if (fv.Items(1, ref iid, out array) != 0 || array == null) return; // SVGIO_SELECTION
                    var a = (IShellItemArray)array; int n;
                    if (a.GetCount(out n) != 0 || n == 0) return;
                    if (n > 1)
                    {
                        // With several selected, follow the focused one, as the arrow keys move it.
                        int f; Guid ii = typeof(IShellItem).GUID;
                        if (fv.GetFocusedItem(out f) == 0 && f >= 0 && fv.GetItem(f, ref ii, out focused) == 0 && focused != null)
                        {
                            string want = Name(focused, 0x80028000);
                            for (int k = 0; k < Math.Min(n, 50) && chosen == null; k++)
                            {
                                if (a.GetItemAt(k, out candidate) != 0) break;
                                if (Name(candidate, 0x80028000) == want) chosen = candidate; else Free(candidate);
                                candidate = null;
                            }
                        }
                    }
                    if (chosen == null && a.GetItemAt(0, out chosen) != 0) return;
                    string fs = Name(chosen, 0x80058000); // SIGDN_FILESYSPATH
                    item.FileSystem = fs != null; item.Name = Name(chosen, 0);
                    item.Path = fs ?? Name(chosen, 0x80028000);
                }
                finally { Free(candidate); Free(focused); Free(chosen); Free(array); Free(view); }
            }
            static string Name(object o, uint kind)
            {
                IntPtr p; if (((IShellItem)o).GetDisplayName(kind, out p) != 0 || p == IntPtr.Zero) return null;
                try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); }
            }
            internal static T WithDesktop<T>(Func<IFolderView2, T> action)
            {
                var browser = Find(IntPtr.Zero, IntPtr.Zero, true);
                object view = null;
                try
                {
                    if (browser == null || browser.QueryActiveShellView(out view) != 0 || !(view is IFolderView2 folder)) return default(T);
                    return action(folder);
                }
                finally { Free(view); Free(browser); }
            }
            static IShellBrowser Find(IntPtr top, IntPtr tab, bool desktop)
            {
                var windows = (IShellWindows)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")));
                try
                {
                    if (desktop)
                    {
                        object loc = 0, root = null, d; int hwnd;
                        return windows.FindWindowSW(ref loc, ref root, 8, out hwnd, 1, out d) == 0 ? Browser(d) : null; // SWC_DESKTOP, SWFO_NEEDDISPATCH
                    }
                    int n; if (windows.Count(out n) != 0) return null;
                    for (int i = 0; i < n; i++)
                    {
                        object d; if (windows.Item(i, out d) != 0 || d == null) continue;
                        IShellBrowser b = null; try { b = Browser(d); } catch (COMException) { } catch (InvalidCastException) { }
                        IntPtr h;
                        if (b != null && b.GetWindow(out h) == 0 && (h == tab || (tab == IntPtr.Zero && h == top))) return b;
                        Free(b);
                    }
                    return null;
                }
                finally { Free(windows); }
            }
            static IShellBrowser Browser(object d)
            {
                try
                {
                    var sp = d as IOleServiceProvider; if (sp == null) return null;
                    Guid sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837"), iid = typeof(IShellBrowser).GUID; object b; // SID_STopLevelBrowser
                    return sp.QueryService(ref sid, ref iid, out b) == 0 ? b as IShellBrowser : null;
                }
                finally { Free(d); }
            }
        }

        [ComImport, Guid("85CB6900-4D95-11CF-960C-0080C7F4EE85"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
        interface IShellWindows
        {
            [PreserveSig] int Count(out int n);
            [PreserveSig] int Item([MarshalAs(UnmanagedType.Struct)] object index, [MarshalAs(UnmanagedType.IDispatch)] out object d);
            void NewEnum(); void Register(); void RegisterPending(); void Revoke(); void OnNavigate(); void OnActivated();
            [PreserveSig] int FindWindowSW([MarshalAs(UnmanagedType.Struct)] ref object loc, [MarshalAs(UnmanagedType.Struct)] ref object root, int cls, out int hwnd, int options, [MarshalAs(UnmanagedType.IDispatch)] out object d);
        }
        [ComImport, Guid("6d5140c1-7436-11ce-8034-00aa006009fa"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IOleServiceProvider { [PreserveSig] int QueryService(ref Guid sid, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellBrowser
        {
            [PreserveSig] int GetWindow(out IntPtr h);
            void Help(); void InsertMenus(); void SetMenu(); void RemoveMenus(); void SetStatus(); void EnableModeless(); void Translate(); void Browse(); void ViewState(); void GetControl(); void SendControl();
            [PreserveSig] int QueryActiveShellView([MarshalAs(UnmanagedType.IUnknown)] out object view);
        }
        [ComImport, Guid("1af3a467-214f-4298-908e-06b03e0b39f9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface IFolderView2
        {
            void GetMode(); void SetMode(); void GetFolder();
            [PreserveSig] int ItemPidl(int index, out IntPtr pidl);
            [PreserveSig] int ItemCount(uint flags, out int count);
            [PreserveSig] int Items(uint flags, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            void Marked();
            [PreserveSig] int GetFocusedItem(out int i);
            [PreserveSig] int GetItemPosition(IntPtr pidl, out POINT position);
            [PreserveSig] int GetSpacing(ref POINT spacing);
            void DefSpacing();
            [PreserveSig] int GetAutoArrange();
            void Select();
            [PreserveSig] int SelectAndPositionItems(uint count,
                [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] IntPtr[] items,
                [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] POINT[] positions, uint flags);
            void SetGroupBy(); void GetGroupBy(); void SetProp(); void GetProp(); void SetTile(); void SetTileEx(); void SetText(); void SetFlags(); void GetFlags(); void SortCount(); void SetSort(); void GetSort();
            [PreserveSig] int GetItem(int i, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o);
            void VisibleItem(); void SelectedItem(); void Selection(); void SelectionState(); void InvokeSelection(); void SetModeAndSize();
            [PreserveSig] int GetViewModeAndIconSize(out int mode, out int pixels);
        }
        [ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItemArray
        {
            void Bind(); void Store(); void Props(); void Attrs();
            [PreserveSig] int GetCount(out int n);
            [PreserveSig] int GetItemAt(int i, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        }
        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem { void Bind(); void Parent(); [PreserveSig] int GetDisplayName(uint kind, out IntPtr name); }
    }

    // ---------------------------------------------------------------- loading

    enum LookKind { Loading, Info, Image, Text, Media, List, Pdf }

    class LookContent
    {
        public LookKind Kind; public string Header = "", Type = "", Note;
        public BitmapSource Image; public bool Thumbnail, Audio;
        public int PixelW, PixelH; public List<BitmapSource> Frames; public List<int> Delays;
        public List<string> Lines; public List<KeyValuePair<string, string>> Rows = new List<KeyValuePair<string, string>>();
        public List<string[]> Entries; public LookPdf Pdf;
        public void Row(string k, string v) { if (!string.IsNullOrEmpty(v)) Rows.Add(new KeyValuePair<string, string>(k, v)); }
    }

    // Loads one item on its own thread. Results of a cancelled load are dropped by the window.
    class LookLoader
    {
        const int TextLimit = 512 * 1024;
        static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");
        static readonly HashSet<string> Images = Set("png jpg jpeg jpe jfif bmp dib gif tif tiff ico webp heic heif avif jxr wdp hdp dds cr2 nef arw dng");
        static readonly HashSet<string> Video = Set("mp4 m4v mov avi wmv mkv webm mpg mpeg 3gp mts m2ts");
        static readonly HashSet<string> AudioExt = Set("mp3 wav wma m4a aac flac ogg opus");
        static readonly HashSet<string> Zip = Set("zip jar apk nupkg vsix cbz");
        static readonly HashSet<string> NeverText = Set("pdf rtf ps eps lnk url exe dll sys docx xlsx pptx doc xls ppt odt ods odp msi iso 7z rar");
        static readonly HashSet<string> OwnIcon = Set("exe scr com dll msi ico cur ani lnk url");
        static HashSet<string> Set(string s) { return new HashSet<string>(s.Split(' '), StringComparer.OrdinalIgnoreCase); }

        public readonly LookItem Item; readonly Action<LookLoader, LookContent> done; readonly int maxW, maxH; volatile bool cancelled;
        LookNative.FILEATTR attr;

        public LookLoader(LookItem item, int maxW, int maxH, Action<LookLoader, LookContent> done)
        {
            Item = item; this.maxW = maxW; this.maxH = maxH; this.done = done;
            var t = new Thread(Run) { IsBackground = true, Name = "LookLoad" }; t.SetApartmentState(ApartmentState.STA); t.Start();
        }
        public void Cancel() { cancelled = true; }
        void Send(LookContent c)
        {
            if (cancelled) { if (c.Pdf != null) c.Pdf.Dispose(); return; }
            if (c.Image != null && c.Image.CanFreeze) c.Image.Freeze();
            done(this, c);
        }

        void Run() { try { Work(); } finally { LookNative.EndThread(); } }
        void Work()
        {
            Thread.Sleep(30); if (cancelled) return; // held arrow keys skip files
            var c = new LookContent { Kind = LookKind.Info };
            try { Load(c); }
            catch (Exception e)
            {
                if (cancelled) return;
                Log.Write("look: load failed " + e.GetType().Name);
                c.Kind = LookKind.Info; c.Frames = null; c.Lines = null; c.Entries = null;
                c.Note = e is Win32Exception || e is UnauthorizedAccessException ? "Нет доступа к файлу" : "Не удалось показать содержимое";
                try { Fallback(c, false); } catch { }
            }
            Send(c);
            if (folderScan && !cancelled) { try { ScanFolder(c); } catch (Exception e) { Log.Error("look folder", e); } }
        }
        bool folderScan; readonly int scan = scans; static volatile int scans;
        public static void StopScans() { scans++; } // only the hook thread writes it
        bool Stopped { get { return cancelled || scan != scans; } }

        void Load(LookContent c)
        {
            string path = Item.Path;
            if (!Item.FileSystem) { c.Image = Icons.Load(path, 256, 4); c.Header = "Системный объект"; return; }
            if (!LookNative.Attributes(path, out attr))
            {
                int err = Marshal.GetLastWin32Error();
                if (err == 2 || err == 3) { c.Note = "Файл не найден"; c.Image = Icons.Load(path, 256, 4); return; }
                throw new Win32Exception(err); // e.g. an item inside a zip folder
            }
            long size = ((long)attr.SizeHigh << 32) | attr.SizeLow;
            bool dir = (attr.Attributes & 0x10) != 0, cloud = (attr.Attributes & 0x441000) != 0; // RECALL_ON_DATA_ACCESS, RECALL_ON_OPEN, OFFLINE
            string date = Date(attr.Written);
            c.Type = LookNative.TypeName(path, attr.Attributes);
            string ext = System.IO.Path.GetExtension(path).TrimStart('.');

            if (dir)
            {
                c.Header = "Папка · " + date; c.Image = Icons.Load(path, 256, 4);
                if (path.Length <= 3) { Drive(c, path); return; }
                c.Row("Тип", c.Type); c.Row("Создано", Date(attr.Created)); c.Row("Изменено", date);
                if (cloud) c.Note = "Папка в облаке"; else folderScan = true;
                return;
            }
            c.Header = Size(size) + " · " + date;
            c.Row("Тип", c.Type); c.Row("Размер", Size(size)); c.Row("Создано", Date(attr.Created)); c.Row("Изменено", date);
            if (cloud) { if (!OwnIcon.Contains(ext)) c.Image = Icons.Load(path, 256, 4); // reading a program's own icon would download it
                c.Note = "Файл хранится в облаке и не загружен на компьютер"; return; }
            if (Images.Contains(ext)) { LoadImage(c, path); return; }
            if (Video.Contains(ext) || AudioExt.Contains(ext))
            {
                c.Kind = LookKind.Media; c.Audio = AudioExt.Contains(ext); Fallback(c, false); return; // the image is kept for the fallback
            }
            if (Zip.Contains(ext)) { LoadZip(c, path); return; }
            if (ext.Equals("pdf", StringComparison.OrdinalIgnoreCase) && size > 0) { LoadPdf(c, path); return; }
            if (!NeverText.Contains(ext) && size > 0 && LoadText(c, path)) return;
            Fallback(c, true);
        }

        // Waits for the first page only; the window asks for the others while scrolling.
        void LoadPdf(LookContent c, string path)
        {
            var pdf = new LookPdf(path, maxW * 0.8, maxH * 0.8); int began = Environment.TickCount;
            while (!pdf.Ready.Task.Wait(50))
            {
                if (cancelled) { pdf.Dispose(); return; }
                if (unchecked(Environment.TickCount - began) > 15000) { pdf.Dispose(); pdf = null; break; }
            }
            if (pdf != null && pdf.Error == null) { c.Kind = LookKind.Pdf; c.Pdf = pdf; return; }
            if (pdf != null) pdf.Dispose();
            Fallback(c, true); c.Note = pdf == null ? "Не удалось показать содержимое" : pdf.Error;
        }

        void Fallback(LookContent c, bool large)
        {
            var t = Icons.Load(Item.Path, large ? 1200 : 800, 8); // SIIGBF_THUMBNAILONLY
            if (t != null) { c.Image = t; c.Thumbnail = true; c.PixelW = t.PixelWidth; c.PixelH = t.PixelHeight; }
            else c.Image = Icons.Load(Item.Path, 256, 4);
        }

        // One picture at a time: a large one can need hundreds of megabytes while it is decoded.
        void LoadImage(LookContent c, string path)
        {
            bool turn = false; int began = Environment.TickCount;
            while (!cancelled && !(turn = decoding.Wait(50)) && unchecked(Environment.TickCount - began) < 10000) { }
            bool ok = false;
            try { if (cancelled) return; ok = turn && DecodeImage(c, path); } finally { if (turn) decoding.Release(); }
            if (!ok && !cancelled) { Fallback(c, true); if (!c.Thumbnail) c.Note = "Не удалось показать изображение"; }
        }
        static readonly SemaphoreSlim decoding = new SemaphoreSlim(1);
        const long MaxPixels = 150000000, MaxIconPixels = 4096 * 4096;

        // False: too large, or there is no codec.
        bool DecodeImage(LookContent c, string path)
        {
            using (var fs = LookNative.Open(path))
            {
                BitmapDecoder d;
                try { d = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None); }
                catch (Exception e) when (e is NotSupportedException || e is FileFormatException || e is COMException) { return false; }
                BitmapFrame f = d.Frames[0];
                bool ico = d is IconBitmapDecoder;
                if (ico)
                {
                    f = null;
                    for (int i = 0; i < Math.Min(d.Frames.Count, 64); i++)
                    {
                        var x = d.Frames[i]; if ((long)x.PixelWidth * x.PixelHeight > MaxIconPixels) continue;
                        if (f == null || x.PixelWidth > f.PixelWidth || (x.PixelWidth == f.PixelWidth && x.Format.BitsPerPixel > f.Format.BitsPerPixel)) f = x;
                    }
                    if (f == null) return false;
                }
                int w = f.PixelWidth, h = f.PixelHeight;
                if ((long)w * h > MaxPixels) return false;
                int turn = Orientation(f);
                c.Kind = LookKind.Image; c.PixelW = turn % 180 == 0 ? w : h; c.PixelH = turn % 180 == 0 ? h : w;
                c.Header = c.PixelW + " × " + c.PixelH + " · " + c.Header;
                if (d is GifBitmapDecoder && d.Frames.Count > 1 && Gif(c, d)) { c.Image = c.Frames[0]; return true; }
                if (ico) { c.Image = new CachedBitmap(f, BitmapCreateOptions.None, BitmapCacheOption.OnLoad); return true; }
                BitmapSource b;
                try { b = Decode(fs, w, h, turn, BitmapCreateOptions.None); }
                catch (Exception e) when (!(e is OutOfMemoryException)) { b = Decode(fs, w, h, turn, BitmapCreateOptions.IgnoreColorProfile); } // broken colour profile
                c.Image = b; return true;
            }
        }
        BitmapSource Decode(FileStream fs, int w, int h, int turn, BitmapCreateOptions o)
        {
            fs.Position = 0;
            int bw = turn % 180 == 0 ? maxW : maxH, bh = turn % 180 == 0 ? maxH : maxW;
            var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.CreateOptions = o; b.StreamSource = fs;
            if (w > bw || h > bh) { if ((double)w / bw > (double)h / bh) b.DecodePixelWidth = bw; else b.DecodePixelHeight = bh; }
            b.EndInit(); b.Freeze();
            if (turn == 0) return b;
            var t = new TransformedBitmap(b, new RotateTransform(turn)); t.Freeze(); return t;
        }
        static int Orientation(BitmapFrame f)
        {
            try
            {
                var m = f.Metadata as BitmapMetadata; if (m == null) return 0;
                object o = m.GetQuery("System.Photo.Orientation"); if (o == null) return 0;
                int v = Convert.ToInt32(o); return v == 3 || v == 4 ? 180 : v == 6 || v == 5 ? 90 : v == 8 || v == 7 ? 270 : 0;
            }
            catch { return 0; }
        }

        // Composes GIF frames by hand. Big animations stay a still image.
        bool Gif(LookContent c, BitmapDecoder d)
        {
            int w = c.PixelW, h = c.PixelH;
            try { var m = d.Metadata; if (m != null) { w = Math.Max(w, Convert.ToInt32(m.GetQuery("/logscrdesc/Width"))); h = Math.Max(h, Convert.ToInt32(m.GetQuery("/logscrdesc/Height"))); } } catch { }
            if ((long)w * h * 4 * d.Frames.Count > 200000000L) return false;
            var canvas = new byte[w * h * 4]; var frames = new List<BitmapSource>(); var delays = new List<int>();
            foreach (var f in d.Frames)
            {
                if (cancelled) return false;
                var m = f.Metadata as BitmapMetadata; int left = Query(m, "/imgdesc/Left"), top = Query(m, "/imgdesc/Top"), dispose = Query(m, "/grctlext/Disposal"), delay = Query(m, "/grctlext/Delay") * 10;
                byte[] before = dispose == 3 ? (byte[])canvas.Clone() : null;
                int fw = f.PixelWidth, fh = f.PixelHeight; if ((long)fw * fh * 4 > 200000000L) return false; var px = new byte[fw * fh * 4];
                new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0).CopyPixels(px, fw * 4, 0);
                Each(w, h, left, top, fw, fh, delegate (int src, int dst) { if (px[src + 3] != 0) { canvas[dst] = px[src]; canvas[dst + 1] = px[src + 1]; canvas[dst + 2] = px[src + 2]; canvas[dst + 3] = 255; } });
                var b = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, canvas, w * 4); b.Freeze();
                frames.Add(b); delays.Add(delay < 20 ? 100 : delay);
                if (dispose == 3) canvas = before;
                else if (dispose == 2) Each(w, h, left, top, fw, fh, delegate (int src, int dst) { canvas[dst] = canvas[dst + 1] = canvas[dst + 2] = canvas[dst + 3] = 0; });
            }
            c.Frames = frames; c.Delays = delays; c.PixelW = w; c.PixelH = h; return true;
        }
        static void Each(int w, int h, int left, int top, int fw, int fh, Action<int, int> a)
        {
            for (int y = 0; y < fh && y + top < h; y++) for (int x = 0; x < fw && x + left < w; x++) a((y * fw + x) * 4, ((y + top) * w + x + left) * 4);
        }
        static int Query(BitmapMetadata m, string q) { try { object o = m == null ? null : m.GetQuery(q); return o == null ? 0 : Convert.ToInt32(o); } catch { return 0; } }

        static byte[] Read(Stream s, int max)
        {
            var b = new byte[max]; int n = 0, r;
            while (n < max && (r = s.Read(b, n, max - n)) > 0) n += r;
            Array.Resize(ref b, n); return b;
        }

        internal static bool LoadText(LookContent c, string path)
        {
            byte[] b; bool cut;
            using (var fs = LookNative.Open(path))
            {
                b = Read(fs, 8192); if (Decoding(b, true) == null) return false;
                long length = fs.Length;
                if (length > b.Length) { fs.Position = 0; b = Read(fs, (int)Math.Min(length, TextLimit)); }
                cut = length > b.Length;
            }
            Encoding e = Decoding(b, false); if (e == null) return false;
            int skip = e.GetPreamble().Length; if (skip > 0) { var p = e.GetPreamble(); for (int i = 0; i < skip; i++) if (i >= b.Length || b[i] != p[i]) { skip = 0; break; } }
            string s = e.GetString(b, skip, b.Length - skip); if (cut) s = s.TrimEnd('\uFFFD');
            var lines = new List<string>();
            foreach (string line in s.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                string l = line.Replace("\t", "    ").Replace("\0", "");
                if (l.Length <= 1000) lines.Add(l);
                else for (int i = 0; i < l.Length; )
                {
                    int n = Math.Min(1000, l.Length - i);
                    if (i + n < l.Length && char.IsSurrogatePair(l, i + n - 1)) n--;
                    lines.Add(l.Substring(i, n)); i += n;
                }
            }
            if (cut) { lines.Add(""); lines.Add("Показаны первые 512 КБ."); }
            c.Kind = LookKind.Text; c.Lines = lines; return true;
        }

        // Null means "this is not text".
        static Encoding Decoding(byte[] b, bool sniff)
        {
            int n = b.Length;
            if (n >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) return new UTF8Encoding(true);
            if (n >= 2 && b[0] == 0xFF && b[1] == 0xFE) return Encoding.Unicode;
            if (n >= 2 && b[0] == 0xFE && b[1] == 0xFF) return Encoding.BigEndianUnicode;
            int zeroEven = 0, zeroOdd = 0, control = 0, low = 0, high = 0, len = Math.Min(n, 8192);
            for (int i = 0; i < len; i++)
            {
                byte x = b[i];
                if (x == 0) { if (i % 2 == 0) zeroEven++; else zeroOdd++; }
                else if (x < 32 && x != 9 && x != 10 && x != 13 && x != 12 && x != 27) control++;
                else if (x >= 0x80 && x <= 0xAF) low++; else if (x >= 0xC0) high++;
            }
            if (zeroEven + zeroOdd > 0)
            {
                if (control == 0 && zeroEven == 0 && zeroOdd > len / 4) return new UnicodeEncoding(false, false);
                if (control == 0 && zeroOdd == 0 && zeroEven > len / 4) return new UnicodeEncoding(true, false);
                return null;
            }
            if (control > len / 100) return null;
            int end = n; // do not judge a character cut in half at the end
            for (int k = 1; k <= 3 && k <= n; k++) { byte x = b[n - k]; if (x >= 0xC0) { int need = x >= 0xF0 ? 4 : x >= 0xE0 ? 3 : 2; if (need > k) end = n - k; break; } if (x < 0x80) break; }
            try { new UTF8Encoding(false, true).GetCharCount(b, 0, end); return new UTF8Encoding(false); } catch (DecoderFallbackException) { }
            return Encoding.GetEncoding(low > high ? 866 : 1251);
        }

        // Reads the central directory only; nothing is unpacked.
        void LoadZip(LookContent c, string path)
        {
            using (var fs = LookNative.Open(path))
            {
                int tail = (int)Math.Min(fs.Length, 65557); fs.Position = fs.Length - tail; byte[] b = Read(fs, tail);
                int e = -1; for (int i = b.Length - 22; i >= 0; i--) if (BitConverter.ToUInt32(b, i) == 0x06054B50) { e = i; break; }
                if (e < 0) { Fallback(c, true); c.Note = "Архив повреждён или пуст"; return; }
                long total = BitConverter.ToUInt16(b, e + 10), size = BitConverter.ToUInt32(b, e + 12), start = BitConverter.ToUInt32(b, e + 16);
                if ((total == 0xFFFF || start == 0xFFFFFFFF || size == 0xFFFFFFFF) && e >= 20 && BitConverter.ToUInt32(b, e - 20) == 0x07064B50)
                {
                    fs.Position = BitConverter.ToInt64(b, e - 12); byte[] z = Read(fs, 56);
                    if (z.Length == 56 && BitConverter.ToUInt32(z, 0) == 0x06064B50) { total = BitConverter.ToInt64(z, 32); size = BitConverter.ToInt64(z, 40); start = BitConverter.ToInt64(z, 48); }
                }
                fs.Position = start; byte[] d = Read(fs, (int)Math.Min(size, 16 << 20));
                var list = new List<string[]>(); long sum = 0; int p = 0;
                while (p + 46 <= d.Length && BitConverter.ToUInt32(d, p) == 0x02014B50 && !cancelled)
                {
                    int flags = BitConverter.ToUInt16(d, p + 8), nl = BitConverter.ToUInt16(d, p + 28), xl = BitConverter.ToUInt16(d, p + 30), cl = BitConverter.ToUInt16(d, p + 32);
                    long full = BitConverter.ToUInt32(d, p + 24); if (p + 46 + nl + xl > d.Length) break;
                    if (full == 0xFFFFFFFF) for (int x = p + 46 + nl; x + 12 <= p + 46 + nl + xl; x += 4 + BitConverter.ToUInt16(d, x + 2)) if (BitConverter.ToUInt16(d, x) == 1) { full = BitConverter.ToInt64(d, x + 4); break; }
                    if (list.Count < 5000)
                    {
                        string name = ((flags & 0x800) != 0 ? Encoding.UTF8 : ZipName(d, p + 46, nl)).GetString(d, p + 46, nl);
                        list.Add(new[] { name.Replace('\\', '/'), name.EndsWith("/") ? "" : Size(full) });
                    }
                    sum += full;
                    p += 46 + nl + xl + cl;
                }
                if (total > 0 && list.Count == 0) { Fallback(c, true); c.Note = "Не удалось прочитать архив"; return; }
                c.Kind = LookKind.List; c.Entries = list; c.Header = "Объектов: " + total.ToString("N0", Ru) + " · " + c.Header;
                c.Note = "Распакованный размер: " + Size(sum) + (total > list.Count ? " · показаны первые " + list.Count.ToString("N0", Ru) : "");
            }
        }
        static Encoding ZipName(byte[] d, int at, int n) { try { var u = new UTF8Encoding(false, true); u.GetCharCount(d, at, n); return u; } catch (DecoderFallbackException) { return Encoding.GetEncoding(866); } }

        static void Drive(LookContent c, string path)
        {
            c.Header = "Диск";
            try { var d = new DriveInfo(path); if (!d.IsReady) return; c.Row("Ёмкость", Size(d.TotalSize)); c.Row("Свободно", Size(d.TotalFreeSpace)); c.Row("Файловая система", d.DriveFormat); } catch (IOException) { }
        }

        // Counts in the background; stops as soon as the selection moves on.
        void ScanFolder(LookContent first)
        {
            long size = 0, files = 0, items = 0; int last = Environment.TickCount; bool top = true, denied = false, links = false, cloud = false;
            var stack = new Stack<string>(); stack.Push(Item.Path);
            while (stack.Count > 0 && !Stopped)
            {
                string dir = stack.Pop(); LookNative.FINDDATA d;
                IntPtr h = LookNative.FindFirstFileEx(LookNative.Long(dir.TrimEnd('\\')) + @"\*", 1, out d, 0, IntPtr.Zero, 2);
                if (h == new IntPtr(-1)) { denied = true; top = false; continue; }
                try
                {
                    do
                    {
                        if (d.Name == "." || d.Name == "..") continue;
                        if (top) items++;
                        if ((d.Attributes & 0x10) == 0) { files++; size += ((long)d.SizeHigh << 32) | d.SizeLow; }
                        else if ((d.Attributes & 0x400) != 0 && (d.Reserved0 & 0x20000000) != 0) links = true; // junctions and symbolic links; OneDrive folders are not links
                        else if ((d.Attributes & 0x441000) != 0) cloud = true; // listing it would download it
                        else stack.Push(dir.TrimEnd('\\') + "\\" + d.Name);
                        if (unchecked(Environment.TickCount - last) > 250) { last = Environment.TickCount; Send(Folder(first, items, files, size, true, null)); }
                    } while (!Stopped && LookNative.FindNextFile(h, out d));
                }
                finally { LookNative.FindClose(h); }
                top = false;
            }
            var left = new List<string>();
            if (denied) left.Add("папки без доступа"); if (links) left.Add("ссылки на другие папки"); if (cloud) left.Add("папки в облаке");
            string note = left.Count == 0 ? null : "Не учтены: " + string.Join(", ", left);
            if (Stopped) note = "Подсчёт прерван" + (note == null ? "" : ". " + note);
            Send(Folder(first, items, files, size, false, note));
        }
        static LookContent Folder(LookContent f, long items, long files, long size, bool busy, string note)
        {
            var c = new LookContent { Kind = LookKind.Info, Header = f.Header, Type = f.Type, Image = f.Image };
            c.Row("Объектов", items.ToString("N0", Ru)); c.Row("Всего файлов", files.ToString("N0", Ru) + (busy ? "…" : ""));
            c.Row("Размер", Size(size) + (busy ? "…" : "")); c.Rows.AddRange(f.Rows);
            c.Note = note;
            return c;
        }

        static string Date(long t) { try { return t <= 0 ? "" : DateTime.FromFileTime(t).ToString("d MMMM yyyy, HH:mm", Ru); } catch (ArgumentException) { return ""; } }
        public static string Size(long n)
        {
            if (n < 1024) return n + " Б";
            string[] u = { "КБ", "МБ", "ГБ", "ТБ" }; double x = n / 1024.0; int i = 0;
            while (x >= 1024 && i < 3) { x /= 1024; i++; }
            return x.ToString(x < 10 ? "0.##" : x < 100 ? "0.#" : "0", Ru) + " " + u[i];
        }
    }

    // Renders pages with the PDF component built into Windows, on its own thread, only those the window wants.
    class LookPdf : IDisposable
    {
        const long InMemory = 64L << 20;
        public readonly System.Threading.Tasks.TaskCompletionSource<bool> Ready = new System.Threading.Tasks.TaskCompletionSource<bool>();
        public string Error; public Size[] Pages; public BitmapSource First; public int FirstWidth; // set before Ready
        public event Action<int, int, BitmapSource> Rendered; // page, requested width, picture; null when the page is broken
        readonly string path; readonly double fitW, fitH; readonly object gate = new object(); readonly AutoResetEvent wake = new AutoResetEvent(false);
        List<KeyValuePair<int, int>> wanted = new List<KeyValuePair<int, int>>(); KeyValuePair<int, int> busy; CancellationTokenSource stop = new CancellationTokenSource(), page; volatile bool disposed;

        public LookPdf(string path, double fitW, double fitH)
        {
            this.path = path; this.fitW = fitW; this.fitH = fitH;
            var t = new Thread(Run) { IsBackground = true, Name = "LookPdf" }; t.SetApartmentState(ApartmentState.MTA); t.Start();
        }
        // Replaces the whole wish list, most important first. A page being rendered that is no longer wanted is abandoned.
        public void Want(List<KeyValuePair<int, int>> list)
        {
            lock (gate) { if (disposed) return; wanted = list; if (page != null && !list.Contains(busy)) page.Cancel(); wake.Set(); }
        }
        public void Dispose()
        {
            lock (gate)
            {
                if (disposed) return; disposed = true; Rendered = null;
                wanted.Clear(); stop.Cancel(); if (page != null) page.Cancel(); wake.Set();
            }
        }

        void Run()
        {
            Stream file = null; Windows.Data.Pdf.PdfDocument doc = null;
            try
            {
                file = LookNative.Open(path);
                if (file.Length <= InMemory) { var m = new MemoryStream((int)file.Length); file.CopyTo(m); file.Dispose(); m.Position = 0; file = m; } // no handle is kept
                try
                {
                    doc = Wait(Windows.Data.Pdf.PdfDocument.LoadFromStreamAsync(file.AsRandomAccessStream()).AsTask(stop.Token));
                    int n = (int)doc.PageCount; if (n == 0) throw new InvalidDataException();
                    Pages = new Size[n]; var time = Stopwatch.StartNew();
                    for (int i = 0; i < n; i++)
                    {
                        if (i > 0 && time.ElapsedMilliseconds > 150) { Pages[i] = Pages[0]; continue; } // long documents: assume the same size
                        using (var p = doc.GetPage((uint)i)) Pages[i] = new Size(Math.Max(1, p.Size.Width), Math.Max(1, p.Size.Height));
                    }
                    FirstWidth = (int)Math.Max(1, Pages[0].Width * Math.Min(fitW / Pages[0].Width, fitH / Pages[0].Height));
                    First = Render(doc, 0, FirstWidth, stop.Token);
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
                catch (Exception e)
                {
                    Error = e.HResult == unchecked((int)0x8007052B) ? "PDF защищён паролем" : "PDF повреждён или не поддерживается";
                    Log.Write("look: pdf 0x" + e.HResult.ToString("X8")); return;
                }
                Ready.TrySetResult(true);
                while (!disposed)
                {
                    wake.WaitOne();
                    while (!disposed)
                    {
                        CancellationToken t;
                        lock (gate)
                        {
                            if (wanted.Count == 0) break;
                            busy = wanted[0]; page = new CancellationTokenSource(); t = page.Token;
                        }
                        BitmapSource b = null; bool dropped = false;
                        try { b = Render(doc, busy.Key, busy.Value, t); }
                        catch (OperationCanceledException) { dropped = true; }
                        catch (Exception e) { Log.Write("look: pdf page 0x" + e.HResult.ToString("X8")); }
                        lock (gate) { page.Dispose(); page = null; if (!dropped) wanted.Remove(busy); }
                        var r = Rendered; if (!dropped && !disposed && r != null) r(busy.Key, busy.Value, b);
                    }
                }
            }
            catch (Exception e) { Error = Error ?? "Нет доступа к файлу"; Log.Write("look: pdf " + e.GetType().Name); }
            finally
            {
                if (doc != null) Marshal.ReleaseComObject(doc);
                if (file != null) file.Dispose();
                lock (gate) { disposed = true; Rendered = null; wake.Dispose(); stop.Dispose(); }
                Ready.TrySetResult(true); LookNative.EndThread();
            }
        }
        static T Wait<T>(System.Threading.Tasks.Task<T> t) { return t.GetAwaiter().GetResult(); }
        static BitmapSource Render(Windows.Data.Pdf.PdfDocument doc, int i, int width, CancellationToken t)
        {
            using (var p = doc.GetPage((uint)i))
            using (var s = new Windows.Storage.Streams.InMemoryRandomAccessStream())
            {
                double ratio = p.Size.Height / Math.Max(1, p.Size.Width), w = width;
                w = Math.Min(w, Math.Sqrt(16e6 / Math.Max(0.001, ratio))); // very long pages stay below 16 megapixels
                var o = new Windows.Data.Pdf.PdfPageRenderOptions { DestinationWidth = (uint)Math.Max(1, w), DestinationHeight = (uint)Math.Max(1, w * ratio), BitmapEncoderId = new Guid("69be8bb4-d66d-47c8-865a-ed1589433782") }; // BMP: fast
                p.RenderToStreamAsync(s, o).AsTask(t).GetAwaiter().GetResult(); t.ThrowIfCancellationRequested();
                s.Seek(0);
                var b = new BitmapImage(); b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.StreamSource = s.AsStreamForRead(); b.EndInit(); b.Freeze(); return b;
            }
        }
    }

    // ---------------------------------------------------------------- window

    class LookWindow : Window
    {
        const double HeaderH = 48, MinW = 380, MinH = 260;
        static readonly Tone Back = Theme.Duo(0xFF1E1E20, 0xFFFBFBFC);
        public event Action Gone;
        public IntPtr Handle { get; private set; }
        internal MonitorInfo Monitor { get { return mon; } }
        readonly MonitorInfo mon; readonly Border open; readonly Grid root, body; readonly MacText title, sub; readonly ScaleTransform scale = new ScaleTransform(1, 1);
        LookItem item; LookLoader loader; DispatcherTimer placeholder, gif, clock; MediaElement media; LookPdf pdf; bool userPlaced, shown, closing, destroyed, haveContent;
        bool top = true, opening; IntPtr under; LookKind shownKind; StackPanel infoText; RECT rect;

        public LookWindow(MonitorInfo m)
        {
            mon = m; Title = "Быстрый просмотр"; WindowStyle = WindowStyle.None; ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false; Focusable = false;
            Background = Brushes.Transparent; FontFamily = Theme.Font; Foreground = Theme.Text; UseLayoutRounding = true; WindowStartupLocation = WindowStartupLocation.Manual;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            title = new MacText { FontSize = 13, TipWhenTrimmed = true, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.Text };
            sub = new MacText { FontSize = Theme.CaptionSize, TipWhenTrimmed = true, TextTrimming = TextTrimming.CharacterEllipsis, Foreground = Theme.SubText, Margin = new Thickness(0, 1, 0, 0) };
            var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) }; names.Children.Add(title); names.Children.Add(sub);

            var cross = MenuBarModule.Glyph("\uE711", 13); cross.HorizontalAlignment = HorizontalAlignment.Center;
            var face = new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Child = cross };
            var close = new Border { Child = face, Background = Brushes.Transparent, Padding = new Thickness(0, 0, 7, 0), ToolTip = "Закрыть" };
            close.MouseEnter += delegate { face.Background = Theme.Hover; }; close.MouseLeave += delegate { face.Background = null; };
            Click(close, FadeOut);

            open = new Border { Child = new MacText { Text = "Открыть", FontSize = 13, FontWeight = FontWeights.Medium, Foreground = Theme.Text }, Background = Theme.Hover, CornerRadius = new CornerRadius(Theme.ControlRadius), Padding = new Thickness(12, 4, 12, 5), Margin = new Thickness(14, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            open.MouseEnter += delegate { open.Background = Theme.Selection; ((MacText)open.Child).Foreground = Theme.OnAccent; }; open.MouseLeave += delegate { open.Background = Theme.Hover; ((MacText)open.Child).Foreground = Theme.Text; };
            open.IsEnabledChanged += delegate { open.Opacity = open.IsEnabled ? 1 : Theme.DisabledOpacity; };
            Click(open, OpenFile);

            var head = new Grid { Height = HeaderH, Background = Theme.WindowHeader };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); head.ColumnDefinitions.Add(new ColumnDefinition()); head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(names, 1); Grid.SetColumn(close, 2); head.Children.Add(open); head.Children.Add(names); head.Children.Add(close);
            var headBox = new Border { Child = head, BorderBrush = Theme.Rule, BorderThickness = new Thickness(0, 0, 0, 1) };
            body = new Grid { ClipToBounds = true };
            root = new Grid { Background = Back, RenderTransform = scale, RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0 };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(body, 1); root.Children.Add(headBox); root.Children.Add(body);
            Content = root;
            head.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { if (!e.Handled && PressEdge() == 0) BeginDrag(0, e); };
            root.PreviewMouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { int z = PressEdge(); if (z != 0) BeginDrag(z, e); };
            root.PreviewMouseMove += OnMove; root.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e) { if (!dragging) return; OnMove(s, e); root.ReleaseMouseCapture(); }; root.LostMouseCapture += delegate { dragging = false; };
            placeholder = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            placeholder.Tick += delegate { placeholder.Stop(); Apply(new LookContent { Kind = LookKind.Loading, Note = "Загрузка…" }); };
        }

        static void Click(Border b, Action a)
        {
            b.GotMouseCapture += delegate { b.Opacity = Theme.PressOpacity; }; b.LostMouseCapture += delegate { b.Opacity = b.IsEnabled ? 1 : Theme.DisabledOpacity; };
            b.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; b.CaptureMouse(); };
            b.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e) { if (!b.IsMouseCaptured) return; e.Handled = true; b.ReleaseMouseCapture(); if (b.IsMouseOver) a(); };
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            Handle = new WindowInteropHelper(this).Handle; var src = HwndSource.FromHwnd(Handle);
            Native.MakeOverlay(Handle, false);
            LookNative.AllowTransparency(Handle); src.CompositionTarget.BackgroundColor = Colors.Transparent;
            int v = 2; Native.DwmSetWindowAttribute(Handle, 33, ref v, 4); // rounded corners, with the system shadow
            v = Theme.Light ? 0 : 1; Native.DwmSetWindowAttribute(Handle, 20, ref v, 4);
            src.AddHook(delegate (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
            {
                if (msg == 0x201) { int at = LookNative.GetMessagePos(); press = new POINT { X = (short)at, Y = (short)(at >> 16) }; } // where the button went down, even if we are late
                if (msg == 0x21) { handled = true; return new IntPtr(3); } // WM_MOUSEACTIVATE: MA_NOACTIVATE
                return IntPtr.Zero;
            });
        }

        public void Show(LookItem i)
        {
            if (closing) return;
            // A press on the old preview must not open the next file.
            if (open.IsMouseCaptured) open.ReleaseMouseCapture(); open.IsEnabled = false;
            item = i; if (loader != null) loader.Cancel();
            placeholder.Stop(); placeholder.Start();
            loader = new LookLoader(i, mon.Bounds.Width, mon.Bounds.Height, delegate (LookLoader l, LookContent c) { Dispatcher.BeginInvoke(new Action(delegate { if (l == loader && !closing) Apply(c); else if (c.Pdf != null) c.Pdf.Dispose(); })); });
            StopMedia(); // releases the previous file at once
        }

        void Apply(LookContent c)
        {
            placeholder.Stop();
            title.Text = string.IsNullOrEmpty(item.Name) ? item.Path : item.Name; sub.Text = c.Kind == LookKind.Loading ? c.Note : c.Header;
            sub.Visibility = sub.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (c.Kind == LookKind.Info && haveContent && shownKind == LookKind.Info && infoText != null && ReferenceEquals(infoText.Tag, item)) { FillInfo(infoText, c); return; } // folder counters
            StopMedia(); if (gif != null) { gif.Stop(); gif = null; }
            infoText = null; body.Children.Clear();
            FrameworkElement view; double w = 640, h = 380;
            switch (c.Kind)
            {
                case LookKind.Image: view = ImageView(c); Fit(c.PixelW / mon.Scale, c.PixelH / mon.Scale, out w, out h); break;
                case LookKind.Text: view = TextView(c); w = 860; h = Math.Min(680, Math.Max(320, c.Lines.Count * 17 + 80)); break;
                case LookKind.Pdf: view = PdfView(c); Fit(c.Pdf.Pages[0].Width * 3, c.Pdf.Pages[0].Height * 3, out w, out h); break;
                case LookKind.List: view = ListView(c); w = 760; h = 560; break;
                case LookKind.Media: view = MediaView(c); if (c.Audio) { w = 520; h = 300; } else if (c.PixelW > 0) Fit(c.PixelW * 4, c.PixelH * 4, out w, out h, 1100); else { w = 960; h = 588; } break;
                case LookKind.Loading: view = new MacText { Text = c.Note, Foreground = Theme.SubText, FontSize = 14, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; if (haveContent) { w = 0; } break;
                default:
                    if (c.Thumbnail) { view = ThumbView(c); Fit(c.PixelW / mon.Scale, c.PixelH / mon.Scale + 40, out w, out h); }
                    else view = InfoView(c);
                    break;
            }
            shownKind = c.Kind; body.Children.Add(view);
            if (haveContent) view.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(110)));
            if (w > 0) Place(w, h);
            if (c.Kind != LookKind.Loading) haveContent = true;
            if (!shown) Appear(); open.IsEnabled = true;
        }

        // Largest size with the picture's proportions that fits the monitor, never above 100 %.
        void Fit(double pw, double ph, out double w, out double h, double limit = 1e9)
        {
            double aw = Math.Min(limit, mon.Work.Width / mon.Scale * 0.8), ah = mon.Work.Height / mon.Scale * 0.85 - HeaderH;
            double k = Math.Min(1, Math.Min(aw / Math.Max(1, pw), ah / Math.Max(1, ph))); w = pw * k; h = ph * k + HeaderH;
        }

        void Place(double w, double h)
        {
            if (userPlaced) return;
            double s = mon.Scale; int pw = (int)Math.Round(Math.Min(Math.Max(w, MinW) * s, mon.Work.Width * 0.95)), ph = (int)Math.Round(Math.Min(Math.Max(h, MinH) * s, mon.Work.Height * 0.95));
            int x = mon.Work.Left + (mon.Work.Width - pw) / 2, y = mon.Work.Top + (mon.Work.Height - ph) / 2;
            rect = new RECT { Left = x, Top = y, Right = x + pw, Bottom = y + ph };
            if (Handle != IntPtr.Zero) Move();
        }
        void Move() { Native.SetWindowPos(Handle, IntPtr.Zero, rect.Left, rect.Top, rect.Width, rect.Height, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER); }

        void Appear()
        {
            shown = true;
            Left = rect.Left / mon.Scale; Top = rect.Top / mon.Scale; Width = rect.Width / mon.Scale; Height = rect.Height / mon.Scale;
            new WindowInteropHelper(this).EnsureHandle(); Move(); Show(); Move();
            ApplyTop();
            Animate(0, 1, 0.94, 1, 170, null);
        }
        void Animate(double o1, double o2, double s1, double s2, int ms, Action end)
        {
            var d = TimeSpan.FromMilliseconds(ms); var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var a = new DoubleAnimation(o1, o2, d) { EasingFunction = ease }; if (end != null) a.Completed += delegate { end(); };
            var b = new DoubleAnimation(s1, s2, d) { EasingFunction = ease };
            root.BeginAnimation(OpacityProperty, a); scale.BeginAnimation(ScaleTransform.ScaleXProperty, b); scale.BeginAnimation(ScaleTransform.ScaleYProperty, b);
        }

        // On top of everything while Explorer is in front; otherwise just below the window the user switched to.
        public void SetTop(bool on, IntPtr fg)
        {
            if (on == top || closing) return;
            top = on; under = fg; if (shown) ApplyTop();
        }
        void ApplyTop()
        {
            bool overTop = !top && (Native.GetWindowLongPtr(under, Native.GWL_EXSTYLE).ToInt64() & 8) != 0; // below a topmost window we would stay topmost
            Native.SetWindowPos(Handle, top ? Native.HWND_TOPMOST : overTop ? new IntPtr(-2) : under, 0, 0, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOMOVE | Native.SWP_NOSIZE);
        }

        public void FadeOut()
        {
            if (closing) return;
            Release();
            if (Gone != null) Gone();
            if (!shown) { Destroy(); return; }
            Animate(root.Opacity, 0, 1, 0.95, 130, Destroy);
        }
        void Release()
        {
            closing = true; placeholder.Stop(); if (loader != null) loader.Cancel(); loader = null;
            if (gif != null) gif.Stop(); StopMedia();
        }
        public void Destroy()
        {
            if (destroyed) return; destroyed = true;
            if (!closing) { Release(); if (Gone != null) Gone(); }
            body.Children.Clear(); Close(); Content = null; item = null; infoText = null;
        }

        // Only from a click on "Открыть" or Enter. The preview stays when opening fails, to say why.
        public void OpenFile()
        {
            var i = item; if (i == null || !open.IsEnabled || opening || closing) return; opening = true;
            var t = new Thread(delegate ()
            {
                int error = 0;
                try { Native.Open(i.Path, null, i.FileSystem ? System.IO.Path.GetDirectoryName(i.Path) : null); }
                catch (Win32Exception e) { error = e.NativeErrorCode == 0 ? -1 : e.NativeErrorCode; }
                catch (Exception e) { Log.Error("look open", e); error = -1; }
                Dispatcher.BeginInvoke(new Action(delegate
                {
                    opening = false; if (closing || item != i) return;
                    if (error == 0) { FadeOut(); return; }
                    if (error == 1223) return; // the user cancelled
                    Log.Write("look: open failed " + error);
                    sub.Text = error == 2 || error == 3 ? "Не удалось открыть: файл не найден" : error == 5 ? "Не удалось открыть: нет доступа" : error == 1155 ? "Нет программы для этого типа файлов" : "Не удалось открыть файл";
                    sub.Visibility = Visibility.Visible;
                }));
            }) { IsBackground = true, Name = "LookOpen" };
            t.SetApartmentState(ApartmentState.STA); t.Start();
        }

        // ---- moving and resizing by hand: a system move loop would need the window to be active
        bool dragging; int edge; POINT grab, press; RECT start;
        int Edge() { return Edge(Mouse.GetPosition(this)); }
        int PressEdge() { RECT r; Native.GetWindowRect(Handle, out r); return Edge(new Point((press.X - r.Left) / mon.Scale, (press.Y - r.Top) / mon.Scale)); }
        int Edge(Point p)
        {
            const double g = 7; int z = 0;
            if (p.X < g) z |= 1; else if (p.X > ActualWidth - g) z |= 2;
            if (p.Y < g) z |= 4; else if (p.Y > ActualHeight - g) z |= 8;
            return z;
        }
        void BeginDrag(int z, MouseButtonEventArgs e)
        {
            e.Handled = true; edge = z; grab = press; Native.GetWindowRect(Handle, out start);
            dragging = root.CaptureMouse();
        }
        void OnMove(object s, MouseEventArgs e)
        {
            if (!dragging)
            {
                int z = Edge();
                root.Cursor = z == 0 ? null : z == 1 || z == 2 ? Cursors.SizeWE : z == 4 || z == 8 ? Cursors.SizeNS : z == 5 || z == 10 ? Cursors.SizeNWSE : Cursors.SizeNESW;
                return;
            }
            POINT p; Native.GetCursorPos(out p); int dx = p.X - grab.X, dy = p.Y - grab.Y; if (dx == 0 && dy == 0 && !userPlaced) return;
            userPlaced = true; rect = start; int mw = (int)(MinW * mon.Scale), mh = (int)(MinH * mon.Scale);
            if (edge == 0) { rect.Left += dx; rect.Right += dx; rect.Top += dy; rect.Bottom += dy; }
            if ((edge & 1) != 0) rect.Left = Math.Min(rect.Left + dx, rect.Right - mw);
            if ((edge & 2) != 0) rect.Right = Math.Max(rect.Right + dx, rect.Left + mw);
            if ((edge & 4) != 0) rect.Top = Math.Min(rect.Top + dy, rect.Bottom - mh);
            if ((edge & 8) != 0) rect.Bottom = Math.Max(rect.Bottom + dy, rect.Top + mh);
            Move();
        }

        // ---- views
        FrameworkElement ImageView(LookContent c)
        {
            var i = new Image { Source = c.Image, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            if (c.PixelW / mon.Scale < MinW) { i.MaxWidth = c.PixelW / mon.Scale; i.MaxHeight = c.PixelH / mon.Scale; }
            if (c.Frames != null)
            {
                int n = 0; gif = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(c.Delays[0]) };
                gif.Tick += delegate (object s, EventArgs e) { n = (n + 1) % c.Frames.Count; i.Source = c.Frames[n]; ((DispatcherTimer)s).Interval = TimeSpan.FromMilliseconds(c.Delays[n]); };
                gif.Start();
            }
            return i;
        }

        FrameworkElement ThumbView(LookContent c)
        {
            var g = new Grid(); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var i = new Image { Source = c.Image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, Margin = new Thickness(8, 8, 8, 0) }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            var t = new MacText { Text = c.Note ?? c.Type, Foreground = Theme.SubText, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, TipWhenTrimmed = true, Margin = new Thickness(12, 8, 12, 10), HorizontalAlignment = HorizontalAlignment.Center };
            Grid.SetRow(t, 1); g.Children.Add(i); g.Children.Add(t); return g;
        }

        FrameworkElement InfoView(LookContent c)
        {
            var g = new Grid { Margin = new Thickness(28) }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition());
            var i = new Image { Source = c.Image, Width = 200, Height = 200, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality);
            infoText = new StackPanel { Margin = new Thickness(28, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Tag = item }; FillInfo(infoText, c);
            Grid.SetColumn(infoText, 1); g.Children.Add(i); g.Children.Add(infoText); return g;
        }
        void FillInfo(StackPanel p, LookContent c)
        {
            p.Children.Clear();
            p.Children.Add(new MacText { Text = title.Text, FontSize = 19, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, MaxHeight = 78, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 12), Foreground = Theme.Text });
            foreach (var r in c.Rows)
            {
                var d = new DockPanel { Margin = new Thickness(0, 0, 0, 5) };
                d.Children.Add(new MacText { Text = r.Key, Width = 104, FontSize = 13, Foreground = Theme.SubText });
                d.Children.Add(new MacText { Text = r.Value, FontSize = 13, TextWrapping = TextWrapping.Wrap, Foreground = Theme.Text }); p.Children.Add(d);
            }
            if (c.Note != null) p.Children.Add(new MacText { Text = c.Note, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = Theme.SubText });
        }

        FrameworkElement TextView(LookContent c)
        {
            var t = new FrameworkElementFactory(typeof(TextBlock)); t.SetBinding(TextBlock.TextProperty, new Binding()); t.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); t.SetValue(MarginProperty, new Thickness(18, 0, 18, 0));
            return Scroller(c.Lines, t, new FontFamily("Cascadia Mono, Consolas, Courier New"), 13);
        }

        FrameworkElement ListView(LookContent c)
        {
            var row = new FrameworkElementFactory(typeof(DockPanel)); row.SetValue(MarginProperty, new Thickness(18, 3, 18, 3));
            var size = new FrameworkElementFactory(typeof(TextBlock)); size.SetBinding(TextBlock.TextProperty, new Binding("[1]")); size.SetValue(DockPanel.DockProperty, Dock.Right); size.SetValue(TextBlock.ForegroundProperty, (SolidColorBrush)Theme.SubText); size.SetValue(MarginProperty, new Thickness(12, 0, 0, 0));
            var name = new FrameworkElementFactory(typeof(TextBlock)); name.SetBinding(TextBlock.TextProperty, new Binding("[0]")); name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
            row.AppendChild(size); row.AppendChild(name);
            var g = new Grid(); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var note = new MacText { Text = c.Note, FontSize = 12, Foreground = Theme.SubText, TextTrimming = TextTrimming.CharacterEllipsis, TipWhenTrimmed = true, Margin = new Thickness(18, 8, 18, 10) }; Grid.SetRow(note, 1);
            g.Children.Add(Scroller(c.Entries, row, Theme.Font, 13)); g.Children.Add(note); return g;
        }

        // A virtualized list with a thin overlay scroll bar.
        static FrameworkElement Scroller(System.Collections.IEnumerable items, FrameworkElementFactory row, FontFamily font, double fontSize)
        {
            var sv = new FrameworkElementFactory(typeof(ScrollViewer), "sv"); sv.SetValue(ScrollViewer.CanContentScrollProperty, true); sv.SetValue(FocusableProperty, false);
            sv.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Hidden); sv.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
            sv.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
            var list = new ItemsControl
            {
                Focusable = false, FontFamily = font, FontSize = fontSize, Foreground = Theme.Text, Padding = new Thickness(0),
                Template = new ControlTemplate(typeof(ItemsControl)) { VisualTree = sv }, ItemTemplate = new DataTemplate { VisualTree = row },
                ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel))), Margin = new Thickness(0, 10, 0, 6)
            };
            VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling); VirtualizingPanel.SetScrollUnit(list, ScrollUnit.Pixel);
            list.ItemsSource = items;
            list.ApplyTemplate(); return WithBar(list, (ScrollViewer)list.Template.FindName("sv", list));
        }

        static Grid WithBar(UIElement list, ScrollViewer v)
        {
            var bar = new Border { Width = 7, CornerRadius = new CornerRadius(3.5), Background = Theme.Frozen(0x90, 0x9A, 0x9A, 0xA0), VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 9, 0), Visibility = Visibility.Collapsed };
            var shift = new TranslateTransform(); bar.RenderTransform = shift;
            var g = new Grid { Background = Brushes.Transparent }; g.Children.Add(list); g.Children.Add(bar);
            double from = 0, at = 0;
            v.ScrollChanged += delegate
            {
                bool need = v.ScrollableHeight > 1; bar.Visibility = need ? Visibility.Visible : Visibility.Collapsed; if (!need) return;
                bar.Height = Math.Max(30, v.ViewportHeight * v.ViewportHeight / v.ExtentHeight); shift.Y = 4 + (g.ActualHeight - 8 - bar.Height) * v.VerticalOffset / v.ScrollableHeight;
            };
            bar.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; from = e.GetPosition(g).Y; at = v.VerticalOffset; bar.CaptureMouse(); };
            bar.MouseMove += delegate (object s, MouseEventArgs e) { if (bar.IsMouseCaptured) v.ScrollToVerticalOffset(at + (e.GetPosition(g).Y - from) * v.ScrollableHeight / Math.Max(1, g.ActualHeight - 8 - bar.Height)); };
            bar.MouseLeftButtonUp += delegate { bar.ReleaseMouseCapture(); };
            return g;
        }

        // All pages in one column. Only pages near the visible part have pictures; the rest are blank sheets of the right size.
        FrameworkElement PdfView(LookContent c)
        {
            const double gap = 10; const int near = 2;
            var doc = pdf = c.Pdf; int n = doc.Pages.Length;
            var canvas = new Canvas(); var v = new ScrollViewer { Content = canvas, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var g = WithBar(v, v);
            var label = new MacText { FontSize = 12, Foreground = Theme.Text };
            g.Children.Add(new Border { Child = label, Background = Theme.Panel, CornerRadius = new CornerRadius(9), Padding = new Thickness(10, 4, 10, 5), Margin = new Thickness(0, 0, 0, 12), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false });
            var top = new double[n + 1]; var sheets = new Dictionary<int, Image>(); var have = new Dictionary<int, int>(); double width = 0;
            Func<int> pixels = delegate { return Math.Max(1, (int)Math.Round(width * mon.Scale)); };
            have[0] = doc.FirstWidth; BitmapSource first = doc.First;

            Action update = delegate
            {
                if (width <= 0) return;
                double y = v.VerticalOffset, h = v.ViewportHeight;
                int a = Array.BinarySearch(top, 0, n, y); if (a < 0) a = Math.Max(0, ~a - 1);
                int b = a; while (b + 1 < n && top[b + 1] < y + h) b++;
                int shown = a; double best = -1;
                for (int i = a; i <= b; i++) { double seen = Math.Min(y + h, top[i + 1] - gap) - Math.Max(y, top[i]); if (seen > best + 1) { best = seen; shown = i; } }
                label.Text = "страница " + (shown + 1) + " из " + n;

                int lo = Math.Max(0, a - near), hi = Math.Min(n - 1, b + near);
                foreach (int k in new List<int>(sheets.Keys)) if (k < lo || k > hi) { canvas.Children.Remove((UIElement)sheets[k].Parent); sheets.Remove(k); have.Remove(k); }
                for (int i = lo; i <= hi; i++)
                {
                    Image im;
                    if (!sheets.TryGetValue(i, out im))
                    {
                        im = new Image { Stretch = Stretch.Uniform }; RenderOptions.SetBitmapScalingMode(im, BitmapScalingMode.HighQuality);
                        if (i == 0 && first != null) { im.Source = first; first = null; }
                        sheets[i] = im; canvas.Children.Add(new Border { Child = im, Background = Brushes.White });
                    }
                    var sheet = (Border)im.Parent; sheet.Width = width; sheet.Height = top[i + 1] - gap - top[i]; Canvas.SetTop(sheet, top[i]);
                }
                // Visible pages first, then the next ones, then the previous ones.
                var want = new List<KeyValuePair<int, int>>();
                Action<int> add = delegate (int i) { int w; if (!have.TryGetValue(i, out w) || w != pixels()) want.Add(new KeyValuePair<int, int>(i, pixels())); };
                for (int i = a; i <= hi; i++) add(i); for (int i = a - 1; i >= lo; i--) add(i);
                doc.Want(want);
            };
            Action layout = delegate
            {
                double w = g.ActualWidth; if (w <= 0 || Math.Abs(w - width) < 0.5) return;
                double where = canvas.Height > 0 ? v.VerticalOffset / canvas.Height : 0;
                width = w; double y = 0;
                for (int i = 0; i < n; i++) { top[i] = y; y += Math.Round(w * doc.Pages[i].Height / doc.Pages[i].Width) + gap; }
                top[n] = y; canvas.Height = Math.Max(1, y - gap); v.ScrollToVerticalOffset(where * canvas.Height);
            };
            // While the window is being resized the old pictures are stretched; sharp ones come when it settles.
            var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) }; settle.Tick += delegate { settle.Stop(); if (pdf == doc) update(); };
            g.SizeChanged += delegate { bool fresh = width == 0; layout(); if (fresh) update(); else { foreach (var s in sheets) { var sheet = (Border)s.Value.Parent; sheet.Width = width; sheet.Height = top[s.Key + 1] - gap - top[s.Key]; Canvas.SetTop(sheet, top[s.Key]); } settle.Stop(); settle.Start(); } };
            v.ScrollChanged += delegate { if (pdf == doc) update(); };
            doc.Rendered += delegate (int i, int w, BitmapSource b)
            {
                Dispatcher.BeginInvoke(new Action(delegate { Image im; if (pdf != doc || !sheets.TryGetValue(i, out im)) return; have[i] = w; if (b != null) im.Source = b; }));
            };
            return g;
        }

        FrameworkElement MediaView(LookContent c)
        {
            var g = new Grid(); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var m = media = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Manual, ScrubbingEnabled = true, Volume = 0.6, Stretch = Stretch.Uniform, Focusable = false };
            LookItem mine = item; bool playing = true, opened = false;
            g.Children.Add(m);
            if (c.Audio) { var i = new Image { Source = c.Image, Width = 128, Height = 128, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality); g.Children.Add(i); }

            var icon = new MacText { FontFamily = Theme.Icons, FontSize = 16, Text = "\uE769", Foreground = Theme.Text, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var play = new Border { Width = 34, Height = 30, CornerRadius = new CornerRadius(Theme.ControlRadius), Background = Brushes.Transparent, Child = icon };
            play.MouseEnter += delegate { play.Background = Theme.Hover; }; play.MouseLeave += delegate { play.Background = Brushes.Transparent; };
            Action toggle = delegate { playing = !playing; if (playing) { if (m.NaturalDuration.HasTimeSpan && m.Position >= m.NaturalDuration.TimeSpan) m.Position = TimeSpan.Zero; m.Play(); } else m.Pause(); icon.Text = playing ? "\uE769" : "\uE768"; };
            Click(play, toggle);
            var time = new MacText { FontSize = 12, Foreground = Theme.SubText, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 4, 0), Text = "0:00" };
            var fill = new Border { Background = Theme.Accent, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var rail = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center }; rail.Children.Add(new Border { Background = Theme.Hover, CornerRadius = new CornerRadius(2) }); rail.Children.Add(fill);
            var seek = new Border { Child = rail, Background = Brushes.Transparent, Height = 30, Margin = new Thickness(8, 0, 0, 0) };
            Action draw = delegate
            {
                if (!m.NaturalDuration.HasTimeSpan) return; double all = m.NaturalDuration.TimeSpan.TotalSeconds, now = m.Position.TotalSeconds;
                fill.Width = all <= 0 ? 0 : Math.Max(0, Math.Min(1, now / all)) * rail.ActualWidth; time.Text = Clock(now) + " / " + Clock(all);
            };
            Action<MouseEventArgs> jump = delegate (MouseEventArgs e) { if (m.NaturalDuration.HasTimeSpan && rail.ActualWidth > 0) { m.Position = TimeSpan.FromSeconds(Math.Max(0, Math.Min(1, e.GetPosition(rail).X / rail.ActualWidth)) * m.NaturalDuration.TimeSpan.TotalSeconds); draw(); } };
            seek.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; seek.CaptureMouse(); jump(e); };
            seek.MouseMove += delegate (object s, MouseEventArgs e) { if (seek.IsMouseCaptured) jump(e); };
            seek.MouseLeftButtonUp += delegate { seek.ReleaseMouseCapture(); };
            var bar = new DockPanel { Margin = new Thickness(10, 6, 16, 8), Visibility = Visibility.Hidden }; DockPanel.SetDock(play, Dock.Left); DockPanel.SetDock(time, Dock.Right);
            bar.Children.Add(play); bar.Children.Add(time); bar.Children.Add(seek); Grid.SetRow(bar, 1); g.Children.Add(bar);

            Action fail = delegate
            {
                if (closing || media != m || item != mine) return; StopMedia();
                Apply(new LookContent { Kind = LookKind.Info, Header = c.Header, Type = c.Type, Image = c.Image, Thumbnail = c.Thumbnail, PixelW = c.PixelW, PixelH = c.PixelH, Rows = c.Rows, Note = "Windows не может воспроизвести этот файл" });
            };
            int began = Environment.TickCount;
            var t = clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            t.Tick += delegate { if (opened) draw(); else if (unchecked(Environment.TickCount - began) > 8000) fail(); };
            m.MediaOpened += delegate
            {
                if (closing || media != m || item != mine) return;
                opened = true; bar.Visibility = Visibility.Visible; draw();
                if (!c.Audio && m.NaturalVideoWidth > 0) { double w, h; Fit(m.NaturalVideoWidth / mon.Scale, m.NaturalVideoHeight / mon.Scale + 44, out w, out h); Place(w, h); sub.Text = m.NaturalVideoWidth + " × " + m.NaturalVideoHeight + " · " + c.Header; }
            };
            m.MediaEnded += delegate { if (closing || media != m || item != mine) return; playing = false; m.Pause(); icon.Text = "\uE768"; draw(); };
            m.MediaFailed += delegate { fail(); };
            t.Start(); m.Source = new Uri(item.Path); m.Play();
            return g;
        }
        static string Clock(double s) { var t = TimeSpan.FromSeconds(s); return t.TotalHours >= 1 ? t.ToString(@"h\:mm\:ss") : t.ToString(@"m\:ss"); }
        void StopMedia()
        {
            if (clock != null) { clock.Stop(); clock = null; }
            if (pdf != null) { pdf.Dispose(); pdf = null; }
            if (media == null) return; var m = media; media = null;
            try { m.Stop(); m.Close(); m.Source = null; } catch (InvalidOperationException) { }
        }
    }
}
