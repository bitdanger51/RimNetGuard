using System.Text.RegularExpressions;
using System.Xml;
using ModGuard;

namespace RimNetGuard;

public static class ModResolver
{
    public static List<string> ReadActive(string modsConfigPath)
    {
        var doc = new XmlDocument { XmlResolver = null };
        doc.Load(modsConfigPath);
        return doc.SelectNodes("/ModsConfigData/activeMods/li").Cast<XmlNode>()
            .Select(n => n.InnerText.Trim().ToLowerInvariant()).Where(s => s.Length > 0).ToList();
    }

    // packageIds of the official content the game ships in Data\ (Core and installed DLC). The game adds these before
    // any other mod, so an active entry with exactly this id is the real one; "<id>_steam" or an official-looking id
    // without a Data folder is someone else's mod.
    public static HashSet<string> OfficialIds(GamePaths paths)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var data = Path.Combine(paths.GameDir, "Data");
        if (!Directory.Exists(data)) return set;
        foreach (var dir in Directory.EnumerateDirectories(data))
        {
            var about = Path.Combine(dir, "About", "About.xml");
            try { if (File.Exists(about) && Top(File.ReadAllText(about), "packageId") is { Length: > 0 } id) set.Add(id.ToLowerInvariant()); }
            catch { }
        }
        return set;
    }

    // packageId (lowercase, without "_steam") -> every directory that declares it. Duplicates are kept: all copies are scanned.
    public static Dictionary<string, ModInfo> Index(GamePaths paths)
    {
        var result = new Dictionary<string, ModInfo>();
        foreach (var root in new[] { paths.LocalModsDir, paths.WorkshopDir })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.EnumerateDirectories(root))
            {
                var about = Path.Combine(dir, "About", "About.xml");
                if (!File.Exists(about)) continue;
                string text;
                try { text = File.ReadAllText(about); } catch { continue; }
                var id = Top(text, "packageId")?.ToLowerInvariant();
                if (string.IsNullOrEmpty(id)) continue;
                if (!result.TryGetValue(id, out var mi))
                    result[id] = mi = new ModInfo { PackageId = id, Name = Top(text, "name") ?? id, Author = Top(text, "author") };
                mi.Dirs.Add(dir);
                foreach (var d in Ids(text, "/ModMetaData/modDependencies/li/packageId | /ModMetaData/modDependenciesByVersion/*/li/packageId")) mi.Deps.Add(d);
                foreach (var d in Ids(text, "/ModMetaData/loadAfter/li | /ModMetaData/loadAfterByVersion/*/li | /ModMetaData/forceLoadAfter/li")) mi.After.Add(d);
            }
        }
        return result;
    }

    static string Top(string xml, string tag)
    {
        try
        {
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);
            var n = doc.DocumentElement?.SelectSingleNode(tag);
            if (n != null) return n.InnerText.Trim();
            foreach (XmlNode c in doc.DocumentElement.ChildNodes)
                if (string.Equals(c.Name, tag, StringComparison.OrdinalIgnoreCase)) return c.InnerText.Trim();
            return null;
        }
        catch { return Tag(Regex.Replace(xml, "<(modDependencies|loadAfter|loadBefore|incompatibleWith|modDependenciesByVersion)[\\s\\S]*?</\\1>", ""), tag); }
    }

    // packageIds listed in About.xml under the given nodes.
    static IEnumerable<string> Ids(string xml, string xpath)
    {
        var list = new List<string>();
        try
        {
            var doc = new XmlDocument { XmlResolver = null };
            doc.LoadXml(xml);
            foreach (XmlNode n in doc.SelectNodes(xpath))
                list.Add(Normalize(n.InnerText.Trim().ToLowerInvariant()));
        }
        catch { }
        return list;
    }

    static string Tag(string xml, string tag)
    {
        var m = Regex.Match(xml, $"<{tag}>\\s*(.*?)\\s*</{tag}>", RegexOptions.Singleline | RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    public const string GameVersion = "1.7";
    static readonly Version Current = new(1, 7);
    static readonly Regex VersionName = new(@"^\d+\.\d+$");

    // The folders RimWorld loads for this version, picked like Verse.ModContentPack.InitLoadFolders does.
    public static List<string> LoadFolders(string root)
    {
        var defined = DefinedLoadFolders(root);
        if (defined.Count > 0)
        {
            if (defined.TryGetValue(GameVersion, out var list) && list.Count > 0) return list;
            var older = defined.Keys.Where(k => VersionName.IsMatch(k) && Version.Parse(k) <= Current).OrderByDescending(Version.Parse).FirstOrDefault();
            if (older != null) return defined[older];
            if (defined.TryGetValue("default", out var def)) return def;
        }
        var folders = new List<string>();
        var exact = Path.Combine(root, GameVersion);
        if (Directory.Exists(exact)) folders.Add(exact);
        else
        {
            var best = new Version(0, 0);
            string bestDir = null;
            foreach (var (v, d) in Directory.EnumerateDirectories(root).Where(x => VersionName.IsMatch(Path.GetFileName(x)))
                         .Select(x => (Version.Parse(Path.GetFileName(x)), x)).OrderBy(x => x.Item1))
                if ((v > best || best > Current) && (v <= Current || best.Major == 0)) (best, bestDir) = (v, d);
            if (bestDir != null) folders.Add(bestDir);
        }
        var common = Path.Combine(root, "Common");
        if (Directory.Exists(common)) folders.Add(common);
        folders.Add(root);
        return folders.Select(f => Path.GetFullPath(f).TrimEnd('\\')).ToList();
    }

    // LoadFolders.xml: version ("1.7", "default") -> folders, as full paths.
    static Dictionary<string, List<string>> DefinedLoadFolders(string root)
    {
        var d = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var xml = Directory.EnumerateFiles(root, "*.xml").FirstOrDefault(f => Path.GetFileName(f).Equals("LoadFolders.xml", StringComparison.OrdinalIgnoreCase));
        if (xml == null) return d;
        try
        {
            var doc = new XmlDocument { XmlResolver = null };
            doc.Load(xml);
            foreach (XmlNode v in doc.DocumentElement.ChildNodes)
            {
                if (v.NodeType != XmlNodeType.Element) continue;
                var key = v.Name.StartsWith("v", StringComparison.OrdinalIgnoreCase) && VersionName.IsMatch(v.Name.Substring(1)) ? v.Name.Substring(1) : v.Name;
                d[key] = v.SelectNodes("li").Cast<XmlNode>().Select(li => li.InnerText.Trim().Trim('/', '\\'))
                    .Select(t => Path.GetFullPath(t.Length == 0 || t == "." ? root : Path.Combine(root, t)).TrimEnd('\\')).ToList();
            }
        }
        catch { }
        return d;
    }

    // Folders the game does not load for this version: other versions' folders, Legacy, Source, and the root
    // Assemblies folder when the root is not a load folder. Anything else is treated as loaded.
    public static List<string> InactiveFolders(string root)
    {
        root = Path.GetFullPath(root).TrimEnd('\\');
        var active = LoadFolders(root);
        var cand = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in Directory.EnumerateDirectories(root))
        {
            var n = Path.GetFileName(d);
            if (VersionName.IsMatch(n) || n.Equals("Source", StringComparison.OrdinalIgnoreCase) || n.Equals("Legacy", StringComparison.OrdinalIgnoreCase))
                cand.Add(Path.GetFullPath(d).TrimEnd('\\'));
        }
        foreach (var f in DefinedLoadFolders(root).Values.SelectMany(x => x)) cand.Add(f);
        if (!active.Contains(root, StringComparer.OrdinalIgnoreCase)) cand.Add(Path.Combine(root, "Assemblies"));
        cand.Remove(root);
        static bool Inside(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase) || a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
        return cand.Where(c => !active.Any(a => Inside(a, c))).ToList();
    }

    public static string Normalize(string activeId) =>
        activeId.EndsWith("_steam", StringComparison.Ordinal) ? activeId.Substring(0, activeId.Length - 6) : activeId;
}
