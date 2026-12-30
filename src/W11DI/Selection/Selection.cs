using System;
using System.Collections.Generic;
using System.IO;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Matching;

namespace W11DI.Selection
{
    /// <summary>Which devices the window's list shows (the short list first, all devices one click away).</summary>
    public enum ListFilter
    {
        /// <summary>Devices with something to say: a missing driver, a newer driver, or a core warning.</summary>
        Suggested,
        /// <summary>Devices without a working driver.</summary>
        Missing,
        /// <summary>Every device the scan found.</summary>
        All,
    }

    /// <summary>
    /// One device row as the person sees it: ticked or not, and which candidate driver is picked. Holds no window code,
    /// so the rules about what may be installed can be tested without a window.
    /// </summary>
    public sealed class Choice
    {
        public readonly Decision Decision;
        public bool Ticked;
        public Candidate Chosen;

        public Choice(Decision decision)
        {
            Decision = decision;
            Ticked = decision.Ticked;   // only the engine's own picks start ticked; core warnings never do
            Chosen = decision.Best;
        }

        public bool Core { get { return Chosen == null ? Decision.Core : Matcher.IsCore(Decision.Device, Chosen.Entry); } }

        /// <summary>A row can be ticked only when there is a driver to install.</summary>
        public bool CanTick { get { return Decision.Best != null; } }

        /// <summary>The best pick first, then the alternatives.</summary>
        public List<Candidate> Candidates
        {
            get
            {
                var l = new List<Candidate>();
                if (Decision.Best != null) l.Add(Decision.Best);
                l.AddRange(Decision.Alternatives);
                return l;
            }
        }

        /// <summary>Ticked although the engine did not tick it, or with another driver than the engine's pick.</summary>
        public bool ChangedByHand
        {
            get { return Ticked != Decision.Ticked || (Ticked && !ReferenceEquals(Chosen, Decision.Best)); }
        }
    }

    public static class SelectionRules
    {
        public static bool Shows(Decision d, ListFilter filter)
        {
            switch (filter)
            {
                case ListFilter.All: return true;
                case ListFilter.Missing: return d.Device.MissingDriver;
                default: return d.Verdict != Verdict.None || d.Device.MissingDriver;
            }
        }

        public static int Count(IEnumerable<Decision> decisions, ListFilter filter)
        {
            int n = 0;
            foreach (var d in decisions) if (Shows(d, filter)) n++;
            return n;
        }

        /// <summary>The ticked core devices. Install asks once for all of them together.</summary>
        public static List<Choice> TickedCore(IEnumerable<Choice> rows)
        {
            var l = new List<Choice>();
            foreach (var r in rows) if (r.Ticked && r.Chosen != null && r.Core) l.Add(r);
            return l;
        }

        /// <summary>
        /// Turns the ticked rows into what the installer takes: one decision per ticked device, marked Install, carrying the
        /// picked candidate. Unticked rows and rows without a driver are left out. The originals are not changed.
        /// Call this only after the person has confirmed the core devices in <see cref="TickedCore"/>.
        /// </summary>
        public static List<Decision> ToRun(IEnumerable<Choice> rows)
        {
            var l = new List<Decision>();
            foreach (var r in rows)
            {
                if (!r.Ticked || r.Chosen == null) continue;
                var d = r.Decision;
                string reason = d.Reason;
                if (!d.Ticked) reason += " (ticked by hand" + (r.Core ? ", core device confirmed" : "") + ")";
                if (!ReferenceEquals(r.Chosen, d.Best)) reason += " (another driver than the best pick, chosen by hand)";
                var copy = new Decision { Device = d.Device, Core = r.Core, Verdict = Verdict.Install, Reason = reason, Best = r.Chosen };
                foreach (var c in r.Candidates) if (!ReferenceEquals(c, r.Chosen)) copy.Alternatives.Add(c);
                l.Add(copy);
            }
            return l;
        }

        /// <summary>
        /// Devices that are not in the run but that a package in it fits, so Windows may put it on them too (live test
        /// 2026-11-29). The window lists them in its one question before installing.
        /// </summary>
        public static List<Device> AlsoChanged(IList<Decision> toRun, Func<DriverEntry, List<Device>> fitting)
        {
            var inRun = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in toRun) inRun.Add(d.Device.Id);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var l = new List<Device>();
            foreach (var d in toRun)
            {
                if (d.Best == null) continue;
                foreach (var dev in fitting(d.Best.Entry) ?? new List<Device>())
                    if (!inRun.Contains(dev.Id) && seen.Add(dev.Id)) l.Add(dev);
            }
            return l;
        }

        /// <summary>
        /// Headless runs (core devices never changed headless): ticked decisions whose driver package would also
        /// land on a core device that is not itself in the run, with that core device.
        /// </summary>
        public static Dictionary<Decision, Device> HeldBackHeadless(IList<Decision> decisions, Func<DriverEntry, List<Device>> fitting)
        {
            var ticked = new List<Decision>();
            foreach (var d in decisions) if (d.Ticked && d.Best != null) ticked.Add(d);
            var inRun = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in ticked) inRun.Add(d.Device.Id);
            // Per package: the first core device outside the run that it fits.
            var corePerPackage = new Dictionary<string, Device>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in ticked)
            {
                string key = d.Best.Entry.Key;
                if (corePerPackage.ContainsKey(key)) continue;
                foreach (var dev in fitting(d.Best.Entry) ?? new List<Device>())
                    if (!inRun.Contains(dev.Id) && Matcher.IsCore(dev, d.Best.Entry)) { corePerPackage[key] = dev; break; }
            }
            // A package is installed once for all its devices: every ticked device that shares a held package is held too.
            var held = new Dictionary<Decision, Device>();
            foreach (var d in ticked)
            {
                Device core;
                if (corePerPackage.TryGetValue(d.Best.Entry.Key, out core)) held[d] = core;
            }
            return held;
        }
    }

    /// <summary>Finds the pack folder when the window starts.</summary>
    public static class PacksLocator
    {
        public static bool HasPacks(string dir)
        {
            try { return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) && Directory.GetFiles(dir, "*.7z").Length > 0; }
            catch (Exception) { return false; }
        }

        /// <summary>The remembered folder if it still holds packs; else a "drivers" folder next to the exe, or the exe's own folder.</summary>
        public static string Resolve(string remembered, string exeDir)
        {
            if (HasPacks(remembered)) return Path.GetFullPath(remembered);
            if (!string.IsNullOrEmpty(exeDir))
            {
                foreach (var c in new[] { Path.Combine(exeDir, "drivers"), exeDir })
                    if (HasPacks(c)) return Path.GetFullPath(c);
            }
            return null;
        }
    }

    /// <summary>Whether the index next to the packs covers every pack as it is now.</summary>
    public sealed class IndexStatus
    {
        public int Packs;
        public readonly List<string> NotIndexed = new List<string>();

        public bool Ok { get { return Packs > 0 && NotIndexed.Count == 0; } }

        public string Text
        {
            get
            {
                if (Packs == 0) return "no packs in this folder";
                if (NotIndexed.Count == 0) return "index OK, " + Packs + " packs";
                if (NotIndexed.Count == Packs) return "no index yet (" + Packs + " packs)";
                return NotIndexed.Count + " of " + Packs + " packs not indexed or changed";
            }
        }

        public static IndexStatus Check(string packsDir)
        {
            var s = new IndexStatus();
            if (!PacksLocator.HasPacks(packsDir)) return s;
            foreach (var p in PackIndexer.FindPacks(packsDir))
            {
                s.Packs++;
                if (!IndexStore.IsCurrent(p)) s.NotIndexed.Add(Path.GetFileName(p));
            }
            return s;
        }
    }
}
