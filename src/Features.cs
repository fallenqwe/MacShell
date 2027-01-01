// Which functions are on. The user's choice lives in settings.json and is written only by the settings window (its own process,
// see Settings.cs); this program applies it at once and publishes what really runs in state.txt.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace MacShell
{
    // Small files that one process writes while another reads them. A reader never blocks the writer, and both try again.
    static class Exchange
    {
        // null: there is no such file.
        public static string Read(string f)
        {
            for (int i = 0; ; i++)
                try { using (var s = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) using (var r = new StreamReader(s, Encoding.UTF8)) return r.ReadToEnd(); }
                catch (FileNotFoundException) { if (i >= 8 || !(File.Exists(f + ".bak") || File.Exists(f + ".tmp"))) return null; System.Threading.Thread.Sleep(20); } // it is being replaced
                catch (IOException) { if (i >= 12) throw; System.Threading.Thread.Sleep(20); }
        }
        public static void Write(string f, string text, bool backup, bool durable = true)
        {
            string t = f + ".tmp";
            for (int i = 0; ; i++)
                try { using (var s = new FileStream(t, FileMode.Create, FileAccess.Write)) { var b = new UTF8Encoding(false).GetBytes(text); s.Write(b, 0, b.Length); if (durable) s.Flush(true); } if (File.Exists(f)) File.Replace(t, f, backup ? f + ".bak" : null); else File.Move(t, f); return; }
                catch (IOException) { if (i >= 12) throw; System.Threading.Thread.Sleep(20); }
        }
    }

    public class Config
    {
        public static readonly string[] Ids = { "bar", "dock", "tray", "batteries", "weather", "micuse", "locuse", "mini", "wins", "snap", "gaps", "notes", "icons", "cc", "spot", "start", "startFull", "startUsed", "startRecent", "winDock", "barOnWin", "shot", "record", "captureWindow", "mission", "switch", "spaces", "stage", "hide", "dockAll", "dockEach", "peek", "widgetsAll", "games", "gameIcons", "gameArt", "wallpapers", "hot", "spotify", "yandex", "discord", "telegram", "look", "cursors" }; // in the order of starting
        static readonly HashSet<string> Quiet = new HashSet<string> { "winDock", "hide", "dockAll", "dockEach", "widgetsAll", "startUsed", "startRecent", "games", "gameIcons", "wallpapers", "stage", "spotify", "yandex", "discord", "telegram", "captureWindow" }; // off until the user chooses them, as on a Mac
        public static readonly string[] Acts = { "none", "mission", "app", "desktop", "notes", "pad", "spot", "lock" }; // what a hot corner can do
        public static string Only;                                  // --only: tests, settings.json is not used
        readonly Dictionary<string, bool> on = new Dictionary<string, bool>();
        public string Engine = "google";                            // web search: google or yandex
        public int DockSize = 100;                                  // per cent, 50 to 150
        public string Colours = "dark";                             // dark, light or auto: as Windows
        public string Updates = "ask";                              // manual, ask or launch
        public string[] Corners = { "mission", "none", "pad", "desktop" }; // top left, top right, bottom left, bottom right
        public string DiscordId = "";                               // the user's own application at Discord; not a secret
        public bool ClockSeconds, LayoutList;                       // LayoutList: a click on the layout in the bar opens the list, the right button changes it
        public string ClockCity = "", ClockZone = "";               // a second clock: its city, and the name of the time zone in Windows
        internal string Values { get { return ClockSeconds + " " + LayoutList + " " + ClockZone + " " + ClockCity + " " + Engine + " " + CalendarRemind + " " + DiscordId + " " + DiscordIcon + " " + DockSize + " " + Colours + " " + string.Join(",", Corners) + " " + TrayText + " " + PowerKey + " " + TelegramNotes + " " + string.Join(",", TelegramCount) + " " + Updates + " " + PlayerModes + " " + WidgetKey; } }
        public readonly HashSet<string> HiddenPower = new HashSet<string>();
        internal string PowerKey { get { return string.Join(",", HiddenPower.OrderBy(id => id, StringComparer.Ordinal)); } }
        // Icons of programs in the bar that the user has moved himself, by TrayIcon.Name: beside the clock or behind the arrow. The rest are where Windows has them.
        public readonly Dictionary<string, bool> Tray = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        string TrayText { get { return string.Join(";", Tray.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => Uri.EscapeDataString(p.Key).Replace("'", "%27") + "=" + (p.Value ? "1" : "0"))); } }
        public bool DiscordIcon = true;                             // the picture of the server on the island
        public bool DiscordCompact, TelegramExpanded, CenterPanel;
        public bool PlayerModes;                                    // shuffle and repeat on the islands of the players
        public const string DefaultWidgets = "discord,dock,spotify,yandex,telegram";
        public string[] WidgetOrder = DefaultWidgets.Split(',');
        internal string WidgetKey { get { return string.Join(",", WidgetOrder) + " " + CenterPanel + " " + DiscordCompact + " " + TelegramExpanded; } }
        // Order is stored exactly as it appears on screen. The Dock separates both sides.
        public int Position(string id) { return Array.IndexOf(WidgetOrder, id) - Array.IndexOf(WidgetOrder, "dock"); }
        public void MoveWidget(string id, int direction)
        {
            int from = Array.IndexOf(WidgetOrder, id), to = from + Math.Sign(direction);
            if (from < 0 || id == "dock" || to < 0 || to >= WidgetOrder.Length) return;
            WidgetOrder[from] = WidgetOrder[to]; WidgetOrder[to] = id;
        }
        public bool TelegramNotes = true;                           // cards for new messages from the Telegram window
        public static readonly string[] Counted = { "private", "groups", "channels", "bots", "muted", "archive" }; // what the number on the Telegram island can include
        public string[] TelegramCount = { "private", "groups" };
        public static readonly int[] Reminds = { -1, 0, 5, 10, 15, 30, 60 };
        public int CalendarRemind = 10;                             // minutes before an event that has no reminder of its own; -1: no reminders
        public bool Menu;                                           // the Start menu shortcut was made once; it is not made again if deleted

        static string FileName { get { return Path.Combine(Log.Dir, "settings.json"); } }
        public bool On(string id) { bool v; return on.TryGetValue(id, out v) ? v : !Quiet.Contains(id); }
        public void Set(string id, bool v) { on[id] = v; }

        // One function can need another. Most need any one of the listed functions.
        public static string[] Needs(string id)
        {
            if (Only != null) return new string[0]; // a test starts exactly what it names
            if (id == "barOnWin") return new[] { "bar", "start" };
            if (id == "winDock") return new[] { "dock", "start" };
            if (id == "captureWindow") return new[] { "shot", "record" };
            if (id == "gameIcons" || id == "gameArt") return new[] { "games" };
            if (id == "widgetsAll") return new[] { "dockAll" };
            if (id == "snap") return new[] { "wins" }; // without it the hints are as in Windows anyway
            return id == "mini" || id == "hide" || id == "dockAll" || id == "dockEach" || id == "peek" || id == "games" || id == "wallpapers" || id == "spotify" || id == "yandex" || id == "discord" || id == "telegram" ? new[] { "dock" } : id == "spaces" ? new[] { "mission" } : id == "cc" || id == "spot" || id == "tray" || id == "batteries" || id == "weather" || id == "micuse" || id == "locuse" ? new[] { "bar" } : id == "startFull" || id == "startUsed" || id == "startRecent" ? new[] { "start" } : id == "mission" ? new[] { "dock", "bar" }
                : id == "icons" ? new[] { "dock", "spot", "start", "switch" } : new string[0];
        }
        // On, and what it needs is on too.
        public bool Wanted(string id) { return On(id) && Allowed(id); }
        public bool Allowed(string id) { return RequirementsMet(id, Wanted); }
        internal static bool RequirementsMet(string id, Func<string, bool> active)
        {
            var n = Needs(id);
            return n.Length == 0 || (id == "barOnWin" || id == "winDock" ? n.All(active) : n.Any(active));
        }

        public static Config Load() { return Load(false); }
        bool damaged;
        static Config Load(bool editing)
        {
            if (Only != null)
            {
                var c = new Config();
                try { string s = Exchange.Read(FileName); if (s != null && !c.Parse(s)) c = new Config(); } catch (Exception e) { Log.Error("settings", e); } // sizes and colours only
                var l = Only.Split(','); foreach (string i in Ids) c.on[i] = Array.IndexOf(l, i) >= 0;
                if (l.Contains("pad")) c.on["start"] = c.on["startFull"] = true;
                return c;
            }
            bool bad = false;
            foreach (string f in new[] { FileName, FileName + ".bak" })
            {
                try { string s = Exchange.Read(f); if (s == null) continue; var c = new Config { damaged = bad }; if (c.Parse(s)) return c; } catch (Exception e) { if (editing) throw; Log.Error("settings", e); continue; }
                bad = true;
                Log.Write("settings: damaged"); try { File.Copy(f, f + ".bad", true); } catch { }
            }
            return new Config { damaged = bad };
        }
        bool Parse(string s)
        {
            Dictionary<string, object> data;
            try { data = new System.Web.Script.Serialization.JavaScriptSerializer().DeserializeObject(s) as Dictionary<string, object>; }
            catch (ArgumentException) { return false; } catch (InvalidOperationException) { return false; }
            // Our settings are one flat object. The serializer also accepts unquoted or repeated keys.
            if (data == null || s.IndexOf('\'') >= 0 || Regex.Matches(s, @"""[a-zA-Z0-9]+""\s*:").Count != data.Count) return false;
            bool? legacyPad = null;
            foreach (var p in data)
            {
                string k = p.Key, v = p.Value as string;
                if (Ids.Contains(k)) { if (!(p.Value is bool)) return false; on[k] = (bool)p.Value; }
                else if (k == "pad" && p.Value is bool) legacyPad = (bool)p.Value;
                else if (k == "menu" && p.Value is bool) Menu = (bool)p.Value;
                else if (k == "engine" && (v == "google" || v == "yandex")) Engine = v;
                else if (k == "theme" && (v == "dark" || v == "light" || v == "auto")) Colours = v;
                else if (k == "updates" && (v == "manual" || v == "ask" || v == "launch")) Updates = v;
                else if (k == "dockSize" && p.Value is int n && n >= 50 && n <= 150) DockSize = n;
                else if (k == "discordId" && v != null && (v == "" || Regex.IsMatch(v, @"\A[0-9]{15,22}\z"))) DiscordId = v;
                else if (k == "corners" && v != null) { var a = v.Split(','); if (a.Length != 4 || !a.All(x => Acts.Contains(x))) return false; Corners = a; }
                else if (k == "hiddenPower" && v != null) HiddenPower.UnionWith(v.Split(',').Where(id => Regex.IsMatch(id, @"\A[a-zA-Z0-9_-]{1,40}\z")));
                else if (k == "trayIcons" && v != null) foreach (var a in v.Split(';').Select(x => x.Split('=')).Where(x => x.Length == 2 && x[0] != "" && (x[1] == "0" || x[1] == "1"))) Tray[Uri.UnescapeDataString(a[0])] = a[1] == "1";
                else if (k == "clockSeconds" && p.Value is bool) ClockSeconds = (bool)p.Value;
                else if (k == "layoutList" && p.Value is bool) LayoutList = (bool)p.Value;
                else if (k == "clockCity" && v != null) { v = Uri.UnescapeDataString(v); ClockCity = v.Length > 80 ? v.Substring(0, 80) : v; }
                else if (k == "clockZone" && v != null && OtherClock.Known(v)) ClockZone = v;
                else if (k == "discordIcon" && p.Value is bool) DiscordIcon = (bool)p.Value;
                else if (k == "discordCompact" && p.Value is bool) DiscordCompact = (bool)p.Value;
                else if (k == "telegramExpanded" && p.Value is bool) TelegramExpanded = (bool)p.Value;
                else if (k == "centerPanel" && p.Value is bool) CenterPanel = (bool)p.Value;
                else if (k == "playerModes" && p.Value is bool) PlayerModes = (bool)p.Value;
                else if (k == "widgetOrder" && v != null)
                {
                    var order = v.Split(',');
                    if (order.Length == WidgetOrder.Length && WidgetOrder.All(order.Contains)) WidgetOrder = order;
                }
                else if (k == "telegramCount" && v != null) TelegramCount = Counted.Where(x => v.Split(',').Contains(x)).ToArray();
                else if (k == "telegramNotes" && p.Value is bool) TelegramNotes = (bool)p.Value;
                else if (k == "calendarRemind" && p.Value is int r && Reminds.Contains(r)) CalendarRemind = r;
                // Anything else is from a newer version, which may have been put back: no reason to lose all the rest.
            }
            // Before 1.3, pad and start owned different windows. Keep either entry point
            // enabled as one menu. A Win-only installation keeps the compact view.
            if (!on.ContainsKey("startFull") && legacyPad.HasValue)
            {
                on["startFull"] = legacyPad.Value;
                if (legacyPad.Value) on["start"] = true;
            }
            // Upgrading a disabled shell must not claim any new shortcuts.
            if (on.Count > 0 && !on.Keys.Any(i => i != "batteries" && i != "weather" && i != "micuse" && i != "locuse" && i != "snap" && i != "dockAll" && i != "dockEach" && i != "peek" && i != "widgetsAll" && i != "games" && i != "gameIcons" && i != "gameArt" && i != "wallpapers" && i != "startFull" && i != "startUsed" && i != "startRecent" && i != "winDock" && i != "barOnWin" && i != "captureWindow" && Wanted(i)))
            {
                if (!on.ContainsKey("hot")) on["hot"] = on["spaces"] = false;
                if (!on.ContainsKey("start")) on["start"] = false;
                if (!on.ContainsKey("switch")) on["switch"] = false;
                if (!on.ContainsKey("shot")) on["shot"] = false;
                if (!on.ContainsKey("record")) on["record"] = false;
            }
            return on.Count > 0;
        }
        // The settings window and the shell are two processes; one waits for the other.
        public static Config Edit(Action<Config> set)
        {
            using (var m = new System.Threading.Mutex(false, "MacShell.Fallen.Edit"))
            {
                bool mine = false; try { mine = m.WaitOne(2000); } catch (System.Threading.AbandonedMutexException) { mine = true; }
                if (!mine) throw new TimeoutException();
                try { var c = Load(true); set(c); c.Save(!c.damaged); return c; } finally { m.ReleaseMutex(); }
            }
        }
        public void Save()
        {
            if (Only != null) return; var old = Load(true); if (!Menu) Menu = old.Menu; // the main process may have set it meanwhile
            Save(!old.damaged);
        }
        void Save(bool backup)
        {
            if (Only != null) return;
            var s = new StringBuilder("{\r\n"); foreach (string i in Ids) s.Append("  \"" + i + "\": " + (On(i) ? "true" : "false") + ",\r\n");
            // Preserve a sensible Dock choice when an earlier build reads a 1.3 settings file.
            s.Append("  \"pad\": " + (Wanted("startFull") ? "true" : "false") + ",\r\n");
            s.Append("  \"updates\": \"" + Updates + "\",\r\n");
            if (HiddenPower.Count > 0) s.Append("  \"hiddenPower\": \"" + PowerKey + "\",\r\n");
            if (DiscordCompact) s.Append("  \"discordCompact\": true,\r\n");
            if (TelegramExpanded) s.Append("  \"telegramExpanded\": true,\r\n");
            if (ClockSeconds) s.Append("  \"clockSeconds\": true,\r\n"); if (LayoutList) s.Append("  \"layoutList\": true,\r\n");
            if (ClockZone != "") s.Append("  \"clockCity\": \"" + Uri.EscapeDataString(ClockCity).Replace("'", "%27") + "\",\r\n  \"clockZone\": \"" + ClockZone + "\",\r\n");
            if (CenterPanel) s.Append("  \"centerPanel\": true,\r\n");
            if (PlayerModes) s.Append("  \"playerModes\": true,\r\n");
            if (CalendarRemind != 10) s.Append("  \"calendarRemind\": " + CalendarRemind + ",\r\n");
            if (string.Join(",", WidgetOrder) != DefaultWidgets) s.Append("  \"widgetOrder\": \"" + string.Join(",", WidgetOrder) + "\",\r\n");
            if (Menu) s.Append("  \"menu\": true,\r\n"); if (!TelegramNotes) s.Append("  \"telegramNotes\": false,\r\n"); if (!TelegramCount.SequenceEqual(new[] { "private", "groups" })) s.Append("  \"telegramCount\": \"" + string.Join(",", TelegramCount) + "\",\r\n"); if (!DiscordIcon) s.Append("  \"discordIcon\": false,\r\n"); if (Tray.Count > 0) s.Append("  \"trayIcons\": \"" + TrayText + "\",\r\n"); if (DiscordId != "") s.Append("  \"discordId\": \"" + DiscordId + "\",\r\n"); s.Append("  \"dockSize\": " + DockSize + ",\r\n  \"theme\": \"" + Colours + "\",\r\n  \"corners\": \"" + string.Join(",", Corners) + "\",\r\n"); s.Append("  \"engine\": \"" + Engine + "\"\r\n}\r\n");
            // Keep the last good backup when replacing a damaged primary.
            Exchange.Write(FileName, s.ToString(), backup);
        }
    }

    // Runs in the main process, on the UI thread.
    public static class Features
    {
        public static event Action Changed;                         // something was switched: look at Active again
        public static bool KeepTaskbar;
        static readonly Dictionary<string, IModule> modules = new Dictionary<string, IModule>();
        static readonly Dictionary<string, string> errors = new Dictionary<string, string>();
        static HashSet<string> active = new HashSet<string>(); static string busy; static bool applying, again, stopped, taskbar, initialized;
        public static Config Config = new Config();
        // A choice made in the shell itself and not in the settings window: the Dock dragged to another size, a tile of the control centre.
        public static void Change(Action<Config> set)
        {
            try { Config.Edit(set); } catch (Exception e) { Log.Error("settings", e); return; }
            if (Config.Only == null) Apply();
        }
        static void OnColours() { if (!stopped && Config.Colours == "auto") Apply(); }

        // The function works right now. Safe from any thread.
        public static bool Active(string id) { return active.Contains(id); }
        static string StateFile { get { return Path.Combine(Log.Dir, "state.txt"); } }

        static IModule Make(string id)
        {
            switch (id)
            {
                case "bar": return new MenuBarModule();
                case "dock": return new DockModule();
                case "tray": return new TrayModule();
                case "mini": return new MinimizeModule();
                case "wins": return new WindowsModule();
                case "gaps": return new GapsModule();
                case "notes": return new NotesModule();
                case "spot": return new SpotlightModule();
                case "start": return new StartModule();
                case "shot": return new MonitorCapture(false);
                case "record": return new MonitorCapture(true);
                case "mission": return new MissionModule();
                case "switch": return new SwitchModule();
                case "look": return new QuickLookModule();
                case "stage": return new StageModule();
                case "hot": return new HotCornersModule();
                case "spotify": return new SpotifyModule();
                case "yandex": return new YandexModule();
                case "discord": return new DiscordModule();
                case "telegram": return new TelegramModule();
                default: return null;                               // display preferences and dependent switches have no module of their own
            }
        }

        public static async void Apply() { await ApplyAsync(); }
        internal static async Task<bool> ApplyAsync()
        {
            if (stopped) return false; again = true; if (applying) return false; applying = true; Shell.ColoursChanged -= OnColours; Shell.ColoursChanged += OnColours;
            try
            {
                while (again && !stopped)
                {
                    again = false; errors.Clear();
                    var next = Config.Load();
                    if (DesktopLayout.Changes(Config, next, !initialized)) await DesktopLayout.Before();
                    if (stopped) break;
                    if (again) continue;
                    initialized = true; Config = next; Theme.Set(Config.Colours);
                    foreach (string id in Config.Ids.Reverse()) if (modules.ContainsKey(id) && !Good(id)) await Off(id);
                    foreach (string id in Config.Ids)
                    {
                        if (stopped || again) break;
                        if (modules.ContainsKey(id) || !Good(id)) continue;
                        busy = id; Publish(); Shell.Start(); bool edge = id == "bar" || id == "dock"; if (edge) GapsModule.Pause(true); await On(id); busy = null;
                        Refresh(); if (edge) GapsModule.Pause(false);
                    }
                    if (!stopped && !again) try { WindowsModule.Check(Config); } catch (Exception e) { Log.Error("wins", e); errors["wins"] = Log.Message(e); }
                    if (!stopped && !again) { busy = "cursors"; Publish(); await Pointer(); busy = null; }
                    Refresh(); if (modules.Count == 0) Shell.Stop(); // everything off: no hooks, no timer
                }
            }
            catch (Exception e) { Log.Error("features", e); return false; }
            finally { applying = false; busy = null; DesktopLayout.After(); if (!stopped) Publish(); }
            return !stopped;
        }
        // Wanted, and nothing it depends on has failed.
        static bool Good(string id) { return Config.On(id) && !errors.ContainsKey(id) && Config.RequirementsMet(id, Good); }
        static HashSet<string> told = new HashSet<string>(); static string toldValues; // what Changed was last raised for
        static void Refresh()
        {
            var now = new HashSet<string>(modules.Keys); foreach (string i in new[] { "icons", "cc", "snap", "batteries", "weather", "micuse", "locuse", "hide", "dockAll", "dockEach", "peek", "widgetsAll", "games", "gameIcons", "gameArt", "wallpapers", "spaces", "startFull", "startUsed", "startRecent", "winDock", "barOnWin", "captureWindow" }) if (Good(i)) now.Add(i);
            string v = Config.Values + Theme.Light; bool changed = !now.SetEquals(told) || v != toldValues; toldValues = v; active = now; told = now; // not compared with active: Off has taken the function out of it already
            Publish(); if (!changed || Changed == null) return;
            foreach (Action a in Changed.GetInvocationList()) try { a(); } catch (Exception e) { Log.Error("features", e); }
        }

        static async Task On(string id)
        {
            var m = Make(id); if (m == null) return;
            try
            {
                m.Start(); modules[id] = m;
                if (id != "dock") return;
                // The taskbar goes only when the Dock is there with its icons, so the user always has one of them.
                var w = Stopwatch.StartNew(); while (!DockModule.Ready && w.ElapsedMilliseconds < 15000 && !stopped)
                {
                    if (again && !Config.Load().On("dock")) return; // switched off meanwhile; Apply goes round again
                    await Task.Delay(50);
                }
                if (stopped) return;
                if (!DockModule.Ready) throw new TimeoutException("Dock не загрузил значки за 15 секунд");
                if (KeepTaskbar) return;
                Taskbar.Hide(); taskbar = true; await Task.Delay(400); if (!stopped) DockModule.Replace(); // it can go down to the screen edge now
            }
            catch (Exception e)
            {
                Log.Error("start " + id, e); errors[id] = Log.Message(e); if (stopped) return;
                if (id == "dock" && (taskbar || Taskbar.Managed))
                {
                    while (!Taskbar.Restore(0)) { await Task.Delay(250); if (stopped) return; } // never neither of the two
                    taskbar = false;
                }
                if (e is TimeoutException && !retried) { retried = true; Later(); } // a slow sign-in
                modules.Remove(id); try { m.Stop(); } catch (Exception x) { Log.Error("stop " + id, x); }
            }
        }
        static bool retried;
        static async void Later() { await Task.Delay(20000); if (!stopped && errors.ContainsKey("dock")) Apply(); }
        static async Task Off(string id)
        {
            busy = id; Publish();
            if (id == "dock" && taskbar)
            {
                // The other way round: first the taskbar is back, then the Dock goes.
                while (!Taskbar.Restore(0))
                {
                    await Task.Delay(250); if (stopped) return;
                    if (Config.Load().On("dock")) try { Taskbar.Hide(); busy = null; return; } catch (TimeoutException) { } // Explorer is still away
                }
                taskbar = false; await Task.Delay(150); if (stopped) return;
            }
            var m = modules[id]; modules.Remove(id); active = new HashSet<string>(active.Where(x => x != id));
            try { m.Stop(); } catch (Exception e) { Log.Error("stop " + id, e); }
            busy = null; Refresh();
        }
        static async Task Pointer()
        {
            if (Config.Only != null || !Startup.Installed) return;
            bool want = Config.On("cursors");
            try { await Task.Run(delegate { if (want) { if (MacCursors.Unfinished || (!MacCursors.Ours && !MacCursors.UserChose)) MacCursors.Install(); } else if (MacCursors.Ours || MacCursors.UserChose || MacCursors.Unfinished) MacCursors.Restore(); }); }
            catch (Exception e) { Log.Error("cursors", e); errors["cursors"] = Log.Message(e); }
        }

        // For the settings window: "id on", "id off", "id busy" or "id error text", one per line.
        static string published;
        static void Publish()
        {
            if (Config.Only != null) return;
            var s = new StringBuilder();
            foreach (string id in Config.Ids)
            {
                string e; bool on = id == "cursors" ? Config.On(id) : active.Contains(id);
                s.AppendLine(id + " " + (errors.TryGetValue(id, out e) ? "error " + e.Replace('\r', ' ').Replace('\n', ' ') : busy == id ? "busy" : on ? "on" : "off"));
            }
            // Ephemeral UI state: replace atomically, but don't force dozens of disk flushes during startup.
            string text = s.ToString();
            if (text == published && File.Exists(StateFile)) return;
            try { Exchange.Write(StateFile, text, false, durable: false); published = text; }
            catch (Exception e) { Log.Error("state", e); }
        }

        public static void StopAll()
        {
            if (stopped) return; stopped = true; DesktopLayout.Cancel(); active = new HashSet<string>();
            if (taskbar) try { Taskbar.Restore(2000); } catch (Exception e) { Log.Error("stop", e); } // the watchdog keeps trying
            foreach (string id in Config.Ids.Reverse()) { IModule m; if (modules.TryGetValue(id, out m)) try { m.Stop(); } catch (Exception e) { Log.Error("stop " + id, e); } }
            modules.Clear();
            try { File.Delete(StateFile); } catch { }
        }
    }

    // Autostart and the Start menu entry: plain shortcuts.
    public static class Startup
    {
        const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder"; // what Task Manager writes
        const string AutoDescription = "Запуск MacShell при входе в Windows";
        public static readonly string Exe = typeof(Startup).Assembly.Location;
        // Test builds must not touch cursors and shortcuts of the real copy.
        public static readonly bool Installed = !Log.Test;
        static string Link { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "MacShell.lnk"); } }

        public static bool Auto
        {
            get
            {
                if (!File.Exists(Link)) return false;
                using (var k = Registry.CurrentUser.OpenSubKey(Approved)) { var b = k == null ? null : k.GetValue("MacShell.lnk") as byte[]; return b == null || b.Length == 0 || (b[0] & 1) == 0; }
            }
            set
            {
                if (!Installed) return;
                if (!value) { File.Delete(Link); return; }
                Make(Link, "--autostart", AutoDescription);
                using (var k = Registry.CurrentUser.OpenSubKey(Approved, true)) if (k != null) k.DeleteValue("MacShell.lnk", false);
            }
        }
        public static void MenuEntry()
        {
            if (!Installed || Config.Only != null) return; string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Настройки MacShell.lnk");
            if (Config.Load().Menu && (!File.Exists(f) || string.Equals(Target(f), Exe, StringComparison.OrdinalIgnoreCase))) return; // deleted by the user: so it stays; the program has moved: make it again
            Make(f, "--settings", "Включить или выключить функции MacShell");
            Config.Edit(c => c.Menu = true);
        }
        // A shortcut from before --autostart existed would open the settings at every sign-in when everything is off.
        public static void Update()
        {
            if (!Installed || Config.Only != null || !File.Exists(Link)) return;
            UpdateAutostart(Link);
        }
        internal static void UpdateAutostart(string file)
        {
            dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(file);
            if ((string)s.Arguments == "--autostart" && string.Equals((string)s.TargetPath, Exe, StringComparison.OrdinalIgnoreCase))
            {
                // Migrate only our old label. Keep custom descriptions, working folders and icons.
                if ((string)s.Description == "MacShell: вид и поведение macOS") { s.Description = AutoDescription; s.Save(); }
                return;
            }
            Make(file, "--autostart", AutoDescription);
        }
        static string Target(string file) { dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(file); return (string)s.TargetPath; }
        static void Make(string file, string args, string text)
        {
            dynamic s = ((dynamic)Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"))).CreateShortcut(file);
            s.TargetPath = Exe; s.Arguments = args; s.WorkingDirectory = Path.GetDirectoryName(Exe); s.Description = text; s.Save();
        }
    }

    // The macOS cursors in the user's registry. The files are inside MacShell.exe and are put beside the user's settings, because Windows
    // reads them at every sign-in. The values from before are in cursors\previous.json there, written by this class or by
    // tools\cursors\install-cursors.ps1 in the same format.
    public static class MacCursors
    {
        const string Key = @"Control Panel\Cursors", Scheme = "macOS (MacShell)";
        static readonly string[] Roles = { "Arrow", "Help", "AppStarting", "Wait", "Crosshair", "IBeam", "NWPen", "No", "SizeNS", "SizeWE", "SizeNWSE", "SizeNESW", "SizeAll", "UpArrow", "Hand", "Pin", "Person" };
        static string Dir { get { return Path.Combine(Log.Dir, "cursors"); } }
        static void Unpack()
        {
            Directory.CreateDirectory(Dir); if (Dir.Contains(",")) throw new InvalidOperationException("В пути к курсорам есть запятая"); // a scheme is a list with commas
            foreach (string r in Roles) using (var s = typeof(MacCursors).Assembly.GetManifestResourceStream("cursors." + Path.GetFileName(FileOf(r))))
            {
                if (s == null) throw new InvalidOperationException("Нет файла курсора"); using (var f = File.Create(FileOf(r))) s.CopyTo(f);
            }
        }
        static string Backup { get { return Path.Combine(Dir, "previous.json"); } }
        static string FileOf(string role) { return Path.Combine(Dir, role + (role == "AppStarting" || role == "Wait" ? ".ani" : ".cur")); }
        static string Arrow { get { using (var k = Registry.CurrentUser.OpenSubKey(Key)) return k == null ? "" : k.GetValue("Arrow", "", RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? ""; } }

        public static bool Ours { get { return string.Equals(Arrow, FileOf("Arrow"), StringComparison.OrdinalIgnoreCase); } }
        // We installed ours, and the user has picked others in Windows since. Those stay.
        public static bool UserChose { get { return !Ours && !Unfinished && File.Exists(Backup); } }
        // Install was interrupted half way: the set is mixed, and nobody chose it.
        static string Marker { get { return Path.Combine(Dir, "installing"); } }
        public static bool Unfinished { get { return File.Exists(Marker) && File.Exists(Backup); } }

        [DllImport("user32.dll", SetLastError = true)] static extern bool SystemParametersInfo(uint a, uint p, IntPtr d, uint f);
        static void Reload() { if (!SystemParametersInfo(0x57, 0, IntPtr.Zero, 2)) throw new System.ComponentModel.Win32Exception(); } // SPI_SETCURSORS

        class Value { public string Key, Name, Kind; public bool Exists; public object Data; }
        static Value Read(string key, string name)
        {
            var v = new Value { Key = key, Name = name };
            using (var k = Registry.CurrentUser.OpenSubKey(key))
                if (k != null && k.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase)) { v.Exists = true; v.Kind = k.GetValueKind(name).ToString(); v.Data = k.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames); }
            return v;
        }
        static string Quote(string s)
        {
            if (s == null) return "null"; var b = new StringBuilder("\"");
            foreach (char c in s) { if (c == '"' || c == '\\') b.Append('\\').Append(c); else if (c < 32) b.Append("\\u" + ((int)c).ToString("x4")); else b.Append(c); }
            return b.Append('"').ToString();
        }

        public static void Install()
        {
            Unpack();
            if (!File.Exists(Backup))
            {
                if (Ours) throw new InvalidOperationException("Прежние курсоры неизвестны");
                var all = new[] { "", "Scheme Source" }.Concat(Roles).Select(n => Read(Key, n)).ToList(); all.Add(Read(Key + "\\Schemes", Scheme));
                bool had; using (var k = Registry.CurrentUser.OpenSubKey(Key + "\\Schemes")) had = k != null;
                foreach (var v in all) if (v.Exists && v.Kind != "String" && v.Kind != "ExpandString" && v.Kind != "DWord") throw new InvalidOperationException("Непонятное значение курсора " + v.Name);
                var s = new StringBuilder("{\r\n \"Saved\": " + Quote(DateTime.Now.ToString("s")) + ",\r\n \"SchemesKeyExisted\": " + (had ? "true" : "false") + ",\r\n \"Values\": [\r\n");
                s.Append(string.Join(",\r\n", all.Select(v => "  { \"Key\": " + Quote(v.Key) + ", \"Name\": " + Quote(v.Name) + ", \"Exists\": " + (v.Exists ? "true" : "false") + ", \"Kind\": " + Quote(v.Kind) + ", \"Data\": " + (v.Data is int ? v.Data.ToString() : Quote(v.Data as string)) + " }")));
                File.WriteAllText(Backup + ".tmp", s.Append("\r\n ]\r\n}\r\n").ToString(), new UTF8Encoding(true)); File.Move(Backup + ".tmp", Backup);
            }
            File.WriteAllText(Marker, "");
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                foreach (string r in Roles) k.SetValue(r, FileOf(r), RegistryValueKind.String);
                using (var c = k.CreateSubKey("Schemes")) c.SetValue(Scheme, string.Join(",", Roles.Select(FileOf)), RegistryValueKind.String);
                k.SetValue("", Scheme, RegistryValueKind.String); k.SetValue("Scheme Source", 1, RegistryValueKind.DWord);
            }
            Reload(); File.Delete(Marker);
        }

        // A single role can be changed in Windows without changing the arrow. Return true if the user chose other cursors.
        public static bool Restore()
        {
            if (!File.Exists(Backup)) { if (Ours) throw new InvalidOperationException("нет файла с прежними курсорами. Выберите курсоры в параметрах мыши Windows"); return false; }
            string s = File.ReadAllText(Backup); var all = Parse(s);
            if (all.Count != 20) throw new InvalidDataException("Файл с прежними курсорами повреждён");
            bool keep = false, scheme = string.Equals(Read(Key, "").Data as string, Scheme, StringComparison.OrdinalIgnoreCase);
            foreach (var v in all)
            {
                var now = Read(v.Key, v.Name);
                if (v.Key == Key && Roles.Contains(v.Name))
                {
                    if (!string.Equals(now.Data as string, FileOf(v.Name), StringComparison.OrdinalIgnoreCase))
                    {
                        if (now.Exists != v.Exists || (v.Exists && !Equals(now.Data, v.Data))) keep = true;
                        continue;
                    }
                }
                else if (v.Key == Key && v.Name == "") { if (!scheme) continue; }
                else if (v.Key == Key && v.Name == "Scheme Source") { if (!scheme || !Equals(now.Data, 1)) continue; }
                else if (v.Key != Key + "\\Schemes" || v.Name != Scheme || !string.Equals(now.Data as string, string.Join(",", Roles.Select(FileOf)), StringComparison.OrdinalIgnoreCase)) continue;
                if (!v.Exists) { using (var k = Registry.CurrentUser.OpenSubKey(v.Key, true)) if (k != null) k.DeleteValue(v.Name, false); }
                else using (var k = Registry.CurrentUser.CreateSubKey(v.Key)) k.SetValue(v.Name, v.Data, (RegistryValueKind)Enum.Parse(typeof(RegistryValueKind), v.Kind));
            }
            if (Regex.IsMatch(s, "\"SchemesKeyExisted\"\\s*:\\s*false"))
            {
                bool empty; using (var k = Registry.CurrentUser.OpenSubKey(Key + "\\Schemes")) empty = k != null && k.ValueCount == 0 && k.SubKeyCount == 0;
                if (empty) Registry.CurrentUser.DeleteSubKey(Key + "\\Schemes", false);
            }
            Reload();
            File.Delete(Marker); File.Delete(Backup); return keep; // last, so that a failed run can be repeated
        }
        static List<Value> Parse(string s)
        {
            // PowerShell writes a missing value as {}.
            const string str = "\"((?:[^\"\\\\]|\\\\.)*)\"";
            Func<Group, string> un = g => g.Success ? Regex.Replace(g.Value, @"\\(u[0-9a-fA-F]{4}|.)", m => m.Groups[1].Length == 5 ? ((char)Convert.ToInt32(m.Groups[1].Value.Substring(1), 16)).ToString() : m.Groups[1].Value == "n" ? "\n" : m.Groups[1].Value == "r" ? "\r" : m.Groups[1].Value == "t" ? "\t" : m.Groups[1].Value) : null;
            var l = new List<Value>();
            foreach (Match m in Regex.Matches(s, "\"Key\"\\s*:\\s*" + str + "\\s*,\\s*\"Name\"\\s*:\\s*" + str + "\\s*,\\s*\"Exists\"\\s*:\\s*(true|false)\\s*,\\s*\"Kind\"\\s*:\\s*(?:null|\\{\\s*\\}|" + str + ")\\s*,\\s*\"Data\"\\s*:\\s*(?:null|\\{\\s*\\}|(-?\\d+)|" + str + ")"))
            {
                var v = new Value { Key = un(m.Groups[1]), Name = un(m.Groups[2]), Exists = m.Groups[3].Value == "true", Kind = un(m.Groups[4]) };
                v.Data = m.Groups[5].Success ? (object)(int)long.Parse(m.Groups[5].Value) : un(m.Groups[6]) ?? ""; l.Add(v);
            }
            return l;
        }
    }
}
