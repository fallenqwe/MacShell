// One model and shell worker. Each monitor has its own windows, transform,
// animation, hover timers and AppBar reservation, in that monitor's physical pixels.
using System;
using System.Collections.Generic;
using System.Linq;

namespace MacShell
{
    public partial class DockModule
    {
        DockModule owner;
        readonly List<DockModule> mirrors = new List<DockModule>();
        bool allScreens;

        static DockModule OnScreen(MonitorInfo m)
        {
            var root = current;
            if (m == null || root == null || root.stopped) return null;
            if (root.mon?.Device == m.Device) return root;
            return root.mirrors.FirstOrDefault(d => !d.stopped && d.mon.Device == m.Device);
        }

        static DockModule ForWindow(IntPtr h)
        {
            var root = current;
            if (root == null || root.mirrors.Count == 0) return root;
            var m = Native.MonitorFromWindow(h, 2);
            return root.mirrors.FirstOrDefault(d => !d.stopped && d.mon.Handle == m) ?? root;
        }

        internal bool Contains(POINT p)
        {
            if (mon == null) return false;
            var b = mon.Bounds;
            return p.X >= b.Left && p.X < b.Right && p.Y >= b.Top && p.Y < b.Bottom;
        }

        // The Docks that have the islands beside them.
        internal static List<DockModule> WithWidgets
        {
            get
            {
                var l = new List<DockModule>(); var root = current;
                if (root == null || root.stopped) return l;
                l.Add(root); if (Features.Active("widgetsAll")) l.AddRange(root.mirrors.Where(d => !d.stopped));
                return l;
            }
        }

        internal static IntPtr BackOn(MonitorInfo m) { return OnScreen(m)?.back?.Handle ?? IntPtr.Zero; }

        internal static IntPtr BackAt(RECT icon)
        {
            var root = current;
            if (root == null || root.stopped) return IntPtr.Zero;
            int x = icon.Left + icon.Width / 2, y = icon.Top + icon.Height / 2;
            foreach (var d in root.mirrors)
            {
                var b = d.mon.Bounds;
                if (x >= b.Left && x < b.Right && y >= b.Top && y < b.Bottom) return d.back.Handle;
            }
            return root.back.Handle;
        }

        internal static bool UsesEdge(MonitorInfo m)
        {
            return Features.Active("dock") && (m.Primary || Features.Active("dockAll") && Others(MonitorInfo.All(), CcNative.VirtualScreens()).Any(o => o.Device == m.Device));
        }

        // The monitors for a Dock besides the main one: not those that only a driver makes.
        // When the main one is such too, as with Remote Desktop, all of them count.
        internal static List<MonitorInfo> Others(List<MonitorInfo> screens, HashSet<string> driven)
        {
            var primary = screens.FirstOrDefault(m => m.Primary) ?? screens.FirstOrDefault();
            return screens.Where(m => m.Device != primary.Device && (driven.Contains(primary.Device) || !driven.Contains(m.Device))).ToList();
        }

        internal static int Reservation(MonitorInfo m, bool hidden, double scale, double gap)
        {
            return hidden ? (int)Math.Round(gap * m.Scale)
                : (int)Math.Ceiling(((PanelH + Margin) * scale + Math.Max(ReserveExtra, gap)) * m.Scale);
        }

        // Configuration, hot-plug and a change of primary monitor all converge here.
        // Do not fall back to primary for a second panel while its display is missing.
        void SyncScreens()
        {
            if (stopped) return;
            var screens = MonitorInfo.All();
            if (screens.Count == 0) return;
            var primary = screens.FirstOrDefault(m => m.Primary) ?? screens[0];
            allScreens = Features.Active("dockAll");
            var others = allScreens ? Others(screens, CcNative.VirtualScreens()) : new List<MonitorInfo>();
            foreach (var d in mirrors.ToArray())
            {
                if (others.Any(m => m.Device == d.mon.Device)) continue;
                mirrors.Remove(d);
                d.Stop();
            }
            if (mon.Device != primary.Device) bar.Release();
            PlaceOn(primary);
            if (!allScreens || !loaded) return;
            foreach (var m in others)
            {
                var mirror = mirrors.FirstOrDefault(d => d.mon.Device == m.Device);
                if (mirror != null) { mirror.PlaceOn(m); continue; }
                var next = new DockModule { owner = this, worker = worker, ui = ui };
                try
                {
                    next.StartPanel(m);
                    next.CopyItems(this, true);
                    next.binHasFiles = binHasFiles;
                    next.loaded = true;
                    if (iconPx == next.iconPx && binEmpty != null)
                    {
                        next.binEmpty = binEmpty; next.binFull = binFull; next.SetBinIcon();
                        next.start.Rest = start.Rest; next.start.Big = start.Big;
                        next.overview.Rest = overview.Rest; next.overview.Big = overview.Big;
                        next.games.Rest = games.Rest; next.games.Big = games.Big;
                        next.wallpapers.Rest = wallpapers.Rest; next.wallpapers.Big = wallpapers.Big;
                        foreach (var app in next.apps) if (!app.IconAsked) next.AskIcon(app);
                    }
                    else next.ReloadIcons();
                    next.MarkReady();
                    mirrors.Add(next);
                }
                catch (Exception e) { next.Stop(); Log.Error("secondary Dock", e); }
            }
        }

        bool eachWindow = Features.Active("dockEach");
        void OnFeatures()
        {
            if (stopped) return;
            ShelfWindow.PrepareGames(Features.Active("games"));
            if (Features.Active("dockAll") != allScreens) SyncScreens();
            if (Features.Active("dockEach") != eachWindow) { eachWindow = !eachWindow; QueueScan(); }
            ApplySettings();
            foreach (var d in mirrors) d.ApplySettings();
        }

        void MarkReady()
        {
            if (asked) return;
            asked = true;
            worker.Post(delegate { Post(delegate { ready = true; Kick(); }); });
        }

        // Never share X, hover, press or animation fields. Reuse the item on the
        // destination screen when an app changes title or moves in the pin order.
        void CopyItems(DockModule source, bool arrange)
        {
            bool dirty = false;
            if (arrange || apps.Count != source.apps.Count)
            {
                var old = apps.ToDictionary(a => a.Token);
                apps.Clear();
                foreach (var model in source.apps)
                {
                    Item i;
                    if (!old.TryGetValue(model.Token, out i))
                    {
                        i = new Item { Kind = Kind.App, Token = model.Token, Grow = loaded ? 0 : 1 };
                        if (source.iconPx == iconPx && model.Rest != null)
                        { i.Rest = model.Rest; i.Big = model.Big; i.IconAsked = true; }
                    }
                    apps.Add(i);
                }
                if (hovered?.Kind == Kind.App && !apps.Contains(hovered)) hovered = null;
                if (pressed?.Kind == Kind.App && !apps.Contains(pressed)) pressed = null;
                arrange = true;
            }
            for (int n = 0; n < apps.Count; n++)
            {
                var i = apps[n]; var from = source.apps[n];
                dirty |= i.Count != from.Count || i.Attention != from.Attention || WindowsChanged(i.Wins, from.Wins, i == hovered || i == walk || i == dropOn);
                i.Pin = from.Pin; i.Name = from.Name; i.Key = from.Key;
                i.Aumid = from.Aumid; i.Exe = from.Exe; i.Args = from.Args; i.Icon = from.Icon;
                i.Wins = from.Wins; i.Count = from.Count; i.Attention = from.Attention; i.Of = from.Of; i.All = from.All; i.Tip = from.Tip;
                if (i.Bounce >= 0 && i.All > i.BounceWins) i.FinishJump(clock.Elapsed.TotalSeconds);
                if (loaded && !i.IconAsked) AskIcon(i);
            }
            if (arrange) Relayout();
            else if (dirty) Kick();
        }

        void BroadcastPins()
        {
            var root = owner ?? this;
            if (root != this) root.CopyItems(this, true);
            foreach (var d in root.mirrors) if (d != this) d.CopyItems(this, true);
        }

        internal void LeaveCalled(bool giveBack = false)
        {
            if (stopped || !called) return;
            if (giveBack && stay != null) { EndCall(); return; }
            POINT p; Native.GetCursorPos(out p);
            calledFrom = Near(p); calledAt = Environment.TickCount;
            // Launchpad may have waited for release through the entire first volume drag.
            stay?.LeaveLaunchpad(calledAt);
            callTimer.Start(); Uncall();
        }
    }
}
