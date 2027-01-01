#if CURRENT
// The weather and the use of the microphone in the top bar. Every place here is made up or a capital; no answer comes from the network except in weather-live.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MacShell
{
    static partial class Perf
    {
        static string WeatherAnswer(DateTime here, double temp = 3.4, int code = 61)
        {
            Func<IEnumerable<object>, string> l = v => "[" + string.Join(",", v.Select(o => o == null ? "null" : o is string ? "\"" + o + "\"" : Convert.ToString(o, CultureInfo.InvariantCulture))) + "]"; var hours = Enumerable.Range(0, 48).Select(i => here.Date.AddHours(here.Hour + i)).ToArray(); var days = Enumerable.Range(0, 7).Select(i => here.Date.AddDays(i)).ToArray(); int[] codes = { 61, 3, 2, 0, 71, 95, 45 }, soon = { 61, 63, 3, 2, 0, 1, 51, 45 };
            return "{\"utc_offset_seconds\":3600,\"current\":{\"temperature_2m\":" + temp.ToString(CultureInfo.InvariantCulture) + ",\"apparent_temperature\":-0.4,\"weather_code\":" + code + ",\"is_day\":1,\"relative_humidity_2m\":82,\"wind_speed_10m\":5.6},\"hourly\":{\"time\":" + l(hours.Select(h => h.ToString("yyyy-MM-dd'T'HH:mm"))) + ",\"temperature_2m\":" + l(hours.Select((h, i) => (object)(4 - i % 24 / 3.0)))
                + ",\"weather_code\":" + l(hours.Select((h, i) => (object)soon[i / 3 % 8])) + ",\"is_day\":" + l(hours.Select(h => (object)(h.Hour > 7 && h.Hour < 17 ? 1 : 0))) + ",\"precipitation_probability\":" + l(hours.Select(h => (object)null)) + "},\"daily\":{\"time\":" + l(days.Select(d => d.ToString("yyyy-MM-dd"))) + ",\"weather_code\":" + l(codes.Cast<object>()) + ",\"temperature_2m_max\":[4.2,5,1.4,-2,-6.6,0.2,3],\"temperature_2m_min\":[-1,1,-3.2,-9,-12.4,-7,-1],\"precipitation_probability_max\":[80,20,5,0,100,65,null]}}";
        }
        static void Put_(string field, object value) { typeof(WeatherService).GetField(field, Hidden).SetValue(null, value); }
        static void WeatherChecks()
        {
            var ui = Dispatcher.CurrentDispatcher; System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); var real = WeatherService.Source;
            Check(Forecast.Degrees(-0.4) == "0°" && Forecast.Degrees(-1.5) == "\u22122°" && Forecast.Degrees(20.5) == "21°", "degrees"); for (int c = 0; c < 100; c++) { Forecast.Kind(c); Check(Forecast.Words(c).Length > 3, "words " + c); }
            var f = Forecast.Parse(WeatherAnswer(new DateTime(2030, 1, 5, 14, 20, 0)), DateTime.UtcNow); Check(f.Temp == 3.4 && f.Code == 61 && f.Hours.Count == 48 && f.Dates.Count == 7 && f.Dates[6].Rain == 0 && f.Offset.TotalHours == 1 && !f.Old, "forecast");
            string whole = WeatherAnswer(DateTime.Now); foreach (string bad in new[] { "", "[]", "null", "{}", whole.Substring(0, whole.Length / 2), whole.Replace("3.4", "\"x\""), whole.Replace("3.4", "null"), whole.Replace("[4.2,5,", "[") }) { bool thrown = false; try { Forecast.Parse(bad, DateTime.UtcNow); } catch (Exception) { thrown = true; } Check(thrown, "damaged answer accepted"); }

            Action<Func<bool>, string> until = (done, what) => { for (int i = 0; i < 200 && !done(); i++) { WeatherService.Tick(); ToastPump(20); } Check(done(), what); };
            string at = Path.Combine(Log.Dir, "weather.dat"), last = Path.Combine(Log.Dir, "weather-last.dat"); File.Delete(at); File.Delete(last); var asked = new List<string>(); bool down = false; string answer = whole;
            WeatherService.Source = u => { lock (asked) asked.Add(u); if (down) throw new WeatherException("нет"); return Task.FromResult(u.Contains("geocoding") ? "{\"results\":[{\"name\":\"Город\",\"latitude\":10.123456,\"longitude\":-20.98765,\"country\":\"Страна\",\"admin1\":\"Область\"},{\"name\":\"Область\",\"latitude\":1,\"longitude\":2,\"admin1\":\"Область\"},{\"name\":\"Нет координат\",\"latitude\":null,\"longitude\":2},{\"name\":\"Ошибка\",\"latitude\":93,\"longitude\":2}]}" : answer); };
            try
            {
                WeatherService.Tick(); ToastPump(50); Check(asked.Count == 0 && WeatherService.Place == null, "asked without a city");
                var found = WeatherService.Find(" Город & Co ").Result; Check(found.Count == 2 && found[0].Region == "Область, Страна" && found[1].Region == "" && asked.Single().Contains("name=%D0%93%D0%BE%D1%80%D0%BE%D0%B4%20%26%20Co&"), "search"); Check(WeatherService.Find("я").Result.Count == 0 && asked.Count == 1, "too short"); asked.Clear();
                WeatherStore.Save(found[0]); until(() => WeatherService.Now != null, "no forecast"); Check(asked.Count == 1 && asked[0].Contains("latitude=10.12&longitude=-20.99&") && !asked[0].Contains("%D0"), "address"); string raw = File.ReadAllText(at) + File.ReadAllText(last); Check(!raw.Contains("Город") && !raw.Contains("10.12") && !raw.Contains("temperature"), "stored in the open");
                for (int i = 0; i < 40; i++) { Put_("looked", 0); WeatherService.Tick(); ToastPump(2); } Check(asked.Count == 1, "asked again and again: " + asked.Count);
                // the network is gone: the last data stay
                down = true; Put_("next", DateTime.MinValue); until(() => WeatherService.Failed, "failure"); Check(WeatherService.Now != null && WeatherService.Now.Temp == 3.4, "last data lost"); int n = asked.Count; for (int i = 0; i < 20; i++) { Put_("looked", 0); WeatherService.Tick(); ToastPump(2); } Check(asked.Count == n, "no rest after a failure");
                down = false; WeatherService.Hurry(); until(() => !WeatherService.Failed, "back"); Check(WeatherStore.Last(found[0]).Temp == 3.4 && WeatherStore.Last(found[1]) == null, "kept forecast");
                WeatherStore.Save(found[1]); Put_("looked", 0); until(() => WeatherService.Place.Name == "Область" && WeatherService.Now != null, "another city");
                var late = new TaskCompletionSource<string>(); WeatherService.Source = u => late.Task; Put_("next", DateTime.MinValue); Put_("looked", unchecked(Environment.TickCount - 2000)); WeatherService.Tick();
                Check(WeatherService.Asking, "no pending forecast"); var stamp = WeatherStore.Stamp(); WeatherStore.Save(null); late.SetResult(whole);
                for (int i = 0; i < 200 && WeatherService.Asking; i++) ToastPump(10);
                Check(!WeatherService.Asking && !File.Exists(last), "late forecast restored a removed city");
                Check(!WeatherStore.Keep(found[1], whole, DateTime.UtcNow, stamp) && !File.Exists(last), "removal during a write left a forecast");
                until(() => WeatherService.Place == null, "city removed"); Check(WeatherService.Now == null && !File.Exists(last), "forecast stays");
                File.WriteAllText(at, "damaged"); Check(WeatherStore.Place() == null, "damaged place");
            }
            finally { WeatherService.Source = real; File.Delete(at); File.Delete(last); }
            var invalid = new MicUse(new string('x', 256)); invalid.Start(ui);
            Check(!invalid.Running, "a failed registry subscription stayed active");
            MicUseChecks(ui); There("weather-there");
        }
        static void MicUseChecks(Dispatcher ui)
        {
            const string at = @"Software\MacShellTest\microphone"; string real = MicUse.Key; MicUse.Key = at; string self = typeof(Perf).Assembly.Location, me = self.Replace('\\', '#'); var use = new MicUse(); long now = DateTime.UtcNow.ToFileTimeUtc();
            Action<string, long, long> put = (name, a, b) => { using (var k = Registry.CurrentUser.CreateSubKey(at + "\\" + name)) { k.SetValue("LastUsedTimeStart", a, RegistryValueKind.QWord); k.SetValue("LastUsedTimeStop", b, RegistryValueKind.QWord); } };
            try
            {
                put(@"NonPackaged\" + me, now, now); put(@"NonPackaged\C:#gone#nothere.exe", now, 0); put("Old.App_8wekyb3d8bbwe", now - 3650L * 864000000000, 0); int told = 0; use.Changed += delegate { told++; }; use.Start(ui); ToastPump(400); Check(use.Now.Length == 0, "nobody uses it: " + string.Join(", ", use.Now));
                put(@"NonPackaged\" + me, now, 0); ToastPump(600); Check(use.Now.Length == 1 && told == 1, "use not seen"); put(@"NonPackaged\" + me, now, now + 1); ToastPump(600); Check(use.Now.Length == 0 && told == 2, "end not seen"); put("Test.Recorder_8wekyb3d8bbwe", now, 0); ToastPump(600); Check(use.Now.SequenceEqual(new[] { "Recorder" }), "app of the Store");
                use.Stop(); put(@"NonPackaged\" + me, now, 0); ToastPump(200); Check(use.Now.Length == 0, "after the stop");
            }
            finally { use.Stop(); MicUse.Key = real; Registry.CurrentUser.DeleteSubKeyTree(@"Software\MacShellTest", false); }
        }
        // Pictures of the real bar and its panels on the desktop that nobody sees.
        static void WeatherThere()
        {
            pictures = true; System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); var statics = BindingFlags.Static | BindingFlags.NonPublic; var features = (HashSet<string>)typeof(Features).GetField("active", statics).GetValue(null); features.UnionWith(new[] { "bar", "weather", "micuse", "cc", "spot", "batteries" }); var here = DateTime.UtcNow.AddHours(1);
            var place = new WeatherPlace { Name = "Берлин", Region = "Германия", Lat = 52.52, Lon = 13.41 }; var m = new MonitorInfo { Device = "test", Scale = 1, Bounds = new RECT { Left = 0, Top = 0, Right = 1600, Bottom = 1000 } }; m.Work = m.Bounds; var type = typeof(MenuBarModule).GetNestedType("Bar", BindingFlags.NonPublic);
            foreach (string palette in new[] { "dark", "light" })
            {
                Theme.Set(palette); var bars = new MenuBarModule(); var list = (System.Collections.IList)Get(bars, "bars"); var b = Activator.CreateInstance(type, bars, m); list.Add(b);
                try
                {
                    Set(bars, "layoutText", "РУ"); type.GetMethod("ApplyVisibility").Invoke(b, null); var show = type.GetMethod("ShowWeather"); Action picture = delegate { };
                    WeatherService.Fill(null, null); show.Invoke(b, null); Snapshot(Plate(WeatherView.Panel(delegate { }, delegate { })), "weather-empty-" + palette, 2);
                    WeatherService.Fill(place, null, true); show.Invoke(b, null); Snapshot(Plate(WeatherView.Panel(delegate { }, delegate { })), "weather-none-" + palette, 2);
                    WeatherService.Fill(place, Forecast.Parse(WeatherAnswer(here), DateTime.UtcNow)); show.Invoke(b, null); var full = Plate(WeatherView.Panel(delegate { }, delegate { })); Snapshot(full, "weather-" + palette, 2);
                    Set(Get(bars, "use"), "Now", new[] { "Discord" }); typeof(MenuBarModule).GetMethod("UpdateMicUse", Fields).Invoke(bars, null); ToastPump(150); var root = (FrameworkElement)((HwndSource)Get(b, "source")).RootVisual; Snapshot(root, "weather-bar-" + palette, 2);
                    var mark = (Button)Get(b, "MicMark"); Check(mark.IsVisible, "no sign of the microphone"); mark.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(300); var fly = Get(bars, "flyout"); Check(fly != null, "no menu"); Snapshot((FrameworkElement)((HwndSource)Get(fly, "source")).RootVisual, "mic-" + palette, 2);
                    var button = (Button)Get(b, "weather"); button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(300); fly = Get(bars, "flyout"); Check(fly != null && Get(bars, "weatherPanel") != null, "no panel"); typeof(MenuBarModule).GetMethod("UpdateWeather", Fields).Invoke(bars, null); var inside = (FrameworkElement)((HwndSource)Get(fly, "source")).RootVisual; Check(inside.ActualHeight > 380 && inside.ActualHeight < 640, "size of the panel: " + inside.ActualHeight);
                    typeof(MenuBarModule).GetMethod("CloseFlyout", Fields).Invoke(bars, null);
                }
                finally { type.GetMethod("Close").Invoke(b, null); }
            }
            var all = new WrapPanel { Width = 420, Background = Theme.Panel }; foreach (bool plain in new[] { false, true }) foreach (bool day in new[] { true, false }) foreach (Sky s in Enum.GetValues(typeof(Sky))) all.Children.Add(new WeatherIcon(s, day, 40, plain) { Margin = new Thickness(3) }); Snapshot(Plate(all), "weather-icons", 2);
            var real = WeatherService.Source; WeatherService.Source = u => Task.FromResult("{\"results\":[{\"name\":\"Берлин\",\"latitude\":52.5,\"longitude\":13.4,\"country\":\"Германия\"},{\"name\":\"Берлин\",\"latitude\":54,\"longitude\":61.2,\"country\":\"Россия\",\"admin1\":\"Челябинская область\"}]}");
            foreach (string palette in new[] { "dark", "light" })
            {
                Theme.Set(palette); var s = new SettingsWindow(delegate { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = 0, Top = 0, ShowActivated = false };
                try { ((Window)s).Show(); s.Show(1); ToastPump(200); var host = (Border)Get(s, "weatherHost"); var box = (TextBox)Get(s, "weatherBox"); box.Text = "Берлин"; Children<Button>(host).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Найти город").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(300); Snapshot(host, "weather-settings-" + palette, 2);
                    Children<Button>(host).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Берлин, Германия").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); ToastPump(100); Check(WeatherStore.Place() != null && WeatherStore.Place().Region == "Германия", "city not chosen"); Snapshot(host, "weather-chosen-" + palette, 2); }
                finally { s.Close(); WeatherStore.Save(null); }
            }
            WeatherService.Source = real;
            features.Clear(); WeatherService.Fill(null, null);
        }
        static FrameworkElement Plate(FrameworkElement e) { var b = new Border { Child = e, Background = Theme.Menu }; b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity)); b.Arrange(new Rect(b.DesiredSize)); b.UpdateLayout(); return b; }
        // The service itself, for a capital: only whether it answers in the known shape.
        static void WeatherLive()
        {
            var l = WeatherService.Find("Берлин").Result; Check(l.Count > 0 && l[0].Region.Contains("Германия"), "search"); var f = Forecast.Parse(WeatherService.Source(WeatherService.Address(l[0])).Result, DateTime.UtcNow);
            Check(f.Hours.Count == 48 && f.Dates.Count == 7 && Math.Abs((f.Hours[0].Time - f.Now).TotalHours) < 2, "forecast"); Console.WriteLine("search and forecast OK");
        }
    }
}
#endif
