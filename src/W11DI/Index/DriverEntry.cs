using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using W11DI.Inf;

namespace W11DI.Index
{
    /// <summary>One hardware ID listed by one models line of one INF in one pack: a row of the index.</summary>
    public sealed class DriverEntry
    {
        public string Pack;          // pack file name without extension, e.g. DP_zUSB3_26000
        public string InfPath;       // path inside the pack, backslashes, e.g. AMD\FORCED\USB_3.0\7x64\...\amdxhc.inf
        public int Group;            // which [Manufacturer] line of the INF this came from
        public string Decoration;    // raw decoration of the models section ("" = undecorated)
        public string HardwareId;    // upper case
        public int IdIndex;          // 0 = the line's hardware ID, 1+ = a compatible ID listed on the same line
        public string Description;
        public string Class;
        public string ClassGuid;
        public string Provider;
        public DateTime Date;        // DateTime.MinValue when the INF has no usable DriverVer date
        public string Version;
        public bool Signed;          // the INF names a catalog file and that file is in the same folder

        /// <summary>Set for a driver from the online lookup: where it comes from. Null for a driver in a pack.</summary>
        public Online.OnlinePackage Online;

        private Decoration parsed;
        public Decoration ParsedDecoration
        {
            get { return parsed ?? (parsed = Inf.Decoration.Parse(Decoration)); }
        }

        public bool ForWin10Plus { get { return ParsedDecoration.ForWin10Plus; } }

        /// <summary>Pack folders named FORCED hold drivers SDI installs over a matching one; we only note it.</summary>
        public bool InForcedFolder
        {
            get { return InfPath.IndexOf("\\FORCED\\", StringComparison.OrdinalIgnoreCase) >= 0; }
        }

        public string Key { get { return Pack + "|" + InfPath; } }
        public string GroupKey { get { return Pack + "|" + InfPath + "|" + Group; } }

        public string DateText
        {
            get { return Date == DateTime.MinValue ? "" : Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
        }
    }

    /// <summary>Turns one parsed INF into index rows.</summary>
    public static class InfReader
    {
        /// <param name="infPath">Path of the INF inside the pack.</param>
        /// <param name="fileExists">Tells whether a file name exists in the INF's own folder (for the catalog check).</param>
        public static List<DriverEntry> Read(string pack, string infPath, InfFile inf, Func<string, bool> fileExists)
        {
            var result = new List<DriverEntry>();
            string cls = inf.Expand(inf.GetValue("Version", "Class")) ?? "";
            string guid = inf.Expand(inf.GetValue("Version", "ClassGuid")) ?? "";
            string provider = InfFile.Unquote(inf.Expand(inf.GetValue("Version", "Provider"))) ?? "";
            DateTime date;
            string version;
            ParseDriverVer(inf.Expand(inf.GetValue("Version", "DriverVer")), out date, out version);
            bool signed = HasCatalog(inf, fileExists);

            var mfg = inf.Section("Manufacturer");
            if (mfg == null) return result;
            int group = 0;
            foreach (var line in mfg)
            {
                group++;
                if (line.Values.Count == 0) continue;
                string baseName = inf.Expand(line.Values[0]);
                if (string.IsNullOrEmpty(baseName)) continue;

                var decorations = new List<string>();
                for (int i = 1; i < line.Values.Count; i++)
                    if (!string.IsNullOrWhiteSpace(line.Values[i])) decorations.Add(inf.Expand(line.Values[i]).Trim());
                if (decorations.Count == 0) decorations.Add("");

                foreach (var deco in decorations)
                {
                    var d = Decoration.Parse(deco);
                    // The index is for 64-bit Windows: keep amd64, arm64 and architecture-neutral sections only.
                    if (d.None || !(d.Arch == "" || d.Arch == "amd64" || d.Arch == "arm64")) continue;
                    var models = inf.Section(deco.Length == 0 ? baseName : baseName + "." + deco);
                    if (models == null) continue;
                    foreach (var m in models)
                    {
                        if (m.Values.Count < 2) continue;
                        string desc = InfFile.Unquote(inf.Expand(m.Key ?? "")) ?? "";
                        for (int i = 1; i < m.Values.Count; i++)
                        {
                            string id = (InfFile.Unquote(inf.Expand(m.Values[i])) ?? "").Trim().ToUpperInvariant();
                            if (id.Length == 0) continue;
                            result.Add(new DriverEntry
                            {
                                Pack = pack, InfPath = infPath, Group = group, Decoration = deco,
                                HardwareId = id, IdIndex = i - 1, Description = desc, Class = cls,
                                ClassGuid = guid, Provider = provider, Date = date, Version = version, Signed = signed,
                            });
                        }
                    }
                }
            }
            return result;
        }

        private static bool HasCatalog(InfFile inf, Func<string, bool> fileExists)
        {
            var ver = inf.Section("Version");
            if (ver == null) return false;
            foreach (var l in ver)
            {
                if (l.Key == null || !l.Key.StartsWith("CatalogFile", StringComparison.OrdinalIgnoreCase)) continue;
                string name = InfFile.Unquote(inf.Expand(l.Value));
                if (!string.IsNullOrEmpty(name) && fileExists(name)) return true;
            }
            return false;
        }

        public static void ParseDriverVer(string value, out DateTime date, out string version)
        {
            date = DateTime.MinValue;
            version = "";
            if (string.IsNullOrEmpty(value)) return;
            var parts = InfFile.SplitList(value);
            if (parts.Count > 0)
            {
                DateTime d;
                if (DateTime.TryParseExact(parts[0], new[] { "MM/dd/yyyy", "M/d/yyyy", "MM-dd-yyyy", "M-d-yyyy" },
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                    date = d;
            }
            if (parts.Count > 1) version = parts[1];
        }

        /// <summary>Compares dotted versions numerically; missing parts count as 0.</summary>
        public static int CompareVersions(string a, string b)
        {
            var pa = (a ?? "").Split('.');
            var pb = (b ?? "").Split('.');
            int n = Math.Max(pa.Length, pb.Length);
            for (int i = 0; i < n; i++)
            {
                long x = 0, y = 0;
                if (i < pa.Length) long.TryParse(pa[i].Trim(), out x);
                if (i < pb.Length) long.TryParse(pb[i].Trim(), out y);
                if (x != y) return x < y ? -1 : 1;
            }
            return 0;
        }

        public static string FolderOf(string path)
        {
            return Path.GetDirectoryName(path) ?? "";
        }
    }
}
