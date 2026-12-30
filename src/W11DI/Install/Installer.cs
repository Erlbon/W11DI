using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Xml;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Matching;

namespace W11DI.Install
{
    [DataContract]
    public sealed class RunLog
    {
        [DataMember(Order = 1)] public string Started;
        [DataMember(Order = 2)] public string Finished;
        [DataMember(Order = 3)] public string Packs;
        [DataMember(Order = 4)] public List<BackupItem> Backups = new List<BackupItem>();
        [DataMember(Order = 5)] public List<InstallItem> Installs = new List<InstallItem>();
        [DataMember(Order = 6)] public bool RestartNeeded;
        [DataMember(Order = 7)] public int Failed;
        [DataMember(Order = 8, EmitDefaultValue = false)] public string Undone;
        [DataMember(Order = 9, EmitDefaultValue = false)] public List<string> UndoNotes;
        [DataMember(Order = 10, EmitDefaultValue = false)] public int NotReached;  // packages left when the time was up
    }

    [DataContract]
    public sealed class BackupItem
    {
        [DataMember(Order = 1)] public string PublishedName;  // oemNN.inf that was in use before
        [DataMember(Order = 2)] public string Folder;         // where pnputil /export-driver put it
        [DataMember(Order = 3)] public bool Ok;
        [DataMember(Order = 4, EmitDefaultValue = false)] public string Output;
    }

    [DataContract]
    public sealed class InstallItem
    {
        [DataMember(Order = 1)] public string Pack;
        [DataMember(Order = 2)] public string Inf;
        [DataMember(Order = 3)] public List<string> DeviceIds = new List<string>();
        [DataMember(Order = 4)] public List<string> DeviceNames = new List<string>();
        [DataMember(Order = 5)] public int ExitCode;
        [DataMember(Order = 6)] public string Result;               // started, installed, restart, added-not-used, failed
        [DataMember(Order = 7)] public List<string> NewPublishedNames = new List<string>(); // what undo removes
        [DataMember(Order = 8, EmitDefaultValue = false)] public string Output;
        /// <summary>Every device this package may change: the ticked ones and the others it fits, with their drivers before and after.</summary>
        [DataMember(Order = 9)] public List<DeviceChange> Devices = new List<DeviceChange>();
        // Written before the install starts: with these, undo finds the package also when the run was cut off.
        [DataMember(Order = 10, EmitDefaultValue = false)] public List<string> StoreBefore;
        [DataMember(Order = 11, EmitDefaultValue = false)] public List<string> InfHashes;
    }

    [DataContract]
    public sealed class DeviceChange
    {
        [DataMember(Order = 1)] public string Id;
        [DataMember(Order = 2)] public string Name;
        [DataMember(Order = 3)] public string HardwareId;   // the most specific one; undo forces the old driver back by it
        [DataMember(Order = 4)] public bool Ticked;         // false: not ticked, but the package fits it too
        [DataMember(Order = 5)] public bool Core;
        [DataMember(Order = 6, EmitDefaultValue = false)] public string Before;  // published name before the run
        [DataMember(Order = 7, EmitDefaultValue = false)] public string After;   // published name right after the install

        public bool Changed
        {
            get { return Before != null && After != null && !string.Equals(Before, After, StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>
    /// Installs ticked decisions: backs up the drivers in use, unpacks only each chosen driver's folder,
    /// adds it with pnputil and records what came into the store so "Undo last run" can take it out again.
    /// </summary>
    public sealed class Installer
    {
        private readonly IDriverStore store;
        private readonly IPackExtractor extractor;
        private readonly Action<string> log;

        /// <summary>Called before each driver package is unpacked and added (the window shows "installing" on its rows).</summary>
        public Action<InstallItem> ItemStarting;
        /// <summary>Called after each driver package, with its Result filled in.</summary>
        public Action<InstallItem> ItemFinished;
        /// <summary>Optional: asked before each driver package. True ends the run there, so it never stops inside a package.</summary>
        public Func<bool> StopNow;

        public Installer(IDriverStore store, IPackExtractor extractor, Action<string> log)
        {
            this.store = store;
            this.extractor = extractor;
            this.log = log ?? (s => { });
        }

        public static string DefaultRunsDir
        {
            get { return Path.Combine(AdminFolder.Root, "runs"); }
        }

        public static string NewRunDir(string runsDir)
        {
            string name = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            if (AdminFolder.Holds(runsDir)) AdminFolder.Open("runs");
            string dir = Path.Combine(runsDir, name);
            for (int i = 2; Directory.Exists(dir); i++) dir = Path.Combine(runsDir, name + "-" + i);
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <param name="fitting">
        /// Optional: the devices a driver package fits (Matcher.DevicesFitting). Windows puts a package on all of them, so they
        /// are backed up and recorded too, and undo can put them back.
        /// </param>
        public RunLog Run(IList<Decision> decisions, string runDir, string packsLabel, Func<DriverEntry, List<Device>> fitting = null)
        {
            var run = new RunLog { Started = Now(), Packs = packsLabel };
            var ticked = new List<Decision>();
            foreach (var d in decisions)
                if (d.Verdict == Verdict.Install && d.Best != null) ticked.Add(d); // core warnings and offers are never installed here
            Save(run, runDir);

            // 1. One install per driver package, however many devices it serves; plus the devices it fits without a tick.
            var groups = new Dictionary<string, InstallItem>(StringComparer.OrdinalIgnoreCase);
            var entries = new Dictionary<InstallItem, DriverEntry>();
            var order = new List<InstallItem>();
            var tickedIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in ticked)
            {
                var e = d.Best.Entry;
                InstallItem item;
                if (!groups.TryGetValue(e.Key, out item))
                {
                    item = new InstallItem { Pack = e.Pack, Inf = e.InfPath };
                    groups[e.Key] = item;
                    entries[item] = e;
                    order.Add(item);
                }
                item.DeviceIds.Add(d.Device.Id);
                item.DeviceNames.Add(d.Device.Name);
                item.Devices.Add(Change(d.Device, true));
                tickedIds.Add(d.Device.Id);
            }
            if (fitting != null)
            {
                foreach (var item in order)
                    foreach (var dev in fitting(entries[item]) ?? new List<Device>())
                        if (!tickedIds.Contains(dev.Id) && !item.Devices.Exists(c => string.Equals(c.Id, dev.Id, StringComparison.OrdinalIgnoreCase)))
                            item.Devices.Add(Change(dev, false));
            }

            // 2. Back up every third-party driver package that a device about to change uses now.
            var backedUp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in order)
            {
                foreach (var c in item.Devices)
                {
                    string pub = c.Before;
                    if (string.IsNullOrEmpty(pub) || !pub.StartsWith("oem", StringComparison.OrdinalIgnoreCase) || !backedUp.Add(pub)) continue;
                    string folder = Path.Combine(runDir, "backup", Path.GetFileNameWithoutExtension(pub));
                    string output;
                    int code = store.Export(pub, folder, out output);
                    run.Backups.Add(new BackupItem { PublishedName = pub, Folder = folder, Ok = code == 0, Output = code == 0 ? null : output });
                    log((code == 0 ? "backed up   " : "BACKUP FAILED ") + pub);
                    Save(run, runDir);
                }
            }
            // A package that would change a device whose current driver could not be backed up is not installed at all:
            // Windows would put it on that device too.
            var failedBackups = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var b in run.Backups) if (!b.Ok) failedBackups.Add(b.PublishedName);
            order = order.FindAll(item =>
            {
                var bad = item.Devices.Find(c => c.Before != null && failedBackups.Contains(c.Before));
                if (bad == null) return true;
                log("skipped     " + item.Pack + "\\" + item.Inf + " (" + bad.Name + ": its current driver could not be backed up)");
                return false;
            });

            string tmpRoot = Path.Combine(Path.GetTempPath(), "W11DI", "install-" + Guid.NewGuid().ToString("N"));
            try
            {
                int n = 0;
                foreach (var item in order)
                {
                    if (StopNow != null && StopNow())
                    {
                        run.NotReached = order.Count - n;
                        log("stopped     time is up: " + run.NotReached + " driver package(s) not installed");
                        break;
                    }
                    n++;
                    item.Result = "started";
                    run.Installs.Add(item);
                    if (ItemStarting != null) ItemStarting(item);
                    string output = "";
                    try
                    {
                        string inf = extractor.ExtractInfFolder(item.Pack, item.Inf, Path.Combine(tmpRoot, n.ToString(CultureInfo.InvariantCulture)));
                        item.StoreBefore = store.OemInfs().ToList();
                        // All INFs of the package: an INF can bring others along (CopyINF).
                        item.InfHashes = Directory.GetFiles(Path.GetDirectoryName(inf), "*.inf", SearchOption.AllDirectories).Select(f => Hash(File.ReadAllBytes(f))).Distinct().ToList();
                        Save(run, runDir);
                        item.ExitCode = store.AddAndInstall(inf, out output);
                    }
                    catch (Exception ex)
                    {
                        item.ExitCode = -1;
                        output = ex.Message;
                    }
                    if (item.StoreBefore != null) item.NewPublishedNames = Added(item);
                    item.Result = item.ExitCode == PnpExit.Ok ? "installed"
                                : item.ExitCode == PnpExit.RestartNeeded ? "restart"
                                : item.ExitCode == PnpExit.NoDevicesUpdated ? "added-not-used"
                                : "failed";
                    if (!PnpExit.Succeeded(item.ExitCode)) { run.Failed++; item.Output = output; }
                    if (item.ExitCode == PnpExit.RestartNeeded) run.RestartNeeded = true;
                    log(item.Result.PadRight(12) + item.Pack + "\\" + item.Inf + "  (" + string.Join(", ", item.DeviceNames) + ")");
                    item.StoreBefore = null;
                    foreach (var c in item.Devices)
                    {
                        c.After = store.DriverOf(c.Id);
                        if (!c.Ticked && c.Changed) log("  also changed  " + c.Name + ": " + c.Before + " -> " + c.After);
                    }
                    Save(run, runDir);
                    if (ItemFinished != null) ItemFinished(item);
                }
            }
            finally
            {
                DeleteTree(tmpRoot);
            }
            run.Finished = Now();
            Save(run, runDir);
            return run;
        }

        /// <summary>
        /// Takes a run back out: removes the driver packages it added (devices fall back to the best driver left),
        /// puts the backed-up packages back, and asks Windows to look at the devices again.
        /// </summary>
        public RunLog Undo(string runDir)
        {
            if (AdminFolder.Holds(runDir)) AdminFolder.CheckTree(runDir);
            var run = Load(runDir);
            if (run == null) throw new InvalidOperationException("no run.json in " + runDir);
            if (run.Undone != null) throw new InvalidOperationException("this run was already undone on " + run.Undone);
            foreach (var item in run.Installs.Where(i => i.Result == "started")) FindWhatACutOffInstallDid(item);
            foreach (var name in run.Installs.SelectMany(i => i.NewPublishedNames).Concat(run.Backups.Select(b => b.PublishedName)))
                if (!Regex.IsMatch(name ?? "", @"^oem\d+\.inf\z", RegexOptions.IgnoreCase))
                    throw new InvalidDataException("run.json names a driver package that W11DI cannot have recorded: " + name + ". Nothing was done.");

            var changes = run.Installs.SelectMany(i => i.Devices ?? new List<DeviceChange>()).Where(c => c.Changed).ToList();
            // A device that runs neither its old driver nor the run's: something else changed it later, and that stays.
            var changedLater = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var device in changes.GroupBy(c => c.Id, StringComparer.OrdinalIgnoreCase))
            {
                string now = store.DriverOf(device.Key);
                if (now != null && !device.Any(c => Same(now, c.Before) || Same(now, c.After))) changedLater.Add(device.Key);
            }

            run.RestartNeeded = false; // from here on: does the undo need one
            var notes = new List<string>();
            for (int i = run.Installs.Count - 1; i >= 0; i--)
            {
                foreach (var pub in run.Installs[i].NewPublishedNames)
                {
                    string output;
                    int code = store.Delete(pub, out output);
                    bool restart = code == PnpExit.RestartNeeded;
                    if (restart) run.RestartNeeded = true;
                    Note(notes, (code == 0 || restart ? "removed " : "could not remove (exit " + code + ") ") + pub + (restart ? ", restart needed" : ""));
                }
            }
            foreach (var b in run.Backups)
            {
                if (!b.Ok) continue;
                foreach (var inf in BackupInfs(runDir, b.PublishedName))
                {
                    string output;
                    int code = store.AddAndInstall(inf, out output);
                    if (code == PnpExit.RestartNeeded) run.RestartNeeded = true;
                    // Back in the store says nothing about the device: Windows may keep a higher-ranked driver (exit 259).
                    Note(notes, (PnpExit.Succeeded(code) ? "re-added to the store: " : "could not re-add (exit " + code + ") ") + b.PublishedName);
                }
            }
            string scanOut;
            store.ScanDevices(out scanOut);

            // Check every device the run changed; put the old driver back by force where Windows kept the new one
            // (live test 2026-11-29: the new package was in the store before the run, so nothing was removed and the device stayed on it).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in changes)
            {
                if (!seen.Add(c.Id)) continue;
                string now = store.DriverOf(c.Id);
                if (Same(now, c.Before)) { Note(notes, "back on " + c.Before + ": " + c.Name); continue; }
                if (changedLater.Contains(c.Id))
                {
                    Note(notes, "left " + c.Name + " on " + (now ?? "no driver") + ": another program changed its driver after this run");
                    continue;
                }
                string inf = OldInf(run, runDir, c.Before);
                if (inf == null || string.IsNullOrEmpty(c.HardwareId))
                {
                    Note(notes, "could not put " + c.Name + " back on " + c.Before + " (" + (inf == null ? "no copy of it" : "no hardware ID")
                                + "): it is on " + (now ?? "no driver"));
                    continue;
                }
                string output;
                int code = store.ForceOnDevice(c.HardwareId, inf, out output);
                if (code == PnpExit.RestartNeeded) run.RestartNeeded = true;
                now = store.DriverOf(c.Id);
                if (Same(now, c.Before)) Note(notes, "put back on " + c.Before + " (forced): " + c.Name + (code == PnpExit.RestartNeeded ? ", restart needed" : ""));
                else Note(notes, "could not put " + c.Name + " back on " + c.Before + " (exit " + code + "): it is on " + (now ?? "no driver"));
            }
            run.Undone = Now();
            run.UndoNotes = notes;
            Save(run, runDir);
            return run;
        }

        private void Note(List<string> notes, string s) { notes.Add(s); log(s); }

        private static bool Same(string a, string b) { return a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>
        /// The published names that this package added. Recognized by the content of the INF, which Windows copies unchanged:
        /// Windows Update can add its own drivers at the same time, and undo must leave those alone.
        /// </summary>
        private List<string> Added(InstallItem item)
        {
            var before = new HashSet<string>(item.StoreBefore, StringComparer.OrdinalIgnoreCase);
            return store.OemInfs().Where(name => !before.Contains(name) && IsFrom(item, name)).ToList();
        }

        private bool IsFrom(InstallItem item, string publishedName)
        {
            byte[] inf = store.PublishedInf(publishedName);
            return inf != null && item.InfHashes.Contains(Hash(inf));
        }

        private static string Hash(byte[] inf)
        {
            using (var h = SHA256.Create()) return BitConverter.ToString(h.ComputeHash(inf)).Replace("-", "");
        }

        /// <summary>The PC or W11DI stopped during this install, so its result was never written.</summary>
        private void FindWhatACutOffInstallDid(InstallItem item)
        {
            if (item.StoreBefore == null) return; // it stopped before Windows got the package
            item.NewPublishedNames = Added(item);
            foreach (var c in item.Devices)
            {
                string now = store.DriverOf(c.Id);
                if (now != null && IsFrom(item, now)) c.After = now;
            }
        }

        // Not BackupItem.Folder: undo uses only what is inside the run's own folder.
        private static string[] BackupInfs(string runDir, string publishedName)
        {
            string folder = Path.Combine(runDir, "backup", Path.GetFileNameWithoutExtension(publishedName));
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*.inf", SearchOption.AllDirectories) : new string[0];
        }

        /// <summary>The old driver's INF: the run's backup of it, or the INF Windows keeps (inbox drivers are never removed).</summary>
        private static string OldInf(RunLog run, string runDir, string publishedName)
        {
            if (run.Backups.Any(b => b.Ok && Same(b.PublishedName, publishedName)))
            {
                var infs = BackupInfs(runDir, publishedName);
                if (infs.Length > 0) return infs[0];
            }
            if (publishedName.StartsWith("oem", StringComparison.OrdinalIgnoreCase)) return null; // a third-party one needs the backup
            string inbox = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", publishedName);
            return File.Exists(inbox) ? inbox : null;
        }

        private DeviceChange Change(Device d, bool ticked)
        {
            return new DeviceChange
            {
                Id = d.Id, Name = d.Name, Ticked = ticked, Core = Matcher.IsCore(d),
                HardwareId = d.HardwareIds != null && d.HardwareIds.Length > 0 ? d.HardwareIds[0] : null,
                Before = store.DriverOf(d.Id) ?? (d.Current == null ? null : d.Current.InfName),
            };
        }

        /// <summary>
        /// The newest run that changed something and was not undone, or null. Throws when a newer record cannot be read or
        /// trusted: undoing an older run instead would take out the wrong drivers.
        /// </summary>
        public static string LastRun(string runsDir)
        {
            if (!Directory.Exists(runsDir)) return null;
            if (AdminFolder.Holds(runsDir)) AdminFolder.Check(runsDir);
            var dirs = Directory.GetDirectories(runsDir);
            Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
            for (int i = dirs.Length - 1; i >= 0; i--)
            {
                if (AdminFolder.Holds(dirs[i])) AdminFolder.Check(dirs[i]);
                var r = Load(dirs[i]);
                if (r != null && r.Undone == null && r.Installs.Any(ChangedSomething)) return dirs[i];
            }
            return null;
        }

        private static bool ChangedSomething(InstallItem i)
        {
            return i.Result == "started" || i.NewPublishedNames.Count > 0 || (i.Devices != null && i.Devices.Any(c => c.Changed));
        }

        /// <summary>The record of a run; null when the folder has none. Throws when it is damaged.</summary>
        public static RunLog Load(string runDir)
        {
            string file = Path.Combine(runDir, "run.json");
            if (!File.Exists(file)) file += ".part"; // an older W11DI could stop between deleting the one and renaming the other
            if (!File.Exists(file)) return null;
            RunLog run = null;
            try
            {
                using (var fs = File.OpenRead(file)) run = (RunLog)new DataContractJsonSerializer(typeof(RunLog)).ReadObject(fs);
            }
            catch (Exception ex) when (ex is SerializationException || ex is XmlException) { }
            if (run == null || run.Installs == null || run.Backups == null || run.Installs.Any(i => i.NewPublishedNames == null))
                throw new InvalidDataException("The record of this install run is damaged: " + file + ". W11DI cannot undo it. See docs/undo.md, \"When undo does not help\".");
            return run;
        }

        private static void Save(RunLog run, string runDir)
        {
            Directory.CreateDirectory(runDir);
            string file = Path.Combine(runDir, "run.json");
            string tmp = file + ".part";
            using (var fs = File.Create(tmp))
            using (var w = JsonReaderWriterFactory.CreateJsonWriter(fs, new UTF8Encoding(false), true, true, "  "))
            {
                new DataContractJsonSerializer(typeof(RunLog)).WriteObject(w, run);
                w.Flush();
                fs.Flush(true); // to the disk itself: a bad driver can stop Windows in the next second
            }
            if (File.Exists(file)) File.Replace(tmp, file, null);
            else File.Move(tmp, file);
        }

        private static string Now()
        {
            return DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }

        private static void DeleteTree(string dir)
        {
            for (int i = 0; i < 5; i++)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); return; }
                catch (IOException) { Thread.Sleep(300); }
                catch (UnauthorizedAccessException) { Thread.Sleep(300); }
            }
        }
    }
}
