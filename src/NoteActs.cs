// What can be done with a notification besides opening its program: its buttons, a reply, and silence for the program.
// Windows keeps the whole text of a toast, buttons included, in a small database. A press goes to the program in the same way as from
// the notification centre of Windows: through the activator that it has registered for that. So the program needs no window of Windows,
// and it works long after the toast has gone. The database is only read. Nothing of it gets into the log.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml;
using Microsoft.Win32;

namespace MacShell
{
    class NoteButton { public string Text = "", Args = "", Kind = "", Input = ""; public bool More; /* only in the menu */ }

    class NoteActs
    {
        public string Launch, Kind = ""; public string Field, Hint = ""; /* the one field for text */ public NoteButton Reply; // sends that field
        public readonly List<NoteButton> Buttons = new List<NoteButton>(); public readonly Dictionary<string, string> Values = new Dictionary<string, string>(); // lists to choose from, as they stand at first

        public static NoteActs Parse(byte[] xml)
        {
            var x = new XmlDocument { XmlResolver = null }; using (var r = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null })) x.Load(r);
            var t = x.DocumentElement; if (t == null || t.Name != "toast") return null; var a = new NoteActs { Launch = t.HasAttribute("launch") ? t.GetAttribute("launch") : null, Kind = t.GetAttribute("activationType").ToLowerInvariant() };
            var fields = new List<XmlElement>(); foreach (XmlElement i in x.GetElementsByTagName("input"))
            {
                string id = i.GetAttribute("id"); if (id.Length == 0) continue; if (i.GetAttribute("type") == "text") { fields.Add(i); a.Values[id] = i.GetAttribute("defaultInput"); continue; }
                string v = i.GetAttribute("defaultInput"); if (v.Length == 0) v = i.ChildNodes.OfType<XmlElement>().Where(s => s.Name == "selection").Select(s => s.GetAttribute("id")).FirstOrDefault() ?? ""; a.Values[id] = v;
            }
            foreach (XmlElement i in x.GetElementsByTagName("action"))
            {
                var b = new NoteButton { Text = i.GetAttribute("content").Trim(), Args = i.GetAttribute("arguments"), Kind = i.GetAttribute("activationType").ToLowerInvariant(), Input = i.GetAttribute("hint-inputId"), More = i.GetAttribute("placement") == "contextMenu" };
                if (b.Kind != "system") a.Buttons.Add(b); // "later" and "close" are work for Windows
            }
            if (fields.Count == 1)
            {
                string id = fields[0].GetAttribute("id"); a.Reply = a.Buttons.FirstOrDefault(b => b.Input == id && b.Kind != "protocol");
                if (a.Reply == null) { var l = a.Buttons.Where(b => !b.More && b.Kind != "protocol").ToList(); if (l.Count == 1 && l[0].Input.Length == 0) a.Reply = l[0]; } // with two of them nobody knows which one sends
                if (a.Reply != null) { a.Field = id; a.Hint = fields[0].GetAttribute("placeHolderContent").Trim(); a.Buttons.Remove(a.Reply); }
            }
            a.Buttons.RemoveAll(b => b.Text.Length == 0 || fields.Any(f => f.GetAttribute("id") == b.Input)); return a;
        }

        // The program takes no presses from outside. Only links are left; a toast that is still up can be answered through Windows.
        public void LinksOnly() { Reply = null; Field = null; Buttons.RemoveAll(b => b.Kind != "protocol"); if (Kind != "protocol") Launch = null; }

        // ---------------------------------------------------------------- the database of Windows, read only; worker thread
        [DllImport("winsqlite3.dll")] static extern int sqlite3_open_v2(byte[] file, out IntPtr db, int flags, IntPtr vfs);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_busy_timeout(IntPtr db, int ms);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int bytes, out IntPtr st, IntPtr tail);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr st);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr st);
        [DllImport("winsqlite3.dll")] static extern long sqlite3_column_int64(IntPtr st, int c);
        [DllImport("winsqlite3.dll")] static extern IntPtr sqlite3_column_blob(IntPtr st, int c);
        [DllImport("winsqlite3.dll")] static extern int sqlite3_column_bytes(IntPtr st, int c);
        public static Dictionary<uint, NoteActs> Load(IEnumerable<uint> ids)
        {
            var l = new Dictionary<uint, NoteActs>(); string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft\\Windows\\Notifications\\wpndatabase.db"); if (!File.Exists(file)) return l;
            IntPtr db, st = IntPtr.Zero; int e = sqlite3_open_v2(Encoding.UTF8.GetBytes(file + "\0"), out db, 1, IntPtr.Zero); // SQLITE_OPEN_READONLY
            try
            {
                if (e == 0) { sqlite3_busy_timeout(db, 300); e = sqlite3_prepare16_v2(db, "select Id, Payload from Notification where Type = 'toast' and Id in (" + string.Join(",", ids) + ")", -1, out st, IntPtr.Zero); }
                if (e != 0) throw new IOException("sqlite " + e);
                while ((e = sqlite3_step(st)) == 100)
                {
                    int n = sqlite3_column_bytes(st, 1); IntPtr p = sqlite3_column_blob(st, 1); if (p == IntPtr.Zero || n < 1 || n > 1 << 20) continue; var b = new byte[n]; Marshal.Copy(p, b, 0, n);
                    try { var a = Parse(b); if (a != null) l[(uint)sqlite3_column_int64(st, 0)] = a; } catch (XmlException) { }
                }
            }
            finally { if (st != IntPtr.Zero) sqlite3_finalize(st); if (db != IntPtr.Zero) sqlite3_close(db); }
            return l;
        }

        // ---------------------------------------------------------------- to the program; worker thread
        [ComImport, Guid("53E31837-6600-4A81-9395-75CFFE746F94"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        internal interface ICallback { void Activate([MarshalAs(UnmanagedType.LPWStr)] string app, [MarshalAs(UnmanagedType.LPWStr)] string args, [In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 3)] Input[] data, uint count); }
        [StructLayout(LayoutKind.Sequential)] internal struct Input { [MarshalAs(UnmanagedType.LPWStr)] public string Key, Value; }
        [StructLayout(LayoutKind.Sequential)] struct Key { public Guid Set; public int Id; }
        [StructLayout(LayoutKind.Sequential)] struct Value { public ushort Type, R1, R2, R3; public IntPtr P, Q; }
        [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IStore { void GetCount(out uint n); void GetAt(uint i, out Key k); void GetValue(ref Key k, out Value v); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] static extern int SHGetPropertyStoreFromParsingName(string name, IntPtr bind, int flags, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out IStore s);
        [DllImport("ole32.dll")] static extern int PropVariantClear(ref Value v);
        [DllImport("ole32.dll")] static extern int CoCreateInstance(ref Guid cls, IntPtr outer, uint where, ref Guid iid, [MarshalAs(UnmanagedType.Interface)] out ICallback o);
        [DllImport("ole32.dll")] static extern int CoAllowSetForegroundWindow([MarshalAs(UnmanagedType.IUnknown)] object o, IntPtr reserved);

        // A program says in the registry or in its shortcut who takes the presses.
        internal static Func<string, Guid> Activator = delegate (string app)
        {
            foreach (var root in new[] { Registry.CurrentUser, Registry.LocalMachine }) using (var k = root.OpenSubKey("Software\\Classes\\AppUserModelId\\" + app)) { Guid g; if (k != null && Guid.TryParse(k.GetValue("CustomActivator") as string, out g)) return g; }
            lock (links)
            {
                Guid g; if (links.TryGetValue(app, out g)) return g; if (scanned != 0 && unchecked(Environment.TickCount - scanned) < 600000) return Guid.Empty; // a new program is found ten minutes later at most
                Scan(); return links.TryGetValue(app, out g) ? g : Guid.Empty;
            }
        };
        static readonly Dictionary<string, Guid> links = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase); static int scanned;
        // The shortcuts of the Start menu: AppUserModel.ID and AppUserModel.ToastActivatorCLSID. The list of programs in Windows does not give the second one.
        static void Scan()
        {
            scanned = Environment.TickCount | 1; links.Clear(); var id = new Key { Set = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Id = 5 }; var cls = id; cls.Id = 26; var iid = typeof(IStore).GUID;
            foreach (var where in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
            {
                string[] files; try { files = Directory.GetFiles(Environment.GetFolderPath(where), "*.lnk", SearchOption.AllDirectories); } catch (Exception e) { NotesSystem.Fail("shortcuts", e); continue; }
                foreach (string f in files)
                {
                    IStore s; if (SHGetPropertyStoreFromParsingName(f, IntPtr.Zero, 0, ref iid, out s) != 0) continue; Value v = new Value(), c = new Value();
                    try { s.GetValue(ref id, out v); s.GetValue(ref cls, out c); if (v.Type == 31 && c.Type == 72 && c.P != IntPtr.Zero) links[Marshal.PtrToStringUni(v.P)] = (Guid)Marshal.PtrToStructure(c.P, typeof(Guid)); } // VT_LPWSTR, VT_CLSID
                    catch (Exception) { } finally { PropVariantClear(ref v); PropVariantClear(ref c); Marshal.ReleaseComObject(s); }
                }
            }
        }
        // False: it did not get there.
        public bool Send(string app, string kind, string args, string reply)
        {
            if (kind == "protocol") { Uri u; if (!Uri.TryCreate(args, UriKind.Absolute, out u) || u.IsFile || u.IsUnc) return false; Native.Open(args, null, null); return true; }
            Guid g = Activator(app), iid = typeof(ICallback).GUID; if (g == Guid.Empty) return false; ICallback o; if (CoCreateInstance(ref g, IntPtr.Zero, 4, ref iid, out o) != 0) return false; // CLSCTX_LOCAL_SERVER
            try
            {
                CoAllowSetForegroundWindow(o, IntPtr.Zero); var d = Values.Select(v => new Input { Key = v.Key, Value = reply != null && v.Key == Field ? reply : v.Value }).ToArray();
                o.Activate(app, args ?? "", d.Length == 0 ? null : d, (uint)d.Length); return true;
            }
            finally { if (Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
        }
    }

    // Programs whose notifications are not shown, neither as a card nor in the list. Windows goes on without knowing of it: to give this
    // up it is enough to forget the program here.
    static class NotesMuted
    {
        static Dictionary<string, string> all; static readonly object gate = new object(); static string File_ { get { return Path.Combine(Log.Dir, "notes-muted.txt"); } }
        static Dictionary<string, string> All
        {
            get
            {
                if (all != null) return all; var l = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try { foreach (string s in (Exchange.Read(File_) ?? "").Split('\n')) { var p = s.Trim().Split(' '); if (p.Length == 2) l[Uri.UnescapeDataString(p[0])] = Uri.UnescapeDataString(p[1]); } } catch (Exception e) { NotesSystem.Fail("muted", e); }
                return all = l;
            }
        }
        public static bool Has(string app) { lock (gate) return app != null && All.ContainsKey(app); }
        // The card knows only the name.
        public static bool Named(string name) { lock (gate) return !string.IsNullOrEmpty(name) && All.Values.Any(v => string.Equals(v, name, StringComparison.CurrentCultureIgnoreCase)); }
        public static List<KeyValuePair<string, string>> List { get { lock (gate) return All.OrderBy(a => a.Value, StringComparer.CurrentCultureIgnoreCase).ToList(); } }
        public static void Set(string app, string name, bool on)
        {
            lock (gate)
            {
                if (on) All[app] = name; else All.Remove(app);
                try { Exchange.Write(File_, string.Join("\n", All.Select(a => Uri.EscapeDataString(a.Key) + " " + Uri.EscapeDataString(a.Value))), true); } catch (Exception e) { NotesSystem.Fail("muted", e); }
            }
        }
        internal static void Forget() { lock (gate) all = null; } // for the tests
    }

    // Our panels never take the focus. For a reply one of them does, and gives it back.
    static class NotesFocus
    {
        static IntPtr holder; static int given;
        // The change of the foreground window that this causes is no reason to close anything.
        public static bool Ours { get { return holder != IntPtr.Zero && Native.GetForegroundWindow() == holder || given != 0 && unchecked(Environment.TickCount - given) < 600; } }
        public static bool Held(IntPtr h) { return holder == h && h != IntPtr.Zero; }
        public static void Take(IntPtr h)
        {
            if (holder != h) { if (holder != IntPtr.Zero) Style(holder, false); holder = h; Style(h, true); } if (Native.GetForegroundWindow() != h) { Shell.Claim(); Native.SetForegroundWindow(h); }
        }
        public static void Give(IntPtr h)
        {
            if (holder != h || h == IntPtr.Zero) return; bool front = Native.GetForegroundWindow() == h; holder = IntPtr.Zero; Style(h, false); IntPtr b = Shell.Foreground; // the last one that is not ours
            if (front && Native.IsWindow(b) && Native.IsWindowVisible(b) && !Native.IsIconic(b) && !Shell.Cloaked(b)) { given = Environment.TickCount | 1; Native.SetForegroundWindow(b); }
        }
        // After a reply in the toast of Windows (host), which had the keyboard: back to the window before it, unless a program has come to the front by itself.
        public static void Back(IntPtr host, IntPtr to)
        {
            int n = 0; var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) }; t.Tick += delegate
            {
                IntPtr f = Native.GetForegroundWindow(); bool nobody = f == IntPtr.Zero || f == host || Native.Class(f) == "ApplicationManager_DesktopShellWindow";
                if (++n > 25 || !nobody && f != to || f == to && n > 4) { t.Stop(); return; } if (nobody && Native.IsWindow(to) && Native.IsWindowVisible(to) && !Native.IsIconic(to) && !Shell.Cloaked(to)) { given = Environment.TickCount | 1; Shell.Claim(); Native.SetForegroundWindow(to); }
            }; t.Start();
        }
        static void Style(IntPtr h, bool on) { long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64(); Native.SetWindowLongPtr(h, Native.GWL_EXSTYLE, new IntPtr(on ? ex & ~Native.WS_EX_NOACTIVATE : ex | Native.WS_EX_NOACTIVATE)); }
    }

    // Enter and Esc while the field of a toast of Windows has the keyboard: there they do nothing. UI thread; only as long as a reply is typed.
    class NoteKeys : IDisposable
    {
        readonly LookNative.HookProc proc; IntPtr hook; int down;
        public NoteKeys(IntPtr host, ReplyBox box)
        {
            var ui = Dispatcher.CurrentDispatcher; proc = delegate (int code, IntPtr w, IntPtr l)
            {
                if (code == 0)
                {
                    int vk = Marshal.ReadInt32(l), msg = w.ToInt32(); bool press = msg == 0x100 || msg == 0x104;
                    if (!press && vk == down) { down = 0; return new IntPtr(1); }
                    if (press && (vk == 13 || vk == 27) && (vk == down || Native.GetForegroundWindow() == host)) { if (vk != down) { down = vk; ui.BeginInvoke(new Action(delegate { if (hook == IntPtr.Zero) return; if (vk == 13) box.Done(); else box.Cancel(); })); } return new IntPtr(1); }
                }
                return LookNative.CallNextHookEx(IntPtr.Zero, code, w, l);
            };
            hook = LookNative.SetWindowsHookEx(13, proc, LookNative.GetModuleHandle(null), 0); if (hook == IntPtr.Zero) Log.Write("notes: no hook, error " + Marshal.GetLastWin32Error());
        }
        public void Dispose() { if (hook != IntPtr.Zero) LookNative.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
    }

    // The field for a reply, in the card and in the list. Enter sends, Esc gives up.
    class ReplyBox : StackPanel
    {
        public Action<string> Send; public Action Cancel, Grab; /* Grab: the keyboard, when another of our fields has it */ internal readonly TextBox Box; readonly MacText hint, bad; readonly MenuBarModule.FlatButton go; bool sending, over; readonly bool mirror; /* it is typed elsewhere, here it is only shown */ readonly Border caret; readonly Canvas marks; DispatcherTimer blink; int at, length;
        public ReplyBox(string about, string name, bool mirror = false)
        {
            this.mirror = mirror;
            Box = new TextBox { Background = Brushes.Transparent, BorderThickness = new Thickness(0), Foreground = Theme.Text, CaretBrush = Theme.Accent, SelectionBrush = Theme.Accent, FontFamily = Theme.Font, FontSize = 13, TextWrapping = TextWrapping.Wrap, MaxHeight = 70, MaxLength = 4000, ContextMenu = null, Padding = new Thickness(0), FocusVisualStyle = null, VerticalContentAlignment = VerticalAlignment.Center, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Margin = new Thickness(9, 6, 34, 6) };
            AutomationProperties.SetName(Box, "Ответ: " + name); hint = MenuBarModule.Label(about.Length > 0 ? about : "Ответ", 13); hint.Foreground = Theme.SubText; hint.IsHitTestVisible = false; hint.TextTrimming = TextTrimming.CharacterEllipsis; hint.Margin = new Thickness(12, 0, 34, 0);
            var g = MenuBarModule.Glyph("\uE74A", 11); g.HorizontalAlignment = HorizontalAlignment.Center; g.Foreground = Theme.OnAccent; go = new MenuBarModule.FlatButton(g, new Thickness(0), 11) { Width = 22, Height = 22, NormalBrush = Theme.Accent, HoverBrush = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 4, 4), IsEnabled = false }; AutomationProperties.SetName(go, "Отправить"); go.Click += delegate { Done(); };
            bad = MenuBarModule.Label("", Theme.CaptionSize); bad.Foreground = Theme.ErrorText; bad.TextWrapping = TextWrapping.Wrap; bad.Margin = new Thickness(4, 4, 4, 0); bad.Visibility = Visibility.Collapsed;
            Children.Add(new Border { MinHeight = 30, CornerRadius = new CornerRadius(15), Background = Theme.Hover, BorderBrush = Theme.CardStroke, BorderThickness = new Thickness(1), Child = new Grid { Children = { hint, Box, go } } }); Children.Add(bad);
            if (mirror)
            {
                Box.Focusable = false; Box.IsReadOnly = true; Box.Cursor = Cursors.IBeam; caret = new Border { Width = 1.5, Background = Theme.Accent, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
                marks = new Canvas { IsHitTestVisible = false, Opacity = 0.4 }; ((Grid)Box.Parent).Children.Insert(0, marks); ((Grid)Box.Parent).Children.Add(caret); blink = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(530) }; blink.Tick += delegate { caret.Opacity = 1 - caret.Opacity; }; Unloaded += delegate { blink.Stop(); }; Box.SizeChanged += delegate { Caret(); }; Box.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(delegate { Caret(); }));
            }
            Box.PreviewMouseDown += delegate (object s, MouseButtonEventArgs e) { if (mirror) e.Handled = true; if (over) Copy(); else if (Grab != null) Grab(); }; bad.FontWeight = FontWeights.Medium;
            Box.TextChanged += delegate { hint.Visibility = Box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed; go.IsEnabled = !sending && Box.Text.Trim().Length > 0; };
            Box.PreviewKeyDown += delegate (object s, KeyEventArgs e) { if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; Done(); } else if (e.Key == System.Windows.Input.Key.Escape) { e.Handled = true; Cancel(); } };
        }
        public string Text { get { return Box.Text; } } public bool Sending { get { return sending; } }
        internal void Done() { string t = Box.Text.Trim(); if (sending || over || t.Length == 0 && !mirror) return; Busy(true); Send(t); }
        // What the field of Windows says now.
        public void Mirror(ToastReader.Typed s)
        {
            if (over) return; if (Box.Text != s.Text) Box.Text = s.Text; int all = Box.Text.Length; at = Math.Min(s.At, all); length = s.Keys ? Math.Min(s.Length, all - at) : 0; bool on = s.Keys && s.Length == 0;
            caret.Visibility = on ? Visibility.Visible : Visibility.Collapsed; caret.Opacity = 1; blink.Stop(); if (on) blink.Start(); Box.UpdateLayout(); int line = Box.GetLineIndexFromCharacterIndex(at); if (line >= 0) Box.ScrollToLine(line); Caret();
        }
        void Caret()
        {
            marks.Children.Clear(); int end = at + length; if (end > Box.Text.Length) return; // the text has just changed, it is asked again
            for (int i = at; i < end;)
            {
                int line = Box.GetLineIndexFromCharacterIndex(i), last = line < 0 ? -1 : Math.Min(end, Box.GetCharacterIndexFromLineIndex(line) + Box.GetLineLength(line)); if (last <= i) break;
                Rect a = Box.GetRectFromCharacterIndex(i), b = Box.GetRectFromCharacterIndex(last - 1, true); i = last; if (a.IsEmpty || b.IsEmpty || a.Top < -1 || a.Bottom > Box.ActualHeight + 1) continue;
                var m = new Border { Width = Math.Max(0, b.Right - a.Left), Height = a.Height, Background = Theme.Accent }; Canvas.SetLeft(m, Box.Margin.Left + a.Left); Canvas.SetTop(m, Box.Margin.Top + a.Top); marks.Children.Add(m);
            }
            if (caret.Visibility != Visibility.Visible) return; var r = Box.GetRectFromCharacterIndex(at); if (r.IsEmpty) return; caret.Height = r.Height; caret.Margin = new Thickness(Box.Margin.Left + r.Left, Box.Margin.Top + r.Top, 0, 0);
        }
        // Windows has put its toast away before the reply was sent. The text is still here.
        public void Over()
        {
            if (over) return; over = true; Busy(false); go.IsEnabled = false; caret.Visibility = Visibility.Collapsed; marks.Children.Clear(); length = 0; blink.Stop(); Box.Cursor = Cursors.Hand; bad.Visibility = Visibility.Visible;
            bad.Text = Box.Text.Trim().Length > 0 ? "Windows закрыла уведомление. Нажмите на текст, чтобы скопировать его." : "Windows закрыла уведомление. Ответьте в самой программе.";
        }
        void Copy() { if (Box.Text.Trim().Length == 0) return; try { Clipboard.SetText(Box.Text); bad.Text = "Текст скопирован."; } catch (Exception e) { NotesSystem.Fail("copy", e); } }
        internal void Busy(bool on) { sending = on; Box.IsReadOnly = on || mirror; Box.Opacity = on ? Theme.DisabledOpacity : 1; go.IsEnabled = !on && Box.Text.Trim().Length > 0; if (on) bad.Visibility = Visibility.Collapsed; }
        // What was typed stays.
        public void Failed(string why) { Busy(false); bad.Text = why; bad.Visibility = Visibility.Visible; }
        public void Begin() { Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate { Box.Focus(); Keyboard.Focus(Box); })); }

        internal static int Patience = 5000;
        // As in NotesSystem.Read, a reused number with a different creation time is another message.
        internal static readonly Dictionary<Tuple<uint, DateTime>, string> Drafts = new Dictionary<Tuple<uint, DateTime>, string>();
        internal static void Tidy(NotesAnswer answer)
        {
            if (!answer.Allowed || Drafts.Count == 0) return;
            foreach (var key in Drafts.Keys.Where(k => !answer.List.Any(n => n.Id == k.Item1 && n.Time == k.Item2)).ToList()) Drafts.Remove(key);
        }
        static readonly HashSet<uint> under = new HashSet<uint>(); public static bool Under(Note n) { return under.Contains(n.Id); } // on its way: not a second time
        internal static event Action<uint> DeliveryChanged;
        // On the UI thread. here: the field is still there. As long as the program does not answer, nothing can be sent again.
        public async void Deliver(Note n, string text, Func<bool> here, Action sent)
        {
            if (!under.Add(n.Id)) { Busy(false); return; }
            Drafts.Remove(n.Record); DeliveryChanged?.Invoke(n.Id);
            var sys = NotesModule.Source; var t = Task.Run(delegate { try { return sys.Act(n, n.Acts.Reply, text); } catch (Exception e) { NotesSystem.Fail("reply", e); return false; } });
            if (await Task.WhenAny(t, Task.Delay(Patience)) != t && here()) { bad.Text = "Программа пока не отвечает, жду."; bad.Visibility = Visibility.Visible; }
            bool ok = await t; under.Remove(n.Id);
            if (ok) { if (here()) sent(); else Away(sys, n); } else if (here()) Failed("Не отправилось. Откройте программу и ответьте в ней."); else { Drafts[n.Record] = text; Lost(n); }
            if (!ok) DeliveryChanged?.Invoke(n.Id); // a reopened list can still show "sending" even though Windows has the very same records
        }
        public static void Away(NotesSystem sys, Note n) { Task.Run(delegate { try { sys.Remove(new List<uint> { n.Id }); } catch (Exception e) { NotesSystem.Fail("remove", e); } }); }
        // The field has gone meanwhile, but the text must not get lost without a word.
        static BannerWindow card;
        internal static void CloseCard() { var c = card; card = null; if (c != null) c.Dispose(); }
        internal static Action<Note> Lost = delegate (Note n)
        {
            if (!NotesModule.Running) return;
            try { if (card != null && card.Light != Theme.Light) CloseCard(); if (card == null) card = new BannerWindow(null); card.Show(new Toast { Key = "", View = "", Sender = "MacShell", Title = "Ответ не отправлен", Body = "Текст сохранён: нажмите «Ответить…» в центре уведомлений.", Stay = 9000, Click = delegate { NotesModule.Toggle(); } }); } catch (Exception e) { NotesSystem.Fail("reply lost", e); }
        };
    }
}
