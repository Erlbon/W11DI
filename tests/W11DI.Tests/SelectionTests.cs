using System;
using System.Collections.Generic;
using System.IO;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Install;
using W11DI.Matching;
using W11DI.Selection;
using Xunit;

namespace W11DI.Tests
{
    public class SelectionTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "W11DI.Tests", Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        private static Candidate Cand(string inf, string version = "2.0")
        {
            var e = new DriverEntry { Pack = "DP_Test", InfPath = "Vendor\\" + inf, HardwareId = "X", Decoration = "NTamd64.10.0",
                                      Provider = "V", Version = version, Signed = true };
            return new Candidate { Entry = e, MatchedId = "PCI\\VEN_1&DEV_2", Exact = true };
        }

        private static Decision Dec(string id, Verdict v, bool core = false, int error = 0, bool withDriver = true)
        {
            var d = new Decision
            {
                Device = new Device { Id = id, Name = "Dev " + id, Class = core ? "USB" : "Net", ErrorCode = error },
                Core = core, Verdict = v, Reason = "engine reason",
                Best = withDriver ? Cand(id + ".inf") : null,
            };
            if (withDriver) d.Alternatives.Add(Cand(id + "-old.inf", "1.5"));
            return d;
        }

        [Fact]
        public void Only_the_engines_picks_start_ticked()
        {
            Assert.True(new Choice(Dec("A", Verdict.Install)).Ticked);
            Assert.False(new Choice(Dec("B", Verdict.Offer)).Ticked);
            Assert.False(new Choice(Dec("C", Verdict.Warn, core: true)).Ticked);
        }

        [Fact]
        public void Default_filter_shows_suggestions_warnings_and_missing_drivers_only()
        {
            var list = new List<Decision>
            {
                Dec("A", Verdict.Install), Dec("B", Verdict.Offer), Dec("C", Verdict.Warn, core: true),
                Dec("D", Verdict.None, withDriver: false),
                Dec("E", Verdict.None, error: 28, withDriver: false),   // missing, nothing found: still shown
            };
            Assert.Equal(4, SelectionRules.Count(list, ListFilter.Suggested));
            Assert.Equal(1, SelectionRules.Count(list, ListFilter.Missing));
            Assert.Equal(5, SelectionRules.Count(list, ListFilter.All));
            Assert.False(SelectionRules.Shows(list[3], ListFilter.Suggested));
        }

        [Fact]
        public void To_run_takes_ticked_rows_with_the_picked_candidate_and_leaves_originals_alone()
        {
            var a = new Choice(Dec("A", Verdict.Install));
            var b = new Choice(Dec("B", Verdict.Offer)) { Ticked = true };
            b.Chosen = b.Candidates[1];
            var c = new Choice(Dec("C", Verdict.Offer));            // not ticked
            var run = SelectionRules.ToRun(new[] { a, b, c });

            Assert.Equal(2, run.Count);
            Assert.All(run, d => Assert.Equal(Verdict.Install, d.Verdict));
            Assert.Equal("Vendor\\B-old.inf", run[1].Best.Entry.InfPath);
            Assert.Contains("ticked by hand", run[1].Reason);
            Assert.Contains("chosen by hand", run[1].Reason);
            Assert.Equal(Verdict.Offer, b.Decision.Verdict);         // original untouched
            Assert.Equal("engine reason", run[0].Reason);
        }

        [Fact]
        public void Core_rows_are_left_out_until_ticked_and_then_listed_for_the_one_confirm()
        {
            var core = new Choice(Dec("U", Verdict.Warn, core: true));
            var net = new Choice(Dec("N", Verdict.Install));
            Assert.Empty(SelectionRules.TickedCore(new[] { core, net }));
            Assert.Single(SelectionRules.ToRun(new[] { core, net }));

            core.Ticked = true;
            Assert.Equal(new[] { core }, SelectionRules.TickedCore(new[] { core, net }));
            var run = SelectionRules.ToRun(new[] { core, net });
            Assert.Equal(2, run.Count);
            Assert.Contains("core device confirmed", run[0].Reason);
        }

        [Fact]
        public void Row_without_a_driver_cannot_be_ticked_or_run()
        {
            var r = new Choice(Dec("E", Verdict.None, error: 28, withDriver: false)) { Ticked = true };
            Assert.False(r.CanTick);
            Assert.Empty(SelectionRules.ToRun(new[] { r }));
        }

        [Fact]
        public void Hand_picked_core_device_goes_through_the_installer()
        {
            // The installer itself only takes Verdict.Install, so a confirmed core row must arrive as one.
            var core = new Choice(Dec("U", Verdict.Warn, core: true)) { Ticked = true };
            var ex = new FakeExtractor();
            var started = new List<string>();
            var finished = new List<string>();
            var inst = new Installer(new FakeStore(), ex, null);
            inst.ItemStarting = i => started.Add(i.Inf);
            inst.ItemFinished = i => finished.Add(i.Result);
            var log = inst.Run(SelectionRules.ToRun(new[] { core }), Path.Combine(root, "run"), "packs");
            Assert.Equal(new[] { "DP_Test\\Vendor\\U.inf" }, ex.Extracted);
            Assert.Equal(new[] { "Vendor\\U.inf" }, started);
            Assert.Equal(new[] { "installed" }, finished);
            Assert.Equal(new[] { "U" }, log.Installs[0].DeviceIds);
        }

        [Fact]
        public void Packs_locator_prefers_the_remembered_folder_then_drivers_next_to_the_exe()
        {
            string exe = Path.Combine(root, "stick");
            string drivers = Path.Combine(exe, "drivers");
            string remembered = Path.Combine(root, "mine");
            Directory.CreateDirectory(drivers);
            Directory.CreateDirectory(remembered);
            Assert.Null(PacksLocator.Resolve(remembered, exe));

            File.WriteAllText(Path.Combine(drivers, "DP_A.7z"), "x");
            Assert.Equal(drivers, PacksLocator.Resolve(remembered, exe));
            Assert.Equal(drivers, PacksLocator.Resolve(null, exe));

            File.WriteAllText(Path.Combine(remembered, "DP_B.7z"), "x");
            Assert.Equal(remembered, PacksLocator.Resolve(remembered, exe));
        }

        [Fact]
        public void Index_status_names_packs_without_a_current_index()
        {
            Directory.CreateDirectory(root);
            Assert.False(IndexStatus.Check(root).Ok);
            Assert.Equal("no packs in this folder", IndexStatus.Check(root).Text);

            string a = Path.Combine(root, "DP_A.7z"), b = Path.Combine(root, "DP_B.7z");
            File.WriteAllText(a, "pack a");
            File.WriteAllText(b, "pack b");
            Assert.Equal("no index yet (2 packs)", IndexStatus.Check(root).Text);

            IndexStore.Write(a, new List<DriverEntry>());
            var s = IndexStatus.Check(root);
            Assert.Equal(new[] { "DP_B.7z" }, s.NotIndexed);

            IndexStore.Write(b, new List<DriverEntry>());
            Assert.True(IndexStatus.Check(root).Ok);
            File.WriteAllText(b, "pack b, changed");
            Assert.False(IndexStatus.Check(root).Ok);
        }

        [Fact]
        public void Only_the_index_of_a_pack_that_is_there_and_unchanged_counts()
        {
            Directory.CreateDirectory(root);
            foreach (var name in new[] { "DP_1", "DP_2", "DP_3" })
            {
                string pack = Path.Combine(root, name + ".7z");
                File.WriteAllText(pack, name);
                IndexStore.Write(pack, new[] { DecorationTests.Row(name, "V\\n.inf", 1, "NTamd64.10.0", "ID") });
            }
            File.Delete(Path.Combine(root, "DP_1.7z"));
            File.WriteAllText(Path.Combine(root, "DP_2.7z"), "changed");
            var idx = DriverIndex.LoadFolder(root, new W11DI.Inf.OsInfo { Build = 26200 });
            Assert.Equal(1, idx.PackCount);
            Assert.Equal("DP_3", Assert.Single(idx.Lookup("ID")).Pack);
        }
    }
}
