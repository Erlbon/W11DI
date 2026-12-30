using System;
using System.Collections.Generic;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Matching;
using Xunit;

namespace W11DI.Tests
{
    public class DecorationTests
    {
        private static readonly OsInfo Win11 = new OsInfo { Arch = "amd64", Major = 10, Minor = 0, Build = 26200, ProductType = 1 };

        [Theory]
        [InlineData("NTamd64", true)]
        [InlineData("NTamd64.10.0", true)]
        [InlineData("NTamd64.10.0...22000", true)]
        [InlineData("NTamd64.10.0...99999", false)]
        [InlineData("NTamd64.10.0.3", false)]  // server only
        [InlineData("NTx86", false)]
        [InlineData("NTarm64.10.0", false)]
        [InlineData("NT", true)]
        [InlineData("", false)]                // undecorated: x86 only
        public void Applies_to_windows_11_x64(string deco, bool expected)
        {
            Assert.Equal(expected, Decoration.Parse(deco).AppliesTo(Win11));
        }

        [Fact]
        public void Most_specific_decoration_wins_per_manufacturer_line()
        {
            var rows = new List<DriverEntry>
            {
                Row("P", "a.inf", 1, "NTamd64", "ID1"),
                Row("P", "a.inf", 1, "NTamd64.10.0", "ID1"),
                Row("P", "a.inf", 1, "NTamd64.10.0...99999", "ID1"),
            };
            var idx = DriverIndex.FromEntries(rows, Win11);
            var hits = idx.Lookup("ID1");
            Assert.Single(hits);
            Assert.Equal("NTamd64.10.0", hits[0].Decoration);
        }

        internal static DriverEntry Row(string pack, string inf, int group, string deco, string id,
            string cls = "Net", string date = "2024-01-01", string version = "1.0", bool signed = true, int idIndex = 0)
        {
            return new DriverEntry
            {
                Pack = pack, InfPath = inf, Group = group, Decoration = deco, HardwareId = id, IdIndex = idIndex,
                Description = id, Class = cls, ClassGuid = "", Provider = "Vendor",
                Date = DateTime.Parse(date), Version = version, Signed = signed,
            };
        }
    }

    public class MatcherTests
    {
        private static readonly OsInfo Win11 = new OsInfo { Arch = "amd64", Major = 10, Minor = 0, Build = 26200 };

        private static DriverEntry Row(string inf, string deco, string id, string cls = "Net", string date = "2024-01-01",
            string version = "1.0", bool signed = true)
        {
            return DecorationTests.Row("P", inf, 1, deco, id, cls, date, version, signed);
        }

        private static Device Dev(string cls, int error, CurrentDriver cur, string[] hw, string[] compat = null)
        {
            return new Device { Id = "PCI\\X", Name = "Test device", Class = cls, ErrorCode = error, Current = cur,
                                HardwareIds = hw, CompatibleIds = compat ?? new string[0] };
        }

        private static CurrentDriver Ms(string cls, string date, string version)
        {
            return new CurrentDriver { Provider = "Microsoft", InfName = "inbox.inf", Class = cls,
                                       Date = DateTime.Parse(date), Version = version };
        }

        [Fact]
        public void Missing_driver_with_exact_win10_match_is_ticked()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("a.inf", "NTamd64.10.0", "PCI\\VEN_1&DEV_2") }, Win11);
            var d = Matcher.Decide(Dev("Net", 28, null, new[] { "PCI\\VEN_1&DEV_2&SUBSYS_3", "PCI\\VEN_1&DEV_2" }), idx, Mode.Default);
            Assert.Equal(Verdict.Install, d.Verdict);
        }

        [Fact]
        public void Missing_driver_with_only_a_loose_match_is_offered_not_ticked()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("a.inf", "NTamd64.10.0", "PCI\\CC_0200") }, Win11);
            var d = Matcher.Decide(Dev("Net", 28, null, new[] { "PCI\\VEN_1&DEV_2" }, new[] { "PCI\\CC_0200" }), idx, Mode.Default);
            Assert.Equal(Verdict.Offer, d.Verdict);
            Assert.False(d.Best.Exact);
        }

        [Fact]
        public void Missing_driver_with_exact_match_not_stated_for_win10_is_offered()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("a.inf", "NTamd64", "PCI\\VEN_1&DEV_2") }, Win11);
            var d = Matcher.Decide(Dev("Net", 28, null, new[] { "PCI\\VEN_1&DEV_2" }), idx, Mode.Default);
            Assert.Equal(Verdict.Offer, d.Verdict);
        }

        [Fact]
        public void Working_usb_controller_on_microsoft_driver_gets_a_warning_never_a_tick()
        {
            // The case that cost a laptop its USB3 port: an old vendor xHCI driver over Microsoft's built-in one.
            var idx = DriverIndex.FromEntries(new[] { Row("amdxhc.inf", "NTamd64.10.0", "PCI\\VEN_1022&DEV_43BA", cls: "USB",
                                                          date: "2030-01-01", version: "99.0") }, Win11);
            var dev = Dev("USB", 0, Ms("USB", "2006-06-21", "10.0.26100.1"), new[] { "PCI\\VEN_1022&DEV_43BA" });
            var d = Matcher.Decide(dev, idx, Mode.Default);
            Assert.Equal(Verdict.Warn, d.Verdict);
            Assert.False(d.Ticked);
            Assert.Contains("Microsoft's built-in driver", d.Reason);
        }

        [Theory]
        [InlineData("SDHost")]
        [InlineData("Keyboard")]
        [InlineData("Mouse")]
        [InlineData("HIDClass")]
        public void Working_input_and_emmc_devices_get_a_warning_never_a_tick(string cls)
        {
            var idx = DriverIndex.FromEntries(new[] { Row("n.inf", "NTamd64.10.0", "ACPI\\VEN_LEN&DEV_0071", cls: cls, date: "2030-01-01", version: "99.0") }, Win11);
            var d = Matcher.Decide(Dev(cls, 0, Ms(cls, "2006-06-21", "10.0.26100.1"), new[] { "ACPI\\VEN_LEN&DEV_0071" }), idx, Mode.Default);
            Assert.Equal(Verdict.Warn, d.Verdict);
        }

        [Fact]
        public void Storage_controller_without_a_driver_and_class_is_core_by_its_new_driver()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("raid.inf", "NTamd64.10.0", "PCI\\VEN_8086&DEV_467F", cls: "SCSIAdapter") }, Win11);
            var d = Matcher.Decide(Dev("", 28, null, new[] { "PCI\\VEN_8086&DEV_467F" }), idx, Mode.Default);
            Assert.True(d.Ticked);
            Assert.True(d.Core);
        }

        [Fact]
        public void Newer_exact_win10_driver_for_non_core_device_is_ticked_in_default_mode_only()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("w.inf", "NTamd64.10.0", "PCI\\VEN_8086&DEV_A0F0", date: "2025-01-01",
                                                          version: "23.0") }, Win11);
            var dev = Dev("Net", 0, Ms("Net", "2023-01-01", "22.0"), new[] { "PCI\\VEN_8086&DEV_A0F0" });
            Assert.Equal(Verdict.Install, Matcher.Decide(dev, idx, Mode.Default).Verdict);
            Assert.Equal(Verdict.Offer, Matcher.Decide(dev, idx, Mode.Missing).Verdict);
        }

        [Fact]
        public void Same_version_with_a_different_date_is_not_newer()
        {
            // Seen on a laptop: pack INF dated 2025-10-09, installed copy reported 2025-09-10, same version.
            var idx = DriverIndex.FromEntries(new[] { Row("b.inf", "NTamd64.10.0", "PCI\\VEN_1217&DEV_8621", date: "2025-10-09",
                                                          version: "2.1.101.10734") }, Win11);
            var cur = new CurrentDriver { Provider = "BayHubTech", Version = "2.1.101.10734", Date = new DateTime(2025, 9, 10), Class = "Net" };
            Assert.Equal(Verdict.None, Matcher.Decide(Dev("Net", 0, cur, new[] { "PCI\\VEN_1217&DEV_8621" }), idx, Mode.Default).Verdict);
        }

        [Fact]
        public void Higher_version_dated_earlier_is_not_newer()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("w.inf", "NTamd64.10.0", "PCI\\VEN_1&DEV_2", date: "2020-01-01",
                                                          version: "30.0") }, Win11);
            var dev = Dev("Net", 0, Ms("Net", "2023-01-01", "22.0"), new[] { "PCI\\VEN_1&DEV_2" });
            Assert.Equal(Verdict.None, Matcher.Decide(dev, idx, Mode.Default).Verdict);
        }

        [Fact]
        public void Working_device_is_not_offered_a_driver_that_only_matches_a_generic_id()
        {
            // Seen on a laptop: a 2012 Samsung driver offered for a HID device through HID_DEVICE_UP:FF00_U:0001.
            var idx = DriverIndex.FromEntries(new[] { Row("s.inf", "NTamd64.6.1", "HID_DEVICE_UP:FF00_U:0001", cls: "HIDClass",
                                                          date: "2030-01-01", version: "20.0") }, Win11);
            var dev = Dev("HIDClass", 0, Ms("HIDClass", "2006-06-21", "10.0.26100.1"),
                          new[] { "HID\\VID_1&PID_2", "HID_DEVICE_UP:FF00_U:0001", "HID_DEVICE" });
            var d = Matcher.Decide(dev, idx, Mode.Default);
            Assert.Equal(Verdict.None, d.Verdict);
            Assert.Contains("generic", d.Reason);
        }

        [Theory]
        [InlineData("PCI\\VEN_8086&DEV_7722", true)]
        [InlineData("PCI\\VEN_8086&DEV_7722&SUBSYS_381F17AA&REV_10", true)]
        [InlineData("USB\\VID_046D&PID_C52B", true)]
        [InlineData("HDAUDIO\\FUNC_01&VEN_10DE&DEV_00AE", true)]
        [InlineData("ACPI\\INTC1062", true)]
        [InlineData("ACPI\\VEN_TXNW&DEV_2781", true)]
        [InlineData("ACPI\\PNP0C50", false)]
        [InlineData("ACPI\\VEN_PNP&DEV_0303", false)]
        [InlineData("*PNP0A08", false)]
        [InlineData("PCI\\CC_0C0330", false)]
        [InlineData("HID_DEVICE_UP:FF00_U:0001", false)]
        [InlineData("USB\\Class_03", false)]
        public void Specific_ids_name_one_makers_device(string id, bool expected)
        {
            Assert.Equal(expected, Matcher.IsSpecificId(id));
        }

        [Fact]
        public void Older_or_equal_driver_is_not_offered()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("w.inf", "NTamd64.10.0", "PCI\\VEN_8086&DEV_A0F0", date: "2022-01-01") }, Win11);
            var dev = Dev("Net", 0, Ms("Net", "2023-01-01", "22.0"), new[] { "PCI\\VEN_8086&DEV_A0F0" });
            Assert.Equal(Verdict.None, Matcher.Decide(dev, idx, Mode.Default).Verdict);
        }

        [Fact]
        public void Unsigned_drivers_are_hidden()
        {
            var idx = DriverIndex.FromEntries(new[] { Row("u.inf", "NTamd64.10.0", "PCI\\VEN_1&DEV_2", signed: false) }, Win11);
            var d = Matcher.Decide(Dev("Net", 28, null, new[] { "PCI\\VEN_1&DEV_2" }), idx, Mode.Default);
            Assert.Equal(Verdict.None, d.Verdict);
            Assert.Null(d.Best);
        }

        [Fact]
        public void Exact_win10_beats_newer_loose_or_older_target()
        {
            var idx = DriverIndex.FromEntries(new[]
            {
                Row("loose.inf", "NTamd64.10.0", "PCI\\CC_0C03", date: "2030-01-01"),
                Row("old.inf", "NTamd64.6.1", "PCI\\VEN_1&DEV_2", date: "2029-01-01"),
                Row("good.inf", "NTamd64.10.0", "PCI\\VEN_1&DEV_2", date: "2024-01-01"),
            }, Win11);
            var d = Matcher.Decide(Dev("Net", 28, null, new[] { "PCI\\VEN_1&DEV_2" }, new[] { "PCI\\CC_0C03" }), idx, Mode.Default);
            Assert.Equal("good.inf", d.Best.Entry.InfPath);
            Assert.Equal(2, d.Alternatives.Count);
        }

        [Fact]
        public void Cim_dates_parse()
        {
            Assert.Equal(new DateTime(2023, 5, 12), DeviceScanner.ParseCimDate("20230512000000.******+***"));
            Assert.Equal(DateTime.MinValue, DeviceScanner.ParseCimDate(null));
        }

        [Fact]
        public void An_unknown_switch_stops_the_program()
        {
            var typo = Args.Parse(new[] { "-Packs", @"D:\P", "-Headless", "-DryRnu" });
            Assert.Contains("-DryRnu", Assert.Throws<ArgumentException>(() => typo.RequireKnown(Program.Switches)).Message);
            Assert.Equal(Program.ExitCouldNotRun, Program.Main(new[] { "-DryRnu" }));
            Args.Parse(new[] { "-packs", @"D:\P", "-INDEX", "-headless", "-Mode", "Default", "-Report", "r.json" }).RequireKnown(Program.Switches);
        }

        [Fact]
        public void A_switch_that_needs_a_value_stops_the_program_without_one()
        {
            // PowerShell drops an empty variable: "-Device $id -Report r.json" must not become "all devices".
            var a = Args.Parse(new[] { "-Packs", @"D:\P", "-Headless", "-Device", "-Report", "r.json" });
            Assert.Contains("-Device", Assert.Throws<ArgumentException>(() => a.RequireValues(Program.SwitchesWithValue)).Message);
            Assert.Equal(Program.ExitCouldNotRun, Program.Main(new[] { "-Packs", "-DryRun" }));
        }

        [Fact]
        public void Args_parse_flags_and_values()
        {
            var a = Args.Parse(new[] { "-Packs", @"D:\P", "-DryRun", "-mode", "missing" });
            Assert.Equal(@"D:\P", a.Get("packs"));
            Assert.True(a.Has("DryRun"));
            Assert.Equal("", a.Get("DryRun"));
            Assert.Equal("missing", a.Get("Mode"));
        }
    }
}
