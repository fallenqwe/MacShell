// "Все окна": an overview of the open windows, like Mission Control.
// Per monitor three own topmost windows, from the bottom: Base (black, with a live DWM thumbnail of the desktop, made darker by
// its opacity), Glass (compositor blur of Base) and Stage (WPF for outline and label, plus one live thumbnail per window).
// They exist only while the overview is up (Glass stays, hidden). The user's windows are never touched, only covered.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    public class MissionModule : IModule
    {
        internal enum Phase { Closed, Preparing, Opening, Open, Closing }
        const double OpenMs = Theme.OverviewIn, CloseMs = Theme.OverviewOut, Dim = 1 - Theme.DesktopShade, DimNoBlur = 1 - Theme.DesktopShadePlain; // Dim: brightness that is left of the desktop

        internal class Thumb { public MissionStage Stage; public IntPtr Id; public RECT Src; }
        internal class Tile
        {
            public AppWindow W; public MissionStage Stage; public Rect Home, From, To, Cur; // screen pixels
            public RECT Outer, Frame; // with the invisible borders, and without
            public bool Aside; public Rect Rest; // Stage Manager: it lies at the left as a picture, there
            public readonly List<Thumb> Thumbs = new List<Thumb>();
            public string IconKey { get { return (string.IsNullOrEmpty(W.Aumid) && string.IsNullOrEmpty(W.ExePath) ? "|" + W.Handle : W.Aumid + "|" + W.ExePath) + "|" + (int)Math.Round(20 * Stage.Monitor.Scale); } }
        }

        static MissionModule current;
        internal static Func<List<AppWindow>> Source = Shell.Windows; // tests show only their own windows
        internal Phase Now = Phase.Closed;
        internal readonly List<MissionStage> Stages = new List<MissionStage>();
        internal readonly List<Tile> Tiles = new List<Tile>();        // bottom window first
        internal Tile Selected;
        Tile pressed; bool down, activated, focused, stopped; volatile bool rendering; volatile int runs, beat, guards; volatile bool stalled; int opened; int warm, away, focusAt; IntPtr before; POINT cursor;
        double dim, dimFrom, dimTo; readonly Stopwatch clock = new Stopwatch(); DispatcherTimer watch, prewarm;
        DockWorker worker; readonly Dictionary<string, BitmapSource> icons = new Dictionary<string, BitmapSource>(); readonly HashSet<string> asked = new HashSet<string>();

        // ---------------------------------------------------------------- for the other modules, UI thread only
        public static bool IsOpen { get { return current != null && current.Now != Phase.Closed && current.Now != Phase.Closing; } }
        public static void Toggle() { Toggle(false); }
        // over: also over a full-screen program, whose window is then one of the pictures (Win+Tab).
        public static void Toggle(bool over) { var m = current; if (m != null) { if (m.Now == Phase.Closed) m.over = over; Toggle((ICollection<IntPtr>)null); } }
        bool over;
        // windows: only these, for "show all windows" of one app in the Dock; null: all.
        public static void Toggle(ICollection<IntPtr> windows) { var m = current; if (m != null) { if (windows != null) m.over = false; m.only = windows; m.Guard(m.ToggleNow); } }
        ICollection<IntPtr> only;

        // The desktops, see Spaces.cs. A change that Windows has made shows in the registry; Watch looks there.
        bool spaces, go, asking; int settle, sync, goAt; List<Guid> ids = new List<Guid>(); Guid desk, goal; Tile drag; POINT grip;
        public void Start()
        {
            current = this;
            // Low-priority work must not delay it: it also ends animations that nobody drives any more.
            watch = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(80) }; watch.Tick += delegate { Guard(Watch); };
            Shell.DisplaysChanged += Kill; Shell.WindowsChanged += OnWindows; Shell.FullscreenChanged += OnFullscreen; Features.Changed += OnFeatures;
            // The first use of WPF windows and the compositor costs a few hundred ms; spend them now, not at the first click.
            prewarm = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(3) };
            prewarm.Tick += delegate
            {
                prewarm.Stop(); if (Now != Phase.Closed) return; if (Features.Active("spaces")) Spaces.Warm();
                try { var m = MonitorInfo.All().FirstOrDefault(x => x.Primary); if (m != null) using (var s = new MissionStage(this, m)) { MissionLayout.Arrange(new[] { new Rect(0, 0, 800, 600) }, new Rect(0, 0, 1000, 800), 1); s.Draw(null, null, true); } }
                catch (Exception e) { Log.Error("mission prewarm", e); }
            };
            prewarm.Start();
        }
        public void Stop()
        {
            if (stopped) return; stopped = true; if (current == this) current = null;
            Shell.DisplaysChanged -= Kill; Shell.WindowsChanged -= OnWindows; Shell.FullscreenChanged -= OnFullscreen; Features.Changed -= OnFeatures;
            if (prewarm != null) prewarm.Stop();
            Kill(); MissionGlass.Clear(); if (worker != null) worker.Stop(); Spaces.Stop();
        }

        // Any error takes the overview off the screen at once.
        internal void Guard(Action a) { try { a(); } catch (Exception e) { Log.Error("mission", e); Kill(); } }

        // ---------------------------------------------------------------- open
        void ToggleNow()
        {
            if (Now == Phase.Closed) { StartModule.Dismiss(); if (SpotlightModule.IsOpen) SpotlightModule.Toggle(); Open(); }
            else if (Now == Phase.Closing) { if (!activated) { Run(Phase.Opening); Focus(); } } // changed their mind half way
            else if (unchecked(Environment.TickCount - opened) > MissionNative.GetDoubleClickTime()) Close(null, true); // the second half of a double click must not close it
        }

        void Open()
        {
            var mons = MonitorInfo.All().Where(m => over || !Shell.IsFullscreen(m)).ToList(); if (mons.Count == 0) return;
            before = Native.GetForegroundWindow(); Native.GetCursorPos(out cursor);
            Selected = pressed = null; down = activated = focused = false; away = 0; dim = 0; Now = Phase.Preparing; opened = Environment.TickCount;
            var bars = OwnTopmost();
            // Lift our bars above other topmost windows, keeping their order; the overview then goes right below them.
            for (int i = bars.Count - 1; i >= 0; i--) Native.SetWindowPos(bars[i], Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
            bars = OwnTopmost();
            IntPtr after = bars.Count > 0 ? bars[bars.Count - 1] : Native.HWND_TOPMOST;
            spaces = only == null && Features.Active("spaces"); go = asking = false; settle = 0; drag = null; picked = new SpaceHit(); if (spaces) { if (!Spaces.Ready) Spaces.Warm(); ids = Spaces.Ids(out desk); spaces = ids.Count > 0 || Named(); }
            foreach (var m in mons)
            {
                var s = new MissionStage(this, m); Stages.Add(s); var a = Area(m, bars); s.Place(after);
                if (spaces) { s.Strip = new MissionStrip(s, a.Y); s.Strip.Set(ids, desk); double cut = Math.Min(a.Height - 200, MissionStrip.Height * m.Scale); if (cut > 0) { a.Y += cut; a.Height -= cut; } }
                s.Area = a;
            }
            Collect(); Aim(); foreach (var s in Stages) s.Draw(null, null, Bare(s)); if (spaces) Gather();
            Push(); warm = 0; clock.Restart(); watch.Start(); CompositionTarget.Rendering -= Warm; CompositionTarget.Rendering += Warm;
            LoadIcons();
        }
        // A Windows that has never had a second desktop may not have written the list yet; then its one desktop has no number.
        bool Named() { ids = new List<Guid> { Guid.Empty }; desk = Guid.Empty; return true; }
        bool Bare(MissionStage s) { return only == null && !go && settle == 0 && !Tiles.Any(t => t.Stage == s); }
        // The windows of the desktop that is shown now.
        void Collect()
        {
            var list = Source(); if (only != null) list = list.Where(w => only.Contains(w.Handle)).ToList(); list.Reverse(); // thumbnails cover each other in the order of registration
            foreach (var w in list)
            {
                if (Native.IsIconic(w.Handle)) continue;
                IntPtr mon = Native.MonitorFromWindow(w.Handle, 2); var s = Stages.FirstOrDefault(x => x.Monitor.Handle == mon); if (s == null) continue;
                var t = new Tile { W = w, Stage = s }; if (!Measure(t)) continue;
                t.Aside = StageModule.Rest(w.Handle, out t.Rest); t.Cur = t.Aside ? t.Rest : t.Home; Register(t); if (t.Thumbs.Count > 0) Tiles.Add(t);
            }
        }
        void Aim()
        {
            foreach (var s in Stages)
            {
                var mine = Tiles.Where(t => t.Stage == s).ToList(); var to = MissionLayout.Arrange(mine.Select(t => t.Home).ToArray(), s.Area, s.Monitor.Scale);
                for (int i = 0; i < mine.Count; i++) mine[i].To = to[i];
            }
        }

        // ---------------------------------------------------------------- desktops
        void Gather()
        {
            if (asking) return; asking = true; int n = opened;
            Spaces.Gather(delegate (List<KeyValuePair<AppWindow, Guid>> all) { asking = false; if (n == opened && IsOpen) Guard(delegate { foreach (var s in Stages) if (s.Strip != null) s.Strip.Fill(all); if (drag != null) Lift(drag); }); });
        }
        // Every 80 ms while the overview is up. settle: a moment for Windows to show the windows of the other desktop.
        void Follow()
        {
            if (!spaces || Now == Phase.Closing) return; Guid now; var l = Spaces.Ids(out now); if (l.Count == 0) return;
            bool moved = now != desk && !(desk == Guid.Empty && ids.Count == 1); if (moved || !l.SequenceEqual(ids))
            {
                EndCarry(false); if (naming != null && !l.SequenceEqual(ids)) EndName(false); ids = l; desk = now; foreach (var s in Stages) s.Strip.Set(ids, desk); if (moved) { EndDrag(false); settle = 2; Redraw(); } else { Gather(); Redraw(); }
            }
            else if (settle > 0) { if (--settle == 0) { if (go && desk != goal && unchecked(Environment.TickCount - goAt) < 1500) settle = 1; else Arrive(); } } // several steps away: on to the last one
            else if (go) { if (unchecked(Environment.TickCount - goAt) > 1500) go = false; } // Windows has not switched
            else if (settle == 0 && drag == null && ++sync % 12 == 0) Gather(); // windows that were moved, opened or closed
        }
        // Another desktop is there now: its windows take the place of the old ones, and when it was chosen here they glide to where they belong.
        void Arrive()
        {
            foreach (var t in Tiles.ToList()) Unregister(t); Tiles.Clear(); Selected = pressed = null; down = false; Collect(); Aim(); foreach (var t in Tiles) t.Cur = t.To; Push(); LoadIcons(); Gather();
            before = IntPtr.Zero; focused = false; away = 0; if (Now == Phase.Opening) { SetProgress(1); Finish(); } Redraw();
            bool there = go && desk == goal; go = false;
            if (there) { var t = Tiles.LastOrDefault(); if (t != null) Close(t, true); else Close(null, true); } else Focus();
        }
        void Choose(SpaceHit h)
        {
            if (settle > 0 || go) return;
            if (h.Part == SpacePart.Plus) { if (Spaces.Ready) Spaces.Create((ok, id) => { if (!ok) System.Media.SystemSounds.Beep.Play(); }); else Spaces.KeyNew(); return; }
            Guid id0 = ids[h.N]; int at = ids.IndexOf(desk);
            if (h.Part == SpacePart.Name) { Name(h.N); return; }
            if (h.Part == SpacePart.Close) { if (Spaces.Ready) Spaces.Remove(id0, ok => { if (!ok) System.Media.SystemSounds.Beep.Play(); }); else Spaces.KeyClose(); return; }
            if (id0 == desk) { Close(null, true); return; }
            go = true; goal = id0; goAt = Environment.TickCount; if (Spaces.Ready) Spaces.Switch(id0, ok => { if (!ok) { go = false; System.Media.SystemSounds.Beep.Play(); } }); else Spaces.KeySwitch(h.N - at);
        }
        MissionStrip StripAt(POINT p) { var s = Stages.FirstOrDefault(x => x.Contains(p)); return s == null ? null : s.Strip; }
        bool OverStrip(POINT p)
        {
            var strip = StripAt(p); var h = strip == null ? new SpaceHit() : strip.Hit(p); bool changed = false;
            foreach (var s in Stages) if (s.Strip != null) { var x = s.Strip == strip ? h : new SpaceHit(); if (!x.Same(s.Strip.Over)) { s.Strip.Over = x; changed = true; } }
            if (changed) Redraw(); return h.Part != SpacePart.None;
        }

        // ---- a name of one's own: a click on it, then type. Enter or a click elsewhere keeps it, Esc does not, nothing at all gives the number back.
        MissionStrip naming; Guid named;
        void Name(int n)
        {
            POINT p; Native.GetCursorPos(out p); var s = StripAt(p) ?? Stages.Select(x => x.Strip).FirstOrDefault(x => x != null); if (s == null || n >= ids.Count || !Spaces.Ready) return;
            EndName(true); naming = s; named = ids[n]; s.Naming = n; s.Typed = s.NameOf(n); s.Fresh = true; Selected = null; Native.SetForegroundWindow(Stages.First(x => x.Strip == s).Handle); Redraw();
        }
        void EndName(bool keep)
        {
            var s = naming; if (s == null) return; naming = null; string text = s.Typed.Trim(); int n = s.Naming; bool same = s.Fresh; s.Naming = -1; Redraw(); if (!keep || same || n >= ids.Count || text == s.NameOf(n)) return;
            Guid id = named; Spaces.Rename(id, text, ok => { if (!ok) System.Media.SystemSounds.Beep.Play(); else if (IsOpen) Guard(delegate { foreach (var x in Stages) if (x.Strip != null) x.Strip.Set(ids, desk); Redraw(); }); });
        }
        internal bool Typing { get { return naming != null; } }
        internal void Type(char c)
        {
            var s = naming; if (s == null) return; if (c == '\b') { if (s.Fresh) s.Typed = ""; else if (s.Typed.Length > 0) s.Typed = s.Typed.Substring(0, s.Typed.Length - (s.Typed.Length > 1 && char.IsLowSurrogate(s.Typed[s.Typed.Length - 1]) ? 2 : 1)); }
            else if (char.IsControl(c)) return; else { if (s.Fresh) s.Typed = ""; if (s.Typed.Length < 40) s.Typed += c; }
            s.Fresh = false; Redraw();
        }

        // ---- the order: a desktop is carried to another place
        MissionStrip carrier; Guid carriedId;
        void Carry(POINT p)
        {
            if (carrier == null)
            {
                var s = StripAt(grip); int n = picked.N; picked = new SpaceHit(); if (s == null || n >= ids.Count) return; EndName(true); carrier = s; carriedId = ids[n]; s.Moving = n; s.Over = new SpaceHit(); MissionNative.SetCapture(Stages.First(x => x.Strip == s).Handle);
            }
            int slot = carrier.SlotAt(p.X); if (slot != carrier.Slot) { carrier.Slot = slot; } Redraw();
        }
        void EndCarry(bool drop)
        {
            var s = carrier; if (s == null) return; carrier = null; int from = s.Moving, slot = s.Slot; s.Moving = -1; MissionNative.ReleaseCapture(); Redraw(); if (!drop || from < 0 || from >= ids.Count || ids[from] != carriedId) return;
            int to = slot > from ? slot - 1 : slot; if (to == from) return; Spaces.Place(carriedId, to, ok => { if (!ok) System.Media.SystemSounds.Beep.Play(); });
        }

        // A window that is being dragged to a desktop: small, in the hand, above everything.
        void StartDrag(POINT p)
        {
            drag = pressed; pressed = null; Selected = null; foreach (var s in Stages) if (s.Strip != null) s.Strip.Dragging = true;
            Lift(drag, true); MissionNative.SetCapture(drag.Stage.Handle); Hold(p); Redraw();
        }
        void Hold(POINT p)
        {
            double k = drag.Stage.Monitor.Scale, f = Math.Min(1, 200 * k / Math.Max(drag.To.Width, drag.To.Height)), w = drag.To.Width * f, h = drag.To.Height * f;
            drag.Cur = new Rect(p.X - w / 2, p.Y - h / 2, w, h); Show(drag); OverStrip(p);
        }
        void EndDrag(bool drop)
        {
            if (drag == null) return; var t = drag; drag = null; down = false; MissionNative.ReleaseCapture(); var over = new SpaceHit();
            foreach (var s in Stages) if (s.Strip != null) { if (s.Strip.Over.Part != SpacePart.None) over = s.Strip.Over; s.Strip.Dragging = false; s.Strip.Over = new SpaceHit(); }
            int n = opened; Action<bool> done = delegate (bool ok) { if (n != opened || !IsOpen || (!ok && !Tiles.Contains(t))) return; Guard(delegate { if (ok) { if (Tiles.Remove(t)) Unregister(t); Aim(); Gather(); } else System.Media.SystemSounds.Beep.Play(); Run(Phase.Opening); }); };
            if (drop && over.Part == SpacePart.Plus) { Spaces.Create((ok, id) => { if (ok) Spaces.Move(t.W.Handle, id, done); else done(false); }); return; }
            if (drop && over.Part == SpacePart.Desk && over.N < ids.Count && ids[over.N] != desk) { Spaces.Move(t.W.Handle, ids[over.N], done); return; }
            Run(Phase.Opening); Redraw(); // back to its place
        }
        internal void LostCapture() { if (drag != null) EndDrag(false); if (carrier != null) EndCarry(false); }
        // Shows everything at once, looking exactly like the desktop before; only then the thumbnails move.
        void Reveal() { Sentry(); foreach (var s in Stages) s.Reveal(); Run(Phase.Opening); Focus(); }
        // Everything else that can close the overview runs on the UI thread. If that thread hangs, this one makes the overview invisible,
        // so the user is never stuck behind it; Watch then closes it properly when the UI thread is back.
        void Sentry()
        {
            var all = Stages.SelectMany(s => s.Handles).ToArray(); int run = ++guards; stalled = false; beat = Environment.TickCount;
            var t = new Thread(delegate ()
            {
                while (run == guards)
                {
                    Thread.Sleep(250);
                    if (run != guards || unchecked(Environment.TickCount - beat) < 2500) continue;
                    stalled = true; var res = string.Join(" ", all.Select(h => MissionStage.Cloak(h, true).ToString("X")));
                    Log.Write("mission: the program did not respond, overview hidden (" + res + ")"); return;
                }
            });
            t.IsBackground = true; t.Name = "Mission sentry"; t.Start();
        }
        // The window that had the focus before, or the topmost one that can be seen.
        void GiveBack()
        {
            Func<IntPtr, bool> seen = h => h != IntPtr.Zero && Native.IsWindow(h) && Native.IsWindowVisible(h) && !Native.IsIconic(h) && !Shell.Cloaked(h); // giving the focus to a window on another desktop would switch to it
            if (seen(before)) { Native.SetForegroundWindow(before); return; }
            var t = Tiles.LastOrDefault(x => seen(x.W.Handle)); if (t != null) Shell.Activate(t.W.Handle);
            else if (spaces) Native.SetForegroundWindow(Native.FindWindow("Progman", null));
        }
        void Focus() { focusAt = Environment.TickCount; Front(); }
        void Front()
        {
            POINT p; Native.GetCursorPos(out p);
            var s = Stages.FirstOrDefault(x => x.Contains(p)) ?? Stages[0]; Native.SetForegroundWindow(s.Handle);
        }

        // Our other visible topmost windows (Dock, top bars, their menus), topmost first.
        List<IntPtr> OwnTopmost()
        {
            var l = new List<IntPtr>(); uint me = (uint)MissionNative.GetCurrentProcessId();
            Native.EnumWindows(delegate (IntPtr h, IntPtr x)
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (pid == me && Native.IsWindowVisible(h) && (Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64() & 8) != 0 && !Stages.Any(s => s.Owns(h))) l.Add(h);
                return true;
            }, IntPtr.Zero);
            return l;
        }
        // The part of the monitor that is free for thumbnails.
        static Rect Area(MonitorInfo m, List<IntPtr> own)
        {
            RECT a = m.Work, r; IntPtr dock = DockModule.BackOn(m);
            foreach (var h in own)
            {
                if ((h != dock && Native.Text(h) != "MacShellBar") || !Native.GetWindowRect(h, out r)) continue;
                if (r.Right <= m.Bounds.Left || r.Left >= m.Bounds.Right || r.Bottom <= m.Bounds.Top || r.Top >= m.Bounds.Bottom) continue;
                if (h == dock) a.Bottom = Math.Min(a.Bottom, r.Top); else a.Top = Math.Max(a.Top, r.Bottom);
            }
            return new Rect(a.Left, a.Top, Math.Max(200, a.Width), Math.Max(200, a.Height));
        }

        // Where the window is now, without the invisible borders. False if it has gone.
        internal static bool Measure(Tile t) { return Measure(t, t.Stage.Monitor); }
        internal static bool Measure(Tile t, MonitorInfo on)
        {
            RECT w, f; IntPtr h = t.W.Handle;
            if (!Native.IsWindow(h) || Native.IsIconic(h) || !Native.GetWindowRect(h, out w) || w.Width < 2 || w.Height < 2) return false;
            if (MissionNative.DwmGetWindowAttribute(h, 9, out f, 16) != 0 || f.Width < 2 || f.Height < 2) f = w; // DWMWA_EXTENDED_FRAME_BOUNDS
            t.Outer = w; t.Frame = f;
            f.Left = Math.Max(f.Left, w.Left); f.Top = Math.Max(f.Top, w.Top); f.Right = Math.Min(f.Right, w.Right); f.Bottom = Math.Min(f.Bottom, w.Bottom);
            if (MissionNative.IsZoomed(h))
            {
                var m = on.Bounds; // a maximised window hangs over the edges of its monitor
                f.Left = Math.Max(f.Left, m.Left); f.Top = Math.Max(f.Top, m.Top); f.Right = Math.Min(f.Right, m.Right); f.Bottom = Math.Min(f.Bottom, m.Bottom);
            }
            if (f.Width < 2 || f.Height < 2) return false;
            t.Home = new Rect(f.Left, f.Top, f.Width, f.Height);
            return true;
        }
        // One thumbnail on the window's own monitor, and one on every other monitor it reaches into.
        void Register(Tile t, bool everywhere = false)
        {
            foreach (var s in Stages)
            {
                var b = s.Monitor.Bounds;
                if (!everywhere && s != t.Stage && !(t.Home.Left < b.Right && t.Home.Right > b.Left && t.Home.Top < b.Bottom && t.Home.Bottom > b.Top)) continue;
                IntPtr id; if (MissionNative.DwmRegisterThumbnail(s.Handle, t.W.Handle, out id) == 0) t.Thumbs.Add(new Thumb { Stage = s, Id = id, Src = Crop(t, id) });
            }
        }
        static void Unregister(Tile t) { foreach (var x in t.Thumbs) MissionNative.DwmUnregisterThumbnail(x.Id); t.Thumbs.Clear(); }
        static void Show(Tile t)
        {
            foreach (var x in t.Thumbs)
            {
                var b = x.Stage.Monitor.Bounds; var p = new MissionNative.THUMB { Flags = 1 | 4 | 8 | 16, Opacity = 255, Visible = 1 };
                p.Dest.Left = (int)Math.Round(t.Cur.Left) - b.Left; p.Dest.Top = (int)Math.Round(t.Cur.Top) - b.Top;
                p.Dest.Right = (int)Math.Round(t.Cur.Right) - b.Left; p.Dest.Bottom = (int)Math.Round(t.Cur.Bottom) - b.Top;
                if (x.Src.Width > 0) { p.Flags |= 2; p.Src = x.Src; }
                MissionNative.DwmUpdateThumbnailProperties(x.Id, ref p); // fails for a window that has just closed; Watch removes it
            }
        }
        // The part of the picture that shows Home. It is counted from the outer corner, even when the size that DWM reports is without
        // the invisible borders. A window that Windows enlarges for its monitor has a smaller picture, hence the factors.
        internal static RECT Crop(Tile t, IntPtr id)
        {
            var c = new RECT(); SIZE z; if (MissionNative.DwmQueryThumbnailSourceSize(id, out z) != 0 || z.W < 1 || z.H < 1) return c;
            RECT o = Misfit(z, t.Frame) <= Misfit(z, t.Outer) ? t.Frame : t.Outer; double kx = z.W / (double)o.Width, ky = z.H / (double)o.Height;
            c.Left = (int)Math.Round((t.Home.Left - t.Outer.Left) * kx); c.Top = (int)Math.Round((t.Home.Top - t.Outer.Top) * ky);
            c.Right = (int)Math.Round((t.Home.Right - t.Outer.Left) * kx); c.Bottom = (int)Math.Round((t.Home.Bottom - t.Outer.Top) * ky); return c;
        }
        static double Misfit(SIZE z, RECT r) { return Math.Abs(z.W / (double)r.Width - z.H / (double)r.Height) + 0.001 * Math.Abs(Math.Log(z.W / (double)r.Width)); } // the picture may be scaled, but evenly

        // ---------------------------------------------------------------- animation
        // WPF's own frame event comes only about 35 times a second under two full-screen windows, so the glide is paced by the
        // desktop compositor instead: a thread that lives as long as the glide waits for each frame and lets the UI thread draw it.
        void Render(bool on)
        {
            if (on == rendering) return; rendering = on; if (!on) return;
            var ui = Dispatcher.CurrentDispatcher; int run = ++runs;
            var t = new Thread(delegate ()
            {
                try
                {
                    while (rendering && run == runs)
                    {
                        if (MissionNative.DwmFlush() != 0) Thread.Sleep(8);
                        ui.Invoke(DispatcherPriority.Send, new Action(delegate { if (rendering && run == runs) Guard(Step); }));
                    }
                }
                catch (Exception e) { if (!ui.HasShutdownStarted) Log.Error("mission", e); }
            });
            t.IsBackground = true; t.Name = "Mission"; t.Start();
        }
        void Warm(object s, EventArgs e) { if (Now != Phase.Preparing || ++warm >= 2) { CompositionTarget.Rendering -= Warm; if (Now == Phase.Preparing) Guard(Reveal); } }
        void Run(Phase p)
        {
            Now = p; foreach (var t in Tiles) t.From = t.Cur;
            dimFrom = dim; dimTo = p == Phase.Opening ? 1 : 0; clock.Restart(); Render(true);
        }
        void Step()
        {
            double k = Math.Min(1, clock.Elapsed.TotalMilliseconds / (Now == Phase.Opening ? OpenMs : CloseMs)); SetProgress(k);
            if (k >= 1) Finish();
        }
        void SetProgress(double k)
        {
            double e = Theme.EaseOut(k);
            foreach (var t in Tiles)
            {
                if (t == drag) continue;
                Rect a = t.From, b = Now == Phase.Opening ? t.To : t.Aside ? t.Rest : t.Home;
                t.Cur = new Rect(a.X + (b.X - a.X) * e, a.Y + (b.Y - a.Y) * e, a.Width + (b.Width - a.Width) * e, a.Height + (b.Height - a.Height) * e);
            }
            dim = dimFrom + (dimTo - dimFrom) * e; Push();
        }
        void Push() { foreach (var t in Tiles) Show(t); foreach (var s in Stages) s.SetDim(dim, 1 - dim * (1 - (s.Blurred ? Dim : DimNoBlur))); }
        void Finish() { Render(false); if (Now == Phase.Opening) { Now = Phase.Open; Redraw(); } else Kill(); }

        // ---------------------------------------------------------------- close
        void Close(Tile chosen, bool giveBack)
        {
            if (Now == Phase.Closed || Now == Phase.Closing) return;
            if (Now == Phase.Preparing) { Kill(); return; } // nothing is on the screen yet
            EndName(true); EndCarry(false);
            if (drag != null) { drag = null; MissionNative.ReleaseCapture(); }
            Selected = pressed = null; Redraw();
            foreach (var t in Tiles.ToList()) { if (!Measure(t)) Drop(t); else foreach (var x in t.Thumbs) x.Src = Crop(t, x.Id); }
            IntPtr front = Native.GetForegroundWindow(); bool ours = Stages.Any(s => s.Handle == front);
            if (chosen != null && Tiles.Contains(chosen)) { activated = true; chosen.Aside = false; Lift(chosen); Shell.Activate(chosen.W.Handle); }
            else if (giveBack && ours) GiveBack();
            else if (!ours) { activated = true; var t = Tiles.FirstOrDefault(x => x.W.Handle == front); if (t != null) Lift(t); }
            Run(Phase.Closing);
        }
        // Puts a thumbnail above the others. The new one is on the screen before the old one goes.
        void Lift(Tile t, bool everywhere = false)
        {
            var old = t.Thumbs.ToList(); t.Thumbs.Clear(); Register(t, everywhere || t == drag); Show(t);
            foreach (var x in old) MissionNative.DwmUnregisterThumbnail(x.Id);
            Tiles.Remove(t); Tiles.Add(t);
        }
        void Drop(Tile t)
        {
            if (t == drag) { drag = null; down = false; MissionNative.ReleaseCapture(); foreach (var s in Stages) if (s.Strip != null) { s.Strip.Dragging = false; s.Strip.Over = new SpaceHit(); } }
            Unregister(t); Tiles.Remove(t); if (Selected == t) Selected = null; if (pressed == t) pressed = null;
            Redraw();
        }
        // Takes everything off the screen now. Safe at any time.
        void Kill()
        {
            if (Now == Phase.Closed) return; Now = Phase.Closed; guards++;
            try { Render(false); CompositionTarget.Rendering -= Warm; watch.Stop(); clock.Stop(); } catch (Exception e) { Log.Error("mission", e); }
            Selected = pressed = null; naming = null; if (drag != null || carrier != null) { drag = null; carrier = null; MissionNative.ReleaseCapture(); }
            try { IntPtr f = Native.GetForegroundWindow(); if (!activated && Stages.Any(s => s.Handle == f)) GiveBack(); } catch (Exception e) { Log.Error("mission", e); }
            foreach (var s in Stages) try { s.Conceal(); } catch (Exception e) { Log.Error("mission", e); }
            foreach (var t in Tiles) try { Unregister(t); } catch (Exception e) { Log.Error("mission", e); }
            foreach (var s in Stages) try { s.Dispose(); } catch (Exception e) { Log.Error("mission", e); }
            Tiles.Clear(); Stages.Clear();
        }

        // ---------------------------------------------------------------- safety net, only while the overview is up
        void Watch()
        {
            beat = Environment.TickCount; if (stalled) { stalled = false; Kill(); return; }
            double ms = clock.Elapsed.TotalMilliseconds;
            if (Now == Phase.Preparing) { if (ms > 700) Reveal(); return; }
            if (Now == Phase.Closing) { if (ms > CloseMs + 300) Finish(); return; }
            if (Now == Phase.Opening && ms > OpenMs + 300) { SetProgress(1); Finish(); }
            Follow(); if (Now == Phase.Closed || Now == Phase.Closing) return; // first, or a switch of the desktop looks like all windows closing
            foreach (var t in Tiles.ToList())
            {
                IntPtr h = t.W.Handle;
                if (Native.IsWindow(h) && Native.IsIconic(h)) { Close(null, true); return; } // minimised from the Dock
                if (!Native.IsWindow(h) || !Native.IsWindowVisible(h) || Shell.Cloaked(h)) Drop(t);
            }
            if (drag != null && !Held()) EndDrag(false); // the release went elsewhere
            if (go || settle > 0) { away = 0; return; }
            IntPtr f = Native.GetForegroundWindow(); bool ours = Stages.Any(s => s.Handle == f); if (ours) focused = true;
            if (ours) { away = 0; return; }
            // A full-screen game may give up the focus late. And Windows refuses it when the keys were let go in between, so it is asked for again.
            if (!focused && (f == before || f == IntPtr.Zero))
            {
                int age = unchecked(Environment.TickCount - focusAt); away = 0; if (age >= 1500) Close(null, false); else if (age < 1200) { Shell.Claim(); Front(); }
                return;
            }
            if (++away >= (f == IntPtr.Zero ? 12 : 2)) Close(null, false);
        }
        static bool Held() { return (DockNative.GetAsyncKeyState(MissionNative.GetSystemMetrics(23) != 0 ? 2 : 1) & 0x8000) != 0; } // SM_SWAPBUTTON
        void OnWindows() { if (IsOpen && Now != Phase.Preparing) Guard(Watch); }
        void OnFullscreen() { if (Now != Phase.Closed && !over && Stages.Any(s => Shell.IsFullscreen(s.Monitor))) Kill(); }

        // ---------------------------------------------------------------- mouse and keyboard, from the stage windows
        // Hovering counts where a thumbnail is going, a click where it is on the screen.
        Tile Hit(POINT p, bool now) { return Tiles.LastOrDefault(t => t.Stage.Contains(p) && (now ? t.Cur : t.To).Contains(p.X, p.Y)); }
        internal void Mouse(int msg, POINT p)
        {
            if (Now != Phase.Opening && Now != Phase.Open) return;
            if (msg == 0x200) // WM_MOUSEMOVE; Windows also sends it when a window appears under a resting mouse
            {
                if (p.X == cursor.X && p.Y == cursor.Y) return; cursor = p;
                if (drag != null) { Hold(p); return; } if (carrier != null) { if (Held()) Carry(p); else EndCarry(false); return; }
                if ((picked.Part == SpacePart.Desk || picked.Part == SpacePart.Name) && Spaces.Ready && ids.Count > 1 && settle == 0 && !go && Held() && Math.Abs(p.X - grip.X) > 6 * Stages[0].Monitor.Scale) { Carry(p); return; }
                if (down && !Held()) { down = false; pressed = null; } // released over the Dock or the bar
                double far = 6 * (pressed == null ? 1 : pressed.Stage.Monitor.Scale);
                if (down && pressed != null && spaces && Spaces.Ready && Now == Phase.Open && (Math.Abs(p.X - grip.X) > far || Math.Abs(p.Y - grip.Y) > far)) { StartDrag(p); return; }
                Select(spaces && OverStrip(p) ? null : Hit(p, false));
            }
            else if (msg == 0x202 && drag != null) { Hold(p); EndDrag(true); }
            else if (msg == 0x202 && carrier != null) { Carry(p); EndCarry(true); }
            else if (msg == 0x201 && naming != null && !(OverStrip(p) && StripAt(p) == naming && naming.Over.N == naming.Naming && naming.Over.Part == SpacePart.Name)) { EndName(true); picked = new SpaceHit(); down = false; pressed = null; } // a click elsewhere only ends the typing
            else if (msg == 0x201 && naming != null) { naming.Fresh = false; Redraw(); }
            else if (msg == 0x201 && spaces && OverStrip(p)) { down = false; pressed = null; picked = StripAt(p).Hit(p); grip = p; }
            else if (msg == 0x202 && picked.Part != SpacePart.None) { var strip = StripAt(p); var h = strip == null ? new SpaceHit() : strip.Hit(p); var was = picked; picked = new SpaceHit(); if (h.Same(was) && (h.Part == SpacePart.Plus || h.N < ids.Count)) Choose(h); }
            else if (msg == 0x201) { picked = new SpaceHit(); pressed = Hit(p, true); down = true; grip = p; }
            else if (msg == 0x202 && down)
            {
                down = false; var t = Hit(p, true); if (pressed != null && pressed.To.Contains(p.X, p.Y)) t = pressed; // it moved on under the mouse
                if (t == pressed) Close(t, true); pressed = null;
            }
        }
        SpaceHit picked;
        internal bool Key(int vk)
        {
            if (Now != Phase.Opening && Now != Phase.Open) return false; if (drag != null) { if (vk == 0x1B) EndDrag(false); return true; }
            if (carrier != null) { if (vk == 0x1B) EndCarry(false); return true; }
            if (naming != null) { if (vk == 0x1B) EndName(false); else if (vk == 0x0D) EndName(true); else if (vk == 0x23 || vk == 0x27) { naming.Fresh = false; Redraw(); } else return false; return true; } // letters come as WM_CHAR
            if (vk == 0x1B) Close(null, true);
            else if (vk == 0x71 && spaces && ids.IndexOf(desk) >= 0) Name(ids.IndexOf(desk)); // F2, as everywhere
            else if (vk == 0x0D) { if (Selected != null) Close(Selected, true); }
            else if (vk >= 0x25 && vk <= 0x28) Move(vk);
            else return false;
            return true;
        }
        internal void Closing() { Close(null, true); } // Alt+F4
        internal void Displays() { Kill(); }
        void Move(int vk)
        {
            if (Tiles.Count == 0) return;
            if (Selected == null) { Select(Tiles.FirstOrDefault(t => t.W.Handle == before) ?? Tiles[Tiles.Count - 1]); return; }
            Point c = Middle(Selected.To); Tile best = null; double least = double.MaxValue;
            foreach (var t in Tiles)
            {
                if (t == Selected) continue; Point p = Middle(t.To); double dx = p.X - c.X, dy = p.Y - c.Y;
                double along = vk == 0x25 ? -dx : vk == 0x27 ? dx : vk == 0x26 ? -dy : dy, aside = vk == 0x25 || vk == 0x27 ? dy : dx;
                if (along < 4) continue; double cost = along + 2.5 * Math.Abs(aside); if (cost < least) { least = cost; best = t; }
            }
            if (best != null) Select(best);
        }
        static Point Middle(Rect r) { return new Point(r.X + r.Width / 2, r.Y + r.Height / 2); }
        void Select(Tile t) { if (t == Selected) return; Selected = t; Redraw(); }
        void Redraw()
        {
            bool settled = Now == Phase.Open || Now == Phase.Opening;
            foreach (var s in Stages)
                s.Draw(settled && Now == Phase.Open && Selected != null && Selected.Stage == s ? Selected : null, Selected == null ? null : Icon(Selected), Bare(s));
        }
        internal Rect LabelRoom(Tile t, double top, double height) // free space for a label around the middle of a thumbnail
        {
            Rect a = t.Stage.Area; double c = t.To.X + t.To.Width / 2, l = a.Left + 6, r = a.Right - 6;
            foreach (var o in Tiles)
            {
                if (o == t || o.Stage != t.Stage || o.To.Bottom < top || o.To.Top > top + height) continue;
                if (o.To.Left > c) r = Math.Min(r, o.To.Left - 6); else l = Math.Max(l, o.To.Right + 6);
            }
            return new Rect(l, top, Math.Max(0, r - l), height);
        }

        // ---------------------------------------------------------------- icons for the labels, loaded in the background
        BitmapSource Icon(Tile t) { BitmapSource b; icons.TryGetValue(t.IconKey, out b); return b; }
        bool macIcons = Features.Active("icons");
        void OnFeatures() { if (macIcons != Features.Active("icons")) { macIcons = !macIcons; icons.Clear(); asked.Clear(); if (IsOpen) LoadIcons(); } }
        void LoadIcons()
        {
            DockIcons.Retain(icons, asked, Tiles.Select(t => t.IconKey)); bool mac = macIcons;
            foreach (var t in Tiles)
            {
                string key = t.IconKey; if (!asked.Add(key)) continue;
                if (worker == null) worker = new DockWorker();
                var w = t.W; int px = (int)Math.Round(20 * t.Stage.Monitor.Scale); var ui = Dispatcher.CurrentDispatcher;
                worker.Post(delegate
                {
                    BitmapSource b = null;
                    try
                    {
                        var names = new List<string>(); if (!string.IsNullOrEmpty(w.Aumid)) names.Add("shell:AppsFolder\\" + w.Aumid); if (w.ExePath != null) names.Add(w.ExePath);
                        b = DockIcons.App(names, w.Handle, px, px)[0];
                    }
                    finally { ui.BeginInvoke(new Action(delegate { if (stopped || mac != macIcons || !DockIcons.Current(asked, key)) return; if (b == null) { asked.Remove(key); return; } icons[key] = b; if (Now == Phase.Open && Selected != null && Selected.IconKey == key) Guard(Redraw); })); }
                });
            }
        }
    }

    // ==================================================================== one monitor
    class MissionStage : IDisposable
    {
        public readonly MonitorInfo Monitor; public Rect Area; public IntPtr Handle { get { return source.Handle; } } public bool Blurred { get { return blur.Blurred; } }
        public MissionStrip Strip;
        readonly MissionModule owner; readonly MissionPlate back; readonly MissionGlass blur; readonly HwndSource source; readonly DockView view;
        IntPtr desktop; bool placing, note, disposed; readonly double px;

        public MissionStage(MissionModule owner, MonitorInfo m)
        {
            this.owner = owner; Monitor = m; var b = m.Bounds;
            back = new MissionPlate("MacShellMissionBase", b, 0);
            try
            {
                blur = MissionGlass.Get(b);
                source = new HwndSource(new HwndSourceParameters("MacShellMission")
                {
                    PositionX = b.Left, PositionY = b.Top, Width = b.Width, Height = b.Height, WindowStyle = unchecked((int)0x80000000), ExtendedWindowStyle = (int)Native.WS_EX_TOOLWINDOW | 8
                });
                source.AddHook(Proc); source.CompositionTarget.BackgroundColor = Colors.Transparent;
                var all = new MissionNative.MARGINS { L = -1, R = -1, T = -1, B = -1 }; MissionNative.DwmExtendFrameIntoClientArea(source.Handle, ref all); // per-pixel alpha
                foreach (var h in new[] { back.Handle, blur.Handle, source.Handle })
                {
                    Cloak(h, true); int on = 1; Native.DwmSetWindowAttribute(h, 3, ref on, 4); Native.DwmSetWindowAttribute(h, 12, ref on, 4); // no transitions; not part of "peek at desktop"
                    int square = 1; Native.DwmSetWindowAttribute(h, 33, ref square, 4);
                    MissionNative.SetProp(h, "NonRudeHWND", new IntPtr(1)); // not a fullscreen program: Windows keeps its own panels as they are
                }
                view = new DockView(); TextOptions.SetTextRenderingMode(view, TextRenderingMode.Grayscale);
                px = 1 / source.CompositionTarget.TransformToDevice.M11; view.SetScale(px); source.RootVisual = view;
                Desktop();
            }
            catch { Dispose(); throw; }
        }
        // Live picture of the desktop, with its icons and an animated wallpaper.
        void Desktop()
        {
            IntPtr p = Native.FindWindow("Progman", null); if (p == IntPtr.Zero || MissionNative.DwmRegisterThumbnail(back.Handle, p, out desktop) != 0) { desktop = IntPtr.Zero; return; }
            RECT w; Native.GetWindowRect(p, out w); var b = Monitor.Bounds;
            var t = new MissionNative.THUMB { Flags = 1 | 2 | 4 | 8, Opacity = 255, Visible = 1 };
            t.Dest.Right = b.Width; t.Dest.Bottom = b.Height; t.Src.Left = b.Left - w.Left; t.Src.Top = b.Top - w.Top; t.Src.Right = t.Src.Left + b.Width; t.Src.Bottom = t.Src.Top + b.Height;
            MissionNative.DwmUpdateThumbnailProperties(desktop, ref t);
        }
        internal static int Cloak(IntPtr h, bool on) { int v = on ? 1 : 0; return Native.DwmSetWindowAttribute(h, 13, ref v, 4); }
        public IntPtr[] Handles { get { return new[] { source.Handle, blur.Handle, back.Handle }; } }
        public bool Owns(IntPtr h) { return h == source.Handle || h == blur.Handle || h == back.Handle; }
        public bool Contains(POINT p) { var b = Monitor.Bounds; return p.X >= b.Left && p.X < b.Right && p.Y >= b.Top && p.Y < b.Bottom; }

        // Shows the windows, still cloaked, right below "after".
        public void Place(IntPtr after)
        {
            placing = true; var b = Monitor.Bounds;
            foreach (var h in new[] { source.Handle, blur.Handle, back.Handle })
            {
                Native.SetWindowPos(h, after, b.Left, b.Top, b.Width, b.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW); after = h;
            }
            MissionNative.UpdateWindow(back.Handle); placing = false;
        }
        // From the top down on the way in, from the bottom up on the way out: no moment without windows on the screen.
        public void Reveal() { Cloak(source.Handle, false); Cloak(back.Handle, false); Cloak(blur.Handle, false); }
        public void Conceal() { Cloak(back.Handle, true); Cloak(blur.Handle, true); Cloak(source.Handle, true); }

        public void SetDim(double t, double brightness)
        {
            if (desktop != IntPtr.Zero) { var p = new MissionNative.THUMB { Flags = 4, Opacity = (byte)Math.Round(255 * brightness) }; MissionNative.DwmUpdateThumbnailProperties(desktop, ref p); }
            blur.SetOpacity(t);
            view.Opacity = note || Strip != null ? t : 1; if (Strip != null) Strip.SetOpacity(t);
        }

        IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (disposed) return IntPtr.Zero;
            if (msg == 0x46 && !placing) // WM_WINDOWPOSCHANGING: getting the focus must not lift the stage over the Dock
            {
                int off = IntPtr.Size * 2 + 16; Marshal.WriteInt32(l, off, Marshal.ReadInt32(l, off) | (int)Native.SWP_NOZORDER);
            }
            else if (msg >= 0x200 && msg <= 0x202)
            {
                long v = l.ToInt64(); var p = new POINT { X = (short)(v & 0xFFFF) + Monitor.Bounds.Left, Y = (short)((v >> 16) & 0xFFFF) + Monitor.Bounds.Top };
                owner.Guard(delegate { owner.Mouse(msg, p); });
            }
            else if (msg == 0x215 && l != source.Handle) owner.Guard(owner.LostCapture); // WM_CAPTURECHANGED
            else if (msg == 0x100) { bool used = false; int vk = w.ToInt32(); owner.Guard(delegate { used = owner.Key(vk); }); handled = used; }
            else if (msg == 0x102 && owner.Typing) { char c = (char)w.ToInt64(); handled = true; owner.Guard(delegate { owner.Type(c); }); } // WM_CHAR
            else if (msg == 0x10) { handled = true; owner.Guard(owner.Closing); }   // WM_CLOSE
            else if (msg == 0x7E || msg == 0x2E0) { handled = true; source.Dispatcher.BeginInvoke(new Action(owner.Displays)); } // WM_DISPLAYCHANGE, WM_DPICHANGED
            return IntPtr.Zero;
        }

        // ---------------------------------------------------------------- outline, label, note
        static readonly Brush Pill = Theme.Frozen(0xE6, 0x2A, 0x2A, 0x2D); static readonly Pen Edge = Line(Theme.Stroke.Dark, 1);
        static Pen Line(Brush b, double w) { var p = new Pen(b, w); p.Freeze(); return p; }
        MacLine Text(string s, double size, Brush b, FontWeight weight, double max = 0)
        {
            return new MacLine(s, Theme.Font, size, weight, b, max, scale: Monitor.Scale);
        }
        public void Draw(MissionModule.Tile t, BitmapSource icon, bool empty)
        {
            note = empty; double k = Monitor.Scale;
            using (var dc = view.Open())
            {
                if (Strip != null) Strip.Draw(dc);
                if (empty)
                {
                    var x = Text("Нет открытых окон", 22 * k, Theme.Text.Dark, FontWeights.Medium);
                    double ax = Area.IsEmpty || Area.Width == 0 ? Monitor.Bounds.Width / 2.0 : Area.X + Area.Width / 2 - Monitor.Bounds.Left, ay = Area.IsEmpty || Area.Width == 0 ? Monitor.Bounds.Height / 2.0 : Area.Y + Area.Height / 2 - Monitor.Bounds.Top;
                    x.Draw(dc, new Point(Math.Round(ax - x.Width / 2), Math.Round(ay - x.Height / 2)));
                }
                if (t == null) return;
                double ox = Monitor.Bounds.Left, oy = Monitor.Bounds.Top, w = 4 * k;
                var r = new Rect(Math.Round(t.To.X) - ox, Math.Round(t.To.Y) - oy, Math.Round(t.To.Right) - Math.Round(t.To.X), Math.Round(t.To.Bottom) - Math.Round(t.To.Y));
                r.Inflate(w / 2 + k, w / 2 + k); dc.DrawRoundedRectangle(null, Line(Theme.Accent.Dark, w), r, Theme.ControlRadius * k, Theme.ControlRadius * k);

                double h = 28 * k, top = t.To.Bottom + 9 * k; Rect room = owner.LabelRoom(t, top, h);
                double pad = 10 * k, ico = icon == null ? 0 : 20 * k, sep = icon == null ? 0 : 6 * k, fixedW = 2 * pad + ico + sep;
                string title = Native.Text(t.W.Handle); if (title.Length == 0) title = t.W.Title;
                double max = Math.Min(Math.Max(t.To.Width, 420 * k), room.Width) - fixedW; if (max < 24 * k) return;
                var text = Text(title.Replace('\n', ' ').Replace('\r', ' '), 13 * k, Theme.Text.Dark, FontWeights.Medium, max); double tw = Math.Ceiling(text.Width), all = tw + fixedW;
                double x0 = Math.Round(Math.Max(room.Left, Math.Min(room.Right - all, t.To.X + (t.To.Width - all) / 2)) - ox), y0 = Math.Round(top - oy);
                dc.DrawRoundedRectangle(Pill, Edge, new Rect(x0 + 0.5, y0 + 0.5, Math.Round(all), h), h / 2, h / 2);
                if (icon != null) dc.DrawImage(icon, new Rect(Math.Round(x0 + pad), Math.Round(y0 + (h - ico) / 2), ico, ico));
                text.Draw(dc, new Point(Math.Round(x0 + pad + ico + sep), Math.Round(y0 + (h - text.Height) / 2)));
            }
        }

        public void Dispose()
        {
            if (disposed) return; disposed = true; if (Strip != null) Strip.Clear();
            if (desktop != IntPtr.Zero) MissionNative.DwmUnregisterThumbnail(desktop);
            if (source != null) { MissionNative.RemoveProp(source.Handle, "NonRudeHWND"); source.RootVisual = null; source.Dispose(); }
            if (blur != null) blur.Free();
            MissionNative.RemoveProp(back.Handle, "NonRudeHWND"); back.DestroyHandle();
        }
    }

    // A bare black topmost window that never takes the focus.
    class MissionPlate : System.Windows.Forms.NativeWindow
    {
        public MissionPlate(string name, RECT r, int ex)
        {
            CreateHandle(new System.Windows.Forms.CreateParams { Caption = name, X = r.Left, Y = r.Top, Width = r.Width, Height = r.Height, Style = unchecked((int)0x80000000), ExStyle = ex | 0x08000000 | 0x80 | 8 });
        }
        protected override void WndProc(ref System.Windows.Forms.Message m)
        {
            if (m.Msg == 0x14) { RECT r; MissionNative.GetClientRect(Handle, out r); MissionNative.FillRect(m.WParam, ref r, MissionNative.GetStockObject(4)); m.Result = new IntPtr(1); return; } // WM_ERASEBKGND, BLACK_BRUSH
            base.WndProc(ref m);
        }
    }

    // Blur of whatever is below the window; the same compositor brush as in the Dock (DockGlass), with an opacity that can be animated.
    // The windows are kept, hidden, between two uses: every new compositor target leaves some memory behind.
    class MissionGlass
    {
        static readonly List<MissionGlass> pool = new List<MissionGlass>(); static dynamic comp; static Type vec; static bool failed;
        readonly MissionPlate plate; object target; dynamic root; bool used, blurred; SIZE size;
        public IntPtr Handle { get { return plate.Handle; } } public bool Blurred { get { return blurred; } }

        public static MissionGlass Get(RECT r)
        {
            var g = pool.FirstOrDefault(x => !x.used); if (g == null) pool.Add(g = new MissionGlass(r));
            g.used = true; g.Size(r); g.SetOpacity(0); return g;
        }
        public void Free() { Native.ShowWindow(Handle, Native.SW_HIDE); used = false; }
        public static void Clear() { foreach (var g in pool) g.Destroy(); pool.Clear(); failed = false; }

        MissionGlass(RECT r)
        {
            plate = new MissionPlate("MacShellMissionBlur", r, 0x00200000); // no redirection bitmap: drawn by the compositor only
            if (failed) return;
            try
            {
                if (comp == null)
                {
                    IntPtr queue; DockNative.CreateDispatcherQueueController(new DockNative.QUEUEOPTIONS { Size = 12, ThreadType = 2 }, out queue); // fails harmlessly if the thread has one
                    comp = Activator.CreateInstance(Type.GetType("Windows.UI.Composition.Compositor, Windows.UI, Version=255.255.255.255, Culture=neutral, PublicKeyToken=null, ContentType=WindowsRuntime", true));
                }
                int on = 1; Marshal.ThrowExceptionForHR(Native.DwmSetWindowAttribute(Handle, 17, ref on, 4)); // DWMWA_USE_HOSTBACKDROPBRUSH
                Marshal.ThrowExceptionForHR(((DockNative.ICompositorDesktopInterop)(object)comp).CreateDesktopWindowTarget(Handle, true, out target));
                root = comp.CreateSpriteVisual(); vec = ((object)root).GetType().GetProperty("Size").PropertyType;
                root.Brush = comp.CreateHostBackdropBrush(); root.Opacity = 0f; ((dynamic)target).Root = root; blurred = true;
            }
            catch (Exception e) { failed = true; Log.Error("mission: no blur", e); }
        }
        void Size(RECT r)
        {
            if (!blurred || (size.W == r.Width && size.H == r.Height)) return;
            try { root.Size = (dynamic)Activator.CreateInstance(vec, (float)r.Width, (float)r.Height); size.W = r.Width; size.H = r.Height; } catch (Exception e) { Lost(e); }
        }
        public void SetOpacity(double v) { if (blurred) try { root.Opacity = (float)v; } catch (Exception e) { Lost(e); } }
        void Lost(Exception e) { blurred = false; Log.Error("mission: blur lost", e); } // the compositor was restarted; without blur the desktop is just darker
        void Destroy()
        {
            try { if (target != null) { ((dynamic)target).Root = null; ((IDisposable)target).Dispose(); } } catch (Exception e) { Log.Error("mission blur", e); }
            plate.DestroyHandle();
        }
    }

    // ==================================================================== layout
    // Rows of thumbnails. Windows keep their order from top to bottom and, inside a row, from left to right.
    static class MissionLayout
    {
        public static Rect[] Arrange(Rect[] win, Rect area, double k)
        {
            int n = win.Length; var res = new Rect[n]; if (n == 0) return res;
            double gap = 26 * k, label = 40 * k, side = 36 * k, head = 26 * k;
            double W = Math.Max(100, area.Width - 2 * side), H = Math.Max(100, area.Height - head - 4 * k);
            var order = Enumerable.Range(0, n).OrderBy(i => Math.Round((win[i].Y + win[i].Height / 2) / 8)).ThenBy(i => win[i].X + win[i].Width / 2).ToArray();
            // Small windows shrink less than big ones, or they could not be read.
            var f = win.Select(r => 2 - Math.Min(1, Math.Sqrt(r.Width * r.Height / (area.Width * area.Height)))).ToArray();
            Func<int, double, double> scale = (i, s) => Math.Min(1, s * f[i]);

            double bestScore = double.NegativeInfinity; List<int[]> best = null; double[] bestS = null;
            for (int rows = 1; rows <= Math.Min(n, 12); rows++)
            {
                var part = Split(order.Select(i => win[i].Width * f[i]).ToArray(), rows, gap).Select(p => order.Skip(p.Key).Take(p.Value).ToArray()).ToList();
                var cap = part.Select(row => Solve(s => row.Sum(i => win[i].Width * scale(i, s)) + gap * (row.Length - 1) <= W)).ToArray();
                double room = H - rows * label - (rows - 1) * gap * 0.5; if (room < rows * 20) break;
                double all = Solve(s => part.Select((row, j) => row.Max(i => win[i].Height * scale(i, Math.Min(s, cap[j])))).Sum() <= room);
                var each = cap.Select(c => Math.Min(c, all)).ToArray();
                double score = part.Select((row, j) => row.Sum(i => Math.Log(scale(i, each[j])))).Sum();
                if (score > bestScore + 0.02 * n) { bestScore = score; best = part; bestS = each; }
            }
            if (best == null) { best = new List<int[]> { order }; bestS = new[] { Solve(s => order.Sum(i => win[i].Width * scale(i, s)) + gap * (n - 1) <= W) }; }

            var high = best.Select((row, j) => row.Max(i => win[i].Height * scale(i, bestS[j]))).ToArray();
            double used = high.Sum() + best.Count * label + (best.Count - 1) * gap * 0.5, spare = Math.Max(0, H - used), extra = Math.Min(spare / (best.Count + 1), 40 * k);
            double y = area.Y + head + (spare - extra * (best.Count - 1)) / 2;
            for (int j = 0; j < best.Count; j++)
            {
                var row = best[j].OrderBy(i => win[i].X + win[i].Width / 2).ThenBy(i => win[i].Y).ToArray();
                double wide = row.Sum(i => win[i].Width * scale(i, bestS[j])), g = row.Length > 1 ? Math.Min(gap * 2, (W - wide) / (row.Length - 1)) : 0; if (g < 2) g = 2;
                double x = area.X + (area.Width - wide - g * (row.Length - 1)) / 2;
                foreach (int i in row)
                {
                    double s = scale(i, bestS[j]), w = win[i].Width * s, h = win[i].Height * s;
                    res[i] = new Rect(x, y + (high[j] - h) / 2, w, h); x += w + g;
                }
                y += high[j] + label + gap * 0.5 + extra;
            }
            return res;
        }
        // The largest scale up to 1 that fits.
        static double Solve(Func<double, bool> fits)
        {
            if (fits(1)) return 1; double a = 0.001, b = 1;
            for (int i = 0; i < 24; i++) { double m = (a + b) / 2; if (fits(m)) a = m; else b = m; }
            return a;
        }
        // Cuts the list into rows so that the widest row is as narrow as possible. Returns start and length of each.
        static List<KeyValuePair<int, int>> Split(double[] w, int rows, double gap)
        {
            int n = w.Length; var sum = new double[n + 1]; for (int i = 0; i < n; i++) sum[i + 1] = sum[i] + w[i];
            var cost = new double[rows + 1, n + 1]; var cut = new int[rows + 1, n + 1];
            for (int r = 0; r <= rows; r++) for (int i = 0; i <= n; i++) cost[r, i] = r == 0 && i == 0 ? 0 : double.MaxValue;
            for (int r = 1; r <= rows; r++)
                for (int i = r; i <= n; i++)
                    for (int c = r - 1; c < i; c++)
                    {
                        if (cost[r - 1, c] == double.MaxValue) continue;
                        double line = sum[i] - sum[c], v = cost[r - 1, c] + line * line; // squares: also balances the other rows
                        if (v < cost[r, i]) { cost[r, i] = v; cut[r, i] = c; }
                    }
            var l = new List<KeyValuePair<int, int>>();
            for (int r = rows, i = n; r > 0; r--) { int c = cut[r, i]; l.Insert(0, new KeyValuePair<int, int>(c, i - c)); i = c; }
            return l;
        }
    }

    static class MissionNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct THUMB { public uint Flags; public RECT Dest, Src; public byte Opacity; public int Visible, ClientOnly; }
        [StructLayout(LayoutKind.Sequential)] public struct MARGINS { public int L, R, T, B; }
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();
        [DllImport("dwmapi.dll")] public static extern int DwmRegisterThumbnail(IntPtr dest, IntPtr src, out IntPtr id);
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr id);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr id, ref THUMB p);
        [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr id, out SIZE s);
        [DllImport("dwmapi.dll")] public static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
        [DllImport("user32.dll")] public static extern int GetDoubleClickTime();
        [DllImport("user32.dll")] public static extern IntPtr SetCapture(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
        [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
        [DllImport("user32.dll")] public static extern bool UpdateWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern int FillRect(IntPtr dc, ref RECT r, IntPtr brush);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetProp(IntPtr h, string name, IntPtr v);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr RemoveProp(IntPtr h, string name);
        [DllImport("gdi32.dll")] public static extern IntPtr GetStockObject(int i);
        [DllImport("kernel32.dll")] public static extern int GetCurrentProcessId();
    }
}
