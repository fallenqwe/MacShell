// Installed titles come from manifests. Steam's optional offline cache supplies
// their kind, primary genre and icon source. An unknown format never blocks an install.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace MacShell
{
    static class SteamFiles
    {
        static readonly Regex field = new Regex(@"""(?<key>\w+)""\s*""(?<value>(?:\\.|[^""\\])*)""", RegexOptions.CultureInvariant);
        public static string Field(string text, string name)
        {
            foreach (Match m in field.Matches(text ?? ""))
                if (string.Equals(name, m.Groups[1].Value, StringComparison.OrdinalIgnoreCase))
                    return m.Groups[2].Value.Replace(@"\\", @"\").Replace("\\\"", "\"");
            return "";
        }
        public static string Home()
        {
            try
            {
                foreach (var path in new[] {
                    Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string,
                    Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null) as string,
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam") })
                    if (ShelfFiles.Local(path) && Directory.Exists(path)) return Path.GetFullPath(path);
            }
            catch { }
            return null;
        }
        public static IEnumerable<string> Apps(string steam)
        {
            if (string.IsNullOrEmpty(steam)) yield break;
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var own = Path.Combine(steam, "steamapps");
            paths.Add(own); yield return own;
            var text = ShelfFiles.Text(Path.Combine(own, "libraryfolders.vdf")) ??
                       ShelfFiles.Text(Path.Combine(steam, "config", "libraryfolders.vdf"));
            foreach (Match m in field.Matches(text ?? ""))
            {
                var key = m.Groups[1].Value; int n;
                if (!string.Equals(key, "path", StringComparison.OrdinalIgnoreCase) && !int.TryParse(key, out n)) continue;
                var folder = m.Groups[2].Value.Replace(@"\\", @"\");
                if (!ShelfFiles.Local(folder)) continue;
                string dir = Path.Combine(Path.GetFullPath(folder), "steamapps");
                if (Directory.Exists(dir) && paths.Add(dir)) yield return dir;
            }
        }

        // Several people may sign in to Steam on one PC, and the Workshop folder is shared between their accounts.
        // The window can show the wallpapers of one of them. Never log account numbers or names.
        static readonly Regex item = new Regex(@"""(?<id>\d{5,20})""\s*\{(?<body>[^{}]*)\}", RegexOptions.CultureInvariant);
        public static uint Account(string steam)
        {
            try
            {
                var now = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", null);
                if (now is int && (int)now != 0) return unchecked((uint)(int)now);
            }
            catch { }
            return Recent(ShelfFiles.Text(Path.Combine(steam ?? "", "config", "loginusers.vdf")));
        }
        internal static uint Recent(string text)
        {
            ulong id;
            foreach (Match m in item.Matches(text ?? ""))
                if (Field(m.Groups["body"].Value, "MostRecent") == "1" && ulong.TryParse(m.Groups["id"].Value, out id)) return unchecked((uint)id);
            return 0;
        }
        // Workshop item -> the accounts Steam keeps it for, with spaces around each. An item that Steam says nothing about yet is absent.
        public static Dictionary<string, string> Owners(string steam, string apps, string app)
        {
            var result = new Dictionary<string, string>();
            string text = ShelfFiles.Text(Path.Combine(apps, "workshop", "appworkshop_" + app + ".acf"), 16777216);
            int from = (text ?? "").IndexOf("\"WorkshopItemDetails\"", StringComparison.OrdinalIgnoreCase);
            if (from >= 0) foreach (Match m in item.Matches(text, from))
            {
                string by = Field(m.Groups["body"].Value, "subscribedby"); uint id;
                if (!uint.TryParse(by, out id) || id == 0) continue;
                result[m.Groups["id"].Value] = " " + id + " ";
            }
            // An account sharing every item with someone else need not appear in the manifest at all.
            if (string.IsNullOrEmpty(steam)) return result;
            foreach (var user in ShelfFiles.Dirs(Path.Combine(steam, "userdata")))
            {
                string one = Path.GetFileName(user); uint account;
                if (!uint.TryParse(one, out account) || account == 0 || one != account.ToString()) continue;
                foreach (Match m in field.Matches(ShelfFiles.Text(Path.Combine(user, "ugc", app + "_subscriptions.vdf"), 16777216) ?? ""))
                {
                    string id = m.Groups["value"].Value, had;
                    if (!string.Equals(m.Groups["key"].Value, "publishedfileid", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!result.TryGetValue(id, out had)) had = " ";
                    if (!had.Contains(" " + one + " ")) result[id] = had + one + " ";
                }
            }
            return result;
        }
        public static string Person(string steam, string account)
        {
            string name = Field(ShelfFiles.Text(Path.Combine(steam ?? "", "userdata", account, "config", "localconfig.vdf"), 16777216), "PersonaName");
            return ShelfFiles.Title(name, "Аккаунт " + account);
        }

        public sealed class Info
        {
            public string Kind, Genre, Exe;
            public bool IsGame
            {
                get
                {
                    switch ((Kind ?? "").ToLowerInvariant())
                    {
                        case "": case "game": case "demo": case "mod": case "beta": case "playtest": return true;
                        default: return false;
                    }
                }
            }
        }
        static string Genre(string value)
        {
            switch (value)
            {
                case "1": return "Экшен";
                case "2": return "Стратегия";
                case "3": return "Ролевая игра";
                case "4": return "Казуальная";
                case "9": return "Гонки";
                case "18": return "Спорт";
                case "23": return "Инди";
                case "25": return "Приключение";
                case "28": return "Симулятор";
                case "29": return "ММО";
                default: return null;
            }
        }

        // See the file layout in github.com/xPaw/SteamAppInfo. Read just the index
        // first. Most shards contain no installed games. Never cache Steam account data.
        public static Dictionary<uint, Info> Metadata(string steam, HashSet<uint> ids, Func<bool> stop)
        {
            var result = new Dictionary<uint, Info>();
            if (ids.Count == 0) return result;
            var root = Path.Combine(steam, "appcache");
            var legacy = Path.Combine(root, "appinfo.vdf");
            if (File.Exists(legacy)) Read(legacy, ids, result);
            foreach (var file in ShelfFiles.Files(Path.Combine(root, "appinfo"), "appinfo_??.vdf"))
            {
                if (stop() || result.Count == ids.Count) break;
                Read(file, ids, result);
            }
            return result;
        }
        static void Read(string file, HashSet<uint> ids, Dictionary<uint, Info> result)
        {
            try
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new BinaryReader(stream))
                {
                    uint version = r.ReadUInt32();
                    if (r.ReadUInt32() != 1) return;
                    if (version == 0x0756442A)
                    {
                        stream.Position = 16;
                        uint count = r.ReadUInt32(), indexSize = r.ReadUInt32(), keyCount = r.ReadUInt32(), keySize = r.ReadUInt32();
                        long table = 44L + indexSize, start = table + keySize;
                        if (start > stream.Length || count > 100000 || indexSize > 16777216 || keySize > 16777216) return;
                        string[] keys = null;
                        stream.Position = 44;
                        for (int i = 0; i < count && stream.Position + 16 <= table; i++)
                        {
                            uint id = r.ReadUInt32(), offset = r.ReadUInt32(), size = r.ReadUInt32(), length = r.ReadUInt32();
                            long next = stream.Position + length;
                            if (next > table) return;
                            if (ids.Contains(id) && size > 20 && start + offset + size <= stream.Length)
                            {
                                if (keys == null) { stream.Position = table; keys = Keys(r, keyCount, start); }
                                Record(r, id, start + offset + 20, start + offset + size, keys, result);
                            }
                            stream.Position = next;
                        }
                    }
                    else if (version >= 0x07564427 && version <= 0x07564429)
                    {
                        string[] keys = null;
                        long limit = stream.Length;
                        if (version == 0x07564429)
                        {
                            limit = r.ReadInt64();
                            if (limit < 16 || limit >= stream.Length || stream.Length - limit > 33554432) return;
                            stream.Position = limit; keys = Keys(r, r.ReadUInt32(), stream.Length); stream.Position = 16;
                        }
                        int skip = version == 0x07564427 ? 40 : 60;
                        for (int i = 0; i < 1000000 && stream.Position + 8 <= limit; i++)
                        {
                            uint id = r.ReadUInt32(), size = r.ReadUInt32();
                            long next = stream.Position + size;
                            if (id == 0 || next > limit || size < skip) break;
                            if (ids.Contains(id)) Record(r, id, stream.Position + skip, next, keys, result);
                            stream.Position = next;
                        }
                    }
                }
            }
            catch (Exception) { } // file missing, currently being rewritten or a newer format
        }
        static string[] Keys(BinaryReader r, uint count, long end)
        {
            if (count > 400000) throw new InvalidDataException();
            var keys = new string[count];
            for (int i = 0; i < keys.Length; i++) keys[i] = Word(r, end);
            return keys;
        }
        static string Word(BinaryReader r, long end)
        {
            var bytes = new List<byte>();
            while (r.BaseStream.Position < end && bytes.Count < 65536)
            {
                byte b = r.ReadByte();
                if (b == 0) return Encoding.UTF8.GetString(bytes.ToArray());
                bytes.Add(b);
            }
            throw new InvalidDataException();
        }
        static void Record(BinaryReader r, uint id, long pos, long end, string[] keys, Dictionary<uint, Info> result)
        {
            if (end <= pos || end - pos > 8388608) return;
            var info = new Info();
            try
            {
                r.BaseStream.Position = pos;
                var parents = new string[32];
                int depth = 0;
                while (r.BaseStream.Position < end)
                {
                    byte type = r.ReadByte();
                    if (type == 8) { if (--depth <= 0) break; continue; }
                    string key = keys == null ? Word(r, end) : keys[r.ReadUInt32()];
                    if (type == 0) { if (depth >= parents.Length || (depth == 1 && key == "depots")) break; parents[depth++] = key; continue; }
                    if (depth < 1) return;
                    string value;
                    switch (type)
                    {
                        case 1: value = Word(r, end); break;
                        case 2: value = r.ReadUInt32().ToString(); break;
                        case 3: case 4: case 6: r.BaseStream.Position += 4; continue;
                        case 7: case 10: r.BaseStream.Position += 8; continue;
                        default: return;
                    }
                    if (depth == 1) continue;
                    if (key == "type" && depth == 2 && parents[1] == "common") info.Kind = value;
                    if (key == "primary_genre" && parents[1] == "common") info.Genre = Genre(value) ?? info.Genre;
                    if (parents[depth - 1] == "genres" && info.Genre == null) info.Genre = Genre(value);
                    if (key == "executable" && parents[1] == "config" && info.Exe == null && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) info.Exe = value;
                }
            }
            catch (Exception) { }
            finally { if (!string.IsNullOrEmpty(info.Kind)) result[id] = info; }
        }
    }
}
