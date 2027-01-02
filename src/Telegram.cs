// The Telegram island beside the Dock and its small window with the chats, where a message can be answered at once.
// The window shows Telegram's own web version (web.telegram.org) in the web view of Windows. The user signs in there himself, with
// the QR code; MacShell does not see the account. The number of unread ones comes from the title of Telegram Desktop.
// A notification that the page wants to show becomes a card of ours, see TelegramNotes below: its text is private, it stays in the
// memory of this process until the card has gone, never in the log. For that the page goes on working while the window is closed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    enum TelegramMode { Checking, Closed, Desktop, Starting, SignIn, Web, Failed }

    class TelegramModule : Island
    {
        protected override string Id { get { return "telegram"; } }
        protected override string Title { get { return "Telegram"; } }
        protected override double Wide(bool small) { return small || !Features.Config.TelegramExpanded ? 72 : 206; }
        protected override bool Off { get { return mode == TelegramMode.Closed; } }

        TelegramWindow window; DispatcherTimer look; BannerWindow card; int since, tries; int unread = -1, web = -1; bool wanted; // unread: -1 when nobody says
        bool? there;
        bool visible, reading;
        int desktop = -1, epoch;
        TelegramMode mode;
        protected override void Begin()
        {
            AppIndex.Acquire(); look = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) }; look.Tick += delegate { Look(); }; since = Environment.TickCount;
            // Web notifications can be enabled while the Dock is hidden. Desktop()
            // remains gated by visibility, and Wake() never opens a signed-out session.
            look.Start();
        }
        protected override void End() { Say(Unsaid); look.Stop(); NoCard(); AppIndex.Release(); var w = window; window = null; if (w != null) w.Dispose(); }
        bool expanded = Features.Config.TelegramExpanded;
        protected override void Changed()
        {
            if (expanded != Features.Config.TelegramExpanded) { expanded = Features.Config.TelegramExpanded; Fill(); Reflow(); }
            if (card != null && card.Light != Theme.Light && !card.IsOpen) NoCard();
            if (window != null && window.Light != Theme.Light)
            {
                bool open = window.IsOpen; Drop();
                if (open) Toggle(false);
            }
            if (window != null) window.Keep = Features.Config.TelegramNotes;
            Look();
        }
        // The number that the user has chosen, for the icon of Telegram in the Dock too, so that both always say the same. -1: he wants none, Unsaid: the page has not counted.
        internal const int Unsaid = -2; internal static int Chosen { get; private set; }
        static TelegramModule() { Chosen = Unsaid; }
        static void Say(int n) { if (Chosen == n) return; Chosen = n; if (TaskBand.Changed != null) TaskBand.Changed(); }
        internal static string Short(int n) { return n < 1 ? null : n > 99 ? "99+" : n.ToString(); }
        int[] kinds; bool told;                                     // unread ones of every kind, once the page has said so
        // Those the user wants to see; -1: he wants none.
        static int Wanted(int[] all)
        {
            var c = Features.Config.TelegramCount; if (!Config.Counted.Take(4).Any(c.Contains)) return -1; int n = 0;
            for (int i = 0; i < 16; i++) if (c.Contains(Config.Counted[i & 3]) && ((i & 4) == 0 || c.Contains("muted")) && ((i & 8) == 0 || c.Contains("archive"))) n += all[i]; return n;
        }
        void Kinds(int[] all) { if (all == null && !told) { told = true; Log.Write("telegram: the page keeps its chats in another way, all unread ones are counted"); } if (all != null && kinds == null) Log.Write("telegram: unread ones are counted by kind"); kinds = all; Refresh(); }
        void Drop() { var w = window; window = null; web = -1; kinds = null; if (w != null) w.Dispose(); Refresh(); }
        protected override void OpenApp() { Bring("Telegram", delegate { StartApp("Telegram", "tg:"); }); }
        protected override void More(List<DockMenu.Entry> l) { l.Add(new DockMenu.Entry(window != null && window.IsOpen && !Elsewhere ? "Скрыть чаты" : "Показать чаты", Toggle)); if (TelegramWindow.Signed) l.Add(new DockMenu.Entry(Features.Config.TelegramNotes ? "Выключить уведомления" : "Включить уведомления", delegate { Features.Change(c => c.TelegramNotes = !c.TelegramNotes); if (window != null) window.Keep = Features.Config.TelegramNotes; })); l.Add(new DockMenu.Entry("Настройка счётчика…", delegate { Program.Open("--settings"); })); }
        // The island goes and comes with the Dock, over a full-screen program for example; the window with it.
        protected override void Seen(bool on)
        {
            visible = on;
            if (on) Look();
        }
        protected override void Beside(bool on)
        {
            if (!on) { if (window != null) { wanted = window.IsOpen && !Covered; window.Close(); } } /* not again by itself after a game has covered it */ else if (wanted) { wanted = false; Toggle(false); }
        }
        protected override bool Using { get { return window != null && window.Using; } }
        void Make()
        {
            if (window != null) return;
            var w = window = new TelegramWindow(OpenApp) { Keep = Features.Config.TelegramNotes };
            w.Unread += delegate (int n) { if (w != window) return; web = n; Refresh(); };
            w.Kinds += Kinds; w.Note += Card;
            w.Well += delegate
            {
                if (w != window) return;
                if (w.Account == true) tries = 0;
                else { web = -1; kinds = null; }
                Refresh();
            };
        }
        void NoCard() { var c = card; card = null; if (c != null) try { c.Dispose(); } catch (Exception e) { Log.Error("telegram card", e); } }
        // In the background only once the user has signed in, and some time after the start. Without a connection it is tried again, less and less often.
        void Wake()
        {
            if (!Features.Config.TelegramNotes || (window != null && window.Busy) || !TelegramWindow.Signed || unchecked(Environment.TickCount - since) < Math.Min(600, 15 << Math.Min(tries, 6)) * 1000) return;
            since = Environment.TickCount; tries++; try { Make(); window.Wake(); } catch (Exception e) { Log.Error("telegram", e); Drop(); }
        }
        void Card(TelegramNote n)
        {
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                bool quiet = false; try { quiet = Quiet.On == true; } catch (Exception) { } if (quiet) return; // "Do Not Disturb" of Windows
                look.Dispatcher.BeginInvoke(new Action(delegate
                {
                    if (stopped || !Features.Config.TelegramNotes) return; foreach (var m in MonitorInfo.All()) if (m.Primary && Shell.IsFullscreen(m)) return;
                    if (n.Sound) { PlaySound("Notification.Default", IntPtr.Zero, 0x10003); return; }
                    try { if (card != null && card.Light != Theme.Light) NoCard(); if (card == null) card = new BannerWindow(null); card.Show(new Toast { Key = "", View = "", Sender = "Telegram", Title = n.Title, Body = n.Body, Picture = n.Face(), Click = delegate { Answer(n.Id); } }); }
                    catch (Exception e) { Log.Error("telegram card", e); NoCard(); }
                }));
            });
        }
        [DllImport("winmm.dll", CharSet = CharSet.Unicode)] static extern bool PlaySound(string name, IntPtr module, int flags); // by its name in Windows' own sound settings, in the background, nothing if there is none
        void Answer(string id) { if (window == null || !window.Alive) { Toggle(true); return; } if (!window.IsOpen) Toggle(true); else window.Front(); if (window != null) window.Click(id); }
        void Toggle() { Toggle(true); }
        void Toggle(bool focus)
        {
            try
            {
                Make(); if (window.IsOpen) { window.Close(); if (!focus || !Elsewhere) return; } if (focus) Shell.Claim(); window.Open(Stand(focus), focus);
            }
            catch (Exception e) { Log.Error("telegram", e); Drop(); }
        }

        // Only the number at the end of the title is read; the rest of it may be the name of a chat.
        static readonly Regex Number = new Regex(@"\(([0-9]{1,6})\)\s*$");
        protected override void Clients(ClientPresence apps)
        {
            if (stopped || there == apps.Telegram) return;
            there = apps.Telegram; epoch++; desktop = -1;
            if (visible) Look(); else Refresh();
        }
        internal static TelegramMode State(bool? running, bool? account, bool loading, bool failed)
        {
            if (account == true) return running == true ? TelegramMode.Desktop : TelegramMode.Web;
            if (running == true) return TelegramMode.Desktop;
            if (failed) return TelegramMode.Failed;
            if (account == false) return TelegramMode.SignIn;
            if (loading) return TelegramMode.Starting;
            return running == false ? TelegramMode.Closed : TelegramMode.Checking;
        }
        void Refresh()
        {
            if (stopped) return;
            bool? account = window == null ? null : window.Account;
            var next = State(there, account, window != null && window.Busy, window != null && window.Error);
            bool changed = mode != next;
            bool counted = account == true && kinds != null; Say(counted ? Wanted(kinds) : Unsaid);
            // While the page is on its way, no number: that of Telegram Desktop has muted chats and channels in it, and would be taken for ours.
            int n = counted ? Wanted(kinds) : Coming(TelegramWindow.Signed, Features.Config.TelegramNotes, told) ? -1 : there == true && desktop >= 0 ? desktop :
                account == true ? web : -1;
            if (!changed && n == unread) return;
            mode = next; unread = n;
            if (changed) ClientChanged(); else Fill();
        }
        internal static bool Coming(bool signed, bool notes, bool told) { return signed && notes && !told; }
        void Look()
        {
            if (stopped) return;
            Wake();
            if (!visible) return;
            Refresh();
            if (reading || there != true || (kinds != null && window != null && window.Account == true)) return;
            int ticket = epoch; reading = true;
            System.Threading.Tasks.Task.Run(delegate
            {
                int count = -1;
                try { lock (known) count = Desktop(); } catch (Exception e) { Log.Error("telegram desktop", e); }
                ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    reading = false; if (ticket != epoch || stopped || !visible) return;
                    desktop = count; Refresh();
                }));
            });
        }
        static readonly Dictionary<uint, bool> known = new Dictionary<uint, bool>(); static readonly Native.EnumWindowsProc each = Each; static int most;
        // Read the Qt class prefix on the worker, never on the dispatcher that draws the Dock.
        [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetClassNameW")]
        static extern int ClassPrefix(IntPtr h, [Out] char[] name, int size);
        static readonly char[] prefix = new char[3]; // Qt and a terminating null
        static int Desktop() { most = -1; known.Clear(); Native.EnumWindows(each, IntPtr.Zero); return most; }
        static bool Each(IntPtr h, IntPtr l)
        {
            if (ClassPrefix(h, prefix, prefix.Length) < 2 || prefix[0] != 'Q' || prefix[1] != 't') return true;
            uint pid; Native.GetWindowThreadProcessId(h, out pid); bool ours;
            if (!known.TryGetValue(pid, out ours)) known[pid] = ours = string.Equals(Path.GetFileName(Native.ProcessPath(pid) ?? ""), "Telegram.exe", StringComparison.OrdinalIgnoreCase); if (!ours) return true;
            string t = Native.Text(h); if (t.Length == 0) return true; var m = Number.Match(t); most = Math.Max(most, m.Success ? int.Parse(m.Groups[1].Value) : 0); return true;
        }
        static string Words(int n) { int a = n % 100, b = n % 10; return n + (a > 10 && a < 20 || b == 0 || b > 4 ? " непрочитанных" : b == 1 ? " непрочитанное" : " непрочитанных"); }

        protected override FrameworkElement Build()
        {
            if (mode == TelegramMode.Closed) return ClosedClient(WidgetArt.Telegram(Pic));
            string title = mode == TelegramMode.Web ? "Telegram Web" : "Telegram";
            string second = mode == TelegramMode.Checking ? "Проверка…" : mode == TelegramMode.Starting ? "Подключение…" :
                mode == TelegramMode.SignIn ? "Войти в Telegram" : mode == TelegramMode.Failed ? "Обновить чаты" :
                unread < 0 ? "Открыть чаты" : unread == 0 ? "Нет новых" : Words(unread);
            var face = new Grid { Width = Pic, Height = Pic };
            face.Children.Add(WidgetArt.Telegram(Pic));
            if (unread > 0) face.Children.Add(new Border { MinWidth = 20, Height = 20, CornerRadius = new CornerRadius(10), Background = Theme.Badge, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(0, -5, -5, 0), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Child = Count(Short(unread)) });
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }; var button = Plain(title + ", " + second, face, Pic, Toggle);
            button.ToolTip = title + " · " + second; row.Children.Add(button);
            if (!small && Features.Config.TelegramExpanded) { var b = Plain(title + ", " + second, Lines(title, second), 124, Toggle); b.Margin = new Thickness(12, 0, 0, 0); row.Children.Add(b); } return row;
        }
        static MacText Count(string s) { var t = MenuBarModule.Label(s, 11, FontWeights.SemiBold); t.Foreground = Brushes.White; t.HorizontalAlignment = HorizontalAlignment.Center; t.VerticalAlignment = VerticalAlignment.Center; return t; }
    }

    class TelegramWindow : IslandWindow
    {
        const string Home = "https://web.telegram.org/a/"; readonly DispatcherTimer rest; WebView web; bool ready;
        public bool? Account { get; private set; }
        public bool Error { get; private set; }
        public event Action<int> Unread; /* all, as in the title */ public event Action<int[]> Kinds; /* see TelegramNote.People; null: not known */ public event Action<TelegramNote> Note; public event Action Well; public bool Alive { get { return ready; } }
        static string Own { get { return Place("Telegram"); } } protected override string Folder { get { return Own; } }

        // The user has signed in here before. Only this is remembered, by an empty file.
        static string Mark { get { return Path.Combine(Own, "signed-in"); } } static bool? signed;
        // The settings window runs in another process and cannot use the shell's in-memory flag.
        internal static bool SignedOnDisk { get { return File.Exists(Mark); } }
        public static bool Signed
        {
            get { if (signed == null) signed = SignedOnDisk; return signed.Value; }
            private set { if (Signed == value) return; signed = value; try { if (value) File.WriteAllText(Mark, ""); else File.Delete(Mark); } catch (Exception e) { Log.Error("telegram", e); } }
        }
        bool keep; public bool Keep { get { return keep; } set { keep = value; if (web != null) Retire(); } }
        // The session can sign out in the background long after the first idle timeout.
        void Retire() { Idle(rest, IsOpen, keep, Signed); }
        internal static void Idle(DispatcherTimer timer, bool open, bool keep, bool signed)
        {
            if (open || keep && signed) timer.Stop(); else timer.Start();
        }
        public bool Busy { get { return web != null; } }
        public void Wake() { if (!disposed && web == null) Begin(); }
        public void Click(string id) { if (ready) web.Post(id); }
        void Hear(string s)
        {
            var d = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 400000 }.DeserializeObject(s) as Dictionary<string, object>; if (d == null) return; object k, v; d.TryGetValue("kind", out k);
            if (k as string == "account") { Account = Signed = d.TryGetValue("in", out v) && v is bool && (bool)v; Retire(); if (Well != null) Well(); return; }
            if (k as string == "people") { int x; var l = Get(d, "counts", 400).Split(',').Select(a => int.TryParse(a, out x) && x >= 0 ? x : -1).ToArray(); if (Kinds != null) Kinds(l.Length == 16 && l.All(a => a >= 0) ? l : null); return; } if (!keep || Note == null) return;
            if (k as string == "sound") Note(new TelegramNote { Sound = true }); else if (k as string == "note") Note(new TelegramNote { Id = Get(d, "id", 20), Title = Get(d, "title", 200), Body = Get(d, "body", 600), Icon = Get(d, "icon", 300000) });
        }
        static string Get(Dictionary<string, object> d, string k, int most) { object v; d.TryGetValue(k, out v); string s = v as string ?? ""; return s.Length <= most ? s : k == "icon" ? "" : s.Substring(0, most) + "…"; }

        public TelegramWindow(Action app) : this(new Action[1], app) { }
        TelegramWindow(Action[] go, Action app) : base("Чаты Telegram", "Telegram", "telegram", 400, 640, 320, 400, false, Button("\uE8A7", "Открыть приложение Telegram", delegate { go[0](); }))
        {
            go[0] = delegate { Close(); app(); };
            // Closed, it is kept for a while so that it is there at once; then its memory is given back.
            rest = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(10) }; rest.Tick += delegate { rest.Stop(); if (!IsOpen && !(keep && Signed)) End(); };
        }
        protected override void Opening() { rest.Stop(); if (web == null) Begin(); }
        protected override void Opened() { if (ready) web.Show(true); }
        protected override void Closed() { try { if (ready) web.Show(false); } catch (Exception e) { Log.Error("telegram", e); End(); } finally { if (web != null) Retire(); } }
        protected override void Moved() { if (web != null) web.Moved(); }
        protected override void Focus() { if (ready) web.Focus(); }
        protected override void Fit() { if (web == null) return; RECT r; MissionNative.GetClientRect(hwnd, out r); r.Top = (int)Math.Round(Head * scale); web.Place(r); }
        void Begin()
        {
            Account = null; Error = false;
            room.Child = Notice("Загрузка чатов…"); WebView w = null;
            w = web = new WebView(hwnd, Folder, u => u.Scheme == "https" && u.Host == "web.telegram.org" && u.IsDefaultPort && u.UserInfo.Length == 0 || u.AbsoluteUri == "about:blank", Outside, delegate (string error)
            {
                if (w != web) return; if (error != null) { Failed(w, error); return; }
                ready = true; w.Colours(Light, Light ? 0xF4F4F6u : 0x212121u); Fit(); w.Show(IsOpen); w.Navigate(Home); if (IsOpen && InFront) w.Focus();
            });
            w.Title += delegate (string t) { if (web != w) return; var m = Regex.Match(t, @"\(([0-9]{1,6})\)|^([0-9]{1,6}) "); if (Unread != null) Unread(m.Success ? int.Parse(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value) : 0); };
            w.Failed += delegate { Failed(w, "Не удалось загрузить чаты Telegram"); }; w.Script = TelegramNote.Script; w.Message += delegate (string s) { if (web == w) Hear(s); }; w.Begin(); if (Well != null) Well();
        }
        // Close the failed controller after its callback returns, so the Retry button is not behind it.
        void Failed(WebView w, string error)
        {
            win.Dispatcher.BeginInvoke(new Action(delegate { if (w != web) return; Error = true; End(); room.Child = Notice(error, "Повторить", delegate { End(); Begin(); }); }));
        }
        internal static void Outside(Uri u) { if (u.Scheme == "https" || u.Scheme == "http") MenuBarModule.Launch(u.AbsoluteUri); }
        void End() { rest.Stop(); ready = false; Account = null; var w = web; web = null; if (w != null) w.Dispose(); if (Well != null) Well(); }
        protected override void Ended() { rest.Stop(); End(); }
    }

    // The edges of a window whose whole inside belongs to the web page: a frame around it that cannot be seen, only gripped.
    class Grip : Window
    {
        const double Out = 8, Corner = 22; readonly IntPtr target; readonly Action<RECT> done; readonly IntPtr hwnd; double scale = 1; int least, low, side; POINT from; RECT was, now; bool pulling;
        public Grip(IntPtr target, Action<RECT> done)
        {
            this.target = target; this.done = done; Title = "MacShell Grip"; WindowStyle = WindowStyle.None; AllowsTransparency = true; Background = Theme.Frozen(0x01, 0x80, 0x80, 0x80); ResizeMode = ResizeMode.NoResize; ShowInTaskbar = false; ShowActivated = false; Topmost = true; Focusable = false; Width = Height = 10; Left = Top = -32000;
            hwnd = new WindowInteropHelper(this).EnsureHandle(); Native.MakeOverlay(hwnd, false);
            HwndSource.FromHwnd(hwnd).AddHook(delegate (IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled) { if (msg == 0x21) { handled = true; return new IntPtr(3); } return IntPtr.Zero; }); // never active
        }
        public void Show(double scale, int least, int low) { this.scale = scale; this.least = least; this.low = low; Native.GetWindowRect(target, out now); Show(); Follow(); }
        public void Moved() { if (IsVisible && !pulling) Follow(); }
        void Follow() { if (!pulling) Native.GetWindowRect(target, out now); int o = (int)Math.Round(Out * scale); Native.SetWindowPos(hwnd, target, now.Left - o, now.Top - o, now.Width + 2 * o, now.Height + 2 * o, Native.SWP_NOACTIVATE); } // right behind the window
        // 1 left, 2 right, 4 top, 8 bottom.
        int Side()
        {
            POINT p; Native.GetCursorPos(out p); int c = (int)(Corner * scale), s = 0; if (p.X < now.Left) s = 1; else if (p.X >= now.Right) s = 2; if (p.Y < now.Top) s |= 4; else if (p.Y >= now.Bottom) s |= 8;
            if ((s & 3) == 0) s |= p.X < now.Left + c ? 1 : p.X >= now.Right - c ? 2 : 0; if ((s & 12) == 0) s |= p.Y < now.Top + c ? 4 : p.Y >= now.Bottom - c ? 8 : 0; return s;
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!pulling) { int s = Side(); Cursor = s == 5 || s == 10 ? Cursors.SizeNWSE : s == 6 || s == 9 ? Cursors.SizeNESW : (s & 3) != 0 ? Cursors.SizeWE : Cursors.SizeNS; return; }
            POINT p; Native.GetCursorPos(out p); int dx = p.X - from.X, dy = p.Y - from.Y; var r = was;
            if ((side & 1) != 0) r.Left = Math.Min(was.Right - least, was.Left + dx); if ((side & 2) != 0) r.Right = Math.Max(was.Left + least, was.Right + dx); if ((side & 4) != 0) r.Top = Math.Min(was.Bottom - low, was.Top + dy); if ((side & 8) != 0) r.Bottom = Math.Max(was.Top + low, was.Bottom + dy);
            if (r.Left == now.Left && r.Top == now.Top && r.Right == now.Right && r.Bottom == now.Bottom) return; now = r; Native.SetWindowPos(target, IntPtr.Zero, r.Left, r.Top, r.Width, r.Height, Native.SWP_NOACTIVATE | Native.SWP_NOZORDER);
        }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e) { Native.GetWindowRect(target, out was); now = was; Native.GetCursorPos(out from); side = Side(); pulling = CaptureMouse(); }
        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { ReleaseMouseCapture(); }
        protected override void OnLostMouseCapture(MouseEventArgs e) { if (!pulling) return; pulling = false; Follow(); if (now.Width != was.Width || now.Height != was.Height) done(now); }
    }

    // What the page wants to tell. The script takes the place of the browser's own notifications in the page: the web view would
    // show those as toasts of Edge, without the picture and only while a page of the right kind is there to answer the click.
    class TelegramNote
    {
        public string Id = "", Title = "", Body = "", Icon = ""; public bool Sound;
        // Notifications go through "new Notification" when a service worker cannot show them, so that way is taken away. The picture is
        // sent along because its address is only valid inside the page. The sound of a hidden page is muted; it asks us for one instead.
        public const string Script = @"(function () {
  if (window.top !== window || location.host !== 'web.telegram.org' || !window.chrome || !chrome.webview) return;
  var send = function (o) { chrome.webview.postMessage(JSON.stringify(o)); }, all = {}, last = 0;
  try { delete ServiceWorkerRegistration.prototype.showNotification; } catch (e) { }
  function picture(url) {
    return new Promise(function (done) {
      if (!url) { done(''); return; } var t = setTimeout(function () { done(''); }, 800), i = new Image();
      i.onload = function () { clearTimeout(t); try { var c = document.createElement('canvas'); c.width = c.height = 96; c.getContext('2d').drawImage(i, 0, 0, 96, 96); done(c.toDataURL('image/png')); } catch (e) { done(''); } };
      i.onerror = function () { clearTimeout(t); done(''); }; i.src = url;
    });
  }
  class Note extends EventTarget {
    constructor(title, o) {
      super(); o = o || {}; this.title = String(title); this.body = String(o.body || ''); this.tag = o.tag || ''; this.icon = o.icon || ''; this.data = o.data; this.silent = !!o.silent; this.onclick = this.onshow = this.onclose = this.onerror = null;
      var me = this, id = String(++last); all[id] = me; delete all[String(last - 50)];
      picture(this.icon).then(function (p) { send({ kind: 'note', id: id, title: me.title, body: me.body, icon: p }); me.tell('show'); });
    }
    tell(what) { var e = new Event(what), f = this['on' + what]; if (typeof f === 'function') f.call(this, e); this.dispatchEvent(e); }
    close() { }
    static get permission() { return 'granted'; }
    static get maxActions() { return 0; }
    static requestPermission(f) { if (f) f('granted'); return Promise.resolve('granted'); }
  }
  Object.defineProperty(window, 'Notification', { value: Note, configurable: true, writable: true });
  chrome.webview.addEventListener('message', function (e) { var n = all[e.data]; if (n) { delete all[e.data]; n.tell('click'); } });
  var play = HTMLMediaElement.prototype.play; HTMLMediaElement.prototype.play = function () { if (document.hidden && /\/notification\.mp3$/.test(this.src)) { send({ kind: 'sound' }); return Promise.resolve(); } return play.apply(this, arguments); };
  var focus = document.hasFocus; document.hasFocus = function () { return !document.hidden && focus.call(document); };
  var was = null, look = function () { var now = !!(localStorage.getItem('user_auth') || localStorage.getItem('account1')); if (now !== was) { was = now; send({ kind: 'account', in: now }); } };
  setInterval(look, 5000); addEventListener('load', look);
" + People + @"
})();";
        // How many messages wait, apart for private chats, groups, channels and bots (0 to 3), + 4 muted, + 8 in the archive. The page keeps its
        // state in its own store in the browser every few seconds; what it puts there is counted on the way. Only the numbers leave the
        // page, no name and no text. Nothing: the page keeps it in another way now, then the number of Telegram Desktop is shown as before.
        // Fields as in telegram-tt, src/global/cache.ts and src/util/folderManager.ts, December 2026.
        internal const string People = @"
  function people(g) {
    try {
      var c = g.chats.byId, m = g.messages.byChatId, d = (g.settings && g.settings.notifyDefaults) || {}, x = g.chats.notifyExceptionById || {}, u = (g.users && g.users.byId) || {}, t = g.chats.topicsInfoById || {}, now = Date.now() / 1000, n = [], known = false, any = false; for (var i = 0; i < 16; i++) n.push(0);
      Object.keys(c).forEach(function (id) {
        var h = c[id]; if (!h) return; any = true; var one = h.type === 'chatTypePrivate' || h.type === 'chatTypeSecret'; var channel = h.type === 'chatTypeChannel'; if (!one && !channel && h.type !== 'chatTypeBasicGroup' && h.type !== 'chatTypeSuperGroup') return;
        var s = m[id] && m[id].threadsById, r = s && s[-1] && s[-1].readState; if (r) known = true;
        if (h.isNotJoined || h.migratedTo) return;
        var mute = Object.assign({}, d[one ? 'users' : channel ? 'channels' : 'groups'], x[id]).mutedUntil, at = (channel ? 2 : !one ? 1 : u[id] && u[id].type === 'userTypeBot' ? 3 : 0) + (mute && mute > now ? 4 : 0) + (h.folderId === 1 ? 8 : 0);
        var k = 0; if (h.isForum) Object.keys((t[id] && t[id].topicsById) || {}).forEach(function (p) { var q = s && s[p] && s[p].readState; k += (q && q.unreadCount) || 0; }); else k = (r && r.unreadCount) || 0;
        n[at] += k || (r && r.hasUnreadMark ? 1 : 0);
      });
      return known ? n.join() : any ? '' : null;
    } catch (e) { return ''; }
  }
  var told = null, tell = function (g) { var n = people(g); if (n !== null && n !== told) { told = n; send({ kind: 'people', counts: n }); } };
  var slot = new URLSearchParams(location.search).get('account'), key = 'tt-global-state' + (slot && slot !== '1' ? '_' + slot : ''), put = IDBObjectStore.prototype.put;
  IDBObjectStore.prototype.put = function (v, k) { var r = put.apply(this, arguments); if (k === key && v && v.chats) tell(v); return r; };
  // Hidden, the page keeps its state late, up to a minute. Leaving the window makes it do so at once; it is not in front anyway.
  var soon = 0, title = document.title, hurry = function () { if (!document.hidden || soon) return; soon = setTimeout(function () { soon = 0; if (document.hidden) dispatchEvent(new Event('blur')); }, 1500); };
  // Without a change of the title it may not do so for an hour: soon after the start, and now and then.
  var turn = 0; setInterval(function () { if (was && (told === null || ++turn % 18 === 0)) hurry(); }, 10000);
  addEventListener('DOMContentLoaded', function () { new MutationObserver(function () { if (document.title !== title) { title = document.title; hurry(); } }).observe(document.head, { childList: true, subtree: true, characterData: true }); });";

        // The picture of the chat, round, or its first letter; with the sign of Telegram, so one sees where it comes from.
        public ImageSource Face()
        {
            const double S = 38; ImageSource p = null;
            const string head = "data:image/png;base64,"; if (Icon.StartsWith(head, StringComparison.Ordinal)) try { var b = new System.Windows.Media.Imaging.BitmapImage(); using (var m = new MemoryStream(Convert.FromBase64String(Icon.Substring(head.Length)))) { b.BeginInit(); b.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad; b.StreamSource = m; b.EndInit(); } p = b; } catch (Exception) { }
            var blue = new LinearGradientBrush(Color.FromRgb(0x37, 0xBB, 0xFE), Color.FromRgb(0x00, 0x7D, 0xBB), 90); var v = new DrawingVisual();
            using (var d = v.RenderOpen())
            {
                var c = new Point(S / 2, S / 2); if (p != null) d.DrawEllipse(new ImageBrush(p) { Stretch = Stretch.UniformToFill }, null, c, S / 2, S / 2);
                else { d.DrawEllipse(blue, null, c, S / 2, S / 2); string name = MacLine.Clean(Title).Trim(), first = name.Length == 0 ? "T" : System.Globalization.StringInfo.GetNextTextElement(name).ToUpper(); Put(d, first, Theme.Font, 17, c); }
                var at = new Point(S - 7.5, S - 7.5); d.DrawEllipse(Brushes.White, null, at, 7.5, 7.5); d.DrawImage(WidgetArt.Telegram(13).Source, new Rect(at.X - 6.5, at.Y - 6.5, 13, 13));
            }
            var r = new System.Windows.Media.Imaging.RenderTargetBitmap((int)S * 3, (int)S * 3, 288, 288, PixelFormats.Pbgra32); r.Render(v); r.Freeze(); return r;
        }
        static void Put(DrawingContext d, string s, FontFamily f, double size, Point c)
        {
            var t = new FormattedText(s, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(f, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal), size, Brushes.White, 3); d.DrawText(t, new Point(c.X - t.Width / 2, c.Y - t.Height / 2));
        }
    }
}
