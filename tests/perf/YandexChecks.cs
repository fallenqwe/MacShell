#if CURRENT
using System;
using System.Diagnostics;
using System.Linq;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        sealed class TestYandex : YandexModule
        {
            public int Launches;
            protected override void OpenApp() { Launches++; }
        }
        static void YandexChecks()
        {
            PlayerCover();
            var yandex = new TestYandex(); var spotify = new TestPlayer();
            try { YandexSessions(yandex, spotify); YandexClicks(yandex, spotify); YandexLooks(yandex); PlayerPair(yandex, spotify); }
            finally { foreach (var player in new PlayerModule[] { yandex, spotify }) ((DockWorker)Get(player, "worker")).Stop(); }
            bool? request = null;
            var shuffle = new ModeButton(true, 23, x => request = x);
            var repeat = new ModeButton(false, 23, x => request = x);
            var m = new CcMusic { CanShuffle = true, CanRepeat = true, Shuffle = true };
            shuffle.Show(m); shuffle.View.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(request == true && AutomationProperties.GetName(shuffle.View).EndsWith("· вкл."), "shuffle state and action");
            foreach (var state in new[] { "выкл.", "все треки", "один трек", "выкл." })
            {
                repeat.Show(m); repeat.View.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Check(request == false && AutomationProperties.GetName(repeat.View).EndsWith("· " + state), "repeat state and action " + state);
                m.Repeat = CcMusic.Next(m.Repeat);
            }
            YandexProcess(); YandexConfig();
        }
        static void PlayerCover()
        {
            var p = new TestYandex(); var worker = (DockWorker)Get(p, "worker");
            var sample = new CcMusic { Width = 1, Height = 1, Pixels = new byte[4] };
            var original = PlayerModule.Fake; PlayerModule.Fake = () => sample;
            try
            {
                worker.Post(() => typeof(PlayerModule).GetMethod("Read", Fields).Invoke(p, null));
                worker.Stop(); Check(worker.Join(3000), "player cover worker stalled");
                Check(sample.Image != null && sample.Image.IsFrozen && sample.Pixels == null, "next media event can lose the cover before the UI runs");
            }
            finally { Set(p, "stopped", true); PlayerModule.Fake = original; worker.Stop(); }
        }
        static void Press(DependencyObject root, string name)
        {
            var found = Children<Button>(root).Where(b => AutomationProperties.GetName(b) == name).ToArray();
            Check(found.Length == 1, found.Length + " buttons named " + name);
            found[0].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }
        // Each widget takes the session of its own player, also when both are running.
        static void YandexSessions(PlayerModule yandex, PlayerModule spotify)
        {
            Func<PlayerModule, string, bool> owns = (p, app) => (bool)p.GetType().GetMethod("Owns", Fields).Invoke(p, new object[] { app });
            Check(owns(yandex, "ru.yandex.desktop.music") && !owns(spotify, "ru.yandex.desktop.music"), "Yandex Music session");
            Check(owns(spotify, "Spotify.exe") && !owns(yandex, "Spotify.exe"), "Spotify session");
            foreach (string other in new[] { "", "Yandex.GLUU7H3WQAWN44OX2FQKZ4PZ6U", "Chrome" })
                Check(!owns(yandex, other) && !owns(spotify, other), "foreign session: " + other);
        }
        static void YandexClicks(TestYandex yandex, TestPlayer spotify)
        {
            var mine = Plate(yandex); var other = Plate(spotify); var players = new PlayerModule[] { yandex, spotify };
            foreach (var p in players) { Set(p, "hear", new DispatcherTimer()); Set(p, "music", new CcMusic { Title = "Песня", Artist = "Автор", CanPlay = true }); }
            Action<bool, bool> clients = (y, s) =>
            {
                foreach (var p in players) typeof(PlayerModule).GetMethod("Clients", Fields).Invoke(p, new object[] { new ClientPresence { Yandex = y, Spotify = s } });
            };
            Features.Config.PlayerModes = false; clients(true, true); Layout(mine, 336, 72);
            Func<Button[]> modes = () => new[] { mine, other }.SelectMany(r => Children<Button>(r)).Where(x => { string n = AutomationProperties.GetName(x); return n.StartsWith("Случайный порядок") || n.StartsWith("Повтор"); }).ToArray();
            Func<double> size = () => Children<Button>(mine).Single(b => AutomationProperties.GetName(b) == "Вперёд").Width;
            Check(modes().Length == 0 && size() == 36, "shuffle and repeat are shown by default, or the steps are small");
            Features.Config.PlayerModes = true; foreach (var p in players) typeof(PlayerModule).GetMethod("Changed", Fields).Invoke(p, null); Layout(mine, 336, 72);
            Check(modes().Length == 4 && size() == 24, "the setting did not reach the widgets");
            foreach (var root in new[] { mine, other })
                foreach (var mode in new[] { "Случайный порядок", "Повтор" })
                {
                    var b = Children<Button>(root).SingleOrDefault(x => AutomationProperties.GetName(x).StartsWith(mode));
                    Check(b != null && !b.IsEnabled, "unsupported mode missing or active: " + mode);
                }
            Press(mine, "Открыть Яндекс Музыку"); Press(mine, "Песня, Автор");
            Check(yandex.Launches == 2 && spotify.Libraries == 0, "cover and title must open Yandex Music");

            clients(true, false); // the other player goes, this one keeps its song
            Check(Get(yandex, "music") != null && Get(spotify, "music") == null && other.Child is Button && !(mine.Child is Button), "closing Spotify changed Yandex Music");
            clients(false, true);
            Check(Get(yandex, "music") == null && mine.Child is Button && !(other.Child is Button), "closing Yandex Music left its song or changed Spotify");
            Check(AutomationProperties.GetName(mine.Child) == "Яндекс Музыка не запущена. Запустить Яндекс Музыку", "closed: " + AutomationProperties.GetName(mine.Child));
            mine.Child.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(yandex.Launches == 3, "no launch from the closed widget");

            clients(true, true); Layout(mine, 336, 72); // started again, nothing played yet
            var play = Children<Button>(mine).Last(b => AutomationProperties.GetName(b) == "Выбрать музыку");
            Check(play.IsEnabled, "play is dead without a song"); play.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Check(yandex.Launches == 4, "play without a song must open Yandex Music");
            foreach (string step in new[] { "Назад", "Вперёд" }) Check(!Children<Button>(mine).Single(b => AutomationProperties.GetName(b) == step).IsEnabled, step + " without a song");
        }
        static void YandexLooks(TestYandex yandex)
        {
            try { foreach (bool on in new[] { true, false }) { Features.Config.PlayerModes = on; YandexLooks(yandex, on ? "" : "-plain"); } } finally { Features.Config.PlayerModes = false; }
        }
        static void YandexLooks(TestYandex yandex, string kind)
        {
            var songs = new[] { null, new CcMusic { Title = "Группа крови", Artist = "Кино", CanPlay = true, CanNext = true, CanPrevious = true, CanShuffle = true, Shuffle = true, CanRepeat = true, Repeat = RepeatMode.Track, Playing = true },
                new CcMusic { Title = "Очень длинное название песни, которое не помещается", Artist = "Исполнитель с длинным именем и ещё один", CanPlay = true } };
            foreach (var theme in new[] { "dark", "light" })
            {
                Theme.Set(theme); var root = new StackPanel { Background = Theme.Pick(Brushes.DimGray, Brushes.LightSteelBlue) }; TextElementFontForTiles(root);
                foreach (bool small in new[] { false, true })
                    foreach (int state in new[] { -1, 0, 1, 2 }) // closed, no song, playing, paused
                    {
                        Set(yandex, "small", small); Set(yandex, "there", state >= 0); Set(yandex, "music", state < 0 ? null : songs[state]); Set(yandex, "heard", state > 0); Set(yandex, "level", 0.6);
                        var content = (FrameworkElement)typeof(YandexModule).GetMethod("Build", Fields).Invoke(yandex, null); double width = (double)typeof(YandexModule).GetMethod("Span", Fields).Invoke(yandex, new object[] { small });
                        Check(width == (state < 0 ? 72 : small ? 196 : 336), "width " + width);
                        var tile = new Border { Width = width, Height = 72, Child = content, Background = Theme.DockSolid, CornerRadius = new CornerRadius(20), BorderBrush = Theme.DockStroke, BorderThickness = new Thickness(1), Margin = new Thickness(6) };
                        root.Children.Add(tile);
                    }
                Layout(root, 360, 8 * 84);
                foreach (Border tile in root.Children)
                    foreach (var part in Children<Control>(tile).Where(c => c is Button || c is Slider || c is MenuBarModule.VolumeSlider))
                    {
                        var box = part.TransformToAncestor(tile).TransformBounds(new Rect(part.RenderSize));
                        Check(box.Width > 0 && box.Left >= 0 && box.Right <= tile.Width && box.Top >= 0 && box.Bottom <= 72, AutomationProperties.GetName(part) + " is cut off at " + tile.Width);
                    }
                // The narrow widget has no room for the song: the cover tells it.
                foreach (int i in new[] { 6, 7 }) Check((Children<Button>(root.Children[i]).First().ToolTip as string ?? "") == songs[i - 5].Title + ", " + songs[i - 5].Artist, "narrow widget does not tell the song");
                Check(Children<Button>(root.Children[2]).First().ToolTip == null && Children<Button>(root.Children[5]).First().ToolTip == null, "needless hint on the cover");
                var labels = Children<MacText>(root).ToArray();
                Check(Children<Button>(root).Count(b => AutomationProperties.GetName(b) == "Яндекс Музыка не запущена. Запустить Яндекс Музыку" && (string)b.ToolTip == "Запустить Яндекс Музыку") == 2, "closed state");
                Check(labels.Any(t => t.Text == "Ничего не играет") && labels.Any(t => t.Text == "Группа крови") && labels.Any(t => t.Text == "Кино"), "song or empty state lost");
                Check(!labels.Any(t => t.Text.Contains("Spotify")), "Spotify named in the Yandex Music widget");
                Snapshot(root, "yandex-" + theme + kind);
            }
            Theme.Set("dark");
        }
        // A closed player, ten units of space and a full player must fit in
        // exactly 418 units. Render the real controls using local test data.
        static void PlayerPair(TestYandex yandex, TestPlayer spotify)
        {
            Theme.Set("dark");
            Set(yandex, "music", new CcMusic { Title = "После дождя", Artist = "Вечерний город", CanPlay = true,
                CanNext = true, CanPrevious = true, CanShuffle = true, Shuffle = true, CanRepeat = true, Repeat = RepeatMode.Track, Playing = true });
            Set(yandex, "heard", true); Set(yandex, "level", 0.68);
            var launch = Tile(spotify, false, false); var player = Tile(yandex, false, true);
            launch.Margin = new Thickness(0, 0, 10, 0); player.Margin = new Thickness(0);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Children = { launch, player } };
            var root = new Border { Background = new LinearGradientBrush(Color.FromRgb(11, 93, 101), Color.FromRgb(40, 38, 92), 20),
                Padding = new Thickness(16), Child = row };
            TextElementFontForTiles(root);
            Layout(root, 450, 104);
            Check(launch.ActualWidth == 72 && player.ActualWidth == 336 &&
                player.TranslatePoint(new Point(), row).X == 82 && row.ActualWidth == 418, "pair bounds");
            Check(Children<Button>(launch).Count() == 1 && Children<Button>(player).Any(b => AutomationProperties.GetName(b) == "Пауза"), "separate launch and playback controls");
            Snapshot(root, "players", 2);
        }
        static void YandexProcess()
        {
            using (var self = Process.GetCurrentProcess())
            {
                uint pid = (uint)self.Id, session = (uint)self.SessionId; var apps = new ClientPresence();
                foreach (string file in new[] { "Uninstall Яндекс Музыка.exe", "Яндекс Музыка", "Яндекс.exe", "YandexMusic.exe" }) WidgetClients.Match(file, pid, session, ref apps);
                WidgetClients.Match("Яндекс Музыка.exe", pid, session + 1, ref apps);
                Check(!apps.Yandex, "false Yandex Music match");
                WidgetClients.Match("яндекс музыка.EXE", pid, session, ref apps);
                Check(apps.Yandex && !apps.Spotify && !apps.Discord && !apps.Telegram, "missed Yandex Music");
            }
        }
        static void YandexConfig()
        {
            string only = Config.Only; Config.Only = null;
            try
            {
                var c = new Config(); Check(Config.Ids.Contains("yandex") && !c.On("yandex"), "the widget must be off until it is chosen");
                c.Set("yandex", true); Check(c.Wanted("yandex"), "the widget stays off"); c.Set("dock", false); Check(!c.Wanted("yandex"), "the widget needs the Dock");
            }
            finally { Config.Only = only; }
        }
    }
}
#endif
