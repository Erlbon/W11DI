using System;
using System.Collections.Generic;
using System.IO;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Install;
using W11DI.Matching;
using Xunit;

namespace W11DI.Tests
{
    /// <summary>A driver store in memory: records every call, publishes oemNN.inf names like Windows does.</summary>
    internal sealed class FakeStore : IDriverStore
    {
        public readonly HashSet<string> Oem = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "oem1.inf", "oem2.inf" };
        public readonly List<string> Calls = new List<string>();
        public int AddExit = 0;
        public int NextOem = 50;
        public readonly HashSet<string> ExportFails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Devices, as the live device tree reports them (device id -> published name).
        public readonly Dictionary<string, string> Drivers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // INF file name -> the devices Windows puts it on when it is added with /install.
        public readonly Dictionary<string, List<string>> Lands = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        // INF file name -> published name it already has in the store (adding it again creates no new oemNN.inf).
        public readonly Dictionary<string, string> Existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Device id -> the published name it falls back to when its current package is deleted.
        public readonly Dictionary<string, string> Fallback = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Hardware id -> device id, for ForceOnDevice.
        public readonly Dictionary<string, string> HwIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public int ForceExit = 0;
        public int DeleteExit = 0;
        // Published name -> the content of its INF.
        public readonly Dictionary<string, byte[]> Infs = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        /// <summary>Called when a package is added: another program at work, or W11DI being stopped.</summary>
        public Action Adding;

        public HashSet<string> OemInfs() { return new HashSet<string>(Oem, StringComparer.OrdinalIgnoreCase); }

        public byte[] PublishedInf(string publishedName) { byte[] b; return Infs.TryGetValue(publishedName, out b) ? b : null; }

        public int AddAndInstall(string infPath, out string output)
        {
            string file = Path.GetFileName(infPath);
            Calls.Add("add " + file);
            output = "";
            string pub;
            if (file.StartsWith("old_", StringComparison.OrdinalIgnoreCase))
            {
                // A backup going back in: it keeps its old published name. No device takes it by itself (Windows keeps
                // the higher-ranked driver), which pnputil reports as 259.
                pub = file.Substring(4);
                Oem.Add(pub);
                return Lands.ContainsKey(file) ? AddExit : 259;
            }
            if (!Existing.TryGetValue(file, out pub))
            {
                if (!(AddExit == 0 || AddExit == 3010 || AddExit == 259)) return AddExit;
                pub = "oem" + (NextOem++) + ".inf";
                Oem.Add(pub);
            }
            Infs[pub] = File.ReadAllBytes(infPath);
            List<string> devs;
            if (Lands.TryGetValue(file, out devs)) foreach (var d in devs) Drivers[d] = pub;
            if (Adding != null) Adding();
            return AddExit;
        }

        public string DriverOf(string deviceId) { string p; return Drivers.TryGetValue(deviceId, out p) ? p : null; }

        public int ForceOnDevice(string hardwareId, string infPath, out string output)
        {
            string file = Path.GetFileName(infPath);
            Calls.Add("force " + hardwareId + " " + file);
            output = "";
            string dev;
            if (ForceExit == 0 && HwIds.TryGetValue(hardwareId, out dev))
                Drivers[dev] = file.StartsWith("old_", StringComparison.OrdinalIgnoreCase) ? file.Substring(4) : file;
            return ForceExit;
        }

        public int Export(string publishedName, string destDir, out string output)
        {
            Calls.Add("export " + publishedName);
            output = "";
            if (ExportFails.Contains(publishedName)) return 5;
            Directory.CreateDirectory(destDir);
            File.WriteAllText(Path.Combine(destDir, "old_" + publishedName), "[Version]");
            return 0;
        }

        public int Delete(string publishedName, out string output)
        {
            Calls.Add("delete " + publishedName);
            Oem.Remove(publishedName);
            foreach (var d in new List<string>(Drivers.Keys))
                if (string.Equals(Drivers[d], publishedName, StringComparison.OrdinalIgnoreCase))
                {
                    string fb;
                    if (Fallback.TryGetValue(d, out fb)) Drivers[d] = fb; else Drivers.Remove(d);
                }
            output = "";
            return DeleteExit;
        }

        public int ScanDevices(out string output) { Calls.Add("scan"); output = ""; return 0; }
    }

    internal sealed class FakeExtractor : IPackExtractor
    {
        public readonly List<string> Extracted = new List<string>();
        public string ExtractInfFolder(string pack, string infPath, string outDir)
        {
            Extracted.Add(pack + "\\" + infPath);
            string path = Path.Combine(outDir, infPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, "[Version] ; " + infPath);
            return path;
        }
    }

    public class InstallerTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "W11DI.Tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        private static Decision Dec(string devId, Verdict v, string inf, CurrentDriver cur = null)
        {
            var e = new DriverEntry { Pack = "DP_Test", InfPath = "Vendor\\" + inf, HardwareId = "X", Decoration = "NTamd64.10.0",
                                      Provider = "V", Version = "2.0", Signed = true };
            return new Decision
            {
                Device = new Device { Id = devId, Name = "Dev " + devId, Class = "Net", Current = cur },
                Verdict = v,
                Best = new Candidate { Entry = e, MatchedId = "X", Exact = true },
            };
        }

        private static CurrentDriver Oem(string name) { return new CurrentDriver { InfName = name, Provider = "Old", Version = "1.0" }; }

        [Fact]
        public void Installs_only_ticked_decisions_never_warnings_or_offers()
        {
            var store = new FakeStore();
            var ex = new FakeExtractor();
            var run = new Installer(store, ex, null).Run(new List<Decision>
            {
                Dec("A", Verdict.Install, "a.inf"),
                Dec("B", Verdict.Warn, "b.inf"),
                Dec("C", Verdict.Offer, "c.inf"),
            }, Path.Combine(root, "run"), "packs");
            Assert.Equal(new[] { "DP_Test\\Vendor\\a.inf" }, ex.Extracted);
            Assert.Single(run.Installs);
            Assert.Equal("installed", run.Installs[0].Result);
            Assert.Equal(new[] { "oem50.inf" }, run.Installs[0].NewPublishedNames);
        }

        [Fact]
        public void Backs_up_third_party_drivers_once_and_skips_inbox_ones()
        {
            var store = new FakeStore();
            var run = new Installer(store, new FakeExtractor(), null).Run(new List<Decision>
            {
                Dec("A", Verdict.Install, "a.inf", Oem("oem1.inf")),
                Dec("B", Verdict.Install, "b.inf", Oem("oem1.inf")),
                Dec("C", Verdict.Install, "c.inf", Oem("netrtwlane.inf")),
            }, Path.Combine(root, "run"), "packs");
            Assert.Single(run.Backups);
            Assert.Equal("oem1.inf", run.Backups[0].PublishedName);
            Assert.True(store.Calls.IndexOf("export oem1.inf") < store.Calls.FindIndex(c => c.StartsWith("add ")));
        }

        [Fact]
        public void Device_whose_driver_cannot_be_backed_up_is_not_touched()
        {
            var store = new FakeStore();
            store.ExportFails.Add("oem2.inf");
            var run = new Installer(store, new FakeExtractor(), null).Run(new List<Decision>
            {
                Dec("A", Verdict.Install, "a.inf", Oem("oem2.inf")),
                Dec("B", Verdict.Install, "b.inf"),
            }, Path.Combine(root, "run"), "packs");
            Assert.Single(run.Installs);
            Assert.Equal("Vendor\\b.inf", run.Installs[0].Inf);
        }

        [Fact]
        public void One_package_serving_two_devices_is_installed_once()
        {
            var store = new FakeStore();
            var run = new Installer(store, new FakeExtractor(), null).Run(new List<Decision>
            {
                Dec("A", Verdict.Install, "same.inf"), Dec("B", Verdict.Install, "same.inf"),
            }, Path.Combine(root, "run"), "packs");
            Assert.Single(run.Installs);
            Assert.Equal(2, run.Installs[0].DeviceIds.Count);
            Assert.Single(store.Calls.FindAll(c => c.StartsWith("add ")));
        }

        [Theory]
        [InlineData(3010, "restart", false, true)]
        [InlineData(259, "added-not-used", false, false)]
        [InlineData(5, "failed", true, false)]
        public void Exit_codes_map_to_results(int code, string result, bool failed, bool restart)
        {
            var store = new FakeStore { AddExit = code };
            var run = new Installer(store, new FakeExtractor(), null).Run(new List<Decision> { Dec("A", Verdict.Install, "a.inf") },
                Path.Combine(root, "run"), "packs");
            Assert.Equal(result, run.Installs[0].Result);
            Assert.Equal(failed ? 1 : 0, run.Failed);
            Assert.Equal(restart, run.RestartNeeded);
        }

        [Fact]
        public void Run_log_is_saved_and_undo_removes_added_packages_and_restores_backups()
        {
            var store = new FakeStore();
            string runs = Path.Combine(root, "runs");
            string runDir = Installer.NewRunDir(runs);
            new Installer(store, new FakeExtractor(), null).Run(new List<Decision>
            {
                Dec("A", Verdict.Install, "a.inf", Oem("oem1.inf")),
                Dec("B", Verdict.Install, "b.inf"),
            }, runDir, "packs");
            Assert.Equal(runDir, Installer.LastRun(runs));
            Assert.Contains("oem50.inf", store.Oem);
            Assert.Contains("oem51.inf", store.Oem);

            store.Calls.Clear();
            var undone = new Installer(store, null, null).Undo(runDir);
            // Reverse order: the last package added is removed first; then the backup goes back; then a device scan.
            Assert.Equal("delete oem51.inf", store.Calls[0]);
            Assert.Equal("delete oem50.inf", store.Calls[1]);
            Assert.Equal("add old_oem1.inf", store.Calls[2]);
            Assert.Equal("scan", store.Calls[3]);
            Assert.NotNull(undone.Undone);
            Assert.Null(Installer.LastRun(runs));
            Assert.Throws<InvalidOperationException>(() => new Installer(store, null, null).Undo(runDir));
        }

        [Fact]
        public void Extraction_failure_counts_as_failed_and_the_run_goes_on()
        {
            var store = new FakeStore();
            var run = new Installer(store, new ThrowingExtractor(), null).Run(new List<Decision>
            {
                Dec("A", Verdict.Install, "a.inf"),
            }, Path.Combine(root, "run"), "packs");
            Assert.Equal("failed", run.Installs[0].Result);
            Assert.Equal(1, run.Failed);
            Assert.Contains("pack not found", run.Installs[0].Output);
        }

        private string RunOne(FakeStore store, string name)
        {
            string dir = Path.Combine(root, "runs", name);
            store.HwIds["HW"] = "A";
            var d = Dec("A", Verdict.Install, "a.inf", Oem("oem1.inf"));
            d.Device.HardwareIds = new[] { "HW" };
            new Installer(store, new FakeExtractor(), null).Run(new List<Decision> { d }, dir, "packs");
            return dir;
        }

        private static FakeStore OneDevice()
        {
            var store = new FakeStore();
            store.Drivers["A"] = "oem1.inf";
            store.Lands["a.inf"] = new List<string> { "A" };
            return store;
        }

        [Theory]
        [InlineData("")]
        [InlineData("\0\0\0\0")]
        [InlineData("{\"Installs\":[{\"Pack\"")]
        public void A_damaged_newest_record_is_named_and_no_older_run_is_undone(string content)
        {
            RunOne(OneDevice(), "20260101-000000");
            string newest = RunOne(OneDevice(), "20260201-000000");
            File.WriteAllText(Path.Combine(newest, "run.json"), content);
            Assert.Contains(newest, Assert.Throws<InvalidDataException>(() => Installer.LastRun(Path.Combine(root, "runs"))).Message);
        }

        [Fact]
        public void Undo_takes_out_a_package_whose_install_was_cut_off()
        {
            var store = OneDevice();
            string dir = Path.Combine(root, "runs", "20260101-000000");
            byte[] atTheCut = null;
            store.Adding = () => atTheCut = File.ReadAllBytes(Path.Combine(dir, "run.json"));
            RunOne(store, "20260101-000000");
            File.WriteAllBytes(Path.Combine(dir, "run.json"), atTheCut); // what is on the disk when the PC stops here

            Assert.Equal(dir, Installer.LastRun(Path.Combine(root, "runs")));
            store.Fallback["A"] = "oem1.inf";
            store.Calls.Clear();
            new Installer(store, null, null).Undo(dir);
            Assert.Contains("delete oem50.inf", store.Calls);
            Assert.Equal("oem1.inf", store.Drivers["A"]);
        }

        [Fact]
        public void An_install_that_stops_with_an_error_still_records_the_package_it_added()
        {
            var store = OneDevice();
            store.Adding = () => { throw new InvalidOperationException("pnputil stopped"); };
            var item = Assert.Single(Installer.Load(RunOne(store, "r")).Installs);
            Assert.Equal("failed", item.Result);
            Assert.Equal(new[] { "oem50.inf" }, item.NewPublishedNames);
        }

        [Fact]
        public void Undo_leaves_a_package_that_another_program_added_during_the_run()
        {
            var store = OneDevice();
            store.Adding = () => { store.Oem.Add("oem90.inf"); store.Infs["oem90.inf"] = new byte[] { 1 }; };
            string dir = RunOne(store, "r");
            Assert.Equal(new[] { "oem50.inf" }, Installer.Load(dir).Installs[0].NewPublishedNames);
        }

        [Fact]
        public void Undo_leaves_a_driver_that_came_after_the_run()
        {
            var store = OneDevice();
            string dir = RunOne(store, "r");
            store.Drivers["A"] = "oem77.inf";
            var undone = new Installer(store, null, null).Undo(dir);
            Assert.Equal("oem77.inf", store.Drivers["A"]);
            Assert.Contains(undone.UndoNotes, n => n.StartsWith("left Dev A on oem77.inf"));
        }

        [Fact]
        public void A_second_run_that_changed_nothing_does_not_hide_the_first_from_undo()
        {
            var store = OneDevice();
            string first = RunOne(store, "20260101-000000");
            store.Existing["a.inf"] = "oem50.inf";
            RunOne(store, "20260101-000100");
            Assert.Equal(first, Installer.LastRun(Path.Combine(root, "runs")));
        }

        [Fact]
        public void Undo_that_needs_a_restart_is_not_a_failure()
        {
            var store = OneDevice();
            string dir = RunOne(store, "r");
            store.DeleteExit = 3010;
            var undone = new Installer(store, null, null).Undo(dir);
            Assert.True(undone.RestartNeeded);
            Assert.DoesNotContain(undone.UndoNotes, n => n.StartsWith("could not"));
        }

        [Fact]
        public void Undo_refuses_a_record_with_a_name_that_is_no_driver_package()
        {
            string dir = Path.Combine(root, "run");
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "run.json"), "{\"Backups\":[],\"Installs\":[{\"NewPublishedNames\":[\"oem5.inf /force\"]}]}");
            var store = new FakeStore();
            Assert.Throws<InvalidDataException>(() => new Installer(store, null, null).Undo(dir));
            Assert.Empty(store.Calls);
        }

        [Fact]
        public void A_folder_that_a_normal_user_owns_is_not_trusted()
        {
            Directory.CreateDirectory(root);
            var acl = Directory.GetAccessControl(root);
            acl.SetOwner(System.Security.Principal.WindowsIdentity.GetCurrent().User);
            Directory.SetAccessControl(root, acl);
            Assert.Contains(root, Assert.Throws<UnauthorizedAccessException>(() => AdminFolder.Check(root)).Message);
            AdminFolder.Check(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)); // Windows' own
        }

        [Fact]
        public void When_the_time_is_up_no_other_package_starts()
        {
            var store = new FakeStore();
            var installer = new Installer(store, new FakeExtractor(), null) { StopNow = () => store.Oem.Contains("oem50.inf") };
            var run = installer.Run(new List<Decision> { Dec("A", Verdict.Install, "a.inf"), Dec("B", Verdict.Install, "b.inf") }, Path.Combine(root, "run"), "packs");
            Assert.Single(run.Installs);
            Assert.Equal(1, run.NotReached);
        }

        private sealed class ThrowingExtractor : IPackExtractor
        {
            public string ExtractInfFolder(string pack, string infPath, string outDir) { throw new FileNotFoundException("pack not found"); }
        }
    }
}
