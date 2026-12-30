using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace W11DI.Index
{
    /// <summary>
    /// The index lives next to the packs: one tab-separated file per pack in "W11DI-index". The first line records the
    /// pack's size and time, so a changed pack is indexed again and an unchanged one never is.
    /// </summary>
    public static class IndexStore
    {
        public const string FolderName = "W11DI-index";
        private const string Magic = "#W11DI-index";
        private const int FormatVersion = 2; // 2: the stamp is size + content hash, not size + file time

        public static string IndexFileFor(string packPath)
        {
            string dir = Path.Combine(Path.GetDirectoryName(packPath) ?? ".", FolderName);
            return Path.Combine(dir, Path.GetFileNameWithoutExtension(packPath) + ".tsv");
        }

        /// <summary>
        /// Size plus a hash of the pack's first and last megabyte. Not the file time: copying the packs to a stick (FAT keeps
        /// 2-second steps in local time) would make a good index look stale, and W11DI would try to index again on the stick.
        /// </summary>
        public static string Stamp(string packPath)
        {
            const int chunk = 1024 * 1024;
            using (var fs = new FileStream(packPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var sha = System.Security.Cryptography.SHA1.Create())
            {
                long len = fs.Length;
                var buf = new byte[chunk];
                int n = ReadUpTo(fs, buf, chunk);
                sha.TransformBlock(buf, 0, n, null, 0);
                if (len > chunk)
                {
                    fs.Seek(Math.Max(chunk, len - chunk), SeekOrigin.Begin);
                    n = ReadUpTo(fs, buf, chunk);
                    sha.TransformBlock(buf, 0, n, null, 0);
                }
                sha.TransformFinalBlock(new byte[0], 0, 0);
                return len.ToString(CultureInfo.InvariantCulture) + "\t" + BitConverter.ToString(sha.Hash).Replace("-", "");
            }
        }

        private static int ReadUpTo(Stream s, byte[] buf, int count)
        {
            int total = 0, n;
            while (total < count && (n = s.Read(buf, total, count - total)) > 0) total += n;
            return total;
        }

        public static bool IsCurrent(string packPath)
        {
            string file = IndexFileFor(packPath);
            if (!File.Exists(file)) return false;
            using (var r = new StreamReader(file, Encoding.UTF8))
            {
                string head = r.ReadLine();
                return head == Header(packPath);
            }
        }

        private static string Header(string packPath)
        {
            return Magic + "\t" + FormatVersion + "\t" + Stamp(packPath);
        }

        public static void Write(string packPath, IEnumerable<DriverEntry> entries)
        {
            string file = IndexFileFor(packPath);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            string tmp = file + ".part";
            using (var w = new StreamWriter(tmp, false, new UTF8Encoding(false)))
            {
                w.WriteLine(Header(packPath));
                foreach (var e in entries)
                {
                    w.WriteLine(string.Join("\t", new[]
                    {
                        Clean(e.InfPath), e.Group.ToString(CultureInfo.InvariantCulture), Clean(e.Decoration),
                        Clean(e.HardwareId), e.IdIndex.ToString(CultureInfo.InvariantCulture), Clean(e.Description),
                        Clean(e.Class), Clean(e.ClassGuid), Clean(e.Provider), e.DateText, Clean(e.Version),
                        e.Signed ? "1" : "0",
                    }));
                }
            }
            if (File.Exists(file)) File.Delete(file);
            File.Move(tmp, file);
        }

        public static List<DriverEntry> Read(string indexFile)
        {
            var list = new List<DriverEntry>();
            string pack = Path.GetFileNameWithoutExtension(indexFile);
            using (var r = new StreamReader(indexFile, Encoding.UTF8))
            {
                string head = r.ReadLine();
                if (head == null || !head.StartsWith(Magic + "\t" + FormatVersion + "\t", StringComparison.Ordinal))
                    return list;
                string line;
                while ((line = r.ReadLine()) != null)
                {
                    var f = line.Split('\t');
                    if (f.Length < 12) continue;
                    DateTime date = DateTime.MinValue;
                    if (f[9].Length > 0)
                        DateTime.TryParseExact(f[9], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
                    list.Add(new DriverEntry
                    {
                        Pack = pack, InfPath = f[0], Group = int.Parse(f[1], CultureInfo.InvariantCulture),
                        Decoration = f[2], HardwareId = f[3], IdIndex = int.Parse(f[4], CultureInfo.InvariantCulture),
                        Description = f[5], Class = f[6], ClassGuid = f[7], Provider = f[8], Date = date,
                        Version = f[10], Signed = f[11] == "1",
                    });
                }
            }
            return list;
        }

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            return s.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
        }
    }
}
