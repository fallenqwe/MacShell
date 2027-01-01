using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace MacShell
{
    sealed class UpdateStatus
    {
        internal UpdateRelease Release;
        internal DateTime Checked;
        internal bool Ready, Failed;
        internal bool Due(DateTime now)
        {
            return Checked > now.AddMinutes(5) || Checked <= now.AddDays(-1);
        }
        internal TimeSpan Next(DateTime now)
        {
            var left = TimeSpan.FromDays(1) - (now - Checked);
            if (left <= TimeSpan.Zero || left > TimeSpan.FromDays(1)) return TimeSpan.FromHours(2);
            // Starting shortly before the check is due must not postpone it by two hours.
            return left < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : left;
        }
    }

    // The shell and Settings can check independently. A cross-process file lock
    // serializes writers. Only a completely downloaded, verified file is promoted.
    sealed class UpdateStore
    {
        internal static readonly UpdateStore Local = new UpdateStore(Path.Combine(Log.Dir, "updates"));
        readonly string folder;
        internal string Record { get { return Path.Combine(folder, "release.json"); } }
        internal string Archive { get { return Path.Combine(folder, "ready.zip"); } }
        internal string Failure { get { return Path.Combine(folder, "failed.txt"); } }
        internal string Notified { get { return Path.Combine(folder, "notified.txt"); } }
        internal UpdateStore(string path) { folder = path; }

        internal FileStream Lock()
        {
            Directory.CreateDirectory(folder);
            try { return new FileStream(Path.Combine(folder, "check.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { throw new UpdateNotice("Обновление уже проверяется. Подождите немного."); }
        }

        internal UpdateStatus Load()
        {
            var status = new UpdateStatus();
            try
            {
                var file = new FileInfo(Record);
                if (!file.Exists || file.Length > UpdateRelease.MaxManifest) return status;
                string json = Exchange.Read(Record);
                if (json == null) return status;
                if (json != "")
                {
                    var item = UpdateRelease.Verify(json);
                    if (item.Version > UpdateRelease.Installed)
                    {
                        status.Release = item;
                        var zip = new FileInfo(Archive);
                        status.Ready = zip.Exists && zip.Length == item.Bytes;
                        status.Failed = File.Exists(Failure);
                    }
                }
                status.Checked = file.LastWriteTimeUtc;
            }
            catch (Exception) { return new UpdateStatus(); } // a corrupt cache is never executable
            return status;
        }

        internal async Task<UpdateStatus> Check(UpdateClient client, CancellationToken cancel)
        {
            using (Lock())
            {
                string json = await client.Check(UpdateRelease.Installed, cancel).ConfigureAwait(false);
                var previous = Load().Release;
                var next = json.Length == 0 ? null : UpdateRelease.Verify(json);
                cancel.ThrowIfCancellationRequested();
                if (next == null || previous?.Sha != next.Sha)
                {
                    File.Delete(Archive);
                    File.Delete(Failure);
                }
                Exchange.Write(Record, json, false);
                return Load();
            }
        }

        internal async Task Download(UpdateClient client, UpdateRelease wanted, Action<int> progress, CancellationToken cancel)
        {
            using (Lock())
            {
                if (wanted == null || Load().Release?.Sha != wanted.Sha) throw new UpdateNotice("Список выпусков изменился. Проверьте обновления.");
                byte[] data = await client.Download(wanted, progress, cancel).ConfigureAwait(false);
                cancel.ThrowIfCancellationRequested();
                string part = Archive + ".part";
                try
                {
                    File.WriteAllBytes(part, data);
                    cancel.ThrowIfCancellationRequested();
                    if (File.Exists(Archive)) File.Replace(part, Archive, null);
                    else File.Move(part, Archive);
                    File.Delete(Failure);
                }
                finally { File.Delete(part); }
            }
        }

        internal byte[] VerifiedBytes(UpdateRelease target)
        {
            if (target == null || target.Version <= UpdateRelease.Installed) throw UpdateRelease.Invalid();
            using (var stream = new FileStream(Archive, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length != target.Bytes) throw UpdateRelease.Invalid();
                byte[] bytes = new byte[target.Bytes];
                int n = 0;
                while (n < bytes.Length)
                {
                    int read = stream.Read(bytes, n, bytes.Length - n);
                    if (read == 0) throw UpdateRelease.Invalid();
                    n += read;
                }
                target.CheckBytes(bytes);
                return bytes;
            }
        }

        internal static string Describe(Exception e)
        {
            if (e is UpdateNotice) return e.Message;
            if (e is UnauthorizedAccessException) return "Нет прав на запись. Распакуйте MacShell в свою папку.";
            if (e is CryptographicException || e is FormatException || e is ArgumentException || e is InvalidDataException)
                return "Подпись или формат выпуска не прошли проверку.";
            return "Не удалось получить обновление. Проверьте соединение и повторите попытку.";
        }
    }

    // A single background check a day, with a delayed start. Never close another
    // application or restart the current session because an update appeared.
    static class UpdateService
    {
        static CancellationTokenSource lifetime;
        static string mode;
        static BannerWindow banner;
        internal static void Start()
        {
            if (!Startup.Installed || Config.Only != null || Features.KeepTaskbar) return;
            Features.Changed += Configure;
            Configure();
        }
        internal static void Stop()
        {
            Features.Changed -= Configure;
            Cancel(); mode = null;
        }
        static void Cancel()
        {
            lifetime?.Cancel(); lifetime = null;
            banner?.Dispose(); banner = null;
        }
        static void Configure()
        {
            string setting = Features.Config.Updates;
            if (mode == setting) return;
            Cancel();
            mode = setting;
            if (setting == "manual") return;
            lifetime = new CancellationTokenSource();
            Loop(lifetime, setting);
        }

        static async void Loop(CancellationTokenSource source, string setting)
        {
            var cancel = source.Token;
            var delay = TimeSpan.FromSeconds(25);
            try
            {
                while (!cancel.IsCancellationRequested)
                {
                    await Task.Delay(delay, cancel);
                    delay = TimeSpan.FromHours(2);
                    try
                    {
                        bool prepared = false, quiet = false;
                        var status = await Task.Run(async () =>
                        {
                            var store = UpdateStore.Local;
                            var entry = store.Load();
                            using (var client = new UpdateClient())
                            {
                                if (entry.Due(DateTime.UtcNow)) entry = await store.Check(client, cancel).ConfigureAwait(false);
                                if (entry.Release == null) return entry;
                                if (setting == "launch" && !entry.Ready && !entry.Failed)
                                {
                                    await store.Download(client, entry.Release, null, cancel).ConfigureAwait(false);
                                    entry = store.Load();
                                }
                                if (entry.Release != null && Exchange.Read(store.Notified) != entry.Release.Number)
                                {
                                    prepared = true;
                                    try { quiet = Quiet.On == true; } catch (Exception) { } // optional Windows API
                                }
                            }
                            return entry;
                        }, cancel);
                        cancel.ThrowIfCancellationRequested();
                        delay = status.Next(DateTime.UtcNow);
                        if (status.Release == null || status.Failed || !prepared) continue;
                        if (quiet || NotesModule.IsOpen || BannerWindow.CardVisible || MonitorInfo.All().Any(Shell.IsFullscreen))
                        { delay = TimeSpan.FromMinutes(10); continue; }
                        if (!Show(status)) { delay = TimeSpan.FromMinutes(10); continue; }
                        await Task.Run(() => Exchange.Write(UpdateStore.Local.Notified, status.Release.Number, false), cancel);
                    }
                    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { break; }
                    catch (Exception e) { Log.Write("update check: " + e.GetType().Name); }
                }
            }
            catch (OperationCanceledException) { }
            finally { source.Dispose(); }
        }

        internal static string Preview(string changes)
        {
            var first = changes.Split('\n').Select(s => s.Trim().TrimStart('-', ' ')).FirstOrDefault(s => s.Length > 0);
            if (string.IsNullOrEmpty(first)) return "Открыть список изменений";
            if (first.Length <= 95) return first;
            int cut = first.LastIndexOf(' ', 92);
            if (cut < 50) cut = char.IsLowSurrogate(first[92]) ? 91 : 92;
            return first.Substring(0, cut).TrimEnd() + "…";
        }

        static bool Show(UpdateStatus status)
        {
            banner?.Dispose();
            banner = new BannerWindow(null);
            var current = banner;
            current.Show(new Toast {
                Key = "", View = "", Sender = "MacShell", Title = "MacShell " + status.Release.Number + " · Что нового",
                Body = status.Ready && mode == "launch" ? "Установится при следующем запуске. Открыть список изменений" : Preview(status.Release.Changes),
                Picture = SettingsWindow.AppPicture(), Click = () => Program.Open("--updates")
            });
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            timer.Tick += delegate
            {
                if (current == banner && current.IsOpen) return;
                timer.Stop();
                if (current == banner) { banner = null; current.Dispose(); }
            };
            timer.Start();
            return current.IsOpen;
        }
    }
}
