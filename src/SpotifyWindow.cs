using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ButtonFace = MacShell.MenuBarModule.FlatButton;
using static MacShell.MenuBarModule;

namespace MacShell
{
    internal sealed class SpotifyWindow : IslandWindow
    {
        readonly SpotifyDesktop desktop = new SpotifyDesktop();
        readonly SpotifyBrowser browser;
        readonly ButtonFace reload;
        CancellationTokenSource reading;
        protected override string Folder { get { return Place("Spotify"); } }

        internal SpotifyWindow(Action<int> step, Action<bool> mode) : this(step, mode, Button("\uE72C", "Обновить медиатеку", delegate { }), WidgetArt.Spotify(23)) { }
        SpotifyWindow(Action<int> step, Action<bool> mode, ButtonFace refresh, FrameworkElement logo)
            : base("Медиатека Spotify", "Spotify", "spotify", 394, 552, 326, 380, false, logo, refresh)
        {
            logo.Margin = new Thickness(14, 0, 0, 0);
            reload = refresh; reload.Click += delegate { Request(SpotifyAction.Read, null); };
            browser = new SpotifyBrowser(step, mode, Request); room.Child = browser;
            win.PreviewKeyDown += delegate (object sender, KeyEventArgs e)
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    if (browser.Search.Text.Length > 0) browser.Search.Clear();
                    else Close();
                }
                if (e.Key == Key.F5 && reload.IsEnabled) { e.Handled = true; Request(SpotifyAction.Read, null); }
                if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
                { e.Handled = true; browser.Search.Focus(); browser.Search.SelectAll(); }
            };
        }
        internal void Music(CcMusic m) { browser.Music(m); }
        protected override void Focus() { browser.Search.Focus(); }
        protected override void Opening() { browser.Reset(); }
        protected override void Opened() { Motion.Card.Play(browser); Request(SpotifyAction.Read, null); }
        protected override void Fit() { }
        protected override void Closed() { Cancel(); }
        protected override void Ended() { Cancel(); }
        void Cancel()
        {
            var old = reading; reading = null; old?.Cancel();
            desktop.Release(); browser.Reset(); reload.IsEnabled = true;
        }

        async void Request(SpotifyAction action, SpotifyItem item)
        {
            if (!IsOpen || disposed || reading != null) return;
            var token = reading = new CancellationTokenSource();
            var page = browser.Page; var query = browser.Search.Text;
            reload.IsEnabled = false;
            browser.Loading(action, item);
            bool detached = false;
            try
            {
                var task = Task.Run(() => desktop.Run(action, page, item, token.Token, query));
                var timeout = Task.Delay(8500, token.Token);
                if (await Task.WhenAny(task, timeout) != task)
                {
                    token.Cancel();
                    if (reading == token) browser.Error("Spotify не отвечает. Попробуйте обновить список.");
                    detached = true;
                    _ = task.ContinueWith(t => { var ignored = t.Exception; token.Dispose(); }, TaskScheduler.Default);
                    return;
                }
                var result = await task;
                if (reading == token) browser.Show(result, action);
            }
            catch (OperationCanceledException) { }
            catch (Exception e)
            {
                if (reading != token) return;
                // Provider error text can include private playlist names.
                if (!(e is SpotifyNotice)) Log.Write("spotify library: " + e.GetType().Name);
                browser.Error(e is SpotifyNotice ? e.Message : "Не удалось прочесть медиатеку. Обновите список.");
            }
            finally
            {
                if (reading == token) { reading = null; reload.IsEnabled = true; browser.Ready(); }
                if (!detached) { if (!token.IsCancellationRequested) token.Cancel(); token.Dispose(); }
            }
        }
    }

    // Kept separate from the native window so the same UI and interactions can
    // be exercised with a synthetic library and no running client.
    internal sealed class SpotifyBrowser : DockPanel
    {
        internal SpotifyPage Page { get; private set; }
        internal readonly TextBox Search;
        readonly Action<SpotifyAction, SpotifyItem> request;
        readonly Action<int> transport;
        readonly Action<bool> mode;
        readonly Border now = new Border { Background = Theme.Card, CornerRadius = new CornerRadius(13), Margin = new Thickness(12, 11, 12, 10) };
        readonly Grid tabs = new Grid { Height = 32, Margin = new Thickness(3) };
        readonly StackPanel rows = new StackPanel { Margin = new Thickness(8, 0, 8, 10) };
        readonly ScrollViewer scroll;
        readonly Border context = new Border { Margin = new Thickness(12, 2, 12, 6) };
        readonly Border notice = new Border { Margin = new Thickness(12, 0, 12, 5), Visibility = Visibility.Collapsed };
        readonly MacText hint;
        readonly ButtonFace clear;
        readonly DispatcherTimer filter = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(65) };
        static readonly Tone green = Theme.Duo(0xFF54E58D, 0xFF086D36);
        static readonly Tone greenTint = Theme.Duo(0x3031D46F, 0x201EBE65);
        static readonly Tone selected = Theme.Duo(0xFF515154, 0xFFFFFFFF);
        static readonly Tone purple = Theme.Duo(0xFFD0BAFF, 0xFF6A3FCB);
        CcMusic music;
        bool busy, changing, searchPending, filterPending;
        SpotifyKind tab, previous, sourceTab;
        string lastQuery, sourceQuery;
        int visible;

        internal SpotifyBrowser(Action<int> step, Action<bool> modes, Action<SpotifyAction, SpotifyItem> run)
        {
            request = run; transport = step; mode = modes;
            Background = Theme.Solid;
            Top(now); Music(null);
            for (int i = 0; i < 3; i++) tabs.ColumnDefinitions.Add(new ColumnDefinition());
            Top(new Border { Child = tabs, Background = Theme.Hover, CornerRadius = new CornerRadius(10), Margin = new Thickness(12, 0, 12, 0) });
            var field = new DockPanel();
            var glass = Glyph("\uE721", 13); glass.Foreground = Theme.SubText; glass.Margin = new Thickness(0, 0, 7, 0); field.Children.Add(glass);
            hint = Label("", 13); hint.Foreground = Theme.SubText; hint.IsHitTestVisible = false; hint.Margin = new Thickness(2, 0, 0, 0);
            Search = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Theme.Text,
                CaretBrush = green, SelectionBrush = Theme.Accent, FontFamily = ChatLabel.Family, FontSize = 13, VerticalContentAlignment = VerticalAlignment.Center,
                MaxLength = 128, ContextMenu = null, Padding = new Thickness(0), FocusVisualStyle = null };
            clear = Small("\uE711", "Очистить фильтр", 11, () => { Search.Clear(); Search.Focus(); });
            clear.Visibility = Visibility.Collapsed; DockPanel.SetDock(clear, Dock.Right); field.Children.Add(clear);
            field.Children.Add(new Grid { Children = { hint, Search } });
            Top(new Border { Height = 34, Background = Theme.Hover, CornerRadius = new CornerRadius(10), Child = field,
                Padding = new Thickness(10, 0, 4, 0), Margin = new Thickness(12, 9, 12, 8) });
            Top(notice); Top(context);
            scroll = new ScrollViewer { Content = rows, Focusable = false, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Children.Add(scroll);
            filter.Tick += delegate { Filter(); };
            Search.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter && tab == SpotifyKind.Track) { e.Handled = true; SearchAll(); }
            };
            Search.TextChanged += delegate
            {
                hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                clear.Visibility = Search.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                searchPending = false;
                if (changing) return;
                filter.Stop(); filter.Start();
            };
            Reset();
        }

        void Filter()
        {
            filter.Stop(); filterPending = busy;
            if (busy) return;
            if (Page != null && Search.Text.Trim().Length == 0 && Page.Filter.Length > 0)
                request(SpotifyAction.Filter, null);
            else Render();
        }
        internal void SearchAll()
        {
            if (busy) { searchPending = true; return; }
            searchPending = false;
            if (tab != SpotifyKind.Track || Page == null || !Page.CanFilter || Page.Filter == Search.Text.Trim()) return;
            filter.Stop(); filterPending = false; request(SpotifyAction.Filter, null);
        }

        void Top(FrameworkElement v) { SetDock(v, Dock.Top); Children.Add(v); }
        static ButtonFace ActionButton(UIElement child, string title, Action act, double radius = 9)
        {
            if (child is MacText text) { text.HorizontalAlignment = HorizontalAlignment.Center; text.TextAlignment = TextAlignment.Center; }
            var b = new ButtonFace(child, new Thickness(0), radius);
            AutomationProperties.SetName(b, title);
            b.Click += delegate { act(); };
            return b;
        }

        static ButtonFace Small(string code, string title, double size, Action act)
        {
            var b = ActionButton(Glyph(code, size), title, act, 16);
            b.Height = b.Width = 29; b.ToolTip = title;
            b.VerticalAlignment = VerticalAlignment.Center;
            return b;
        }

        static FrameworkElement Caption(string a, string b, Brush ink = null, double size = 13)
        {
            var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            lines.Children.Add(new ChatLabel(a, size, FontWeights.SemiBold, ink));
            if (!string.IsNullOrEmpty(b)) lines.Children.Add(new ChatLabel(b, 12, FontWeights.Normal, Theme.SubText) { Margin = new Thickness(0, 2, 0, 0) });
            return lines;
        }

        internal void Music(CcMusic song)
        {
            bool different = song?.Title != music?.Title || song?.Artist != music?.Artist || song?.Playing != music?.Playing;
            music = song;
            var row = new DockPanel { Margin = new Thickness(10, 9, 8, 9) };
            var cover = song?.Image == null ? WidgetArt.Spotify(44) :
                (FrameworkElement)new Border { Width = 44, Height = 44, Background = song.Image, CornerRadius = new CornerRadius(9) };
            cover.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(cover);
            if (song != null)
            {
                var controls = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
                var prev = Small("\uE892", "Предыдущий трек", 14, () => transport(-1));
                var toggle = Small(song.Playing ? "\uE769" : "\uE768", song.Playing ? "Пауза" : "Воспроизвести", 16, () => transport(0));
                toggle.Width = toggle.Height = 32; toggle.NormalBrush = greenTint;
                var next = Small("\uE893", "Следующий трек", 14, () => transport(1));
                prev.IsEnabled = song.CanPrevious; next.IsEnabled = song.CanNext; toggle.IsEnabled = song.CanPlay;
                // Always here, also when the island does without them.
                var shuffle = new ModeButton(true, 26, mode); var repeat = new ModeButton(false, 26, mode); shuffle.Show(song); repeat.Show(song);
                foreach (var b in new[] { shuffle.View, prev, toggle, next, repeat.View }) controls.Children.Add(b);
                DockPanel.SetDock(controls, Dock.Right); row.Children.Add(controls);
            }
            row.Children.Add(Caption(song == null ? "Ничего не играет" : song.Title,
                song == null ? "Выберите музыку из списка" : song.Artist, null, 14));
            now.Child = row;
            if (different && Page != null && tab == SpotifyKind.Track && !busy) Render(true);
        }

        internal void Reset()
        {
            filter.Stop(); Page = null; tab = previous = SpotifyKind.Playlist; busy = searchPending = false;
            openedHere = false; sourceQuery = null; lastQuery = ""; SetText(""); notice.Visibility = Visibility.Collapsed;
            rows.Children.Clear(); context.Child = null; Tabs(); Ready();
        }

        void SetText(string value)
        {
            filter.Stop(); filterPending = false; changing = true; Search.Text = value ?? ""; changing = false;
        }
        internal void Loading(SpotifyAction action, SpotifyItem item)
        {
            busy = true; rows.IsEnabled = tabs.IsEnabled = context.IsEnabled = false;
            // The user may start typing before a minimized client has drawn the
            // next page. Give the filter to the destination at click time.
            if (action == SpotifyAction.Open || action == SpotifyAction.Back || action == SpotifyAction.Home)
            {
                sourceTab = tab; sourceQuery = Search.Text;
                tab = action == SpotifyAction.Open ? SpotifyKind.Track :
                    action == SpotifyAction.Back ? previous : tab == SpotifyKind.Track ? SpotifyKind.Playlist : tab;
                SetText(action == SpotifyAction.Back ? lastQuery : "");
                Tabs();
            }
            if (sourceQuery != null || Page == null) Placeholders();
            string text = action == SpotifyAction.Open ? "Открываю " + Display(item.Title) + "…" :
                action == SpotifyAction.PlayTrack || action == SpotifyAction.PlayList ? "Передаю в Spotify…" :
                action == SpotifyAction.Filter ? "Ищу в плейлисте…" : action == SpotifyAction.Read ? "Читаю медиатеку…" : "Загружаю список…";
            var message = Label(text, 12); message.Foreground = Theme.SubText;
            message.TextTrimming = TextTrimming.CharacterEllipsis;
            notice.Child = message; notice.Visibility = Visibility.Visible;
        }

        // Static placeholders keep the old rows out of view without a rendering
        // loop or a guessed completion percentage.
        void Placeholders()
        {
            context.Child = null; rows.Children.Clear(); scroll.ScrollToTop();
            foreach (int width in new[] { 137, 183, 121, 165, 151, 107 })
            {
                var row = new DockPanel { Height = 49, Margin = new Thickness(8, 0, 8, 0) };
                row.Children.Add(new Border { Width = 33, Height = 33, CornerRadius = new CornerRadius(17), Background = Theme.Hover, Margin = new Thickness(0, 0, 10, 0) });
                var lines = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
                lines.Children.Add(new Border { Height = 9, Width = width, CornerRadius = new CornerRadius(5), Background = Theme.Hover });
                lines.Children.Add(new Border { Height = 7, Width = 81, CornerRadius = new CornerRadius(4), Background = Theme.Hover,
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 0) });
                row.Children.Add(lines); rows.Children.Add(row);
            }
        }

        internal void Error(string message)
        {
            searchPending = false;
            if (sourceQuery != null)
            {
                tab = sourceTab; SetText(sourceQuery); sourceQuery = null;
                Tabs(); Render();
            }
            if (Page == null) rows.Children.Clear();
            var retry = Small("\uE72C", "Повторить загрузку", 14, () => request(SpotifyAction.Read, null));
            var text = Label(message, 12); text.Foreground = Theme.SubText; text.TextWrapping = TextWrapping.Wrap;
            DockPanel.SetDock(retry, Dock.Right);
            notice.Child = new Border { Background = Theme.Card, Padding = new Thickness(10, 6, 5, 6), CornerRadius = new CornerRadius(9),
                Child = new DockPanel { Children = { retry, text } } };
            notice.Visibility = Visibility.Visible;
        }

        internal void Ready()
        {
            busy = false;
            rows.IsEnabled = context.IsEnabled = tabs.IsEnabled = Page != null;
            // The debounce timer may have expired while the old page was disabled.
            if (searchPending) SearchAll();
            if (filterPending) Filter();
        }

        internal void Show(SpotifyPage page, SpotifyAction action)
        {
            notice.Visibility = Visibility.Collapsed;
            if (action == SpotifyAction.PlayTrack || action == SpotifyAction.PlayList) { if (!filterPending) Render(true); return; }
            if (action == SpotifyAction.Open)
            {
                previous = sourceTab; lastQuery = sourceQuery ?? "";
                tab = SpotifyKind.Track;
            }
            else if (action == SpotifyAction.Back)
            {
                tab = previous == SpotifyKind.Track && page.Tracks.Count == 0 ? SpotifyKind.Playlist : previous;
            }
            else if (action == SpotifyAction.Home)
            {
                previous = tab;
            }
            else if (action == SpotifyAction.Read && (Page == null || Page.Context != page.Context))
            {
                tab = page.Tracks.Count != 0 ? SpotifyKind.Track : SpotifyKind.Playlist;
                previous = SpotifyKind.Playlist;
            }
            if (action == SpotifyAction.Open) openedHere = true;
            if (action == SpotifyAction.Back || action == SpotifyAction.Home || action == SpotifyAction.Read) openedHere = false;
            filter.Stop(); filterPending = false; sourceQuery = null; Page = page;
            Tabs(); Render();
            // A clear while the remote filter is still running must also clear
            // that filter once its result arrives.
            if (Search.Text.Trim().Length == 0 && page.Filter.Length > 0)
            { filter.Stop(); filter.Start(); }
            if (IsVisible) (action == SpotifyAction.Back ? Motion.Previous : Motion.Next).Play(rows);
        }

        static string Display(string title) { return SpotifyPage.Liked(title) ? "Любимые треки" : title; }

        void Choose(SpotifyKind next)
        {
            if (Page == null || busy || tab == next) return;
            notice.Visibility = Visibility.Collapsed;
            if (next == SpotifyKind.Track && Page.Tracks.Count == 0)
            {
                var liked = Page.Picks.FirstOrDefault(p => SpotifyPage.Liked(p.Title));
                if (liked != null) { request(SpotifyAction.Open, liked); return; }
            }
            var animation = next < tab ? Motion.Previous : Motion.Next;
            tab = next; SetText(""); Tabs(); Render();
            if (Page.Filter.Length != 0) request(SpotifyAction.Filter, null);
            if (IsVisible) animation.Play(rows);
        }

        void Tabs()
        {
            tabs.Children.Clear();
            string[] labels = { "Треки", "Плейлисты", "Альбомы" };
            for (int i = 0; i < labels.Length; i++)
            {
                var kind = (SpotifyKind)i;
                var title = Label(labels[i], 12, kind == tab ? FontWeights.SemiBold : FontWeights.Medium);
                title.Foreground = kind == tab ? Theme.Text : Theme.SubText;
                var button = ActionButton(title, labels[i], () => Choose(kind), 8);
                if (kind == tab) button.NormalBrush = button.HoverBrush = selected;
                Grid.SetColumn(button, i); tabs.Children.Add(button);
            }
            hint.Text = tab == SpotifyKind.Track ? "Фильтр по треку или исполнителю" :
                tab == SpotifyKind.Album ? "Найти альбом в списке" : "Найти плейлист в списке";
            AutomationProperties.SetName(Search, hint.Text);
        }

        void Headline()
        {
            var line = new DockPanel { Height = 30 };
            string label;
            if (tab == SpotifyKind.Track && Page.Context.Length > 0)
            {
                var back = Small("\uE72B", "К коллекциям", 13, delegate
                {
                    if (Page.Back != null && !Page.IsHome && previous != SpotifyKind.Track && openedHere)
                        request(SpotifyAction.Back, null);
                    else Choose(previous == SpotifyKind.Album ? SpotifyKind.Album : SpotifyKind.Playlist);
                });
                line.Children.Add(back);
                if (Page.Play != null)
                {
                    var play = ActionButton(new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(10, 0, 10, 0),
                        Children = { Glyph("\uE768", 11), Label("  Слушать", 12, FontWeights.SemiBold) } },
                        "Слушать целиком", () => request(SpotifyAction.PlayList, null), 14);
                    play.NormalBrush = greenTint; play.Margin = new Thickness(8, 1, 0, 1); DockPanel.SetDock(play, Dock.Right); line.Children.Add(play);
                }
                label = Display(Page.Context);
            }
            else
            {
                label = tab == SpotifyKind.Track ? "Треки" : "Медиатека";
                if (!Page.IsHome && Page.Home != null)
                {
                    var home = ActionButton(Label("На главную", 12, FontWeights.Medium), "На главную Spotify", () => request(SpotifyAction.Home, null));
                    home.Width = 94; home.NormalBrush = Theme.Card; DockPanel.SetDock(home, Dock.Right); line.Children.Add(home);
                }
            }
            var heading = new ChatLabel(label, 14, FontWeights.SemiBold) { Margin = new Thickness(4, 0, 0, 0), ToolTip = label };
            line.Children.Add(heading); context.Child = line;
        }

        bool openedHere;

        void Render(bool keepScroll = false)
        {
            if (Page == null) return;
            var query = Search.Text.Trim();
            rows.Children.Clear(); Headline();
            var source = tab == SpotifyKind.Track ? Page.Tracks : Page.Picks;
            var filtered = source.Where(item => item.Kind == tab && (query.Length == 0 || (tab == SpotifyKind.Track && Page.Filter == query) || item.Matches(query) ||
                (SpotifyPage.Liked(item.Title) && "любимые треки".IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))).ToList();
            if (tab == SpotifyKind.Playlist) filtered = filtered.OrderByDescending(i => SpotifyPage.Liked(i.Title)).ThenByDescending(i => i.Saved).ToList();
            if (!keepScroll) { scroll.ScrollToTop(); visible = 24; }
            if (tab == SpotifyKind.Track && Page.CanFilter && query != "" && Page.Filter != query)
                More("Искать во всём плейлисте  ↵", SearchAll);
            if (filtered.Count == 0)
            {
                string label = query != "" ? "В этом списке совпадений нет" : tab == SpotifyKind.Track ?
                    "Выберите плейлист или альбом" : "В этом разделе пока пусто";
                var empty = Label(label, 13); empty.Foreground = Theme.SubText; empty.TextWrapping = TextWrapping.Wrap;
                empty.Margin = new Thickness(15, 16, 15, 14); empty.TextAlignment = TextAlignment.Center; rows.Children.Add(empty);
            }
            bool saved = false;
            foreach (var item in filtered.Take(visible))
            {
                if (item.Saved) saved = true;
                if (saved && !item.Saved && tab != SpotifyKind.Track)
                {
                    var other = Label(Page.IsHome ? "На главной" : "В этом разделе", 12, FontWeights.SemiBold);
                    other.Foreground = Theme.SubText; other.Margin = new Thickness(8, 13, 0, 5); rows.Children.Add(other);
                    saved = false;
                }
                rows.Children.Add(Row(item));
            }
            if (filtered.Count > visible)
                More("Показать ещё", () => { visible += 24; Render(true); });
            else if (Page.Minimized && tab == SpotifyKind.Track && Page.CanFilter && Page.Tracks.Count >= 16 && query.Length == 0)
                More("Найти трек во всём плейлисте", () => { Search.Focus(); Search.SelectAll(); });
            else if (!Page.Minimized && (tab == SpotifyKind.Track ? Page.Tracks.Count >= 16 : Page.Picks.Count(p => p.Saved) >= 15))
                More(tab == SpotifyKind.Track ? "Ещё треки из Spotify" : "Ещё из медиатеки",
                    () => request(tab == SpotifyKind.Track ? SpotifyAction.More : SpotifyAction.MoreSaved, null));
        }

        void More(string title, Action click)
        {
            var label = Label(title, 12, FontWeights.SemiBold); label.Foreground = Theme.SubText;
            var button = ActionButton(label, title, click); button.Height = 32;
            button.Margin = new Thickness(4, 7, 4, 3); button.NormalBrush = Theme.Card; rows.Children.Add(button);
        }

        FrameworkElement Row(SpotifyItem item)
        {
            bool track = item.Kind == SpotifyKind.Track, liked = SpotifyPage.Liked(item.Title);
            bool playing = track && music != null && music.Playing && music.Title == item.Title &&
                (!string.IsNullOrEmpty(item.Detail) && !string.IsNullOrEmpty(music.Artist) && item.Detail.IndexOf(music.Artist, StringComparison.OrdinalIgnoreCase) >= 0);
            string title = Display(item.Title);
            string sign = track ? playing ? "\uE769" : "\uE768" : liked ? "\uEB52" : item.Kind == SpotifyKind.Album ? "\uE93C" : "\uE142";
            var glyph = Glyph(sign, track ? 13 : 16);
            glyph.Foreground = liked ? purple : track ? green : item.Kind == SpotifyKind.Album ? Theme.AccentText : Theme.SubText;
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            var badge = new Border { Height = 33, Width = 33, Background = track ? greenTint : Theme.Hover,
                CornerRadius = new CornerRadius(track || item.Kind == SpotifyKind.Album ? 17 : 8), Child = glyph,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var row = new DockPanel { Margin = new Thickness(8, 0, 9, 0) }; row.Children.Add(badge);
            var end = track ? Label(item.Length ?? "", 12) : Glyph("\uE76C", 11);
            end.Foreground = Theme.SubText; end.Margin = new Thickness(8, 0, 0, 0); DockPanel.SetDock(end, Dock.Right); row.Children.Add(end);
            row.Children.Add(Caption(title, item.Detail, playing ? green : Theme.Text));
            var b = ActionButton(row, (track ? playing ? "Пауза, " : "Слушать " : "Открыть ") + title + ", " + item.Detail, delegate
            {
                if (playing) transport(0);
                else request(track ? SpotifyAction.PlayTrack : SpotifyAction.Open, item);
            });
            b.Height = 49; b.ToolTip = title + (string.IsNullOrWhiteSpace(item.Detail) ? "" : "\n" + item.Detail);
            b.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            if (playing) b.NormalBrush = greenTint;
            return b;
        }
    }
}
