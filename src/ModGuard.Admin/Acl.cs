using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ModGuard.Admin
{
    // Permission changes done item by item through handles opened on the entry itself: links are never followed
    // (a mod could plant a link to a system folder before the lock), and SetKernelObjectSecurity does not start the
    // system's own propagation, which would walk into links.
    static class Acl
    {
        public static readonly SecurityIdentifier Admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        public static readonly SecurityIdentifier SystemSid = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        public static readonly SecurityIdentifier Users = new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null);
        public static readonly SecurityIdentifier AuthUsers = new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null);
        static readonly SecurityIdentifier CreatorOwner = new SecurityIdentifier(WellKnownSidType.CreatorOwnerSid, null);

        const int Full = 0x1F01FF, ReadExec = 0x1200A9, Modify = 0x1301BF;
        const AceFlags Inherit = AceFlags.ContainerInherit | AceFlags.ObjectInherit;
        const ControlFlags Base = ControlFlags.DiscretionaryAclPresent | ControlFlags.DiscretionaryAclAutoInherited | ControlFlags.SelfRelative;

        // Game folder root (and the protected folder): only SYSTEM and administrators may write. During a Steam update
        // signed-in users get modify rights back, because Steam writes the files as the player.
        public static RawSecurityDescriptor LockedRoot(bool steamCanWrite)
        {
            var acl = new RawAcl(GenericAcl.AclRevision, 4);
            Add(acl, SystemSid, Full, Inherit);
            Add(acl, Admins, Full, Inherit);
            Add(acl, Users, ReadExec, Inherit);
            if (steamCanWrite) Add(acl, AuthUsers, Modify, Inherit);
            return new RawSecurityDescriptor(Base | ControlFlags.DiscretionaryAclProtected, Admins, null, null, acl);
        }

        // A folder that mods may write into: explicit modify for signed-in users on top of what it inherits.
        public static RawSecurityDescriptor Writable(RawSecurityDescriptor inherited)
        {
            var acl = new RawAcl(GenericAcl.AclRevision, inherited.DiscretionaryAcl.Count + 1);
            Add(acl, AuthUsers, Modify, Inherit);
            foreach (var ace in inherited.DiscretionaryAcl) acl.InsertAce(acl.Count, ace);
            return new RawSecurityDescriptor(Base, inherited.Owner, null, null, acl);
        }

        static void Add(RawAcl acl, SecurityIdentifier sid, int mask, AceFlags flags) =>
            acl.InsertAce(acl.Count, new CommonAce(flags, AceQualifier.AccessAllowed, mask, sid, false, null));

        // What a child receives from its parent's inheritable entries, following the Windows inheritance rules.
        public static RawSecurityDescriptor Child(RawSecurityDescriptor parent, bool dir, SecurityIdentifier owner)
        {
            var acl = new RawAcl(GenericAcl.AclRevision, 8);
            foreach (var ace in parent.DiscretionaryAcl.OfType<CommonAce>())
            {
                var f = ace.AceFlags;
                bool ci = (f & AceFlags.ContainerInherit) != 0, oi = (f & AceFlags.ObjectInherit) != 0, np = (f & AceFlags.NoPropagateInherit) != 0;
                bool effective;
                AceFlags pass;
                if (!dir) { if (!oi) continue; effective = true; pass = 0; }
                else if (ci) { effective = true; pass = np ? 0 : f & Inherit; }
                else if (oi && !np) { effective = false; pass = AceFlags.ObjectInherit | AceFlags.InheritOnly; }
                else continue;
                bool co = ace.SecurityIdentifier == CreatorOwner;
                if (co)
                {
                    if (effective) acl.InsertAce(acl.Count, new CommonAce(AceFlags.Inherited, ace.AceQualifier, ace.AccessMask, owner, false, null));
                    if (pass != 0) acl.InsertAce(acl.Count, new CommonAce(pass | AceFlags.InheritOnly | AceFlags.Inherited, ace.AceQualifier, ace.AccessMask, ace.SecurityIdentifier, false, null));
                    continue;
                }
                // Like Windows: generic rights are mapped to file rights in the entry that applies to the child; the
                // entry passed further down keeps them unmapped.
                int mapped = MapGeneric(ace.AccessMask);
                if (effective && pass != 0 && mapped != ace.AccessMask)
                {
                    acl.InsertAce(acl.Count, new CommonAce(AceFlags.Inherited, ace.AceQualifier, mapped, ace.SecurityIdentifier, false, null));
                    acl.InsertAce(acl.Count, new CommonAce(pass | AceFlags.InheritOnly | AceFlags.Inherited, ace.AceQualifier, ace.AccessMask, ace.SecurityIdentifier, false, null));
                    continue;
                }
                var flags = pass | AceFlags.Inherited;
                if (!effective) flags |= AceFlags.InheritOnly;
                acl.InsertAce(acl.Count, new CommonAce(flags, ace.AceQualifier, effective && pass == 0 ? mapped : ace.AccessMask, ace.SecurityIdentifier, false, null));
            }
            return new RawSecurityDescriptor(Base, owner, null, null, acl);
        }

        static int MapGeneric(int mask)
        {
            int m = mask & 0x0FFFFFFF;
            if ((mask & 0x10000000) != 0) m |= Full;
            if ((mask & unchecked((int)0x80000000)) != 0) m |= 0x120089;
            if ((mask & 0x40000000) != 0) m |= 0x120116;
            if ((mask & 0x20000000) != 0) m |= 0x1200A0;
            return m;
        }

        public delegate RawSecurityDescriptor Pick(string rel, bool dir, RawSecurityDescriptor parent);

        // Applies pick() to root and everything under it. Top-level folders in `writable` get their own entry but are
        // not descended into: their contents keep their permissions. Links outside them are removed.
        public static int ApplyTree(string root, Pick pick, ICollection<string> writable, Action<string> log)
        {
            int n = 0;
            var rootSd = pick("", true, null);
            Set(root, rootSd); n++;
            var stack = new Stack<KeyValuePair<string, RawSecurityDescriptor>>();
            stack.Push(new KeyValuePair<string, RawSecurityDescriptor>(root, rootSd));
            while (stack.Count > 0)
            {
                var top = stack.Pop();
                foreach (var e in new DirectoryInfo(top.Key).EnumerateFileSystemInfos())
                {
                    bool isDir = (e.Attributes & FileAttributes.Directory) != 0;
                    bool topWritable = isDir && top.Key == root && writable.Any(w => w.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
                    var rel = e.FullName.Substring(root.Length).TrimStart('\\');
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0)
                    {
                        if (topWritable) { log("left link alone: " + rel); continue; }
                        log("removed link: " + rel);
                        if (isDir) Directory.Delete(e.FullName); else File.Delete(e.FullName);
                        continue;
                    }
                    var sd = pick(rel, isDir, top.Value);
                    Set(e.FullName, sd); n++;
                    if (isDir && !topWritable) stack.Push(new KeyValuePair<string, RawSecurityDescriptor>(e.FullName, sd));
                }
            }
            return n;
        }

        // Saves owner and permissions of everything ApplyTree will touch, so uninstall can put them back exactly.
        public static int Save(string root, ICollection<string> writable, string file)
        {
            var sb = new StringBuilder();
            int n = 0;
            void One(string path, string rel) { sb.Append(rel).Append('\t').Append(Get(path).GetSddlForm(AccessControlSections.Owner | AccessControlSections.Access)).Append("\r\n"); n++; }
            One(root, "");
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var dir = stack.Pop();
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    bool isDir = (e.Attributes & FileAttributes.Directory) != 0;
                    One(e.FullName, e.FullName.Substring(root.Length).TrimStart('\\'));
                    bool topWritable = isDir && dir == root && writable.Any(w => w.Equals(e.Name, StringComparison.OrdinalIgnoreCase));
                    if (isDir && !topWritable) stack.Push(e.FullName);
                }
            }
            File.WriteAllText(file, sb.ToString(), new UTF8Encoding(false));
            return n;
        }

        public static Dictionary<string, RawSecurityDescriptor> Load(string file) =>
            File.ReadAllLines(file).Select(l => l.Split('\t')).Where(a => a.Length == 2)
                .ToDictionary(a => a[0], a => new RawSecurityDescriptor(a[1]), StringComparer.OrdinalIgnoreCase);

        public static RawSecurityDescriptor Get(string path)
        {
            using (var h = Open(path, ReadControl))
            {
                GetKernelObjectSecurity(h, OwnerInfo | DaclInfo, null, 0, out var need);
                var buf = new byte[need];
                if (!GetKernelObjectSecurity(h, OwnerInfo | DaclInfo, buf, need, out need)) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
                return new RawSecurityDescriptor(buf, 0);
            }
        }

        static void Set(string path, RawSecurityDescriptor sd)
        {
            var bin = new byte[sd.BinaryLength];
            sd.GetBinaryForm(bin, 0);
            using (var h = Open(path, WriteDac | WriteOwner))
                if (!SetKernelObjectSecurity(h, OwnerInfo | DaclInfo, bin)) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
        }

        static SafeFileHandle Open(string path, uint access)
        {
            var full = Path.GetFullPath(path);
            var h = CreateFileW(@"\\?\" + full, access, 7, IntPtr.Zero, 3, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
            if (h.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), path);
            return h;
        }

        // Administrators hold these but they start disabled; backup/restore semantics let us open files whose
        // permissions would otherwise lock us out, and take ownership of files the player owns.
        public static void EnablePrivileges()
        {
            if (!OpenProcessToken(GetCurrentProcess(), 0x20 | 0x8, out var tok)) throw new Win32Exception(Marshal.GetLastWin32Error());
            foreach (var name in new[] { "SeTakeOwnershipPrivilege", "SeRestorePrivilege", "SeBackupPrivilege", "SeDebugPrivilege" })
            {
                if (!LookupPrivilegeValueW(null, name, out var luid)) throw new Win32Exception(Marshal.GetLastWin32Error(), name);
                var tp = new TokenPrivileges { Count = 1, Luid = luid, Attributes = 2 };
                AdjustTokenPrivileges(tok, false, ref tp, 0, IntPtr.Zero, IntPtr.Zero);
                var err = Marshal.GetLastWin32Error();
                if (err != 0) throw new Win32Exception(err, name);
            }
            CloseHandle(tok);
        }

        const uint ReadControl = 0x20000, WriteDac = 0x40000, WriteOwner = 0x80000;
        const uint BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
        const uint OwnerInfo = 1, DaclInfo = 4;

        [StructLayout(LayoutKind.Sequential, Pack = 4)]
        struct TokenPrivileges { public int Count; public long Luid; public int Attributes; }

        [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr sa, uint disposition, uint flags, IntPtr template);
        [DllImport("advapi32", SetLastError = true)]
        static extern bool SetKernelObjectSecurity(SafeFileHandle h, uint info, byte[] sd);
        [DllImport("advapi32", SetLastError = true)]
        static extern bool GetKernelObjectSecurity(SafeFileHandle h, uint info, byte[] sd, int length, out int needed);
        [DllImport("advapi32", SetLastError = true)]
        static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
        [DllImport("advapi32", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool LookupPrivilegeValueW(string system, string name, out long luid);
        [DllImport("advapi32", SetLastError = true)]
        static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TokenPrivileges state, int length, IntPtr prev, IntPtr ret);
        [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    }
}
