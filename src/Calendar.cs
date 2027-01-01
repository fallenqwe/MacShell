// Google Calendar, read only, by the secret iCal address that the user copies from the settings of his calendar.
// Whoever has that address can read the whole calendar. So it is kept encrypted for this Windows account, is sent to Google only, and
// never gets into the log. The same goes for the events: they stay in memory, and an error is logged as the name of its type at most.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MacShell
{
    // One time that something takes place, in the time of this PC. All day: Start and End are dates, End is the first day after it.
    class CalEvent
    {
        public string Id = "", Title = "", Place = ""; public bool AllDay; public DateTime Start, End; public int Calendar; public CalDetails Info; // null: nothing but that
        // A wall time can occur twice. Keep the original instant for timed events and for every alarm.
        internal DateTime? Instant;
        internal DateTime StartUtc { get { return Instant ?? ICal.Utc(Start); } }
        internal readonly List<DateTime> AlarmsUtc = new List<DateTime>();
        public IEnumerable<DateTime> Alarms { get { return AlarmsUtc.Select(ICal.Wall); } }
        public bool On(DateTime day) { return Start < day.AddDays(1) && (End > day || Start >= day); }
    }

    // ==================================================================== zones
    // Google names zones as in the IANA list; .NET Framework knows only those of Windows. Windows' own ICU translates. A name that nobody
    // knows is described in the calendar itself (VTIMEZONE).
    class CalZone
    {
        TimeZoneInfo zone; List<Turn> turns;
        class Turn { public DateTime Start; public TimeSpan Offset; public CalRule Rule; }
        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)] static extern int ucal_getWindowsTimeZoneID(string id, int len, StringBuilder win, int room, ref int status);

        public static CalZone Of(TimeZoneInfo z) { return new CalZone { zone = z }; }
        public static CalZone Find(string id, IEnumerable<CalPart> described)
        {
            foreach (string name in new[] { id, Windows(id) }) if (name != null) try { return Of(TimeZoneInfo.FindSystemTimeZoneById(name)); } catch (TimeZoneNotFoundException) { } catch (InvalidTimeZoneException) { }
            var own = described.FirstOrDefault(p => p.Name == "VTIMEZONE" && p.Text("TZID") == id); if (own == null) return null;
            var z = new CalZone { turns = new List<Turn>() };
            foreach (var p in own.Parts)
            {
                DateTime at; bool date, utc; TimeSpan offset; if (!ICal.Time(p.Text("DTSTART"), out at, out date, out utc) || !Offset(p.Text("TZOFFSETTO"), out offset)) continue;
                z.turns.Add(new Turn { Start = at, Offset = offset, Rule = CalRule.Parse(p.Text("RRULE"), null) });
            }
            return z.turns.Count > 0 ? z : null;
        }
        static string Windows(string id)
        {
            try { int bad = 0; var b = new StringBuilder(128); int n = ucal_getWindowsTimeZoneID(id, id.Length, b, b.Capacity, ref bad); return bad <= 0 && n > 0 ? b.ToString(0, n) : null; }
            catch (DllNotFoundException) { return null; } catch (EntryPointNotFoundException) { return null; } // before Windows 10 1903
        }
        static bool Offset(string s, out TimeSpan t)
        {
            t = TimeSpan.Zero; var m = Regex.Match(s ?? "", @"\A([+-])(\d\d)(\d\d)(\d\d)?\z"); if (!m.Success) return false;
            t = new TimeSpan(int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value), 0); if (m.Groups[1].Value == "-") t = -t; return true;
        }
        // The clock can show a time twice (then the first one is meant) or skip it (then it is an hour later).
        public DateTime Utc(DateTime t)
        {
            t = DateTime.SpecifyKind(t, DateTimeKind.Unspecified);
            if (zone != null)
            {
                if (zone.IsInvalidTime(t)) t = t.AddHours(1); TimeSpan o = zone.IsAmbiguousTime(t) ? zone.GetAmbiguousTimeOffsets(t).Max() : zone.GetUtcOffset(t);
                return DateTime.SpecifyKind(t - o, DateTimeKind.Utc);
            }
            var best = DateTime.MinValue; var offset = turns.OrderBy(x => x.Start).First().Offset;
            foreach (var x in turns)
            {
                var last = x.Rule == null ? x.Start : x.Rule.Dates(x.Start, t.AddYears(-2), t).Where(d => d <= t).DefaultIfEmpty(DateTime.MinValue).Last();
                if (last <= t && last >= x.Start && last > best) { best = last; offset = x.Offset; }
            }
            return DateTime.SpecifyKind(t - offset, DateTimeKind.Utc);
        }
        public DateTime Wall(DateTime utc) { return zone != null ? TimeZoneInfo.ConvertTimeFromUtc(utc, zone) : utc + (DateTime.SpecifyKind(utc, DateTimeKind.Unspecified) - DateTime.SpecifyKind(Utc(utc), DateTimeKind.Unspecified)); }
    }

    // ==================================================================== repetitions
    class CalRule
    {
        enum Every { Day, Week, Month, Year }
        Every every; int step = 1, count; DateTime until = DateTime.MaxValue; DayOfWeek first = DayOfWeek.Monday; bool odd; // odd: something that Google does not make; only the first time is shown
        readonly List<KeyValuePair<int, DayOfWeek>> days = new List<KeyValuePair<int, DayOfWeek>>(); List<int> dates = new List<int>(), months = new List<int>(), places = new List<int>();
        static readonly string[] Names = { "SU", "MO", "TU", "WE", "TH", "FR", "SA" };

        // zone: that of the event; UNTIL comes in UTC.
        public static CalRule Parse(string s, CalZone zone)
        {
            if (string.IsNullOrEmpty(s)) return null; var r = new CalRule();
            foreach (string part in s.ToUpperInvariant().Split(';'))
            {
                int eq = part.IndexOf('='); if (eq < 0) continue; string v = part.Substring(eq + 1);
                switch (part.Substring(0, eq))
                {
                    case "FREQ": int f = Array.IndexOf(new[] { "DAILY", "WEEKLY", "MONTHLY", "YEARLY" }, v); if (f < 0) r.odd = true; else r.every = (Every)f; break;
                    case "INTERVAL": if (!int.TryParse(v, out r.step) || r.step < 1 || r.step > 10000) { r.step = 1; r.odd = true; } break;
                    case "COUNT": if (!int.TryParse(v, out r.count) || r.count < 1) r.odd = true; break;
                    case "WKST": int w = Array.IndexOf(Names, v); if (w >= 0) r.first = (DayOfWeek)w; break;
                    case "UNTIL": DateTime t; bool date, utc; if (!ICal.Time(v, out t, out date, out utc)) r.odd = true; else r.until = date ? t.AddDays(1).AddTicks(-1) : utc && zone != null ? zone.Wall(t) : t; break;
                    case "BYMONTH": r.months = Numbers(v, r); break;
                    case "BYMONTHDAY": r.dates = Numbers(v, r); break;
                    case "BYSETPOS": r.places = Numbers(v, r); break;
                    case "BYDAY":
                        foreach (string d in v.Split(','))
                        {
                            var m = Regex.Match(d, @"\A([+-]?\d{1,2})?(SU|MO|TU|WE|TH|FR|SA)\z"); if (!m.Success) { r.odd = true; continue; }
                            r.days.Add(new KeyValuePair<int, DayOfWeek>(m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0, (DayOfWeek)Array.IndexOf(Names, m.Groups[2].Value)));
                        }
                        break;
                    default: if (part.StartsWith("BY", StringComparison.Ordinal)) r.odd = true; break;
                }
            }
            return r;
        }
        static List<int> Numbers(string v, CalRule r) { var l = new List<int>(); foreach (string s in v.Split(',')) { int n; if (int.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out n)) l.Add(n); else r.odd = true; } return l; }

        // In order, those from "from" to "to"; the start itself always counts as the first one.
        public IEnumerable<DateTime> Dates(DateTime start, DateTime from, DateTime to)
        {
            if (start >= from && start <= to) yield return start; if (odd || count == 1 || start >= to || until < from) yield break;
            if (to > until) to = until; if (to.Year > 9000) to = new DateTime(9000, 1, 1); int n = 0, made = 1;
            // Without a number of times there is no need to go through all the years since the first one.
            if (count == 0 && from > start) { double gone = every == Every.Day ? (from - start).TotalDays : every == Every.Week ? (from - start).TotalDays / 7 : every == Every.Month ? (from.Year - start.Year) * 12 + from.Month - start.Month : from.Year - start.Year; n = Math.Max(0, (int)(gone / step) - 2); }
            for (; ; n++)
            {
                DateTime a; List<DateTime> set;
                switch (every)
                {
                    case Every.Day: a = start.Date.AddDays((double)n * step); set = Fits(a, a.AddDays(1), true); break;
                    case Every.Week: a = start.Date.AddDays(-(((int)start.DayOfWeek - (int)first + 7) % 7)).AddDays(7.0 * n * step); set = days.Count > 0 ? Fits(a, a.AddDays(7), true) : Fits(a, a.AddDays(7), true).Where(d => d.DayOfWeek == start.DayOfWeek).ToList(); break;
                    case Every.Month: a = new DateTime(start.Year, start.Month, 1).AddMonths(n * step); set = Month(a, start); break;
                    default:
                        a = new DateTime(start.Year, 1, 1).AddYears(n * step);
                        if (months.Count == 0 && days.Count > 0) { set = Named(a, a.AddYears(1)); if (dates.Count > 0) set = set.Intersect(Fits(a, a.AddYears(1), false)).ToList(); } // "the 20th Monday of the year"
                        else set = (months.Count > 0 ? months.Where(m => m >= 1 && m <= 12).Distinct().OrderBy(m => m) : dates.Count > 0 ? Enumerable.Range(1, 12) : (IEnumerable<int>)new[] { start.Month }).SelectMany(m => Month(a.AddMonths(m - 1), start)).ToList();
                        break;
                }
                if (a > to) yield break;
                if (places.Count > 0) set = places.Select(p => p > 0 ? p - 1 : set.Count + p).Where(i => i >= 0 && i < set.Count).Distinct().OrderBy(i => i).Select(i => set[i]).ToList();
                foreach (var d in set)
                {
                    var t = d + start.TimeOfDay; if (t <= start) continue; if (t > to || (count > 0 && made >= count)) yield break;
                    made++; if (t >= from) yield return t;
                }
            }
        }
        List<DateTime> Month(DateTime a, DateTime start)
        {
            if (months.Count > 0 && !months.Contains(a.Month)) return new List<DateTime>(); var b = a.AddMonths(1);
            if (dates.Count > 0 && days.Any(x => x.Key != 0)) return Fits(a, b, false).Intersect(Named(a, b)).ToList();
            if (dates.Count > 0) return Fits(a, b, true); if (days.Count > 0) return Named(a, b);
            return start.Day <= DateTime.DaysInMonth(a.Year, a.Month) ? new List<DateTime> { a.AddDays(start.Day - 1) } : new List<DateTime>();
        }
        // The days of [a, b) that all the filters let through.
        List<DateTime> Fits(DateTime a, DateTime b, bool names)
        {
            var l = new List<DateTime>();
            for (var d = a; d < b; d = d.AddDays(1))
                if ((months.Count == 0 || months.Contains(d.Month)) && (dates.Count == 0 || dates.Contains(d.Day) || dates.Contains(d.Day - DateTime.DaysInMonth(d.Year, d.Month) - 1)) && (!names || days.Count == 0 || days.Any(x => x.Value == d.DayOfWeek))) l.Add(d);
            return l;
        }
        // Days by name, also "the second Tuesday" and "the last Friday" of [a, b).
        List<DateTime> Named(DateTime a, DateTime b)
        {
            var set = new SortedSet<DateTime>();
            foreach (var x in days)
            {
                var l = new List<DateTime>(); for (var d = a.AddDays(((int)x.Value - (int)a.DayOfWeek + 7) % 7); d < b; d = d.AddDays(7)) l.Add(d);
                if (x.Key == 0) set.UnionWith(l); else { int i = x.Key > 0 ? x.Key - 1 : l.Count + x.Key; if (i >= 0 && i < l.Count) set.Add(l[i]); }
            }
            return set.ToList();
        }
    }

    // ==================================================================== the format
    class CalLine { public string Name, Value; public Dictionary<string, string> With; public string Get(string k) { string v; return With != null && With.TryGetValue(k, out v) ? v : null; } }
    class CalPart
    {
        public string Name = ""; public readonly List<CalLine> Lines = new List<CalLine>(); public readonly List<CalPart> Parts = new List<CalPart>();
        public CalLine Line(string n) { return Lines.FirstOrDefault(l => l.Name == n); }
        public string Text(string n) { var l = Line(n); return l == null ? null : l.Value; }
    }

    // One event as Google describes it: once or repeated.
    class CalSeries
    {
        internal string Id = "", Title = "", Place = ""; internal CalDetails Info; internal bool AllDay; internal DateTime Start; /* by the clock of its zone */ internal CalZone Zone; internal TimeSpan Long; internal CalRule Rule;
        internal readonly HashSet<long> Except = new HashSet<long>(), ExceptDays = new HashSet<long>(); internal readonly List<DateTime> More = new List<DateTime>(); internal readonly List<CalAlarm> Alarms = new List<CalAlarm>();
        // The moment that marks one of the repetitions: UTC, or just the date.
        internal long Mark(DateTime wall) { return AllDay ? wall.Date.Ticks : Zone.Utc(wall).Ticks; }
    }
    class CalAlarm { public bool FromEnd; public TimeSpan Before; public DateTime? At; }

    class ICal
    {
        internal static TimeZoneInfo HereForTests; static TimeZoneInfo Here { get { return HereForTests ?? TimeZoneInfo.Local; } }
        public string Name = ""; readonly List<CalSeries> all = new List<CalSeries>(); public int Count { get { return all.Count; } }

        // owner: the address of the user, if known; what he has declined is left out.
        public static ICal Parse(string text, string owner = null)
        {
            var root = Read(text); if (root == null) throw new FormatException(); var c = new ICal { Name = Clean(root.Text("X-WR-CALNAME"), 80) };
            var zones = new Dictionary<string, CalZone>(); var local = CalZone.Of(Here); var changed = new List<KeyValuePair<string, KeyValuePair<long, bool>>>();
            Func<CalLine, CalZone> zone = l =>
            {
                string id = l.Get("TZID"); if (id == null) return local; CalZone z; if (!zones.TryGetValue(id, out z)) zones[id] = z = CalZone.Find(id, root.Parts) ?? local; return z;
            };
            foreach (var p in root.Parts.Where(x => x.Name == "VEVENT"))
                try
                {
                    var s = new CalSeries { Id = p.Text("UID") ?? "", Title = Clean(p.Text("SUMMARY"), 300), Place = Clean(p.Text("LOCATION"), 300), Info = CalDetails.Of(p, owner) };
                    var id = p.Line("RECURRENCE-ID"); bool off = string.Equals(p.Text("STATUS"), "CANCELLED", StringComparison.OrdinalIgnoreCase) || Declined(p, owner);
                    // A cancellation may only name the original instance, without a DTSTART.
                    DateTime at, end; bool date, utc; var b = off ? id : p.Line("DTSTART"); if (b == null || !Time(b.Value, out at, out date, out utc)) continue;
                    s.AllDay = date; s.Zone = utc ? CalZone.Of(TimeZoneInfo.Utc) : zone(b); s.Start = at;
                    var e = p.Line("DTEND"); TimeSpan length; bool endDate, endUtc;
                    if (e != null && Time(e.Value, out end, out endDate, out endUtc)) s.Long = date ? end.Date - at.Date : (endUtc ? end : zone(e).Utc(end)) - s.Zone.Utc(at);
                    else if (Span(p.Text("DURATION"), out length)) s.Long = length; else s.Long = date ? TimeSpan.FromDays(1) : TimeSpan.Zero;
                    if (s.Long < TimeSpan.Zero) s.Long = TimeSpan.Zero; if (date && s.Long < TimeSpan.FromDays(1)) s.Long = TimeSpan.FromDays(1);
                    // One of the repetitions that was moved, changed or cancelled: the series leaves it out, and it comes as an event of its own.
                    if (id != null && Time(id.Value, out at, out date, out utc)) changed.Add(new KeyValuePair<string, KeyValuePair<long, bool>>(s.Id, new KeyValuePair<long, bool>(date ? at.Date.Ticks : (utc ? at : zone(id).Utc(at)).Ticks, date)));
                    if (off) continue;
                    if (id == null)
                    {
                        s.Rule = CalRule.Parse(p.Text("RRULE"), s.Zone);
                        foreach (var l in p.Lines.Where(x => x.Name == "EXDATE")) foreach (string v in l.Value.Split(',')) if (Time(v, out at, out date, out utc)) if (date) s.ExceptDays.Add(at.Date.Ticks); else s.Except.Add((utc ? at : zone(l).Utc(at)).Ticks);
                        foreach (var l in p.Lines.Where(x => x.Name == "RDATE")) foreach (string v in l.Value.Split(',')) if (Time(v.Split('/')[0], out at, out date, out utc)) s.More.Add(date || s.AllDay ? at : s.Zone.Wall(utc ? at : zone(l).Utc(at)));
                    }
                    foreach (var a in p.Parts.Where(x => x.Name == "VALARM"))
                    {
                        string act = (a.Text("ACTION") ?? "DISPLAY").ToUpperInvariant(); var t = a.Line("TRIGGER"); if (t == null || (act != "DISPLAY" && act != "AUDIO")) continue; // by mail: Google sends it
                        if (Time(t.Value, out at, out date, out utc)) s.Alarms.Add(new CalAlarm { At = utc ? at : local.Utc(at) }); else if (Span(t.Value, out length)) s.Alarms.Add(new CalAlarm { Before = length, FromEnd = string.Equals(t.Get("RELATED"), "END", StringComparison.OrdinalIgnoreCase) });
                    }
                    c.all.Add(s);
                }
                catch (ArgumentException) { } // a date that does not exist, or outside the calendar; the rest is fine
                catch (OverflowException) { }
            var series = c.all.Where(s => s.Rule != null || s.More.Count > 0).ToLookup(s => s.Id);
            foreach (var x in changed) foreach (var s in series[x.Key]) (x.Value.Value ? s.ExceptDays : s.Except).Add(x.Value.Key);
            return c;
        }
        static bool Declined(CalPart p, string owner)
        {
            return owner != null && p.Lines.Any(l => l.Name == "ATTENDEE" && string.Equals(l.Get("PARTSTAT"), "DECLINED", StringComparison.OrdinalIgnoreCase) && l.Value.EndsWith(":" + owner, StringComparison.OrdinalIgnoreCase));
        }

        // Everything that touches [from, to), in the time of this PC, in order.
        public List<CalEvent> Between(DateTime from, DateTime to, int calendar = 0)
        {
            var l = new List<CalEvent>(); var here = Here;
            foreach (var s in all)
                try
                {
                    var a = from.AddDays(-2) - s.Long; var b = to.AddDays(2); // no two zones are further apart
                    if (s.Rule == null && s.More.Count == 0 && (s.Start < a || s.Start > b)) continue;
                    IEnumerable<DateTime> times = s.Rule != null ? s.Rule.Dates(s.Start, a, b) : new[] { s.Start }; if (s.More.Count > 0) times = times.Concat(s.More).Distinct();
                    foreach (var t in times)
                    {
                        if (t < a || t > b || s.ExceptDays.Contains(t.Date.Ticks) || (s.Except.Count > 0 && s.Except.Contains(s.Mark(t)))) continue;
                        var e = new CalEvent { Id = s.Id, Title = s.Title, Place = s.Place, Info = s.Info, AllDay = s.AllDay, Calendar = calendar };
                        if (s.AllDay) { e.Start = t.Date; e.End = t.Date + s.Long; } else { var u = s.Zone.Utc(t); e.Instant = u; e.Start = Local(u, here); e.End = Local(u + s.Long, here); }
                        if (e.Start >= to || (e.End <= from && e.Start < from)) continue;
                        foreach (var x in s.Alarms)
                            e.AlarmsUtc.Add(x.At ?? (e.AllDay ? Utc((x.FromEnd ? e.End : e.Start) + x.Before) : e.StartUtc + (x.FromEnd ? s.Long : TimeSpan.Zero) + x.Before));
                        l.Add(e);
                    }
                }
                catch (ArgumentException) { } // the end of the calendar
            return Sort(l);
        }
        internal static List<CalEvent> Sort(IEnumerable<CalEvent> l) { return l.OrderBy(e => e.Start.Date).ThenBy(e => !e.AllDay).ThenBy(e => e.Start).ThenBy(e => e.End).ThenBy(e => e.Title, StringComparer.CurrentCulture).ToList(); }
        static DateTime Local(DateTime utc, TimeZoneInfo here) { return DateTime.SpecifyKind(TimeZoneInfo.ConvertTimeFromUtc(utc, here), DateTimeKind.Unspecified); }
        internal static DateTime Wall(DateTime utc) { return Local(utc, Here); }
        internal static DateTime Utc(DateTime t) { return t.Kind == DateTimeKind.Unspecified ? CalZone.Of(Here).Utc(t) : t.ToUniversalTime(); }

        // 20261229, 20261229T100000 or 20261229T100000Z
        internal static bool Time(string s, out DateTime t, out bool date, out bool utc)
        {
            s = (s ?? "").Trim(); date = s.Length == 8; utc = s.EndsWith("Z", StringComparison.Ordinal);
            bool ok = DateTime.TryParseExact(utc ? s.Substring(0, s.Length - 1) : s, date ? "yyyyMMdd" : "yyyyMMdd'T'HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out t); if (ok && utc) t = DateTime.SpecifyKind(t, DateTimeKind.Utc); return ok;
        }
        static bool Span(string s, out TimeSpan t)
        {
            t = TimeSpan.Zero; var m = Regex.Match(s ?? "", @"\A([+-])?P(?:(\d{1,4})W)?(?:(\d{1,5})D)?(?:T(?:(\d{1,6})H)?(?:(\d{1,7})M)?(?:(\d{1,8})S)?)?\z"); if (!m.Success) return false;
            Func<int, int> n = i => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
            t = TimeSpan.FromDays(n(2) * 7 + n(3)) + TimeSpan.FromHours(n(4)) + TimeSpan.FromMinutes(n(5)) + TimeSpan.FromSeconds(n(6)); if (m.Groups[1].Value == "-") t = -t; return true;
        }
        static string Clean(string s, int most)
        {
            if (string.IsNullOrEmpty(s)) return ""; s = Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value == "n" || m.Groups[1].Value == "N" ? " " : m.Groups[1].Value); s = Regex.Replace(s, @"[\s\p{Cc}]+", " ").Trim();
            if (s.Length > most) s = s.Substring(0, char.IsHighSurrogate(s[most - 1]) ? most - 1 : most).TrimEnd() + "…"; return s;
        }
        // Null: this is not a calendar.
        static CalPart Read(string text)
        {
            // The same guests are written out again at every event. Nothing changes a line, so equal ones are kept once: a busy calendar of a few years has 80 000 of them.
            CalPart root = null; var stack = new Stack<CalPart>(); var known = new Dictionary<string, CalLine>();
            foreach (string raw in Whole(text))
            {
                CalLine l; if (!known.TryGetValue(raw, out l)) known[raw] = l = Line(raw); if (l == null) continue;
                if (l.Name == "BEGIN") { var p = new CalPart { Name = l.Value.Trim().ToUpperInvariant() }; if (stack.Count > 0) stack.Peek().Parts.Add(p); else if (root == null && p.Name == "VCALENDAR") root = p; else return root; if (stack.Count > 16) return null; stack.Push(p); }
                else if (l.Name == "END") { if (stack.Count > 0) stack.Pop(); } else if (stack.Count > 0) stack.Peek().Lines.Add(l);
            }
            return stack.Count == 0 ? root : null; // cut off in the middle
        }
        // A long line goes on in the next one, which then begins with a space.
        static IEnumerable<string> Whole(string text)
        {
            var b = new StringBuilder(); using (var r = new StringReader(text.TrimStart('\uFEFF')))
                for (string s; (s = r.ReadLine()) != null;) { if (s.Length > 0 && (s[0] == ' ' || s[0] == '\t')) { b.Append(s, 1, s.Length - 1); continue; } if (b.Length > 0) yield return b.ToString(); b.Clear(); b.Append(s); }
            if (b.Length > 0) yield return b.ToString();
        }
        static CalLine Line(string s)
        {
            bool quoted = false; int colon = -1, from = 0; var parts = new List<string>();
            for (int i = 0; i < s.Length; i++) { char c = s[i]; if (c == '"') quoted = !quoted; else if (!quoted && (c == ';' || c == ':')) { parts.Add(s.Substring(from, i - from)); from = i + 1; if (c == ':') { colon = i; break; } } }
            if (colon < 0) return null; var l = new CalLine { Name = parts[0].ToUpperInvariant(), Value = s.Substring(colon + 1) };
            foreach (string p in parts.Skip(1)) { int eq = p.IndexOf('='); if (eq > 0) { if (l.With == null) l.With = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); l.With[p.Substring(0, eq)] = p.Substring(eq + 1).Trim('"'); } } return l;
        }
    }

    // ==================================================================== the address
    class CalendarLink { public string Url, Name; }
    // Its text is for the user and has nothing private in it.
    class CalendarException : Exception { public readonly bool Refused; public CalendarException(string text, bool refused = false) : base(text) { Refused = refused; } }

    static class CalendarLinks
    {
        public const int Most = 8; internal const long MaxBytes = 32 * 1024 * 1024;
        internal static string FileName { get { return Path.Combine(Log.Dir, "calendar.dat"); } }
        public static DateTime Stamp() { try { return File.GetLastWriteTimeUtc(FileName); } catch (Exception) { return DateTime.MinValue; } }
        public static List<CalendarLink> Load(bool retry = false)
        {
            try { return Read(false); }
            catch (Exception e)
            {
                Log.Write("calendar: the saved address cannot be read: " + e.GetType().Name);
                if (retry && (e is IOException || e is UnauthorizedAccessException)) return null;
                return new List<CalendarLink>();
            }
        }
        // A file that cannot be opened now must not turn an edit into a replacement of the whole list. One that can never be read again, such as
        // one from another PC, is put aside (it stays encrypted), or no calendar could be connected any more.
        static List<CalendarLink> Read(bool editing)
        {
            string s = Exchange.Read(FileName); if (string.IsNullOrEmpty(s)) return new List<CalendarLink>();
            try { s = Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(s), null, DataProtectionScope.CurrentUser)); }
            catch (Exception e) when (editing && (e is CryptographicException || e is FormatException)) { File.Copy(FileName, FileName + ".bad", true); return new List<CalendarLink>(); }
            var lines = s.Split('\n'); var links = lines.Select(l => l.Split('\t')).Where(a => a.Length == 2 && Check(a[0]) == a[0]).Select(a => new CalendarLink { Url = a[0], Name = a[1] }).Take(Most).ToList();
            if (editing && lines.Length != links.Count) File.Copy(FileName, FileName + ".bad", true);
            return links;
        }
        internal static void Edit(CalendarLink link, bool remove)
        {
            var links = Read(true);
            if (remove) { if (links.RemoveAll(x => x.Url == link.Url) == 0) return; }
            else { if (links.Any(x => x.Url == link.Url)) return; if (links.Count >= Most) throw new InvalidOperationException(); links.Add(link); }
            Save(links);
        }
        public static void Save(List<CalendarLink> l)
        {
            if (l.Count == 0) { File.Delete(FileName); return; }
            var b = Encoding.UTF8.GetBytes(string.Join("\n", l.Select(i => i.Url + "\t" + Regex.Replace(i.Name ?? "", @"[\t\r\n]", " "))));
            Exchange.Write(FileName, Convert.ToBase64String(ProtectedData.Protect(b, null, DataProtectionScope.CurrentUser)), false);
        }
        // The address as it is asked for, or null: not one of Google's iCal addresses.
        public static string Check(string s)
        {
            s = (s ?? "").Trim(); if (s.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase)) s = "https://" + s.Substring(9);
            var m = Regex.Match(s, @"\Ahttps://(?:calendar|www)\.google\.com(/calendar/ical/[A-Za-z0-9%@._+-]{1,300}/(?:private-[0-9a-zA-Z]{8,128}|public)/(?:basic|full)\.ics)\z", RegexOptions.IgnoreCase); return m.Success ? "https://calendar.google.com" + m.Groups[1].Value : null;
        }
        static string Owner(string url) { try { string o = Uri.UnescapeDataString(url.Split('/')[5]); return o.Contains("@") ? o : null; } catch (Exception) { return null; } }

        static readonly Lazy<HttpClient> client = new Lazy<HttpClient>(delegate
        {
            var c = new HttpClient(new HttpClientHandler {
                AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = false,
                SslProtocols = System.Security.Authentication.SslProtocols.Tls12,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            }) { Timeout = TimeSpan.FromSeconds(40), MaxResponseContentBufferSize = MaxBytes };
            c.DefaultRequestHeaders.UserAgent.ParseAdd("MacShell/" + UpdateRelease.NameOf(UpdateRelease.Installed) + " (https://github.com/fallenqwe/MacShell)"); return c;
        });
        internal static Func<string, Task<string>> Source = Fetch; // tests replace it
        static async Task<string> Fetch(string url)
        {
            try
            {
                using (var reply = await client.Value.GetAsync(url).ConfigureAwait(false))
                {
                    int code = (int)reply.StatusCode; if (code == 429 || code >= 500) throw new CalendarException("Google сейчас не отвечает.");
                    if (code != 200) throw new CalendarException("Google не принимает эту ссылку. Скопируйте её ещё раз: если адрес сбросили, старый больше не работает.", true);
                    return Encoding.UTF8.GetString(await reply.Content.ReadAsByteArrayAsync().ConfigureAwait(false));
                }
            }
            catch (HttpRequestException) { throw new CalendarException("Нет связи с Google."); } // its own text may name the address
            catch (TaskCanceledException) { throw new CalendarException("Google слишком долго не отвечает."); }
        }
        public static async Task<ICal> Get(string url)
        {
            string text = await Source(url).ConfigureAwait(false);
            try { return ICal.Parse(text, Owner(url)); } catch (FormatException) { throw new CalendarException("Google прислал не календарь."); }
        }
    }

    // ==================================================================== the service
    // Runs with the notification centre, on the UI thread; asking Google and reading the answer take place beside it.
    static class CalendarService
    {
        class Held { public string Url; public ICal Data; public string Error; }
        const int Fresh = 15; static readonly TimeSpan Look = TimeSpan.FromSeconds(15);
        static DispatcherTimer timer; static List<Held> held = new List<Held>(); static DateTime stamp = DateTime.MinValue, next, asked, planned; static int run, fails; static bool busy;
        static readonly Dictionary<DateTime, List<CalEvent>> pages = new Dictionary<DateTime, List<CalEvent>>(); // six weeks by their first day
        static CalendarReminders reminders;
        public static event Action Changed;
        public static bool Connected { get { return held.Count > 0; } }
        // True until the first answer.
        public static bool Waiting { get { return held.Any(h => h.Data == null && h.Error == null); } }
        public static string Error { get { return held.Select(h => h.Error).FirstOrDefault(e => e != null); } }

        public static void Start()
        {
            Stop(); reminders = new CalendarReminders(); timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = Look }; timer.Tick += delegate { Tick(); }; Features.Changed += Check; Check(); timer.Start();
        }
        public static void Stop()
        {
            if (timer == null) return; timer.Stop(); timer = null; Features.Changed -= Check; run++; busy = false; held = new List<Held>(); pages.Clear(); stamp = DateTime.MinValue; if (reminders != null) reminders.Dispose(); reminders = null;
        }
        static void Tick() { try { Check(); if (held.Count == 0) return; if (DateTime.UtcNow >= next) Load(); Plan(false); if (held.Any(h => h.Data != null)) reminders.Tick(); } catch (Exception e) { Log.Write("calendar: " + e.GetType().Name); } }
        // The settings window, a process of its own, has added or removed an address.
        static void Check()
        {
            if (timer == null) return; var at = CalendarLinks.Stamp(); if (at == stamp) return;
            var links = CalendarLinks.Load(retry: true); if (links == null) return; // Retry the same stamp after a sharing violation.
            stamp = at; run++; busy = false; fails = 0;
            var old = held; held = links.Select(l => old.FirstOrDefault(h => h.Url == l.Url) ?? new Held { Url = l.Url }).ToList(); pages.Clear();
            // Stop reminders for removed calendars immediately, even while the remaining ones are offline.
            if (held.Count == 0) reminders.Clear(); else { Plan(true); Load(); } Tell();
        }
        static void Tell() { var c = Changed; if (c != null) c(); }
        // The panel was opened: what is older than a minute is asked for again.
        public static void Refresh() { Check(); if (timer != null && held.Count > 0 && DateTime.UtcNow - asked > TimeSpan.FromMinutes(1)) Load(); }
        static async void Load()
        {
            if (busy) return; busy = true; int me = run; asked = DateTime.UtcNow; next = asked.AddMinutes(Fresh); var l = held.ToList();
            try
            {
                var got = await Task.WhenAll(l.Select(h => Task.Run(async delegate
                {
                    try { return new Held { Data = await CalendarLinks.Get(h.Url).ConfigureAwait(false) }; }
                    catch (CalendarException e) { return new Held { Error = e.Message }; } catch (Exception e) { Log.Write("calendar: " + e.GetType().Name); return new Held { Error = "Не удалось прочитать календарь." }; }
                })));
                if (me != run) return; bool bad = false; TimeZoneInfo.ClearCachedData();
                for (int i = 0; i < l.Count; i++) { l[i].Error = got[i].Error; if (got[i].Data != null) l[i].Data = got[i].Data; else bad = true; } // without a connection the events read before stay
                fails = bad ? fails + 1 : 0; if (bad) next = asked.AddMinutes(Math.Min(Fresh, 1 << Math.Min(fails - 1, 4)));
                pages.Clear(); Plan(true); Tell();
            }
            catch (Exception e) { Log.Write("calendar: " + e.GetType().Name); }
            finally { if (me == run) busy = false; }
        }
        static void Plan(bool now)
        {
            if (reminders == null || (!now && !reminders.Outdated && DateTime.UtcNow - planned < TimeSpan.FromHours(1))) return;
            planned = DateTime.UtcNow;
            if (held.All(h => h.Data == null)) { reminders.Unload(); return; }
            var t = DateTime.Now; reminders.Plan(Between(t.AddDays(-1), t.AddDays(30)), t, held.All(h => h.Data != null));
        }
        static List<CalEvent> Between(DateTime from, DateTime to) { var l = new List<CalEvent>(); for (int i = 0; i < held.Count; i++) if (held[i].Data != null) l.AddRange(held[i].Data.Between(from, to, i)); return ICal.Sort(l); }
        // The six weeks that the month view shows.
        public static List<CalEvent> Page(DateTime first) { List<CalEvent> l; if (!pages.TryGetValue(first, out l)) { if (pages.Count > 24) pages.Clear(); pages[first] = l = Between(first, first.AddDays(42)); } return l; }
        internal static void Fill(params ICal[] data) { held = data.Select(d => new Held { Url = "", Data = d }).ToList(); pages.Clear(); Tell(); } // for the tests
    }
}
