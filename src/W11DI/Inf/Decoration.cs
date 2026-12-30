using System;
using Microsoft.Win32;

namespace W11DI.Inf
{
    /// <summary>The Windows the tool is matching for.</summary>
    public sealed class OsInfo
    {
        public string Arch = "amd64";
        public int Major = 10;
        public int Minor = 0;
        public int Build = 22000;
        public int ProductType = 1; // 1 workstation, 2 domain controller, 3 server

        public static OsInfo Current()
        {
            var os = new OsInfo();
            string pa = Environment.GetEnvironmentVariable("PROCESSOR_ARCHITEW6432")
                        ?? Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE") ?? "";
            if (pa.Equals("ARM64", StringComparison.OrdinalIgnoreCase)) os.Arch = "arm64";
            else if (Environment.Is64BitOperatingSystem) os.Arch = "amd64";
            else os.Arch = "x86";
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
            {
                if (k != null)
                {
                    object maj = k.GetValue("CurrentMajorVersionNumber"), min = k.GetValue("CurrentMinorVersionNumber");
                    if (maj is int) os.Major = (int)maj;
                    if (min is int) os.Minor = (int)min;
                    int b;
                    if (int.TryParse(k.GetValue("CurrentBuildNumber") as string, out b)) os.Build = b;
                }
            }
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ProductOptions"))
            {
                string pt = k == null ? null : k.GetValue("ProductType") as string;
                if ("ServerNT".Equals(pt, StringComparison.OrdinalIgnoreCase)) os.ProductType = 3;
                else if ("LanmanNT".Equals(pt, StringComparison.OrdinalIgnoreCase)) os.ProductType = 2;
            }
            return os;
        }

        public override string ToString()
        {
            return "Windows " + Major + "." + Minor + " build " + Build + " " + Arch;
        }
    }

    /// <summary>
    /// A [Manufacturer] target decoration: NT[arch][.major[.minor[.productType[.suiteMask[.build]]]]].
    /// An empty decoration (an undecorated models section) only applies to 32-bit x86 Windows.
    /// </summary>
    public sealed class Decoration
    {
        public string Raw = "";
        public bool None;          // no decoration at all
        public string Arch = "";   // "" = any architecture
        public int Major = -1, Minor = -1, ProductType = -1, Build = -1;

        public static Decoration Parse(string s)
        {
            var d = new Decoration { Raw = s ?? "" };
            if (string.IsNullOrWhiteSpace(s)) { d.None = true; return d; }
            var parts = s.Trim().Split('.');
            string head = parts[0];
            if (!head.StartsWith("NT", StringComparison.OrdinalIgnoreCase))
            {
                d.Arch = "?" + head; // not a decoration we understand: never applies
                return d;
            }
            d.Arch = head.Substring(2).ToLowerInvariant();
            d.Major = Num(parts, 1);
            d.Minor = Num(parts, 2);
            d.ProductType = Num(parts, 3);
            d.Build = Num(parts, 5);
            return d;
        }

        private static int Num(string[] parts, int i)
        {
            int v;
            if (i < parts.Length && int.TryParse(parts[i].Trim(), out v)) return v;
            return -1;
        }

        public bool AppliesTo(OsInfo os)
        {
            if (None) return os.Arch == "x86";
            if (Arch.Length > 0 && Arch != os.Arch) return false;
            if (Major >= 0)
            {
                if (Major > os.Major) return false;
                if (Major == os.Major && Minor > os.Minor) return false;
            }
            if (ProductType > 0 && ProductType != os.ProductType) return false;
            if (Build > 0 && Build > os.Build) return false;
            return true;
        }

        /// <summary>The INF states it targets Windows 10 or later (NTamd64.10.0 and up).</summary>
        public bool ForWin10Plus { get { return Major >= 10; } }

        /// <summary>Higher is more specific; Windows uses the most specific decoration that applies.</summary>
        public long Specificity
        {
            get
            {
                if (None) return -1;
                long v = 0;
                v += (Major < 0 ? 0 : Major + 1) * 100000000000L;
                v += (Minor < 0 ? 0 : Minor + 1) * 1000000000L;
                v += (Build < 0 ? 0 : Build + 1) * 100L;
                v += ProductType > 0 ? 10 : 0;
                v += Arch.Length > 0 ? 1 : 0;
                return v;
            }
        }
    }
}
