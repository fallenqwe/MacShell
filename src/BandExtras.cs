// What programs put on their button in the taskbar besides the progress: a small picture on the icon (how many letters, "do not disturb")
// and up to seven buttons below the picture of the window (pause, next). Windows' own component sends both to the window that
// TaskbandHWND names (Tray.cs). A number travels in the message; anything longer in a piece of shared memory, whose handle is written into the name of an atom.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace MacShell
{
    class BandButton
    {
        public int Id, Flags; public string Tip = ""; public BitmapSource Icon; public bool Plain; // Plain: of one colour, so it can take ours
        public bool Off { get { return (Flags & 1) != 0; } } public bool Closes { get { return (Flags & 2) != 0; } } public bool Hidden { get { return (Flags & 8) != 0; } } public bool Still { get { return (Flags & 0x10) != 0; } }
    }

    static partial class TaskBand
    {
        internal const uint Overlay = 0x44F, OverlayText = 0x455, Add = 0x44C, Update = 0x44D, Images = 0x44E, Tip = 0x450; const int Most = 7, Room = 540;
        internal static readonly uint[] Extra = { Add, Update, Images, Overlay, Tip, OverlayText };
        static readonly Dictionary<IntPtr, BitmapSource> marks = new Dictionary<IntPtr, BitmapSource>(); static readonly Dictionary<IntPtr, List<BandButton>> bars = new Dictionary<IntPtr, List<BandButton>>(); static readonly Dictionary<IntPtr, List<BitmapSource>> lists = new Dictionary<IntPtr, List<BitmapSource>>();
        static readonly Dictionary<IntPtr, string> counts = new Dictionary<IntPtr, string>(); static readonly HashSet<IntPtr> heard = new HashSet<IntPtr>(); // heard: written to the log once for each window, never the words
        // The number that the picture shows, if the program has said it in words too (for screen readers). Then it can be drawn sharp at any size.
        public static string CountOf(IntPtr h) { lock (all) { string s; return marks.ContainsKey(h) && counts.TryGetValue(h, out s) ? s : null; } }
        // "10 unread notifications", "Непрочитанных: 5". Anything that could be a time, a share or two numbers stays a picture.
        internal static string Number(string s)
        {
            s = (s ?? "").Trim(); if (Regex.Matches(s, @"\d+").Count != 1) return null;
            const string units = @"ms|s|m|h|hrs?|d|wks?|mos?|yrs?|sec\w*|min\w*|hours?|days?|weeks?|months?|years?|мс|с|м|ч|д|г|сек\w*|мин\w*|час\w*|дн\w*|день|нед|недел\w*|мес|месяц\w*|год\w*|лет";
            var m = Regex.Match(s, @"^\(?(\d{1,6}\+?)\)?(?:$|\s+(?!(?:" + units + @")\b)\p{L})", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant); if (!m.Success) m = Regex.Match(s, @"^[^\d]*(?::\s*|\()(\d{1,6}\+?)\)?$");
            if (!m.Success) return null; string n = m.Groups[1].Value.TrimStart('0'); return n.Length == 0 || n == "+" ? null : n.TrimEnd('+').Length > 3 ? "999+" : n;
        }
        // Telegram counts muted chats too, unless told otherwise, and says so by colour alone: its number is grey while every unread message is in a muted chat.
        // grey: now. silent: it has been, so muted chats are in the red number as well.
        static readonly HashSet<IntPtr> grey = new HashSet<IntPtr>(), silent = new HashSet<IntPtr>(); static readonly HashSet<string> mutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "telegram", "ayugram", "64gram", "kotatogram" };
        internal static bool Mutes(string exe) { return exe != null && mutes.Contains(System.IO.Path.GetFileNameWithoutExtension(exe)); }
        internal static bool Heard(IntPtr h) { lock (all) return heard.Contains(h); }
        // The picture on the icon of a program. count: a number to draw instead, or "" for a dot without one.
        internal static BitmapSource Mark(string exe, IEnumerable<IntPtr> windows, out string count)
        {
            count = null; bool mutes = Mutes(exe);
            foreach (var h in windows)
            {
                var b = MarkOf(h); if (b == null) continue; bool now, ever; lock (all) { now = grey.Contains(h); ever = silent.Contains(h); }
                if (mutes && now) continue; count = mutes && ever ? "" : CountOf(h); return b;
            }
            return null;
        }
        // Without any colour. The white digits do not count.
        internal static bool Grey(BitmapSource b)
        {
            int w = b.PixelWidth, h = b.PixelHeight, seen = 0; if (w > 128 || h > 128) return false; var p = new byte[w * h * 4]; b.CopyPixels(p, w * 4, 0);
            for (int i = 0; i < p.Length; i += 4)
            {
                if (p[i + 3] < 160) continue; seen++;
                if (Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])) - Math.Min(p[i], Math.Min(p[i + 1], p[i + 2])) > 40) return false;
            }
            return seen > 0;
        }
        public static BitmapSource MarkOf(IntPtr h) { lock (all) { BitmapSource b; return marks.TryGetValue(h, out b) ? b : null; } }
        // The list is replaced and never changed, so it can be compared.
        public static List<BandButton> ButtonsOf(IntPtr h) { lock (all) { List<BandButton> b; return bars.TryGetValue(h, out b) ? b : null; } }
        // Run with the tray's sweep. After an overlay is cleared only its history may remain.
        internal static void Tidy()
        {
            lock (all)
            {
                if (all.Count + marks.Count + bars.Count + lists.Count + counts.Count + heard.Count + grey.Count + silent.Count == 0) return;
                foreach (var h in all.Keys.Concat(marks.Keys).Concat(bars.Keys).Concat(lists.Keys).Concat(counts.Keys).Concat(heard).Concat(grey).Concat(silent).Distinct().Where(k => !Native.IsWindow(k)).ToList())
                { all.Remove(h); marks.Remove(h); bars.Remove(h); lists.Remove(h); counts.Remove(h); heard.Remove(h); grey.Remove(h); silent.Remove(h); }
            }
        }

        // From the thread of the tray.
        public static void TakeExtra(uint m, IntPtr window, IntPtr l, Dispatcher ui)
        {
            if (m == Overlay)
            {
                BitmapSource b = null; if (l != IntPtr.Zero) try { b = Picture(l); } finally { DestroyIcon(l); } // the copy was made for us
                bool pale = b != null && Grey(b);
                lock (all) { if (pale) { grey.Add(window); silent.Add(window); } else grey.Remove(window); if (b == null) { counts.Remove(window); if (!marks.Remove(window)) return; } else marks[window] = b; }
                Tell(ui); return;
            }
            if (m == OverlayText) // always right after the picture, nothing if there are no words; from 16, up to a zero
            {
                var w = l == IntPtr.Zero ? null : Shared(l); string s = null; if (w != null && w.Length > 18) { s = Encoding.Unicode.GetString(w, 16, Math.Min(w.Length - 16, 1024) & ~1); int end = s.IndexOf('\0'); if (end >= 0) s = s.Substring(0, end); }
                s = Number(s); lock (all) { BitmapSource p; if (marks.TryGetValue(window, out p) && heard.Add(window)) Log.Write("dock: a mark of " + p.PixelWidth + " px, " + (w == null ? "no words" : s == null ? "words without a number" : "a number in words") + (grey.Contains(window) ? ", grey" : "")); string was; counts.TryGetValue(window, out was); if (was == s) return; if (s == null) counts.Remove(window); else counts[window] = s; } Tell(ui); return;
            }
            if (l == IntPtr.Zero) return; var d = Shared(l); if (d == null || m == Tip) return;
            if (m == Images) { var p = Strip(d); if (p != null) lock (all) lists[window] = p; return; }
            List<BandButton> old; List<BitmapSource> images; lock (all) { bars.TryGetValue(window, out old); lists.TryGetValue(window, out images); } if (m == Add && old != null) return; // they are added once, as in Windows
            var now = Merge(old, d, images); if (now == null) return; lock (all) bars[window] = now; Tell(ui);
        }
        static void Tell(Dispatcher ui)
        {
            if (System.Threading.Interlocked.Exchange(ref told, 1) != 0) return;
            ui.BeginInvoke(DispatcherPriority.Background, new Action(delegate { System.Threading.Interlocked.Exchange(ref told, 0); if (Changed != null) Changed(); }));
        }

        // From 16: how many; from 20 for each: which fields count, number, place in the image list, icon, 260 characters, flags.
        internal static List<BandButton> Merge(List<BandButton> old, byte[] d, List<BitmapSource> images)
        {
            if (d.Length < 20) return null; int n = BitConverter.ToInt32(d, 16); if (n < 1 || n > Most || d.Length < 20 + n * Room) return null;
            var l = old == null ? new List<BandButton>() : old.ToList();
            for (int i = 0; i < n; i++)
            {
                int o = 20 + i * Room, mask = BitConverter.ToInt32(d, o), id = BitConverter.ToInt32(d, o + 4), at = l.FindIndex(x => x.Id == id); if (at < 0 && old != null) continue; // only those that were added can change
                var was = at < 0 ? new BandButton { Id = id } : l[at]; var b = new BandButton { Id = id, Flags = was.Flags, Tip = was.Tip, Icon = was.Icon, Plain = was.Plain };
                if ((mask & 1) != 0) { int k = BitConverter.ToInt32(d, o + 8); if (images != null && k >= 0 && k < images.Count) b.Icon = images[k]; }
                if ((mask & 2) != 0) { var h = new IntPtr(BitConverter.ToInt32(d, o + 12)); b.Icon = h == IntPtr.Zero ? null : Picture(h); } // it belongs to the program, only that can destroy it
                if ((mask & 4) != 0) { string s = Encoding.Unicode.GetString(d, o + 16, 520); int end = s.IndexOf('\0'); b.Tip = end < 0 ? s : s.Substring(0, end); }
                if ((mask & 8) != 0) b.Flags = BitConverter.ToInt32(d, o + 536);
                b.Plain = b.Icon != null && OneColour(b.Icon); if (at < 0) l.Add(b); else l[at] = b;
            }
            return l;
        }
        internal static BitmapSource Picture(IntPtr icon)
        {
            try { var b = new CachedBitmap(new FormatConvertedBitmap(Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()), PixelFormats.Bgra32, null, 0), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); b.Freeze(); return b; }
            catch (Exception) { return null; } // the program has destroyed it already
        }
        // White signs, made for a dark taskbar, would be lost on a light plate.
        internal static bool OneColour(BitmapSource b)
        {
            int w = b.PixelWidth, h = b.PixelHeight, low = 255, high = 0; if (w > 128 || h > 128) return false; var p = new byte[w * h * 4]; b.CopyPixels(p, w * 4, 0);
            for (int i = 0; i < p.Length; i += 4)
            {
                if (p[i + 3] < 160) continue; int x = Math.Min(p[i], Math.Min(p[i + 1], p[i + 2])), y = Math.Max(p[i], Math.Max(p[i + 1], p[i + 2])); if (y - x > 24) return false;
                low = Math.Min(low, x); high = Math.Max(high, y); if (high - low > 70) return false;
            }
            return high >= low;
        }

        // ---------------------------------------------------------------- the shared memory
        // The name of the atom is 32 characters of six bits each: "MARC", 0, the handle (it is ours already), for whom.
        internal static bool Decode(string name, out long handle, out int pid)
        {
            handle = 0; pid = 0; if (name.Length != 32) return false; var b = new byte[24]; int bit = 0;
            foreach (char c in name) { int v = (c - 32) & 63; for (int i = 0; i < 6; i++, bit++) if ((v >> i & 1) != 0) b[bit >> 3] |= (byte)(1 << (bit & 7)); }
            if (Encoding.ASCII.GetString(b, 0, 4) != "MARC") return false; handle = BitConverter.ToInt64(b, 8); pid = BitConverter.ToInt32(b, 16); return true;
        }
        static readonly int me = System.Diagnostics.Process.GetCurrentProcess().Id;
        static byte[] Shared(IntPtr atom)
        {
            long a = atom.ToInt64(); if (a < 0xC000 || a > 0xFFFF) return null; var s = new StringBuilder(256); if (GlobalGetAtomName((ushort)a, s, 256) == 0) return null;
            long handle; int pid; if (!Decode(s.ToString(), out handle, out pid) || pid != me || handle <= 0) return null; var map = new IntPtr(handle); IntPtr p = MapViewOfFile(map, 4, 0, 0, IntPtr.Zero); if (p == IntPtr.Zero) return null; // not a piece of memory: not ours to close
            try { MEMORY i; if (VirtualQuery(p, out i, new IntPtr(Marshal.SizeOf(typeof(MEMORY)))) == IntPtr.Zero || i.State != 0x1000) return null; var d = new byte[(int)Math.Min(i.Size.ToInt64(), 1 << 20)]; Marshal.Copy(p, d, 0, d.Length); return d; }
            finally { UnmapViewOfFile(p); Native.CloseHandle(map); }
        }
        static List<BitmapSource> Strip(byte[] d)
        {
            int n = d.Length < 24 ? 0 : BitConverter.ToInt32(d, 16); if (n < 8 || n > d.Length - 20) return null;
            IntPtr m = Marshal.AllocHGlobal(n), list = IntPtr.Zero; IStream s = null;
            try
            {
                Marshal.Copy(d, 20, m, n); s = SHCreateMemStream(m, n); if (s == null) return null; list = ImageList_Read(s); if (list == IntPtr.Zero) return null; var l = new List<BitmapSource>();
                for (int i = 0, c = Math.Min(64, ImageList_GetImageCount(list)); i < c; i++) { IntPtr h = ImageList_GetIcon(list, i, 1); if (h == IntPtr.Zero) { l.Add(null); continue; } try { l.Add(Picture(h)); } finally { DestroyIcon(h); } }
                return l;
            }
            finally { if (list != IntPtr.Zero) ImageList_Destroy(list); if (s != null) Marshal.ReleaseComObject(s); Marshal.FreeHGlobal(m); }
        }

        // Programs put their buttons and pictures there when their button in the taskbar is made. Those that were open before us are told again.
        public static void Greet() { uint m = Native.RegisterWindowMessage("TaskbarButtonCreated"); if (m != 0) foreach (var w in Shell.Windows()) Native.PostMessage(w.Handle, m, IntPtr.Zero, IntPtr.Zero); }
        public static void Press(IntPtr window, BandButton b) { Shell.Claim(); uint pid; Native.GetWindowThreadProcessId(window, out pid); AllowSetForegroundWindow(pid); Native.PostMessage(window, 0x111, new IntPtr(0x1800 << 16 | b.Id & 0xFFFF), IntPtr.Zero); } // WM_COMMAND, THBN_CLICKED

        [StructLayout(LayoutKind.Sequential)] struct MEMORY { public IntPtr Base, Allocation; public uint First, Pad; public IntPtr Size; public uint State, Protect, Type, Pad2; }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "GlobalGetAtomNameW")] static extern uint GlobalGetAtomName(ushort a, StringBuilder s, int n);
        [DllImport("kernel32.dll")] static extern IntPtr MapViewOfFile(IntPtr h, uint access, uint high, uint low, IntPtr n);
        [DllImport("kernel32.dll")] static extern bool UnmapViewOfFile(IntPtr p);
        [DllImport("kernel32.dll")] static extern IntPtr VirtualQuery(IntPtr p, out MEMORY m, IntPtr n);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(uint pid);
        [DllImport("shlwapi.dll", EntryPoint = "#12")] static extern IStream SHCreateMemStream(IntPtr p, int n);
        [DllImport("comctl32.dll")] static extern IntPtr ImageList_Read(IStream s);
        [DllImport("comctl32.dll")] static extern int ImageList_GetImageCount(IntPtr l);
        [DllImport("comctl32.dll")] static extern IntPtr ImageList_GetIcon(IntPtr l, int i, uint f);
        [DllImport("comctl32.dll")] static extern bool ImageList_Destroy(IntPtr l);
    }
}
