using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using System.Xml.Linq;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;

namespace W11DI.Online
{
    /// <summary>GeForce drivers from NVIDIA, through the lookup NVIDIA's own app uses. Ported from DDD (MIT).</summary>
    public static class NvidiaSource
    {
        public const string Name = "NVIDIA";
        private const string Lookup = "https://gfwsl.geforce.com/nvidia_web_services/controller.gfeclientcontent.NG.php/com.nvidia.services.GFEClientContent_NG.getDispDrvrByDevid/";

        public static List<DriverEntry> Find(IEnumerable<Device> devices, bool laptop, OsInfo os, Action<string> report, CancellationToken ct)
        {
            var result = new List<DriverEntry>();
            foreach (var card in devices)
            {
                var id = card.HardwareIds.Concat(card.CompatibleIds).Select(i => Regex.Match(i, @"^PCI\\VEN_10DE&DEV_([0-9A-F]{4})")).FirstOrDefault(m => m.Success);
                // Display class code: NVIDIA's sound and USB devices on the same card have other drivers.
                if (id == null || !card.HardwareIds.Concat(card.CompatibleIds).Any(i => i.Contains("&CC_03"))) continue;
                report("asking about " + card.Name);
                string ask = "{\"dIDa\":[\"" + id.Groups[1].Value + "_10DE\"],\"osC\":\"10.0\",\"osB\":\"" + os.Build
                             + "\",\"is6\":\"1\",\"lg\":\"1033\",\"iLp\":\"" + (laptop ? "1" : "0")
                             + "\",\"prvMd\":\"0\",\"gcV\":\"2.11.4.6\",\"gIsB\":\"0\",\"dch\":\"1\",\"upCRD\":\"0\",\"isCRD\":\"0\"}";
                var e = Parse(Web.GetString(Lookup + Uri.EscapeDataString(ask), ct), card.Current == null ? null : card.Current.Version);
                if (e == null) continue;
                e.HardwareId = id.Value;
                result.Add(e);
            }
            return result;
        }

        internal static DriverEntry Parse(string json, string installed)
        {
            XElement a;
            using (var r = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(json), XmlDictionaryReaderQuotas.Max))
                a = XElement.Load(r).Element("DriverAttributes");
            string version = a == null ? null : (string)a.Element("Version");
            if (string.IsNullOrEmpty(version)) return null;
            string url = (string)a.Element("DownloadURLAdmin");
            if (string.IsNullOrEmpty(url)) url = (string)a.Element("DownloadURL");
            string title = (string)a.Element("Name") + " " + version;
            DateTimeOffset released;
            DateTimeOffset.TryParse((string)a.Element("ReleaseDateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out released);
            return new DriverEntry
            {
                Pack = Name + " " + version, InfPath = title, Description = title, Class = "Display", Provider = Name,
                Date = released.Date, Version = WindowsVersion(version, installed), Signed = true,
                Online = new OnlinePackage
                {
                    Source = Name, Tier = OnlinePackage.ChipMaker, Title = title, Url = url, PageUrl = (string)a.Element("DetailsURL"),
                },
            };
        }

        /// <summary>
        /// NVIDIA's 621.24 is 32.0.16.2124 in Windows: the last five digits. The start is not in NVIDIA's answer, so it is
        /// taken from the installed driver; the downloaded file has the real number.
        /// </summary>
        internal static string WindowsVersion(string nvidia, string installed)
        {
            string digits = nvidia.Replace(".", "").PadLeft(5, '0');
            var start = Regex.Match(installed ?? "", @"^(\d+\.\d+\.\d*)\d\.\d+$");
            return (start.Success ? start.Groups[1].Value : "32.0.1") + digits.Substring(0, digits.Length - 4) + "." + digits.Substring(digits.Length - 4);
        }
    }
}
