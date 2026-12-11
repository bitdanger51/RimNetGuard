using System;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;

namespace ModGuard.Admin
{
    public static class Player
    {
        public static string Sid, ConfigOverride;

        internal static string CurrentSid => WindowsIdentity.GetCurrent().User.Value;
        public static bool IsOther => Sid != null && Sid != CurrentSid;

        public static string ProfileOf(string sid)
        {
            if (string.IsNullOrEmpty(sid)) return null;
            try
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList\" + sid))
                    return key?.GetValue("ProfileImagePath") is string path
                        ? Environment.ExpandEnvironmentVariables(path)
                        : null;
            }
            catch { return null; }
        }

        public static string Profile => IsOther
            ? ProfileOf(Sid) ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        public static string LocalAppData => IsOther
            ? ShellFolder("Local AppData", Path.Combine(Profile, "AppData", "Local"))
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        public static string Programs => IsOther
            ? ShellFolder("Programs", Path.Combine(Profile, "AppData", "Roaming", "Microsoft", "Windows", "Start Menu", "Programs"))
            : Environment.GetFolderPath(Environment.SpecialFolder.Programs);

        public static string Desktop => IsOther
            ? ShellFolder("Desktop", Path.Combine(Profile, "Desktop"))
            : Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        public static string ConfigDir => ConfigOverride ?? AdminProfile.Current.ConfigDirFor(Profile);

        public static RegistryKey OpenUserKey(string subkey)
        {
            if (!IsOther) return Registry.CurrentUser.CreateSubKey(subkey);
            using (var hive = Registry.Users.OpenSubKey(Sid))
            {
                if (hive == null)
                {
                    Program.Log("could not open user registry key; player hive is not loaded: " + Sid);
                    return null;
                }
            }
            return Registry.Users.CreateSubKey(Sid + "\\" + subkey);
        }

        public static RegistryKey OpenUserKeyReadOnly(string subkey)
        {
            if (!IsOther) return Registry.CurrentUser.OpenSubKey(subkey);
            using (var hive = Registry.Users.OpenSubKey(Sid))
            {
                if (hive == null)
                {
                    Program.Log("could not open user registry key; player hive is not loaded: " + Sid);
                    return null;
                }
            }
            return Registry.Users.OpenSubKey(Sid + "\\" + subkey);
        }

        static string ShellFolder(string name, string fallback)
        {
            try
            {
                using (var key = Registry.Users.OpenSubKey(Sid + @"\Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders"))
                {
                    var value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        value = System.Text.RegularExpressions.Regex.Replace(value, "%USERPROFILE%", _ => Profile,
                            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                        return Environment.ExpandEnvironmentVariables(value);
                    }
                }
            }
            catch { }
            return fallback;
        }
    }
}
