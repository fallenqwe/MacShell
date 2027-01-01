#if CURRENT
// The second clock, the list of layouts, the signs beside the clock and the menus of the right button.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        class SomeNotes : NotesSystem { public readonly List<Note> All = new List<Note>(); public override NotesAnswer Read(List<Note> known) { lock (All) return new NotesAnswer { Allowed = true, List = All.ToList() }; } }
        static void MarkChecks()
        {
            Check(SettingsWindow.CanReopen(int.MinValue, null) && SettingsWindow.CanReopen(int.MinValue, 0) &&
                !SettingsWindow.CanReopen(int.MinValue, int.MaxValue) && SettingsWindow.CanReopen(int.MinValue + 250, int.MaxValue), "settings lists after 25 days of uptime");
            Check(OtherClock.Zone("Europe/Moscow") == "Russian Standard Time" && OtherClock.Zone("Asia/Tokyo") == "Tokyo Standard Time" && OtherClock.Zone("No/Where") == null && OtherClock.Zone("") == null, "time zones");
            var utc = new DateTime(2026, 12, 29, 22, 13, 42, DateTimeKind.Utc); var here = TimeZoneInfo.FindSystemTimeZoneById("Romance Standard Time");
            Check(OtherClock.Text(utc, here, false, "", "", "вт 29 дек.") == "вт 29 дек.  23:13" && OtherClock.Text(utc, here, true, "", "", "вт 29 дек.") == "вт 29 дек.  23:13:42", "clock");
            Check(OtherClock.Text(utc, here, false, "Казань", "Russian Standard Time", "д") == "д  23:13   Казань 01:13 завтра" && OtherClock.Text(utc, here, false, "Казань", "gone", "д") == "д  23:13", "second clock");
            var parse = typeof(Config).GetMethod("Parse", Fields); var c = new Config(); Check((bool)parse.Invoke(c, new object[] { "{\"bar\": true, \"clockSeconds\": true, \"layoutList\": true, \"clockCity\": \"%D0%9A\", \"clockZone\": \"Russian Standard Time\"}" }) && c.ClockSeconds && c.LayoutList && c.ClockCity == "К" && c.ClockZone == "Russian Standard Time", "settings of the clock");
            c = new Config(); Check(!c.ClockSeconds && !c.LayoutList && c.ClockZone == "" && c.On("locuse") && !c.On("startUsed") && !c.On("startRecent"), "what is on at first");
            var names = typeof(MenuBarModule).GetNestedType("KeyboardLayout", BindingFlags.NonPublic); Func<long[], string[]> say = l => ((List<KeyValuePair<IntPtr, string>>)names.GetMethod("Names", Hidden).Invoke(null, new object[] { l.Select(i => new IntPtr(i)).ToList() })).Select(k => k.Value).ToArray();
            Check(say(new[] { 0x04190419L, 0x04090409L }).SequenceEqual(new[] { "Русский", "English" }), "layouts: " + string.Join(", ", say(new[] { 0x04190419L, 0x04090409L }))); var two = say(new long[] { 0x04090409, unchecked((int)0xF0020409) }); Check(two.Distinct().Count() == 2 && two.All(t => t.StartsWith("English, ")), "two of one language"); Console.WriteLine(string.Join(" | ", two));
            LookChecks(); BandSweep(); NotesMarks(); CentreRefresh(); There("marks-there");
        }
        static void LookChecks()
        {
            using (var selection = new LookSelection(delegate { }))
            {
                selection.Dispose(); selection.Ask(IntPtr.Zero);
                Check(Get(selection, "worker") == null, "a queued selection restarted Quick Look after stop");
            }
            string file = Path.Combine(Log.Dir, Guid.NewGuid().ToString("N"));
            using (var pdf = new LookPdf(file + ".pdf", 64, 64))
            {
                Check(pdf.Ready.Task.Wait(5000) && pdf.Error != null, "missing PDF did not finish");
                pdf.Dispose(); pdf.Want(new List<KeyValuePair<int, int>>());
                bool closed = false;
                try { ((System.Threading.AutoResetEvent)Get(pdf, "wake")).WaitOne(0); } catch (ObjectDisposedException) { closed = true; }
                Check(closed, "PDF render thread kept its wait handle");
            }
            try
            {
                string text = new string('a', 999) + "\U0001F642" + new string('b', 11);
                File.WriteAllText(file, text); var c = new LookContent();
                Check(LookLoader.LoadText(c, file) && c.Lines.Count == 2 && c.Lines[0].Length == 999 && string.Concat(c.Lines) == text, "Quick Look split a surrogate pair");
                File.WriteAllText(file, new string('x', 9000));
                Check(LookLoader.LoadText(c, file) && c.Lines.Count == 9 && c.Lines.Last().Length == 1000, "Quick Look lost the text after the initial sample");
            }
            finally { File.Delete(file); }
        }
        static void NotesMarks()
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); string file = Path.Combine(Log.Dir, "notes-seen.txt"); File.Delete(file); var real = NotesModule.Source; var hush = NotesMark.Hush; var s = new SomeNotes(); bool quiet = false; NotesModule.Source = s; NotesMark.Hush = () => quiet; int told = 0; Action hear = () => told++; NotesMark.Changed += hear;
            Action<int> add = min => { lock (s.All) s.All.Add(new Note { Id = (uint)s.All.Count + 1, Time = DateTime.Now.AddMinutes(min) }); };
            try
            {
                add(-60); NotesMark.Start(); ToastPump(200); Check(NotesMark.Count == 0 && File.Exists(file), "old ones are new at the first start"); add(1); add(1); quiet = true; NotesMark.Look(); NotesMark.Look(); ToastPump(200); Check(NotesMark.Count == 2 && NotesMark.Quiet && told == 1, "new ones");
                lock (s.All) s.All.RemoveAt(1); NotesMark.Look(); ToastPump(200); Check(NotesMark.Count == 1, "one was opened"); NotesMark.Centre(true); Check(NotesMark.Count == 0 && NotesMark.Quiet, "seen"); NotesMark.Look(); ToastPump(200); Check(NotesMark.Count == 0, "while the centre is open"); lock (s.All) s.All.Clear(); add(-1); NotesMark.Centre(false); ToastPump(200); Check(NotesMark.Count == 0, "after it");
                add(0); NotesMark.Centre(true); NotesMark.Presented(s.All.ToList()); ToastPump(100);
                add(0); NotesMark.Look(); ToastPump(200); NotesMark.Centre(false); ToastPump(200);
                Check(NotesMark.Count == 1, "closing the editor marked a new message as seen");
                NotesMark.Centre(true); NotesMark.Centre(false); ToastPump(200);
                Check(NotesMark.Count == 1, "the calendar opened without a list and marked a message as seen");
                NotesMark.Centre(true); NotesMark.Presented(s.All.ToList()); NotesMark.Centre(false); ToastPump(200);
                Check(NotesMark.Count == 0, "a displayed notification is still new");
                lock (s.All) s.All.RemoveRange(1, 2);
                NotesMark.Hush = () => { throw new IOException(); }; NotesMark.Look(); ToastPump(200); Check(NotesMark.Quiet, "Windows does not say"); NotesMark.Stop(); Check(!NotesMark.Quiet && NotesMark.Count == 0, "after the stop"); File.WriteAllText(file, DateTime.UtcNow.AddMinutes(-5).Ticks.ToString()); NotesMark.Hush = () => false; NotesMark.Start(); ToastPump(200); Check(NotesMark.Count == 1, "came while MacShell was off");
                using (File.Open(file + ".tmp", FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                {
                    NotesMark.Centre(true); NotesMark.Presented(s.All.ToList()); NotesMark.Centre(false);
                    add(0); NotesMark.Centre(true); NotesMark.Presented(s.All.ToList()); NotesMark.Centre(false);
                    NotesMark.Stop(); NotesMark.Start();
                }
                ToastPump(300); Check(NotesMark.Count == 0 && File.ReadAllText(file) == s.All.Last().Time.ToUniversalTime().Ticks.ToString(), "restart lost a pending notification mark");
            }
            finally { NotesMark.Changed -= hear; NotesMark.Stop(); NotesModule.Source = real; NotesMark.Hush = hush; File.Delete(file); File.Delete(file + ".bak"); }
        }
        static void MarksThere()
        {
            pictures = true; System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); var features = (HashSet<string>)typeof(Features).GetField("active", Hidden).GetValue(null); features.UnionWith(new[] { "bar", "weather", "micuse", "locuse", "cc", "spot", "notes" });
            var m = new MonitorInfo { Device = "test", Scale = 1, Bounds = new RECT { Left = 0, Top = 0, Right = 1600, Bottom = 1000 } }; m.Work = m.Bounds; var type = typeof(MenuBarModule).GetNestedType("Bar", BindingFlags.NonPublic); Features.Config.ClockSeconds = true; Features.Config.ClockCity = "Казань"; Features.Config.ClockZone = "Russian Standard Time";
            foreach (string palette in new[] { "dark", "light" })
            {
                Theme.Set(palette); var bars = new MenuBarModule(); var list = (System.Collections.IList)Get(bars, "bars"); var b = Activator.CreateInstance(type, bars, m); list.Add(b); Func<FrameworkElement> root = () => (FrameworkElement)((HwndSource)Get(b, "source")).RootVisual;
                Action<string> right = name => ((Button)Get(b, name)).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Right) { RoutedEvent = UIElement.PreviewMouseRightButtonDownEvent }); Action<string, string> menu = (name, picture) => { right(name); ToastPump(200); var fly = Get(bars, "flyout"); Check(fly != null && (bool)Get(bars, "flyoutRight"), "no menu: " + name); Snapshot((FrameworkElement)((HwndSource)Get(fly, "source")).RootVisual, picture + "-" + palette, 2); };
                try
                {
                    ((MacText)Get(b, "LayoutLabel")).Text = "РУ"; type.GetMethod("ApplyVisibility").Invoke(b, null); Set(Get(bars, "where"), "Now", new[] { "Карты" }); Set(Get(bars, "use"), "Now", new[] { "Discord" }); foreach (string f in new[] { "UpdateMicUse", "UpdatePlaceUse", "UpdateClock" }) typeof(MenuBarModule).GetMethod(f, Fields).Invoke(bars, null);
                    type.GetMethod("ShowMarks").Invoke(b, new object[] { 3, false }); ToastPump(150); Snapshot(root(), "marks-" + palette, 2); type.GetMethod("ShowMarks").Invoke(b, new object[] { 120, true }); ToastPump(100); Snapshot(root(), "marks-quiet-" + palette, 2); type.GetMethod("ShowMarks").Invoke(b, new object[] { 0, true }); ToastPump(100); Snapshot(root(), "marks-moon-" + palette, 2);
                    menu("Clock", "menu-clock"); menu("Volume", "menu-volume");
                    ((Button)Get(b, "Volume")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Check(Get(bars, "flyout") != null && !(bool)Get(bars, "flyoutRight"), "left click after the sound menu did not open the sliders");
                    menu("Network", "menu-network"); right("Network"); Check(Get(bars, "flyout") == null, "second click"); ((Button)Get(b, "PlaceMark")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(200); Check(Get(bars, "flyout") != null && !(bool)Get(bars, "flyoutRight"), "menu of the place");
                    Set(Get(bars, "where"), "Now", new string[0]); typeof(MenuBarModule).GetMethod("UpdatePlaceUse", Fields).Invoke(bars, null); Check(Get(bars, "flyout") == null && !((UIElement)Get(b, "PlaceMark")).IsVisible, "sign stays"); var l = (FrameworkElement)typeof(MenuBarModule).GetMethod("LayoutMenu", Fields).Invoke(bars, null); Check(Children<Button>(l).Count() > 1 || l != null, "layouts"); Snapshot(Plate(l), "menu-layout-" + palette, 2);
                }
                finally { typeof(MenuBarModule).GetMethod("CloseFlyout", Fields).Invoke(bars, null); type.GetMethod("Close").Invoke(b, null); }
                var real = WeatherService.Source; WeatherService.Source = u => Task.FromResult("{\"results\":[{\"name\":\"Казань\",\"latitude\":55.8,\"longitude\":49.1,\"country\":\"Россия\",\"timezone\":\"Europe/Moscow\"}]}"); var s = new SettingsWindow(delegate { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
                try
                {
                    ((Window)s).Show(); s.ShowClock(); ToastPump(300); var host = (Border)Get(s, "clockHost"); ((TextBox)Get(s, "clockBox")).Text = "Казань"; Children<Button>(host).First(x => AutomationProperties.GetName(x) == "Найти город").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(300);
                    Children<Button>(host).First(x => AutomationProperties.GetName(x) == "Казань, Россия").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(100); var c = (Config)Get(s, "config"); Check(c.ClockZone == "Russian Standard Time" && c.ClockCity == "Казань", "city of the clock: " + c.ClockZone); Snapshot((FrameworkElement)s.Content, "settings-clock-" + palette);
                }
                finally { s.Close(); WeatherService.Source = real; }
            }
            features.Clear(); Features.Config.ClockSeconds = false; Features.Config.ClockCity = Features.Config.ClockZone = "";
        }
    }
}
#endif
