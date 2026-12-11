using System;
using System.IO;

namespace ModGuard;

public static class TestSwitches
{
    public const string MarkerName = "test-mode.txt";

    public static bool Enabled { get; } = IsEnabled();

    public static string Get(string suffix) =>
        Enabled ? Environment.GetEnvironmentVariable(Edition.Current.EnvPrefix + "_" + suffix) : null;

    static bool IsEnabled()
    {
        try
        {
            var dir = Path.GetDirectoryName(typeof(TestSwitches).Assembly.Location);
            return !string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, MarkerName));
        }
        catch { return false; }
    }
}
