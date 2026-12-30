using System;
using System.Collections.Generic;
using System.Linq;
using W11DI.Inf;

namespace W11DI.Index
{
    /// <summary>
    /// The loaded index, reduced to what applies to one Windows: for each [Manufacturer] line of each INF only the
    /// most specific decoration that applies is kept, as Windows itself would choose.
    /// </summary>
    public sealed class DriverIndex
    {
        private readonly Dictionary<string, List<DriverEntry>> byId =
            new Dictionary<string, List<DriverEntry>>(StringComparer.OrdinalIgnoreCase);

        public int EntryCount { get; private set; }
        public int PackCount { get; private set; }
        public bool HasOnline { get; private set; }

        /// <summary>Where this index looked, for the reasons on the rows.</summary>
        public string Where { get { return !HasOnline ? "in the packs" : PackCount == 0 ? "online" : "in the packs or online"; } }

        /// <summary>Reads the index of each pack in the folder. An index whose pack is gone or changed does not count.</summary>
        public static DriverIndex LoadFolder(string packsDir, OsInfo os)
        {
            var all = new List<DriverEntry>();
            int packs = 0;
            foreach (var p in PackIndexer.FindPacks(packsDir))
            {
                if (!IndexStore.IsCurrent(p)) continue;
                all.AddRange(IndexStore.Read(IndexStore.IndexFileFor(p)));
                packs++;
            }
            var idx = FromEntries(all, os);
            idx.PackCount = packs;
            return idx;
        }

        public static DriverIndex FromEntries(IEnumerable<DriverEntry> entries, OsInfo os)
        {
            // Best applicable decoration per INF manufacturer line.
            var best = new Dictionary<string, Decoration>(StringComparer.OrdinalIgnoreCase);
            var list = new List<DriverEntry>(entries);
            foreach (var e in list)
            {
                var d = e.ParsedDecoration;
                if (!d.AppliesTo(os)) continue;
                Decoration cur;
                if (!best.TryGetValue(e.GroupKey, out cur) || d.Specificity > cur.Specificity) best[e.GroupKey] = d;
            }
            var idx = new DriverIndex();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in list)
            {
                Decoration b;
                if (!best.TryGetValue(e.GroupKey, out b) || !string.Equals(b.Raw, e.Decoration, StringComparison.OrdinalIgnoreCase))
                    continue;
                // One row per INF and hardware ID is enough (several models lines may list the same ID).
                if (!seen.Add(e.Key + "|" + e.HardwareId)) continue;
                List<DriverEntry> l;
                if (!idx.byId.TryGetValue(e.HardwareId, out l)) { l = new List<DriverEntry>(); idx.byId[e.HardwareId] = l; }
                l.Add(e);
                idx.EntryCount++;
            }
            return idx;
        }

        /// <summary>This index with the finds of the online lookup added (one list).</summary>
        public DriverIndex WithOnline(IEnumerable<DriverEntry> entries, OsInfo os)
        {
            var idx = FromEntries(byId.Values.SelectMany(l => l).Concat(entries), os);
            idx.PackCount = PackCount;
            idx.HasOnline = true;
            return idx;
        }

        public IReadOnlyList<DriverEntry> Lookup(string hardwareId)
        {
            List<DriverEntry> l;
            return byId.TryGetValue(hardwareId ?? "", out l) ? l : (IReadOnlyList<DriverEntry>)new DriverEntry[0];
        }
    }
}
