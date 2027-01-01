// The card of one event: when, where, who, what it is about, and the way into the meeting. The text of an event can come from anybody who sends
// an invitation: it is shown as plain text, only https addresses are opened, and the host is always named. Nothing of it goes into the log.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace MacShell
{
    class CalGuest { public string Name = "", State = ""; public bool Yes; }
    // Meeting: it is sure to lead to a call; otherwise the event just names this page as its place.
    class CalJoin { public string Url, Host; public bool Meeting; }

    // What the list does not need is kept as it came and worked out when a card asks for it.
    class CalDetails
    {
        const int Raw = 20000, Most = 4000;
        string about, place, url, conference, owner; List<CalLine> people; string text; List<CalGuest> guests; CalJoin join; bool looked;
        public static CalDetails Of(CalPart p, string owner)
        {
            var d = new CalDetails { about = Cut(p.Text("DESCRIPTION")), place = Cut(p.Text("LOCATION")), url = Cut(p.Text("URL")), conference = Cut(p.Text("X-GOOGLE-CONFERENCE")), owner = owner, people = p.Lines.Where(l => l.Name == "ATTENDEE").Take(500).ToList() };
            return d.about == "" && d.place == "" && d.url == "" && d.conference == "" && d.people.Count == 0 ? null : d;
        }
        static string Cut(string s) { return s == null ? "" : s.Length > Raw ? s.Substring(0, char.IsHighSurrogate(s[Raw - 1]) ? Raw - 1 : Raw) : s; }
        static string Unescape(string s) { return Regex.Replace(s, @"\\(.)", m => m.Groups[1].Value == "n" || m.Groups[1].Value == "N" ? "\n" : m.Groups[1].Value); }

        // Google writes descriptions as HTML when they have links or lists in them.
        static string Plain(string s)
        {
            s = Unescape(s).Replace("\r", "");
            if (Regex.IsMatch(s, @"</?(?:br|p|a|b|i|u|s|em|strong|ul|ol|li|div|span|html|body|table|tr|td|h[1-6])\b[^<>]*>", RegexOptions.IgnoreCase))
            {
                s = Regex.Replace(s, @"<a\b[^<>]*?\bhref\s*=\s*[""']([^""'<>]*)[""'][^<>]*>([^<>]*)</a>", m => { string to = Unwrap(WebUtility.HtmlDecode(m.Groups[1].Value)), said = m.Groups[2].Value.Trim(); return said == "" || WebUtility.HtmlDecode(said) == to ? WebUtility.HtmlEncode(to) : said + " (" + WebUtility.HtmlEncode(to) + ")"; }, RegexOptions.IgnoreCase);
                s = Regex.Replace(s, @"<li\b[^<>]*>", "\n• ", RegexOptions.IgnoreCase); s = Regex.Replace(s, @"<(?:br|/p|/div|/ul|/ol|/tr|/h[1-6])\b[^<>]*>", "\n", RegexOptions.IgnoreCase); s = WebUtility.HtmlDecode(Regex.Replace(s, @"</?[a-z][^<>]*>", "", RegexOptions.IgnoreCase));
            }
            return s;
        }
        // The addresses that Google and Outlook put around another one.
        static string Unwrap(string s)
        {
            Uri u; if (!Uri.TryCreate(s, UriKind.Absolute, out u)) return s; string h = u.Host.ToLowerInvariant(), key = (h == "www.google.com" || h == "google.com") && u.AbsolutePath == "/url" ? "q" : h.EndsWith(".safelinks.protection.outlook.com", StringComparison.Ordinal) ? "url" : null; if (key == null) return s;
            foreach (string q in u.Query.TrimStart('?').Split('&')) if (q.StartsWith(key + "=", StringComparison.Ordinal)) return WebUtility.UrlDecode(q.Substring(key.Length + 1)); return s;
        }
        public string Text
        {
            get
            {
                if (text != null) return text; string s = Plain(about); s = Regex.Replace(s, @"-::~[:~]*::-.*?-::~[:~]*::-", "", RegexOptions.Singleline); // what Google adds about Meet
                s = Regex.Replace(s, @"[^\S\n]+", " "); s = Regex.Replace(s, @"[\p{Cc}-[\n]]", ""); s = Regex.Replace(s, @" ?\n ?", "\n"); s = Regex.Replace(s, @"\n{3,}", "\n\n").Trim();
                if (s.Length > Most) s = s.Substring(0, char.IsHighSurrogate(s[Most - 1]) ? Most - 1 : Most).TrimEnd() + "…"; return text = s;
            }
        }
        public List<CalGuest> Guests
        {
            get
            {
                if (guests != null) return guests; guests = new List<CalGuest>();
                foreach (var l in people)
                {
                    string kind = (l.Get("CUTYPE") ?? "").ToUpperInvariant(); if (kind == "RESOURCE" || kind == "ROOM") continue; string mail = Regex.Replace(l.Value.Trim(), @"\Amailto:", "", RegexOptions.IgnoreCase), name = (l.Get("CN") ?? "").Trim(), state = (l.Get("PARTSTAT") ?? "").ToUpperInvariant();
                    if (name == "") name = mail; if (owner != null && string.Equals(mail, owner, StringComparison.OrdinalIgnoreCase)) name = "Вы"; if (name == "") continue; name = Regex.Replace(name, @"[\s\p{Cc}]+", " "); if (name.Length > 100) name = name.Substring(0, char.IsHighSurrogate(name[99]) ? 99 : 100);
                    guests.Add(new CalGuest { Name = name, Yes = state == "ACCEPTED", State = state == "ACCEPTED" ? "придёт" : state == "DECLINED" ? "не придёт" : state == "TENTATIVE" ? "может быть" : "нет ответа" });
                }
                return guests;
            }
        }

        // ---------------------------------------------------------------- the way into the meeting
        static readonly string[][] Calls = { // host (or anything below it), how the path begins
            new[] { "meet.google.com", "/[a-z0-9]" }, new[] { "zoom.us", "/(?:j|my|w|s|wc)/" }, new[] { "zoom.com", "/(?:j|my|w|s|wc)/" }, new[] { "teams.microsoft.com", "/(?:l/meetup-join|meet)/" }, new[] { "teams.live.com", "/meet/" },
            new[] { "telemost.yandex.ru", "/j/" }, new[] { "telemost.yandex.com", "/j/" }, new[] { "telemost.360.yandex.ru", "/j/" }, new[] { "webex.com", "/." }, new[] { "whereby.com", "/." }, new[] { "meet.jit.si", "/." }, new[] { "ktalk.ru", "/." }, new[] { "jazz.sber.ru", "/." }, new[] { "salutejazz.ru", "/." },
            new[] { "vk.com", "/call/" }, new[] { "vk.ru", "/call/" }, new[] { "mts-link.ru", "/j/" }, new[] { "dion.vc", "/." }, new[] { "discord.gg", "/." }, new[] { "discord.com", "/(?:invite|channels)/" }, new[] { "app.slack.com", "/huddle/" }, new[] { "meet.goto.com", "/." }, new[] { "gotomeeting.com", "/." }, new[] { "facetime.apple.com", "/join" } };
        // Null: not an address that is opened.
        internal static CalJoin Link(string s)
        {
            Uri u; s = Unwrap((s ?? "").Trim()); if (s.Length > 2000 || !Uri.TryCreate(s, UriKind.Absolute, out u) || u.Scheme != Uri.UriSchemeHttps || u.UserInfo.Length > 0 || !u.IsDefaultPort || u.HostNameType != UriHostNameType.Dns) return null;
            string host = u.IdnHost.ToLowerInvariant().TrimEnd('.'); if (!host.Contains(".")) return null; // letters that only look like others are seen in the name
            return new CalJoin { Url = u.AbsoluteUri, Host = host, Meeting = Calls.Any(c => (host == c[0] || host.EndsWith("." + c[0], StringComparison.Ordinal)) && Regex.IsMatch(u.AbsolutePath, @"\A" + c[1], RegexOptions.IgnoreCase)) };
        }
        static IEnumerable<CalJoin> Links(string s) { return Regex.Matches(s, @"https://[^\s<>""'`{}|\\^]+", RegexOptions.IgnoreCase).Cast<Match>().Take(50).Select(m => Link(m.Value.TrimEnd('.', ',', ';', ':', '!', '?', ')', ']', '»', '”', '…'))).Where(l => l != null); }
        public CalJoin Join
        {
            get
            {
                if (looked) return join; looked = true; var c = Link(Unescape(conference)); if (c != null) { c.Meeting = true; return join = c; }
                string where = Unescape(place), page = Unescape(url); join = new[] { where, page, Plain(about) }.SelectMany(Links).FirstOrDefault(l => l.Meeting); if (join != null) return join;
                return join = Link(where) ?? Link(page); // a place that is nothing but an address
            }
        }
    }

    static class CalendarCard
    {
        internal static Action<string> Browse = delegate (string url) { Task.Run(delegate { try { Native.Open(url, null, null); } catch (Exception e) { Log.Write("calendar: a link was not opened: " + e.GetType().Name); } }); };
        public static CalJoin Join(CalEvent e) { return e.Info == null ? null : e.Info.Join; }
        public static string When(CalEvent e, DateTime today)
        {
            var last = e.AllDay ? e.End.AddDays(-1) : e.End; if (last.Date <= e.Start.Date) return CalendarView.DayName(e.Start.Date, today) + ", " + CalendarView.When(e, e.Start.Date);
            Func<DateTime, string> say = t => t.ToString(t.Year == today.Year ? "d MMMM" : "d MMMM yyyy", NotesWindow.Ru) + (e.AllDay ? "" : ", " + t.ToString("HH:mm")); return say(e.Start) + " – " + say(last);
        }
        static MacText Line(string s, double size, FontWeight weight, Brush brush, double top) { var t = MenuBarModule.Label(s, size, weight); t.Foreground = brush; t.TextWrapping = TextWrapping.Wrap; t.HorizontalAlignment = HorizontalAlignment.Left; t.Margin = new Thickness(0, top, 0, 0); return t; }

        // scroll: null when everything scrolls together anyway. go: opens an address.
        public static FrameworkElement View(CalEvent e, DateTime now, ScrollViewer scroll, Action back, Action google, Action<string> go)
        {
            var p = new StackPanel(); var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) }; var g = MenuBarModule.Glyph("\uE8A7", 11); g.HorizontalAlignment = HorizontalAlignment.Center;
            var web = new MenuBarModule.FlatButton(g, new Thickness(0), 6) { Width = 26, Height = 22, ToolTip = "Открыть в Google Календаре" }; AutomationProperties.SetName(web, "Открыть в Google Календаре"); web.Click += delegate { google(); }; DockPanel.SetDock(web, Dock.Right); head.Children.Add(web);
            var arrow = MenuBarModule.Glyph("\uE76B", 9); arrow.Margin = new Thickness(0, 0, 6, 0); var to = MenuBarModule.Label("К списку", 12, FontWeights.Medium); var all = new MenuBarModule.FlatButton(new StackPanel { Orientation = Orientation.Horizontal, Children = { arrow, to } }, new Thickness(7, 0, 8, 0), 6) { Height = 22, HorizontalAlignment = HorizontalAlignment.Left }; AutomationProperties.SetName(all, "К списку событий"); all.Click += delegate { back(); }; head.Children.Add(all); p.Children.Add(head);

            var title = Line(CalendarView.Title(e), 14, FontWeights.SemiBold, Theme.Text, 0); title.MaxHeight = 56; title.ClipToBounds = title.TipWhenTrimmed = true; var when = Line(When(e, now.Date), 12.5, FontWeights.Normal, Theme.SubText, 2);
            var bar = new Border { Width = 3, CornerRadius = new CornerRadius(1.5), Background = CalendarView.Colour(e.Calendar), Margin = new Thickness(0, 2, 9, 2) }; DockPanel.SetDock(bar, Dock.Left); p.Children.Add(new DockPanel { Margin = new Thickness(7, 0, 7, 0), Children = { bar, new StackPanel { Children = { title, when } } } });
            var join = Join(e);
            if (join != null)
            {
                bool blue = e.End > now || e.Start >= now; var b = new MenuBarModule.FlatButton(MenuBarModule.Label(join.Meeting ? "Подключиться" : "Открыть ссылку", 12.5, FontWeights.Medium), new Thickness(14, 0, 14, 0), Theme.ControlRadius) { Height = 28, NormalBrush = blue && join.Meeting ? Theme.Selection : Theme.Hover, HoverBrush = blue && join.Meeting ? Theme.Accent : Theme.Pressed };
                AutomationProperties.SetName(b, (join.Meeting ? "Подключиться, " : "Открыть ссылку, ") + join.Host); b.Click += delegate { go(join.Url); }; DockPanel.SetDock(b, Dock.Left);
                var host = MenuBarModule.Label(join.Host, 11.5); host.Foreground = Theme.SubText; host.TextTrimming = TextTrimming.CharacterEllipsis; host.TipWhenTrimmed = true; host.VerticalAlignment = VerticalAlignment.Center; host.Margin = new Thickness(10, 0, 0, 0); p.Children.Add(new DockPanel { Margin = new Thickness(7, 9, 7, 2), Children = { b, host } });
            }
            var more = new StackPanel { Margin = new Thickness(7, 0, 7, 4) }; Action<string> name = s => more.Children.Add(Line(s, 11.5, FontWeights.SemiBold, Theme.SubText, 9));
            if (e.Place.Length > 0 && (join == null || CalDetails.Link(e.Place) == null)) { name("Место"); more.Children.Add(Line(e.Place, 12.5, FontWeights.Normal, Theme.Text, 1)); }
            if (e.Info != null)
            {
                var l = e.Info.Guests; const int most = 12;
                if (l.Count > 0)
                {
                    int yes = l.Count(x => x.Yes); name("Участники: " + l.Count + (yes > 0 ? ", придут: " + yes : ""));
                    foreach (var x in l.Take(most)) { var s = MenuBarModule.Label(x.State, 11.5); s.Foreground = Theme.SubText; s.Margin = new Thickness(10, 0, 0, 0); DockPanel.SetDock(s, Dock.Right); var n = MenuBarModule.Label(x.Name, 12.5); n.TextTrimming = TextTrimming.CharacterEllipsis; n.TipWhenTrimmed = true; more.Children.Add(new DockPanel { Margin = new Thickness(0, 2, 0, 0), Children = { s, n } }); }
                    if (l.Count > most) more.Children.Add(Line("и ещё " + (l.Count - most), 12, FontWeights.Normal, Theme.SubText, 2));
                }
                if (e.Info.Text.Length > 0) { name("Описание"); more.Children.Add(Line(e.Info.Text, 12.5, FontWeights.Normal, Theme.Text, 1)); }
            }
            if (more.Children.Count > 0) if (scroll == null) p.Children.Add(more); else { scroll.Content = more; p.Children.Add(scroll); } return p;
        }
    }
}
