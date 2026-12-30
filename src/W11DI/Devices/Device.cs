using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Management;
using W11DI.Index;
using W11DI.Inf;

namespace W11DI.Devices
{
    public sealed class CurrentDriver
    {
        public string InfName;    // oemNN.inf or an inbox INF name
        public string Provider;
        public string Version;
        public DateTime Date;     // DateTime.MinValue when unknown
        public string Class;

        public bool IsMicrosoft
        {
            get { return Provider != null && Provider.IndexOf("Microsoft", StringComparison.OrdinalIgnoreCase) >= 0; }
        }
    }

    public sealed class Device
    {
        public string Id;
        public string Name;
        public string Class;
        public string[] HardwareIds = new string[0];
        public string[] CompatibleIds = new string[0];
        public int ErrorCode;          // Device Manager problem code; 28 = drivers not installed
        public CurrentDriver Current;  // null when Windows reports no driver

        /// <summary>No working driver: problem code 28 (not installed) or 1 (not configured).</summary>
        public bool MissingDriver { get { return ErrorCode == 28 || ErrorCode == 1; } }
    }

    /// <summary>Reads the present devices and their drivers through WMI.</summary>
    public static class DeviceScanner
    {
        public static List<Device> Scan()
        {
            var drivers = new Dictionary<string, CurrentDriver>(StringComparer.OrdinalIgnoreCase);
            var infDates = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            using (var s = new ManagementObjectSearcher(
                "SELECT DeviceID, DriverVersion, DriverDate, InfName, DriverProviderName, DeviceClass FROM Win32_PnPSignedDriver"))
            {
                foreach (ManagementObject o in s.Get())
                {
                    string id = o["DeviceID"] as string;
                    if (string.IsNullOrEmpty(id) || o["InfName"] == null) continue;
                    var cd = new CurrentDriver
                    {
                        InfName = o["InfName"] as string,
                        Provider = o["DriverProviderName"] as string,
                        Version = o["DriverVersion"] as string,
                        Date = ParseCimDate(o["DriverDate"] as string),
                        Class = o["DeviceClass"] as string,
                    };
                    // WMI's DriverDate has been seen with day and month swapped (INF 06/04/2025 reported as 6 April).
                    // The installed INF's own DriverVer is the reliable source.
                    DateTime infDate;
                    if (TryInstalledInfDate(cd.InfName, infDates, out infDate)) cd.Date = infDate;
                    drivers[id] = cd;
                }
            }

            var list = new List<Device>();
            using (var s = new ManagementObjectSearcher(
                "SELECT DeviceID, Name, HardwareID, CompatibleID, ConfigManagerErrorCode, PNPClass, Present FROM Win32_PnPEntity"))
            {
                foreach (ManagementObject o in s.Get())
                {
                    string id = o["DeviceID"] as string;
                    if (string.IsNullOrEmpty(id)) continue;
                    if (o["Present"] is bool && !(bool)o["Present"]) continue;
                    if (IsSoftwareDevice(id)) continue;
                    var hw = o["HardwareID"] as string[];
                    if (hw == null || hw.Length == 0) continue;
                    var d = new Device
                    {
                        Id = id,
                        Name = o["Name"] as string ?? id,
                        Class = o["PNPClass"] as string ?? "",
                        HardwareIds = Upper(hw),
                        CompatibleIds = Upper(o["CompatibleID"] as string[]),
                        ErrorCode = o["ConfigManagerErrorCode"] == null ? 0 : Convert.ToInt32(o["ConfigManagerErrorCode"]),
                    };
                    CurrentDriver cd;
                    if (drivers.TryGetValue(id, out cd)) d.Current = cd;
                    // WMI can lag behind an install: the device tree says which driver the device really runs now.
                    string liveInf = DevProps.Driver(id, DevProps.DriverInfPath);
                    if (liveInf != null && (d.Current == null || !string.Equals(liveInf, d.Current.InfName, StringComparison.OrdinalIgnoreCase)))
                    {
                        var live = new CurrentDriver
                        {
                            InfName = liveInf,
                            Provider = DevProps.Driver(id, DevProps.DriverProvider),
                            Version = DevProps.Driver(id, DevProps.DriverVersion),
                            Class = d.Current != null ? d.Current.Class : null,
                        };
                        DateTime liveDate;
                        if (TryInstalledInfDate(liveInf, infDates, out liveDate)) live.Date = liveDate;
                        d.Current = live;
                    }
                    if (string.IsNullOrEmpty(d.Class) && d.Current != null) d.Class = d.Current.Class ?? "";
                    list.Add(d);
                }
            }
            list.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            return list;
        }

        private static bool TryInstalledInfDate(string infName, Dictionary<string, DateTime> cache, out DateTime date)
        {
            date = DateTime.MinValue;
            if (string.IsNullOrEmpty(infName) || infName.IndexOfAny(new[] { '\\', '/', ':' }) >= 0) return false;
            if (!cache.TryGetValue(infName, out date))
            {
                date = DateTime.MinValue;
                try
                {
                    string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", infName);
                    if (File.Exists(path))
                    {
                        var inf = InfFile.Load(path);
                        string ver;
                        InfReader.ParseDriverVer(inf.Expand(inf.GetValue("Version", "DriverVer")), out date, out ver);
                    }
                }
                catch (Exception) { date = DateTime.MinValue; }
                cache[infName] = date;
            }
            return date != DateTime.MinValue;
        }

        private static bool IsSoftwareDevice(string id)
        {
            return id.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("HTREE\\", StringComparison.OrdinalIgnoreCase);
        }

        private static string[] Upper(string[] ids)
        {
            if (ids == null) return new string[0];
            var r = new string[ids.Length];
            for (int i = 0; i < ids.Length; i++) r[i] = (ids[i] ?? "").Trim().ToUpperInvariant();
            return r;
        }

        /// <summary>WMI dates look like 20230512000000.******+***.</summary>
        public static DateTime ParseCimDate(string s)
        {
            DateTime d;
            if (!string.IsNullOrEmpty(s) && s.Length >= 8 &&
                DateTime.TryParseExact(s.Substring(0, 8), "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out d))
                return d;
            return DateTime.MinValue;
        }
    }
}
