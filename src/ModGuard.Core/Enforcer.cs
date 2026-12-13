using System.Security.Cryptography;
using System.Text;
namespace ModGuard;

// Turns a scan into decisions and applies them before the game reads its enabled list.
public static class Enforcer
{
    // Installed guards enforce by default; an edition-specific mode setting can turn it off for tests.
    public static bool Enforce => TestSwitches.Get("MODE") is { } m
        ? m.Equals("enforce", StringComparison.OrdinalIgnoreCase)
        : Protection.Installed || File.Exists(NormalStatePath);

    // Written by the installer in normal mode (no administrator rights, guard in the player's own folder).
    public static string NormalStatePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Edition.Current.LocalRootName, "normal.txt");

    public static string ProtectedTrustDir => Path.Combine(Edition.Current.AdminRoot, Trust.ProtectedDirName);
    public static bool Advanced(GamePaths p) => Protection.Load(p) != null;

    static string TrustRequestPath(GamePaths p) => Path.Combine(p.GuardDir, Trust.RequestFile);

    static void Request(GamePaths p, TrustRequest request)
    {
        Directory.CreateDirectory(p.GuardDir);
        File.AppendAllText(TrustRequestPath(p), Trust.Format(request) + Environment.NewLine, new UTF8Encoding(false));
    }

    // allow.txt: one line per mod, "packageId<TAB>sha256,sha256,...": the exact set of PE files the user approved.
    // Phase 2 keeps it next to the report; the protected directory comes with the installer.
    public static void AddAllow(GamePaths p, ModReport m)
    {
        AddAllow(p, m.Mod.PackageId, m.Files.Where(f => f.Scan.Kind != "text").Select(f => f.Scan.Sha), m.Mod.Name);
        try { TrustProfiles.Save(p, m.Mod.PackageId, TrustProfiles.Create(m)); }
        catch (Exception e) { Log.Write($"trust profile save failed for {m.Mod.PackageId}: {e}"); }
    }

    public static void AddAllow(GamePaths p, string packageId, IEnumerable<string> pe)
        => AddAllow(p, packageId, pe, packageId);

    static void AddAllow(GamePaths p, string packageId, IEnumerable<string> pe, string name)
    {
        var id = packageId.ToLowerInvariant();
        if (Advanced(p))
        {
            Request(p, new TrustRequest
            {
                Kind = "allow",
                Id = id,
                Name = name,
                Hashes = pe.Where(h => h != null).ToArray(),
            });
            return;
        }
        var path = Path.Combine(p.GuardDir, "allow.txt");
        var lines = (File.Exists(path) ? File.ReadAllLines(path) : Array.Empty<string>())
            .Where(l => !l.Split('\t')[0].Trim().Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
        lines.Add(id + "\t" + string.Join(",", pe));
        File.WriteAllLines(path + ".tmp", lines, new UTF8Encoding(false));
        File.Move(path + ".tmp", path, true);
    }

    public static Dictionary<string, HashSet<string>> LoadAllow(GamePaths p)
    {
        var dir = Advanced(p) ? ProtectedTrustDir : p.GuardDir;
        return ReadAllow(Path.Combine(dir, "allow.txt"));
    }

    static Dictionary<string, HashSet<string>> ReadAllow(string f)
    {
        var d = new Dictionary<string, HashSet<string>>();
        if (!File.Exists(f)) return d;
        foreach (var line in File.ReadAllLines(f))
        {
            var parts = line.Split('\t');
            if (parts.Length < 1 || parts[0].Trim().Length == 0 || line.StartsWith("#")) continue;
            d[parts[0].Trim().ToLowerInvariant()] = new HashSet<string>(
                (parts.Length > 1 ? parts[1] : "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
        }
        return d;
    }

    internal static Dictionary<string, HashSet<string>> ReadAllowFile(string path) => ReadAllow(path);

    // Identity problems cannot be approved: the user would be trusting a name, not the files behind it.
    public static readonly HashSet<string> Unapprovable = new() { "duplicate", "impersonate" };
    public static bool IdentityIssue(ModReport m) => m.Judged.Any(j => j.Effective.Any(f => Unapprovable.Contains(f.Rule)));

    public static void RemoveAllow(GamePaths p, string packageId)
    {
        try
        {
            if (Advanced(p))
            {
                Request(p, new TrustRequest { Kind = "unallow", Id = packageId });
                return;
            }
            var path = Path.Combine(p.GuardDir, "allow.txt");
            if (!File.Exists(path)) return;
            var lines = File.ReadAllLines(path).Where(l => !l.Split('\t')[0].Trim().Equals(packageId, StringComparison.OrdinalIgnoreCase)).ToList();
            File.WriteAllLines(path + ".tmp", lines, new UTF8Encoding(false));
            File.Move(path + ".tmp", path, true);
        }
        finally
        {
            try { TrustProfiles.Delete(p, packageId); }
            catch (Exception e) { Log.Write($"trust profile delete failed for {packageId}: {e}"); }
        }
    }

    // Plain lists of package ids in the guard folder: restore-request.txt (mods the player chose to reopen, applied at
    // the next start) and distrust.txt (core libraries the player does not trust, disabled like any other mod).
    public const string RestoreList = "restore-request.txt", DistrustList = "distrust.txt";

    public static HashSet<string> ReadList(GamePaths p, string name)
    {
        var dir = name == DistrustList && Advanced(p) ? ProtectedTrustDir : p.GuardDir;
        var f = Path.Combine(dir, name);
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(f))
            foreach (var l in File.ReadAllLines(f).Select(l => l.Trim()))
                if (l.Length > 0 && !l.StartsWith('#')) set.Add(l);
        return set;
    }

    public static void WriteList(GamePaths p, string name, IEnumerable<string> ids)
    {
        if (name == DistrustList && Advanced(p))
        {
            var current = ReadList(p, DistrustList);
            var desired = new HashSet<string>(ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim().ToLowerInvariant()), StringComparer.OrdinalIgnoreCase);
            foreach (var id in desired.Where(id => !current.Contains(id)))
                Request(p, new TrustRequest { Kind = "distrust", Id = id });
            foreach (var id in current.Where(id => !desired.Contains(id)))
                Request(p, new TrustRequest { Kind = "undistrust", Id = id, Name = id });
            return;
        }
        var f = Path.Combine(p.GuardDir, name);
        var all = ids.ToList();
        if (all.Count == 0) { File.Delete(f); return; }
        File.WriteAllLines(f + ".tmp", all, new UTF8Encoding(false));
        File.Move(f + ".tmp", f, true);
    }

    public static List<TrustRequest> PendingTrust(GamePaths p)
    {
        if (Advanced(p))
        {
            var requestFile = TrustRequestPath(p);
            var requests = File.Exists(requestFile) ? Trust.Parse(File.ReadAllLines(requestFile)) : new List<TrustRequest>();
            return Trust.NeedsConfirm(Trust.Net(requests), LoadAllow(p), ReadList(p, DistrustList));
        }

        var seenPath = Trust.SeenPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Edition.Current.LocalRootName, p.GuardDir);
        var current = LoadAllow(p);
        var additions = current.Select(kv => new TrustRequest
        {
            Kind = "allow",
            Id = kv.Key,
            Name = kv.Key,
            Hashes = kv.Value.ToArray(),
        });
        return Trust.NeedsConfirm(additions, ReadAllow(seenPath), null);
    }

    // Latest entry per mod in pending-disabled.txt: where it stood in the list and why it was turned off.
    public static Dictionary<string, (string Raw, int Index, string Prev, string Reason)> DisabledHistory(GamePaths p)
    {
        var d = new Dictionary<string, (string, int, string, string)>(StringComparer.OrdinalIgnoreCase);
        var f = Path.Combine(p.GuardDir, "pending-disabled.txt");
        if (!File.Exists(f)) return d;
        foreach (var line in File.ReadAllLines(f))
        {
            var c = line.Split('\t');
            if (c.Length < 4 || !int.TryParse(c[1], out var i)) continue;
            d[Host.Game.Normalize(c[0])] = (c[0], i, c[2], c[3]);
        }
        return d;
    }

    // Puts mods the player chose to reopen back where they were in the list (after the same neighbour if it is still there).
    public static List<string> ApplyRestoreRequests(GamePaths p)
    {
        var done = new List<string>();
        var req = ReadList(p, RestoreList);
        if (req.Count == 0) return done;
        var active = Host.Game.ReadActive(p);
        var insert = new List<(string Raw, int Index)>();
        foreach (var h in DisabledHistory(p).Where(kv => req.Contains(kv.Key)).Select(kv => kv.Value).OrderBy(h => h.Index))
        {
            if (active.Count == 0 || active.Any(n => Host.Game.Normalize(n.Trim().ToLowerInvariant()) == Host.Game.Normalize(h.Raw))) continue;
            var anchor = active.FindIndex(n => n.Trim().Equals(h.Prev, StringComparison.OrdinalIgnoreCase));
            var index = anchor >= 0 ? anchor + 1 : Math.Clamp(h.Index, 1, active.Count);
            insert.Add((h.Raw, index));
            active.Insert(index, h.Raw);
            done.Add(h.Raw);
        }
        if (done.Count > 0)
            Host.Game.InsertActive(p, insert);
        File.Delete(Path.Combine(p.GuardDir, RestoreList));
        Log.Write($"reopened {done.Count} mods the player chose: {string.Join(", ", done)}");
        return done;
    }

    // Normal mode turns off only what a game mod has no business doing; the rest keeps loading and is listed on the page.
    public static readonly HashSet<string> NormalBlock = new()
    {
        "network", "process", "memload", "dyncode", "payload", "persistence", "sysdir", "workshop", "duplicate", "impersonate",
        // These reach other programs without starting a child of the game, so the job object does not stop them.
        "inject", "com", "wmi", "powershell",
    };

    // Approved by the player and unchanged since: the same packageId with exactly the approved program files.
    public static bool Approved(ModReport m, Dictionary<string, HashSet<string>> allow, ISet<string> distrust)
    {
        var pe = m.Files.Where(f => f.Scan.Kind != "text").Select(f => f.Scan.Sha).ToList();
        return allow.TryGetValue(m.Mod.PackageId, out var h) && pe.All(s => s != null) && h.SetEquals(pe)
            && !(distrust != null && distrust.Contains(Host.Game.Normalize(m.Mod.PackageId))) && !IdentityIssue(m);
    }

    // distrust: mods the player chose to turn off; they go off even if approved before.
    public static List<ModReport> Decide(RunReport rr, Dictionary<string, HashSet<string>> allow, ISet<string> distrust = null)
    {
        var list = new List<ModReport>();
        foreach (var m in rr.Mods)
        {
            if (Approved(m, allow, distrust)) { rr.Trusted.Add(m); continue; }
            if (!m.Suspicious) continue;
            bool off = distrust != null && distrust.Contains(Host.Game.Normalize(m.Mod.PackageId));
            if (rr.Advanced || off || m.Judged.Any(j => j.Effective.Any(f => NormalBlock.Contains(f.Rule)))) list.Add(m);
            else rr.Flagged.Add(m.Mod.PackageId);
        }
        return list;
    }

    public const int CoreLibraryMinAuthors = 3;

    // High-confidence list: mods that active mods from at least 3 other authors hard-depend on. Disabling them breaks
    // so many mods that the game resets the whole list, so they keep loading and the player is asked afterwards.
    // Counting distinct authors keeps one attacker from faking a library with a few of their own mods.
    public static HashSet<string> CoreLibraries(RunReport rr, GamePaths p, ISet<string> suspicious)
    {
        static string Norm(string a) => (a ?? "").Trim().ToLowerInvariant();
        var authors = new Dictionary<string, HashSet<string>>();
        foreach (var m in rr.Mods)
            foreach (var d in m.Mod.Deps)
            {
                if (!authors.TryGetValue(d, out var set)) authors[d] = set = new HashSet<string>();
                set.Add(Norm(m.Mod.Author));
            }
        var libs = new HashSet<string>();
        foreach (var m in rr.Mods)
            if (authors.TryGetValue(m.Mod.PackageId, out var set) && set.Count(a => a != Norm(m.Mod.Author)) >= CoreLibraryMinAuthors)
                libs.Add(m.Mod.PackageId);
        // A library only loads if its own dependencies load (measured: Milira kept, AncotLibrary disabled -> list reset).
        var byId = rr.Mods.GroupBy(m => m.Mod.PackageId).ToDictionary(g => g.Key, g => g.First());
        var queue = new Queue<string>(libs);
        while (queue.Count > 0)
            if (byId.TryGetValue(queue.Dequeue(), out var lib))
                foreach (var d in lib.Mod.Deps)
                    if (byId.ContainsKey(d) && libs.Add(d)) queue.Enqueue(d);

        // A suspicious mod only stays on the list with at least 1000 Workshop subscribers (a poisoned mod that popular
        // would draw warnings in its comments).
        foreach (var id in libs.Where(id => byId.TryGetValue(id, out var m) && IdentityIssue(m)).ToList())
        {
            libs.Remove(id);
            rr.LibraryRejected[id] = "packageId 和别的文件夹重复或冒用官方名字";
        }
        var check = libs.Where(suspicious.Contains).ToList();
        if (check.Count == 0) return libs;
        var wid = check.ToDictionary(id => id, id => WorkshopInfo.WorkshopId(byId[id].Mod));
        var info = WorkshopInfo.Get(p, wid.Values.Where(v => v != null).Distinct().ToList(), TimeSpan.FromSeconds(3));
        foreach (var id in check)
        {
            string why = null;
            if (wid[id] == null) why = "不是创意工坊 mod";
            else if (!info.TryGetValue(wid[id], out var w) || w.Subs < 0) why = "查不到订阅数";
            else if (w.Subs < WorkshopInfo.MinSubs) why = $"订阅 {w.Subs}，不足 {WorkshopInfo.MinSubs}";
            if (why == null) continue;
            libs.Remove(id);
            rr.LibraryRejected[id] = why;
        }
        return libs;
    }

    // Level 2 (guard itself failed): keep only official content and approved mods for this session.
    public static List<string> SafeModeTargets(GamePaths p, List<string> active, Dictionary<string, HashSet<string>> allow)
    {
        var official = Host.Game.OfficialIds(p);
        Dictionary<string, ModInfo> index;
        try { index = Host.Game.Index(p); }
        catch { index = null; }

        var confirmed = allow;
        if (!Advanced(p))
        {
            var seenPath = Trust.SeenPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Edition.Current.LocalRootName, p.GuardDir);
            var seen = ReadAllow(seenPath);
            confirmed = allow.Where(kv => seen.TryGetValue(kv.Key, out var hashes) && hashes.SetEquals(kv.Value))
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        }

        var targets = new List<string>();
        foreach (var raw in active)
        {
            if (official.Contains(raw)) continue;
            var id = Host.Game.Normalize(raw);
            if (!confirmed.TryGetValue(id, out var allowed) || index == null ||
                !index.TryGetValue(id, out var mod) || mod.Dirs.Count != 1)
            {
                targets.Add(raw);
                continue;
            }
            bool identityClean;
            try { identityClean = !Host.Game.IdentityFindings(mod, official).Any(); }
            catch { identityClean = false; }
            if (!identityClean) { targets.Add(raw); continue; }
            var hashes = PeHashes(mod.Dirs[0]);
            if (hashes == null || !hashes.SetEquals(allowed)) targets.Add(raw);
        }
        return targets;
    }

    static HashSet<string> PeHashes(string dir)
    {
        try
        {
            var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
            var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.EnumerateFiles(dir, "*", options))
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (stream.Length < 64 || stream.ReadByte() != 'M' || stream.ReadByte() != 'Z') continue;
                if (stream.Length > Scanner.MaxFileSize) return null;
                stream.Position = 0;
                using var sha = SHA256.Create();
                hashes.Add(Convert.ToHexString(sha.ComputeHash(stream)));
            }
            return hashes;
        }
        catch { return null; }
    }

    // Mods that hard-depend on a disabled mod are disabled too: otherwise their defs fail to load and the game
    // resets the whole mod list to Core ("Caught exception while loading play data ... Resetting mods config").
    public static Dictionary<string, string> WithDependents(RunReport rr, IEnumerable<ModReport> suspicious)
    {
        var why = suspicious.ToDictionary(m => m.Mod.PackageId, _ => "suspicious");
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (var m in rr.Mods)
            {
                if (why.ContainsKey(m.Mod.PackageId)) continue;
                // Addons often only declare loadAfter (measured: undeclared Milira addons still made the game reset the list).
                var src = rr.Libraries.Contains(m.Mod.PackageId) ? m.Mod.Deps : m.Mod.Deps.Concat(m.Mod.After);
                var dep = src.FirstOrDefault(d => why.ContainsKey(d) && !rr.Official.Contains(d));
                if (dep != null) { why[m.Mod.PackageId] = "depends:" + dep; changed = true; }
            }
        }
        return why;
    }

    public static List<string> Disable(GamePaths p, ICollection<string> packageIds, string reason) =>
        Disable(p, packageIds.ToDictionary(x => x, _ => reason));

    public static List<string> Disable(GamePaths p, IDictionary<string, string> reasons)
    {
        var done = new List<string>();
        if (reasons.Count == 0) return done;
        var cfg = Host.Game.ActiveListPath(p);
        Directory.CreateDirectory(p.GuardDir);
        File.Copy(cfg, Path.Combine(p.GuardDir, Edition.Current.ActiveListBackupName), true);
        var backupsDir = Path.Combine(p.GuardDir, "backups");
        Directory.CreateDirectory(backupsDir);
        var backupBase = Path.GetFileNameWithoutExtension(Edition.Current.ActiveListBackupName);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", System.Globalization.CultureInfo.InvariantCulture);
        File.Copy(cfg, Path.Combine(backupsDir, backupBase + "-" + stamp + ".xml"), true);
        foreach (var old in Directory.GetFiles(backupsDir, backupBase + "-*.xml")
            .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase).Skip(20))
            File.Delete(old);
        var entries = Host.Game.ReadActiveEntries(p);
        var ids = reasons.ToDictionary(kv => Host.Game.Normalize(kv.Key), kv => kv.Value, StringComparer.OrdinalIgnoreCase);
        var official = Host.Game.OfficialIds(p);
        var pending = new StringBuilder();
        foreach (var entry in entries)
        {
            var raw = entry.Raw;
            if (official.Contains(raw)) continue;
            if (!ids.TryGetValue(Host.Game.Normalize(raw), out var reason)) continue;
            pending.Append(raw).Append('\t').Append(entry.Index).Append('\t').Append(entry.Previous).Append('\t').Append(reason).Append('\t').AppendLine(DateTime.Now.ToString("s"));
            done.Add(raw);
        }
        if (done.Count == 0) return done;
        Host.Game.RemoveActive(p, done);
        File.AppendAllText(Path.Combine(p.GuardDir, "pending-disabled.txt"), pending.ToString(), new UTF8Encoding(false));
        return done;
    }

    // What this session allowed, for the in-game companion mod to cross-check.
    public static void WriteSession(GamePaths p, RunReport rr, ICollection<ModReport> disabled)
    {
        var off = new HashSet<ModReport>(disabled);
        var sb = new StringBuilder();
        sb.AppendLine($"# {Edition.Current.ProductName} session pid={Environment.ProcessId} {DateTime.Now:s}");
        foreach (var m in rr.Mods.Where(m => !off.Contains(m)))
            foreach (var (path, scan) in m.Files.Where(f => f.Scan.Kind != "text"))
                sb.Append(m.Mod.PackageId).Append('\t').Append(scan.Sha).Append('\t').AppendLine(path);
        File.WriteAllText(Path.Combine(p.GuardDir, "session.txt"), sb.ToString(), new UTF8Encoding(false));
    }
}
