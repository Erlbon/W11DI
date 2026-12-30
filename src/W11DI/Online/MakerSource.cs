using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using W11DI.Index;
using W11DI.Inf;

namespace W11DI.Online
{
    /// <summary>
    /// The lists that Dell, HP and Lenovo publish for each model: the ones their own update programs read. Ported from DDD (MIT,
    /// see THIRD-PARTY-NOTICES.txt).
    /// </summary>
    public sealed class MakerSource
    {
        private readonly Machine pc;
        private readonly OsInfo os;
        private readonly SevenZip sevenZip;
        private readonly Action<string> report;
        private readonly CancellationToken ct;

        public readonly List<DriverEntry> Entries = new List<DriverEntry>();
        public NewerBios Bios;

        public MakerSource(Machine pc, OsInfo os, SevenZip sevenZip, Action<string> report, CancellationToken ct)
        {
            this.pc = pc; this.os = os; this.sevenZip = sevenZip; this.report = report; this.ct = ct;
        }

        public void Find()
        {
            report("reading the list for this model...");
            bool listed = pc.Maker == "Lenovo" ? Lenovo() : pc.Maker == "Dell" ? Dell() : Hp();
            if (!listed) throw new InvalidOperationException(pc.Maker + " has no list for this model");
        }

        private void Add(string name, string url, string sha256, long size, string notes, string notesUrl, string pageUrl, bool inno,
                         IEnumerable<Tuple<string, string, DateTime>> idVersionDate)
        {
            var package = new OnlinePackage
            {
                Source = pc.Maker, Tier = OnlinePackage.PcMaker, Title = name, Url = url, Sha256 = sha256, Size = size,
                Notes = notes, NotesUrl = notesUrl, PageUrl = pageUrl, InnoExtract = inno,
            };
            foreach (var x in idVersionDate)
            {
                // Without a driver version there is nothing to compare with the installed one ("A05", "v59").
                if (!MicrosoftSource.IsVersion(x.Item2)) continue;
                Entries.Add(new DriverEntry
                {
                    Pack = pc.Maker + " " + Path.GetFileNameWithoutExtension(url), InfPath = name, HardwareId = x.Item1.Trim().ToUpperInvariant(),
                    Description = name, Class = "", Provider = pc.Maker, Date = x.Item3, Version = x.Item2, Signed = true, Online = package,
                });
            }
        }

        private void SetBios(string installed, string available, string notesUrl, string pageUrl)
        {
            if (Machine.BiosIsNewer(Bios == null ? installed : Bios.Available, available))
                Bios = new NewerBios { Maker = pc.Maker, Installed = installed, Available = available, NotesUrl = notesUrl, PageUrl = pageUrl };
        }

        // ---------- Lenovo ----------

        private bool Lenovo()
        {
            if (pc.Model.Length < 4) return false;
            byte[] list = null;
            foreach (var win in os.Build >= 22000 ? new[] { "Win11", "Win10" } : new[] { "Win10" })
                if (list == null) list = Web.GetBytesOrNull("https://download.lenovo.com/catalog/" + pc.Model.Substring(0, 4).ToUpperInvariant() + "_" + win + ".xml", ct);
            if (list == null) return false;
            var addresses = Xml(list).Descendants("package").Select(p => ((string)p.Element("location") ?? "").Trim())
                                     .Where(l => l.StartsWith("https://", StringComparison.OrdinalIgnoreCase)).ToList();
            ForEach(addresses, "packages", a => Web.GetBytes(a, ct), (a, bytes) => LenovoPackage(Xml(bytes).Root, a));
            return true;
        }

        internal void LenovoPackage(XElement p, string address)
        {
            string folder = address.Substring(0, address.LastIndexOf('/') + 1);
            string page = "https://pcsupport.lenovo.com/search?query=" + Uri.EscapeDataString(pc.Model);
            var files = p.Element("Files");
            var installer = files == null || files.Element("Installer") == null ? null : files.Element("Installer").Element("File");
            var readme = files == null || files.Element("Readme") == null ? null : files.Element("Readme").Element("File");
            string notesUrl = readme == null ? null : folder + ((string)readme.Element("Name")).Trim();
            string version = ((string)p.Attribute("version") ?? "").Trim();
            if (installer == null) return;

            var levels = p.Descendants("_Bios").Elements("Level").Select(l => l.Value.Trim()).ToList();
            if (((string)p.Element("PackageType")?.Attribute("type")) == "3")
            {
                // "N32ET96W (1.72 )" and version 1.72, or QVCN50WW and version QVCN50WW. The first four letters are the BIOS family.
                var number = Regex.Match(pc.BiosVersion, @"\(\s*([\d.]+)\s*\)");
                if (levels.Any(l => l.Length >= 4 && pc.BiosVersion.StartsWith(l.Substring(0, 4), StringComparison.OrdinalIgnoreCase)))
                    SetBios(number.Success ? number.Groups[1].Value : pc.BiosVersion, version, notesUrl, page);
                return;
            }

            // Lenovo has one package for each Windows build; "26200" means that build or a later one.
            var builds = p.Descendants("_WindowsBuildVersion").Elements("Version").Select(v => Regex.Match(v.Value, @"\d+").Value)
                          .Where(v => v.Length > 0).Select(v => int.Parse(v, CultureInfo.InvariantCulture)).ToList();
            if (builds.Count > 0 && builds.Min() > os.Build) return;

            var ids = new Dictionary<string, Tuple<string, string, DateTime>>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in p.Descendants("_Driver"))
                foreach (var id in d.Elements("HardwareID").Select(h => h.Value.Trim()))
                    if (!ids.ContainsKey(id))
                        ids[id] = Tuple.Create(id, ((string)d.Element("Version") ?? "").Trim().TrimEnd('^'), Date((string)d.Element("Date")));
            foreach (var id in p.Descendants("_PnPID").Select(h => h.Value.Trim()))
                if (!ids.ContainsKey(id)) ids[id] = Tuple.Create(id, version, DateTime.MinValue);

            string extract = (string)p.Element("ExtractCommand") ?? "";
            bool inno = Regex.IsMatch(extract, @"^\S+\.exe /VERYSILENT /DIR=""?%PACKAGEPATH%""? /EXTRACT=""?YES""?$", RegexOptions.IgnoreCase);
            Add(((string)p.Element("Title")?.Element("Desc") ?? "Lenovo driver").Trim(), folder + ((string)installer.Element("Name")).Trim(),
                Sha256((string)installer.Element("CRC")), Long((string)installer.Element("Size")), null, notesUrl, page, inno, ids.Values);
        }

        // ---------- Dell ----------

        private bool Dell()
        {
            const string site = "https://downloads.dell.com/";
            string sku = pc.Sku.ToUpperInvariant();
            var index = Xml(FromCab(Web.GetBytes(site + "catalog/CatalogIndexPC.cab", ct)));
            string path = Named(index.Root, "GroupManifest").Where(g => ForModel(g, sku)).SelectMany(g => Named(g, "ManifestInformation"))
                                                            .Select(m => (string)m.Attribute("path")).FirstOrDefault(p => !string.IsNullOrEmpty(p));
            if (path == null) return false;
            DellList(Xml(FromCab(Web.GetBytes(site + path.TrimStart('/'), ct))), sku, site);
            return true;
        }

        internal void DellList(XDocument list, string sku, string site)
        {
            foreach (var c in Named(list.Root, "SoftwareComponent").Where(c => ForModel(c, sku)))
            {
                string type = (string)Named(c, "ComponentType").FirstOrDefault()?.Attribute("value");
                string version = (string)c.Attribute("vendorVersion") ?? (string)c.Attribute("dellVersion") ?? "";
                string page = (string)Named(c, "ImportantInfo").FirstOrDefault()?.Attribute("URL");
                if (type == "BIOS") SetBios(pc.BiosVersion, version, null, page);
                if (type != "DRVR" || !DellForWindows(c)) continue;
                DateTime date;
                DateTime.TryParse((string)c.Attribute("releaseDate"), CultureInfo.GetCultureInfo("en-US"), DateTimeStyles.None, out date);
                var ids = Named(c, "PCIInfo").Select(PciId).Concat(Named(c, "PnPInfo").SelectMany(p => p.Attributes()).Select(a => a.Value.Trim()).Where(v => v.Contains("\\")));
                string sha = Named(c, "Hash").Where(h => (string)h.Attribute("algorithm") == "SHA256").Select(h => h.Value).FirstOrDefault();
                Add(Display(c, "Name"), site + ((string)c.Attribute("path") ?? "").TrimStart('/'), Sha256(sha), Long((string)c.Attribute("size")),
                    Display(c, "Description"), null, page, false, ids.Where(i => i != null).Select(i => Tuple.Create(i, version, date)));
            }
        }

        // One list has the drivers for all Windows versions of the model, down to Windows 7. A Windows 10 driver is fine on 11.
        private bool DellForWindows(XElement c)
        {
            string arch = os.Arch == "amd64" ? "x64" : os.Arch;
            return Named(c, "OperatingSystem").Where(o => string.Equals((string)o.Attribute("osArch"), arch, StringComparison.OrdinalIgnoreCase))
                                              .Any(o => o.Value.Contains("Windows 10") || (os.Build >= 22000 && o.Value.Contains("Windows 11")));
        }

        private static string PciId(XElement p)
        {
            Func<string, string> a = n => (string)p.Attribute(n) ?? "";
            if (a("vendorID").Length != 4 || a("deviceID").Length != 4) return null;
            string id = "PCI\\VEN_" + a("vendorID") + "&DEV_" + a("deviceID");
            return a("subVendorID").Length == 4 && a("subDeviceID").Length == 4 ? id + "&SUBSYS_" + a("subDeviceID") + a("subVendorID") : id;
        }

        private static bool ForModel(XElement e, string sku)
        {
            return Named(e, "Model").Any(m => string.Equals((string)m.Attribute("systemID"), sku, StringComparison.OrdinalIgnoreCase));
        }

        private static string Display(XElement c, string name)
        {
            return (Named(c, name).Elements().Where(e => e.Name.LocalName == "Display").Select(e => e.Value).FirstOrDefault() ?? "").Trim();
        }

        // ---------- HP ----------

        private bool Hp()
        {
            string board = pc.Board.ToLowerInvariant();
            byte[] list = null;
            foreach (var win in HpWindows(os.Build))
                if (list == null) list = Web.GetBytesOrNull("https://hpia.hpcloud.hp.com/ref/" + board + "/" + board + "_64_" + win + ".cab", ct);
            if (list == null) return false;
            var updates = Xml(FromCab(list)).Descendants("UpdateInfo").ToList();
            HpBios(updates);
            var drivers = updates.Where(u => ((string)u.Element("Category") ?? "").StartsWith("Driver", StringComparison.OrdinalIgnoreCase)
                                             && !string.IsNullOrWhiteSpace((string)u.Element("CvaUrl"))).ToList();
            ForEach(drivers, "packages", u => Web.GetBytes(Https((string)u.Element("CvaUrl")), ct), (u, cva) => HpPackage(u, InfFile.Parse(InfFile.Decode(cva))));
            return true;
        }

        /// <summary>HP names its lists after the Windows release. The newest one that this PC can use, then the older ones.</summary>
        internal static IEnumerable<string> HpWindows(int build)
        {
            if (build < 22000) return new[] { "10.0.22h2", "10.0.21h2" };
            return new[] { Tuple.Create(26200, "11.0.25h2"), Tuple.Create(26100, "11.0.24h2"), Tuple.Create(22631, "11.0.23h2"), Tuple.Create(22621, "11.0.22h2"), Tuple.Create(22000, "11.0.21h2") }
                .Where(r => build >= r.Item1).Select(r => r.Item2);
        }

        internal void HpBios(IEnumerable<XElement> updates)
        {
            var installed = Regex.Match(pc.BiosVersion, @"^\s*(\w+)\s+Ver\.?\s*([\d.]+)", RegexOptions.IgnoreCase); // "P62 Ver. 02.89"
            if (!installed.Success) return;
            foreach (var u in updates.Where(u => (string)u.Element("Category") == "BIOS"
                                                 && u.Descendants("BiosFamily").Any(f => f.Value.Trim().Equals(installed.Groups[1].Value, StringComparison.OrdinalIgnoreCase))))
                SetBios(installed.Groups[2].Value, ((string)u.Element("Version") ?? "").Trim(), Https((string)u.Element("ReleaseNotesUrl")), "https://support.hp.com/drivers");
        }

        internal void HpPackage(XElement u, InfFile cva)
        {
            var devices = cva.Section("Devices");
            string version = ((string)u.Element("Version") ?? "").Trim();
            if (devices == null || string.IsNullOrWhiteSpace((string)u.Element("Url"))) return;
            Add(((string)u.Element("Name") ?? "HP driver").Trim(), Https((string)u.Element("Url")), Sha256((string)u.Element("SHA256")),
                Long((string)u.Element("Size")), ((string)u.Element("Description") ?? "").Trim(), Https((string)u.Element("ReleaseNotesUrl")),
                "https://support.hp.com/drivers", false,
                devices.Select(l => (l.Key ?? l.Value ?? "").Trim()).Where(i => i.Contains("\\"))
                       .Select(i => Tuple.Create(i, version, Date((string)u.Element("DateReleased")))));
        }

        private static string Https(string url)
        {
            return string.IsNullOrWhiteSpace(url) ? null : url.Contains("://") ? url.Trim() : "https://" + url.Trim();
        }

        // ---------- shared ----------

        /// <summary>Fetches one small file for each item, six at a time, and handles them in order on this thread.</summary>
        private void ForEach<T>(IList<T> items, string what, Func<T, byte[]> fetch, Action<T, byte[]> handle)
        {
            var results = new byte[items.Count][];
            int done = 0;
            try
            {
                Parallel.For(0, items.Count, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, i =>
                {
                    results[i] = fetch(items[i]);
                    report(Interlocked.Increment(ref done) + " of " + items.Count + " " + what);
                });
            }
            catch (AggregateException ex)
            {
                throw ex.Flatten().InnerExceptions[0];
            }
            for (int i = 0; i < items.Count; i++) handle(items[i], results[i]);
        }

        private byte[] FromCab(byte[] cab)
        {
            string dir = Path.Combine(Path.GetTempPath(), "W11DI", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string file = Path.Combine(dir, "list.cab");
                File.WriteAllBytes(file, cab);
                sevenZip.ExtractAll(file, Path.Combine(dir, "out"));
                return File.ReadAllBytes(Directory.GetFiles(Path.Combine(dir, "out"), "*.xml", SearchOption.AllDirectories)[0]);
            }
            finally
            {
                PackIndexer.DeleteTree(dir);
            }
        }

        private static XDocument Xml(byte[] bytes)
        {
            using (var s = new MemoryStream(bytes)) return XDocument.Load(s);
        }

        private static IEnumerable<XElement> Named(XElement e, string localName)
        {
            return e.Descendants().Where(x => x.Name.LocalName == localName);
        }

        private static string Sha256(string s)
        {
            s = (s ?? "").Trim();
            return Regex.IsMatch(s, "^[0-9A-Fa-f]{64}$") ? s.ToUpperInvariant() : null;
        }

        private static long Long(string s)
        {
            long v;
            return long.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out v) ? v : 0;
        }

        private static DateTime Date(string s)
        {
            DateTime d;
            return DateTime.TryParseExact(s, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d) ? d : DateTime.MinValue;
        }
    }
}
