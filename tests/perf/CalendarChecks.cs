// Google Calendar with invented data: no network, no address of a real person.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace MacShell
{
    static partial class Perf
    {
        const string Secret = "https://calendar.google.com/calendar/ical/anna%40example.com/private-0123456789abcdef0123456789abcdef/basic.ics";
        static string Feed(params string[] events) { return "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:Работа\r\n" + string.Join("", events.Select(e => "BEGIN:VEVENT\r\n" + e.Trim().Replace("\r", "").Replace("\n", "\r\n") + "\r\nEND:VEVENT\r\n")) + "END:VCALENDAR\r\n"; }
        static string Times(string feed, DateTime from, DateTime to) { return string.Join(" ", ICal.Parse(feed, "anna@example.com").Between(from, to).Select(e => e.AllDay ? e.Start.ToString("MMdd") + "-" + e.End.ToString("MMdd") : e.Start.ToString("MMdd'T'HHmm"))); }
        static void Same(string got, string want, string what) { if (got != want) throw new Exception(what + ": " + got + " instead of " + want); }

        static void CalendarChecks()
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            ICal.HereForTests = TimeZoneInfo.FindSystemTimeZoneById("Central European Standard Time"); var y = new DateTime(2026, 1, 1);
            Func<string, int, int, string> at = (e, a, b) => Times(Feed(e), y.AddDays(a), y.AddDays(b));
            // Zones, summer time
            Same(at("DTSTART:20260115T090000Z\nDTEND:20260115T100000Z", 0, 60), "0115T1000", "UTC");
            Same(at("DTSTART;TZID=America/New_York:20260310T100000\nDTEND;TZID=America/New_York:20260310T110000", 0, 365), "0310T1500", "New York is in summer time before Europe");
            Same(at("DTSTART;TZID=Asia/Kolkata:20260115T100000\nDURATION:PT30M", 0, 60), "0115T0530", "half an hour");
            Same(at("DTSTART;TZID=Europe/Moscow:20260327T100000\nDTEND;TZID=Europe/Moscow:20260327T110000\nRRULE:FREQ=DAILY;COUNT=4", 60, 120), "0327T0800 0328T0800 0329T0900 0330T0900", "Moscow has no summer time");
            Same(at("DTSTART;TZID=Europe/Warsaw:20260328T023000\nDTEND;TZID=Europe/Warsaw:20260328T030000\nRRULE:FREQ=DAILY;COUNT=3", 60, 120), "0328T0230 0329T0330 0330T0230", "skipped hour");
            string own = "BEGIN:VCALENDAR\nBEGIN:VTIMEZONE\nTZID:Наш офис\nBEGIN:DAYLIGHT\nTZOFFSETFROM:+0200\nTZOFFSETTO:+0300\nDTSTART:19700329T030000\nRRULE:FREQ=YEARLY;BYMONTH=3;BYDAY=-1SU\nEND:DAYLIGHT\nBEGIN:STANDARD\nTZOFFSETFROM:+0300\nTZOFFSETTO:+0200\nDTSTART:19701025T040000\nRRULE:FREQ=YEARLY;BYMONTH=10;BYDAY=-1SU\nEND:STANDARD\nEND:VTIMEZONE\nBEGIN:VEVENT\nDTSTART;TZID=Наш офис:20260115T100000\nEND:VEVENT\nBEGIN:VEVENT\nDTSTART;TZID=Наш офис:20260715T100000\nEND:VEVENT\nBEGIN:VEVENT\nDTSTART;TZID=Наш офис:20261215T100000\nEND:VEVENT\nEND:VCALENDAR";
            Same(Times(own, y, y.AddDays(365)), "0115T0900 0715T0900 1215T0900", "zone described in the calendar");
            // All day
            Same(at("DTSTART;VALUE=DATE:20260110\nDTEND;VALUE=DATE:20260111", 0, 60), "0110-0111", "a day");
            Same(at("DTSTART;VALUE=DATE:20260110\nDTEND;VALUE=DATE:20260113", 11, 12), "0110-0113", "in the middle of a holiday");
            Same(at("DTSTART;VALUE=DATE:20260110\nDTEND;VALUE=DATE:20260113", 12, 20), "", "after the last day");
            // Repetitions
            Same(at("DTSTART;TZID=Europe/Warsaw:20260105T100000\nRRULE:FREQ=WEEKLY;BYDAY=MO,WE,FR;UNTIL=20260114T090000Z", 0, 60), "0105T1000 0107T1000 0109T1000 0112T1000 0114T1000", "weekly until, inclusive");
            Same(at("DTSTART;TZID=Europe/Warsaw:20260105T100000\nRRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=3", 0, 60), "0105T1000 0119T1000 0202T1000", "every second week");
            Same(at("DTSTART;TZID=Europe/Warsaw:20260106T100000\nRRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=4;BYDAY=TU,SU;WKST=MO", 0, 60), "0106T1000 0111T1000 0120T1000 0125T1000", "week from Monday");
            Same(at("DTSTART;TZID=Europe/Warsaw:20260106T100000\nRRULE:FREQ=WEEKLY;INTERVAL=2;COUNT=4;BYDAY=TU,SU;WKST=SU", 0, 60), "0106T1000 0118T1000 0120T1000 0201T1000", "week from Sunday");
            Same(at("DTSTART;VALUE=DATE:20260131\nRRULE:FREQ=MONTHLY", 0, 180), "0131-0201 0331-0401 0531-0601", "the 31st only where there is one");
            Same(at("DTSTART;VALUE=DATE:20260131\nRRULE:FREQ=MONTHLY;BYMONTHDAY=-1", 0, 100), "0131-0201 0228-0301 0331-0401", "last day of the month");
            Same(at("DTSTART;VALUE=DATE:20260113\nRRULE:FREQ=MONTHLY;BYDAY=2TU", 0, 100), "0113-0114 0210-0211 0310-0311", "second Tuesday");
            Same(at("DTSTART;VALUE=DATE:20260130\nRRULE:FREQ=MONTHLY;BYDAY=-1FR", 0, 100), "0130-0131 0227-0228 0327-0328", "last Friday");
            Same(at("DTSTART;VALUE=DATE:20260130\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1", 0, 100), "0130-0131 0227-0228 0331-0401", "last working day");
            Same(at("DTSTART;VALUE=DATE:19880229\nRRULE:FREQ=YEARLY", 0, 365), "", "29 February, not this year"); Same(at("DTSTART;VALUE=DATE:19880229\nRRULE:FREQ=YEARLY", 730, 1095), "0229-0301", "29 February in 2028");
            Same(at("DTSTART;VALUE=DATE:19900512\nRRULE:FREQ=YEARLY", 0, 365), "0512-0513", "birthday"); Same(at("DTSTART;VALUE=DATE:20201126\nRRULE:FREQ=YEARLY;BYMONTH=11;BYDAY=4TH", 0, 365), "1126-1127", "fourth Thursday of November");
            Same(at("DTSTART;TZID=Europe/Warsaw:20160101T100000\nRRULE:FREQ=DAILY;INTERVAL=3", 0, 7), "0102T1000 0105T1000", "ten years of every third day"); Same(at("DTSTART:20260105T100000Z\nRRULE:FREQ=HOURLY", 0, 60), "0105T1100", "unknown rule: once");
            Same(at("DTSTART;VALUE=DATE:20260105\nRRULE:FREQ=MONTHLY;BYDAY=1MO;BYMONTHDAY=5,12;COUNT=2", 0, 100), "0105-0106", "only the first Monday, not every Monday on the 5th or 12th");
            Same(at("DTSTART;VALUE=DATE:20260105\nRRULE:FREQ=YEARLY;BYDAY=1MO;BYMONTHDAY=5;COUNT=2", 0, 365), "0105-0106", "first Monday of the year");
            // Exceptions
            string week = "UID:a\nDTSTART;TZID=Europe/Warsaw:20260105T100000\nDTEND;TZID=Europe/Warsaw:20260105T110000\nRRULE:FREQ=WEEKLY;COUNT=5\nEXDATE;TZID=Europe/Warsaw:20260112T100000";
            Same(Times(Feed(week, "UID:a\nDTSTART;TZID=Europe/Warsaw:20260120T150000\nRECURRENCE-ID:20260119T090000Z", "UID:a\nSTATUS:CANCELLED\nDTSTART;TZID=Europe/Warsaw:20260126T100000\nRECURRENCE-ID;TZID=Europe/Warsaw:20260126T100000", "UID:b\nDTSTART:20260119T090000Z"), y, y.AddDays(60)), "0105T1000 0119T1000 0120T1500 0202T1000", "deleted, moved and cancelled ones");
            Same(Times(Feed("UID:a\nDTSTART;VALUE=DATE:20260105\nRRULE:FREQ=DAILY;COUNT=4\nEXDATE;VALUE=DATE:20260106", "UID:a\nDTSTART;VALUE=DATE:20260110\nRECURRENCE-ID;VALUE=DATE:20260107"), y, y.AddDays(60)), "0105-0106 0108-0109 0110-0111", "exceptions of all-day events");
            Same(at("STATUS:CANCELLED\nDTSTART:20260105T100000Z", 0, 60), "", "cancelled"); Same(at("DTSTART:20260105T100000Z\nATTENDEE;PARTSTAT=DECLINED;CN=\"A; B: C\":mailto:Anna@example.com", 0, 60), "", "declined"); Same(at("DTSTART:20260105T100000Z\nATTENDEE;PARTSTAT=DECLINED:mailto:joanna@example.com", 0, 60), "0105T1100", "declined by somebody else");
            Same(at("DTSTART:20269905T100000Z", 0, 60) + at("DTSTART:20260105T100000Z\nRDATE:20260108T100000Z", 0, 60), "0105T1100 0108T1100", "damaged one, extra date");
            Same(Times(Feed(week, "UID:a\nSTATUS:CANCELLED\nRECURRENCE-ID:20260119T090000Z"), y, y.AddDays(60)), "0105T1000 0126T1000 0202T1000", "cancelled without a new start");
            // Text
            var one = ICal.Parse(Feed("SUMMARY:Обед\\, потом\\nкофе\\; и\r\n  длинная строка\nLOCATION:Кафе \\\\ 2\nDTSTART:20260105T100000Z\nBEGIN:VALARM\nACTION:DISPLAY\nTRIGGER:-P0DT0H30M0S\nEND:VALARM\nBEGIN:VALARM\nACTION:EMAIL\nTRIGGER:-P1D\nEND:VALARM")); var e1 = one.Between(y, y.AddDays(9)).Single();
            Same(one.Name + "|" + e1.Title + "|" + e1.Place, "Работа|Обед, потом кофе; и длинная строка|Кафе \\ 2", "text"); Same(string.Join(",", e1.Alarms.Select(a => a.ToString("MMdd'T'HHmm"))), "0105T1030", "own reminder");
            foreach (string wrong in new[] { "", "<html></html>", Feed("DTSTART:20260105T100000Z").Substring(0, 90) }) { bool thrown = false; try { ICal.Parse(wrong); } catch (FormatException) { thrown = true; } Check(thrown, "not a calendar"); }

            // The same guest at many events is one line in memory
            var guests = ICal.Parse(Feed("DTSTART:20260105T100000Z\nATTENDEE;CN=Анна:mailto:a@example.com", "DTSTART:20260106T100000Z\nATTENDEE;CN=Анна:mailto:a@example.com")).Between(y, y.AddDays(60)).Select(e => ((List<CalLine>)Get(e.Info, "people"))[0]).ToList();
            Check(guests.Count == 2 && ReferenceEquals(guests[0], guests[1]) && guests[0].Get("CN") == "Анна", "guests are kept twice");

            // The address
            Check(CalendarLinks.Check(" " + Secret + "\n") == Secret && CalendarLinks.Check(Secret.Replace("https", "webcal")) == Secret, "address");
            foreach (string wrong in new[] { "", Secret.Replace("https", "http"), Secret.Replace("google.com", "google.com.example.org"), Secret.Replace("https://", "https://user@"), Secret + "?x=1", Secret.Replace("/ical/", "/ical/../"), "https://calendar.google.com/calendar/embed?src=x", Secret.Replace(".com/", ".com:444/") }) Check(CalendarLinks.Check(wrong) == null, "foreign address accepted");
            string log = Path.Combine(Log.Dir, "macshell.log"); int before = File.Exists(log) ? File.ReadAllText(log).Length : 0; var source = CalendarLinks.Source;
            try
            {
                var link = new CalendarLink { Url = Secret, Name = "Мой\tкалендарь" };
                File.WriteAllText(CalendarLinks.FileName, "broken!");
                using (File.Open(CalendarLinks.FileName, FileMode.Open, FileAccess.Read, FileShare.None)) { bool refused = false; try { CalendarLinks.Edit(link, false); } catch (IOException) { refused = true; } Check(refused, "an edit without the old addresses"); }
                Check(File.ReadAllText(CalendarLinks.FileName) == "broken!", "an edit overwrote a busy file");
                CalendarLinks.Edit(link, false); Check(CalendarLinks.Load().Count == 1 && File.ReadAllText(CalendarLinks.FileName + ".bad") == "broken!", "an unreadable file blocks the calendar for good"); File.Delete(CalendarLinks.FileName + ".bad");
                var blob = Convert.FromBase64String(File.ReadAllText(CalendarLinks.FileName)); blob[blob.Length - 1] ^= 1;
                File.WriteAllText(CalendarLinks.FileName, Convert.ToBase64String(blob)); CalendarLinks.Edit(link, false);
                Check(CalendarLinks.Load().Single().Url == Secret && File.ReadAllText(CalendarLinks.FileName + ".bad") == Convert.ToBase64String(blob), "lost the unreadable encrypted calendar");
                File.Delete(CalendarLinks.FileName + ".bad");
                File.Delete(CalendarLinks.FileName); CalendarLinks.Edit(link, false); CalendarLinks.Edit(link, false);
                string raw = File.ReadAllText(CalendarLinks.FileName); var back = CalendarLinks.Load().Single();
                Check(back.Url == Secret && back.Name == "Мой календарь" && raw.IndexOf("google") < 0 && Encoding.UTF8.GetString(Convert.FromBase64String(raw)).IndexOf("private") < 0, "address not encrypted");
                Check(!Directory.GetFiles(Log.Dir, "calendar.dat*").Any(f => File.ReadAllText(f).Contains("private-")), "address in a second file");
                CalendarLinks.Source = u => { throw new InvalidOperationException("failed: " + u); };
                using (File.Open(CalendarLinks.FileName, FileMode.Open, FileAccess.Read, FileShare.None)) CalendarService.Start();
                CalendarService.Refresh(); Check(CalendarService.Connected, "a locked calendar was never read again");
                Pump(300); Check(CalendarService.Error != null && !CalendarService.Error.Contains("google.com"), "error of the service");
                CalendarService.Stop(); CalendarLinks.Source = u => Task.FromResult(Feed("SUMMARY:Тайна\nDTSTART:20260105T100000Z")); CalendarService.Start(); Pump(300); Check(CalendarService.Error == null && CalendarService.Page(new DateTime(2025, 12, 29)).Count == 1, "service"); CalendarLinks.Save(new List<CalendarLink>()); Check(!File.Exists(CalendarLinks.FileName), "address stays after removal"); CalendarService.Refresh(); Check(!CalendarService.Connected, "removed calendar still shown"); CalendarService.Stop();
                string written = File.Exists(log) ? File.ReadAllText(log).Substring(Math.Min(before, (int)new FileInfo(log).Length)) : ""; Check(!written.Contains("private-") && !written.Contains("anna") && !written.Contains("Тайна"), "private data in the log");
            }
            finally { CalendarLinks.Source = source; File.Delete(CalendarLinks.FileName); }

            EmojiLines(); Reminding(); ReminderTransitions(); ReminderRestart(); CalendarRemoval(); CalendarPictures(); CalendarSpeed(); ICal.HereForTests = null;
            Console.WriteLine("calendar: zones, repetitions, exceptions, address, reminders");
        }

        static void Reminding()
        {
            var now = new DateTime(2026, 12, 29, 14, 0, 0); Func<int, CalEvent> ev = m => new CalEvent { Id = "e" + m, Title = "Встреча", Start = now.AddMinutes(m), End = now.AddMinutes(m + 60) };
            var own = ev(120); own.AlarmsUtc.Add(ICal.Utc(now.AddMinutes(1))); var all = new CalEvent { Id = "d", AllDay = true, Start = now.Date, End = now.Date.AddDays(1) }; string f = Path.Combine(Log.Dir, "calendar.txt"); File.Delete(f);
            using (var r = new CalendarReminders())
            {
                var l = new List<CalEvent> { ev(5), ev(11), ev(-30), own, all }; Set(r, "last", ICal.Utc(now.AddMinutes(-1))); r.Plan(l, now);
                Same(string.Join(",", r.Due(now).Select(o => o.Event.Id)), "", "shown before the restart"); Same(string.Join(",", r.Due(now.AddMinutes(1)).Select(o => o.Event.Id)), "e11,e120", "due"); Check(r.Due(now.AddMinutes(1)).Count == 0, "twice");
                l.Add(ev(8)); l.Add(ev(70)); l.Last().AlarmsUtc.Add(ICal.Utc(now.AddDays(-1))); r.Plan(l, now.AddMinutes(1)); Same(string.Join(",", r.Due(now.AddMinutes(2)).Select(o => o.Event.Id)), "e8", "just added");
                l.Add(ev(300)); r.Plan(l, now.AddMinutes(3)); Check(r.Due(now.AddMinutes(303)).Count == 0, "slept through"); Check(CalendarReminders.Times(l, -1).Count == 0, "switched off");
            }
            File.Delete(f); Same(CalendarReminders.Say(ev(10), now), "Через 10 минут, 14:10–15:10", "ten"); Same(CalendarReminders.Say(ev(21), now), "Через 21 минуту, 14:21–15:21", "21"); Same(CalendarReminders.Say(ev(0), now), "Сейчас, 14:00–15:00", "now"); Same(CalendarReminders.Say(all, now), "Сегодня, весь день", "all day"); Same(CalendarReminders.Say(ev(1440), now), "Завтра, 14:00–15:00", "tomorrow");
        }

        static void ReminderTransitions()
        {
            string f = Path.Combine(Log.Dir, "calendar.txt");
            foreach (bool spring in new[] { true, false })
            {
                var start = new DateTime(2026, spring ? 3 : 10, spring ? 29 : 25, 1, 5, 0, DateTimeKind.Utc);
                string stamp = start.ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
                string e = "DTSTART:" + stamp + "\nDURATION:PT1H", own = "\nBEGIN:VALARM\nACTION:DISPLAY\nTRIGGER:-PT1H\nEND:VALARM";
                var events = ICal.Parse(Feed("UID:own\n" + e + own, "UID:setting\n" + e, "UID:end\n" + e + own.Replace("TRIGGER:-PT1H", "TRIGGER;RELATED=END:-PT2H"))).Between(start.Date, start.Date.AddDays(1));
                var times = CalendarReminders.Times(events, 60);
                Check(times.Count == 3 && times.All(o => o.AtUtc == start.AddHours(-1) && o.At.Hour == (spring ? 1 : 2) && o.At.Minute == 5), "one elapsed hour at the clock change");
                Check(events.SelectMany(x => x.Alarms).All(t => !ICal.HereForTests.IsInvalidTime(t)), "alarm in the skipped hour");
                if (spring) continue;
                // 02:35 occurs twice. An alarm half an hour before 02:05 standard time belongs to the first hour.
                var repeated = ICal.Parse(Feed("UID:twice\n" + e + own.Replace("-PT1H", "-PT30M"))).Between(start.Date, start.Date.AddDays(1));
                File.Delete(f);
                using (var r = new CalendarReminders())
                {
                    Set(r, "last", start.AddHours(-2)); r.Plan(repeated, start.AddHours(-2));
                    Check(r.Due(start.AddMinutes(-31)).Count == 0 && r.Due(start.AddMinutes(-30)).Count == 1, "alarm across the second 02:00");
                    Check(CalendarReminders.Say(repeated.Single(), ICal.Wall(start.AddMinutes(-30))).StartsWith("Через 30 минут"), "elapsed time across the repeated hour");
                }
                File.Delete(f);
            }
        }

        static void ReminderRestart()
        {
            string f = Path.Combine(Log.Dir, "calendar.txt"); var now = DateTime.UtcNow.AddMinutes(-2);
            string at = "\nDTSTART:" + now.AddMinutes(9).ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture) + "\nDURATION:PT1H";
            Func<string, List<CalEvent>> meeting = room => ICal.Parse(Feed("UID:already-shown" + at,
                "UID:private-meeting-id\nSUMMARY:Private meeting\nLOCATION:https://meet.google.com/" + room + at)).Between(now.Date.AddDays(-1), now.Date.AddDays(2));
            var fresh = meeting("new-room"); File.WriteAllText(f, now.AddMinutes(-2).Ticks.ToString()); // old checkpoint, before both alarms
            using (var r = new CalendarReminders())
            {
                r.Plan(meeting("old-room"), now); var due = r.Due(now); Check(due.Count == 2, "two simultaneous reminders");
                var queue = (List<CalendarReminders.One>)Get(r, "waiting"); var order = queue.Select(o => o.Key).ToArray();
                r.Plan(fresh, now);
                Check(queue.Select(o => o.Key).SequenceEqual(order) && CalendarCard.Join(queue.Single(o => o.Event.Id == "private-meeting-id").Event).Url.EndsWith("/new-room"), "refreshed meeting while waiting");
                r.Shown(due.Single(o => o.Event.Id == "already-shown").Event);
            }
            string saved = File.ReadAllText(f);
            Check(saved.Split('\n').Length == 2 && !saved.Contains("private-meeting-id") && !saved.Contains("Private meeting") && !saved.Contains("meet.google.com"), "private reminder data persisted");
            using (var r = new CalendarReminders())
            {
                // The second calendar is temporarily offline. Its already displayed card must not be shown again when it returns.
                r.Plan(fresh.Where(e => e.Id == "private-meeting-id").ToList(), now, false);
                var pending = r.Due(now.AddSeconds(10)); r.Plan(fresh, now.AddSeconds(15));
                Check(pending.Single().Event.Id == "private-meeting-id" && r.Due(now.AddSeconds(20)).Count == 0, "only unshown alarm survives a restart");
                r.Shown(pending.Single().Event);
                r.Plan(new List<CalEvent>(), now.AddSeconds(25), false); r.Plan(fresh, now.AddSeconds(30));
                Check(r.Due(now.AddSeconds(30)).Count == 0, "a brief outage repeated a shown reminder");
                r.Plan(fresh, now.AddDays(2)); Check(((System.Collections.IDictionary)Get(r, "done")).Count == 0, "expired reminder keys accumulated");
            }
            using (var r = new CalendarReminders()) { r.Plan(fresh, now.AddMinutes(1)); Check(r.Due(now.AddMinutes(1)).Count == 0, "shown alarm repeated after restart"); }
            File.Delete(f);
        }

        static void CalendarRemoval()
        {
            var a = new CalendarLink { Url = Secret, Name = "A" }; var b = new CalendarLink { Url = Secret.Replace("anna", "other"), Name = "B" };
            var source = CalendarLinks.Source; string f = Path.Combine(Log.Dir, "calendar.txt"); File.Delete(f);
            string at = DateTime.UtcNow.AddHours(1).ToString("yyyyMMdd'T'HHmmss'Z'", System.Globalization.CultureInfo.InvariantCulture);
            try
            {
                CalendarLinks.Source = u => { if (u == b.Url) throw new CalendarException("Offline"); return Task.FromResult(Feed("UID:A\nDTSTART:" + at)); };
                CalendarLinks.Save(new List<CalendarLink> { a, b }); CalendarService.Start();
                for (int i = 0; i < 80 && CalendarService.Waiting; i++) Pump(25);
                var r = (CalendarReminders)typeof(CalendarService).GetField("reminders", Hidden).GetValue(null);
                Check(((List<CalendarReminders.One>)Get(r, "plan")).Count == 1, "loaded calendar A");
                CalendarLinks.Save(new List<CalendarLink> { b }); File.SetLastWriteTimeUtc(CalendarLinks.FileName, DateTime.UtcNow.AddMinutes(-1)); CalendarService.Refresh();
                Check(CalendarService.Connected && r.Due(DateTime.UtcNow.AddMinutes(51)).Count == 0, "removed calendar still active before a network response");
                Pump(100); Check(((List<CalendarReminders.One>)Get(r, "plan")).Count == 0, "removed calendar active after B failed");
            }
            finally { CalendarService.Stop(); CalendarLinks.Source = source; File.Delete(CalendarLinks.FileName); File.Delete(f); }
        }

        static void CalendarSpeed()
        {
            EventDetails();
            var many = Enumerable.Range(0, 6000).Select(i => "UID:" + i + "\nSUMMARY:Событие " + i + "\nDTSTART;TZID=Europe/Warsaw:" + new DateTime(2016, 1, 1, 9, 0, 0).AddHours(i * 14).ToString("yyyyMMdd'T'HHmmss") + "\nDURATION:PT1H" + (i % 12 == 0 ? "\nRRULE:FREQ=WEEKLY" : i % 50 == 1 ? "\nRRULE:FREQ=DAILY;COUNT=400" : "")).ToArray();
            string feed = Feed(many); var w = Stopwatch.StartNew(); var c = ICal.Parse(feed); long parse = w.ElapsedMilliseconds; w.Restart(); int n = c.Between(new DateTime(2026, 12, 1), new DateTime(2027, 1, 12)).Count; long page = w.ElapsedMilliseconds;
            Console.WriteLine("6000 events: read in {0} ms, six weeks ({1}) in {2} ms", parse, n, page); Check(parse < 4000 && page < 400 && n > 2000, "slow calendar");
        }

        static void CalendarPictures()
        {
            var today = DateTime.Today; Func<DateTime, string> d = x => x.ToString("yyyyMMdd"); var month = new DateTime(today.Year, today.Month, 1);
            var work = ICal.Parse(Feed("SUMMARY:Созвон с командой\nLOCATION:Google Meet\nDTSTART:" + d(month.AddDays(-20)) + "T100000\nDURATION:PT1H\nRRULE:FREQ=DAILY;BYDAY=MO,TU,WE,TH,FR", "SUMMARY:Очень длинное название встречи\\, которое никак не помещается в одну строку панели\nDTSTART:" + d(today) + "T153000\nDURATION:PT45M", "SUMMARY:Поезд\nDTSTART:" + d(today) + "T220000\nDURATION:PT9H", "SUMMARY:Зубной\nDTSTART:" + d(today) + "T235900\nDURATION:PT0S"));
            var home = ICal.Parse(Feed("SUMMARY:День рождения мамы\nDTSTART;VALUE=DATE:" + d(today), "SUMMARY:Отпуск\nDTSTART;VALUE=DATE:" + d(month.AddDays(11)) + "\nDTEND;VALUE=DATE:" + d(month.AddDays(16))));
            foreach (string palette in new[] { "dark", "light" })
            {
                Theme.Set(palette); CalendarService.Fill(work, home); var m = new NotesMonth { Month = month, Today = today, Selected = month.AddDays(12), Width = 330 }; m.Busy = CalendarService.Page(m.First); DateTime picked = DateTime.MinValue; m.Pick += x => picked = x; m.Choose(today); Check(picked == today, "day not chosen");
                var day = CalendarView.Day(today, m.Busy, today.AddHours(12), delegate { }); Check(day.Children.Count == (today.DayOfWeek == DayOfWeek.Saturday || today.DayOfWeek == DayOfWeek.Sunday ? 4 : 5), "events of the day");
                var sheet = new Image { Source = CalendarView.Sheet(today), Width = 38, Height = 38 }; var p = new StackPanel { Background = Theme.Solid, Width = 350, Children = { m, day, sheet } }; p.Measure(new Size(350, 2000)); p.Arrange(new Rect(p.DesiredSize)); p.UpdateLayout(); Snapshot(p, "calendar-" + palette, 2);
                CalendarLinks.Save(new List<CalendarLink> { new CalendarLink { Url = Secret, Name = "Работа" } }); var s = new SettingsWindow(delegate { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false, Focusable = false };
                try { ((Window)s).Show(); s.Show(1); Pump(200); var host = (Border)Get(s, "calendarHost"); Check(host != null && host.ActualHeight > 200, "calendar in the settings"); Snapshot(host, "calendar-settings-" + palette, 2); } finally { s.Close(); File.Delete(CalendarLinks.FileName); }
            }
            Theme.Set("dark"); CalendarService.Fill();
        }

        // The whole panel, on a hidden desktop.
        static void CalendarPanel()
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            NotesModule.Source = new NoNotes(); var t = DateTime.Today; Func<DateTime, string> d = x => x.ToString("yyyyMMdd"); var primary = MonitorInfo.All().First(m => m.Primary); NotesWindow.Test = primary;
            var data = ICal.Parse(Feed(Enumerable.Range(8, 9).Select(h => "SUMMARY:Встреча " + h + "\nDTSTART:" + d(t) + "T" + h.ToString("00") + "0000\nDURATION:PT30M").Concat(new[] { "SUMMARY:Завтрашнее\nDTSTART:" + d(t.AddDays(40)) + "T090000\nDURATION:PT1H" }).ToArray()));
            foreach (bool on in new[] { false, true })
            {
                if (on) CalendarService.Fill(data); else CalendarService.Fill(); var w = new NotesWindow(delegate { }); var clock = Stopwatch.StartNew();
                w.List.RenderTransform = new TranslateTransform(60, 0); w.Open(primary); Check(w.List.RenderTransform == null || w.List.RenderTransform.Value.IsIdentity, "interrupted clear shifted the list"); while (!w.Settled && clock.ElapsedMilliseconds < 4000) Pump(30); Check(w.Settled, "panel did not open");
                var agenda = (StackPanel)Get(w, "agenda"); var month = (NotesMonth)Get(w, "month");
                if (on) Check(ReferenceEquals(month.Busy, typeof(NotesWindow).GetMethod("Week", Fields).Invoke(w, new object[] { t })), "the selected day expanded six more weeks");
                var foot = (Border)Get(w, "foot"); if (w.Face.ActualHeight > 0) { month.Choose(t); Pump(50); var face = (FrameworkElement)w.Face; Snapshot(face, "calendar-panel-" + on, 1.5); } Check(foot.ActualHeight < (on ? 500 : 300), "calendar takes the whole panel: " + foot.ActualHeight);
                if (on)
                {
                    var scroll = (ScrollViewer)Get(w, "agendaScroll"); Check(((StackPanel)scroll.Content).Children.Count == 9 && scroll.ScrollableHeight > 0, "list of the day"); var later = t.AddDays(40); month.Choose(later); Pump(60); Check(month.Month.Month == later.Month && ((StackPanel)scroll.Content).Children.Count == 1, "another month");
                    var name = ((DockPanel)agenda.Children[1]).Children.OfType<MacText>().Single().Text; Check(name.Contains(later.Day.ToString()), "name of the day"); CalendarService.Fill(ICal.Parse(Feed())); Pump(30); Check(((StackPanel)scroll.Content).Children[0] is MacText, "new events do not come into the open panel");
                }
                w.Close(); clock.Restart(); while (w.List.IsVisible && clock.ElapsedMilliseconds < 3000) Pump(30); Pump(300); Check(agenda.Children.Count == 0 && month.Busy == null, "events stay in the hidden panel"); w.Dispose();
            }
            var c = new BannerWindow(null); c.Show(new Toast { Key = "", View = "", Sender = "Календарь", Title = "Созвон с командой", Body = "Через 10 минут, 15:00–16:00\nGoogle Meet", Picture = CalendarView.Sheet(t), Stay = 1500 }, true); Pump(800); Check(c.IsOpen && !BannerWindow.CardVisible, "reminder"); Snapshot((FrameworkElement)Get(c, "panel"), "calendar-card", 2);
            var other = new BannerWindow(null); other.Show(new Toast { Key = "", View = "", Sender = "Telegram", Title = "Новое", Body = "Текст" }); Pump(300); Check(c.IsOpen && other.IsOpen, "a message pushes the reminder away"); Pump(2500); Check(c.Idle && other.IsOpen, "time of the reminder"); other.Out(); Pump(600);
            // While the centre is open, cards of our own wait.
            bool centre = true, still = true; NotesModule.OpenForTests = () => centre; Func<string, int, Toast> toast = (title, stay) => new Toast { Key = "", View = "", Sender = "MacShell", Title = title, Body = "Текст", Stay = stay, Again = x => still };
            other.Show(toast("новое", 0)); Pump(300); Check(!other.IsOpen && !other.Idle, "card beside the open centre"); centre = false; BannerWindow.Hush(false); Pump(400); Check(other.IsOpen, "message lost"); BannerWindow.Hush(true); Pump(500); Check(other.Idle, "message seen comes again");
            c.Show(toast("напоминание", 9000), true); Pump(400); centre = true; BannerWindow.Hush(true); Pump(500); Check(!c.IsOpen && !c.Idle, "reminder stays beside the centre"); centre = false; BannerWindow.Hush(false); Pump(400); Check(c.IsOpen, "reminder lost"); BannerWindow.Hush(true); Pump(400); still = false; BannerWindow.Hush(false); Pump(300); Check(c.Idle, "late reminder"); NotesModule.OpenForTests = null; other.Dispose(); c.Dispose();
        }

        static CalEvent Single(string body) { return ICal.Parse(Feed("UID:x\nDTSTART:20261230T150000\nDURATION:PT1H\n" + body), "anna@example.com").Between(new DateTime(2026, 12, 30), new DateTime(2026, 12, 31)).Single(); }
        static string JoinOf(string body) { var j = CalendarCard.Join(Single(body)); return j == null ? "-" : (j.Meeting ? "+" : "?") + j.Host; }
        const string Rich = "UID:rich\nSUMMARY:Созвон с командой\nLOCATION:Переговорная\nX-GOOGLE-CONFERENCE:https://meet.google.com/abc-defg-hij\nATTENDEE;CN=\"Иванов, Пётр\";PARTSTAT=ACCEPTED:mailto:p@example.com\nATTENDEE;CN=anna@example.com;PARTSTAT=ACCEPTED:mailto:anna@example.com\nATTENDEE;CUTYPE=RESOURCE;CN=Room;PARTSTAT=ACCEPTED:mailto:r@example.com\nATTENDEE;CN=olga@example.com;PARTSTAT=NEEDS-ACTION:mailto:olga@example.com\nDESCRIPTION:<b>План</b><br><ul><li>первое &amp\\; второе</li><li>третье</li></ul><a href=\"https://www.google.com/url?q=https://example.com/doc%3Fa%3D1&amp\\;sa=D\">документ</a>\\nhttps://example.com/very/long/address/without/any/space/in/it/that/does/not/fit/one/line\\n\\n-::~:~::~:~:~::-\\nJoin with Google Meet: https://meet.google.com/abc-defg-hij\\n-::~:~::~:~:~::-";
        static void EventDetails()
        {
            var guest = Single("ATTENDEE;CN=" + new string('a', 99) + "😀:mailto:a@example.com").Info.Guests.Single();
            Check(guest.Name.Length == 99, "cut a guest name inside an emoji");
            var longName = Single("SUMMARY:" + new string('W', 250)); var card = CalendarCard.View(longName, DateTime.Today, new ScrollViewer(), delegate { }, delegate { }, delegate { });
            Layout(card, 300, 500); Check(Children<MacText>(card).Any(t => t.Text == longName.Title && (string)t.ToolTip == t.Text), "no full title for a clipped meeting");
            var e = Single(Rich.Replace("UID:rich\n", "")); Same(e.Info.Text, "План\n\n• первое & второе\n• третье\nдокумент (https://example.com/doc?a=1)\nhttps://example.com/very/long/address/without/any/space/in/it/that/does/not/fit/one/line", "description"); Same(string.Join(";", e.Info.Guests.Select(g => g.Name + "=" + g.State)), "Иванов, Пётр=придёт;Вы=придёт;olga@example.com=нет ответа", "guests");
            Same(JoinOf("X-GOOGLE-CONFERENCE:https://meet.google.com/abc-defg-hij"), "+meet.google.com", "conference"); Same(JoinOf("LOCATION:https://us02web.zoom.us/j/123?pwd=a"), "+us02web.zoom.us", "zoom"); Same(JoinOf("DESCRIPTION:Вход: https://telemost.yandex.ru/j/123."), "+telemost.yandex.ru", "telemost");
            Same(JoinOf("DESCRIPTION:<a href=\"https://www.google.com/url?q=https://teams.microsoft.com/l/meetup-join/19%253a&amp\\;sa=D\">вход</a>"), "+teams.microsoft.com", "wrapped"); Same(JoinOf("LOCATION:https://calls.example.com/room"), "?calls.example.com", "own service"); Same(JoinOf("DESCRIPTION:см. https://example.com/doc"), "-", "a document is no meeting");
            foreach (string bad in new[] { "LOCATION:http://zoom.us/j/1", "LOCATION:https://zoom.us@evil.example/j/1", "LOCATION:file:///c:/windows/system32/calc.exe", "LOCATION:ms-settings:", "LOCATION:https://localhost/j/1", "LOCATION:https://10.0.0.1/j/1", "LOCATION:https://zoom.us:8443/j/1", "X-GOOGLE-CONFERENCE:javascript:alert(1)", "SUMMARY:Пусто" }) Same(JoinOf(bad), "-", bad);
            Same(JoinOf("LOCATION:https://zoom.us.evil.example/j/1"), "?zoom.us.evil.example", "another host"); Same(JoinOf("LOCATION:https://notzoom.us/j/1"), "?notzoom.us", "end of the name"); Same(JoinOf("LOCATION:https://zооm.us/j/1").Substring(0, 5), "?xn--", "foreign letters");
            Check(Single("DESCRIPTION:" + new string('<', 19000)).Info.Text.Length <= 4001 && Single("DESCRIPTION:<b>" + string.Concat(Enumerable.Repeat("<a href='", 2000))).Info.Text != null, "long description");
            Same(CalendarCard.When(new CalEvent { AllDay = true, Start = new DateTime(2026, 12, 30), End = new DateTime(2027, 1, 3) }, new DateTime(2026, 12, 29)), "30 декабря – 2 января 2027", "several days"); Same(CalendarCard.When(e, new DateTime(2026, 12, 29)), "Завтра, 30 декабря, 15:00–16:00", "tomorrow"); Console.WriteLine("details: description, guests, meeting links");
        }
        // The card inside the panel: open, back, into the meeting; then from the reminder.
        static void EventCard(MonitorInfo primary)
        {
            var opened = new List<string>(); var real = CalendarCard.Browse; CalendarCard.Browse = opened.Add; var t = DateTime.Today; var data = ICal.Parse(Feed(Rich + "\nDTSTART:" + t.ToString("yyyyMMdd") + "T235000\nDURATION:PT9M"), "anna@example.com");
            try
            {
                CalendarService.Fill(data); var w = new NotesWindow(delegate { }); var clock = Stopwatch.StartNew(); w.Open(primary); while (!w.Settled && clock.ElapsedMilliseconds < 4000) Pump(30); var agenda = (StackPanel)Get(w, "agenda"); Func<string, MenuBarModule.FlatButton> find = name => Buttons(agenda).FirstOrDefault(b => AutomationProperties.GetName(b).StartsWith(name)); Action<string> press = name => { var b = find(name); Check(b != null, "no button " + name); b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(60); };
                press("Созвон"); Check(opened.Count == 0 && find("Подключиться, meet.google.com") != null, "no card"); Snapshot((FrameworkElement)w.Face, "event-card-" + (Theme.Light ? "light" : "dark"), 2); CalendarService.Fill(ICal.Parse(Feed(Rich + "\nDTSTART:" + t.ToString("yyyyMMdd") + "T235000\nDURATION:PT9M"))); Pump(50); Check(find("Подключиться") != null, "card lost when read again");
                press("К списку"); Check(find("Созвон") != null, "no way back"); press("Созвон"); CalendarService.Fill(ICal.Parse(Feed())); Pump(50); Check(find("Подключиться") == null, "card of a deleted event"); CalendarService.Fill(data); Pump(50); w.Event(CalendarService.Page(t.AddDays(-(((int)t.DayOfWeek + 6) % 7))).Single()); Pump(50); press("Подключиться"); Check(opened.SequenceEqual(new[] { "https://meet.google.com/abc-defg-hij" }) && !w.IsOpen, "meeting not opened"); Pump(500); w.Dispose();
                var c = new BannerWindow(null); bool body = false; var toast = new Toast { Key = "", View = "", Sender = "Календарь", Title = "Созвон с командой", Body = "Через 10 минут, 15:00–16:00", Picture = CalendarView.Sheet(t), Stay = 9000, Click = delegate { body = true; }, Verb = delegate { opened.Add("verb"); } }; toast.Buttons.Add("Подключиться · meet.google.com"); c.Show(toast, true); Pump(900);
                var panel = (FrameworkElement)Get(c, "panel"); Snapshot(panel, "event-reminder", 2); Buttons(panel).First(b => AutomationProperties.GetName(b).StartsWith("Подключиться")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(500); Check(opened.Count == 2 && !body && c.Idle, "button of the reminder"); c.Dispose();
            }
            finally { CalendarCard.Browse = real; CalendarService.Fill(); }
            Console.WriteLine("card of an event: open, back, join, reminder");
        }
        static IEnumerable<MenuBarModule.FlatButton> Buttons(DependencyObject o) { for (int i = 0; i < VisualTreeHelper.GetChildrenCount(o); i++) { var c = VisualTreeHelper.GetChild(o, i); var b = c as MenuBarModule.FlatButton; if (b != null) yield return b; foreach (var x in Buttons(c)) yield return x; } }

        // "Connect" leads to the place in Google where the address is; with a calendar connected it does not.
        static void GooglePage()
        {
            var opened = new List<string>(); var real = SettingsWindow.Browse; SettingsWindow.Browse = opened.Add; File.Delete(CalendarLinks.FileName); var s = new SettingsWindow(delegate { }) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                s.ShowCalendar(); ((Window)s).Show(); Pump(300); Check(opened.Count == 1 && opened[0] == "https://calendar.google.com/calendar/r/settings", "no page of Google: " + opened.Count); s.ShowCalendar(); Pump(300); Check(opened.Count == 2, "an open window does not lead to Google");
                Snapshot((FrameworkElement)Get(s, "calendarHost"), "calendar-connect", 2); CalendarLinks.Save(new List<CalendarLink> { new CalendarLink { Url = Secret, Name = "Работа" } }); s.ShowCalendar(); Pump(300); Check(opened.Count == 2, "Google although connected");
            }
            finally { SettingsWindow.Browse = real; s.Close(); File.Delete(CalendarLinks.FileName); }
            Console.WriteLine("connect opens the settings of Google");
        }

        // The answer of a widget to the mouse, on the hidden desktop.
        static void PlateChecks()
        {
            foreach (double u in new[] { 1.0, 1.5 })
            {
                var p = new IslandPlate(new DockModule()) { Wide = 260 }; p.Open("MacShell test plate", () => false); int w = (int)Math.Round(260 * u), h = (int)Math.Round(72 * u);
                try
                {
                    p.Panel.Child = new StackPanel { Margin = new Thickness(12), Children = { new MacText { Text = "Название трека \U0001F3B5", FontFamily = Theme.Font, FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = Theme.Text }, new MacText { Text = "Исполнитель", FontFamily = Theme.Font, FontSize = 11.5, Foreground = Theme.DockDetail } } };
                    p.At = new RECT { Left = 300, Top = 300, Right = 300 + w, Bottom = 300 + h }; p.Move(true, u); p.Show(u); Pump(200); RECT a, b; Native.GetWindowRect(p.Handle, out a); int e = (int)Math.Ceiling(5 * u); Check(a.Left == 300 - e && a.Bottom == 300 + h + e, "room around the plate");
                    var win = Window.GetWindow(p.Panel); var origin = p.Panel.TranslatePoint(new Point(), win); double dpi = PresentationSource.FromVisual(win).CompositionTarget.TransformToDevice.M11; Check(Math.Abs(origin.X * dpi - e) < 0.6 && Math.Abs(origin.Y * dpi - e) < 0.6, "plate not in its place: " + origin);
                    var lift = (ScaleTransform)Get(p, "lift"); var calm = ((SolidColorBrush)p.Panel.Background).Color; Action<bool, bool> feel = (over, press) => typeof(IslandPlate).GetMethod("Feel", Fields).Invoke(p, new object[] { over, press });
                    Snapshot((FrameworkElement)win.Content, "plate-calm-" + u, 1); feel(true, false); Pump(60); double middle = lift.ScaleX; Pump(400); var lit = ((SolidColorBrush)p.Panel.Background).Color; Snapshot((FrameworkElement)win.Content, "plate-over-" + u, 1);
                    if (Motion.Enabled) { Check(middle > 1 && lift.ScaleX > 1.02 && lift.ScaleX < 1.03, "plate does not grow: " + middle + " " + lift.ScaleX); feel(true, true); Pump(400); Check(lift.ScaleX < 1, "press"); } Check(lit != calm && lit.A >= calm.A, "plate does not get lighter");
                    feel(false, false); Pump(500); Check(lift.ScaleX == 1 && !(bool)Get(p, "moving") && ((SolidColorBrush)p.Panel.Background).Color == calm, "plate does not come back"); Native.GetWindowRect(p.Handle, out b); Check(a.Left == b.Left && a.Right == b.Right && a.Top == b.Top, "window moved");
                    feel(true, false); Pump(50); p.Hide(); Check(lift.ScaleX == 1 && !(bool)Get(p, "moving"), "hidden plate moves on");
                }
                finally { p.Close(); }
            }
            Console.WriteLine("widget plates: light, growth, press, back; animations " + Motion.Enabled);
        }

        static void EmojiLines()
        {
            const string fsi = "\u2068Анна\u2069"; Func<string, MacLine> line = s => new MacLine(s, Theme.Font, 13, FontWeights.Normal, Theme.Text);
            Check(line(fsi).Width == line("Анна").Width && line("А\u200E\u202Aн\u202C\u061Cна\uFFFC\uFE0F\uD83D").Width == line("Анна").Width && MacLine.Clean("\u2068\U0001F469\u200D\U0001F4BB\u2069") == "\U0001F469\u200D\U0001F4BB", "unseen marks"); Check(MacLine.Clean("می\u200Cخواهم") == "می\u200Cخواهم", "joined script");
            double one = line("\U0001F600").Width; foreach (string e in new[] { "\U0001F468\u200D\U0001F469\u200D\U0001F467", "\U0001F44D\U0001F3FD", "\u2764\uFE0F", "1\uFE0F\u20E3", "\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F" }) Check(Math.Abs(line(e).Width - one) < 0.01, "an emoji is not one picture: " + e.Length); Check(line("\U0001F1F7\U0001F1FA").Width < 2 * one + 2, "flag without a picture");
            var clock = Stopwatch.StartNew(); var many = new MacLine("\U0001F355 Пицца \U0001F468\u200D\U0001F469\u200D\U0001F467 с семьёй \u2068в\u2069 пятницу \u2764\uFE0F и ещё одна длинная строка \U0001F389\U0001F389", Theme.Font, 13, FontWeights.Normal, Theme.Text, 150, true, most: 3); Console.WriteLine("a line with new emoji: {0:0.0} ms", clock.Elapsed.TotalMilliseconds);
            var cut = new MacLine("\U0001F600\U0001F601\U0001F602\U0001F603\U0001F604", Theme.Font, 13, FontWeights.Normal, Theme.Text, 50); Check(cut.Width <= 50.5 && cut.Trimmed, "emoji cut"); Check(line("\U0001F600 سلام").Width > 0, "mixed scripts");
            foreach (string palette in new[] { "dark", "light" })
            {
                Theme.Set(palette); var p = new StackPanel { Background = Theme.Solid, Width = 330 }; foreach (string s in new[] { "\u2068Пицца\u2069 \U0001F355 с семьёй \U0001F468\u200D\U0001F469\u200D\U0001F467", "Обычная строка без эмодзи", "Ок \U0001F44D\U0001F3FD спасибо \u2764\uFE0F \U0001F1EB\U0001F1F7 1\uFE0F\u20E3 \u2713 ☎ ©", "Длинная строка \U0001F389 с очень-очень длинным текстом \U0001F389\U0001F389\U0001F389 и концом" })
                    foreach (double size in new[] { 13.0, 20 }) p.Children.Add(new MacText { Text = s, FontFamily = Theme.Font, FontSize = size, Foreground = Theme.Text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(6, 2, 6, 2) });
                p.Measure(new Size(330, 1000)); p.Arrange(new Rect(p.DesiredSize)); p.UpdateLayout(); Snapshot(p, "emoji-" + palette, 2);
            }
            Theme.Set("dark");
        }
    }
}
