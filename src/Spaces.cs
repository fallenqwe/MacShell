// The desktops of Windows (Win+Tab) and their strip at the top of the overview, like Spaces in Mission Control.
// Which desktops there are is read from the registry. To switch, close or fill them Windows has no public way, so the interface that
// Explorer uses itself is asked; it has another number in every version that changes it, and it is used only after what it says has
// matched the registry. Without it, switching and adding go through the key combinations of Windows, and nothing can be dragged.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Point = System.Windows.Point;

namespace MacShell
{
    static class Spaces
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops";
        static volatile DockWorker worker; static volatile bool ready;
        // A slow Explorer call may outlive Stop. Its STA must never use or clear the next worker's objects.
        [ThreadStatic] static Manager manager;
        [ThreadStatic] static Views views;
        [ThreadStatic] static IVirtualDesktopManager open;
        internal static Func<List<AppWindow>> Source = () => Shell.Windows(true); // tests show only their own windows
        public static bool Ready { get { return ready; } }          // windows can be moved, and any desktop can be closed

        // ---------------------------------------------------------------- the registry, any thread
        public static List<Guid> Ids(out Guid current)
        {
            var l = new List<Guid>(); current = Guid.Empty;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(Key))
                {
                    var all = k == null ? null : k.GetValue("VirtualDesktopIDs") as byte[]; var now = k == null ? null : k.GetValue("CurrentVirtualDesktop") as byte[];
                    if (all != null) for (int i = 0; i + 16 <= all.Length; i += 16) l.Add(new Guid(all.Skip(i).Take(16).ToArray()));
                    if (now != null && now.Length == 16) current = new Guid(now); if (current == Guid.Empty && l.Count > 0) current = l[0];
                }
            }
            catch (Exception e) { Log.Error("desktops", e); }
            return l;
        }
        public static string Name(Guid id, int n)
        {
            string s = null; try { using (var k = Registry.CurrentUser.OpenSubKey(Key + @"\Desktops\" + id.ToString("B"))) s = k == null ? null : k.GetValue("Name") as string; } catch (Exception e) { Log.Error("desktops", e); }
            return string.IsNullOrWhiteSpace(s) ? "Рабочий стол " + (n + 1) : s.Trim();
        }

        // ---------------------------------------------------------------- Explorer, on a thread of its own: it can be slow or gone
        static void Post(Action a, Action done = null)
        {
            var ui = Dispatcher.CurrentDispatcher; var w = worker ?? (worker = new DockWorker());
            w.Post(delegate
            {
                if (w != worker) return; a(); bool connected = manager != null;
                ui.BeginInvoke(new Action(delegate { if (w != worker) return; ready = connected; if (done != null) done(); }));
            });
        }
        public static void Warm() { Post(delegate { Connect(); }); }
        public static void Stop() { var w = worker; worker = null; ready = false; if (w != null) { w.Post(Forget); w.Stop(); } }
        static void Forget() { manager = null; views = null; open = null; }
        static bool Connect()
        {
            if (manager != null) return true; Forget();
            try
            {
                open = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")));
                var shell = (IProvider)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("C2F03A33-21F5-47FA-B4BB-156362A2F239"))); object o;
                Guid s = new Guid("C5E0CDCA-7B6E-41B2-9FC4-D93975CC467B"), i = typeof(Manager).GUID; if (shell.QueryService(ref s, ref i, out o) != 0) { Told("no manager"); return false; } manager = (Manager)o;
                i = typeof(Views).GUID; if (shell.QueryService(ref i, ref i, out o) != 0) { Told("no views"); return false; } views = (Views)o;
                Guid now; var ids = Ids(out now); var said = All().Select(d => d.GetId()).ToList();
                if (ids.Count == 0 ? said.Count != 1 : !ids.SequenceEqual(said) || manager.GetCurrentDesktop().GetId() != now) { Told("the interface does not match the registry"); return false; }
                return true;
            }
            catch (Exception e) { Told(e.GetType().Name); return false; }
        }
        static bool told; static void Told(string s) { if (!told) Log.Write("desktops: " + s); told = true; Forget(); }
        static List<Desk> All() { var a = manager.GetDesktops(); Guid g = typeof(Desk).GUID; return Enumerable.Range(0, a.GetCount()).Select(n => (Desk)a.GetAt(n, ref g)).ToList(); }
        // done runs on the calling thread: whether it worked. After a restart of Explorer the old objects are dead, so it is tried twice.
        static void Ask(string what, Action a, Action<bool> done)
        {
            bool ok = false;
            Post(delegate
            {
                for (int i = 0; i < 2 && !ok; i++) { if (!Connect()) break; try { a(); ok = true; } catch (Exception e) { Log.Error("desktops, " + what, e); if (!Dead(e.HResult) && !(e is InvalidCastException)) break; Forget(); } } // a refusal is an answer: the connection is good
            }, () => done(ok));
        }
        // Explorer has gone: RPC server unavailable, call failed, object disconnected, server died.
        static bool Dead(int hr) { uint u = unchecked((uint)hr); return u == 0x800706BA || u == 0x800706BE || u == 0x80010108 || u == 0x80010007 || u == 0x80010012 || u == 0x800401FD; }
        static Desk Find(Guid id) { var d = All().FirstOrDefault(x => x.GetId() == id); if (d == null) throw new InvalidOperationException("no such desktop"); return d; }
        public static void Switch(Guid id, Action<bool> done) { Ask("switch", delegate { manager.SwitchDesktop(Find(id)); }, done); }
        public static void Create(Action<bool, Guid> done) { Guid id = Guid.Empty; Ask("new", delegate { if (id == Guid.Empty) id = manager.CreateDesktop().GetId(); }, ok => done(ok, id)); }
        // The windows go to the neighbour; Windows moves them itself.
        public static void Remove(Guid id, Action<bool> done)
        {
            Ask("close", delegate { var l = All(); int n = l.FindIndex(d => d.GetId() == id); if (n < 0 || l.Count < 2) throw new InvalidOperationException("the last one"); manager.RemoveDesktop(l[n], l[n > 0 ? n - 1 : 1]); }, done);
        }
        public static void Move(IntPtr window, Guid id, Action<bool> done)
        {
            Ask("move", delegate { IntPtr v; Marshal.ThrowExceptionForHR(views.GetViewForHwnd(window, out v)); try { if (!manager.CanViewMoveDesktops(v)) throw new InvalidOperationException("this window stays"); manager.MoveViewToDesktop(v, Find(id)); } finally { Marshal.Release(v); } }, done);
        }
        // An empty name gives the number back.
        internal static Action<Guid, string, Action<bool>> Rename = (id, name, done) => Ask("name", delegate { manager.SetDesktopName(Find(id), name ?? ""); }, done); // tests do not touch the real ones
        internal static Action<Guid, int, Action<bool>> Place = (id, index, done) => Ask("order", delegate { manager.MoveDesktop(Find(id), Math.Max(0, Math.Min(index, manager.GetCount() - 1))); }, done);
        // All windows of all desktops, topmost first, and the desktop of each.
        public static void Gather(Action<List<KeyValuePair<AppWindow, Guid>>> done)
        {
            var l = new List<KeyValuePair<AppWindow, Guid>>();
            Post(delegate
            {
                for (int i = 0; i < 2; i++) try
                {
                    l.Clear();
                    if (open == null) open = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")));
                    Guid now; Ids(out now);
                    foreach (var w in Source())
                    {
                        Guid id; bool hidden = Shell.Cloaked(w.Handle); int hr = open.GetWindowDesktopId(w.Handle, out id); if (Dead(hr)) Marshal.ThrowExceptionForHR(hr); if (hr != 0 || id == Guid.Empty) { if (hidden) continue; id = now; }
                        if (hidden && id == now) continue; // a Store program that is asleep
                        l.Add(new KeyValuePair<AppWindow, Guid>(w, id));
                    }
                    break;
                }
                catch (Exception e) { Log.Error("desktops", e); open = null; }
            }, () => done(l));
        }
        // Without the interface: the key combinations of Windows.
        const byte Win = 0x5B, Ctrl = 0x11;
        public static void KeySwitch(int steps) { for (int i = 0; i < Math.Abs(steps); i++) Native.KeyCombo(Win, Ctrl, (byte)(steps > 0 ? 0x27 : 0x25)); }
        public static void KeyNew() { Native.KeyCombo(Win, Ctrl, 0x44); }
        public static void KeyClose() { Native.KeyCombo(Win, Ctrl, 0x73); }

        // ---------------------------------------------------------------- the interfaces; those of Explorer as in Windows 11 24H2 and later
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("6D5140C1-7436-11CE-8034-00AA006009FA")]
        interface IProvider { [PreserveSig] int QueryService(ref Guid service, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("92CA9DCD-5622-4BBA-A805-5E9F541BD8C9")]
        interface IArray { int GetCount(); [return: MarshalAs(UnmanagedType.IUnknown)] object GetAt(int i, ref Guid iid); }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B")] // the public one
        interface IVirtualDesktopManager { [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr h, out int yes); [PreserveSig] int GetWindowDesktopId(IntPtr h, out Guid id); }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("3F07F4BE-B107-441A-AF0F-39D82529072C")]
        interface Desk { bool IsViewVisible(IntPtr view); Guid GetId(); }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("53F5CA0B-158F-4124-900C-057158060B27")]
        interface Manager
        {
            int GetCount(); void MoveViewToDesktop(IntPtr view, Desk d); bool CanViewMoveDesktops(IntPtr view); Desk GetCurrentDesktop(); IArray GetDesktops();
            [PreserveSig] int GetAdjacentDesktop(Desk from, int direction, out Desk d); void SwitchDesktop(Desk d); void SwitchDesktopAndMoveForegroundView(Desk d);
            Desk CreateDesktop(); void MoveDesktop(Desk d, int index); void RemoveDesktop(Desk d, Desk fallback);
            Desk FindDesktop(ref Guid id); void GetDesktopSwitchIncludeExcludeViews(Desk d, out IArray a, out IArray b); void SetDesktopName(Desk d, [MarshalAs(UnmanagedType.HString)] string name);
        }
        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("1841C6D7-4F9D-42C0-AF41-8747538F10E5")]
        interface Views { IArray GetViews(); IArray GetViewsByZOrder(); IArray GetViewsByAppUserModelId([MarshalAs(UnmanagedType.LPWStr)] string id); [PreserveSig] int GetViewForHwnd(IntPtr h, out IntPtr view); }
    }

    // ==================================================================== the strip on one monitor
    enum SpacePart { None, Desk, Close, Plus, Name }
    struct SpaceHit { public SpacePart Part; public int N; public bool Same(SpaceHit o) { return Part == o.Part && N == o.N; } }

    class MissionStrip
    {
        class Mini { public IntPtr Id; public RECT Dest, Src; }
        public const double Height = 140;                           // units of the monitor's scale
        readonly MissionStage stage; readonly double k, top; List<Mini> minis = new List<Mini>(); double opacity;
        public List<Guid> Ids = new List<Guid>(); public Guid Now; List<string> names = new List<string>(); Rect[] at = new Rect[0]; Rect plus;
        public SpaceHit Over; public bool Dragging;
        // Naming: this one's name is being typed; Typed: what is there so far, Fresh: the next letter replaces it. Moving: this one is being carried to another place, Slot: the gap where it would go.
        public int Naming = -1, Moving = -1, Slot; public string Typed = ""; public bool Fresh;
        public string NameOf(int i) { return names[i]; }
        // Before which one it would stand; the places on either side of it are its own.
        public int SlotAt(double x) { x -= stage.Monitor.Bounds.Left; int n = 0; while (n < at.Length && x > at[n].X + at[n].Width / 2) n++; return n; }
        internal Rect Place(int i) { return at[i]; }

        // y: the upper edge, in pixels of the screen
        public MissionStrip(MissionStage s, double y) { stage = s; k = s.Monitor.Scale; top = y - s.Monitor.Bounds.Top; }

        public void Set(List<Guid> ids, Guid now)
        {
            Ids = ids; Now = now; names = ids.Select((g, i) => Spaces.Name(g, i)).ToList(); var b = stage.Monitor.Bounds; int n = Math.Max(1, ids.Count);
            double gap = 18 * k, side = 90 * k, h = 96 * k, w = h * b.Width / b.Height, room = b.Width - 2 * side - gap * (n - 1); if (w * n > room) { w = Math.Max(24 * k, room / n); h = w * b.Height / b.Width; }
            w = Math.Round(w); h = Math.Round(h); double x = Math.Round((b.Width - w * n - gap * (n - 1)) / 2), y = Math.Round(top + 12 * k + (96 * k - h) / 2);
            at = Enumerable.Range(0, ids.Count).Select(i => new Rect(Math.Round(x + i * (w + gap)), y, w, h)).ToArray();
            double p = Math.Round(44 * k); plus = new Rect(Math.Round(b.Width - 24 * k - p), Math.Round(top + 12 * k + 26 * k), p, p);
        }
        // Live pictures: the wallpaper, and on it the windows of that desktop on this monitor. The new ones are there before the old ones go.
        public void Fill(List<KeyValuePair<AppWindow, Guid>> all)
        {
            var old = minis; minis = new List<Mini>(); var b = stage.Monitor.Bounds; IntPtr back = Native.FindWindow("Progman", null); RECT w = new RECT(); if (back != IntPtr.Zero) Native.GetWindowRect(back, out w);
            var here = all.Where(p => !Native.IsIconic(p.Key.Handle) && Native.MonitorFromWindow(p.Key.Handle, 2) == stage.Monitor.Handle).Reverse().ToList();
            for (int i = 0; i < Ids.Count; i++)
            {
                Rect a = at[i]; double f = a.Width / b.Width; IntPtr id;
                if (back != IntPtr.Zero && MissionNative.DwmRegisterThumbnail(stage.Handle, back, out id) == 0)
                    minis.Add(new Mini { Id = id, Dest = Whole(a), Src = new RECT { Left = b.Left - w.Left, Top = b.Top - w.Top, Right = b.Right - w.Left, Bottom = b.Bottom - w.Top } });
                foreach (var p in here)
                {
                    if (p.Value != Ids[i] && Ids.Contains(p.Value)) continue; /* an unknown number: a window that is shown on every desktop */ var t = new MissionModule.Tile { W = p.Key, Stage = stage }; if (!MissionModule.Measure(t)) continue;
                    t.Home.Intersect(new Rect(b.Left, b.Top, b.Width, b.Height)); if (t.Home.IsEmpty || t.Home.Width < 2 || t.Home.Height < 2 || MissionNative.DwmRegisterThumbnail(stage.Handle, p.Key.Handle, out id) != 0) continue;
                    minis.Add(new Mini { Id = id, Src = MissionModule.Crop(t, id), Dest = Whole(new Rect(a.X + (t.Home.X - b.Left) * f, a.Y + (t.Home.Y - b.Top) * f, t.Home.Width * f, t.Home.Height * f)) });
                }
            }
            SetOpacity(opacity); foreach (var m in old) MissionNative.DwmUnregisterThumbnail(m.Id);
        }
        static RECT Whole(Rect r) { return new RECT { Left = (int)Math.Round(r.Left), Top = (int)Math.Round(r.Top), Right = Math.Max((int)Math.Round(r.Left) + 1, (int)Math.Round(r.Right)), Bottom = Math.Max((int)Math.Round(r.Top) + 1, (int)Math.Round(r.Bottom)) }; }
        public void SetOpacity(double v)
        {
            opacity = v;
            foreach (var m in minis) { var p = new MissionNative.THUMB { Flags = 1 | 4 | 8 | (m.Src.Width > 0 ? 2u : 0), Dest = m.Dest, Src = m.Src, Opacity = (byte)Math.Round(255 * v), Visible = 1 }; MissionNative.DwmUpdateThumbnailProperties(m.Id, ref p); }
        }
        public void Clear() { foreach (var m in minis) MissionNative.DwmUnregisterThumbnail(m.Id); minis.Clear(); }

        bool CanClose(int i) { return Ids.Count > 1 && (Spaces.Ready || Ids[i] == Now); }
        Rect Cross(int i) { var a = at[i]; return new Rect(a.X, a.Bottom + 5 * k, 18 * k, 18 * k); }
        public bool Contains(POINT p) { return p.Y - stage.Monitor.Bounds.Top < top + Height * k && stage.Contains(p); }
        public SpaceHit Hit(POINT q)
        {
            var p = new Point(q.X - stage.Monitor.Bounds.Left + 0.5, q.Y - stage.Monitor.Bounds.Top + 0.5); if (!stage.Contains(q)) return new SpaceHit();
            if (plus.Contains(p)) return new SpaceHit { Part = SpacePart.Plus };
            for (int i = 0; i < at.Length; i++)
            {
                if (!Dragging && CanClose(i)) { var c = Cross(i); c.Inflate(4 * k, 4 * k); if (p.Y > at[i].Bottom && c.Contains(p)) return new SpaceHit { Part = SpacePart.Close, N = i }; }
                if (!Dragging && Moving < 0 && Spaces.Ready) { var t = new Rect(at[i].X + 22 * k, at[i].Bottom + 3 * k, Math.Max(20 * k, at[i].Width - 44 * k), 22 * k); if (t.Contains(p)) return new SpaceHit { Part = SpacePart.Name, N = i }; }
                var a = at[i]; a.Height += 26 * k; a.Inflate(6 * k, 6 * k); if (a.Contains(p)) return new SpaceHit { Part = SpacePart.Desk, N = i };
            }
            return new SpaceHit();
        }

        void DrawTyped(DrawingContext dc, Rect a)
        {
            double wide = Math.Max(a.Width, 120 * k); var r = new Rect(a.X + (a.Width - wide) / 2, a.Bottom + 3 * k, wide, 22 * k); dc.DrawRoundedRectangle(Cover, Line(Theme.Accent.Dark, 1.5 * k), r, 5 * k, 5 * k);
            var t = new MacLine(Typed.Length == 0 ? " " : Typed, Theme.Font, 12 * k, FontWeights.Normal, Theme.Text.Dark, wide - 16 * k, scale: k); double w = Typed.Length == 0 ? 0 : t.Width, x = Math.Round(r.X + (wide - w) / 2);
            if (Fresh && w > 0) dc.DrawRectangle(Theme.Selection.Dark, null, new Rect(x - 1, r.Y + 3 * k, w + 2, r.Height - 6 * k)); t.Draw(dc, new Point(x, Math.Round(a.Bottom + 6 * k)));
            if (!Fresh) dc.DrawLine(Line(Brushes.White, 1.2 * k), new Point(x + w + 1.5 * k, r.Y + 4 * k), new Point(x + w + 1.5 * k, r.Bottom - 4 * k));
        }
        static readonly Brush Band = Theme.Frozen(0x4D, 0, 0, 0), Off = Theme.Hover.Dark, On = Theme.Pressed.Dark, Cover = Theme.Frozen(0xFF, 0x30, 0x30, 0x34);
        static Pen Line(Brush b, double w, bool round = false) { var p = new Pen(b, w); if (round) p.StartLineCap = p.EndLineCap = PenLineCap.Round; p.Freeze(); return p; }
        public void Draw(DrawingContext dc)
        {
            var b = stage.Monitor.Bounds; dc.DrawRectangle(Band, null, new Rect(0, 0, b.Width, Math.Round(top + Height * k)));
            for (int i = 0; i < at.Length; i++)
            {
                bool over = Over.Part != SpacePart.None && Over.Part != SpacePart.Plus && Over.N == i, now = Ids[i] == Now; var a = at[i]; double w = (now || (over && Dragging) ? 3 : 1.5) * k;
                var r = a; r.Inflate(w / 2 + (now ? 1.5 * k : 0), w / 2 + (now ? 1.5 * k : 0)); dc.DrawRectangle(Cover, null, a);
                dc.DrawRoundedRectangle(null, Line(over && Dragging ? Theme.Accent.Dark : now ? Brushes.White : over ? Theme.SubText.Dark : Theme.Rim.Dark, w), r, 4 * k, 4 * k);
                if (Moving >= 0) over = i == Moving;
                if (i == Naming) { DrawTyped(dc, a); continue; }
                if (over && Over.Part == SpacePart.Name && Moving < 0) dc.DrawRoundedRectangle(Off, null, new Rect(a.X + 22 * k, a.Bottom + 4 * k, Math.Max(20 * k, a.Width - 44 * k), 20 * k), 5 * k, 5 * k); // it can be typed over
                var t = new MacLine(names[i].Replace('\n', ' ').Replace('\r', ' '), Theme.Font, 12 * k, now ? FontWeights.SemiBold : FontWeights.Normal, now || over ? Theme.Text.Dark : Theme.SubText.Dark, Math.Max(20 * k, a.Width - 44 * k), scale: k);
                t.Draw(dc, new Point(Math.Round(a.X + (a.Width - t.Width) / 2), Math.Round(a.Bottom + 6 * k)));
                if (!over || Dragging || Moving >= 0 || !CanClose(i)) continue;
                var c = Cross(i); var m = new Point(c.X + c.Width / 2, c.Y + c.Height / 2); dc.DrawEllipse(Over.Part == SpacePart.Close ? On : Off, null, m, c.Width / 2, c.Height / 2); var x = Line(Brushes.White, 1.5 * k, true); double d = 3.2 * k;
                dc.DrawLine(x, new Point(m.X - d, m.Y - d), new Point(m.X + d, m.Y + d)); dc.DrawLine(x, new Point(m.X - d, m.Y + d), new Point(m.X + d, m.Y - d));
            }
            if (Moving >= 0 && Slot != Moving && Slot != Moving + 1 && at.Length > 0) { double gap = at.Length > 1 ? at[1].X - at[0].Right : 0, x = Slot < at.Length ? at[Slot].X - gap / 2 : at[at.Length - 1].Right + gap / 2; dc.DrawLine(Line(Theme.Accent.Dark, 4 * k, true), new Point(x, at[0].Y), new Point(x, at[0].Bottom)); }
            { bool over = Over.Part == SpacePart.Plus; dc.DrawRoundedRectangle(over ? Dragging ? Theme.Selection.Dark : On : Off, null, plus, Theme.CardRadius * k, Theme.CardRadius * k); var x = Line(Brushes.White, 2 * k, true); var m = new Point(plus.X + plus.Width / 2, plus.Y + plus.Height / 2); double d = 9 * k; dc.DrawLine(x, new Point(m.X - d, m.Y), new Point(m.X + d, m.Y)); dc.DrawLine(x, new Point(m.X, m.Y - d), new Point(m.X, m.Y + d)); }
        }
    }
}
