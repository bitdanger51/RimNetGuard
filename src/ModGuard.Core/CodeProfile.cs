using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ModGuard;

public sealed class TrustProfile
{
    public int V { get; set; } = 1;
    public List<string> Hashes { get; set; } = new();
    public List<string> Rules { get; set; } = new();
    public List<ProfileFile> Files { get; set; } = new();
    public Dictionary<string, List<string>> Sinks { get; set; } = new();
    public List<string> Related { get; set; } = new();
    public List<string> Hosts { get; set; } = new();
    public List<string> Residue { get; set; } = new();
    public List<ulong> Sketch { get; set; } = new();
    public int MethodCount { get; set; }
}

public sealed class ProfileFile
{
    public string Path { get; set; }
    public string Sha { get; set; }
}

public sealed class RuleChange
{
    public string Rule { get; set; }
    public int? Before { get; set; }
    public int Now { get; set; }
    public int Changed { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
}

public sealed class TrustChange
{
    public bool HasProfile { get; set; }
    public int? ChangedPercent { get; set; }
    public List<RuleChange> Rules { get; set; } = new();
    public int RelatedChanged { get; set; }
    public int RelatedAdded { get; set; }
    public List<string> NewRules { get; set; } = new();
    public List<string> NewHosts { get; set; } = new();
    public List<string> AddedFiles { get; set; } = new();
    public List<string> RemovedFiles { get; set; } = new();
    public bool ResidueNow { get; set; }
    public string Level { get; set; }
}

public static class TrustProfiles
{
    static readonly Regex IdRx = new(@"^[a-z0-9._-]{1,200}$", RegexOptions.CultureInvariant);
    static readonly Regex HostRx = new(@"^[a-z0-9-]+(\.[a-z0-9-]+)+$", RegexOptions.CultureInvariant);
    static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    sealed class ProfileBuild
    {
        public TrustProfile Profile;
        public List<ulong> MethodHashes = new();
    }

    sealed class ChangeCache
    {
        public ChangeCache() { }
        public int V { get; set; } = 1;
        public List<string> OldHashes { get; set; } = new();
        public List<string> NowHashes { get; set; } = new();
        public TrustChange Change { get; set; }
    }

    public static TrustProfile Create(ModReport m) => Build(m).Profile;

    public static TrustChange CompareCached(GamePaths p, string id, TrustProfile old, ModReport now)
    {
        id = SafeId(id);
        if (id == null) return Compare(old, now);

        var oldHashes = old?.Hashes ?? new();
        var nowHashes = CurrentHashes(now);
        var path = ChangePath(p, id);
        try
        {
            if (File.Exists(path))
            {
                var cache = JsonSerializer.Deserialize<ChangeCache>(File.ReadAllText(path));
                if (cache?.V == 1 && cache.Change != null &&
                    HashesEqual(cache.OldHashes, oldHashes) && HashesEqual(cache.NowHashes, nowHashes))
                    return cache.Change;
            }
        }
        catch { }

        var change = Compare(old, now);
        var entry = new ChangeCache { OldHashes = oldHashes.ToList(), NowHashes = nowHashes, Change = change };
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(tmp, JsonSerializer.Serialize(entry, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        catch (Exception e)
        {
            try { Log.Write($"trust change cache write failed for {id}: {e}"); }
            catch { }
        }
        finally
        {
            try { File.Delete(tmp); }
            catch { }
        }
        return change;
    }

    public static TrustChange Compare(TrustProfile old, ModReport now)
    {
        var built = Build(now);
        var current = built.Profile;
        var result = new TrustChange
        {
            HasProfile = old != null,
            ResidueNow = current.Residue.Count > 0,
            Level = old == null ? "unknown" : null,
        };
        var beforeSinks = SinkMap(old?.Sinks);
        var nowSinks = SinkMap(current.Sinks);
        foreach (var rule in beforeSinks.Keys.Union(nowSinks.Keys, StringComparer.Ordinal).OrderBy(r => r, StringComparer.Ordinal))
        {
            beforeSinks.TryGetValue(rule, out var before);
            nowSinks.TryGetValue(rule, out var after);
            var row = new RuleChange
            {
                Rule = rule,
                Before = old == null ? null : before?.Count ?? 0,
                Now = after?.Count ?? 0,
            };
            if (old != null && before != null && after != null)
            {
                row.Changed = before.Keys.Intersect(after.Keys, StringComparer.Ordinal).Count(k => !string.Equals(before[k], after[k], StringComparison.Ordinal));
                row.Added = after.Keys.Except(before.Keys, StringComparer.Ordinal).Count();
                row.Removed = before.Keys.Except(after.Keys, StringComparer.Ordinal).Count();
            }
            else if (old != null)
            {
                row.Added = after?.Count ?? 0;
                row.Removed = before?.Count ?? 0;
            }
            result.Rules.Add(row);
        }

        if (old == null) return result;

        var beforeRelated = PairMap(old.Related);
        var nowRelated = PairMap(current.Related);
        result.RelatedChanged = beforeRelated.Keys.Intersect(nowRelated.Keys, StringComparer.Ordinal)
            .Count(k => !string.Equals(beforeRelated[k], nowRelated[k], StringComparison.Ordinal));
        result.RelatedAdded = nowRelated.Keys.Except(beforeRelated.Keys, StringComparer.Ordinal).Count();

        var beforeRules = new HashSet<string>(old.Rules ?? new(), StringComparer.OrdinalIgnoreCase);
        result.NewRules = current.Rules.Where(r => !beforeRules.Contains(r)).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r, StringComparer.Ordinal).ToList();
        var beforeHosts = new HashSet<string>(old.Hosts ?? new(), StringComparer.OrdinalIgnoreCase);
        result.NewHosts = current.Hosts.Where(h => h.Length <= 80 && HostRx.IsMatch(h) && !beforeHosts.Contains(h))
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(h => h, StringComparer.Ordinal).ToList();

        var oldFiles = new HashSet<string>((old.Files ?? new()).Select(f => f?.Path ?? ""), StringComparer.OrdinalIgnoreCase);
        var currentFiles = current.Files ?? new();
        var addedPaths = currentFiles.Select(f => f.Path ?? "").Where(path => !oldFiles.Contains(path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var currentPaths = new HashSet<string>(currentFiles.Select(f => f.Path ?? ""), StringComparer.OrdinalIgnoreCase);
        result.AddedFiles = currentPaths.Where(path => !oldFiles.Contains(path)).Select(SafeDisplay).OrderBy(p => p, StringComparer.Ordinal).ToList();
        result.RemovedFiles = oldFiles.Where(path => !currentPaths.Contains(path)).Select(SafeDisplay).OrderBy(p => p, StringComparer.Ordinal).ToList();
        bool addedWithFindings = now.Judged.Any(j => j.Scan.Kind != "text" && addedPaths.Contains(RelativePath(now, j.Path))
            && j.Effective.Any(f => !Scanner.InfoRules.Contains(f.Rule)));

        var beforeSketch = new HashSet<ulong>(old.Sketch ?? new());
        var threshold = old.Sketch?.Count == 512 ? old.Sketch.Max() : ulong.MaxValue;
        var eligible = built.MethodHashes.Distinct().Where(h => h <= threshold).ToList();
        result.ChangedPercent = eligible.Count == 0 ? 0
            : (int)Math.Round(100.0 * eligible.Count(h => !beforeSketch.Contains(h)) / eligible.Count, MidpointRounding.AwayFromZero);

        if (result.NewRules.Count > 0 || result.NewHosts.Count > 0 || addedWithFindings)
            result.Level = "red";
        else if (result.Rules.All(r => r.Changed == 0 && r.Added == 0) && result.RelatedChanged == 0 &&
                 result.RelatedAdded == 0 && !result.ResidueNow)
            result.Level = "green";
        else result.Level = "yellow";
        return result;
    }

    public static TrustProfile Load(GamePaths p, string id)
    {
        id = SafeId(id);
        if (id == null) return null;
        try
        {
            var path = ProfilePath(p, id);
            if (!File.Exists(path)) return null;
            var profile = JsonSerializer.Deserialize<TrustProfile>(File.ReadAllText(path));
            return profile?.V == 1 ? profile : null;
        }
        catch { return null; }
    }

    public static void Save(GamePaths p, string id, TrustProfile t)
    {
        id = SafeId(id);
        if (id == null || t == null) return;
        var path = ProfilePath(p, id);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(t, JsonOptions), new UTF8Encoding(false));
            File.Move(tmp, path, true);
        }
        finally
        {
            try { File.Delete(tmp); }
            catch { }
        }
    }

    public static void Delete(GamePaths p, string id)
    {
        id = SafeId(id);
        if (id == null) return;
        try { File.Delete(ChangePath(p, id)); }
        finally { File.Delete(ProfilePath(p, id)); }
    }

    internal static List<string> CurrentHashes(ModReport m) => m.Files
        .Where(f => f.Scan.Kind != "text" && !string.IsNullOrEmpty(f.Scan.Sha))
        .Select(f => f.Scan.Sha.ToUpperInvariant()).OrderBy(h => h, StringComparer.Ordinal).ToList();

    internal static bool HashesEqual(IEnumerable<string> a, IEnumerable<string> b) =>
        new HashSet<string>(a ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase)
            .SetEquals(b ?? Array.Empty<string>());

    static ProfileBuild Build(ModReport m)
    {
        ArgumentNullException.ThrowIfNull(m);
        var profile = new TrustProfile
        {
            Hashes = CurrentHashes(m),
            Rules = Notifier.Rules(m).ToList(),
            Files = m.Files.Where(f => f.Scan.Kind != "text")
                .Select(f => new ProfileFile { Path = RelativePath(m, f.Path), Sha = f.Scan.Sha?.ToUpperInvariant() ?? "" })
                .OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Path, StringComparer.Ordinal).ToList(),
        };
        var sinks = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var related = new HashSet<string>(StringComparer.Ordinal);
        var hosts = new HashSet<string>(StringComparer.Ordinal);
        var residue = new HashSet<string>(StringComparer.Ordinal);
        var methodHashes = new List<ulong>();

        foreach (var (path, scan, effective) in m.Judged)
        {
            var rules = effective.Where(f => !Scanner.InfoRules.Contains(f.Rule)).Select(f => f.Rule).ToHashSet(StringComparer.Ordinal);
            if (scan.Kind == "text") continue;
            if (scan.Kind is not ("managed" or "mixed"))
            {
                residue.UnionWith(rules);
                continue;
            }

            byte[] data;
            try { data = File.ReadAllBytes(path); }
            catch
            {
                residue.UnionWith(rules);
                continue;
            }
            var sha = Convert.ToHexString(SHA256.HashData(data));
            if (!string.Equals(sha, scan.Sha, StringComparison.OrdinalIgnoreCase))
            {
                residue.UnionWith(rules);
                continue;
            }

            CodeAssemblyProfile code;
            try { code = CodeAssemblyProfile.Of(data); }
            catch
            {
                residue.UnionWith(rules);
                continue;
            }
            if (code.ParseFailed)
            {
                residue.UnionWith(rules);
                continue;
            }

            profile.MethodCount += code.Methods;
            foreach (var entry in code.MethodEntries) methodHashes.Add(Hash64(entry));
            hosts.UnionWith(code.Hosts);
            var fileSinks = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (method, methodRules) in code.SinkRules)
                foreach (var rule in methodRules.Where(rules.Contains))
                {
                    if (!sinks.TryGetValue(rule, out var entries)) sinks[rule] = entries = new(StringComparer.Ordinal);
                    entries.Add(Pair(method, code.BodyHashes[method]));
                    fileSinks.Add(method);
                }
            foreach (var entry in code.Variant4Entries)
            {
                var split = entry.LastIndexOf('|');
                if (split <= 0 || fileSinks.Contains(entry[..split])) continue;
                related.Add(Pair(entry[..split], entry[(split + 1)..]));
            }
            foreach (var rule in rules)
                if (code.Residue.Contains(rule) || (!code.Localized.Contains(rule) && !(rule == "dyncode" && code.DerivedDyncode)))
                    residue.Add(rule);
        }

        profile.Sinks = sinks.OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .ToDictionary(kv => kv.Key, kv => kv.Value.OrderBy(v => v, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        profile.Related = related.OrderBy(v => v, StringComparer.Ordinal).ToList();
        profile.Hosts = hosts.OrderBy(h => h, StringComparer.Ordinal).Take(1000).ToList();
        profile.Residue = residue.OrderBy(r => r, StringComparer.Ordinal).ToList();
        profile.Sketch = methodHashes.Distinct().OrderBy(h => h).Take(512).ToList();
        return new ProfileBuild { Profile = profile, MethodHashes = methodHashes };
    }

    static Dictionary<string, Dictionary<string, string>> SinkMap(Dictionary<string, List<string>> sinks)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        if (sinks == null) return result;
        foreach (var (rule, entries) in sinks)
        {
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in entries ?? new())
                if (TryPair(entry, out var key, out var body)) map[key] = body;
            result[rule] = map;
        }
        return result;
    }

    static Dictionary<string, string> PairMap(IEnumerable<string> entries)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in entries ?? Array.Empty<string>())
            if (TryPair(entry, out var key, out var body)) result[key] = body;
        return result;
    }

    static bool TryPair(string entry, out string key, out string body)
    {
        var split = entry?.IndexOf(':') ?? -1;
        if (split <= 0 || split == entry.Length - 1)
        {
            key = body = null;
            return false;
        }
        key = entry[..split];
        body = entry[(split + 1)..];
        return true;
    }

    static string Pair(string method, string body) => ShortHash(method) + ":" + body;

    static string ShortHash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)))[..16];

    static ulong Hash64(string value) =>
        BinaryPrimitives.ReadUInt64BigEndian(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 8));

    static string SafeId(string id)
    {
        if (id == null) return null;
        id = id.ToLowerInvariant();
        return IdRx.IsMatch(id) ? id : null;
    }

    static string ProfilePath(GamePaths p, string id) => Path.Combine(p.GuardDir, "trust-profile", id + ".json");
    static string ChangePath(GamePaths p, string id) => Path.Combine(p.GuardDir, "trust-profile", id + ".change.json");

    static string RelativePath(ModReport m, string path)
    {
        try
        {
            var full = Path.GetFullPath(path);
            foreach (var dir in m.Mod?.Dirs ?? new())
            {
                var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir));
                if (full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                    full.StartsWith(root + Path.AltDirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return Path.GetRelativePath(root, full);
            }
        }
        catch { }
        return Path.GetFileName(path);
    }

    static string SafeDisplay(string path) => new((path ?? "").Where(c => !char.IsControl(c)).Take(60).ToArray());
}

// Snapshot of the suspicious code in one assembly: the methods that use a suspicious API, and (by variant) the
// methods that can reach them. Each entry is "method identity|hash of its normalized IL".
internal sealed class CodeAssemblyProfile
{
    public string Sha;
    public SortedSet<string> ScanRules = new();   // non-info rules from the guard's own scanner
    public SortedSet<string> Localized = new();   // non-info rules found inside a method
    public SortedSet<string> Residue = new();     // non-info rules that could not be tied to a method
    public Dictionary<string, SortedSet<string>> SinkRules = new();
    public List<string> Variant4Entries = new();
    public List<string> MethodEntries = new();
    public int Methods;
    public string AssemblyName;
    public Dictionary<string, string> BodyHashes = new();
    public SortedSet<string> Hosts = new(StringComparer.Ordinal);
    public bool ParseFailed;
    public bool DerivedDyncode;

    const bool Precise = true;

    static readonly Dictionary<ushort, OpCode> Ops = typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
        .Select(f => f.GetValue(null)).OfType<OpCode>().ToDictionary(o => (ushort)o.Value, o => o);
    static readonly HashSet<string> NetTypes = new(StringComparer.Ordinal)
    {
        "System.Net.WebRequest", "System.Net.HttpWebRequest", "System.Net.FtpWebRequest", "System.Net.WebClient", "System.Net.HttpListener",
        "System.Net.Dns", "System.Net.ServicePointManager", "System.Net.WebProxy", "UnityEngine.WWW", "UnityEngine.WWWForm",
    };
    static readonly string[] NetDlls = { "winhttp", "wininet", "urlmon", "ws2_32", "dnsapi", "iphlpapi", "mswsock" };
    static readonly HashSet<string> InjectApis = new(StringComparer.OrdinalIgnoreCase)
    {
        "OpenProcess", "WriteProcessMemory", "ReadProcessMemory", "VirtualAllocEx", "CreateRemoteThread", "CreateRemoteThreadEx", "QueueUserAPC",
        "NtCreateThreadEx", "SetWindowsHookEx", "SetWindowsHookExA", "SetWindowsHookExW", "SendInput", "keybd_event", "mouse_event",
        "CreateProcess", "CreateProcessA", "CreateProcessW", "WinExec", "ShellExecute", "ShellExecuteA", "ShellExecuteW", "ShellExecuteEx", "ShellExecuteExW",
        "URLDownloadToFile", "URLDownloadToFileA", "URLDownloadToFileW",
    };
    static readonly HashSet<string> SystemDlls = new(StringComparer.OrdinalIgnoreCase)
    {
        "kernel32", "user32", "gdi32", "advapi32", "ntdll", "ole32", "oleaut32", "shell32", "shlwapi", "comdlg32", "msvcrt", "ucrtbase", "dwmapi",
        "uxtheme", "winmm", "version", "psapi", "dbghelp", "setupapi", "imm32", "bcrypt", "crypt32", "libc", "__internal", "steam_api64", "steam_api",
        "libc.so", "libdl", "libdl.so", "libpthread", "libm", "libsystem", "libsystem.b", "libsystem_kernel", "libobjc",
    };
    static readonly Regex ExeUrlRx = new(@"(?i)\bhttps?://\S+\.(exe|dll|scr|bat|cmd|ps1|vbs|js|hta|msi)\b");
    static readonly Regex PlainUrl = new(@"^https?://[^\s""'<>|^`]+$", RegexOptions.IgnoreCase);
    static readonly Regex GenNum = new(@"(__|_)\d+(_\d+)?|AnonymousType\d+|\d+$");
    static readonly Regex HostUrl = new(@"(?i)https?://[^\s""'<>|^`]+");

    MetadataReader md;
    readonly Dictionary<MethodDefinitionHandle, string> ids = new();
    readonly Dictionary<MethodDefinitionHandle, string> bodies = new();
    readonly Dictionary<MethodDefinitionHandle, HashSet<MethodDefinitionHandle>> callees = new();
    readonly Dictionary<MethodDefinitionHandle, HashSet<string>> reads = new(), writes = new();
    readonly Dictionary<MethodDefinitionHandle, SortedSet<string>> sinkRules = new();
    readonly Dictionary<string, List<MethodDefinitionHandle>> virtualsByName = new();
    readonly Dictionary<TypeDefinitionHandle, List<MethodDefinitionHandle>> typeMethods = new();
    Names names;

    public static CodeAssemblyProfile Of(byte[] data)
    {
        var s = new CodeAssemblyProfile { Sha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant() };
        var scan = Scanner.Scan(data, s.Sha, new HashSet<string>());
        foreach (var f in scan.Findings) if (!Scanner.InfoRules.Contains(f.Rule)) s.ScanRules.Add(f.Rule);
        try { s.Build(data); }
        catch (Exception e) { s.ParseFailed = true; s.Residue.Add("snapshot-failed:" + e.GetType().Name); }
        foreach (var r in s.ScanRules) if (!s.Localized.Contains(r)) s.Residue.Add(r);
        // derived by the scanner from two localized parts ("can connect and generate code at runtime")
        if (s.Residue.Contains("dyncode") && (s.Localized.Contains("network") || s.Localized.Contains("memload")) && s.dyninfo)
        {
            s.Residue.Remove("dyncode");
            s.DerivedDyncode = true;
        }
        return s;
    }

    bool dyninfo;

    void Build(byte[] data)
    {
        using var pe = new PEReader(ImmutableArray.Create(data));
        if (!pe.HasMetadata) throw new BadImageFormatException();
        md = pe.GetMetadataReader();
        if (!md.IsAssembly) throw new BadImageFormatException();
        AssemblyName = md.GetString(md.GetAssemblyDefinition().Name);
        names = new Names(md);
        foreach (var value in UserStrings(md))
            foreach (Match match in HostUrl.Matches(value))
                if (Uri.TryCreate(match.Value.TrimEnd('.', ',', ';', ':', ')', ']'), UriKind.Absolute, out var uri) &&
                    uri.Scheme is "http" or "https" && !string.IsNullOrEmpty(uri.IdnHost))
                    Hosts.Add(uri.IdnHost.ToLowerInvariant());
        foreach (var th in md.TypeDefinitions)
        {
            var td = md.GetTypeDefinition(th);
            var list = new List<MethodDefinitionHandle>();
            typeMethods[th] = list;
            bool netBase = !td.BaseType.IsNil && IsNetType(td.BaseType);
            foreach (var mh in td.GetMethods())
            {
                list.Add(mh);
                var def = md.GetMethodDefinition(mh);
                ids[mh] = names.MethodId(mh);
                callees[mh] = new(); reads[mh] = new(); writes[mh] = new();
                if ((def.Attributes & MethodAttributes.Virtual) != 0)
                {
                    var n = md.GetString(def.Name);
                    if (!virtualsByName.TryGetValue(n, out var v)) virtualsByName[n] = v = new();
                    v.Add(mh);
                }
                if (netBase) Sink(mh, "network");
            }
        }
        foreach (var mh in ids.Keys.ToList()) ReadMethod(pe, mh);
        Methods = ids.Count;
        foreach (var mh in ids.Keys)
        {
            var method = Identity(mh);
            BodyHashes[method] = BodyHash(mh);
            MethodEntries.Add(Entry(mh));
        }
        foreach (var kv in sinkRules) SinkRules[Identity(kv.Key)] = kv.Value;

        var sinks = sinkRules.Where(kv => kv.Value.Any(r => !Scanner.InfoRules.Contains(r))).Select(kv => kv.Key).ToHashSet();
        var callers = new Dictionary<MethodDefinitionHandle, HashSet<MethodDefinitionHandle>>();
        foreach (var (a, bs) in callees)
            foreach (var b in bs)
            {
                if (!callers.TryGetValue(b, out var c)) callers[b] = c = new();
                c.Add(a);
            }
        HashSet<MethodDefinitionHandle> Up(IEnumerable<MethodDefinitionHandle> from)
        {
            var set = new HashSet<MethodDefinitionHandle>(from);
            var q = new Queue<MethodDefinitionHandle>(set);
            while (q.Count > 0)
                if (callers.TryGetValue(q.Dequeue(), out var cs))
                    foreach (var c in cs) if (set.Add(c)) q.Enqueue(c);
            return set;
        }
        var v2 = Up(sinks);
        // variant 4: sinks + callers + the methods writing fields the sinks themselves read (one layer, no closure)
        var sinkFields = sinks.SelectMany(m => reads[m]).ToHashSet();
        var v4 = new HashSet<MethodDefinitionHandle>(v2);
        foreach (var m in ids.Keys) if (writes[m].Overlaps(sinkFields)) v4.Add(m);
        Variant4Entries = v4.Select(Entry).OrderBy(e => e, StringComparer.Ordinal).ToList();
    }

    static IEnumerable<string> UserStrings(MetadataReader reader)
    {
        var size = reader.GetHeapSize(HeapIndex.UserString);
        for (int offset = 1; offset < size;)
        {
            var value = reader.GetUserString(MetadataTokens.UserStringHandle(offset));
            yield return value;
            int length = Encoding.Unicode.GetByteCount(value) + 1;
            int prefix = length < 0x80 ? 1 : length < 0x4000 ? 2 : 4;
            offset += prefix + length;
        }
    }

    string Identity(MethodDefinitionHandle m) => AssemblyName + "!" + ids[m];

    string BodyHash(MethodDefinitionHandle m) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(bodies.TryGetValue(m, out var b) ? b : "")))[..16];

    string Entry(MethodDefinitionHandle m) => Identity(m) + "|" + BodyHash(m);


    void Sink(MethodDefinitionHandle m, string rule)
    {
        if (!sinkRules.TryGetValue(m, out var s)) sinkRules[m] = s = new();
        s.Add(rule);
        if (!Scanner.InfoRules.Contains(rule)) Localized.Add(rule);
        if (rule == "dyncode-info") dyninfo = true;
    }

    void ReadMethod(PEReader pe, MethodDefinitionHandle mh)
    {
        var def = md.GetMethodDefinition(mh);
        var imp = def.GetImport();
        if (!imp.Module.IsNil)
        {
            var dll = Path.GetFileNameWithoutExtension(md.GetString(md.GetModuleReference(imp.Module).Name)).ToLowerInvariant();
            var fn = md.GetString(imp.Name);
            bodies[mh] = "pinvoke " + dll + "!" + fn;
            if (NetDlls.Contains(dll)) Sink(mh, "network");
            else if (InjectApis.Contains(fn)) Sink(mh, fn.StartsWith("URLDownload") ? "network" : fn.Contains("Execute") || fn.StartsWith("CreateProcess") || fn == "WinExec" ? "process" : "inject");
            else if (fn is "VirtualProtect" or "VirtualAlloc") Sink(mh, "dyncode");
            else if (!SystemDlls.Contains(dll) && !dll.StartsWith("api-ms-", StringComparison.Ordinal)) Sink(mh, "native");
            return;
        }
        if (def.RelativeVirtualAddress == 0) { bodies[mh] = ""; return; }
        var body = pe.GetMethodBody(def.RelativeVirtualAddress);
        var il = body.GetILReader();
        var sb = new StringBuilder();
        string prevStr = null; int? prevInt = null, prevInt2 = null;
        while (il.RemainingBytes > 0)
        {
            string curStr = null;
            ushort op = il.ReadByte();
            if (op == 0xFE) op = (ushort)(0xFE00 | il.ReadByte());
            int? curInt = op >= 0x16 && op <= 0x1E ? op - 0x16 : null;
            if (!Ops.TryGetValue(op, out var oc)) { sb.Append("?bad\n"); break; }
            sb.Append(oc.Name);
            switch (oc.OperandType)
            {
                case OperandType.InlineNone: break;
                case OperandType.ShortInlineBrTarget: case OperandType.ShortInlineVar: sb.Append(' ').Append(il.ReadSByte()); break;
                case OperandType.ShortInlineI: var i8 = il.ReadSByte(); if (op == 0x1F) curInt = i8; sb.Append(' ').Append(i8); break;
                case OperandType.InlineI: var i32 = il.ReadInt32(); if (op == 0x20) curInt = i32; sb.Append(' ').Append(i32); break;
                case OperandType.InlineBrTarget: sb.Append(' ').Append(il.ReadInt32()); break;
                case OperandType.InlineVar: sb.Append(' ').Append(il.ReadInt16()); break;
                case OperandType.InlineI8: sb.Append(' ').Append(il.ReadInt64()); break;
                case OperandType.ShortInlineR: sb.Append(' ').Append(il.ReadSingle().ToString("R")); break;
                case OperandType.InlineR: sb.Append(' ').Append(il.ReadDouble().ToString("R")); break;
                case OperandType.InlineSwitch:
                    int k = il.ReadInt32();
                    for (int i = 0; i < k; i++) sb.Append(' ').Append(il.ReadInt32());
                    break;
                case OperandType.InlineString:
                    curStr = md.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xFFFFFF));
                    sb.Append(" \"").Append(curStr.Replace("\\", "\\\\").Replace("\n", "\\n")).Append('"');
                    Scanner.CheckString(curStr, (rule, _) => Sink(mh, rule));
                    break;
                case OperandType.InlineSig: sb.Append(" sig"); il.ReadInt32(); break;
                default:
                    var tok = il.ReadInt32();
                    var h = MetadataTokens.EntityHandle(tok);
                    sb.Append(' ').Append(names.Render(h));
                    Token(mh, op, h, prevStr, prevInt, prevInt2);
                    break;
            }
            sb.Append('\n');
            prevStr = curStr; prevInt2 = prevInt; prevInt = curInt;
        }
        bodies[mh] = sb.ToString();
    }

    void Token(MethodDefinitionHandle mh, ushort op, EntityHandle h, string literal, int? i1, int? i2)
    {
        // type-based rules (like the scanner's type reference pass, but tied to the method using the type)
        var ownerType = OwnerType(h);
        if (!ownerType.IsNil && IsNetType(ownerType)) Sink(mh, "network");
        if (!ownerType.IsNil && ownerType.Kind == HandleKind.TypeReference)
        {
            var tr = md.GetTypeReference((TypeReferenceHandle)ownerType);
            var ns = md.GetString(tr.Namespace); var name = md.GetString(tr.Name);
            if (ns.StartsWith("System.Management.Automation", StringComparison.Ordinal)) Sink(mh, "powershell");
            else if (ns.StartsWith("System.Management", StringComparison.Ordinal)) Sink(mh, "wmi");
            else if (ns.StartsWith("Microsoft.CodeAnalysis", StringComparison.Ordinal)) Sink(mh, "dyncode");
            else if (ns == "System.Reflection.Emit" && name is "DynamicMethod" or "AssemblyBuilder" or "TypeBuilder") Sink(mh, "dyncode-info");
        }
        // method calls: the scanner's call rules
        if (h.Kind is HandleKind.MemberReference or HandleKind.MethodDefinition or HandleKind.MethodSpecification && IsMethod(h))
            CheckCall(h, r => Sink(mh, r), literal, i1, i2);
        // edges inside the assembly
        foreach (var target in Targets(h, op == 0x6F /* callvirt */)) callees[mh].Add(target);
        var gen = GeneratedOwner(h);
        if (!gen.IsNil) foreach (var m in AllMethods(gen)) callees[mh].Add(m);
        // fields
        var fk = FieldKey(h);
        if (fk != null)
        {
            if (op is 0x7B or 0x7C or 0x7E or 0x7F) reads[mh].Add(fk);
            if (op is 0x7D or 0x80 or 0x7C or 0x7F) writes[mh].Add(fk);
        }
    }

    bool IsMethod(EntityHandle h)
    {
        if (h.Kind != HandleKind.MemberReference) return true;
        var r = md.GetMemberReference((MemberReferenceHandle)h);
        return r.GetKind() == MemberReferenceKind.Method;
    }

    EntityHandle OwnerType(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeReference: case HandleKind.TypeDefinition: return Base(h);
            case HandleKind.TypeSpecification: return Base(h);
            case HandleKind.MemberReference: return Base(md.GetMemberReference((MemberReferenceHandle)h).Parent);
            case HandleKind.MethodSpecification: return OwnerType(md.GetMethodSpecification((MethodSpecificationHandle)h).Method);
            case HandleKind.MethodDefinition: return md.GetMethodDefinition((MethodDefinitionHandle)h).GetDeclaringType();
            case HandleKind.FieldDefinition: return md.GetFieldDefinition((FieldDefinitionHandle)h).GetDeclaringType();
        }
        return default;
    }

    // generic instantiations resolve to their generic type
    EntityHandle Base(EntityHandle h)
    {
        if (h.Kind != HandleKind.TypeSpecification) return h is { Kind: HandleKind.TypeReference or HandleKind.TypeDefinition } ? h : default;
        var b = md.GetBlobReader(md.GetTypeSpecification((TypeSpecificationHandle)h).Signature);
        if (b.ReadByte() == 0x15) { b.ReadByte(); return b.ReadTypeHandle(); }
        return default;
    }

    bool IsNetType(EntityHandle t)
    {
        t = Base(t);
        if (t.IsNil || t.Kind != HandleKind.TypeReference) return false;
        var tr = md.GetTypeReference((TypeReferenceHandle)t);
        var ns = md.GetString(tr.Namespace); var name = md.GetString(tr.Name);
        return NetTypes.Contains(ns + "." + name) || ns.StartsWith("System.Net.Http", StringComparison.Ordinal) || ns.StartsWith("System.Net.Sockets", StringComparison.Ordinal)
            || ns.StartsWith("System.Net.WebSockets", StringComparison.Ordinal) || ns.StartsWith("System.Net.Mail", StringComparison.Ordinal) || ns == "System.Net.NetworkInformation"
            || (ns == "UnityEngine.Networking" && (name.StartsWith("UnityWebRequest", StringComparison.Ordinal) || name.EndsWith("Handler", StringComparison.Ordinal) || name.StartsWith("Upload") || name.StartsWith("Download")));
    }

    IEnumerable<MethodDefinitionHandle> Targets(EntityHandle h, bool virt)
    {
        string name = null;
        switch (h.Kind)
        {
            case HandleKind.MethodDefinition:
                var d = (MethodDefinitionHandle)h;
                yield return d;
                name = md.GetString(md.GetMethodDefinition(d).Name);
                break;
            case HandleKind.MethodSpecification:
                foreach (var t in Targets(md.GetMethodSpecification((MethodSpecificationHandle)h).Method, virt)) yield return t;
                yield break;
            case HandleKind.MemberReference:
                var r = md.GetMemberReference((MemberReferenceHandle)h);
                if (r.GetKind() != MemberReferenceKind.Method) yield break;
                name = md.GetString(r.Name);
                var parent = Base(r.Parent);
                if (!parent.IsNil && parent.Kind == HandleKind.TypeDefinition)
                    foreach (var m in typeMethods[(TypeDefinitionHandle)parent])
                        if (md.GetString(md.GetMethodDefinition(m).Name) == name) yield return m;
                break;
            default: yield break;
        }
        if (virt && name != null && (!Precise || DeclaredHere(h)) && virtualsByName.TryGetValue(name, out var vs))
            foreach (var v in vs) yield return v;
    }

    bool DeclaredHere(EntityHandle h)
    {
        if (h.Kind == HandleKind.MethodDefinition) return true;
        if (h.Kind != HandleKind.MemberReference) return false;
        var p = Base(md.GetMemberReference((MemberReferenceHandle)h).Parent);
        return !p.IsNil && p.Kind == HandleKind.TypeDefinition;
    }

    // a compiler-generated type (closure, iterator, async state machine) used by this method
    TypeDefinitionHandle GeneratedOwner(EntityHandle h)
    {
        var t = OwnerType(h);
        while (!t.IsNil && t.Kind == HandleKind.TypeDefinition)
        {
            var th = (TypeDefinitionHandle)t;
            var td = md.GetTypeDefinition(th);
            var tn = md.GetString(td.Name);
            if (tn.Contains('<') && (!Precise || tn.Contains(">d__"))) return th;
            t = td.GetDeclaringType();
        }
        return default;
    }

    IEnumerable<MethodDefinitionHandle> AllMethods(TypeDefinitionHandle th)
    {
        foreach (var m in typeMethods[th]) yield return m;
        foreach (var n in md.GetTypeDefinition(th).GetNestedTypes())
            foreach (var m in AllMethods(n)) yield return m;
    }

    string FieldKey(EntityHandle h)
    {
        if (h.Kind == HandleKind.FieldDefinition)
        {
            var f = md.GetFieldDefinition((FieldDefinitionHandle)h);
            return names.Type(f.GetDeclaringType()) + "::" + md.GetString(f.Name);
        }
        if (h.Kind == HandleKind.MemberReference)
        {
            var r = md.GetMemberReference((MemberReferenceHandle)h);
            if (r.GetKind() != MemberReferenceKind.Field) return null;
            var p = Base(r.Parent);
            if (p.IsNil || p.Kind != HandleKind.TypeDefinition) return null;
            return names.Type(p) + "::" + md.GetString(r.Name);
        }
        return null;
    }

    void CheckCall(EntityHandle h, Action<string> add, string literal, int? i1, int? i2)
    {
        var (type, name) = SimpleName(h);
        if (type == null) return;
        switch (type)
        {
            case "System.Diagnostics.Process" when name == "Start":
            case "System.Diagnostics.ProcessStartInfo" when name == ".ctor":
                add("process"); break;
            case "UnityEngine.Application" when name == "OpenURL":
                add(literal != null && PlainUrl.IsMatch(literal) && !ExeUrlRx.IsMatch(literal) ? "url-info" : "url"); break;
            case "Steamworks.SteamFriends" when name.StartsWith("ActivateGameOverlayToWeb", StringComparison.Ordinal):
                add("url"); break;
            case "Steamworks.SteamUGC" when name.StartsWith("SetItem", StringComparison.Ordinal) || name is "SubmitItemUpdate" or "CreateItem" or "StartItemUpdate" or "DeleteItem" or "SubscribeItem" or "UnsubscribeItem" or "SetUserItemVote":
                add("workshop"); break;
            case "System.Reflection.Assembly" when name == "LoadFrom": add("loader-info"); break;
            case "System.Runtime.Loader.AssemblyLoadContext" when name == "LoadFromStream": add("memload"); break;
            case "System.Reflection.Assembly" when name is "LoadFile" or "UnsafeLoadFrom": add("memload"); break;
            case "System.Reflection.Assembly" when name == "Load" && FirstParamIsByteArray(h): add("memload"); break;
            case "System.Runtime.InteropServices.Marshal" when name is "GetDelegateForFunctionPointer" or "GetFunctionPointerForDelegate": add("dyncode"); break;
            case "System.Type" when name.StartsWith("GetTypeFromProgID", StringComparison.Ordinal) || name.StartsWith("GetTypeFromCLSID", StringComparison.Ordinal): add("com"); break;
            case "Microsoft.Win32.RegistryKey" when name is "SetValue" or "CreateSubKey":
            case "Microsoft.Win32.Registry" when name == "SetValue":
                add("persistence"); break;
            case "System.Environment" when name == "GetFolderPath":
                foreach (var v in new[] { i1, i2 })
                    if (v is 7 or 24) add("persistence");
                    else if (v is 36 or 37 or 41) add("sysdir");
                break;
        }
    }

    (string, string) SimpleName(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.MemberReference:
                var r = md.GetMemberReference((MemberReferenceHandle)h);
                return (SimpleType(r.Parent), md.GetString(r.Name));
            case HandleKind.MethodSpecification:
                return SimpleName(md.GetMethodSpecification((MethodSpecificationHandle)h).Method);
            case HandleKind.MethodDefinition:
                var d = md.GetMethodDefinition((MethodDefinitionHandle)h);
                return (SimpleType(d.GetDeclaringType()), md.GetString(d.Name));
        }
        return (null, null);
    }

    string SimpleType(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeReference:
                var tr = md.GetTypeReference((TypeReferenceHandle)h);
                if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return SimpleType((TypeReferenceHandle)tr.ResolutionScope) + "+" + md.GetString(tr.Name);
                var ns = md.GetString(tr.Namespace);
                return ns.Length > 0 ? ns + "." + md.GetString(tr.Name) : md.GetString(tr.Name);
            case HandleKind.TypeDefinition:
                var td = md.GetTypeDefinition((TypeDefinitionHandle)h);
                var ns2 = md.GetString(td.Namespace);
                return ns2.Length > 0 ? ns2 + "." + md.GetString(td.Name) : md.GetString(td.Name);
            case HandleKind.TypeSpecification:
                var b = Base(h);
                return b.IsNil ? null : SimpleType(b);
        }
        return null;
    }

    bool FirstParamIsByteArray(EntityHandle h)
    {
        if (h.Kind != HandleKind.MemberReference) return false;
        var b = md.GetBlobReader(md.GetMemberReference((MemberReferenceHandle)h).Signature);
        var hdr = b.ReadSignatureHeader();
        if (hdr.IsGeneric) b.ReadCompressedInteger();
        if (b.ReadCompressedInteger() < 1) return false;
        byte rt = b.ReadByte();
        if (rt is 0x12 or 0x11) b.ReadTypeHandle();
        return b.ReadByte() == 0x1D && b.ReadByte() == 0x05;
    }

    public static string Normalize(string name) => name.Contains('<') ? GenNum.Replace(name, "$1#") : name;
}

// Names of types, methods and fields that stay the same across builds: no metadata row numbers, and the running numbers
// the compiler gives closures, lambdas and state machines are dropped.
sealed class Names : ISignatureTypeProvider<string, object>
{
    readonly MetadataReader md;
    public Names(MetadataReader md) => this.md = md;

    public string Type(EntityHandle h) => h.Kind switch
    {
        HandleKind.TypeDefinition => GetTypeFromDefinition(md, (TypeDefinitionHandle)h, 0),
        HandleKind.TypeReference => GetTypeFromReference(md, (TypeReferenceHandle)h, 0),
        HandleKind.TypeSpecification => GetTypeFromSpecification(md, null, (TypeSpecificationHandle)h, 0),
        _ => "?",
    };

    public string MethodId(MethodDefinitionHandle h)
    {
        var d = md.GetMethodDefinition(h);
        return Type(d.GetDeclaringType()) + "::" + CodeAssemblyProfile.Normalize(md.GetString(d.Name)) + Sig(d.DecodeSignature(this, null));
    }

    string Sig(MethodSignature<string> s) => "(" + string.Join(",", s.ParameterTypes) + ")" + s.ReturnType;

    public string Render(EntityHandle h)
    {
        try
        {
            switch (h.Kind)
            {
                case HandleKind.TypeDefinition: case HandleKind.TypeReference: case HandleKind.TypeSpecification: return Type(h);
                case HandleKind.MethodDefinition: return MethodId((MethodDefinitionHandle)h);
                case HandleKind.FieldDefinition:
                    var f = md.GetFieldDefinition((FieldDefinitionHandle)h);
                    return Type(f.GetDeclaringType()) + "::" + CodeAssemblyProfile.Normalize(md.GetString(f.Name));
                case HandleKind.MemberReference:
                    var r = md.GetMemberReference((MemberReferenceHandle)h);
                    var owner = r.Parent.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference or HandleKind.TypeSpecification ? Type(r.Parent) : "?";
                    var name = owner + "::" + CodeAssemblyProfile.Normalize(md.GetString(r.Name));
                    return r.GetKind() == MemberReferenceKind.Method ? name + Sig(r.DecodeMethodSignature(this, null)) : name + ":" + r.DecodeFieldSignature(this, null);
                case HandleKind.MethodSpecification:
                    var ms = md.GetMethodSpecification((MethodSpecificationHandle)h);
                    return Render(ms.Method) + "<" + string.Join(",", ms.DecodeSignature(this, null)) + ">";
                case HandleKind.StandaloneSignature: return "sig";
            }
        }
        catch { }
        return "?" + h.Kind;
    }

    public string GetArrayType(string e, ArrayShape s) => e + "[" + new string(',', s.Rank - 1) + "]";
    public string GetByReferenceType(string e) => e + "&";
    public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr" + Sig(s);
    public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g + "<" + string.Join(",", a) + ">";
    public string GetGenericMethodParameter(object c, int i) => "!!" + i;
    public string GetGenericTypeParameter(object c, int i) => "!" + i;
    public string GetModifiedType(string m, string u, bool req) => u;
    public string GetPinnedType(string e) => e;
    public string GetPointerType(string e) => e + "*";
    public string GetPrimitiveType(PrimitiveTypeCode t) => t.ToString();
    public string GetSZArrayType(string e) => e + "[]";
    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k)
    {
        var td = r.GetTypeDefinition(h);
        var n = CodeAssemblyProfile.Normalize(r.GetString(td.Name));
        var outer = td.GetDeclaringType();
        if (!outer.IsNil) return GetTypeFromDefinition(r, outer, 0) + "/" + n;
        var ns = r.GetString(td.Namespace);
        return ns.Length > 0 ? ns + "." + n : n;
    }
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k)
    {
        var tr = r.GetTypeReference(h);
        var n = r.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference) return GetTypeFromReference(r, (TypeReferenceHandle)tr.ResolutionScope, 0) + "/" + n;
        var ns = r.GetString(tr.Namespace);
        return ns.Length > 0 ? ns + "." + n : n;
    }
    public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) =>
        r.GetTypeSpecification(h).DecodeSignature(this, c);
}
