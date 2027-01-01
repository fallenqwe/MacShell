// The panel under the network icon: Wi-Fi switch, the networks around, joining and leaving one. Lives in a MenuBarModule.Flyout, which closes it;
// nothing runs afterwards. What can be slow runs on pool threads. Names of networks and passwords never go to the log.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Windows.Devices.Radios;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace MacShell
{
    class NetworkPanel
    {
        class Net { public string Name; public int Bars; public bool Locked, Company, Known, Joined; public WiFiAvailableNetwork Found; public WiFiAdapter Adapter; }
        class Seen { public bool? On; public bool Refused; public string Wired; public List<Net> Nets = new List<Net>(); }

        static Seen last;                                           // the next panel does not open empty
        readonly Dispatcher ui = Dispatcher.CurrentDispatcher; readonly Action close, fit; readonly StackPanel list = new StackPanel(); readonly ScrollViewer scroll; readonly MacText wired, note; readonly Border knob, track; readonly MenuBarModule.FlatButton toggle; readonly DispatcherTimer again;
        bool closed, switching, reading; string busy, armed, failed, trouble; int turn;
        public readonly FrameworkElement View;

        public NetworkPanel(Action close, Action fit, double high)
        {
            this.close = close; this.fit = fit; var p = new StackPanel { Width = 300, Margin = new Thickness(5, 9, 5, 5) };
            knob = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Brushes.White, Margin = new Thickness(2) }; track = new Border { Width = 38, Height = 22, CornerRadius = new CornerRadius(11), Child = knob };
            toggle = new MenuBarModule.FlatButton(track, new Thickness(0), 11) { HoverBrush = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right }; AutomationProperties.SetName(toggle, "Wi-Fi"); toggle.Click += delegate { Switch(); };
            var head = new Grid { Margin = new Thickness(10, 0, 10, 6) }; head.Children.Add(MenuBarModule.Label("Wi-Fi", 13, FontWeights.SemiBold)); head.Children.Add(toggle); p.Children.Add(head);
            wired = MenuBarModule.Label("", 12); wired.Foreground = Theme.SubText; wired.Margin = new Thickness(10, 0, 10, 6); p.Children.Add(wired);
            note = MenuBarModule.Label("", 12); note.Foreground = Theme.SubText; note.TextWrapping = TextWrapping.Wrap; note.Margin = new Thickness(10, 0, 10, 6); p.Children.Add(note);
            scroll = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = Math.Max(120, Math.Min(420, high - 130)), Focusable = false }; p.Children.Add(scroll);
            p.Children.Add(Line()); p.Children.Add(Row(MenuBarModule.Label("Настройки сети…"), "Настройки сети…", delegate { close(); MenuBarModule.Launch("ms-settings:network"); }));
            View = p; p.Tag = new Action(delegate { closed = true; again.Stop(); });
            again = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) }; again.Tick += delegate { Read(false); }; again.Start(); Show(last ?? new Seen(), last == null); Read(true);
        }
        static FrameworkElement Line() { return new Border { Height = 1, Background = Theme.Rule, Margin = new Thickness(10, 5, 10, 5) }; }
        static MenuBarModule.FlatButton Row(FrameworkElement face, string name, Action click)
        {
            var b = new MenuBarModule.FlatButton(face, new Thickness(10, 0, 10, 0), 5) { Height = 28, HorizontalContentAlignment = HorizontalAlignment.Stretch }; AutomationProperties.SetName(b, name); b.Click += delegate { click(); }; return b;
        }

        // ---------------------------------------------------------------- reading
        void Read(bool scan)
        {
            if (closed || reading || switching) return; reading = true; int mine = ++turn;
            Task.Run(delegate
            {
                Seen s = null; try { s = Look(false); if (scan) { Post(s, false, mine); s = Look(true); } } catch (Exception e) { Log.Write("network panel: " + e.GetBaseException().GetType().Name + " " + e.GetBaseException().HResult.ToString("X")); }
                Post(s, true, mine);
            });
        }
        void Post(Seen s, bool end, int mine) { ui.BeginInvoke(new Action(delegate { if (closed || mine != turn) return; if (end) reading = false; if (s != null) last = s; if (!switching) Show(s ?? last ?? new Seen(), false); })); }
        static Seen Look(bool scan)
        {
            var s = new Seen(); foreach (var r in CcSystem.Wait(Radio.GetRadiosAsync())) if (r.Kind == RadioKind.WiFi) s.On = s.On == true || r.State == RadioState.On;
            if (MenuBarModule.NetworkKind() == "ethernet") s.Wired = "Ethernet подключён"; if (s.On != true) return s;
            if (CcSystem.Wait(WiFiAdapter.RequestAccessAsync()) != WiFiAccessStatus.Allowed) { s.Refused = true; return s; }
            var known = new HashSet<string>(); foreach (var p in NetworkInformation.GetConnectionProfiles()) if (p.IsWlanConnectionProfile) known.Add(p.ProfileName);
            foreach (var a in CcSystem.Wait(WiFiAdapter.FindAllAdaptersAsync(), 5000))
            {
                if (scan) try { a.ScanAsync().AsTask().Wait(8000); } catch (Exception) { } // the list of before is still good
                var c = CcSystem.Wait(a.NetworkAdapter.GetConnectedProfileAsync()); string now = c == null || !c.IsWlanConnectionProfile ? null : c.WlanConnectionProfileDetails.GetConnectedSsid();
                foreach (var g in a.NetworkReport.AvailableNetworks.Where(n => !string.IsNullOrWhiteSpace(n.Ssid)).GroupBy(n => n.Ssid))
                {
                    var n = g.OrderByDescending(x => x.NetworkRssiInDecibelMilliwatts).First(); if (s.Nets.Any(x => x.Name == n.Ssid)) continue; var k = n.SecuritySettings.NetworkAuthenticationType;
                    s.Nets.Add(new Net { Name = n.Ssid, Bars = n.SignalBars, Found = n, Adapter = a, Known = known.Contains(n.Ssid), Joined = n.Ssid == now, Locked = k != NetworkAuthenticationType.Open80211 && k != NetworkAuthenticationType.Owe, Company = k == NetworkAuthenticationType.Rsna || k == NetworkAuthenticationType.Wpa || k == NetworkAuthenticationType.Wpa3 || k == NetworkAuthenticationType.Wpa3Enterprise });
                }
            }
            s.Nets = s.Nets.OrderByDescending(n => n.Joined).ThenByDescending(n => n.Bars).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).ToList(); return s;
        }

        // ---------------------------------------------------------------- showing
        void Show(Seen s, bool first)
        {
            bool on = s.On == true; track.Background = on ? Theme.Accent : (Brush)Theme.SwitchOff; knob.HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left; toggle.IsEnabled = s.On != null && !switching; AutomationProperties.SetItemStatus(toggle, on ? "Включён" : "Выключен");
            note.Foreground = trouble != null ? Theme.ErrorText : Theme.SubText;
            Say(wired, s.Wired); Say(note, trouble ?? (first ? "Поиск сетей…" : s.On == null ? "Адаптер Wi-Fi недоступен" : s.Refused ? "Чтобы увидеть сети, разрешите доступ к местоположению в параметрах Windows в разделе «Конфиденциальность и безопасность»." : on && s.Nets.Count == 0 ? "Пока нет доступных сетей" : null));
            double at = scroll.VerticalOffset; list.Children.Clear(); Part("Известные сети", s.Nets.Where(n => n.Known || n.Joined)); Part(s.Nets.Any(n => n.Known || n.Joined) ? "Другие сети" : "Сети", s.Nets.Where(n => !n.Known && !n.Joined)); scroll.ScrollToVerticalOffset(at);
            if (PresentationSource.FromVisual(View) != null) fit();
        }
        static void Say(MacText t, string s) { t.Text = s ?? ""; t.Visibility = string.IsNullOrEmpty(s) ? Visibility.Collapsed : Visibility.Visible; }
        void Part(string title, IEnumerable<Net> nets)
        {
            var all = nets.ToList(); if (all.Count == 0) return; if (list.Children.Count > 0) list.Children.Add(Line());
            var t = MenuBarModule.Label(title, Theme.CaptionSize, FontWeights.SemiBold); t.Foreground = Theme.SubText; t.Margin = new Thickness(10, 2, 10, 4); list.Children.Add(t);
            foreach (var n in all)
            {
                var net = n; var g = new Grid { Height = 28 }; g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) }); g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var disc = new Grid { Width = 24, Height = 24, HorizontalAlignment = HorizontalAlignment.Left }; disc.Children.Add(new Ellipse { Fill = n.Joined ? Theme.Accent : (Brush)Theme.Inactive });
                var icon = MenuBarModule.Glyph(n.Bars >= 4 ? "\uE701" : n.Bars == 3 ? "\uE874" : n.Bars == 2 ? "\uE873" : "\uE872", 13); icon.HorizontalAlignment = HorizontalAlignment.Center; if (n.Joined) icon.Foreground = Theme.OnAccent; disc.Children.Add(icon); g.Children.Add(disc);
                var name = MenuBarModule.Label(n.Name, 13, n.Joined ? FontWeights.SemiBold : FontWeights.Normal); name.TextTrimming = TextTrimming.CharacterEllipsis; name.TipWhenTrimmed = true; Grid.SetColumn(name, 1); g.Children.Add(name);
                string s = busy == n.Name ? "Подключение…" : armed == n.Name ? "Отключиться?" : failed == n.Name ? "Ошибка подключения" : null;
                if (s != null) { var a = MenuBarModule.Label(s, Theme.CaptionSize); a.Foreground = failed == n.Name ? Theme.ErrorText : armed == n.Name ? Theme.AccentText : Theme.SubText; a.Margin = new Thickness(8, 0, 0, 0); Grid.SetColumn(a, 2); g.Children.Add(a); }
                else if (n.Locked) { var a = MenuBarModule.Glyph("\uE72E", 11); a.Foreground = Theme.SubText; Grid.SetColumn(a, 2); g.Children.Add(a); }
                list.Children.Add(Row(g, n.Name + (n.Joined ? ", подключена" : ""), delegate { Press(net); }));
            }
        }

        // ---------------------------------------------------------------- doing
        void Switch()
        {
            if (last == null || last.On == null || switching) return; bool on = last.On != true; switching = true; trouble = null; turn++; reading = false; Show(new Seen { On = on, Wired = last.Wired }, false);
            Task.Run(delegate
            {
                string bad = null; try { bad = new CcSystem().SetRadio(true, on); if (on) Thread.Sleep(1200); } catch (Exception e) { bad = "Windows не ответила"; Log.Write("network panel, switch: " + e.GetBaseException().GetType().Name); }
                ui.BeginInvoke(new Action(delegate { switching = false; if (closed) return; trouble = bad; Read(true); }));
            });
        }
        void Press(Net n)
        {
            if (busy != null) return; failed = null;
            if (n.Joined)
            {
                if (armed != n.Name) { armed = n.Name; Show(last, false); return; } // the internet goes with it
                armed = null; Task.Run(delegate { try { n.Adapter.Disconnect(); } catch (Exception e) { Log.Write("network panel, leaving: " + e.GetType().Name); } Thread.Sleep(500); ui.BeginInvoke(new Action(delegate { Read(false); })); }); return;
            }
            armed = null;
            if (n.Known) { Join(n, null, null); return; }
            if (n.Company) { close(); MenuBarModule.Launch("ms-settings:network-wifi"); return; } // a name and a certificate are needed: Windows has the form for it
            if (!n.Locked) { Join(n, null, null); return; }
            close(); Ask(n);
        }
        void Join(Net n, string password, Action<string> told)
        {
            busy = n.Name; if (!closed) Show(last, false);
            Task.Run(delegate
            {
                string bad; try { bad = n.Known ? ByProfile(n) : ByPassword(n, password); } catch (Exception e) { bad = "Не получилось"; Log.Write("network panel, joining: " + e.GetBaseException().GetType().Name); }
                ui.BeginInvoke(new Action(delegate { busy = null; failed = bad == null ? null : n.Name; if (told != null) told(bad); if (!closed) { if (last != null) Show(last, false); Read(false); } }));
            });
        }
        static string ByPassword(Net n, string password)
        {
            var c = new PasswordCredential(); if (!string.IsNullOrEmpty(password)) c.Password = password;
            var r = CcSystem.Wait(string.IsNullOrEmpty(password) ? n.Adapter.ConnectAsync(n.Found, WiFiReconnectionKind.Automatic) : n.Adapter.ConnectAsync(n.Found, WiFiReconnectionKind.Automatic, c), 30000).ConnectionStatus;
            return r == WiFiConnectionStatus.Success ? null : r == WiFiConnectionStatus.InvalidCredential ? "Пароль не подошёл" : r == WiFiConnectionStatus.Timeout ? "Сеть не ответила" : r == WiFiConnectionStatus.NetworkNotAvailable ? "Сеть пропала" : "Не получилось подключиться";
        }
        // A network Windows remembers: joined by its saved profile, the password stays with Windows.
        static string ByProfile(Net n)
        {
            IntPtr h; uint v; int e = WlanOpenHandle(2, IntPtr.Zero, out v, out h); if (e != 0) return "Не получилось";
            try
            {
                var id = n.Adapter.NetworkAdapter.NetworkAdapterId; var p = new Params { Profile = n.Name, Kind = 1 }; e = WlanConnect(h, ref id, ref p, IntPtr.Zero); if (e != 0) { Log.Write("network panel: refused, " + e); return "Не получилось"; }
                for (int i = 0; i < 30; i++) { Thread.Sleep(500); var c = CcSystem.Wait(n.Adapter.NetworkAdapter.GetConnectedProfileAsync()); if (c != null && c.IsWlanConnectionProfile && c.WlanConnectionProfileDetails.GetConnectedSsid() == n.Name) return null; } return "Сеть не ответила";
            }
            finally { WlanCloseHandle(h, IntPtr.Zero); }
        }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct Params { public int Mode; public string Profile; public IntPtr Ssid, Bssids; public int Kind; public uint Flags; } // Mode 0: by profile; Kind 1: infrastructure
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint client, IntPtr r, out uint version, out IntPtr h);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr r);
        [DllImport("wlanapi.dll")] static extern int WlanConnect(IntPtr h, ref Guid id, ref Params p, IntPtr r);

        void Ask(Net n)
        {
            var p = new StackPanel { Margin = new Thickness(22, 20, 22, 18), Width = 300 }; var t = MenuBarModule.Label("Пароль для сети «" + n.Name + "»", 14, FontWeights.SemiBold); t.TextWrapping = TextWrapping.Wrap; t.TextAlignment = TextAlignment.Center; p.Children.Add(t);
            var box = new PasswordBox { FontSize = 14, Padding = new Thickness(7, 5, 7, 5), Margin = new Thickness(0, 14, 0, 0), Background = Theme.Hover, Foreground = Theme.Text, CaretBrush = Theme.Text, BorderBrush = Theme.Stroke, MaxLength = 63 }; AutomationProperties.SetName(box, "Пароль"); p.Children.Add(box);
            var error = MenuBarModule.Label("", 12); error.Foreground = Theme.SubText; error.TextAlignment = TextAlignment.Center; error.Margin = new Thickness(0, 8, 0, 0); p.Children.Add(error);
            var row = new System.Windows.Controls.Primitives.UniformGrid { Columns = 2, Margin = new Thickness(-4, 12, -4, 0) }; var no = MenuBarModule.DialogButton("Отмена", Theme.Hover); no.IsCancel = true; var ok = MenuBarModule.DialogButton("Подключить", Theme.Selection); ok.IsDefault = true; ok.IsEnabled = false; row.Children.Add(no); row.Children.Add(ok); p.Children.Add(row);
            var w = MenuBarModule.Dialog("Wi-Fi", p); bool gone = false; w.Closing += (s, e) => { if (!no.IsEnabled) e.Cancel = true; }; w.Closed += delegate { gone = true; }; box.PasswordChanged += delegate { ok.IsEnabled = box.Password.Length >= 8; }; no.Click += delegate { w.Close(); };
            ok.Click += delegate
            {
                // Once Windows starts joining it may already have saved the connection.
                no.IsEnabled = ok.IsEnabled = box.IsEnabled = false; error.Foreground = Theme.SubText; error.Text = "Подключение…";
                Join(n, box.Password, delegate (string bad) { if (gone) return; no.IsEnabled = true; if (bad == null) { w.Close(); return; } error.Text = bad; error.Foreground = Theme.ErrorText; box.IsEnabled = ok.IsEnabled = true; box.SelectAll(); box.Focus(); });
            };
            w.Show(); w.Activate(); box.Focus();
        }
    }
}
