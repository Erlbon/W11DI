using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using W11DI.Inf;

namespace W11DI.Index
{
    /// <summary>Builds the index for every 7z pack in a folder. Unchanged packs are skipped.</summary>
    public sealed class PackIndexer
    {
        private readonly SevenZip sevenZip;
        private readonly Action<string> log;

        public PackIndexer(SevenZip sevenZip, Action<string> log)
        {
            this.sevenZip = sevenZip;
            this.log = log ?? (s => { });
        }

        public static string[] FindPacks(string packsDir)
        {
            var packs = Directory.GetFiles(packsDir, "*.7z", SearchOption.TopDirectoryOnly);
            Array.Sort(packs, StringComparer.OrdinalIgnoreCase);
            return packs;
        }

        /// <returns>Number of packs that were (re)indexed.</returns>
        public int IndexFolder(string packsDir, bool force)
        {
            int done = 0;
            foreach (var pack in FindPacks(packsDir))
            {
                string name = Path.GetFileName(pack);
                if (!force && IndexStore.IsCurrent(pack)) { log("up to date  " + name); continue; }
                var sw = Stopwatch.StartNew();
                int infs, failed;
                var entries = IndexPack(pack, out infs, out failed);
                IndexStore.Write(pack, entries);
                log(string.Format("indexed     {0}: {1} INFs, {2} hardware IDs, {3} unreadable, {4:0}s",
                    name, infs, entries.Count, failed, sw.Elapsed.TotalSeconds));
                done++;
            }
            return done;
        }

        public List<DriverEntry> IndexPack(string pack, out int infCount, out int failed)
        {
            string tmp = Path.Combine(Path.GetTempPath(), "W11DI", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            try
            {
                sevenZip.ExtractInfsAndCatalogs(pack, tmp);
                return IndexExtracted(Path.GetFileNameWithoutExtension(pack), tmp, out infCount, out failed);
            }
            finally
            {
                DeleteTree(tmp);
            }
        }

        /// <summary>Reads every INF below a folder that holds a pack's extracted INFs and catalogs.</summary>
        public static List<DriverEntry> IndexExtracted(string packName, string root, out int infCount, out int failed)
        {
            var entries = new List<DriverEntry>();
            infCount = 0;
            failed = 0;
            string rootFull = Path.GetFullPath(root).TrimEnd('\\') + "\\";
            foreach (var file in Directory.EnumerateFiles(root, "*.inf", SearchOption.AllDirectories))
            {
                infCount++;
                string rel = Path.GetFullPath(file).Substring(rootFull.Length);
                string dir = Path.GetDirectoryName(file);
                try
                {
                    var inf = InfFile.Load(file);
                    entries.AddRange(InfReader.Read(packName, rel, inf, n => File.Exists(Path.Combine(dir, n))));
                }
                catch (Exception)
                {
                    failed++;
                }
            }
            return entries;
        }

        internal static void DeleteTree(string dir)
        {
            for (int i = 0; i < 5; i++)
            {
                try
                {
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    return;
                }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
        }
    }
}
