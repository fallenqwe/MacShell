// The weather in the top bar, from Open-Meteo (https://open-meteo.com, data under CC BY 4.0, free of charge for uses like this one, no key).
// The user chooses the place by its name in the settings. The name typed there goes to the search of Open-Meteo, the forecast is asked for by
// coordinates only, rounded to about a kilometre. Place and forecast are kept encrypted for this Windows account and never get into the log.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace MacShell
{
    class WeatherException : Exception { public WeatherException(string text) : base(text) { } }
    class WeatherPlace
    {
        public string Name = "", Region = "", Zone = ""; /* only from the search, "Europe/Moscow" */ public double Lat, Lon;
        public string At { get { return Lat.ToString("0.##", CultureInfo.InvariantCulture) + "," + Lon.ToString("0.##", CultureInfo.InvariantCulture); } }
    }
    enum Sky { Clear, Few, Cloud, Fog, Drizzle, Rain, Sleet, Snow, Storm }

    // One answer of the service. Times are those of the place.
    class Forecast
    {
        public class Hour { public DateTime Time; public double Temp; public int Code; public bool Day; public int Rain; }
        public class Date { public DateTime Day; public int Code; public double Min, Max; public int Rain; }
        public double Temp, Feels, Wind; public int Code, Damp; public bool Day; public TimeSpan Offset; public DateTime Taken; // Taken: UTC
        public List<Hour> Hours = new List<Hour>(); public List<Date> Dates = new List<Date>();
        public DateTime Now { get { return DateTime.UtcNow + Offset; } }
        public bool Old { get { return DateTime.UtcNow - Taken > TimeSpan.FromHours(3) || DateTime.UtcNow < Taken.AddMinutes(-5); } }

        public static Sky Kind(int code)
        {
            if (code <= 0) return Sky.Clear; if (code <= 2) return Sky.Few; if (code == 45 || code == 48) return Sky.Fog; if (code == 56 || code == 57 || code == 66 || code == 67) return Sky.Sleet;
            if (code >= 51 && code <= 55) return Sky.Drizzle; if (code >= 61 && code <= 65 || code >= 80 && code <= 82) return Sky.Rain; if (code >= 71 && code <= 77 || code == 85 || code == 86) return Sky.Snow; return code >= 95 ? Sky.Storm : Sky.Cloud;
        }
        public static string Words(int code)
        {
            switch (code)
            {
                case 0: return "Ясно"; case 1: return "Почти ясно"; case 2: return "Переменная облачность"; case 3: return "Пасмурно"; case 45: return "Туман"; case 48: return "Туман с изморозью";
                case 51: case 53: case 55: return "Морось"; case 56: case 57: return "Ледяная морось"; case 61: return "Небольшой дождь"; case 63: return "Дождь"; case 65: return "Сильный дождь"; case 66: case 67: return "Ледяной дождь";
                case 71: return "Небольшой снег"; case 73: return "Снег"; case 75: return "Сильный снег"; case 77: return "Снежная крупа"; case 80: case 81: return "Ливень"; case 82: return "Сильный ливень"; case 85: case 86: return "Снегопад";
                case 95: return "Гроза"; case 96: case 99: return "Гроза с градом"; default: return "Облачно";
            }
        }
        public static string Degrees(double t) { double r = Math.Round(t, MidpointRounding.AwayFromZero); return (r < 0 ? "\u2212" : "") + Math.Abs(r).ToString("0") + "°"; }

        // Throws on an answer of another shape.
        public static Forecast Parse(string json, DateTime taken)
        {
            var d = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = WeatherService.MaxBytes }.DeserializeObject(json); var c = (Dictionary<string, object>)d["current"]; var f = new Forecast { Taken = taken, Offset = TimeSpan.FromSeconds(Number(d["utc_offset_seconds"])) };
            if (Math.Abs(f.Offset.TotalHours) > 15) throw new FormatException(); f.Temp = Number(c["temperature_2m"]); f.Feels = Number(c["apparent_temperature"]); f.Wind = Number(c["wind_speed_10m"]); f.Damp = (int)Number(c["relative_humidity_2m"]); f.Code = (int)Number(c["weather_code"]); f.Day = Number(c["is_day"]) > 0;
            var h = (Dictionary<string, object>)d["hourly"]; object[] time = Row(h, "time"), temp = Row(h, "temperature_2m"), code = Row(h, "weather_code"), day = Row(h, "is_day"), rain = Row(h, "precipitation_probability");
            for (int i = 0; i < time.Length; i++) if (temp[i] != null && code[i] != null) f.Hours.Add(new Hour { Time = At(time[i]), Temp = Number(temp[i]), Code = (int)Number(code[i]), Day = day[i] == null || Number(day[i]) > 0, Rain = rain[i] == null ? 0 : (int)Number(rain[i]) });
            h = (Dictionary<string, object>)d["daily"]; time = Row(h, "time"); code = Row(h, "weather_code"); object[] max = Row(h, "temperature_2m_max"), min = Row(h, "temperature_2m_min"); rain = Row(h, "precipitation_probability_max");
            for (int i = 0; i < time.Length; i++) if (max[i] != null && min[i] != null && code[i] != null) f.Dates.Add(new Date { Day = At(time[i]).Date, Code = (int)Number(code[i]), Max = Number(max[i]), Min = Number(min[i]), Rain = rain[i] == null ? 0 : (int)Number(rain[i]) });
            return f;
        }
        static object[] Row(Dictionary<string, object> d, string k) { return (object[])d[k]; }
        static double Number(object o) { if (o == null) throw new FormatException(); double v = Convert.ToDouble(o, CultureInfo.InvariantCulture); if (double.IsNaN(v) || double.IsInfinity(v) || Math.Abs(v) > 1e6) throw new FormatException(); return v; }
        static DateTime At(object o) { return DateTime.Parse((string)o, CultureInfo.InvariantCulture, DateTimeStyles.None); }
    }

    static class WeatherStore
    {
        static string PlaceFile { get { return Path.Combine(Log.Dir, "weather.dat"); } }
        static string LastFile { get { return Path.Combine(Log.Dir, "weather-last.dat"); } }
        public static DateTime Stamp() { try { return File.GetLastWriteTimeUtc(PlaceFile); } catch (Exception) { return DateTime.MinValue; } }
        public static WeatherPlace Place()
        {
            var a = Read(PlaceFile); double lat, lon; if (a == null || a.Length != 4 || a[0].Length == 0 || !Coordinate(a[2], 90, out lat) || !Coordinate(a[3], 180, out lon)) return null;
            return new WeatherPlace { Name = a[0], Region = a[1], Lat = lat, Lon = lon };
        }
        static bool Coordinate(string s, double most, out double v) { return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && Math.Abs(v) <= most; }
        // null: no place any more.
        public static void Save(WeatherPlace p)
        {
            if (p == null) { File.Delete(PlaceFile); File.Delete(LastFile); return; }
            Write(PlaceFile, Plain(p.Name), Plain(p.Region), p.Lat.ToString("R", CultureInfo.InvariantCulture), p.Lon.ToString("R", CultureInfo.InvariantCulture));
        }
        static string Plain(string s) { return (s ?? "").Replace('\n', ' ').Replace('\r', ' '); }
        public static Forecast Last(WeatherPlace p)
        {
            var a = Read(LastFile); long t; if (a == null || a.Length != 3 || a[0] != p.At || !long.TryParse(a[1], out t)) return null;
            try { return Forecast.Parse(a[2], new DateTime(t, DateTimeKind.Utc)); } catch (Exception) { return null; }
        }
        public static bool Keep(WeatherPlace p, string json, DateTime taken, DateTime stamp)
        {
            Write(LastFile, p.At, taken.Ticks.ToString(), Plain(json));
            if (Stamp() == stamp) return true;
            File.Delete(LastFile); return false; // Settings changed the city during the write.
        }
        static string[] Read(string file)
        {
            try { string s = Exchange.Read(file); return string.IsNullOrEmpty(s) ? null : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)).Split('\n'); }
            catch (Exception e) { Log.Write("weather: the saved data cannot be read: " + e.GetType().Name); return null; }
        }
        static void Write(string file, params string[] a) { Exchange.Write(file, Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(string.Join("\n", a)), null, DataProtectionScope.CurrentUser)), false); }
    }

    static class WeatherService
    {
        // Not deflate: the service sends it in the form with a header, which .NET Framework does not read.
        internal const int MaxBytes = 1024 * 1024; static readonly TimeSpan Every = TimeSpan.FromMinutes(30);
        static readonly Lazy<HttpClient> client = new Lazy<HttpClient>(delegate
        {
            var c = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false, SslProtocols = System.Security.Authentication.SslProtocols.Tls12, AutomaticDecompression = DecompressionMethods.GZip }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = MaxBytes };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MacShell/" + UpdateRelease.NameOf(UpdateRelease.Installed) + " (https://github.com/fallenqwe/MacShell)"); return c;
        });
        internal static Func<string, Task<string>> Source = Fetch; // tests replace it
        static async Task<string> Fetch(string url)
        {
            try
            {
                using (var r = await client.Value.GetAsync(url).ConfigureAwait(false)) { if (r.StatusCode != HttpStatusCode.OK) throw new WeatherException("Служба погоды сейчас не отвечает."); return Encoding.UTF8.GetString(await r.Content.ReadAsByteArrayAsync().ConfigureAwait(false)); }
            }
            catch (HttpRequestException) { throw new WeatherException("Нет связи со службой погоды."); } // its own text may name the address
            catch (TaskCanceledException) { throw new WeatherException("Служба погоды слишком долго не отвечает."); }
        }

        public static async Task<List<WeatherPlace>> Find(string name)
        {
            name = (name ?? "").Trim(); var l = new List<WeatherPlace>(); if (name.Length < 2) return l; if (name.Length > 80) name = name.Substring(0, 80);
            string json = await Source("https://geocoding-api.open-meteo.com/v1/search?name=" + Uri.EscapeDataString(name) + "&count=8&language=ru&format=json").ConfigureAwait(false);
            var d = (Dictionary<string, object>)new JavaScriptSerializer { MaxJsonLength = MaxBytes }.DeserializeObject(json); object o; if (!d.TryGetValue("results", out o) || !(o is object[])) return l;
            foreach (var i in ((object[])o).OfType<Dictionary<string, object>>())
            {
                Func<string, string> t = k => { object v; return i.TryGetValue(k, out v) ? v as string ?? "" : ""; }; if (t("name") == "") continue;
                object a, b; if (!i.TryGetValue("latitude", out a) || a == null || !i.TryGetValue("longitude", out b) || b == null) continue;
                double lat = Convert.ToDouble(a, CultureInfo.InvariantCulture), lon = Convert.ToDouble(b, CultureInfo.InvariantCulture);
                if (!(Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180)) continue;
                l.Add(new WeatherPlace { Name = t("name"), Zone = t("timezone"), Region = string.Join(", ", new[] { t("admin1"), t("country") }.Where(s => s != "" && s != t("name")).Distinct()), Lat = lat, Lon = lon });
            }
            return l;
        }
        internal static string Address(WeatherPlace p)
        {
            var a = p.At.Split(','); return "https://api.open-meteo.com/v1/forecast?latitude=" + a[0] + "&longitude=" + a[1] + "&current=temperature_2m,apparent_temperature,weather_code,is_day,relative_humidity_2m,wind_speed_10m"
                + "&hourly=temperature_2m,weather_code,is_day,precipitation_probability&daily=weather_code,temperature_2m_max,temperature_2m_min,precipitation_probability_max&forecast_days=7&forecast_hours=48&wind_speed_unit=ms&timezone=auto";
        }

        // ---------------------------------------------------------------- state, on the thread of the bar
        public static WeatherPlace Place { get; private set; } public static Forecast Now { get; private set; } public static bool Asking { get; private set; } public static bool Failed { get; private set; }
        public static event Action Changed;
        static DateTime stamp = DateTime.MaxValue, next; static int looked, seq, tries;
        // Often, by the bar while the function is on.
        public static void Tick()
        {
            if (stamp != DateTime.MaxValue && unchecked((uint)(Environment.TickCount - looked)) < 1500) return; looked = Environment.TickCount;
            var s = WeatherStore.Stamp(); if (s != stamp) { stamp = s; seq++; Asking = Failed = false; tries = 0; next = DateTime.MinValue; Place = WeatherStore.Place(); Now = Place == null ? null : WeatherStore.Last(Place); if (Now != null && !Now.Old) next = Now.Taken + Every; Tell(); }
            if (Place != null && !Asking && (DateTime.UtcNow >= next || next - DateTime.UtcNow > Every)) Ask(); // also after the clock was set back
        }
        // The network is back, or the user looks at it.
        public static void Hurry(bool looking = false) { if (Failed || looking && Now != null && DateTime.UtcNow - Now.Taken > TimeSpan.FromMinutes(10)) { if (DateTime.UtcNow < next && !Asking) next = DateTime.MinValue; } }
        static async void Ask()
        {
            int mine = seq; var p = Place; Asking = true; Forecast f = null; string json = null; var taken = DateTime.UtcNow;
            try { json = await Task.Run(() => Source(Address(p))); f = Forecast.Parse(json, taken); }
            catch (WeatherException) { } catch (Exception e) { Log.Write("weather: " + e.GetType().Name); }
            if (mine != seq) return; Asking = false;
            // Settings may have removed the city since the last tick. Do not recreate its file.
            if (WeatherStore.Stamp() != stamp) { stamp = DateTime.MaxValue; return; }
            if (f == null) { Failed = true; next = DateTime.UtcNow.AddMinutes(Math.Min(30, 1 << Math.Min(5, tries++))); }
            else
            {
                try { if (!WeatherStore.Keep(p, json, taken, stamp)) { stamp = DateTime.MaxValue; return; } }
                catch (Exception e) { Log.Write("weather: not kept: " + e.GetType().Name); }
                Failed = false; tries = 0; Now = f; next = taken + Every;
            }
            Tell();
        }
        static void Tell() { if (Changed != null) Changed(); }
        internal static void Fill(WeatherPlace p, Forecast f, bool failed = false) { Place = p; Now = f; Failed = failed; Tell(); } // for pictures
    }

    // Drawn here: the icon font of Windows has only a few of them. In one colour for the bar, in several for the panel.
    class WeatherIcon : FrameworkElement
    {
        static readonly Brush Sun = Theme.Frozen(255, 255, 196, 0); static readonly Tone Moon = Theme.Duo(0xFFB0BEFF, 0xFF6F7FE0), Water = Theme.Duo(0xFF5AC8FA, 0xFF0A84D6), Fluff = Theme.Duo(0xFFE4E6EC, 0xFF8E95A3), Bolt = Theme.Duo(0xFFFFD60A, 0xFFE09A00);
        static readonly Geometry cloud = Cloud(0), wide = Cloud(1.3), moon = Crescent(), bolt = Shape("M12.6,14 L8.6,19.4 L11.4,19.4 L10.2,23.6 L15,17.8 L12.1,17.8 L13.6,14 Z");
        Sky sky; bool day; readonly bool plain;
        public WeatherIcon(Sky sky, bool day, double size, bool plain = false) { this.sky = sky; this.day = day; this.plain = plain; Width = Height = size; VerticalAlignment = VerticalAlignment.Center; IsHitTestVisible = false; }
        public void Show(Sky s, bool d) { if (s == sky && d == day) return; sky = s; day = d; InvalidateVisual(); }
        static Geometry Shape(string s) { var g = Geometry.Parse(s); g.Freeze(); return g; }
        static Geometry Cloud(double more)
        {
            Geometry g = new RectangleGeometry(new Rect(7 - more, 9.5 - more, 11 + 2 * more, 7 + 2 * more), 3.5 + more, 3.5 + more); foreach (var c in new[] { new { X = 7.2, Y = 12.6, R = 3.9 }, new { X = 12.3, Y = 9.6, R = 5.1 }, new { X = 17.4, Y = 12.9, R = 3.6 } }) g = Geometry.Combine(g, new EllipseGeometry(new Point(c.X, c.Y), c.R + more, c.R + more), GeometryCombineMode.Union, null);
            g.Freeze(); return g;
        }
        static Geometry Crescent() { var g = Geometry.Combine(new EllipseGeometry(new Point(12, 12), 7.6, 7.6), new EllipseGeometry(new Point(15.8, 9.2), 6.6, 6.6), GeometryCombineMode.Exclude, null); g.Freeze(); return g; }
        protected override void OnRender(DrawingContext dc)
        {
            double k = ActualWidth / 24; if (k <= 0) return; dc.PushTransform(new ScaleTransform(k, k)); Brush ink = Theme.Text, body = plain ? ink : Fluff, drop = plain ? ink : (Brush)Water; Brush light = plain ? ink : day ? Sun : (Brush)Moon;
            if (sky == Sky.Clear) Disc(dc, light, 12, 12, 1);
            else
            {
                bool few = sky == Sky.Few, wet = sky != Sky.Few && sky != Sky.Cloud;
                if (few) { var whole = new RectangleGeometry(new Rect(-4, -4, 32, 32)); var behind = wide.Clone(); behind.Transform = new TranslateTransform(-1.2, 3.6); dc.PushClip(Geometry.Combine(whole, behind, GeometryCombineMode.Exclude, null)); Disc(dc, light, 16.6, 7.6, 0.72); dc.Pop(); }
                dc.PushTransform(new TranslateTransform(few ? -1.2 : 0, few ? 3.6 : wet ? -2.6 : 0.6)); dc.DrawGeometry(body, null, cloud); dc.Pop();
                var p = new Pen(drop, 1.7) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                if (sky == Sky.Rain) foreach (double x in new[] { 8.2, 12.6, 17 }) dc.DrawLine(p, new Point(x, 17), new Point(x - 1.7, 21.6));
                else if (sky == Sky.Drizzle) foreach (double x in new[] { 7.8, 12.2, 16.6 }) dc.DrawLine(p, new Point(x, x == 12.2 ? 19.4 : 17), new Point(x - 0.6, x == 12.2 ? 21 : 18.6));
                else if (sky == Sky.Snow || sky == Sky.Sleet) { Brush flake = plain || sky == Sky.Sleet ? drop : Theme.Text; dc.DrawEllipse(flake, null, new Point(7.4, 18), 1.25, 1.25); if (sky == Sky.Sleet) dc.DrawLine(p, new Point(12.8, 17), new Point(11.2, 21.6)); else dc.DrawEllipse(flake, null, new Point(12, 20.8), 1.25, 1.25); dc.DrawEllipse(flake, null, new Point(16.6, 18), 1.25, 1.25); }
                else if (sky == Sky.Fog) { var mist = new Pen(body, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; dc.DrawLine(mist, new Point(5, 17.6), new Point(19, 17.6)); dc.DrawLine(mist, new Point(7.5, 21), new Point(16.5, 21)); }
                else if (sky == Sky.Storm) dc.DrawGeometry(plain ? ink : Bolt, null, bolt);
            }
            dc.Pop();
        }
        void Disc(DrawingContext dc, Brush b, double x, double y, double s)
        {
            dc.PushTransform(new MatrixTransform(s, 0, 0, s, x - 12 * s, y - 12 * s));
            if (!day) dc.DrawGeometry(b, null, moon);
            else { dc.DrawEllipse(b, null, new Point(12, 12), 4.7, 4.7); var p = new Pen(b, 1.8) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }; for (int i = 0; i < 8; i++) { double a = i * Math.PI / 4, c = Math.Cos(a), n = Math.Sin(a); dc.DrawLine(p, new Point(12 + 7.7 * c, 12 + 7.7 * n), new Point(12 + 9.7 * c, 12 + 9.7 * n)); } }
            dc.Pop();
        }
    }

    // Under the button in the bar: the place, now, the next hours and the next days.
    static class WeatherView
    {
        const double Width = 330; static readonly CultureInfo ru = CultureInfo.GetCultureInfo("ru-RU");
        static MacText Say(string s, double size = 13, FontWeight? w = null, Brush b = null) { var t = MenuBarModule.Label(s, size, w); if (b != null) t.Foreground = b; return t; }
        public static Border Panel(Action settings, Action source)
        {
            var p = new StackPanel { Margin = new Thickness(16, 13, 16, 12), Width = Width }; var place = WeatherService.Place; var f = WeatherService.Now;
            if (place == null)
            {
                p.Children.Add(Say("Погода", 15, FontWeights.SemiBold)); var t = Say("Выберите город, и здесь появится прогноз на неделю.", 13, null, Theme.SubText); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 4, 0, 11); p.Children.Add(t);
                p.Children.Add(Push("Выбрать город…", settings, true)); return new Border { Child = p };
            }
            var name = Say(place.Name, 16, FontWeights.SemiBold); name.TextTrimming = TextTrimming.CharacterEllipsis; name.TipWhenTrimmed = true; p.Children.Add(name);
            if (place.Region != "") { var r = Say(place.Region, 12, null, Theme.SubText); r.TextTrimming = TextTrimming.CharacterEllipsis; r.TipWhenTrimmed = true; r.Margin = new Thickness(0, 1, 0, 0); p.Children.Add(r); }
            if (f == null) { var t = Say(WeatherService.Failed ? "Не получилось узнать погоду. MacShell попробует ещё раз сам." : "Узнаю погоду…", 13, null, Theme.SubText); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 12, 0, 12); p.Children.Add(t); Foot(p, null, settings, source); return new Border { Child = p }; }

            var now = new DockPanel { Margin = new Thickness(0, 8, 0, 0) }; var icon = new WeatherIcon(Forecast.Kind(f.Code), f.Day, 52); now.Children.Add(icon); var big = Say(Forecast.Degrees(f.Temp), 40, FontWeights.Light); big.Margin = new Thickness(12, -4, 14, 0); now.Children.Add(big);
            var words = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; var sky = Say(Forecast.Words(f.Code), 13, FontWeights.SemiBold); sky.TextWrapping = TextWrapping.Wrap; words.Children.Add(sky);
            words.Children.Add(Say("Ощущается как " + Forecast.Degrees(f.Feels), 12, null, Theme.SubText)); words.Children.Add(Say("Ветер " + Math.Round(f.Wind) + " м/с, влажность " + f.Damp + " %", 12, null, Theme.SubText)); now.Children.Add(words); p.Children.Add(now);

            var here = f.Now; var hours = f.Hours.Where(h => h.Time > here).Where((h, i) => i % 3 == 0).Take(8).ToList();
            if (hours.Count == 8)
            {
                Rule(p); var g = new Grid(); for (int i = 0; i < 8; i++) { g.ColumnDefinitions.Add(new ColumnDefinition()); var h = hours[i]; var c = new StackPanel(); var t = Say(h.Time.ToString("HH:mm"), 11, null, Theme.SubText); t.HorizontalAlignment = HorizontalAlignment.Center; c.Children.Add(t); var w = new WeatherIcon(Forecast.Kind(h.Code), h.Day, 22) { Margin = new Thickness(0, 5, 0, 4), HorizontalAlignment = HorizontalAlignment.Center }; c.Children.Add(w); t = Say(Forecast.Degrees(h.Temp), 12.5, FontWeights.SemiBold); t.HorizontalAlignment = HorizontalAlignment.Center; c.Children.Add(t); Grid.SetColumn(c, i); g.Children.Add(c); }
                p.Children.Add(g);
            }
            var days = f.Dates.Where(d => d.Day >= here.Date).ToList();
            if (days.Count > 0)
            {
                Rule(p); double low = days.Min(d => d.Min), high = days.Max(d => d.Max);
                foreach (var d in days)
                {
                    var g = new Grid { Height = 27 }; foreach (double w in new[] { 92.0, 28, 44, 34, 0, 36 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w == 0 ? new GridLength(1, GridUnitType.Star) : new GridLength(w) });
                    string day = d.Day == here.Date ? "Сегодня" : ru.TextInfo.ToUpper(ru.DateTimeFormat.GetAbbreviatedDayName(d.Day.DayOfWeek).Substring(0, 1)) + ru.DateTimeFormat.GetAbbreviatedDayName(d.Day.DayOfWeek).Substring(1) + ", " + d.Day.ToString("d MMM", ru).TrimEnd('.');
                    Put(g, Say(day, 13, d.Day == here.Date ? FontWeights.SemiBold : FontWeights.Normal), 0); Put(g, new WeatherIcon(Forecast.Kind(d.Code), true, 22), 1); if (d.Rain >= 10) { var r = Say(d.Rain + " %", 11, FontWeights.SemiBold, Theme.AccentText); r.Margin = new Thickness(6, 0, 0, 0); Put(g, r, 2); }
                    var a = Say(Forecast.Degrees(d.Min), 13, null, Theme.SubText); a.HorizontalAlignment = HorizontalAlignment.Right; Put(g, a, 3); Put(g, new Span(low, high, d.Min, d.Max) { Margin = new Thickness(9, 0, 9, 0) }, 4); var b = Say(Forecast.Degrees(d.Max), 13, FontWeights.SemiBold); b.HorizontalAlignment = HorizontalAlignment.Right; Put(g, b, 5);
                    AutomationProperties.SetName(g, day + ": " + Forecast.Words(d.Code) + ", от " + Forecast.Degrees(d.Min) + " до " + Forecast.Degrees(d.Max)); p.Children.Add(g);
                }
            }
            Foot(p, f, settings, source); return new Border { Child = p };
        }
        static void Put(Grid g, FrameworkElement e, int column) { Grid.SetColumn(e, column); g.Children.Add(e); }
        static void Rule(StackPanel p) { p.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(0, 11, 0, 10) }); }
        static FrameworkElement Push(string text, Action run, bool main = false) { var b = new MenuBarModule.FlatButton(MenuBarModule.Label(text, main ? 13 : 12), new Thickness(main ? 13 : 7, main ? 5 : 3, main ? 13 : 7, main ? 5 : 3), Theme.ControlRadius) { HorizontalAlignment = HorizontalAlignment.Left }; if (main) b.NormalBrush = Theme.Card; AutomationProperties.SetName(b, text); b.Click += delegate { run(); }; return b; }
        static void Foot(StackPanel p, Forecast f, Action settings, Action source)
        {
            Rule(p); if (f != null)
            {
                var at = f.Taken.ToLocalTime(); string when = (at.Date == DateTime.Today ? "в " : at.ToString("d MMMM", ru) + " в ") + at.ToString("HH:mm"); var t = Say((WeatherService.Failed || f.Old ? "Нет связи. Последние данные получены " : "Обновлено ") + when, 12, null, Theme.SubText); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 0, 0, 5); p.Children.Add(t);
            }
            var row = new DockPanel { Margin = new Thickness(-7, 0, -7, 0) }; var city = Push("Изменить город…", settings); DockPanel.SetDock(city, Dock.Left); row.Children.Add(city); var from = Push("Данные Open-Meteo", source); from.HorizontalAlignment = HorizontalAlignment.Right; row.Children.Add(from); p.Children.Add(row);
        }
        // From the coldest to the warmest of the week, and what of it this day has.
        class Span : FrameworkElement
        {
            readonly double a, b; public Span(double low, double high, double min, double max) { double w = Math.Max(1, high - low); a = (min - low) / w; b = (max - low) / w; Height = 4; VerticalAlignment = VerticalAlignment.Center; }
            static readonly Brush fill = Make(); static Brush Make() { var g = new LinearGradientBrush(Color.FromRgb(0x5A, 0xC8, 0xFA), Color.FromRgb(0xFF, 0xB3, 0x40), 0) { MappingMode = BrushMappingMode.RelativeToBoundingBox }; g.Freeze(); return g; }
            protected override void OnRender(DrawingContext dc) { double w = ActualWidth, h = ActualHeight; if (w < h) return; dc.DrawRoundedRectangle(Theme.Inactive, null, new Rect(0, 0, w, h), h / 2, h / 2); double x = Math.Min(a * w, w - h), r = Math.Max(h, b * w - x); dc.DrawRoundedRectangle(fill, null, new Rect(x, 0, Math.Min(r, w - x), h), h / 2, h / 2); }
        }
    }
}
