using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using ModGuard;

namespace RimNetGuard;

public static class RimWorldLang
{
    public static string DefaultConfigDir => ConfigDirFor(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string ConfigDirFor(string profile) =>
        Path.Combine(profile, "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Config");

    public static int FromName(string folder) =>
        string.IsNullOrEmpty(folder) ? Lang.FromCulture()
        : folder.StartsWith("Chinese", StringComparison.Ordinal) ? Lang.Zh
        : folder.StartsWith("Russian", StringComparison.Ordinal) ? Lang.Ru
        : folder.StartsWith("Japanese", StringComparison.Ordinal) ? Lang.Ja : Lang.En;

    public static int FromConfig(string configDir)
    {
        try
        {
            var m = Regex.Match(File.ReadAllText(Path.Combine(configDir, "Prefs.xml")), "<langFolderName>([^<]*)</langFolderName>");
            if (m.Success) return FromName(m.Groups[1].Value);
        }
        catch { }
        return Lang.FromCulture();
    }
}
