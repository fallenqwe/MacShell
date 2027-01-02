// The settings window. It runs as its own process (MacShell.exe --settings), so for the Dock, the overview and the top bar it is an
// ordinary program. It writes settings.json, signals the main process and shows what state.txt says.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly: AssemblyTitle("Настройки MacShell")] // the name that the Dock and the top bar show for the settings window
[assembly: AssemblyProduct("MacShell")]
[assembly: AssemblyCopyright("Copyright (c) 2026 fallenqwe (https://github.com/fallenqwe/MacShell)")]
[assembly: AssemblyVersion("1.17.10.0")] // also in CHANGELOG.md

namespace MacShell
{
    public partial class SettingsWindow : Window
    {
        public const string Name_ = "Настройки MacShell";
        class Row { public string Id, Title, Text, Off; public Switch Knob; public MacText Note; public Button Again; public FrameworkElement View; }
        class Section
        {
            public string Title, Glyph; public Color Color; public List<Row> Rows = new List<Row>();
            public Func<FrameworkElement> Extra, More;
            public RadioButton Button; public ContentControl Host; public Border ExtraBox;
            public void ClearPage()
            {
                if (Host != null) Host.Content = null;
                ExtraBox = null;
                foreach (var row in Rows) { row.Knob = null; row.Note = null; row.Again = null; row.View = null; }
            }
        }

        readonly List<Section> sections = new List<Section>(); readonly Action signal; StackPanel page;
        readonly StackPanel side = new StackPanel { Margin = new Thickness(10, 14, 10, 10) };
        readonly Grid pages = new Grid();
        Config config = Config.Load(); Dictionary<string, string> state = new Dictionary<string, string>(); readonly DispatcherTimer poll; int shown; string last; DateTime asked = DateTime.MinValue;

        static readonly Tone Card = Theme.Duo(0xFF2C2C2E, 0xFFFFFFFF), Push = Theme.Duo(0xFF4A4A4E, 0xFFE4E4E9), Rail = Theme.Duo(0xFF3A3A3C, 0xFFE4E4E9), Chosen = Theme.Duo(0xFF636367, 0xFFFFFFFF);
        readonly ScrollViewer scroll, sidebar; readonly Border left; DateTime written, stateWritten, trayWritten, powerWritten; string values, stateText, trayText, powerText, paintedTheme; readonly DispatcherTimer later;
        bool telegramSigned;

        public SettingsWindow(Action signal)
        {
            this.signal = signal; Title = Name_; Width = 800; Height = 600; MinWidth = 700; MinHeight = 420; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = Theme.Font; FontSize = 13; UseLayoutRounding = true;
            Add("Dock", "\uE90E", 0x0A84FF, R("dock", "Dock", "Панель со значками программ внизу экрана.", "Снова работает панель задач Windows."),
                R("dockAll", "Dock на всех мониторах", "Закрепления, игры и обои общие. На виртуальных экранах Dock нет.", "Dock только на основном мониторе."),
                R("widgetsAll", "Виджеты на всех мониторах", "Чаты и плееры есть у каждого Dock. Окно открывается там, где вы нажали.", "Чаты и плееры остаются на основном экране."),
                R("dockEach", "Значок для каждого окна", "Окна одной программы стоят рядом, как кнопки Windows без объединения. Щелчок выводит окно, ещё один сворачивает.", "У программы один значок. Точки под ним показывают число окон."),
                R("peek", "Миниатюры окон", "Наведите указатель на значок, и над ним появятся окна программы. Если их несколько, миниатюры открывает и щелчок.", "Над значком только название программы."),
                R("hide", "Скрывать Dock", "Для показа подведите указатель к нижнему краю экрана.", "Dock виден всегда."),
                R("mini", "Сворачивание в значок", "Окно улетает в значок своей программы и вылетает из него.", "Обычная анимация Windows."),
                R("wins", "Все окна программы по щелчку", "Щелчок выводит вперёд все окна программы, а единственное окно ещё и сворачивает. Если включены миниатюры, сначала появляются они.", "Щелчок в Dock как в Windows."),
                R("snap", "Подсказки раскладок окон", "Раскладки у кнопки «Развернуть» и у верхнего края экрана, выбор второго окна после прикрепления.", "Подсказок нет, как на Mac. Перетаскивание к краям и Win+стрелки работают."),
                R("gaps", "Отступы у окон", "Развёрнутое окно не касается краёв экрана, полосы и Dock.", "Развёрнутое окно занимает всё место, как в Windows."),
                R("icons", "Скруглённые значки", "Все значки одной формы, со скруглёнными углами.", "Обычные значки программ.")); sections[0].Extra = SizeRow;
            Add("Верхняя полоса", "\uE75B", 0x5E5CE6, R("bar", "Верхняя полоса", "Меню, часы, звук и сеть вверху каждого монитора.", "Полосы нет, место отдано окнам."),
                R("barOnWin", "Показывать по Win", "Поверх игры или видео полоса появляется вместе с Launchpad. Можно открыть несколько меню подряд.", "В полноэкранных приложениях полоса останется скрытой."),
                R("batteries", "Заряд устройств", "Проценты рядом с наушниками, мышью и другими устройствами. Нажмите на них, чтобы увидеть весь список.", "Опрос устройств отключён."),
                R("tray", "Значки программ", "Значки из правого угла панели Windows видны в полосе. Остальные за стрелкой.", "Значков нет, стрелка на время показывает панель Windows. Ход загрузок в Dock тоже не виден."),
                R("weather", "Погода", "Значок и температура рядом со значками программ. Щелчок открывает прогноз на неделю. Город выбирается ниже.", "Погоды в полосе нет, запросов в интернет тоже."),
                R("micuse", "Микрофон используется", "Пока программа слушает микрофон, в полосе виден оранжевый значок. Щелчок показывает, какая.", "Значка нет. Какие программы слушали микрофон, видно в параметрах Windows."),
                R("locuse", "Местоположение используется", "Пока программа узнаёт, где вы находитесь, в полосе виден синий значок. Щелчок показывает, какая.", "Значка нет. Кому это разрешено, видно в параметрах Windows."),
                R("spot", "Поиск", "Лупа в полосе: программы, файлы, параметры и калькулятор.", "Лупы нет. Поиск Windows по Win+S работает всегда."),
                R("cc", "Пункт управления", "Сеть, звук, яркость, музыка и подключение дисплеев. Ещё больше команд в «Других действиях».", "Кнопка открывает панель Windows."),
                R("notes", "Уведомления MacShell", "Баннеры появляются справа сверху. Часы открывают центр уведомлений.", "Всплывают справа снизу, часы открывают панель Windows.")); sections[1].Extra = BarRow;
            Add("Программы и окна", "\uECA5", 0xFF9F0A, R("start", "Launchpad", "Win и первая кнопка Dock открывают одно меню. Ctrl+Esc открывает «Пуск» Windows.", "Win и первая кнопка Dock открывают «Пуск» Windows."),
                R("startFull", "На весь экран", "Сетка на весь экран. F11 меняет размер открытого меню.", "Компактное окно над Dock. F11 развернёт его на весь экран."),
                R("startUsed", "Частые программы", "Раздел с программами, которые вы открываете чаще всего.", "Раздела «Частые» в меню нет."),
                R("startRecent", "Недавние файлы", "Раздел с файлами, которые вы открывали. Их список ведёт Windows: Параметры → Персонализация → Пуск.", "Раздела «Недавние» в меню нет."),
                R("winDock", "В игре только Dock", "Поверх полноэкранной программы Win показывает один Dock, игра остаётся на переднем плане.", "Поверх игры Win открывает Launchpad."),
                R("shot", "Снимок монитора", "Win+Shift+X копирует весь экран. Для снимка области без подтверждения выключите быструю разметку в «Ножницах».", "Win+Shift+X свободно для других программ."),
                R("record", "Запись монитора", "Win+Shift+Z запускает и останавливает «Ножницы». Записывается системный звук без микрофона.", "Win+Shift+Z свободно для других программ."),
                R("captureWindow", "По активному окну", "Для снимков и видео выбирать экран с активным окном.", "Сейчас выбирается монитор под указателем мыши."),
                R("mission", "Все окна", "Обзор открытых окон, как Mission Control.", "Кнопки нет, по Win+Tab открывается обзор Windows."),
                R("switch", "Переключение окон по Alt+Tab и Win+Tab", "Alt+Tab показывает значки окон. Win+Tab открывает «Все окна».", "Работают обычные Alt+Tab и Win+Tab."),
                R("spaces", "Рабочие столы в обзоре", "Полоса столов вверху обзора: переключить, добавить, закрыть, назвать, переставить, перетащить окно.", "В обзоре только окна. Столы Windows по Win+Tab работают всегда."),
                R("stage", "Stage Manager", "Одна программа в центре, остальные слева. Значки рабочего стола остаются видимыми.", "Окна лежат друг на друге, как обычно."));
            Add("Активные углы", "\uE746", 0xFF375F, R("hot", "Активные углы", "Мышь в углу экрана запускает действие.", "Углы ничего не делают.")); sections[3].Extra = CornersRow;
            Add("Оформление", "\uE790", 0xBF5AF2); sections[4].Extra = ThemeRow;
            Add("Проводник и курсоры", "\uE8B7", 0x30D158, R("look", "Быстрый просмотр по пробелу", "Пробел показывает выбранный в Проводнике файл.", "Пробел работает как обычно."),
                R("cursors", "Курсоры MacShell", "Чёрная стрелка и другие указатели из комплекта MacShell.", "Прежние курсоры."));
            Add("Виджеты", "\uE74C", 0x1DB954,
                R("games", "Игровая библиотека", "Игры из лаунчеров и папок в одном окне. Откройте значок геймпада в Dock.", "Игровая библиотека скрыта."),
                R("gameIcons", "Квадратные иконки игр", "Крупные значки в квадратной сетке. Вид также можно сменить в самой библиотеке.", "Игры показаны на вертикальных обложках."),
                R("gameArt", "Обложки из интернета", "При открытии библиотеки недостающие постеры ищутся по названию или ID игры в Microsoft Store, Steam, Twitch и Википедии. Обложки сохраняются на ПК.", "Используются только обложки и значки с компьютера."),
                R("wallpapers", "Wallpaper Engine", "Выберите обои и нажмите номер экрана на карточке. Нужен запущенный Wallpaper Engine.", "Кнопка выбора обоев скрыта."),
                R("spotify", "Spotify", "Нажмите на обложку или название, чтобы выбрать трек, плейлист или альбом. Правая кнопка открывает меню.", "Островка нет."),
                R("yandex", "Яндекс Музыка", "Обложка открывает Яндекс Музыку. Повтор и перемешивание доступны, если плеер разрешает управление через Windows.", "Островка нет."),
                R("telegram", "Telegram", "Число непрочитанных видно на значке. Нажмите, чтобы открыть чаты или запустить Telegram.", "Островка нет."),
                R("discord", "Discord", "Вне звонка виден только значок. В канале доступны микрофон, звук и показ экрана. Для показа Discord запросит разрешение.", "Островка нет.")); sections[6].Extra = CountRow; sections[6].More = DiscordRow; sections[1].More = CalendarAndWeather;
            Add("Запуск", "\uE7E8", 0x8E8E93, R("auto", "Запускать вместе с Windows", "MacShell запускается при входе в систему.", "MacShell запускается только вручную."));
            Add("Обновления", "\uE895", 0x007AFF);
            Add("Обратная связь", "\uE8F2", 0x00A394);

            var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(218) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            sidebar = new ScrollViewer { Content = side, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            sidebar.Resources[typeof(ScrollBar)] = ScrollStyle();
            g.Children.Add(left = new Border { BorderThickness = new Thickness(0, 0, 1, 0), Child = sidebar });
            scroll = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false };
            scroll.Resources[typeof(ScrollBar)] = ScrollStyle();
            Grid.SetColumn(scroll, 1); g.Children.Add(scroll);
            // A slider that is being moved: at most ten writes a second, including the last position.
            later = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; later.Tick += delegate { later.Stop(); Save(Size); };
            written = Stamp(); values = config.Values;
            Content = g; Dress(); SourceInitialized += delegate { TitleBar(); }; Closing += delegate { if (later.IsEnabled) { later.Stop(); Save(Size); } };
            PreviewKeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Escape) Close(); };
            poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; poll.Tick += delegate { Sync(); }; poll.Start(); Closed += delegate { poll.Stop(); };
            Loaded += delegate { PollUpdates(true); };
            Closing += delegate (object sender, System.ComponentModel.CancelEventArgs e) { if (preparingRestart) e.Cancel = true; };
            Closed += delegate { updatesClosed = true; updateTask?.Cancel(); };
        }
        // The colours of the window itself; the page is made again with them.
        void Dress()
        {
            Theme.Set(config.Colours); Background = Theme.Duo(0xFF1E1E20, 0xFFF5F5F8); Foreground = Theme.Text; left.Background = Theme.Duo(0xFF28282B, 0xFFEAEAEE); left.BorderBrush = Theme.Rule;
            paintedTheme = config.Colours; pages.Children.Clear(); updatePanel = null;
            foreach (var s in sections) { s.ClearPage(); s.Host = null; }
            Sidebar(); Show(shown); TitleBar();
        }
        void TitleBar()
        {
            IntPtr h = new WindowInteropHelper(this).Handle; if (h == IntPtr.Zero) return;
            int on = Theme.Light ? 0 : 1; Native.DwmSetWindowAttribute(h, 20, ref on, 4); int c = Theme.Pick(0x002B2828, 0x00EEEAEA); Native.DwmSetWindowAttribute(h, 35, ref c, 4); // title bar in the colour of the sidebar
        }
        static Row R(string id, string title, string text, string off) { return new Row { Id = id, Title = title, Text = text, Off = off }; }
        void Add(string title, string glyph, int rgb, params Row[] rows) { var s = new Section { Title = title, Glyph = glyph, Color = Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb) }; s.Rows.AddRange(rows); sections.Add(s); }
        static MacText Label(string t, double size, Brush b, FontWeight? w = null) { return new MacText { Text = t, FontSize = size, Foreground = b, FontWeight = w ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center }; }

        void Sidebar()
        {
            side.Children.Clear();
            var heading = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(7, 2, 0, 15) };
            heading.Children.Add(AppMark.Image(36));
            var v = typeof(Program).Assembly.GetName().Version;
            var brand = new StackPanel { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(Label("MacShell", 16, Theme.Text, FontWeights.SemiBold));
            brand.Children.Add(Label("Версия " + v.ToString(v.Build > 0 ? 3 : 2), 12, Theme.SubText));
            heading.Children.Add(brand); side.Children.Add(heading);
            var face = new FrameworkElementFactory(typeof(Border), "face");
            face.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            face.SetValue(Border.CornerRadiusProperty, new CornerRadius(Theme.ControlRadius));
            face.SetValue(Border.PaddingProperty, new Thickness(9, 6, 6, 6));
            face.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            var textStyle = new Style(typeof(RadioButton)) { Setters = { new Setter(ForegroundProperty, (Brush)Theme.Text) } };
            var template = new ControlTemplate(typeof(RadioButton)) { VisualTree = face };
            template.Triggers.Add(new Trigger { Property = IsMouseOverProperty, Value = true, Setters = { new Setter(Border.BackgroundProperty, (Brush)Theme.Hover, "face") } });
            template.Triggers.Add(new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true, Setters = {
                new Setter(Border.BackgroundProperty, (Brush)Theme.Selection, "face"), new Setter(ForegroundProperty, Theme.OnAccent) } });
            for (int i = 0; i < sections.Count; i++)
            {
                if (i == 4 || i == 7) side.Children.Add(new Border { Background = Theme.Rule, Height = 1, Margin = new Thickness(9, 7, 9, 7) });
                int k = i; var s = sections[i]; var p = new StackPanel { Orientation = Orientation.Horizontal };
                p.Children.Add(new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(5.5), Background = new LinearGradientBrush(Color.Multiply(s.Color, 1.12f), s.Color, 90), Child = new MacText { Text = s.Glyph, FontFamily = Theme.Icons, FontSize = 12.5, Foreground = Brushes.White, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, LayoutTransform = s.Glyph == "\uE75B" ? new RotateTransform(180) : null } });
                p.Children.Add(new MacText { Text = s.Title, FontSize = 13, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
                if (i == UpdatesTab) AddUpdateBadge(p);
                var choice = new RadioButton { Content = p, IsChecked = i == shown, Template = template, Margin = new Thickness(0, 1, 0, 1),
                    FocusVisualStyle = FocusRing(Theme.ControlRadius), HorizontalContentAlignment = HorizontalAlignment.Stretch };
                choice.Style = textStyle;
                choice.Checked += delegate { if (shown != k) Show(k); };
                AutomationProperties.SetName(choice, s.Title); side.Children.Add(choice); s.Button = choice;
            }
        }
        // Refresh only the parts supplied by another process. Keep the Discord draft and the controls themselves.
        bool UpdateDetails()
        {
            if (shown == 1)
            {
                bool changed = config.On("tray") && ReadIfChanged(TrayModule.ListFile, ref trayWritten, ref trayText);
                if (config.Wanted("batteries")) changed |= ReadIfChanged(DevicePower.ListFile, ref powerWritten, ref powerText);
                return changed;
            }
            if (shown != 6) return false;
            bool previous = telegramSigned;
            telegramSigned = TelegramWindow.SignedOnDisk;
            return previous != telegramSigned;
        }
        internal void Show(int n)
        {
            bool changed = shown != n, forward = n > shown;
            var old = sections[shown].Host;
            if (changed && old != null) old.Visibility = Visibility.Collapsed;
            shown = n;
            if (updateBadge != null) updateBadge.Background = n == UpdatesTab ? Theme.OnAccent : (Brush)Theme.Accent;
            bool refresh = UpdateDetails();
            var target = sections[n]; target.Button.IsChecked = true;
            if (target.Host == null)
            {
                target.Host = new ContentControl { Focusable = false, IsTabStop = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
                pages.Children.Add(target.Host);
            }
            if (target.Host.Content == null)
            {
                page = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
                BuildPage(n);
                target.Host.Content = page;
            }
            else
            {
                page = (StackPanel)target.Host.Content;
                if (refresh) RefreshExtra();
            }
            target.Host.Visibility = Visibility.Visible;
            if (n >= UpdatesTab) sidebar.ScrollToBottom();
            else if (n == 0) sidebar.ScrollToTop();
            else if (changed && target.Button.IsVisible) target.Button.BringIntoView();
            if (changed) scroll.ScrollToTop();
            last = null; Sync();
            if (changed && IsVisible) (forward ? Motion.Next : Motion.Previous).Play(target.Host);
        }
        // Keep the native ScrollViewer's thumb, page clicks and keyboard behaviour, without a white rail in dark mode.
        // A long collection gets a wide thumb that is easy to catch.
        internal static Style ScrollStyle(bool wide = false)
        {
            var track = new FrameworkElementFactory(wide ? typeof(WideTrack) : typeof(ScrollTrack), "PART_Track");
            var template = new ControlTemplate(typeof(ScrollBar)) { VisualTree = track };
            return new Style(typeof(ScrollBar)) { Setters = { new Setter(WidthProperty, wide ? 18.0 : 12.0), new Setter(Control.TemplateProperty, template) } };
        }
        public class WideTrack : ScrollTrack
        {
            public WideTrack() : base(11)
            {
                // The track takes half of this height as the shortest thumb.
                Resources[SystemParameters.VerticalScrollBarButtonHeightKey] = 112.0;
            }
        }
        public class ScrollTrack : Track
        {
            public ScrollTrack() : this(6) { }
            protected ScrollTrack(double thick)
            {
                Orientation = Orientation.Vertical; IsDirectionReversed = true;
                var knob = new FrameworkElementFactory(typeof(Border), "knob");
                knob.SetValue(Border.CornerRadiusProperty, new CornerRadius(thick / 2));
                knob.SetValue(Border.BackgroundProperty, Theme.Frozen(0xAC, 0x90, 0x90, 0x99));
                knob.SetValue(WidthProperty, thick);
                knob.SetValue(MarginProperty, new Thickness(0, 3, 0, 3));
                var hit = new FrameworkElementFactory(typeof(Grid)); hit.SetValue(Panel.BackgroundProperty, Brushes.Transparent); hit.AppendChild(knob);
                var face = new ControlTemplate(typeof(Thumb)) { VisualTree = hit };
                foreach (var state in new[] { IsMouseOverProperty, Thumb.IsDraggingProperty })
                    face.Triggers.Add(new Trigger { Property = state, Value = true, Setters = { new Setter(Border.BackgroundProperty, Theme.Frozen(0xF0, 0x90, 0x90, 0x99), "knob") } });
                Thumb = new Thumb { Template = face };
                DecreaseRepeatButton = PageButton(ScrollBar.PageUpCommand);
                IncreaseRepeatButton = PageButton(ScrollBar.PageDownCommand);
            }
            static RepeatButton PageButton(RoutedCommand command)
            {
                var hit = new FrameworkElementFactory(typeof(Border)); hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
                return new RepeatButton { Command = command, Focusable = false, Template = new ControlTemplate(typeof(RepeatButton)) { VisualTree = hit } };
            }
        }
        void BuildPage(int n)
        {
            var sec = sections[n]; var h = Label(sec.Title, 22, Theme.Text, FontWeights.Bold); h.Margin = new Thickness(2, 0, 0, 14);
            if (n == FeedbackTab) { BuildFeedback(h); return; }
            page.Children.Add(h);
            if (n == UpdatesTab)
            {
                page.Children.Add(updatePanel = new StackPanel());
                PaintUpdates();
                return;
            }
            if (n == 6) page.Children.Add(Boxed(WidgetOptions(), 0));
            var list = new StackPanel(); if (sec.Rows.Count > 0) page.Children.Add(Boxed(list, n == 6 ? 14 : 0));
            foreach (var r in sec.Rows)
            {
                if (list.Children.Count > 0) list.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(14, 0, 14, 0) });
                list.Children.Add(Build(r));
            }
            if (sec.Extra != null) page.Children.Add(sec.ExtraBox = Boxed(sec.Extra(), sec.Rows.Count > 0 ? 14 : 0));
            if (sec.More != null) page.Children.Add(Boxed(sec.More(), 14));
            if (sec.Rows.Any(r => r.Id == "auto"))
            {
                var p = new StackPanel { Margin = new Thickness(14, 12, 14, 14) }; p.Children.Add(Label("Выключить MacShell", 13, Theme.Text, FontWeights.SemiBold));
                var d = Label("Панель задач и прежние курсоры вернутся, MacShell закроется. Переключатели останутся как есть.", 12, Theme.SubText); d.Margin = new Thickness(0, 3, 0, 10); p.Children.Add(d);
                p.Children.Add(Flat(Label("Выключить…", 13, Theme.Text), Push, new Thickness(14, 5, 14, 5), 6, "Выключить MacShell", delegate { new OffWindow { Owner = this }.ShowDialog(); }));
                ((FrameworkElement)p.Children[2]).HorizontalAlignment = HorizontalAlignment.Left;
                page.Children.Add(Boxed(p, 14));
            }
        }
        // Keep the toggle that was just clicked alive for its slide animation and keyboard focus.
        void RefreshExtra()
        {
            var section = sections[shown];
            if (section.ExtraBox != null) section.ExtraBox.Child = section.Extra();
        }
        static Border Boxed(FrameworkElement e, double above) { return new Border { Background = Card, BorderBrush = Theme.CardStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Theme.CardRadius), Child = e, Margin = new Thickness(0, above, 0, 0) }; }
        FrameworkElement Build(Row r)
        {
            var g = new Grid { Margin = new Thickness(14, 10, 14, 11) }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var p = new StackPanel { Margin = new Thickness(0, 0, 20, 0) }; p.Children.Add(Label(r.Title, 13, Theme.Text, FontWeights.SemiBold));
            var about = Label(r.Text, 12, Theme.SubText); about.Margin = new Thickness(0, 3, 0, 0); p.Children.Add(about);
            r.Note = Label("", 12, Theme.SubText); r.Note.Margin = new Thickness(0, 3, 0, 0); p.Children.Add(r.Note);
            r.Again = Flat(Label("Повторить", 12, Theme.Text), Push, new Thickness(10, 3, 10, 3), 5, "Повторить: " + r.Title, delegate { asked = DateTime.Now; signal(); }); r.Again.HorizontalAlignment = HorizontalAlignment.Left; r.Again.Margin = new Thickness(0, 6, 0, 0); p.Children.Add(r.Again);
            g.Children.Add(p); r.Knob = new Switch { VerticalAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(r.Knob, r.Title); AutomationProperties.SetHelpText(r.Knob, r.Text);
            r.Knob.Click += delegate { Turn(r, r.Knob.IsChecked == true); }; Grid.SetColumn(r.Knob, 1); g.Children.Add(r.Knob); r.View = p; return g;
        }
        // What the number on the Telegram island counts.
        FrameworkElement CountRow()
        {
            var p = new StackPanel { Margin = new Thickness(14, 11, 14, 9) }; var w = Words("Счётчик Telegram", telegramSigned ? "Какие непрочитанные сообщения считать на островке и на значке Telegram в Dock." : "Работает после входа в окошке Telegram. Пока на островке общее число из программы Telegram, а на значке в Dock только точка."); w.Margin = new Thickness(0, 0, 0, 5); p.Children.Add(w);
            string[] names = { "Личные чаты", "Группы", "Каналы", "Боты", "Чаты без звука", "Архив" }, notes = { null, null, null, null, "Среди отмеченных выше, где выключены уведомления.", "Среди отмеченных выше. Telegram отдаёт только первые десять чатов архива." };
            for (int i = 0; i < names.Length; i++)
            {
                string id = Config.Counted[i], name = names[i]; if (i == 4) p.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(0, 5, 0, 5) });
                var g = new Grid { MinHeight = 32 }; var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, notes[i] == null ? 0 : 4, 50, notes[i] == null ? 0 : 4), Children = { Label(name, 13, Theme.Text) } }; if (notes[i] != null) t.Children.Add(Label(notes[i], 12, Theme.SubText)); g.Children.Add(t);
                var knob = new Switch { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; knob.Show(config.TelegramCount.Contains(id)); AutomationProperties.SetName(knob, "Считать: " + name); g.Children.Add(knob); p.Children.Add(g);
                knob.Click += delegate { bool on = knob.IsChecked == true; Change(c => c.TelegramCount = Config.Counted.Where(x => x == id ? on : c.TelegramCount.Contains(x)).ToArray()); };
            }
            return p;
        }
        FrameworkElement DiscordRow()
        {
            var p = new StackPanel { Margin = new Thickness(14, 11, 14, 13) }; p.Children.Add(Label("Подключение Discord", 13, Theme.Text, FontWeights.SemiBold));
            var about = Label("Создайте приложение на странице Discord. Во вкладке OAuth2 включите Public Client, в Redirects добавьте http://localhost и сохраните. Скопируйте сюда Client ID. Client Secret не нужен.", 12, Theme.SubText); about.Margin = new Thickness(0, 3, 0, 9); p.Children.Add(about);
            var row = new WrapPanel(); p.Children.Add(row);
            var box = new TextBox { Width = 200, Text = config.DiscordId, FontSize = 13, Padding = new Thickness(6, 4, 6, 4), Background = Push, Foreground = Theme.Text, CaretBrush = Theme.Text, BorderBrush = Theme.Stroke, BorderThickness = new Thickness(1), MaxLength = 24, VerticalContentAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(box, "Client ID"); row.Children.Add(box);
            var note = Label(config.DiscordId == "" ? "" : "Сохранено", 12, Theme.SubText);
            var save = Flat(Label("Сохранить", 13, Theme.Text), Push, new Thickness(14, 5, 14, 5), 6, "Сохранить Client ID", delegate
            {
                string s = box.Text.Trim(); if (s != "" && !System.Text.RegularExpressions.Regex.IsMatch(s, @"^\d{15,22}$")) { note.Text = "Введите от 15 до 22 цифр"; note.Foreground = Theme.ErrorText; return; }
                Change(c => c.DiscordId = s); note.Text = s == "" ? "Убрано" : "Сохранено"; note.Foreground = Theme.SubText;
            }); save.Margin = new Thickness(8, 0, 0, 0); row.Children.Add(save);
            var page = Flat(Label("Страница Discord", 13, Theme.Text), Push, new Thickness(14, 5, 14, 5), 6, "Открыть страницу Discord", delegate { MenuBarModule.Launch("https://discord.com/developers/applications"); }); page.Margin = new Thickness(8, 0, 0, 0); row.Children.Add(page);
            note.Margin = new Thickness(0, 7, 0, 0); p.Children.Add(note);
            var g = new Grid { Margin = new Thickness(0, 9, 0, 0) }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.Children.Add(Words("Значок сервера на островке", "В полном виде показывает обложку сервера. В сокращённом она видна всегда."));
            var knob = new Switch { VerticalAlignment = VerticalAlignment.Center }; knob.Show(config.DiscordIcon); AutomationProperties.SetName(knob, "Значок сервера на островке"); knob.Click += delegate { bool on = knob.IsChecked == true; Change(c => c.DiscordIcon = on); }; Grid.SetColumn(knob, 1); g.Children.Add(knob); p.Children.Add(g); return p;
        }
        FrameworkElement BarRow()
        {
            var p = new StackPanel();
            Func<Border> rule = () => new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(14, 0, 14, 0) };
            if (config.Wanted("batteries")) { p.Children.Add(DeviceRow()); p.Children.Add(rule()); }
            p.Children.Add(ClockRow()); p.Children.Add(rule()); p.Children.Add(LayoutRow()); p.Children.Add(rule());
            p.Children.Add(EngineRow());
            if (config.On("tray")) { p.Children.Add(rule()); p.Children.Add(TrayRow()); }
            return p;
        }
        FrameworkElement DeviceRow()
        {
            var p = new StackPanel { Margin = new Thickness(14, 11, 14, 8) };
            var list = DevicePower.Parse(powerText).ToList();
            var w = Words("Устройства в верхней полосе", list.Count == 0 ? "Пока нет устройств с доступным уровнем заряда." :
                "Выберите устройства для верхней полосы. Прочерк означает, что устройство не отвечает.");
            w.Margin = new Thickness(0, 0, 0, 5); p.Children.Add(w);
            foreach (var device in list)
            {
                var row = new DockPanel { Height = 35 };
                var picture = PowerView.Icon(device.Kind, 18); picture.Margin = new Thickness(0, 0, 11, 0); row.Children.Add(picture);
                var knob = new Switch { VerticalAlignment = VerticalAlignment.Center };
                bool visible = !config.HiddenPower.Contains(device.Id);
                knob.Show(visible); AutomationProperties.SetName(knob, "Заряд " + device.Name);
                DockPanel.SetDock(knob, Dock.Right); row.Children.Add(knob);
                var value = Label(visible ? device.Status : "Скрыто", 12, Theme.SubText);
                value.VerticalAlignment = VerticalAlignment.Center; value.Margin = new Thickness(8, 0, 14, 0); DockPanel.SetDock(value, Dock.Right); row.Children.Add(value);
                knob.Click += delegate
                {
                    bool on = knob.IsChecked == true;
                    Change(c => { if (on) c.HiddenPower.Remove(device.Id); else c.HiddenPower.Add(device.Id); });
                    value.Text = on ? device.Status : "Скрыто";
                };
                row.Children.Add(new MacText { Text = device.Name, FontSize = 13, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center,
                    TipWhenTrimmed = true, TextTrimming = TextTrimming.CharacterEllipsis });
                p.Children.Add(row);
            }
            return p;
        }
        // Every program that has an icon now: beside the clock, or behind the arrow.
        FrameworkElement TrayRow()
        {
            var p = new StackPanel { Margin = new Thickness(14, 11, 14, 8) }; var w = Words("Какие значки видны всегда", "Выключенные лежат за стрелкой. Ещё значок можно перетащить мышью прямо в полосе: влево за стрелку или вправо от неё."); w.Margin = new Thickness(0, 0, 0, 6); p.Children.Add(w);
            var l = TrayModule.List(trayText).Select(k => new { k.Name, k.Exe, k.Shown, Title = TrayTitle(k.Exe) }).OrderBy(k => k.Title, StringComparer.CurrentCultureIgnoreCase).ToList(); if (l.Count == 0) p.Children.Add(Label("Сейчас значков нет.", 12, Theme.SubText));
            foreach (var k in l)
            {
                var g = new Grid { Height = 34 }; var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 50, 0) }; g.Children.Add(row); var pic = new Image { Width = 20, Height = 20, Margin = new Thickness(0, 0, 10, 0), Source = TrayPicture(k.Exe) }; RenderOptions.SetBitmapScalingMode(pic, BitmapScalingMode.HighQuality); row.Children.Add(pic); row.Children.Add(new MacText { Text = k.Title, FontSize = 13, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center, TipWhenTrimmed = true, TextTrimming = TextTrimming.CharacterEllipsis });
                bool own; var knob = new Switch { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; knob.Show(config.Tray.TryGetValue(k.Name, out own) ? own : k.Shown); AutomationProperties.SetName(knob, k.Title + ": виден всегда"); knob.Click += delegate { bool on = knob.IsChecked == true; Change(c => c.Tray[k.Name] = on); }; g.Children.Add(knob); p.Children.Add(g);
            }
            return p;
        }
        static string TrayTitle(string exe)
        {
            string n = System.IO.Path.GetFileNameWithoutExtension(exe); if (n.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return "Проводник Windows";
            try { string d = System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileDescription; if (!string.IsNullOrWhiteSpace(d) && d.Trim().Length <= 60) return d.Trim(); } catch (Exception) { } return n;
        }
        static ImageSource TrayPicture(string exe)
        {
            try { using (var i = System.Drawing.Icon.ExtractAssociatedIcon(exe)) { var b = Imaging.CreateBitmapSourceFromHIcon(i.Handle, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions()); b.Freeze(); return b; } } catch (Exception) { return null; }
        }
        FrameworkElement EngineRow()
        {
            var g = new Grid { Margin = new Thickness(14, 10, 14, 10) }; g.Children.Add(Label("Поиск в интернете", 13, Theme.Text, FontWeights.SemiBold));
            g.Children.Add(Segments(new[] { new[] { "google", "Google", "Искать через Google" }, new[] { "yandex", "Яндекс", "Искать через Яндекс" } }, config.Engine, delegate (string id) { Change(c => c.Engine = id); RefreshExtra(); })); return g;
        }
        FrameworkElement ThemeRow()
        {
            var p = new StackPanel { Margin = new Thickness(14, 14, 14, 14) };
            p.Children.Add(Words("Тема MacShell", "Меняет цвет Dock, верхней полосы, меню и уведомлений. Тема Windows остаётся прежней."));
            var samples = new UniformGrid { Columns = 3, Rows = 1, Margin = new Thickness(-5, 12, -5, 0), MaxWidth = 600 };
            string[] names = { "Светлая", "Тёмная", "Как в Windows" };
            string[] keys = { "light", "dark", "auto" };
            for (int i = 0; i < keys.Length; i++)
            {
                string key = keys[i]; bool chosen = key == config.Colours;
                var sample = new Border { BorderBrush = chosen ? (Brush)Theme.Accent : Brushes.Transparent, BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(11), Padding = new Thickness(2), Child = new Image { Source = Preview(key), Stretch = Stretch.Uniform } };
                var label = Label(names[i], 12.5, chosen ? Theme.AccentText : Theme.Text, chosen ? FontWeights.SemiBold : FontWeights.Normal);
                label.HorizontalAlignment = HorizontalAlignment.Center; label.Margin = new Thickness(0, 6, 0, 3);
                var choice = Flat(new StackPanel { Children = { sample, label } }, null, new Thickness(4), 10, names[i] + (chosen ? ", выбрана" : ""), delegate
                {
                    if (config.Colours == key) return;
                    Change(c => c.Colours = key);
                });
                choice.MouseEnter += delegate { Motion.Lift(sample, true); };
                choice.MouseLeave += delegate { Motion.Lift(sample, false); };
                samples.Children.Add(choice);
            }
            p.Children.Add(samples); return p;
        }
        // Three small vector previews use the real panel colours. No desktop capture or image files.
        static DrawingImage Preview(string key)
        {
            var g = new DrawingGroup();
            using (var dc = g.Open())
            {
                dc.PushClip(new RectangleGeometry(new Rect(0, 0, 144, 90), 7, 7));
                if (key != "dark") PaintDesktop(dc, false);
                if (key == "auto") dc.PushClip(new RectangleGeometry(new Rect(72, 0, 72, 90)));
                if (key != "light") PaintDesktop(dc, true);
                if (key == "auto") dc.Pop();
                dc.Pop();
            }
            var image = new DrawingImage(g); image.Freeze(); return image;
        }
        static void PaintDesktop(DrawingContext dc, bool dark)
        {
            var sky = new LinearGradientBrush(dark ? Color.FromRgb(29, 29, 81) : Color.FromRgb(85, 153, 250),
                dark ? Color.FromRgb(104, 67, 165) : Color.FromRgb(252, 176, 179), 52);
            dc.DrawRectangle(sky, null, new Rect(0, 0, 144, 90));
            dc.DrawGeometry(dark ? Theme.Frozen(255, 91, 65, 170) : Theme.Frozen(255, 157, 116, 235), null,
                Geometry.Parse("M0,58 C36,17 75,103 144,22 L144,90 0,90 Z"));
            dc.DrawGeometry(dark ? Theme.Frozen(255, 39, 47, 122) : Theme.Frozen(255, 73, 109, 219), null,
                Geometry.Parse("M0,82 C35,38 93,95 144,43 L144,90 0,90 Z"));
            var panel = dark ? Theme.Solid.Dark : Theme.Solid.Light;
            var ink = dark ? Theme.SubText.Dark : Theme.SubText.Light;
            dc.DrawRectangle(dark ? Theme.BarTint.Dark : Theme.BarTint.Light, null, new Rect(0, 0, 144, 8));
            dc.DrawRoundedRectangle(ink, null, new Rect(6, 3, 16, 2), 1, 1);
            for (int n = 0; n < 3; n++) dc.DrawEllipse(ink, null, new Point(125 + n * 6, 4), 1.4, 1.4);
            dc.DrawRoundedRectangle(Theme.Frozen(48, 0, 0, 0), null, new Rect(26, 20, 92, 48), 5, 5);
            dc.DrawRoundedRectangle(panel, null, new Rect(26, 18, 92, 48), 5, 5);
            dc.DrawRoundedRectangle(dark ? Theme.Inactive.Dark : Theme.Inactive.Light, null, new Rect(26, 18, 30, 48), 5, 5);
            dc.DrawRoundedRectangle(dark ? Theme.Selection.Dark : Theme.Selection.Light, null, new Rect(29, 30, 24, 7), 2, 2);
            Brush[] traffic = { Brushes.Tomato, Brushes.Gold, Brushes.LimeGreen };
            for (int n = 0; n < 3; n++)
            {
                dc.DrawEllipse(traffic[n], null, new Point(32 + n * 5, 24), 1.6, 1.6);
                dc.DrawRoundedRectangle(ink, null, new Rect(62, 29 + n * 12, n == 1 ? 20 : 26, 2.5), 1, 1);
                dc.DrawRoundedRectangle(n == 1 ? Theme.SwitchOff.Dark : Theme.Accent.Dark, null, new Rect(100, 27 + n * 12, 12, 7), 3.5, 3.5);
                dc.DrawEllipse(Brushes.White, null, new Point(n == 1 ? 103.5 : 108.5, 30.5 + n * 12), 2.5, 2.5);
            }
            dc.DrawRoundedRectangle(dark ? Theme.DockTint.Dark : Theme.DockTint.Light, null, new Rect(41, 75, 62, 12), 4, 4);
            Brush[] tiles = { Brushes.DeepSkyBlue, Brushes.Orange, Brushes.SpringGreen, Brushes.Tomato, Brushes.CornflowerBlue, Brushes.White };
            for (int n = 0; n < tiles.Length; n++) dc.DrawRoundedRectangle(tiles[n], null, new Rect(44 + n * 9.5, 77, 8, 8), 2, 2);
        }
        FrameworkElement SizeRow()
        {
            var g = new Grid { Margin = new Thickness(14, 11, 14, 14) }; g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) }); bool can = config.On("dock");
            var words = Words("Размер Dock: " + config.DockSize + " %", "Ещё можно потянуть вверх или вниз черту перед Корзиной."); g.Children.Add(words);
            var bar = new MenuBarModule.VolumeSlider { Height = 20, Value = (config.DockSize - 50) / 100.0, IsEnabled = can, VerticalAlignment = VerticalAlignment.Center, SmallChange = 0.05, Focusable = true, FocusVisualStyle = FocusRing(10) }; AutomationProperties.SetName(bar, "Размер Dock"); Grid.SetColumn(bar, 1); g.Children.Add(bar); g.Opacity = can ? 1 : 0.55;
            bar.Changed += delegate (double v)
            {
                int n = 50 + (int)Math.Round(v * 20) * 5; if (n == config.DockSize) return; config.DockSize = n; ((MacText)words.Children[0]).Text = "Размер Dock: " + n + " %"; if (!later.IsEnabled) later.Start();
            };
            return g;
        }
        static readonly string[] ActNames = { "Ничего", "Все окна", "Окна программы", "Рабочий стол", "Уведомления", "Launchpad", "Поиск", "Заблокировать" };
        FrameworkElement CornersRow()
        {
            bool can = config.On("hot"); var g = new Grid { Margin = new Thickness(14, 16, 14, 16), IsEnabled = can, Opacity = can ? 1 : 0.55 }; foreach (double w in new[] { 1.0, 1.1, 1.0 }) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(w, GridUnitType.Star) }); g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition());
            var screen = new Border { Height = 104, Margin = new Thickness(12, 0, 12, 0), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(3), BorderBrush = Theme.Duo(0xFF636367, 0xFF8E8E93), Background = new LinearGradientBrush(Color.FromRgb(0x5E, 0x5C, 0xE6), Color.FromRgb(0x32, 0xAD, 0xE6), 45) }; Grid.SetColumn(screen, 1); Grid.SetRowSpan(screen, 2); g.Children.Add(screen);
            string[] where = { "Слева сверху", "Справа сверху", "Слева снизу", "Справа снизу" };
            for (int i = 0; i < 4; i++)
            {
                int n = i; var p = new StackPanel { VerticalAlignment = i < 2 ? VerticalAlignment.Top : VerticalAlignment.Bottom }; var t = Label(where[i], Theme.CaptionSize, Theme.SubText); t.Margin = new Thickness(2, 0, 0, 2); p.Children.Add(t);
                p.Children.Add(Choice(ActNames, Array.IndexOf(Config.Acts, config.Corners[i]), where[i], delegate (int a) { Change(c => { c.Corners = (string[])c.Corners.Clone(); c.Corners[n] = Config.Acts[a]; }); RefreshExtra(); }));
                Grid.SetColumn(p, i % 2 * 2); Grid.SetRow(p, i / 2); g.Children.Add(p);
            }
            return g;
        }
        static StackPanel Words(string title, string text)
        {
            var p = new StackPanel { Margin = new Thickness(0, 0, 20, 0), VerticalAlignment = VerticalAlignment.Center }; p.Children.Add(Label(title, 13, Theme.Text, FontWeights.SemiBold)); var a = Label(text, 12, Theme.SubText); a.Margin = new Thickness(0, 3, 0, 0); p.Children.Add(a); return p;
        }
        // Each option: id, text, name for screen readers.
        static FrameworkElement Segments(string[][] options, string now, Action<string> pick)
        {
            var seg = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            foreach (var e in options) { string id = e[0]; seg.Children.Add(Flat(Label(e[1], 12.5, Theme.Text), now == id ? Chosen : null, new Thickness(12, 3, 12, 3), 5, e[2], delegate { pick(id); })); }
            return new Border { Background = Rail, CornerRadius = new CornerRadius(6), Padding = new Thickness(1), Child = seg, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        }
        // A button that opens a list.
        internal static bool CanReopen(int now, int? closed) { return !closed.HasValue || unchecked((uint)(now - closed.Value)) > 250; }
        static FrameworkElement Choice(string[] options, int now, string name, Action<int> pick)
        {
            var d = new DockPanel(); var v = new MacText { Text = "\uE70D", FontFamily = Theme.Icons, FontSize = 9, Foreground = Theme.SubText, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(v, Dock.Right); d.Children.Add(v);
            var t = Label(options[Math.Max(0, now)], 12.5, Theme.Text); t.TextWrapping = TextWrapping.NoWrap; t.TextTrimming = TextTrimming.CharacterEllipsis; t.TipWhenTrimmed = true; d.Children.Add(t);
            var list = new StackPanel { Margin = new Thickness(5), MinWidth = 170 }; var pop = new Popup { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, VerticalOffset = 3 }; int? closed = null; pop.Closed += delegate { closed = Environment.TickCount; };
            var b = Flat(d, Push, new Thickness(10, 4, 10, 4), 6, name + ": " + options[Math.Max(0, now)], delegate { if (CanReopen(Environment.TickCount, closed)) pop.IsOpen = true; }); // the click that closes the list must not open it again
            for (int i = 0; i < options.Length; i++)
            {
                int n = i; var row = new Grid(); row.Children.Add(new MacText { Text = i == now ? "\u2713" : "", FontSize = 12, Foreground = Theme.Text }); var l = Label(options[i], 13, Theme.Text); l.Margin = new Thickness(18, 0, 0, 0); row.Children.Add(l);
                list.Children.Add(Flat(row, null, new Thickness(8, 4, 12, 4), 5, options[i], delegate { pop.IsOpen = false; pick(n); }));
            }
            pop.Child = new Border { Child = list, Background = Theme.Menu, BorderBrush = Theme.Stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Theme.CardRadius), Margin = new Thickness(0, 0, 10, 10), Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 10, ShadowDepth = 2, Direction = 270, Opacity = 0.35 } };
            pop.PlacementTarget = b; var host = new Grid(); host.Children.Add(b); host.Children.Add(pop); return host;
        }
        // The keyboard ring lives outside the control so focus never moves a label or a switch.
        internal static Style FocusRing(double radius)
        {
            var ring = new FrameworkElementFactory(typeof(Border)); ring.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius + 2)); ring.SetValue(MarginProperty, new Thickness(-2));
            ring.SetValue(Border.BorderThicknessProperty, new Thickness(2)); ring.SetValue(Border.BorderBrushProperty, (Brush)Theme.AccentText);
            return new Style(typeof(Control)) { Setters = { new Setter(Control.TemplateProperty, new ControlTemplate(typeof(Control)) { VisualTree = ring }) } };
        }
        static Button Flat(UIElement content, Brush back, Thickness pad, double radius, string name, Action click)
        {
            var face = new FrameworkElementFactory(typeof(Border)); face.SetValue(Border.BackgroundProperty, back ?? Brushes.Transparent); face.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            var tint = new FrameworkElementFactory(typeof(Border), "tint"); tint.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius)); tint.SetValue(Border.PaddingProperty, pad);
            tint.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter))); face.AppendChild(tint);
            var template = new ControlTemplate(typeof(Button)) { VisualTree = face }; bool selected = back == (Brush)Theme.Selection || back == (Brush)Chosen;
            if (!selected) template.Triggers.Add(new Trigger { Property = IsMouseOverProperty, Value = true, Setters = { new Setter(Border.BackgroundProperty, (Brush)Theme.Hover, "tint") } });
            template.Triggers.Add(new Trigger { Property = ButtonBase.IsPressedProperty, Value = true, Setters = { new Setter(Border.BackgroundProperty, selected ? Theme.Pressed.Light : (Brush)Theme.Pressed, "tint") } });
            var b = new Button { Content = content, Margin = new Thickness(0, 1, 0, 1), FocusVisualStyle = FocusRing(radius), HorizontalContentAlignment = HorizontalAlignment.Stretch, Template = template };
            AutomationProperties.SetName(b, name); b.Click += delegate { click(); }; return b;
        }

        // ---------------------------------------------------------------- state
        void Turn(Row r, bool on)
        {
            if (r.Id == "auto") { try { Startup.Auto = on; } catch (Exception e) { Log.Error("autostart", e); MessageBox.Show(this, "Не получилось изменить автозапуск: " + Log.Message(e), Name_); } last = null; Sync(); return; }
            // The user picked other cursors in Windows; "on" means ours again, and the present ones become the ones to go back to.
            if (r.Id == "cursors" && on && Startup.Installed && MacCursors.UserChose) try { MacCursors.Restore(); }
                catch (Exception e) { Log.Error("cursors", e); MessageBox.Show(this, "Не получилось включить курсоры Mac: " + Log.Message(e), Name_); last = null; Sync(); return; }
            Change(c => c.Set(r.Id, on));
            bool barDetails = r.Id == "tray" || r.Id == "bar" || r.Id == "batteries";
            if (barDetails) UpdateDetails();
            if (r.Id == "dock" || r.Id == "hot" || barDetails) RefreshExtra();
        }
        // The program itself also writes these settings (the Dock can be dragged to another size), so the newest are changed.
        void Change(Action<Config> set) { Save(set); }
        void Size(Config c) { c.DockSize = config.DockSize; }
        static DateTime Stamp() { try { return File.GetLastWriteTimeUtc(System.IO.Path.Combine(Log.Dir, "settings.json")); } catch { return DateTime.MinValue; } }
        bool DetailsChanged(Config latest)
        {
            return latest.Values != values || latest.On("dock") != config.On("dock") ||
                latest.Wanted("batteries") != config.Wanted("batteries") || latest.On("tray") != config.On("tray") || latest.On("hot") != config.On("hot");
        }
        void Save(Action<Config> set)
        {
            bool pendingSize = later.IsEnabled, refresh = false; later.Stop();
            try
            {
                config = Config.Edit(c =>
                {
                    // Another process may have changed a cached control since the last 200 ms poll.
                    refresh = DetailsChanged(c);
                    if (pendingSize) Size(c);
                    set(c);
                });
                written = Stamp(); asked = DateTime.Now; signal();
            }
            catch (Exception e)
            {
                Log.Error("settings", e); MessageBox.Show(this, "Не получилось сохранить настройки: " + Log.Message(e), Name_);
                config = Config.Load(); refresh = true;
            }
            values = config.Values; last = null;
            if (refresh) Dress(); else Sync();
        }
        static readonly string stateFile = System.IO.Path.Combine(Log.Dir, "state.txt");
        // State and tray files are replaced atomically. Never wait for a writer on the UI thread.
        static bool ReadIfChanged(string file, ref DateTime writtenAt, ref string text)
        {
            string previous = text;
            try
            {
                DateTime at = File.GetLastWriteTimeUtc(file);
                if (at == writtenAt) return false;
                if (at == DateTime.FromFileTimeUtc(0)) text = null;
                else
                {
                    using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var reader = new StreamReader(s, Encoding.UTF8)) text = reader.ReadToEnd();
                }
                writtenAt = at;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return previous != text;
        }
        internal void Sync(string fake = null)
        {
            if (fake == null && shown == UpdatesTab) PollUpdates(false);
            DateTime at = Stamp();
            if (at != written && !later.IsEnabled && Mouse.LeftButton == MouseButtonState.Released)
            {
                written = at; var latest = Config.Load(); bool refresh = DetailsChanged(latest);
                config = latest; last = null;
                if (refresh) { values = config.Values; Dress(); return; }
            }
            if (paintedTheme != config.Colours || Theme.Wants(config.Colours) != Theme.Light) { Dress(); return; }
            bool auto = shown == 7 && Startup.Auto, cursors = shown == 5 && MacCursors.Ours;
            if (fake == null && shown == 1 && config.Wanted("batteries") && Mouse.LeftButton == MouseButtonState.Released
                && ReadIfChanged(DevicePower.ListFile, ref powerWritten, ref powerText)) RefreshExtra();
            if (fake == null) ReadIfChanged(stateFile, ref stateWritten, ref stateText);
            string s = fake ?? stateText ?? "", key = s + (auto ? "a" : "") + (cursors ? "c" : "") + ((DateTime.Now - asked).TotalSeconds < 2 ? "q" : ""); if (key == last) return; last = key;
            state = s.Split('\n').Select(x => x.Trim().Split(new[] { ' ' }, 2)).Where(x => x.Length == 2).GroupBy(x => x[0]).ToDictionary(x => x.Key, x => x.Last()[1]);
            bool fresh = (DateTime.Now - asked).TotalSeconds < 2; // the main process may not have started on it yet
            foreach (var r in sections[shown].Rows)
            {
                string now; state.TryGetValue(r.Id, out now); bool want = r.Id == "auto" ? auto : config.On(r.Id), can = r.Id == "auto" || config.Allowed(r.Id), other = r.Id == "cursors" && want && Startup.Installed && MacCursors.UserChose;
                bool failed = now != null && now.StartsWith("error"), busy = now == "busy";
                r.Knob.Show(want && !other); r.Knob.IsEnabled = can && !(busy && r.Id == "cursors");
                r.Note.Foreground = !can ? Theme.Text : failed ? Theme.ErrorText : Theme.SubText;
                r.Note.Text = !can && r.Id == "barOnWin" ? "Нужны верхняя полоса и Launchpad."
                    : !can && (r.Id == "gameIcons" || r.Id == "gameArt") ? "Включите игровую библиотеку."
                    : !can && r.Id == "winDock" ? "Нужны Dock и Launchpad."
                    : !can && r.Id == "captureWindow" ? "Включите снимки или запись монитора."
                    : !can ? (Config.Needs(r.Id)[0] == "bar" ? "Нужна " : "Нужен ") + string.Join(" или ", Config.Needs(r.Id).Select(Needed)) + "." : failed && !fresh ? "Не запустилось: " + now.Substring(5).Trim() : busy ? (want ? "Включается…" : "Выключается…")
                    : other ? "В Windows выбраны другие курсоры, они не тронуты." : !want ? r.Off : s.Length == 0 && r.Id != "auto" ? "Программа не запущена." : r.Id == "notes" && !config.On("bar") ? "Центр уведомлений открывают часы, для них нужна верхняя полоса." : "";
                r.Note.Visibility = r.Note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible; r.Again.Visibility = failed && can && !fresh ? Visibility.Visible : Visibility.Collapsed; r.View.Opacity = can ? 1 : 0.85;
            }
        }
        static string Needed(string id) { return id == "dock" ? "Dock" : id == "dockAll" ? "Dock на всех мониторах" : id == "bar" ? "верхняя полоса" : id == "wins" ? "«Все окна программы по щелчку»" : id == "start" ? "Launchpad" : id == "mission" ? "обзор «Все окна»" : "поиск"; }
    }

    // The macOS switch.
    class Switch : ToggleButton
    {
        readonly Border track = new Border { Width = 38, Height = 22, CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(0) };
        readonly Ellipse knob = new Ellipse { Width = 18, Height = 18, Fill = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(2, 0, 0, 0) }; readonly TranslateTransform at = new TranslateTransform();
        readonly SolidColorBrush back = new SolidColorBrush(((SolidColorBrush)Theme.SwitchOff).Color);
        readonly ScaleTransform squeeze = new ScaleTransform();
        public Switch()
        {
            knob.RenderTransformOrigin = new Point(0.5, 0.5);
            knob.RenderTransform = new TransformGroup { Children = { squeeze, at } };
            track.Background = back; track.Child = knob; Content = track; FocusVisualStyle = SettingsWindow.FocusRing(11); Template = new ControlTemplate(typeof(ToggleButton)) { VisualTree = new FrameworkElementFactory(typeof(ContentPresenter)) };
            Checked += delegate { Move(IsLoaded); }; Unchecked += delegate { Move(IsLoaded); }; IsEnabledChanged += delegate { track.Background = IsEnabled ? back : (Brush)Theme.SwitchOff; Opacity = IsEnabled ? 1 : 0.65; };
        }
        protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e)
        {
            base.OnIsPressedChanged(e);
            Motion.Press(squeeze, IsPressed, IsVisible && Motion.Enabled);
        }
        public void Show(bool on) { if (IsChecked != on) IsChecked = on; }
        void Move(bool slide)
        {
            slide = slide && IsVisible && Motion.Enabled;
            double from = at.X, x = IsChecked == true ? 16 : 0;
            var c = ((SolidColorBrush)(IsChecked == true ? Theme.Accent : Theme.SwitchOff)).Color;
            int ms = slide ? 65 + (int)(70 * Math.Abs(from - x) / 16) : 0;
            at.X = x;
            at.BeginAnimation(TranslateTransform.XProperty, ms > 0 ? Motion.Tween(from, x, ms) : null);
            Motion.Tint(back, c, ms);
        }
    }

    // "Turn the macOS look off": from the settings, the menus and the .cmd file.
    class OffWindow : Window
    {
        public OffWindow()
        {
            Theme.Set(Config.Load().Colours); Title = "Выключить MacShell"; SizeToContent = SizeToContent.WidthAndHeight; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen; Background = Theme.Duo(0xFF28282A, 0xFFF5F5F8); Foreground = Theme.Text; FontFamily = Theme.Font; FontSize = 13; UseLayoutRounding = true;
            SourceInitialized += delegate { int on = Theme.Light ? 0 : 1; Native.DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, 20, ref on, 4); };
            var p = new StackPanel { Margin = new Thickness(22, 18, 22, 18), Width = 340 };
            p.Children.Add(new MacText { Text = "Выключить MacShell?", FontSize = 15, FontWeight = FontWeights.SemiBold });
            p.Children.Add(new MacText { Text = "Вернутся панель задач и прежние курсоры, MacShell закроется. Чтобы снова запустить MacShell, откройте «Настройки MacShell» в Пуске.", TextWrapping = TextWrapping.Wrap, Foreground = Theme.SubText, Margin = new Thickness(0, 6, 0, 0) });
            if (Startup.Auto) p.Children.Add(new MacText { Text = "При следующем входе в Windows MacShell запустится снова.", TextWrapping = TextWrapping.Wrap, Foreground = Theme.SubText, Margin = new Thickness(0, 8, 0, 0) });
            var auto = new CheckBox { Content = "Больше не включать при входе", Foreground = Theme.Text, IsChecked = false, Margin = new Thickness(0, 12, 0, 0), Visibility = Startup.Auto ? Visibility.Visible : Visibility.Collapsed }; p.Children.Add(auto);
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
            var no = new Button { Content = "Отмена", IsCancel = true, Padding = new Thickness(14, 4, 14, 4), Margin = new Thickness(0, 0, 8, 0) }; var yes = new Button { Content = "Выключить", IsDefault = true, Padding = new Thickness(14, 4, 14, 4) }; row.Children.Add(no); row.Children.Add(yes); p.Children.Add(row);
            no.Click += delegate { Close(); };
            yes.Click += async delegate
            {
                IsEnabled = false; bool stop = auto.IsChecked == true; string bad = null;
                await Task.Run(delegate
                {
                    try { if (stop) Startup.Auto = false; } catch (Exception e) { Log.Error("off", e); bad = Log.Message(e); }
                    // Cursors that the user picked in Windows stay, so the switch goes off; otherwise the next start would replace them.
                    try { Program.Leave(); } catch (Exception e) { Log.Error("off", e); bad = Log.Message(e); }
                    try { if (Startup.Installed) WindowsModule.Restore(); } catch (Exception e) { Log.Error("off", e); bad = Log.Message(e); }
                    try { if (Startup.Installed && MacCursors.Restore()) Config.Edit(c => c.Set("cursors", false)); } catch (Exception e) { Log.Error("off", e); bad = Log.Message(e); }
                });
                if (bad != null) MessageBox.Show(this, "Не всё получилось вернуть: " + bad, Title);
                Application.Current.Shutdown();
            };
            Content = p;
        }
    }
}
