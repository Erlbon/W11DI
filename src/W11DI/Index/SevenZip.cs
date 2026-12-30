using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace W11DI.Index
{
    /// <summary>Runs 7z.exe. The packs are solid 7z archives; the tool never writes into them.</summary>
    public sealed class SevenZip
    {
        public readonly string Exe;

        public SevenZip(string exe) { Exe = exe; }

        /// <summary>Looks for 7z.exe: the given path, next to W11DI.exe, Program Files, then PATH.</summary>
        public static SevenZip Find(string explicitPath)
        {
            if (!string.IsNullOrEmpty(explicitPath))
                return File.Exists(explicitPath) ? new SevenZip(explicitPath) : null;
            var candidates = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "7-Zip", "7z.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "NanaZip", "7z.exe"),
            };
            foreach (var c in candidates)
                if (File.Exists(c)) return new SevenZip(c);
            foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'))
            {
                if (dir.Trim().Length == 0) continue;
                try
                {
                    string p = Path.Combine(dir.Trim(), "7z.exe");
                    if (File.Exists(p)) return new SevenZip(p);
                }
                catch (ArgumentException) { }
            }
            return null;
        }

        /// <summary>Extracts every INF and catalog file of a pack, keeping the folder layout.</summary>
        public void ExtractInfsAndCatalogs(string pack, string outDir)
        {
            Run("x -y -bd -bso0 -bsp0 \"-o" + outDir + "\" \"" + pack + "\" -ir!*.inf -ir!*.cat");
        }

        /// <summary>Extracts one folder of a pack (the folder of a chosen INF), with everything below it.</summary>
        public void ExtractFolder(string pack, string folderInPack, string outDir)
        {
            Run("x -y -bd -bso0 -bsp0 \"-o" + outDir + "\" \"" + pack + "\" \"" + folderInPack.TrimEnd('\\') + "\\*\"");
        }

        /// <summary>Extracts a whole file: a driver package or a list from the online lookup.</summary>
        public void ExtractAll(string archive, string outDir)
        {
            Run("x -y -bd -bso0 -bsp0 \"-o" + outDir + "\" \"" + archive + "\"");
        }

        /// <summary>Takes out the archives that are inside a program file, such as the one at the end of a Dell package.</summary>
        public void ExtractParts(string program, string outDir)
        {
            Run("x -y -bd -bso0 -bsp0 -t# \"-o" + outDir + "\" \"" + program + "\"");
        }

        private void Run(string args)
        {
            var psi = new ProcessStartInfo(Exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var p = Process.Start(psi))
            {
                var err = new StringBuilder();
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) err.AppendLine(e.Data); };
                p.OutputDataReceived += (s, e) => { };
                p.BeginErrorReadLine();
                p.BeginOutputReadLine();
                p.WaitForExit();
                // 0 = fine, 1 = warnings only; 2 and up are errors.
                if (p.ExitCode > 1)
                    throw new InvalidOperationException("7z failed (exit " + p.ExitCode + "): " + err.ToString().Trim());
            }
        }
    }
}
