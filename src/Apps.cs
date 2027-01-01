// The list of installed programs with their icons, for Launchpad and for the search. It lives while at least one of them is on.
// Reading the list and drawing the icons run on one background thread; everything public here belongs to the UI thread.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    class AppEntry
    {
        public string Id, Name, Target, Args, Stamp;       // Id: the name inside shell:AppsFolder; Stamp changes when the program is updated
        public string Note;                                // the folder, only when two programs have the same name
        public volatile BitmapSource Small, Big;
        public volatile bool New;                          // not started yet, see StartNew
        public string Norm, Sound, Initials; public string[] Words, Extra; // for the search
        public string Shell { get { return "shell:AppsFolder\\" + Id; } }
        public bool IsFile { get { return Target != null && Target.Length > 2 && Target[1] == ':' && Target[2] == '\\'; } }
    }

    static class AppIndex
    {
        public static event Action Changed;                // the list or some icons
        public static List<AppEntry> All = new List<AppEntry>(); // sorted by name; replaced as a whole
        public static bool Loaded; public static int Version; // Version grows with every change
        public static int SmallPx, BigPx;

        static int users, checkedAt; static DockWorker worker; static Dispatcher ui; static AppWatch watch; static DispatcherTimer wait; static bool mac; static volatile int run, icons;
        static readonly object iconLock = new object();

        // ---------------------------------------------------------------- life, UI thread
        public static void Acquire()
        {
            if (users++ > 0) return;
            ui = Dispatcher.CurrentDispatcher; worker = new DockWorker(); run++; mac = Features.Active("icons"); Sizes();
            wait = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) }; wait.Tick += delegate { wait.Stop(); Read(); };
            try { watch = new AppWatch(delegate { wait.Stop(); wait.Start(); }); } catch (Exception e) { Log.Error("apps watch", e); } // without it Refresh still notices changes
            Features.Changed += OnFeatures; Shell.DisplaysChanged += OnDisplays;
            Read();
        }
        public static void Release()
        {
            if (users == 0 || --users > 0) return;
            run++; icons++; Features.Changed -= OnFeatures; Shell.DisplaysChanged -= OnDisplays;
            wait.Stop(); if (watch != null) watch.Dispose(); watch = null; worker.Stop(); worker = null;
            All = new List<AppEntry>(); Loaded = false; Version++;
        }
        // Called when a user of the list appears on the screen: a change that Windows did not report is found then.
        public static void Refresh() { if (users > 0 && unchecked(Environment.TickCount - checkedAt) > (Loaded ? 60000 : 3000)) Read(); }

        static void OnFeatures() { if (Features.Active("icons") == mac) return; mac = !mac; ResetIcons(); }
        static void OnDisplays() { int s = SmallPx, b = BigPx; Sizes(); if (s != SmallPx || b != BigPx) ResetIcons(); }
        static void ResetIcons()
        {
            // Never let a worker restore a previous size or style between clearing and building the new list.
            lock (iconLock) { icons++; foreach (var a in All) a.Small = a.Big = null; }
            Raise(); LoadIcons();
        }
        static void Sizes()
        {
            var m = MonitorInfo.All(); if (m.Count == 0) return;
            SmallPx = (int)Math.Round(28 * m.Max(x => x.Scale)); BigPx = m.Max(x => PadLayout.IconFor(x));
        }
        static void Raise() { Version++; if (Changed != null) foreach (Action a in Changed.GetInvocationList()) try { a(); } catch (Exception e) { Log.Error("apps", e); } }

        // ---------------------------------------------------------------- the list
        static void Read()
        {
            int r = run; checkedAt = Environment.TickCount;
            worker.Post(delegate
            {
                if (r != run) return; Thread.CurrentThread.Priority = ThreadPriority.BelowNormal;
                List<AppEntry> l;
                try { l = Shown(Folder()); }
                catch (Exception e) { Log.Error("apps", e); ui.BeginInvoke(new Action(delegate { if (r == run && !Loaded) { wait.Stop(); wait.Start(); } })); return; } // Explorer may not be ready at sign-in
                ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate { if (r == run) Take(l); }));
            });
        }
        static void Take(List<AppEntry> l)
        {
            var old = All.ToDictionary(a => a.Id); bool same = Loaded && l.Count == All.Count;
            for (int i = 0; i < l.Count; i++)
            {
                AppEntry o; if (!old.TryGetValue(l[i].Id, out o) || o.Stamp != l[i].Stamp || o.Name != l[i].Name || o.Note != l[i].Note || o.Target != l[i].Target || o.Args != l[i].Args) { same = false; continue; }
                l[i] = o; // keeps the icons
            }
            if (same) return;
            StartNew.Update(l); All = l; Loaded = true; Raise(); LoadIcons();
        }

        // Everything that the Windows folder of programs has.
        public static List<AppEntry> Folder()
        {
            var l = new List<AppEntry>(); Guid iid = typeof(AppNative.IShellItem2).GUID, bhid = new Guid("94f60519-2850-4924-aa5a-d15e84868039"), ie = typeof(AppNative.IEnumShellItems).GUID;
            AppNative.IShellItem2 folder; Marshal.ThrowExceptionForHR(AppNative.SHCreateItemFromParsingName("shell:AppsFolder", IntPtr.Zero, ref iid, out folder));
            object o = null;
            try
            {
                Marshal.ThrowExceptionForHR(folder.BindToHandler(IntPtr.Zero, ref bhid, ref ie, out o)); var e = (AppNative.IEnumShellItems)o;
                object x; uint n; int hr;
                while ((hr = e.Next(1, out x, out n)) == 0 && n == 1)
                    try
                    {
                        var i = (AppNative.IShellItem2)x;
                        var a = new AppEntry { Id = Text(i, 0x80018001), Name = Text(i, 0), Target = Text(i, AppNative.Target), Args = Text(i, AppNative.Args) }; // SIGDN_PARENTRELATIVEPARSING, SIGDN_NORMALDISPLAY
                        if (string.IsNullOrEmpty(a.Id) || string.IsNullOrWhiteSpace(a.Name)) continue;
                        if (a.IsFile) try { a.Stamp = File.GetLastWriteTimeUtc(a.Target).Ticks.ToString(); } catch { }
                        else a.Stamp = Text(i, AppNative.Package); // has the version in it
                        l.Add(a);
                    }
                    finally { Marshal.ReleaseComObject(x); }
                Marshal.ThrowExceptionForHR(hr); // an interrupted enumeration is not the complete catalogue
            }
            finally { if (o != null) Marshal.ReleaseComObject(o); Marshal.ReleaseComObject(folder); }
            return l;
        }
        static string Text(AppNative.IShellItem2 i, uint kind) { IntPtr p; if (i.GetDisplayName(kind, out p) != 0) return null; try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }
        static string Text(AppNative.IShellItem2 i, PROPERTYKEY k) { IntPtr p; if (i.GetString(ref k, out p) != 0) return null; try { return Marshal.PtrToStringUni(p); } finally { Marshal.FreeCoTaskMem(p); } }

        // Only programs, by name, with a note where names repeat.
        public static List<AppEntry> Shown(List<AppEntry> all)
        {
            var l = all.Where(a => IsProgram(a.Id, a.Target, a.Args)).ToList();
            foreach (var g in l.GroupBy(a => a.Name.Trim(), StringComparer.CurrentCultureIgnoreCase).Where(g => g.Count() > 1)) Notes(g.ToList());
            foreach (var a in l) AppText.Prepare(a);
            var c = StringComparer.Create(new CultureInfo("ru-RU"), true);
            return l.OrderBy(a => a.Name.TrimStart(), c).ThenBy(a => a.Note ?? "", c).ToList();
        }
        static readonly HashSet<string> Documents = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".url", ".chm", ".hlp", ".html", ".htm", ".mht", ".txt", ".pdf", ".rtf", ".doc", ".docx", ".md", ".ini", ".log" };
        static readonly Regex Remover = new Regex(@"^(unins\d*|uninst|uninstall(er)?|uninstall(er)?[ _\-].*|.*[ _\-]uninstall(er)?)\.exe$", RegexOptions.IgnoreCase);
        public static bool IsProgram(string id, string target, string args)
        {
            string t = string.IsNullOrEmpty(target) ? id : target;
            if (Regex.IsMatch(t, "^https?:", RegexOptions.IgnoreCase) || Regex.IsMatch(id, "^https?:", RegexOptions.IgnoreCase)) return false;
            if (string.IsNullOrEmpty(target) || t.IndexOf('\\') < 0) return true; // a Store app, or a link such as steam://
            string file = t.Substring(t.LastIndexOf('\\') + 1); int dot = file.LastIndexOf('.'); string ext = dot < 0 ? "" : file.Substring(dot);
            if (Documents.Contains(ext) || Remover.IsMatch(file)) return false;
            if (t.IndexOf("\\uninstall\\", StringComparison.OrdinalIgnoreCase) >= 0) return false;
            if (file.Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(args ?? "", @"(^|\s)[/\-](x|uninstall)", RegexOptions.IgnoreCase)) return false;
            return ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) || t[0] == ':' || t[0] == '\\' || !Directory.Exists(t); // a folder is not a program
        }
        // The first folder that differs: two versions of one program differ by the version folder.
        static void Notes(List<AppEntry> g)
        {
            var dirs = g.Select(a => a.IsFile ? Path.GetDirectoryName(a.Target).Split('\\') : new string[0]).ToList(); var files = dirs.Where(d => d.Length > 0).ToList();
            int same = 0; while (files.Count > 1 && files.All(d => d.Length > same && d[same].Equals(files[0][same], StringComparison.OrdinalIgnoreCase))) same++;
            for (int i = 0; i < g.Count; i++) g[i].Note = dirs[i].Length == 0 ? "Приложение Windows" : files.Count > 1 && dirs[i].Length > same ? dirs[i][same] : dirs[i][dirs[i].Length - 1];
        }

        // ---------------------------------------------------------------- icons
        static void LoadIcons()
        {
            int r = run, n = ++icons, s = SmallPx, b = BigPx; var todo = All.Where(a => a.Big == null).ToList(); if (todo.Count == 0 || s == 0) return;
            worker.Post(delegate
            {
                int done = 0;
                foreach (var a in todo)
                {
                    if (r != run || n != icons) return;
                    try
                    {
                        var p = DockIcons.App(new List<string> { a.Shell }, IntPtr.Zero, s, b); if (p[1] == null && a.IsFile) p = DockIcons.App(new List<string> { a.Target }, IntPtr.Zero, s, b);
                        BitmapSource small = Plain(p[0]), big = Plain(p[1]);
                        lock (iconLock) { if (r != run || n != icons) return; a.Small = small; a.Big = big; }
                    }
                    catch (Exception e) { Log.Error("app icon", e); }
                    if (++done % 35 == 0 || done == todo.Count) ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate { if (r == run && n == icons) Raise(); }));
                }
                GC.Collect(1, GCCollectionMode.Optimized); // the large source pictures
            });
        }
        // A render target keeps more than its pixels alive; a few hundred of them count.
        static BitmapSource Plain(BitmapSource b)
        {
            if (b == null) return null; int w = b.PixelWidth, h = b.PixelHeight; var px = new byte[w * h * 4]; b.CopyPixels(px, w * 4, 0);
            var r = BitmapSource.Create(w, h, 96, 96, b.Format, null, px, w * 4); r.Freeze(); return r;
        }

        // ---------------------------------------------------------------- finding and starting
        struct Match : IComparable<Match>
        {
            public double Score;
            public int Order;
            public AppEntry App;
            public int CompareTo(Match other)
            {
                int c = Score.CompareTo(other.Score);
                if (c == 0) c = App.Name.Length.CompareTo(other.App.Name.Length);
                return c != 0 ? c : Order.CompareTo(other.Order);
            }
        }
        public static List<AppEntry> Find(string query, int max) { return Results(new AppText.Query(query), max); }
        internal static List<AppEntry> Results(AppText.Query query, int max)
        {
            // Only matches need a rank. Preserve the original name order even when scores tie.
            var found = new List<Match>();
            for (int i = 0; i < All.Count; ++i)
            {
                var app = All[i]; double score = query.Score(app);
                if (score < 100) found.Add(new Match { Score = score, Order = i, App = app });
            }
            found.Sort();
            int count = Math.Max(0, Math.Min(found.Count, max));
            var results = new List<AppEntry>(count);
            for (int i = 0; i < count; i++) results.Add(found[i].App);
            return results;
        }

        // Starts it on its own thread, because Windows can take seconds. Call while we still have the focus: it is passed on.
        public static void Launch(AppEntry a) { StartNew.Seen(a.Id); Do(a.Name, delegate { Native.Open(a.Shell, null, null); }); }
        public static void Do(string name, Action a)
        {
            var t = new Thread(delegate ()
            {
                try { a(); }
                catch (System.ComponentModel.Win32Exception e) { if (e.NativeErrorCode != 1223) Tell(name, e.Message); } // 1223: the user cancelled
                catch (Exception e) { Tell(name, "0x" + e.HResult.ToString("X8")); }
            });
            t.SetApartmentState(ApartmentState.STA); t.IsBackground = true; t.Name = "Start"; t.Start();
        }
        static void Tell(string name, string why) { AppNative.MessageBox(IntPtr.Zero, "Не удалось открыть «" + name + "».\n\n" + why, "MacShell", 0x30 | 0x10000 | 0x40000); } // warning, to the front, topmost
        // Shows a file in Explorer.
        public static void Reveal(string file) { Do("файл", delegate { Native.Open(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + file + "\"", null); }); }
    }

    // ==================================================================== comparing names with what was typed
    static class AppText
    {
        const string Lat = "`qwertyuiop[]asdfghjkl;'zxcvbnm,.", Rus = "ёйцукенгшщзхъфывапролджэячсмитьбю";
        // Pairs that mean the same, both ways: Windows itself names its programs in one language or the other. Words that only sound
        // alike ("хром", "ворд") are mostly found without this.
        static readonly string[,] Same = { { "стим", "steam" }, { "скайп", "skype" }, { "эдж", "edge" }, { "гугл", "google" }, { "зум", "zoom" }, { "ватсап", "whatsapp" }, { "вотсап", "whatsapp" }, { "файрфокс", "firefox" }, { "аутлук", "outlook" }, { "пауэрпоинт", "powerpoint" }, { "ваннот", "onenote" }, { "вижуал", "visual" }, { "студия", "studio" }, { "фигма", "figma" }, { "хром", "chrome" }, { "тимс", "teams" }, { "пейнт", "paint" }, { "контра", "counter" }, { "вайбер", "viber" }, { "клод", "claude" },
            { "блокнот", "notepad" }, { "калькулятор", "calculator" }, { "проводник", "explorer" }, { "параметры", "settings" }, { "настройки", "settings" }, { "настройки", "параметры" }, { "камера", "camera" }, { "фотографии", "photos" }, { "часы", "clock" }, { "будильник", "clock" }, { "панель управления", "control panel" }, { "ножницы", "snipping" }, { "снимок экрана", "snipping" }, { "снимок экрана", "ножницы" }, { "скриншот", "snipping" }, { "командная строка", "cmd" }, { "консоль", "terminal" }, { "терминал", "terminal" }, { "музыка", "music" }, { "календарь", "calendar" }, { "почта", "mail" }, { "погода", "weather" }, { "новости", "news" }, { "карты", "maps" }, { "магазин", "store" }, { "заметки", "sticky" }, { "записки", "sticky" }, { "звукозапись", "sound recorder" }, { "диктофон", "sound recorder" }, { "медиаплеер", "media player" }, { "кино и тв", "movies" }, { "безопасность", "security" }, { "связь с телефоном", "phone link" }, { "пасьянс", "solitaire" }, { "диспетчер задач", "task manager" }, { "редактор реестра", "regedit" }, { "экранная клавиатура", "on-screen keyboard" }, { "лупа", "magnifier" } };
        public static string Norm(string s) { return Regex.Replace((s ?? "").ToLowerInvariant().Replace('ё', 'е').Replace('\u00A0', ' '), @"\s+", " ").Trim(); }
        // What the same keys give in the other keyboard layout.
        public static string Swap(string s)
        {
            var b = new StringBuilder();
            foreach (char c in s.ToLowerInvariant()) { int i = Lat.IndexOf(c), j = Rus.IndexOf(c); b.Append(i >= 0 ? Rus[i] : j >= 0 ? Lat[j] : c); }
            return b.ToString();
        }
        static readonly string[] Latin = { "a", "b", "v", "g", "d", "e", "j", "z", "i", "i", "k", "l", "m", "n", "o", "p", "r", "s", "t", "u", "f", "h", "ts", "h", "sh", "sh", "", "i", "", "e", "u", "ia" };
        // A rough common spelling of Russian and English words: "ворд" and "Word" give the same.
        public static string Sound(string s)
        {
            const string ru = "абвгдежзийклмнопрстуфхцчшщъыьэюя";
            var b = new StringBuilder(); foreach (char c in s) { int i = ru.IndexOf(c); if (i >= 0) b.Append(Latin[i]); else b.Append(c); }
            string t = b.ToString().Replace("ph", "f").Replace("ck", "k").Replace("ch", "h").Replace("th", "t").Replace("x", "ks").Replace("w", "v").Replace("y", "i").Replace("q", "k");
            t = Regex.Replace(t, "c(?=[ei])", "s").Replace('c', 'k'); return Regex.Replace(t, @"([a-z])\1+", "$1");
        }
        static readonly char[] Delimiters = { ' ', '-', '_', '.', '(', ')', '[', ']', ':', ',', '/', '+', '&', '«', '»', '"' };
        static string[] Split(string s) { return s.Split(Delimiters, StringSplitOptions.RemoveEmptyEntries); }
        static string Camel(string s) { return Regex.Replace(s, @"(?<=[a-zа-я0-9])(?=[A-ZА-Я])|(?<=[A-ZА-Я])(?=[A-ZА-Я][a-zа-я])", " "); }

        public static void Prepare(AppEntry a)
        {
            a.Norm = Norm(a.Name); a.Sound = Sound(a.Norm); var words = Split(a.Norm);
            a.Words = words.Concat(Split(Norm(Camel(a.Name)))).Distinct().ToArray(); a.Initials = new string(words.Select(w => w[0]).ToArray());
            // The file name, and for Store apps the name inside the package: "Блокнот" is also found as notepad.
            string x = a.IsFile ? Path.GetFileNameWithoutExtension(a.Target) : a.Id.Contains("!") ? Regex.Replace(a.Id, @"_.*$", "").Split('.').Last() : "";
            a.Extra = x.Length == 0 ? new string[0] : new[] { Norm(x) }.Concat(Split(Norm(Camel(x)))).Where(w => w != "windows" && w != "microsoft" && w != "app").Distinct().ToArray();
        }

        public class Query
        {
            readonly string q, swapped; readonly string[] words, swappedWords; readonly string sound, soundWord; readonly List<string> alias, swappedAlias;
            public Query(string s)
            {
                q = Norm(s); words = Split(q); swapped = Norm(Swap((s ?? "").Trim())); swappedWords = Split(swapped); sound = q.Length >= 2 ? Sound(q) : "";
                soundWord = sound.Length >= 3 ? " " + sound : null;
                alias = Means(q); swappedAlias = swapped == q ? new List<string>() : Means(swapped);
            }
            static List<string> Means(string s) { var l = new List<string>(); if (s.Length >= 3) for (int i = 0; i < Same.GetLength(0); i++) for (int j = 0; j < 2; j++) if (Same[i, j].StartsWith(s, StringComparison.Ordinal)) l.Add(Same[i, 1 - j]); return l; }
            // These loops run for every entry and often twice (the alternate keyboard layout).
            static bool Prefix(string[] list, string word)
            {
                foreach (string value in list) if (value.StartsWith(word, StringComparison.Ordinal)) return true;
                return false;
            }
            static bool Begins(List<string> aliases, string norm, string[] list, string[] extra)
            {
                foreach (string w in aliases)
                    if (norm.StartsWith(w, StringComparison.Ordinal) || Prefix(list, w) ||
                        (extra != null && Array.IndexOf(extra, w) >= 0) || (w.IndexOf(' ') > 0 && norm.Contains(w))) return true;
                return false;
            }
            // The lower the better; 100 and more: no match.
            public double Score(AppEntry a) { return Score(a.Norm, a.Words, a.Sound, a.Initials, a.Extra); }
            public double Score(string norm, string[] list, string heard, string initials, string[] extra)
            {
                if (q.Length == 0) return 100;
                double s = Direct(q, words, norm, list, initials, extra); if (s < 100) return s;
                if (Begins(alias, norm, list, extra)) return 5;
                if (sound.Length >= 2 && heard != null && (heard.StartsWith(sound, StringComparison.Ordinal) || (soundWord != null && heard.Contains(soundWord)))) return 6;
                // Typed in the wrong keyboard layout. Only beginnings of words: short pieces would match by chance.
                if (swapped.Length >= 2 && swapped != q) { s = Direct(swapped, swappedWords, norm, list, null, extra); if (s <= 3.4) return 10 + s; if (Begins(swappedAlias, norm, list, extra)) return 15; }
                return 100;
            }
            static double Direct(string q, string[] words, string norm, string[] list, string initials, string[] extra)
            {
                if (norm == q) return 0; if (norm.StartsWith(q, StringComparison.Ordinal)) return 1; if (words.Length == 0) return norm.Contains(q) ? 4 : 100;
                bool all = true;
                foreach (var word in words) if (!Prefix(list, word)) { all = false; break; }
                if (all) return 2;
                if (initials != null && q.Length >= 2 && initials.StartsWith(q, StringComparison.Ordinal)) return 3;
                if (q.Length >= 2 && extra != null && Prefix(extra, q)) return 3.4;
                return q.Length >= 2 && norm.Contains(q) ? 4 : 100;
            }
        }
    }

    // Tells when something changes in the folders where Windows keeps its programs.
    class AppWatch : System.Windows.Forms.NativeWindow, IDisposable
    {
        readonly Action changed; readonly List<uint> ids = new List<uint>();
        public AppWatch(Action changed)
        {
            this.changed = changed; CreateHandle(new System.Windows.Forms.CreateParams { Caption = "MacShellApps", Parent = new IntPtr(-3) }); // message-only
            Add(new Guid("1e87508d-89c2-42f0-8a7e-645a0f50ca58"), false, 2);                 // AppsFolder, reported by the shell
            Add(new Guid("0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8"), true, 1 | 2 | 0x1000);     // Start menu of all users
            Add(new Guid("A77F5D77-2E2B-44C3-A6A2-ABA601054A51"), true, 1 | 2 | 0x1000);     // Start menu of this user
        }
        void Add(Guid folder, bool deep, int sources)
        {
            IntPtr p; if (AppNative.SHGetKnownFolderIDList(ref folder, 0, IntPtr.Zero, out p) != 0) return;
            try
            {
                var e = new DockNative.SHCHANGENOTIFYENTRY { Pidl = p, Recursive = deep };
                uint id = DockNative.SHChangeNotifyRegister(Handle, sources, 0x2381F, 0x8000 + 79, 1, ref e); if (id != 0) ids.Add(id); // create, delete, rename and update of items and folders
            }
            finally { Marshal.FreeCoTaskMem(p); }
        }
        protected override void WndProc(ref System.Windows.Forms.Message m) { if (m.Msg == 0x8000 + 79) changed(); else base.WndProc(ref m); }
        public void Dispose() { foreach (uint i in ids) DockNative.SHChangeNotifyDeregister(i); DestroyHandle(); }
    }

    static class AppNative
    {
        public static readonly PROPERTYKEY Target = new PROPERTYKEY { Fmt = new Guid("B9B4B3FC-2B51-4A42-B5D8-324146AFCF25"), Pid = 2 }, Args = new PROPERTYKEY { Fmt = new Guid("436F2667-14E2-4FEB-B30A-146C53B5B674"), Pid = 100 },
            Package = new PROPERTYKEY { Fmt = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = 21 };
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHCreateItemFromParsingName(string name, IntPtr bc, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IShellItem2 i);
        [DllImport("shell32.dll")] public static extern int SHGetKnownFolderIDList(ref Guid id, uint flags, IntPtr token, out IntPtr pidl);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int MessageBox(IntPtr h, string text, string title, uint flags);

        [ComImport, Guid("70629033-e363-4a28-a567-0db78006e6d7"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IEnumShellItems { [PreserveSig] int Next(uint n, [MarshalAs(UnmanagedType.IUnknown)] out object i, out uint got); }
        [ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IShellItem2
        {
            [PreserveSig] int BindToHandler(IntPtr bc, ref Guid h, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object p);
            void _GetParent();
            [PreserveSig] int GetDisplayName(uint kind, out IntPtr name);
            void _GetAttributes(); void _Compare(); void _GetPropertyStore(); void _GetPropertyStoreWithCreateObject(); void _GetPropertyStoreForKeys(); void _GetPropertyDescriptionList(); void _Update(); void _GetProperty(); void _GetCLSID(); void _GetFileTime(); void _GetInt32();
            [PreserveSig] int GetString(ref PROPERTYKEY k, out IntPtr s);
        }
    }
}
