// Discord's local RPC (documented: https://docs.discord.com/developers/topics/rpc): a named pipe of the running client. The user's own
// application asks once for consent, in a window of Discord itself; the token (PKCE, no secret) is kept encrypted for this Windows account.
// Nothing is loaded into Discord and its own files are not touched. Names of channels are never written to the log.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace MacShell
{
    enum DiscordStage { NoId, Off, Joining, NoConsent, Asking, Refused, Ready }

    class DiscordServer { public string Id, Name, Icon; }
    class DiscordChannel { public string Id, Name; public int Type, Position; public List<DiscordMember> People; public bool Voice { get { return Type == 2 || Type == 13; } } public bool Text { get { return Type == 0 || Type == 5 || Type == 15 || Type == 16; } } }

    // A familiar pipe name or registry entry alone does not tell who made the file.
    static class Publisher
    {
        [StructLayout(LayoutKind.Sequential)] struct FileInfo { public int Size; public IntPtr Path, Handle, Subject; }
        [StructLayout(LayoutKind.Sequential)] struct Data
        {
            public int Size; public IntPtr Policy, Client; public int UI, Revocation, Choice; public IntPtr File; public int Action; public IntPtr State, Url; public int Flags, Context; public IntPtr Settings;
        }
        [DllImport("wintrust.dll")] static extern int WinVerifyTrust(IntPtr parent, ref Guid action, ref Data data);
        [DllImport("wintrust.dll")] static extern IntPtr WTHelperProvDataFromStateData(IntPtr state);
        [DllImport("wintrust.dll")] static extern IntPtr WTHelperGetProvSignerFromChain(IntPtr data, int i, bool counter, int j);
        [DllImport("wintrust.dll")] static extern IntPtr WTHelperGetProvCertFromChain(IntPtr signer, int i);
        public static string Of(FileStream file)
        {
            var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
            var info = new FileInfo { Size = Marshal.SizeOf(typeof(FileInfo)), Handle = file.SafeFileHandle.DangerousGetHandle(), Path = Marshal.StringToCoTaskMemUni(file.Name) };
            var d = new Data { Size = Marshal.SizeOf(typeof(Data)), UI = 2, Choice = 1, Action = 1, Flags = 0x1000, File = Marshal.AllocHGlobal(info.Size) }; // no prompts or downloads
            try
            {
                Marshal.StructureToPtr(info, d.File, false);
                if (WinVerifyTrust(new IntPtr(-1), ref action, ref d) != 0 || d.State == IntPtr.Zero) return null;
                IntPtr data = WTHelperProvDataFromStateData(d.State); if (data == IntPtr.Zero) return null;
                IntPtr signer = WTHelperGetProvSignerFromChain(data, 0, false, 0); if (signer == IntPtr.Zero) return null;
                IntPtr cert = WTHelperGetProvCertFromChain(signer, 0); if (cert == IntPtr.Zero) return null;
                // Use the signer Windows actually verified, even on a file with more than one signature.
                using (var c = new System.Security.Cryptography.X509Certificates.X509Certificate2(Marshal.ReadIntPtr(cert, IntPtr.Size))) return c.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
            }
            finally { if (d.State != IntPtr.Zero) { d.Action = 2; WinVerifyTrust(new IntPtr(-1), ref action, ref d); } Marshal.FreeHGlobal(d.File); Marshal.FreeCoTaskMem(info.Path); }
        }
    }

    partial class DiscordLink
    {
        const string Redirect = "http://localhost"; static readonly string[] Scopes = { "rpc", "rpc.voice.read", "rpc.voice.write" };
        class Token { public string Access, Refresh, Id; public DateTime Until; }
        class Later : Exception { }                                 // no connection to renew it now
        class Dead : Exception { }                                  // the token is no longer good

        readonly Action<DiscordState> told; readonly Thread thread; readonly AutoResetEvent wake = new AutoResetEvent(false); readonly object gate = new object();
        readonly object session = new object(); int generation, connection; string client;
        volatile string id; volatile bool stop, renew; int offline; /* renewals in a row that failed for want of a connection */ volatile NamedPipeClientStream pipe; DiscordState now = new DiscordState { Stage = DiscordStage.Joining }; string verifier, channel; bool refreshed; int asks;

        public DiscordLink(string id, Action<DiscordState> told) { this.id = id ?? ""; this.told = told; thread = new Thread(Run) { IsBackground = true, Name = "Discord" }; thread.Start(); }
        public void Wake() { if (pipe == null && id.Length > 0 && !stop) wake.Set(); }
        public void Use(string other) { lock (session) { if (id != (other ?? "")) wanted = asked = false; id = other ?? ""; EndQuestion(); renew = true; generation++; Cut(); } wake.Set(); }
        public void Stop() { lock (session) { stop = true; wanted = false; EndQuestion(); generation++; Cut(); } wake.Set(); }
        void Cut() { var p = pipe; if (p != null) try { p.Dispose(); } catch (Exception) { } }

        // The user has clicked: only then does Discord show its question.
        public void Consent() { Authorize(false); }
        void Authorize(bool share)
        {
            var b = new byte[48]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); string proof = Url(b), challenge; using (var h = SHA256.Create()) challenge = Url(h.ComputeHash(Encoding.ASCII.GetBytes(proof)));
            Try(delegate { verifier = proof; forShare = share; Tell(DiscordStage.Asking); Send("AUTHORIZE", new Dictionary<string, object> { { "client_id", client }, { "scopes", share ? Scopes.Concat(ShareScopes).ToArray() : Scopes }, { "code_challenge", challenge }, { "code_challenge_method", "S256" } }); });
        }
        public void Set(bool? mute, bool? deaf)
        {
            var a = new Dictionary<string, object>(); if (mute != null) a["mute"] = mute.Value; if (deaf != null) a["deaf"] = deaf.Value; Try(delegate { Send("SET_VOICE_SETTINGS", a); });
        }
        // A client can stop answering one request without dropping the pipe. Release
        // callbacks (and the window they hold) on reply, timeout or disconnect, once.
        internal sealed class PendingReplies
        {
            sealed class Reply
            {
                public Action<Dictionary<string, object>> Done;
                public Timer Deadline;
            }
            readonly Dictionary<string, Reply> pending = new Dictionary<string, Reply>();
            public void Add(string key, Action<Dictionary<string, object>> done, int milliseconds = 10000)
            {
                lock (pending)
                {
                    var reply = new Reply { Done = done };
                    pending.Add(key, reply);
                    reply.Deadline = new Timer(Expire, key, milliseconds, Timeout.Infinite);
                }
            }
            void Expire(object key)
            {
                var back = Take((string)key);
                if (back != null) try { back(null); } catch (Exception e) { Log.Error("discord request timeout", e); }
            }
            public Action<Dictionary<string, object>> Take(string key)
            {
                lock (pending)
                {
                    Reply reply; if (!pending.TryGetValue(key, out reply)) return null;
                    pending.Remove(key); reply.Deadline.Dispose(); return reply.Done;
                }
            }
            public void Clear()
            {
                lock (pending)
                {
                    foreach (var value in pending.Values) value.Deadline.Dispose();
                    pending.Clear();
                }
            }
        }
        readonly PendingReplies waiting = new PendingReplies();
        void Ask(string cmd, Dictionary<string, object> args, Action<Dictionary<string, object>> back, Func<bool> stillWanted = null)
        {
            Try(delegate
            {
                if (now.Stage != DiscordStage.Ready || (stillWanted != null && !stillWanted())) return;
                string n = "a" + Interlocked.Increment(ref asks);
                waiting.Add(n, back);
                Write(1, Json(new Dictionary<string, object> { { "nonce", n }, { "cmd", cmd }, { "args", args ?? new Dictionary<string, object>() } }));
            });
        }
        public void Servers(Action<List<DiscordServer>> back)
        {
            Ask("GET_GUILDS", null, d => back(d == null ? null : Items(d, "guilds").Select(g => new DiscordServer { Id = Str(g, "id"), Name = Str(g, "name") ?? "", Icon = ServerIcon(g) }).Where(g => Number(g.Id)).ToList()));
        }
        public void Channels(string server, Action<List<DiscordChannel>> back)
        {
            Ask("GET_CHANNELS", new Dictionary<string, object> { { "guild_id", server } }, d => back(d == null ? null : Items(d, "channels").Select(c => new DiscordChannel { Id = Str(c, "id"), Name = Str(c, "name") ?? "", Type = Num(c, "type"), Position = Position(c) }).Where(c => Number(c.Id) && (c.Voice || c.Text)).ToList()));
        }
        // Only at a click of the user: force moves out of the channel one is in, null leaves it.
        public void Join(string channel, Action<bool> done) { var a = new Dictionary<string, object> { { "channel_id", channel } }; if (channel != null) a["force"] = true; Ask("SELECT_VOICE_CHANNEL", a, d => done(d != null || channel == null)); }
        public void Show(string channel) { Ask("SELECT_TEXT_CHANNEL", new Dictionary<string, object> { { "channel_id", channel } }, d => { }); }
        internal static bool Number(string s) { return s != null && s.Length > 0 && s.Length <= 22 && s.All(c => c >= '0' && c <= '9'); }
        static IEnumerable<Dictionary<string, object>> Items(Dictionary<string, object> d, string k) { return (Get(d, k) as object[] ?? new object[0]).OfType<Dictionary<string, object>>(); }
        void Try(Action a)
        {
            var p = pipe; if (p == null) { wake.Set(); return; }
            ThreadPool.QueueUserWorkItem(delegate { lock (gate) { if (p != pipe || stop || renew) return; try { a(); } catch (Exception) { if (pipe == p) Cut(); wake.Set(); } } });
        }
        void Check() { if (stop || renew || generation != connection || pipe == null) throw new EndOfStreamException(); }
        static string Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        void Tell(DiscordStage s, string error = null) { DiscordState c; lock (now) { now.Stage = s; now.Error = error; if (s != DiscordStage.Ready) { now.Members = null; now.InChannel = now.Mute = now.Deaf = now.CanShare = now.Sharing = now.NoShare = false; now.Channel = now.ChannelId = now.Guild = now.GuildId = now.Icon = null; } c = now.Copy(); } told(c); }
        void Tell(Action<DiscordState> set) { DiscordState c; lock (now) { set(now); c = now.Copy(); } told(c); }

        // ---------------------------------------------------------------- the thread
        void Run()
        {
            string said = null;
            while (!stop)
            {
                string me; lock (session) { if (stop) break; renew = false; connection = ++generation; me = client = id; EndQuestion(); }
                if (me == "") { Tell(DiscordStage.NoId); wake.WaitOne(); continue; }
                try { for (int i = 0; i < 10 && !stop && !renew; i++) if (WaitNamedPipe(@"\\.\pipe\discord-ipc-" + i, 1) && Connect(i)) { Talk(me); break; } }
                catch (Later) { Tell(DiscordStage.Refused, "Нет связи с Discord"); offline = Math.Min(offline + 1, 6); Cut(); wake.WaitOne(15000 << offline); }
                catch (Exception e) { if (!stop && !renew) { string m = e.GetBaseException().GetType().Name; if (m != said && !(e is EndOfStreamException) && !(e is ObjectDisposedException)) Log.Write("discord: " + m); said = m; } }
                finally { EndQuestion(); Cut(); pipe = null; waiting.Clear(); }
                if (stop || renew) continue; if (now.Stage != DiscordStage.Refused) Tell(DiscordStage.Off); wake.WaitOne(5000);
            }
        }
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool WaitNamedPipe(string name, int ms);
        [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
        [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(uint pid, out uint sessionId);
        [DllImport("kernel32.dll")] static extern uint GetCurrentProcessId();
        static bool Trusted(NamedPipeClientStream p)
        {
            uint pid, ours, theirs;
            if (!GetNamedPipeServerProcessId(p.SafePipeHandle, out pid) || !ProcessIdToSessionId(pid, out theirs) || !ProcessIdToSessionId(GetCurrentProcessId(), out ours) || ours != theirs) return false;
            string path = Native.ProcessPath(pid), name = Path.GetFileNameWithoutExtension(path);
            if (name == null || !(name.Equals("Discord", StringComparison.OrdinalIgnoreCase) || name.Equals("DiscordCanary", StringComparison.OrdinalIgnoreCase) || name.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase))) return false;
            if (!string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)) return false;
            using (var f = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                string maker = Publisher.Of(f);
                return (maker == "Discord Inc." || maker == "Discord Inc" || maker == "Discord, Inc.") && Native.ProcessPath(pid) == path;
            }
        }
        bool Connect(int n)
        {
            var p = new NamedPipeClientStream(".", "discord-ipc-" + n, PipeDirection.InOut, PipeOptions.Asynchronous, System.Security.Principal.TokenImpersonationLevel.Identification);
            try
            {
                p.Connect(2000); if (!Trusted(p)) return false;
                lock (gate) { if (stop || renew) return false; pipe = p; return true; }
            }
            catch (Exception) { return false; }
            finally { if (pipe != p) p.Dispose(); }
        }
        void Talk(string me)
        {
            var p = pipe; channel = null; refreshed = false; waiting.Clear();
            Write(0, Json(new Dictionary<string, object> { { "v", 1 }, { "client_id", me } }));
            while (!stop && !renew)
            {
                int op; string s = Read(p, out op); Check(); if (op == 3) { Write(4, s); continue; } var m = Parse(s);
                if (op == 2) { Tell(DiscordStage.Refused, Num(m, "code") == 4000 ? "Discord не знает такой Client ID" : "Discord отказал"); Log.Write("discord: closed, code " + Num(m, "code")); wake.WaitOne(60000); return; }
                if (op == 1) Handle(m);
            }
        }
        void Handle(Dictionary<string, object> m)
        {
            string cmd = Str(m, "cmd"), evt = Str(m, "evt"); var d = Get(m, "data") as Dictionary<string, object>;
            string nonce = Str(m, "nonce");
            if (!string.IsNullOrEmpty(nonce) && nonce[0] == 'a')
            {
                var back = waiting.Take(nonce); if (back == null) return; // late reply
                if (evt == "ERROR" && cmd != "GET_CHANNEL") Log.Write("discord: " + cmd + " refused, code " + Num(d, "code"));
                back(evt == "ERROR" ? null : d ?? new Dictionary<string, object>()); return;
            }
            if (evt == "ERROR") { Failed(cmd, Num(d, "code")); return; }
            if (cmd == "DISPATCH")
            {
                if (evt == "READY") { if (!AskFirst()) SignIn(); }
                else if (evt == "VOICE_SETTINGS_UPDATE") Voice(d);
                else if (evt == "VOICE_CHANNEL_SELECT") Channel(Str(d, "channel_id"));
                else if (evt == ShareEvent) { bool? on = Shares(d); if (on.HasValue && now.Stage == DiscordStage.Ready && now.CanShare && now.InChannel) Tell(s => s.Sharing = on.Value); }
                else if (Array.IndexOf(VoiceEvents, evt) >= 0) MemberEvent(evt, d);
                return;
            }
            switch (cmd)
            {
                case "AUTHORIZE":
                    if (verifier == null) break;
                    bool screen = forShare; string proof = verifier; EndQuestion();
                    var token = Exchange_("authorization_code", new Dictionary<string, string> { { "code", Str(d, "code") }, { "code_verifier", proof }, { "redirect_uri", Redirect } });
                    if (token != null) Auth(token); else if (screen) SignIn(); else Tell(DiscordStage.Refused, "Проверьте Public Client и Redirects");
                    break;
                case "AUTHENTICATE":
                    Tell(DiscordStage.Ready); Send("SUBSCRIBE", new Dictionary<string, object>(), "VOICE_SETTINGS_UPDATE"); Send("SUBSCRIBE", new Dictionary<string, object>(), "VOICE_CHANNEL_SELECT"); Send("GET_VOICE_SETTINGS", null); Send("GET_SELECTED_VOICE_CHANNEL", null);
                    { bool may = MayShare(d); if (may || asked) Tell(s => { s.CanShare = may; s.NoShare = !may; }); if (may) Send("SUBSCRIBE", new Dictionary<string, object>(), ShareEvent); }
                    break;
                case "GET_VOICE_SETTINGS": case "SET_VOICE_SETTINGS": Voice(d); break;
                case "GET_SELECTED_VOICE_CHANNEL":
                    if (d == null) { Channel(null); break; } ListenTo(Str(d, "id")); Name(d); break;
                case "GET_CHANNEL": if (d != null && Str(d, "id") == channel) Name(d); break;
                case "GET_GUILD": Tell(s => { if (s.InChannel && s.GuildId == Str(d, "id")) { s.Guild = Str(d, "name"); s.Icon = ServerIcon(d); } }); break;
            }
        }
        void SignIn()
        {
            var t = Load(); if (t == null) { Tell(DiscordStage.NoConsent); return; }
            Tell(DiscordStage.Joining);
            if (t.Until < DateTime.UtcNow.AddDays(1)) { var n = Renew(t); if (n != null) t = n; else if (now.Stage == DiscordStage.NoConsent) t = null; else if (t.Until <= DateTime.UtcNow) throw new Later(); else Tell(DiscordStage.Joining); refreshed = n != null; }
            if (t != null) Auth(t);
        }
        void Failed(string cmd, int code)
        {
            Log.Write("discord: " + cmd + " refused, code " + code);
            if (cmd == "AUTHORIZE")
            {
                if (verifier == null) return;
                bool screen = forShare; EndQuestion();
                if (screen) SignIn(); else Tell(DiscordStage.Refused, "Нажмите, чтобы повторить");
            }
            else if (cmd == "AUTHENTICATE") { if (refreshed) { Tell(DiscordStage.NoConsent); return; } var t = Renew(Load()); if (t != null) Auth(t); else if (now.Stage != DiscordStage.NoConsent) throw new Later(); }
            else if (cmd == "SET_VOICE_SETTINGS") Send("GET_VOICE_SETTINGS", null); // show what is really so
        }
        void Voice(Dictionary<string, object> d) { if (d == null) return; object a = Get(d, "mute"), b = Get(d, "deaf"); Tell(s => { if (a is bool) s.Mute = (bool)a; if (b is bool) s.Deaf = (bool)b; }); }
        void Channel(string c)
        {
            ListenTo(c); if (c == null) { Tell(s => { s.Members = null; s.Sharing = s.InChannel = false; s.Channel = s.ChannelId = s.Guild = s.GuildId = s.Icon = null; }); return; }
            Tell(s => { if (s.ChannelId != c) s.Sharing = false; s.Members = null; s.InChannel = true; s.Channel = "…"; s.ChannelId = c; s.Guild = s.GuildId = s.Icon = null; }); Send("GET_CHANNEL", new Dictionary<string, object> { { "channel_id", c } });
        }
        void Name(Dictionary<string, object> d)
        {
            string g = Str(d, "guild_id"); var people = Roster(d); Tell(s => { if (s.ChannelId != Str(d, "id")) s.Sharing = false; s.Members = people; s.InChannel = true; s.Channel = Str(d, "name") ?? ""; s.ChannelId = Str(d, "id"); s.Guild = s.Icon = null; s.GuildId = g; });
            if (!string.IsNullOrEmpty(g)) Send("GET_GUILD", new Dictionary<string, object> { { "guild_id", g } });
        }
        void Auth(Token t) { Check(); if (t.Id != client) return; Send("AUTHENTICATE", new Dictionary<string, object> { { "access_token", t.Access } }); }

        // ---------------------------------------------------------------- the pipe: opcode, length, JSON
        void Send(string cmd, Dictionary<string, object> args, string evt = null)
        {
            var m = new Dictionary<string, object> { { "nonce", Interlocked.Increment(ref asks).ToString() }, { "cmd", cmd }, { "args", args ?? new Dictionary<string, object>() } }; if (evt != null) m["evt"] = evt; Write(1, Json(m));
        }
        void Write(int op, string s)
        {
            var b = Encoding.UTF8.GetBytes(s); var f = new byte[b.Length + 8]; BitConverter.GetBytes(op).CopyTo(f, 0); BitConverter.GetBytes(b.Length).CopyTo(f, 4); b.CopyTo(f, 8);
            var p = pipe; if (p == null) throw new EndOfStreamException(); lock (gate) { if (!p.WriteAsync(f, 0, f.Length).Wait(3000)) throw new IOException("no answer from the pipe"); }
        }
        static string Read(Stream p, out int op)
        {
            var h = Bytes(p, 8); op = BitConverter.ToInt32(h, 0); int n = BitConverter.ToInt32(h, 4); if (n < 0 || n > 16000000) throw new InvalidDataException("damaged frame"); return Encoding.UTF8.GetString(Bytes(p, n));
        }
        static byte[] Bytes(Stream p, int n) { var b = new byte[n]; int at = 0; while (at < n) { int k = p.ReadAsync(b, at, n - at).Result; if (k <= 0) throw new EndOfStreamException(); at += k; } return b; }
        static JavaScriptSerializer Tool { get { return new JavaScriptSerializer { MaxJsonLength = 32000000 }; } }
        static string Json(object o) { return Tool.Serialize(o); }
        static Dictionary<string, object> Parse(string s) { return Tool.DeserializeObject(s) as Dictionary<string, object> ?? new Dictionary<string, object>(); }
        static object Get(Dictionary<string, object> d, string k) { object v; return d != null && d.TryGetValue(k, out v) ? v : null; }
        static string Str(Dictionary<string, object> d, string k) { return Get(d, k) as string; }
        static int Position(Dictionary<string, object> d) { object value = Get(d, "position"); return value is int ? (int)value : -1; }
        static int Num(Dictionary<string, object> d, string k) { object v = Get(d, k); return v is int ? (int)v : 0; }

        // ---------------------------------------------------------------- the token
        static string FileName { get { return Path.Combine(Log.Dir, "discord.dat"); } }
        internal static void SaveConsent(string path, byte[] encrypted)
        {
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(temp, encrypted);
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        Token Load()
        {
            try
            {
                if (!File.Exists(FileName)) return null; var d = Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(FileName), null, DataProtectionScope.CurrentUser)));
                var t = new Token { Access = Str(d, "access"), Refresh = Str(d, "refresh"), Id = Str(d, "id"), Until = new DateTime(long.Parse(Str(d, "until")), DateTimeKind.Utc) }; return t.Id == client && t.Access != null ? t : null;
            }
            catch (Exception e) { Log.Write("discord: the saved consent cannot be read: " + e.GetBaseException().GetType().Name); return null; }
        }
        // Null: a new consent is needed, or there is no connection now; the island says which.
        Token Renew(Token t)
        {
            refreshed = true; if (t == null || t.Refresh == null) { Tell(DiscordStage.NoConsent); return null; }
            try { var n = Exchange_("refresh_token", new Dictionary<string, string> { { "refresh_token", t.Refresh } }); if (n != null) { offline = 0; return n; } Tell(DiscordStage.Refused, "Нет связи с Discord"); return null; }
            catch (Dead) { lock (session) { Check(); try { File.Delete(FileName); } catch (IOException) { } } Tell(DiscordStage.NoConsent); return null; }
        }
        Token Exchange_(string kind, Dictionary<string, string> more)
        {
            Check(); string me = client; int mine = connection;
            var body = new StringBuilder("client_id=" + me + "&grant_type=" + kind); foreach (var i in more) body.Append("&" + i.Key + "=" + Uri.EscapeDataString(i.Value ?? ""));
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; var q = (HttpWebRequest)WebRequest.Create("https://discord.com/api/oauth2/token"); q.Method = "POST"; q.ContentType = "application/x-www-form-urlencoded"; q.UserAgent = "MacShell/1.0"; q.Timeout = 12000;
                var b = Encoding.ASCII.GetBytes(body.ToString()); using (var s = q.GetRequestStream()) s.Write(b, 0, b.Length);
                using (var a = q.GetResponse()) using (var r = new StreamReader(a.GetResponseStream()))
                {
                    var d = Parse(r.ReadToEnd()); int left = Num(d, "expires_in"); var t = new Token { Access = Str(d, "access_token"), Refresh = Str(d, "refresh_token"), Id = me, Until = DateTime.UtcNow.AddSeconds(left > 0 ? left : 86400) }; if (t.Access == null) return null;
                    lock (session)
                    {
                        Check(); if (mine != generation || me != id) throw new EndOfStreamException();
                        try { SaveConsent(FileName, ProtectedData.Protect(Encoding.UTF8.GetBytes(Json(new Dictionary<string, object> { { "access", t.Access }, { "refresh", t.Refresh }, { "id", t.Id }, { "until", t.Until.Ticks.ToString() } })), null, DataProtectionScope.CurrentUser)); } catch (Exception e) { Log.Write("discord: the consent was not saved: " + e.GetType().Name); } return t;
                    }
                }
            }
            catch (WebException e)
            {
                using (var a = e.Response as HttpWebResponse) { Check(); Log.Write("discord: token " + kind + ": " + (a != null ? ((int)a.StatusCode).ToString() : e.Status.ToString())); if (a != null && kind == "refresh_token" && ((int)a.StatusCode == 400 || (int)a.StatusCode == 401)) throw new Dead(); return null; }
            }
        }
    }
}
