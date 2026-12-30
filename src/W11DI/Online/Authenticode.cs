using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace W11DI.Online
{
    /// <summary>Checks a program's signature with WinVerifyTrust, as Windows does. Ported from DDD (MIT).</summary>
    internal static class Authenticode
    {
        /// <summary>The company in the file's signature. Says nothing about the signature being valid: see IsTrusted.</summary>
        public static string Signer(string path)
        {
            using (var c = new X509Certificate2(X509Certificate.CreateFromSignedFile(path))) return Organization(c.SubjectName);
        }

        internal static string Organization(X500DistinguishedName subject)
        {
            return Regex.Match(subject.Format(true), @"^O=""?(.*?)""?\r?$", RegexOptions.Multiline).Groups[1].Value;
        }

        /// <summary>The PC makers and NVIDIA sign their own packages, so another company's signature is wrong there.</summary>
        internal static bool Fits(string signer, string source)
        {
            string company = source == "Dell" ? "Dell" : source == "HP" ? "HP|Hewlett[- ]Packard" : source == "Lenovo" ? "Lenovo" : source == NvidiaSource.Name ? "NVIDIA" : null;
            return company != null && Regex.IsMatch(signer, "^(" + company + @")\b", RegexOptions.IgnoreCase);
        }

        /// <summary>True when the file has a valid signature from a publisher that Windows trusts.</summary>
        public static bool IsTrusted(string path)
        {
            var file = new FileInfo { Size = (uint)Marshal.SizeOf(typeof(FileInfo)), Path = path };
            IntPtr p = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(FileInfo)));
            Marshal.StructureToPtr(file, p, false);
            try
            {
                var data = new TrustData
                {
                    Size = (uint)Marshal.SizeOf(typeof(TrustData)),
                    UiChoice = 2,            // WTD_UI_NONE
                    RevocationChecks = 1,    // WTD_REVOKE_WHOLECHAIN: a certificate that was withdrawn does not count
                    UnionChoice = 1,         // WTD_CHOICE_FILE
                    File = p,
                    StateAction = 1,         // WTD_STATEACTION_VERIFY
                    ProviderFlags = 0x80,    // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
                };
                var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
                int result = WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                data.StateAction = 2;        // WTD_STATEACTION_CLOSE
                WinVerifyTrust(new IntPtr(-1), ref action, ref data);
                // No answer from the certificate's maker (or no address to ask) is not a withdrawal. Offline PCs must work too.
                return result == 0 || result == RevocationUnknown || result == RevocationOffline || result == NoRevocationAddress;
            }
            finally
            {
                Marshal.DestroyStructure(p, typeof(FileInfo));
                Marshal.FreeHGlobal(p);
            }
        }

        private const int RevocationUnknown = unchecked((int)0x800B010E), RevocationOffline = unchecked((int)0x80092013),
                          NoRevocationAddress = unchecked((int)0x80092012);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct FileInfo
        {
            public uint Size;
            [MarshalAs(UnmanagedType.LPWStr)] public string Path;
            public IntPtr Handle;
            public IntPtr KnownSubject;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrustData
        {
            public uint Size;
            public IntPtr PolicyCallbackData;
            public IntPtr SipClientData;
            public uint UiChoice;
            public uint RevocationChecks;
            public uint UnionChoice;
            public IntPtr File;
            public uint StateAction;
            public IntPtr StateData;
            public IntPtr UrlReference;
            public uint ProviderFlags;
            public uint UiContext;
            public IntPtr SignatureSettings;
        }

        [DllImport("wintrust.dll")]
        private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref TrustData data);
    }
}
