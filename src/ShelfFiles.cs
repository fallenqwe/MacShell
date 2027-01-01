// Shared by the two Dock collections. Only local files, never a crawl of the
// whole disk. A broken shortcut or half-written manifest is just one missing card.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace MacShell
{
    static class ShelfFiles
    {
        public static bool Local(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || path[1] != ':' || !char.IsLetter(path[0]) ||
                (path[2] != '/' && path[2] != '\\') || path.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || path.IndexOf(':', 2) >= 0) return false;
            try { return new DriveInfo(path.Substring(0, 1)).DriveType == DriveType.Fixed && Path.GetFullPath(path).Length >= 3; }
            catch { return false; }
        }
        public static string Under(string dir, string relative)
        {
            if (string.IsNullOrWhiteSpace(relative)) return null;
            try
            {
                if (Path.IsPathRooted(relative) || relative.Contains(":") || relative.Contains("\"")) return null;
                var prefix = Path.GetFullPath(dir).TrimEnd('\\') + "\\";
                var path = Path.GetFullPath(Path.Combine(prefix, relative));
                return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && File.Exists(path) ? path : null;
            }
            catch { return null; }
        }
        public static string Text(string path, int max = 2097152, bool strict = false)
        {
            try
            {
                using (var s = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (s.Length > max) return strict ? "" : null; // Present but too large to be valid JSON.
                    using (var r = new StreamReader(s)) return r.ReadToEnd();
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
            catch (Exception) when (!strict) { return null; }
        }
        public static Dictionary<string, object> Json(string path, int max = 2097152)
        {
            var text = Text(path, max);
            if (text == null) return null;
            try { return new JavaScriptSerializer { MaxJsonLength = max }.DeserializeObject(text) as Dictionary<string, object>; }
            catch { return null; }
        }
        public static object Value(Dictionary<string, object> obj, string key)
        {
            object value; return obj != null && obj.TryGetValue(key, out value) ? value : null;
        }
        public static string Get(Dictionary<string, object> obj, string key)
        {
            return Value(obj, key) as string ?? "";
        }
        public static string[] Files(string dir, string pattern)
        {
            try { return Directory.GetFiles(dir, pattern); } catch { return new string[0]; }
        }
        public static bool Folder(string path)
        {
            try { return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0; }
            catch { return false; }
        }
        public static IEnumerable<string> Dirs(string dir)
        {
            try { return Directory.GetDirectories(dir).Where(Folder); } catch { return new string[0]; }
        }
        public static string Title(string label, string fallback)
        {
            if (string.IsNullOrWhiteSpace(label)) return fallback;
            label = label.Trim().Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');
            return label.Length > 140 ? label.Substring(0, 140) : label;
        }
    }

    sealed class ShelfEntry
    {
        public string Id, Title, Source, Genre, Art, Icon, Target, Directory;
        public string Type, Tags; // wallpaper project type and searchable tags
        public string Owner; // the Steam accounts it was downloaded for: " 1 2 "; null: not from Steam or not known yet
        public bool Wide;
        public string Label(ShelfPrefs p) { return p.Get(Id).Title ?? Title; }
        public string Category(ShelfPrefs p) { return p.Get(Id).Genre ?? Genre ?? "Без жанра"; }
        public string Cover(ShelfPrefs p) { return p.Get(Id).Cover ?? Art; }
    }

    sealed class ShelfCatalog
    {
        public readonly List<ShelfEntry> Items = new List<ShelfEntry>();
        public readonly HashSet<string> Watch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> Nested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public readonly Func<bool> Stop;
        public string Message;
        public WallpaperEngine Engine;
        // The Steam accounts whose wallpapers are on this PC, with their names, the current one first. Empty if there is only one.
        public readonly List<KeyValuePair<string, string>> Accounts = new List<KeyValuePair<string, string>>();
        public string Current = "0";
        public void People(string current, Func<string, string> name)
        {
            Current = current; Accounts.Clear();
            var ids = Items.Where(x => x.Owner != null).SelectMany(x => x.Owner.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)).Distinct().ToList();
            if (ids.All(x => x == current)) return;
            if (ids.Count == 1 && current == "0") return;
            if (current != "0" && !ids.Contains(current)) ids.Add(current);
            Accounts.AddRange(ids.Select(x => new KeyValuePair<string, string>(x, name(x))).OrderByDescending(x => x.Key == current)
                .ThenBy(x => x.Value, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Key));
        }
        // The built-in and own wallpapers, and those Steam says nothing about yet, go with the current account.
        public bool Of(ShelfEntry item, string account)
        {
            return string.IsNullOrEmpty(account) || Accounts.All(x => x.Key != account) ||
                (item.Owner == null ? account == Current : item.Owner.Contains(" " + account + " "));
        }
        public ShelfCatalog(Func<bool> stop) { Stop = stop; }
        // The registry fallback should not interrupt keyboard focus or rebuild
        // the viewport every minute if nothing was installed or removed.
        public bool SameItems(ShelfCatalog old)
        {
            if (old == null || Message != old.Message || Items.Count != old.Items.Count || Engine?.Running != old.Engine?.Running) return false;
            if (Engine != null && !Engine.SameScreens(old.Engine.Displays)) return false;
            if (Current != old.Current || !Accounts.SequenceEqual(old.Accounts)) return false;
            for (int i = 0; i < Items.Count; i++)
            {
                var a = Items[i]; var b = old.Items[i];
                if (a.Id != b.Id || a.Title != b.Title || a.Source != b.Source || a.Genre != b.Genre ||
                    a.Art != b.Art || a.Icon != b.Icon || a.Target != b.Target || a.Directory != b.Directory ||
                    a.Type != b.Type || a.Tags != b.Tags || a.Wide != b.Wide || a.Owner != b.Owner) return false;
            }
            return true;
        }
        public bool Observe(string folder, bool subfolders = false)
        {
            if (!ShelfFiles.Folder(folder)) return false;
            if (Watch.Count < 64) Watch.Add(folder);
            if (subfolders && Watch.Contains(folder)) Nested.Add(folder);
            return true;
        }
    }

    // Preferences contain overrides and user-picked paths, never launch commands.
    sealed class ShelfPrefs
    {
        public sealed class Edit
        {
            public string Title { get; set; }
            public string Genre { get; set; }
            public string Cover { get; set; }
            public bool Star { get; set; }
            public bool Hidden { get; set; }
        }
        public List<string> Games { get; set; } = new List<string>();
        public List<string> Folders { get; set; } = new List<string>();
        public Dictionary<string, Edit> Entries { get; set; } = new Dictionary<string, Edit>(StringComparer.OrdinalIgnoreCase);
        public int Order { get; set; }
        public bool StarsOnly { get; set; }
        public string Account { get; set; } // of Steam, for wallpapers; empty: all
        static readonly Edit plain = new Edit();
        public Edit Get(string id) { Edit e; return Entries.TryGetValue(id, out e) ? e : plain; }
        public Edit Change(string id)
        {
            Edit e; if (!Entries.TryGetValue(id, out e)) Entries[id] = e = new Edit();
            return e;
        }
        bool recovered;
        // Missing is a new library. On a sharing violation retry later, never cache empty choices.
        public static ShelfPrefs Load(string path)
        {
            var json = new JavaScriptSerializer(); bool found = false;
            int bytes = System.Text.Encoding.UTF8.GetMaxByteCount(json.MaxJsonLength);
            foreach (var file in new[] { path, path + ".bak" })
            {
                string data;
                try { data = ShelfFiles.Text(file, bytes, true); }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
                if (data == null) continue;
                found = true;
                try
                {
                    var prefs = json.Deserialize<ShelfPrefs>(data);
                    if (prefs == null || prefs.Games == null || prefs.Folders == null || prefs.Entries == null) continue;
                    prefs.Entries = prefs.Entries.Where(p => p.Value != null).ToDictionary(p => p.Key, p => p.Value, StringComparer.OrdinalIgnoreCase);
                    if (prefs.Order < 0 || prefs.Order > 2) prefs.Order = 0;
                    prefs.recovered = file != path;
                    return prefs;
                }
                catch { }
            }
            // Both are unreadable for good: reading again would never help. They are put aside, and the library works again.
            if (found) foreach (var file in new[] { path, path + ".bak" })
                try { if (File.Exists(file)) File.Copy(file, file + ".bad", true); }
                catch (IOException) { return null; }
                catch (UnauthorizedAccessException) { return null; }
            return new ShelfPrefs();
        }
        internal void Write(string file, string text)
        {
            Exchange.Write(file, text, !recovered); recovered = false;
        }
        public ShelfPrefs ForArt()
        {
            var copy = new ShelfPrefs { Order = Order };
            foreach (var entry in Entries)
            {
                var e = entry.Value;
                copy.Entries[entry.Key] = new Edit { Hidden = e.Hidden, Star = e.Star, Title = e.Title, Cover = e.Cover, Genre = e.Genre };
            }
            return copy;
        }
        public string Serialize() { return new JavaScriptSerializer().Serialize(this); }
        public List<ShelfEntry> Select(List<ShelfEntry> source, string query, bool hidden, bool wallpapers = false)
        {
            var comparer = StringComparer.CurrentCultureIgnoreCase;
            var words = query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var entries = source.Where(x => Get(x.Id).Hidden == hidden && (hidden || !wallpapers || !StarsOnly || Get(x.Id).Star));
            if (words.Length != 0) entries = entries.Where(x =>
            {
                string haystack = x.Label(this) + " " + x.Category(this) + " " + x.Source + " " + x.Tags;
                return words.All(w => haystack.IndexOf(w, StringComparison.CurrentCultureIgnoreCase) >= 0);
            });
            // The saved favorites-only filter from 1.6 remains meaningful only for wallpapers.
            return entries.OrderByDescending(x => !wallpapers && !hidden && Get(x.Id).Star)
                .ThenBy(x => Order == 1 ? x.Source : Order == 2 ? x.Category(this) : "", comparer)
                .ThenBy(x => x.Label(this), comparer).ThenBy(x => x.Id, comparer).ToList();
        }
    }
}
