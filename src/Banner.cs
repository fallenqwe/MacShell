// A toast of Windows drawn as a banner of macOS. The toast itself stays alive, off the screen, and does the work: a click on the
// banner or on one of its buttons is passed on to it, so the program opens exactly what it wants to open. ToastReader reads and
// presses it through UI Automation, the interface for screen readers. What a banner cannot show (a reply field, a progress bar, a
// call, an alarm) comes up as the toast of Windows in the same corner. Windows can have several toasts up at once: a reminder that
// waits for an answer stays, and every message comes above it. Each of them has a card of its own, BannerStack keeps them.
// The text is private: it stays in the memory of this process, never in the log.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    class Toast { public readonly DateTime Came = DateTime.Now; public ImageSource Picture; public Action Click, Verb; /* its button */ public int Stay; public Func<Toast, bool> Again; /* before it is shown a second time: false when it makes no sense any more */ /* these only for a card of our own, see BannerWindow.Own; Stay: ms, 0 is the usual time. A card with a time of its own gives way to no other */ public int Number; public bool Hard, Lasting; /* it stays until it is answered */ public string Key, View; /* View: its place in the window of Windows, Key: with the text */ public string Sender = "", Title = "", Body = "", Attribution = ""; public List<string> Buttons = new List<string>(); public bool Reply, Field; /* Field: the toast of Windows can take the text itself */ }

    // On its own thread: the program that shows toasts can be slow to answer.
    class ToastReader
    {
        public Action<List<Toast>> Found; public Action Gone;       // called on the reader's thread; Found: all that are up now, whenever something has changed
        class Held { public Toast Toast; public AutomationElement View, Dismiss, Edit, Go; public int Fields; public List<AutomationElement> Verbs = new List<AutomationElement>(); }
        int since; volatile bool busy, pressing; public bool Stuck { get { return busy && unchecked(Environment.TickCount - since) > (pressing ? 4000 : 1500); } } // Windows does not answer; a press may take UI Automation two seconds, although it has long worked
        internal static double LastMs; internal static string LastWhy; // for the tests
        readonly AutoResetEvent wake = new AutoResetEvent(false); readonly ConcurrentQueue<Action> jobs = new ConcurrentQueue<Action>(); readonly CacheRequest what; readonly Thread thread; volatile bool ended; long host;
        bool watching, given, again; string key, odd_; int tries; List<Held> held = new List<Held>(); // again: one of them is still being built; odd_: why Windows has to show it, without any text of it

        public ToastReader()
        {
            what = new CacheRequest { TreeScope = TreeScope.Subtree, TreeFilter = Automation.RawViewCondition }; foreach (var p in new[] { AutomationElement.NameProperty, AutomationElement.AutomationIdProperty, AutomationElement.ClassNameProperty, AutomationElement.ControlTypeProperty, AutomationElement.ProcessIdProperty, AutomationElement.BoundingRectangleProperty, AutomationElement.IsOffscreenProperty, AutomationElement.RuntimeIdProperty }) what.Add(p);
            thread = new Thread(Run) { IsBackground = true, Name = "ToastReader" }; thread.SetApartmentState(ApartmentState.MTA); thread.Start();
        }
        // There may be a toast in this window.
        public void Look(IntPtr h) { lock (wake) { if (ended) return; Interlocked.Exchange(ref host, h.ToInt64()); wake.Set(); } }
        void Post(Action job) { lock (wake) { if (ended) return; jobs.Enqueue(job); wake.Set(); } }
        public void Stop() { lock (wake) { if (ended) return; ended = true; wake.Set(); } thread.Join(500); }
        // done(false): it could not be pressed any more. index: -1 the toast itself, -2 its cross.
        public void Press(int index, string wanted, Action<bool> done)
        {
            Post(delegate
            {
                bool ok = false; try { var x = held.FirstOrDefault(i => i.Toast.Key == wanted); var e = x == null || x.View.Current.Name != x.View.Cached.Name ? null : index == -1 ? x.View : index == -2 ? x.Dismiss : index < x.Verbs.Count ? x.Verbs[index] : null; if (e != null) { if (index != -2 && e.Cached.ProcessId > 0) DockNative.AllowSetForegroundWindow(e.Cached.ProcessId); ((InvokePattern)e.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); ok = true; } }
                catch (Exception e) { NotesSystem.Fail("press", e); } done(ok);
            });
        }
        // ---- a reply through the toast itself, for programs that take no presses from outside (NoteActs.cs). Windows gives the keyboard to
        // the field of the toast, off the screen, and to nothing else as long as it is up; so it is typed in there, and the card shows what it says.
        // Windows closes a toast in which nothing was typed for five seconds: until then the same text is put in once more.
        public class Typed { public string Text = ""; public int At, Length; /* the caret, or what is marked */ public bool Keys; /* the keyboard is there */ }
        const int Idle = 3000; string talk; Action<Typed> heard; Typed said; int stirred;
        static bool Same(Typed a, Typed b) { return a != null && a.Text == b.Text && a.At == b.At && a.Length == b.Length && a.Keys == b.Keys; }
        public IntPtr Host { get { return new IntPtr(Interlocked.Read(ref host)); } }
        // heard: on the reader's thread; null: the toast has gone.
        public void Type(string wanted, Action<Typed> heard)
        {
            Post(delegate
            {
                if (talk != null && talk != wanted && this.heard != null) this.heard(null);
                talk = wanted; this.heard = heard; said = null; deaf = 0; stirred = Environment.TickCount;
                try { var x = Talk(); if (x != null) x.Edit.SetFocus(); } catch (Exception e) { NotesSystem.Fail("type", e); }
            });
        }
        public void Hush(string wanted) { Post(delegate { if (talk == wanted) { talk = null; heard = null; said = null; } }); }
        // Windows can replace a message in the same view between two reads, even while an answer is being typed.
        Held Talk()
        {
            var x = held.FirstOrDefault(i => i.Toast.Key == talk && i.Toast.Field);
            return x != null && x.View.Current.Name == x.View.Cached.Name ? x : null;
        }
        public void Send(string wanted, Action<bool> done)
        {
            Post(delegate
            {
                bool ok = false; try { Thread.Sleep(40); /* the last letters are still on their way */ var x = talk == wanted ? Talk() : null; if (x != null && ((ValuePattern)x.Edit.GetCurrentPattern(ValuePattern.Pattern)).Current.Value.Trim().Length > 0 && x.View.Current.Name == x.View.Cached.Name) { if (x.Go.Cached.ProcessId > 0) DockNative.AllowSetForegroundWindow(x.Go.Cached.ProcessId); ((InvokePattern)x.Go.GetCurrentPattern(InvokePattern.Pattern)).Invoke(); ok = true; talk = null; heard = null; said = null; } }
                catch (Exception e) { NotesSystem.Fail("send", e); } done(ok);
            });
        }
        static TextPatternRange Before(TextPattern p, TextPatternRange to) { var r = p.DocumentRange.Clone(); r.MoveEndpointByRange(TextPatternRangeEndpoint.End, to, TextPatternRangeEndpoint.Start); return r; }
        void Listen()
        {
            if (talk == null || heard == null) return; var x = Talk(); if (x == null) { var h = heard; talk = null; heard = null; said = null; h(null); return; }
            var v = (ValuePattern)x.Edit.GetCurrentPattern(ValuePattern.Pattern); var n = new Typed { Text = v.Current.Value, Keys = Native.GetForegroundWindow() == Host }; object o; TextPattern p = x.Edit.TryGetCurrentPattern(TextPattern.Pattern, out o) ? (TextPattern)o : null; TextPatternRange mark = null;
            if (p != null) { var s = p.GetSelection(); if (s.Length > 0) { mark = s[0]; n.At = Before(p, mark).GetText(-1).Length; n.Length = mark.GetText(-1).Length; } } if (mark == null) n.At = n.Text.Length;
            if (said == null || said.Text != n.Text || said.Keys != n.Keys) stirred = Environment.TickCount;
            else if (n.Keys && unchecked(Environment.TickCount - stirred) > Idle)
            {
                stirred = Environment.TickCount; v.SetValue(n.Text); // the caret jumps to the beginning
                if (p != null) { var r = p.DocumentRange.Clone(); r.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, n.At); r.MoveEndpointByRange(TextPatternRangeEndpoint.End, r, TextPatternRangeEndpoint.Start); if (n.Length > 0) r.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, n.Length); r.Select(); }
            }
            if (!Same(said, n)) { said = n; heard(n); }
        }
        void Run()
        {
            try { ReadLoop(); }
            finally
            {
                // A slow provider may outlive Stop. Only the reader can close the handle.
                lock (wake) { ended = true; wake.Dispose(); }
                top = null; held.Clear(); heard = null; said = null; talk = key = null;
                Action job; while (jobs.TryDequeue(out job)) { }
            }
        }
        void ReadLoop()
        {
            while (!ended)
            {
                wake.WaitOne(!watching ? Timeout.Infinite : !given || again || talk != null ? 40 : hard || unchecked(Environment.TickCount - changed) > Calm ? 1000 : 400); if (ended) return; since = Environment.TickCount; busy = true; Action job; pressing = true; while (!ended && jobs.TryDequeue(out job)) job(); if (ended) return; since = Environment.TickCount; pressing = false;
                try { Step(new IntPtr(Interlocked.Read(ref host))); } catch (Exception e) { if (watching && ++tries == 7) { NotesSystem.Fail("banner", e); Unread("error"); } } // a toast that is just closing also ends here
                try { Listen(); } catch (Exception e) { if (talk != null && ++deaf == 25) { NotesSystem.Fail("listen", e); var h = heard; talk = null; heard = null; said = null; if (h != null) h(null); } if (talk == null) deaf = 0; }
                busy = false;
            }
        }
        int deaf, changed; bool hard; const int Calm = 30000;
        void Give(List<Held> l, string all, string why) { changed = Environment.TickCount; bool was = hard; given = true; again = false; held = l; hard = l.Any(i => i.Toast.Hard); key = all; if (hard && (!was || why != LastWhy)) Log.Write("notes: Windows shows this one: " + why); LastWhy = why; if (Found != null) Found(l.Select(i => i.Toast).ToList()); }
        void Unread(string why) { Give(new List<Held> { new Held { Toast = new Toast { Hard = true, Key = "", View = "" } } }, "", why); }
        internal static bool Visible(IntPtr h) { RECT r; int c; return h != IntPtr.Zero && Native.IsWindowVisible(h) && Native.GetWindowRect(h, out r) && r.Height > 2 && r.Width > 2 && (DwmGetWindowAttribute(h, 14, out c, 4) != 0 || c == 0); }
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int a, out int v, int size);
        // Windows can append the stack slot to a priority reminder's automation ID.
        // Its content and actions still need to pass the same checks as an ordinary toast.
        internal static bool SupportsView(string id)
        {
            if (id == "NormalToastView") return true;
            const string priority = "PriorityToastView";
            if (id == null || !id.StartsWith(priority, StringComparison.Ordinal)) return false;
            for (int i = priority.Length; i < id.Length; i++)
                if (id[i] < '0' || id[i] > '9') return false;
            return true;
        }
        // Every AutomationElement.FromHandle leaves some 10 KB of Windows' UI Automation behind for good, and a toast can stay up for hours
        // while nobody is at the PC. So the window is asked for once, and only what is in it is read again.
        AutomationElement top; IntPtr topOf;
        AutomationElement Tree(IntPtr h)
        {
            if (top == null || topOf != h) { top = null; top = AutomationElement.FromHandle(h); topOf = h; }
            try { return top.GetUpdatedCache(what); } catch (Exception) { top = null; throw; }
        }
        void Step(IntPtr h)
        {
            if (!Visible(h)) { if (watching) { watching = given = hard = false; key = null; held = new List<Held>(); if (Gone != null) Gone(); } return; }
            if (!watching) { watching = true; given = again = hard = false; tries = 0; }
            var w = Stopwatch.StartNew(); var root = Tree(h);
            var views = new List<AutomationElement>(); Views(root, views, 0); if (views.Count == 0) { if (!given && ++tries == 9) Unread("nothing found"); return; } // it is still being built
            typing = talk == null && Native.GetForegroundWindow() == h; var l = new List<Held>(); string why = null; bool unready = false;
            foreach (var view in views) { string id = string.Join(".", view.GetRuntimeId()); l.Add(new Held { View = view, Toast = new Toast { View = id, Key = id + "\n" + view.Cached.Name, Lasting = view.Cached.AutomationId != "NormalToastView" } }); }
            string all = string.Join("\n\n", l.Select(i => i.Toast.Key)); if (given && all == key) { tries = 0; again = false; return; }
            foreach (var i in l)
            {
                var t = i.Toast; bool odd = !SupportsView(i.View.Cached.AutomationId); odd_ = odd ? "unknown view" : null;
                if (!odd) Take(i.View, i, ref odd); t.Field = i.Fields == 1 && i.Edit != null && i.Go != null;
                bool empty = t.Title.Length == 0 && t.Body.Length == 0; if (!odd && empty) { unready = true; odd_ = "no text"; }
                // A reminder can stay up indefinitely. Never strand its dismissal off screen.
                if (!odd && t.Lasting && i.Dismiss == null) { unready = odd = true; odd_ = "missing dismissal"; }
                t.Hard = odd || empty || t.Buttons.Count + (t.Reply ? 1 : 0) > 3; if (t.Hard && why == null) why = "special, " + (odd_ ?? (odd ? "a control" : t.Buttons.Count + " buttons, reply " + t.Reply));
            }
            if (unready && ++tries <= (odd_ == "no text" ? 20 : 8)) { again = true; return; } // one that comes right after another can take half a second to get its text
            tries = 0; LastMs = w.Elapsed.TotalMilliseconds; Give(l, all, why ?? "banner");
        }
        static void Views(AutomationElement e, List<AutomationElement> l, int depth) { foreach (AutomationElement c in e.CachedChildren) if (c.Cached.ClassName == "FlexibleToastView") l.Add(c); else if (depth < 4) Views(c, l, depth + 1); }
        bool typing; // the user is in the toast of Windows itself
        void Take(AutomationElement e, Held x, ref bool odd)
        {
            var t = x.Toast; foreach (AutomationElement c in e.CachedChildren)
            {
                var i = c.Cached; var type = i.ControlType; string name = (i.Name ?? "").Trim();
                if (type == ControlType.Button)
                {
                    if (i.AutomationId == "DismissButton") x.Dismiss = c; else if (i.AutomationId == "VerbButton") { t.Buttons.Add(name); x.Verbs.Add(c); } else if (i.AutomationId == "BuddyButton") { t.Reply = true; x.Go = c; } else if (i.AutomationId != "SettingsButton" && !i.IsOffscreen) { odd = true; odd_ = "a button"; }
                }
                // A field to answer in: the banner has a button for it, which brings up the toast. Where the toast is just now says nothing: it is often read before it has been moved out of sight.
                else if (type == ControlType.Edit || type == ControlType.ComboBox) { x.Fields++; if (type == ControlType.Edit) x.Edit = c; if (typing) { odd = true; odd_ = "typing"; } else t.Reply = true; }
                else if (type == ControlType.ProgressBar) { odd = true; odd_ = "progress"; }
                else if (type == ControlType.Text) { if (name.Length == 0) continue; if (i.AutomationId == "SenderName") t.Sender = name; else if (i.AutomationId == "Title") t.Title = name; else if (i.AutomationId == "AttributionText" || i.AutomationId == "Attribution") t.Attribution = name; else t.Body += (t.Body.Length > 0 ? "\n" : "") + name; }
                else if (type != ControlType.Image) Take(c, x, ref odd);
            }
        }
    }

    // Many notifications in a row: Windows shows them one after another, each for some seconds. "Скрыть все" lets the rest of the row
    // pass unseen; Windows still files them in the notification centre. The row ends with a pause, or after three minutes. UI thread.
    static class BannerRow
    {
        const int Pause = 5000, Longest = 180000; static int count, last, since, view; /* only a number made of the text */ static bool quiet, there; // there: a passing toast of Windows is still up, seen or not; the next one often takes its place without a gap. A reminder that stays for hours makes no row
        public static bool Many { get { return count > 1; } }
        public static bool Quiet { get { return quiet; } }
        // A card is about to come, what: its text as Windows has it; the same one can be asked for twice. False: it is hidden.
        public static bool Next(string what, bool showing, bool lasting = false)
        {
            int now = Environment.TickCount, hash = what.GetHashCode(); bool same = what != "" && hash == view; if (count == 0 || (!there && !showing && unchecked(now - last) > Pause) || (quiet && unchecked(now - since) > Longest)) { if (!same || quiet) { count = 0; quiet = false; } }
            if (!same || count == 0) count++; view = hash; last = now; if (what != "" && !lasting) there = true; return !quiet;
        }
        public static void Gone() { if (!there) return; there = false; last = Environment.TickCount; } // that of Windows
        public static void Hide() { quiet = true; since = last = Environment.TickCount; }
    }

    // The cards of the toasts that Windows has up, one for each. UI thread.
    class BannerStack : IDisposable
    {
        readonly NotesToasts toasts; readonly List<BannerWindow> cards = new List<BannerWindow>(); List<Toast> now = new List<Toast>();
        readonly HashSet<string> closed = new HashSet<string>(), held = new HashSet<string>(); // put away by the user, but Windows still has them; held: only for half a minute, a reminder must not vanish for good
        readonly DispatcherTimer hold = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        readonly Func<Toast, bool> listed;
        public BannerStack(NotesToasts toasts, Func<Toast, bool> listed = null) { this.toasts = toasts; this.listed = listed; hold.Tick += delegate { Return(); }; }
        // An open calendar does not mean that the list is readable, or that it has caught up with this particular message.
        bool Listed(Toast t) { return !t.Lasting && listed != null && listed(t); }
        // Silenced in the notification centre. Something that waits for an answer comes all the same: it could be a call.
        static bool Muted(Toast t) { return !t.Lasting && NotesMuted.Named(t.Sender); }
        public void Hush() { foreach (var t in now.Where(Listed)) { closed.Add(t.Key); held.Remove(t.Key); toasts.Claim(t); } foreach (var c in cards) c.Listed(Listed); }
        public void Show(List<Toast> l)
        {
            foreach (var t in l.Where(t => Listed(t) || Muted(t) || cards.Any(c => c.Answering == t.Key))) closed.Add(t.Key);
            now = l; var keys = l.Select(t => t.Key).ToList(); closed.IntersectWith(keys); held.IntersectWith(keys); if (l.All(t => t.Lasting)) BannerRow.Gone();
            foreach (var c in cards) if (c.IsOpen && !l.Any(t => t.View == c.View)) c.Gone();
            foreach (var t in l.OrderByDescending(t => t.Lasting)) if (closed.Contains(t.Key)) toasts.Claim(t); else Card(t, false);
        }
        void Card(Toast t, bool anyway)
        {
            var c = cards.FirstOrDefault(i => i.IsOpen && i.View == t.View && i.Answering == null); if (c != null && !anyway && c.Renew(t)) return;
            if (c != null && c.Light != Theme.Light) { c.Out(); c = null; }
            if (c == null) { Themed(); c = cards.FirstOrDefault(i => i.Idle); } if (c == null) cards.Add(c = new BannerWindow(toasts, this)); c.Show(t, anyway);
        }
        public void Closed(Toast t) { if (t.Lasting) Hold(t); else closed.Add(t.Key); }
        public void Hold(Toast t) { closed.Add(t.Key); held.Add(t.Key); if (!hold.IsEnabled) hold.Start(); }
        void Return() { hold.Stop(); var l = now.Where(t => held.Contains(t.Key)).ToList(); held.Clear(); foreach (var t in l) { closed.Remove(t.Key); try { Card(t, true); } catch (Exception e) { NotesSystem.Fail("banner again", e); toasts.Native(t); } } }
        public void Gone() { now = new List<Toast>(); closed.Clear(); held.Clear(); hold.Stop(); BannerRow.Gone(); foreach (var c in cards) c.Gone(); }
        public void Out() { closed.Clear(); held.Clear(); hold.Stop(); foreach (var c in cards) if (c.Answering == null) c.Out(); } // Windows shows them all
        public void Place() { foreach (var c in cards) if (c.IsOpen) c.Place(); }
        public void Forget() { foreach (var c in cards) c.Forget(); }
        public void Themed() { foreach (var c in cards.Where(i => i.Idle && i.Light != Theme.Light).ToList()) { cards.Remove(c); c.Dispose(); } }
        public void Dispose() { hold.Stop(); foreach (var c in cards) try { c.Dispose(); } catch (Exception e) { NotesSystem.Fail("banner stop", e); } cards.Clear(); }
    }

    // SpotPlate (blur, clicks go through) and above it a WPF window, as in the notification centre. Never takes the focus.
    class BannerWindow : IDisposable
    {
        const double Wide = 356, Gap = 10, Pad = 40, Radius = Theme.PanelRadius, Travel = Wide + Gap, Low = 28; const int InMs = Theme.SlideIn, OutMs = Theme.SlideOut; // Low: room for the shadow below
        internal readonly bool Light = Theme.Light;
        readonly NotesToasts toasts; readonly ToastReader reader; readonly Window win; readonly IntPtr hwnd; readonly SpotPlate plate; readonly DockGlass glass; readonly SpotShadow shadow; readonly Border panel; readonly ScaleTransform zoom = new ScaleTransform(1, 1); readonly TranslateTransform slide = new TranslateTransform(Travel, 0); readonly Grid root;
        readonly DockWorker worker = new DockWorker(); readonly Dispatcher ui = Dispatcher.CurrentDispatcher; readonly DispatcherTimer leave; readonly Dictionary<string, KeyValuePair<string, ImageSource>> icons = new Dictionary<string, KeyValuePair<string, ImageSource>>(); // by the name of the sender: its program and picture
        Toast now; string app; Border place; FrameworkElement cross; bool gone, open, hidden, disposed; double shift = Travel, from, to, high; int frames, avoid; readonly Stopwatch run = new Stopwatch(); MonitorInfo mon;
        internal static double LastOpen; readonly Stopwatch opening = new Stopwatch(); // for the tests
        internal IntPtr Handle { get { return hwnd; } } internal bool IsOpen { get { return open; } } internal bool Idle { get { return !open && now == null && later == null; } } internal string View { get { return now == null ? null : now.View; } }

        // A card of our own, not a toast of Windows (toasts: null): Telegram.cs shows one for a new message; only one of them at a time, lower.
        // all: every card there is, they share the corner. down: how far below the first place this one stands.
        bool Own { get { return toasts == null; } } static BannerWindow lower; static readonly List<BannerWindow> all = new List<BannerWindow>(); readonly BannerStack stack; double down; const int StayMs = 5000;
        bool Claim(Toast t) { return Own || toasts.Claim(t); }
        internal static bool CardVisible { get { return lower != null && lower.open; } }
        public BannerWindow(NotesToasts toasts, BannerStack stack = null)
        {
            this.toasts = toasts; this.stack = stack; if (!Own) reader = toasts.Reader; plate = new SpotPlate(); glass = DockGlass.Create(plate.Handle);
            panel = new Border { Width = Wide, CornerRadius = new CornerRadius(Radius), Background = glass != null ? Theme.Glass : Theme.Solid, BorderBrush = Theme.Rim, BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Top };
            shadow = new SpotShadow(Radius) { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left };
            root = new Grid { Margin = new Thickness(Pad, Gap, Gap, Low), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, RenderTransform = slide }; root.Children.Add(shadow); root.Children.Add(panel);
            var x = MenuBarModule.Glyph("\uE711", 8.5); x.HorizontalAlignment = HorizontalAlignment.Center; var b = new MenuBarModule.FlatButton(x, new Thickness(0), 10) { Width = 20, Height = 20, NormalBrush = Theme.Dismiss, HoverBrush = Theme.DismissHover, Outline = Theme.Stroke, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-7, -7, 0, 0), Opacity = 0 };
            AutomationProperties.SetName(b, "Убрать"); b.Click += delegate
            {
                var t = now;
                if (!Own && !gone && t != null) reader.Press(-2, t.Key, ok => { if (!ok) toasts.Native(t); });
                Away();
            };
            cross = b; root.Children.Add(b);
            root.MouseEnter += delegate { cross.Opacity = 1; leave.Stop(); }; root.MouseLeave += delegate { cross.Opacity = 0; if (gone) Wait(700); };
            var outer = new Grid { LayoutTransform = zoom, ClipToBounds = true }; outer.Children.Add(root);
            win = new Window { Title = "Уведомление MacShell", WindowStyle = WindowStyle.None, AllowsTransparency = true, Background = Brushes.Transparent, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, ShowActivated = false, Topmost = true, Content = outer, UseLayoutRounding = true, SnapsToDevicePixels = true, Width = 10, Height = 10, Left = -32000, Top = -32000 };
            TextOptions.SetTextRenderingMode(win, TextRenderingMode.Grayscale); hwnd = new WindowInteropHelper(win).EnsureHandle(); Native.MakeOverlay(hwnd, false);
            int on = 1; foreach (var h in new[] { hwnd, plate.Handle }) { Native.DwmSetWindowAttribute(h, 3, ref on, 4); Native.DwmSetWindowAttribute(h, 12, ref on, 4); } // no transitions; stays during "peek at desktop"
            HwndSource.FromHwnd(hwnd).CompositionTarget.RenderMode = RenderMode.SoftwareOnly;
            HwndSource.FromHwnd(hwnd).AddHook(delegate (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) { if (msg == 0x21 && !NotesFocus.Held(hwnd)) { handled = true; return new IntPtr(3); } if (msg == 0x10 && !disposed) { handled = true; Away(); } return IntPtr.Zero; }); // WM_MOUSEACTIVATE: MA_NOACTIVATE; WM_CLOSE
            leave = new DispatcherTimer(); leave.Tick += delegate { leave.Stop(); if (gone && !root.IsMouseOver) Out(); };
            late = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; late.Tick += delegate { late.Stop(); Reveal(); }; all.Add(this); // when no picture is asked for
        }
        readonly DispatcherTimer late; int shownAt; StackPanel actions;

        // anyway: also when the row it came in was hidden.
        public void Show(Toast t, bool anyway = false)
        {
            if (Own && NotesModule.IsOpen) { later = t; return; } opening.Restart(); if (MonitorInfo.All().All(i => !i.Primary)) { if (!Own) toasts.Native(t); return; }
            if (!anyway && !BannerRow.Next(t.Key, open && !gone, t.Lasting)) { Claim(t); if (!Own) stack.Hold(t); return; } // it stays out of sight until Windows puts it away
            if (Own && t.Stay == 0 && lower != this)
            {
                // A time-sensitive Telegram notification can supersede a release reminder.
                if (lower != null && lower.open) lower.Out();
                lower = this;
            }
            if (open && !hidden && !Claim(t)) return; now = t; gone = false; leave.Stop(); app = null; panel.Child = Content(t); shownAt = Environment.TickCount; Place(); Match(t); if (!Own) Icon(t); else { Put(t.Picture); if (!hidden) Linger(); }
        }
        // The same toast in a new list: only another one beside it has come or gone. False: it is not the same.
        // Cards of our own are in no list. A message was seen, but what comes while the notification centre is open waits until it is closed,
        // and so does a reminder.
        Toast later;
        public static void Hush(bool on)
        {
            foreach (var c in all.Where(i => i.Own).ToList())
                if (on) { if (c.open && c.now != null && c.now.Stay > 0) c.later = c.now; c.Out(); }
                else if (c.later != null) { var t = c.later; c.later = null; if (t.Again == null || t.Again(t)) c.Show(t, true); }
        }
        // It has been put into the list of the notification centre.
        public void Listed(Func<Toast, bool> listed) { if (open && now != null && writing == null && listed(now)) Out(); }
        public bool Renew(Toast t) { if (!open || gone || now == null || now.Key != t.Key) return false; now.Number = t.Number; if (!hidden) Claim(now); return true; }
        // Put away by the user.
        void Away() { if (!Own && !gone && now != null) stack.Closed(now); Out(); }
        void Linger() { gone = true; if (!root.IsMouseOver) Wait(now.Stay > 0 ? now.Stay : StayMs); }
        // The first free place from the top for a card of this height, among cards at (down, high). No room: over the others, at the bottom.
        internal static double Free(IEnumerable<KeyValuePair<double, double>> others, double high, double room)
        {
            double at = 0; foreach (var o in others.OrderBy(i => i.Key)) if (at + high + Gap <= o.Key) break; else at = Math.Max(at, o.Key + o.Value + Gap);
            return Math.Max(0, Math.Min(at, room - high));
        }
        // Also when the notification centre opens beside it, or the monitors change. A card stays where it is while others come and go; pushed: one above it has grown.
        public void Place(bool pushed = false)
        {
            var m = MonitorInfo.All().FirstOrDefault(i => i.Primary); if (m == null) return; bool again = open; mon = m; avoid = Own ? NotesModule.Beside : toasts.Beside; double k = m.Scale; var others = all.Where(c => c != this && c.open).ToList();
            root.Margin = new Thickness(Pad, Gap, avoid > 0 ? 0 : Gap, Low); panel.Measure(new Size(Wide, 600)); high = Math.Ceiling(panel.DesiredSize.Height); panel.Height = double.NaN; shadow.Fit(Wide, high);
            if (!again) lift = others.Count > 0 ? others[0].lift : Lift(m, high);
            if (!again || pushed) down = Free(others.Select(c => new KeyValuePair<double, double>(c.down, c.high)), high, (m.Inner.Bottom - m.Inner.Top - lift) / k - 2 * Gap);
            int right = m.Inner.Right - (avoid > 0 ? avoid : 0), w = (int)Math.Round((Wide + Pad + (avoid > 0 ? 0 : Gap)) * k), h = (int)Math.Round((high + Gap + Low) * k), x = right - (int)Math.Round((Wide + (avoid > 0 ? 0 : Gap)) * k), top = m.Inner.Top + lift + (int)Math.Round(down * k), y = top + (int)Math.Round(Gap * k); open = true;
            if (!again) { hidden = true; frames = 0; run.Reset(); MissionStage.Cloak(hwnd, true); MissionStage.Cloak(plate.Handle, true); }
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, right - w, top, w, h, Native.SWP_NOACTIVATE); double unit = k / HwndSource.FromHwnd(hwnd).CompositionTarget.TransformToDevice.M11; zoom.ScaleX = zoom.ScaleY = unit; // WPF may already count in the pixels of that monitor
            Native.SetWindowPos(plate.Handle, IntPtr.Zero, x, y, right - x, (int)Math.Round(high * k), Native.SWP_NOACTIVATE | Native.SWP_NOZORDER); Shift(again ? shift : Travel); win.Show(); win.UpdateLayout();
            Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE); Native.SetWindowPos(plate.Handle, hwnd, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
            if (!pushed) foreach (var c in others.OrderBy(c => c.down)) if (c.down >= down && c.down < down + high + Gap) c.Place(true);
            if (again && !hidden) Go(0); else { CompositionTarget.Rendering -= Frame; CompositionTarget.Rendering += Frame; late.Stop(); late.Start(); }
        }
        // The buttons of the window underneath (minimise, maximise, close) stay free: the card comes below them. In pixels, 0 when none is in the way.
        int lift; static readonly uint Me = (uint)Process.GetCurrentProcess().Id;
        static int Lift(MonitorInfo m, double high)
        {
            double k = m.Scale; int right = m.Inner.Right - NotesModule.Beside, left = right - (int)((Wide + Gap) * k), top = m.Inner.Top + (int)(Gap * k), tall = (int)(high * k); var before = new List<RECT>(); var buttons = new List<RECT>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!Native.IsWindowVisible(h) || Native.IsIconic(h) || Shell.Cloaked(h)) return true; uint pid; Native.GetWindowThreadProcessId(h, out pid); if (pid == Me) return true;
                long style = Native.GetWindowLongPtr(h, -16).ToInt64(), ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64(); if ((style & 0x80000) == 0 || (ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE)) != 0) return true; // WS_SYSMENU
                RECT r; if (Rect(h, 9, out r, 16) != 0 && !Native.GetWindowRect(h, out r)) return true; int bl = r.Right - (int)(150 * k), bb = r.Top + (int)(44 * k); // the frame as it is seen
                if (bl < right && r.Right > left && bb > top && !before.Any(o => o.Left <= bl && o.Right >= r.Right && o.Top <= r.Top && o.Bottom >= bb)) buttons.Add(new RECT { Top = r.Top, Bottom = bb });
                before.Add(r); return true;
            }, IntPtr.Zero);
            int at = top; for (int n = 0; n < 4; n++) { var hit = buttons.Where(b => b.Top < at + tall && b.Bottom > at).ToList(); if (hit.Count == 0) break; at = hit.Max(b => b.Bottom) + (int)(Gap * k); } // in its new place it may meet the buttons of another window
            int by = at - top; return by > 260 * k ? 0 : by;
        }
        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int Rect(IntPtr h, int a, out RECT r, int size);
        // The toast of Windows has gone, and its buttons with it. Under the mouse the banner waits, and it stays long enough to be read.
        public void Gone()
        {
            if (!open || gone) return; gone = true; if (writing != null) { if (there && !writing.Sending) writing.Over(); return; } if (actions != null) actions.IsEnabled = false; int left = 3000 - unchecked(Environment.TickCount - shownAt); if (left > 0) Wait(left); else if (!root.IsMouseOver) Out();
        }
        void Wait(int ms) { leave.Stop(); if (writing != null) return; leave.Interval = TimeSpan.FromMilliseconds(ms); leave.Start(); }
        public void Out() { if (!open) return; open = false; writing = null; Unhand(); NotesFocus.Give(hwnd); leave.Stop(); late.Stop(); if (hidden) { CompositionTarget.Rendering -= Frame; Vanish(); } else Go(Travel); }
        void Frame(object s, EventArgs e)
        {
            if (hidden) { if (++frames >= 2) Reveal(); return; }
            double t = Math.Min(1, run.Elapsed.TotalMilliseconds / (to == 0 ? InMs : OutMs)), q = to == 0 ? Theme.EaseOut(t) : t * t; Shift(from + (to - from) * q); if (t < 1) return;
            CompositionTarget.Rendering -= Frame; run.Reset(); if (to != 0) Vanish();
        }
        void Reveal()
        {
            if (!open || !hidden || now == null) return; late.Stop(); if (!Claim(now)) { Out(); return; } // Windows shows it already
            hidden = false; shownAt = Environment.TickCount; MissionStage.Cloak(plate.Handle, false); MissionStage.Cloak(hwnd, false); LastOpen = opening.Elapsed.TotalMilliseconds; Go(0); if (Own) Linger();
        }
        void Go(double target) { from = shift; to = target; run.Restart(); CompositionTarget.Rendering -= Frame; CompositionTarget.Rendering += Frame; }
        void Shift(double x) { shift = x; slide.X = x; double k = mon.Scale; if (glass != null) glass.Shape(x * k, (x + Wide) * k, Math.Round(high * k), Radius * k); }
        void Vanish() { win.Hide(); Native.ShowWindow(plate.Handle, Native.SW_HIDE); panel.Child = null; now = null; note = null; place = null; actions = null; shift = Travel; cross.Opacity = 0; } // the text goes with it
        public void Dispose() { if (disposed) return; disposed = true; writing = null; Unhand(); NotesFocus.Give(hwnd); all.Remove(this); if (lower == this) lower = null; leave.Stop(); late.Stop(); open = false; CompositionTarget.Rendering -= Frame; worker.Stop(); panel.Child = null; now = later = null; note = null; actions = null; place = null; if (glass != null) glass.Dispose(); plate.DestroyHandle(); win.Close(); }

        // ---- a reply in the card. The program gets it directly (NoteActs.cs), the toast of Windows is only put away afterwards.
        ReplyBox writing; Note note; // note: this toast in the list of Windows
        internal string Answering { get { return writing == null || !open || now == null ? null : now.Key; } }
        List<UIElement> Field(ReplyBox b)
        {
            leave.Stop(); writing = b; b.Margin = new Thickness(13, 0, 13, 13); var row = actions.Children.OfType<UIElement>().ToList(); actions.Children.Clear(); actions.Children.Add(b);
            double was = 0; b.SizeChanged += delegate { if (writing == b && Math.Abs(b.ActualHeight - was) > 0.5) { was = b.ActualHeight; Place(); } }; return row;
        }
        void Write()
        {
            var t = now; var n = note; if (t == null || writing != null || actions == null) return; var b = new ReplyBox(n.Acts.Hint, t.Sender) { Grab = delegate { NotesFocus.Take(hwnd); } }; var row = Field(b);
            b.Cancel = delegate { if (writing != b) return; writing = null; NotesFocus.Give(hwnd); if (gone) { Out(); return; } actions.Children.Clear(); foreach (var r in row) actions.Children.Add(r); Place(); };
            b.Send = s => b.Deliver(n, s, () => writing == b, delegate { ReplyBox.Away(NotesModule.Source, n); if (!gone) reader.Press(-2, t.Key, ok => { }); stack.Closed(t); Out(); });
            Place(); NotesFocus.Take(hwnd); b.Begin();
        }
        // The same card for a program that takes no presses: the toast of Windows has the keyboard, ToastReader.Type.
        bool there; IntPtr before; NoteKeys keys;
        void WriteThere()
        {
            var t = now; if (t == null || gone || writing != null || actions == null) return; var b = new ReplyBox("", t.Sender, true); Field(b); there = true; before = Shell.Behind; keys = new NoteKeys(reader.Host, b);
            Action<ToastReader.Typed> heard = s => ui.BeginInvoke(new Action(delegate { if (writing != b || disposed) return; if (s != null) b.Mirror(s); else { gone = true; Unhand(!all.Any(c => c != this && c.there)); if (!b.Sending) b.Over(); } }));
            b.Grab = delegate { if (!gone) reader.Type(t.Key, heard); };
            b.Cancel = delegate { if (writing != b) return; if (!gone) reader.Press(-2, t.Key, ok => { }); Away(); };
            b.Send = s => reader.Send(t.Key, ok => ui.BeginInvoke(new Action(delegate { if (writing != b || disposed) return; if (ok) { stack.Closed(t); Out(); } else if (gone) b.Over(); else if (b.Box.Text.Trim().Length == 0) b.Busy(false); /* Enter in an empty field */ else b.Failed("Не отправилось. Откройте программу и ответьте в ней."); })));
            Place(); reader.Type(t.Key, heard);
        }
        void Unhand(bool restore = true) { if (!there) return; there = false; keys.Dispose(); keys = null; reader.Hush(now.Key); if (restore) NotesFocus.Back(reader.Host, before); }
        static string Flat(string s) { return string.Join(" ", (s ?? "").Split(new[] { ' ', '\n', '\r', '\t', '\u00A0' }, StringSplitOptions.RemoveEmptyEntries)); }
        // Which one in the list this toast is: by the program, the whole text and the time. Two alike, for example with hidden texts, could be from two chats: none then.
        internal static Note Find(Toast t, List<Note> l)
        {
            string title = Flat(t.Title), body = Flat(t.Body);
            if (title.Length == 0 || string.IsNullOrWhiteSpace(t.Sender)) return null;
            var all = l.Where(n => string.Equals(n.Name, t.Sender, StringComparison.CurrentCultureIgnoreCase) && Flat(n.Title) == title && Flat(n.Body) == body && n.Time > t.Came.AddSeconds(-15)).Take(2).ToList();
            return all.Count == 1 && all[0].Time <= t.Came.AddSeconds(15) ? all[0] : null;
        }
        void Match(Toast t)
        {
            note = null; if (Own || !t.Reply) return; int tries = 0; Action look = null; look = delegate
            {
                Note n = null; try { n = Find(t, NotesModule.Source.Read(null).List); } catch (Exception e) { NotesSystem.Fail("banner note", e); }
                if ((n == null || n.Acts == null) && ++tries < 4) { Thread.Sleep(250); if (now == t) look(); return; } ui.BeginInvoke(new Action(delegate { if (!disposed && now == t) note = n; }));
            };
            worker.Post(look);
        }

        FrameworkElement Content(Toast t)
        {
            string first = t.Title.Length > 0 ? t.Title : t.Sender; var when = MenuBarModule.Label("сейчас", Theme.CaptionSize); when.Foreground = Theme.SubText; when.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(when, Dock.Right);
            var title = MenuBarModule.Label(first, 13, FontWeights.SemiBold); title.TextTrimming = TextTrimming.CharacterEllipsis; var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { new DockPanel { Children = { when, title } } } };
            string body = t.Body + (t.Attribution.Length == 0 ? "" : (t.Body.Length == 0 ? "" : "\n") + t.Attribution);
            if (body.Length > 0) { var b = MenuBarModule.Label(body, 12.5); b.TextWrapping = TextWrapping.Wrap; b.LineHeight = 16; b.MaxHeight = 64; b.ClipToBounds = true; b.Margin = new Thickness(0, 2, 0, 0); b.HorizontalAlignment = HorizontalAlignment.Left; text.Children.Add(b); }
            place = new Border { Width = 38, Height = 38, Margin = new Thickness(0, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(place, Dock.Left);
            var card = new MenuBarModule.FlatButton(new DockPanel { Children = { place, text } }, new Thickness(13, 12, 14, 12), Radius) { HoverBrush = Brushes.Transparent, MinHeight = 64, HorizontalContentAlignment = HorizontalAlignment.Stretch }; AutomationProperties.SetName(card, t.Sender + ": " + first); card.Click += delegate { Open(-1); };
            actions = null; var all = new StackPanel { Children = { card } }; var names = new List<KeyValuePair<string, Action>>(); if (t.Reply) names.Add(new KeyValuePair<string, Action>("Ответить…", delegate { if (Early) return; if (note != null && note.Acts != null && note.Acts.Reply != null) Write(); else if (!gone && t.Field) WriteThere(); else if (!gone) { toasts.Native(t); Out(); } }));
            for (int i = 0; i < t.Buttons.Count && names.Count < 3; i++) { int n = i; names.Add(new KeyValuePair<string, Action>(t.Buttons[i], delegate { Open(n); })); }
            if (names.Count > 0)
            {
                var row = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(10, 0, 10, 12) };
                foreach (var a in names) { var l = MenuBarModule.Label(a.Key, 12.5, FontWeights.Medium); l.TextTrimming = TextTrimming.CharacterEllipsis; l.TipWhenTrimmed = true; l.HorizontalAlignment = HorizontalAlignment.Center; var run = a.Value; var b = new MenuBarModule.FlatButton(l, new Thickness(8, 0, 8, 0), Theme.ControlRadius) { Height = 28, Margin = new Thickness(3, 0, 3, 0), NormalBrush = Theme.Hover, HoverBrush = Theme.Pressed }; AutomationProperties.SetName(b, a.Key); b.Click += delegate { run(); }; row.Children.Add(b); }
                actions = new StackPanel { Children = { row } }; all.Children.Add(actions);
            }
            if (BannerRow.Many)
            {
                var l = MenuBarModule.Label("Скрыть все", 12.5, FontWeights.Medium); l.HorizontalAlignment = HorizontalAlignment.Center; var b = new MenuBarModule.FlatButton(l, new Thickness(8, 0, 8, 0), Theme.ControlRadius) { Height = 28, Margin = new Thickness(13, 0, 13, 12), NormalBrush = Theme.Hover, HoverBrush = Theme.Pressed };
                AutomationProperties.SetName(b, "Скрыть все уведомления"); b.Click += delegate { HideAll(); }; all.Children.Add(b);
            }
            return all;
        }
        static void HideAll() { BannerRow.Hide(); foreach (var w in all.Where(i => i.open && i.writing == null).ToList()) { if (!w.Own && !w.gone && w.now != null) { w.Claim(w.now); w.stack.Hold(w.now); } w.Out(); } }
        // Inside the click: it gives us the right to let another program come to the front, and that is passed on.
        void Open(int index)
        {
            var t = now; if (t == null || !open || Early) return; if (Own) { Out(); var run = index >= 0 ? t.Verb : t.Click; if (run != null) run(); return; } string a = app; Action other = delegate { if (a != null) NotesModule.Source.Open(a); };
            if (gone) other(); else reader.Press(index, t.Key, ok => { if (ok) return; if (index == -1 && a != null) ui.BeginInvoke(other); else toasts.Native(t); }); Away();
        }
        // A new one has just taken the place of another under the mouse: this click was meant for the old one.
        bool Early { get { return unchecked(Environment.TickCount - shownAt) < 350; } }
        void Icon(Toast t)
        {
            KeyValuePair<string, ImageSource> known; if (t.Sender.Length > 0 && icons.TryGetValue(t.Sender, out known)) { app = known.Key; Put(known.Value); return; }
            int px = (int)Math.Round(38 * mon.Scale); worker.Post(delegate
            {
                string id = null; ImageSource i = null;
                try { var l = NotesModule.Source.Read(null).List; var n = l.Where(x => string.Equals(x.Name, t.Sender, StringComparison.CurrentCultureIgnoreCase)).OrderByDescending(x => x.Time).FirstOrDefault() ?? l.Where(x => x.Title == t.Title && (DateTime.Now - x.Time).TotalSeconds < 30).OrderByDescending(x => x.Time).FirstOrDefault(); if (n != null) id = n.App; } catch (Exception e) { NotesSystem.Fail("banner sender", e); }
                if (id == null) { var a = AppIndex.All.FirstOrDefault(x => string.Equals(x.Name, t.Sender, StringComparison.CurrentCultureIgnoreCase)); if (a != null) id = a.Id; }
                if (id != null) try { i = NotesModule.Source.Icon(id, px); } catch (Exception e) { NotesSystem.Fail("banner icon", e); }
                ui.BeginInvoke(new Action(delegate { if (disposed) return; if (id != null && i != null && t.Sender.Length > 0) icons[t.Sender] = new KeyValuePair<string, ImageSource>(id, i); if (now == t) { app = id; Put(i); } }));
            });
        }
        public void Forget() { icons.Clear(); } // the shape of the icons was switched
        void Put(ImageSource i)
        {
            if (place == null) return; if (i != null) { var p = new Image { Source = i, Width = 38, Height = 38 }; RenderOptions.SetBitmapScalingMode(p, BitmapScalingMode.HighQuality); place.Child = p; return; }
            var g = MenuBarModule.Glyph("\uEA8F", 18); g.HorizontalAlignment = HorizontalAlignment.Center; place.Child = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(Theme.ControlRadius), Background = Theme.Dismiss, Child = g };
        }
    }
}
