using System;
using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;

namespace W11DI.Install
{
    /// <summary>
    /// C:\ProgramData\W11DI: the run records that undo believes, and the downloads that W11DI starts as administrator. Every user
    /// may make folders in C:\ProgramData, so W11DI takes the rights away from them and refuses what one of them made.
    /// </summary>
    public static class AdminFolder
    {
        public static string Root
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "W11DI"); }
        }

        public static bool Holds(string path)
        {
            return (Path.GetFullPath(path).TrimEnd('\\') + "\\").StartsWith(Root + "\\", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Makes this folder in <see cref="Root"/> when it is not there, for administrators only (others may read).</summary>
        public static string Open(string name)
        {
            Guard(Root);
            string dir = Path.Combine(Root, name);
            Guard(dir);
            return dir;
        }

        /// <summary>One W11DI at a time changes drivers. Dispose the result when done.</summary>
        public static IDisposable TakeTurn()
        {
            Guard(Root);
            try { return new FileStream(Path.Combine(Root, "busy"), FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); }
            catch (IOException) { throw new InvalidOperationException("Another W11DI is changing drivers now. Wait until it is done."); }
        }

        private static void Guard(string dir)
        {
            var acl = new DirectorySecurity();
            acl.SetAccessRuleProtection(true, false);
            acl.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
            Allow(acl, WellKnownSidType.BuiltinAdministratorsSid, FileSystemRights.FullControl);
            Allow(acl, WellKnownSidType.LocalSystemSid, FileSystemRights.FullControl);
            Allow(acl, WellKnownSidType.BuiltinUsersSid, FileSystemRights.ReadAndExecute);
            Directory.CreateDirectory(dir, acl);
            Check(dir);
            Directory.SetAccessControl(dir, acl); // a folder from an older W11DI still has the open rights
        }

        private static void Allow(DirectorySecurity acl, WellKnownSidType who, FileSystemRights rights)
        {
            acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(who, null), rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        /// <summary>Throws when the file or folder is a link, or belongs to somebody who is not an administrator.</summary>
        public static void Check(string path)
        {
            bool link = (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
            var owner = link ? null : (SecurityIdentifier)File.GetAccessControl(path, AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
            if (owner != null && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid))) return;
            throw new UnauthorizedAccessException("W11DI does not trust " + path + ": it was not made by an administrator. Look at it, delete it, and try again.");
        }

        public static void CheckTree(string dir)
        {
            Check(dir);
            foreach (var f in Directory.GetFiles(dir)) Check(f);
            foreach (var d in Directory.GetDirectories(dir)) CheckTree(d);
        }
    }
}
