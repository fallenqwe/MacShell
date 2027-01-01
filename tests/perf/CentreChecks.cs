#if CURRENT
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace MacShell
{
    static partial class Perf
    {
        // These fixtures never touch a real monitor, radio, player or Windows shortcut.
        sealed class DemoSpeaker : MenuBarModule.Audio
        {
            public DemoSpeaker(bool mic) : base(mic)
            {
                Present = true; Level = mic ? .58 : .74;
                DeviceName = mic ? "Микрофон USB" : "Беспроводные наушники";
            }
        }
        sealed class DemoDisplay : CcMonitor
        {
            readonly double value;
            public DemoDisplay(string name, double value) : base(name, "2560×1440") { this.value = value; }
            protected override string Open() { return Device; }
            protected override bool Read(out double level) { level = value; return true; }
            protected override bool Write(double level) { throw new Exception("Unexpected brightness change"); }
            protected override void Release() { }
        }
        sealed class DemoCentre : CcSystem
        {
            public readonly List<string> Calls = new List<string>();
            public override void Open(string uri) { Calls.Add(uri); }
            public override void Shortcut(char key, bool control) { Calls.Add((control ? "Win+Ctrl+" : "Win+") + key); }
            public override void Lock() { Calls.Add("lock"); }
            public override bool? Quiet() { return false; }
            public override bool? Night() { return true; }
            public override bool? SetQuiet(bool on) { throw new Exception("Unexpected toggle"); }
            public override bool? SetNight(bool on) { throw new Exception("Unexpected toggle"); }
            public override List<CcMonitor> Monitors() { return new List<CcMonitor> { new DemoDisplay("Дисплей 1", .82), new DemoDisplay("Дисплей 2", .53) }; }
            public override CcNet Network() { System.Threading.Thread.Sleep(20); return new CcNet { Kind = "ethernet", Text = "Ethernet" }; }
            public override CcRadios Radios() { return new CcRadios { Wifi = false, Bluetooth = true }; }
            public override List<string> BluetoothDevices() { return new List<string> { "Наушники" }; }
            public override string SetRadio(bool wifi, bool on) { throw new Exception("Unexpected radio change"); }
            public override CcMusic Music(CcMusic old) { return new CcMusic { Title = "После дождя", Artist = "Вечерний город", CanShuffle = true, CanRepeat = true, CanPrevious = true, CanNext = true, CanPlay = true }; }
        }
        static void CentreRefresh()
        {
            int fits = 0;
            var c = new ControlCentre(new DemoSpeaker(false), new DemoSpeaker(true), 600, delegate { }, () => fits++, new DemoCentre());
            try
            {
                var music = typeof(ControlCentre).GetMethod("ShowMusic", Fields);
                music.Invoke(c, new object[] { null }); int before = fits;
                music.Invoke(c, new object[] { null }); Check(fits == before, "idle player resized the panel");
                typeof(ControlCentre).GetMethod("ShowRadios", Fields).Invoke(c, new object[] { new CcRadios { Bluetooth = true }, false });
                before = fits; typeof(ControlCentre).GetMethod("ShowNet", Fields).Invoke(c, new object[] { new CcNet() });
                Check(fits == before + 1, "network change redrew the radios");
                // A detached button throws before a flyout gets a window. The panel has already subscribed.
                int stopped = 0; var view = new Border { Tag = new Action(() => stopped++) };
                try { new MenuBarModule.Flyout(new MonitorInfo(), view, new Border(), p => false, delegate { }); }
                catch (InvalidOperationException) { }
                Check(stopped == 1, "unopened flyout kept its panel alive");
            }
            finally { ((Action)c.View.Tag)(); }
        }
        static void CentreChecks()
        {
            string original = Theme.Light ? "light" : "dark";
            try
            {
                foreach (var palette in new[] { "dark", "light" })
                foreach (int height in new[] { 960, 350 })
                {
                    Theme.Set(palette);
                    var system = new DemoCentre();
                    var centre = new ControlCentre(new DemoSpeaker(false), new DemoSpeaker(true), height, () => system.Calls.Add("close"), delegate { }, system);
                    var view = centre.View;
                    var panel = new Border { Child = view, Background = Theme.Solid, UseLayoutRounding = true, CornerRadius = new CornerRadius(15) };
                    TextElementFontForTiles(panel);
                    Action draw = () => {
                        panel.Measure(new Size(380, height));
                        Layout(panel, panel.DesiredSize.Width, panel.DesiredSize.Height);
                        foreach (var b in Children<MenuBarModule.FlatButton>(panel)) b.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                        panel.UpdateLayout();
                        Check(panel.ActualHeight <= height && panel.ActualWidth <= 350, "centre outside work area");
                    };
                    Func<string,Button> find = name => Children<Button>(panel).SingleOrDefault(b => AutomationProperties.GetName(b) == name && b.ActualWidth > 0);
                    try
                    {
                        draw();
                        for (int i = 0; i < 40 && !Children<MacText>(panel).Any(x => x.Text == "Ethernet"); i++) Pump(20);
                        Pump(25); draw();
                        Check(Children<MacText>(panel).Any(x => x.Text == "Ethernet"), "network result missing after a background read");
                        Check(Children<MacText>(panel).Any(x => x.Text == "Наушники"), "paired Bluetooth labels missing");
                        foreach (var id in new[] { "Беспроводной дисплей", "Проецирование", "Другие действия", "Панель Windows", "Снимок экрана", "Калькулятор", "Блокировка" })
                            Check(find(id) != null, "Missing quick action: " + id);
                        var scroll = (ScrollViewer)view;
                        if (height < 400)
                        {
                            scroll.ScrollToVerticalOffset(60); draw();
                            Check(scroll.VerticalOffset > 0, "short panel did not scroll");
                        }
                        double before = scroll.VerticalOffset;
                        if (height > 400) Snapshot(panel, "centre-" + palette, 2);
                        Press(panel, "Другие действия"); draw();
                        Check(scroll.VerticalOffset < 1, "return button scrolled off the second page");
                        foreach (var id in new[] { "Микшер громкости", "Специальные возможности", "Живые субтитры", "VPN", "Режим в самолёте", "Мобильный хот-спот", "Обмен с устройствами поблизости", "Питание и энергосбережение", "Мобильные устройства", "Параметры дисплея" })
                            Check(find(id) != null, "Missing Windows action: " + id);
                        if (height > 400) Snapshot(panel, "centre-more-" + palette, 2);
                        Press(panel, "Назад"); draw();
                        Check(find("Беспроводной дисплей") != null && system.Calls.Count == 0, "navigating pages changed a Windows setting");
                        Check(Math.Abs(before - scroll.VerticalOffset) < 1, "return lost the scroll position");
                        // Record the OS handoff in place of activating Windows. Leave the visual tree up for the next click.
                        void Route(string name, string command)
                        {
                            system.Calls.Clear();
                            Press(panel, name);
                            Check(system.Calls.SequenceEqual(new[] { "close" }), name + " fired before the flyout closed");
                            Pump(12);
                            Check(system.Calls.SequenceEqual(new[] { "close", command }), "wrong action for " + name);
                        }
                        Route("Беспроводной дисплей", "Win+K");
                        Route("Проецирование", "Win+P");
                        Route("Панель Windows", "Win+A");
                        Press(panel, "Другие действия"); draw();
                        Route("Микшер громкости", "Win+Ctrl+V");
                        Route("Живые субтитры", "Win+Ctrl+L");
                        Route("Специальные возможности", "Win+U");
                        Route("Устройства Bluetooth", "ms-settings:bluetooth");
                        Route("VPN", "ms-settings:network-vpn");
                        Route("Режим в самолёте", "ms-settings:network-airplanemode");
                        Route("Мобильный хот-спот", "ms-settings:network-mobilehotspot");
                        Route("Обмен с устройствами поблизости", "ms-settings:crossdevice");
                        Route("Мобильные устройства", "ms-settings:mobile-devices");
                        Route("Параметры дисплея", "ms-settings:display");
                        Route("Проецирование на этот компьютер", "ms-settings:project");
                        Route("Питание и энергосбережение", "ms-settings:powersleep");
                        Route("Параметры Windows", "ms-settings:");
                    }
                    finally { ((Action)view.Tag)(); }
                }
            }
            finally { Theme.Set(original); }
        }

        // Cat eyes and window must survive the menu, settings and Windows executable icon paths.
        static void CatPixels(BitmapSource source, string place)
        {
            Check(source != null && source.IsFrozen, place + " missing image");
            var img = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            int w = img.PixelWidth, h = img.PixelHeight, aqua = 0, blue = 0;
            var bytes = new byte[4 * w * h]; img.CopyPixels(bytes, 4 * w, 0);
            for (int i = 0; i < bytes.Length; i += 4)
            {
                if (bytes[i + 3] < 160) continue;
                if (bytes[i + 1] > 145 && bytes[i + 2] < 130 && i < bytes.Length / 2) aqua++;
                if (bytes[i] > 150 && bytes[i + 1] < 155 && bytes[i + 2] < 110 && i >= bytes.Length / 2) blue++;
            }
            Check(aqua > 0 && blue > w * h / 10 && bytes[3] < 18, place + " lost turquoise eyes, blue window or alpha");
        }
        static void AutostartLabel()
        {
            // Exercise an actual .lnk in the isolated build folder, never the user's Startup folder.
            string file = Path.Combine(Log.Dir, "test-shortcut-" + Guid.NewGuid().ToString("N") + ".lnk");
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
            try
            {
                const string original = "MacShell: вид и поведение macOS";
                foreach (var label in new[] { original, "Моя панель", "" })
                {
                    dynamic link = shell.CreateShortcut(file);
                    link.TargetPath = Startup.Exe; link.Arguments = "--autostart"; link.Description = label;
                    link.WorkingDirectory = Log.Dir; link.IconLocation = Startup.Exe + ", 0"; link.Save();
                    string icon = link.IconLocation, folder = link.WorkingDirectory;
                    Startup.UpdateAutostart(file);
                    link = shell.CreateShortcut(file);
                    Check((string)link.Description == (label == original ? "Запуск MacShell при входе в Windows" : label), "wrong autostart description");
                    Check((string)link.TargetPath == Startup.Exe && (string)link.Arguments == "--autostart" &&
                          (string)link.IconLocation == icon && (string)link.WorkingDirectory == folder, "shortcut attributes changed");
                }
            }
            finally { File.Delete(file); }
        }
        static void BrandChecks()
        {
            AutostartLabel();
            foreach (var size in DockIcons.Launchpad(52, 94)) CatPixels(size, "Dock");
            var logo = typeof(MenuBarModule).GetMethod("Logo", BindingFlags.NonPublic | BindingFlags.Static);
            var samples = new StackPanel { Width = 404 };
            foreach (var color in new[] { Color.FromRgb(30,32,39), Color.FromRgb(247,249,253) })
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(12,18,12,18) };
                foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 72 })
                {
                    var mark = logo.Invoke(null, new object[] { (double)size }) as Image;
                    Check(mark != null && mark.Width == size && mark.Height == size, "menu logo still uses a fallback glyph");
                    CatPixels(mark.Source as BitmapSource, "menu logo " + size);
                    mark.Margin = new Thickness(7,0,7,0); panel.Children.Add(mark);
                }
                samples.Children.Add(new Border { Background = new SolidColorBrush(color), Child = panel });
            }
            CatPixels(SettingsWindow.AppPicture() as BitmapSource, "updates");
            Layout(samples,404,216); Snapshot(samples, "brand");
        }
    }
}
#endif
