using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using ButtonFace = MacShell.MenuBarModule.FlatButton;

namespace MacShell
{
    sealed class ShelfWindow : IslandWindow
    {
        public readonly bool Wallpapers;
        readonly ShelfBrowser browser;
        readonly ButtonFace reload;
        readonly DispatcherTimer debounce, rescan;
        readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        DockWorker worker;
        bool reading, again, busy;
        int generation;
        // The base constructor reads Folder before derived fields are initialized.
        protected override string Folder { get { return Log.Test ? Path.Combine(Log.Dir, log) : Place(log); } }
        string LibraryFile { get { return Path.Combine(Folder, "collection.json"); } }
        static readonly Dictionary<string, ShelfPrefs> choices = new Dictionary<string, ShelfPrefs>();
        static readonly object saved = new object();
        static readonly ConcurrentDictionary<string, string> pending = new ConcurrentDictionary<string, string>();

        // A local-only warmup runs once after the Dock is idle. Do not watch
        // folders, poll or send titles to an online service in the background.
        static readonly ShelfPictures games = new ShelfPictures();
        static ShelfCatalog recent;
        static int epoch;
        static bool enabled;
        public static void PrepareGames(bool on)
        {
            if (Log.Test || enabled == on) return;
            enabled = on;
            int run = Interlocked.Increment(ref epoch);
            if (!on) { recent = null; games.Clear(); return; }
            var idle = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(4) };
            idle.Tick += delegate
            {
                idle.Stop();
                if (run != epoch || recent != null) return;
                bool square = Features.Config.On("gameIcons");
                var ui = idle.Dispatcher;
                var reader = new DockWorker();
                reader.Post(delegate
                {
                    var folder = Place("Games");
                    var file = Path.Combine(folder, "collection.json");
                    var prefs = ShelfPrefs.Load(file); if (prefs == null) return;
                    var catalog = new ShelfCatalog(() => Volatile.Read(ref epoch) != run);
                    new GameLibrary(catalog).Scan(prefs.Folders.ToArray(), prefs.Games.ToArray());
                    if (catalog.Stop()) return;
                    games.Warm(catalog, prefs, square, new GameCovers(Path.Combine(folder, "Covers")), 60);
                    if (catalog.Stop() || ui.HasShutdownStarted) return;
                    ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                    {
                        if (run != epoch || recent != null) return;
                        if (!choices.ContainsKey(file)) choices[file] = prefs;
                        recent = catalog;
                    }));
                });
                reader.Stop();
            };
            idle.Start();
        }

        public ShelfWindow(bool walls) : this(walls, Button("\uE72C", "Обновить список (F5)", delegate { }),
            new Image { Width = 25, Height = 25, Source = ShelfArt.Icon(walls, 48) }) { }
        ShelfWindow(bool walls, ButtonFace refresh, Image logo)
            : base(walls ? "Wallpaper Engine" : "Игровая библиотека", walls ? "Wallpaper Engine" : "Игровая библиотека",
                  walls ? "Wallpapers" : "Games", walls ? 962 : 954, 700, 546, 410, true, logo, refresh)
        {
            Wallpapers = walls;
            logo.Margin = new Thickness(13, 0, 0, 0);
            reload = refresh; reload.Click += delegate { Refresh(); };
            browser = new ShelfBrowser(walls, walls ? null : games);
            if (!walls)
            {
                browser.Covers = new GameCovers(Path.Combine(Folder, "Covers"));
                browser.ViewChanged = icons => Features.Change(c => c.Set("gameIcons", icons));
            }
            browser.Save = Save; browser.Run = Run; browser.Refresh = Refresh;
            room.Child = browser;
            debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
            debounce.Tick += delegate { debounce.Stop(); Refresh(); };
            // Registry-only installs have no manifest to watch. No polling when the window is closed.
            rescan = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) };
            rescan.Tick += delegate { if (!reading && !busy) Refresh(true); };
            win.PreviewKeyDown += delegate (object sender, KeyEventArgs e)
            {
                if (browser.Key(e)) { e.Handled = true; return; }
                if (e.Key == Key.Escape) { e.Handled = true; Close(); }
            };
            win.Deactivated += delegate
            {
                // Let owned file dialogs and the pointer that clicked the Dock finish first.
                win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (!IsOpen || disposed || win.IsActive || browser.Dialog) return;
                    var h = Native.GetForegroundWindow();
                    if (h == IntPtr.Zero || Native.GetAncestor(h, 3) == hwnd) return;
                    if (Wallpapers && WallpaperEngine.Owns(h)) { Shell.Claim(); win.Activate(); }
                    else Close();
                }));
            };
        }
        protected override void Focus() { if (!browser.Editing) browser.Search.Focus(); }
        void Appearance() { browser.Appearance(Features.Config.On("gameIcons"), Features.Config.On("gameArt")); }
        protected override void Opening()
        {
            worker = new DockWorker();
            if (!Wallpapers) { Appearance(); Features.Changed += Appearance; }
            if (!Wallpapers) Interlocked.Increment(ref epoch);
            browser.Begin();
            ShelfPrefs savedPrefs;
            if (!Wallpapers && recent != null && choices.TryGetValue(LibraryFile, out savedPrefs) &&
                (browser.Catalog == null || !recent.SameItems(browser.Catalog)))
                browser.Show(recent, savedPrefs);
            Shell.DisplaysChanged += ScreensChanged;
        }
        protected override void Opened() { Motion.Card.Play(browser); Refresh(!Wallpapers && browser.Catalog != null); rescan.Start(); }
        protected override void Fit() { }
        protected override void Closed() { Cancel(); }
        protected override void Ended() { Cancel(); }
        void ScreensChanged() { if (Wallpapers) Refresh(); }
        void StopWatching()
        {
            foreach (var w in watchers) w.Dispose();
            watchers.Clear();
        }
        void Cancel()
        {
            Features.Changed -= Appearance;
            Shell.DisplaysChanged -= ScreensChanged;
            Interlocked.Increment(ref generation);
            StopWatching(); debounce.Stop(); rescan.Stop();
            worker?.Stop(); worker = null; reading = again = busy = false;
            browser.End();
        }
        void Refresh() { Refresh(false); }
        void Refresh(bool periodic)
        {
            if (!IsOpen || disposed) return;
            if (reading || busy) { again = true; return; }
            reading = true; reload.IsEnabled = false;
            debounce.Stop(); rescan.Stop();
            int current = generation;
            string file = LibraryFile;
            ShelfPrefs prefs;
            choices.TryGetValue(file, out prefs);
            string[] paths = prefs?.Folders.ToArray(), manual = prefs?.Games.ToArray();
            bool square = !Wallpapers && Features.Config.On("gameIcons");
            var snapshot = Wallpapers || prefs == null ? null : prefs.ForArt();
            browser.Loading();
            worker.Post(delegate
            {
                if (prefs == null && (prefs = ShelfPrefs.Load(file)) == null)
                {
                    win.Dispatcher.BeginInvoke(new Action(delegate
                    {
                        if (!IsOpen || generation != current) return;
                        reading = again = false; reload.IsEnabled = true; rescan.Start();
                        browser.Note("Не удалось прочитать часть библиотеки. Нажмите F5, чтобы повторить.", true);
                    }));
                    return;
                }
                var catalog = new ShelfCatalog(() => Volatile.Read(ref generation) != current);
                try
                {
                    if (Wallpapers) WallpaperEngine.Scan(catalog);
                    else
                    {
                        new GameLibrary(catalog).Scan(paths ?? prefs.Folders.ToArray(), manual ?? prefs.Games.ToArray());
                        if (!catalog.Stop()) games.Warm(catalog, snapshot ?? prefs, square, browser.Covers, 60);
                    }
                }
                catch (Exception e) { Log.Error("collection", e); catalog.Message = "Не удалось прочитать часть библиотеки. Нажмите F5, чтобы повторить."; }
                if (catalog.Stop()) return;
                win.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!IsOpen || generation != current) return;
                    reading = false; reload.IsEnabled = true; choices[file] = prefs;
                    if (!Wallpapers)
                    {
                        recent = new ShelfCatalog(() => false);
                        recent.Items.AddRange(catalog.Items);
                        recent.Message = catalog.Message;
                    }
                    if (!periodic || !catalog.SameItems(browser.Catalog)) browser.Show(catalog, prefs);
                    Watch(catalog); rescan.Start();
                    if (again) { again = false; Refresh(); }
                }));
            });
        }
        void Watch(ShelfCatalog catalog)
        {
            StopWatching();
            foreach (var folder in catalog.Watch)
            {
                FileSystemWatcher w = null;
                try
                {
                    w = new FileSystemWatcher(folder) { IncludeSubdirectories = catalog.Nested.Contains(folder),
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite };
                    w.Created += Changed; w.Deleted += Changed; w.Changed += Changed; w.Renamed += Renamed;
                    w.Error += delegate { QueueRefresh(); };
                    w.EnableRaisingEvents = true; watchers.Add(w);
                }
                catch { w?.Dispose(); }
            }
        }
        void Changed(object s, FileSystemEventArgs e)
        {
            if (Relevant(e.FullPath, e.ChangeType)) QueueRefresh();
        }
        void Renamed(object s, RenamedEventArgs e)
        {
            if (Relevant(e.FullPath, e.ChangeType) || Relevant(e.OldFullPath, e.ChangeType)) QueueRefresh();
        }
        internal bool Relevant(string file, WatcherChangeTypes change)
        {
            string leaf = Path.GetFileName(file).ToLowerInvariant();
            if (change != WatcherChangeTypes.Changed && !leaf.Contains(".")) return true;
            if (Wallpapers) return leaf == "project.json";
            return leaf.EndsWith(".acf") || leaf.EndsWith(".item") || leaf == "libraryfolders.vdf" ||
                leaf.EndsWith(".exe") || leaf.EndsWith(".lnk") || leaf == "microsoftgame.config" ||
                leaf.EndsWith(".pck") || leaf == "unityplayer.dll" || leaf == "gameassembly.dll" || leaf == "data.win" ||
                leaf == "steam_api.dll" || leaf == "steam_api64.dll" || leaf == "galaxy64.dll" || leaf == "galaxy.dll" ||
                leaf == "installerdata.xml" || leaf == "game.ini" || leaf == "fna.dll" || leaf == "goggame.dll" ||
                leaf.StartsWith("goggame-") && leaf.EndsWith(".info");
        }
        int scheduled;
        void QueueRefresh()
        {
            if (Interlocked.Exchange(ref scheduled, 1) != 0) return;
            win.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(delegate
            {
                Interlocked.Exchange(ref scheduled, 0);
                if (!disposed && IsOpen) { debounce.Stop(); debounce.Start(); }
            }));
        }
        void Save()
        {
            if (worker == null || browser.Prefs == null) return;
            var prefs = browser.Prefs; var text = prefs.Serialize(); string file = LibraryFile; pending[file] = text;
            worker.Post(delegate
            {
                try
                {
                    lock (saved)
                    {
                        // A close and reopen on a different monitor may overtake a queued write.
                        if (pending[file] != text) return;
                        Directory.CreateDirectory(Path.GetDirectoryName(file)); prefs.Write(file, text);
                    }
                }
                catch (Exception e)
                {
                    Log.Error("collection save", e);
                    win.Dispatcher.BeginInvoke(new Action(delegate { if (IsOpen) browser.Note("Не удалось сохранить изменения.", true); }));
                }
            });
        }
        void Run(ShelfEntry item, int monitor)
        {
            if (busy || !IsOpen || disposed) return;
            var engine = browser.Catalog.Engine;
            if (Wallpapers && engine == null) return;
            busy = true; int current = generation;
            browser.Note(Wallpapers ? "Связываюсь с Wallpaper Engine…" : "Запуск игры…");
            worker.Post(delegate
            {
                string error = null;
                try
                {
                    if (!Wallpapers) GameLibrary.Launch(item);
                    else if (item == null) engine.Start();
                    else error = engine.Apply(item, monitor);
                }
                catch (Exception e)
                {
                    Log.Error("collection launch", e);
                    error = Wallpapers ? "Не удалось применить обои. Проверьте Wallpaper Engine." : "Не удалось запустить игру. Проверьте установку и обновите список.";
                }
                win.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (!IsOpen || generation != current) return;
                    busy = false;
                    if (error != null) browser.Note(error, true);
                    else if (Wallpapers && item == null) { browser.Note("Запускаю Wallpaper Engine…"); QueueRefresh(); }
                    else if (Wallpapers) browser.Note("Обои на экране " + WallpaperEngine.ScreenName(engine.Displays[monitor], monitor) + ": " + item.Label(browser.Prefs));
                    else Close();
                    if (IsOpen && again) { again = false; Refresh(); }
                }));
            });
        }
    }
}
