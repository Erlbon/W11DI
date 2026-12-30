using System;
using System.Management;
using System.Text.RegularExpressions;
using W11DI.Index;

namespace W11DI.Online
{
    /// <summary>The PC itself: what a maker's list is looked up by.</summary>
    public sealed class Machine
    {
        public string Maker = "";      // Dell, HP, Lenovo, or "" when W11DI knows no list for the maker
        public string Model = "";
        public string Sku = "";
        public string Board = "";
        public string BiosVersion = "";
        public bool Laptop;

        public static Machine Read()
        {
            var m = new Machine();
            using (var o = First("SELECT Manufacturer, Model, SystemSKUNumber, PCSystemType FROM Win32_ComputerSystem"))
            {
                m.Maker = MakerOf(Text(o, "Manufacturer"));
                m.Model = Text(o, "Model");
                m.Sku = Text(o, "SystemSKUNumber");
                m.Laptop = Text(o, "PCSystemType") == "2";
            }
            using (var o = First("SELECT Product FROM Win32_BaseBoard")) m.Board = Text(o, "Product");
            using (var o = First("SELECT SMBIOSBIOSVersion FROM Win32_BIOS")) m.BiosVersion = Text(o, "SMBIOSBIOSVersion");
            return m;
        }

        internal static string MakerOf(string manufacturer)
        {
            string s = (manufacturer ?? "").Trim();
            if (s.StartsWith("Dell", StringComparison.OrdinalIgnoreCase) || s.StartsWith("Alienware", StringComparison.OrdinalIgnoreCase)) return "Dell";
            if (s.StartsWith("Lenovo", StringComparison.OrdinalIgnoreCase)) return "Lenovo";
            if (s.StartsWith("Hewlett-Packard", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(s, @"^HP\b", RegexOptions.IgnoreCase)) return "HP";
            return "";
        }

        /// <summary>
        /// True only when both names have the same form and the new one has a higher number: 1.10 and 1.12, or QVCN48WW and
        /// QVCN50WW. The dates do not count: a maker's release date is months after the BIOS's own date for the same version.
        /// </summary>
        internal static bool BiosIsNewer(string installed, string available)
        {
            string a = (installed ?? "").Trim().ToUpperInvariant(), b = (available ?? "").Trim().ToUpperInvariant();
            if (Regex.IsMatch(a, @"^[\d.]+$") && Regex.IsMatch(b, @"^[\d.]+$")) return InfReader.CompareVersions(b, a) > 0;
            var na = Regex.Matches(a, @"\d+");
            var nb = Regex.Matches(b, @"\d+");
            if (na.Count == 0 || Regex.Replace(a, @"\d+", "#") != Regex.Replace(b, @"\d+", "#")) return false;
            for (int i = 0; i < na.Count; i++)
            {
                int c = InfReader.CompareVersions(nb[i].Value, na[i].Value);
                if (c != 0) return c > 0;
            }
            return false;
        }

        private static ManagementBaseObject First(string query)
        {
            using (var s = new ManagementObjectSearcher(query))
                foreach (var o in s.Get()) return o;
            return null;
        }

        private static string Text(ManagementBaseObject o, string name)
        {
            object v = o == null ? null : o[name];
            return v == null ? "" : v.ToString().Trim();
        }
    }
}
