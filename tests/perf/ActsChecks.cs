#if CURRENT
// The buttons of notifications, a reply and silence for a program. Nothing real is pressed or read: the notifications and the program are made here.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace MacShell
{
    static partial class Perf
    {
        const string ChatToast = "<toast launch='chat=1&amp;x=2'><visual><binding template='ToastGeneric'><text>a</text></binding></visual><actions><input id='reply' type='text' placeHolderContent='Ваш ответ'/><input id='when' type='selection' defaultInput='15'><selection id='5' content='5'/><selection id='15' content='15'/></input><action content='Отправить' arguments='send' hint-inputId='reply' activationType='background'/><action content='Прочитано' arguments='read' activationType='background'/><action content='Сайт' arguments='https://example.com/' activationType='protocol'/><action content='Без звука' arguments='mute' placement='contextMenu'/><action content='' arguments='dismiss' activationType='system'/></actions></toast>";
        static NoteActs Acts(string xml) { return NoteActs.Parse(Encoding.UTF8.GetBytes(xml)); }
        static void ActsChecks()
        {
            var a = Acts(ChatToast); Check(a.Launch == "chat=1&x=2" && a.Field == "reply" && a.Hint == "Ваш ответ" && a.Reply.Args == "send" && a.Values["when"] == "15" && a.Values["reply"] == "", "reply of a chat");
            Check(string.Join(",", a.Buttons.Select(b => b.Text + (b.More ? "+" : ""))) == "Прочитано,Сайт,Без звука+", "buttons: " + string.Join(",", a.Buttons.Select(b => b.Text)));
            a = Acts("<toast><visual/><actions><input id='a' type='text'/><input id='b' type='text'/><action content='X' arguments='x' hint-inputId='a'/><action content='Y' arguments='y'/></actions></toast>"); Check(a.Reply == null && a.Launch == null && a.Buttons.Count == 1 && a.Buttons[0].Text == "Y", "two fields");
            a = Acts("<toast launch=''><visual/><actions><input id='a' type='text'/><action content='Go' arguments='x'/></actions></toast>"); Check(a.Reply != null && a.Reply.Text == "Go" && a.Buttons.Count == 0 && a.Launch == "", "a field without a button of its own");
            a = Acts("<toast><visual/><actions><input id='a' type='text'/><action content='Like' arguments='l'/><action content='Send' arguments='s'/></actions></toast>"); Check(a.Reply == null && a.Buttons.Count == 2, "nobody knows which one sends");
            a = Acts("<toast><actions><input id='reply' type='text'/><input id='delay' type='selection'/><action content='Later' arguments='delay' hint-inputId='delay'/></actions></toast>");
            Check(a.Reply == null && a.Buttons.Single().Input == "delay", "a selection button was used to send a reply");
            a = Acts(ChatToast); a.LinksOnly(); Check(a.Reply == null && a.Launch == null && a.Buttons.Count == 1 && a.Buttons[0].Text == "Сайт", "a program that takes no presses"); a = Acts("<toast launch=''><visual/><actions><input id='a' type='text'/><action content='Go' arguments='x'/></actions></toast>");
            Check(NoteActs.Activator("MacShell.Nobody") == Guid.Empty, "somebody for nobody"); Console.WriteLine("  shortcuts that say who takes the presses: " + ((System.Collections.IDictionary)typeof(NoteActs).GetField("links", Hidden).GetValue(null)).Count);
            Check(Acts("<toast><visual/></toast>").Buttons.Count == 0 && Acts("<tile/>") == null, "plain"); bool bad = false; try { Acts("<!DOCTYPE t [<!ENTITY e 'x'>]><toast>&e;</toast>"); } catch (System.Xml.XmlException) { bad = true; } Check(bad, "a DTD is read");
            Check(!a.Send("x", "protocol", "file:///c:/windows/notepad.exe", null) && !a.Send("x", "protocol", "notepad.exe", null) && !a.Send("x", "protocol", "\\\\server\\x", null), "a file as a link");
            string f = Path.Combine(Log.Dir, "notes-muted.txt"); File.Delete(f); File.Delete(f + ".bak"); NotesMuted.Forget();
            try
            {
                Check(!NotesMuted.Has("a b\\c.exe") && !NotesMuted.Named("") && !NotesMuted.Has(null), "nobody at first"); NotesMuted.Set("a b\\c.exe", "Моя программа", true); NotesMuted.Set("Two", "Two", true); NotesMuted.Forget(); Check(NotesMuted.Has("A B\\c.exe") && NotesMuted.Named("моя программа") && NotesMuted.List.Count == 2, "kept"); NotesMuted.Set("a b\\c.exe", "", false); NotesMuted.Forget(); Check(!NotesMuted.Named("Моя программа") && NotesMuted.Has("two"), "back");
                var t = new Toast { Sender = "Chat", Title = "Имя", Body = "Привет,\nкак дела", Attribution = "через Chat" }; var l = new List<Note> { new Note { Id = 1, Name = "chat", Title = "Имя", Body = "Привет, как  дела", Time = DateTime.Now.AddMinutes(-1) }, new Note { Id = 2, Name = "Chat", Title = "Имя", Body = "Привет, как дела", Time = DateTime.Now }, new Note { Id = 3, Name = "Chat", Title = "Имя", Body = "Другое", Time = DateTime.Now.AddMinutes(1) }, new Note { Id = 4, Name = "Other", Title = "Имя", Body = "Привет, как дела", Time = DateTime.Now.AddMinutes(1) } };
                Check(BannerWindow.Find(new Toast { Sender = "Chat", Title = "Имя", Body = "Другое" }, new List<Note> { l[2], new Note { Id = 5, Name = "Chat", Title = "Имя", Body = "Другое", Time = DateTime.Now } }) == null && BannerWindow.Find(new Toast { Sender = "Chat", Title = "Имя", Body = "Текст" }, new List<Note> { new Note { Id = 6, Name = "Chat", Title = "Имя", Body = "", Time = DateTime.Now } }) == null, "two alike, or one without its text");
                Check(BannerWindow.Find(t, l).Id == 2 && BannerWindow.Find(new Toast { Sender = "Chat", Title = "Кто", Body = "Привет" }, l) == null, "which one it is");
                Check(BannerWindow.Find(new Toast { Sender = "Chat", Title = "Имя", Body = "Другое" }, l) == null, "an old banner answered a later message");
                ReplyBox.Drafts[l[1].Record] = "draft"; var snapshot = new NotesAnswer(); ReplyBox.Tidy(snapshot);
                Check(ReplyBox.Drafts.ContainsKey(l[1].Record), "no access lost a draft"); snapshot.Allowed = true; snapshot.List.Add(l[1].Copy()); ReplyBox.Tidy(snapshot);
                Check(ReplyBox.Drafts.ContainsKey(l[1].Record), "a fresh copy lost the draft"); snapshot.List[0].Time = l[1].Time.AddSeconds(1); ReplyBox.Tidy(snapshot);
                Check(ReplyBox.Drafts.Count == 0, "a different message inherited a draft");
                var next = new Toast { Sender = "Chat", Title = "Анна", Body = "Давайте завтра", Reply = true };
                var pending = new List<Note> { new Note { Id = 10, Name = "Chat", Title = "Анна", Body = "Да", Time = DateTime.Now.AddSeconds(-5), Acts = Acts(ChatToast) } };
                Check(BannerWindow.Find(next, pending) == null, "a prefix directs the reply to another chat");
                pending.Add(new Note { Id = 11, Name = "Chat", Title = "Анна", Body = next.Body, Time = DateTime.Now, Acts = Acts(ChatToast) });
                Check(BannerWindow.Find(next, pending) == pending[1], "the complete message arrived later");
                next.Body = "Да\nчерез Chat"; Check(BannerWindow.Find(next, pending) == null, "a line in the message was mistaken for a source");
            }
            finally { File.Delete(f); File.Delete(f + ".bak"); NotesMuted.Forget(); }
            There("acts-there");
        }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)] class TestProgram : NoteActs.ICallback { public void Activate(string app, string args, NoteActs.Input[] data, uint count) { Console.WriteLine(app + "|" + args + "|" + count + "|" + string.Join(";", (data ?? new NoteActs.Input[0]).OrderBy(d => d.Key).Select(d => d.Key + "=" + d.Value))); if (args == "fail") throw new InvalidOperationException(); } }
        [ComImport, Guid("00000001-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IFactory { [PreserveSig] int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr o); [PreserveSig] int LockServer(bool on); }
        [ComVisible(true), ClassInterface(ClassInterfaceType.None)] class TestFactory : IFactory { public int CreateInstance(IntPtr outer, ref Guid iid, out IntPtr o) { IntPtr u = Marshal.GetIUnknownForObject(new TestProgram()); int r = Marshal.QueryInterface(u, ref iid, out o); Marshal.Release(u); return r; } public int LockServer(bool on) { return 0; } }
        [DllImport("ole32.dll")] static extern int CoRegisterClassObject(ref Guid cls, [MarshalAs(UnmanagedType.IUnknown)] object o, uint where, uint flags, out uint cookie);
        [DllImport("ole32.dll")] static extern int CoRevokeClassObject(uint cookie);

        static readonly Guid TestClass = new Guid("6A1B7A55-6B5C-4C0E-9B0B-5D2C5E7B1F01");
        static void ActsProgram() { var g = TestClass; uint cookie; Console.WriteLine("registered " + CoRegisterClassObject(ref g, new TestFactory(), 4, 1, out cookie)); var ui = Dispatcher.CurrentDispatcher; new System.Threading.Thread(delegate () { Console.In.ReadToEnd(); ui.InvokeShutdown(); }) { IsBackground = true }.Start(); Dispatcher.Run(); CoRevokeClassObject(cookie); }

        class ActNotes : SomeNotes
        {
            public readonly List<string> Did = new List<string>(); public bool Works = true; public int Slow; public volatile bool Denied;
            public readonly System.Threading.ManualResetEventSlim Allow = new System.Threading.ManualResetEventSlim(true);
            public override NotesAnswer Read(List<Note> known) { return Denied ? new NotesAnswer() : base.Read(known); }
            public override bool Act(Note n, NoteButton b, string reply) { Allow.Wait(5000); System.Threading.Thread.Sleep(Slow); lock (Did) Did.Add(n.Id + ":" + (b == null ? "open" : b.Args) + (reply == null ? "" : "=" + reply)); return Works; }
            public override void Remove(List<uint> ids) { lock (All) All.RemoveAll(n => ids.Contains(n.Id)); lock (Did) Did.Add("removed " + string.Join(",", ids)); }
            public override void Open(string app) { lock (Did) Did.Add("program " + app); }
            public override System.Windows.Media.Imaging.BitmapSource Icon(string app, int px) { return null; }
            public string Take() { lock (Did) { string s = string.Join(" ", Did); Did.Clear(); return s; } }
        }
        static void ActsThere()
        {
            pictures = true; System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext()); var real = NotesModule.Source; var find = NoteActs.Activator; string file = Path.Combine(Log.Dir, "notes-muted.txt");
            // To another program and back through COM, as Windows does it.
            var other = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "acts-program") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 }); Func<string> got = () => other.StandardOutput.ReadLine(); string first = got(); if (first.StartsWith("MacShell")) first = got(); Check(first == "registered 0", "no test program: " + first); NoteActs.Activator = app => app == "Test.App" ? TestClass : Guid.Empty;
            Func<Func<bool>, bool> away = run => { var t = Task.Run(delegate { try { return run(); } catch (Exception) { return false; } }); var w = Stopwatch.StartNew(); while (!t.IsCompleted && w.ElapsedMilliseconds < 5000) ToastPump(10); Check(t.IsCompleted, "the program does not answer"); return t.Result; };
            var chat = Acts(ChatToast); string said; Check(away(() => chat.Send("Test.App", "background", "send", "Hello \"all\"")) && (said = got()) == "Test.App|send|2|reply=Hello \"all\";when=15", "reply through COM"); Check(away(() => Acts("<toast launch='x'/>").Send("Test.App", "", "x", null)) && (said = got()) == "Test.App|x|0|", "press through COM"); Check(!away(() => chat.Send("Test.App", "", "fail", null)) && !away(() => chat.Send("Nobody", "", "x", null)), "a failure is not seen"); other.StandardInput.Close(); Check(other.WaitForExit(3000), "it does not end"); Check(!away(() => chat.Send("Test.App", "", "x", null)), "after the program has ended");
            Console.WriteLine("  presses and replies reach a program");

            var s = new ActNotes(); NotesModule.Source = s; var primary = MonitorInfo.All().First(m => m.Primary); NotesWindow.Test = primary;
            Action fill = () => { lock (s.All) { s.All.Clear(); s.All.Add(new Note { Id = 1, App = "Test.App", Name = "Чат", Title = "Анна", Body = "Идём обедать?", Time = DateTime.Now, Acts = Acts(ChatToast) }); s.All.Add(new Note { Id = 2, App = "Test.Mail", Name = "Почта", Title = "Письмо", Body = "Текст письма, который занимает больше одной строки в этом списке", Time = DateTime.Now.AddMinutes(-5), Acts = Acts("<toast launch='mail=2'><visual/><actions><action content='В архив' arguments='archive' activationType='background'/><action content='Открыть' arguments='open'/></actions></toast>") }); s.All.Add(new Note { Id = 3, App = "Test.Old", Name = "Старая", Title = "Готово", Body = "", Time = DateTime.Now.AddMinutes(-9) }); } };
            Action<string, Func<bool>> wait = (what, ok) => { var w = Stopwatch.StartNew(); while (!ok()) { if (w.ElapsedMilliseconds > 4000) throw new Exception(what + ": " + s.Take()); ToastPump(20); } }; Func<object, string, MenuBarModule.FlatButton> named = (o, n) => Children<MenuBarModule.FlatButton>((DependencyObject)o).FirstOrDefault(b => AutomationProperties.GetName(b) == n); Action<ButtonBase> click = b => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            try
            {
                File.Delete(file); NotesMuted.Forget();
                foreach (string palette in new[] { "dark", "light" })
                {
                    Theme.Set(palette); fill(); s.Take(); s.Works = true; s.Slow = 0; var w = new NotesWindow(delegate { }); Action open = () => { if (!w.IsOpen) w.Open(primary); wait("the panel", () => w.Settled); }; Func<ReplyBox> box = () => (ReplyBox)Get(w, "writing");
                    try
                    {
                        open(); Snapshot(w.Face, "acts-" + palette, 1); Check(named(w.List, "Отправить") == null && named(w.List, "Без звука") == null, "what belongs to the field or the menu is a button"); click(named(w.List, "Прочитано")); wait("a button in the background", () => s.Did.Count == 2 && w.Settled); Check(s.Take() == "1:read removed 1" && w.List.Children.Count == 2, "first the press, then away");
                        fill(); ((System.Collections.IDictionary)Get(w, "gone")).Clear(); w.Refresh(); wait("again", () => w.List.Children.Count == 3); click(named(w.List, "Ответить…")); ToastPump(150); Check(box() != null && NotesFocus.Held(w.Handle), "no field"); box().Box.Text = "Да, иду"; ToastPump(50); Snapshot(w.Face, "acts-reply-" + palette, 1); lock (s.All) s.All.RemoveAt(2); w.Refresh(); ToastPump(400); Check(box() != null && box().Text == "Да, иду", "a new list takes the text away");
                        s.Works = false; click(named(box(), "Отправить")); wait("a failure", () => named(box(), "Отправить").IsEnabled); Check(box().Text == "Да, иду" && s.Take() == "1:send=Да, иду", "the text is lost"); ToastPump(100); Snapshot(w.Face, "acts-failed-" + palette, 1); s.Works = true; click(named(box(), "Отправить")); wait("sent", () => s.Did.Count == 2 && w.Settled); Check(s.Take() == "1:send=Да, иду removed 1" && box() == null && !NotesFocus.Held(w.Handle), "after the reply");
                        fill(); ((System.Collections.IDictionary)Get(w, "gone")).Clear(); w.Refresh(); wait("again", () => w.List.Children.Count == 3); click(named(w.List, "Ответить…")); ToastPump(50); typeof(NotesWindow).GetMethod("Escape", Fields).Invoke(w, null); Check(box() == null && w.IsOpen && named(w.List, "Ответить…") != null, "Esc ends the reply only");
                        int patience = ReplyBox.Patience; ReplyBox.Patience = 200; s.Slow = 600; click(named(w.List, "Ответить…")); box().Box.Text = "x"; click(named(box(), "Отправить")); ToastPump(350); Check(!named(box(), "Отправить").IsEnabled && Children<MacText>(box()).Any(t => t.Text.StartsWith("Программа пока")), "a second time while the program is slow"); wait("a slow program", () => box() == null && w.Settled); ReplyBox.Patience = patience; s.Slow = 0; Check(s.Take() == "1:send=x removed 1", "slow, but once");
                        // The panel closes: what was typed stays, and a failure is told.
                        fill(); ((System.Collections.IDictionary)Get(w, "gone")).Clear(); w.Refresh(); wait("again", () => w.List.Children.Count == 3); click(named(w.List, "Ответить…")); box().Box.Text = "Потом"; w.Close(); ToastPump(500); open(); click(named(w.List, "Ответить…")); Check(box().Text == "Потом", "the draft is lost");
                        var lost = ReplyBox.Lost; Note which = null; ReplyBox.Lost = n => which = n; s.Works = false; s.Allow.Reset();
                        try
                        {
                            click(named(box(), "Отправить")); w.Close(); ToastPump(350); open();
                            Check(named(w.List, "Отправляется…") != null, "it can be sent twice"); s.Allow.Set();
                            wait("a failure after closing", () => which != null);
                            Check(which.Id == 1 && ReplyBox.Drafts[which.Record] == "Потом", "a failure without the text");
                            var retry = named(w.List, "Ответить…"); Check(retry != null && retry.IsEnabled && named(w.List, "Отправляется…") == null, "retry stays disabled after a failure");
                            click(retry); Check(box().Text == "Потом", "the restored answer is empty"); box().Cancel();
                        }
                        finally { s.Allow.Set(); ReplyBox.Lost = lost; s.Works = true; }
                        s.Take(); w.Close(); ToastPump(400); open();
                        click(named(w.List, "Открыть")); wait("a button that opens", () => !w.IsOpen && s.Did.Count == 2); Check(s.Take() == "2:open removed 2", "a button that opens"); open(); click(named(w.List, "Чат, открыть программу")); wait("the notification itself", () => s.Did.Count == 2); Check(s.Take() == "1:open removed 1", "the notification itself"); fill(); ((System.Collections.IDictionary)Get(w, "gone")).Clear(); open(); s.Works = false; click(named(w.List, "Почта, открыть программу")); wait("it does not get there", () => s.Did.Count == 3); string did = s.Take(); Check(did.Contains("2:open") && did.Contains("program Test.Mail"), "then the program: " + did); s.Works = true;
                        fill(); ((System.Collections.IDictionary)Get(w, "gone")).Clear(); open(); click(named(w.List, "Старая, открыть программу")); wait("one without buttons", () => s.Did.Count == 2); Check(s.Take().Contains("program Test.Old"), "one without buttons");
                        fill(); ((System.Collections.IDictionary)Get(w, "gone")).Clear(); open(); click(named(w.List, "Чат: ещё")); var menu = (DockMenu)Get(w, "menu"); Check(menu != null, "no menu"); var rows = Children<MacText>((DependencyObject)((Window)Get(menu, "w")).Content).Select(t => t.Text).Where(t => t.Length > 0).ToList(); Check(rows.SequenceEqual(new[] { "Чат", "Без звука", "Открыть программу", "Не показывать уведомления этой программы", "Уведомления в параметрах Windows…", "Убрать" }), "menu: " + string.Join(",", rows)); Snapshot((FrameworkElement)((Window)Get(menu, "w")).Content, "acts-menu-" + palette, 1);
                        for (int i = 0; i < 3; i++) menu.Move(1); menu.Run(); ToastPump(200); Check(NotesMuted.Has("Test.App") && w.List.Children.Count == 2 && Get(w, "menu") == null, "silence"); Snapshot(w.Face, "acts-muted-" + palette, 1); w.Refresh(); ToastPump(300); Check(w.List.Children.Count == 2, "it comes back by itself"); click(named(Get(w, "muted"), "Снова показывать уведомления: Чат")); wait("the way back", () => w.List.Children.Count == 3); Check(!NotesMuted.Has("Test.App") && ((Panel)Get(w, "muted")).Children.Count == 0, "the way back");
                        var seen = new HashSet<uint>(); w.Presented = l => seen.UnionWith(l.Select(n => n.Id));
                        var incoming = new Toast { Sender = "Почта", Title = "Новости", Body = "Завтра" };
                        click(named(w.List, "Ответить…")); box().Box.Text = "Черновик";
                        lock (s.All) s.All.Add(new Note { Id = 4, App = "Test.Mail", Name = incoming.Sender, Title = incoming.Title, Body = incoming.Body, Time = DateTime.Now });
                        w.Refresh(); wait("new mail in the background", () => ((NotesAnswer)Get(w, "answer")).List.Count == 4);
                        Check(!seen.Contains(4) && !w.Listed(incoming), "the editor hid an unseen notification");
                        click(named(w.List, "Старая: убрать")); wait("the neighbouring card", () => w.Settled && named(w.List, "Почта: убрать все") != null);
                        Check(seen.Contains(4) && w.Listed(incoming), "a message in the refreshed list remains unread");
                        click(named(w.List, "Ответить…")); Check(box().Text == "Черновик", "removing another card lost the draft"); box().Box.Text = "Ещё текст";
                        click(named(w.List, "Почта: убрать все")); wait("the neighbouring group", () => w.Settled && w.List.Children.Count == 1);
                        click(named(w.List, "Ответить…")); Check(box().Text == "Ещё текст", "removing another group lost the draft"); box().Cancel();
                        s.Denied = true; w.Refresh(); wait("the calendar without access", () => w.Settled && w.List.Children.Count == 0);
                        Check(!w.Listed(new Toast { Sender = "Чат", Title = "Анна", Body = "Идём обедать?" }), "a calendar without access suppressed a card"); s.Denied = false;
                    }
                    finally { w.Dispose(); }
                }
                Console.WriteLine("  the list: buttons, reply, silence"); CardReply(s, fill, wait, named, click);
            }
            finally { File.Delete(file); File.Delete(file + ".bak"); NotesMuted.Forget(); NotesModule.Source = real; NoteActs.Activator = find; NotesWindow.Test = null; }
        }
        // A program that takes no presses: the text is in the field of the stand-in, our card shows it.
        static void Typed(Func<string, string> ask, Action<string, Func<bool>> wait, Func<object, string, MenuBarModule.FlatButton> named, Action<ButtonBase> click, Func<string, BannerWindow> card, Func<BannerWindow, FrameworkElement> face, Func<int> natives, BannerStack stack)
        {
            int was = natives(); ask("put typed Chat"); wait("a card", () => card("Chat") != null); ToastPump(500); var c = card("Chat"); click(named(face(c), "Ответить…")); ToastPump(200); var b = (ReplyBox)Get(c, "writing"); Check(b != null && natives() == was && !NotesFocus.Held(c.Handle), "no field for a toast of Windows");
            ask("text Привет 3"); wait("what was typed there", () => b.Text == "Привет" && (int)Get(b, "at") == 3 && named(b, "Отправить").IsEnabled); b.Mirror(new ToastReader.Typed { Text = "Привет", At = 3, Keys = true }); ToastPump(30); Snapshot(face(c), "acts-typed", 2); b.Mirror(new ToastReader.Typed { Text = "Скоро буду, подождите меня у входа, там где в прошлый раз", At = 57, Keys = true }); ToastPump(60); Snapshot(face(c), "acts-typed-long", 2); b.Mirror(new ToastReader.Typed { Text = "Привет", At = 1, Length = 3, Keys = true }); ToastPump(60); Snapshot(face(c), "acts-typed-mark", 2); b.Mirror(new ToastReader.Typed { Text = "Скоро буду, подождите меня у входа, там где в прошлый раз", At = 20, Length = 35, Keys = true }); ToastPump(60); Snapshot(face(c), "acts-typed-marks", 2);
            ToastPump(4500); Check(ask("caret").EndsWith(" Привет") && card("Chat") == c, "the text there has changed"); click(named(b, "Отправить")); wait("sent through it", () => ask("got") == "Привет" && card("Chat") == null); Check(natives() == was && Get(c, "keys") == null, "after a reply through Windows");
            ToastPump(5600); ask("text x 0"); ask("put typed Late"); wait("a card", () => card("Late") != null); ToastPump(500); c = card("Late"); click(named(face(c), "Ответить…")); ToastPump(200); b = (ReplyBox)Get(c, "writing"); ask("text Опоздал 7"); wait("typed", () => b.Text == "Опоздал"); ask("take typed"); wait("Windows closes it", () => (bool)Get(b, "over")); ToastPump(100); Snapshot(face(c), "acts-typed-over", 2); Check(card("Late") == c && b.Text == "Опоздал" && !named(b, "Отправить").IsEnabled, "the text is lost with the toast"); b.Cancel(); wait("closed", () => card("Late") == null);
            ToastPump(5600); ask("put typed Esc"); wait("a card", () => card("Esc") != null); ToastPump(500); c = card("Esc"); click(named(face(c), "Ответить…")); ToastPump(200); b = (ReplyBox)Get(c, "writing"); b.Cancel(); wait("Esc puts it away", () => card("Esc") == null && ask("dismissed typed") == "1"); ask("take all");
            ToastPump(500); ask("put typed Old"); wait("a reused view", () => card("Old") != null); ToastPump(500); c = card("Old"); click(named(face(c), "Ответить…"));
            b = (ReplyBox)Get(c, "writing"); ask("text Черновик 8"); wait("a draft in Windows", () => b.Text == "Черновик");
            string oldKey = c.Answering; ask("put typed Replacement"); wait("the view has changed owner", () => card("Replacement") != null && (bool)Get(b, "over"));
            Check(!named(b, "Отправить").IsEnabled && b.Text == "Черновик" && Get(c, "keys") == null, "a reply followed the reused view");
            var reader = (ToastReader)Get(c, "reader"); var other = card("Replacement"); ToastPump(400); click(named(face(other), "Ответить…"));
            var second = (ReplyBox)Get(other, "writing"); ask("text Другой 6"); wait("typing in the new field", () => second.Text == "Другой");
            var sent = new TaskCompletionSource<bool>(); reader.Send(oldKey, ok => sent.SetResult(ok)); wait("stale send", () => sent.Task.IsCompleted);
            Check(!sent.Task.Result && ask("got") == "Привет", "an old button sent the new answer");
            b.Cancel(); second.Cancel(); ask("take all"); Console.WriteLine("  the card: a reply through the toast of Windows");
        }
        // The stand-in for the window of Windows shows a toast with a field; the reply is typed in our card.
        static void CardReply(ActNotes s, Action fill, Action<string, Func<bool>> wait, Func<object, string, MenuBarModule.FlatButton> named, Action<ButtonBase> click)
        {
            var host = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "toasts-host") { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true }); Func<string, string> ask = l => { host.StandardInput.WriteLine(l); return host.StandardOutput.ReadLine(); }; host.StandardOutput.ReadLine();
            var about = ask("window").Split('|'); NotesToasts.TestClass = about[0]; NotesToasts.TestTitle = "MacShell toast test"; var ui = Dispatcher.CurrentDispatcher; BannerStack stack = null; int natives = 0; NotesToasts toasts = null; toasts = new NotesToasts(l => ui.BeginInvoke(new Action(delegate { stack.Show(l); })), () => ui.BeginInvoke(new Action(delegate { stack.Gone(); })), () => ui.BeginInvoke(new Action(delegate { natives++; stack.Out(); }))); stack = new BannerStack(toasts);
            var cards = (List<BannerWindow>)Get(stack, "cards"); Func<string, BannerWindow> card = n => cards.FirstOrDefault(c => c.IsOpen && !(bool)Get(c, "hidden") && Get(c, "now") != null && ((Toast)Get(c, "now")).Title == n); Func<BannerWindow, FrameworkElement> face = c => (FrameworkElement)((Window)Get(c, "win")).Content;
            Action<int, string> list = (id, title) => { lock (s.All) s.All.Add(new Note { Id = (uint)id, App = "Test.App", Name = "Test", Title = title, Body = "Text of " + title, Time = DateTime.Now, Acts = Acts(ChatToast) }); };
            try
            {
                lock (s.All) s.All.Clear(); s.Take(); s.Works = true; list(11, "One"); ToastPump(300); ask("put reply One"); wait("a card", () => card("One") != null && Get(card("One"), "note") != null); ToastPump(400); var c = card("One"); click(named(face(c), "Ответить…")); ToastPump(150); var b = (ReplyBox)Get(c, "writing"); Check(b != null && NotesFocus.Held(c.Handle), "no field in the card"); b.Box.Text = "Скоро буду"; ToastPump(80); Snapshot(face(c), "acts-card", 1);
                list(12, "Two"); ask("put reply Two"); wait("another one meanwhile", () => card("Two") != null); Check(card("One") == c && b.Text == "Скоро буду", "it takes the place of the reply"); ask("take reply"); ToastPump(4000); Check(card("One") == c, "the card goes while someone types"); stack.Out(); ToastPump(300); Check(card("One") == c && b.Text == "Скоро буду", "Windows shows one and the reply is lost");
                s.Works = false; click(named(b, "Отправить")); wait("a failure", () => named(b, "Отправить").IsEnabled); Check(b.Text == "Скоро буду" && s.Take() == "11:send=Скоро буду", "the text is lost"); s.Works = true; click(named(b, "Отправить")); wait("sent", () => card("One") == null && s.Did.Count == 2); Check(s.Take() == "11:send=Скоро буду removed 11" && !NotesFocus.Held(c.Handle) && natives == 0, "after the reply");
                wait("quiet", () => cards.All(i => i.Idle)); ToastPump(5200); list(13, "Three"); ask("put reply Three"); wait("a card", () => card("Three") != null && Get(card("Three"), "note") != null); ToastPump(400); c = card("Three"); click(named(face(c), "Ответить…")); ToastPump(100); ((ReplyBox)Get(c, "writing")).Cancel(); ToastPump(100); Check(card("Three") == c && named(face(c), "Ответить…") != null && !NotesFocus.Held(c.Handle), "Esc in the card"); click(named(face(c), "Ответить…")); ToastPump(50); ((ReplyBox)Get(c, "writing")).Box.Text = "Да"; click(named(Get(c, "writing"), "Отправить")); wait("sent while Windows has it", () => ask("dismissed reply") == "1" && card("Three") == null); ask("take all"); s.Take();
                ToastPump(5200); ask("put reply Unknown"); wait("a card", () => card("Unknown") != null); ToastPump(1400); int was = natives; click(named(face(card("Unknown")), "Ответить…")); wait("not in the list: Windows shows it", () => natives > was); ask("take all"); ToastPump(5600);
                lock (s.All) s.All.Add(new Note { Id = 14, App = "Test.App", Name = "Test", Title = "Chat", Body = "Text of", Time = DateTime.Now, Acts = Acts(ChatToast) });
                Typed(ask, wait, named, click, card, face, () => natives, stack); Check(s.Take() == "", "a prefix match used the activator"); ToastPump(5600);
                was = natives; NotesMuted.Set("Test.App", "Test", true); ask("put message Silent"); ToastPump(1500); Check(card("Silent") == null && natives == was, "a silenced program shows a card"); NotesMuted.Set("Test.App", "Test", false); ask("take all"); Console.WriteLine("  the card: reply, failure, Esc, silence");
            }
            finally { toasts.Stop(); stack.Dispose(); NotesToasts.TestClass = NotesToasts.TestTitle = null; BannerRow.Gone(); host.StandardInput.Close(); if (!host.WaitForExit(3000)) host.Kill(); }
        }
    }
}
#endif
