using System.Reflection;

namespace ModGuard;

public interface IGame
{
    GamePaths Detect(string gameDir = null, string saveDataDir = null);
    string ActiveListPath(GamePaths p);
    List<string> ReadActive(GamePaths p);
    List<(string Raw, int Index, string Previous)> ReadActiveEntries(GamePaths p);
    string Normalize(string activeId);
    void RemoveActive(GamePaths p, ICollection<string> rawIds);
    void InsertActive(GamePaths p, IList<(string Raw, int Index)> items);
    HashSet<string> OfficialIds(GamePaths p);
    Dictionary<string, ModInfo> Index(GamePaths p);
    List<string> LoadFolders(string modRoot);
    List<string> InactiveFolders(string modRoot);
    bool GameReads(ModInfo mod, string path);
    HashSet<string> GameAssemblyNames(GamePaths p);
    IEnumerable<Finding> IdentityFindings(ModInfo mod, ISet<string> officialIds);
    string IdentityPath(ModInfo mod);
    Finding SpecialAssemblyFinding(ModInfo mod, FileScan scan);
    bool IsGeneratedAssembly(string callerName, string loadedName);
    bool IsOfficial(string id);
    bool IsOfficialContentPath(GamePaths p, string path);
    string DisplayProblem(string problem);
    string AfterGameReset(GamePaths p);
    void SaveExpected(GamePaths p);
    int Language(GamePaths p);
    void OnAssemblyLoaded(Assembly loaded);
    bool HasGamePage(RunReport rr);
    string GamePagePath { get; }
}
