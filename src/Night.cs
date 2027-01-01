// The night light of Windows. There is no official way to switch it, so this asks the component that the settings page and the quick
// actions of Windows use themselves: each switch there is an "ISettingItem" that a library of Windows hands out by name (not documented;
// looked at on this version with build/st/nl). Should Windows change it, the call fails and nothing else happens. Pool threads only.
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace MacShell
{
    static class Night
    {
        const string Id = "SystemSettings_Display_BlueLight_ManualToggleQuickAction"; static readonly object gate = new object(); static IItem item; static Make make;

        // null: Windows does not say, or this screen cannot do it.
        public static bool? On { get { lock (gate) return Read(item ?? (item = Get())); } }
        // Returns what Windows says afterwards, asked anew.
        public static bool? Set(bool on)
        {
            lock (gate)
            {
                var i = item ?? (item = Get()); if (Read(i) == null) return null; Marshal.ThrowExceptionForHR(i.SetValue("Value", on)); bool? now = null;
                for (int n = 0; n < 10 && now != on; n++) { Thread.Sleep(150); item = Get(); now = Read(item); } return now;
            }
        }
        // A new item finds out about the screens first.
        static bool? Read(IItem i)
        {
            bool can = false, able = false; for (int n = 0; n < 15 && !(can && able); n++) { if (n > 0) Thread.Sleep(100); if (i.IsEnabled(out can) != 0 || i.IsApplicable(out able) != 0) return null; }
            object v; return can && able && i.GetValue("Value", out v) == 0 && v is bool ? (bool?)v : null;
        }
        static IItem Get()
        {
            if (make == null)
            {
                IntPtr lib = LoadLibraryEx("SettingsHandlers_Display.dll", IntPtr.Zero, 0x800); // from System32 only
                if (lib == IntPtr.Zero) throw new EntryPointNotFoundException();
                try { IntPtr at = GetProcAddress(lib, "GetSetting"); if (at == IntPtr.Zero) throw new EntryPointNotFoundException(); make = (Make)Marshal.GetDelegateForFunctionPointer(at, typeof(Make)); }
                finally { if (make == null) FreeLibrary(lib); }
            }
            IntPtr p; Marshal.ThrowExceptionForHR(make(Id, out p, IntPtr.Zero)); if (p == IntPtr.Zero) throw new InvalidOperationException();
            try { return (IItem)Marshal.GetUniqueObjectForIUnknown(p); } finally { Marshal.Release(p); }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string name, IntPtr zero, uint flags);
        [DllImport("kernel32.dll")] static extern bool FreeLibrary(IntPtr lib);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr lib, string name);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Make([MarshalAs(UnmanagedType.HString)] string id, out IntPtr item, IntPtr zero);

        [ComImport, Guid("40C037CC-D8BF-489E-8697-D66BAA3221BF"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
        interface IItem
        {
            void _Id(); void _Type(); void _Policy();
            [PreserveSig] int IsEnabled([MarshalAs(UnmanagedType.U1)] out bool on);
            [PreserveSig] int IsApplicable([MarshalAs(UnmanagedType.U1)] out bool on);
            void _Description(); void _IsUpdating();
            [PreserveSig] int GetValue([MarshalAs(UnmanagedType.HString)] string name, [MarshalAs(UnmanagedType.IInspectable)] out object value);
            [PreserveSig] int SetValue([MarshalAs(UnmanagedType.HString)] string name, [MarshalAs(UnmanagedType.IInspectable)] object value);
        }
    }
}
