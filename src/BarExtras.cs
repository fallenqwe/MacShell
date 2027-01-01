// Smaller things of the bar: the list of keyboard layouts, menus of the right mouse button, the signs beside the clock, a second clock.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MacShell
{
    // ==================================================================== the time somewhere else
    static class OtherClock
    {
        [DllImport("icu.dll", CharSet = CharSet.Unicode)] static extern int ucal_getWindowsTimeZoneID(string id, int len, StringBuilder zone, int room, ref int error);
        // "Europe/Moscow" to the name that Windows and .NET know. Null: unknown.
        public static string Zone(string iana)
        {
            if (string.IsNullOrEmpty(iana)) return null;
            try { var s = new StringBuilder(128); int e = 0, n = ucal_getWindowsTimeZoneID(iana, iana.Length, s, s.Capacity, ref e); string id = e > 0 || n <= 0 ? null : s.ToString(); return Known(id) ? id : null; }
            catch (Exception x) { Log.Write("clock: zone: " + x.GetType().Name); return null; }
        }
        public static bool Known(string id) { if (string.IsNullOrEmpty(id)) return false; try { TimeZoneInfo.FindSystemTimeZoneById(id); return true; } catch (Exception) { return false; } }
        // The clock of the bar. utc: now.
        public static string Text(DateTime utc, TimeZoneInfo here, bool seconds, string city, string zone, string day)
        {
            var n = TimeZoneInfo.ConvertTimeFromUtc(utc, here); string t = day + "  " + n.ToString(seconds ? "HH:mm:ss" : "HH:mm", CultureInfo.InvariantCulture); if (string.IsNullOrEmpty(zone)) return t;
            try { var there = TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.FindSystemTimeZoneById(zone)); int d = (there.Date - n.Date).Days; return t + "   " + (city.Length > 16 ? city.Substring(0, 15) + "…" : city) + " " + there.ToString("HH:mm", CultureInfo.InvariantCulture) + (d > 0 ? " завтра" : d < 0 ? " вчера" : ""); }
            catch (Exception) { return t; } // the zone is gone from Windows
        }
    }

    // ==================================================================== what waits in the notification centre
    // How many notifications have come since the centre was last open, and whether "Do Not Disturb" is on. UI thread.
    static class NotesMark
    {
        public static int Count { get; private set; } public static bool Quiet { get; private set; } public static event Action Changed;
        internal static Func<bool> Hush = () => MacShell.Quiet.On == true; // tests replace it
        static string FileName { get { return Path.Combine(Log.Dir, "notes-seen.txt"); } }
        static DispatcherTimer timer; static Dispatcher ui; static List<Note> known; static DateTime seen; static bool busy, again, told, centre; static int seq;
        static readonly object saving = new object(); static DateTime? pending;
        public static void Start()
        {
            ui = Dispatcher.CurrentDispatcher; seen = DateTime.UtcNow; centre = false;
            DateTime? mark; lock (saving) mark = pending;
            if (mark.HasValue) seen = mark.Value;
            else try { string s = Exchange.Read(FileName); long t; if (s != null && long.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out t) && t > 0 && t < DateTime.UtcNow.Ticks) seen = new DateTime(t, DateTimeKind.Utc); else Save(seen); } catch (Exception e) { NotesSystem.Fail("seen", e); }
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(12) }; timer.Tick += delegate { Look(); }; timer.Start(); Look();
        }
        public static void Stop() { if (timer == null) return; timer.Stop(); timer = null; seq++; busy = again = false; known = null; Set(0, false); }
        static void Save(DateTime mark) { try { Exchange.Write(FileName, mark.Ticks.ToString(CultureInfo.InvariantCulture), true, durable: false); } catch (Exception e) { NotesSystem.Fail("seen", e); } }
        // One writer owns the temporary file. A quick restart sees the newest mark even before it reaches disk.
        static void Remember()
        {
            lock (saving) { bool busy = pending.HasValue; pending = seen; if (busy) return; }
            Task.Run(delegate
            {
                for (;;)
                {
                    DateTime mark; lock (saving) mark = pending.Value;
                    Save(mark);
                    lock (saving) if (pending == mark) { pending = null; return; }
                }
            });
        }
        // Only the list which was actually drawn advances the mark. A read while a reply is being edited waits for the next redraw.
        public static void Presented(List<Note> notes)
        {
            if (!centre || timer == null) return;
            var now = DateTime.UtcNow;
            foreach (var n in notes) { var time = n.Time.ToUniversalTime(); if (time > seen && time <= now) seen = time; }
        }
        public static void Centre(bool open) { centre = open; if (timer == null) return; if (!open) Remember(); Set(0, Quiet); if (!open) Look(); }
        public static void Look()
        {
            if (timer == null) return; if (busy) { again = true; return; } busy = true; int mine = seq; var before = known; var source = NotesModule.Source; var hush = Hush;
            Task.Run(delegate
            {
                List<Note> l = null; bool? quiet = null; Exception bad = null;
                try { var a = source.Read(before); l = a.Allowed ? a.List : new List<Note>(); } catch (Exception e) { bad = e; }
                try { quiet = hush(); } catch (Exception e) { bad = bad ?? e; }
                ui.BeginInvoke(new Action(delegate
                {
                    if (mine != seq || timer == null) return; busy = false; if (bad != null && !told) { told = true; NotesSystem.Fail("mark", bad); }
                    if (l != null) known = l; Set(centre || known == null ? 0 : known.Count(n => n.Time.ToUniversalTime() > seen && !NotesMuted.Has(n.App)), quiet ?? Quiet); if (again) { again = false; Look(); }
                }));
            });
        }
        static void Set(int count, bool quiet) { if (count == Count && quiet == Quiet) return; Count = count; Quiet = quiet; if (Changed != null) Changed(); }
    }

    public partial class MenuBarModule
    {
        // ---------------------------------------------------------------- the right button
        // The same button, another panel: the one of the left button gives way, a second click closes it.
        bool flyoutRight;
        void ToggleRight(Bar bar, BarButton owner, Func<FrameworkElement> content)
        {
            bool same = flyoutOwner == owner && flyoutRight; if (flyoutOwner == owner) CloseFlyout(); if (same) return;
            Toggle(bar, owner, content); flyoutRight = flyout != null;
        }
        List<MenuEntry> VolumeMenu()
        {
            var l = new List<MenuEntry>(); if (audio.Present) l.Add(new MenuEntry(audio.Muted ? "Включить звук" : "Выключить звук", delegate { audio.SetMuted(!audio.Muted); })); if (mic.Present) l.Add(new MenuEntry(mic.Muted ? "Включить микрофон" : "Выключить микрофон", delegate { mic.SetMuted(!mic.Muted); })); if (l.Count > 0) l.Add(null);
            l.Add(new MenuEntry("Микшер громкости…", delegate { Launch("ms-settings:apps-volume"); })); l.Add(new MenuEntry("Параметры звука…", delegate { Launch("ms-settings:sound"); })); return l;
        }
        List<MenuEntry> NetworkMenu()
        {
            var l = new List<MenuEntry>(); if (netGlyph == "\uE701") l.Add(new MenuEntry("Параметры Wi-Fi…", delegate { Launch("ms-settings:network-wifi"); }));
            l.Add(new MenuEntry("Параметры сети и интернета…", delegate { Launch("ms-settings:network-status"); })); return l;
        }
        List<MenuEntry> ClockMenu()
        {
            var l = new List<MenuEntry>();
            if (Features.Active("notes")) { bool on = NotesMark.Quiet; l.Add(new MenuEntry(on ? "Выключить «Не беспокоить»" : "Включить «Не беспокоить»", delegate { SetQuiet(!on); })); l.Add(null); }
            l.Add(new MenuEntry("Секунды и второй город…", delegate { Program.Open("--clock"); })); l.Add(new MenuEntry("Дата и время…", delegate { Launch("ms-settings:dateandtime"); })); l.Add(new MenuEntry("Параметры уведомлений…", delegate { Launch("ms-settings:notifications"); })); return l;
        }
        void SetQuiet(bool on)
        {
            Task.Run(delegate
            {
                try { Quiet.Set(on); for (int i = 0; i < 5 && Quiet.On != on; i++) System.Threading.Thread.Sleep(100); } catch (Exception e) { Log.Error("bar quiet", e); Launch("ms-settings:notifications"); }
                ui.BeginInvoke(new Action(NotesMark.Look));
            });
        }
        List<MenuEntry> PlaceMenu()
        {
            var l = new List<MenuEntry> { new MenuEntry(where.Now.Length == 1 ? "Местоположение узнаёт" : "Местоположение узнают", null, false) }; foreach (string n in where.Now) l.Add(new MenuEntry(n.Length > 40 ? n.Substring(0, 39) + "…" : n, null, false));
            l.Add(null); l.Add(new MenuEntry("Кому разрешено местоположение…", delegate { Launch("ms-settings:privacy-location"); })); return l;
        }

        // ---------------------------------------------------------------- signs
        readonly MicUse where = new MicUse("location");
        void UpdatePlaceUse()
        {
            bool on = Features.Active("locuse") && where.Now.Length > 0; foreach (var b in bars) { b.PlaceMark.Visibility = on ? Visibility.Visible : Visibility.Collapsed; AutomationProperties.SetHelpText(b.PlaceMark, string.Join(", ", where.Now)); }
            if (!on && flyout != null && bars.Any(b => b.PlaceMark == flyoutOwner)) CloseFlyout();
        }
        void Uses() { Use(use, "micuse", UpdateMicUse); Use(where, "locuse", UpdatePlaceUse); }
        void Use(MicUse u, string id, Action show) { if (Features.Active(id) == u.Running) return; if (u.Running) u.Stop(); else u.Start(ui); show(); }
        void UpdateMarks() { foreach (var b in bars) b.ShowMarks(NotesMark.Count, NotesMark.Quiet); }

        // ---------------------------------------------------------------- the clock
        void Tick() { if (seconds && DateTime.Now.Minute == minute) { UpdateClock(); Arm(); } else Minute(); }
        bool seconds; int minute = -1;
        void Arm()
        {
            var now = DateTime.Now; clock.Stop(); clock.Interval = TimeSpan.FromMilliseconds((seconds ? 1000 : 60000 - now.Second * 1000) - now.Millisecond + 15); clock.Start();
        }

        // ---------------------------------------------------------------- keyboard layouts
        FrameworkElement LayoutMenu()
        {
            var l = KeyboardLayout.All(); IntPtr now = KeyboardLayout.Hkl(); var m = new List<MenuEntry>();
            foreach (var k in l) { var key = k.Key; m.Add(new MenuEntry((key == now ? "✓  " : "     ") + k.Value, delegate { KeyboardLayout.Choose(key, l.Count, ui); })); }
            m.Add(null); m.Add(new MenuEntry("Языки и клавиатуры…", delegate { Launch("ms-settings:regionlanguage"); })); return MenuContent(m);
        }
        static class KeyboardLayout
        {
            [DllImport("user32.dll")] static extern int GetKeyboardLayoutList(int n, [Out] IntPtr[] list);
            static IntPtr last; static string text;
            // The window that has the keyboard, and through it the thread whose layout counts.
            static uint Thread(out IntPtr focus)
            {
                IntPtr h = focus = Native.GetForegroundWindow(); if (h == IntPtr.Zero) return 0;
                uint pid, tid = Native.GetWindowThreadProcessId(h, out pid); string c = Native.Class(h);
                if (c == "ConsoleWindowClass")
                {
                    // Windows reports the console program's thread here; the IME window belongs to the real UI thread.
                    IntPtr ime = Win.ImmGetDefaultIMEWnd(h); if (ime != IntPtr.Zero) tid = Native.GetWindowThreadProcessId(ime, out pid);
                }
                else if (c == "ApplicationFrameWindow")
                {
                    IntPtr core = Native.FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null); if (core != IntPtr.Zero) { focus = core; tid = Native.GetWindowThreadProcessId(core, out pid); }
                }
                else
                {
                    var g = new Win.GUITHREADINFO { Size = Marshal.SizeOf(typeof(Win.GUITHREADINFO)) };
                    if (Win.GetGUIThreadInfo(tid, ref g) && g.Focus != IntPtr.Zero) { focus = g.Focus; tid = Native.GetWindowThreadProcessId(g.Focus, out pid); }
                }
                return tid;
            }
            public static IntPtr Hkl() { IntPtr f; uint t = Thread(out f); return t == 0 ? IntPtr.Zero : Win.GetKeyboardLayout(t); }
            public static string Current()
            {
                IntPtr hkl = Hkl(); if (hkl == IntPtr.Zero || hkl == last) return text; last = hkl;
                try { string s = CultureInfo.GetCultureInfo((int)(hkl.ToInt64() & 0xFFFF)).TwoLetterISOLanguageName.ToUpperInvariant(); text = s == "RU" ? "РУ" : s == "UK" ? "УК" : s; }
                catch (CultureNotFoundException) { text = "??"; }
                return text;
            }
            // The layouts in the order of Windows. Two of one language are told apart by the name of the layout.
            public static List<KeyValuePair<IntPtr, string>> All()
            {
                int n = GetKeyboardLayoutList(0, null); var a = new IntPtr[Math.Max(0, n)]; n = GetKeyboardLayoutList(a.Length, a); return Names(a.Take(n).Distinct().ToList());
            }
            internal static List<KeyValuePair<IntPtr, string>> Names(List<IntPtr> all)
            {
                Func<IntPtr, int> lang = h => (int)(h.ToInt64() & 0xFFFF);
                return all.Select(h => new KeyValuePair<IntPtr, string>(h, Language(lang(h)) + (all.Count(o => lang(o) == lang(h)) > 1 ? ", " + Keys(h) : ""))).ToList();
            }
            static string Language(int id) { try { string s = CultureInfo.GetCultureInfo(id).NativeName; int p = s.IndexOf(" ("); if (p > 0) s = s.Substring(0, p); return char.ToUpper(s[0]) + s.Substring(1); } catch (CultureNotFoundException) { return "Язык " + id.ToString("X4"); } }
            static string Keys(IntPtr hkl)
            {
                long v = hkl.ToInt64() & 0xFFFFFFFF; int high = (int)(v >> 16); const string at = @"SYSTEM\CurrentControlSet\Control\Keyboard Layouts";
                try
                {
                    using (var k = Registry.LocalMachine.OpenSubKey(at))
                    {
                        string id = (high & 0xF000) == 0xE000 ? v.ToString("X8") : (high & 0xF000) == 0xF000 ? k.GetSubKeyNames().FirstOrDefault(n => { using (var s = k.OpenSubKey(n)) return string.Equals(Convert.ToString(s.GetValue("Layout Id")).TrimStart('0'), (high & 0xFFF).ToString("X"), StringComparison.OrdinalIgnoreCase); }) : high.ToString("X8");
                        using (var s = id == null ? null : k.OpenSubKey(id)) if (s != null) { string t = JumpList.Real(Convert.ToString(s.GetValue("Layout Display Name"))) ?? Convert.ToString(s.GetValue("Layout Text")); if (!string.IsNullOrWhiteSpace(t)) return t; }
                    }
                }
                catch (Exception e) { Log.Write("bar layouts: " + e.GetType().Name); }
                return "раскладка " + high.ToString("X4");
            }
            // The window is asked for it. One that does not listen, for example that of an administrator, gets the keys of Windows, one layout after another.
            public static void Choose(IntPtr hkl, int count, Dispatcher ui)
            {
                IntPtr focus; if (Thread(out focus) == 0 || Hkl() == hkl) return; Native.PostMessage(focus, 0x50, IntPtr.Zero, hkl); IntPtr front = Native.GetForegroundWindow(); int turns = 0;
                var t = new DispatcherTimer(DispatcherPriority.Normal, ui) { Interval = TimeSpan.FromMilliseconds(200) };
                t.Tick += delegate { if (Hkl() == hkl || turns >= count || Native.GetForegroundWindow() != front) { t.Stop(); return; } turns++; WinKey(0x20); }; t.Start();
            }
        }
    }
}
