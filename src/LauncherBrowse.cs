using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    partial class StartWindow
    {
        List<AppEntry> shown, usedList, scheduled, visibleUsed;
        List<StartPin> visiblePins;
        readonly List<Cell> cells = new List<Cell>();
        Cell chosen;
        bool filtered;
        int revision;
        void SearchMode(bool value)
        {
            if (value) StopScroll();
            filtered = value;
            results.Visibility = answer.Visibility = value ? Visibility.Visible : Visibility.Collapsed;
            plane.Visibility = value ? Visibility.Hidden : Visibility.Visible;
            if (stage != null) stage.Catalogue(!value);
        }
        void Browse(int target, bool expand = false)
        {
            if (groups[target].Art == null) return; // switched off
            if (open != null) Shut();
            box.Clear(); box.Focus(); Choose(null, false);
            if (expand && ((target == Frequent && !expandedUsed) || (target == Recent && !expandedFiles)) && groups[target].More) ToggleGroup(target);
            ScrollTo(groups[target].Top);
        }
        public void Again()
        {
            if (down || pressed != null || menu != null || (title != null && title.IsKeyboardFocused) ||
                scrolling.IsRunning || bar.IsMouseCaptureWithin) return;
            if (shown == AppIndex.All)
            {
                if (!preview && ((visibleWith ^ With) & 1) != 0) Used();
                if (!preview && ((visibleWith ^ With) & 2) != 0) Files();
                Old = false;
                if (visiblePins != StartPins.List || visibleUsed != usedList || visibleFiles != fileList || visibleNew != StartNew.Count || visibleWith != With) RefreshGrid(true);
                else RefreshIcons();
                foreach (var c in inner) ((Image)c.Art).Source = IconOf(c.App);
            }
            else { Fill(); Used(); Files(); }
            if (filtered) Show(box.Text.Trim());
        }
        public void Fill()
        {
            Old = false;
            if (shown != AppIndex.All) usedList = null;
            shown = AppIndex.All; known.Clear(); foreach (var a in shown) known[a.Id] = a;
            if (!preview) StartPins.Load(delegate { if (!disposed) Old = true; });
            var was = open;
            if (was != null) Shut();
            if (preview) Used();
            RefreshGrid(true);
            if (was != null && StartPins.List != null && StartPins.List.Contains(was) && was.Items.Any(known.ContainsKey)) Folder(was);
        }
        // Which of the two lists the user wants to see; both are off until he asks for them.
        bool WithUsed { get { return preview || Features.Config.On("startUsed"); } }
        bool WithFiles { get { return preview ? PreviewFiles != null : Features.Config.On("startRecent"); } }
        int With { get { return (WithUsed ? 1 : 0) + (WithFiles ? 2 : 0); } }
        internal static List<AppEntry> PreviewFiles; // for the tests
        List<AppEntry> fileList, visibleFiles; bool reading, expandedFiles, keptFiles = true; int visibleNew, visibleWith;
        // Check before painting a cached grid and again after a background read. Recent can
        // still contain working shortcuts after Windows has stopped keeping the history.
        bool AllowFiles(bool kept)
        {
            if (!WithFiles) { fileList = null; expandedFiles = false; return false; }
            if (keptFiles != kept || (!kept && fileList == null))
            {
                keptFiles = kept; expandedFiles = false;
                fileList = kept ? null : new List<AppEntry>();
                Old = true;
            }
            return kept;
        }
        void Files()
        {
            if (!AllowFiles(WithFiles && (preview || StartRecent.Kept))) return;
            if (preview) { if (fileList != PreviewFiles) { fileList = PreviewFiles; RefreshGrid(true); } return; }
            if (reading) return; reading = true; int small = AppIndex.SmallPx, big = AppIndex.BigPx; var old = fileList;
            worker.Post(delegate
            {
                List<AppEntry> l;
                try { l = StartRecent.Find(Environment.GetFolderPath(Environment.SpecialFolder.Recent), 24); } catch (Exception e) { Log.Write("launcher recent: " + e.GetType().Name); l = new List<AppEntry>(); } // no path in the log
                bool same = old != null && old.Select(a => a.Id).SequenceEqual(l.Select(a => a.Id));
                if (!same) foreach (var a in l)
                    {
                        var had = old == null ? null : old.FirstOrDefault(o => o.Id == a.Id && o.Big != null); if (had != null) { a.Small = had.Small; a.Big = had.Big; continue; }
                        try { var p = DockIcons.App(new List<string> { a.Target }, IntPtr.Zero, small, big); a.Small = p[0]; a.Big = p[1]; } catch (Exception e) { Log.Write("launcher recent icon: " + e.GetType().Name); }
                    }
                ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    reading = false;
                    if (disposed || !AllowFiles(WithFiles && StartRecent.Kept)) return;
                    if (fileList != old) { Files(); return; } // restored or disabled and re-enabled while reading
                    if (same) return;
                    fileList = l; Old = true; if (IsOpen) Again();
                }));
            });
        }
        int lastUsed;
        void Used()
        {
            if (!WithUsed) { usedList = null; return; }
            if (!AppIndex.Loaded || scheduled == shown || (usedList != null && unchecked(Environment.TickCount - lastUsed) < 15000)) return;
            lastUsed = Environment.TickCount;
            if (preview) { usedList = shown.Where(a => a.Big != null || a.Small != null).Skip(18).Take(9).ToList();
                if (usedList.Count == 0) usedList = shown.Skip(18).Take(9).ToList(); return; }
            var snapshot = scheduled = shown;
            worker.Post(delegate
            {
                List<AppEntry> recent;
                try { recent = StartUsed.Find(snapshot).Take(24).ToList(); }
                catch (Exception e) { Log.Error("launcher frequent", e); recent = new List<AppEntry>(); }
                ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate
                {
                    if (disposed || scheduled != snapshot) return;
                    scheduled = null; if (!WithUsed || shown != snapshot || (usedList != null && usedList.SequenceEqual(recent))) return;
                    usedList = recent; Old = true;
                }));
            });
        }
        AppEntry FolderArt(StartPin pin)
        {
            int n = layout.Icon;
            var v = new DrawingVisual(); RenderOptions.SetBitmapScalingMode(v, BitmapScalingMode.HighQuality);
            using (var dc = v.RenderOpen())
            {
                dc.DrawRoundedRectangle(Theme.Duo(0x4AFFFFFF, 0x220F365B), null, new Rect(0, 0, n, n), n * .23, n * .23);
                int i = 0;
                foreach (var app in pin.Items.Where(known.ContainsKey).Take(4).Select(id => known[id]))
                {
                    var r = new Rect(Math.Round((i % 2 * .42 + .105) * n), Math.Round((i / 2 * .42 + .105) * n), Math.Round(.37 * n), Math.Round(.37 * n));
                    if (IconOf(app) != null) dc.DrawImage(IconOf(app), r);
                    else dc.DrawRoundedRectangle(Theme.Hover, null, r, .08 * n, .08 * n);
                    i++;
                }
            }
            var pic = new RenderTargetBitmap(n, n, 96, 96, PixelFormats.Pbgra32);
            pic.Render(v); pic.Freeze(); return new AppEntry { Name = pin.Folder, Big = pic };
        }
        string Empty(int section)
        {
            if (!AppIndex.Loaded) return "Загрузка программ…";
            if (section == Recent) return fileList == null ? "Загрузка…" : keptFiles ? "Здесь появятся файлы, которые вы открывали" : "Windows не запоминает открытые файлы. Включите это: Параметры → Персонализация → Пуск";
            if (section == Frequent) return usedList == null ? "Загрузка…" : "Здесь появятся часто используемые программы";
            if (section == Pins)
            {
                if (StartPins.List == null) return StartPins.Failed ? "Не удалось открыть список закреплений" : "Импорт из меню «Пуск»…";
                return "Нажмите правой кнопкой на программу и выберите «Закрепить»";
            }
            return "Программы не найдены";
        }
        Cell Step(Cell current, int across, int downRows)
        {
            if (cells.Count == 0) return null;
            if (current == null)
            {
                int r = FirstRow(scrollTo);
                if (rowTops[r] < scrollTo && r + 1 < rowFirst.Count) r++;
                return cells[rowFirst[r]];
            }
            if (across != 0) return cells[Math.Max(0, Math.Min(cells.Count - 1, current.Index + across))];
            int row = Math.Max(0, Math.Min(rowFirst.Count - 1, current.Row + downRows));
            int end = row + 1 < rowFirst.Count ? rowFirst[row + 1] : cells.Count;
            return cells[Math.Min(end - 1, rowFirst[row] + current.Column)];
        }
        void BrowseKeys(KeyEventArgs e, Key key, bool plain)
        {
            if (down || dragging) return;
            if (Keyboard.Modifiers == ModifierKeys.Control && key >= Key.D1 && key <= Key.D4) { e.Handled = true; Browse(key - Key.D1, true); return; }
            if (key == Key.Apps || (key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
            {
                e.Handled = true;
                if (chosen != null) { ScrollTo(scrollTo, false); Menu(chosen, true); }
                return;
            }
            if (key == Key.Enter) { e.Handled = true; if (chosen != null) Run(chosen); return; }
            int across = 0, vertical = 0;
            switch (key)
            {
                case Key.Home: e.Handled = true; Browse(Pins); return;
                case Key.End: e.Handled = true; Choose(null, false); ScrollTo(Limit); return;
                case Key.PageUp: case Key.PageDown:
                    e.Handled = true; Choose(null, false);
                    ScrollTo(scrollTo + (key == Key.PageUp ? -1 : 1) * Math.Max(layout.CellH, layout.Grid.Height - layout.CellH));
                    return;
                case Key.Left: across = -1; break;
                case Key.Right: across = 1; break;
                case Key.Up: vertical = -1; break;
                case Key.Down: vertical = 1; break;
                case Key.Tab: across = plain ? 1 : -1; break;
                default: return;
            }
            e.Handled = true;
            if (cells.Count != 0) FocusCell(Step(chosen, across, vertical));
        }

        Cell pressed, into, beside;
        bool down, panning, dragging, after, first;
        int edgeSince, edgeDirection;
        Point pressAt, pointer;
        Image ghost;
        int dragFrom;
        Cell At(Point p)
        {
            double x = p.X * unit - layout.Grid.X, y = p.Y * unit - layout.Grid.Y;
            if (x < 0 || x >= layout.Grid.Width || y < 0 || y >= layout.Grid.Height || rowTops.Count == 0) return null;
            int row = FirstRow((int)y + scroll), column = (int)x / layout.CellW;
            int i = rowFirst[row] + column;
            if (i >= cells.Count || cells[i].Row != row) return null;
            return layout.CellAt(column).Contains(new Point(x, y + scroll - rowTops[row])) ? cells[i] : null;
        }
        IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
        {
            if (msg == 0x1A && IsOpen && !preview && WithFiles && keptFiles != StartRecent.Kept) Files(); // WM_SETTINGCHANGE
            if (msg == 0x020E && IsOpen && !filtered && open == null)
            { handled = true; Wheel((short)(w.ToInt64() >> 16)); }
            return IntPtr.Zero;
        }
        double wheelFraction;
        void Wheel(int delta)
        {
            if (down || pressed != null || menu != null) return;
            Choose(null, false);
            double amount = wheelFraction + delta * layout.CellH / 120.0;
            int pixels = (int)Math.Round(amount);
            wheelFraction = amount - pixels;
            if (pixels != 0) ScrollTo(scrollTo + pixels);
        }
        void HookGrid()
        {
            win.PreviewMouseWheel += delegate (object s, MouseWheelEventArgs e)
            {
                if (filtered || open != null || !IsOpen) return;
                e.Handled = true; Wheel(-e.Delta);
            };
            plane.MouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e)
            {
                e.Handled = true; if (!IsOpen || down) return;
                var p = e.GetPosition(layer);
                if (filtered) { box.Clear(); return; }
                if (bar.IsMouseOver || !plane.CaptureMouse()) return;
                StopScroll(); down = true; box.Focus();
                pressAt = p; pressed = At(p); dragFrom = scroll;
                Choose(pressed, false); Mark();
            };
            plane.MouseMove += delegate (object s, MouseEventArgs e)
            {
                if (layout == null || !IsOpen) return;
                Point p = e.GetPosition(layer);
                if (down) { PanOrDrag(p); return; }
                POINT q; Native.GetCursorPos(out q); if (q.X == rest.X && q.Y == rest.Y) return;
                rest = q;
                if (menu == null && !scrolling.IsRunning) Choose(At(p), false);
            };
            plane.MouseLeave += delegate { if (!down && menu == null && open == null) Choose(null, false); };
            plane.MouseLeftButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                if (!down) return; e.Handled = true;
                Point p = e.GetPosition(layer); var c = pressed; bool pan = panning, sort = dragging;
                if (sort) Drag(p);
                var hit = At(p);
                Release(true);
                if (sort || pan) return;
                if (c != null && c == hit) Run(c);
                else if (Full && c == null && hit == null && (p - pressAt).Length < 8 &&
                    (p.X * unit < layout.Grid.X || p.X * unit >= layout.Grid.X + layout.Grid.Width ||
                    p.Y * unit < layout.Grid.Y || p.Y * unit >= layout.Grid.Y + layout.Grid.Height)) Close(true);
            };
            plane.MouseRightButtonUp += delegate (object s, MouseButtonEventArgs e)
            {
                e.Handled = true;
                if (down) { CancelGesture(); return; }
                StopScroll(); var c = At(e.GetPosition(layer)); if (c == null) return;
                Choose(c, false); Menu(c);
            };
            plane.LostMouseCapture += delegate { if (down) CancelGesture(); };
            panel.PreviewMouseLeftButtonDown += delegate (object s, MouseButtonEventArgs e)
            {
                if (filtered && !field.IsMouseOver && !answer.IsMouseOver && !foot.IsMouseOver) { e.Handled = true; box.Clear(); }
            };
        }
        void PanOrDrag(Point p)
        {
            var d = p - pressAt;
            if (!dragging && !panning && d.Length < 7) return;
            // Dragging an icon always moves/pins it. Grab the surrounding space to pan.
            if (pressed != null && pressed.Where != "recent") { Drag(p); return; }
            if (!panning) { panning = true; Choose(null, false); }
            ScrollTo(dragFrom - Pixels(d.Y), false);
        }
        void CancelGesture() { Release(false); }
        void Drag(Point p)
        {
            pointer = p;
            if (!dragging)
            {
                if ((p - pressAt).Length < 6) return;
                dragging = true;
                var src = pressed.App != null ? IconOf(pressed.App) : displayed[DrawIndex(pressed)].Big;
                ghost = Picture(Pic); ghost.Source = src; ghost.Opacity = .85; layer.Children.Add(ghost);
                if (pressed.View != null) pressed.View.Opacity = .35;
                Mark();
            }
            Canvas.SetLeft(ghost, p.X - Pic / 2); Canvas.SetTop(ghost, p.Y - Pic / 2); Aim(p);
        }
        Rect Place(FrameworkElement e)
        {
            return new Rect(e.TranslatePoint(new Point(0, 0), layer), new Size(e.ActualWidth, e.ActualHeight));
        }
        Rect Place(Cell c)
        {
            if (c.View != null) return Place(c.View);
            var r = layout.CellAt(c.Column);
            return new Rect((r.X + layout.Grid.X) / unit, (layout.Grid.Y + rowTops[c.Row] + r.Y - scroll) / unit, r.Width / unit, r.Height / unit);
        }
        void TargetBox(Rect r)
        {
            Canvas.SetLeft(drop, r.X); Canvas.SetTop(drop, r.Y); drop.Width = r.Width; drop.Height = r.Height; drop.Visibility = Visibility.Visible;
        }
        void Aim(Point p)
        {
            into = beside = null; first = false; mark.Visibility = drop.Visibility = Visibility.Collapsed;
            if (p.Y < 0 || p.Y > height || p.X < 0 || p.X > width || StartPins.List == null) return;
            IEnumerable<Cell> options;
            if (open != null) { if (!Place(card).Contains(p)) return; options = inner; }
            else
            {
                var pins = groups[Pins]; double y = p.Y * unit - layout.Grid.Y;
                if (y < 0 || y >= layout.Grid.Height || y + scroll >= pins.Bottom ||
                    p.X * unit < layout.Grid.X || p.X * unit >= layout.Grid.X + layout.Grid.Width) return;
                if (y + scroll < headerHeight || pins.Count == 0)
                {
                    if (pressed.App != null && !Pinned(pressed.App.Id))
                    {
                        first = true;
                        TargetBox(new Rect(layout.Grid.X / unit, layout.Grid.Y / unit, viewport.Width, (Math.Min(layout.Grid.Height, pins.Count == 0 ? pins.Bottom : headerHeight) - scroll) / unit));
                    }
                    return;
                }
                options = cells.Take(pins.Count).Where(c => rowTops[c.Row] + layout.CellH > scroll && rowTops[c.Row] < scroll + layout.Grid.Height);
            }
            var near = options.OrderBy(c =>
            {
                var r = Place(c); double dx = p.X - (r.X + r.Width / 2), dy = p.Y - (r.Y + r.Height / 2);
                return dx * dx + 4 * dy * dy;
            }).FirstOrDefault();
            if (near == null || near == pressed) return;
            var b = Place(near);
            if (open == null) b.Intersect(new Rect(layout.Grid.X / unit, layout.Grid.Y / unit, viewport.Width, viewport.Height));
            if (b.IsEmpty || b.Height < 10) return;
            if (open == null && pressed.App != null && (near.App == null || near.App.Id != pressed.App.Id) &&
                Math.Abs(p.X - (b.X + b.Width / 2)) < b.Width * .29 && Math.Abs(p.Y - (b.Y + b.Height * .4)) < b.Height * .36)
            { into = near; TargetBox(b); return; }
            beside = near; after = p.X > b.X + b.Width / 2;
            mark.Height = b.Height - 8; Canvas.SetLeft(mark, (after ? b.Right + 2 : b.Left - 2) - 1.5);
            Canvas.SetTop(mark, b.Y + 4); mark.Visibility = Visibility.Visible;
        }
        void Edge()
        {
            if (open != null) return;
            double y = pointer.Y * unit - layout.Grid.Y;
            int d = y < 28 * unit ? -1 : y > layout.Grid.Height - 28 * unit ? 1 : 0;
            int now = Environment.TickCount;
            if (d != edgeDirection) { edgeSince = now; edgeDirection = d; }
            if (d == 0 || unchecked(now - edgeSince) < 220 || (d > 0 && scroll + layout.Grid.Height >= groups[Pins].Bottom)) return;
            ScrollTo(scroll + d * Math.Max(1, layout.CellH / 3), false); Aim(pointer);
        }
        void Release(bool commit)
        {
            var c = pressed; bool was = dragging;
            pressed = null; down = dragging = panning = false; edgeDirection = 0;
            if (plane.IsMouseCaptured) plane.ReleaseMouseCapture();
            if (c != null && c.View != null)
            {
                if (c.View.IsMouseCaptured) c.View.ReleaseMouseCapture();
                c.View.Opacity = 1;
            }
            if (c != null) Mark();
            if (!was) return;
            layer.Children.Remove(ghost); ghost = null; mark.Visibility = drop.Visibility = Visibility.Collapsed;
            var i = into; var b = beside; bool f = first; into = beside = null; first = false;
            if (!commit || StartPins.List == null || c == null) return;
            bool outside = open != null && c.Where == "folder" && b == null && !Place(card).Contains(pointer) && new Rect(0, 0, width, height).Contains(pointer);
            if (i == null && b == null && !outside && !f) return;
            Move(c.App != null ? c.App.Id : null, c.Pin, i == null ? null : i.Pin, b == null ? null : b.Pin,
                b == null || b.App == null ? null : b.App.Id, after, outside);
            StartPins.Save(); Fill();
            if (f) RevealPin(c.App.Id);
        }
    }
}
