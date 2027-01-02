// What the taskbar of Windows can do besides, for the Dock: a file held over an icon brings the window forward, Win+1…9, and the
// progress that programs show on their button.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    partial class DockModule
    {
        // ---------------------------------------------------------------- something is dragged over the Dock
        // Held still over an icon for a moment, it brings the window of that program, to drop it there. Several windows: their pictures, and the one it is held over next.
        const int CarryAfter = 650, CarryNext = 450; // ms
        Item carryOn; IntPtr carryTile; int carryAt, carryTileAt, carryIn; bool carried; DispatcherTimer carryTimer;
        bool Carrying { get { return carryTimer != null && carryTimer.IsEnabled; } }
        void Carry(Item i)
        {
            if (i != null && (i.Kind != Kind.App || i.Wins.Count == 0)) i = null;
            if (i != carryOn) { carryOn = i; carryAt = Environment.TickCount; carried = false; }
            if (i == null || Carrying) return; if (carryTimer == null) carryTimer = Timer(50, Carrying_); carryTile = IntPtr.Zero; carryTimer.Start();
        }
        void Carrying_()
        {
            int now = Environment.TickCount; bool held = DockPeek.Pressed();
            if (stopped || !visible || !held || (carryOn == null && !Tiled)) { carryTimer.Stop(); carryOn = null; carried = false; if (!held || !visible) CloseTiles(); return; }
            if (carryOn != null && !carried && unchecked(now - carryAt) >= CarryAfter)
            {
                carried = true; carryOn.Wins.RemoveAll(w => !Native.IsWindow(w.Handle)); if (carryOn.Wins.Count == 0) return;
                if (carryOn.Wins.Count > 1 && Features.Active("peek")) { ShowTiles(carryOn, true); carryIn = now; carryTile = IntPtr.Zero; return; }
                CloseTiles(); Shell.Claim(); Raise(carryOn.Wins[0].Handle);
            }
            if (!Tiled) return; POINT p; Native.GetCursorPos(out p); IntPtr at = tiles.Holds(p) ? tiles.At(p) : IntPtr.Zero;
            if (at != carryTile) { carryTile = at; carryTileAt = now; }
            else if (at != IntPtr.Zero && unchecked(now - carryTileAt) >= CarryNext) { CloseTiles(); Shell.Claim(); Raise(at); return; }
            if (tiles.Holds(p) || carryOn == tilesOf) carryIn = now; else if (unchecked(now - carryIn) > PeekLeave * 2) CloseTiles();
        }

        // ---------------------------------------------------------------- Win+1…9 and Win+0, by the order of the Dock
        // Any thread, inside a keyboard hook: true when the key is taken. With Shift a new window, with Ctrl the window used last. Every other combination stays with Windows.
        static readonly bool[] keysDown = new bool[10]; static int keyAt;
        internal static bool Key(int vk, bool down)
        {
            if (WalkKey(vk, down)) return true;
            if (vk < 0x30 || vk > 0x39) return false; int n = vk - 0x30; if (!down) { bool ours = keysDown[n]; keysDown[n] = false; return ours; }
            // Held down it repeats, also when the Windows key is up already. The time counts too: over a program with higher rights the release is missed.
            int now = Environment.TickCount; if (keysDown[n] && unchecked(now - keyAt) < 1200) { keyAt = now; return true; } keysDown[n] = false;
            var d = current; if (d == null || !d.ready || !Features.Active("dock")) return false;
            Func<int, bool> held = k => (DockNative.GetAsyncKeyState(k) & 0x8000) != 0; if (!(held(0x5B) || held(0x5C)) || held(0x12)) return false; bool shift = held(0x10), ctrl = held(0x11); if (shift && ctrl) return false; keyAt = now;
            if (!WinKey.Blank()) return false; WinKey.Used = true; keysDown[n] = true; // letting the Windows key go opens nothing now
            d.ui.BeginInvoke(DispatcherPriority.Send, new Action(delegate { try { d.Number(n == 0 ? 9 : n - 1, shift, ctrl); } catch (Exception e) { Log.Error("dock key", e); } })); return true;
        }
        // ---------------------------------------------------------------- Win+T, then the arrows: the Dock without the mouse
        // The keyboard stays with the program in front; the few keys below are taken from it while an icon is chosen. Any other key ends that and goes on to the program.
        static volatile bool walking, inMenu; static int walkAt, walkAsked, walkKey; static readonly HashSet<int> walkDown = new HashSet<int>(); // walkAsked: when the UI thread was last told and has not answered yet, or 0
        Item walk; DispatcherTimer walkTimer;
        // Win+T alone. Win+Shift+T belongs to Windows: the Snipping Tool copies text from the screen by it.
        static bool StartsWalk(int vk, bool win, bool shift, bool ctrl, bool alt) { return vk == 0x54 && win && !shift && !ctrl && !alt; }
        // Any thread, inside a keyboard hook. Only one hook at a time is asked.
        static bool WalkKey(int vk, bool down)
        {
            Func<int, bool> held = k => (DockNative.GetAsyncKeyState(k) & 0x8000) != 0; bool win = held(0x5B) || held(0x5C);
            lock (walkDown)
            {
                if (!down) return walkDown.Remove(vk);
                int now = Environment.TickCount; if (now == 0) now = 1;
                // Still held after the walk has ended: the program in front must not get the rest of it. Much later it is a new press whose release was missed.
                if (walkDown.Contains(vk)) { if (unchecked(now - walkKey) > 1200) walkDown.Remove(vk); else if (!walking) { walkKey = now; return true; } }
                bool t = StartsWalk(vk, win, held(0x10), held(0x11), held(0x12));
                if (walking && ((walkAsked != 0 && unchecked(now - walkAsked) > 700) || unchecked(now - walkAt) > 30000)) walking = false; // it does not answer, or the end was missed: the keys are never dead
                if (!walking && !t) return false; var d = current; if (d == null || !d.ready || !Features.Active("dock")) return false;
                if (t) { if (!WinKey.Blank()) return false; WinKey.Used = true; }
                int step = 0; char what = ' ';
                if (t) step = 1; else if (win || held(0x11) || held(0x12)) { if (vk != 0x10 && vk != 0xA0 && vk != 0xA1) what = 'x'; } // another combination
                else if (inMenu) switch (vk) { case 0x26: step = -1; break; case 0x28: step = 1; break; case 0x0D: case 0x20: what = 'g'; break; case 0x25: case 0x27: case 0x1B: what = 'b'; break; case 0x10: case 0xA0: case 0xA1: return false; default: what = 'x'; break; }
                else switch (vk) { case 0x25: step = -1; break; case 0x27: step = 1; break; case 0x24: what = 'h'; break; case 0x23: what = 'e'; break; case 0x0D: case 0x20: what = 'g'; break; case 0x26: what = 'm'; break; case 0x28: case 0x1B: what = 'x'; break; case 0x10: case 0xA0: case 0xA1: return false; default: what = 'x'; break; }
                bool ours = step != 0 || (what != ' ' && what != 'x') || (!win && (vk == 0x28 || vk == 0x1B)); if (step == 0 && what == ' ') return false;
                walkAt = now; if (walkAsked == 0) walkAsked = now; walking = what != 'x'; if (ours) { walkDown.Add(vk); walkKey = now; } bool again = held(0x10);
                d.ui.BeginInvoke(DispatcherPriority.Send, new Action(delegate { walkAsked = 0; try { (Awake() ?? d).Walk(step, what, again, t); } catch (Exception e) { walking = false; Log.Error("dock keys", e); } })); return ours;
            }
        }
        // The Dock where an icon is chosen already, else the one on the monitor of the window in front.
        static DockModule Awake() { var d = current; if (d == null) return null; if (d.walk != null) return d; return d.mirrors.FirstOrDefault(m => m.walk != null) ?? ForWindow(Shell.Foreground) ?? d; }
        internal void Walk(int step, char what, bool shift, bool tab = false) // tab: Win+T, also out of a menu
        {
            if (stopped) { walking = false; return; } var l = cells.Where(i => i.Kind != Kind.Sep).ToList(); if (l.Count == 0) return;
            if (walk == null)
            {
                if (what == 'x' || step == 0 && what != 'h' && what != 'e') return; CloseTiles(); if (menu != null) menu.Dismiss(); StartModule.Dismiss(); stay = null; flyout = false; called = true; callTimer.Stop(); SetVisible(true); if (hide) Show(true); // out of hiding and over a full-screen program
                if (walkTimer == null) walkTimer = Timer(60, WalkTick); Pressing(); walkTimer.Start(); walk = step < 0 ? l[l.Count - 1] : apps.Count > 0 ? apps[0] : l[0]; step = 0; // the first program, as Windows does
            }
            if (what == 'x') { EndWalk(); return; }
            if (inMenu) { var m = menu; if (m == null || what == 'b') { inMenu = false; if (m != null) m.Dismiss(); return; } if (what == 'g') { inMenu = false; EndWalk(); Shell.Claim(); m.Run(); return; } if (step == 0) return; if (step != 0 && !tab) { m.Move(step); return; } inMenu = false; m.Dismiss(); }
            // Several windows: their list instead of the pictures, which only the mouse can choose from.
            if (what == 'm' || (what == 'g' && !shift && walk.Kind == Kind.App && walk.Wins.Count > 1)) { OpenMenu(walk, what == 'g'); if (menu != null) { inMenu = true; menu.Move(what == 'g' ? 1 : -1); } return; }
            if (what == 'g') { var i = walk; EndWalk(); Shell.Claim(); if (shift && i.Kind == Kind.App) Launch(i); else Click(i); return; }
            if (what == 'h') walk = l[0]; else if (what == 'e') walk = l[l.Count - 1];
            else if (step != 0) walk = l[((l.IndexOf(walk) + step) % l.Count + l.Count) % l.Count];
            Kick();
        }
        void WalkTick()
        {
            if (walk == null) { walkTimer.Stop(); return; } if (inMenu && menu == null) inMenu = false; if (!cells.Contains(walk) || !walking || Pressing()) EndWalk(); // a click anywhere
        }
        void EndWalk() { walking = false; if (inMenu && menu != null) { inMenu = false; menu.Dismiss(); } inMenu = false; if (walk == null) return; walk = null; walkTimer.Stop(); Kick(); calledFrom = false; Uncall(); if (called) callTimer.Start(); }
        void Number(int n, bool fresh, bool last)
        {
            if (stopped || n >= apps.Count) return; var i = apps[n]; i.Wins.RemoveAll(w => !Native.IsWindow(w.Handle)); CloseTiles(); StartModule.Dismiss(); Shell.Claim();
            if (fresh || i.Wins.Count == 0) Launch(i); else if (last) Raise(i.Wins[0].Handle); else Next(i);
        }
        // Brings the window; the one in front goes down, or gives way to the next one of the same program.
        void Next(Item i)
        {
            IntPtr h = i.Wins[0].Handle; bool active = !MissionModule.IsOpen && h == Shell.Foreground && !Native.IsIconic(h);
            if (!active) Raise(h);
            else if (i.Wins.Count == 1) Native.ShowWindowAsync(h, Native.SW_MINIMIZE);
            else Raise(i.Wins[i.Wins.Count - 1].Handle);
        }
        // As on the taskbar: Shift opens one more window, Ctrl+Shift starts the program as administrator; Windows asks before that.
        bool Modified(Item i)
        {
            Func<int, bool> held = k => (DockNative.GetAsyncKeyState(k) & 0x8000) != 0; if (i.Kind != Kind.App || !held(0x10) || held(0x12)) return false;
            CloseTiles(); tilesOff = i; if (held(0x11)) Elevate(i); else Launch(i); return true;
        }
        void Elevate(Item i) { var pin = PinOf(First(i)); Run(delegate { try { DockShell.Launch(pin, "runas"); } catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == 1223) { } }, delegate { Notice("Не удалось запустить от имени администратора"); }); } // 1223: the user has said no

        // ---------------------------------------------------------------- a program is dropped on the Dock: it stays there
        int pinAt = -1; bool? programs; // the place among those that stay; whether only programs are dragged
        internal static bool Pinnable(string f)
        {
            if (f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return true; if (!f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) return false;
            try { string id; var e = JumpList.Shortcut(f, out id); return (id != null && id.Contains("!")) || (e != null && e.Path != null && e.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)); } catch (Exception) { return false; }
        }
        bool PinHere(Item i, DragEventArgs e)
        {
            if (programs == null) { var f = e.Data.GetDataPresent(DataFormats.FileDrop) ? e.Data.GetData(DataFormats.FileDrop) as string[] : null; programs = f != null && f.Length > 0 && f.Length <= 20 && f.All(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)); } // by the name only: reading a shortcut on a slow drive would stop the drag; the worker looks closer
            var effect = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy & e.AllowedEffects;
            if (programs != true || effect == DragDropEffects.None || (i != null && (i.Kind == Kind.Bin || (i.Kind == Kind.App && Math.Abs(CursorUnits().X - (i.L + i.R) / 2) < (i.R - i.L) / 4)))) { if (pinAt >= 0) { pinAt = -1; Kick(); } return false; }
            double x = CursorUnits().X; int at = apps.Count(a => First(a).Pin != null && (a.L + a.R) / 2 < x); SetDrop(null); if (at != pinAt) { pinAt = at; Kick(); } e.Effects = effect; e.Handled = true; return true;
        }
        void NoPinHere() { programs = null; if (pinAt < 0) return; pinAt = -1; Kick(); }
        double PinEdge() { var l = apps.Where(a => First(a).Pin != null).ToList(); return pinAt < l.Count ? l[pinAt].L : l.Count > 0 ? l[l.Count - 1].R : (cells.FirstOrDefault(c => c.Kind == Kind.App) ?? sep).L; }
        void PinFiles(string[] files, int slot)
        {
            var had = apps.Where(a => a.Pin != null).Select(a => a.Pin).ToList();
            Run(delegate
            {
                files = files.Where(Pinnable).ToArray(); if (files.Length == 0) { Post(delegate { Notice("Закрепить можно только программу"); }); return; }
                var l = new List<DockPin>(); foreach (string f in files) { var p = Known(had.Concat(l), f) ? null : DockPins.FromFile(f); if (p != null) l.Add(p); }
                Post(delegate { if (stopped) return; if (l.Count == 0) Notice("Уже в Dock"); else Add(l, slot); });
            }, delegate { Notice("Не удалось закрепить"); });
        }
        static bool Known(IEnumerable<DockPin> pins, string file)
        {
            string path = file, args = null, id = null; if (file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)) { var e = JumpList.Shortcut(file, out id); if (e == null) return false; path = e.Path; args = e.Args; }
            bool store = id != null && id.Contains("!"); return pins.Any(p => store ? Same(p.Aumid, id) : p.Target != null && Same(p.Target, path) && Same(p.Args ?? "", args ?? ""));
        }
        void Add(List<DockPin> l, int slot)
        {
            int at = Math.Min(slot, apps.Count(a => First(a).Pin != null));
            foreach (var p in l)
            {
                var i = apps.FirstOrDefault(a => a.Pin == null && a.Of == null && a.Wins.Count > 0 && (p.Aumid != null && p.Aumid.Contains("!") ? Same(a.Aumid, p.Aumid) : Match(p, a.Wins[0]))); // it is open: its icon moves there
                if (i != null) { apps.Remove(i); i.Pin = p; } else { i = NewItem(p); i.Tip = i.Name; i.Grow = 0; AskIcon(i); } apps.Insert(Math.Min(at++, apps.Count), i);
            }
            Normalize(); Save(); QueueScan();
        }

        // ---------------------------------------------------------------- a program that does not answer
        // "Завершить" asks its windows to close, so that it can offer to save. That does not help when it hangs. Also there with Shift held, as Option on a Mac.
        static bool Hung(IntPtr h) { return GenieNative.IsHungAppWindow(h) || Native.Class(h) == "Ghost"; }
        static bool NotResponding(IntPtr h) { return Hung(h) || Hung(Inner(h)); }
        bool CanForce(Item i, bool shift)
        {
            if (i.Exe != null && i.Exe.EndsWith("\\explorer.exe", StringComparison.OrdinalIgnoreCase)) return false; // it is the desktop too
            return shift || i.Wins.Any(w => NotResponding(w.Handle));
        }
        // The window of a Store app is only a frame around the app itself.
        static IntPtr Inner(IntPtr h) { IntPtr c = Native.Class(h) == "ApplicationFrameWindow" ? Native.FindWindowEx(h, IntPtr.Zero, "Windows.UI.Core.CoreWindow", null) : IntPtr.Zero; return c == IntPtr.Zero ? h : c; }
        static uint Owner(IntPtr h)
        {
            if (Native.Class(h) == "Ghost") h = DockNative.HungWindowFromGhostWindow(h); h = Inner(h); if (h == IntPtr.Zero || Native.Class(h) == "ApplicationFrameWindow") return 0; uint pid; Native.GetWindowThreadProcessId(h, out pid); return pid;
        }
        // One icon can group independent processes. Conversely, several profiles and even desktops can share a process.
        internal sealed class ForcePlan
        {
            public readonly Dictionary<IntPtr, uint> Windows;
            public readonly List<uint> Pids;
            public readonly bool Confirm;
            public ForcePlan(IEnumerable<IntPtr> selected, IEnumerable<IntPtr> all, Func<IntPtr, uint> owner, Func<IntPtr, bool> hung, bool shift)
            {
                var mine = selected.Distinct().ToDictionary(h => h, owner);
                var stuck = mine.Where(w => hung(w.Key)).ToList();
                // Only Shift allows ending a responsive program. A hung window without a known owner must not select a responsive one.
                Pids = (shift && stuck.Count == 0 ? mine.Values : stuck.Select(w => w.Value)).Where(p => p != 0).Distinct().ToList();
                Windows = mine.Where(w => Pids.Contains(w.Value)).ToDictionary(w => w.Key, w => w.Value);
                foreach (var h in all.Distinct().Where(h => !mine.ContainsKey(h)))
                {
                    uint pid = owner(h);
                    if (Pids.Contains(pid)) Windows.Add(h, pid);
                }
                Confirm = stuck.Count == 0 || mine.Count != 1 || Windows.Count != 1;
            }
        }
        static string Affected(int n, string one, string few, string many)
        {
            int last = n % 10;
            return n + " " + (n % 100 >= 11 && n % 100 <= 14 ? many : last == 1 ? one : last >= 2 && last <= 4 ? few : many);
        }
        void Force(Item i, bool shift)
        {
            var plan = new ForcePlan(i.Wins.Select(w => w.Handle), Shell.Windows(true).Select(w => w.Handle), Owner, NotResponding, shift);
            if (plan.Pids.Count == 0) { Notice(!shift && !i.Wins.Any(w => NotResponding(w.Handle)) ? "Нет зависших окон" : "Завершите её в Диспетчере задач"); return; }
            if (!plan.Confirm) { Force(plan.Pids); return; }
            var also = apps.Where(a => a != i && a.Wins.Any(w => plan.Windows.ContainsKey(w.Handle))).Select(a => Called(a) == Called(i) ? "другие окна «" + Called(a) + "»" : "«" + Called(a) + "»").Distinct().ToList();
            string text = "Вы завершите " + Affected(plan.Pids.Count, "процесс", "процесса", "процессов") + " и закроете " + Affected(plan.Windows.Count, "окно", "окна", "окон");
            if (also.Count > 0) text += ", в том числе " + string.Join(", ", also.Take(4)) + (also.Count > 4 ? " и ещё " + (also.Count - 4) : "");
            MenuBarModule.Confirm("Завершить «" + Called(i) + "»?", text + ". Несохранённые данные пропадут.", "Завершить", delegate
            {
                // A process may have exited or recovered while the question was open.
                Force(plan.Windows.Where(w => Owner(w.Key) == w.Value && (shift || NotResponding(w.Key))).Select(w => w.Value).Distinct().ToList());
            });
        }
        static string Called(Item i) { return i.Name ?? ""; }
        void Force(List<uint> pids)
        {
            Run(delegate { if (!End(pids)) Post(delegate { Notice("Не хватило прав, завершите её в Диспетчере задач"); }); QueueScanLater(); }, delegate { Notice("Не удалось завершить"); });
        }
        void QueueScanLater() { Post(delegate { if (!stopped) QueueScan(); }); }
        // false: one of them belongs to somebody with higher rights.
        internal static bool End(IEnumerable<uint> pids)
        {
            bool all = true; foreach (uint pid in pids)
                try { using (var p = System.Diagnostics.Process.GetProcessById((int)pid)) { if (p.ProcessName.Equals("explorer", StringComparison.OrdinalIgnoreCase)) continue; p.Kill(); p.WaitForExit(3000); } }
                catch (ArgumentException) { } catch (InvalidOperationException) { } // it has ended itself
                catch (System.ComponentModel.Win32Exception) { all = false; }
            return all;
        }

        // ---------------------------------------------------------------- the small picture that a program puts on its icon
        // A number in the title of a messenger says the same, and then the number is drawn (Dock.cs). The icon of a browser profile has its picture already.
        // The title of Telegram does not tell muted chats from the others, its picture does by its colour. Once its island has counted, its number is used and nothing else.
        static bool Counted(Item i) { return TelegramModule.Chosen != TelegramModule.Unsaid && i.Exe != null && string.Equals(System.IO.Path.GetFileName(i.Exe), "Telegram.exe", StringComparison.OrdinalIgnoreCase); }
        static string CountOf(Item i) { return Counted(i) ? i.Wins.Count == 0 ? null : TelegramModule.Short(TelegramModule.Chosen) : TaskBand.Mutes(i.Exe) ? null : i.Count; }
        static BitmapSource MarkOf(Item i, out string count)
        {
            count = null; return Profile(i.Aumid) || Counted(i) ? null : TaskBand.Mark(i.Exe, i.Wins.Select(w => w.Handle), out count);
        }
        // Pixel for pixel: made smaller once and carefully, never larger than the program has given it, or it is a blur.
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Dictionary<int, BitmapSource>> sized = new System.Runtime.CompilerServices.ConditionalWeakTable<BitmapSource, Dictionary<int, BitmapSource>>();
        void DrawMark(DrawingContext dc, BitmapSource b, double right, double y, double s)
        {
            int side = Math.Max(b.PixelWidth, b.PixelHeight), px = Math.Max(1, Math.Min(side, (int)Math.Round(22 * s * unitPx))); BitmapSource p = b;
            if (px < side) { var l = sized.GetOrCreateValue(b); if (!l.TryGetValue(px, out p)) l[px] = p = DockIcons.Resize(b, Math.Max(1, b.PixelWidth * px / side), Math.Max(1, b.PixelHeight * px / side)); }
            double w = p.PixelWidth / unitPx, h = p.PixelHeight / unitPx; dc.DrawImage(p, new Rect(Snap(right + 3 * s - w), Snap(y - 3 * s), w, h));
        }

        // ---------------------------------------------------------------- progress
        static readonly Brush ProgressBed = Theme.Frozen(0xB0, 0, 0, 0), ProgressDone = Theme.Frozen(255, 255, 255, 255), ProgressBad = Theme.Frozen(255, 0xFF, 0x5A, 0x50), ProgressHeld = Theme.Frozen(255, 0xFF, 0xC8, 0x32);
        static readonly Pen ProgressEdge = FrozenPen(Theme.Frozen(110, 255, 255, 255)); DispatcherTimer progressTimer;
        internal static void ProgressChanged() { var d = current; if (d == null || d.stopped) return; d.Kick(); d.RefreshTiles(); foreach (var m in d.mirrors) { m.Kick(); m.RefreshTiles(); } }
        // One for all windows of the icon: a failed one before a paused one before one that goes on.
        static int Rank(TaskProgress p) { return p.State == 4 ? 0 : p.State == 8 ? 1 : p.State == 2 ? 2 : 3; }
        internal static TaskProgress Best(IEnumerable<TaskProgress> l)
        {
            TaskProgress best = null;
            foreach (var p in l) if (p != null && p.State != 0 && (best == null || Rank(p) < Rank(best) || (Rank(p) == Rank(best) && p.Value > best.Value))) best = p;
            return best;
        }
        void DrawProgress(DrawingContext dc, Item i, double x, double y, double size)
        {
            var p = i.Wins.Count == 1 ? TaskBand.Of(i.Wins[0].Handle) : Best(i.Wins.Select(w => TaskBand.Of(w.Handle))); if (p == null || p.State == 0) return;
            double s = size / Icon, wide = 40 * s, h = 7 * s, l = x + (size - wide) / 2, t = y + size - 13 * s; var bed = new Rect(l, t, wide, h); dc.DrawRoundedRectangle(ProgressBed, ProgressEdge, bed, h / 2, h / 2);
            double pad = 1.5 * s, room = wide - 2 * pad, tall = h - 2 * pad; Rect done;
            if (p.State == 1) { double at = clock.Elapsed.TotalSeconds * 0.55 % 1, part = room * 0.34; done = new Rect(l + pad + (room - part) * (0.5 - 0.5 * Math.Cos(at * 2 * Math.PI)), t + pad, part, tall); Again(); } // it does not say how much is left
            else done = new Rect(l + pad, t + pad, Math.Max(tall, room * Math.Min(1, p.Value / 65534.0)), tall);
            dc.DrawRoundedRectangle(p.State == 4 ? ProgressBad : p.State == 8 ? ProgressHeld : ProgressDone, null, done, tall / 2, tall / 2);
        }
        // Twelve pictures a second are enough for the running mark; the rest of the Dock stays still.
        void Again() { if (!Motion.Enabled) return; if (progressTimer == null) progressTimer = Timer(80, delegate { progressTimer.Stop(); Kick(); }); if (!progressTimer.IsEnabled) progressTimer.Start(); }

        // ---------------------------------------------------------------- recent files and commands of the program
        static IEnumerable<string> Ids(Item i, Item first)
        {
            foreach (string s in new[] { i.Aumid, first.Aumid, first.Pin == null ? null : first.Pin.Aumid }) if (!string.IsNullOrEmpty(s)) yield return s;
            if (i.Aumid != null && (i.Aumid.Contains("!") || i.Aumid.Contains("_crx_") || Profile(i.Aumid))) yield break; // not the list of the browser that runs it, nor of another user of it
            foreach (string exe in new[] { i.Exe, first.Pin == null ? null : first.Pin.Target }.Where(e => !string.IsNullOrEmpty(e)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var a in AppIndex.All) if (a.Args == null && string.Equals(a.Target, exe, StringComparison.OrdinalIgnoreCase)) yield return a.Id;
                foreach (string s in JumpList.ForPath(exe)) yield return s;
            }
        }
        void Jumps(Item i, List<DockMenu.Entry> m)
        {
            var first = First(i); var pin = PinOf(first); string exe = i.Exe; int room = Math.Max(6, 16 - i.Wins.Count);
            foreach (var g in JumpList.Read(Ids(i, first)))
            {
                if (room <= 0) break; m.Add(new DockMenu.Entry(g.Title, null) { Head = true });
                foreach (var e in g.Entries.Take(room)) { var x = e; m.Add(new DockMenu.Entry(x.Text, delegate { Run(delegate { DockShell.Jump(pin, exe, x); }, delegate { Notice("Не удалось открыть"); }); })); room--; }
                m.Add(null);
            }
        }
    }

    // ITaskbarList3 in other programs: how far a download or a copy is. State: 0 none, 1 no measure, 2 going on, 4 failed, 8 paused; Value: up to 65534.
    class TaskProgress { public int State, Value; }
    static partial class TaskBand
    {
        static readonly Dictionary<IntPtr, TaskProgress> all = new Dictionary<IntPtr, TaskProgress>(); static int told;
        internal static Action Changed = DockModule.ProgressChanged; // UI thread
        public static TaskProgress Of(IntPtr h) { lock (all) { TaskProgress p; return all.TryGetValue(h, out p) ? p : null; } }
        // From the thread of the tray (Tray.cs).
        public static void Take(uint message, IntPtr window, long value, Dispatcher ui)
        {
            lock (all)
            {
                TaskProgress p; if (!all.TryGetValue(window, out p)) p = new TaskProgress(); int state = p.State, v = p.Value;
                if (message == 0x440) { v = (int)Math.Max(0, Math.Min(65534, value)); if (state == 0 || state == 1) state = 2; } else state = value == 1 || value == 2 || value == 4 || value == 8 ? (int)value : 0; // a value alone also makes it visible
                if (state == p.State && (v >> 9) == (p.Value >> 9)) { p.Value = v; if (state == 0) all.Remove(window); return; } // under one per cent: not worth a picture
                if (state == 0) all.Remove(window); else all[window] = new TaskProgress { State = state, Value = v };
                if (all.Count > 40) foreach (var h in all.Keys.Where(k => !Native.IsWindow(k)).ToList()) all.Remove(h);
            }
            if (System.Threading.Interlocked.Exchange(ref told, 1) != 0) return;
            ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate { System.Threading.Interlocked.Exchange(ref told, 0); if (Changed != null) Changed(); }));
        }
        public static void Clear() { lock (all) { all.Clear(); marks.Clear(); bars.Clear(); lists.Clear(); counts.Clear(); heard.Clear(); grey.Clear(); } }
    }
}
