// macOS-like menu bar on every monitor. No hooks: while a menu is open the mouse buttons are
// polled and Esc is taken with RegisterHotKey; nothing of that runs when no menu is open.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MacShell
{
    public partial class MenuBarModule : IModule
    {
        const double BarHeight = 28;
        const int AppBarMessage = 0x8000 + 77; // the callback message Core registers

        readonly List<Bar> bars = new List<Bar>();
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
        IntPtr front;                                               // the monitor of the active window
        bool more;                                                  // the icons behind the arrow are shown
        Under under;
        readonly DevicePower peripherals = new DevicePower();
        Border powerPanel;
        readonly Audio audio = new Audio(), mic = new Audio(true);
        DispatcherTimer clock, layoutPoll, replace;
        Flyout flyout; Button flyoutOwner;
        static Window dialog;
        bool running;
        string layoutText = "", netGlyph = "", netTip = "";
        int netSeq;

        static MenuBarModule live;
        public static void Replace() { if (live != null && live.running) foreach (var b in live.bars) b.Place(); }
        public void Start()
        {
            live = this;
            running = true; WeatherService.Changed += UpdateWeather; use.Changed += UpdateMicUse; where.Changed += UpdatePlaceUse; NotesMark.Changed += UpdateMarks;
            peripherals.Changed += UpdatePeripherals;
            TrayModule.Changed += UpdateTray;
            audio.Changed += UpdateVolume; mic.Changed += UpdateMicUse;
            audio.Start(ui); mic.Start(ui);

            clock = new DispatcherTimer(); clock.Tick += delegate { Tick(); };
            layoutPoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) }; layoutPoll.Tick += delegate { UpdateLayout(); peripherals.CheckMouse(); if (Features.Active("weather")) WeatherService.Tick(); };
            replace = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) }; replace.Tick += delegate { replace.Stop(); foreach (var b in bars) b.Place(); };


            Shell.ForegroundChanged += OnForeground;
            Shell.WindowsChanged += OnWindows;
            Shell.DisplaysChanged += OnDisplays;
            Shell.ExplorerRestarted += OnExplorer;
            Shell.FullscreenChanged += OnFullscreen;
            Features.Changed += OnFeatures; Taskbar.PeekChanged += OnFeatures; current = this;
            NetworkChange.NetworkAddressChanged += OnNetwork;
            NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailable;

            Uses(); Rebuild(); peripherals.Configure();
            under = new Under(delegate (string d) { var b = bars.FirstOrDefault(x => x.Monitor.Device == d); return b != null && b.Visible ? b.Lower : 0; });
            UpdateLayout(); layoutPoll.Start();
            RefreshNetwork();
            Minute();
        }

        public void Stop()
        {
            running = false; if (current == this) current = null; if (live == this) live = null;
            Shell.ForegroundChanged -= OnForeground;
            Shell.WindowsChanged -= OnWindows;
            Shell.DisplaysChanged -= OnDisplays;
            Shell.ExplorerRestarted -= OnExplorer;
            Shell.FullscreenChanged -= OnFullscreen;
            Features.Changed -= OnFeatures; Taskbar.PeekChanged -= OnFeatures;
            NetworkChange.NetworkAddressChanged -= OnNetwork;
            NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailable;
            WeatherService.Changed -= UpdateWeather; use.Changed -= UpdateMicUse; use.Stop(); where.Changed -= UpdatePlaceUse; where.Stop(); NotesMark.Changed -= UpdateMarks;
            peripherals.Changed -= UpdatePeripherals; peripherals.Stop();
            TrayModule.Changed -= UpdateTray; if (under != null) under.Stop();
            audio.Changed -= UpdateVolume; mic.Changed -= UpdateMicUse;
            foreach (var t in new[] { clock, layoutPoll, replace }) if (t != null) t.Stop();
            CloseFlyout();
            if (dialog != null) dialog.Close();
            foreach (var b in bars) Try("bar close", b.Close);
            bars.Clear();
            Try("audio stop", audio.Stop); Try("microphone stop", mic.Stop);
        }

        static void Try(string where, Action a) { try { a(); } catch (Exception e) { Log.Error("bar " + where, e); } }

        // ---------------------------------------------------------------- events

        // A game reports a change of the displays each time it goes to full screen or back, with every monitor as it was. The bars stay then: made anew, they give
        // their room back for a moment, the other screens flicker, and a game that finds its monitor by the work area comes up on another one.
        void OnDisplays()
        {
            var now = MonitorInfo.All(); if (!MonitorInfo.Same(bars.Select(b => b.Monitor).ToList(), now)) { Rebuild(); return; }
            foreach (var b in bars) b.Stay(now.First(b.Monitor.Same));
            Front();
        }
        void Rebuild()
        {
            CloseFlyout();
            foreach (var b in bars) Try("bar close", b.Close);
            bars.Clear();
            foreach (var m in MonitorInfo.All())
            {
                Bar b = null;
                try { b = new Bar(this, m); b.Place(); b.ApplyVisibility(); bars.Add(b); }
                catch (Exception e) { Log.Error("bar create " + m.Device, e); if (b != null) Try("bar close", b.Close); }
            }
            Front(); UpdateTray(); UpdateVolume(); UpdateClock(); UpdateBattery(); UpdatePeripherals(); UpdateWeather(); UpdateMicUse(); UpdatePlaceUse(); UpdateMarks();
            foreach (var b in bars) { b.LayoutLabel.Text = layoutText; SetNetwork(b); }
        }

        void OnForeground() { CloseFlyout(); Front(); UpdateLayout(); }
        void OnWindows() { foreach (var b in bars) if (b.Visible) b.Active.Refresh(b.Monitor.Handle == front); }
        // As on a Mac with several screens: every bar names the program used last on its own screen, and only the bar of the active one is bright.
        void Front()
        {
            IntPtr h = Shell.Foreground; string c = h == IntPtr.Zero ? "" : Native.Class(h);
            if (c == "Progman" || c == "WorkerW") { POINT p; Native.GetCursorPos(out p); var at = bars.FirstOrDefault(b => p.X >= b.Monitor.Bounds.Left && p.X < b.Monitor.Bounds.Right && p.Y >= b.Monitor.Bounds.Top && p.Y < b.Monitor.Bounds.Bottom); if (at != null) front = at.Monitor.Handle; } // one desktop window for all screens
            else if (c != "" && !ActiveApp.Passing(h, c) && !Native.IsIconic(h)) front = Native.MonitorFromWindow(h, 2);
            if (!bars.Any(b => b.Monitor.Handle == front)) front = bars.Where(b => b.Monitor.Primary).Select(b => b.Monitor.Handle).FirstOrDefault();
            foreach (var b in bars) { bool on = b.Monitor.Handle == front; b.Content.Opacity = on ? 1 : 0.72; b.Active.Refresh(on); }
        }
        // The active window was carried to another screen.
        void CheckFront() { IntPtr h = Shell.Foreground; if (bars.Count < 2 || h == IntPtr.Zero || Native.MonitorFromWindow(h, 2) == front || Native.IsIconic(h)) return; string c = Native.Class(h); if (c != "Progman" && c != "WorkerW" && !ActiveApp.Passing(h, c)) Front(); }
        void UpdateTray() { UpdateTray(TrayModule.Icons); }
        void UpdateTray(List<TrayIcon> all) { if (!all.Any(i => !i.Shown)) more = false; foreach (var b in bars) Try("tray", delegate { b.Icons(all, more); }); }
        void OnExplorer() { foreach (var b in bars) b.Reregister(); }
        void OnFullscreen()
        {
            Front(); foreach (var b in bars) { b.ApplyVisibility(); if (flyout != null && !b.Visible && flyout.Monitor.Device == b.Monitor.Device) CloseFlyout(); }
        }
        void OnNetwork(object s, EventArgs e) { ui.BeginInvoke(new Action(delegate { RefreshNetwork(); WeatherService.Hurry(); })); }
        void OnNetworkAvailable(object s, NetworkAvailabilityEventArgs e) { ui.BeginInvoke(new Action(RefreshNetwork)); }

        // Messages of the bar windows.
        IntPtr BarProc(Bar bar, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            switch (msg)
            {
                case 0x21: handled = true; return new IntPtr(3);                 // WM_MOUSEACTIVATE: MA_NOACTIVATE
                case AppBarMessage: if ((int)w.ToInt64() == 1) { replace.Stop(); replace.Start(); } break; // ABN_POSCHANGED
                case 0x1E: CultureInfo.CurrentCulture.ClearCachedData(); TimeZoneInfo.ClearCachedData(); Minute(); break; // WM_TIMECHANGE
                case 0x219: peripherals.DevicesChanged(); break;                   // WM_DEVICECHANGE
                case 0x218: if (w.ToInt64() == 18) peripherals.DevicesChanged(); ui.BeginInvoke(new Action(Minute)); break;             // WM_POWERBROADCAST
                case 0x2E0: handled = true; ui.BeginInvoke(new Action(delegate { if (running) Rebuild(); })); break; // WM_DPICHANGED
                case 0x20A:                                                        // WM_MOUSEWHEEL
                    if (bar.Volume.IsVisible && Contains(bar.Volume, l)) { handled = true; audio.Step((short)(w.ToInt64() >> 16) / 120.0 * 0.02); }
                    break;
            }
            return IntPtr.Zero;
        }
        static bool Contains(FrameworkElement e, IntPtr l)
        {
            int x = (short)(l.ToInt64() & 0xFFFF), y = (short)((l.ToInt64() >> 16) & 0xFFFF);
            Point a = e.PointToScreen(new Point(0, 0)), b = e.PointToScreen(new Point(e.ActualWidth, e.ActualHeight));
            return x >= a.X && x < b.X && y >= a.Y && y < b.Y;
        }

        // ---------------------------------------------------------------- indicators

        static readonly string[] Days = { "вс", "пн", "вт", "ср", "чт", "пт", "сб" };
        static readonly string[] Months = { "янв.", "февр.", "мар.", "апр.", "мая", "июн.", "июл.", "авг.", "сент.", "окт.", "нояб.", "дек." };

        void Minute()
        {
            if (!running) return;
            UpdateClock(); UpdateBattery();
            audio.Check(); mic.Check();
            Arm();
        }
        void UpdateClock()
        {
            var n = DateTime.Now; var c = Features.Config; bool wide = seconds != c.ClockSeconds || minute < 0; seconds = c.ClockSeconds; minute = n.Minute;
            string t = OtherClock.Text(n.ToUniversalTime(), TimeZoneInfo.Local, seconds, c.ClockCity, c.ClockZone, Days[(int)n.DayOfWeek] + " " + n.Day + " " + Months[n.Month - 1]);
            foreach (var b in bars) { b.ClockLabel.Text = t; if (!seconds) b.ClockLabel.MinWidth = 0; else if (wide || n.Second == 0) b.ClockLabel.MinWidth = 0; else if (b.ClockLabel.ActualWidth > b.ClockLabel.MinWidth) b.ClockLabel.MinWidth = b.ClockLabel.ActualWidth; } // digits differ in width, the rest of the bar must not tremble
        }
        void UpdateBattery()
        {
            Win.POWERSTATUS p;
            bool has = Win.GetSystemPowerStatus(out p) && p.Flag != 255 && (p.Flag & 128) == 0 && p.Percent <= 100;
            foreach (var b in bars)
            {
                b.Battery.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
                if (!has) continue;
                int step = (int)Math.Round(p.Percent / 10.0); bool ac = p.Ac == 1;
                b.BatteryIcon.Text = ((char)(step == 10 ? (ac ? 0xEA93 : 0xE83F) : (ac ? 0xE85A : 0xE850) + step)).ToString();
                b.BatteryLabel.Text = p.Percent + " %";
            }
        }

        void UpdateVolume()
        {
            string g = VolumeGlyph(audio);
            string tip = !audio.Present ? "Нет устройства вывода звука" : audio.Muted ? "Звук выключен" : "Громкость: " + Math.Round(audio.Level * 100) + " %";
            foreach (var b in bars) { b.VolumeIcon.Text = g; b.Volume.Opacity = audio.Present ? 1 : 0.5; AutomationProperties.SetHelpText(b.Volume, tip); }
        }
        static string VolumeGlyph(Audio a)
        {
            if (!a.Present || a.Muted) return "\uE74F";
            return a.Level < 0.005 ? "\uE992" : a.Level < 0.34 ? "\uE993" : a.Level < 0.67 ? "\uE994" : "\uE995";
        }
        void UpdateLayout()
        {
            CheckFront();
            string t = KeyboardLayout.Current(); if (t == null || t == layoutText) return;
            layoutText = t; foreach (var b in bars) b.LayoutLabel.Text = t;
        }

        void RefreshNetwork()
        {
            if (!running) return;
            int seq = ++netSeq;
            Task.Run(delegate
            {
                string kind = "none"; try { kind = NetworkKind(); } catch (Exception e) { Log.Error("bar network", e); }
                ui.BeginInvoke(new Action(delegate
                {
                    if (!running || seq != netSeq) return;
                    netGlyph = kind == "wifi" ? "\uE701" : kind == "ethernet" ? "\uE839" : "\uF384";
                    netTip = kind == "wifi" ? "Wi-Fi подключён" : kind == "ethernet" ? "Ethernet подключён" : "Нет сети";
                    foreach (var b in bars) SetNetwork(b);
                }));
            });
        }
        // ---------------------------------------------------------------- weather, use of the microphone
        readonly MicUse use = new MicUse(); Border weatherPanel;
        void UpdateWeather()
        {
            foreach (var b in bars) b.ShowWeather();
            if (weatherPanel == null || flyout == null) return; var fresh = WeatherPanel(); weatherPanel.Child = null; var child = fresh.Child; fresh.Child = null; weatherPanel.Child = child; flyout.Fit();
        }
        Border WeatherPanel() { return WeatherView.Panel(delegate { CloseFlyout(); Program.Open("--weather"); }, delegate { CloseFlyout(); Launch("https://open-meteo.com/"); }); }
        void UpdateMicUse()
        {
            bool on = Features.Active("micuse") && use.Now.Length > 0; foreach (var b in bars) { b.MicMark.Visibility = on ? Visibility.Visible : Visibility.Collapsed; b.MicIcon.Text = mic.Present && mic.Muted ? "\uF781" : "\uE720"; AutomationProperties.SetHelpText(b.MicMark, string.Join(", ", use.Now)); }
            if (!on && flyout != null && bars.Any(b => b.MicMark == flyoutOwner)) CloseFlyout();
        }
        List<MenuEntry> MicMenu()
        {
            var l = new List<MenuEntry> { new MenuEntry(use.Now.Length == 1 ? "Микрофон использует" : "Микрофон используют", null, false) }; foreach (string n in use.Now) l.Add(new MenuEntry(n.Length > 40 ? n.Substring(0, 39) + "…" : n, null, false));
            l.Add(null); if (mic.Present) l.Add(new MenuEntry(mic.Muted ? "Включить микрофон" : "Выключить микрофон", delegate { mic.SetMuted(!mic.Muted); })); l.Add(new MenuEntry("Кому разрешён микрофон…", delegate { Launch("ms-settings:privacy-microphone"); })); return l;
        }
        void SetNetwork(Bar b) { b.NetIcon.Text = netGlyph; AutomationProperties.SetHelpText(b.Network, netTip); }

        // The adapter that carries internet traffic; a VPN is looked through to the adapter below it.
        internal static string NetworkKind()
        {
            var up = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up
                && n.NetworkInterfaceType != NetworkInterfaceType.Loopback && n.NetworkInterfaceType != NetworkInterfaceType.Tunnel
                && n.GetIPProperties().GatewayAddresses.Any(g => !g.Address.Equals(System.Net.IPAddress.Any) && !g.Address.Equals(System.Net.IPAddress.IPv6Any))).ToList();
            if (up.Count == 0) return "none";
            uint index; NetworkInterface best = null;
            if (Win.GetBestInterface(0x08080808, out index) == 0) // a routing table lookup, nothing is sent
                best = up.FirstOrDefault(n => n.Supports(NetworkInterfaceComponent.IPv4) && n.GetIPProperties().GetIPv4Properties() != null && n.GetIPProperties().GetIPv4Properties().Index == index);
            if (best != null && best.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) return "wifi";
            if (best != null && best.NetworkInterfaceType == NetworkInterfaceType.Ethernet) return "ethernet";
            return up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) && !up.Any(n => n.NetworkInterfaceType == NetworkInterfaceType.Ethernet) ? "wifi" : "ethernet";
        }

        // ---------------------------------------------------------------- actions

        const byte VK_LWIN = 0x5B;
        // Injected keys go through the normal input queue, so the shell sees its own hotkeys.
        internal static void WinKey(byte key) { Native.KeyCombo(VK_LWIN, key); }

        internal static void Launch(string file, string args = null, Action fallback = null)
        {
            var d = Dispatcher.CurrentDispatcher;
            Task.Run(delegate
            {
                try { Native.Open(file, args, null); }
                catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { } // UAC declined
                catch (Exception e) { Log.Error("bar launch", e); if (fallback != null) d.BeginInvoke(fallback); }
            });
        }

        bool light = Theme.Light;
        void UpdatePeripherals()
        {
            foreach (var b in bars) b.ShowPower(peripherals.Items);
            if (powerPanel == null || flyout == null) return;
            if (peripherals.Items.Length == 0) { CloseFlyout(); return; }
            var m = flyout.Monitor;
            powerPanel.Child = PowerView.Panel(peripherals.Items, m.Bounds.Height / m.Scale - BarHeight - 18);
            flyout.Fit();
        }

        void OnFeatures()
        {
            peripherals.Configure(); Uses(); UpdateClock(); Arm(); if (Features.Active("weather")) WeatherService.Tick();
            if (light != Theme.Light) { light = Theme.Light; if (dialog != null) dialog.Close(); Rebuild(); return; }
            foreach (var b in bars)
            {
                b.Fit();
                b.ApplyVisibility();
                if (!b.Visible) DismissPanel(b.Monitor);
            }
            if (weatherPanel != null && !Features.Active("weather")) CloseFlyout();
            if (flyout != null && !Features.Active("cc") && bars.Any(b => b.Centre == flyoutOwner)) CloseFlyout();
        }

        FrameworkElement CentrePanel(MonitorInfo m)
        {
            return new ControlCentre(audio, mic, m.Bounds.Height / m.Scale - BarHeight - 18, CloseFlyout, delegate { if (flyout != null) flyout.Fit(); }).View;
        }

        static void Sleep()
        {
            Task.Run(delegate { if (!Win.SetSuspendState(false, false, false)) Log.Write("bar: sleep refused, error " + Marshal.GetLastWin32Error()); });
        }
        static void Shutdown(string args)
        {
            string exe = System.IO.Path.Combine(Environment.SystemDirectory, "shutdown.exe");
            Try("shutdown", delegate { using (Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true })) { } });
        }

        const string Lose = "Программы попросят сохранить открытые документы.";
        // Also for the menu of the Windows key, which works without the bar.
        internal static void Power(string what)
        {
            if (what == "sleep") Sleep();
            else if (what == "lock") Win.LockWorkStation();
            else if (what == "restart") Confirm("Перезагрузить компьютер?", Lose, "Перезагрузить", delegate { Shutdown("/r /t 0"); });
            else if (what == "off") Confirm("Выключить компьютер?", Lose, "Выключить", delegate { Shutdown("/s /t 0"); });
            else if (what == "out") Confirm("Завершить сеанс?", Lose, "Завершить", delegate { Shutdown("/l"); });
        }

        List<MenuEntry> LogoMenu()
        {
            var m = new List<MenuEntry> { new MenuEntry("Об этом компьютере", ShowAbout), null };
            if (Features.Active("start")) m.Add(new MenuEntry("Launchpad", StartModule.Toggle));
            if (Features.Active("mission")) m.Add(new MenuEntry("Все окна", MissionModule.Toggle));
            if (m.Count > 2) m.Add(null);
            m.AddRange(new[]
            {
                new MenuEntry("Настройки MacShell…", delegate { Program.Open("--settings"); }),
                new MenuEntry("Параметры Windows…", delegate { Launch("ms-settings:"); }),
                new MenuEntry("Диспетчер задач", delegate { Launch("taskmgr.exe"); }),
                new MenuEntry(Taskbar.Peeking ? "Скрыть панель Windows" : "Показать панель Windows", Taskbar.TogglePeek, Taskbar.Managed), null,
                new MenuEntry("Заблокировать экран", delegate { Power("lock"); }),
                new MenuEntry("Спящий режим", delegate { Power("sleep"); }),
                new MenuEntry("Перезагрузить…", delegate { Power("restart"); }),
                new MenuEntry("Выключить…", delegate { Power("off"); }),
                new MenuEntry("Завершить сеанс…", delegate { Power("out"); }), null,
                new MenuEntry("Выключить MacShell…", delegate { Program.Open("--off"); }),
            });
            return m;
        }

        List<MenuEntry> AppMenu(Bar bar)
        {
            IntPtr h = bar.Active.Window; if (h == IntPtr.Zero || !Native.IsWindow(h)) return null;
            long style = Native.GetWindowLongPtr(h, -16).ToInt64();
            bool zoomed = Win.IsZoomed(h);
            return new List<MenuEntry>
            {
                new MenuEntry("Свернуть", delegate { Native.ShowWindowAsync(h, Native.SW_MINIMIZE); }, (style & 0x20000) != 0 && !Native.IsIconic(h)),
                new MenuEntry(zoomed ? "Восстановить" : "Развернуть окно", delegate { Native.ShowWindowAsync(h, zoomed ? Native.SW_RESTORE : 3); }, zoomed || (style & 0x10000) != 0),
                null,
                new MenuEntry("Закрыть окно", delegate { Shell.Close(h); }),
            };
        }

        // ---------------------------------------------------------------- menus

        static MenuBarModule current;
        // A borrowed bar does not reserve the screen edge again. Only its own menu,
        // search and notification surfaces participate in Launchpad's outside-click test.
        internal static void LauncherChanged(MonitorInfo monitor)
        {
            var m = current;
            if (m == null) return;
            foreach (var b in m.bars) if (b.Monitor.Device == monitor.Device) b.ApplyVisibility();
        }

        internal static bool OwnsInput(MonitorInfo monitor, IntPtr hit)
        {
            var m = current;
            if (m == null || !StartModule.BarOn(monitor)) return false;
            foreach (var b in m.bars)
                if (b.Visible && b.Monitor.Device == monitor.Device && b.Owns(hit)) return true;
            var f = m.flyout;
            return (f != null && f.Monitor.Device == monitor.Device && f.Owns(hit))
                || SpotlightModule.OwnsInput(hit) || NotesModule.OwnsInput(hit);
        }

        internal static bool DismissPanel(MonitorInfo monitor)
        {
            var m = current;
            if (m != null && m.flyout != null && m.flyout.Monitor.Device == monitor.Device) { Dismiss(); return true; }
            if (SpotlightModule.HostedOn(monitor)) { SpotlightModule.Dismiss(); return true; }
            if (NotesModule.HostedOn(monitor)) { NotesModule.Dismiss(); return true; }
            return false;
        }

        // Get fresh work bounds: the bar may have been created before the Dock reserved space.
        internal static MonitorInfo PanelMonitor(MonitorInfo wanted, bool hosted)
        {
            var all = MonitorInfo.All();
            if (wanted != null) return all.Find(m => m.Device == wanted.Device && (hosted || !Shell.IsFullscreen(m)));
            all.RemoveAll(Shell.IsFullscreen);
            POINT p; Native.GetCursorPos(out p);
            return all.Find(m => p.X >= m.Bounds.Left && p.X < m.Bounds.Right && p.Y >= m.Bounds.Top && p.Y < m.Bounds.Bottom)
                ?? all.Find(m => m.Primary) ?? all.FirstOrDefault();
        }

        // For what opens without a click elsewhere: a screen corner.
        public static void Dismiss() { var m = current; if (m != null) Try("dismiss", m.CloseFlyout); }
        void CloseFlyout()
        {
            var f = flyout; flyout = null; powerPanel = null; weatherPanel = null;
            if (flyoutOwner is BarButton) ((BarButton)flyoutOwner).Open = false; flyoutOwner = null; flyoutRight = false;
            if (f != null) f.Close();
        }

        void Toggle(Bar bar, BarButton owner, Func<FrameworkElement> content)
        {
            bool same = flyoutOwner == owner && !flyoutRight; CloseFlyout(); if (same) return;
            if (SpotlightModule.HostedOn(bar.Monitor)) SpotlightModule.Dismiss();
            if (NotesModule.HostedOn(bar.Monitor)) NotesModule.Dismiss();
            FrameworkElement c = content(); if (c == null) return;
            owner.Open = true; flyoutOwner = owner;
            try { flyout = new Flyout(bar.Monitor, c, owner, delegate (POINT p) { return bars.Any(b => b.Visible && b.Hit(p)); }, CloseFlyout); }
            catch { CloseFlyout(); throw; }
        }

        // From the control centre: the network panel in its place.
        internal static void OpenNetwork()
        {
            var m = current; if (m == null || m.flyout == null) return; string d = m.flyout.Monitor.Device; m.ui.BeginInvoke(new Action(delegate { var b = m.bars.FirstOrDefault(x => x.Monitor.Device == d); if (b != null && m.running) b.OpenNetwork(); }));
        }
        // As on macOS, an open menu follows the pointer along the bar.
        void HoverMenu(BarButton b, Action open) { if (flyout != null && flyoutOwner != b) open(); }

        FrameworkElement MenuContent(List<MenuEntry> entries)
        {
            if (entries == null) return null;
            var p = new StackPanel { Margin = new Thickness(5), MinWidth = 220 };
            foreach (var e in entries)
            {
                if (e == null) { p.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(10, 5, 10, 5) }); continue; }
                var entry = e;
                var item = new FlatButton(Label(e.Text), new Thickness(10, 0, 18, 0), 5) { Height = 24, IsEnabled = e.Enabled, HoverBrush = Theme.Selection, HorizontalContentAlignment = HorizontalAlignment.Left };
                AutomationProperties.SetName(item, e.Text);
                // Run after the menu window is gone, outside its own input event.
                item.Click += delegate { CloseFlyout(); ui.BeginInvoke(new Action(delegate { Try("menu " + entry.Text, entry.Run); })); };
                p.Children.Add(item);
            }
            return p;
        }

        FrameworkElement VolumePanel()
        {
            var p = new StackPanel { Margin = new Thickness(14, 11, 14, 13), Width = 290 }; Action<string> leave = page => { CloseFlyout(); Launch(page); }; Action resized = delegate { if (flyout != null) flyout.Fit(); };
            var sound = new SoundBox(audio, false, leave, resized); var voice = new SoundBox(mic, true, leave, resized);
            p.Children.Add(sound.View); p.Children.Add(new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(0, 12, 0, 10) }); p.Children.Add(voice.View);
            sound.Start(); voice.Start(); p.Tag = new Action(delegate { sound.Stop(); voice.Stop(); }); return p; // run by Flyout.Close
        }

        // ---------------------------------------------------------------- dialogs

        internal static Window Dialog(string title, FrameworkElement content)
        {
            if (dialog != null) dialog.Close();
            var w = new Window
            {
                Title = title, Content = content, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false, Topmost = true, WindowStartupLocation = WindowStartupLocation.CenterScreen,
                Background = Theme.Duo(0xFF28282A, 0xFFF4F4F6), Foreground = Theme.Text, FontFamily = Theme.Font, UseLayoutRounding = true
            };
            w.SourceInitialized += delegate { Win.Round(new WindowInteropHelper(w).Handle); };
            w.PreviewKeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
            w.MouseLeftButtonDown += delegate { if (Mouse.LeftButton == MouseButtonState.Pressed) w.DragMove(); };
            w.Closed += delegate { if (dialog == w) dialog = null; };
            dialog = w; return w;
        }

        internal static void Confirm(string title, string text, string yes, Action run)
        {
            var p = new StackPanel { Margin = new Thickness(22, 20, 22, 18), Width = 270 };
            var logo = Logo(40); logo.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(logo);
            var t = Label(title, 14, FontWeights.SemiBold); t.TextAlignment = TextAlignment.Center; t.Margin = new Thickness(0, 12, 0, 6); p.Children.Add(t);
            var d = Label(text, 12); d.TextWrapping = TextWrapping.Wrap; d.TextAlignment = TextAlignment.Center; d.Foreground = Theme.SubText; p.Children.Add(d);
            var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-4, 18, -4, 0) };
            var no = DialogButton("Отмена", Theme.Hover); no.IsCancel = true;
            var ok = DialogButton(yes, Theme.Selection); ok.IsDefault = true;
            row.Children.Add(no); row.Children.Add(ok); p.Children.Add(row);
            var w = Dialog(title, p);
            no.Click += delegate { w.Close(); };
            ok.Click += delegate { w.Close(); run(); };
            w.Show(); w.Activate();
        }
        internal static FlatButton DialogButton(string text, Brush back)
        {
            var l = Label(text, 13); l.HorizontalAlignment = HorizontalAlignment.Center;
            var b = new FlatButton(l, new Thickness(8, 0, 8, 0), Theme.ControlRadius) { Height = 30, Margin = new Thickness(4, 0, 4, 0), NormalBrush = back, HoverBrush = FlatButton.Deeper(back) };
            AutomationProperties.SetName(b, text); return b;
        }

        void ShowAbout()
        {
            var p = new StackPanel { Margin = new Thickness(26, 14, 26, 24), Width = 330 };
            var cross = Glyph("\uE711", 11); cross.HorizontalAlignment = HorizontalAlignment.Center;
            var close = new FlatButton(cross, new Thickness(2), Theme.ControlRadius) { Width = 18, Height = 18, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, -14, 0), ToolTip = "Закрыть" };
            AutomationProperties.SetName(close, "Закрыть"); p.Children.Add(close);
            var logo = Logo(72); logo.HorizontalAlignment = HorizontalAlignment.Center; p.Children.Add(logo);
            var name = Label(Environment.MachineName, 20, FontWeights.SemiBold); name.TextAlignment = TextAlignment.Center; name.Margin = new Thickness(0, 10, 0, 14); p.Children.Add(name);
            var grid = new Grid(); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) }); grid.ColumnDefinitions.Add(new ColumnDefinition());
            p.Children.Add(grid);
            var values = new List<MacText>();
            foreach (string s in new[] { "Система", "Процессор", "Память", "Графика" })
            {
                int r = grid.RowDefinitions.Count; grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var a = Label(s, 12, FontWeights.SemiBold); a.TextAlignment = TextAlignment.Right; a.VerticalAlignment = VerticalAlignment.Top; a.Margin = new Thickness(0, 3, 12, 3); Grid.SetRow(a, r); grid.Children.Add(a);
                var v = Label("…", 12); v.TextWrapping = TextWrapping.Wrap; v.Foreground = Theme.SubText; v.Margin = new Thickness(0, 3, 0, 3); Grid.SetRow(v, r); Grid.SetColumn(v, 1); grid.Children.Add(v); values.Add(v);
            }
            var w = Dialog("Об этом компьютере", p);
            close.Click += delegate { w.Close(); };
            w.Show(); w.Activate();
            Task.Run(delegate
            {
                var info = new Func<string>[] { SystemInfo.Windows, SystemInfo.Cpu, SystemInfo.Memory, SystemInfo.Gpu }.Select(f => { try { return f(); } catch (Exception e) { Log.Error("bar about", e); return "неизвестно"; } }).ToArray();
                ui.BeginInvoke(new Action(delegate { for (int i = 0; i < info.Length; i++) values[i].Text = info[i]; }));
            });
        }

        // ---------------------------------------------------------------- small visuals

        internal static MacText Label(string text, double size = 13, FontWeight? weight = null)
        {
            return new MacText { Text = text, FontFamily = Theme.Font, FontSize = size, FontWeight = weight ?? FontWeights.Normal, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center };
        }
        internal static MacText Glyph(string text, double size)
        {
            return new MacText { Text = text, FontFamily = Theme.Icons, FontSize = size, Foreground = Theme.Text, VerticalAlignment = VerticalAlignment.Center };
        }

        static FrameworkElement Logo(double size) { return AppMark.Image(size); }

        // Two switches, like the macOS control centre icon.
        static FrameworkElement ControlCentreIcon()
        {
            var g = new GeometryGroup { FillRule = FillRule.EvenOdd };
            g.Children.Add(new RectangleGeometry(new Rect(0, 0, 15, 6.4), 3.2, 3.2)); g.Children.Add(new EllipseGeometry(new Point(3.2, 3.2), 2, 2));
            g.Children.Add(new RectangleGeometry(new Rect(0, 7.8, 15, 6.4), 3.2, 3.2)); g.Children.Add(new EllipseGeometry(new Point(11.8, 11), 2, 2));
            g.Freeze();
            return new System.Windows.Shapes.Path { Data = g, Fill = Theme.Text, VerticalAlignment = VerticalAlignment.Center };
        }

        class MenuEntry
        {
            public readonly string Text; public readonly Action Run; public readonly bool Enabled;
            public MenuEntry(string text, Action run, bool enabled = true) { Text = text; Run = run; Enabled = enabled; }
        }

        // A real button for automation. Only the background changes, so the hit target stays still.
        internal class FlatButton : Button
        {
            public Brush HoverBrush = Theme.Hover, NormalBrush = Brushes.Transparent, Outline;
            readonly Border face;
            SolidColorBrush tint;
            public FlatButton(UIElement content, Thickness padding, double radius)
            {
                Focusable = false; Padding = padding; HorizontalContentAlignment = HorizontalAlignment.Center; VerticalContentAlignment = VerticalAlignment.Center;
                face = new Border { CornerRadius = new CornerRadius(radius), Background = Brushes.Transparent, Child = content };
                var host = new FrameworkElementFactory(typeof(ContentPresenter));
                Template = new ControlTemplate(typeof(Button)) { VisualTree = host };
                Content = face; face.Padding = padding;
                Loaded += delegate { Paint(); };
                IsEnabledChanged += delegate { Opacity = IsEnabled ? 1 : Theme.DisabledOpacity; Paint(); };
            }
            protected virtual bool Lit { get { return IsMouseOver; } }
            // Deepen the plate alone so labels stay at full contrast during a press.
            internal static Brush Deeper(Brush fill)
            {
                if (fill == Brushes.Transparent || fill == Theme.Hover.Dark || fill == Theme.Hover.Light) return Theme.Pressed;
                var s = fill as SolidColorBrush; if (s == null) return fill; var c = s.Color;
                if (c.A < 232) return Theme.Frozen((byte)(c.A + 22), c.R, c.G, c.B);
                return Theme.Frozen(c.A, (byte)(c.R * 0.86), (byte)(c.G * 0.86), (byte)(c.B * 0.86));
            }
            static bool Blue(Brush b) { return b == Theme.Selection.Dark || b == Theme.Selection.Light || b == Theme.Accent.Dark || b == Theme.Accent.Light; }
            protected void Paint(bool respond = false)
            {
                bool lit = Lit && IsEnabled, blue = Blue(HoverBrush) || Blue(NormalBrush);
                var fill = lit ? HoverBrush : NormalBrush;
                if (IsPressed && IsEnabled) fill = Deeper(fill);
                // Apply the press immediately. Ease the return and hover, except when changing
                // the text colour at the same time (a white label must never sit on a pale plate).
                if (respond && !blue && !IsPressed && IsEnabled && IsVisible && Motion.Enabled &&
                    face.Background is SolidColorBrush before && fill is SolidColorBrush after)
                {
                    if (tint == null) tint = new SolidColorBrush(before.Color);
                    else if (tint != before) { tint.BeginAnimation(SolidColorBrush.ColorProperty, null); tint.Color = before.Color; }
                    face.Background = tint;
                    Motion.Tint(tint, after.Color, lit ? 75 : 110);
                }
                else face.Background = fill;
                if (blue) { var t = face.Child as MacText; if (t != null) t.Foreground = Blue(NormalBrush) || lit ? Theme.OnAccent : (Brush)Theme.Text; }
                if (Outline != null) { face.BorderBrush = Outline; face.BorderThickness = new Thickness(1); }
            }
            protected override void OnIsPressedChanged(DependencyPropertyChangedEventArgs e) { base.OnIsPressedChanged(e); Paint(true); }
            protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); Paint(true); }
            protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); Paint(true); }
        }

        class BarButton : FlatButton
        {
            bool open;
            public BarButton(UIElement content, string name, double pad = 8) : base(content, new Thickness(pad, 0, pad, 0), 5) { Margin = new Thickness(0, 2, 0, 2); AutomationProperties.SetName(this, name); }
            public bool Open { get { return open; } set { open = value; Paint(true); } }
            protected override bool Lit { get { return open || IsMouseOver; } }
        }

        // The wide macOS slider. Draws itself; the base class provides range handling and UI Automation.
        internal class VolumeSlider : Slider
        {
            static readonly Tone Track = Theme.Duo(0x38FFFFFF, 0x38000000), Fill = Theme.Duo(0xFFF5F5F7, 0xFFFFFFFF), Dim = Theme.Duo(0x80F5F5F7, 0x80FFFFFF), Edge = Theme.Duo(0x78000000, 0x70000000);
            static readonly Brush Ink = Theme.Frozen(0xFF, 0x55, 0x55, 0x5A);
            static Pen Ring(Brush b, double size) { var p = new Pen(b, size); p.Freeze(); return p; }
            static readonly Pen[] rings = { Ring(Edge.Dark, 1), Ring(Edge.Light, 1), Ring(Theme.Selection.Dark, 2),
                Ring(Theme.Selection.Light, 2), Ring(Theme.Stroke.Dark, 1), Ring(Theme.Stroke.Light, 1) };
            FormattedText glyphText;
            double glyphHeight, glyphDpi;
            bool muted, showing; public string Glyph; /* drawn over the left end, which is always filled */ public Brush Colour; // of the filled part, instead of the accent colour
            public event Action<double> Changed; // by the user, not by Show
            public VolumeSlider()
            {
                Template = null; Focusable = false; Minimum = 0; Maximum = 1; SmallChange = 0.02; LargeChange = 0.1;
                IsKeyboardFocusedChanged += delegate { InvalidateVisual(); }; IsMouseCaptureWithinChanged += delegate { InvalidateVisual(); }; IsEnabledChanged += delegate { InvalidateVisual(); };
            }
            public void Show(double level, bool mute)
            {
                if (muted != mute) { muted = mute; InvalidateVisual(); }
                if (IsMouseCaptured || Value == level) return;
                showing = true;
                try { Value = level; } finally { showing = false; }
            }
            protected override void OnValueChanged(double a, double b) { base.OnValueChanged(a, b); InvalidateVisual(); if (!showing && Changed != null) Changed(b); }
            protected override void OnRender(DrawingContext d)
            {
                double h = ActualHeight, r = h / 2, x = r + (ActualWidth - h) * Value;
                d.DrawRoundedRectangle(Track, null, new Rect(0, 0, ActualWidth, h), r, r);
                d.DrawRoundedRectangle(!IsEnabled ? Dim : Glyph == null ? muted ? Dim : Colour ?? Theme.Accent : muted ? Dim : Fill, null, new Rect(0, 0, x + r, h), r, r);
                // A full white track still needs an edge against the light control centre.
                if (Glyph != null && Theme.Light && ActualWidth >= h && h > 1) d.DrawRoundedRectangle(null, rings[5], new Rect(0.5, 0.5, ActualWidth - 1, h - 1), r, r);
                bool active = IsKeyboardFocused || IsMouseCaptured;
                var ring = rings[(active ? 2 : IsEnabled ? 0 : 4) + (Theme.Light ? 1 : 0)];
                double radius = Math.Max(0, r - ring.Thickness / 2);
                d.DrawEllipse(IsEnabled ? Fill : Dim, ring, new Point(x, r), radius, radius);
                if (Glyph == null) return;
                double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                if (glyphText == null || glyphHeight != h || glyphDpi != dpi || glyphText.Text != Glyph)
                {
                    glyphHeight = h; glyphDpi = dpi;
                    glyphText = new FormattedText(Glyph, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(Theme.Icons, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), h * 0.58, Ink, dpi);
                }
                var t = glyphText;
                d.DrawText(t, new Point(r + 1 - t.Width / 2, r - t.Height / 2));
            }
            void Move(MouseEventArgs e) { Value = Math.Max(0, Math.Min(1, (e.GetPosition(this).X - ActualHeight / 2) / Math.Max(1, ActualWidth - ActualHeight))); }
            protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e) { e.Handled = true; CaptureMouse(); Move(e); }
            protected override void OnMouseMove(MouseEventArgs e) { if (IsMouseCaptured) Move(e); }
            protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
        }

        // ---------------------------------------------------------------- windows

        // Creates a hidden, non-layered, never-activated topmost window with acrylic.
        static HwndSource Overlay(string name, int x, int y, int w, int h, FrameworkElement root, MonitorInfo m, uint abgr, HwndSourceHook hook)
        {
            var s = new HwndSource(new HwndSourceParameters(name)
            {
                PositionX = x, PositionY = y, Width = w, Height = h, WindowStyle = unchecked((int)0x80000000),
                ExtendedWindowStyle = (int)(Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | 0x8) // topmost
            });
            try
            {
                s.AddHook(hook);
                s.CompositionTarget.BackgroundColor = Colors.Transparent;
                Native.MakeOverlay(s.Handle, false);
                int yes = 1; Native.DwmSetWindowAttribute(s.Handle, 12, ref yes, 4); // stay visible during "peek at desktop"
                // Correct whether or not WPF runs per-monitor aware in this process.
                double k = m.Scale / s.CompositionTarget.TransformToDevice.M11;
                if (Math.Abs(k - 1) > 0.001) root.LayoutTransform = new ScaleTransform(k, k);
                var back = new Border { Child = root, Background = Brushes.Transparent, UseLayoutRounding = true, SnapsToDevicePixels = true };
                TextOptions.SetTextRenderingMode(back, TextRenderingMode.Grayscale); // ClearType fringes over a translucent window
                if (!Native.EnableAcrylic(s.Handle, abgr)) back.Background = Theme.Panel;
                s.RootVisual = back;
                return s;
            }
            catch { s.Dispose(); throw; }
        }

        // An icon of another program. It gets the clicks as they are: many tell a press from a release and a double click from two.
        class TrayButton : BarButton
        {
            public TrayIcon Icon; readonly System.Windows.Controls.Image image; bool down, left, moving; Point from; readonly TranslateTransform shift = new TranslateTransform();
            // Pulled with the left button it goes along with the mouse, and Bar says where it has come to: Moving(this, place, dropped).
            public Action<TrayButton, Point?, bool> Moving;
            void EndMove(Point? at) { if (!moving) return; moving = false; shift.X = shift.Y = 0; Opacity = 1; Panel.SetZIndex(this, 0); if (Moving != null) Moving(this, at, true); }
            public TrayButton(TrayIcon i) : base(new System.Windows.Controls.Image { Width = 16, Height = 16, Stretch = Stretch.Uniform }, "", 5)
            {
                image = (System.Windows.Controls.Image)((Border)Content).Child; RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.HighQuality); Show(i);
                Click += delegate { Icon.Mouse(false, true, false); Icon.Mouse(false, false, false); }; // by a screen reader; the mouse does not come here
                PreviewMouseDown += delegate (object s, MouseButtonEventArgs e) { if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return; e.Handled = true; down = true; left = e.ChangedButton == MouseButton.Left; from = e.GetPosition(null); Dismiss(); Place(); Icon.Mouse(!left, true, e.ClickCount == 2); if (left) CaptureMouse(); };
                RenderTransform = shift; PreviewMouseMove += delegate (object s, MouseEventArgs e)
                {
                    if (!down || !left || !IsMouseCaptured) return; Point p = e.GetPosition(null); if (e.LeftButton != MouseButtonState.Pressed) { ReleaseMouseCapture(); return; }
                    if (!moving) { if (Math.Abs(p.X - from.X) < 6 && Math.Abs(p.Y - from.Y) < 12) return; moving = true; Opacity = 0.75; Panel.SetZIndex(this, 1); }
                    shift.X = p.X - from.X; if (Moving != null) Moving(this, p, false);
                };
                LostMouseCapture += delegate { EndMove(null); };
                PreviewMouseUp += delegate (object s, MouseButtonEventArgs e) { if (e.ChangedButton != MouseButton.Left && e.ChangedButton != MouseButton.Right) return; e.Handled = true; if (moving) { if (e.ChangedButton == MouseButton.Left) { EndMove(e.GetPosition(null)); down = false; ReleaseMouseCapture(); } return; } bool was = down; down = false; if (IsMouseCaptured) { ReleaseMouseCapture(); was &= IsMouseOver; } if (was) Icon.Mouse(e.ChangedButton == MouseButton.Right, false, false); };
                MouseEnter += delegate { Place(); Icon.Over(); }; MouseLeave += delegate { if (!IsMouseCaptured) down = false; };
            }
            public void Show(TrayIcon i)
            {
                if (Icon == null || Icon.Image != i.Image) image.Source = Adapt(i.Image);
                Icon = i; if (AutomationProperties.GetName(this) != i.Tip) { AutomationProperties.SetName(this, i.Tip); ToolTip = i.Tip == "" ? null : i.Tip; }
            }
            // Some apps supply a white glyph even on a light bar. Only tint a one-colour mask, never a badge or a full icon.
            static BitmapSource Adapt(BitmapSource source)
            {
                if (source == null || source.PixelWidth > 256 || source.PixelHeight > 256) return source;
                try
                {
                    int w = source.PixelWidth, h = source.PixelHeight; var p = new byte[w * h * 4]; bool clear = false, light = Theme.Light;
                    var mask = source.Format == PixelFormats.Bgra32 ? source : new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0); mask.CopyPixels(p, w * 4, 0);
                    for (int i = 0; i < p.Length; i += 4)
                    {
                        if (p[i + 3] < 32) { clear = true; continue; }
                        int lo = Math.Min(p[i], Math.Min(p[i + 1], p[i + 2])), hi = Math.Max(p[i], Math.Max(p[i + 1], p[i + 2]));
                        if (hi - lo > 16 || (light ? lo < 200 : hi > 55)) return source;
                    }
                    if (!clear) return source;
                    var ink = ((SolidColorBrush)Theme.Text).Color;
                    for (int i = 0; i < p.Length; i += 4) { p[i] = ink.B; p[i + 1] = ink.G; p[i + 2] = ink.R; }
                    var b = BitmapSource.Create(w, h, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, p, w * 4); b.Freeze(); return b;
                }
                catch (Exception) { return source; }
            }
            public void Place()
            {
                if (!IsVisible || ActualWidth < 1) return; Point a = PointToScreen(new Point(0, 0)), b = PointToScreen(new Point(ActualWidth, ActualHeight)); TrayModule.Place(Icon.Key, new RECT { Left = (int)a.X, Top = (int)a.Y, Right = (int)b.X, Bottom = (int)b.Y });
            }
        }

        class Bar
        {
            public readonly ActiveApp Active; public readonly FrameworkElement Content; readonly StackPanel hidden = new StackPanel { Orientation = Orientation.Horizontal }, shown = new StackPanel { Orientation = Orientation.Horizontal }; bool behind;
            public int Lower { get { return rect.Bottom; } }
            public Action OpenNetwork;
            // more: also those the user keeps behind the arrow.
            public void Icons(List<TrayIcon> all, bool more)
            {
                bool had = behind; behind = all.Any(i => !i.Shown);
                bool layout = had != behind || !RefreshIcons(all, hidden, shown, more);
                if (layout)
                {
                    Fill(hidden, more ? all.Where(i => !i.Shown).ToList() : new List<TrayIcon>());
                    Fill(shown, all.Where(i => i.Shown).ToList());
                }
                FitTray();
                if (!layout) return;
                if (Monitor.Primary) { source.RootVisual.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(delegate { if (!closed) foreach (var p in new[] { hidden, shown }) foreach (TrayButton b in p.Children) b.Place(); })); }
            }
            // Most updates change just one image or tooltip. In that case keep the existing
            // buttons, mouse capture and hit positions on each monitor.
            static bool RefreshIcons(List<TrayIcon> all, StackPanel hidden, StackPanel shown, bool more)
            {
                int left = 0, right = 0;
                foreach (var icon in all)
                {
                    if (!icon.Shown && !more) continue;
                    var panel = icon.Shown ? shown : hidden;
                    int i = icon.Shown ? right++ : left++;
                    if (i >= panel.Children.Count) return false;
                    var b = (TrayButton)panel.Children[i];
                    if (b.Icon == icon) continue;
                    if (b.Icon.Key != icon.Key) return false;
                    b.Show(icon);
                }
                return left == hidden.Children.Count && right == shown.Children.Count;
            }
            // An icon is being pulled: the arrow and what is behind it show, so that there is somewhere to pull it to. Left of the arrow is behind it, right of it beside the clock; off the bar means away, as on a Mac.
            bool carrying, wasMore; readonly MenuBarModule owner;
            void Carry(TrayButton b, Point? at, bool dropped)
            {
                if (!carrying && !dropped) { carrying = true; wasMore = owner.more; owner.more = true; owner.UpdateTray(); }
                bool stay = b.Icon.Shown; Point c = chevron.TranslatePoint(new Point(chevron.ActualWidth / 2, 0), (UIElement)source.RootVisual); if (at != null) stay = at.Value.Y <= BarHeight * Monitor.Scale * 2.5 && at.Value.X > c.X;
                if (!dropped) { ChevronIcon.Foreground = stay != b.Icon.Shown ? (Brush)Theme.Accent : Theme.Text; return; }
                carrying = false; ChevronIcon.Foreground = Theme.Text; owner.more = wasMore || at != null && !stay && b.Icon.Shown; // one sees where it has gone
                if (stay != b.Icon.Shown) TrayModule.Move(b.Icon, stay); owner.UpdateTray();
            }
            void Fill(StackPanel p, List<TrayIcon> want)
            {
                for (int i = p.Children.Count - 1; i >= 0; i--) if (!want.Any(w => w.Key == ((TrayButton)p.Children[i]).Icon.Key)) p.Children.RemoveAt(i);
                for (int i = 0; i < want.Count; i++)
                {
                    var b = p.Children.OfType<TrayButton>().FirstOrDefault(x => x.Icon.Key == want[i].Key); if (b == null) b = new TrayButton(want[i]) { Moving = Carry }; else b.Show(want[i]);
                    if (p.Children.IndexOf(b) != i) { p.Children.Remove(b); p.Children.Insert(i, b); }
                }
            }
            public MonitorInfo Monitor { get; private set; } public bool Visible { get; private set; }
            public readonly MacText AppLabel, LayoutLabel, ClockLabel, VolumeIcon, NetIcon, BatteryIcon, BatteryLabel, ChevronIcon;
            public readonly BarButton App, Volume, Network, Centre; public readonly FrameworkElement Battery;
            readonly StackPanel readings = new StackPanel { Orientation = Orientation.Horizontal };
            public readonly BarButton PlaceMark; readonly MacText moon, news; readonly Border newsPill;
            readonly BarButton devices, weather; readonly MacText degrees = Label("", 13); readonly WeatherIcon sky = new WeatherIcon(Sky.Few, true, 18, true); public readonly BarButton MicMark; public readonly MacText MicIcon;
            readonly HwndSource source; readonly AppBar appbar; readonly BarButton chevron, search; RECT rect; bool closed;

            public Bar(MenuBarModule o, MonitorInfo m)
            {
                owner = o; Monitor = m; Active = new ActiveApp(m.Handle); Active.Changed += delegate { AppLabel.Text = Active.Name; App.IsEnabled = Active.Window != IntPtr.Zero; };
                var root = new DockPanel { LastChildFill = false, Background = Brushes.Transparent }; Content = root;
                var left = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 0, 0) };
                var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 8, 0) };
                DockPanel.SetDock(left, Dock.Left); DockPanel.SetDock(right, Dock.Right); root.Children.Add(right); root.Children.Add(left);

                var logo = new BarButton(Logo(22), "Меню системы", 7); Menu(o, logo, delegate { return o.MenuContent(o.LogoMenu()); }); left.Children.Add(logo);
                AppLabel = Label("", 13, FontWeights.Bold); AppLabel.MaxWidth = 320; AppLabel.TextTrimming = TextTrimming.CharacterEllipsis; AppLabel.TipWhenTrimmed = true;
                App = new BarButton(AppLabel, "Меню программы", 9); Menu(o, App, delegate { return o.MenuContent(o.AppMenu(this)); }); left.Children.Add(App); AppLabel.Text = Active.Name; App.IsEnabled = false;

                ChevronIcon = Glyph("\uE70D", 10); chevron = new BarButton(ChevronIcon, "Остальные значки", 6); right.Children.Add(hidden); right.Children.Add(chevron); right.Children.Add(shown);
                chevron.Click += delegate { o.CloseFlyout(); if (Features.Active("tray") && !Taskbar.Peeking) { o.more = !o.more; TrayModule.Sort(); o.UpdateTray(); } else Taskbar.TogglePeek(); };
                MicIcon = Glyph("\uE720", 13); MicIcon.Foreground = Theme.OnAccent; MicMark = new BarButton(new Border { Child = MicIcon, Background = Recording, CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 1), Height = 18, VerticalAlignment = VerticalAlignment.Center }, "Микрофон используется", 5) { Visibility = Visibility.Collapsed };
                Menu(o, MicMark, delegate { return o.MenuContent(o.MicMenu()); }); right.Children.Add(MicMark);
                var pin = Glyph("\uE707", 12); pin.Foreground = Theme.OnAccent; PlaceMark = new BarButton(new Border { Child = pin, Background = Placing, CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 1, 5, 1), Height = 18, VerticalAlignment = VerticalAlignment.Center }, "Местоположение используется", 5) { Visibility = Visibility.Collapsed };
                Menu(o, PlaceMark, delegate { return o.MenuContent(o.PlaceMenu()); }); right.Children.Add(PlaceMark);
                var now = new StackPanel { Orientation = Orientation.Horizontal }; now.Children.Add(sky); degrees.Margin = new Thickness(5, 0, 0, 0); now.Children.Add(degrees); weather = new BarButton(now, "Погода", 7); right.Children.Add(weather);
                Menu(o, weather, delegate { WeatherService.Hurry(true); return o.weatherPanel = o.WeatherPanel(); });
                LayoutLabel = Label("", 12, FontWeights.SemiBold); LayoutLabel.MinWidth = 20; LayoutLabel.TextAlignment = TextAlignment.Center;
                var layout = new BarButton(LayoutLabel, "Раскладка клавиатуры"); Action list = delegate { o.ToggleRight(this, layout, o.LayoutMenu); }, next = delegate { o.CloseFlyout(); WinKey(0x20); };
                layout.Click += delegate { (Features.Config.LayoutList ? list : next)(); }; Right(layout, delegate { (Features.Config.LayoutList ? next : list)(); }); right.Children.Add(layout);
                VolumeIcon = Glyph("", 15); Volume = new BarButton(VolumeIcon, "Громкость"); Menu(o, Volume, o.VolumePanel); Right(Volume, delegate { o.ToggleRight(this, Volume, delegate { return o.MenuContent(o.VolumeMenu()); }); }); right.Children.Add(Volume);
                NetIcon = Glyph("", 15); Network = new BarButton(NetIcon, "Сеть"); Menu(o, Network, delegate { return new NetworkPanel(o.CloseFlyout, delegate { if (o.flyout != null) o.flyout.Fit(); }, m.Bounds.Height / m.Scale - BarHeight - 18).View; }); Right(Network, delegate { o.ToggleRight(this, Network, delegate { return o.MenuContent(o.NetworkMenu()); }); }); right.Children.Add(Network);
                devices = new BarButton(readings, "Заряд устройств", 7);
                Menu(o, devices, delegate { o.peripherals.Inspect(); return o.powerPanel = new Border { Child = PowerView.Panel(o.peripherals.Items, m.Bounds.Height / m.Scale - BarHeight - 18) }; });
                right.Children.Add(devices);
                BatteryIcon = Glyph("", 17); BatteryLabel = Label("", 12); BatteryLabel.Margin = new Thickness(0, 0, 5, 0);
                var bat = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(8, 0, 8, 0), Visibility = Visibility.Collapsed }; bat.Children.Add(BatteryLabel); bat.Children.Add(BatteryIcon); Battery = bat; right.Children.Add(bat);
                search = new BarButton(Glyph("\uE721", 13), "Поиск"); search.Click += delegate { o.CloseFlyout(); SpotlightModule.Toggle(Monitor); }; right.Children.Add(search);
                Centre = new BarButton(ControlCentreIcon(), "Пункт управления"); right.Children.Add(Centre);
                Action centre = delegate { o.Toggle(this, Centre, delegate { return o.CentrePanel(Monitor); }); }; // switched off, the button opens the Windows panel
                Centre.Click += delegate { if (Features.Active("cc")) centre(); else { o.CloseFlyout(); WinKey(0x41); } };
                Centre.MouseEnter += delegate { if (Features.Active("cc")) o.HoverMenu(Centre, centre); };
                ClockLabel = Label(""); moon = Glyph("\uE708", 13); moon.Margin = new Thickness(0, 0, 6, 0); moon.Visibility = Visibility.Collapsed; news = Label("", 10.5, FontWeights.Bold); news.Foreground = Theme.OnAccent; news.HorizontalAlignment = HorizontalAlignment.Center;
                newsPill = new Border { Child = news, Background = Theme.Selection, CornerRadius = new CornerRadius(8), Height = 16, MinWidth = 16, Padding = new Thickness(4, 0, 4, 0), Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
                var time = new StackPanel { Orientation = Orientation.Horizontal }; time.Children.Add(moon); time.Children.Add(ClockLabel); time.Children.Add(newsPill); var clock = Clock = new BarButton(time, "Дата и время"); Right(clock, delegate { o.ToggleRight(this, clock, delegate { return o.MenuContent(o.ClockMenu()); }); }); clock.Click += delegate { o.CloseFlyout(); if (Features.Active("notes")) NotesModule.Toggle(Monitor); else WinKey(0x4E); }; right.Children.Add(clock);

                root.MouseDown += delegate { o.CloseFlyout(); }; // an empty part of the bar
                source = Overlay("MacShellBar", m.Bounds.Left, m.Bounds.Top, m.Bounds.Width, Thickness, root, m, Theme.Acrylic(Theme.BarTint),
                    delegate (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) { return o.BarProc(this, msg, w, l, ref handled); });
                appbar = new AppBar(source.Handle, AppBar.Top);
                Fit();
            }
            int Thickness { get { return (int)Math.Round(BarHeight * Monitor.Scale); } }

            void Menu(MenuBarModule o, BarButton b, Func<FrameworkElement> content)
            {
                Action toggle = delegate { o.Toggle(this, b, content); };
                b.ClickMode = ClickMode.Press; b.Click += delegate { toggle(); }; if (b == Network) OpenNetwork = toggle;
                b.MouseEnter += delegate { o.HoverMenu(b, toggle); };
            }

            public readonly BarButton Clock;
            static void Right(BarButton b, Action run) { b.PreviewMouseRightButtonDown += delegate (object s, MouseButtonEventArgs e) { e.Handled = true; run(); }; }
            // Beside the clock: "Do Not Disturb", and how many notifications have come since the centre was last open.
            public void ShowMarks(int count, bool quiet)
            {
                moon.Visibility = quiet ? Visibility.Visible : Visibility.Collapsed; newsPill.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed; news.Text = count > 99 ? "99+" : count.ToString(CultureInfo.InvariantCulture); newsPill.Opacity = quiet ? 0.6 : 1;
                AutomationProperties.SetHelpText(Clock, string.Join(", ", new[] { quiet ? "Не беспокоить" : null, count > 0 ? "новых уведомлений: " + count : null }.Where(s => s != null)));
            }
            static readonly Tone Placing = Theme.Duo(0xFF0B62C4, 0xFF0B62C4);
            static readonly Tone Recording = Theme.Duo(0xFFC25A00, 0xFFC25A00);
            public void ShowWeather()
            {
                weather.Visibility = Features.Active("weather") ? Visibility.Visible : Visibility.Collapsed; var f = WeatherService.Now; bool city = WeatherService.Place != null; degrees.Text = f != null ? Forecast.Degrees(f.Temp) : city ? "—" : ""; degrees.Visibility = city ? Visibility.Visible : Visibility.Collapsed;
                if (f != null) sky.Show(Forecast.Kind(f.Code), f.Day); else sky.Show(Sky.Few, true); sky.Opacity = degrees.Opacity = f != null && f.Old ? Theme.DisabledOpacity : 1;
                AutomationProperties.SetHelpText(weather, f == null ? city ? "Нет данных" : "Город не выбран" : Forecast.Words(f.Code) + ", " + Forecast.Degrees(f.Temp));
            }
            public void ShowPower(Peripheral[] items)
            {
                devices.Visibility = items.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                PowerView.Fill(readings, items, Monitor.Bounds.Width / Monitor.Scale < 1250 ? 2 : 3);
                string description = string.Join("\n", items.Select(p => p.Name + "  " + p.Status));
                devices.ToolTip = description;
                AutomationProperties.SetHelpText(devices, description);
            }

            // Shows the buttons of the functions that are on.
            public void Fit()
            {
                ShowWeather(); FitTray();
                search.Visibility = Features.Active("spot") ? Visibility.Visible : Visibility.Collapsed;
                Centre.ClickMode = Features.Active("cc") ? ClickMode.Press : ClickMode.Release;
            }
            void FitTray()
            {
                bool tray = Features.Active("tray") && !Taskbar.Peeking; ChevronIcon.Text = tray ? (hidden.Children.Count > 0 ? "\uE76C" : "\uE76B") : Taskbar.Peeking ? "\uE70E" : "\uE70D"; chevron.Visibility = (tray ? behind || carrying : Taskbar.Managed) ? Visibility.Visible : Visibility.Collapsed;
            }

            // Reserves the edge and moves there. Repeated calls change nothing unless the shell grants another place.
            public void Place()
            {
                if (closed) return;
                RECT r = appbar.Reserve(Monitor, Thickness + (int)Math.Round(AppBar.Gap * Monitor.Scale)); r.Bottom = r.Top + Thickness;
                if (r.Left == rect.Left && r.Top == rect.Top && r.Right == rect.Right && r.Bottom == rect.Bottom) return;
                rect = r;
                Native.SetWindowPos(source.Handle, Native.HWND_TOPMOST, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE);
            }
            // The displays were reported anew, this one is as it was.
            public void Stay(MonitorInfo m) { Monitor = m; Active.On = m.Handle; rect = new RECT(); Place(); ApplyVisibility(); }
            public void Reregister()
            {
                // TaskbarCreated also comes without a restart; releasing first keeps Core's "registered" flag true to life.
                appbar.Release(); appbar.Forget(); rect = new RECT(); Place();
            }
            public void ApplyVisibility()
            {
                bool show = !Shell.IsFullscreen(Monitor) || StartModule.BarOn(Monitor); if (show == Visible) return;
                Visible = show;
                if (Visible) Native.SetWindowPos(source.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                else Native.ShowWindow(source.Handle, Native.SW_HIDE);
            }
            public bool Owns(IntPtr h) { return h == source.Handle || Content.IsMouseCaptureWithin; }
            public bool Hit(POINT p) { return p.X >= rect.Left && p.X < rect.Right && p.Y >= rect.Top && p.Y < rect.Bottom; }
            public void Close() { if (closed) return; closed = true; Visible = false; try { appbar.Release(); } finally { source.Dispose(); } }
        }

        // A menu or panel under a bar button.
        internal class Flyout
        {
            public readonly MonitorInfo Monitor;
            HwndSource source; DispatcherTimer poll; readonly FrameworkElement content; RECT rect; bool hotkey, closed;
            readonly Func<POINT, bool> onBar; readonly Action close;
            static readonly int[] Buttons = { 1, 2, 4, 5, 6 }; readonly bool[] down = new bool[Buttons.Length];

            public Flyout(MonitorInfo m, FrameworkElement content, FrameworkElement owner, Func<POINT, bool> onBar, Action close)
            {
                Monitor = m; this.content = content; this.onBar = onBar; this.close = close;
                try { Open(m, owner); } catch { Close(); throw; }
            }
            void Open(MonitorInfo m, FrameworkElement owner)
            {
                Point a = owner.PointToScreen(new Point(0, 0)), b = owner.PointToScreen(new Point(0, owner.ActualHeight));
                source = Overlay("MacShellMenu", (int)a.X, (int)b.Y, 10, 10, content, m, Theme.Acrylic(Theme.Glass), Proc);
                source.CompositionTarget.RenderMode = RenderMode.SoftwareOnly; // every window drawn by the graphics card leaves 4 handles behind after closing; a menu opens often
                Win.Round(source.Handle);
                var root = (FrameworkElement)source.RootVisual;
                root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Matrix t = source.CompositionTarget.TransformToDevice;
                int w = (int)Math.Ceiling(root.DesiredSize.Width * t.M11), h = (int)Math.Ceiling(root.DesiredSize.Height * t.M22), gap = (int)Math.Round(6 * m.Scale);
                int x = Math.Max(m.Bounds.Left + gap, Math.Min((int)a.X, m.Bounds.Right - w - gap)), y = (int)b.Y + gap;
                rect = new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
                Native.SetWindowPos(source.Handle, Native.HWND_TOPMOST, x, y, w, h, Native.SWP_NOACTIVATE);
                Motion.Menu.Play(content);
                root.UpdateLayout();
                Native.SetWindowPos(source.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
                hotkey = Win.RegisterHotKey(source.Handle, 1, 0x4000, 0x1B); // Esc closes the menu and does not reach the app below
                for (int i = 0; i < Buttons.Length; i++) down[i] = (Win.GetAsyncKeyState(Buttons[i]) & 0x8000) != 0;
                Win.GetAsyncKeyState(0x1B);
                poll = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) }; poll.Tick += delegate { Poll(); }; poll.Start();
            }
            public bool Owns(IntPtr h) { return h == source.Handle || content.IsMouseCaptureWithin; }
            // The content has another height now.
            public void Fit()
            {
                var root = (FrameworkElement)source.RootVisual; if (root == null) return;
                root.UpdateLayout(); root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                int h = (int)Math.Ceiling(root.DesiredSize.Height * source.CompositionTarget.TransformToDevice.M22);
                if (h != rect.Height) { rect.Bottom = rect.Top + h; Native.SetWindowPos(source.Handle, IntPtr.Zero, 0, 0, rect.Width, h, Native.SWP_NOMOVE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE); }
                Matrix t = source.CompositionTarget.TransformFromDevice; var size = new Size(rect.Width * t.M11, rect.Height * t.M22);
                root.Measure(size); root.Arrange(new Rect(size)); root.UpdateLayout(); // the measuring above must not stay
            }
            IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
            {
                if (msg == 0x21) { handled = true; return new IntPtr(3); }
                if (msg == 0x312) { handled = true; source.Dispatcher.BeginInvoke(new Action(delegate { if (!closed) close(); })); }
                return IntPtr.Zero;
            }
            void Poll()
            {
                bool pressed = false;
                for (int i = 0; i < Buttons.Length; i++)
                {
                    int s = Win.GetAsyncKeyState(Buttons[i]); bool d = (s & 0x8000) != 0;
                    if (!down[i] && (d || (s & 1) != 0)) pressed = true; // the low bit catches clicks shorter than the interval
                    down[i] = d;
                }
                if (!hotkey && (Win.GetAsyncKeyState(0x1B) & 0x8001) != 0) { close(); return; }
                if (!pressed) return;
                POINT p; Native.GetCursorPos(out p);
                if (p.X >= rect.Left && p.X < rect.Right && p.Y >= rect.Top && p.Y < rect.Bottom) return;
                if (!onBar(p)) close(); // the bar handles its own clicks
            }
            public void Close()
            {
                if (closed) return; closed = true;
                if (poll != null) poll.Stop();
                if (hotkey) Win.UnregisterHotKey(source.Handle, 1);
                var cleanup = content.Tag as Action; if (cleanup != null) Try("panel cleanup", cleanup);
                if (source == null) return;
                Native.ShowWindow(source.Handle, Native.SW_HIDE);
                source.Dispatcher.BeginInvoke(new Action(source.Dispose)); // may be inside this window's own click event
            }
        }

        // ---------------------------------------------------------------- active application

        class ActiveApp
        {
            public event Action Changed;
            public string Name = "Проводник"; public IntPtr Window; // zero for the desktop
            public IntPtr On; IntPtr last; int seq; // On: the monitor
            public ActiveApp(IntPtr monitor) { On = monitor; }
            static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // Shell surfaces that take focus for a moment; the app below stays "active", as on macOS.
            static readonly HashSet<string> Hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "StartMenuExperienceHost.exe", "SearchHost.exe", "ShellExperienceHost.exe", "ShellHost.exe", "TextInputHost.exe", "LockApp.exe" };
            static readonly HashSet<string> Transient = new HashSet<string> { "ForegroundStaging", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskListThumbnailWnd", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" };

            public static bool Passing(IntPtr h, string cls)
            {
                if (Transient.Contains(cls)) return true; uint pid; Native.GetWindowThreadProcessId(h, out pid); string path = Native.ProcessPath(pid); return path != null && Hosts.Contains(System.IO.Path.GetFileName(path));
            }
            bool Here(IntPtr h) { return h != IntPtr.Zero && Native.IsWindowVisible(h) && !Native.IsIconic(h) && !Shell.Cloaked(h) && Native.MonitorFromWindow(h, 2) == On; }
            // The first window here that has a place in the taskbar; the rules of Shell.Windows without asking for its program.
            IntPtr Topmost()
            {
                IntPtr found = IntPtr.Zero; uint me = GapsNative.GetCurrentProcessId();
                Native.EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (!Here(h)) return true; long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64(); bool app = (ex & Native.WS_EX_APPWINDOW) != 0;
                    if ((ex & (Native.WS_EX_TOOLWINDOW | Native.WS_EX_TRANSPARENT)) != 0 || (!app && (Native.GetWindow(h, 4) != IntPtr.Zero || (ex & Native.WS_EX_NOACTIVATE) != 0))) return true;
                    uint pid; Native.GetWindowThreadProcessId(h, out pid); string c = Native.Class(h); if (pid == me || c == "Progman" || c == "WorkerW" || Native.Text(h).Length == 0) return true; found = h; return false;
                }, IntPtr.Zero); return found;
            }
            // front: the active window is on this monitor. Without one, the topmost window here.
            public void Refresh(bool front)
            {
                IntPtr h = Shell.Foreground; string cls = h == IntPtr.Zero ? "" : Native.Class(h);
                if (front && (cls == "Progman" || cls == "WorkerW")) { last = IntPtr.Zero; Set("Проводник", IntPtr.Zero); return; }
                if (!front || cls == "" || !Here(h) || Passing(h, cls))
                {
                    h = last; if (!Here(h)) h = Topmost();
                    if (h == IntPtr.Zero) { last = h; Set("Проводник", h); return; } cls = Native.Class(h);
                }
                uint pid; Native.GetWindowThreadProcessId(h, out pid);
                string path = Native.ProcessPath(pid), exe = path == null ? null : System.IO.Path.GetFileName(path);
                last = h;
                if (string.Equals(exe, "explorer.exe", StringComparison.OrdinalIgnoreCase))
                { Set("Проводник", cls == "CabinetWClass" || cls == "ExploreWClass" ? h : IntPtr.Zero); return; }

                string title = Native.Text(h), key = path, aumid = null;
                if (string.Equals(exe, "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
                {
                    aumid = Shell.WindowAumid(h); path = null;
                    IntPtr core = Native.FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null);
                    if (core != IntPtr.Zero) { uint p; Native.GetWindowThreadProcessId(core, out p); path = Native.ProcessPath(p); }
                    key = aumid ?? path;
                }
                string known;
                if (key == null) { Set(title.Length > 0 ? title : "Программа", h); return; }
                if (names.TryGetValue(key, out known)) { Set(known ?? (title.Length > 0 ? title : System.IO.Path.GetFileNameWithoutExtension(path ?? key)), h); return; }
                Set(Name, IntPtr.Zero); // Until the new name arrives the menu must not act on the previous window.
                int mine = seq; var d = Dispatcher.CurrentDispatcher;
                Task.Run(delegate
                {
                    string n = null; try { n = Resolve(path, aumid); } catch (Exception e) { Log.Error("bar name", e); }
                    d.BeginInvoke(new Action(delegate { names[key] = n; if (mine == seq) Refresh(Shell.Foreground == h); }));
                });
            }
            void Set(string n, IntPtr w) { seq++; if (n == Name && w == Window) return; Name = n; Window = w; if (Changed != null) Changed(); }

            // The name the Start menu shows for packaged apps, FileDescription for the rest.
            static string Resolve(string path, string aumid)
            {
                string n = aumid == null ? null : StartName(aumid);
                if (n == null && path != null)
                {
                    int i = path.IndexOf("\\WindowsApps\\", StringComparison.OrdinalIgnoreCase);
                    if (i >= 0)
                    {
                        string dir = path.Substring(i + 13).Split('\\')[0]; int a = dir.IndexOf('_'), b = dir.LastIndexOf('_'); // name_version_arch_resource_publisher
                        if (a > 0 && b > a) n = StartName(dir.Substring(0, a) + dir.Substring(b) + "!App");
                    }
                    if (n == null) n = FileVersionInfo.GetVersionInfo(path).FileDescription;
                }
                if (n == null) return null;
                n = n.Trim(); if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                return n.Length == 0 ? null : n;
            }
            static string StartName(string aumid)
            {
                Guid iid = typeof(IBarShellItem).GUID; IBarShellItem item; IntPtr p;
                if (Win.SHCreateItemFromParsingName("shell:AppsFolder\\" + aumid, IntPtr.Zero, ref iid, out item) != 0 || item == null) return null;
                try { if (item.GetDisplayName(0, out p) != 0) return null; try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
                finally { Marshal.ReleaseComObject(item); }
            }
        }

        static class SystemInfo
        {
            static string Reg(string key, string name) { return Convert.ToString(Registry.GetValue("HKEY_LOCAL_MACHINE\\" + key, name, null)); }
            public static string Windows()
            {
                const string k = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
                string name = Reg(k, "ProductName"), build = Reg(k, "CurrentBuild"); int b; int.TryParse(build, out b);
                if (b >= 22000) name = name.Replace("Windows 10", "Windows 11");
                return name + " " + Reg(k, "DisplayVersion") + "\nсборка " + build + "." + Reg(k, "UBR");
            }
            public static string Cpu() { return string.Join(" ", Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString").Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)); }
            public static string Memory()
            {
                ulong kb; return Win.GetPhysicallyInstalledSystemMemory(out kb) ? Math.Round(kb / 1048576.0) + " ГБ" : "неизвестно";
            }
            public static string Gpu()
            {
                var names = new List<string>(); var d = new Win.DISPLAY_DEVICE { Size = Marshal.SizeOf(typeof(Win.DISPLAY_DEVICE)) };
                for (uint i = 0; Win.EnumDisplayDevices(null, i, ref d, 0); i++) if ((d.Flags & 1) != 0 && !names.Contains(d.Name)) names.Add(d.Name);
                return names.Count == 0 ? "неизвестно" : string.Join("\n", names);
            }
        }

        // ---------------------------------------------------------------- sound

        // The default output device. All state lives on the UI thread; COM callbacks only post to it.
        internal class Audio
        {
            public event Action Changed;
            public bool Present { get; protected set; } public bool Muted { get; protected set; } public double Level { get; protected set; }
            public string Id { get { return id; } }
            public event Action Devices;                             // one has been plugged in or taken out
            void PostDevices() { ui.BeginInvoke(new Action(delegate { if (running && Devices != null) Devices(); })); }
            public string DeviceName; readonly bool input; // input: the microphone. Only its level is read and set, nothing is ever recorded.
            public Audio() : this(false) { }
            public Audio(bool input) { this.input = input; DeviceName = None; }
            string None { get { return input ? "Нет микрофона" : "Нет устройства вывода"; } }
            Dispatcher ui; DispatcherTimer attach; bool running;
            IBarDeviceEnumerator devices; IBarEndpointVolume volume; IBarDevice device; string id;
            DeviceEvents deviceEvents; VolumeEvents volumeEvents; // referenced here while COM holds them
            Guid context = Guid.NewGuid();

            public void Start(Dispatcher d)
            {
                ui = d; running = true;
                attach = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) }; attach.Tick += delegate { attach.Stop(); Attach(); };
                Attach();
            }
            public void Stop() { running = false; if (attach != null) attach.Stop(); Detach(); DropDevices(); }

            void Attach()
            {
                if (!running) return;
                Detach();
                try
                {
                    if (devices == null)
                    {
                        devices = (IBarDeviceEnumerator)new BarDeviceEnumerator();
                        deviceEvents = new DeviceEvents(this); Marshal.ThrowExceptionForHR(devices.RegisterEndpointNotificationCallback(deviceEvents));
                    }
                    int hr = devices.GetDefaultAudioEndpoint(input ? 1 : 0, 1, out device);
                    if (hr == 0 && device != null)
                    {
                        object o; Guid iid = typeof(IBarEndpointVolume).GUID;
                        Marshal.ThrowExceptionForHR(device.Activate(ref iid, 23, IntPtr.Zero, out o)); volume = (IBarEndpointVolume)o;
                        volumeEvents = new VolumeEvents(this); Marshal.ThrowExceptionForHR(volume.RegisterControlChangeNotify(volumeEvents));
                        device.GetId(out id); DeviceName = FriendlyName(device) ?? (input ? "Микрофон" : "Устройство вывода"); Read(); Present = true;
                    }
                    else if (hr != unchecked((int)0x80070490)) Marshal.ThrowExceptionForHR(hr); // anything but "not found"
                }
                catch (Exception e) { Log.Error(input ? "bar: microphone unavailable, will retry" : "bar: sound unavailable, will retry", e); Detach(); DropDevices(); }
                Raise();
            }
            void Detach()
            {
                if (volume != null)
                {
                    try { if (volumeEvents != null) volume.UnregisterControlChangeNotify(volumeEvents); } catch (Exception) { } // the device may be gone
                    Marshal.ReleaseComObject(volume); volume = null;
                }
                if (device != null) { Marshal.ReleaseComObject(device); device = null; }
                volumeEvents = null; id = null; Present = false; Level = 0; Muted = false; DeviceName = None;
            }
            void DropDevices()
            {
                if (devices == null) return;
                try { devices.UnregisterEndpointNotificationCallback(deviceEvents); } catch (Exception) { }
                Marshal.ReleaseComObject(devices); devices = null; deviceEvents = null;
            }
            void Read()
            {
                float v; bool m;
                Marshal.ThrowExceptionForHR(volume.GetMasterVolumeLevelScalar(out v)); Marshal.ThrowExceptionForHR(volume.GetMute(out m));
                Level = v; Muted = m;
            }
            protected void Raise() { if (Changed != null) Changed(); }

            // Once a minute: notices a restarted audio service, whose callbacks are lost.
            public void Check()
            {
                if (!running) return;
                if (volume == null) { Attach(); return; }
                double l = Level; bool m = Muted;
                try { Read(); if (Math.Abs(l - Level) > 0.0001 || m != Muted) Raise(); } catch (Exception) { DropDevices(); Attach(); }
            }
            public virtual void SetLevel(double v)
            {
                if (volume == null) return;
                v = Math.Max(0, Math.Min(1, v));
                try
                {
                    Marshal.ThrowExceptionForHR(volume.SetMasterVolumeLevelScalar((float)v, ref context)); Level = v;
                    if (Muted && v > 0 && !input) { volume.SetMute(false, ref context); Muted = false; } // a microphone that is off stays off until the user says so
                }
                catch (Exception) { Reattach(); }
                Raise();
            }
            public void Step(double d) { SetLevel(Level + d); }
            public virtual void SetMuted(bool m)
            {
                if (volume == null) return;
                try { int hr = volume.SetMute(m, ref context); if (hr < 0) Marshal.ThrowExceptionForHR(hr); Muted = m; } catch (Exception) { Reattach(); }
                Raise();
            }
            void Reattach() { attach.Stop(); attach.Start(); }
            void PostReattach() { ui.BeginInvoke(new Action(delegate { if (running) Reattach(); })); }
            void PostState(VolumeEvents from, double level, bool muted)
            {
                ui.BeginInvoke(new Action(delegate { if (from != volumeEvents) return; Level = level; Muted = muted; Raise(); }));
            }

            internal static string FriendlyName(IBarDevice d)
            {
                IPropertyStore s; if (d.OpenPropertyStore(0, out s) != 0 || s == null) return null;
                try
                {
                    var k = new PROPERTYKEY { Fmt = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), Pid = 14 }; PROPVARIANT v;
                    if (s.GetValue(ref k, out v) != 0) return null;
                    try { return v.Vt == 31 ? Marshal.PtrToStringUni(v.Ptr) : null; } finally { Native.PropVariantClear(ref v); }
                }
                finally { Marshal.ReleaseComObject(s); }
            }

            class VolumeEvents : IBarEndpointVolumeCallback
            {
                readonly Audio a; public VolumeEvents(Audio a) { this.a = a; }
                // AUDIO_VOLUME_NOTIFICATION_DATA: GUID context, BOOL muted, float master, ...
                public int OnNotify(IntPtr p)
                {
                    if (p == IntPtr.Zero) return 0;
                    bool m = Marshal.ReadInt32(p, 16) != 0; float v = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(p, 20)), 0);
                    a.PostState(this, v, m); return 0;
                }
            }
            class DeviceEvents : IBarNotificationClient
            {
                readonly Audio a; public DeviceEvents(Audio a) { this.a = a; }
                public int OnDeviceStateChanged(string id, uint state) { if (id == a.id || a.id == null) a.PostReattach(); a.PostDevices(); return 0; }
                public int OnDeviceAdded(string id) { return 0; }
                public int OnDeviceRemoved(string id) { if (id == a.id) a.PostReattach(); return 0; }
                public int OnDefaultDeviceChanged(int flow, int role, string id) { if (flow == (a.input ? 1 : 0) && role == 1) a.PostReattach(); return 0; }
                public int OnPropertyValueChanged(string id, PROPERTYKEY key) { return 0; }
            }
        }

        // ---------------------------------------------------------------- native

        internal static void RoundWindow(IntPtr h) { Win.Round(h); }
        internal static class Win
        {
            [StructLayout(LayoutKind.Sequential)] public struct POWERSTATUS { public byte Ac, Flag, Percent, Saver; public int Life, Full; }
            [StructLayout(LayoutKind.Sequential)] public struct GUITHREADINFO { public int Size, Flags; public IntPtr Active, Focus, Capture, MenuOwner, MoveSize, Caret; public RECT CaretRect; }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            public struct DISPLAY_DEVICE
            {
                public int Size; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Device; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Name;
                public int Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Id; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Key;
            }
            [DllImport("kernel32.dll")] public static extern bool GetSystemPowerStatus(out POWERSTATUS s);
            [DllImport("kernel32.dll")] public static extern bool GetPhysicallyInstalledSystemMemory(out ulong kb);
            [DllImport("iphlpapi.dll")] public static extern int GetBestInterface(uint addr, out uint index);
            [DllImport("powrprof.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.U1)] public static extern bool SetSuspendState([MarshalAs(UnmanagedType.U1)] bool hibernate, [MarshalAs(UnmanagedType.U1)] bool force, [MarshalAs(UnmanagedType.U1)] bool noWake);
            [DllImport("user32.dll")] public static extern bool LockWorkStation();
            [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] public static extern bool SystemParametersInfo(uint action, uint param, ref RECT r, uint flags);
            [DllImport("user32.dll")] public static extern bool IsZoomed(IntPtr h);
            [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
            [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
            [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
            [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint thread);
            [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO i);
            [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplayDevices(string dev, uint i, ref DISPLAY_DEVICE d, uint flags);
            [DllImport("imm32.dll")] public static extern IntPtr ImmGetDefaultIMEWnd(IntPtr h);
            [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHCreateItemFromParsingName(string name, IntPtr bc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IBarShellItem item);

            // Windows 11 rounded corners with its own shadow, and a thin light border.
            public static void Round(IntPtr h) { int v = 2; Native.DwmSetWindowAttribute(h, 33, ref v, 4); v = Theme.Pick(0x00504C4C, 0x00C8C4C4); Native.DwmSetWindowAttribute(h, 34, ref v, 4); }
        }
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBarShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bc, ref Guid bhid, ref Guid iid, out IntPtr p);
        [PreserveSig] int GetParent(out IntPtr p);
        [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
    }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class BarDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBarDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr list);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IBarDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IBarDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IBarNotificationClient c);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IBarNotificationClient c);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBarDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int context, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object o);
        [PreserveSig] int OpenPropertyStore(int access, out IPropertyStore s);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out int state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBarEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IBarEndpointVolumeCallback c);
        [PreserveSig] int UnregisterControlChangeNotify(IBarEndpointVolumeCallback c);
        [PreserveSig] int GetChannelCount(out uint n);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
        [PreserveSig] int SetMasterVolumeLevelScalar(float v, ref Guid ctx);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float v);
        [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float v, ref Guid ctx);
        [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float v);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBarEndpointVolumeCallback { [PreserveSig] int OnNotify(IntPtr data); }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IBarNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PROPERTYKEY key);
    }
}
