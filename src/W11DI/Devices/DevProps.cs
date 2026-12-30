using System;
using System.Runtime.InteropServices;
using System.Text;

namespace W11DI.Devices
{
    /// <summary>
    /// Reads a device's driver straight from Windows' device tree (cfgmgr32), live. WMI's Win32_PnPSignedDriver was
    /// seen giving the driver from before an install (live test 2026-11-29: it said oem23.inf while the device ran oem178.inf).
    /// </summary>
    public static class DevProps
    {
        private static readonly Guid DriverGroup = new Guid("a8b865dd-2e3d-4094-ad97-e593a70c75d6");
        public const uint DriverVersion = 3;
        public const uint DriverInfPath = 5;   // the published name, oemNN.inf (or an inbox INF)
        public const uint DriverProvider = 9;

        [StructLayout(LayoutKind.Sequential)]
        private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Locate_DevNodeW(out uint devInst, string deviceId, uint flags);

        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)]
        private static extern int CM_Get_DevNode_PropertyW(uint devInst, ref DEVPROPKEY key, out uint type, byte[] buffer, ref uint size, uint flags);

        private const int CrSuccess = 0;
        private const int CrBufferSmall = 0x1A;
        private const uint TypeString = 0x12;

        /// <summary>One of the driver properties above as text, or null when the device or the property is not there.</summary>
        public static string Driver(string deviceId, uint pid)
        {
            if (string.IsNullOrEmpty(deviceId)) return null;
            try
            {
                uint inst;
                if (CM_Locate_DevNodeW(out inst, deviceId, 0) != CrSuccess) return null;
                var key = new DEVPROPKEY { fmtid = DriverGroup, pid = pid };
                uint type, size = 0;
                int cr = CM_Get_DevNode_PropertyW(inst, ref key, out type, null, ref size, 0);
                if (cr != CrBufferSmall || size == 0) return null;
                var buf = new byte[size];
                if (CM_Get_DevNode_PropertyW(inst, ref key, out type, buf, ref size, 0) != CrSuccess || type != TypeString) return null;
                string s = Encoding.Unicode.GetString(buf, 0, (int)size).TrimEnd('\0');
                return s.Length == 0 ? null : s;
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
        }
    }
}
