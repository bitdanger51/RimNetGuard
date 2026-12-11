namespace ModGuard;

public sealed class GamePaths
{
    public string GameDir, WorkshopDir, LocalModsDir, SaveDataDir, ConfigDir, GuardDir;
}

public static class Log
{
    public static string FilePath;
    static readonly object Lock = new();
    public static void Write(string line)
    {
        var path = FilePath ?? Path.Combine(Path.GetTempPath(), Edition.Current.ProductName + ".log");
        lock (Lock) File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
    }
}
