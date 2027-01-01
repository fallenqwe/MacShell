// The control centre: the panel of tiles under the two switches in the menu bar. It lives in a MenuBarModule.Flyout, which closes it.
// The panel opens at once with what was known last time; everything that can be slow is read on pool threads and fills in.
// When it is closed nothing is left: no timer, no subscription, no monitor handle.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Foundation;
using Windows.Media.Control;
using RepeatMode = Windows.Media.MediaPlaybackAutoRepeatMode;
using Windows.Networking.Connectivity;

namespace MacShell
{
    class ControlCentre
    {
        const double Inner = 328, Gap = 8, Pad = 10;
        const int ArmSeconds = 5;
        static readonly Tone Warn = Theme.Duo(0xFFFF9F0A, 0xFFFF9500), CoverBack = Theme.Duo(0x24FFFFFF, 0x1A000000);
        // What the last panel knew. The next one starts with it, so it does not open empty.
        static CcNet lastNet; static CcRadios lastRadios; static List<string> lastDevices; static CcMusic lastMusic;
        static readonly Dictionary<string, CcMonitor.State> lastMonitors = new Dictionary<string, CcMonitor.State>();
        // Slow work under way, and since when. UI thread only. A call that hangs keeps its place, so new panels do not pile up threads.
        static readonly Dictionary<string, int> busy = new Dictionary<string, int>();

        readonly CcSystem system; readonly Action close, resized;
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher; readonly DispatcherTimer timer;
        readonly StackPanel root = new StackPanel { Width = Inner, Margin = new Thickness(Pad) };
        readonly ScrollViewer scroll;
        StackPanel actions;
        double mainOffset;
        readonly Row net, wifi, bluetooth; Row armed; readonly Stopwatch armedFor = new Stopwatch();
        readonly List<Screen> screens = new List<Screen>(); FrameworkElement display, music;
        MacText song, artist; Border cover; MacText coverNote; MenuBarModule.FlatButton previous, play, next; MacText playGlyph; CcMusic nowPlaying;
        ModeButton shuffle, repeat;
        readonly SoundBox sound, mic;
        int tick; bool closed;

        public FrameworkElement View { get; private set; }

        // close: closes the flyout. resized: the panel wants another height.
        public ControlCentre(MenuBarModule.Audio audio, MenuBarModule.Audio microphone, double maxHeight, Action close, Action resized, CcSystem system = null)
        {
            sound = new SoundBox(audio, false, Leave, Resized); mic = new SoundBox(microphone, true, Leave, Resized); this.close = close; this.resized = resized; this.system = system ?? new CcSystem();
            net = new Row("\uE839", "Сеть"); wifi = new Row("\uE701", "Wi-Fi"); bluetooth = new Row("\uE702", "Bluetooth");
            Build();
            // Taller than the screen only at a large scale; then it scrolls.
            scroll = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false, MaxHeight = Math.Max(200, maxHeight) };
            scroll.Tag = new Action(Close); View = scroll;       // Tag is run by Flyout.Close

            if (lastNet != null) ShowNet(lastNet);
            if (lastRadios != null) ShowRadios(lastRadios);
            ShowMusic(lastMusic); sound.Start(); mic.Start();
            foreach (var s in screens) s.Monitor.Start();
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) }; timer.Tick += delegate { Tick(); }; timer.Start();
            Refresh();
        }

        void Close()
        {
            if (closed) return; closed = true;
            timer.Stop(); sound.Stop(); mic.Stop();
            foreach (var s in screens) s.Monitor.Close();
        }

        // ---------------------------------------------------------------- reading

        void Tick()
        {
            tick++; if (armed != null && armedFor.Elapsed.TotalSeconds > ArmSeconds) Disarm();
            foreach (var s in screens) s.Monitor.CheckTime();
            Refresh();
        }
        void Refresh()
        {
            Run("music", 3000, () => system.Music(nowPlaying), ShowMusic, () => ShowMusic(null));
            if (tick % 3 == 0) Run("net", 3000, system.Network, ShowNet, () => ShowNet(new CcNet { Text = "Не отвечает" }));
            if (tick % 3 == 0) ReadRadios(); if (tick % 2 == 0) { quiet.Read(); night.Read(); }
        }
        void ReadRadios()
        {
            int change = wifi.Changes + bluetooth.Changes;       // a read that began before a switch shows the old state
            Run("radios", 3000, system.Radios, r => { if (change == wifi.Changes + bluetooth.Changes) ShowRadios(r, true); },
                () => { foreach (var x in new[] { wifi, bluetooth }) if (!x.Busy && x.On == null) x.Sub("Не отвечает"); });
        }

        // Runs work on a pool thread and done on this one. Late results are dropped.
        async void Run<T>(string what, int ms, Func<T> work, Action<T> done, Action failed)
        {
            try
            {
                int since; if (busy.TryGetValue(what, out since)) { if (unchecked(Environment.TickCount - since) > ms || what.StartsWith("set ")) failed(); return; }
                busy[what] = Environment.TickCount; var t = Task.Run(work);
                var ended = t.ContinueWith(delegate { ui.BeginInvoke(new Action(delegate { busy.Remove(what); })); });
                using (var stop = new CancellationTokenSource())
                {
                    bool late = await Task.WhenAny(t, Task.Delay(ms, stop.Token)) != t; stop.Cancel();
                    if (t.IsFaulted) Log.Write("control centre, " + what + ": " + t.Exception.GetBaseException().GetType().Name); else if (late) Log.Write("control centre, " + what + ": no answer");
                    // A panel can be created without a DispatcherSynchronizationContext.
                    // Do not inspect the view or update its controls from a pool thread.
                    void Finish()
                    {
                        if (closed) return;
                        if (late || t.Status != TaskStatus.RanToCompletion) failed(); else done(t.Result);
                    }
                    if (ui.CheckAccess()) Finish();
                    else await ui.InvokeAsync(Finish);
                }
            }
            catch (Exception e) { Log.Error("control centre " + what, e); }
        }

        // ---------------------------------------------------------------- network and radios

        void ShowNet(CcNet n)
        {
            lastNet = n; net.Glyph(n.Kind == "wifi" ? "\uE701" : n.Kind == "ethernet" ? "\uE839" : "\uF384"); net.On = n.Kind == "wifi" || n.Kind == "ethernet";
            net.Sub(n.Text); if (lastRadios != null) ShowWifi(lastRadios.Wifi); Resized();
        }
        void ShowWifi(bool? on) { wifi.Set(on, on != true ? null : lastNet == null || lastNet.Wifi == null ? "Не подключён" : lastNet.Wifi); }
        void ShowRadios(CcRadios r, bool fresh = false)
        {
            lastRadios = r; if (armed != null && (armed == wifi ? r.Wifi : r.Bluetooth) != true) Disarm(); // switched off by someone else
            ShowWifi(r.Wifi);
            bluetooth.Set(r.Bluetooth, r.Bluetooth != true ? null : lastDevices == null || lastDevices.Count == 0 ? "Включён" : string.Join(", ", lastDevices));
            Resized();
            if (r.Bluetooth != true) { lastDevices = null; return; }
            if (fresh) Run("devices", 5000, system.BluetoothDevices, d => { if (bluetooth.On != true) return; lastDevices = d; bluetooth.Set(true, d.Count == 0 ? "Включён" : string.Join(", ", d)); Resized(); }, delegate { });
        }

        // Switching off takes a second click: it can cut the connection or the headphones, and the mouse may be a Bluetooth one.
        void Press(Row r, bool isWifi)
        {
            if (r.Busy) return;
            if (r.On == null) { Leave(isWifi ? "ms-settings:network-wifi" : "ms-settings:bluetooth"); return; } // state unknown
            if (r.On == true && armed != r)
            {
                Disarm(); armed = r; armedFor.Restart();
                bool cuts = isWifi ? lastNet != null && lastNet.Kind == "wifi" : lastDevices != null && lastDevices.Count > 0;
                r.Arm(!cuts ? "Нажмите ещё раз" : isWifi ? "Интернет пропадёт" : (lastDevices.Count == 1 ? "Отключится " : "Отключатся ") + string.Join(", ", lastDevices)); Resized(); return;
            }
            if (armed == r && armedFor.ElapsedMilliseconds < System.Windows.Forms.SystemInformation.DoubleClickTime) return; // a double click is one click
            bool on = r.On != true; Disarm(); r.Begin(on); Resized();
            Run(isWifi ? "set wifi" : "set bluetooth", 10000, () => system.SetRadio(isWifi, on), error => { r.End(error); ReadRadios(); Resized(); }, () => { r.End("Не отвечает"); ReadRadios(); Resized(); });
        }
        void Disarm() { if (armed == null) return; var r = armed; armed = null; armedFor.Reset(); r.Disarm(); if (lastRadios != null) ShowRadios(lastRadios); Resized(); }

        // ---------------------------------------------------------------- building

        void Build()
        {
            var top = new Grid(); top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) }); top.ColumnDefinitions.Add(new ColumnDefinition());
            net.Click(MenuBarModule.OpenNetwork); wifi.Click(() => Press(wifi, true)); bluetooth.Click(() => Press(bluetooth, false));
            var links = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { net.Button, wifi.Button, bluetooth.Button } };
            top.Children.Add(Box(links, new Thickness(4)));
            var right = new Grid(); right.RowDefinitions.Add(new RowDefinition()); right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(Gap) }); right.RowDefinitions.Add(new RowDefinition());
            quiet = new Mode(this, "quiet", "\uE708", "Не беспокоить", "ms-settings:notifications", system.Quiet, system.SetQuiet); night = new Mode(this, "night", "\uF08C", "Ночной свет", "ms-settings:nightlight", system.Night, system.SetNight);
            Grid.SetRow(night.Tile, 2); right.Children.Add(quiet.Tile); right.Children.Add(night.Tile); Grid.SetColumn(right, 2); top.Children.Add(right);
            root.Children.Add(top);
            var own = new Grid(); own.ColumnDefinitions.Add(new ColumnDefinition()); own.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Gap) }); own.ColumnDefinitions.Add(new ColumnDefinition());
            var stage = Toggle("\uE737", "Stage Manager", () => Features.Config.On("stage"), c => c.Set("stage", !c.On("stage"))); var dark = Toggle("\uE793", "Тёмный режим", () => !Theme.Light, c => c.Colours = Theme.Light ? "dark" : "light");
            Grid.SetColumn(dark, 2); own.Children.Add(stage); own.Children.Add(dark); Under(own);

            Under(ActionGroup(
                KeyRow("\uE703", "Беспроводной дисплей", 'K'),
                KeyRow("\uEBC6", "Проецирование", 'P'),
                ActionRow("\uE712", "Другие действия", null, () => SwitchPage(true))));

            var list = new StackPanel(); list.Children.Add(Caption("Яркость"));
            var monitors = system.Monitors();
            for (int i = 0; i < monitors.Count; i++)
            {
                var s = new Screen(monitors[i], i + 1); screens.Add(s); list.Children.Add(s.View); CcMonitor.State known;
                if (lastMonitors.TryGetValue(s.Monitor.Device, out known)) s.Known = known;
                s.Monitor.Changed = delegate { ui.BeginInvoke(new Action(delegate { if (!closed) { ShowScreens(); Resized(); } })); };
            }
            display = Box(list, new Thickness(12, 9, 12, 12)); Under(display); ShowScreens();

            foreach (var s in new[] { sound, mic }) Under(Box(s.View, new Thickness(12, 9, 12, 12)));

            music = Music(); Under(music);

            var small = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(-Gap / 2, 0, -Gap / 2, 0) };
            small.Children.Add(Small(MenuBarModule.Glyph("\uE722", 18), "Снимок\nэкрана", () => system.Open("ms-screenclip:")));
            small.Children.Add(Small(MenuBarModule.Glyph("\uE72E", 18), "Блокировка", system.Lock));
            small.Children.Add(Small(MenuBarModule.Glyph("\uE8EF", 18), "Калькулятор", () => system.Open("calculator:")));
            small.Children.Add(Small(Squares(), "Панель\nWindows", () => system.Shortcut('A', false)));
            Under(small);
        }
        void Under(FrameworkElement e) { var m = e.Margin; e.Margin = new Thickness(m.Left, Gap, m.Right, m.Bottom); root.Children.Add(e); }
        static Border Box(UIElement child, Thickness pad) { return new Border { Child = child, Padding = pad, Background = Theme.Card, BorderBrush = Theme.CardStroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Theme.CardRadius) }; }
        static MacText Caption(string s) { var t = MenuBarModule.Label(s, 12.5, FontWeights.SemiBold); t.VerticalAlignment = VerticalAlignment.Top; t.Margin = new Thickness(0, 0, 0, 7); return t; }
        static MenuBarModule.FlatButton TileButton(UIElement content, Thickness pad, string name, Action run)
        {
            var b = new MenuBarModule.FlatButton(content, pad, Theme.CardRadius) { NormalBrush = Theme.Card, HoverBrush = Theme.CardHover, Outline = Theme.CardStroke };
            AutomationProperties.SetName(b, name); b.Click += delegate { run(); }; return b;
        }
        // Do Not Disturb of Windows, switched right here. Where that does not work, the tile opens the settings page as before.
        // A switch of Windows itself: "Do Not Disturb", the night light. A click switches it at once; if Windows does not say how it stands, the click opens its settings.
        class Mode
        {
            static readonly Dictionary<string, bool?> last = new Dictionary<string, bool?>();
            readonly ControlCentre o; readonly string id, name, page; readonly Func<bool?> get; readonly Func<bool, bool?> set; readonly Border face; readonly MacText sub; public readonly MenuBarModule.FlatButton Tile;
            bool? on; int changes, failedAt = Environment.TickCount - 100000; bool busy;
            public Mode(ControlCentre o, string id, string glyph, string name, string page, Func<bool?> get, Func<bool, bool?> set)
            {
                this.o = o; this.id = id; this.name = name; this.page = page; this.get = get; this.set = set;
                var g = new DockPanel { VerticalAlignment = VerticalAlignment.Center, LastChildFill = true }; face = Circle(glyph, Theme.Inactive); DockPanel.SetDock(face, Dock.Left); g.Children.Add(face);
                sub = MenuBarModule.Label("…", 11); sub.Foreground = Theme.SubText; g.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { MenuBarModule.Label(name, 12.5, FontWeights.SemiBold), sub } });
                Tile = TileButton(g, new Thickness(10, 6, 6, 6), name, Press); bool? was; if (last.TryGetValue(id, out was) && was != null) Show(was);
            }
            void Show(bool? now)
            {
                on = now; last[id] = now; face.Background = on == true ? Theme.Accent : Theme.Inactive; ((MacText)face.Child).Foreground = on == true ? Theme.OnAccent : (Brush)Theme.Text;
                sub.Foreground = Theme.SubText; sub.Text = on == null ? "Параметры" : on.Value ? "Включено" : "Выключено"; AutomationProperties.SetName(Tile, name + (on == null ? ": открыть параметры Windows" : on.Value ? ": выключить" : ": включить"));
            }
            public void Read() { if (busy || unchecked(Environment.TickCount - failedAt) < 4000) return; int c = changes; o.Run(id, 3000, get, now => { if (c == changes) Show(now); }, () => { if (c == changes) Show(null); }); }
            void Press()
            {
                if (busy) return; if (on == null) { o.Leave(page); return; }
                bool want = !on.Value; changes++; busy = true; Show(want); last.Remove(id); // another panel asks Windows again
                Action<bool?> end = now => { busy = false; changes++; Show(now); if (now != want) { sub.Text = "Не удалось"; sub.Foreground = Theme.ErrorText; failedAt = Environment.TickCount; } };
                o.Run("set " + id, 6000, () => set(want), end, () => end(!want));
            }
        }
        Mode quiet, night;
        // Switches a function of ours. The change can make this very panel anew, so it is closed first.
        FrameworkElement Toggle(string glyph, string name, Func<bool> on, Action<Config> change)
        {
            var g = new DockPanel { VerticalAlignment = VerticalAlignment.Center, LastChildFill = true }; bool now = on(); var c = Circle(glyph, now ? Theme.Accent : Theme.Inactive); if (now) ((MacText)c.Child).Foreground = Theme.OnAccent; DockPanel.SetDock(c, Dock.Left); g.Children.Add(c);
            var sub = MenuBarModule.Label(now ? "Включён" : "Выключен", 11); sub.Foreground = Theme.SubText; g.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { MenuBarModule.Label(name, 12.5, FontWeights.SemiBold), sub } });
            return TileButton(g, new Thickness(10, 8, 6, 8), name + (now ? ": выключить" : ": включить"), () => { close(); ui.BeginInvoke(new Action(() => Features.Change(change)), DispatcherPriority.Background); });
        }
        FrameworkElement Small(FrameworkElement icon, string name, Action run)
        {
            icon.HorizontalAlignment = HorizontalAlignment.Center; icon.Height = 22; var t = MenuBarModule.Label(name, 11); t.TextAlignment = TextAlignment.Center;
            var g = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { icon, new Border { Height = 29, Margin = new Thickness(0, 5, 0, 0), Child = t } } };
            // The panel is off the screen before the action starts, so a screenshot does not show it.
            var b = TileButton(g, new Thickness(2, 9, 2, 6), name.Replace('\n', ' '), () => AfterClose(run)); b.Margin = new Thickness(Gap / 2, 0, Gap / 2, 0); return b;
        }
        void AfterClose(Action run)
        {
            if (closed) return;
            close();
            ui.BeginInvoke(run, DispatcherPriority.Background);
        }
        static Border ActionGroup(params FrameworkElement[] items)
        {
            var stack = new StackPanel();
            foreach (var item in items) stack.Children.Add(item);
            return Box(stack, new Thickness(4));
        }
        static MenuBarModule.FlatButton ActionRow(string icon, string name, string hint, Action run)
        {
            var row = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var glyph = MenuBarModule.Glyph(icon, 16); glyph.Foreground = Theme.AccentText;
            glyph.Width = 23; glyph.TextAlignment = TextAlignment.Center; glyph.Margin = new Thickness(0, 0, 8, 0);
            DockPanel.SetDock(glyph, Dock.Left); row.Children.Add(glyph);
            var end = hint == null ? MenuBarModule.Glyph("\uE76C", 11) : MenuBarModule.Label(hint, 11.5);
            end.Foreground = Theme.SubText; end.Margin = new Thickness(5, 0, 0, 0);
            DockPanel.SetDock(end, Dock.Right); row.Children.Add(end);
            row.Children.Add(MenuBarModule.Label(name, 12.5, FontWeights.SemiBold));
            var b = new MenuBarModule.FlatButton(row, new Thickness(6, 5, 10, 5), Theme.ControlRadius) { MinHeight = 34 };
            AutomationProperties.SetName(b, name);
            if (hint != null) AutomationProperties.SetHelpText(b, hint);
            b.Click += delegate { run(); };
            return b;
        }
        FrameworkElement KeyRow(string glyph, string name, char key, bool control = false)
        {
            return ActionRow(glyph, name, (control ? "Win+Ctrl+" : "Win+") + key, () => AfterClose(() => system.Shortcut(key, control)));
        }
        FrameworkElement SettingsRow(string glyph, string name, string page)
        {
            var button = ActionRow(glyph, name, null, () => AfterClose(() => system.Open(page)));
            button.ToolTip = "Открыть в параметрах Windows";
            AutomationProperties.SetHelpText(button, (string)button.ToolTip);
            return button;
        }
        // Create the secondary page only on request. Reusing the same flyout keeps it on the chosen screen.
        StackPanel MoreActions()
        {
            var page = new StackPanel { Width = Inner, Margin = new Thickness(Pad) };
            var title = MenuBarModule.Label("Другие действия", 15, FontWeights.SemiBold);
            var back = new MenuBarModule.FlatButton(MenuBarModule.Glyph("\uE72B", 16), new Thickness(9, 6, 9, 6), Theme.ControlRadius)
                { Margin = new Thickness(0, 0, 6, 0), ToolTip = "Назад" };
            AutomationProperties.SetName(back, "Назад");
            back.Click += delegate { SwitchPage(false); };
            page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Children = { back, title } });
            void Group(string label, params FrameworkElement[] items)
            {
                var caption = Caption(label); caption.Margin = new Thickness(6, 12, 0, 6); caption.Foreground = Theme.SubText;
                page.Children.Add(caption); page.Children.Add(ActionGroup(items));
            }
            Group("Звук и доступность",
                KeyRow("\uE767", "Микшер громкости", 'V', true),
                KeyRow("\uE7F0", "Живые субтитры", 'L', true),
                KeyRow("\uE776", "Специальные возможности", 'U'));
            Group("Сеть и устройства",
                SettingsRow("\uE702", "Устройства Bluetooth", "ms-settings:bluetooth"),
                SettingsRow("\uE705", "VPN", "ms-settings:network-vpn"),
                SettingsRow("\uE709", "Режим в самолёте", "ms-settings:network-airplanemode"),
                SettingsRow("\uEC44", "Мобильный хот-спот", "ms-settings:network-mobilehotspot"),
                SettingsRow("\uE72D", "Обмен с устройствами поблизости", "ms-settings:crossdevice"),
                SettingsRow("\uE8CC", "Мобильные устройства", "ms-settings:mobile-devices"));
            Group("Система",
                SettingsRow("\uE7F4", "Параметры дисплея", "ms-settings:display"),
                SettingsRow("\uEBC6", "Проецирование на этот компьютер", "ms-settings:project"),
                SettingsRow("\uF432", "Питание и энергосбережение", "ms-settings:powersleep"),
                SettingsRow("\uE713", "Параметры Windows", "ms-settings:"));
            return page;
        }
        void SwitchPage(bool more)
        {
            if (closed) return;
            if (more)
            {
                Disarm();
                mainOffset = scroll.VerticalOffset;
                if (actions == null) actions = MoreActions();
            }
            scroll.Content = more ? actions : root;
            scroll.ScrollToVerticalOffset(more ? 0 : mainOffset);
            Resized();
        }
        static Border Circle(string glyph, Brush back)
        {
            var t = MenuBarModule.Glyph(glyph, 14); t.HorizontalAlignment = HorizontalAlignment.Center;
            return new Border { Width = 28, Height = 28, CornerRadius = new CornerRadius(14), Background = back, Child = t, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        }
        static FrameworkElement Squares()
        {
            var g = new GeometryGroup(); foreach (double x in new[] { 0, 9.5 }) foreach (double y in new[] { 0, 9.5 }) g.Children.Add(new RectangleGeometry(new System.Windows.Rect(x, y, 8, 8), 1.5, 1.5)); g.Freeze();
            return new Viewbox { Child = new System.Windows.Shapes.Path { Data = g, Fill = Theme.Text }, Stretch = Stretch.None };
        }
        void Leave(string page) { close(); system.Open(page); }
        void Resized() { if (!closed && View != null) resized(); }

        // ---------------------------------------------------------------- brightness

        class Screen
        {
            public readonly CcMonitor Monitor; public readonly StackPanel View = new StackPanel(); public readonly MacText Name; public readonly MenuBarModule.VolumeSlider Slider; public CcMonitor.State Known; public readonly int Number;
            public Screen(CcMonitor m, int number)
            {
                Monitor = m; Number = number; Name = MenuBarModule.Label("", Theme.CaptionSize); Name.Foreground = Theme.SubText; Name.Margin = new Thickness(0, 0, 0, 4); Name.TextTrimming = TextTrimming.CharacterEllipsis; Name.TipWhenTrimmed = true;
                Slider = new MenuBarModule.VolumeSlider { Height = 22, Glyph = "\uE706" }; Slider.Changed += m.Set;
                View.Children.Add(Name); View.Children.Add(Slider);
            }
        }
        void ShowScreens()
        {
            foreach (var s in screens)
            {
                var now = s.Monitor.Now; bool fresh = now != null && s.Known != now;
                if (fresh) { s.Known = now; lastMonitors[s.Monitor.Device] = now; }
                s.View.Visibility = s.Monitor.Failed ? Visibility.Collapsed : Visibility.Visible; s.Slider.IsEnabled = now != null;
                if (s.Known != null && (fresh || now == null)) s.Slider.Show(s.Known.Level, false);
            }
            bool first = true;
            foreach (var s in screens)
            {
                if (s.Monitor.Failed) continue;
                string n = s.Known == null ? null : s.Known.Name; if (n == null) n = screens.Count == 1 ? "Монитор" : "Монитор " + s.Number;
                else
                {
                    var twins = screens.Where(x => x != s && x.Known != null && x.Known.Name == n).ToList(); // two monitors of one model
                    if (twins.Count > 0) n += twins.All(x => x.Monitor.Size != s.Monitor.Size) ? ", " + s.Monitor.Size : " (" + s.Number + ")";
                }
                s.Name.Text = n; AutomationProperties.SetName(s.Slider, "Яркость, " + n); s.View.Margin = new Thickness(0, first ? 0 : 10, 0, 0); first = false;
            }
            display.Visibility = first ? Visibility.Collapsed : Visibility.Visible;
        }

        // ---------------------------------------------------------------- music

        FrameworkElement Music()
        {
            coverNote = MenuBarModule.Glyph("\uE8D6", 18); coverNote.HorizontalAlignment = HorizontalAlignment.Center; coverNote.Foreground = Theme.SubText;
            cover = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(Theme.ControlRadius), Child = coverNote, Background = CoverBack, Margin = new Thickness(0, 0, 10, 0) };
            song = MenuBarModule.Label("", 12.5, FontWeights.SemiBold); song.TextTrimming = TextTrimming.CharacterEllipsis;
            artist = MenuBarModule.Label("", Theme.CaptionSize); artist.Foreground = Theme.SubText; artist.TextTrimming = TextTrimming.CharacterEllipsis; song.TipWhenTrimmed = artist.TipWhenTrimmed = true;
            playGlyph = MenuBarModule.Glyph("\uF8AE", 17);
            previous = Control(MenuBarModule.Glyph("\uF8AC", 15), "Предыдущая", -1); play = Control(playGlyph, "Пауза", 0); next = Control(MenuBarModule.Glyph("\uF8AD", 15), "Следующая", 1);
            var d = new DockPanel(); DockPanel.SetDock(cover, Dock.Left); d.Children.Add(cover);
            shuffle = new ModeButton(true, 26, MusicMode); repeat = new ModeButton(false, 26, MusicMode);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, -4, 0), Children = { shuffle.View, previous, play, next, repeat.View } };
            DockPanel.SetDock(buttons, Dock.Right); d.Children.Add(buttons);
            d.Children.Add(new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { song, artist } });
            return Box(d, new Thickness(10));
        }
        MenuBarModule.FlatButton Control(MacText glyph, string name, int step)
        {
            glyph.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new MenuBarModule.FlatButton(glyph, new Thickness(0), Theme.ControlRadius) { Width = 32, Height = 32 }; AutomationProperties.SetName(b, name);
            b.Click += delegate
            {
                var m = nowPlaying; if (m == null) return;
                if (step == 0) { m.Playing = !m.Playing; PaintPlay(m); } // shown at once; the next read corrects it
                Run("player", 3000, () => { system.Player(m, step); return 0; }, x => Run("music", 3000, () => system.Music(nowPlaying), ShowMusic, delegate { }), delegate { });
            };
            return b;
        }
        void MusicMode(bool random)
        {
            var m = nowPlaying;
            if (m == null || !m.Supports(random)) return;
            Run("player", 3000, () => m.Toggle(random), ok =>
                Run("music", 3000, () => system.Music(nowPlaying), ShowMusic, delegate { }), delegate { });
        }
        void PaintPlay(CcMusic m) { playGlyph.Text = m.Playing ? "\uF8AE" : "\uF5B0"; AutomationProperties.SetName(play, m.Playing ? "Пауза" : "Играть"); }
        void ShowMusic(CcMusic m)
        {
            if (m == null && music.Visibility == Visibility.Collapsed) return;
            bool cut = (m == null) != (nowPlaying == null); nowPlaying = lastMusic = m;
            music.Visibility = m == null ? Visibility.Collapsed : Visibility.Visible;
            if (m != null)
            {
                song.Text = m.Title; artist.Text = m.Artist; artist.Visibility = m.Artist == "" ? Visibility.Collapsed : Visibility.Visible;
                previous.IsEnabled = m.CanPrevious; play.IsEnabled = m.CanPlay; next.IsEnabled = m.CanNext; PaintPlay(m);
                shuffle.Show(m); repeat.Show(m);
                // Built here: a bitmap made on a pool thread would leave a dispatcher and its hidden window there.
                if (m.Image == null && m.Pixels != null) { var b = BitmapSource.Create(m.Width, m.Height, 96, 96, PixelFormats.Bgr32, null, m.Pixels, m.Width * 4); b.Freeze(); var i = new ImageBrush(b) { Stretch = Stretch.UniformToFill }; i.Freeze(); m.Image = i; m.Pixels = null; }
                cover.Background = m.Image ?? (Brush)CoverBack; coverNote.Visibility = m.Image == null ? Visibility.Visible : Visibility.Hidden;
            }
            if (cut) Resized();
        }

        // ---------------------------------------------------------------- one line of the connections tile

        class Row
        {
            public readonly MenuBarModule.FlatButton Button; readonly Border circle; readonly MacText title, sub; readonly string name;
            public bool Busy; public int Changes; string text = "…", error; bool armed; bool? on; int errorAt;
            public bool? On { get { return on; } set { on = value; Paint(); } }

            public Row(string glyph, string name)
            {
                this.name = name; circle = Circle(glyph, Theme.Inactive); DockPanel.SetDock(circle, Dock.Left); title = MenuBarModule.Label(name, 12.5, FontWeights.SemiBold);
                sub = MenuBarModule.Label("", 11); sub.Foreground = Theme.SubText; sub.TextWrapping = TextWrapping.Wrap; sub.TextTrimming = TextTrimming.CharacterEllipsis; sub.LineHeight = 14; sub.MaxHeight = 28; sub.TipWhenTrimmed = true;
                var d = new DockPanel { Children = { circle, new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, sub } } } };
                Button = new MenuBarModule.FlatButton(d, new Thickness(6, 4, 4, 4), Theme.ControlRadius) { MinHeight = 40 }; Paint();
            }
            public void Click(Action a) { Button.Click += delegate { a(); }; }
            public void Glyph(string g) { ((MacText)circle.Child).Text = g; }
            public void Sub(string s) { text = s; Paint(); }
            // state: null when there is no such device. more: what to say when it is on.
            public void Set(bool? state, string more)
            {
                if (Busy) return; Button.Visibility = state == null ? Visibility.Collapsed : Visibility.Visible;
                on = state; if (armed) return; text = state == true ? more : "Выключен"; Paint();
            }
            public void Arm(string warning) { armed = true; error = null; text = warning; Paint(); }
            public void Disarm() { armed = false; text = "Включён"; Paint(); }
            public void Begin(bool target) { Busy = true; Changes++; error = null; text = target ? "Включается…" : "Выключается…"; on = target; Paint(); }
            public void End(string problem) { Busy = false; Changes++; error = problem; errorAt = Environment.TickCount; Paint(); }
            void Paint()
            {
                if (error != null && unchecked(Environment.TickCount - errorAt) > 6000) error = null;
                circle.Background = armed ? Warn : on == true ? Theme.Accent : Theme.Inactive; ((MacText)circle.Child).Foreground = armed ? Theme.Text.Light : on == true ? Theme.OnAccent : (Brush)Theme.Text; title.Text = armed ? "Выключить?" : name; sub.Text = error ?? text; sub.Foreground = error == null ? Theme.SubText : Theme.ErrorText;
                AutomationProperties.SetName(Button, title.Text + (armed ? " " + name + "." : ":") + " " + sub.Text);
            }
        }
    }

    // ---------------------------------------------------------------- data

    class CcNet { public string Kind = "none", Text = "Не подключено", Wifi; }           // Wifi: the network this PC is connected to
    class CcRadios { public bool? Wifi, Bluetooth; }                                     // null: this PC has none
    // Both surfaces control the selected app's Windows media session. Never
    // send global media keys: a different player can be active in the meantime.
    sealed class ModeButton
    {
        readonly bool shuffle;
        readonly MacText icon;
        public readonly MenuBarModule.FlatButton View;
        public ModeButton(bool shuffle, double size, Action<bool> click)
        {
            this.shuffle = shuffle;
            icon = MenuBarModule.Glyph(shuffle ? "\uE8B1" : "\uE8EE", 14);
            icon.HorizontalAlignment = HorizontalAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            View = new MenuBarModule.FlatButton(icon, new Thickness(0), size / 2) {
                Width = size, Height = 32, VerticalAlignment = VerticalAlignment.Center };
            ToolTipService.SetShowOnDisabled(View, true);
            View.Click += delegate { if (View.IsEnabled) click(shuffle); };
        }
        public void Show(CcMusic music)
        {
            bool allowed = music != null && music.Supports(shuffle);
            bool active = music != null && (shuffle ? music.Shuffle : music.Repeat != RepeatMode.None);
            bool one = !shuffle && music?.Repeat == RepeatMode.Track;
            if (!shuffle) icon.Text = one ? "\uE8ED" : "\uE8EE";
            icon.Foreground = active ? Theme.AccentText : Theme.Text;
            View.IsEnabled = allowed;
            string name = shuffle ? "Случайный порядок" : "Повтор";
            string state = !active ? "выкл." : shuffle ? "вкл." : one ? "один трек" : "все треки";
            AutomationProperties.SetName(View, name + " · " + (allowed ? state : "недоступно"));
            View.ToolTip = !allowed ? name + (music == null ? " · выберите трек" : " · плеер не поддерживает команду") :
                shuffle ? active ? "Выключить случайный порядок" : "Включить случайный порядок" :
                one ? "Выключить повтор" : active ? "Повторять один трек" : "Повторять все треки";
        }
    }
    class CcMusic
    {
        public string Title = "", Artist = "", App = ""; public bool Playing, CanPlay, CanPrevious, CanNext;
        public byte[] Pixels; public int Width, Height, Reads; public ImageBrush Image; public object Session;
        public bool Shuffle, CanShuffle, CanRepeat;
        public RepeatMode Repeat;
        public bool Supports(bool shuffle) { return shuffle ? CanShuffle : CanRepeat; }
        public static RepeatMode Next(RepeatMode mode)
        {
            return mode == RepeatMode.None ? RepeatMode.List : mode == RepeatMode.List ? RepeatMode.Track : RepeatMode.None;
        }
        public bool Toggle(bool shuffle)
        {
            var session = Session as GlobalSystemMediaTransportControlsSession;
            if (session == null || !Supports(shuffle)) return false;
            // Read again at execution time. Another window may have changed the mode.
            var info = session.GetPlaybackInfo();
            if (shuffle) return info.Controls.IsShuffleEnabled &&
                CcSystem.Wait(session.TryChangeShuffleActiveAsync(!(info.IsShuffleActive ?? Shuffle)));
            return info.Controls.IsRepeatEnabled &&
                CcSystem.Wait(session.TryChangeAutoRepeatModeAsync(Next(info.AutoRepeatMode ?? Repeat)));
        }
    }

    // Brightness of one monitor. All calls to the monitor go one after another on a pool thread, because each takes 50 ms and more.
    class CcMonitor
    {
        public class State { public string Name; public double Level; }
        const int Limit = 3000, Pause = 100;                    // ms: waiting for an answer; between two writes
        // One user of a monitor at a time. A monitor that hangs keeps its place, and later panels give up after Limit.
        static readonly Dictionary<string, SemaphoreSlim> gates = new Dictionary<string, SemaphoreSlim>();
        public readonly string Device, Size; public Action Changed; public volatile State Now;
        volatile bool failed; readonly object gate = new object(); readonly Stopwatch age = new Stopwatch();
        bool running, opened, closed; double? target; string name;
        public CcMonitor(string device, string size) { Device = device; Size = size; }
        public bool Failed { get { return failed; } }

        public void Start() { age.Start(); Kick(); }
        public void CheckTime() { if (Now == null && !failed && age.ElapsedMilliseconds > Limit) Fail("no answer"); }
        public void Set(double level) { var n = Now; if (n == null) return; n.Level = level; lock (gate) target = level; Kick(); }
        public void Close() { lock (gate) closed = true; Changed = null; Kick(); }
        void Kick() { lock (gate) { if (running) return; running = true; } Task.Run(new Action(Work)); }
        void Fail(string why) { failed = true; Log.Write("control centre, brightness of " + Device + ": " + why); var c = Changed; if (c != null) c(); }

        void Work()
        {
            SemaphoreSlim turn; lock (gates) if (!gates.TryGetValue(Device, out turn)) gates[Device] = turn = new SemaphoreSlim(1);
            for (;;)
            {
                double? write = null; bool end = false;
                lock (gate)
                {
                    if (opened && target != null) { write = target; target = null; }    // the newest value; the ones between are skipped
                    else if (closed) end = true;
                    else if (opened || failed) { running = false; return; }
                }
                if (end)
                {
                    if (opened) { try { Release(); } catch (Exception e) { Log.Error("brightness", e); } turn.Release(); opened = false; }
                    return;                                      // running stays true: nothing can start again
                }
                if (write != null)
                {
                    var w = Stopwatch.StartNew();
                    try { if (!Write(write.Value)) Log.Write("control centre: brightness of " + Device + " was not accepted"); } catch (Exception e) { Log.Error("brightness", e); }
                    int rest = Pause - (int)w.ElapsedMilliseconds; if (rest > 0) Thread.Sleep(rest); continue;
                }
                if (!turn.Wait(Limit)) { failed = true; var c = Changed; if (c != null) c(); continue; } // logged by the panel that is stuck
                opened = true; double level = 0; bool ok = false;
                try { name = Open(); for (int i = 0; i < 3 && !(ok = Read(out level)); i++) Thread.Sleep(50); } catch (Exception e) { Log.Error("brightness", e); }
                if (ok) { Now = new State { Name = name, Level = Math.Max(0, Math.Min(1, level)) }; failed = false; var c = Changed; if (c != null) c(); } else Fail("not supported");
            }
        }

        // The hardware. Tests replace these four.
        protected virtual string Open()
        {
            foreach (var m in MonitorInfo.All())
            {
                uint n; if (m.Device != Device || !CcNative.GetNumberOfPhysicalMonitorsFromHMONITOR(m.Handle, out n) || n == 0) continue;
                var p = new CcNative.PHYSICAL_MONITOR[n]; if (CcNative.GetPhysicalMonitorsFromHMONITOR(m.Handle, n, p)) physical = p;
            }
            string s = CcNative.MonitorName(Device); return s == null || s.IndexOf("PnP", StringComparison.OrdinalIgnoreCase) >= 0 ? null : s;
        }
        protected virtual bool Read(out double level)
        {
            level = 0; if (physical == null) return false; uint a, b, c;
            for (int i = 0; i < physical.Length; i++) if (CcNative.GetMonitorBrightness(physical[i].Handle, out a, out b, out c) && c > a) { min = a; max = c; which = i; level = (b - (double)a) / (c - a); return true; }
            return false;
        }
        protected virtual bool Write(double level) { return CcNative.SetMonitorBrightness(physical[which].Handle, (uint)Math.Round(min + level * (max - (double)min))); }
        protected virtual void Release() { if (physical != null) CcNative.DestroyPhysicalMonitors((uint)physical.Length, physical); physical = null; }
        CcNative.PHYSICAL_MONITOR[] physical; int which; uint min, max;
    }

    // Everything the panel asks from Windows. Reads and switches are called on pool threads. Tests replace it.
    class CcSystem
    {
        public virtual bool? Quiet() { return MacShell.Quiet.On; }
        public virtual bool? SetQuiet(bool on) { MacShell.Quiet.Set(on); bool? now = MacShell.Quiet.On; for (int i = 0; i < 5 && now != on; i++) { Thread.Sleep(100); now = MacShell.Quiet.On; } Application.Current?.Dispatcher.BeginInvoke(new Action(NotesMark.Look)); return now; }
        public virtual bool? Night() { return MacShell.Night.On; }
        public virtual bool? SetNight(bool on) { return MacShell.Night.Set(on); }
        public virtual List<CcMonitor> Monitors() { return MonitorInfo.All().Select(m => new CcMonitor(m.Device, m.Bounds.Width + "×" + m.Bounds.Height)).ToList(); }

        // Ends in time even if Windows does not answer.
        internal static T Wait<T>(IAsyncOperation<T> op, int ms = 2500)
        {
            var t = op.AsTask(); if (t.Wait(ms)) return t.Result;
            t.ContinueWith(x => x.Exception, TaskContinuationOptions.OnlyOnFaulted); op.Cancel(); throw new TimeoutException("no answer");
        }

        public virtual CcNet Network()
        {
            var n = new CcNet { Kind = MenuBarModule.NetworkKind() };
            try { foreach (var p in NetworkInformation.GetConnectionProfiles()) if (p.IsWlanConnectionProfile && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None) { n.Wifi = p.ProfileName; break; } }
            catch (Exception e) { Log.Write("control centre, profiles: " + e.GetType().Name); }
            if (n.Kind == "none") return n;
            var i = NetworkInformation.GetInternetConnectionProfile(); bool online = i != null && i.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
            n.Text = (n.Kind == "wifi" ? "Wi-Fi" : "Ethernet") + (online ? "" : ", без интернета"); return n;
        }

        public virtual CcRadios Radios()
        {
            var r = new CcRadios();
            foreach (var x in Wait(Radio.GetRadiosAsync()))
            {
                bool on = x.State == RadioState.On;
                if (x.Kind == RadioKind.WiFi) r.Wifi = r.Wifi == true || on; else if (x.Kind == RadioKind.Bluetooth) r.Bluetooth = r.Bluetooth == true || on;
            }
            return r;
        }
        // Returns what went wrong, or null.
        public virtual string SetRadio(bool wifi, bool on)
        {
            if (Wait(Radio.RequestAccessAsync()) != RadioAccessStatus.Allowed) return "Запрещено в параметрах Windows";
            foreach (var x in Wait(Radio.GetRadiosAsync()).Where(x => x.Kind == (wifi ? RadioKind.WiFi : RadioKind.Bluetooth)))
                if (Wait(x.SetStateAsync(on ? RadioState.On : RadioState.Off), 7000) != RadioAccessStatus.Allowed) return "Windows не разрешила";
            return null;
        }
        // Names of the devices connected now, both kinds of Bluetooth.
        public virtual List<string> BluetoothDevices()
        {
            var l = new List<string>();
            foreach (string q in new[] { BluetoothDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected), BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(BluetoothConnectionStatus.Connected) })
                foreach (var d in Wait(DeviceInformation.FindAllAsync(q), 2000)) if (!string.IsNullOrWhiteSpace(d.Name) && !l.Contains(d.Name)) l.Add(d.Name);
            return l;
        }

        GlobalSystemMediaTransportControlsSessionManager media;
        // What plays now, else what is paused, else null. old: the previous answer, its cover is used again for the same song.
        public virtual CcMusic Music(CcMusic old)
        {
            if (media == null) media = Wait(GlobalSystemMediaTransportControlsSessionManager.RequestAsync());
            var s = media.GetSessions().FirstOrDefault(x => x.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) ?? media.GetCurrentSession(); return s == null ? null : Of(s, old);
        }
        internal static CcMusic Of(GlobalSystemMediaTransportControlsSession s, CcMusic old)
        {
            var i = s.GetPlaybackInfo(); var state = i.PlaybackStatus; bool playing = state == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            if (!playing && state != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused && state != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing) return null;
            var p = Wait(s.TryGetMediaPropertiesAsync()); if (p == null || string.IsNullOrWhiteSpace(p.Title)) return null;
            var c = i.Controls; var m = new CcMusic { Title = p.Title, Artist = p.Artist ?? "", App = s.SourceAppUserModelId, Playing = playing, CanPlay = c.IsPlayPauseToggleEnabled || c.IsPauseEnabled || c.IsPlayEnabled, CanPrevious = c.IsPreviousEnabled, CanNext = c.IsNextEnabled, Session = s };
            m.Shuffle = i.IsShuffleActive == true; m.Repeat = i.AutoRepeatMode ?? RepeatMode.None;
            m.CanShuffle = c.IsShuffleEnabled; m.CanRepeat = c.IsRepeatEnabled;
            bool same = old != null && old.Title == m.Title && old.Artist == m.Artist && old.App == m.App;
            if (same) { m.Image = old.Image; m.Reads = old.Reads; }
            if (m.Reads < 3) { m.Reads++; try { Cover(p.Thumbnail, m); } catch (Exception e) { Log.Write("control centre, cover: " + e.GetBaseException().GetType().Name); } } // players send the cover after the title
            return m;
        }
        static void Cover(Windows.Storage.Streams.IRandomAccessStreamReference r, CcMusic m)
        {
            if (r == null) return;
            using (var s = Wait(r.OpenReadAsync()))
            {
                if (s.Size == 0 || s.Size > 16000000) return;
                using (var reader = new Windows.Storage.Streams.DataReader(s))
                {
                    var load = reader.LoadAsync((uint)s.Size).AsTask(); if (!load.Wait(2500)) throw new TimeoutException("no answer");
                    var bytes = new byte[load.Result]; reader.ReadBytes(bytes);
                    using (var memory = new MemoryStream(bytes)) using (var full = System.Drawing.Image.FromStream(memory))
                    {
                        const int Side = 132; int cut = Math.Min(full.Width, full.Height); // three pixels for one: sharp at every scale
                        using (var small = new System.Drawing.Bitmap(Side, Side, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
                        {
                            using (var g = System.Drawing.Graphics.FromImage(small))
                            {
                                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic; g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                                g.DrawImage(full, new System.Drawing.Rectangle(0, 0, Side, Side), new System.Drawing.Rectangle((full.Width - cut) / 2, (full.Height - cut) / 2, cut, cut), System.Drawing.GraphicsUnit.Pixel);
                            }
                            var d = small.LockBits(new System.Drawing.Rectangle(0, 0, Side, Side), System.Drawing.Imaging.ImageLockMode.ReadOnly, small.PixelFormat); var px = new byte[Side * Side * 4];
                            try { Marshal.Copy(d.Scan0, px, 0, px.Length); } finally { small.UnlockBits(d); }
                            m.Image = null; m.Pixels = px; m.Width = m.Height = Side;
                        }
                    }
                }
            }
        }
        // step: -1 previous, 0 play or pause, 1 next.
        public virtual void Player(CcMusic m, int step)
        {
            var s = (GlobalSystemMediaTransportControlsSession)m.Session;
            if (!Wait(step < 0 ? s.TrySkipPreviousAsync() : step > 0 ? s.TrySkipNextAsync() : s.TryTogglePlayPauseAsync())) Log.Write("control centre: the player refused");
        }

        // UI thread.
        public virtual void Open(string address) { MenuBarModule.Launch(address); }
        public virtual void Lock() { MenuBarModule.Win.LockWorkStation(); }
        public virtual void Shortcut(char key, bool control)
        {
            if (control) Native.KeyCombo(0x11, 0x5B, (byte)key);
            else MenuBarModule.WinKey((byte)key);
        }
    }

    static class CcNative
    {
        [StructLayout(LayoutKind.Sequential, Pack = 1, CharSet = CharSet.Unicode)] public struct PHYSICAL_MONITOR { public IntPtr Handle; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Text; }
        [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr m, out uint n);
        [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr m, uint n, [Out] PHYSICAL_MONITOR[] p);
        [DllImport("dxva2.dll", SetLastError = true)] public static extern bool DestroyPhysicalMonitors(uint n, [In] PHYSICAL_MONITOR[] p);
        [DllImport("dxva2.dll", SetLastError = true)] public static extern bool GetMonitorBrightness(IntPtr h, out uint min, out uint now, out uint max);
        [DllImport("dxva2.dll", SetLastError = true)] public static extern bool SetMonitorBrightness(IntPtr h, uint v);
        [DllImport("user32.dll")] static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
        [DllImport("user32.dll")] static extern int QueryDisplayConfig(uint flags, ref uint paths, byte[] p, ref uint modes, byte[] m, IntPtr topology);
        [DllImport("user32.dll")] static extern int DisplayConfigGetDeviceInfo(byte[] packet);

        // The name from the monitor's own data (EDID), or null. device: "\\.\DISPLAY1".
        public static string MonitorName(string device)
        {
            uint n, k; if (GetDisplayConfigBufferSizes(2, out n, out k) != 0) return null;      // QDC_ONLY_ACTIVE_PATHS
            var p = new byte[n * 72]; var m = new byte[k * 64]; if (QueryDisplayConfig(2, ref n, p, ref k, m, IntPtr.Zero) != 0) return null;
            for (int i = 0; i < n; i++)
            {
                // DISPLAYCONFIG_PATH_INFO: the source's adapter and id at 0, the target's at 20.
                var source = Ask(1, 84, p, i * 72); if (source == null || Text(source, 20, 64) != device) continue;
                var target = Ask(2, 420, p, i * 72 + 20); string s = target == null ? "" : Text(target, 36, 128).Trim(); if (s != "") return s;
            }
            return null;
        }
        // The displays that exist only as a driver, for streaming and the like: nobody looks at them here. Empty when Windows does not tell.
        public static HashSet<string> VirtualScreens()
        {
            var found = new HashSet<string>(); var real = new HashSet<string>();
            uint n, k; if (GetDisplayConfigBufferSizes(2, out n, out k) != 0) return found;
            var p = new byte[n * 72]; var m = new byte[k * 64]; if (QueryDisplayConfig(2, ref n, p, ref k, m, IntPtr.Zero) != 0) return found;
            for (int i = 0; i < n; i++)
            {
                var source = Ask(1, 84, p, i * 72); var adapter = Ask(4, 276, p, i * 72 + 20); if (source == null) continue;
                (Virtual(BitConverter.ToInt32(p, i * 72 + 36), adapter == null ? "" : Text(adapter, 20, 256)) ? found : real).Add(Text(source, 20, 64));
            }
            found.ExceptWith(real); return found; // the same picture on a real one
        }
        // Such a driver may call its output HDMI, so the adapter counts too: a graphics card is on PCI, a docking station on USB, this one is a device of software.
        // 15, 16, 17: DISPLAYCONFIG_OUTPUT_TECHNOLOGY_MIRACAST, INDIRECT_WIRED, INDIRECT_VIRTUAL.
        internal static bool Virtual(int output, string adapter)
        {
            return output == 17 || output != 15 && output != 16 && new[] { @"\\?\ROOT#", @"\\?\SWD#" }.Any(a => adapter.StartsWith(a, StringComparison.OrdinalIgnoreCase));
        }
        static byte[] Ask(int what, int size, byte[] path, int at)
        {
            var b = new byte[size]; BitConverter.GetBytes(what).CopyTo(b, 0); BitConverter.GetBytes(size).CopyTo(b, 4); Array.Copy(path, at, b, 8, 12);
            return DisplayConfigGetDeviceInfo(b) == 0 ? b : null;
        }
        static string Text(byte[] b, int at, int size) { string s = System.Text.Encoding.Unicode.GetString(b, at, size); int z = s.IndexOf('\0'); return z < 0 ? s : s.Substring(0, z); }
    }
}
