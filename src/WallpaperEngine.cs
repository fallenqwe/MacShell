// Local Wallpaper Engine projects. Use the engine's CLI, never write config.json.
// The ordinal of an active monitor and a saved "MonitorN" profile are different.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace MacShell
{
    sealed class WallpaperEngine
    {
        public readonly string Executable;
        public readonly List<MonitorInfo> Displays;
        public bool Running { get; private set; }
        public WallpaperEngine(string exe, List<MonitorInfo> displays, bool running) { Executable = exe; Displays = displays; Running = running; }
        static string Active()
        {
            foreach (var name in new[] { "wallpaper32", "wallpaper64" })
            foreach (var p in Process.GetProcessesByName(name))
            using (p)
            {
                try
                {
                    string exe = p.MainModule.FileName;
                    if (ShelfFiles.Local(exe) && File.Exists(Path.Combine(Path.GetDirectoryName(exe), "config.json"))) return exe;
                }
                catch { }
            }
            return null;
        }
        public static void Scan(ShelfCatalog catalog)
        {
            string steam = SteamFiles.Home(), running = Active(), exe = running;
            var libraries = SteamFiles.Apps(steam).ToList();
            foreach (var apps in libraries)
            {
                var home = Path.Combine(apps, @"common\wallpaper_engine");
                if (exe == null) exe = ShelfFiles.Under(home, "wallpaper32.exe") ?? ShelfFiles.Under(home, "wallpaper64.exe");
            }
            if (exe == null) { catalog.Message = "Установите и запустите Wallpaper Engine в Steam."; return; }
            string root = Path.GetDirectoryName(exe);
            catalog.Engine = new WallpaperEngine(exe, MonitorInfo.All(), running != null);
            var local = Directory.GetParent(root)?.Parent;
            if (local != null && local.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase) && !libraries.Contains(local.FullName, StringComparer.OrdinalIgnoreCase))
                libraries.Add(local.FullName);
            foreach (var folder in libraries)
            {
                var pool = Path.Combine(folder, @"workshop\content\431960");
                if (ShelfFiles.Folder(pool)) Projects(catalog, pool, "Workshop", SteamFiles.Owners(steam, folder, "431960"));
            }
            Projects(catalog, Path.Combine(root, @"projects\myprojects"), "Мои обои");
            Projects(catalog, Path.Combine(root, @"projects\defaultprojects"), "Встроенные");
            catalog.People(SteamFiles.Account(steam).ToString(), id => SteamFiles.Person(steam, id));
            if (!catalog.Engine.Running) catalog.Message = "Wallpaper Engine закрыт. Запустите его, чтобы менять обои.";
        }
        static bool IsImage(string file)
        {
            switch (Path.GetExtension(file)?.ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".png": case ".bmp": case ".webp": case ".gif": return true;
                default: return false;
            }
        }
        public static void Projects(ShelfCatalog catalog, string root, string source, Dictionary<string, string> owners = null)
        {
            if (!catalog.Observe(root, true)) return;
            foreach (var dir in ShelfFiles.Dirs(root))
            {
                if (catalog.Stop()) return;
                try
                {
                    string owner = null; owners?.TryGetValue(Path.GetFileName(dir), out owner);
                    string path = Path.Combine(dir, "project.json");
                    var data = ShelfFiles.Json(path, 8388608);
                    if (data == null) continue;
                    string type = ShelfFiles.Get(data, "type").ToLowerInvariant(), file = ShelfFiles.Get(data, "file");
                    string ext = Path.GetExtension(file).ToLowerInvariant();
                    if (type.Length == 0)
                    {
                        if (ext == ".mp4" || ext == ".webm") type = "video";
                        else if (ext == ".html" || ext == ".htm") type = "web";
                        else if (ext == ".json" || ext == ".pkg") type = "scene";
                    }
                    // Executable Workshop projects require a separate trust decision in Wallpaper Engine.
                    string kind = type == "scene" ? "Сцена" : type == "web" ? "Веб" : type == "video" ? "Видео" : null;
                    if (kind == null || ext == ".exe" || ext == ".scr" || ext == ".bat" || ext == ".cmd") continue;
                    string content = ShelfFiles.Under(dir, file);
                    if (content == null && type == "scene") content = ShelfFiles.Under(dir, Path.ChangeExtension(file, ".pkg")) ?? ShelfFiles.Under(dir, "scene.pkg");
                    if (content == null) continue;
                    string art = ShelfFiles.Under(dir, ShelfFiles.Get(data, "preview"));
                    if (!IsImage(art)) art = ShelfFiles.Files(dir, "preview.*").FirstOrDefault(IsImage);
                    var tags = ShelfFiles.Value(data, "tags") as object[] ?? new object[0];
                    var id = "wall:" + source + ":" + Path.GetFileName(dir);
                    catalog.Items.Add(new ShelfEntry { Title = ShelfFiles.Title(ShelfFiles.Get(data, "title"), Path.GetFileName(dir)),
                        Id = id, Source = source, Genre = kind, Tags = string.Join(" ", tags.OfType<string>().Take(30)),
                        Target = path, Art = art, Directory = dir, Type = type, Wide = true, Owner = owner });
                }
                catch { } // a Workshop download can be replaced during enumeration
            }
        }
        public static string ScreenName(MonitorInfo m, int index)
        {
            int n;
            string device = m.Device ?? "";
            return (device.StartsWith(@"\\.\DISPLAY", StringComparison.OrdinalIgnoreCase) && int.TryParse(device.Substring(11), out n) && n > 0
                ? n : index + 1).ToString();
        }
        public static string Description(MonitorInfo m, int index)
        {
            return "Экран " + ScreenName(m, index) + "  ·  " + m.Bounds.Width + " × " + m.Bounds.Height + (m.Primary ? "  ·  основной" : "");
        }
        internal bool SameScreens(List<MonitorInfo> now)
        {
            if (now.Count != Displays.Count) return false;
            // Refuse a stale click after a hot-plug or a rearrangement. Rebuild the buttons first.
            for (int i = 0; i < now.Count; i++)
            {
                var m = now[i]; var before = Displays[i];
                if (m.Device != before.Device || m.Handle != before.Handle || !m.Bounds.Equals(before.Bounds) || m.Primary != before.Primary) return false;
            }
            return true;
        }
        internal string Arguments(ShelfEntry item, int index, List<MonitorInfo> now)
        {
            if (index < 0 || index >= Displays.Count || !SameScreens(now)) return null;
            if (item == null || !ShelfFiles.Local(item.Target) || item.Target.IndexOf('"') >= 0 ||
                !string.Equals(Path.GetFileName(item.Target), "project.json", StringComparison.OrdinalIgnoreCase) ||
                !File.Exists(item.Target) || (item.Type != "video" && item.Type != "scene" && item.Type != "web")) return null;
            return "-control openWallpaper -file \"" + item.Target + "\" -monitor " + index;
        }
        public string Apply(ShelfEntry item, int index)
        {
            var args = Arguments(item, index, MonitorInfo.All());
            if (args == null) return "Изменились экраны или файл обоев. Обновите список.";
            if (!string.Equals(Active(), Executable, StringComparison.OrdinalIgnoreCase)) return "Запустите Wallpaper Engine и обновите список.";
            var screen = Displays[index].Bounds; var before = WallpaperStill.Begin(screen);
            using (var p = Process.Start(new ProcessStartInfo(Executable, args)
            {
                WorkingDirectory = Path.GetDirectoryName(Executable), UseShellExecute = false, CreateNoWindow = true
            }))
            {
                if (p == null || !p.WaitForExit(5000) || p.ExitCode != 0) return "Wallpaper Engine не подтвердил получение команды.";
            }
            WallpaperStill.Follow(before, screen);
            return null;
        }
        // The engine may take the foreground for a moment while it changes the picture. Its own library window is another program.
        public static bool Owns(IntPtr window)
        {
            uint pid; Native.GetWindowThreadProcessId(window, out pid);
            try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName.Equals("wallpaper32", StringComparison.OrdinalIgnoreCase) || p.ProcessName.Equals("wallpaper64", StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }
        public void Start() { Native.Open(Executable, null, Path.GetDirectoryName(Executable)); }
    }
}
