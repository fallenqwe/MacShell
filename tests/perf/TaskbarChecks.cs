#if CURRENT
// What the Dock takes over from the taskbar of Windows: the lists of the programs, their progress, the hints for arranging windows.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace MacShell
{
    static partial class Perf
    {
        const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        static void TaskbarChecks()
        {
            WindowIcons(); SpaceWorkers();
            // the lists of the programs
            Check(JumpList.Hash("Microsoft.Windows.Explorer") == "f01b4d95cf55d32a" && JumpList.Hash("microsoft.windows.explorer") == "f01b4d95cf55d32a", "name of the list");
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles); Check(JumpList.ForPath(pf + @"\A\b.exe").First() == @"{6D809377-6AF0-444B-8957-A3773F02200E}\A\b.exe" && JumpList.ForPath(@"C:\x\b.exe").Single() == @"C:\x\b.exe", "a program without an ID");
            string cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe"), dir = Path.Combine(Path.GetTempPath(), "MacShellJump" + Process.GetCurrentProcess().Id); Directory.CreateDirectory(dir + @"\CustomDestinations"); Directory.CreateDirectory(dir + @"\AutomaticDestinations");
            try
            {
                byte[] link = StoredLink(cmd, "/c rem test", "Новая вкладка"); var own = new MemoryStream(); var w = new BinaryWriter(own); Action end = () => w.Write(0xBABFFBAB); var guid = new Guid("00021401-0000-0000-C000-000000000046").ToByteArray();
                w.Write(2); w.Write(3); w.Write(0); w.Write(0); w.Write((ushort)5); w.Write(Encoding.Unicode.GetBytes("Папки")); w.Write(2); for (int n = 0; n < 2; n++) { w.Write(guid); w.Write(link); } end(); w.Write(1); w.Write(2); end(); w.Write(2); w.Write(1); w.Write(guid); w.Write(link); end();
                File.WriteAllBytes(dir + @"\CustomDestinations\" + JumpList.Hash("Test.One") + ".customDestinations-ms", own.ToArray());
                var g = JumpList.Read(dir, "Test.One", true); Check(g.Count == 2 && g[0].Title == "Папки" && g[0].Entries.Count == 2 && g[1].Title == "Задачи" && g[1].Entries.Count == 1, "list of a program");
                var e = g[1].Entries[0]; Check(e.Text == "Новая вкладка" && string.Equals(e.Path, cmd, StringComparison.OrdinalIgnoreCase) && e.Args == "/c rem test" && e.File == null, "entry of a program");
                // cut anywhere it must neither fail nor hang
                var whole = own.ToArray(); for (int n = 24; n < whole.Length; n += 37) { File.WriteAllBytes(dir + @"\CustomDestinations\" + JumpList.Hash("Test.Cut") + ".customDestinations-ms", whole.Take(n).ToArray()); JumpList.Read(dir, "Test.Cut", true); }
                File.WriteAllBytes(dir + @"\AutomaticDestinations\" + JumpList.Hash("Test.Two") + ".automaticDestinations-ms", new byte[600]); Check(JumpList.Read(dir, "Test.Two", true).Count == 0 && JumpList.Read(dir, "Test.None", true).Count == 0, "damaged and missing list");
                string huge = Path.Combine(dir, "huge.lnk"), program; using (var f = File.Create(huge)) f.SetLength((16 << 20) + 1);
                Check(JumpList.Shortcut(huge, out program) == null && program == null, "oversized shortcut");
            }
            finally { Directory.Delete(dir, true); }

            // the hints for arranging windows
            Check(WindowsModule.Wanted(false, false).Length == 0 && WindowsModule.Wanted(true, true).Single() == "DisallowShaking" && WindowsModule.Wanted(true, false).Length == 4, "which hints");
            var old = new Dictionary<string, int?>(); var set = new HashSet<string>(); WindowsModule.Read("{\r\n  \"EnableSnapBar\": null,\r\n  \"EnableSnapAssistFlyout\": 1,\r\n  \"SnapAssist\": 0,\r\n  \"DisallowShaking\": null,\r\n  \"set\": true\r\n}\r\n", old, set);
            Check(set.Count == 4 && old["EnableSnapBar"] == null && old["EnableSnapAssistFlyout"] == 1, "file of an earlier version"); set.Remove("SnapAssist"); var o2 = new Dictionary<string, int?>(); var s2 = new HashSet<string>(); WindowsModule.Read(WindowsModule.Text(old, set), o2, s2); Check(s2.SetEquals(set) && o2["SnapAssist"] == 0 && o2["DisallowShaking"] == null, "file of this version");
            var torn = "{\"EnableSnapBar\": 1, \"set\": \"EnableSnapBar";
            old.Clear(); set.Clear();
            Check(WindowsModule.Read(torn, old, set) == null && old["EnableSnapBar"] == 1 && set.SetEquals(old.Keys), "lost the saved value after a cut inside set");
            old.Clear(); set.Clear();
            Check(WindowsModule.Read("{\"set\": \"\"}", old, set) == false && set.Count == 0, "valid empty list");
            HintSteps();

            // progress
            var ui = Dispatcher.CurrentDispatcher; int told = 0; var before = TaskBand.Changed; TaskBand.Changed = delegate { told++; };
            try
            {
                var h = new IntPtr(4242); TaskBand.Take(0x440, h, 16384, ui); Check(TaskBand.Of(h).State == 2 && TaskBand.Of(h).Value == 16384, "progress"); TaskBand.Take(0x441, h, 4, ui); Check(TaskBand.Of(h).State == 4, "failed"); ToastPump(60); Check(told == 1, "told " + told + " times");
                TaskBand.Take(0x441, h, 0, ui); Check(TaskBand.Of(h) == null, "ended"); TaskBand.Take(0x441, h, 1, ui); Check(TaskBand.Of(h).State == 1, "without measure"); TaskBand.Clear();
                Func<int, int, TaskProgress> p = (s, v) => new TaskProgress { State = s, Value = v }; Check(DockModule.Best(new[] { p(2, 100), null, p(8, 5), p(1, 0) }).State == 8 && DockModule.Best(new[] { p(1, 0), p(2, 3), p(2, 9) }).Value == 9 && DockModule.Best(new TaskProgress[0]) == null, "one for all windows");
            }
            finally { TaskBand.Changed = before; TaskBand.Clear(); }
            There("taskbar-there");
        }
        static void WindowIcons()
        {
            var sample = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 0, 255 }, 4);
            var pair = (System.Windows.Media.Imaging.BitmapSource[])typeof(DockIcons).GetMethod("Pair", Hidden).Invoke(null, new object[] { sample, 32, 32, true });
            Check(pair[0] != null && ReferenceEquals(pair[0], pair[1]), "one size rendered twice");
            var asked = new HashSet<string> { "live", "gone", "pending" };
            var icons = new Dictionary<string, System.Windows.Media.Imaging.BitmapSource> { { "live", pair[0] }, { "gone", pair[1] } };
            DockIcons.Retain(icons, asked, new[] { "live", "pending" });
            Check(icons.Keys.Single() == "live" && asked.SetEquals(new[] { "live", "pending" }), "a closed window left its icon");
            var reopened = new string("gone".ToCharArray()); asked.Add(reopened);
            Check(!DockIcons.Current(asked, "gone") && DockIcons.Current(asked, reopened), "a late icon replaced a new request");

            var change = typeof(DockModule).GetMethod("WindowsChanged", Hidden);
            var one = new List<DockWin> { new DockWin { Handle = new IntPtr(1), Title = "one" } };
            var two = new List<DockWin> { one[0], new DockWin { Handle = new IntPtr(2) } };
            var title = new List<DockWin> { new DockWin { Handle = one[0].Handle, Title = "changed" } };
            Func<List<DockWin>, bool, bool> repaint = (now, tip) => (bool)change.Invoke(null, new object[] { one, now, tip });
            Check(repaint(two, false) && !repaint(title, false) && repaint(title, true) && !repaint(one, true), "dots and titles of a running program");
            using (var peek = new WindowPeek())
            {
                Set(peek, "to", 1.0); Set(peek, "now", 1.0); peek.Look(new IntPtr(-1));
                Check(peek.Shown == 0, "a closed neighbour left an empty preview");
            }
        }
        // Restart while a job from the old STA is blocked. No calls to Explorer.
        static void SpaceWorkers()
        {
            var post = typeof(Spaces).GetMethod("Post", Hidden); var worker = typeof(Spaces).GetField("worker", Hidden);
            using (var entered = new System.Threading.ManualResetEventSlim())
            using (var release = new System.Threading.ManualResetEventSlim())
            {
                bool old = false, fresh = false;
                try
                {
                    post.Invoke(null, new object[] { new Action(delegate { entered.Set(); release.Wait(3000); }), new Action(() => old = true) });
                    var first = (DockWorker)worker.GetValue(null); Check(entered.Wait(2000), "desktop worker did not start");
                    Spaces.Stop(); post.Invoke(null, new object[] { new Action(delegate { }), new Action(() => fresh = true) });
                    release.Set(); Check(first.Join(2000), "old desktop worker did not stop");
                    var clock = Stopwatch.StartNew(); while (!fresh && clock.ElapsedMilliseconds < 2000) ToastPump(10);
                    Check(fresh && !old, "a stopped desktop worker answered after the restart");
                }
                finally { release.Set(); Spaces.Stop(); }
            }
        }
        // With a key of its own in the registry, not the real one.
        static void HintSteps()
        {
            const string at = @"Software\MacShellTest\Hints"; var key = typeof(WindowsModule).GetField("Key", Hidden); string real = (string)key.GetValue(null); key.SetValue(null, at); string file = Path.Combine(Log.Dir, "windows.json");
            Action<bool, bool> sync = (wins, snap) => typeof(WindowsModule).GetMethod("Sync", Hidden).Invoke(null, new object[] { WindowsModule.Wanted(wins, snap) }); Func<string> now = () => { using (var k = Registry.CurrentUser.OpenSubKey(at)) return string.Join(" ", new[] { "EnableSnapBar", "EnableSnapAssistFlyout", "SnapAssist", "DisallowShaking" }.Select(n => (k.GetValue(n) ?? "-").ToString())); };
            try
            {
                File.Delete(file); using (var k = Registry.CurrentUser.CreateSubKey(at)) k.SetValue("EnableSnapBar", 1);
                sync(true, false); Check(now() == "0 0 0 1", "all: " + now()); sync(true, true); Check(now() == "1 - - 1", "layouts back: " + now()); sync(true, false); Check(now() == "0 0 0 1", "and off again: " + now());
                using (var k = Registry.CurrentUser.CreateSubKey(at)) k.SetValue("SnapAssist", 1); sync(true, false); Check(now() == "0 0 1 1", "a choice in Windows was undone: " + now()); sync(false, false); Check(now() == "1 - 1 -" && !File.Exists(file), "off: " + now());
                // an earlier version had set all four
                using (var k = Registry.CurrentUser.CreateSubKey(at)) foreach (var v in new[] { "EnableSnapBar", "EnableSnapAssistFlyout", "SnapAssist", "DisallowShaking" }) k.SetValue(v, v == "DisallowShaking" ? 1 : 0);
                File.WriteAllText(file, "{\r\n  \"EnableSnapBar\": null,\r\n  \"EnableSnapAssistFlyout\": 1,\r\n  \"SnapAssist\": null,\r\n  \"DisallowShaking\": null,\r\n  \"set\": true\r\n}\r\n"); sync(true, true); Check(now() == "- 1 - 1", "after an update: " + now()); sync(false, true); Check(now() == "- 1 - -", "and off: " + now());
                // interrupted right after the file was written, and a damaged file over our own values
                File.WriteAllText(file, "{\r\n  \"EnableSnapBar\": 1,\r\n  \"EnableSnapAssistFlyout\": null,\r\n  \"SnapAssist\": null,\r\n  \"DisallowShaking\": null,\r\n  \"doing\": 1,\r\n  \"set\": \"EnableSnapBar,EnableSnapAssistFlyout,SnapAssist,DisallowShaking\"\r\n}\r\n"); using (var k = Registry.CurrentUser.CreateSubKey(at)) { k.SetValue("EnableSnapBar", 0); k.DeleteValue("EnableSnapAssistFlyout"); }
                sync(true, false); Check(now() == "0 0 0 1" && !File.ReadAllText(file).Contains("doing"), "interrupted: " + now()); sync(false, false); Check(now() == "1 - - -", "and off after that: " + now());
                sync(true, false); File.WriteAllText(file, ""); sync(true, false); Check(now() == "0 0 0 1", "damaged: " + now()); sync(false, false); Check(now() == "- - - -", "own values taken for the user's: " + now());
                // Only EnableSnapBar belonged to the backup. SnapAssist is the user's own choice.
                using (var k = Registry.CurrentUser.CreateSubKey(at)) { k.SetValue("EnableSnapBar", 0); k.SetValue("SnapAssist", 0); }
                File.WriteAllText(file, "{\"EnableSnapBar\": 1, \"set\": \"EnableSnapBar");
                sync(false, false); Check(now() == "1 - 0 -" && !File.Exists(file), "restore after a cut inside set: " + now());
            }
            finally { key.SetValue(null, real); File.Delete(file); Registry.CurrentUser.DeleteSubKeyTree(@"Software\MacShellTest", false); }
        }
        // As a program stores it in its list.
        static byte[] StoredLink(string path, string args, string title)
        {
            object o = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))); var l = (TestLink)o; l.SetPath(path); l.SetArguments(args);
            var k = new PROPERTYKEY { Fmt = new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), Pid = 2 }; var v = new PROPVARIANT { Vt = 31, Ptr = Marshal.StringToCoTaskMemUni(title) }; ((IPropertyStore)o).SetValue(ref k, ref v); ((IPropertyStore)o).Commit(); Native.PropVariantClear(ref v);
            IStream s; CreateStreamOnHGlobal(IntPtr.Zero, true, out s); ((TestPersist)o).Save(s, true); System.Runtime.InteropServices.ComTypes.STATSTG z; s.Stat(out z, 1); s.Seek(0, 0, IntPtr.Zero); var b = new byte[z.cbSize]; s.Read(b, b.Length, IntPtr.Zero); return b;
        }
        [DllImport("ole32.dll")] static extern int CreateStreamOnHGlobal(IntPtr m, bool free, out IStream s);
        [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface TestPersist { void GetClassID(out Guid g); [PreserveSig] int IsDirty(); void Load(IStream s); void Save(IStream s, bool clear); }
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface TestLink
        {
            void _GetPath(); void _GetIDList(); void _SetIDList(); void _GetDescription(); void _SetDescription(); void _GetWorkingDirectory(); void _SetWorkingDirectory(); void _GetArguments();
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s); void _GetHotkey(); void _SetHotkey(); void _GetShowCmd(); void _SetShowCmd(); void _GetIconLocation(); void _SetIconLocation(); void _SetRelativePath(); void _Resolve(); void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }
        [ComImport, Guid("ea1afb91-9e28-4b86-90e9-9e9f8a5eefaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface TestTaskbar { void HrInit(); void AddTab(IntPtr h); void DeleteTab(IntPtr h); void ActivateTab(IntPtr h); void SetActiveAlt(IntPtr h); void Fullscreen(IntPtr h, bool on); void SetProgressValue(IntPtr h, ulong a, ulong b); void SetProgressState(IntPtr h, int f); }

        // On the desktop that nobody sees: the way of a program's progress through Windows' own component into the picture of the icon.
        static void TaskbarThere()
        {
            pictures = true; int told = 0; TaskBand.Changed = delegate { told++; }; var host = new TrayHost(delegate { }, Dispatcher.CurrentDispatcher); host.Wait(); var win = new System.Windows.Window { Width = 200, Height = 100, ShowActivated = false }; win.Show(); IntPtr h = new System.Windows.Interop.WindowInteropHelper(win).Handle;
            try
            {
                var t = (TestTaskbar)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("56FDF344-FD6D-11d0-958A-006097C9A090"))); t.HrInit(); t.SetProgressValue(h, 3, 5); ToastPump(300); var p = TaskBand.Of(h); Check(p != null && p.State == 2 && Math.Abs(p.Value / 65534.0 - 0.6) < 0.01 && told > 0, "no progress from Windows");
                foreach (string palette in new[] { "dark", "light" })
                {
                    Theme.Set(palette); var d = new DockModule(); var row = new DrawingVisual(); var item = typeof(DockModule).GetNestedType("Item", BindingFlags.NonPublic); var icon = Icons.Get(Path.Combine(Environment.SystemDirectory, "notepad.exe"), 144); int n = 0;
                    using (var dc = row.RenderOpen()) foreach (var s in new[] { new { F = 2, V = 3UL }, new { F = 2, V = 5UL }, new { F = 8, V = 3UL }, new { F = 4, V = 3UL }, new { F = 1, V = 0UL } })
                    {
                        if (s.F != 1) t.SetProgressValue(h, s.V, 5); t.SetProgressState(h, s.F); ToastPump(120); Check(TaskBand.Of(h).State == s.F, "state " + s.F);
                        object i = Activator.CreateInstance(item, true); item.GetField("Kind").SetValue(i, Enum.Parse(item.GetField("Kind").FieldType, "App")); item.GetField("Rest").SetValue(i, icon); item.GetField("Big").SetValue(i, icon); item.GetField("Wins").SetValue(i, new List<DockWin> { new DockWin { Handle = h } });
                        typeof(DockModule).GetMethod("DrawIcon", Fields).Invoke(d, new object[] { dc, i, 10.0 + 70 * n++, 10.0, 56.0, 1.0 });
                    }
                    var b = new System.Windows.Media.Imaging.RenderTargetBitmap(1100, 230, 288, 288, PixelFormats.Pbgra32); b.Render(row); var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(b)); using (var f = File.Create(Path.Combine(Path.GetDirectoryName(typeof(Perf).Assembly.Location), "progress-" + palette + ".png"))) png.Save(f);
                }
                t.SetProgressState(h, 0); ToastPump(200); Check(TaskBand.Of(h) == null, "progress stays");
                JumpMenu(); BandThere();
            }
            finally { win.Close(); host.Stop(); }
        }
        static void JumpMenu()
        {
            Theme.Set("dark"); var m = new List<DockMenu.Entry> { new DockMenu.Entry("Недавние", null) { Head = true }, new DockMenu.Entry("Сцена.blend", null), new DockMenu.Entry("Комната.blend", null), null, new DockMenu.Entry("Задачи", null) { Head = true }, new DockMenu.Entry("Новое окно", null), null, new DockMenu.Entry("Окно программы", null) { Mark = "\u2713" }, null, new DockMenu.Entry("Убрать из Dock", null) };
            var all = MonitorInfo.All(); var menu = new DockMenu(m, IntPtr.Zero, 400, 600, all[0], delegate { }); ToastPump(200); var w = (System.Windows.Window)typeof(DockMenu).GetField("w", Fields).GetValue(menu); Snapshot((System.Windows.FrameworkElement)w.Content, "jump-menu", 2); menu.Dismiss();
        }
        // The lists of the programs on this computer: only how many there are and how long it takes, never a name.
        static void JumpLive()
        {
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")); int apps = 0, with = 0, entries = 0; double slowest = 0; var kinds = new Dictionary<string, int>();
            foreach (dynamic i in shell.NameSpace("shell:AppsFolder").Items())
            {
                string id = i.Path; var t = Stopwatch.StartNew(); var g = JumpList.Read(Environment.GetFolderPath(Environment.SpecialFolder.Recent), id, true); // also when the user has switched the recent files off in Windows
                slowest = Math.Max(slowest, t.Elapsed.TotalMilliseconds); apps++; if (g.Count == 0) continue; with++; entries += g.Sum(x => x.Entries.Count);
                foreach (var x in g) { string k = x.Title == "Недавние" ? "recent" : x.Title == "Закреплённые" ? "pinned" : x.Title == "Задачи" ? "tasks" : "own"; int n; kinds.TryGetValue(k, out n); kinds[k] = n + x.Entries.Count; } Check(g.All(x => x.Entries.All(e => !string.IsNullOrWhiteSpace(e.Text))), "an entry without a name");
            }
            Console.WriteLine("{0} programs, {1} with a list, {2} entries ({3}), slowest {4:0} ms", apps, with, entries, string.Join(", ", kinds.Select(k => k.Key + " " + k.Value)), slowest);
        }
    }
}
#endif
