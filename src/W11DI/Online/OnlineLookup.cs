using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;

namespace W11DI.Online
{
    /// <summary>
    /// Asks every source at the same time. It only reads lists: no driver is downloaded here. When a source
    /// fails, or the person stops the lookup, what was found until then still counts and the result names the source.
    /// </summary>
    public static class OnlineLookup
    {
        /// <param name="report">Gets the source and what it does now; called from several threads.</param>
        public static OnlineResult Run(IList<Device> devices, OsInfo os, SevenZip sevenZip, Action<string, string> report, CancellationToken stop)
        {
            var gate = new object();
            var found = new List<DriverEntry>();
            var problems = new Dictionary<string, string>();   // a source leaves this list when it is done
            NewerBios bios = null;
            var pc = Machine.Read();
            var tasks = new List<Task>();
            Action<string, Action<Action<IEnumerable<DriverEntry>>, Action<string>>> ask = (source, find) =>
            {
                lock (gate) problems[source] = "stopped";
                tasks.Add(Task.Run(() =>
                {
                    var packages = new HashSet<OnlinePackage>();
                    try
                    {
                        find(entries =>
                        {
                            foreach (var e in entries)
                            {
                                // The sources were asked for this Windows. The INF, read after the download, has the last word.
                                e.Decoration = "NT" + os.Arch + ".10.0";
                                packages.Add(e.Online);
                                lock (gate) found.Add(e);
                            }
                        }, text => report(source, text));
                        lock (gate) problems.Remove(source);
                        report(source, "done, " + packages.Count + (packages.Count == 1 ? " package" : " packages"));
                    }
                    catch (Exception ex) when (!stop.IsCancellationRequested)
                    {
                        lock (gate) problems[source] = ex.GetBaseException().Message;
                        report(source, "no full answer");
                    }
                }));
            };

            if (pc.Maker.Length > 0)
                ask(pc.Maker, (add, say) =>
                {
                    var maker = new MakerSource(pc, os, sevenZip, say, stop);
                    maker.Find();
                    lock (gate) bios = maker.Bios;
                    add(maker.Entries);
                });
            ask(NvidiaSource.Name, (add, say) => add(NvidiaSource.Find(devices, pc.Laptop, os, say, stop)));
            ask(MicrosoftSource.UpdateName, (add, say) => MicrosoftSource.WindowsUpdate(os, add, say, stop));
            ask(MicrosoftSource.CatalogueName, (add, say) => MicrosoftSource.Catalogue(devices, os, add, say, stop));
            // Windows Update cannot be interrupted, so a stop does not wait for the tasks.
            Task.WaitAny(Task.WhenAll(tasks), Task.Delay(Timeout.Infinite, stop));

            lock (gate)
            {
                var result = new OnlineResult { Bios = bios };
                // Windows Update takes its drivers from the catalogue: show such a driver one time.
                var offered = new HashSet<string>(found.Where(e => e.Online.Source == MicrosoftSource.UpdateName).Select(e => e.Online.UpdateId));
                result.Entries.AddRange(found.Where(e => e.Online.Source != MicrosoftSource.CatalogueName || !offered.Contains(e.Online.UpdateId)));
                result.Failures.AddRange(problems.Select(p => p.Key + ": " + p.Value));
                return result;
            }
        }
    }
}
