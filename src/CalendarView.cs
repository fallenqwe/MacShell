// The events in the notification centre, and the cards that remind of them. What they say is private, see Calendar.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    static class CalendarView
    {
        static readonly CultureInfo Ru = NotesWindow.Ru;
        static readonly Tone[] Colours = { Theme.Duo(0xFF2A94FF, 0xFF007AFF), Theme.Duo(0xFF30D158, 0xFF28A745), Theme.Duo(0xFFFF9F0A, 0xFFF08C00), Theme.Duo(0xFFBF5AF2, 0xFFAF52DE), Theme.Duo(0xFFFF6482, 0xFFFF2D55), Theme.Duo(0xFF64D2FF, 0xFF0AA0C8), Theme.Duo(0xFFFFD60A, 0xFFD0A800), Theme.Duo(0xFFAC8E68, 0xFF8F7350) };
        public static Brush Colour(int calendar) { return Colours[calendar % Colours.Length]; }
        static string Clock(DateTime t) { return t.ToString("HH:mm", CultureInfo.InvariantCulture); }

        public static string DayName(DateTime day, DateTime today)
        {
            string s = day.ToString(day.Year == today.Year ? "d MMMM" : "d MMMM yyyy", Ru); int d = (int)(day - today).TotalDays;
            return d == 0 ? "Сегодня" : d == 1 ? "Завтра, " + s : d == -1 ? "Вчера, " + s : s + ", " + day.ToString("dddd", Ru);
        }
        // When it takes place, seen from one day.
        public static string When(CalEvent e, DateTime day)
        {
            if (e.AllDay) return e.End - e.Start > TimeSpan.FromDays(1) && e.End > day.AddDays(1) ? "весь день, до " + e.End.AddDays(-1).ToString("d MMMM", Ru) : "весь день";
            bool before = e.Start < day, after = e.End > day.AddDays(1); if (before && after) return "весь день"; if (before) return "до " + Clock(e.End); if (after) return "с " + Clock(e.Start);
            return e.End == e.Start ? Clock(e.Start) : Clock(e.Start) + "–" + Clock(e.End);
        }
        public static string Title(CalEvent e) { return e.Title.Length > 0 ? e.Title : "Без названия"; }
        public static void Open(DateTime day) { MenuBarModule.Launch("https://calendar.google.com/calendar/r/day/" + day.ToString("yyyy'/'M'/'d", CultureInfo.InvariantCulture)); }

        // The things to do on one day.
        public static StackPanel Day(DateTime day, IEnumerable<CalEvent> events, DateTime now, Action<CalEvent> open)
        {
            var p = new StackPanel(); var l = events.Where(e => e.On(day)).OrderBy(e => !e.AllDay).ThenBy(e => e.Start).ToList();
            foreach (var e in l)
            {
                string when = When(e, day), title = Title(e); bool over = !e.AllDay && e.End <= now && e.Start < now;
                var t = MenuBarModule.Label(title, 12.5, FontWeights.Medium); t.TextTrimming = TextTrimming.CharacterEllipsis; t.TipWhenTrimmed = true;
                var w = MenuBarModule.Label(e.Place.Length > 0 ? when + " · " + e.Place : when, 11.5); w.Foreground = Theme.SubText; w.TextTrimming = TextTrimming.CharacterEllipsis; w.Margin = new Thickness(0, 1, 0, 0);
                var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = Colour(e.Calendar), Margin = new Thickness(0, 1, 9, 1) }; DockPanel.SetDock(bar, Dock.Left);
                var row = new MenuBarModule.FlatButton(new DockPanel { Children = { bar, new StackPanel { Children = { t, w } } } }, new Thickness(7, 4, 7, 4), 6) { HorizontalContentAlignment = HorizontalAlignment.Stretch, Opacity = over ? 0.55 : 1 };
                AutomationProperties.SetName(row, title + ", " + when + ", показать событие"); var one = e; row.Click += delegate { open(one); }; p.Children.Add(row);
            }
            return p;
        }
        public static MacText Say(string text) { var t = MenuBarModule.Label(text, 12.5); t.Foreground = Theme.SubText; t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(7, 4, 7, 4); return t; }

        // A sheet of a calendar with the day on it.
        public static ImageSource Sheet(DateTime day)
        {
            var g = new DrawingGroup();
            using (var dc = g.Open())
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, 38, 38), 9, 9)); dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 38, 38)); dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x30)), null, new Rect(0, 0, 38, 11));
                var t = new MacLine(day.Day.ToString(CultureInfo.InvariantCulture), Theme.Font, 20, FontWeights.Medium, Brushes.Black); t.Draw(dc, new Point((38 - t.Width) / 2, 11 + (27 - t.Height) / 2)); dc.Pop();
            }
            g.Freeze(); var i = new DrawingImage(g); i.Freeze(); return i;
        }
    }

    // Decides when to remind, and shows the cards. An event may have its own reminders; the others get the one from the settings.
    class CalendarReminders : IDisposable
    {
        internal class One
        {
            public CalEvent Event; public DateTime AtUtc;
            public DateTime At { get { return ICal.Wall(AtUtc); } }
            string key;
            public string Key { get { return key ?? (key = Event.Id + "|" + Event.StartUtc.Ticks + "|" + AtUtc.Ticks); } }
            public string Token { get { using (var hash = SHA256.Create()) return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(Key))); } }
        }
        const int Stay = 30000, Cards = 3; // longer than a message: it may be about something in ten minutes
        List<One> plan = new List<One>(); readonly List<One> waiting = new List<One>(); readonly Dictionary<string, DateTime> done = new Dictionary<string, DateTime>();
        readonly Dictionary<BannerWindow, string> cards = new Dictionary<BannerWindow, string>(); readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        DateTime last, startup; bool first = true, asking, disposed;
        // The first line is the original UTC checkpoint. Only hashes of reminders still awaiting delivery follow it.
        readonly HashSet<string> resume = new HashSet<string>();
        static string FileName { get { return Path.Combine(Log.Dir, "calendar.txt"); } }
        public CalendarReminders()
        {
            last = DateTime.UtcNow;
            try
            {
                var lines = (Exchange.Read(FileName) ?? "").Split('\n'); long t;
                if (!long.TryParse(lines[0], NumberStyles.None, CultureInfo.InvariantCulture, out t) || t >= last.Ticks) return;
                last = new DateTime(t, DateTimeKind.Utc); resume.UnionWith(lines.Skip(1).Where(s => s.Length == 44));
            }
            catch (Exception) { }
        }
        void Keep()
        {
            try
            {
                var lines = new[] { last.Ticks.ToString(CultureInfo.InvariantCulture) }.Concat(resume.Union(waiting.Select(o => o.Token)));
                Exchange.Write(FileName, string.Join("\n", lines), false, false);
            }
            catch (Exception) { }
        }

        internal static List<One> Times(IEnumerable<CalEvent> events, int minutes)
        {
            var l = new List<One>(); if (minutes < 0) return l;
            foreach (var e in events) if (e.AlarmsUtc.Count > 0) l.AddRange(e.AlarmsUtc.Distinct().Select(a => new One { Event = e, AtUtc = a })); else if (!e.AllDay) l.Add(new One { Event = e, AtUtc = e.StartUtc.AddMinutes(-minutes) });
            return l.OrderBy(o => o.AtUtc).ToList();
        }
        static DateTime Deadline(One o) { return o.Event.AllDay ? ICal.Utc(o.Event.End) : o.AtUtc > o.Event.StartUtc ? o.AtUtc.AddMinutes(10) : o.Event.StartUtc.AddMinutes(2); }
        static bool Late(One o, DateTime utc) { return o.Event.AllDay ? utc >= Deadline(o) : utc > Deadline(o); }
        public void Plan(List<CalEvent> events, DateTime now, bool complete = true)
        {
            minutes = Features.Config.CalendarRemind; plan = Times(events, minutes); var utc = ICal.Utc(now);
            // A calendar can go offline and return. Remember a shown alarm until it can no longer fire.
            foreach (var k in done.Where(p => p.Value < utc).Select(p => p.Key).ToList()) done.Remove(k);
            // An organiser can change a meeting link without moving the event. Keep queue order, replace its contents.
            if (waiting.Count > 0 || cards.Count > 0)
            {
                var fresh = plan.ToLookup(o => o.Key);
                // This includes a banner hidden temporarily while the centre is open.
                foreach (var c in cards.Where(p => !fresh.Contains(p.Value)).Select(p => p.Key).ToList()) { cards.Remove(c); c.Dispose(); }
                for (int i = waiting.Count - 1; i >= 0; i--)
                {
                    var entry = fresh[waiting[i].Key].FirstOrDefault();
                    if (entry == null) waiting.RemoveAt(i); else waiting[i] = entry;
                }
            }
            // The first list: what was due before the last run ended has been shown then. Later: an event just added gets its reminder at once only if it is near.
            if (first) startup = last; // keep the original checkpoint until all calendars have answered
            var pending = new HashSet<string>(waiting.Select(o => o.Key));
            foreach (var o in plan.Where(x => x.AtUtc <= last && (x.AtUtc <= startup || x.Event.AllDay || x.Event.StartUtc > utc.AddHours(1))))
                if (!Late(o, utc) && !pending.Contains(o.Key) && (resume.Count == 0 || !resume.Contains(o.Token))) done[o.Key] = Deadline(o);
            if (complete) startup = DateTime.MinValue;
            if (complete && resume.Count > 0) resume.IntersectWith(plan.Where(o => o.AtUtc <= last && !Late(o, utc)).Select(o => o.Token));
            first = false; Keep();
        }
        int minutes = int.MinValue; // the setting that the plan was made with
        // What has become due since the last time.
        internal List<One> Due(DateTime now)
        {
            var utc = ICal.Utc(now); var pending = new HashSet<string>(waiting.Select(o => o.Key));
            var l = plan.Where(o => o.AtUtc <= utc && !Late(o, utc) && !done.ContainsKey(o.Key) && pending.Add(o.Key)).ToList();
            if (resume.Count > 0) foreach (var o in l) resume.Remove(o.Token);
            last = utc; waiting.AddRange(l);
            if (waiting.RemoveAll(o => Late(o, utc)) > 0 || l.Count > 0) Keep();
            return l;
        }
        public bool Outdated { get { return minutes != Features.Config.CalendarRemind; } }
        public void Tick()
        {
            Due(DateTime.UtcNow); Sweep(); if (waiting.Count == 0 || asking || cards.Count >= Cards) return;
            asking = true; ThreadPool.QueueUserWorkItem(delegate
            {
                bool quiet = false; try { quiet = Quiet.On == true; } catch (Exception) { } // "Do Not Disturb" of Windows; it waits as long as it makes sense
                ui.BeginInvoke(new Action(delegate { asking = false; if (!disposed && !quiet) try { Give(); } catch (Exception e) { Log.Write("calendar card: " + e.GetType().Name); } }));
            });
        }
        void Give()
        {
            if (NotesModule.IsOpen || MonitorInfo.All().Any(m => m.Primary && Shell.IsFullscreen(m))) return; var now = DateTime.Now;
            while (waiting.Count > 0 && cards.Count < Cards)
            {
                var alarm = waiting[0]; var e = alarm.Event; var c = new BannerWindow(null); cards.Add(c, alarm.Key);
                var t0 = new Toast { Key = "", View = "", Sender = "Календарь", Title = CalendarView.Title(e), Body = Say(e, now), Picture = CalendarView.Sheet(e.Start), Stay = Stay, Again = t => { t.Body = Say(e, DateTime.Now); return !Late(alarm, DateTime.UtcNow); }, Click = delegate { NotesModule.Show(e); } };
                var join = CalendarCard.Join(e); if (join != null && join.Meeting) { t0.Buttons.Add("Подключиться · " + join.Host); t0.Verb = delegate { CalendarCard.Browse(join.Url); }; } c.Show(t0, true);
                if (!c.IsOpen) break;
                Shown(e);
            }
        }
        internal void Shown(CalEvent e)
        {
            foreach (var o in waiting.Where(o => o.Event.Id == e.Id && o.Event.StartUtc == e.StartUtc)) done[o.Key] = Deadline(o);
            waiting.RemoveAll(o => done.ContainsKey(o.Key)); Keep();
        }
        internal static string Say(CalEvent e, DateTime now)
        {
            string s; int left = (int)Math.Ceiling((e.StartUtc - ICal.Utc(now)).TotalMinutes), days = (int)(e.Start.Date - now.Date).TotalDays;
            string day = days == 0 ? "Сегодня" : days == 1 ? "Завтра" : e.Start.ToString("d MMMM, dddd", NotesWindow.Ru);
            if (e.AllDay) s = days < 0 ? "Идёт" + ", " + CalendarView.When(e, now.Date) : day + ", " + CalendarView.When(e, e.Start.Date);
            else s = (left < 0 ? "Уже началось" : left == 0 ? "Сейчас" : left < 60 ? "Через " + left + " " + (left % 10 == 1 && left != 11 ? "минуту" : left % 10 >= 2 && left % 10 <= 4 && (left < 12 || left > 14) ? "минуты" : "минут") : day) + ", " + CalendarView.When(e, e.Start.Date);
            return e.Place.Length > 0 ? s + "\n" + e.Place : s;
        }
        void Sweep() { foreach (var c in cards.Keys.Where(c => c.Idle).ToList()) { cards.Remove(c); c.Dispose(); } }
        public void Unload() { plan.Clear(); waiting.Clear(); foreach (var c in cards.Keys) c.Dispose(); cards.Clear(); }
        public void Clear() { Unload(); done.Clear(); resume.Clear(); first = true; last = DateTime.UtcNow; if (File.Exists(FileName)) Keep(); }
        public void Dispose() { disposed = true; if (!first) Keep(); Unload(); }
    }
}
