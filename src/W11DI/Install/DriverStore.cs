using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace W11DI.Install
{
    /// <summary>The Windows driver store, as far as the installer needs it. Faked in the tests.</summary>
    public interface IDriverStore
    {
        /// <summary>Published names (oemNN.inf) currently in the store.</summary>
        HashSet<string> OemInfs();
        /// <summary>The INF that Windows keeps under this published name; null when there is none.</summary>
        byte[] PublishedInf(string publishedName);
        int AddAndInstall(string infPath, out string output);
        int Export(string publishedName, string destDir, out string output);
        int Delete(string publishedName, out string output);
        int ScanDevices(out string output);
        /// <summary>The published name of the driver the device runs now, read live; null when none or unknown.</summary>
        string DriverOf(string deviceId);
        /// <summary>Puts this INF on the devices with this hardware ID even when Windows ranks another driver higher.</summary>
        int ForceOnDevice(string hardwareId, string infPath, out string output);
    }

    /// <summary>Unpacks one folder of a pack. Faked in the tests.</summary>
    public interface IPackExtractor
    {
        /// <summary>Extracts the folder holding <paramref name="infPath"/> and returns the INF's full path on disk.</summary>
        string ExtractInfFolder(string pack, string infPath, string outDir);
    }

    public static class PnpExit
    {
        public const int Ok = 0;
        public const int NoDevicesUpdated = 259;   // ERROR_NO_MORE_ITEMS: added to the store, no device took it
        public const int RestartNeeded = 3010;     // ERROR_SUCCESS_REBOOT_REQUIRED
        public static bool Succeeded(int code) { return code == Ok || code == NoDevicesUpdated || code == RestartNeeded; }
    }

    /// <summary>The real store, through %WINDIR%\System32\pnputil.exe.</summary>
    public sealed class PnpUtilStore : IDriverStore
    {
        private readonly string pnputil = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "pnputil.exe");

        public HashSet<string> OemInfs()
        {
            // Published names are the oem*.inf files in %WINDIR%\INF; this avoids parsing pnputil's translated output.
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF");
            foreach (var f in Directory.GetFiles(dir, "oem*.inf")) set.Add(Path.GetFileName(f));
            return set;
        }

        public byte[] PublishedInf(string publishedName)
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", publishedName);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }

        public int AddAndInstall(string infPath, out string output) { return Run("/add-driver \"" + infPath + "\" /install", out output); }
        public int Export(string publishedName, string destDir, out string output)
        {
            Directory.CreateDirectory(destDir);
            return Run("/export-driver " + publishedName + " \"" + destDir + "\"", out output);
        }
        public int Delete(string publishedName, out string output) { return Run("/delete-driver " + publishedName + " /uninstall", out output); }
        public int ScanDevices(out string output) { return Run("/scan-devices", out output); }

        public string DriverOf(string deviceId) { return Devices.DevProps.Driver(deviceId, Devices.DevProps.DriverInfPath); }

        [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwndParent, string hardwareId, string fullInfPath,
                                                                     uint installFlags, out bool rebootRequired);
        private const uint InstallFlagForce = 0x1, InstallFlagNonInteractive = 0x4;

        public int ForceOnDevice(string hardwareId, string infPath, out string output)
        {
            bool reboot;
            if (UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, Path.GetFullPath(infPath),
                                                   InstallFlagForce | InstallFlagNonInteractive, out reboot))
            {
                output = reboot ? "restart needed" : "";
                return reboot ? PnpExit.RestartNeeded : PnpExit.Ok;
            }
            int err = Marshal.GetLastWin32Error();
            output = "UpdateDriverForPlugAndPlayDevices failed, error 0x" + err.ToString("X8");
            return err == 0 ? -1 : err;
        }

        private int Run(string args, out string output)
        {
            var psi = new ProcessStartInfo(pnputil, args)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            var sb = new StringBuilder();
            using (var p = Process.Start(psi))
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                output = sb.ToString().Trim();
                return p.ExitCode;
            }
        }

        public static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>Unpacks with 7z.exe from the pack folder.</summary>
    public sealed class SevenZipExtractor : IPackExtractor
    {
        private readonly Index.SevenZip sevenZip;
        private readonly string packsDir;

        public SevenZipExtractor(Index.SevenZip sevenZip, string packsDir)
        {
            this.sevenZip = sevenZip;
            this.packsDir = packsDir;
        }

        public string ExtractInfFolder(string pack, string infPath, string outDir)
        {
            string packFile = Path.Combine(packsDir, pack + ".7z");
            if (!File.Exists(packFile)) throw new FileNotFoundException("pack not found", packFile);
            string folder = Path.GetDirectoryName(infPath) ?? "";
            if (folder.Length == 0) throw new InvalidOperationException("INF at the pack root: " + infPath);
            sevenZip.ExtractFolder(packFile, folder, outDir);
            string inf = Path.Combine(outDir, infPath);
            if (!File.Exists(inf)) throw new FileNotFoundException("INF missing after unpacking", inf);
            return inf;
        }
    }
}
