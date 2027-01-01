#if CURRENT
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Role = System.Windows.Automation.Peers.AutomationControlType;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MacShell
{
    static partial class Perf
    {
        static SpotifyNode Node(ControlType type, string name, params SpotifyNode[] children)
        {
            var result = new SpotifyNode { Name = name, Type = type, Invokable = type == ControlType.Button || type == ControlType.Hyperlink };
            result.Children.AddRange(children); return result;
        }
        static SpotifyNode Link(string url, string name)
        {
            var result = Node(ControlType.Hyperlink, name);
            result.Url = "https://xpui.app.spotify.com/" + url; return result;
        }
        static SpotifyNode Data(string name, params SpotifyNode[] children)
        {
            return Node(ControlType.DataItem, name, children);
        }
        static SpotifyNode Saved(string title, string hint)
        {
            return Data("", Data(title + hint, Node(ControlType.Group, title, Node(ControlType.Button, title + hint))));
        }

        static SpotifyPage Example(bool tracks)
        {
            var library = Node(ControlType.DataGrid, "Your Library",
                Saved("Liked Songs", " Pinned Playlist • 150 songs"), Saved("Вечерний город", " Playlist • Моя подборка"),
                Saved("Рабочий ритм 🎧", " Плейлист • Инструментальная музыка"), Saved("Июль", " Album • Синтез"),
                Saved("Северное море", " Альбом • Городские огни"), Saved("Антенна", " Podcast • Архив"),
                Saved("Тихие выходные", " Playlist • Друзья"), Saved("Звёздный свет", " Album • Неон"));
            var doc = Node(ControlType.Document, "Test", Node(ControlType.Button, "Go back"), Node(ControlType.Button, "Home"), library,
                Node(ControlType.Group, "Now playing: Демонстрация by Свет", Link("album/old", "Демонстрация")), Node(ControlType.Button, "Play"));
            if (tracks)
            {
                string[] songs = { "Город не спит", "На орбите", "Невесомость", "Долгий путь к маяку на краю архипелага", "Полюс", "Переход", "Первый рейс" };
                var grid = Node(ControlType.DataGrid, "Вечерний город");
                grid.Children.Add(Data("headers", Data("#"), Data("title"), Data("album")));
                for (int i = 0; i < songs.Length; i++)
                {
                    string artist = new[] { "Городские огни", "Синтез", "Неон", "Волны" }[i % 4];
                    string title = songs[i];
                    string command = i == 1 ? "Pause " : i == 2 ? "Воспроизвести " : "Play ";
                    grid.Children.Add(Data("", Data((i + 1).ToString(), Node(ControlType.Button, command + title + " by " + artist)), Data(title),
                        Data(artist, Link("artist/1", artist)), Data("Альбом", Link("album/a", "Июль")),
                        Data("Add to playlist " + (i + 2) + ":14 More options", Node(ControlType.Button, "Add to playlist"))));
                }
                grid.Children.Add(Data("", Data("12", Node(ControlType.Button, "Add to playlist")), Data("Пропустить")));
                doc.Children.Add(Node(ControlType.Group, "Collection", Node(ControlType.Text, "Вечерний город"),
                    Node(ControlType.Group, "", Node(ControlType.Button, "Play Вечерний город"), Node(ControlType.Button, "Search in playlist")), grid));
            }
            else
            {
                doc.Children.Add(Node(ControlType.Text, "Home"));
                doc.Children.Add(Link("collection/tracks", "Liked Songs"));
                doc.Children.Add(Link("playlist/one", "Вечерний город"));
                doc.Children.Add(Link("playlist/two", "Свежее звучание"));
                doc.Children.Add(Link("album/one", "Слушать альбом"));
                doc.Children.Add(Link("album/one", "Короткие истории"));
                var bad = Link("playlist/two", "Внешняя ссылка"); bad.Url = "https://example.org/playlist/not-spotify"; doc.Children.Add(bad);
            }
            return SpotifyPage.Parse(doc);
        }

        sealed class TestGroup : StackPanel
        {
            readonly System.Windows.Automation.Peers.AutomationControlType type;
            sealed class Peer : System.Windows.Automation.Peers.FrameworkElementAutomationPeer
            {
                public Peer(TestGroup owner) : base(owner) { }
                protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() { return ((TestGroup)Owner).type; }
                protected override string GetClassNameCore() { return "TestGroup"; }
                protected override bool IsControlElementCore() { return true; }
                protected override bool IsContentElementCore() { return true; }
            }
            protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
            internal TestGroup(System.Windows.Automation.Peers.AutomationControlType type, string name, params UIElement[] controls)
            {
                this.type = type; AutomationProperties.SetName(this, name);
                foreach (var c in controls) Children.Add(c);
            }
        }

        // Real Windows UI Automation, with our own buttons as the only playback
        // targets. These counters never reach a player, an audio device or a URI.
        static void SpotifyProviderChecks()
        {
            var host = FocusHost();
            int track = 0, list = 0, other = 0;
            var play = new Button { Content = "Play Test by Example" };
            var all = new Button { Content = "Play Sample" };
            var add = new Button { Content = "Add to playlist" };
            play.Click += delegate { track++; }; all.Click += delegate { list++; }; add.Click += delegate { other++; };
            var row = new TestGroup(Role.DataItem, "1",
                new TestGroup(Role.DataItem, "1", play), new TestGroup(Role.DataItem, "Test"),
                new TestGroup(Role.DataItem, "2:53", add));
            var group = new TestGroup(Role.DataGrid, "Sample", row);
            host.Content = new TestGroup(Role.Document, "Music", all, group);
            host.Show();
            var hwnd = new System.Windows.Interop.WindowInteropHelper(host).Handle;
            var desktop = new SpotifyDesktop(); Set(desktop, "window", hwnd);
            uint pid; Native.GetWindowThreadProcessId(hwnd, out pid); Set(desktop, "owner", pid);
            var token = CancellationToken.None;
            try
            {
                var op = Task.Run(delegate
                {
                    var page = SpotifyPage.Parse(SpotifyNode.Read(hwnd));
                    Check(page.Tracks.Count == 1 && page.Play != null, "UIA target unavailable");
                    var song = page.Tracks.Single();
                    Check(song.Target.Element.Current.Name == "Play Test by Example", "wrong button");
                    desktop.Run(SpotifyAction.PlayTrack, page, song, token);
                    desktop.Run(SpotifyAction.PlayList, page, null, token);
                    Thread.Sleep(100);
                    host.Dispatcher.Invoke(new Action(delegate { play.Content = "Play Different by Example"; }));
                    bool stale = false, cancelled = false;
                    try { desktop.Run(SpotifyAction.PlayTrack, page, song, token); }
                    catch (SpotifyNotice) { stale = true; }
                    try { desktop.Run(SpotifyAction.PlayList, page, null, new CancellationToken(true)); }
                    catch (OperationCanceledException) { cancelled = true; }
                    Check(stale && cancelled, "stale or cancelled command ran");
                });
                var time = System.Diagnostics.Stopwatch.StartNew();
                while (!op.IsCompleted && time.ElapsedMilliseconds < 10000) Pump(15);
                Check(op.IsCompleted, "UIA provider timeout"); op.GetAwaiter().GetResult(); Pump(70);
                Check(track == 1 && list == 1 && other == 0, "playback dispatch count");
                Console.WriteLine("UIA test player: 1 track, 1 list, 0 other actions, stale and cancelled requests rejected");
            }
            finally { host.Close(); }
        }

        static void SpotifyChecks()
        {
            var main = Example(false); var songs = Example(true);
            Check(main.Picks.Count(p => SpotifyPage.Liked(p.Title)) == 1, "duplicate Liked Songs");
            Check(main.Picks.Any(p => p.Title == "Короткие истории") && !main.Picks.Any(p => p.Title == "Слушать альбом"), "album caption");
            Check(!main.Picks.Any(p => p.Title == "Антенна" || p.Title == "Внешняя ссылка" || p.Title == "Демонстрация"), "unsafe list entry");
            Check(songs.Tracks.Count == 7 && songs.Tracks.Count(t => t.Selected) == 1, "play actions");
            Check(songs.Play != null && songs.Play.Name == "Play Вечерний город" && songs.CanFilter, "wrong play context");
            Check(songs.Tracks[0].Length == "2:14" && songs.Tracks[0].Matches("спит городские"), "track details");
            Check(SpotifyPage.PlayContext("Play", "Лето") && SpotifyPage.PlayContext("Воспроизвести «Лето»", "Лето") &&
                !SpotifyPage.PlayContext("Включить перемешивание для Лето", "Лето") && !SpotifyPage.PlayContext("Play Июль", "Лето"), "shuffle is not play");
            Check(!SpotifyPage.IsPlay("Playlist options") && !SpotifyPage.IsPlay("Add to playlist"), "other button not safe");
            foreach (var theme in new[] { "light", "dark" })
            {
                Theme.Set(theme);
                var commands = new List<SpotifyAction>();
                int switches = 0; SpotifyItem chosen = null; var modes = new List<bool>();
                var browser = new SpotifyBrowser(i => switches++, s => modes.Add(s), (command, item) => { commands.Add(command); chosen = item; });
                var now = new CcMusic { Title = "На орбите", Artist = "Синтез", Playing = true, CanPlay = true, CanNext = true, CanPrevious = true, CanShuffle = true, CanRepeat = true, Shuffle = true };
                browser.Music(now);
                var header = new Grid { Background = Theme.WindowHeader, Height = 42 };
                var logo = WidgetArt.Spotify(23); logo.HorizontalAlignment = HorizontalAlignment.Left; logo.Margin = new Thickness(14, 0, 0, 0);
                header.Children.Add(logo);
                header.Children.Add(new ChatLabel("Spotify", 13, FontWeights.SemiBold) { HorizontalAlignment = HorizontalAlignment.Center });
                header.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
                    Children = { MenuBarModule.Glyph("\uE72C", 13), new Border { Width = 16 }, MenuBarModule.Glyph("\uE711", 13), new Border { Width = 15 } } });
                DockPanel.SetDock(header, System.Windows.Controls.Dock.Top);
                var root = new DockPanel { Children = { header, browser }, UseLayoutRounding = true };
                Action<string, int, int> paint = (state, width, height) =>
                {
                    Layout(root, width, height);
                    foreach (var b in Children<MenuBarModule.FlatButton>(root))
                        b.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    Layout(root, width, height);
                    Snapshot(root, "spotify-" + state + "-" + theme, 1.25);
                    Check(browser.Search.ActualWidth > 130 && browser.ActualHeight <= height, "music controls clipped");
                };
                Action<string> choose = title =>
                {
                    Layout(root, 394, 552);
                    var b = Children<Button>(root).FirstOrDefault(v => AutomationProperties.GetName(v).StartsWith(title, StringComparison.Ordinal));
                    Check(b != null && b.IsEnabled, "missing spotify action " + title);
                    b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                };
                browser.Show(main, SpotifyAction.Read); browser.Ready();
                paint("lists", 394, 552);
                choose("Альбомы"); paint("albums", 394, 552);
                choose("Открыть Июль"); Check(chosen.Kind == SpotifyKind.Album && commands.Last() == SpotifyAction.Open, "open album");
                choose("Плейлисты"); choose("Открыть Вечерний город");
                Check(chosen.Kind == SpotifyKind.Playlist && commands.Last() == SpotifyAction.Open, "open list");
                browser.Loading(SpotifyAction.Open, chosen); browser.Show(songs, SpotifyAction.Open); browser.Ready();
                paint("tracks", 394, 552); paint("compact", 326, 380);
                choose("Слушать целиком"); Check(commands.Last() == SpotifyAction.PlayList && chosen == null, "play collection");
                choose("Слушать Город не спит"); Check(chosen == songs.Tracks.First() && commands.Last() == SpotifyAction.PlayTrack, "play wrong track");
                choose("Пауза, На орбите"); Check(switches == 1, "wrong transport");
                Check(!Features.Config.PlayerModes, "the island shows shuffle and repeat"); choose("Случайный порядок · вкл."); choose("Повтор · выкл."); Check(modes.SequenceEqual(new[] { true, false }), "shuffle and repeat in the library");
                browser.Search.Text = "волны"; Pump(90); Layout(root, 394, 552);
                Check(Children<Button>(root).Count(b => AutomationProperties.GetName(b).StartsWith("Слушать Долгий")) == 1, "artist filter");
                Check(!Children<Button>(root).Any(b => AutomationProperties.GetName(b).StartsWith("Слушать Город")), "nonmatching track");
                choose("Искать во всём плейлисте"); Check(commands.Last() == SpotifyAction.Filter, "playlist search");
                browser.Search.Clear(); choose("К коллекциям"); Check(commands.Last() == SpotifyAction.Back, "back");
                browser.Loading(SpotifyAction.Back, null); browser.Show(main, SpotifyAction.Back); browser.Ready();
                choose("Треки"); Check(commands.Last() == SpotifyAction.Open && SpotifyPage.Liked(chosen.Title), "liked shortcut");
                // The minimized client can take seconds to navigate. The user can
                // start looking for a song immediately after choosing a collection.
                browser.Search.Text = "город"; Pump(80);
                var pick = main.Picks.Single(x => x.Title == "Вечерний город");
                browser.Loading(SpotifyAction.Open, pick);
                Check(browser.Search.IsEnabled && browser.Search.Text.Length == 0, "navigation kept the collection filter");
                browser.Search.Text = "волны"; Pump(80);
                int beforeSearch = commands.Count;
                browser.SearchAll(); browser.SearchAll();
                Check(commands.Count == beforeSearch, "entered query sent to previous page");
                paint("loading", 394, 552);
                browser.Show(songs, SpotifyAction.Open); browser.Ready(); Layout(root, 394, 552);
                Check(browser.Search.Text == "волны" && Children<Button>(root).Count(b =>
                    AutomationProperties.GetName(b).StartsWith("Слушать Долгий")) == 1, "type-ahead lost while opening tracks");
                Check(commands.Count == beforeSearch + 1 && commands.Last() == SpotifyAction.Filter, "queued search count");
                browser.Loading(SpotifyAction.Filter, null);
                browser.Search.Clear(); Pump(90);
                songs.Filter = "волны";
                browser.Show(songs, SpotifyAction.Filter); browser.Ready(); Pump(90);
                Check(commands.Count == beforeSearch + 2 && commands.Last() == SpotifyAction.Filter && browser.Search.Text.Length == 0,
                    "clear during remote filter");
                songs.Filter = "";
                browser.Loading(SpotifyAction.Back, null);
                browser.Show(main, SpotifyAction.Back); browser.Ready();
                Check(browser.Search.Text == "город", "collection filter not restored");
                browser.Loading(SpotifyAction.Open, pick);
                browser.Search.Text = "волны"; browser.SearchAll();
                browser.Error("Spotify не отвечает"); browser.Ready();
                Check(commands.Count == beforeSearch + 2, "entered query survived a failed navigation");
                Check(browser.Search.Text == "город" && browser.Page == main, "lost previous list after failed navigation");
                browser.Loading(SpotifyAction.MoreSaved, null);
                browser.Search.Text = "выходные"; Pump(120);
                browser.Error("Spotify не отвечает"); browser.Ready(); Pump(120); Layout(root, 394, 552);
                Check(Children<Button>(root).Any(b => AutomationProperties.GetName(b).StartsWith("Открыть Тихие выходные")) &&
                    !Children<Button>(root).Any(b => AutomationProperties.GetName(b).StartsWith("Открыть Вечерний город")), "lost filter after failed pagination");
                browser.Reset(); browser.Music(null); browser.Loading(SpotifyAction.Read, null);
                browser.Error("Spotify не отдал список. Откройте клиент один раз и снова сверните его."); browser.Ready();
                paint("empty", 326, 380);
                choose("Повторить загрузку"); Check(commands.Last() == SpotifyAction.Read, "retry list");
                browser.Reset();
                Check(browser.Page == null && browser.Search.Text.Length == 0, "library retained after close");
            }
        }
    }
}
#endif
