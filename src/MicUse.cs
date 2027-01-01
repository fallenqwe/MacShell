// Which programs use the microphone now. Windows keeps it in the registry for its own icon near the clock, which is hidden with the taskbar.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Threading;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace MacShell
{
    class MicUse
    {
        internal static string Key = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
        [DllImport("advapi32.dll")] static extern int RegNotifyChangeKeyValue(SafeRegistryHandle k, bool tree, int filter, SafeWaitHandle e, bool async);
        [DllImport("kernel32.dll")] static extern ulong GetTickCount64();
        readonly string kind; public MicUse(string kind = "microphone") { this.kind = kind; } string Path_ { get { return Key.Replace("microphone", kind); } } // the other kinds are kept beside it, in the same way
        public string[] Now = new string[0]; public event Action Changed; // names of the programs
        Dispatcher ui; RegistryKey key; AutoResetEvent signal; RegisteredWaitHandle wait; int seq;
        public bool Running { get { return ui != null; } }
        public void Start(Dispatcher d)
        {
            if (ui != null) return; ui = d; seq++;
            try
            {
                key = Registry.CurrentUser.OpenSubKey(Path_); if (key == null) { Log.Write(kind + ": Windows does not say who uses it"); return; }
                var mine = signal = new AutoResetEvent(false);
                wait = ThreadPool.RegisterWaitForSingleObject(mine, delegate { d.BeginInvoke(new Action(delegate { if (mine == signal) Look(); })); }, null, -1, false);
                Look();
            }
            catch (Exception e) { Stop(); Log.Error("microphone use", e); }
        }
        public void Stop()
        {
            if (ui == null) return; ui = null; seq++; if (wait != null) wait.Unregister(null); if (key != null) key.Dispose(); if (signal != null) signal.Dispose(); wait = null; key = null; signal = null; Now = new string[0];
        }
        void Look()
        {
            if (ui == null || key == null) return; int mine = ++seq; var u = ui; string at = Path_;
            RegNotifyChangeKeyValue(key.Handle, true, 0x10000005, signal.SafeWaitHandle, true); // names and values, not bound to this thread; first ask, then read
            System.Threading.Tasks.Task.Run(delegate
            {
                string[] now; try { now = Users(at).Select(Title).Where(n => n != null).Distinct().OrderBy(n => n).ToArray(); } catch (Exception e) { Log.Error("microphone use", e); now = new string[0]; }
                u.BeginInvoke(new Action(delegate { if (mine != seq || ui == null || now.SequenceEqual(Now)) return; Now = now; if (Changed != null) Changed(); }));
            });
        }
        // Paths of programs, and the family names of those from the Store.
        internal static List<string> Users(string at)
        {
            var l = new List<string>(); long boot = DateTime.UtcNow.AddMilliseconds(-(double)GetTickCount64()).ToFileTimeUtc() - 600000000;
            using (var k = Registry.CurrentUser.OpenSubKey(at)) if (k != null) foreach (string n in k.GetSubKeyNames())
                if (n != "NonPackaged") { if (Uses(k, n, boot)) l.Add(n); }
                else using (var p = k.OpenSubKey(n)) if (p != null) foreach (string e in p.GetSubKeyNames()) if (Uses(p, e, boot)) l.Add(e.Replace('#', '\\'));
            return l;
        }
        // An entry that was left open when the computer went down is not one of now.
        static bool Uses(RegistryKey k, string name, long boot)
        {
            using (var s = k.OpenSubKey(name)) { if (s == null) return false; object a = s.GetValue("LastUsedTimeStart"), b = s.GetValue("LastUsedTimeStop"); return a is long && b is long && (long)b == 0 && (long)a > boot; }
        }
        // null: a program that ended without a word.
        static string Title(string user)
        {
            if (!user.Contains("\\"))
            {
                string id = user.Substring(0, Math.Max(0, user.LastIndexOf('_'))); try { var p = new Windows.Management.Deployment.PackageManager().FindPackagesForUser("", user).FirstOrDefault(); if (p != null && !string.IsNullOrWhiteSpace(p.DisplayName)) return p.DisplayName; } catch (Exception) { }
                return id.Length > 0 ? id.Substring(id.LastIndexOf('.') + 1) : user;
            }
            string name = Path.GetFileNameWithoutExtension(user); if (name.Equals("svchost", StringComparison.OrdinalIgnoreCase)) return null; var all = System.Diagnostics.Process.GetProcessesByName(name); foreach (var p in all) p.Dispose(); if (all.Length == 0) return null; // svchost: Windows itself
            try { string t = System.Diagnostics.FileVersionInfo.GetVersionInfo(user).FileDescription; if (!string.IsNullOrWhiteSpace(t)) return t.Trim(); } catch (Exception) { } return name;
        }
    }
}
