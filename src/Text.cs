// Text for our panels. The Mac font on this PC is SF Pro Display, the cut for large headings: its letters stand so close that small
// text sticks together. A Mac spaces it out at small sizes; WPF has no setting for that, so the letters are placed here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace MacShell
{
    // Laid out once, drawn many times. Width and height are known after creation.
    public class MacLine
    {
        class Part { public Face Emoji; public Geometry Shape; public double At, Low, For; public GlyphTypeface Face; public ushort[] Glyphs; public double[] Steps; public double X; }
        class Row { public readonly List<Part> Parts = new List<Part>(); public double Width; }
        readonly List<Row> rows = new List<Row>(); readonly FormattedText plain; readonly Brush brush; readonly double size, line, rise;
        public double Width { get; private set; } public double Height { get; private set; } public double WidthIncludingTrailingWhitespace { get; private set; }

        internal bool Trimmed { get; private set; }

        struct FaceKey { public string Family; public int Weight; }
        // Shared with the icon workers. Cache font metrics only, never application titles or messages.
        sealed class Glyph
        {
            public readonly GlyphTypeface Face;
            public readonly ushort Index;
            public readonly double Width;
            public Glyph(GlyphTypeface face, ushort index) { Face = face; Index = index; Width = face.AdvanceWidths[index]; }
        }
        sealed class FontSet
        {
            readonly GlyphTypeface[] fonts;
            readonly Glyph[] common = new Glyph[384]; // ASCII and Cyrillic
            public readonly GlyphTypeface First;
            public readonly bool Display;
            public FontSet(GlyphTypeface[] fonts)
            {
                this.fonts = fonts; First = fonts.FirstOrDefault();
                Display = First != null && First.FamilyNames.Values.Any(n => n.StartsWith("SF Pro Display", StringComparison.OrdinalIgnoreCase));
            }
            public Glyph Find(char c)
            {
                int i = c < 128 ? c : c >= 0x400 && c < 0x500 ? c - 0x400 + 128 : -1;
                if (i >= 0)
                {
                    var cached = System.Threading.Volatile.Read(ref common[i]);
                    if (cached != null) return cached;
                }
                foreach (var font in fonts)
                {
                    ushort index; if (!font.CharacterToGlyphMap.TryGetValue(c, out index)) continue;
                    var g = new Glyph(font, index);
                    if (i >= 0) System.Threading.Volatile.Write(ref common[i], g);
                    return g;
                }
                return null;
            }
        }
        static readonly Dictionary<FaceKey, FontSet> faces = new Dictionary<FaceKey, FontSet>();
        static readonly string[] Spare = { "Segoe UI Variable Text", "Segoe UI", "Segoe UI Symbol" };
        // The first of the family's fonts that is installed, then the ones that fill in for missing characters.
        static FontSet Faces(FontFamily f, FontWeight w)
        {
            var key = new FaceKey { Family = f.Source, Weight = w.ToOpenTypeWeight() }; FontSet r; lock (faces) if (faces.TryGetValue(key, out r)) return r;
            var l = new List<GlyphTypeface>(); var known = new HashSet<string>(Fonts.SystemFontFamilies.Select(x => x.Source), StringComparer.OrdinalIgnoreCase);
            foreach (string n in f.Source.Split(',').Select(x => x.Trim()).Concat(Spare).Distinct())
            {
                GlyphTypeface g; if (known.Contains(n) && new Typeface(new FontFamily(n), FontStyles.Normal, w, FontStretches.Normal).TryGetGlyphTypeface(out g)) l.Add(g);
            }
            r = new FontSet(l.ToArray()); lock (faces) faces[key] = r; return r;
        }
        // What the text cut of the font has more than the heading cut, as a part of the size.
        static double Spacing(double size) { return size >= 22 ? 0 : size <= 11 ? 0.034 : 0.034 * (22 - size) / 11; }

        public MacLine(string text, FontFamily family, double size, FontWeight weight, Brush brush, double max = 0, bool wrap = false, bool cut = true, double high = 0, int most = int.MaxValue, double scale = 1, bool checkTip = false)
        {
            this.brush = brush; this.size = size; text = Emoji(Clean(text ?? "")); line = high > 0 ? high : Math.Ceiling(family.LineSpacing * size); rise = family.Baseline * size + (line - family.LineSpacing * size) / 2;
            var f = Faces(family, weight);
            // Emoji, right-to-left and joined scripts need the full layout of WPF.
            if (f.First == null || text.Any(c => c > 0x7F && !char.IsWhiteSpace(c) && !char.IsLowSurrogate(c) && (char.IsHighSurrogate(c) || (c >= 0x300 && c <= 0x36F) || (c >= 0x590 && c < 0x1100) || f.Find(c) == null)))
            {
                text = Restore(text); plain = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, new Typeface(family, FontStyles.Normal, weight, FontStretches.Normal), size, brush ?? Brushes.White, 1) { Trimming = cut || wrap ? TextTrimming.CharacterEllipsis : TextTrimming.None };
                if (checkTip && !wrap && max > 0) Trimmed = text.IndexOf('\n') >= 0 || plain.Width > max;
                if (max > 0) plain.MaxTextWidth = max; if (high > 0) plain.LineHeight = high;
                double full = checkTip && wrap && most < int.MaxValue ? plain.Height : 0;
                plain.MaxLineCount = wrap ? Math.Max(1, most) : max > 0 ? 1 : text.Count(c => c == '\n') + 1; if (full > plain.Height) Trimmed = true;
                Width = plain.Width; Height = Math.Ceiling(plain.Height); WidthIncludingTrailingWhitespace = plain.WidthIncludingTrailingWhitespace; return;
            }
            double add = f.Display ? Spacing(size / scale) * size : 0; // the size that is seen decides
            foreach (string s in text.Split('\n'))
            {
                char[] normalized = null;
                for (int j = 0; j < s.Length; j++) if (char.IsWhiteSpace(s[j]) && f.Find(s[j]) == null)
                {
                    if (normalized == null) normalized = s.ToCharArray();
                    normalized[j] = ' ';
                }
                Break(normalized == null ? s : new string(normalized), f, add, max > 0 ? max : double.PositiveInfinity, wrap, cut, most);
            }
            foreach (var r in rows) Width = Math.Max(Width, r.Width); Height = rows.Count * line;
        }
        // Without characters that are not meant to be seen, for which Windows' fonts have a frame with letters in it: control characters,
        // soft hyphens, marks without a width or of the direction of writing (Telegram puts U+2068 and U+2069 around names). What joins
        // the parts of an emoji, or letters of scripts that need it, stays. Halves of a pair that was cut in two go as well.
        internal static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return ""; bool plain = true; foreach (char c in s) if (c > 0x7E || c < 0x20) { plain = false; break; } if (plain) return s;
            var b = new System.Text.StringBuilder(s.Length); bool joined = s.Any(c => c >= 0x590 && c < 0x1100);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i]; if (char.IsHighSurrogate(c)) { if (i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])) { b.Append(c); b.Append(s[++i]); } continue; }
                if (c == '\t') b.Append(' '); else if (!char.IsLowSurrogate(c) && !Unseen(c, joined)) b.Append(c);
            }
            return b.ToString();
        }
        static bool Unseen(char c, bool joined)
        {
            if (c == '\n' || (c >= 0x600 && c <= 0x605) || c == 0x6DD || c == 0x70F || c == 0x8E2) return false; if (c == 0x200C) return !joined;
            return char.IsControl(c) || c == 0x34F || c == 0xFFFC || (c >= 0xFE00 && c <= 0xFE0D) || (c != 0x200D && char.GetUnicodeCategory(c) == UnicodeCategory.Format);
        }

        // An emoji in colour takes the place of one letter: the lower half of a pair, which never stands alone after Clean, and its number.
        // A single sign without colours is a letter like any other.
        class Face { public string Text; public ImageSource Picture; public FormattedText Ink; } // Ink: one without colours, for example a flag, which Windows writes as two letters
        List<Face> emoji; const double EmojiSide = EmojiInk.Side;
        string Emoji(string s)
        {
            bool any = false; foreach (char c in s) if (c > 0xA8 && (c < 0x400 || c >= 0x2000)) { any = true; break; } if (!any) return s;
            var b = new System.Text.StringBuilder(s.Length); bool? joined = null;
            for (int i = 0; i < s.Length;)
            {
                int n = ChatLabel.EmojiLength(s, i);
                if (n > 0 && (emoji == null || emoji.Count < 0x400)) { string e = s.Substring(i, n); var p = EmojiInk.Get(e); if (p != null || n > 2 || (n == 2 && e[1] != 0xFE0F)) { if (emoji == null) emoji = new List<Face>(); b.Append((char)(0xDC00 + emoji.Count)); emoji.Add(new Face { Text = e, Picture = p }); i += n; continue; } }
                n = Math.Max(n, char.IsSurrogatePair(s, i) ? 2 : 1);
                if (n == 1 && (s[i] == 0x200D || s[i] == 0xFE0E || s[i] == 0xFE0F))
                {
                    if (!joined.HasValue) joined = s.Any(c => c >= 0x590 && c < 0x1100);
                    if (!joined.Value) { i++; continue; }
                }
                b.Append(s, i, n == 2 && !char.IsSurrogate(s[i]) && s[i + 1] == 0xFE0F ? 1 : n); i += n;
            }
            return b.ToString();
        }
        // For the layout of WPF, which knows only whole pairs.
        string Restore(string s)
        {
            if (emoji == null) return s; var b = new System.Text.StringBuilder();
            for (int i = 0; i < s.Length; i++) if (char.IsHighSurrogate(s[i])) { b.Append(s[i]); if (i + 1 < s.Length) b.Append(s[++i]); } else if (char.IsLowSurrogate(s[i])) b.Append(emoji[s[i] - 0xDC00].Text); else b.Append(s[i]);
            return b.ToString();
        }
        static double Step(FontSet f, char c, double size, double add, out GlyphTypeface face, out ushort glyph)
        {
            if (char.IsLowSurrogate(c)) { face = null; glyph = 0; return EmojiSide * size + add; }
            var g = f.Find(c);
            if (g == null) { face = f.First; glyph = 0; return face.AdvanceWidths[0] * size + add; }
            face = g.Face; glyph = g.Index;
            return g.Width * size + (face == f.First ? add : 0);
        }
        void Break(string s, FontSet f, double add, double max, bool wrap, bool cut, int most)
        {
            if (rows.Count >= most) { Trimmed = true; return; } var w = new double[s.Length]; GlyphTypeface face; ushort glyph; for (int i = 0; i < s.Length; i++) w[i] = Step(f, s[i], size, add, out face, out glyph);
            if (!wrap) { WidthIncludingTrailingWhitespace = Math.Max(WidthIncludingTrailingWhitespace, w.Sum()); Fit(s, w, f, add, max, cut); return; }
            int from = 0;
            while (true)
            {
                if (rows.Count == most - 1) { Fit(s.Substring(from), w.Skip(from).ToArray(), f, add, max, true); return; } // the last line that has room
                double sum = 0; int end = from, space = -1;
                while (end < s.Length && (sum + w[end] <= max || s[end] == ' ' || end == from)) { sum += w[end]; if (s[end] == ' ') space = end; end++; }
                if (end < s.Length && space >= from) end = space + 1; // whole words
                Put(s.Substring(from, end - from).TrimEnd(), f, add); from = end; if (from >= s.Length) return;
            }
        }
        void Fit(string s, double[] w, FontSet f, double add, double max, bool cut)
        {
            if (!cut || w.Sum() <= max + 0.5) { Put(s, f, add); return; }
            GlyphTypeface face; ushort glyph; double room = max - Step(f, '\u2026', size, add, out face, out glyph); int n = 0; while (n < s.Length && room >= w[n]) room -= w[n++];
            Trimmed = true; Put(s.Substring(0, n).TrimEnd() + "\u2026", f, add);
        }
        void Put(string s, FontSet f, double add)
        {
            var r = new Row(); rows.Add(r); var g = new List<ushort>(); var st = new List<double>(); GlyphTypeface now = null; double start = 0, x = 0;
            Action flush = delegate { if (g.Count > 0) r.Parts.Add(new Part { Face = now, Glyphs = g.ToArray(), Steps = st.ToArray(), X = start }); g.Clear(); st.Clear(); start = x; };
            foreach (char c in s)
            {
                GlyphTypeface face; ushort glyph; double w = Step(f, c, size, add, out face, out glyph);
                if (face == null) { flush(); r.Parts.Add(new Part { Emoji = emoji[c - 0xDC00], X = x }); x += w; start = x; now = null; continue; }
                if (face != now) { flush(); now = face; }
                g.Add(glyph); st.Add(w); x += w;
            }
            flush(); r.Width = Math.Max(0, x - (s.Length > 0 ? add : 0));
        }
        // room and align: for several lines side by side in a wider box. px: device pixels per unit, the base line stands on a whole one.
        public void Draw(DrawingContext dc, Point p, Brush other = null, double room = 0, TextAlignment align = TextAlignment.Left, double px = 1, bool directGlyphs = false)
        {
            if (plain != null) { if (plain.PixelsPerDip != px) plain.PixelsPerDip = px; plain.SetForegroundBrush(other ?? brush ?? Brushes.White); if (room > 0) p.X += Math.Max(0, room - plain.Width) * (align == TextAlignment.Center ? 0.5 : align == TextAlignment.Right ? 1 : 0); dc.DrawText(plain, p); return; }
            double y = p.Y + rise;
            foreach (var r in rows)
            {
                double x = p.X + (room > 0 ? (room - r.Width) * (align == TextAlignment.Center ? 0.5 : align == TextAlignment.Right ? 1 : 0) : 0); x = Math.Round(x * px) / px;
                foreach (var t in r.Parts) if (t.Emoji != null)
                {
                    if (t.Emoji.Picture == null)
                    {
                        double most = EmojiSide * size; var k = t.Emoji.Ink; if (k == null) t.Emoji.Ink = k = new FormattedText(t.Emoji.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(EmojiInk.Font, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), size, Brushes.White, 1);
                        if (k.PixelsPerDip != px) k.PixelsPerDip = px; k.SetForegroundBrush(other ?? brush ?? Brushes.White); dc.DrawText(k, new Point(x + t.X + (most - k.Width) / 2, y - k.Baseline)); continue;
                    }
                    // Around the middle of a capital letter. The picture is made larger than it is shown.
                    double side = EmojiSide * size, top = Math.Round((y - 0.36 * size - side / 2) * px) / px; var g = new DrawingGroup(); RenderOptions.SetBitmapScalingMode(g, BitmapScalingMode.HighQuality);
                    g.Children.Add(new ImageDrawing(t.Emoji.Picture, new Rect(Math.Round((x + t.X) * px) / px, top, side, side))); g.Freeze(); dc.DrawDrawing(g);
                }
                else Letters(dc, other ?? brush, t, x + t.X, Math.Round(y * px) / px, px, directGlyphs);
                y += line;
            }
        }
        // Windows smooths small letters only from left to right: round ones get steps at the top and at the bottom and look squashed.
        // As shapes they are smooth in both directions, like on a Mac, which also makes them a trace bolder. Signs are made of straight
        // lines and stay as they are, and so do large letters, which Windows smooths well.
        // A full grid rasterized to a bitmap can use the glyph cache instead of building
        // and stroking hundreds of outlines. The advance widths and line breaks stay the same.
        void Letters(DrawingContext dc, Brush b, Part t, double x, double y, double px, bool directGlyphs)
        {
            if (directGlyphs || size * px >= 26 || Signs(t.Face)) { dc.DrawGlyphRun(b, Run(t, x, y, px)); return; }
            // A moving label keeps the same outline. Changing DPI, unlike translation, needs a new run.
            if (t.Shape == null || t.For != px) { var g = Run(t, x, y, px).BuildGeometry(); if (g.CanFreeze) g.Freeze(); t.Shape = g; t.At = x; t.Low = y; t.For = px; }
            bool moved = t.At != x || t.Low != y;
            if (moved) dc.PushTransform(new TranslateTransform(x - t.At, y - t.Low));
            dc.DrawGeometry(b, Edge(b, px), t.Shape);
            if (moved) dc.Pop();
        }
        GlyphRun Run(Part t, double x, double y, double px) { return new GlyphRun(t.Face, 0, false, size, (float)px, t.Glyphs, new Point(x, y), t.Steps, null, null, null, null, null, null); }
        static readonly Dictionary<GlyphTypeface, bool> signs = new Dictionary<GlyphTypeface, bool>();
        static bool Signs(GlyphTypeface f) { bool r; lock (signs) if (signs.TryGetValue(f, out r)) return r; r = f.Symbol || f.FamilyNames.Values.Any(n => n.Contains("Icons") || n.Contains("MDL2")); lock (signs) signs[f] = r; return r; }
        Pen edge; double edgeScale;
        Pen Edge(Brush b, double px)
        {
            if (edge != null && edge.Brush == b && edgeScale == px) return edge;
            var s = b as SolidColorBrush; if (s == null) return null; var c = s.Color; bool pale = c.R * 0.3 + c.G * 0.59 + c.B * 0.11 > 128;
            var p = new Pen(b, (pale ? 0.24 : 0.1) / px) { LineJoin = PenLineJoin.Round };
            if (s.IsFrozen) { p.Freeze(); edge = p; edgeScale = px; }
            return p;
        }
    }

    // Takes the place of TextBlock: same property names, same inheritance of font and colour.
    public class MacText : FrameworkElement
    {
        static readonly FrameworkPropertyMetadataOptions Both = FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, Down = Both | FrameworkPropertyMetadataOptions.Inherits;
        public static readonly DependencyProperty TextProperty = DependencyProperty.Register("Text", typeof(string), typeof(MacText), new FrameworkPropertyMetadata("", Both));
        public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(SystemFonts.MessageFontFamily, Down));
        public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(13.0, Down));
        public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(FontWeights.Normal, Down));
        public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(Brushes.Black, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));
        public static readonly DependencyProperty TextWrappingProperty = TextBlock.TextWrappingProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(TextWrapping.NoWrap, Both));
        public static readonly DependencyProperty TextTrimmingProperty = TextBlock.TextTrimmingProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(TextTrimming.None, Both));
        public static readonly DependencyProperty TextAlignmentProperty = Block.TextAlignmentProperty.AddOwner(typeof(MacText), new FrameworkPropertyMetadata(TextAlignment.Left, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));
        public string Text { get { return (string)GetValue(TextProperty); } set { SetValue(TextProperty, value); } }
        public FontFamily FontFamily { get { return (FontFamily)GetValue(FontFamilyProperty); } set { SetValue(FontFamilyProperty, value); } }
        public double FontSize { get { return (double)GetValue(FontSizeProperty); } set { SetValue(FontSizeProperty, value); } }
        public FontWeight FontWeight { get { return (FontWeight)GetValue(FontWeightProperty); } set { SetValue(FontWeightProperty, value); } }
        public Brush Foreground { get { return (Brush)GetValue(ForegroundProperty); } set { SetValue(ForegroundProperty, value); } }
        public TextWrapping TextWrapping { get { return (TextWrapping)GetValue(TextWrappingProperty); } set { SetValue(TextWrappingProperty, value); } }
        public TextTrimming TextTrimming { get { return (TextTrimming)GetValue(TextTrimmingProperty); } set { SetValue(TextTrimmingProperty, value); } }
        public TextAlignment TextAlignment { get { return (TextAlignment)GetValue(TextAlignmentProperty); } set { SetValue(TextAlignmentProperty, value); } }

        public double LineHeight { get; set; } // 0: what the font asks for
        // Opt in only where a full label is safe to show. Keep explicit tips on parent controls intact.
        public bool TipWhenTrimmed { get; set; }
        // WPF can alternate between the constraint and the arranged width on every layout pass.
        // Retain those two widths locally, including the outlines for the last rendered line.
        MacLine now, previous; double room = -1, previousRoom;
        double lastLineHeight; bool lastTip;
        protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
        {
            var p = e.Property;
            if (p == TextProperty || p == FontFamilyProperty || p == FontSizeProperty || p == FontWeightProperty ||
                p == TextWrappingProperty || p == TextTrimmingProperty || p == MaxHeightProperty)
                now = previous = null;
            base.OnPropertyChanged(e);
        }
        MacLine Lay(double max)
        {
            bool wrap = TextWrapping != TextWrapping.NoWrap, cut = !wrap && TextTrimming != TextTrimming.None; if (double.IsInfinity(max) || (!wrap && !cut)) max = 0;
            if (LineHeight != lastLineHeight || TipWhenTrimmed != lastTip) { now = previous = null; lastLineHeight = LineHeight; lastTip = TipWhenTrimmed; }
            if (now != null && room == max) return now;
            var cached = previousRoom == max ? previous : null;
            previous = now; previousRoom = room;
            now = cached ?? new MacLine(Text, FontFamily, FontSize, FontWeight, null, max, wrap, cut, LineHeight, wrap && !double.IsInfinity(MaxHeight) ? Math.Max(1, (int)((MaxHeight + 0.5) / (LineHeight > 0 ? LineHeight : Math.Ceiling(FontFamily.LineSpacing * FontSize)))) : int.MaxValue, checkTip: TipWhenTrimmed);
            room = max;
            return now;
        }
        protected override Size MeasureOverride(Size a) { var t = Lay(a.Width); double w = Math.Ceiling(t.Width); return new Size(TextWrapping == TextWrapping.NoWrap && TextTrimming == TextTrimming.None ? w : Math.Min(a.Width, w), Math.Min(a.Height, t.Height)); }
        protected override Size ArrangeOverride(Size a)
        {
            var t = Lay(a.Width + 0.5); if (TipWhenTrimmed) ToolTip = t.Trimmed ? Text : null; return a;
        }
        protected override void OnRender(DrawingContext dc)
        {
            // TextAlignment only matters when the element is wider than its text.
            Lay(ActualWidth + 0.5).Draw(dc, new Point(0, 0), Foreground, ActualWidth, TextAlignment, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        }
        protected override HitTestResult HitTestCore(PointHitTestParameters p) { return new PointHitTestResult(this, p.HitPoint); }
        protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() { return new Peer(this); }
        class Peer : System.Windows.Automation.Peers.FrameworkElementAutomationPeer
        {
            public Peer(MacText t) : base(t) { }
            protected override string GetNameCore() { string s = base.GetNameCore(); return string.IsNullOrEmpty(s) ? ((MacText)Owner).Text : s; }
            protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() { return System.Windows.Automation.Peers.AutomationControlType.Text; }
        }
    }
}
