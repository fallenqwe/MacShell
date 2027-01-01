// The genie effect: a minimised window is sucked into its Dock icon through a curved funnel and flows out of it again.
//
// Minimising. Windows asks where the window goes (HSHELL_GETMINRECT, see Minimize.cs) and keeps the window on the screen until it is
// answered, for at most about 0.1 s. In that time a click-through overlay with a picture of the window is put exactly over it. The
// answer is then a rectangle without a size: Windows skips its own animation and takes the window away at once, under the overlay. If anything
// is not right, the answer is the icon and Windows animates as usual. No attribute of the window and no setting is changed.
// Restoring from the Dock: the overlay plays first, the window appears under its last picture, then the overlay goes. Programs that draw late
// are covered by a still picture until they have drawn (GenieStill.cs).
//
// The picture is DWM's own thumbnail of the window as a composition visual (also there for a minimised window), so nothing is captured
// or copied. It is cut into horizontal slices; each one is a trapezoid that follows the funnel. All the motion is a set of expressions
// inside the desktop compositor: it keeps the monitor's rate even when this program is busy, and the picture goes away by itself at
// the end even when this program hangs. If it dies, Windows removes the overlay with it.
//
// Two functions here are not documented: dwmapi #147 (the thumbnail as a visual; the taskbar uses it) and the factory of a compositor
// that accepts such a visual. When one of them is missing or changes, the module says so in the log once and Windows animates.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Windows.Threading;
using Windows.UI.Composition;

namespace MacShell
{
    // UI thread only.
    public static class Genie
    {
        const double DownMs = 380, UpMs = 320, HoldMs = 100; // HoldMs: how long the finished picture may wait for the restored window
        // Some versions of Windows fade the window out for about 0.13 s under our picture instead of taking it away at once. The slow start
        // keeps it covered. Up is even.
        const double Lead = 1.7; internal static double Ease(double k) { return Math.Pow(k, Lead); }
        static GenieStill still; static string told = "";
        internal delegate bool IconSource(IntPtr h, out RECT r);
        internal static IconSource IconOf = DockModule.IconRect;    // tests give their own

        enum Phase { Idle, Down, Up, Landing }
        static Phase now; static IntPtr window, front; static bool passed; static GenieScene scene; static bool ready, failed, answered; static int broken; static double from, length; static int retryAt;
        static DispatcherTimer timer, prewarm, load; static readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        static int landing;
        static readonly Dictionary<IntPtr, Place> places = new Dictionary<IntPtr, Place>(); // where the windows are, or were before they were minimised
        internal class Place { public RECT Outer, Frame; } // with the invisible borders; what is really seen
        static Native.WinEventProc moved; static IntPtr hook, start, watched, leaving; static uint left; static readonly HashSet<IntPtr> gone = new HashSet<IntPtr>(); static int goneAt;

        internal static void Start()
        {
            if (ready) return; ready = true; failed = false; broken = 0; now = Phase.Idle;
            timer = new DispatcherTimer(DispatcherPriority.Send); timer.Tick += delegate { Guard(Tick); };
            load = new DispatcherTimer(DispatcherPriority.Background); load.Tick += delegate { Guard(Load); };
            prewarm = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(4) };
            prewarm.Tick += delegate { prewarm.Stop(); Guard(Load); }; prewarm.Start();
            Shell.DisplaysChanged += OnDisplays; Shell.FullscreenChanged += OnFullscreen; Shell.ForegroundChanged += Follow; Shell.WindowsChanged += OnWindows;
            moved = OnMoved; start = Native.SetWinEventHook(0x16, 0x17, IntPtr.Zero, moved, 0, 0, 2); Follow();
        }
        internal static void Stop()
        {
            if (!ready) return; Shell.DisplaysChanged -= OnDisplays; Shell.FullscreenChanged -= OnFullscreen; Shell.ForegroundChanged -= Follow; Shell.WindowsChanged -= OnWindows;
            Unhook(); Native.UnhookWinEvent(start); start = IntPtr.Zero;
            Kill(); Uncover(); told = ""; ready = false; timer.Stop(); prewarm.Stop(); load.Stop(); places.Clear(); Drop();
        }
        static void Drop() { var s = scene; scene = null; if (s != null) try { s.Dispose(); } catch (Exception e) { Log.Error("genie", e); } }
        static GenieScene Scene() { if (scene == null && !failed && (broken == 0 || unchecked(Environment.TickCount - retryAt) >= 0)) scene = new GenieScene(); return scene; }
        static bool Guard(Action a)
        {
            try { a(); return true; }
            catch (Exception e)
            {
                // Once more with a new scene (the compositor may have been restarted), then not again until the module starts anew.
                Log.Error("genie", e); if (++broken > 1) failed = true; retryAt = unchecked(Environment.TickCount + 5000);
                try { Kill(); } catch { } Drop(); return false;
            }
        }
        // Takes the picture off the screen now. A window that was on its way up is shown.
        static void Kill()
        {
            if (now == Phase.Idle) return; bool up = now == Phase.Up, landed = now == Phase.Landing; IntPtr h = window;
            if (!landed) Uncover();
            now = Phase.Idle; window = IntPtr.Zero; timer.Stop(); landing++;
            if (scene != null) try { scene.Hide(); } catch (Exception e) { Log.Error("genie", e); Drop(); }
            // The picture was registered while the window was minimised or still empty: take a new one when the window has drawn.
            if (landed && scene != null) Guard(scene.Unload);
            if (still == null) Soon(landed ? 150 : 1);
            if (up && Native.IsWindow(h)) Behind(h, Native.GetForegroundWindow());
        }
        static bool arrived; static void Uncover() { var s = still; still = null; arrived = false; if (s != null) { s.Ended = null; s.End(); } }
        // Once per reason: without the picture Windows animates by itself, or not at all.
        static void Say(string why) { if (told.Contains(why + ";")) return; told += why + ";"; Log.Write("genie: not used, " + why); }
        static void OnFullscreen()
        {
            foreach (var m in MonitorInfo.All()) if (Shell.IsFullscreen(m)) { Kill(); Uncover(); if (scene != null) Guard(scene.Unload); break; } // a game must not have its picture registered
            if (Full(Shell.Foreground)) Unhook(); Follow(); Soon(30);
        }
        // A game may move the pointer in every frame, and each time we would be told.
        static bool Full(IntPtr h) { IntPtr mon = Native.MonitorFromWindow(h, 2); foreach (var m in MonitorInfo.All()) if (m.Handle == mon) return Shell.IsFullscreen(m); return false; }

        // ---------------------------------------------------------------- down
        // The answer to HSHELL_GETMINRECT. True: the overlay covers the window, Windows must not animate it.
        internal static bool Minimising(IntPtr h, RECT icon)
        {
            if (!ready || !Native.IsIconic(h) || now != Phase.Idle) return false;
            // This program was busy and Windows has not waited: its own animation runs already.
            if (h == leaving && unchecked((uint)Environment.TickCount - left) > 60) return false;
            bool ok = false; Uncover();
            Guard(delegate
            {
                Place r; if (!Suits(h, icon) || !places.TryGetValue(h, out r) || !Fits(r.Frame, icon)) { Say("the window or its icon does not suit"); return; }
                // The compositor itself waits for this answer, and dwmapi calls that need it would hang until the time is over. So the picture must be there already.
                var s = scene; if (s == null || !s.Has(h, r)) { Say(s == null || !s.Any ? "no picture of the window yet" : "the picture is of another window or size"); return; } s.Aim(r, icon);
                window = h; now = Phase.Down; from = 0; length = DownMs;
                s.Show(0, true); s.Play(0, 1, DownMs, 0); clock.Restart(); Wait(DownMs + 30); ok = true;
            });
            return ok;
        }
        // The next time these windows are minimised they go at once, without any animation ("Hide" in the Dock).
        public static void Vanish(IEnumerable<IntPtr> windows) { gone.Clear(); if (!ready) return; foreach (IntPtr h in windows) gone.Add(h); goneAt = Environment.TickCount; }
        internal static bool Vanishing(IntPtr h) { return gone.Remove(h) && unchecked(Environment.TickCount - goneAt) < 2000 && Native.IsIconic(h); }
        // Windows restores a window. True: it must appear at once, it is under the overlay.
        internal static bool Restoring(IntPtr h) { if (h != window || now != Phase.Landing) return false; answered = true; return true; }

        // ---------------------------------------------------------------- up
        static void Rising(IntPtr h) { front = Native.GetForegroundWindow(); passed = false; Shell.Activated = h; now = Phase.Up; }
        static void Behind(IntPtr h, IntPtr other)
        {
            Native.ShowWindowAsync(h, Native.SW_SHOWNOACTIVATE);
            if (other != h && Native.IsWindow(other)) Native.SetWindowPos(h, other, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | 0x4000);
        }
        // Restores and activates a minimised window through the funnel. False: nothing was done, restore it in the ordinary way.
        public static bool Restore(IntPtr h)
        {
            if (!ready || !Native.IsWindow(h) || !Native.IsIconic(h)) return false;
            if (now == Phase.Up && h == window) return true;
            if (now == Phase.Down && h == window) return !GenieNative.IsHungAppWindow(h) && !GenieNative.Foreign(h) && Guard(delegate { double p = Progress; Rising(h); from = p; length = UpMs * p; scene.Play(p, 0, length, HoldMs); clock.Restart(); Wait(length); });
            if (now != Phase.Idle) return false;
            bool ok = false;
            Guard(delegate
            {
                RECT icon; Place r; if (!IconOf(h, out icon) || !Suits(h, icon) || GenieNative.IsHungAppWindow(h) || GenieNative.Foreign(h) || !places.TryGetValue(h, out r) || !Fits(r.Frame, icon)) return;
                var s = Scene(); if (s == null || !(s.Has(h, r) || s.Load(h, r))) return; s.Aim(r, icon);
                window = h; Rising(h); from = 1; length = UpMs;
                s.Show(1, false); s.Play(1, 0, UpMs, HoldMs); clock.Restart(); Wait(UpMs); ok = true;
                Uncover(); try { still = new GenieStill(h, r); } catch (Exception e) { Log.Error("genie still", e); }
            });
            return ok;
        }
        static double Progress { get { double k = Math.Min(1, clock.Elapsed.TotalMilliseconds / Math.Max(1, length)); return now == Phase.Down ? from + (1 - from) * Ease(k) : from * (1 - k); } }
        static void Wait(double ms) { timer.Stop(); timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, ms)); timer.Start(); }
        static void Tick()
        {
            timer.Stop();
            if (now == Phase.Down) { Kill(); broken = 0; return; }
            if (now == Phase.Up)
            {
                IntPtr h = window; if (!Native.IsWindow(h)) { Kill(); return; }
                now = Phase.Landing; answered = false; clock.Restart();
                // Another window was asked for in the meantime: that one stays in front.
                IntPtr other = Native.GetForegroundWindow();
                if (passed || (other != front && other != h)) { Uncover(); Behind(h, other); }
                else if (Shell.Activated != h) { Uncover(); Behind(h, Shell.Activated); }
                else
                {
                    if (still != null && still.Source == h && still.Ready) { var s = still; s.Ended = delegate { if (still == s) { still = null; Soon(1); } }; s.Cover(scene.Dock); } else Uncover();
                    Shell.Activate(h);
                }
                Wait(4); return;
            }
            if (now == Phase.Landing)
            {
                // The window has to be drawn before the picture goes. It comes with the frame after our answer to Windows; if Windows did not ask
                // (its reasons are its own), it is there soon after. The picture itself ends after HoldMs in any case.
                double ms = clock.Elapsed.TotalMilliseconds;
                if (ms > HoldMs + 50) Kill();
                else if (!Native.IsIconic(window) && (answered || ms > 60)) WaitForDesktop(ms);
                else Wait(4);
            }
        }
        // Don't hold up input or Dock rendering for two monitor refreshes. The timer still removes
        // the overlay if DWM stalls, and a late callback cannot finish a subsequent restoration.
        static void WaitForDesktop(double elapsed)
        {
            int token = ++landing; var ui = timer.Dispatcher;
            Wait(HoldMs + 51 - elapsed);
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                try { GenieNative.DwmFlush(); GenieNative.DwmFlush(); }
                catch (Exception e) { Log.Error("genie frames", e); }
                if (ui.HasShutdownStarted) return;
                ui.BeginInvoke(new Action(delegate
                {
                    if (token == landing && now == Phase.Landing) { Kill(); broken = 0; }
                }));
            });
        }

        // ---------------------------------------------------------------- when it can be used
        static bool Suits(IntPtr h, RECT icon)
        {
            if (failed || !GenieNative.AnimationsOn()) return false;
            uint a; if (GenieNative.GetWindowDisplayAffinity(h, out a) && a != 0) return false; // no pictures of it
            IntPtr mon = Native.MonitorFromWindow(h, 2); var c = new RECT { Left = icon.Left, Top = icon.Top, Right = icon.Right, Bottom = icon.Bottom };
            if (mon != GenieNative.MonitorFromRect(ref c, 2)) return false;
            foreach (var m in MonitorInfo.All()) if (m.Handle == mon) return !Shell.IsFullscreen(m);
            return false;
        }
        // The funnel goes down; it needs some height.
        static bool Fits(RECT r, RECT icon) { return r.Width >= 60 && r.Height >= 40 && icon.Bottom - r.Top >= 120 && r.Bottom - icon.Bottom <= 40; }

        // ---------------------------------------------------------------- where the windows are
        // A window that is being minimised no longer tells where it was, and a snapped one never does. So the window in front is followed:
        // its own thread reports when it moves, nothing runs in between.
        static void OnDisplays() { Kill(); Uncover(); places.Clear(); Remember(watched); }
        static void Follow()
        {
            IntPtr h = Shell.Foreground; if (now == Phase.Up && h != front && h != window) passed = true;
            // Another window may be over it. The one that was in front before does not count until ours has been there: a late notice may still name it.
            // During the rise even a notice for the minimised window can be stale.
            if (still != null && h == still.Source && (now != Phase.Up || Native.GetForegroundWindow() == h)) arrived = true;
            else if (still != null && now != Phase.Up && h != IntPtr.Zero && (arrived || h != front)) Uncover();
            if (h == watched && hook != IntPtr.Zero) { Remember(h); return; }
            Unhook(); watched = h; Soon(30); if (h == IntPtr.Zero || Full(h)) return;
            uint pid, tid = Native.GetWindowThreadProcessId(h, out pid);
            if (tid != 0) hook = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, moved, pid, tid, 2); // EVENT_OBJECT_LOCATIONCHANGE, out of context
            Remember(h);
            if (places.Count > 64) foreach (var x in new List<IntPtr>(places.Keys)) if (!Native.IsWindow(x)) places.Remove(x);
        }
        static void Unhook() { if (hook != IntPtr.Zero) Native.UnhookWinEvent(hook); hook = IntPtr.Zero; watched = IntPtr.Zero; }
        static void OnMoved(IntPtr k, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
        {
            if (ev == 0x16) { leaving = h; left = time; return; } // EVENT_SYSTEM_MINIMIZESTART, just before Windows asks for the icon
            if (ev == 0x17) { if (h == leaving) leaving = IntPtr.Zero; if (h == window && now == Phase.Down) Kill(); return; } // restored by someone else
            if (h != watched || obj != 0 || child != 0) return; Remember(h); Place r;
            if (now == Phase.Idle && still == null && scene != null && places.TryGetValue(h, out r) && !scene.Has(h, r)) Soon(120);
        }
        // Keeps the picture of the window in front ready. It is only registered: DWM draws nothing for a hidden overlay.
        static void Soon(int ms) { if (!ready || load == null) return; load.Stop(); load.Interval = TimeSpan.FromMilliseconds(ms); load.Start(); }
        static void OnWindows() { Place r; if (now == Phase.Idle && !load.IsEnabled && places.TryGetValue(watched, out r) && (scene == null || !scene.Has(watched, r))) Soon(30); }
        static void Load()
        {
            load.Stop(); IntPtr h = watched; RECT icon; Place r; if (now != Phase.Idle || still != null || prewarm.IsEnabled || h == IntPtr.Zero || Native.IsIconic(h)) return; var s = Scene(); if (s == null) return;
            Remember(h); if (places.TryGetValue(h, out r) && s.Has(h, r)) return;
            if (r == null || !Native.IsWindow(h) || !IconOf(h, out icon) || !Suits(h, icon) || !Fits(r.Frame, icon)) { s.Unload(); return; }
            s.Load(h, r);
        }
        internal static void Remember(IntPtr h)
        {
            RECT w, f; if (h == IntPtr.Zero || Native.IsIconic(h) || !Native.IsWindowVisible(h) || !Native.GetWindowRect(h, out w) || Native.IsIconic(h) || w.Width < 2 || w.Height < 2) return;
            if (GenieNative.DwmGetWindowAttribute(h, 9, out f, 16) != 0 || f.Width < 2 || f.Height < 2) f = w; // DWMWA_EXTENDED_FRAME_BOUNDS
            if (w.Left <= -30000 && w.Top <= -30000) return;
            f.Left = Math.Max(f.Left, w.Left); f.Top = Math.Max(f.Top, w.Top); f.Right = Math.Min(f.Right, w.Right); f.Bottom = Math.Min(f.Bottom, w.Bottom);
            if (f.Width < 2 || f.Height < 2) return;
            Place p; if (!places.TryGetValue(h, out p)) places[h] = p = new Place(); p.Outer = w; p.Frame = f;
        }
    }

    // The overlay window and what is drawn in it. Made once and kept hidden; a run only changes a few numbers and the picture.
    sealed class GenieScene : IDisposable
    {
        const int Slices = 48;
        readonly Plate plate; readonly Compositor comp; readonly GenieNative.IDCompositionDevice2 device; object target;
        readonly ContainerVisual root; readonly CompositionPropertySet p; readonly LinearEasingFunction linear;
        readonly List<object> keep = new List<object>(); readonly List<ContainerVisual> cells = new List<ContainerVisual>(); // one per slice; the pictures come and go in them
        readonly List<Visual> pictures = new List<Visual>(); readonly List<IntPtr> thumbs = new List<IntPtr>(); IntPtr owner; SIZE size; RECT area;

        public GenieScene()
        {
            plate = new Plate();
            try
            {
                IntPtr queue; DockNative.CreateDispatcherQueueController(new DockNative.QUEUEOPTIONS { Size = 12, ThreadType = 2 }, out queue); // fails harmlessly if the thread has one
                object o; Guid unknown = new Guid("00000000-0000-0000-C000-000000000046");
                Marshal.ThrowExceptionForHR(((GenieNative.IInteropCompositorFactoryPartner)WindowsRuntimeMarshal.GetActivationFactory(typeof(Compositor))).CreateInteropCompositor(IntPtr.Zero, IntPtr.Zero, ref unknown, out o));
                comp = (Compositor)o; device = (GenieNative.IDCompositionDevice2)o;
                Marshal.ThrowExceptionForHR(((DockNative.ICompositorDesktopInterop)o).CreateDesktopWindowTarget(plate.Handle, true, out target));
                root = comp.CreateContainerVisual(); root.Opacity = 0; ((CompositionTarget)target).Root = root; linear = comp.CreateLinearEasingFunction();

                // p: 0 the window, 1 inside the icon. T, H, L, W: the window; D: the end of the funnel; IL, IW: the icon; b: how far the sides are bent. Names ignore case.
                p = comp.CreatePropertySet(); foreach (string n in new[] { "p", "T", "H", "L", "W", "D", "IL", "IW", "b" }) p.InsertScalar(n, 1);
                Animate(p, "b", "Clamp(P.p*2.1,0,1)*Clamp(P.p*2.1,0,1)*(3-2*Clamp(P.p*2.1,0,1))", null, null);

                // The edges between the slices: y, and how far the sides have come from the window to the icon (c). Low edges lead.
                var edge = new CompositionPropertySet[Slices + 1];
                for (int i = 0; i <= Slices; i++)
                {
                    var e = edge[i] = comp.CreatePropertySet(); foreach (string n in new[] { "g", "y", "c" }) e.InsertScalar(n, 0); float v = i / (float)Slices;
                    Animate(e, "g", "Clamp((P.p-" + F((1 - v) * 0.42) + ")/0.58,0,1)", null, null);
                    Animate(e, "y", "(P.T+P.H*" + F(v) + ")+(P.D-P.T-P.H*" + F(v) + ")*A.g*A.g*(3-2*A.g)", e, null);
                    Animate(e, "c", "Clamp((A.y-P.T)/(P.D-P.T),0,1)*Clamp((A.y-P.T)/(P.D-P.T),0,1)*(3-2*Clamp((A.y-P.T)/(P.D-P.T),0,1))*P.b", e, null);
                }
                // Each slice is drawn as a trapezoid between two edges (a perspective matrix). It is a little too high; the next one covers that.
                string s0 = "((P.W+(P.IW-P.W)*A.c)/P.W)", s1 = "((P.W+(P.IW-P.W)*B.c)/P.W)", l0 = "(P.L+(P.IL-P.L)*A.c)", l1 = "(P.L+(P.IL-P.L)*B.c)", q = "(" + s0 + "/" + s1 + ")", h = "(P.H/" + F(Slices) + ")";
                string matrix = "Matrix4x4(" + s0 + ",0,0,0,(" + l1 + "*" + q + "-" + l0 + ")/" + h + ",(B.y*" + q + "-A.y)/" + h + ",0,(" + q + "-1)/" + h + ",0,0,1,0," + l0 + ",A.y,0,1)";
                for (int i = 0; i < Slices; i++)
                {
                    var c = comp.CreateContainerVisual(); c.Clip = comp.CreateInsetClip(); cells.Add(c);
                    Animate(c, "Size", "Vector2(P.W," + h + (i < Slices - 1 ? "+1" : "") + ")", null, null); Animate(c, "TransformMatrix", matrix, edge[i], edge[i + 1]); root.Children.InsertAtTop(c);
                }
                keep.AddRange(edge); Commit();

            }
            catch { Dispose(); throw; }
        }
        static string F(double v) { return v < 0 ? "(" + v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + ")" : v.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture); }
        void Animate(CompositionObject o, string property, string expression, CompositionPropertySet a, CompositionPropertySet b)
        {
            using (var e = comp.CreateExpressionAnimation(expression))
            {
                e.SetReferenceParameter("P", p); if (a != null) e.SetReferenceParameter("A", a); if (b != null) e.SetReferenceParameter("B", b);
                o.StartAnimation(property, e);
            }
        }
        void Commit() { Marshal.ThrowExceptionForHR(device.Commit()); }

        // The picture of this window, at this size, is ready.
        public bool Any { get { return thumbs.Count == Slices; } }
        public IntPtr Dock { get { return dock; } }
        public bool Has(IntPtr h, Genie.Place w) { return thumbs.Count == Slices && owner == h && size.W == w.Frame.Width && size.H == w.Frame.Height; }
        // Loads the picture of a window: one thumbnail for every slice (one for all, cut by brushes, had to be drawn again for each). False: there is no fitting one.
        public bool Load(IntPtr h, Genie.Place w)
        {
            Unload(); RECT f = w.Frame, src = new RECT(); double ky = 1;
            for (int i = 0; i < Slices; i++)
            {
                var t = new GenieNative.THUMB { Flags = 1 | 2 | 4 | 8 | 16 | 0x4000000, Opacity = 255, Visible = 1 }; IntPtr v, id; // the last flag: for composition
                if (GenieNative.DwmpCreateSharedThumbnailVisual(plate.Handle, h, 2, ref t, device, out v, out id) != 0 || v == IntPtr.Zero) { Unload(); return false; }
                thumbs.Add(id); try { pictures.Add((Visual)Marshal.GetObjectForIUnknown(v)); } finally { Marshal.Release(v); }
                if (i == 0)
                {
                    // The picture is counted from the outer corner, also when its size is without the invisible borders. A window that Windows enlarges
                    // for its monitor has a smaller picture. A size that fits neither means that the window has changed since we saw it.
                    SIZE z; if (GenieNative.DwmQueryThumbnailSourceSize(id, out z) != 0 || z.W < 2 || z.H < 2) { Unload(); return false; }
                    if (!Source(z, w, out src)) { Unload(); return false; } ky = src.Height / (double)f.Height;
                }
                // Whole pixels only, so the visual is moved by what was lost: the slices then fit together.
                double row = f.Height / (double)Slices; int a = (int)Math.Floor(i * row), b = Math.Min(f.Height, (int)Math.Ceiling((i + 1) * row) + 1);
                t.Src = src; t.Src.Top = src.Top + (int)Math.Round(a * ky); t.Src.Bottom = Math.Min(src.Bottom, src.Top + (int)Math.Round(b * ky)); t.Dest.Right = f.Width; t.Dest.Bottom = b - a;
                if (GenieNative.DwmUpdateThumbnailProperties(id, ref t) != 0) { Unload(); return false; }
                Animate(pictures[i], "Offset", "Vector3(0," + F(a - i * row) + ",0)", null, null); cells[i].Children.InsertAtTop(pictures[i]);
            }
            owner = h; size.W = f.Width; size.H = f.Height; Commit(); return true;
        }
        // The part of the picture that is really seen. False: it is not a picture of the window as we know it.
        internal static bool Source(SIZE z, Genie.Place w, out RECT src)
        {
            RECT f = w.Frame, o = f; src = new RECT(); if (z.W < 2 || z.H < 2) return false;
            if (Misfit(z, w.Outer) < Misfit(z, f)) o = w.Outer; if (Misfit(z, o) > 0.02) return false;
            double kx = z.W / (double)o.Width, ky = z.H / (double)o.Height;
            src.Left = (int)Math.Round((f.Left - w.Outer.Left) * kx); src.Top = (int)Math.Round((f.Top - w.Outer.Top) * ky);
            src.Right = (int)Math.Round((f.Right - w.Outer.Left) * kx); src.Bottom = (int)Math.Round((f.Bottom - w.Outer.Top) * ky); return true;
        }
        // Says where the window and the icon are.
        public void Aim(Genie.Place w, RECT icon)
        {
            dock = DockModule.BackAt(icon);
            RECT f = w.Frame; area.Left = Math.Min(f.Left, icon.Left) - 2; area.Top = f.Top - 2; area.Right = Math.Max(f.Right, icon.Right) + 2; area.Bottom = Math.Max(f.Bottom, icon.Bottom) + 2;
            p.InsertScalar("T", f.Top - area.Top); p.InsertScalar("H", f.Height); p.InsertScalar("L", f.Left - area.Left); p.InsertScalar("W", f.Width);
            p.InsertScalar("D", (icon.Top + icon.Bottom) / 2f - area.Top); p.InsertScalar("IL", icon.Left + icon.Width * 0.1f - area.Left); p.InsertScalar("IW", icon.Width * 0.8f);
        }
        static double Misfit(SIZE z, RECT r) { return Math.Abs(z.W / (double)r.Width - z.H / (double)r.Height) + 0.001 * Math.Abs(Math.Log(z.W / (double)r.Width)); }

        // Shows the picture at one end of the way and returns when it is on the screen.
        IntPtr dock;
        public void Show(float at, bool visible)
        {
            p.StopAnimation("p"); root.StopAnimation("Opacity"); p.InsertScalar("p", at); root.Opacity = visible ? 1 : 0;
            Native.SetWindowPos(plate.Handle, dock != IntPtr.Zero ? dock : Native.HWND_TOPMOST, area.Left, area.Top, area.Width, area.Height, Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            Commit(); if (!visible) return;
            device.WaitForCommitCompletion(); // not DwmFlush: it would wait for the answer that Windows waits for
        }
        // Moves the picture. "hold": the finished picture stays that long; then it goes without our help.
        public void Play(double a, double b, double ms, double hold)
        {
            using (var k = comp.CreateScalarKeyFrameAnimation())
            {
                k.InsertKeyFrame(0, (float)a); if (b > a) for (int i = 1; i < 16; i++) k.InsertKeyFrame(i / 16f, (float)(a + (b - a) * Genie.Ease(i / 16.0)), linear);
                k.InsertKeyFrame(1, (float)b, linear); k.Duration = TimeSpan.FromMilliseconds(Math.Max(1, ms)); p.StartAnimation("p", k);
            }
            using (var k = comp.CreateScalarKeyFrameAnimation())
            {
                double all = Math.Max(1, ms + hold); k.Duration = TimeSpan.FromMilliseconds(all);
                if (b > a) { k.InsertKeyFrame(0, 1); k.InsertKeyFrame(0.86f, 1, linear); k.InsertKeyFrame(1, 0, linear); }
                else
                {
                    if (a > 0.9) { k.InsertKeyFrame(0, 0); k.InsertKeyFrame((float)(ms * 0.14 / all), 1, linear); } else k.InsertKeyFrame(0, 1);
                    k.InsertKeyFrame(0.995f, 1, linear); k.InsertKeyFrame(1, 0, linear);
                }
                root.StartAnimation("Opacity", k);
            }
            Commit();
        }
        public void Hide() { Native.ShowWindow(plate.Handle, Native.SW_HIDE); root.StopAnimation("Opacity"); p.StopAnimation("p"); root.Opacity = 0; Commit(); }
        public void Unload()
        {
            if (thumbs.Count == 0) return; owner = IntPtr.Zero;
            try { foreach (var c in cells) c.Children.RemoveAll(); Commit(); }
            finally
            {
                try { foreach (var x in pictures) Marshal.FinalReleaseComObject(x); }
                finally { foreach (IntPtr x in thumbs) GenieNative.DwmUnregisterThumbnail(x); pictures.Clear(); thumbs.Clear(); }
            }
            Commit();
        }
        public void Dispose()
        {
            try { Unload(); } catch (Exception e) { Log.Error("genie", e); }
            try { if (target != null) { ((CompositionTarget)target).Root = null; ((IDisposable)target).Dispose(); target = null; } if (device != null) device.Commit(); if (comp != null) Marshal.FinalReleaseComObject(comp); } catch (Exception e) { Log.Error("genie", e); } // this kind of compositor refuses Close
            plate.Close();
        }

        // Click-through, never in front of the Dock, never takes the focus.
        class Plate : System.Windows.Forms.NativeWindow
        {
            public Plate()
            {
                CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellGenie", Style = unchecked((int)0x80000000), ExStyle = 0x08000000 | 0x00200000 | 0x00080000 | 0x80 | 0x20 | 8 }); // no-activate, no bitmap, layered, tool window, transparent, topmost
                DockNative.SetLayeredWindowAttributes(Handle, 0, 255, 2);
                int on = 1; Native.DwmSetWindowAttribute(Handle, 3, ref on, 4); Native.DwmSetWindowAttribute(Handle, 12, ref on, 4); Native.DwmSetWindowAttribute(Handle, 33, ref on, 4); // no transitions, not part of "peek at desktop", square
                GenieNative.SetProp(Handle, "NonRudeHWND", new IntPtr(1)); // not a fullscreen program
            }
            public void Close() { GenieNative.RemoveProp(Handle, "NonRudeHWND"); DestroyHandle(); }
        }
    }

    static class GenieNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct THUMB { public uint Flags; public RECT Dest, Src; public byte Opacity; public int Visible, ClientOnly; }
        [StructLayout(LayoutKind.Sequential)] struct ANIMATIONINFO { public int Size, MinAnimate; }
        [ComImport, Guid("22118adf-23f1-4801-bcfa-66cbf48cc51b"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        public interface IInteropCompositorFactoryPartner { [PreserveSig] int CreateInteropCompositor(IntPtr renderingDevice, IntPtr callback, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance); }
        [ComImport, Guid("75F6468D-1B8E-447C-9BC6-75FEA80B5B25"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IDCompositionDevice2 { [PreserveSig] int Commit(); [PreserveSig] int WaitForCommitCompletion(); }

        [DllImport("dwmapi.dll", EntryPoint = "#147")] public static extern int DwmpCreateSharedThumbnailVisual(IntPtr dest, IntPtr src, uint flags, ref THUMB p, [MarshalAs(UnmanagedType.IUnknown)] object device, out IntPtr visual, out IntPtr thumb);
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();
        [DllImport("dwmapi.dll")] public static extern int DwmUnregisterThumbnail(IntPtr id);
        [DllImport("dwmapi.dll")] public static extern int DwmUpdateThumbnailProperties(IntPtr id, ref THUMB p);
        [DllImport("dwmapi.dll")] public static extern int DwmQueryThumbnailSourceSize(IntPtr id, out SIZE s);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int size);
        [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr h, out uint a);
        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr MonitorFromRect(ref RECT r, uint flags);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool SetProp(IntPtr h, string name, IntPtr v);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr RemoveProp(IntPtr h, string name);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool Animation(uint a, uint n, ref ANIMATIONINFO i, uint f);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] static extern bool Flag(uint a, uint n, out int v, uint f);
        [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr p, uint access, out IntPtr token);
        [DllImport("advapi32.dll")] static extern bool GetTokenInformation(IntPtr token, int what, out int v, int size, out int n);

        // Both switches for animations are only read.
        public static bool AnimationsOn()
        {
            var i = new ANIMATIONINFO { Size = 8 }; int v; if (Animation(0x48, 8, ref i, 0) && i.MinAnimate == 0) return false; // SPI_GETANIMATION
            return !Flag(0x1042, 0, out v, 0) || v != 0; // SPI_GETCLIENTAREAANIMATION
        }
        // An elevated window does not take orders from us, so the animation would lead nowhere.
        public static bool Foreign(IntPtr h)
        {
            uint pid; Native.GetWindowThreadProcessId(h, out pid); IntPtr p = Native.OpenProcess(0x1000, false, pid), t; if (p == IntPtr.Zero) return true; // PROCESS_QUERY_LIMITED_INFORMATION
            try { if (!OpenProcessToken(p, 8, out t)) return true; try { int v, n; return !GetTokenInformation(t, 20, out v, 4, out n) || v != 0; } finally { Native.CloseHandle(t); } } finally { Native.CloseHandle(p); } // TokenElevation
        }
    }
}
