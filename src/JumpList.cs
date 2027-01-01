// What a program puts into the menu of its button on the taskbar: pinned and recent files, and commands such as "New incognito window".
// Windows keeps both in files under Recent, named after a checksum of the program's ID. They are only read here, never written:
//   AutomaticDestinations\<hash>.automaticDestinations-ms   a compound file; its stream "DestList" has the files in order, pinned ones marked
//   CustomDestinations\<hash>.customDestinations-ms         what the program itself has set: categories and tasks, each entry a stored shortcut
// Neither format is documented by Microsoft, so everything is checked and an unexpected file simply gives no entries. The names are
// private: they stay in the menu, never in the log.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace MacShell
{
    class JumpEntry { public string Text, File, Path, Args, Dir; } // File: to be opened with the program; otherwise Path with Args; without a Path Args are for the packaged program itself
    class JumpGroup { public string Title; public List<JumpEntry> Entries = new List<JumpEntry>(); }

    static class JumpList
    {
        const int Recents = 7, Pinned = 8, Tasks = 10, Custom = 8;

        // For the menu: does not hold it up for longer than that. ids: the names the program may be known by, the first that has something counts.
        public static List<JumpGroup> Read(IEnumerable<string> ids, int ms = 300)
        {
            var l = new List<JumpGroup>(); var names = ids.Where(i => !string.IsNullOrEmpty(i)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); if (names.Count == 0) return l;
            List<JumpGroup> found = null; string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent); bool tracks = Tracks();
            var t = new Thread(delegate ()
            {
                try { foreach (string id in names) { var g = Read(dir, id, tracks); if (g.Count > 0) { Volatile.Write(ref found, g); return; } } }
                catch (Exception e) { Log.Write("jump list: " + e.GetType().Name); } // the text could name a file
            }) { IsBackground = true, Name = "JumpList" };
            t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(ms); return Volatile.Read(ref found) ?? l;
        }
        // "Show recently opened items in Start, Jump Lists and File Explorer"
        static bool Tracks() { try { using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced")) { object v = k == null ? null : k.GetValue("Start_TrackDocs"); return !(v is int) || (int)v != 0; } } catch (Exception) { return true; } }

        internal static List<JumpGroup> Read(string dir, string id, bool tracks)
        {
            string hash = Hash(id); var own = new List<JumpGroup>(); JumpGroup tasks = null; bool any = false, recent = false;
            byte[] c = Bytes(Path.Combine(dir, "CustomDestinations", hash + ".customDestinations-ms")); if (c != null) try { any = Categories(c, own, ref tasks, ref recent); } catch (Exception e) { Log.Write("jump list, own: " + e.GetType().Name); }
            var pinned = new JumpGroup { Title = "Закреплённые" }; var last = new JumpGroup { Title = "Недавние" };
            byte[] a = Bytes(Path.Combine(dir, "AutomaticDestinations", hash + ".automaticDestinations-ms"));
            bool showRecent = tracks && (!any || recent); // a program with a list of its own says whether it wants the recent files too
            if (a != null) try { foreach (var f in Files(a)) { if (!f.Value && !showRecent) break; var g = f.Value ? pinned : last; if (g.Entries.Count < (f.Value ? Pinned : Recents) && There(f.Key)) g.Entries.Add(new JumpEntry { Text = Name(f.Key), File = f.Key }); } } catch (Exception e) { Log.Write("jump list, files: " + e.GetType().Name); }
            var all = new List<JumpGroup> { pinned }; if (showRecent) all.Add(last);
            all.AddRange(own); if (tasks != null) all.Add(tasks); return all.Where(g => g.Entries.Count > 0).ToList();
        }
        static string Name(string path) { string n = Path.GetFileName(path.TrimEnd('\\')); return n.Length > 0 ? n : path; }
        // Files on this computer that are gone are left out. A network path is not asked: it could take seconds.
        static bool There(string path) { try { return path.StartsWith("\\\\") || new DriveInfo(path.Substring(0, 1)).DriveType != DriveType.Fixed || File.Exists(path) || Directory.Exists(path); } catch (Exception) { return false; } }
        static byte[] Bytes(string file)
        {
            if (!File.Exists(file)) return null;
            try { using (var s = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) { if (s.Length < 24 || s.Length > 16 << 20) return null; var b = new byte[s.Length]; int n = 0, r; while (n < b.Length && (r = s.Read(b, n, b.Length - n)) > 0) n += r; return n == b.Length ? b : null; } }
            catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        }

        // CRC-64 over the ID in capitals, as two bytes a character.
        internal static string Hash(string id)
        {
            ulong c = ulong.MaxValue; foreach (byte b in Encoding.Unicode.GetBytes(id.ToUpperInvariant())) { c ^= b; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? (c >> 1) ^ 0x92C64265D32139A4UL : c >> 1; } return c.ToString("x");
        }
        // A program that has not chosen an ID is known by its path, with the well-known folder at the beginning replaced by its number.
        internal static IEnumerable<string> ForPath(string exe)
        {
            if (string.IsNullOrEmpty(exe)) yield break;
            foreach (var f in Folders) if (f.Key.Length > 0 && exe.StartsWith(f.Key + "\\", StringComparison.OrdinalIgnoreCase)) { yield return f.Value + exe.Substring(f.Key.Length); break; }
            yield return exe;
        }
        static readonly KeyValuePair<string, string>[] Folders =
        {
            Folder(Environment.SpecialFolder.System, "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"), Folder(Environment.SpecialFolder.SystemX86, "{D65231B0-B2F1-4857-A4CE-A8E7C6EA7D27}"), Folder(Environment.SpecialFolder.Windows, "{F38BF404-1D43-42F2-9305-67DE0B28FC23}"),
            Folder(Environment.SpecialFolder.ProgramFilesX86, "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"), Folder(Environment.SpecialFolder.ProgramFiles, "{6D809377-6AF0-444B-8957-A3773F02200E}")
        };
        static KeyValuePair<string, string> Folder(Environment.SpecialFolder f, string id) { return new KeyValuePair<string, string>(Environment.GetFolderPath(f), id); }

        // ---------------------------------------------------------------- the files Windows has noted
        // DestList: 32 bytes, first the version. Each entry: at 108 -1 or its place among the pinned ones; the path, with its length before it, at 112 (Windows 7) or 128, then four more bytes.
        internal static IEnumerable<KeyValuePair<string, bool>> Files(byte[] file)
        {
            byte[] d = DestList(file); var l = new List<KeyValuePair<int, string>>(); if (d == null || d.Length < 32) return new KeyValuePair<string, bool>[0];
            int version = BitConverter.ToInt32(d, 0), at = 32, text = version >= 2 ? 128 : 112, tail = version >= 2 ? 4 : 0;
            while (at + text + 2 <= d.Length)
            {
                int pin = BitConverter.ToInt32(d, at + 108), n = BitConverter.ToUInt16(d, at + text) * 2; if (n == 0 || at + text + 2 + n > d.Length) break;
                string p = Encoding.Unicode.GetString(d, at + text + 2, n); at += text + 2 + n + tail;
                if (p.IndexOf('\0') < 0 && ((p.Length > 3 && p[1] == ':' && p[2] == '\\') || p.StartsWith("\\\\"))) l.Add(new KeyValuePair<int, string>(pin, p)); // others are no files: web pages, places of the shell
            }
            return l.Where(x => x.Key >= 0).OrderBy(x => x.Key).Concat(l.Where(x => x.Key < 0)).Select(x => new KeyValuePair<string, bool>(x.Value, x.Key >= 0));
        }
        static byte[] DestList(byte[] file)
        {
            IntPtr mem = Marshal.AllocHGlobal(file.Length); ILockBytes bytes = null; IStorage s = null; IStream d = null;
            try
            {
                Marshal.Copy(file, 0, mem, file.Length); if (CreateILockBytesOnHGlobal(mem, false, out bytes) != 0) return null;
                if (StgOpenStorageOnILockBytes(bytes, null, 0x10, IntPtr.Zero, 0, out s) != 0) return null; // read, share exclusive
                if (s.OpenStream("DestList", IntPtr.Zero, 0x10, 0, out d) != 0) return null;
                System.Runtime.InteropServices.ComTypes.STATSTG z; d.Stat(out z, 1); if (z.cbSize <= 0 || z.cbSize > 8 << 20) return null; var b = new byte[z.cbSize]; d.Read(b, b.Length, IntPtr.Zero); return b;
            }
            finally { foreach (object o in new object[] { d, s, bytes }) if (o != null) Marshal.ReleaseComObject(o); Marshal.FreeHGlobal(mem); }
        }

        // ---------------------------------------------------------------- what the program has set
        // 2, the number of categories, 0. A category: its kind; 0 is one of the program's own with a title and entries, 1 a list of Windows (2 the recent files, 1 the frequent ones), 2 the tasks. After each the same four bytes.
        static readonly Guid Link = new Guid("00021401-0000-0000-C000-000000000046"); const uint End = 0xBABFFBAB;
        internal static bool Categories(byte[] b, List<JumpGroup> own, ref JumpGroup tasks, ref bool recent)
        {
            if (BitConverter.ToInt32(b, 0) != 2) return false; int count = BitConverter.ToInt32(b, 4), at = 12; if (count <= 0 || count > 50) return false;
            IStream s = SHCreateMemStream(b, b.Length); if (s == null) return false;
            try
            {
                for (int n = 0; n < count; n++)
                {
                    int kind = BitConverter.ToInt32(b, at); at += 4;
                    if (kind == 1) { recent = true; at += 4; }
                    else if (kind == 0 || kind == 2)
                    {
                        var g = new JumpGroup { Title = "Задачи" }; if (kind == 0) { int c = BitConverter.ToUInt16(b, at) * 2; g.Title = Real(Encoding.Unicode.GetString(b, at + 2, c)); at += 2 + c; }
                        int items = BitConverter.ToInt32(b, at); at += 4; if (items < 0 || items > 500) return true;
                        for (int i = 0; i < items; i++) { var e = Entry(b, s, ref at); if (at < 0) return true; if (e != null && g.Entries.Count < (kind == 0 ? Custom : Tasks)) g.Entries.Add(e); }
                        if (kind == 2) tasks = g; else own.Add(g);
                    }
                    else return true;
                    if (BitConverter.ToUInt32(b, at) != End) return true; at += 4;
                }
                return true;
            }
            finally { Marshal.ReleaseComObject(s); }
        }
        // null: a separator, or nothing that can be started. at: -1 when the rest cannot be read.
        static JumpEntry Entry(byte[] b, IStream s, ref int at)
        {
            var id = new byte[16]; Array.Copy(b, at, id, 0, 16); if (new Guid(id) != Link) { at = -1; return null; }
            IntPtr place = Marshal.AllocHGlobal(8); object o = null;
            try
            {
                s.Seek(at + 16, 0, IntPtr.Zero); o = Activator.CreateInstance(Type.GetTypeFromCLSID(Link)); ((IPersistStream)o).Load(s); s.Seek(0, 1, place); at = (int)Marshal.ReadInt64(place);
                var l = (IShellLink)o; var p = (IPropertyStore)o; if (Flag(p, 6)) return null; // a separator
                var e = new JumpEntry { Path = Get((t, n) => l.GetPath(t, n, IntPtr.Zero, 0)), Args = Get(l.GetArguments), Dir = Get(l.GetWorkingDirectory) };
                e.Text = Real(Word(p, new Guid("F29F85E0-4FF9-1068-AB91-08002B27B3D9"), 2)) ?? Real(Get(l.GetDescription)); if (e.Path == null) e.Path = Place(l);
                if (e.Text == null && e.Path != null) e.Text = Name(e.Path); return e.Text == null || (e.Path == null && e.Args == null) ? null : e;
            }
            finally { Marshal.FreeHGlobal(place); if (o != null) Marshal.ReleaseComObject(o); }
        }
        // What a shortcut file starts, and the ID of its program. Nothing is looked for on the disk or in the network.
        internal static JumpEntry Shortcut(string file, out string program)
        {
            program = null; var b = Bytes(file); if (b == null) return null; IStream s = SHCreateMemStream(b, b.Length); if (s == null) return null; object o = null;
            try
            {
                o = Activator.CreateInstance(Type.GetTypeFromCLSID(Link)); ((IPersistStream)o).Load(s); var l = (IShellLink)o; program = Word((IPropertyStore)o, new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);
                return new JumpEntry { Path = Get((t, n) => l.GetPath(t, n, IntPtr.Zero, 0)), Args = Get(l.GetArguments), Dir = Get(l.GetWorkingDirectory) };
            }
            finally { if (o != null) Marshal.ReleaseComObject(o); Marshal.ReleaseComObject(s); }
        }
        static string Get(Func<StringBuilder, int, int> f) { var t = new StringBuilder(4096); return f(t, t.Capacity) == 0 && t.Length > 0 ? t.ToString() : null; }
        // A place that is no file, such as a page of the settings.
        static string Place(IShellLink l)
        {
            IntPtr id; if (l.GetIDList(out id) != 0 || id == IntPtr.Zero) return null; IntPtr t = IntPtr.Zero;
            try { if (SHGetNameFromIDList(id, 0x80028000, out t) != 0) return null; string s = Marshal.PtrToStringUni(t); return string.IsNullOrEmpty(s) ? null : s.StartsWith("::") ? "shell:" + s : s; } // SIGDN_DESKTOPABSOLUTEPARSING
            finally { Marshal.FreeCoTaskMem(t); Marshal.FreeCoTaskMem(id); }
        }
        // "@program.dll,-123" is a text inside a program, in the language of Windows.
        internal static string Real(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return null; if (s[0] != '@') return s; var t = new StringBuilder(1024); return SHLoadIndirectString(s, t, t.Capacity, IntPtr.Zero) == 0 && t.Length > 0 ? t.ToString() : null;
        }
        static string Word(IPropertyStore p, Guid set, uint id) { var k = new PROPERTYKEY { Fmt = set, Pid = id }; PROPVARIANT v; if (p.GetValue(ref k, out v) != 0) return null; try { return v.Vt == 31 ? Marshal.PtrToStringUni(v.Ptr) : null; } finally { Native.PropVariantClear(ref v); } }
        static bool Flag(IPropertyStore p, uint id) { var k = new PROPERTYKEY { Fmt = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), Pid = id }; PROPVARIANT v; if (p.GetValue(ref k, out v) != 0) return false; bool yes = v.Vt == 11 && ((long)v.Ptr & 0xFFFF) != 0; Native.PropVariantClear(ref v); return yes; }

        [ComImport, Guid("0000000a-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface ILockBytes { }
        [ComImport, Guid("0000000b-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IStorage
        {
            [PreserveSig] int CreateStream([MarshalAs(UnmanagedType.LPWStr)] string n, int mode, int a, int b, out IStream s);
            [PreserveSig] int OpenStream([MarshalAs(UnmanagedType.LPWStr)] string n, IntPtr a, int mode, int b, out IStream s);
        }
        [ComImport, Guid("00000109-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)] interface IPersistStream { void GetClassID(out Guid g); [PreserveSig] int IsDirty(); void Load(IStream s); }
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLink
        {
            [PreserveSig] int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n, IntPtr find, int flags); [PreserveSig] int GetIDList(out IntPtr id); [PreserveSig] int SetIDList(IntPtr id);
            [PreserveSig] int GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); [PreserveSig] int SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            [PreserveSig] int GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n); [PreserveSig] int SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            [PreserveSig] int GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int n);
        }
        [DllImport("ole32.dll")] static extern int CreateILockBytesOnHGlobal(IntPtr mem, bool free, out ILockBytes b);
        [DllImport("ole32.dll", CharSet = CharSet.Unicode)] static extern int StgOpenStorageOnILockBytes(ILockBytes b, IStorage a, int mode, IntPtr c, int d, out IStorage s);
        [DllImport("shlwapi.dll")] static extern IStream SHCreateMemStream(byte[] b, int n);
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] static extern int SHLoadIndirectString(string s, StringBuilder t, int n, IntPtr a);
        [DllImport("shell32.dll")] static extern int SHGetNameFromIDList(IntPtr id, uint how, out IntPtr s);
    }
}
