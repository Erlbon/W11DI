using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using W11DI.Devices;
using W11DI.Index;
using W11DI.Inf;
using W11DI.Install;
using W11DI.Matching;

namespace W11DI.Online
{
    /// <summary>
    /// Downloads the ticked online drivers, checks each file, unpacks it and reads its INFs. It is also
    /// the installer's extractor: packs still come from the pack folder. Disposing it deletes the downloads.
    /// </summary>
    public sealed class PackageFetcher : IPackExtractor, IDisposable
    {
        private readonly SevenZip sevenZip;
        private readonly string packsDir;
        private readonly string root;
        private int count;
        private readonly Dictionary<string, string> unpacked = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public PackageFetcher(SevenZip sevenZip, string packsDir)
            : this(sevenZip, packsDir, Path.Combine(AdminFolder.Open("downloads"), Guid.NewGuid().ToString("N"))) { }

        internal PackageFetcher(SevenZip sevenZip, string packsDir, string root)
        {
            this.sevenZip = sevenZip; this.packsDir = packsDir; this.root = root;
            Directory.CreateDirectory(root);
        }

        /// <summary>The INFs inside the package, as index rows. Throws with a text for the row when the file is no good.</summary>
        public List<DriverEntry> Fetch(string packName, OnlinePackage p, Action<string> say, Action<long, long> progress, CancellationToken ct)
        {
            string dir = Path.Combine(root, (++count).ToString());
            string file = Download(p, dir, say, progress, ct);
            say("unpacking...");
            string content = Path.Combine(dir, "driver");
            if (p.InnoExtract) RunExtract(file, content, ct);
            else UnpackWithSevenZip(file, content);
            ct.ThrowIfCancellationRequested();
            int infs, failed;
            var entries = PackIndexer.IndexExtracted(packName, content, out infs, out failed);
            if (infs == 0)
            {
                p.CannotUnpack = p.UpdateId == null; // Microsoft's files are not installers
                throw new InvalidOperationException("W11DI cannot unpack this file");
            }
            unpacked[packName] = content;
            return entries;
        }

        /// <summary>Downloads a package and starts its installer. Returns the installer's exit code.</summary>
        public int RunMakersInstaller(OnlinePackage p, Action<string> say, Action<long, long> progress, CancellationToken ct)
        {
            string file = Download(p, Path.Combine(root, "installer"), say, progress, ct);
            say("the maker's installer is running...");
            using (var run = Process.Start(new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(file) }))
            {
                run.WaitForExit();
                return run.ExitCode;
            }
        }

        private static string Download(OnlinePackage p, string dir, Action<string> say, Action<long, long> progress, CancellationToken ct)
        {
            if (p.UpdateId != null) MicrosoftSource.Resolve(p, ct);
            var address = new Uri(p.Url);
            if (p.InnoExtract && p.Sha256 == null) throw new InvalidOperationException("the source gives no checksum for this file");
            if (address.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException("the download address is not secure (https)");
            Directory.CreateDirectory(dir);
            string file = Path.Combine(dir, Path.GetFileName(address.AbsolutePath));
            Web.Download(p.Url, file, progress, ct);
            say("checking the file...");
            string problem = Problem(file, p.Sha256, p.Source);
            if (problem != null) { File.Delete(file); throw new InvalidOperationException(problem); }
            return file;
        }

        /// <summary>Null when the file is what the source published; else the text for the row.</summary>
        internal static string Problem(string file, string sha256, string source)
        {
            if (sha256 != null)
                using (var s = File.OpenRead(file))
                using (var h = SHA256.Create())
                    if (!BitConverter.ToString(h.ComputeHash(s)).Replace("-", "").Equals(sha256, StringComparison.OrdinalIgnoreCase))
                        return "the file is not the one that the source published (checksum)";
            // A cabinet cannot be started: Windows checks the driver's own signature when it installs it. The content decides,
            // because Windows also starts a program that is named .cab.
            if (IsCabinet(file)) return null;
            if (!Authenticode.IsTrusted(file)) return "the file has no valid signature";
            string signer = Authenticode.Signer(file);
            return Authenticode.Fits(signer, source) ? null : "the file is signed by " + signer + ", not by " + source;
        }

        private static bool IsCabinet(string file)
        {
            using (var s = File.OpenRead(file)) return s.ReadByte() == 'M' && s.ReadByte() == 'S' && s.ReadByte() == 'C' && s.ReadByte() == 'F';
        }

        internal void UnpackWithSevenZip(string file, string content)
        {
            string parts = content + "-parts";
            Directory.CreateDirectory(content);
            Directory.CreateDirectory(parts);
            try
            {
                sevenZip.ExtractAll(file, content);
                if (Directory.EnumerateFiles(content, "*.inf", SearchOption.AllDirectories).Any()) return;
                // Dell's packages are programs with the driver in an archive at the end. 7-Zip shows only the program first.
                sevenZip.ExtractParts(file, parts);
                foreach (var archive in Directory.GetFiles(parts).Where(p => p.EndsWith(".7z") || p.EndsWith(".zip")))
                    sevenZip.ExtractAll(archive, Path.Combine(content, Path.GetFileNameWithoutExtension(archive)));
            }
            catch (InvalidOperationException) { } // not an archive: no INF comes out, and the row says so
        }

        /// <summary>The command from Lenovo's list. The checksum and the signature are checked before this.</summary>
        private static void RunExtract(string file, string content, CancellationToken ct)
        {
            Directory.CreateDirectory(content);
            var start = new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /DIR=\"" + content + "\" /EXTRACT=\"YES\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(file),
            };
            using (var p = Process.Start(start))
            {
                var waited = Stopwatch.StartNew();
                while (!p.WaitForExit(500))
                {
                    if (!ct.IsCancellationRequested && waited.Elapsed < TimeSpan.FromMinutes(15)) continue;
                    p.Kill();
                    ct.ThrowIfCancellationRequested();
                    throw new InvalidOperationException("unpacking took more than 15 minutes");
                }
            }
        }

        /// <summary>
        /// The driver in the downloaded package for this device, judged by its INF. What the list promised must be true:
        /// null, with the reason, when it is not. The PC maker's and Microsoft's lists give the Windows version of each
        /// driver, so the INF need not say "Windows 10" itself. NVIDIA's must.
        /// </summary>
        public static Candidate Check(Device device, Candidate promised, List<DriverEntry> inside, OsInfo os, out string problem)
        {
            problem = null;
            var real = Matcher.FindCandidates(device, DriverIndex.FromEntries(inside, os)).FirstOrDefault();
            if (real == null) problem = "the package has no signed driver for this device";
            else if (!real.Entry.ForWin10Plus && promised.Entry.Online.Tier == OnlinePackage.ChipMaker) problem = "the driver is not made for Windows 10/11";
            else if (promised.Exact && !real.Exact) problem = "the driver fits only by a generic ID";
            else if (!device.MissingDriver && !Matcher.IsNewer(real.Entry, device.Current))
                problem = "the driver inside (" + real.Entry.Version + ") is not newer than the installed one";
            return problem == null ? real : null;
        }

        public string ExtractInfFolder(string pack, string infPath, string outDir)
        {
            string content;
            return unpacked.TryGetValue(pack, out content) ? Path.Combine(content, infPath)
                                                           : new SevenZipExtractor(sevenZip, packsDir).ExtractInfFolder(pack, infPath, outDir);
        }

        public void Dispose() { PackIndexer.DeleteTree(root); }
    }
}
