#if CURRENT
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Web.Script.Serialization;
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
        static void ShelfChecks()
        {
            string dir = Path.Combine(Log.Dir, "shelves-" + Guid.NewGuid().ToString("N"));
            string only = Config.Only; Config.Only = null; Directory.CreateDirectory(dir);
            try
            {
                foreach (string name in new[] { "games", "wallpapers" })
                {
                    var c = new Config();
                    Check(Config.Ids.Contains(name) && !c.On(name), "opt-in " + name);
                    c.Set(name, true); Check(c.On("dock") && c.On(name), "needs Dock");
                    c.Set("dock", false); Check(!c.Wanted(name), "disabled with Dock");
                }
                var view = new Config();
                Check(Config.Ids.Contains("gameIcons") && Config.Ids.Contains("gameArt") && !view.On("gameIcons") && view.On("gameArt"), "game art defaults");
                Check(!view.Allowed("gameIcons") && !view.Allowed("gameArt"), "appearance without games");
                view.Set("games", true); Check(view.Allowed("gameIcons") && view.Wanted("gameArt"), "appearance with games");
                ShelfFilesCheck(dir);
                CoverChecks(dir);
                VisibleCovers(dir);
                var chips = new StackPanel { Orientation = Orientation.Horizontal, Background = Theme.DockSolid };
                foreach (bool wall in new[] { false, true })
                foreach (var icon in ShelfArt.Icon(wall, 52, 84))
                {
                    Check(icon.IsFrozen, "Dock icon");
                    chips.Children.Add(new Image { Width = icon.PixelWidth, Source = icon, Margin = new Thickness(6) });
                }
                Layout(chips, 320, 96); Snapshot(chips, "shelf-icons");
                foreach (bool wall in new[] { false, true }) ShelfLayout(dir, wall);
            }
            finally { Config.Only = only; Theme.Set("dark"); Directory.Delete(dir, true); }
        }
        static void CoverChecks(string dir)
        {
            string store = Path.Combine(dir, "covers");
            var calls = new List<Uri>();
            var bytes = File.ReadAllBytes(FixtureArt(dir, false, "Aerial", 3));
            object image = new { ImageType = "Poster", Url = "https://store-images.s-microsoft.com/image/apps.good" };
            var ms = new { Payload = new { SearchResults = new object[] {
                new { ProductFamilyName = "Games", Title = "Aerial 2", Images = new[] { image } },
                new { ProductFamilyName = "Apps", Title = "Aerial", Images = new[] { image } },
                new { ProductFamilyName = "games", Title = "Aerial® PC", Images = new[] {
                    new { ImageType = "Poster", Url = "https://store-images.s-microsoft.com.example.org/image/apps.no" }, image } }
            } } };
            string data = new JavaScriptSerializer().Serialize(ms);
            Func<Uri, CancellationToken, Task<byte[]>> source = (uri, token) =>
            {
                calls.Add(uri);
                if (uri.Host == "storeedgefd.dsx.mp.microsoft.com") return Task.FromResult(Encoding.UTF8.GetBytes(data));
                if (uri.Host == "store.steampowered.com") return Task.FromResult(Encoding.UTF8.GetBytes(
                    "{\"items\":[{\"type\":\"app\",\"name\":\"Pilot II\",\"id\":3},{\"type\":\"app\",\"name\":\"Pilot\",\"id\":91}]}"));
                if (uri.Host == "static-cdn.jtvnw.net") return Task.FromResult<byte[]>(null);
                if (uri.Host == "en.wikipedia.org") return Task.FromResult(Encoding.UTF8.GetBytes("{}"));
                return Task.FromResult(bytes);
            };
            var covers = new GameCovers(store, source);
            var item = new ShelfEntry { Id = @"file:C:\private\Aerial.exe", Target = @"C:\private\Aerial.exe", Title = "Aerial" };
            Func<bool, BitmapSource> find = online => covers.Find(item, online, CancellationToken.None).GetAwaiter().GetResult();
            Check(find(false) == null && calls.Count == 0, "online search not disabled");
            var poster = find(true);
            Check(poster != null && poster.IsFrozen && calls.Any(x => x.Host == "store-images.s-microsoft.com" && x.AbsolutePath == "/image/apps.good"), "exact Store poster");
            Check(!calls.Any(x => x.ToString().Contains("private") || x.Host.EndsWith(".example.org")), "unsafe cover request");
            calls.Clear(); covers = new GameCovers(store, source);
            Check(find(false) != null && calls.Count == 0, "offline disk cache");
            item.Title = "Pilot"; item.Id = "epic:pilot";
            Check(find(true) != null && calls.Any(x => x.AbsolutePath.Contains("/91/")) && !calls.Any(x => x.AbsolutePath.Contains("/3/")), "exact Steam result");
            calls.Clear(); item.Id = "steam:777";
            Check(find(true) != null && calls.Count == 1 && calls[0].AbsolutePath.Contains("/777/"), "known Steam ID needs no title search");
            calls.Clear(); item.Id = "file:x"; item.Title = @"C:\private\file.exe";
            Check(find(true) == null && calls.Count == 0, "path leaked as title");
            // A cropped banner or a 404 redirect must never displace actual box art.
            var wide = File.ReadAllBytes(FixtureArt(dir, true, "Pilot", 4));
            item.Title = "Aerial";
            var separate = Path.Combine(dir, "wide");
            var pick = new GameCovers(separate, (uri, token) =>
                uri.Host == "storeedgefd.dsx.mp.microsoft.com" ? Task.FromResult(Encoding.UTF8.GetBytes(data)) :
                uri.Host == "store-images.s-microsoft.com" ? Task.FromResult(wide) :
                uri.Host == "static-cdn.jtvnw.net" && uri.AbsolutePath == "/ttv-boxart/Aerial-450x600.jpg" ? Task.FromResult(bytes) :
                Task.FromResult(Encoding.UTF8.GetBytes("{}")));
            var better = pick.Find(item, true, CancellationToken.None).GetAwaiter().GetResult();
            Check(better != null && better.PixelHeight > better.PixelWidth, "stopped at a banner before finding a full cover");
            var disk = new GameCovers(separate, source).Find(item, false, CancellationToken.None).GetAwaiter().GetResult();
            Check(disk != null && disk.PixelHeight > disk.PixelWidth && calls.Count == 0, "lost the best cover offline");
            item.Title = "Unknown";
            Check(find(true) == null && calls.Count > 0, "unrelated title got another game's art");
            calls.Clear(); Check(find(true) == null && calls.Count == 0, "repeat request for missing art");
            item.Title = "Broken"; item.Id = "steam:888"; bytes = Encoding.UTF8.GetBytes("<html>error</html>");
            Check(find(true) == null, "HTML response accepted as a cover");
            calls.Clear(); var cancel = new CancellationTokenSource(); cancel.Cancel();
            try { covers.Find(item, true, cancel.Token).GetAwaiter().GetResult(); } catch (OperationCanceledException) { }
            Check(calls.Count == 0, "network request after closing library"); cancel.Dispose();
            // Two installed editions can map to the same box. Keep the second
            // request local even when both image lanes start at the same time.
            int requests = 0;
            var pair = new GameCovers(Path.Combine(dir, "two-editions"), async (uri, token) =>
            {
                Interlocked.Increment(ref requests);
                await Task.Delay(70, token).ConfigureAwait(false);
                return File.ReadAllBytes(Path.Combine(dir, "cover3.png"));
            });
            var a = pair.Find(new ShelfEntry { Id = "steam:13", Title = "one" }, true, CancellationToken.None);
            var b = pair.Find(new ShelfEntry { Id = "steam:13", Title = "another" }, true, CancellationToken.None);
            Task.WaitAll(a, b);
            Check(requests == 1 && a.Result != null && b.Result != null, "same cover downloaded twice for two installations");
        }
        static void VisibleCovers(string dir)
        {
            string art = FixtureArt(dir, false, "Pilot", 3), icon = FixtureIcon(dir, 1);
            var data = File.ReadAllBytes(art); var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var browser = new ShelfBrowser(false)
            {
                Save = () => { },
                Covers = new GameCovers(Path.Combine(dir, "visible"), (uri, token) =>
                {
                    calls.Enqueue(uri.AbsolutePath); return Task.FromResult(data);
                })
            };
            var items = new ShelfCatalog(() => false);
            var wide = FixtureArt(dir, true, "Banner", 7);
            for (int i = 1; i <= 15; i++) items.Items.Add(new ShelfEntry {
                Id = "steam:" + i, Title = "Pilot " + i.ToString("D2"), Source = "Steam", Icon = icon,
                Art = i == 1 ? art : i == 4 ? wide : null, Wide = i == 4 });
            var prefs = new ShelfPrefs(); prefs.Change("steam:2").Cover = art; prefs.Change("steam:7").Hidden = true;
            try
            {
                browser.Appearance(false, true); browser.Begin(); browser.Show(items, prefs);
                Action draw = () => { Layout(browser, 546, 322); Pump(60); Layout(browser, 546, 322); };
                draw(); draw();
                var watch = Stopwatch.StartNew();
                while (calls.Count < 12 && watch.ElapsedMilliseconds < 2400) Pump(30);
                Pump(100);
                var fetched = calls.Select(x => x.Split('/').Reverse().Skip(1).First()).ToArray();
                Check(calls.Count == 12 && fetched.Distinct().Count() == 12 && fetched.Contains("15") && fetched.Contains("4") &&
                    !fetched.Intersect(new[] { "1", "2", "7" }).Any(), "initial cover fill: " + string.Join(", ", fetched));
                Check(Children<Border>(browser).Count(x => (x.Background as ImageBrush)?.Stretch == Stretch.Uniform) >= 3, "downloaded poster did not replace icon");
                browser.End(); browser.Begin(); Layout(browser, 546, 322);
                Check(Children<Border>(browser).Count(x => (x.Background as ImageBrush)?.Stretch == Stretch.Uniform) >= 3, "posters disappeared for the first frame on reopen");
                Pump(360); Check(calls.Count == 12, "reopening queried cached games");
                string first; while (calls.TryDequeue(out first)) { }
                items.Items.Add(new ShelfEntry { Id = "steam:16", Title = "Pilot 16", Source = "Steam", Icon = icon });
                browser.Appearance(true, true); browser.Show(items, prefs); draw(); Pump(420);
                Check(calls.Count == 0, "network in icon mode");
                browser.Appearance(false, false); draw(); Pump(420);
                Check(calls.Count == 0, "network while offline");
                browser.Appearance(false, true); draw(); Pump(420);
                Check(calls.Count == 1 && calls.Single().Contains("/16/"), "only fetch newly installed games");
                browser.End(); Pump(120);
                // New process, no network and a different Dock. All first-frame
                // images must be usable from the local store, not an icon first.
                var memory = new ShelfPictures();
                var offline = new GameCovers(Path.Combine(dir, "visible"), (url, token) =>
                    { calls.Enqueue("unexpected query"); return Task.FromResult<byte[]>(null); });
                memory.Warm(items, prefs.ForArt(), false, offline, 60);
                var other = new ShelfBrowser(false, memory) { Covers = offline, Save = () => { } };
                try
                {
                    other.Begin(); other.Show(items, prefs); Layout(other, 546, 322); Layout(other, 546, 322);
                    Check(Children<Border>(other).Count(x => (x.Background as ImageBrush)?.Stretch == Stretch.Uniform) >= 3, "cold start lost disk posters");
                    var back = memory.Get(ShelfPictures.Key(items.Items[3], wide, false, false));
                    Check(back != null && GameCovers.Portrait(back.Image) && !back.Search, "local logo preferred to downloaded box");
                    Check(calls.Count == 1 && memory.Count == 15, "warmup needed a network or hidden game");
                }
                finally { other.End(); }

                int started = 0, aborted = 0;
                var delayed = new ShelfBrowser(false) { Covers = new GameCovers(Path.Combine(dir, "delayed"), async (url, token) =>
                {
                    Interlocked.Increment(ref started);
                    try { await Task.Delay(3000, token).ConfigureAwait(false); }
                    finally { if (token.IsCancellationRequested) Interlocked.Increment(ref aborted); }
                    return data;
                }) };
                try
                {
                    delayed.Appearance(false, true); delayed.Begin(); delayed.Show(items, prefs); Pump(420);
                    Check(started == 2, "unbounded cover traffic");
                    delayed.Appearance(false, false); Pump(240);
                    Check(aborted == 2 && started == 2, "disabling online art did not cancel requests");
                    delayed.Appearance(false, true); Pump(400); delayed.End(); Pump(240);
                    Check(started == 4 && aborted == 4, "request outlived the library");
                }
                finally { delayed.End(); }
            }
            finally { browser.End(); }
        }
        static void ShelfFilesCheck(string dir)
        {
            var local = Path.Combine(dir, "Games"); Directory.CreateDirectory(local);
            string game = Path.Combine(local, "Game One"); Directory.CreateDirectory(game);
            string bin = Path.Combine(game, "bin", "x64"); Directory.CreateDirectory(bin);
            var exe = Path.Combine(bin, "GameOne.exe"); File.WriteAllBytes(exe, new byte[0]);
            File.WriteAllText(Path.ChangeExtension(exe, ".pck"), "");
            File.WriteAllText(Path.Combine(game, "unins000.exe"), "");
            string utility = Path.Combine(local, "Tools"); Directory.CreateDirectory(utility);
            File.WriteAllText(Path.Combine(utility, "Tools.exe"), "");
            File.WriteAllText(Path.Combine(local, "Player.exe"), "");
            File.WriteAllText(Path.Combine(local, "Notes.lnk"), "");
            var editor = Path.Combine(local, "EditorSuite");
            Directory.CreateDirectory(Path.Combine(editor, @"Engine\Binaries\Win64"));
            File.WriteAllText(Path.Combine(editor, @"Engine\Binaries\Win64\UnrealEditor.exe"), "");
            File.WriteAllText(Path.Combine(editor, "EditorSuite.exe"), "");
            File.WriteAllText(Path.Combine(local, "setup.exe"), "");
            Directory.CreateDirectory(Path.Combine(local, "Support"));
            var cat = new ShelfCatalog(() => false);
            cat.Observe(local); // A previous source already watches just this directory.
            var games = new GameLibrary(cat); games.Standalone(local);
            Check(cat.Items.Count == 1 && cat.Items[0].Target == exe, "folder name alone admitted ordinary software");
            games.Manual(exe);
            Check(cat.Items.Count == 1 && cat.Items[0].Target == exe && cat.Items[0].Source == "Без лаунчера", "standalone / no duplicates / filters");
            Check(cat.Nested.Contains(local), "watch standalone folder");
            var next = Path.Combine(local, "Two.exe"); File.WriteAllText(next, "");
            File.WriteAllText(Path.Combine(local, "UnityPlayer.dll"), "");
            Directory.CreateDirectory(Path.Combine(local, "Two_Data"));
            games.Standalone(local); Check(cat.Items.Count == 2, "discover Unity EXE without admitting neighboring tools");
            File.Delete(next);
            cat = new ShelfCatalog(() => false); new GameLibrary(cat).Standalone(local);
            Check(cat.Items.Count == 1, "remove missing EXE");
            var explicitGames = new ShelfCatalog(() => false);
            new GameLibrary(explicitGames).Manual(Path.Combine(local, "Player.exe"));
            Check(explicitGames.Items.Count == 1, "explicitly chosen standalone file ignored");
            // A deliberately selected folder can contain portable games without any engine metadata.
            var picked = Path.Combine(dir, "Chosen"); Directory.CreateDirectory(picked);
            var portable = Path.Combine(picked, "Adventure.exe"); File.WriteAllText(portable, "");
            File.WriteAllText(Path.Combine(picked, "unins000.exe"), "");
            File.WriteAllText(Path.Combine(picked, "Discord.exe"), "");
            var followed = new ShelfCatalog(() => false); var watcher = new GameLibrary(followed);
            watcher.Standalone(picked);
            Check(followed.Items.Count == 0, "generic applications auto-imported from a default folder");
            watcher.Standalone(picked, true);
            Check(followed.Items.Count == 1 && followed.Items[0].Target == portable, "explicitly watched portable game lost");
            var added = Directory.CreateDirectory(Path.Combine(picked, "Runner")).FullName;
            File.WriteAllText(Path.Combine(added, "Run.exe"), "");
            watcher.Standalone(picked, true);
            Check(followed.Items.Count == 2 && followed.Items[1].Title == "Runner", "portable game in watched subfolder lost");
            var prefs = new ShelfPrefs { Folders = { local }, Games = { exe }, Order = 2 };
            var id = cat.Items[0].Id;
            var info = prefs.Change(id); info.Star = true; info.Genre = "Стратегия"; info.Title = "Остров";
            string path = Path.Combine(dir, "collection.json"); File.WriteAllText(path, prefs.Serialize());
            prefs = ShelfPrefs.Load(path);
            Check(prefs.Order == 2 && prefs.Get(id).Star && prefs.Get(id).Genre == "Стратегия" &&
                prefs.Folders.Single() == local && prefs.Games.Single() == exe, "persist local choices");
            File.Copy(path, path + ".bak");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
                Check(ShelfPrefs.Load(path) == null, "a locked collection was replaced by stale choices");
            long oversized = Encoding.UTF8.GetMaxByteCount(new JavaScriptSerializer().MaxJsonLength) + 1L;
            using (var f = File.Create(path)) f.SetLength(oversized);
            Check(ShelfPrefs.Load(path)?.Order == 2, "an oversized collection blocked the backup");
            using (File.Open(path + ".bak", FileMode.Open, FileAccess.Read, FileShare.None))
                Check(ShelfPrefs.Load(path) == null, "a locked backup was discarded");
            File.WriteAllText(path, "{"); var restored = ShelfPrefs.Load(path); restored.Order = 1; restored.Write(path, restored.Serialize());
            Check(ShelfPrefs.Load(path).Order == 1 && ShelfPrefs.Load(path + ".bak").Order == 2, "repair discarded the last readable collection");
            File.WriteAllText(path, "{"); File.WriteAllText(path + ".bak", "[");
            Check(ShelfPrefs.Load(path) != null && File.ReadAllText(path + ".bad") == "{" && File.ReadAllText(path + ".bak.bad") == "[", "two damaged collections block the library for good, or are lost");
            var large = new ShelfPrefs(); large.Change(id).Title = new string('Ж', 1 << 20);
            File.WriteAllText(path, large.Serialize());
            Check(ShelfPrefs.Load(path).Get(id).Title == large.Get(id).Title, "UTF-8 size rejected a valid saved collection");
            Check(prefs.Select(cat.Items, "остров страт", false).Count == 1, "search title + genre");
            prefs.Change(id).Hidden = true;
            Check(prefs.Select(cat.Items, "", false).Count == 0 && prefs.Select(cat.Items, "", true).Count == 1, "hide without deleting");
            Check(!ShelfFiles.Local(@"\\server\share\game.exe") && ShelfFiles.Under(bin, @"..\..\unins000.exe") == null, "reject external resources");
            var steam = Path.Combine(dir, "Steam");
            var second = Path.Combine(dir, "Second Steam");
            var apps = Path.Combine(second, "steamapps");
            var home = Path.Combine(steam, "steamapps");
            Directory.CreateDirectory(home); Directory.CreateDirectory(Path.Combine(apps, "common", "Neon"));
            File.WriteAllText(Path.Combine(home, "libraryfolders.vdf"), "\"path\" \"" + second.Replace("\\", "\\\\") + "\"");
            string manifest = "\"name\" \"Neon\"\n\"installdir\" \"Neon\"\n\"StateFlags\" \"6\"\n\"appid\" \"51\"";
            File.WriteAllText(Path.Combine(apps, "common", "Neon", "Neon.exe"), "");
            File.WriteAllText(Path.Combine(apps, "common", "Neon", "steam_api64.dll"), "");
            File.WriteAllText(Path.Combine(apps, "appmanifest_51.acf"), manifest);
            Directory.CreateDirectory(Path.Combine(apps, "common", "AudioStudio"));
            File.WriteAllText(Path.Combine(apps, "common", "AudioStudio", "AudioStudio.exe"), "");
            File.WriteAllText(Path.Combine(apps, "appmanifest_54.acf"), manifest.Replace("51", "54").Replace("Neon", "AudioStudio"));
            File.WriteAllText(Path.Combine(apps, "appmanifest_52.acf"), manifest.Replace("51", "52").Replace("\"6\"", "\"1\""));
            File.WriteAllText(Path.Combine(apps, "appmanifest_53.acf"), manifest.Replace("51", "53").Replace("Neon", ".."));
            var cover = Path.Combine(steam, @"appcache\librarycache\51\hash");
            Directory.CreateDirectory(cover); File.WriteAllText(Path.Combine(cover, "library_capsule.jpg"), "");
            var vdf = Path.Combine(steam, @"appcache\appinfo"); Directory.CreateDirectory(vdf);
            File.WriteAllBytes(Path.Combine(vdf, "appinfo_00.vdf"), new byte[] { 42, 68, 86, 7, 1, 0, 0, 0 });
            var library = new ShelfCatalog(() => false); var scan = new GameLibrary(library); scan.Steam(steam);
            Check(library.Items.Count == 1 && library.Items[0].Art != null && library.Items[0].Target == "steam://rungameid/51", "Steam secondary drive + damaged cache");
            Check(library.Items[0].Icon != null, "Steam cover should not suppress an available icon");
            SteamCacheCheck(steam);
            var data = new { InstallLocation = bin, LaunchExecutable = "GameOne.exe", AppName = "sky", CatalogNamespace = "studio",
                CatalogItemId = "ref", DisplayName = "Sky", AppCategories = new[] { "games", "applications" } };
            var json = new JavaScriptSerializer().Serialize(data);
            File.WriteAllText(Path.Combine(dir, "game.item"), json);
            File.WriteAllText(Path.Combine(dir, "editor.item"), json.Replace("games", "engines").Replace("sky", "unreal"));
            File.WriteAllText(Path.Combine(dir, "tool.item"), new JavaScriptSerializer().Serialize(new {
                InstallLocation = utility, LaunchExecutable = "Tools.exe", AppName = "tools", DisplayName = "Tools", bIsApplication = true }));
            File.WriteAllText(Path.Combine(dir, "bad.item"), "{");
            scan.Epic(dir);
            Check(library.Items.Count == 2 && library.Items.Last().Target.Contains("studio%3Aref%3Asky?"), "Epic games only");
            var ws = new ShelfCatalog(() => false);
            string scene = Path.Combine(dir, "environments", "City lights"); Directory.CreateDirectory(scene);
            File.WriteAllText(Path.Combine(scene, "project.json"), "{\"type\":\"Scene\",\"title\":\"City\",\"file\":\"city.json\",\"preview\":\"night.jpg\"}");
            File.WriteAllText(Path.Combine(scene, "night.jpg"), ""); File.WriteAllText(Path.Combine(scene, "city.pkg"), "");
            string unsafeDir = Path.Combine(dir, "environments", "executable"); Directory.CreateDirectory(unsafeDir);
            File.WriteAllText(Path.Combine(unsafeDir, "project.json"), "{\"type\":\"application\",\"file\":\"program.exe\"}");
            File.WriteAllText(Path.Combine(unsafeDir, "program.exe"), "");
            WallpaperEngine.Projects(ws, Path.GetDirectoryName(scene), "Workshop");
            var project = ws.Items.Single();
            Check(project.Art != null && project.Title == "City", "scene and packed file with custom name");
            // Two Steam accounts on one PC share the Workshop folder.
            string shared = Path.Combine(dir, "steam-shared"), pool = Path.Combine(shared, "workshop", "content", "431960");
            string[] ids = { "1000001", "1000002", "1000003", "1000004" };
            foreach (var one in ids)
            {
                string at = Path.Combine(pool, one); Directory.CreateDirectory(at);
                File.WriteAllText(Path.Combine(at, "project.json"), "{\"type\":\"video\",\"title\":\"" + one + "\",\"file\":\"a.mp4\"}");
                File.WriteAllText(Path.Combine(at, "a.mp4"), "");
            }
            Func<string, string, string> entry = (one, by) => "\t\t\"" + one + "\"\n\t\t{\n\t\t\t\"manifest\"\t\t\"5\"\n\t\t\t\"subscribedby\"\t\t\"" + by + "\"\n\t\t}\n";
            File.WriteAllText(Path.Combine(shared, "workshop", "appworkshop_431960.acf"), "\"AppWorkshop\"\n{\n\t\"WorkshopItemsInstalled\"\n\t{\n\t\t\"1000001\"\n\t\t{\n\t\t\t\"size\"\t\t\"1\"\n\t\t}\n\t}\n\t\"WorkshopItemDetails\"\n\t{\n" +
                entry(ids[0], "11") + entry(ids[1], "22") + entry(ids[2], "22") + "\t}\n}\n");
            Directory.CreateDirectory(Path.Combine(shared, "userdata", "11", "ugc"));
            File.WriteAllText(Path.Combine(shared, "userdata", "11", "ugc", "431960_subscriptions.vdf"),
                "\"subscribedfiles\"\n{\n\t\"0\"\n\t{\n\t\t\"publishedfileid\"\t\t\"1000003\"\n\t}\n}\n");
            Directory.CreateDirectory(Path.Combine(shared, "userdata", "22", "config"));
            File.WriteAllText(Path.Combine(shared, "userdata", "22", "config", "localconfig.vdf"), "\"UserLocalConfigStore\"\n{\n\t\"friends\"\n\t{\n\t\t\"PersonaName\"\t\t\"Second\"\n\t}\n}\n");
            var both = new ShelfCatalog(() => false);
            WallpaperEngine.Projects(both, pool, "Workshop", SteamFiles.Owners(shared, shared, "431960"));
            both.People("11", x => SteamFiles.Person(shared, x));
            Func<string, string> seen = who => string.Join(",", both.Items.Where(x => both.Of(x, who)).Select(x => x.Title.Substring(6)).OrderBy(x => x));
            Check(seen(null) == "1,2,3,4" && seen("33") == "1,2,3,4", "all wallpapers without a filter, or if the chosen account is gone");
            Check(seen("11") == "1,3,4" && seen("22") == "2,3", "wallpapers of one Steam account: " + seen("11") + " / " + seen("22"));
            Check(both.Accounts.Count == 2 && both.Accounts[0].Value == "Аккаунт 11" && both.Accounts[1].Value == "Second", "account names, the current one first");
            File.WriteAllText(Path.Combine(shared, "workshop", "appworkshop_431960.acf"), "\"WorkshopItemDetails\"\n{\n" + entry(ids[2], "22") + "}\n");
            string owners = SteamFiles.Owners(shared, shared, "431960")[ids[2]];
            Check(owners.Contains(" 11 ") && owners.Contains(" 22 "), "a subscriber with no exclusive wallpaper was lost");
            both.People("22", x => x); both.Items.RemoveAll(x => x.Title != "1000002"); both.People("22", x => x);
            Check(both.Accounts.Count == 0, "no filter for a single account");
            Check(new JavaScriptSerializer().Deserialize<ShelfPrefs>(new ShelfPrefs { Account = "22" }.Serialize()).Account == "22", "the choice is kept");
            Check(SteamFiles.Recent("\"users\"\n{\n\t\"76561197960265739\"\n\t{\n\t\t\"MostRecent\"\t\t\"0\"\n\t}\n\t\"76561197960265750\"\n\t{\n\t\t\"MostRecent\"\t\t\"1\"\n\t}\n}") == 22, "last Steam account");
            var displays = TestScreens();
            var engine = new WallpaperEngine("", displays, true);
            string command = engine.Arguments(project, 1, displays);
            Check(command == "-control openWallpaper -file \"" + project.Target + "\" -monitor 1", "quote path and target second monitor");
            Check(engine.Arguments(project, 0, displays.AsEnumerable().Reverse().ToList()) == null, "reject stale monitor order");
            Check(engine.Arguments(project, 2, displays) == null && engine.Arguments(project, -1, displays) == null, "no default screen on invalid input");
            project.Target = exe; Check(engine.Arguments(project, 0, displays) == null, "project.json only");
        }
        // A minimal v42 index and binary KV record. No client files or accounts.
        static void SteamCacheCheck(string folder)
        {
            var dir = Path.Combine(folder, @"appcache\appinfo"); Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "appinfo_01.vdf");
            var words = new[] { "appinfo", "appid", "common", "type", "primary_genre", "config", "launch", "0", "executable" };
            var table = System.Text.Encoding.UTF8.GetBytes(string.Join("\0", words) + "\0");
            foreach (var kind in new[] { "Game", "Application" })
            {
                using (var body = new MemoryStream())
                using (var b = new BinaryWriter(body))
                {
                    Action<int> open = i => { b.Write((byte)0); b.Write(i); };
                    Action<int, string> field = (i, s) => { b.Write((byte)1); b.Write(i); b.Write(System.Text.Encoding.UTF8.GetBytes(s + "\0")); };
                    b.Write(new byte[20]); open(0); b.Write((byte)2); b.Write(1); b.Write(51);
                    open(2); field(3, kind); field(4, "3"); b.Write((byte)8);
                    open(5); open(6); open(7); field(8, "Neon.exe"); b.Write(new byte[] { 8, 8, 8, 8, 8 });
                    using (var output = File.Create(file))
                    using (var w = new BinaryWriter(output))
                    {
                        w.Write(0x0756442A); w.Write(1); w.Write(1); w.Write(256);
                        w.Write(1); w.Write(80); w.Write(words.Length); w.Write(table.Length); w.Write((int)body.Length); w.Write(0L);
                        w.Write(51); w.Write(0); w.Write((int)body.Length); w.Write(64); w.Write(new byte[64]);
                        w.Write(table); w.Write(body.ToArray());
                    }
                }
                var reader = SteamFiles.Metadata(folder, new HashSet<uint> { 51 }, () => false);
                Check(reader.Count == 1 && reader[51].IsGame == (kind == "Game") && reader[51].Genre == "Ролевая игра" &&
                    reader[51].Exe == "Neon.exe", "Steam v42 metadata and application filtering");
                var cat = new ShelfCatalog(() => false); new GameLibrary(cat).Steam(folder);
                Check(cat.Items.Count == (kind == "Game" ? 1 : 0), "Steam v42 non-game exclusion");
            }
        }
        static List<MonitorInfo> TestScreens()
        {
            return new List<MonitorInfo>
            {
                new MonitorInfo { Device = @"\\.\DISPLAY1", Primary = true, Scale = 1, Bounds = new RECT { Right = 2560, Bottom = 1440 } },
                new MonitorInfo { Device = @"\\.\DISPLAY3", Scale = 1.5, Bounds = new RECT { Left = -1920, Right = 0, Bottom = 1080 } }
            };
        }
        static void ShelfLayout(string dir, bool walls)
        {
            var catalog = new ShelfCatalog(() => false) { Engine = new WallpaperEngine("", TestScreens(), true) };
            string[] games = { "Aerial", "Borealis", "Copper Bay", "Drift", "Evergreen", "Highland", "Jetstream", "Korona", "Mirage", "Orbit" };
            string[] places = { "Алый рассвет", "Белые скалы", "Вечерний свет", "Горный перевал", "Далёкий берег", "Зелёная долина", "Млечный путь", "Полночь", "Штиль", "Янтарный лес" };
            string[] kinds = { "Стратегия", "Симулятор", "Приключение", "Гонки", "Экшен" };
            var icons = walls ? null : Enumerable.Range(0, 10).Select(i => FixtureIcon(dir, i)).ToArray();
            var art = new List<string>();
            for (int i = 0; i < games.Length; i++) art.Add(FixtureArt(dir, walls, games[i], i));
            for (int i = 0; i < (walls ? 500 : 90); i++)
            {
                int k = i % games.Length;
                string prefix = i < 10 ? "" : (walls ? "Яркий пейзаж " : "Voyage ") + i + " ";
                catalog.Items.Add(new ShelfEntry { Id = "sample" + i, Title = i < 10 ? (walls ? places : games)[k] : prefix.Trim(),
                    Source = walls ? "Workshop" : new[] { "Steam", "Xbox", "GOG", "Epic Games", "Без лаунчера" }[i % 5],
                    Genre = walls ? (i % 2 == 0 ? "Сцена" : "Видео") : kinds[i % 5], Art = art[k], Icon = walls ? null : icons[k], Wide = walls });
            }
            if (walls)
            {
                for (int i = 0; i < catalog.Items.Count; i++) catalog.Items[i].Owner = i % 5 == 0 ? " 22 " : i % 5 == 1 ? null : " 11 ";
                catalog.People("11", x => x == "11" ? "Первый" : "Второй");
            }
            foreach (var theme in new[] { "dark", "light" })
            {
                Theme.Set(theme); int calls = 0, target = -2;
                var browser = new ShelfBrowser(walls) { Run = (entry, n) => { calls++; target = n; }, Save = () => { }, Refresh = () => { } };
                try
                {
                    var prefs = new ShelfPrefs { StarsOnly = !walls }; prefs.Change("sample1").Star = true;
                    if (!walls)
                    {
                        prefs.Change("sample8").Star = true;
                        for (int i = 0; i < 3; i++)
                        {
                            prefs.Order = i;
                            var sorted = prefs.Select(catalog.Items, "", false);
                            Check(sorted.Count == 90 && sorted.Distinct().Count() == 90 && sorted.Take(2).All(item => prefs.Get(item.Id).Star), "favorites pinned across sort modes " + i);
                            Check(prefs.Select(catalog.Items, "aerial", false).Single().Id == "sample0", "can find other games with legacy favorites filter");
                        }
                        prefs.Order = 0;
                    }
                    browser.Begin(); browser.Show(catalog, prefs);
                    double w = walls ? 962 : 954;
                    Action<double, double> draw = (width, height) =>
                    {
                        Layout(browser, width, height); Pump(45); Layout(browser, width, height);
                        foreach (var b in Children<MenuBarModule.FlatButton>(browser)) b.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, b));
                    };
                    draw(w, 658); draw(w, 658);
                    var shown = (IDictionary)Get(browser, "visible");
                    Check(shown.Count >= 4 && shown.Count < 40, "virtualized shelf count " + shown.Count);
                    var scroll = (ScrollViewer)Get(browser, "scroll");
                    Check(scroll.ScrollableHeight > 0, "scroll collection");
                    var rail = Children<ScrollBar>(scroll).First(b => b.Orientation == Orientation.Vertical);
                    var knob = Children<Thumb>(rail).First(); var ink = Children<Border>(knob).First();
                    Check(rail.ActualWidth == 18 && ink.ActualWidth == 11 && ink.ActualHeight >= 50, "wide scroll thumb " + ink.ActualWidth + "x" + ink.ActualHeight);
                    var clock = Stopwatch.StartNew();
                    while (browser.Pictures.Count < Math.Min(6, shown.Count) && clock.ElapsedMilliseconds < 2000) Pump(30);
                    Check(browser.Pictures.Count >= 5, "decode visible art");
                    Layout(browser, w, 658); string prefix = (walls ? "wallpapers-" : "games-") + theme;
                    Snapshot(browser, prefix);
                    if (walls)
                    {
                        Func<int> listed = () => ((List<ShelfEntry>)Get(browser, "filtered")).Count;
                        Check(listed() == 500, "all accounts at first");
                        Press(browser, "Обои всех аккаунтов Steam"); draw(w, 658); Snapshot(browser, "wallpapers-accounts-" + theme);
                        Press(browser, "Второй  ·  100"); draw(w, 658);
                        Check(listed() == 100 && prefs.Account == "22" && !browser.Editing, "one account");
                        Press(browser, "Обои аккаунта Второй"); draw(w, 658); Press(browser, "Первый (текущий)  ·  400"); draw(w, 658);
                        Check(listed() == 400, "the current account with the built-in ones"); Snapshot(browser, "wallpapers-account-" + theme);
                        Press(browser, "Обои аккаунта Первый"); draw(w, 658); Press(browser, "Все аккаунты  ·  500"); draw(w, 658);
                        Check(listed() == 500 && prefs.Account == null, "back to all");
                    }
                    if (walls)
                    {
                        Press(browser, places[0] + " — " + WallpaperEngine.Description(catalog.Engine.Displays[1], 1));
                        Check(calls == 1 && target == 1, "one click reaches display 3 at ordinal 1");
                        Press(browser, places[0] + " — " + WallpaperEngine.Description(catalog.Engine.Displays[0], 0));
                        Check(calls == 2 && target == 0, "independent wallpaper buttons");
                    }
                    else
                    {
                        Press(browser, "Играть в Aerial"); Check(calls == 1 && target == -1, "launch once");
                        Press(browser, "По жанру"); Check(prefs.Order == 2, "genre order");
                        draw(w, 658); Press(browser, "По лаунчеру"); Check(prefs.Order == 1, "launcher order");
                        draw(w, 658); Press(browser, "По алфавиту"); Check(prefs.Order == 0, "title order");
                    }
                    draw(546, 368); Snapshot(browser, prefix + "-narrow", 1.25);
                    if (walls)
                    {
                        var second = Children<Button>(browser).First(b => AutomationProperties.GetName(b) == places[0] + " — " + WallpaperEngine.Description(catalog.Engine.Displays[1], 1));
                        var bounds = second.TransformToAncestor(browser).TransformBounds(new Rect(second.RenderSize));
                        Check(bounds.Bottom <= 368 && bounds.Width > 85, "screen buttons visible in compact view");
                    }
                    scroll.ScrollToEnd(); draw(546, 368); draw(546, 368);
                    Check(shown.Count > 0 && shown.Count < 25 && !shown.Contains(0), "recycle rows at the end");
                    if (walls)
                    {
                        var last = Children<Button>(browser).FirstOrDefault(b => AutomationProperties.GetName(b).StartsWith("Яркий пейзаж ") &&
                            AutomationProperties.GetName(b).EndsWith(WallpaperEngine.Description(catalog.Engine.Displays[1], 1)));
                        Check(last != null, "reused controls show current names");
                        ShelfEntry played = null; browser.Run = (entry, n) => { played = entry; target = n; };
                        last.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Check(played != null && AutomationProperties.GetName(last).StartsWith(played.Title + " — ") && target == 1, "no stale target after scroll");
                    }
                    browser.Search.Text = walls ? "Алый рассвет" : "Aerial"; Pump(135); draw(546, 368);
                    Check(shown.Count == 1, "instant search");
                    browser.Search.Clear(); Pump(135); draw(546, 368);
                    if (walls)
                    {
                        Press(browser, "Только избранное"); draw(546, 368);
                        Check(shown.Count == 1 && prefs.StarsOnly, "wallpaper favorites");
                    }
                    else
                    {
                        Children<Button>(browser).First(x => AutomationProperties.GetName(x) == "Закрепить в избранном").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); draw(546, 368);
                        var list = (List<ShelfEntry>)Get(browser, "filtered");
                        Check(list.Count == 90 && list.Take(3).All(item => prefs.Get(item.Id).Star), "pin keeps other games visible");
                        Children<Button>(browser).First(x => AutomationProperties.GetName(x) == "Открепить из избранного").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); draw(546, 368);
                        Press(browser, "Квадратные иконки"); draw(w, 658); draw(w, 658);
                        var launch = Children<Button>(browser).First(x => AutomationProperties.GetName(x).StartsWith("Играть в "));
                        Check(launch.ActualWidth > 100 && Math.Abs(launch.ActualWidth - launch.ActualHeight) <= 1, "square game cards");
                        var watch = Stopwatch.StartNew();
                        while (Children<Image>(launch).All(x => x.Source == null) && watch.ElapsedMilliseconds < 1500) Pump(25);
                        draw(w, 658);
                        Check(Children<Image>(launch).Any(x => x.Source != null && x.ActualWidth >= launch.ActualWidth * .85), "card must use its local icon at full size");
                        Snapshot(browser, "games-icons-" + theme);
                        Press(browser, "Обложки игр"); draw(w, 658);
                        launch = Children<Button>(browser).First(x => AutomationProperties.GetName(x).StartsWith("Играть в "));
                        Check(launch.ActualHeight > launch.ActualWidth * 1.4, "return to cover view");
                    }
                }
                finally { browser.End(); }
                Check((walls ? browser.Pictures.Count == 0 : browser.Pictures.Count > 0) && Get(browser, "worker") == null, "release workers, keep game previews");
            }
        }
        // Only original synthetic fixtures are rendered for published previews.
        static string FixtureIcon(string folder, int i)
        {
            // A real PNG-backed .ico tests the Windows-specific decoder independently of cover art.
            string[] marks = {
                "M14 80 L50 12 86 80 50 62 Z M49 39 L40 57 60 57 Z",
                "M16 45 L35 17 32 52 70 12 58 52 84 31 74 66 40 86 Z",
                "M12 66 L24 50 35 60 50 32 61 47 76 25 92 66 53 84 Z",
                "M10 42 L75 20 50 44 90 38 24 83 42 55 Z",
                "M50 9 L73 44 64 44 83 66 57 66 57 84 43 84 43 66 17 66 36 44 27 44 Z",
                "M9 76 L40 20 52 43 65 31 91 76 Z M41 40 L32 54 47 51 Z",
                "M12 52 L43 38 80 11 62 56 25 82 38 59 Z M65 31 L51 44 56 49 Z",
                "M13 26 L35 44 50 17 65 44 87 26 77 72 23 72 Z M25 78 H75 V84 H25 Z",
                "M50 9 L89 50 50 91 11 50 Z M50 31 L68 50 50 69 32 50 Z",
                "M12 56 A39 39 0 1 1 76 76 L63 66 A24 24 0 1 0 30 57 Z M17 76 L83 32 88 43 22 86 Z"
            };
            var v = new DrawingVisual();
            using (var dc = v.RenderOpen())
            {
                dc.PushTransform(new ScaleTransform(2.56, 2.56));
                var shape = Geometry.Parse(marks[i]);
                var tone = Color.FromRgb((byte)(150 + i * 9), (byte)(224 - i * 8), (byte)(i % 2 == 1 ? 255 : 111));
                dc.DrawGeometry(new LinearGradientBrush(Colors.White, tone, 80), new Pen(Theme.Frozen(165, 255, 255, 255), 1.2), shape);
                dc.Pop();
            }
            var image = new RenderTargetBitmap(256, 256, 96, 96, PixelFormats.Pbgra32); image.Render(v);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(image));
            string file = Path.Combine(folder, "symbol" + i + ".ico");
            using (var data = new MemoryStream())
            using (var ico = new BinaryWriter(File.Create(file)))
            {
                png.Save(data); ico.Write(new byte[] { 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 1, 0, 32, 0 });
                ico.Write((int)data.Length); ico.Write(22); ico.Write(data.ToArray());
            }
            return file;
        }
        static string FixtureArt(string folder, bool wide, string title, int i)
        {
            var file = Path.Combine(folder, (wide ? "wide" : "cover") + i + ".png");
            int w = wide ? 560 : 320, h = wide ? 315 : 474;
            var v = new DrawingVisual();
            string[] skies = { "#401032", "#151E5D", "#393557", "#180E3E", "#123739", "#363458", "#2B264A", "#36123F", "#3D1934", "#122957" };
            string[] light = { "#FF734D", "#79EDE0", "#FFBC67", "#F847AD", "#A0E68E", "#C1BBCD", "#FFAE91", "#B586F7", "#FFAF49", "#61CBF7" };
            var sky = (Color)ColorConverter.ConvertFromString(skies[i]); var sun = (Color)ColorConverter.ConvertFromString(light[i]);
            using (var dc = v.RenderOpen())
            {
                var rnd = new Random(720 + i);
                dc.DrawRectangle(new LinearGradientBrush(sky, sun, 90) { EndPoint = new Point(0.5, 0.73) }, null, new Rect(0, 0, w, h));
                for (int j = 0; j < 140; j++)
                {
                    double r = rnd.NextDouble() * 1.2;
                    dc.DrawEllipse(Theme.Frozen(140, 255, 255, 255), null, new Point(rnd.Next(w), rnd.Next((int)(h * 0.52))), r, r);
                }
                double radius = (wide ? 45 : 52) + 10 * (i % 4);
                var center = new Point(w * (i % 2 == 0 ? 0.65 : 0.35), h * (0.48 - (i % 3) * 0.06));
                dc.DrawEllipse(new LinearGradientBrush(Colors.Ivory, sun, 90), null, center, radius, radius);
                for (int layer = 0; layer < 5; layer++)
                {
                    var path = new StreamGeometry();
                    using (var p = path.Open())
                    {
                        p.BeginFigure(new Point(0, h), true, true);
                        for (int x = 0; x < w + 24; x += 24)
                        {
                            double y = h * (0.47 + layer * 0.095 + 0.12 * Math.Sin(0.017 * x + layer + i)) - rnd.Next(46);
                            p.LineTo(new Point(x, y), true, false);
                        }
                        p.LineTo(new Point(w, h), true, false);
                    }
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(62 + layer * 45), sky.R, sky.G, sky.B)), null, path);
                }
                if (!wide)
                {
                    var line = new FormattedText(title.ToUpperInvariant(), System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                        new Typeface(new FontFamily("Segoe UI"), i % 2 == 0 ? FontStyles.Italic : FontStyles.Normal,
                        i % 3 == 0 ? FontWeights.Black : FontWeights.Light, FontStretches.Normal),
                        Math.Min(55, 355.0 / title.Length), Brushes.White, 1);
                    dc.DrawText(line, new Point((w - line.Width) / 2, i % 2 == 0 ? h * 0.75 : h * 0.11));
                }
            }
            var b = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32); b.Render(v);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(b));
            using (var f = File.Create(file)) png.Save(f);
            return file;
        }
        static void ShelfLive()
        {
            // Local opt-in test. Do not log paths, game names, project titles or artwork.
            foreach (bool walls in new[] { false, true })
            {
                var time = Stopwatch.StartNew(); var c = new ShelfCatalog(() => false);
                if (walls) WallpaperEngine.Scan(c); else new GameLibrary(c).Scan(new string[0], new string[0]);
                Console.WriteLine("{0} scan: {1} ms, {2} entries, {3} watch roots", walls ? "wallpapers" : "games", time.ElapsedMilliseconds, c.Items.Count, c.Watch.Count);
                int art = 0, icons = 0, missing = 0;
                foreach (var item in c.Items)
                {
                    bool icon;
                    var image = ShelfArt.Read(item.Art, item.Icon, walls ? 450 : 280, out icon);
                    if (image == null) missing++; else if (icon) icons++; else art++;
                }
                Console.WriteLine("covers={0}, icons={1}, unavailable={2}, genres={3}", art, icons, missing, c.Items.Count(x => x.Genre != null));
                Check(c.Items.Select(i => i.Id).Distinct().Count() == c.Items.Count, "unique library ids");
                if (walls && c.Engine != null) Console.WriteLine("Screens: " + string.Join(", ", c.Engine.Displays.Select(WallpaperEngine.Description)));
            }
        }
    }
}
#endif
