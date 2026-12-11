namespace ModGuard;

public sealed class ModInfo
{
    public string PackageId, Name, Author;
    public List<string> Dirs = new();
    public HashSet<string> Deps = new();
    public HashSet<string> After = new();
    public bool IsOfficial => Host.Game.IsOfficial(PackageId);
    public string WorkshopId => Dirs.Select(Path.GetFileName).FirstOrDefault(n => n.All(char.IsDigit));
}
