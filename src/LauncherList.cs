using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace MacShell
{
    partial class StartWindow
    {
        // Positions are integral physical pixels, shared by the compositor, pointer and keyboard.
        // The input list has no gaps. Only the drawing list pads the last row of each section.
        sealed class Group
        {
            public int Top, Bottom, First, Count, Total;
            public bool More;
            public DrawingGroup Art;
            public int Height;
        }
        readonly Group[] groups = { new Group(), new Group(), new Group(), new Group() };
        readonly List<int> rowTops = new List<int>(), rowFirst = new List<int>();
        readonly List<AppEntry> displayed = new List<AppEntry>();
        static readonly AppEntry Gap = new AppEntry();
        readonly Canvas viewport = new Canvas { ClipToBounds = true }, rail = new Canvas();
        readonly TranslateTransform lift = new TranslateTransform();
        readonly ScrollBar bar = new ScrollBar { Orientation = Orientation.Vertical, Focusable = false, Style = SettingsWindow.ScrollStyle() };
        readonly Canvas software = new Canvas { IsHitTestVisible = false };
        readonly Dictionary<int, Image> rasters = new Dictionary<int, Image>();
        readonly Border hover = new Border { IsHitTestVisible = false, Visibility = Visibility.Hidden, CornerRadius = new CornerRadius(16) };
        readonly Stopwatch scrolling = new Stopwatch();
        bool expandedUsed, updatingBar;
        int scroll, scrollFrom, scrollTo, middleRow, contentHeight, headerHeight;
        int Limit { get { return Math.Max(0, contentHeight - layout.Grid.Height); } }
        int Pixels(double n) { return (int)Math.Round(n * unit); }
        int DrawIndex(Cell c) { return c == null || c.View != null ? -1 : c.Row * layout.Cols + c.Column; }

        void InitCatalogue()
        {
            rail.RenderTransform = lift;
            rail.Children.Add(hover); rail.Children.Add(software);
            viewport.Children.Add(rail); plane.Children.Add(viewport); plane.Children.Add(bar);
            AutomationProperties.SetName(bar, "Прокрутка программ");
            bar.ValueChanged += delegate
            {
                if (updatingBar || layout == null) return;
                Choose(null, false); ScrollTo((int)Math.Round(bar.Value), false);
            };
        }
        void FitCatalogue()
        {
            Fit(viewport, layout.Grid);
            headerHeight = layout.HeadingHeight;
            rail.Width = viewport.Width;
            Canvas.SetLeft(bar, Math.Min(width - 15, (layout.Grid.X + layout.Grid.Width) / unit + (Full ? 10 : 3)));
            Canvas.SetTop(bar, layout.Grid.Y / unit);
            bar.Height = viewport.Height;
            bar.SmallChange = layout.CellH;
            bar.ViewportSize = bar.LargeChange = layout.Grid.Height;
        }
        void ResetCatalogue()
        {
            StopScroll(); scroll = scrollTo = 0; wheelFraction = 0;
            if (expandedUsed || expandedFiles) { expandedUsed = expandedFiles = false; Old = true; }
        }
        static readonly Tone HistoryInk = Theme.Duo(0xFFFFC46A, 0xFF8B4D00), CatalogueInk = Theme.Duo(0xFFC2A9FF, 0xFF6140AD);
        // The same drawing is used by both backends. With Composition the WPF
        // rail only receives input. A section and its rows move on one visual.
        void Heading(int section, string name, bool expanded)
        {
            var g = groups[section];
            int height = headerHeight + (g.Count == 0 ? Pixels(34) : 0);
            var band = new Border { Width = rail.Width, Height = height / unit };
            AutomationProperties.SetName(band, name + " · " + g.Total);
            Canvas.SetTop(band, g.Top / unit); rail.Children.Add(band);
            var tone = section == Pins ? Theme.AccentText : section == Frequent || section == Recent ? HistoryInk : CatalogueInk;
            var ink = layout.Light ? tone.Light : tone.Dark;
            var text = layout.Light ? Theme.Text.Light : Theme.Text.Dark;
            var dim = layout.Light ? Theme.SubText.Light : Theme.SubText.Dark;
            string glyph = section == Pins ? "\uE718" : section == Frequent ? "\uE81C" : section == Recent ? "\uE8A5" : "\uE80A";
            string action = expanded ? "Свернуть" : "Показать все";
            double k = unit, inset = (Full ? 6 : 1) * k, mid = headerHeight / 2.0;
            double right = layout.Grid.Width - inset - 5 * k, buttonWidth = (expanded ? 104 : 124) * k;
            var buttonRect = new Rect(right - buttonWidth, mid - (Full ? 15 : 13) * k, buttonWidth, (Full ? 30 : 26) * k);
            Button more = null;
            void Draw(bool repaint)
            {
                var art = new DrawingGroup();
                using (var dc = art.Open())
                {
                    void Write(string value, double left, double size, Brush brush, bool symbol = false, bool center = false, double y = 0)
                    {
                        var line = new MacLine(value, symbol ? Theme.Icons : Theme.Font, size * k,
                            symbol ? FontWeights.Normal : FontWeights.SemiBold, brush, 0, scale: k);
                        line.Draw(dc, new Point(Math.Round(left - (center ? line.Width * .5 : 0)),
                            Math.Round((y > 0 ? y : mid) - line.Height * .5)), directGlyphs: true);
                    }
                    var c = ink.Color;
                    dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, layout.Grid.Width, height));
                    dc.DrawRoundedRectangle(Theme.Frozen((byte)(layout.Light ? 20 : 26), c.R, c.G, c.B), null,
                        new Rect(inset, 2 * k, layout.Grid.Width - 2 * inset, headerHeight - 4 * k), 11 * k, 11 * k);
                    double x = inset + (Full ? 14 : 11) * k;
                    Write(glyph, x, Full ? 18 : 16, ink, true);
                    x += (Full ? 28 : 25) * k;
                    var title = PadArt.Text(name, (Full ? 19 : 16) * k, text, FontWeights.SemiBold, 0, k);
                    title.Draw(dc, new Point(Math.Round(x), Math.Round(mid - title.Height * .5)), directGlyphs: true);
                    if (g.Total > 0)
                    {
                        x += title.Width + 9 * k;
                        var total = g.Total.ToString();
                        double width = (14 + total.Length * (Full ? 8.5 : 7.5)) * k;
                        dc.DrawRoundedRectangle(Theme.Frozen(27, c.R, c.G, c.B), null,
                            new Rect(x, mid - 9 * k, width, 18 * k), 9 * k, 9 * k);
                        Write(total, x + width * .5, Full ? 14 : 12, ink, center: true);
                    }
                    if (more != null)
                    {
                        byte alpha = (byte)(more.IsPressed ? 57 : more.IsMouseOver ? 40 : layout.Light ? 17 : 23);
                        dc.DrawRoundedRectangle(layout.Light ? Theme.Frozen(alpha, 0, 0, 0) : Theme.Frozen(alpha, 255, 255, 255),
                            null, buttonRect, 12 * k, 12 * k);
                        Write(action, buttonRect.Left + (buttonWidth - 16 * k) / 2, Full ? 13.5 : 12.5, text, center: true);
                        Write(expanded ? "\uE70E" : "\uE70D", right - 15 * k, 10, dim, true, true);
                    }
                    if (g.Count == 0) Write(Empty(section), inset + 12 * k, Full ? 14 : 13, dim, y: headerHeight + 16 * k);
                }
                art.Freeze(); g.Art = art; g.Height = height;
                band.Background = new DrawingBrush(art);
                if (repaint && stage != null)
                {
                    try { stage.Section(section, g.Top, height, art); }
                    catch (Exception e) { WithoutGpu(e); PositionRows(scroll); }
                }
            }
            if (g.More)
            {
                more = new Button { Width = buttonWidth / k, Height = buttonRect.Height / k, Opacity = 0,
                    Focusable = false, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, inset / k + 5, 0) };
                band.Child = more;
                AutomationProperties.SetName(more, action + " · " + name);
                more.Click += delegate { ToggleGroup(section); };
                more.MouseEnter += delegate { if (band.Parent == rail) Draw(true); };
                more.MouseLeave += delegate { if (band.Parent == rail) Draw(true); };
                more.IsMouseCaptureWithinChanged += delegate { if (band.Parent == rail) Draw(true); };
            }
            Draw(false);
        }
        void AddGroup(int section, string name, List<Cell> entries, int rows, bool expanded)
        {
            var g = groups[section];
            if (section != Pins) contentHeight += layout.SectionGap;
            g.Top = contentHeight; g.First = cells.Count; g.Total = entries.Count;
            g.More = rows > 0 && g.Total > rows * layout.Cols;
            g.Count = g.More && !expanded ? rows * layout.Cols : g.Total;
            Heading(section, name, expanded);
            contentHeight += headerHeight;
            if (g.Count == 0) contentHeight += Pixels(34);
            for (int i = 0; i < g.Count; i++)
            {
                int column = i % layout.Cols;
                if (column == 0)
                {
                    rowFirst.Add(cells.Count); rowTops.Add(contentHeight);
                    contentHeight += layout.CellH;
                }
                var c = entries[i];
                c.Index = cells.Count; c.Row = rowTops.Count - 1; c.Column = column;
                cells.Add(c); displayed.Add(c.App ?? FolderArt(c.Pin));
            }
            while (displayed.Count % layout.Cols != 0) displayed.Add(Gap);
            g.Bottom = contentHeight;
        }
        void NoGroup(int section)
        {
            var g = groups[section]; g.Top = g.Bottom = contentHeight; g.First = cells.Count; g.Count = g.Total = g.Height = 0; g.More = false; g.Art = null;
        }
        // Preserve the visible item if imports, icon updates or the "frequent" worker
        // finish while the user is reading a different part of the list.
        sealed class Bookmark { public Cell Item; public double Fraction; }
        Bookmark Anchor()
        {
            if (scroll == 0 || rowTops.Count == 0) return null;
            int row = FirstRow(scroll);
            return new Bookmark { Item = cells[rowFirst[row]], Fraction = (scroll - rowTops[row]) / (double)layout.CellH };
        }
        Cell Equivalent(Cell old)
        {
            if (old == null || old.View != null) return null;
            return cells.FirstOrDefault(c => c.Where == old.Where && (old.App == null ? old.Pin == c.Pin : c.App != null && old.App.Id == c.App.Id));
        }
        void Restore(Bookmark mark)
        {
            var c = mark != null ? Equivalent(mark.Item) : null;
            if (c != null) ScrollTo(rowTops[c.Row] + (int)Math.Round(mark.Fraction * layout.CellH), false);
        }
        void ToggleGroup(int section)
        {
            if (down || dragging || !groups[section].More) return;
            StopScroll(); box.Focus();
            if (section == Recent) expandedFiles = !expandedFiles; else expandedUsed = !expandedUsed;
            int y = Math.Min(scroll, groups[section].Top);
            RefreshGrid(false); ScrollTo(y, false);
        }
        void RevealPin(string id)
        {
            var c = cells.FirstOrDefault(x => x.Where == "pin" && x.App != null && x.App.Id == id);
            if (c != null) FocusCell(c);
        }
        void RefreshGrid(bool preserve)
        {
            var anchor = preserve ? Anchor() : null;
            var old = chosen;
            StopScroll();
            if (open == null) chosen = null;
            cells.Clear(); displayed.Clear(); rowTops.Clear(); rowFirst.Clear(); contentHeight = 0;
            if (rail.Children.Count > 2) rail.Children.RemoveRange(2, rail.Children.Count - 2);
            var pins = new List<Cell>();
            visiblePins = StartPins.List; visibleUsed = usedList; visibleFiles = fileList; visibleNew = StartNew.Count; visibleWith = With;
            if (visiblePins != null) foreach (var pin in visiblePins)
            {
                AppEntry app = null;
                if (pin.IsFolder ? !pin.Items.Any(known.ContainsKey) : !known.TryGetValue(pin.Id, out app)) continue;
                pins.Add(new Cell { App = app, Pin = pin, Where = "pin" });
            }
            AddGroup(Pins, "Закреплённые", pins, 0, true);
            if (WithUsed) AddGroup(Frequent, "Частые", usedList == null ? new List<Cell>() :
                usedList.Select(a => new Cell { App = a, Where = "used" }).ToList(), 1, expandedUsed); else NoGroup(Frequent);
            if (WithFiles) AddGroup(Recent, "Недавние", fileList == null ? new List<Cell>() :
                fileList.Select(a => new Cell { App = a, Where = "recent" }).ToList(), 1, expandedFiles); else NoGroup(Recent);
            AddGroup(All, "Все программы", shown.OrderBy(a => a.New ? 0 : 1).Select(a => new Cell { App = a, Where = "all" }).ToList(), 0, true); // new ones first
            rail.Height = contentHeight / unit;
            updatingBar = true; bar.Maximum = Limit; bar.Visibility = Limit > 0 ? Visibility.Visible : Visibility.Hidden; updatingBar = false;
            if (preserve && open == null) chosen = Equivalent(old);
            if (anchor != null)
            {
                var c = Equivalent(anchor.Item);
                if (c != null) scroll = rowTops[c.Row] + (int)Math.Round(anchor.Fraction * layout.CellH);
            }
            Repaint();
        }
        void RefreshIcons()
        {
            // AppIndex updates icons in batches. The tiles reference the entries directly,
            // except for the folders, which contain composites of their children's icons.
            for (int i = 0; i < groups[Pins].Count; i++)
            {
                var c = cells[i];
                if (c.App == null) displayed[DrawIndex(c)] = FolderArt(c.Pin);
            }
            Repaint();
        }
        void Repaint()
        {
            revision++;
            software.Children.Clear(); rasters.Clear();
            Present();
        }
        void Present()
        {
            if (stage != null)
            {
                try
                {
                    stage.SetItems(displayed, "", AppIndex.Loaded, revision, rowTops: rowTops);
                    for (int i = 0; i < groups.Length; i++) if (groups[i].Art == null) stage.NoSection(i); else stage.Section(i, groups[i].Top, groups[i].Height, groups[i].Art);
                    rail.Opacity = 0;
                    stage.Catalogue(!filtered);
                }
                catch (Exception e) { WithoutGpu(e); }
            }
            ScrollTo(scroll, false);
            Mark();
        }
        void Mark()
        {
            if (layout == null) return;
            if (stage != null)
            {
                try { stage.Select(DrawIndex(chosen), dragging || panning ? -1 : DrawIndex(pressed)); return; }
                catch (Exception e) { WithoutGpu(e); PositionRows(scroll); }
            }
            hover.Visibility = DrawIndex(chosen) < 0 ? Visibility.Hidden : Visibility.Visible;
            if (hover.Visibility != Visibility.Visible) return;
            var tone = chosen == pressed && !dragging && !panning ? Theme.Pressed : Theme.Hover;
            hover.Background = layout.Light ? tone.Light : tone.Dark;
            Rect r = layout.CellAt(chosen.Column);
            Canvas.SetLeft(hover, r.X / unit); Canvas.SetTop(hover, (rowTops[chosen.Row] + r.Y) / unit);
            hover.Width = r.Width / unit; hover.Height = r.Height / unit;
        }
        // Keep just the visible rows and a small margin in the software fallback.
        void Raster(int first, int last)
        {
            first = Math.Max(0, first - 1); last = Math.Min(last + 1, rowTops.Count - 1);
            foreach (var i in rasters.Keys.Where(i => i < first || i > last).ToArray())
            { software.Children.Remove(rasters[i]); rasters.Remove(i); }
            for (int i = first; i <= last; i++)
            {
                if (rasters.ContainsKey(i)) continue;
                var art = new DrawingGroup();
                using (var dc = art.Open())
                {
                    dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, layout.Grid.Width, layout.CellH));
                    PadArt.Page(dc, layout, displayed, i, "");
                }
                var image = new Image { Source = new DrawingImage(art), Stretch = Stretch.Fill, Width = rail.Width, Height = layout.CellH / unit };
                Canvas.SetTop(image, rowTops[i] / unit); software.Children.Add(image); rasters.Add(i, image);
            }
        }
        int FirstRow(int y)
        {
            if (rowTops.Count == 0) return 0;
            int i = rowTops.BinarySearch(y - layout.CellH + 1);
            return Math.Min(rowTops.Count - 1, i < 0 ? ~i : i);
        }
        void PositionRows(int y)
        {
            scroll = y; lift.Y = -y / unit;
            updatingBar = true; bar.Value = y; updatingBar = false;
            int first = FirstRow(y), last = first - 1;
            while (last + 1 < rowTops.Count && rowTops[last + 1] < y + layout.Grid.Height) last++;
            middleRow = (first + last) / 2;
            if (stage != null)
            {
                try { stage.ScrollRows(y, first, last); return; }
                catch (Exception e) { WithoutGpu(e); }
            }
            Raster(first, last);
        }
        void StopScroll()
        {
            if (scrolling.IsRunning) { scrolling.Stop(); CompositionTarget.Rendering -= ScrollFrame; }
            scrollTo = scroll;
        }
        void ScrollTo(int y, bool animate = true)
        {
            StopScroll();
            scrollTo = Math.Min(Limit, Math.Max(0, y));
            if (!animate || !Motion.Enabled || !IsOpen || scroll == scrollTo || Math.Abs(scrollTo - scroll) > layout.Grid.Height)
            { PositionRows(scrollTo); return; }
            scrollFrom = scroll; scrolling.Restart(); CompositionTarget.Rendering += ScrollFrame;
        }
        void ScrollFrame(object sender, EventArgs e)
        {
            double t = Math.Min(1, scrolling.Elapsed.TotalMilliseconds / 155);
            int y = scrollFrom + (int)Math.Round((scrollTo - scrollFrom) * Theme.EaseOut(t));
            if (y != scroll) PositionRows(y);
            if (t >= 1) StopScroll();
        }
        void FocusCell(Cell cell)
        {
            int top = rowTops[cell.Row], bottom = top + layout.CellH;
            int y = top < scrollTo ? top : bottom > scrollTo + layout.Grid.Height ? bottom - layout.Grid.Height : scrollTo;
            if (top <= headerHeight) y = 0;
            if (y != scrollTo) ScrollTo(y);
            Choose(cell, true);
        }
    }
}
