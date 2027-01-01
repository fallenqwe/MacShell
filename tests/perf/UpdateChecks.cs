#if CURRENT
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace MacShell
{
    static partial class Perf
    {
        static void Reject(Action action, string label)
        {
            try { action(); }
            catch (UpdateNotice) { return; }
            catch (System.Security.Cryptography.CryptographicException) { return; }
            catch (InvalidDataException) { return; }
            throw new Exception("Expected rejection: " + label);
        }

        static string Feed(string number, int bytes, string sha)
        {
            string prefix = "MacShell-" + number;
            string url = UpdateRelease.Web + "/download/v" + number + "/" + prefix;
            return new JavaScriptSerializer().Serialize(new {
                tag_name = "v" + number, html_url = UpdateRelease.Web + "/tag/v" + number, draft = false, prerelease = false,
                assets = new object[] {
                    new { name=prefix+".zip", browser_download_url=url+".zip", state="uploaded", size=bytes, digest="sha256:"+sha },
                    new { name=prefix+".update.json", browser_download_url=url+".update.json", state="uploaded", size=1500 }
                }
            });
        }

        static string ManifestUrl(string data, Version installed)
        {
            Version v; string hash; int count;
            return UpdateRelease.FindManifest(data, installed, out v, out hash, out count);
        }

        static void UpdateChecks()
        {
            var installed = new Version(1, 4, 0, 0);
            Check(UpdateRelease.ParseVersion("1.4") == installed, "version normalization");
            Check(UpdateRelease.ParseVersion("1.10") > UpdateRelease.ParseVersion("1.9.42"), "numeric version order");
            foreach (var wrong in new[] { "0.1", "1", "1.4.0", "1.04", "1.4.5.6", "1.3-alpha", "1.3/..", "1.3\n", "1.99999" })
                Reject(() => UpdateRelease.ParseVersion(wrong), "invalid release " + wrong);
            string good = Feed("1.5", 42, new string('a', 64));
            Check(ManifestUrl(good, installed).EndsWith("/MacShell-1.5.update.json"), "manifest path");
            Check(ManifestUrl(good, new Version(1,5,0,0)) == null && ManifestUrl(good, new Version(2,0,0,0)) == null, "same / downgrade");
            Reject(() => ManifestUrl(good.Replace("github.com/", "github.com.other.net/"), installed), "foreign domain");
            Reject(() => ManifestUrl(good.Replace("\"prerelease\":false", "\"prerelease\":true"), installed), "prerelease");
            Reject(() => ManifestUrl(good.Replace("\"draft\":false", "\"draft\":true"), installed), "draft");
            Reject(() => ManifestUrl(good.Replace("update.json", "notes.txt"), installed), "missing signed manifest");
            Reject(() => ManifestUrl(Feed("1.5", 330000000, new string('b', 64)), installed), "too large");
            Reject(() => ManifestUrl(Feed("1.5", 300, "none"), installed), "digest");
            Check(UpdateRelease.Cdn(new Uri("https://release-assets.githubusercontent.com/test")) &&
                !UpdateRelease.Cdn(new Uri("http://release-assets.githubusercontent.com/test")) &&
                !UpdateRelease.Cdn(new Uri("https://release-assets.githubusercontent.com.other.net")) &&
                !UpdateRelease.Cdn(new Uri("https://name@release-assets.githubusercontent.com/")) &&
                !UpdateRelease.Cdn(new Uri("https://localhost/")) && !UpdateRelease.Cdn(null), "untrusted redirect");
            var status = new UpdateStatus { Checked = DateTime.UtcNow };
            Check(!status.Due(DateTime.UtcNow.AddHours(23)) && status.Due(DateTime.UtcNow.AddHours(25)), "daily interval");
            var tomorrow = status.Checked.AddDays(1);
            Check(status.Next(tomorrow.AddMinutes(-3)) == TimeSpan.FromMinutes(3) && status.Next(tomorrow.AddTicks(-1)) == TimeSpan.FromSeconds(1), "check near the daily boundary");
            Check(new UpdateStatus().Next(tomorrow) == TimeSpan.FromHours(2), "missing update cache caused a tight retry loop");
            Check(!string.IsNullOrWhiteSpace(UpdateRelease.LocalNotes), "offline notes");
            Check(UpdateService.Preview("\n- First change\n- Second") == "First change", "notice preview");
            Check(UpdateService.Preview(new string('x', 91) + "🙂" + new string('y', 40)) == new string('x', 91) + "…", "notice surrogate pair");
        }

        static void UpdateSettings(SettingsWindow win, Border root)
        {
            win.ShowUpdates(); Layout(root, 684, 381);
            foreach (var choice in new[] { "manual", "launch", "ask" })
            {
                var label = choice == "manual" ? "Только ручная проверка обновлений" :
                    choice == "launch" ? "Устанавливать при следующем запуске" : "Устанавливать по кнопке";
                var button = Children<Button>((Panel)Get(win, "page")).Single(b => AutomationProperties.GetName(b) == label);
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Layout(root, 684, 381);
                Check(Config.Load().Updates == choice, "saved mode " + choice);
            }
        }

        static void UpdatePictures(SettingsWindow win, Border root, string theme)
        {
            var original = Get(win, "update");
            Action<string> draw = state =>
            {
                typeof(SettingsWindow).GetMethod("PaintUpdates", Fields).Invoke(win, null);
                Layout(root, 784, 561);
                Snapshot(root, "update-" + state + "-" + theme);
                if (state == "available") { Layout(root, 684, 381); Snapshot(root, "update-compact-" + theme); }
            };
            var demo = new UpdateStatus { Checked = new DateTime(2026,12,27,12,0,0,DateTimeKind.Utc),
                Release = new UpdateRelease(new Version(UpdateRelease.Installed.Major, UpdateRelease.Installed.Minor + 1, 0, 0),2200000,new string('0',64),
                    "- Обновлена навигация в меню приложений.\n- При переключении между списками сохраняется положение прокрутки.\n- Чётче отображаются подписи на мониторах с разным масштабом.") };
            Set(win, "update", demo); draw("available");
            demo.Ready = true; draw("ready");
            Set(win, "updateError", "Не удалось получить обновление. Проверьте соединение и повторите попытку."); draw("error");
            Set(win, "updateError", null);
            using (var token = new CancellationTokenSource())
            {
                Set(win, "updateTask", token); Set(win, "updateAction", "Загружаю обновление…"); Set(win, "updatePercent", 67);
                draw("progress"); Set(win, "updateTask", null); Set(win, "updatePercent", -1);
            }
            Set(win, "update", original); draw("installed");
        }

        // No network unless one of these two integration modes is explicitly requested.
        static void UpdateLive(bool download)
        {
            using (var client = new UpdateClient())
            {
                var installed = download ? new Version(1,4,0,0) : UpdateRelease.Installed;
                var json = client.Check(installed, CancellationToken.None).GetAwaiter().GetResult();
                if (!download)
                {
                    Console.WriteLine("Anonymous GitHub check: " + (json.Length == 0 ? "current or newer" : UpdateRelease.Verify(json).Number));
                    return;
                }
                var update = UpdateRelease.Verify(json);
                Check(update.Version == UpdateRelease.Installed, "published release is not the tested version");
                var zip = client.Download(update, null, CancellationToken.None).GetAwaiter().GetResult();
                Console.WriteLine("Verified published v{0}, {1} bytes, SHA-256 {2}", update.Number, zip.Length, update.Sha);
            }
        }

        sealed class FakeFeed : HttpMessageHandler
        {
            internal string Feed, Manifest, Location = "https://release-assets.githubusercontent.com/test";
            internal byte[] Zip;
            internal int Requests;
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                Check(request.Method == HttpMethod.Get && request.Headers.Authorization == null && request.Headers.UserAgent.Count > 0, "anonymous GET");
                Requests++;
                string url = request.RequestUri.AbsoluteUri;
                var reply = new HttpResponseMessage();
                if (url == UpdateRelease.Latest) reply.Content = new StringContent(Feed);
                else if (url.EndsWith(".update.json")) reply.Content = new StringContent(Manifest);
                else if (url.EndsWith(".zip"))
                {
                    reply.StatusCode = System.Net.HttpStatusCode.Found;
                    reply.Headers.Location = new Uri(Location);
                }
                else if (url == Location) reply.Content = new ByteArrayContent(Zip);
                else throw new Exception("Unexpected request");
                return Task.FromResult(reply);
            }
        }

        static void CheckTransport(UpdateRelease item, string json, byte[] zip)
        {
            var feed = new FakeFeed { Feed = Feed(item.Number, item.Bytes, item.Sha), Manifest = json, Zip = zip };
            var installed = new Version(1,4,0,0);
            using (var client = new UpdateClient(feed))
            {
                var ct = CancellationToken.None;
                Check(client.Check(installed, ct).GetAwaiter().GetResult() == json && feed.Requests == 2, "check must not fetch the ZIP");
                int percent = 0;
                var result = client.Download(item, p => { Check(p >= percent && p <= 100, "progress"); percent = p; }, ct).GetAwaiter().GetResult();
                Check(result.SequenceEqual(zip) && percent == 100 && feed.Requests == 4, "redirected download");
                feed.Location = "https://example.org/file";
                Reject(() => client.Download(item, null, ct).GetAwaiter().GetResult(), "redirect denied");
                Check(feed.Requests == 5, "foreign server contacted");
                feed.Feed = Feed(item.Number, item.Bytes + 1, item.Sha);
                Reject(() => client.Check(installed, ct).GetAwaiter().GetResult(), "mismatched size");
                feed.Feed = Feed(item.Number, item.Bytes, new string('b', 64));
                Reject(() => client.Check(installed, ct).GetAwaiter().GetResult(), "mismatched digest");
                using (var source = new CancellationTokenSource())
                {
                    source.Cancel();
                    try { client.Download(item, null, source.Token).GetAwaiter().GetResult(); throw new Exception("ignored cancellation"); }
                    catch (OperationCanceledException) { }
                }
            }
        }

        // No private signing material in the test. Use a real signed package and
        // mutate fields in memory to exercise every part of the verification path.
        static void UpdatePackage(string manifest)
        {
            string json = File.ReadAllText(manifest).Trim();
            var release = UpdateRelease.Verify(json);
            var zip = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest)), release.ZipName));
            release.CheckBytes(zip);
            CheckTransport(release, json, zip);
            var writer = new JavaScriptSerializer();
            foreach (var name in new[] { "version", "changes", "bytes", "sha256", "signature" })
            {
                var d = writer.Deserialize<System.Collections.Generic.Dictionary<string, object>>(json);
                if (name == "version") d[name] = "42.6";
                if (name == "changes") d[name] += ".";
                if (name == "bytes") d[name] = release.Bytes + 1;
                if (name == "sha256") d[name] = new string('a', 64);
                if (name == "signature") d[name] = Convert.ToBase64String(new byte[384]);
                Reject(() => UpdateRelease.Verify(writer.Serialize(d)), "changed " + name);
            }
            var copy = (byte[])zip.Clone();
            copy[copy.Length/2] ^= 1;
            Reject(() => release.CheckBytes(copy), "wrong ZIP");
            Reject(() => release.CheckBytes(new byte[0]), "truncated ZIP");
            var folder = Directory.CreateDirectory(Path.Combine(Log.Dir, "update-test-" + Guid.NewGuid().ToString("N"))).FullName;
            var current = Path.Combine(folder, "MacShell.exe");
            var custom = Path.Combine(folder, "Прочитай меня.txt");
            File.WriteAllText(current, "previous binary"); File.WriteAllText(custom, "own guide");
            using (var stage = new StagedUpdate(folder))
            {
                stage.Extract(zip, release.Version);
                stage.Replace();
                Check(File.ReadAllText(custom) == "own guide", "overwritten readme");
                Check(FileVersionInfo.GetVersionInfo(current).FileVersion == release.Version.ToString(), "new binary");
                Check(stage.Rollback() && File.ReadAllText(current) == "previous binary", "rollback");
            }
            using (var stage = new StagedUpdate(folder))
                Reject(() => stage.Extract(zip, new Version(0,0,1,0)), "wrong binary version");
            foreach (var fourth in new[] { "../MacShell.exe", "extra", "LICENSE.txt", "nested/file", "/root" })
                using (var stage = new StagedUpdate(folder))
                using (var data = new MemoryStream())
                {
                    using (var archive = new ZipArchive(data, ZipArchiveMode.Create, true))
                        foreach (var name in new[] { "LICENSE.txt", "Прочитай меня.txt", "Что нового.txt", fourth })
                            using (var s = archive.CreateEntry(name).Open()) s.WriteByte(1);
                    Reject(() => stage.Extract(data.ToArray(), release.Version), "bad archive path " + fourth);
                }
            Check(File.ReadAllText(current) == "previous binary", "unexpected install result");
            Console.WriteLine("v{0}: signature, manifest, archive, file set, rollback and custom guide verified", release.Number);
        }
    }
}
#endif
