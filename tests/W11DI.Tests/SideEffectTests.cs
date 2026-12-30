using System;
using System.Collections.Generic;
using System.IO;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Install;
using W11DI.Matching;
using W11DI.Selection;
using Xunit;

namespace W11DI.Tests
{
    /// <summary>
    /// The three bugs from the live window test (2026-11-29): a package lands on devices that were not ticked, undo said
    /// "Undone" while the devices kept the new driver, and the scan read a stale driver from WMI.
    /// </summary>
    public class SideEffectTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "W11DI.Tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        private static Device Dev(string id, string cls, string inf, string hw = null)
        {
            return new Device
            {
                Id = id, Name = "Dev " + id, Class = cls, HardwareIds = new[] { hw ?? "HW_" + id },
                Current = inf == null ? null : new CurrentDriver { InfName = inf, Version = "1.0", Class = cls },
            };
        }

        private static DriverEntry Entry(string inf)
        {
            return new DriverEntry { Pack = "DP_Test", InfPath = "Vendor\\" + inf, HardwareId = "X", Decoration = "NTamd64.10.0",
                                     Provider = "V", Version = "2.0", Signed = true };
        }

        private static Decision Ticked(Device d, DriverEntry e)
        {
            return new Decision { Device = d, Core = Matcher.IsCore(d), Verdict = Verdict.Install,
                                  Best = new Candidate { Entry = e, MatchedId = "X", Exact = true } };
        }

        /// <summary>The live case: SMBus ticked, SPI not; the new package was already in the store as oem178.inf.</summary>
        private FakeStore LiveCase(out Device smbus, out Device spi, out DriverEntry arrow)
        {
            var store = new FakeStore();
            store.Oem.Add("oem23.inf");
            store.Oem.Add("oem178.inf");
            smbus = Dev("SMBUS", "System", "oem23.inf");
            spi = Dev("SPI", "System", "oem23.inf");
            store.Drivers["SMBUS"] = "oem23.inf";
            store.Drivers["SPI"] = "oem23.inf";
            store.Existing["arrow.inf"] = "oem178.inf";
            store.Lands["arrow.inf"] = new List<string> { "SMBUS", "SPI" };
            store.HwIds["HW_SMBUS"] = "SMBUS";
            store.HwIds["HW_SPI"] = "SPI";
            arrow = Entry("arrow.inf");
            return store;
        }

        [Fact]
        public void Untouched_device_the_package_fits_is_backed_up_and_recorded()
        {
            Device smbus, spi; DriverEntry arrow;
            var store = LiveCase(out smbus, out spi, out arrow);
            var both = new List<Device> { smbus, spi };
            var run = new Installer(store, new FakeExtractor(), null).Run(new List<Decision> { Ticked(smbus, arrow) },
                Path.Combine(root, "run"), "packs", e => both);

            var item = run.Installs[0];
            Assert.Empty(item.NewPublishedNames);              // nothing new came into the store
            Assert.Equal(new[] { "SMBUS" }, item.DeviceIds);   // the ticked ones
            Assert.Equal(2, item.Devices.Count);
            var spiChange = item.Devices.Find(c => c.Id == "SPI");
            Assert.False(spiChange.Ticked);
            Assert.True(spiChange.Core);
            Assert.Equal("oem23.inf", spiChange.Before);
            Assert.Equal("oem178.inf", spiChange.After);
            Assert.True(spiChange.Changed);
            Assert.Single(run.Backups);                         // oem23.inf once, for both devices
        }

        [Fact]
        public void Undo_forces_the_old_driver_back_when_windows_keeps_the_new_one()
        {
            Device smbus, spi; DriverEntry arrow;
            var store = LiveCase(out smbus, out spi, out arrow);
            var both = new List<Device> { smbus, spi };
            string runDir = Path.Combine(root, "run");
            new Installer(store, new FakeExtractor(), null).Run(new List<Decision> { Ticked(smbus, arrow) }, runDir, "packs", e => both);
            store.Calls.Clear();

            var undone = new Installer(store, null, null).Undo(runDir);
            Assert.DoesNotContain(store.Calls, c => c.StartsWith("delete "));   // oem178.inf was not ours to remove
            Assert.Contains("force HW_SMBUS old_oem23.inf", store.Calls);
            Assert.Contains("force HW_SPI old_oem23.inf", store.Calls);
            Assert.Equal("oem23.inf", store.Drivers["SMBUS"]);
            Assert.Equal("oem23.inf", store.Drivers["SPI"]);
            Assert.DoesNotContain(undone.UndoNotes, n => n.StartsWith("could not"));
            Assert.Contains(undone.UndoNotes, n => n.StartsWith("put back on oem23.inf (forced): Dev SPI"));
        }

        [Fact]
        public void Undo_says_so_when_a_device_stays_on_the_new_driver()
        {
            Device smbus, spi; DriverEntry arrow;
            var store = LiveCase(out smbus, out spi, out arrow);
            store.ForceExit = 5;
            string runDir = Path.Combine(root, "run");
            new Installer(store, new FakeExtractor(), null).Run(new List<Decision> { Ticked(smbus, arrow) }, runDir, "packs",
                e => new List<Device> { smbus, spi });

            var undone = new Installer(store, null, null).Undo(runDir);
            Assert.Equal(2, undone.UndoNotes.FindAll(n => n.StartsWith("could not put")).Count);
            Assert.Contains(undone.UndoNotes, n => n.Contains("Dev SMBUS") && n.EndsWith("it is on oem178.inf"));
        }

        [Fact]
        public void Undo_does_not_force_a_device_that_went_back_by_itself()
        {
            var store = new FakeStore();
            var a = Dev("A", "Net", "oem1.inf");
            store.Drivers["A"] = "oem1.inf";
            store.Fallback["A"] = "oem1.inf";
            store.Lands["new.inf"] = new List<string> { "A" };
            store.HwIds["HW_A"] = "A";
            string runDir = Path.Combine(root, "run");
            var run = new Installer(store, new FakeExtractor(), null).Run(new List<Decision> { Ticked(a, Entry("new.inf")) }, runDir, "packs");
            Assert.Equal("oem50.inf", run.Installs[0].Devices[0].After);
            store.Calls.Clear();

            var undone = new Installer(store, null, null).Undo(runDir);
            Assert.Equal("delete oem50.inf", store.Calls[0]);
            Assert.DoesNotContain(store.Calls, c => c.StartsWith("force "));
            Assert.Contains("back on oem1.inf: Dev A", undone.UndoNotes);
        }

        [Fact]
        public void Package_is_not_installed_when_an_untouched_device_it_fits_cannot_be_backed_up()
        {
            var store = new FakeStore();
            store.ExportFails.Add("oem2.inf");
            var a = Dev("A", "Net", null);
            var b = Dev("B", "Net", "oem2.inf");
            store.Drivers["B"] = "oem2.inf";
            var ex = new FakeExtractor();
            var run = new Installer(store, ex, null).Run(new List<Decision> { Ticked(a, Entry("x.inf")) }, Path.Combine(root, "run"), "packs",
                e => new List<Device> { a, b });
            Assert.Empty(run.Installs);
            Assert.Empty(ex.Extracted);
        }

        [Fact]
        public void Old_run_logs_without_device_records_still_undo()
        {
            var store = new FakeStore();
            string runDir = Path.Combine(root, "run");
            Directory.CreateDirectory(runDir);
            File.WriteAllText(Path.Combine(runDir, "run.json"),
                "{\"Started\":\"2026-11-28 10:00:00\",\"Finished\":\"2026-11-28 10:00:01\",\"Packs\":\"p\",\"Backups\":[],"
                + "\"Installs\":[{\"Pack\":\"P\",\"Inf\":\"a.inf\",\"DeviceIds\":[\"A\"],\"DeviceNames\":[\"Dev A\"],\"ExitCode\":0,"
                + "\"Result\":\"installed\",\"NewPublishedNames\":[\"oem2.inf\"]}],\"RestartNeeded\":false,\"Failed\":0}");
            var undone = new Installer(store, null, null).Undo(runDir);
            Assert.Equal(new[] { "removed oem2.inf" }, undone.UndoNotes);
        }

        [Fact]
        public void Window_lists_and_headless_holds_back_side_effects_on_core_devices()
        {
            var nic = Dev("NIC", "Net", "oem5.inf");
            var nic2 = Dev("NIC2", "Net", "oem5.inf");
            var spi = Dev("SPI", "System", "oem23.inf");
            var cam = Dev("CAM", "Camera", "oem7.inf");
            var e1 = Entry("one.inf");
            var e2 = Entry("two.inf");
            Func<DriverEntry, List<Device>> fitting = e => e == e1 ? new List<Device> { nic, spi, cam } : new List<Device> { nic2 };
            var decisions = new List<Decision> { Ticked(nic, e1), Ticked(nic2, e2) };

            var also = SelectionRules.AlsoChanged(decisions, fitting);
            Assert.Equal(new[] { "SPI", "CAM" }, also.ConvertAll(d => d.Id));

            var held = SelectionRules.HeldBackHeadless(decisions, fitting);
            Assert.Single(held);                       // NIC's package would also change the core SPI device
            Assert.Same(spi, held[decisions[0]]);      // NIC2's package touches no core device and goes ahead
        }

        [Fact]
        public void Devices_fitting_counts_exact_matches_devices_without_a_driver_and_core_devices()
        {
            var os = new OsInfo { Arch = "amd64", Major = 10, Minor = 0, Build = 26200 };
            var idx = DriverIndex.FromEntries(new List<DriverEntry>
            {
                DecorationTests.Row("P", "chip.inf", 1, "NTamd64.10.0", @"PCI\VEN_8086&DEV_7722", "System"),
                DecorationTests.Row("P", "chip.inf", 1, "NTamd64.10.0", @"PCI\VEN_8086&DEV_7723", "System"),
                DecorationTests.Row("P", "chip.inf", 1, "NTamd64.10.0", @"PCI\CC_0C05", "System"),
            }, os);
            var smbus = Dev("SMBUS", "System", "oem23.inf", @"PCI\VEN_8086&DEV_7722");
            var spi = Dev("SPI", "System", "oem23.inf", @"PCI\VEN_8086&DEV_7723");
            var genericWorking = Dev("G1", "System", "oem9.inf", @"PCI\CC_0C05");
            var genericCamera = Dev("G3", "Camera", "oem9.inf", @"PCI\CC_0C05");
            var genericMissing = Dev("G2", "System", null, @"PCI\CC_0C05");
            genericMissing.ErrorCode = 28;
            var entry = idx.Lookup(@"PCI\VEN_8086&DEV_7722")[0];

            var fits = Matcher.DevicesFitting(entry, new[] { smbus, spi, genericWorking, genericCamera, genericMissing }, idx);
            Assert.Equal(new[] { "SMBUS", "SPI", "G1", "G2" }, fits.ConvertAll(d => d.Id));
        }
    }
}
