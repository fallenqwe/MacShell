// The desktop client's accessibility tree is the only catalogue. No OAuth
// credentials, browser profiles, private network endpoints or music files.
// All access to the provider is made on a worker, never on the shell thread.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Automation;

namespace MacShell
{
    internal enum SpotifyKind { Track, Playlist, Album }

    internal sealed class SpotifyItem
    {
        internal SpotifyKind Kind;
        internal string Title, Detail, Length, Address;
        internal SpotifyNode Target;
        internal bool Saved, Selected;
        internal string Key { get { return Kind + "|" + Title + "|" + (Kind == SpotifyKind.Track ? Detail + "|" + Length : Address ?? ""); } }

        internal bool Matches(string query)
        {
            string haystack = Title + " " + Detail;
            return query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .All(q => haystack.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }
    }

    // Read once using a subtree cache rather than a cross-process round trip
    // for every child, name and pattern. Keep only actionable nodes in a page.
    internal sealed class SpotifyNode
    {
        internal AutomationElement Element;
        internal ControlType Type;
        internal string Name = "", Url = "";
        internal bool Invokable;
        internal readonly List<SpotifyNode> Children = new List<SpotifyNode>();
        internal IEnumerable<SpotifyNode> All()
        {
            yield return this;
            foreach (var child in Children)
                foreach (var nested in child.All()) yield return nested;
        }

        internal static SpotifyNode Read(IntPtr hwnd)
        {
            var cache = new CacheRequest { TreeScope = TreeScope.Subtree };
            cache.Add(AutomationElement.NameProperty);
            cache.Add(AutomationElement.ControlTypeProperty);
            cache.Add(AutomationElement.IsInvokePatternAvailableProperty);
            cache.Add(ValuePattern.ValueProperty);
            var root = AutomationElement.FromHandle(hwnd).GetUpdatedCache(cache);
            return Copy(root, 0);
        }

        static SpotifyNode Copy(AutomationElement source, int depth)
        {
            var type = source.Cached.ControlType;
            var n = new SpotifyNode { Element = source, Type = type, Name = (source.Cached.Name ?? "").Trim(),
                Invokable = true.Equals(source.GetCachedPropertyValue(AutomationElement.IsInvokePatternAvailableProperty, true)) };
            if (type == ControlType.Hyperlink)
                n.Url = source.GetCachedPropertyValue(ValuePattern.ValueProperty, true) as string ?? "";
            var children = source.CachedChildren;
            if (children != null && depth < 64)
                foreach (AutomationElement child in children) n.Children.Add(Copy(child, depth + 1));
            return n;
        }

        internal string Link(string type)
        {
            if (Type != ControlType.Hyperlink || !Invokable || string.IsNullOrEmpty(Name)) return null;
            Uri u;
            if (!Uri.TryCreate(Url, UriKind.Absolute, out u) || u.Scheme != "https" ||
                (u.Host != "xpui.app.spotify.com" && u.Host != "open.spotify.com")) return null;
            var pieces = u.AbsolutePath.Trim('/').Split('/');
            if (pieces.Length != 2 || pieces[0] != type || pieces[1].Length == 0) return null;
            return u.AbsolutePath;
        }
    }

    internal sealed class SpotifyPage
    {
        internal readonly List<SpotifyItem> Picks = new List<SpotifyItem>(), Tracks = new List<SpotifyItem>();
        internal SpotifyNode Home, Back, Grid, Library, Play, Frame, FilterInput, FilterButton;
        internal string Context = "", Filter = "";
        internal bool CanFilter { get { return FilterInput != null || FilterButton != null; } }
        internal bool IsHome, Minimized;
        internal bool Ready { get { return Library != null || Picks.Count > 0 || Tracks.Count > 0; } }
        // No page at all: Chromium has not described it yet (SpotifyWake.cs). A page without music, as the sign-in one, is not blank.
        internal bool Blank { get { return Frame == null || !Frame.All().Skip(8).Any(); } }

        static readonly Regex playlist = new Regex(@"\b(playlist|плейлист)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex album = new Regex(@"\b(album|альбом)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex duration = new Regex(@"\b(?:[0-9]{1,2}:)?[0-9]{1,3}:[0-9]{2}\b", RegexOptions.CultureInvariant);
        static readonly Regex play = new Regex(@"^(?:Play|Воспроизвести|Слушать|Включить)(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        static readonly Regex pause = new Regex(@"^(?:Pause|Пауза|Приостановить)(?:\s|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static bool IsPlay(string name) { return play.IsMatch(name); }
        internal static bool Liked(string name)
        {
            return name.Equals("Liked Songs", StringComparison.OrdinalIgnoreCase) || name.Equals("Любимые треки", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool PlayContext(string command, string title)
        {
            var verb = play.Match(command);
            if (!verb.Success || title.Length == 0) return false;
            var target = command.Substring(verb.Length).Trim().Trim('«', '»', '“', '”', '"');
            // In Russian the word for Play can also introduce a Shuffle switch.
            return target == "" || target.Equals(title.Trim('«', '»', '“', '”', '"'), StringComparison.OrdinalIgnoreCase);
        }

        static bool IsButton(SpotifyNode n) { return n.Type == ControlType.Button && n.Invokable; }

        internal static SpotifyPage Parse(SpotifyNode root)
        {
            var page = new SpotifyPage();
            page.Frame = root.All().FirstOrDefault(n => n.Type == ControlType.Document);
            if (page.Frame == null) return page;
            var all = page.Frame.All().ToList();
            var grids = all.Where(n => n.Type == ControlType.DataGrid).ToList();
            var buttons = all.Where(IsButton).ToList();
            page.Home = buttons.FirstOrDefault(b => b.Name == "Home" || b.Name == "Главная");
            page.Back = buttons.FirstOrDefault(b => b.Name == "Go back" || b.Name == "Назад" || b.Name == "Перейти назад");
            Func<SpotifyNode, bool> inPlaylist = n => n.Name == "Search in playlist" || n.Name == "Найти в плейлисте" ||
                n.Name == "Поиск в плейлисте" || n.Name == "Искать в плейлисте" || n.Name == "Search in Liked Songs" || n.Name == "Поиск в любимых треках";
            page.FilterButton = buttons.FirstOrDefault(inPlaylist);
            page.FilterInput = all.FirstOrDefault(n => n.Type == ControlType.Edit && inPlaylist(n));
            page.IsHome = all.Any(n => n.Type == ControlType.Text && (n.Name == "Home" || n.Name == "Главная"));
            page.Library = grids.FirstOrDefault(g => g.Name == "Your Library" || g.Name == "Моя медиатека" || g.Name == "Медиатека" || g.Name == "Ваша медиатека");
            if (page.Library != null)
                foreach (var row in page.Library.Children.Where(n => n.Type == ControlType.DataItem))
                    page.AddSaved(row);

            foreach (var grid in grids.Where(g => g != page.Library))
            {
                foreach (var row in grid.Children.Where(n => n.Type == ControlType.DataItem))
                {
                    var song = Song(row);
                    if (song != null) page.Tracks.Add(song);
                }
                if (page.Tracks.Count == 0) continue;
                page.Context = grid.Name;
                page.Grid = grid;
                var region = all.FirstOrDefault(n => n.Children.Contains(grid));
                if (region != null)
                {
                    var controls = region.Children.TakeWhile(n => n != grid).SelectMany(n => n.All()).Where(IsButton);
                    page.Play = controls.FirstOrDefault(n => PlayContext(n.Name, grid.Name));
                }
                break;
            }

            var player = all.FirstOrDefault(n => n.Type == ControlType.Group &&
                (n.Name.StartsWith("Now playing:", StringComparison.OrdinalIgnoreCase) || n.Name.StartsWith("Сейчас играет", StringComparison.OrdinalIgnoreCase)));
            var playerLinks = new HashSet<SpotifyNode>(player == null ? Enumerable.Empty<SpotifyNode>() : player.All());
            foreach (var link in all.Where(n => n.Type == ControlType.Hyperlink && n.Invokable))
            {
                var key = link.Link("album") ?? link.Link("playlist") ?? (link.Link("collection") == "/collection/tracks" ? "/collection/tracks" : null);
                if (key == null) continue;
                // A link in the player can be labelled with the *track* title
                // even though its destination is the album. Prefer the album cell.
                if (playerLinks.Contains(link) || (Liked(link.Name) && key != "/collection/tracks")) continue;
                var type = key.StartsWith("/album/") ? SpotifyKind.Album : SpotifyKind.Playlist;
                var existing = page.Picks.FirstOrDefault(p => p.Address == key || (p.Kind == type && p.Saved && p.Title == link.Name && p.Address == null));
                if (existing != null)
                {
                    if (existing.Address == null) { existing.Target = link; existing.Address = key; }
                    // In the now-playing sidebar the descriptive link comes first,
                    // followed by the canonical album title for that same address.
                    else if (!existing.Saved && type == SpotifyKind.Album && existing.Title != link.Name)
                    { existing.Title = link.Name; existing.Target = link; }
                    continue;
                }
                page.Picks.Add(new SpotifyItem { Kind = type, Title = link.Name, Detail = type == SpotifyKind.Album ? "Альбом" : "Плейлист",
                    Address = key, Target = link });
            }
            return page;
        }

        void AddSaved(SpotifyNode row)
        {
            var title = row.All().FirstOrDefault(n => n.Type == ControlType.Group && n.Name != "");
            var button = row.All().FirstOrDefault(n => IsButton(n) && n.Name.Length > 0);
            if (button == null || title == null || !button.Name.StartsWith(title.Name, StringComparison.OrdinalIgnoreCase)) return;
            string tail = button.Name.Substring(title.Name.Length);
            var parts = tail.Split(new[] { '•', '·' }, 2);
            SpotifyKind type;
            if (Liked(title.Name) || playlist.IsMatch(parts[0])) type = SpotifyKind.Playlist;
            else if (album.IsMatch(parts[0])) type = SpotifyKind.Album;
            else return; // artists, podcasts, folders and non-music actions
            string detail = parts.Length > 1 ? parts[1].Trim() : "";
            if (detail.Length == 0) detail = type == SpotifyKind.Album ? "Альбом" : "Плейлист";
            if (Liked(title.Name)) detail = "В медиатеке";
            Picks.Add(new SpotifyItem { Kind = type, Title = title.Name, Detail = detail, Saved = true, Target = button });
        }

        static SpotifyItem Song(SpotifyNode row)
        {
            var cells = row.Children.Where(n => n.Type == ControlType.DataItem).ToList();
            if (cells.Count < 2) return null;
            // Only the playback control in the number cell is eligible. Never
            // invoke the row itself, a save/remove button or the overflow menu.
            var key = cells[0].All().FirstOrDefault(b => IsButton(b) && (IsPlay(b.Name) || pause.IsMatch(b.Name)));
            if (key == null || cells[1].Name.Length == 0) return null;
            var links = row.All().Where(n => n.Type == ControlType.Hyperlink).ToList();
            string artist = string.Join(", ", links.Where(n => n.Link("artist") != null).Select(n => n.Name).Distinct());
            string title = cells[1].Name;
            var time = duration.Matches(cells[cells.Count - 1].Name);
            return new SpotifyItem { Kind = SpotifyKind.Track, Title = title, Detail = artist, Target = key,
                Selected = pause.IsMatch(key.Name), Length = time.Count == 0 ? "" : time[0].Value };
        }
    }

    internal enum SpotifyAction { Read, Home, Open, Back, Filter, More, MoreSaved, PlayTrack, PlayList }

    internal sealed class SpotifyNotice : Exception
    {
        internal SpotifyNotice(string message) : base(message) { }
    }

    internal sealed class SpotifyDesktop
    {
        const string Outdated = "Список в Spotify изменился. Обновите медиатеку.";
        const string Sleeping = "Spotify не отдал список. Откройте клиент один раз и снова сверните его.";
        const string Empty = "В Spotify не видно медиатеки. Откройте его и проверьте, что вы вошли в аккаунт.";
        readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        IntPtr window;
        uint owner;
        internal IntPtr Window; // for the tests

        internal static IntPtr FindWindow()
        {
            var processes = Process.GetProcessesByName("Spotify");
            var ids = new HashSet<uint>();
            foreach (var p in processes) using (p) ids.Add((uint)p.Id);
            if (ids.Count == 0) return IntPtr.Zero;
            IntPtr best = IntPtr.Zero;
            Native.EnumWindows(delegate(IntPtr h, IntPtr arg)
            {
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                if (!ids.Contains(pid) || Native.Class(h) != "Chrome_WidgetWin_1") return true;
                if (Native.IsWindowVisible(h)) { best = h; return false; }
                RECT r;
                if (Native.GetWindowRect(h, out r) && r.Width > 300 && r.Height > 200) best = h;
                return true;
            }, IntPtr.Zero);
            return best;
        }

        bool Alive()
        {
            uint pid; return window != IntPtr.Zero && Native.IsWindow(window) &&
                Native.GetWindowThreadProcessId(window, out pid) != 0 && pid == owner;
        }

        // Chromium sometimes defers the next accessibility update while iconic.
        // Ask it to lay out the root document, without restoring or focusing it.
        internal static void Layout(SpotifyPage page)
        {
            if (page?.Frame?.Element == null) return;
            try
            {
                object pattern;
                if (page.Frame.Element.TryGetCurrentPattern(ScrollItemPattern.Pattern, out pattern))
                    ((ScrollItemPattern)pattern).ScrollIntoView();
            }
            catch (Exception) { } // a navigation replaced the document
        }

        static void Wait(int ms, CancellationToken cancel)
        {
            if (cancel.WaitHandle.WaitOne(ms)) cancel.ThrowIfCancellationRequested();
        }

        SpotifyPage Capture(CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            if (!Alive()) throw new SpotifyNotice("Spotify закрыт. Запустите его и обновите список.");
            var result = SpotifyPage.Parse(SpotifyNode.Read(window));
            result.Minimized = Native.IsIconic(window);
            cancel.ThrowIfCancellationRequested();
            return result;
        }

        void Invoke(SpotifyNode n, CancellationToken cancel)
        {
            if (n?.Element == null || !n.Invokable || !Alive()) throw new SpotifyNotice(Outdated);
            var e = n.Element;
            if (e.Current.ControlType != n.Type || (e.Current.Name ?? "").Trim() != n.Name || !e.Current.IsEnabled ||
                (n.Type == ControlType.Hyperlink && !n.Url.Equals(e.GetCurrentPropertyValue(ValuePattern.ValueProperty))))
                throw new SpotifyNotice(Outdated);
            object action;
            if (!e.TryGetCurrentPattern(InvokePattern.Pattern, out action)) throw new SpotifyNotice(Outdated);
            cancel.ThrowIfCancellationRequested();
            ((InvokePattern)action).Invoke();
        }

        internal SpotifyPage Run(SpotifyAction action, SpotifyPage current, SpotifyItem item, CancellationToken cancel, string query = "")
        {
            if (!gate.Wait(3500, cancel)) throw new SpotifyNotice("Spotify пока не отвечает. Повторите чуть позже.");
            try
            {
                if (action == SpotifyAction.Read || action == SpotifyAction.Back || action == SpotifyAction.Home || action == SpotifyAction.Open)
                    ClearFilter();
                if (action == SpotifyAction.Read)
                {
                    window = Window != IntPtr.Zero ? Window : FindWindow();
                    Native.GetWindowThreadProcessId(window, out owner);
                    SpotifyPage page = null;
                    for (int i = 0; i < 5; i++)
                    {
                        if (i != 0) { Layout(page); Wait(210, cancel); }
                        page = Capture(cancel);
                        if (page.Ready) return page;
                        if (i == 2 && page.Blank) break;
                    }
                    if (page.Blank)
                    {
                        var since = new Stopwatch(); // a page without music need not be awaited to the end
                        bool up = SpotifyWake.Run(window, delegate { page = Capture(cancel); if (!page.Blank) since.Start(); return page.Ready || since.ElapsedMilliseconds > 1200; }, ms => Wait(ms, cancel));
                        if (page.Ready) { var after = Capture(cancel); return after.Ready ? after : page; }
                        if (page.Blank) Log.Write("spotify library: blank" + (up ? ", also when woken" : ", not woken"));
                    }
                    if (!page.Blank) Log.Write("spotify library: no music on the page, " + page.Frame.All().Count() + " parts");
                    throw new SpotifyNotice(page.Blank ? Sleeping : Empty);
                }
                if (current == null || !Alive()) throw new SpotifyNotice(Outdated);
                if (action == SpotifyAction.Filter) return Filter(current, query.Trim(), cancel);
                if (action == SpotifyAction.More || action == SpotifyAction.MoreSaved)
                    return Scroll(current, action == SpotifyAction.MoreSaved, cancel);

                if (action == SpotifyAction.PlayTrack || action == SpotifyAction.PlayList)
                {
                    // Never retry playback or issue a global media key. A recycled
                    // row must still describe the exact item the user selected.
                    if (action == SpotifyAction.PlayTrack && (item == null || !current.Tracks.Contains(item)))
                        throw new SpotifyNotice(Outdated);
                    var check = Capture(cancel);
                    if (check.Context != current.Context) throw new SpotifyNotice(Outdated);
                    SpotifyNode play;
                    if (action == SpotifyAction.PlayTrack)
                    {
                        var match = check.Tracks.FirstOrDefault(t => t.Key == item.Key &&
                            Automation.Compare(t.Target.Element, item.Target.Element));
                        if (match == null || match.Selected) throw new SpotifyNotice(Outdated);
                        // The same song can change from Pause to Play while the popup is open.
                        if (!item.Selected && match.Target.Name != item.Target.Name) throw new SpotifyNotice(Outdated);
                        play = match.Target;
                    }
                    else
                    {
                        if (check.Play == null || current.Play == null || check.Play.Name != current.Play.Name ||
                            !Automation.Compare(check.Play.Element, current.Play.Element)) throw new SpotifyNotice(Outdated);
                        play = check.Play;
                    }
                    if (!SpotifyPage.IsPlay(play.Name)) throw new SpotifyNotice(Outdated);
                    Invoke(play, cancel);
                    Layout(current);
                    return current;
                }

                SpotifyNode target = action == SpotifyAction.Home ? current.Home :
                    action == SpotifyAction.Back ? current.Back : item?.Target;
                if (action == SpotifyAction.Open && (item == null || !current.Picks.Contains(item))) throw new SpotifyNotice(Outdated);
                if (action == SpotifyAction.Open && item.Title == current.Context && current.Tracks.Count > 0) return current;
                Invoke(target, cancel);
                var watch = Stopwatch.StartNew();
                do
                {
                    Wait(watch.ElapsedMilliseconds < 850 ? 125 : 290, cancel);
                    Layout(current);
                    var next = Capture(cancel);
                    if (!next.Ready) continue;
                    if (action == SpotifyAction.Open && next.Tracks.Count > 0 && next.Context.Equals(item.Title, StringComparison.OrdinalIgnoreCase)) return next;
                    if (action == SpotifyAction.Home && next.IsHome && next.Picks.Count > 0) return next;
                    if (action == SpotifyAction.Back && (next.IsHome || (next.Context.Length > 0 && next.Context != current.Context))) return next;
                } while (watch.ElapsedMilliseconds < 4800);
                throw new SpotifyNotice("Spotify пока не показал этот раздел. Обновите список или выберите другой.");
            }
            catch (ElementNotAvailableException) { throw new SpotifyNotice(Outdated); }
            finally { gate.Release(); }
        }


        ValuePattern listFilter;
        string entered;

        // Restore only text we put there ourselves. If the user starts editing
        // the same field in Spotify, ownership immediately returns to them.
        void ClearFilter()
        {
            var field = listFilter; listFilter = null;
            if (field != null)
            {
                try { if (field.Current.Value == entered && !string.IsNullOrEmpty(entered)) field.SetValue(""); }
                catch (Exception) { } // the page or the client has gone
            }
            entered = null;
        }

        internal void Release()
        {
            Task.Run(delegate
            {
                gate.Wait();
                try { ClearFilter(); }
                finally { gate.Release(); }
            });
        }

        SpotifyPage Filter(SpotifyPage page, string query, CancellationToken cancel)
        {
            const string unavailable = "В этом списке доступен только фильтр загруженных треков.";
            if (page.FilterButton == null && page.FilterInput == null) throw new SpotifyNotice(unavailable);
            string context = page.Context;
            var source = page;
            if (source.FilterInput == null)
            {
                Invoke(page.FilterButton, cancel);
                for (int i = 0; i < 15; i++)
                {
                    Wait(180, cancel); Layout(page);
                    source = Capture(cancel);
                    if (source.FilterInput != null) break;
                }
            }
            object input;
            if (source.FilterInput?.Element == null || source.Context != context ||
                !source.FilterInput.Element.TryGetCurrentPattern(ValuePattern.Pattern, out input))
                throw new SpotifyNotice(unavailable);
            var field = (ValuePattern)input;
            var value = field.Current.Value;
            if (field.Current.IsReadOnly || (!string.IsNullOrEmpty(value) && value != entered))
                throw new SpotifyNotice("В Spotify уже введён другой запрос. Я оставил его без изменений.");
            cancel.ThrowIfCancellationRequested();
            listFilter = field; entered = query;
            field.SetValue(query);
            // Wait for the provider's result, not just the edit's Value change.
            // The client can remove the track grid when there are no matches.
            var watch = Stopwatch.StartNew();
            var before = page.Tracks.Select(t => t.Key).ToList();
            do
            {
                Wait(225, cancel); Layout(page);
                var result = Capture(cancel);
                if (result.FilterInput == null || field.Current.Value != query) continue;
                if (result.Context != context && (result.Grid != null || !result.Frame.All().Any(n => n.Type == ControlType.Text && n.Name == context))) continue;
                if (before.SequenceEqual(result.Tracks.Select(t => t.Key)) && watch.ElapsedMilliseconds < 2700) continue;
                if (query.Length == 0 && result.Tracks.Count == 0) continue;
                result.Context = context; result.Filter = query;
                return result;
            } while (watch.ElapsedMilliseconds < 4000);
            throw new SpotifyNotice("Spotify не успел отфильтровать треки. Обновите список.");
        }

        static ScrollPattern Scroller(SpotifyNode node)
        {
            var e = node?.Element;
            for (int i = 0; i < 6 && e != null; i++)
            {
                object result;
                if (e.TryGetCurrentPattern(ScrollPattern.Pattern, out result) && ((ScrollPattern)result).Current.VerticallyScrollable)
                    return (ScrollPattern)result;
                if (e.Current.ControlType == ControlType.Document) break;
                e = TreeWalker.ControlViewWalker.GetParent(e);
            }
            return null;
        }

        SpotifyPage Scroll(SpotifyPage current, bool library, CancellationToken cancel)
        {
            var view = Scroller(library ? current.Library : current.Grid);
            if (view == null || view.Current.VerticalScrollPercent >= 99.98) throw new SpotifyNotice("Все доступные строки уже показаны.");
            double before = view.Current.VerticalScrollPercent;
            var known = new HashSet<string>((library ? current.Picks : current.Tracks).Select(i => i.Key));
            for (int i = 0; i < 3; i++)
            {
                cancel.ThrowIfCancellationRequested();
                view.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement);
                for (int tick = 0; tick < (i < 2 ? 3 : 12); tick++)
                {
                    Wait(tick < 3 ? 145 : 320, cancel); Layout(current);
                    var page = Capture(cancel);
                    if (page.Context != current.Context) throw new SpotifyNotice(Outdated);
                    page.Filter = current.Filter;
                    if ((library ? page.Picks : page.Tracks).Any(p => !known.Contains(p.Key))) return page;
                }
                if (view.Current.VerticalScrollPercent >= 99.98) break;
            }
            if (view.Current.VerticalScrollPercent != before) view.SetScrollPercent(-1, before);
            throw new SpotifyNotice("Других строк Spotify сейчас не показывает.");
        }
    }
}
