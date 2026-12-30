using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Matching;

namespace W11DI.Online
{
    /// <summary>
    /// Windows Update, and the Microsoft Update Catalogue it takes its drivers from. The catalogue has no interface for
    /// programs, so its pages are read. Ported from DDD (MIT, see THIRD-PARTY-NOTICES.txt); reading the hardware IDs is added.
    /// </summary>
    public static class MicrosoftSource
    {
        public const string CatalogueName = "Microsoft catalogue";
        public const string UpdateName = "Windows Update";
        private const string Base = "https://www.catalog.update.microsoft.com/";
        private const RegexOptions Opt = RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        private static readonly CultureInfo Us = CultureInfo.GetCultureInfo("en-US");
        private static readonly string[] Buses = { "PCI\\", "USB\\", "HDAUDIO\\", "INTELAUDIO\\", "ACPI\\", "HID\\", "BTHENUM\\", "SD\\", "DISPLAY\\", "MONITOR\\" };

        public sealed class Row
        {
            public string Id, Title, Products, Classification, Version;
            public long Size;
        }

        public sealed class Details
        {
            public string Id, Title, Description, Provider, Class, Version, Architecture, SupportUrl;
            public DateTime Date;
            public List<string> HardwareIds = new List<string>();
        }

        // ---------- what Windows Update offers this PC ----------

        public static void WindowsUpdate(OsInfo os, Action<IEnumerable<DriverEntry>> add, Action<string> report, CancellationToken ct)
        {
            report("asking...");
            var offered = Offered();
            for (int i = 0; i < offered.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                report((i + 1) + " of " + offered.Count + " drivers");
                var d = ReadDetails(offered[i], ct);
                if (d != null && ArchitectureFits(d.Architecture, os)) add(Entries(d, 0, UpdateName, d.HardwareIds));
            }
        }

        private static List<string> Offered()
        {
            var ids = new List<string>();
            dynamic session = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.Session", true));
            session.ClientApplicationID = "W11DI";
            dynamic searcher = session.CreateUpdateSearcher();
            searcher.ServerSelection = 2; // Microsoft's own servers, also when a company server manages this PC
            dynamic updates = searcher.Search("IsInstalled=0 and Type='Driver'").Updates;
            for (int i = 0; i < (int)updates.Count; i++) ids.Add((string)updates.Item(i).Identity.UpdateID);
            return ids;
        }

        // ---------- the catalogue, by hardware ID ----------

        public static void Catalogue(IEnumerable<Device> devices, OsInfo os, Action<IEnumerable<DriverEntry>> add, Action<string> report, CancellationToken ct)
        {
            // Windows' own driver on a working device stays: its versions do not compare with the maker's.
            var groups = devices
                .Where(d => d.MissingDriver || (d.Current != null && !d.Current.IsMicrosoft))
                .Where(d => Query(d) != null)
                .GroupBy(d => Query(d) + "|" + (d.Current == null ? "" : d.Current.Version + "|" + CompanyKey(d.Current.Provider)))
                .OrderBy(g => g.Any(d => d.MissingDriver) ? 0 : Matcher.IsCore(g.First()) ? 2 : 1) // the most useful first: it can stop halfway
                .ToList();
            var details = new Dictionary<string, Details>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < groups.Count; i++)
            {
                report((i + 1) + " of " + groups.Count + " devices");
                var device = groups[i].First();
                var rows = ParseSearch(Search(Query(device), report, ct))
                    .Where(r => AppliesTo(r, os))
                    .Where(r => device.MissingDriver || InfReader.CompareVersions(r.Version, device.Current.Version) > 0)
                    .OrderByDescending(r => r.Version, Comparer<string>.Create(InfReader.CompareVersions))
                    .Take(8);
                foreach (var row in rows)
                {
                    Details d;
                    if (!details.TryGetValue(row.Id, out d)) details[row.Id] = d = ReadDetails(row.Id, ct);
                    if (d == null || d.Class.StartsWith("Extension", StringComparison.OrdinalIgnoreCase) || !ArchitectureFits(d.Architecture, os)) continue;
                    if (!device.MissingDriver && CompanyKey(d.Provider) != CompanyKey(device.Current.Provider)) continue;
                    var ids = groups[i].SelectMany(x => x.HardwareIds.Concat(x.CompatibleIds))
                                       .Intersect(d.HardwareIds, StringComparer.OrdinalIgnoreCase).ToList();
                    if (ids.Count == 0) continue; // the search also finds drivers for other makers' versions of the same chip
                    add(Entries(d, row.Size, CatalogueName, ids));
                    break;
                }
            }
        }

        private static IEnumerable<DriverEntry> Entries(Details d, long size, string source, IEnumerable<string> ids)
        {
            var package = new OnlinePackage
            {
                Source = source, Title = d.Title, UpdateId = d.Id, Size = size, Notes = d.Description,
                NotesUrl = d.SupportUrl, PageUrl = Base + "ScopedViewInline.aspx?updateid=" + d.Id,
            };
            return ids.Select(id => new DriverEntry
            {
                Pack = source + " " + d.Id, InfPath = d.Title, HardwareId = id.ToUpperInvariant(), Description = d.Title,
                Class = d.Class, Provider = d.Provider, Date = d.Date, Version = d.Version, Signed = true, Online = package,
            });
        }

        /// <summary>The maker-and-device part of the first ID that has one; it finds the longer IDs too. Null: not a device the catalogue knows.</summary>
        internal static string Query(Device d)
        {
            if (!Buses.Any(b => d.HardwareIds[0].StartsWith(b, StringComparison.OrdinalIgnoreCase))) return null;
            foreach (var id in d.HardwareIds.Concat(d.CompatibleIds))
            {
                var m = Regex.Match(id, @"^(PCI\\VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4}|USB\\VID_[0-9A-F]{4}&PID_[0-9A-F]{4}|HDAUDIO\\FUNC_[0-9A-F]{2}&VEN_[0-9A-F]{4}&DEV_[0-9A-F]{4})", Opt);
                if (m.Success) return m.Value;
            }
            return d.HardwareIds[0];
        }

        /// <summary>The first word of the company's name: "Realtek Semiconductor Corp." and "Realtek" are the same company.</summary>
        internal static string CompanyKey(string name)
        {
            string s = (name ?? "").Trim();
            if (s.StartsWith("Advanced Micro Devices", StringComparison.OrdinalIgnoreCase)) return "amd";
            int end = s.IndexOfAny(new[] { ' ', ',', '-', '(' });
            return (end > 0 ? s.Substring(0, end) : s).ToLowerInvariant();
        }

        internal static bool AppliesTo(Row r, OsInfo os)
        {
            if (r.Version.Length == 0 || !r.Classification.StartsWith("Drivers", StringComparison.OrdinalIgnoreCase)) return false;
            bool ten = Has(r.Products, "Windows 10");
            return os.Build >= 22000 ? Has(r.Products, "Windows 11") || (ten && Has(r.Products, "and later")) : ten;
        }

        private static bool ArchitectureFits(string architecture, OsInfo os)
        {
            return architecture.Length == 0 || Has(architecture, os.Arch) || (os.Arch == "amd64" && Has(architecture, "x64"));
        }

        private static bool Has(string text, string part) { return text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0; }

        // The catalogue answers about 20 searches in a row and then refuses for 2 to 2.5 minutes; asking again sooner does not
        // help (measured 27 December 2026).
        private static string Search(string query, Action<string> report, CancellationToken ct)
        {
            foreach (int wait in new[] { 150, 60, 60, 0 })
            {
                ct.WaitHandle.WaitOne(2000);
                ct.ThrowIfCancellationRequested();
                string html = Web.GetString(Base + "Search.aspx?q=" + Uri.EscapeDataString(query), ct);
                if (!html.Contains("catalogBody_searchThrottled")) return html;
                if (wait == 0) break;
                report("Microsoft asks W11DI to slow down; waiting " + wait + " seconds");
                ct.WaitHandle.WaitOne(wait * 1000);
            }
            throw new HttpRequestException("Microsoft limits the searches from this PC; try again in a few minutes");
        }

        internal static List<Row> ParseSearch(string html)
        {
            var rows = new List<Row>();
            foreach (Match tr in Regex.Matches(html, @"<tr id=""(?<id>[0-9a-f-]{36})_R\d+"">(?<body>.*?)</tr>", Opt))
            {
                var cells = new Dictionary<string, string>();
                foreach (Match td in Regex.Matches(tr.Groups["body"].Value, @"<td\b[^>]*\bid=""[0-9a-f-]{36}_C(?<c>\d+)_R\d+""[^>]*>(?<html>.*?)</td>", Opt))
                    cells[td.Groups["c"].Value] = td.Groups["html"].Value;
                Func<string, string> cell = c => cells.TryGetValue(c, out string v) ? Clean(v) : "";
                string title = cell("1"), version = cell("5");
                var size = Regex.Match(cells.TryGetValue("6", out string s) ? s : "", @"_originalSize"">(\d+)<", Opt);
                rows.Add(new Row
                {
                    Id = tr.Groups["id"].Value, Title = title, Products = cell("2"), Classification = cell("3"),
                    Version = IsVersion(version) ? version : VersionIn(title),
                    Size = size.Success ? long.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture) : 0,
                });
            }
            return rows;
        }

        private static Details ReadDetails(string id, CancellationToken ct)
        {
            return ParseDetails(id, Web.GetString(Base + "ScopedViewInline.aspx?updateid=" + id, ct));
        }

        internal static Details ParseDetails(string id, string html)
        {
            var d = new Details
            {
                Id = id, Title = Span(html, "titleText"), Description = Span(html, "desc"), Provider = Span(html, "driverProvider"),
                Class = Span(html, "driverClass"), Version = Span(html, "version"),
                Architecture = Clean(Regex.Match(html, @"<div id=""archDiv""[^>]*>(.*?)</div>", Opt).Groups[1].Value).Replace("Architecture:", "").Trim(),
                SupportUrl = NotesLink(Regex.Match(html, @"id=""moreInfoDiv"".*?href=""([^""]+)""", Opt).Groups[1].Value)
                             ?? NotesLink(Regex.Match(html, @"id=""supp?ortUrlDiv"".*?href=""([^""]+)""", Opt).Groups[1].Value), // the page spells it "suport"
            };
            if (!IsVersion(d.Version)) d.Version = VersionIn(d.Title);
            if (d.Title.Length == 0 || d.Version.Length == 0) return null;
            DateTime.TryParse(Span(html, "versionDate"), Us, DateTimeStyles.None, out d.Date);
            int at = html.IndexOf("id=\"driverhwIDs\"", StringComparison.OrdinalIgnoreCase);
            if (at >= 0)
                foreach (Match m in Regex.Matches(html.Substring(at), @"<div style=[^>]*>\s*([^<]+\\[^<]+?)\s*</div>", Opt))
                    d.HardwareIds.Add(WebUtility.HtmlDecode(m.Groups[1].Value).ToUpperInvariant());
            return d;
        }

        /// <summary>Most makers give Microsoft's page about sending in drivers as "more information". That says nothing about this driver.</summary>
        private static string NotesLink(string url)
        {
            url = WebUtility.HtmlDecode(url).Trim();
            return url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !Has(url, "microsoft.com") ? url : null;
        }

        /// <summary>Asks the catalogue for the file's address and its SHA-256, just before it is fetched.</summary>
        internal static void Resolve(OnlinePackage p, CancellationToken ct)
        {
            string ask = "[{\"size\":0,\"languages\":\"\",\"uidInfo\":\"" + p.UpdateId + "\",\"updateID\":\"" + p.UpdateId + "\"}]";
            ParseDownload(p, Web.PostForm(Base + "DownloadDialog.aspx", "updateIDs", ask, ct));
        }

        internal static void ParseDownload(OnlinePackage p, string html)
        {
            var file = Regex.Match(html, @"files\[(\d+)\]\.url\s*=\s*'(https?://[^']+\.cab)'", Opt);
            if (!file.Success) throw new InvalidOperationException("Microsoft gives no driver file for this update");
            var sha = Regex.Match(html, @"files\[" + file.Groups[1].Value + @"\]\.sha256\s*=\s*'([^']+)'", Opt);
            p.Url = file.Groups[2].Value;
            p.Sha256 = sha.Success ? BitConverter.ToString(Convert.FromBase64String(sha.Groups[1].Value)).Replace("-", "") : null;
        }

        private static string Span(string html, string id)
        {
            string v = Clean(Regex.Match(html, "id=\"ScopedViewHandler_" + id + "\"[^>]*>(.*?)</span>", Opt).Groups[1].Value);
            return v == "n/a" ? "" : v;
        }

        private static string Clean(string html)
        {
            return Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(html, "<[^>]*>", " ")), @"\s+", " ").Trim();
        }

        internal static bool IsVersion(string s) { return Regex.IsMatch(s ?? "", @"^\d+(\.\d+){1,5}$"); }

        private static string VersionIn(string title)
        {
            var m = Regex.Matches(title, @"(?<![\d.])\d+(\.\d+){2,3}(?![\d.])");
            return m.Count == 0 ? "" : m[m.Count - 1].Value;
        }
    }
}
