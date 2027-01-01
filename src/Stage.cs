// Stage Manager: one program is on the stage of a monitor, the others lie at the left as live pictures.
// The windows of other programs keep their places and their size. Directly below the windows of the program on the stage lies a window
// of ours as large as the monitor (Cover), which shows the desktop live and so hides everything under it; the pictures at the left are
// thumbnails that the compositor of Windows paints on it. Above it a narrow transparent window (Rail) has the icons and takes the clicks.
// When this program ends in whatever way, the two are gone and all windows are there as before.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace MacShell
{
    public class StageModule : IModule
    {
        internal const double Wide = 164;                           // what the pictures take at the left, units
        const double GlideMs = 260;
        static StageModule current; internal static Func<List<AppWindow>> Source = Shell.Windows; // tests show only their own windows
        readonly List<StageScene> scenes = new List<StageScene>(); DispatcherTimer soon, slow; IntPtr hook; Native.WinEventProc proc; DockWorker worker; bool stopped;
        readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>(); readonly HashSet<string> asked = new HashSet<string>(); bool macIcons = Features.Active("icons");
        volatile bool pumping; volatile int runs; StageScene raised; IntPtr wanted; int raisedAt;

        // Where the picture of a window lies that is not on the stage: the overview begins there. Screen pixels.
        internal static bool Rest(IntPtr h, out Rect r)
        {
            r = new Rect(); if (current == null) return false;
            foreach (var s in current.scenes) if (s.Rest(h, out r)) return true; return false;
        }

        public void Start()
        {
            current = this; worker = new DockWorker(); proc = delegate { Soon(); };
            soon = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(40) }; soon.Tick += delegate { soon.Stop(); Guard(Scan); };
            slow = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1000) }; slow.Tick += delegate { Guard(Scan); }; slow.Start(); // a program can lift its window without telling
            hook = Native.SetWinEventHook(0x000A, 0x000B, IntPtr.Zero, proc, 0, 0, 2); // a window was dragged, maybe to another monitor
            Shell.ForegroundChanged += Now; Shell.WindowsChanged += Soon; Shell.FullscreenChanged += Soon; Shell.DisplaysChanged += Again; Shell.ExplorerRestarted += Again; Features.Changed += OnFeatures;
            Again();
        }
        public void Stop()
        {
            if (stopped) return; stopped = true; if (current == this) current = null; pumping = false; runs++;
            Shell.ForegroundChanged -= Now; Shell.WindowsChanged -= Soon; Shell.FullscreenChanged -= Soon; Shell.DisplaysChanged -= Again; Shell.ExplorerRestarted -= Again; Features.Changed -= OnFeatures;
            soon.Stop(); slow.Stop(); if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook); Clear(); worker.Stop();
        }
        void Guard(Action a) { try { a(); } catch (Exception e) { Log.Error("stage", e); Clear(); } } // everything is seen again; the next scan begins anew
        void Clear() { raised = null; pumping = false; foreach (var s in scenes) try { s.Dispose(); } catch (Exception e) { Log.Error("stage", e); } scenes.Clear(); }
        void Again() { Guard(delegate { Clear(); foreach (var m in MonitorInfo.All()) scenes.Add(new StageScene(this, m)); Scan(); }); }
        internal void Later() { Soon(); }
        void Soon() { if (!stopped && !soon.IsEnabled) soon.Start(); }
        void Now() { Guard(Scan); Soon(); }
        void OnFeatures() { if (macIcons != Features.Active("icons")) { macIcons = !macIcons; icons.Clear(); asked.Clear(); } foreach (var s in scenes) s.Reset(); Soon(); } // the bar and the Dock set the height

        // The lowest of our bars that lie above everything.
        internal static IntPtr LowestPanel()
        {
            IntPtr last = Native.HWND_TOPMOST; uint me = (uint)MissionNative.GetCurrentProcessId();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid); if (pid == me && Native.IsWindowVisible(h) && (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & 8) != 0 && !Native.Text(h).StartsWith("MacShellStage")) last = h; return true;
            }, IntPtr.Zero);
            return last;
        }
        internal static string Key(AppWindow w)
        {
            if (w.Aumid != null && (w.Aumid.Contains("!") || w.Aumid.Contains("_crx_"))) return "a:" + w.Aumid.ToLowerInvariant();
            return w.ExePath != null ? "e:" + w.ExePath.ToLowerInvariant() : "p:" + w.Pid;
        }
        void Scan()
        {
            if (stopped) return; if (scenes.Count == 0) { foreach (var m in MonitorInfo.All()) scenes.Add(new StageScene(this, m)); }
            if (MissionModule.IsOpen) return;
            if (raised != null)
            {
                // The picture has arrived; now the windows themselves come up in front of it.
                bool there = Native.GetForegroundWindow() == wanted; if (pumping || (!there && unchecked(Environment.TickCount - raisedAt) < 500)) { if (!pumping) Soon(); return; }
                if (!there) raised.Reset(); raised = null; // Windows refused, or the user has gone elsewhere: the pictures begin anew
            }
            var all = Source().Where(w => (Native.GetWindowLongPtr(w.Handle, Native.GWL_EXSTYLE).ToInt64() & 8) == 0).ToList(); // topmost first; those above everything stay out of it
            var order = new List<IntPtr>(); Native.EnumWindows(delegate (IntPtr h, IntPtr l) { order.Add(h); return true; }, IntPtr.Zero);
            string front = Native.Class(Native.GetForegroundWindow()); bool desktop = front == "Progman" || front == "WorkerW"; bool move = false;
            foreach (var s in scenes) move |= s.Update(all, order, desktop);
            if (asked.Count > 64) DockIcons.Retain(icons, asked, scenes.SelectMany(s => s.IconKeys()));
            // Explorer renders its own icons. Its single list spans every display.
            if (move) Pump();
        }

        // ---------------------------------------------------------------- motion, paced by the compositor as in Mission.cs
        internal void Pump()
        {
            if (pumping) return; pumping = true; var ui = Dispatcher.CurrentDispatcher; int run = ++runs;
            var t = new Thread(delegate ()
            {
                try
                {
                    while (pumping && run == runs)
                    {
                        if (MissionNative.DwmFlush() != 0) Thread.Sleep(8);
                        ui.Invoke(DispatcherPriority.Send, new Action(delegate { if (pumping && run == runs) Guard(Step); }));
                    }
                }
                catch (Exception e) { if (!ui.HasShutdownStarted) Log.Error("stage", e); }
            });
            t.IsBackground = true; t.Name = "Stage"; t.Start();
        }
        void Step()
        {
            bool busy = false; foreach (var s in scenes) busy |= s.Step(GlideMs); if (busy) return; pumping = false;
            if (raised != null) { raisedAt = Environment.TickCount; raised.Bring(wanted); }
            Soon();
        }

        // ---------------------------------------------------------------- clicks
        internal void Choose(StageScene s, string key)
        {
            if (raised != null || MissionModule.IsOpen) return; var l = s.Windows(key); if (l.Count == 0) return;
            if (s.Aside) // the desktop is shown: first everything comes back, then this one to the front
            {
                var returning = new HashSet<IntPtr>(scenes.SelectMany(x => x.Returning())); IntPtr before = Native.GetForegroundWindow();
                if (!Flip()) return;
                // Windows brings the previous windows back one by one. A new click, key or different app ends our request.
                uint input = LookNative.LastInput(); int n = 0; var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
                t.Tick += delegate
                {
                    IntPtr f = Native.GetForegroundWindow();
                    if (stopped || ++n > 12 || !Native.IsWindow(l[0]) || f == l[0] || LookNative.LastInput() != input || (f != IntPtr.Zero && f != before && !returning.Contains(f))) { t.Stop(); return; }
                    if (Native.IsIconic(l[0]) && n < 5) return;
                    returning.Clear(); before = f; Guard(delegate { Shell.Activate(l[0]); });
                };
                t.Start(); return;
            }
            if (!s.Lift(key)) { Shell.Activate(l[0]); return; }
            raised = s; wanted = l[0]; raisedAt = Environment.TickCount; Pump();
        }
        internal void Desktop() { if (raised == null) Flip(); }
        // "Show desktop", there or back. The second half of a double click must not undo it.
        int flipAt = Environment.TickCount - 10000;
        bool Flip() { if (unchecked(Environment.TickCount - flipAt) < 900) return false; flipAt = Environment.TickCount; MenuBarModule.WinKey(0x44); return true; }

        internal BitmapSource Icon(AppWindow w, string key, int px)
        {
            BitmapSource b; string k = key + "|" + px; if (icons.TryGetValue(k, out b) || !asked.Add(k)) return b; var ui = Dispatcher.CurrentDispatcher; bool mac = macIcons;
            worker.Post(delegate
            {
                var names = new List<string>(); if (!string.IsNullOrEmpty(w.Aumid)) names.Add("shell:AppsFolder\\" + w.Aumid); if (w.ExePath != null) names.Add(w.ExePath);
                var i = DockIcons.App(names, w.Handle, px, px)[0]; if (i == null) return;
                ui.BeginInvoke(new Action(delegate { if (stopped || mac != macIcons || !DockIcons.Current(asked, k)) return; icons[k] = i; foreach (var s in scenes) s.Paint(); }));
            });
            return null;
        }
        internal string Describe() { return string.Join(" / ", scenes.Select(s => s.Describe())); }
        internal static string State { get { return current == null ? "off" : current.Describe(); } } // for the tests
    }

    // ==================================================================== one monitor
    class StageScene : IDisposable
    {
        class Thumb { public IntPtr Id, H; public string Key; public RECT Src; public Rect From, To, Cur, Slot; }
        class Group { public string Key; public List<AppWindow> W = new List<AppWindow>(); public Rect Slot; } // topmost first
        const int Most = 6, Deep = 3;                               // groups at the left, windows shown of each
        public readonly MonitorInfo Monitor; readonly StageModule owner; readonly double k; readonly StageCover cover; readonly HwndSource rail; readonly DockView view; readonly AppBar bar;
        IntPtr desk; List<Thumb> thumbs = new List<Thumb>(); List<Group> groups = new List<Group>(), left = new List<Group>(); readonly List<string> row = new List<string>(); string active, sign; Group over, pressed;
        readonly Stopwatch clock = new Stopwatch(); int tries, lower, partly; bool railUp, high; IntPtr prog; RECT room;
        public bool Covering { get; private set; } public bool Aside { get; private set; }

        public StageScene(StageModule owner, MonitorInfo m)
        {
            this.owner = owner; Monitor = m; k = m.Scale; var b = m.Bounds; cover = new StageCover(b, owner.Desktop);
            try
            {
                foreach (int a in new[] { 3, 12, 33 }) { int v = 1; Native.DwmSetWindowAttribute(cover.Handle, a, ref v, 4); } // no transitions, not part of "peek at desktop", square corners
                MissionNative.SetProp(cover.Handle, "NonRudeHWND", new IntPtr(1)); // not a full-screen program
                rail = new HwndSource(new HwndSourceParameters("MacShellStage") { PositionX = b.Left, PositionY = b.Top, Width = Px(StageModule.Wide), Height = b.Height, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = 0x08000080 });
                rail.CompositionTarget.BackgroundColor = Colors.Transparent; var whole = new MissionNative.MARGINS { L = -1, R = -1, T = -1, B = -1 }; MissionNative.DwmExtendFrameIntoClientArea(rail.Handle, ref whole); // per-pixel alpha
                foreach (int a in new[] { 3, 12, 33 }) { int v = 1; Native.DwmSetWindowAttribute(rail.Handle, a, ref v, 4); }
                rail.AddHook(Proc); view = new DockView(); TextOptions.SetTextRenderingMode(view, TextRenderingMode.Grayscale); view.SetScale(1 / rail.CompositionTarget.TransformToDevice.M11); rail.RootVisual = view;
                bar = new AppBar(cover.Handle, AppBar.Left); bar.Reserve(m, Px(StageModule.Wide)); Wallpaper();
            }
            catch { Dispose(); throw; }
        }
        int Px(double u) { return (int)Math.Round(u * k); }
        void Wallpaper()
        {
            IntPtr p = prog = Native.FindWindow("Progman", null); if (p == IntPtr.Zero || MissionNative.DwmRegisterThumbnail(cover.Handle, p, out desk) != 0) { desk = IntPtr.Zero; return; }
            RECT w; Native.GetWindowRect(p, out w); var b = Monitor.Bounds; var t = new MissionNative.THUMB { Flags = 1 | 2 | 4 | 8, Opacity = 255, Visible = 1 };
            t.Dest.Right = b.Width; t.Dest.Bottom = b.Height; t.Src.Left = b.Left - w.Left; t.Src.Top = b.Top - w.Top; t.Src.Right = t.Src.Left + b.Width; t.Src.Bottom = t.Src.Top + b.Height; MissionNative.DwmUpdateThumbnailProperties(desk, ref t);
        }
        public void Reset() { sign = null; }
        public IEnumerable<IntPtr> Returning() { return groups.SelectMany(g => g.W).Select(w => w.Handle).Where(Native.IsIconic); }
        public List<IntPtr> Windows(string key) { var g = left.FirstOrDefault(x => x.Key == key); return g == null ? new List<IntPtr>() : g.W.Select(w => w.Handle).ToList(); }
        public bool Rest(IntPtr h, out Rect r)
        {
            r = new Rect(); if (!Covering) return false; var t = thumbs.FirstOrDefault(x => x.H == h && x.Key != active); if (t == null) return false;
            r = t.Slot; r.Offset(Monitor.Bounds.Left, Monitor.Bounds.Top); return true;
        }

        // Everything as it should be for the windows there are now. all: topmost first, order: every window from the top. True if something moves.
        public bool Update(List<AppWindow> all, List<IntPtr> order, bool desktop)
        {
            if (Shell.IsFullscreen(Monitor)) { Hide(); return false; }
            if (desk != IntPtr.Zero && !Native.IsWindow(prog)) { MissionNative.DwmUnregisterThumbnail(desk); desk = IntPtr.Zero; } // Explorer has gone
            if (desk == IntPtr.Zero) Wallpaper(); if (desk == IntPtr.Zero) { Hide(); return false; } // Explorer is not there yet
            var mine = all.Where(w => Native.MonitorFromWindow(w.Handle, 2) == Monitor.Handle).ToList(); var open = mine.Where(w => !Native.IsIconic(w.Handle)).ToList();
            // Windows is minimising one after the other for "show desktop": the programs of a moment ago stay the ones at the left.
            if (desktop && open.Count > 0 && Covering && partly < 15 && groups.Any(g => g.W.Any(w => Native.IsWindow(w.Handle) && Native.IsIconic(w.Handle)))) { partly++; owner.Later(); return false; }
            if (!desktop) partly = 0;
            if (open.Count == 0)
            {
                // "Show desktop" minimises everything: the programs stay at the left. Otherwise there is nothing to show.
                if (Aside || (Covering && desktop)) groups = groups.Select(g => new Group { Key = g.Key, W = mine.Where(w => g.W.Any(x => x.Handle == w.Handle)).ToList() }).Where(g => g.W.Count > 0).ToList(); else groups.Clear();
                Aside = desktop && groups.Count > 0; Cover(false); if (!Aside) { Hide(); return false; }
                if (active != null) { row.Remove(active); row.Insert(0, active); active = null; }
                Arrange(false); Rail(IntPtr.Zero, order); return false;
            }
            Aside = false; int f = open.FindIndex(w => w.Handle == Native.GetForegroundWindow());
            if (f > 0 && StageModule.Key(open[f]) != StageModule.Key(open[0]) && lower < 4)
            {
                // The active window is not the topmost one, as Windows leaves it after "show desktop". Those above it go below it.
                lower++; string k0 = StageModule.Key(open[f]); var above = open.Take(f).Where(w => StageModule.Key(w) != k0).ToList(); IntPtr after = open[f].Handle;
                foreach (var w in above) { Native.SetWindowPos(w.Handle, after, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x4000); after = w.Handle; }
                open = open.Take(f + 1).Except(above).Concat(above).Concat(open.Skip(f + 1)).ToList(); owner.Later();
            }
            else if (f == 0) lower = 0;
            else if (f > 0 && StageModule.Key(open[f]) != StageModule.Key(open[0])) open = open.Skip(f).Concat(open.Take(f)).ToList(); // those above do not let themselves be moved, a program run as administrator; the stage still belongs to the active one
            groups = open.GroupBy(StageModule.Key).Select(g => new Group { Key = g.Key, W = g.ToList() }).ToList();
            string now = groups[0].Key; if (now != active) { int i = row.IndexOf(now); if (active != null && groups.Any(g => g.Key == active)) { if (i >= 0) row[i] = active; else row.Insert(0, active); } active = now; }
            row.RemoveAll(x => x == active || groups.All(g => g.Key != x)); foreach (var g in groups) if (g.Key != active && !row.Contains(g.Key)) row.Add(g.Key);
            Stack(open, order); return Arrange(true);
        }
        // The cover goes directly below the windows on the stage. Those of the same program that lie deeper are brought up to the others.
        void Stack(List<AppWindow> open, List<IntPtr> order)
        {
            int n = 0; while (n < open.Count && StageModule.Key(open[n]) == active) n++; var deeper = open.Skip(n).Where(w => StageModule.Key(w) == active).ToList(); IntPtr last = open[n - 1].Handle;
            if (deeper.Count == 0) tries = 0;
            else if (tries < 4) { tries++; IntPtr after = last; foreach (var w in deeper) { Native.SetWindowPos(w.Handle, after, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x4000); after = w.Handle; } owner.Later(); }
            Rail(last, order);
        }
        void Rail(IntPtr below, List<IntPtr> order)
        {
            uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW;
            if (below == IntPtr.Zero) { if (!high || !railUp) Native.SetWindowPos(rail.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, flags); high = railUp = true; return; } // Windows has put the desktop above all others
            if (high) { high = false; Native.SetWindowPos(rail.Handle, new IntPtr(-2), 0, 0, 0, 0, flags & ~Native.SWP_SHOWWINDOW); order.Remove(rail.Handle); }
            // Right already: nothing but windows that cannot be seen between them.
            int a = order.IndexOf(below), r = order.IndexOf(rail.Handle), c = order.IndexOf(cover.Handle);
            bool good = railUp && Covering && a >= 0 && r > a && c > r && order.Skip(a + 1).Take(c - a - 1).All(h => h == rail.Handle || !Native.IsWindowVisible(h) || Shell.Cloaked(h) || Native.IsIconic(h));
            if (!good) { Native.SetWindowPos(rail.Handle, below, 0, 0, 0, 0, flags); Native.SetWindowPos(cover.Handle, rail.Handle, 0, 0, 0, 0, flags); }
            railUp = Covering = true;
        }
        void Cover(bool on) { if (Covering == on) return; Covering = on; if (!on) Native.ShowWindow(cover.Handle, Native.SW_HIDE); }
        void Hide() { Cover(false); if (railUp) { railUp = false; Native.ShowWindow(rail.Handle, Native.SW_HIDE); } if (thumbs.Count > 0) { Free(thumbs); thumbs.Clear(); } sign = null; Aside = false; over = pressed = null; }
        static void Free(List<Thumb> l) { foreach (var t in l) MissionNative.DwmUnregisterThumbnail(t.Id); }

        // Places the pictures. Those that were somewhere else glide there; the program that leaves the stage begins where its windows are.
        bool Arrange(bool live)
        {
            var next = row.Select(x => groups.FirstOrDefault(g => g.Key == x)).Where(g => g != null).Take(Most).ToList(); room = Free();
            string now = live + active + room.Top + room.Bottom + string.Join(";", next.Select(g => g.Key + string.Join(",", g.W.Take(Deep).Select(w => { RECT r; Native.GetWindowRect(w.Handle, out r); return w.Handle + ":" + r.Left + ":" + r.Top + ":" + r.Width + ":" + r.Height; }))));
            if (now == sign) return false; bool first = sign == null; sign = now; left = next; Slots(); var old = thumbs; thumbs = new List<Thumb>(); bool move = false;
            if (live) foreach (var g in left) foreach (var w in g.W.Take(Deep).Reverse())
                    {
                        var t = Make(g, w, g.W.IndexOf(w)); if (t == null) continue; var was = old.FirstOrDefault(x => x.H == w.Handle);
                        t.To = t.Slot; t.From = t.Cur = first ? t.Slot : was != null ? was.Cur : Home(w) ?? t.Slot; move |= t.Cur != t.To; Show(t); thumbs.Add(t);
                    }
            Free(old); over = pressed = null; Paint(); if (move) clock.Restart(); return move;
        }
        RECT Free()
        {
            var m = MonitorInfo.All().FirstOrDefault(x => x.Handle == Monitor.Handle) ?? Monitor; var i = m.Inner; return new RECT { Top = i.Top - Monitor.Bounds.Top, Bottom = i.Bottom - Monitor.Bounds.Top };
        }
        void Slots()
        {
            double h = 88 * k, each = Math.Min(126 * k, (room.Height - 24 * k) / Math.Max(1, left.Count)); h = Math.Min(h, each - 38 * k); h = Math.Max(24 * k, h);
            double y = room.Top + (room.Height - each * left.Count) / 2 + (each - h) / 2 - 6 * k;
            foreach (var g in left) { g.Slot = new Rect(Math.Round(18 * k), Math.Round(y), Math.Round(132 * k), Math.Round(h)); y += each; }
            // The rail is only as high as the pictures: beside them the mouse meets the cover, or the desktop.
            railTop = left.Count == 0 ? room.Top : (int)(left[0].Slot.Top - 10 * k); int low = left.Count == 0 ? railTop + 1 : (int)(left[left.Count - 1].Slot.Bottom + 26 * k);
            Native.SetWindowPos(rail.Handle, IntPtr.Zero, Monitor.Bounds.Left, Monitor.Bounds.Top + railTop, Px(StageModule.Wide), low - railTop, Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        }
        int railTop;
        Thumb Make(Group g, AppWindow w, int depth)
        {
            var tile = new MissionModule.Tile { W = w, Stage = null }; if (!MissionModule.Measure(tile, Monitor)) return null;
            IntPtr id; if (MissionNative.DwmRegisterThumbnail(cover.Handle, w.Handle, out id) != 0) return null;
            int n = Math.Min(Deep, g.W.Count); double step = 7 * k, rw = g.Slot.Width - step * (n - 1), rh = g.Slot.Height - step * (n - 1), f = Math.Min(1, Math.Min(rw / tile.Home.Width, rh / tile.Home.Height)), tw = tile.Home.Width * f, th = tile.Home.Height * f;
            return new Thumb { Id = id, H = w.Handle, Key = g.Key, Src = MissionModule.Crop(tile, id), Slot = new Rect(Math.Round(g.Slot.X + (rw - tw) / 2 + step * depth), Math.Round(g.Slot.Bottom - th - step * depth), Math.Round(tw), Math.Round(th)) };
        }
        Rect? Home(AppWindow w) { var t = new MissionModule.Tile { W = w }; if (!MissionModule.Measure(t, Monitor)) return null; t.Home.Offset(-Monitor.Bounds.Left, -Monitor.Bounds.Top); return t.Home; }
        static void Show(Thumb t)
        {
            var p = new MissionNative.THUMB { Flags = 1 | 4 | 8 | (t.Src.Width > 0 ? 2u : 0), Opacity = 255, Visible = 1, Src = t.Src };
            p.Dest.Left = (int)Math.Round(t.Cur.Left); p.Dest.Top = (int)Math.Round(t.Cur.Top); p.Dest.Right = (int)Math.Round(t.Cur.Right); p.Dest.Bottom = (int)Math.Round(t.Cur.Bottom); MissionNative.DwmUpdateThumbnailProperties(t.Id, ref p);
        }
        public bool Step(double ms)
        {
            if (!clock.IsRunning) return false; double q = Math.Min(1, clock.Elapsed.TotalMilliseconds / ms), e = 1 - Math.Pow(1 - q, 3);
            foreach (var t in thumbs) { if (t.Cur == t.To) continue; t.Cur = q >= 1 ? t.To : new Rect(t.From.X + (t.To.X - t.From.X) * e, t.From.Y + (t.To.Y - t.From.Y) * e, t.From.Width + (t.To.Width - t.From.Width) * e, t.From.Height + (t.To.Height - t.From.Height) * e); Show(t); }
            if (q >= 1) clock.Reset(); return q < 1;
        }

        // A click at the left: the cover comes to the front showing just what is on the screen, the chosen program grows to its place on it and
        // the one on the stage shrinks into the gap. Only then the real windows are brought up, behind which the cover then goes.
        public bool Lift(string key)
        {
            var g = left.FirstOrDefault(x => x.Key == key); var a = groups.FirstOrDefault(x => x.Key == active); if (g == null || a == null || !Covering) return false;
            a.Slot = g.Slot; var fly = new List<Thumb>();
            foreach (var w in Enumerable.Reverse(a.W)) { var t = Make(a, w, Math.Min(Deep - 1, a.W.IndexOf(w))); var h = Home(w); if (t == null) continue; if (h == null) { MissionNative.DwmUnregisterThumbnail(t.Id); continue; } t.From = t.Cur = h.Value; t.To = t.Slot; Show(t); fly.Add(t); }
            foreach (var t in thumbs.Where(x => x.Key == key).ToList()) { var w = g.W.FirstOrDefault(x => x.Handle == t.H); var n = w == null ? null : Make(g, w, g.W.IndexOf(w)); var h = w == null ? null : Home(w); if (n == null) continue; MissionNative.DwmUnregisterThumbnail(t.Id); thumbs.Remove(t); n.From = n.Cur = t.Cur; n.To = h ?? n.Slot; Show(n); fly.Add(n); }
            thumbs.AddRange(fly); uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
            // For the moment of the glide above all windows but the bar and the Dock: Windows lets nobody else above the active one. Rail puts it back.
            Native.SetWindowPos(rail.Handle, StageModule.LowestPanel(), 0, 0, 0, 0, flags); Native.SetWindowPos(cover.Handle, rail.Handle, 0, 0, 0, 0, flags);
            over = pressed = null; left[left.IndexOf(g)] = a; Paint(); clock.Restart(); lifted = g; return true;
        }
        Group lifted;
        // The windows of the chosen program, the topmost one last so that it is in front.
        public void Bring(IntPtr top)
        {
            var g = lifted; lifted = null; Shell.Activate(top); if (g == null) return; IntPtr after = top;
            foreach (var w in g.W) if (w.Handle != top) { Native.SetWindowPos(w.Handle, after, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x4000); after = w.Handle; }
        }

        // ---------------------------------------------------------------- icons, names and the mouse
        static readonly Brush Catch = Theme.Frozen(1, 0, 0, 0), Card = Theme.Frozen(0x66, 0x2A, 0x2A, 0x2E), Pill = Theme.Frozen(0xD9, 0x2A, 0x2A, 0x2D);
        static readonly Pen Ring = MakeRing(); static Pen MakeRing() { var p = new Pen(Theme.Frozen(0xB0, 0xFF, 0xFF, 0xFF), 2); p.Freeze(); return p; }
        internal IEnumerable<string> IconKeys() { return left.Select(g => g.Key + "|" + Px(32)); }
        public void Paint()
        {
            if (view == null) return;
            using (var dc = view.Open())
                foreach (var g in left)
                {
                    var r = g.Slot; r.Offset(0, -railTop); var hot = r; hot.Inflate(8 * k, 8 * k); hot.Height += 14 * k; dc.DrawRoundedRectangle(Catch, g == over ? Ring : null, hot, 10 * k, 10 * k);
                    if (Aside) { var c = r; c.Inflate(-10 * k, -4 * k); dc.DrawRoundedRectangle(Card, null, c, 9 * k, 9 * k); }
                    int px = Px(32); var icon = owner.Icon(g.W[0], g.Key, px); double x = Math.Round(r.X - 8 * k), y = Math.Round(r.Bottom - 14 * k); if (icon != null) dc.DrawImage(icon, new Rect(x, y, px, px));
                    if (g != over) continue; string name = Native.Text(g.W[0].Handle); if (name.Length == 0) name = g.W[0].Title;
                    var t = new MacLine(name.Replace('\n', ' ').Replace('\r', ' '), Theme.Font, 11.5 * k, FontWeights.Medium, Theme.Text.Dark, 92 * k, scale: k); double pw = Math.Ceiling(t.Width) + 14 * k, ph = Math.Round(20 * k), lx = x + px + 4 * k, ly = Math.Round(r.Bottom + 1 * k);
                    dc.DrawRoundedRectangle(Pill, null, new Rect(lx, ly, pw, ph), ph / 2, ph / 2); t.Draw(dc, new Point(Math.Round(lx + 7 * k), Math.Round(ly + (ph - t.Height) / 2)));
                }
        }
        Group Hit(IntPtr l) { long v = l.ToInt64(); var p = new Point((short)(v & 0xFFFF), (short)((v >> 16) & 0xFFFF) + railTop); return left.FirstOrDefault(g => { var r = g.Slot; r.Inflate(8 * k, 8 * k); r.Height += 14 * k; return r.Contains(p); }); }
        bool following;
        IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            try
            {
                if (msg == 0x21) { handled = true; return new IntPtr(3); } // WM_MOUSEACTIVATE: MA_NOACTIVATE
                if (msg == 0x200) { if (!following) { following = true; var t = new StageNative.TRACK { Size = Marshal.SizeOf(typeof(StageNative.TRACK)), Flags = 2, Window = h }; StageNative.TrackMouseEvent(ref t); } var g = Hit(l); if (g != over) { over = g; Paint(); } }
                else if (msg == 0x2A3) { following = false; pressed = null; if (over != null) { over = null; Paint(); } }
                else if (msg == 0x201) pressed = Hit(l);
                else if (msg == 0x202) { var g = Hit(l); var p = pressed; pressed = null; if (g == p) { if (g != null) owner.Choose(this, g.Key); else if (!Aside) owner.Desktop(); } } // beside the pictures there is only wallpaper
            }
            catch (Exception e) { Log.Error("stage", e); }
            return IntPtr.Zero;
        }
        public string Describe() { return Monitor.Device + " cover=" + Covering + " aside=" + Aside + " groups=" + groups.Count + " left=" + left.Count + " thumbs=" + thumbs.Count; }

        bool disposed;
        public void Dispose()
        {
            if (disposed) return; disposed = true; Free(thumbs); thumbs.Clear(); if (desk != IntPtr.Zero) MissionNative.DwmUnregisterThumbnail(desk);
            if (bar != null) bar.Release(); if (rail != null) { rail.RootVisual = null; rail.Dispose(); } MissionNative.RemoveProp(cover.Handle, "NonRudeHWND"); cover.DestroyHandle();
        }
    }

    // A black window that never takes the focus; the compositor paints the desktop on it.
    class StageCover : System.Windows.Forms.NativeWindow
    {
        readonly Action click; bool down;
        public StageCover(RECT r, Action click)
        {
            this.click = click; CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellStageBase", X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height, Style = unchecked((int)0x80000000), ExStyle = 0x08000080 });
        }
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x14) { RECT r; MissionNative.GetClientRect(Handle, out r); MissionNative.FillRect(m.WParam, ref r, MissionNative.GetStockObject(4)); m.Result = new IntPtr(1); return; }
            if (m.Msg == 0x21) { m.Result = new IntPtr(3); return; }
            if (m.Msg == 0x201) down = true; else if (m.Msg == 0x202 && down) { down = false; click(); }
            base.WndProc(ref m);
        }
    }

    // Recover a list hidden by MacShell <= 1.5 after an interrupted session.
    // Never change the user's Show desktop icons preference during Stage Manager.
    static class DesktopIcons
    {
        static string StateFile { get { return Path.Combine(Log.Dir, "icons.state"); } }
        internal static IntPtr List()
        {
            IntPtr p = Native.FindWindow("Progman", null), v = Native.FindWindowEx(p, IntPtr.Zero, "SHELLDLL_DefView", null), w = IntPtr.Zero;
            while (v == IntPtr.Zero && (w = Native.FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero) v = Native.FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
            return v == IntPtr.Zero ? IntPtr.Zero : Native.FindWindowEx(v, IntPtr.Zero, "SysListView32", null);
        }
        static DispatcherTimer retry; static IntPtr requested;
        public static bool Lost { get { return File.Exists(StateFile); } }
        public static void Show()
        {
            if (retry != null) retry.Stop(); if (!Lost) return;
            IntPtr l = List();
            if (l != IntPtr.Zero)
            {
                if (requested == l && Native.IsWindowVisible(l) && List() == l)
                {
                    try { File.Delete(StateFile); requested = IntPtr.Zero; return; } catch (Exception e) { Log.Error("desktop icons", e); }
                }
                else if (Native.ShowWindowAsync(l, Native.SW_SHOWNA)) requested = l;
            }
            // Explorer may be between desktop windows.
            if (Application.Current == null || !Application.Current.Dispatcher.CheckAccess()) return;
            if (retry == null) { retry = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) }; retry.Tick += delegate { Show(); }; }
            retry.Start();
        }
    }

    static class StageNative
    {
        [StructLayout(LayoutKind.Sequential)] public struct TRACK { public int Size, Flags; public IntPtr Window; public int Hover; }
        [DllImport("user32.dll")] public static extern bool TrackMouseEvent(ref TRACK t);
        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] public static extern IntPtr GetWindowLongPtr(IntPtr h, int i);
    }
}
