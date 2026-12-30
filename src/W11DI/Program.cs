using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Install;
using W11DI.Matching;
using W11DI.Report;
using W11DI.Selection;

namespace W11DI
{
    /// <summary>
    /// W11DI - Windows 11 driver installer. Reads SDI/SDIO driver packs (7z), picks carefully, installs with pnputil.
    /// This first build has the engine and the dry run; installing and the window come next.
    /// Exit codes: 0 done, 1 some failed, 2 could not run, 3010 done and a restart is needed.
    /// </summary>
    public static class Program
    {
        public const int ExitOk = 0, ExitSomeFailed = 1, ExitCouldNotRun = 2, ExitRestart = 3010;

        public static int Main(string[] args)
        {
            try
            {
                return Run(Args.Parse(args));
            }
            catch (ArgumentException ex)
            {
                Console.Error.WriteLine("W11DI: " + ex.Message);
                Console.Error.WriteLine("Run W11DI -Help for the switches.");
                return ExitCouldNotRun;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("W11DI: " + ex);
                return ExitCouldNotRun;
            }
        }

        /// <summary>Every switch of the console program. Another one stops it: a misspelled -DryRun must never install.</summary>
        public static readonly string[] Switches =
        {
            "Help", "Undo", "Run", "RunsDir", "Packs", "Index", "Force", "SevenZip", "DryRun", "Headless", "Mode", "Report", "Device", "All", "StopAfter",
        };

        /// <summary>
        /// The switches that mean nothing without a value. An empty -Device (in PowerShell: an empty variable) must not
        /// become "all devices".
        /// </summary>
        public static readonly string[] SwitchesWithValue = { "Run", "RunsDir", "Packs", "SevenZip", "Mode", "Report", "Device", "StopAfter" };

        private static int Run(Args a)
        {
            var clock = Stopwatch.StartNew();
            a.RequireKnown(Switches);
            a.RequireValues(SwitchesWithValue);
            if (a.Has("Help") || a.Count == 0) { PrintHelp(); return ExitOk; }
            if (a.Has("Undo"))
            {
                if (a.Has("DryRun")) throw new ArgumentException("-Undo has no dry run. Nothing was done.");
                return RunUndo(a);
            }
            int minutes = 0;
            if (a.Has("StopAfter") && (!int.TryParse(a.Get("StopAfter"), NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes == 0))
                throw new ArgumentException("-StopAfter must be a number of minutes.");

            string packs = a.Get("Packs");
            if (string.IsNullOrEmpty(packs)) throw new ArgumentException("-Packs <folder with the .7z driver packs> is required.");
            if (!Directory.Exists(packs)) throw new ArgumentException("pack folder not found: " + packs);
            packs = Path.GetFullPath(packs);

            Mode mode = Mode.Default;
            string modeText = a.Get("Mode");
            if (!string.IsNullOrEmpty(modeText) && !Enum.TryParse(modeText, true, out mode))
                throw new ArgumentException("-Mode must be Default or Missing.");

            if (a.Has("Index"))
            {
                var sz = SevenZip.Find(a.Get("SevenZip"));
                if (sz == null) throw new ArgumentException("7z.exe not found; give its path with -SevenZip.");
                Console.WriteLine("7-Zip: " + sz.Exe);
                int n = new PackIndexer(sz, Console.WriteLine).IndexFolder(packs, a.Has("Force"));
                Console.WriteLine(n + " pack(s) indexed.");
                if (!a.Has("DryRun") && !a.Has("Headless")) return ExitOk;
            }

            bool dryRun = a.Has("DryRun");
            bool headless = a.Has("Headless");
            if (!dryRun && !headless)
                throw new ArgumentException("say what to do: -Index, -DryRun, -Headless or -Undo.");
            if (headless && !dryRun && !PnpUtilStore.IsElevated())
            {
                Console.Error.WriteLine("W11DI: installing drivers needs an administrator prompt.");
                return ExitCouldNotRun;
            }
            SevenZip sevenZip = null;
            if (headless && !dryRun)
            {
                sevenZip = SevenZip.Find(a.Get("SevenZip"));
                if (sevenZip == null) throw new ArgumentException("7z.exe not found; give its path with -SevenZip.");
            }

            var os = OsInfo.Current();
            var index = DriverIndex.LoadFolder(packs, os);
            if (index.PackCount == 0)
            {
                Console.Error.WriteLine("W11DI: no index found next to the packs. Run with -Index first.");
                return ExitCouldNotRun;
            }
            var unindexed = new List<string>();
            foreach (var p in PackIndexer.FindPacks(packs))
                if (!IndexStore.IsCurrent(p)) unindexed.Add(Path.GetFileName(p));

            var devices = DeviceScanner.Scan();
            var allDevices = devices; // also with -Device: Windows puts a package on every device it fits
            string only = a.Get("Device");
            if (!string.IsNullOrEmpty(only))
                devices = devices.FindAll(x => x.Id.Equals(only, StringComparison.OrdinalIgnoreCase));
            var report = new ReportRoot
            {
                ToolVersion = typeof(Program).Assembly.GetName().Version.ToString(3),
                Generated = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                Windows = os.ToString(), Mode = mode.ToString(), DryRun = dryRun, Packs = packs,
                IndexedIds = index.EntryCount,
            };

            Console.WriteLine(dryRun ? "W11DI dry run - nothing is installed." : "W11DI headless install.");
            Console.WriteLine(os + " | " + devices.Count + " devices | " + index.PackCount + " packs, "
                              + index.EntryCount + " hardware IDs that apply | mode " + mode);
            foreach (var u in unindexed) Console.WriteLine("  not used, because it has no index or changed since: " + u);
            Console.WriteLine();

            bool all = a.Has("All");
            var decisions = new List<Decision>();
            foreach (var d in devices)
            {
                var dec = Matcher.Decide(d, index, mode);
                decisions.Add(dec);
                report.Devices.Add(ReportWriter.ToReport(dec));
                if (dec.Ticked) report.Ticked++;
                if (dec.Verdict == Verdict.Warn) report.Warnings++;
                if (all || dec.Verdict != Verdict.None || d.MissingDriver) PrintDecision(dec);
            }
            // A core device is never changed headless, also not as a side effect of another device's package.
            Func<DriverEntry, List<Device>> fitting = e => Matcher.DevicesFitting(e, allDevices, index);
            var held = SelectionRules.HeldBackHeadless(decisions, fitting);
            foreach (var h in held)
            {
                Console.WriteLine("  held back   " + h.Key.Device.Name + " (its driver package would also change core device " + h.Value.Name + ")");
                var rd = report.Devices[decisions.IndexOf(h.Key)];
                rd.Ticked = false;
                rd.Result = "held back";
                report.Ticked--;
            }
            Console.WriteLine();
            Console.WriteLine(report.Ticked + (dryRun ? " would be installed, " : " to install, ") + report.Warnings + " core-device warnings.");

            int exit = ExitOk;
            if (!dryRun && report.Ticked > 0)
            {
                using var turn = AdminFolder.TakeTurn();
                string runDir = Installer.NewRunDir(a.Get("RunsDir") ?? Installer.DefaultRunsDir);
                Console.WriteLine("Run folder (log and backup): " + runDir);
                var installer = new Installer(new PnpUtilStore(), new SevenZipExtractor(sevenZip, packs), s => Console.WriteLine("  " + s));
                if (minutes > 0) installer.StopNow = () => clock.Elapsed.TotalMinutes >= minutes;
                var toRun = decisions.FindAll(d => !held.ContainsKey(d));
                var run = installer.Run(toRun, runDir, packs, fitting);
                report.RunFolder = runDir;
                foreach (var rd in report.Devices.FindAll(r => r.Ticked))
                {
                    var item = run.Installs.Find(i => i.DeviceIds.Contains(rd.DeviceId));
                    rd.Result = item == null ? "not installed" : item.Result;
                }
                exit = run.Failed > 0 || run.NotReached > 0 ? ExitSomeFailed : run.RestartNeeded ? ExitRestart : ExitOk;
                Console.WriteLine(run.Installs.Count + " driver package(s) handled, " + run.Failed + " failed"
                                  + (run.NotReached > 0 ? ", " + run.NotReached + " not reached before the time was up" : "")
                                  + (run.RestartNeeded ? ", restart needed." : "."));
                Console.WriteLine("Undo with: W11DI -Undo");
            }

            string reportPath = a.Get("Report");
            if (!string.IsNullOrEmpty(reportPath))
            {
                try
                {
                    ReportWriter.Write(report, reportPath);
                    Console.WriteLine("Report: " + Path.GetFullPath(reportPath));
                }
                catch (Exception ex) when (report.RunFolder != null)
                {
                    // The drivers are in: the exit code tells about them, not about the report.
                    Console.Error.WriteLine("W11DI: could not write the report: " + ex.Message);
                }
            }
            return exit;
        }

        private static int RunUndo(Args a)
        {
            if (!PnpUtilStore.IsElevated())
            {
                Console.Error.WriteLine("W11DI: undo needs an administrator prompt.");
                return ExitCouldNotRun;
            }
            using var turn = AdminFolder.TakeTurn();
            string runDir = a.Get("Run");
            if (string.IsNullOrEmpty(runDir)) runDir = Installer.LastRun(a.Get("RunsDir") ?? Installer.DefaultRunsDir);
            if (runDir == null) { Console.WriteLine("Nothing to undo: no install run found that changed a driver."); return ExitOk; }
            Console.WriteLine("Undoing run " + runDir);
            var run = new Installer(new PnpUtilStore(), null, s => Console.WriteLine("  " + s)).Undo(runDir);
            int problems = run.UndoNotes.FindAll(n => n.StartsWith("could not", StringComparison.Ordinal)).Count;
            Console.WriteLine(problems == 0 ? "Undone." : "Undone with " + problems + " problem(s); see run.json.");
            if (run.RestartNeeded) Console.WriteLine("Restart Windows to finish.");
            return problems > 0 ? ExitSomeFailed : run.RestartNeeded ? ExitRestart : ExitOk;
        }

        private static void PrintDecision(Decision d)
        {
            string box = d.Ticked ? "[x]" : "[ ]";
            string tag = d.Verdict == Verdict.None ? "" : d.Verdict.ToString().ToUpperInvariant();
            Console.WriteLine(box + " " + tag.PadRight(8) + d.Device.Name + "  (" + d.Device.Class + ")");
            var c = d.Device.Current;
            string now = d.Device.MissingDriver ? "no driver (problem " + d.Device.ErrorCode + ")"
                : c == null ? "-" : c.Provider + " " + c.Version + " " + Date(c.Date) + " " + c.InfName;
            Console.WriteLine("      now:  " + now);
            if (d.Best != null)
            {
                var e = d.Best.Entry;
                Console.WriteLine("      new:  " + e.Provider + " " + e.Version + " " + e.DateText + "  " + e.Pack + "\\" + e.InfPath
                                  + (e.InForcedFolder ? "  (SDI 'FORCED' folder)" : ""));
                Console.WriteLine("      via:  " + d.Best.MatchedId + (d.Best.Exact ? " (exact)" : " (loose)")
                                  + "  target " + (e.Decoration.Length == 0 ? "-" : e.Decoration));
            }
            Console.WriteLine("      why:  " + d.Reason);
        }

        private static string Date(DateTime d)
        {
            return d == DateTime.MinValue ? "" : d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private static void PrintHelp()
        {
            Console.WriteLine(@"W11DI - Windows 11 driver installer (reads SDI/SDIO driver packs)

  W11DI -Packs <folder> -Index [-Force] [-SevenZip <7z.exe>]
      Build the index next to the packs (folder W11DI-index). Unchanged packs are skipped (-Force: index them again).

  W11DI -Packs <folder> -DryRun [-Mode Default|Missing] [-Report <file.json>] [-All]
      Show what W11DI would install and why. Installs nothing. -All also lists the devices with nothing to do.
      Default: missing drivers, plus upgrades for devices that are not core devices,
               when the match is exact and the driver is made for Windows 10/11.
      Missing: missing drivers only.
      A core device (USB, storage, chipset/system, keyboard, mouse ...) that has a working driver is never ticked.

  W11DI -Packs <folder> -Headless [-Mode Default|Missing] [-Report <file.json>] [-Device <device id>]
                 [-RunsDir <folder>] [-SevenZip <7z.exe>] [-StopAfter <minutes>]
      Install the ticked drivers, without a question. Needs an administrator prompt.
      WARNING: run -DryRun first and read the list. A wrong driver can stop a device, or stop Windows from starting.
      W11DI first saves a copy of each third-party driver that these devices use now. It does not copy Windows' own
      drivers, and it does not make a restore point.
      The log and the copies go to C:\ProgramData\W11DI\runs\<time> (-RunsDir: another folder).
      -Device ticks at most one device (the full device instance ID). The same driver package can also change other
      devices. W11DI backs these up too, and holds the package back when one of them is a core device.
      -StopAfter starts no other driver package when so many minutes have gone since the start (exit code 1). It never stops
      in the middle of one.

  W11DI -Undo [-Run <run folder>] [-RunsDir <folder>]
      Undo the newest install run that changed a driver and is not undone yet. Starts at once, without a question. Needs an administrator
      prompt. Removes the driver packages that the run added, adds the saved drivers again, and checks the devices.
      It works only while Windows starts. W11DI can undo each run one time only.
      -Run names one run. Give -RunsDir when the install run had it.

  Exit codes: 0 done, 1 some failed, 2 could not run, 3010 done and a restart is needed.");
        }
    }

    /// <summary>Switches in the PowerShell style: -Name value, or -Flag on its own. Names ignore case.</summary>
    public sealed class Args
    {
        private readonly Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public int Count { get { return values.Count; } }

        public static Args Parse(string[] argv)
        {
            var a = new Args();
            for (int i = 0; i < argv.Length; i++)
            {
                string s = argv[i];
                if (!(s.StartsWith("-", StringComparison.Ordinal) || s.StartsWith("/", StringComparison.Ordinal)) || s.Length < 2)
                    throw new ArgumentException("unexpected argument: " + s);
                string name = s.TrimStart('-', '/');
                string val = "";
                if (i + 1 < argv.Length && !argv[i + 1].StartsWith("-", StringComparison.Ordinal)) val = argv[++i];
                a.values[name] = val;
            }
            return a;
        }

        /// <summary>Throws when a switch is not one of <paramref name="known"/>.</summary>
        public void RequireKnown(IEnumerable<string> known)
        {
            var set = new HashSet<string>(known, StringComparer.OrdinalIgnoreCase);
            foreach (var name in values.Keys)
                if (!set.Contains(name)) throw new ArgumentException("unknown switch: -" + name + ". Nothing was done.");
        }

        /// <summary>Throws when one of <paramref name="names"/> is there without a value.</summary>
        public void RequireValues(IEnumerable<string> names)
        {
            foreach (var name in names)
                if (Has(name) && Get(name).Trim().Length == 0) throw new ArgumentException("-" + name + " needs a value. Nothing was done.");
        }

        public bool Has(string name) { return values.ContainsKey(name); }

        public string Get(string name)
        {
            string v;
            return values.TryGetValue(name, out v) ? v : null;
        }
    }
}
