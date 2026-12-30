using System;
using System.Collections.Generic;
using System.Linq;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Online;

namespace W11DI.Matching
{
    public enum Mode
    {
        /// <summary>Missing drivers, plus upgrades for devices that are not core devices (exact, for Windows 10/11).</summary>
        Default,
        /// <summary>Missing drivers only; upgrades are listed but never ticked.</summary>
        Missing,
    }

    public enum Verdict
    {
        None,     // nothing to do
        Install,  // ticked: will be installed
        Offer,    // listed, not ticked
        Warn,     // core device: listed with a warning, never ticked, never installed headless
    }

    public sealed class Candidate
    {
        public DriverEntry Entry;
        public string MatchedId;
        public bool Exact;     // matched an ID that names this maker's device (see IsSpecificId), not a generic one
        public int Rank;       // lower is better, in the spirit of Windows' driver rank
    }

    public sealed class Decision
    {
        public Device Device;
        public bool Core;
        public Verdict Verdict;
        public bool Ticked { get { return Verdict == Verdict.Install; } }
        public string Reason = "";
        public Candidate Best;
        public List<Candidate> Alternatives = new List<Candidate>();
    }

    /// <summary>The careful picking rules.</summary>
    public static class Matcher
    {
        /// <summary>
        /// Core devices: a wrong driver here can break hardware that worked (a USB3 port was lost that way).
        /// Their working drivers are never replaced automatically.
        /// </summary>
        public static readonly HashSet<string> CoreClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "USB", "HDC", "SCSIAdapter", "System", "Firmware", "Processor", "Computer",
            "SecurityDevices", "DiskDrive", "Volume", "Battery",
            "SDHost",                          // SD and eMMC: on some PCs Windows itself is on the eMMC
            "UCM",                             // USB-C ports
            "Keyboard", "Mouse", "HIDClass",   // without input nobody can press Undo
        };

        public static bool IsCore(Device d)
        {
            if (CoreClasses.Contains(d.Class ?? "")) return true;
            return d.Current != null && CoreClasses.Contains(d.Current.Class ?? "");
        }

        /// <summary>
        /// Windows often gives a device without a driver no class, so the class of the driver for it counts too.
        /// </summary>
        public static bool IsCore(Device d, DriverEntry driver)
        {
            return IsCore(d) || CoreClasses.Contains(driver.Class ?? "");
        }

        public static List<Candidate> FindCandidates(Device d, DriverIndex index)
        {
            var bestPerInf = new Dictionary<string, Candidate>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < d.HardwareIds.Length; i++)
                Collect(index, d.HardwareIds[i], i * 16, bestPerInf);
            for (int j = 0; j < d.CompatibleIds.Length; j++)
                Collect(index, d.CompatibleIds[j], 0x1000 + j * 16, bestPerInf);

            var list = new List<Candidate>(bestPerInf.Values);
            list.Sort(Compare);
            return list;
        }

        private static void Collect(DriverIndex index, string id, int baseRank,
            Dictionary<string, Candidate> bestPerInf)
        {
            foreach (var e in index.Lookup(id))
            {
                if (!e.Signed) continue; // unsigned drivers are hidden (rule 5)
                if (string.Equals(e.Class, "Extension", StringComparison.OrdinalIgnoreCase)) continue; // not in the first build
                int rank = baseRank + (e.IdIndex == 0 ? 0 : 8);
                Candidate cur;
                if (bestPerInf.TryGetValue(e.Key, out cur) && cur.Rank <= rank) continue;
                bestPerInf[e.Key] = new Candidate { Entry = e, MatchedId = id, Exact = IsSpecificId(id), Rank = rank };
            }
        }

        /// <summary>
        /// An ID that names one maker's device: VEN_ and DEV_ (PCI, HD Audio, ACPI), VID_ and PID_ (USB, HID), or an
        /// ACPI-style ID with a vendor prefix (ACPI\INTC1062). Generic IDs (class codes, Microsoft's PNPxxxx IDs,
        /// HID usage pages) match many unrelated devices, even when Windows lists them among the hardware IDs.
        /// Windows files PCI\VEN_x&amp;DEV_y under compatible IDs; it still names the device, so it counts.
        /// </summary>
        public static bool IsSpecificId(string id)
        {
            string u = (id ?? "").ToUpperInvariant();
            // ACPI\VEN_PNP&DEV_0303 is ACPI\PNP0303 written another way: every PS/2 keyboard has it.
            if (u.StartsWith("ACPI\\VEN_PNP&", StringComparison.Ordinal) || u.StartsWith("ACPI\\VEN_ACPI&", StringComparison.Ordinal)) return false;
            if (u.IndexOf("VEN_", StringComparison.Ordinal) >= 0 && u.IndexOf("DEV_", StringComparison.Ordinal) >= 0) return true;
            if (u.IndexOf("VID_", StringComparison.Ordinal) >= 0 && u.IndexOf("PID_", StringComparison.Ordinal) >= 0) return true;
            string tail = u.StartsWith("ACPI\\", StringComparison.Ordinal) ? u.Substring(5)
                        : u.StartsWith("*", StringComparison.Ordinal) ? u.Substring(1) : null;
            if (tail != null)
                return tail.Length >= 7 && tail.IndexOf('\\') < 0
                       && !tail.StartsWith("PNP", StringComparison.Ordinal) && !tail.StartsWith("ACPI", StringComparison.Ordinal);
            return false;
        }

        private static int Tier(Candidate c) { return c.Entry.Online == null ? OnlinePackage.Others : c.Entry.Online.Tier; }

        /// <summary>
        /// Exact before loose, Windows 10/11 before older, the PC maker's before others', better rank, then newest date
        /// and version.
        /// </summary>
        public static int Compare(Candidate a, Candidate b)
        {
            if (a.Exact != b.Exact) return a.Exact ? -1 : 1;
            if (a.Entry.ForWin10Plus != b.Entry.ForWin10Plus) return a.Entry.ForWin10Plus ? -1 : 1;
            if (Tier(a) != Tier(b)) return Tier(a).CompareTo(Tier(b));
            if (a.Rank != b.Rank) return a.Rank.CompareTo(b.Rank);
            int c = b.Entry.Date.CompareTo(a.Entry.Date);
            if (c != 0) return c;
            return InfReader.CompareVersions(b.Entry.Version, a.Entry.Version);
        }

        /// <summary>
        /// Newer means a higher version that is not dated earlier. The same version is the same driver, whatever the
        /// dates say (repacked INFs and WMI both get dates wrong).
        /// </summary>
        public static bool IsNewer(DriverEntry e, CurrentDriver cur)
        {
            if (cur == null) return true;
            if (InfReader.CompareVersions(e.Version, cur.Version) <= 0) return false;
            if (e.Date != DateTime.MinValue && cur.Date != DateTime.MinValue && e.Date.Date < cur.Date.Date) return false;
            return true;
        }

        public static Decision Decide(Device d, DriverIndex index, Mode mode)
        {
            var dec = new Decision { Device = d, Core = IsCore(d) };
            var all = FindCandidates(d, index);

            if (d.MissingDriver)
            {
                if (all.Count == 0) { dec.Reason = "no driver installed; nothing found " + index.Where; return dec; }
                Fill(dec, all);
                var b = dec.Best;
                dec.Core = IsCore(d, b.Entry);
                if (b.Exact && b.Entry.ForWin10Plus)
                {
                    dec.Verdict = Verdict.Install;
                    dec.Reason = "no driver installed; exact match, made for Windows 10/11";
                }
                else
                {
                    dec.Verdict = Verdict.Offer;
                    dec.Reason = b.Exact
                        ? "no driver installed; exact match, but the INF does not state Windows 10/11"
                        : "no driver installed; only a loose (generic ID) match";
                }
                return dec;
            }

            if (d.Current == null) { dec.Reason = "no driver needed or none reported"; return dec; }

            var newer = all.FindAll(c => IsNewer(c.Entry, d.Current));
            if (newer.Count == 0)
            {
                dec.Reason = all.Count == 0 ? "nothing found " + index.Where : "installed driver is as new or newer";
                return dec;
            }
            // A working device is never offered a driver that only matches a generic ID.
            var newerExact = newer.FindAll(c => c.Exact);
            if (newerExact.Count == 0)
            {
                dec.Reason = "newer drivers match only generic IDs; not offered";
                return dec;
            }
            Fill(dec, newerExact);
            var best = dec.Best;
            dec.Core = IsCore(d, best.Entry);

            if (dec.Core)
            {
                dec.Verdict = Verdict.Warn;
                dec.Reason = "core device: replacing " + (d.Current.IsMicrosoft ? "Microsoft's built-in driver" : "the working driver")
                             + " can break it";
                return dec;
            }
            if (mode == Mode.Missing)
            {
                dec.Verdict = Verdict.Offer;
                dec.Reason = "newer driver " + index.Where + " (upgrades are not ticked in Missing mode)";
                return dec;
            }
            // The maker's newest driver is on the device already: another source's newer one is not ticked.
            var maker = Tier(best) == OnlinePackage.PcMaker ? null : all.FirstOrDefault(c => c.Exact && Tier(c) == OnlinePackage.PcMaker);
            if (maker != null)
            {
                dec.Verdict = Verdict.Offer;
                dec.Reason = "newer, but not from the maker; the installed driver is as new as " + maker.Entry.Online.Source + "'s newest ("
                             + maker.Entry.Version + ")";
                return dec;
            }
            if (best.Exact && best.Entry.ForWin10Plus)
            {
                dec.Verdict = Verdict.Install;
                dec.Reason = "newer, exact match, made for Windows 10/11";
            }
            else
            {
                dec.Verdict = Verdict.Offer;
                dec.Reason = "newer, exact match, but the INF does not state Windows 10/11";
            }
            return dec;
        }

        /// <summary>
        /// The devices that a driver package may land on when it is installed. pnputil /install puts a package on every
        /// device it fits better than the current driver, not only the ticked one (live test 2026-11-29: ticking the SMBus
        /// controller also changed the SPI controller). Counted: devices it fits by an exact ID, devices without a driver, and
        /// core devices that it fits by a generic ID only (PCI\CC_0C0330 is every USB3 controller).
        /// </summary>
        public static List<Device> DevicesFitting(DriverEntry entry, IEnumerable<Device> devices, DriverIndex index)
        {
            var r = new List<Device>();
            if (entry == null || devices == null || index == null) return r;
            foreach (var d in devices)
            {
                foreach (var c in FindCandidates(d, index))
                {
                    if (!string.Equals(c.Entry.Key, entry.Key, StringComparison.OrdinalIgnoreCase)) continue;
                    if (c.Exact || d.Current == null || d.MissingDriver || IsCore(d)) r.Add(d);
                    break;
                }
            }
            return r;
        }

        private static void Fill(Decision dec, List<Candidate> sorted)
        {
            dec.Best = sorted[0];
            for (int i = 1; i < sorted.Count && i <= 3; i++) dec.Alternatives.Add(sorted[i]);
        }
    }
}
