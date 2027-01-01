#if CURRENT
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        static void LauncherGeometry()
        {
            var entries = new List<AppEntry> { new AppEntry(), new AppEntry { Name = "Test", Note = "Folder", New = true } };
            var snapshot = PadContents.Snapshot(entries, 1, 1);
            var stamp = new PadContents(); stamp.Capture(snapshot, 0, 1, "");
            Check(stamp.Matches(entries, 1, 1, ""), "new app row keeps requesting a redraw");
            entries[1].New = false;
            Check(snapshot[0].New && !stamp.Matches(entries, 1, 1, ""), "preloaded row kept an obsolete new app dot");
            foreach (bool pad in new[] { false, true })
                foreach (bool start in new[] { false, true })
                {
                    var config = new Config();
                    var parse = typeof(Config).GetMethod("Parse", BindingFlags.Instance | BindingFlags.NonPublic);
                    var json = "{\"start\":" + (start ? "true" : "false") + ",\"pad\":" + (pad ? "true" : "false") + "}";
                    Check((bool)parse.Invoke(config, new object[] { json }), "legacy launch preferences");
                    Check(config.Wanted("start") == (pad || start) && config.Wanted("startFull") == pad, "legacy mode lost");
                    config.Set("start", false);
                    Check(!config.Wanted("startFull"), "view activated without menu");
                }
            var previous = StartPins.List;
            try
            {
                StartPins.List = new List<StartPin> { new StartPin { Id = "a" }, new StartPin { Id = "b" }, new StartPin { Id = "c" } };
                var saved = StartPins.List;
                StartWindow.Move("a", saved[0], saved[1], null, null, false, false);
                Check(saved.Count == 2 && saved[0].Items.SequenceEqual(new[] { "b", "a" }), "create pinned folder");
                StartWindow.Move("a", saved[0], null, saved[0], "b", false, false);
                Check(saved[0].Items.SequenceEqual(new[] { "a", "b" }), "reorder a folder");
                StartWindow.Move("c", saved[1], saved[0], null, null, false, false);
                Check(saved.Count == 1 && saved[0].Items.Count == 3, "append to a folder");
                saved[0].Folder = "Папка с пробелами";
                string data = StartPins.Write(saved);
                Check(StartPins.Write(StartPins.Parse(data)) == data, "pin serialization");
                StartWindow.Move("b", saved[0], null, null, null, true, true);
                StartWindow.Move("a", saved[0], null, null, null, true, true);
                Check(saved.Select(i => i.Id).SequenceEqual(new[] { "c", "a", "b" }), "unpack a folder");
                StartWindow.Move("b", saved[2], null, saved[0], "c", false, false);
                Check(saved.Select(i => i.Id).SequenceEqual(new[] { "b", "c", "a" }), "move pin by its edge");
            }
            finally { StartPins.List = previous; }

            foreach (bool full in new[] { false, true })
                foreach (double scale in new[] { 1, 1.25, 1.5, 1.75, 2, 2.5 })
                    foreach (var size in new[] { new Size(800, 600), new Size(1280, 720), new Size(1080, 1920),
                        new Size(1920, 1080), new Size(2560, 1440), new Size(3440, 1440), new Size(3840, 2160) })
                    {
                        var b = new RECT { Left = -(int)size.Width, Right = 0, Top = -420, Bottom = (int)size.Height - 420 };
                        var area = b; area.Top += (int)(30 * scale); area.Bottom -= (int)(90 * scale);
                        var mon = new MonitorInfo { Scale = scale, Bounds = b, Work = area };
                        var l = StartWindow.Arrange(mon, full, (int)(84 * scale));
                        Check(l.Search.Y >= 0 && l.Search.Y + l.Search.Height < l.Grid.Y && l.Grid.Height > 0 &&
                            l.Grid.Y + l.Grid.Height < l.Footer.Y && l.Footer.Y + l.Footer.Height <= l.Height, "launcher vertical order " + size + " " + scale);
                        Check(l.Continuous && l.SurfaceHeight == l.CellH && l.PerPage == l.Cols && l.CellH * l.Rows >= l.Grid.Height, "row cache geometry");
                        Check(l.Compact != full && l.Grid.X >= 0 && l.Grid.Width + l.Grid.X <= l.Width && l.Icon > 0 && l.PerPage >= 2, "launcher overflow");
                        if (full) Check(l.Monitor.Bounds.Equals(b), "full screen offset");
                        else Check(l.Monitor.Bounds.Bottom <= mon.Inner.Bottom && l.Monitor.Bounds.Top >= mon.Inner.Top &&
                            l.Monitor.Bounds.Left >= mon.Inner.Left && l.Monitor.Bounds.Right <= mon.Inner.Right, "panel clips");
                        for (int slot = 0; slot < l.PerPage; slot++)
                        {
                            var r = l.IconAt(slot);
                            Check(r.Y >= 0 && r.Bottom < l.CellH && l.CellAt(slot).Contains(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)), "row hit target");
                        }
                    }
        }
        // Only common program names from this explicit list can appear in a preview.
        // Fetch their regular icons through the shell, using exactly the Dock loader.
        static void SampleIcons(List<AppEntry> apps)
        {
            var names = new[] { "Проводник", "Калькулятор", "Блокнот", "Фотографии", "Google Chrome", "Telegram", "Discord",
                "Microsoft Edge", "Камера", "Microsoft Store", "Paint", "Часы", "Параметры", "Ножницы", "Командная строка",
                "Карты", "Терминал", "Word", "Spotify", "Excel", "Outlook", "Яндекс Музыка", "PowerPoint",
                "OneDrive", "Быстрая помощь", "Диспетчер задач", "Терминал Windows", "Центр отзывов", "Редактор реестра",
                "Панель управления", "Календарь", "Visual Studio Code", "Кино и ТВ", "Steam", "Кодекс", "Codex", "Xbox",
                "7-Zip File Manager", "OBS Studio", "Firefox", "VLC media player", "Microsoft Teams", "Безопасность Windows",
                "Погода", "Набросок на фрагменте экрана", "Запись звука", "Медиаплеер", "Музыка Groove",
                "Звукозапись", "Яндекс", "OneNote", "Git Bash", "Figma", "GitHub Desktop", "Быстрые заметки",
                "Центр управления графикой Intel", "Windows PowerShell", "PowerShell 7 (x64)", "Google Диск", "GeForce Experience",
                "Zoom Workplace", "Notion", "Audacity", "Microsoft Clipchamp", "AIMP", "Дефрагментация и оптимизация дисков" };
            var installed = AppIndex.Folder();
            int at = 0;
            foreach (var title in names)
            {
                var app = installed.FirstOrDefault(entry => string.Equals(entry.Name, title, StringComparison.OrdinalIgnoreCase) ||
                    (title == "Telegram" && entry.Name == "Telegram Desktop") || (title == "Проводник" && entry.Name == "Проводник Windows"));
                if (app == null && title != "Проводник" && title != "Калькулятор") continue;
                var candidates = app == null ? new List<string>() : new List<string> { app.Shell };
                if (app != null && app.IsFile) candidates.Add(app.Target);
                if (title == "Проводник") candidates.Add(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
                if (title == "Калькулятор") candidates.Add(System.IO.Path.Combine(Environment.SystemDirectory, "calc.exe"));
                var pair = DockIcons.App(candidates, IntPtr.Zero, 48, 128);
                if (pair[1] == null) continue;
                var a = apps[at++]; a.Name = title; a.Target = null; a.Small = pair[0]; a.Big = pair[1]; AppText.Prepare(a);
                if (at == 42) break;
            }
            foreach (var spec in new[] { "notepad.exe|Блокнот", "mstsc.exe|Удалённый рабочий стол", "charmap.exe|Таблица символов", "magnify.exe|Экранная лупа",
                "osk.exe|Экранная клавиатура", "msinfo32.exe|Сведения о системе", "mspaint.exe|Paint", "cleanmgr.exe|Очистка диска", "narrator.exe|Экранный диктор",
                "mmc.exe|Консоль управления", "dfrgui.exe|Оптимизация дисков", "SnippingTool.exe|Ножницы", "mblctr.exe|Центр мобильности",
                "cttune.exe|Настройка ClearType", "sndvol.exe|Микшер громкости", "msconfig.exe|Конфигурация системы", "colorcpl.exe|Управление цветом",
                "isoburn.exe|Запись образов", "recoverydrive.exe|Диск восстановления", "verifier.exe|Проверка драйверов", "winver.exe|Windows" })
            {
                if (at >= 35) break;
                var pair = spec.Split('|'); var path = System.IO.Path.Combine(Environment.SystemDirectory, pair[0]);
                if (!System.IO.File.Exists(path) || apps.Take(at).Any(x => x.Name == pair[1])) continue;
                var icons = DockIcons.App(new List<string> { path }, IntPtr.Zero, 48, 128); if (icons[1] == null) continue;
                var item = apps[at++]; item.Name = pair[1]; item.Target = null; item.Small = icons[0]; item.Big = icons[1]; AppText.Prepare(item);
            }
            for (int i = at; i < apps.Count; ++i) { apps[i].Name = "Пример " + i; apps[i].Target = null; AppText.Prepare(apps[i]); }
            Console.WriteLine("Preview icons: {0}", at);
            Check(at >= 2 && apps[1].Name == "Калькулятор", "preview catalog");
        }
        static void LauncherPreferences()
        {
            Check(Log.Test && Config.Only == null, "preferences must be isolated");
            var saved = Config.Load();
            try
            {
                foreach (var full in new[] { false, true, false })
                {
                    Config.Edit(c => { c.Set("start", true); c.Set("startFull", full); });
                    var c2 = Config.Load();
                    Check(c2.Wanted("start") && c2.Wanted("startFull") == full, "view not restored from disk");
                    Check(c2.DockSize == saved.DockSize && c2.Colours == saved.Colours && c2.Corners.SequenceEqual(saved.Corners), "changed unrelated settings");
                }
                Config.Edit(c => { c.Set("startFull", true); c.Set("start", false); });
                var off = Config.Load();
                Check(!off.Wanted("start") && !off.Wanted("startFull") && off.On("startFull"), "disabled launcher lost its view");
                Config.Edit(c => c.Set("start", true));
                Check(Config.Load().Wanted("startFull"), "mode lost when enabling launcher");
            }
            finally { saved.Save(); }
        }
        static void LauncherChecks(bool gpu)
        {
            LauncherPreferences();
            var previous = AppIndex.All; var saved = StartPins.List; bool ready = AppIndex.Loaded;
            try
            {
                var apps = SampleApps().Take(74).ToList();
                var basic = new[] { "Проводник", "Калькулятор", "Блокнот", "Календарь", "Google Chrome", "Telegram", "Discord" };
                for (int i = 0; i < basic.Length; i++) { apps[i].Name = basic[i]; AppText.Prepare(apps[i]); }
                if (pictures) SampleIcons(apps);
                AppIndex.All = apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); AppIndex.Loaded = true;
                StartPins.List = new List<StartPin> { new StartPin { Folder = "Работа", Items = new List<string> { "0", "1", "2", "3" } } };
                StartPins.List.AddRange(apps.Skip(4).Take(22).Select(a => new StartPin { Id = a.Id }));
                foreach (bool full in new[] { false, true })
                foreach (var tone in new[] { "dark", "light" })
                {
                    Theme.Set(tone);
                    using (var w = new StartWindow(full, true, gpu))
                        w.CheckWindow(gpu, Check, Pump, (v, s) => Snapshot(v, s + "-" + tone));
                }
                AppIndex.All = SampleApps(); Theme.Set("dark");
                using (var w = new StartWindow(true, true, gpu)) w.CheckLargeCatalogue(gpu, Check, Pump);
            }
            finally { AppIndex.All = previous; AppIndex.Loaded = ready; StartPins.List = saved; Theme.Set("dark"); }
        }
    }

    partial class PadStage
    {
        internal bool HeadingsAt(int scroll, int[] tops)
        {
            if (strip.Offset.Y != -scroll || tops.Length != bands.Length) return false;
            for (int i = 0; i < bands.Length; i++)
                if (bands[i] == null || bands[i].Art == null || bands[i].Sprite.Parent != strip ||
                    bands[i].Sprite.Offset.Y != L.Grid.Y + tops[i]) return false;
            return true;
        }
        internal bool VisibleRowsReady()
        {
            return resident <= SurfaceLimit && pages.Count(p => p.Pic != null) == resident &&
                pages.Skip(firstVisible).Take(lastVisible - firstVisible + 1).All(p => p.Drawn && p.Pic != null);
        }
    }
    partial class StartWindow
    {
        internal void CheckLargeCatalogue(bool gpu, Action<bool, string> check, Action<int> pump)
        {
            var b = new RECT { Left = -24000, Right = -21440, Top = -22000, Bottom = -20560 };
            var area = b; area.Top += 40; area.Bottom -= 120;
            OpenOn(new MonitorInfo { Bounds = b, Work = area, Scale = 1.25 }); pump(260);
            check((stage != null) == gpu && rowTops.Count > 50, "large mixed-DPI catalogue");
            Browse(Pins, true); check(!groups[Pins].More && groups[Pins].Total == groups[Pins].Count, "keyboard access to all pins");
            Browse(Frequent, true); check(!groups[Frequent].More || expandedUsed, "keyboard access to frequent");
            ScrollTo(0, false);
            int visits = 0; var total = Stopwatch.StartNew();
            foreach (int direction in new[] { 1, -1, 1 })
            {
                for (int at = 0; at < Limit; at += layout.CellH / 2)
                {
                    ScrollTo(direction == 1 ? at : Limit - at, false);
                    check(gpu ? stage != null && stage.VisibleRowsReady() : rasters.Count <= layout.Rows + 3, "evicted a visible row");
                    if (gpu) check(stage.HeadingsAt(scroll, groups.Select(g => g.Top).ToArray()), "compositor heading lost lock with rows");
                    int row = FirstRow(scroll);
                    if (rowTops[row] < scroll) row++;
                    var expected = cells[rowFirst[row]];
                    var r = Place(expected);
                    check(At(new Point(r.X + r.Width / 2, r.Y + r.Height / 2)) == expected, "hit after cache eviction");
                    visits++;
                }
            }
            Console.WriteLine("Large catalogue, {0} apps, {1} scroll positions with eviction in {2:0.0} ms", shown.Count, visits, total.Elapsed.TotalMilliseconds);
            var item = cells[rowFirst[FirstRow(scroll)]]; var rect = Place(item);
            Old = true; Again();
            check(cells[item.Index] == item && rect == Place(item), "icon batch rebuilt the list");
            usedList = new List<AppEntry>(); Old = true; Again();
            check(Math.Abs(Place(Equivalent(item)).Y - rect.Y) < 1, "loading frequent displaced apps");
            var saved = AppIndex.All;
            try
            {
                AppIndex.All = new List<AppEntry>(); Again();
                check(rowTops.Count == 0 && cells.Count == 0 && scroll == 0 && !bar.IsVisible, "empty catalogue");
                check(At(new Point(width / 2, height / 2)) == null, "empty click");
                check((stage != null) == gpu, "lost compositor with empty catalogue");
            }
            finally { AppIndex.All = saved; }
            Again(); check(groups[All].Count == saved.Count && scroll == 0, "recover from empty index");
            Wheel(120); Close(false); check(!scrolling.IsRunning, "scroll timer survived close");
        }
        internal void CheckWindow(bool gpu, Action<bool, string> check, Action<int> pump, Action<FrameworkElement,string> snapshot)
        {
            var b = new RECT { Left = -24000, Right = -22400, Top = -22000, Bottom = -21000 };
            var area = b; area.Top += 38; area.Bottom -= 88;
            var m = new MonitorInfo { Bounds = b, Work = area, Scale = 1 };
            var pre = Full ? "launchpad" : "compact";
            Setup(m); check(!IsOpen && (stage != null) == gpu, "prepare " + pre);
            OpenOn(m); pump(300);
            check(IsOpen && !hidden && panel.Opacity == 1 && (stage != null) == gpu, "reveal " + pre);
            check(panel.ActualHeight > 0 && Math.Abs(panel.ActualWidth - width) < 2, "input layer layout");
            check(plane.IsVisible && viewport.IsVisible && !results.IsVisible && bar.IsVisible, "empty search");
            check(scroll == 0 && cells[0].Where == "pin" && cells[0].App == null && displayed[0].Big != null, "pins first");
            check(groups[Pins].Count == 23 && groups[Pins].Total == 23 && !groups[Pins].More, "all pins on first open");
            check(groups[Frequent].Total == 9 && groups[Frequent].Count == Math.Min(9, layout.Cols), "frequent preview");
            check(cells[groups[Frequent].First].Where == "used" && cells[groups[All].First].Where == "all" &&
                groups[All].First + groups[All].Count == cells.Count && groups[All].Count == 74, "one ordered catalogue");
            check(groups[Frequent].Top >= groups[Pins].Bottom && groups[All].Top >= groups[Frequent].Bottom, "no section overlaps");
            check(!rail.Children.OfType<Border>().Any(band => band.Child is Button && AutomationProperties.GetName(band).StartsWith("Закреплённые")), "expand button for pinned items");
            var headings = rail.Children.OfType<Border>().Where(band => !string.IsNullOrEmpty(AutomationProperties.GetName(band))).ToArray();
            check(headings.Select(band => AutomationProperties.GetName(band)).SequenceEqual(new[] {
                "Закреплённые · 23", "Частые · 9", "Все программы · 74" }), "named Start sections with totals");
            for (int i = 0; i < headings.Length; i++)
            {
                var band = headings[i]; var section = groups[new[] { Pins, Frequent, All }[i]];
                check(band.Background != null && band.ActualWidth >= rail.Width * .9, "visible section band");
                check(Canvas.GetTop(band) * unit >= section.Top && (Canvas.GetTop(band) + band.ActualHeight) * unit <= section.Top + headerHeight + .5, "section overlaps icons");
            }
            check(At(new Point(Place(cells[1]).X + 30, Place(cells[1]).Y + 15)) == cells[1], "click on app");
            check(At(new Point(width / 2, layout.Grid.Y / unit + 5)) == null, "heading is not a tile");
            if (!gpu) snapshot(panel, pre);
            Console.WriteLine("{0} {1}x{2}, {3} columns, {4} rows, open {5:0.0}ms, GPU {6}", pre, layout.Width, layout.Height, layout.Cols, rowTops.Count, LastOpen, gpu);
            if (gpu) check(stage.HeadingsAt(scroll, groups.Select(g => g.Top).ToArray()), "heading under a separate transform");
            check(scroll == 0 && rail.Opacity == (gpu ? 0 : 1), "headings and tiles are drawn by separate presenters");
            var lastPin = cells[22];
            check(Step(lastPin, 0, 1).Where == "used" && Step(cells[groups[Frequent].First + groups[Frequent].Count - 1], 0, -1) == lastPin, "cross short row by keyboard");
            var end = Place(lastPin);
            check(At(new Point(end.X + end.Width / 2, end.Y + end.Height / 2)) == lastPin &&
                At(new Point(end.Right + layout.CellW / unit / 2, end.Y + end.Height / 2)) == null, "empty slot hit");
            if (!gpu) snapshot(panel, pre + "-pins");
            if (groups[Frequent].More)
            {
                var more = rail.Children.OfType<Border>().Select(band => band.Child).OfType<Button>().Single();
                int initialScroll = scroll;
                foreach (int delta in new[] { 0, 17, 89, 35, 3 })
                {
                    ScrollTo(groups[Frequent].Top - delta, false);
                    panel.UpdateLayout();
                    var middle = more.TranslatePoint(new Point(more.ActualWidth / 2, more.ActualHeight / 2), panel);
                    var local = panel.TranslatePoint(middle, viewport);
                    check(Math.Abs(local.Y * unit - groups[Frequent].Top + scroll - headerHeight / 2.0) <= 1.5, "header click box drifts vertically");
                    var hit = panel.InputHitTest(middle) as DependencyObject;
                    check(hit == more || hit != null && more.IsAncestorOf(hit), "frequent action not hittable after scroll");
                }
                more.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                check(groups[Frequent].Count == 9, "expand frequent"); ToggleGroup(Frequent); ScrollTo(initialScroll, false);
            }
            Run(cells[0]); pump(210); check(inner.Count == 4 && cover.IsVisible, "folder");
            if (!gpu) snapshot(panel, pre + "-folder");
            var folderView = Reopen(); Shut();
            pressed = cells.First(c => c.Where == "all" && !Pinned(c.App.Id));
            var target = Place(cells[1]); Aim(new Point(target.X + target.Width / 2, target.Y + target.Height * .4));
            check(into == cells[1], "drag to pinned tile");
            Aim(new Point(width / 2, layout.Grid.Y / unit + 10)); check(first, "drop onto pinned heading");
            Aim(new Point(width / 2, (layout.Grid.Y + groups[Frequent].Top + headerHeight + 15) / unit));
            check(!first && into == null && beside == null, "no drag targets in frequent"); pressed = null;
            Wheel(60); Wheel(60); pump(220);
            check(scroll == layout.CellH, "trackpad deltas accumulate");
            Browse(All); pump(210); check(scroll == Math.Min(groups[All].Top, Limit), "jump to apps");
            int prior = scroll;
            var allView = Reopen();
            Type("кальк"); pump(40);
            check(filtered && !plane.IsVisible && results.IsVisible && hits.Any(h => h.Key == "a:1"), "catalog search");
            if (!gpu) snapshot(panel, pre + "-search");
            var searchView = Reopen();
            Type("2+3"); pump(40); check(hits.Any(h => h.Key == "="), "calculator");
            Type(""); pump(30); check(!filtered && scroll == prior && plane.IsVisible, "clear search preserves scroll");
            FocusCell(cells.Last()); pump(210);
            var last = Place(cells.Last());
            check(scroll == Limit && At(new Point(last.X + 25, last.Y + 24)) == cells.Last(), "last item reachable");
            check(At(new Point(last.X + 25, layout.Footer.Y / unit)) == null, "footer never launches hidden app");
            var totalScroll = Stopwatch.StartNew();
            for (int i = 0; i < 2; i++)
            {
                for (int y = 0; y <= Limit; y += 11) ScrollTo(y, false);
                for (int y = Limit; y >= 0; y -= 11) ScrollTo(y, false);
            }
            check(gpu ? stage != null && rasters.Count == 0 : rasters.Count <= layout.Rows + 3, "bounded row rendering");
            Console.WriteLine("catalogue scroll, 4 passes {0:0.0} ms, {1} cached rows at most", totalScroll.Elapsed.TotalMilliseconds,
                gpu ? stage.SurfaceLimit : layout.Rows + 3);
            ScrollTo(Limit, false); Old = true; Again(); check(scroll == Limit, "index refresh keeps bottom");
            Close(true); OpenOn(m); pump(285);
            check(IsOpen && !closing && !hidden && !filtered && groups[Pins].Count == 23 && !groups[Pins].More && scroll == 0 && (stage != null) == gpu, "fast reopen");
            if (gpu) check(stage.Handles.All(Native.IsWindowVisible), "missing layer");
            Close(false); pump(50);
            check(!IsOpen && !win.IsVisible && (stage == null || !stage.Handles.Any(Native.IsWindowVisible)), "close");
            using (var resized = new StartWindow(!Full, true, gpu))
            {
                resized.OpenOn(m); searchView(resized); pump(250);
                check(resized.filtered && resized.box.Text == "кальк" && resized.Hits.Any(h => h.Key == "a:1"), "switch during search");
                resized.Close(false); resized.OpenOn(m); folderView(resized); pump(250);
                check(resized.scroll == 0 && resized.open != null && resized.inner.Count == 4 && resized.cover.IsVisible, "switch in a folder");
                resized.Close(false); resized.OpenOn(m); allView(resized); pump(260);
                check(Math.Abs(resized.scroll - resized.groups[All].Top) < resized.layout.CellH, "switch in all programs");
                resized.Close(false);
            }
            var pins = StartPins.List; var old = usedList;
            StartPins.List = new List<StartPin>(); usedList = new List<AppEntry>();
            RefreshGrid(false); check(groups[Pins].Count == 0 && groups[Frequent].Count == 0 && cells[0].Where == "all", "empty sections");
            if (!gpu) { pump(60); snapshot(panel, pre + "-empty"); }
            StartPins.List = pins; usedList = old; RefreshGrid(false);
            // files opened last, and new programs in front of the others
            check(groups[Recent].Art == null && groups[Recent].Count == 0, "a list that is switched off"); int none = scroll; Browse(Recent); check(scroll == none, "jump to a list that is not there");
            var last2 = AppIndex.All[AppIndex.All.Count - 1]; last2.New = true; PreviewFiles = Enumerable.Range(0, 12).Select(i => new AppEntry { Id = "file:" + i, Name = "Отчёт " + i + ".docx", Target = @"C:\x\" + i + ".docx", Big = AppIndex.All[i].Big }).ToList(); Files();
            check(groups[Recent].Total == 12 && groups[Recent].Count == Math.Min(12, layout.Cols) && groups[Recent].Top >= groups[Frequent].Bottom && groups[All].Top >= groups[Recent].Bottom && cells[groups[Recent].First].Where == "recent", "files opened last");
            check(cells[groups[All].First].App == last2 && groups[All].Count == 74, "new programs first"); var file = cells[groups[Recent].First]; pressed = file; pressAt = new Point(50, 50); down = true; PanOrDrag(new Point(50, 90)); check(!dragging && panning, "a file can be pinned as a program"); pressed = null; down = panning = false; StopScroll();
            if (groups[Recent].More) { ToggleGroup(Recent); check(groups[Recent].Count == 12 && !expandedUsed, "all files"); ToggleGroup(Recent); }
            if (gpu) check(stage.HeadingsAt(scroll, groups.Select(g => g.Top).ToArray()), "heading of the files"); ScrollTo(groups[Frequent].Top, false); pump(60); if (!gpu) snapshot(panel, pre + "-files"); ScrollTo(groups[All].Top, false); pump(60); if (!gpu) snapshot(panel, pre + "-new");
            OpenOn(m); pump(250); var restoreFiles = Reopen();
            check(!AllowFiles(false), "Windows stopped tracking but a read was scheduled"); Again();
            check(!cells.Any(c => c.Where == "recent") && groups[Recent].Total == 0 && Empty(Recent).Contains("Windows"), "recent files visible without history");
            restoreFiles(this);
            check(groups[Recent].Total == 0 && !AllowFiles(false), "reopening restored stale files");
            Files(); check(groups[Recent].Total == 12, "recent files missing after enabling history"); Close(false);
            last2.New = false; PreviewFiles = null; Files(); RefreshGrid(false); ScrollTo(0, false); check(groups[Recent].Art == null && groups[All].Count == 74, "switched off again");
            if (stage != null) stage.Cool();
            OpenOn(m); pump(260);
            check(plane.IsVisible && (stage != null) == gpu && !filtered && open == null, "reopen after memory release");
            if (gpu) check(stage.L != null && stage.Handles.All(Native.IsWindowVisible), "lost graphics surfaces");
            Close(false);
            if (gpu && Full && !Light)
            {
                var total = Stopwatch.StartNew();
                for (int i = 0; i < 20; i++)
                {
                    OpenOn(m); pump(50); Close(true);
                    check(!IsOpen, "rapid toggle");
                }
                pump(250);
                check(!closing && !win.IsVisible && !stage.Handles.Any(Native.IsWindowVisible), "unfinished animation after rapid toggles");
                Console.WriteLine("20 interrupted openings and closings in {0}ms", total.ElapsedMilliseconds);
            }
        }
    }
}
#endif
