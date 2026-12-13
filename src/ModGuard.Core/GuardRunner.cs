using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModGuard;

public sealed class ModReport
{
    public ModInfo Mod;
    public List<(string Path, FileScan Scan)> Files = new();
    public List<(string Path, FileScan Scan, List<Finding> Effective)> Judged = new();
    // The product mod itself: never turned off.
    public bool Self;
    public bool Suspicious => !Self && Judged.Any(f => f.Effective.Any(x => !Scanner.InfoRules.Contains(x.Rule)));
}

public sealed class RunReport
{
    public List<ModReport> Mods = new();
    public List<string> MissingActive = new();
    public int PeFiles, AllFiles, Rescanned;
    public bool Enforced;
    public List<string> Deferred = new();
    // Advanced mode: the admin component is installed. Normal mode leaves mods that only look unusual on (Flagged).
    public bool Advanced;
    public List<string> Flagged = new();
    // Approved by the player and unchanged since: loaded without conditions, and the watcher starts their programs.
    public List<ModReport> Trusted = new();
    public Dictionary<string, TrustChange> TrustChanges = new(StringComparer.OrdinalIgnoreCase);
    public string SelfDir;
    public HashSet<string> Libraries = new();
    public Dictionary<string, string> LibraryRejected = new();
    public HashSet<string> Official = new();
    public string Recovery;
    public Dictionary<string, string> Reasons = new();
    public int Dependents;
    public List<string> Disabled = new();
    public List<string> Active = new();
    public double Seconds;
    // Mods turned off at an earlier start and still installed but not active: scanned again for the in-game page only.
    public List<ModReport> Earlier = new();
    public Dictionary<string, string> EarlierReasons = new(StringComparer.OrdinalIgnoreCase);
}

public static class GuardRunner
{
    // Kept for the whole process lifetime so scanned files cannot be swapped before the game loads them.
    static readonly ConcurrentBag<FileStream> Held = new();

    public static void RunAtStartup()
    {
        var paths = Host.Game.Detect();
        Lang.Current = Host.Game.Language(paths);
        Directory.CreateDirectory(paths.GuardDir);
        Log.FilePath = Path.Combine(paths.GuardDir, "guard.log");
        Log.Write($"start pid={Environment.ProcessId} game={paths.GameDir} savedata={paths.SaveDataDir}");
        bool enforce = Enforcer.Enforce;
        Dictionary<string, HashSet<string>> allow = null;
        try
        {
            allow = Enforcer.LoadAllow(paths);
            var state = Protection.Load(paths);
            if (enforce && state != null) Protection.AtStartup(paths, state, allow);
            var report = Run(paths, holdHandles: true, enforce, allow);
            Last = report; LastPaths = paths;
            if (enforce)
                try { Notifier.Show(paths, report); }
                catch (Exception e) { Log.Write("notify failed: " + e); }
            if (enforce && MonitorNotice != null)
                try { Notifier.Alert(MonitorNotice, "上一局游戏里有 mod 读取了你的敏感文件，守卫结束了游戏。"); }
                catch (Exception e) { Log.Write("notify failed: " + e); }
            if (enforce && FakeSteamNotice != null)
                try { Notifier.Alert(FakeSteamNotice, "上一局游戏里出现了冒充 Steam 的内容。"); }
                catch (Exception e) { Log.Write("notify failed: " + e); }
            Log.Write($"done mods={report.Mods.Count} suspicious={report.Mods.Count(m => m.Suspicious)} disabled={report.Disabled.Count} pe={report.PeFiles} rescanned={report.Rescanned} held={Held.Count} {report.Seconds:F2}s mode={(enforce ? "enforce" : "report")}");
        }
        catch (Exception e)
        {
            Log.Write("GUARD FAILED " + e);
            if (!enforce) return;
            try
            {
                allow ??= new();
                var activeIds = Host.Game.ReadActive(paths);
                var off = Enforcer.Disable(paths, Enforcer.SafeModeTargets(paths, activeIds, allow), "guard-failed");
                Log.Write($"safe mode: disabled {off.Count} mods not yet approved");
            }
            catch (Exception e2) { Log.Write("SAFE MODE FAILED " + e2); }
        }
        if (enforce)
            try { Runtime.Protect(paths); }
            catch (Exception e) { Log.Write("runtime protection failed: " + e); }
    }

    // advanced: null = the installed mode; the offline tool can force one.
    public static RunReport Run(GamePaths paths, bool holdHandles, bool enforce = false, Dictionary<string, HashSet<string>> allow = null, bool? advanced = null)
    {
        var sw = Stopwatch.StartNew();
        var rr = new RunReport();
        Directory.CreateDirectory(paths.GuardDir);
        var cachePath = Path.Combine(paths.GuardDir, $"scan-cache-v{Scanner.RulesVersion}.json");
        var cache = LoadCache(cachePath);
        var gameNames = Host.Game.GameAssemblyNames(paths);

        var recovery = enforce ? Host.Game.AfterGameReset(paths) : null;
        if (enforce)
            try { Enforcer.ApplyRestoreRequests(paths); }
            catch (Exception e) { Log.Write("reopen failed: " + e.Message); }
        var active = Host.Game.ReadActive(paths);
        rr.Active = active;
        var index = Host.Game.Index(paths);
        var official = Host.Game.OfficialIds(paths);
        rr.Official = official;
        foreach (var raw in active)
        {
            if (official.Contains(raw)) continue;
            var id = Host.Game.Normalize(raw);
            if (!index.TryGetValue(id, out var mi))
            {
                if (!Host.Game.IsOfficial(id)) rr.MissingActive.Add(raw);
                continue;
            }
            if (rr.Mods.Any(m => m.Mod == mi)) continue;
            rr.Mods.Add(new ModReport { Mod = mi });
        }
        if (enforce)
        {
            var activeIds = active.Select(Host.Game.Normalize).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, h) in Enforcer.DisabledHistory(paths))
            {
                if (h.Reason != "suspicious" && !h.Reason.StartsWith("depends:", StringComparison.Ordinal)) continue;
                if (activeIds.Contains(id) || !index.TryGetValue(id, out var mi)) continue;
                if (rr.Mods.Any(m => m.Mod == mi) || rr.Earlier.Any(m => m.Mod == mi)) continue;
                rr.Earlier.Add(new ModReport { Mod = mi });
                rr.EarlierReasons[id] = h.Reason;
            }
        }
        var earlier = rr.Earlier.ToHashSet();

        var opt = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        var work = rr.Mods.Concat(rr.Earlier).SelectMany(m => m.Mod.Dirs.SelectMany(d => Directory.EnumerateFiles(d, "*", opt)).Select(f => (m, f))).ToList();
        rr.AllFiles = work.Count;
        int rescanned = 0, peCount = 0;
        var results = new ConcurrentBag<(ModReport m, string f, FileScan s)>();
        Parallel.ForEach(work, w =>
        {
            FileStream fs = null;
            try
            {
                fs = new FileStream(w.f, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (fs.Length < 64 || fs.ReadByte() != 'M' || fs.ReadByte() != 'Z')
                {
                    var ts = TextScan(w.f, fs, Host.Game.GameReads(w.m.Mod, w.f));
                    if (ts != null) results.Add((w.m, w.f, ts));
                    return;
                }
                Interlocked.Increment(ref peCount);
                FileScan scan;
                if (fs.Length > Scanner.MaxFileSize)
                    scan = new FileScan { Kind = "unparsable", Findings = { new Finding { Rule = "unparsable", Detail = "文件过大" } } };
                else
                {
                    fs.Position = 0;
                    var data = new byte[fs.Length]; fs.ReadExactly(data);
                    var sha = Convert.ToHexString(SHA256.HashData(data));
                    if (!cache.TryGetValue(sha, out scan))
                    {
                        scan = Scanner.Scan(data, sha, gameNames);
                        cache[sha] = scan; Interlocked.Increment(ref rescanned);
                    }
                }
                results.Add((w.m, w.f, scan));
                if (holdHandles && !earlier.Contains(w.m)) { Held.Add(fs); fs = null; }
            }
            catch (Exception e)
            {
                Log.Write($"file error {w.f}: {e.GetType().Name} {e.Message}");
                results.Add((w.m, w.f, new FileScan { Kind = "unparsable", Findings = { new Finding { Rule = "unparsable", Detail = "守卫检查不了这个文件：" + e.GetType().Name } } }));
            }
            finally { fs?.Dispose(); }
        });
        foreach (var g in results.GroupBy(x => x.m))
        {
            g.Key.Files.AddRange(g.OrderBy(x => x.f).Select(x => (x.f, x.s)));
            foreach (var (f, s) in g.Key.Files) g.Key.Judged.Add((f, s, Judge(g.Key.Mod, s, gameNames)));
        }
        var loadedLastGame = Runtime.ReadEvents(paths).Where(e => e.Kind == "inactiveload").Select(e => e.Root).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var m in rr.Mods.Concat(rr.Earlier)) DemoteInactive(m, loadedLastGame);
        foreach (var m in rr.Mods.Concat(rr.Earlier))
        {
            // The game keys mods by packageId only: with several folders claiming one id it loads whichever it finds
            // first, so a copied id can take over a trusted mod's place in the list.
            var id = Host.Game.IdentityFindings(m.Mod, rr.Official).ToList();
            if (m.Mod.Dirs.Count > 1)
                id.Add(new Finding { Rule = "duplicate", Detail = "多个文件夹使用同一个 packageId：" + string.Join(" ; ", m.Mod.Dirs) });
            if (id.Count > 0) m.Judged.Add((Host.Game.IdentityPath(m.Mod), new FileScan { Kind = "text" }, id));
        }
        MarkSelf(paths, rr);
        foreach (var (kind, root, what) in Runtime.ReadEvents(paths))
        {
            if (kind != "memload") continue;
            var m = rr.Mods.Concat(rr.Earlier).FirstOrDefault(x => x.Mod.Dirs.Any(d => string.Equals(Path.GetFullPath(d).TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)));
            m?.Judged.Add((root, new FileScan { Kind = "text" }, new() { new Finding { Rule = "memload", Detail = "上一局游戏里从内存加载了程序 " + what } }));
        }
        FakeSteamNotice = FakeSteam(paths, rr, enforce);
        MonitorNotice = Monitored(paths, rr, enforce);
        rr.PeFiles = peCount; rr.Rescanned = rescanned; rr.Recovery = recovery;
        SaveCache(cachePath, cache);
        allow ??= Enforcer.LoadAllow(paths);
        rr.Advanced = advanced ?? Protection.Load(paths) != null;
        var distrust = Enforcer.ReadList(paths, Enforcer.DistrustList);
        if (enforce && !rr.Advanced) ConfirmNormalTrust(paths, index, allow);
        // A suspicious mod stays enabled only if it was approved and its PE files are exactly the approved ones (no more, no fewer).
        var decided = Enforcer.Decide(rr, allow, distrust);
        foreach (var m in rr.Trusted)
        {
            var id = "";
            try
            {
                id = m.Mod.PackageId?.ToLowerInvariant() ?? "";
                var hashes = TrustProfiles.CurrentHashes(m);
                var profile = TrustProfiles.Load(paths, id);
                if (profile == null || !TrustProfiles.HashesEqual(profile.Hashes, hashes))
                    TrustProfiles.Save(paths, id, TrustProfiles.Create(m));
            }
            catch (Exception e) { Log.Write($"trust profile update failed for {id}: {e}"); }
        }
        foreach (var m in rr.Mods.Concat(rr.Earlier))
        {
            var id = "";
            try
            {
                id = m.Mod.PackageId?.ToLowerInvariant() ?? "";
                if (!allow.TryGetValue(id, out var approved) || !m.Suspicious || rr.Trusted.Contains(m)) continue;
                var hashes = TrustProfiles.CurrentHashes(m);
                if (TrustProfiles.HashesEqual(approved, hashes)) continue;
                var profile = TrustProfiles.Load(paths, id);
                if (profile != null && !TrustProfiles.HashesEqual(profile.Hashes, approved)) profile = null;
                rr.TrustChanges[id] = TrustProfiles.CompareCached(paths, id, profile, m);
            }
            catch (Exception e) { Log.Write($"trust profile compare failed for {id}: {e}"); }
        }
        if (enforce && !rr.Advanced) SyncNormalTrustSnapshot(paths);
        rr.Libraries = Enforcer.CoreLibraries(rr, paths, decided.Select(m => m.Mod.PackageId).ToHashSet());
        rr.Libraries.RemoveWhere(distrust.Contains);
        rr.Deferred = decided.Where(m => rr.Libraries.Contains(m.Mod.PackageId)).Select(m => m.Mod.PackageId).ToList();
        decided = decided.Where(m => !rr.Libraries.Contains(m.Mod.PackageId)).ToList();
        if (enforce && rr.Advanced)
            File.WriteAllLines(Path.Combine(paths.GuardDir, "confirm-pending.txt"), rr.Deferred);
        if (enforce)
        {
            rr.Enforced = true;
            var reasons = Enforcer.WithDependents(rr, decided);
            rr.Reasons = reasons;
            rr.Dependents = reasons.Count - decided.Count;
            rr.Disabled = Enforcer.Disable(paths, reasons);
            Enforcer.WriteSession(paths, rr, rr.Mods.Where(m => reasons.ContainsKey(m.Mod.PackageId)).ToList());
            Host.Game.SaveExpected(paths);
        }
        else
        {
            var reasons = Enforcer.WithDependents(rr, decided);
            rr.Reasons = reasons;
            rr.Dependents = reasons.Count - decided.Count;
            rr.Disabled = reasons.Keys.ToList();
        }
        rr.Seconds = sw.Elapsed.TotalSeconds;
        File.WriteAllText(Path.Combine(paths.GuardDir, "report.txt"), Format(rr) + NetworkSummary(paths, rr)
            + (FakeSteamNotice == null ? "" : "\n== 上一局的内存巡检 ==\n" + FakeSteamNotice + "\n")
            + (MonitorNotice == null ? "" : "\n== 上一局的后台监视 ==\n" + MonitorNotice + "\n"), new UTF8Encoding(true));
        return rr;
    }

    static void ConfirmNormalTrust(GamePaths paths, Dictionary<string, ModInfo> index, Dictionary<string, HashSet<string>> allow)
    {
        var seenPath = Trust.SeenPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Edition.Current.LocalRootName, paths.GuardDir);
        var seen = Enforcer.ReadAllowFile(seenPath);
        var additions = new List<TrustRequest>();
        foreach (var kv in allow.ToList())
        {
            var request = new TrustRequest
            {
                Kind = "allow",
                Id = kv.Key,
                Name = index.TryGetValue(kv.Key, out var mod) ? mod.Name : kv.Key,
                Hashes = kv.Value.ToArray(),
            };
            TrustRequest parsed = null;
            try { parsed = Trust.Parse(new[] { Trust.Format(request) }).FirstOrDefault(); }
            catch (ArgumentException) { }
            if (parsed == null)
            {
                Enforcer.RemoveAllow(paths, kv.Key);
                allow.Remove(kv.Key);
                Log.Write("trust rejected invalid allow entry");
            }
            else additions.Add(parsed);
        }
        var pending = Trust.NeedsConfirm(additions, seen, null);
        if (pending.Count > 0)
        {
            var confirmed = Notifier.Confirm(Trust.ConfirmText(pending), "信任列表里多了 mod，询问玩家是否确认");
            foreach (var request in pending)
            {
                if (confirmed) Log.Write("trust accepted: " + request.Id);
                else
                {
                    Enforcer.RemoveAllow(paths, request.Id);
                    allow.Remove(request.Id);
                    Log.Write("trust rejected: " + request.Id);
                }
            }
        }
    }

    static void SyncNormalTrustSnapshot(GamePaths paths)
    {
        var seenPath = Trust.SeenPath(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Edition.Current.LocalRootName, paths.GuardDir);
        var allowPath = Path.Combine(paths.GuardDir, "allow.txt");
        var lines = File.Exists(allowPath) ? File.ReadAllLines(allowPath) : Array.Empty<string>();
        var previous = File.Exists(seenPath) ? File.ReadAllLines(seenPath) : Array.Empty<string>();
        if (!File.Exists(seenPath) || !previous.SequenceEqual(lines, StringComparer.Ordinal))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(seenPath));
            File.WriteAllLines(seenPath + ".tmp", lines, new UTF8Encoding(false));
            File.Move(seenPath + ".tmp", seenPath, true);
        }
    }

    public static string FakeSteamNotice, MonitorNotice;

    public static string SelfPackageId => Edition.Current.SelfPackageId;
    public static string SelfWorkshopId => Edition.Current.SelfWorkshopId;

    // The edition package carries the installer, which the rules would flag. It is recognised by its Workshop item, or by
    // every program file being one the installed guard already has; any other copy is judged like every mod.
    static void MarkSelf(GamePaths paths, RunReport rr)
    {
        var m = rr.Mods.FirstOrDefault(x => x.Mod.PackageId == SelfPackageId && x.Mod.Dirs.Count == 1);
        if (m == null) return;
        var dir = Path.GetFullPath(m.Mod.Dirs[0]).TrimEnd('\\');
        bool workshop = SelfWorkshopId.Length > 0 && paths.WorkshopDir != null
            && dir.Equals(Path.Combine(Path.GetFullPath(paths.WorkshopDir).TrimEnd('\\'), SelfWorkshopId), StringComparison.OrdinalIgnoreCase);
        if (!workshop)
        {
            var own = OwnHashes();
            if (!m.Files.Where(f => f.Scan.Kind != "text").All(f => f.Scan.Sha != null && own.Contains(f.Scan.Sha))) return;
        }
        m.Self = true;
        rr.SelfDir = dir;
    }

    static HashSet<string> OwnHashes()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Edition.Current.LocalRootName);
        var common = Edition.Current.AdminRoot;
        foreach (var d in new[] { Path.GetDirectoryName(typeof(GuardRunner).Assembly.Location), Path.Combine(local, "guard"), Path.Combine(local, "app"),
                     Path.Combine(common, "guard"), Path.Combine(common, "admin") }.Where(Directory.Exists))
            foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
                try { set.Add(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))); }
                catch { }
        return set;
    }

    // The package folder holds a different build of the guard than the one running (the package was updated).
    public static bool GuardUpdateIn(string selfDir)
    {
        try
        {
            var packageGuardDir = Path.Combine(selfDir, Edition.Current.InstallerDirName, "guard");
            if (!Directory.Exists(packageGuardDir)) return false;
            var currentGuardDir = Path.GetDirectoryName(typeof(GuardRunner).Assembly.Location);
            if (!Directory.Exists(currentGuardDir)) return true;
            var packageFiles = GuardFiles(packageGuardDir);
            var currentFiles = GuardFiles(currentGuardDir);
            if (packageFiles.Count != currentFiles.Count) return true;
            foreach (var packaged in packageFiles)
            {
                if (!currentFiles.TryGetValue(packaged.Key, out var current) ||
                    !SHA256.HashData(File.ReadAllBytes(packaged.Value)).AsSpan()
                        .SequenceEqual(SHA256.HashData(File.ReadAllBytes(current)))
                    )
                    return true;
            }
            return false;
        }
        catch { return false; }
    }

    static Dictionary<string, string> GuardFiles(string dir) =>
        Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Where(file => !Path.GetFileName(file).Equals(TestSwitches.MarkerName, StringComparison.OrdinalIgnoreCase))
            .ToDictionary(file => Path.GetRelativePath(dir, file), file => file, StringComparer.OrdinalIgnoreCase);
    // This start's report, for the page under Options > Mod settings.
    public static RunReport Last;
    public static GamePaths LastPaths;

    // Mods added or updated in the last 7 days, newest first: the first ones to check when something can't be traced.
    static List<(string Name, DateTime When)> Recent(GamePaths paths, RunReport rr)
    {
        static DateTime Changed(string dir)
        {
            var t = Directory.GetLastWriteTimeUtc(dir);
            try
            {
                foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos())
                {
                    if (e.LastWriteTimeUtc > t) t = e.LastWriteTimeUtc;
                    if (e.CreationTimeUtc > t) t = e.CreationTimeUtc;
                }
            }
            catch { }
            return t;
        }
        return rr.Mods.Where(m => !m.Mod.Dirs.All(d => Host.Game.IsOfficialContentPath(paths, d)))
            .Select(m => (m.Mod.Name, When: m.Mod.Dirs.Max(Changed)))
            .Where(x => x.When > DateTime.UtcNow.AddDays(-7))
            .OrderByDescending(x => x.When).Take(10).ToList();
    }

    // The SYSTEM monitor ended the game because it opened sensitive files. Shown once per event.
    static string Monitored(GamePaths paths, RunReport rr, bool consume)
    {
        if (!File.Exists(Protection.MonitorEventsPath)) return null;
        var seenPath = Path.Combine(paths.GuardDir, "monitor-seen.txt");
        long seen = File.Exists(seenPath) && long.TryParse(File.ReadAllText(seenPath).Trim(), out var x) ? x : 0;
        var events = File.ReadAllLines(Protection.MonitorEventsPath).Select(l => l.Split('\t'))
            .Where(a => a.Length >= 5 && a[1] == "sensitive" && long.TryParse(a[0], out var t) && t > seen).ToList();
        if (events.Count == 0) return null;
        if (consume) File.WriteAllText(seenPath, events.Max(a => long.Parse(a[0])).ToString());
        var sb = new StringBuilder();
        sb.AppendLine(Lang.T("上一局游戏里有 mod 读取了你的敏感文件，守卫结束了游戏：",
            "A mod read a sensitive file last time. The guard ended the game:",
            "В прошлый раз мод прочитал важный файл. Защитник завершил игру:",
            "前回、Modが大切なファイルを読み取ったため、Guardはゲームを終了しました："));
        foreach (var a in events.GroupBy(a => a[3]).Take(5))
        {
            var what = MonitorWhat(a.Key);
            sb.AppendLine(Lang.T($"  {a.Key}：{a.First()[4]}", $"  {what}: {a.First()[4]}", $"  {what}: {a.First()[4]}", $"  {what}：{a.First()[4]}"));
        }
        sb.AppendLine(Lang.T("这是盗号木马常见的做法。请修改相关账号的密码。",
            "This is common behavior for a password-stealing program. Change the passwords for the affected accounts.",
            "Так часто действуют программы для кражи паролей. Смените пароли затронутых учётных записей.",
            "これはパスワードを盗むプログラムによくある動作です。該当するアカウントのパスワードを変更してください。"));
        sb.AppendLine(Lang.T("守卫查不出是哪个 mod，所以没有关掉任何 mod。",
            "The guard cannot tell which mod did this, so it did not turn off any mods.",
            "Защитник не может определить, какой мод это сделал, поэтому не отключил моды.",
            "GuardはどのModが行ったか特定できないため、Modをオフにしていません。"));
        var recent = Recent(paths, rr);
        if (recent.Count > 0)
        {
            sb.AppendLine(Lang.T("最可能是最近新加或更新的 mod，建议先取消订阅你不确定的：",
                "The most likely cause is a recently added or updated mod. Unsubscribe from any you are unsure about:",
                "Вероятнее всего, причина — недавно добавленный или обновлённый мод. Отпишитесь от тех, в которых сомневаетесь:",
                "最近追加または更新したModが原因の可能性があります。心当たりのないModの登録を解除してください："));
            foreach (var r in recent) sb.AppendLine($"  {r.Name}（{r.When.ToLocalTime().ToString(Lang.T("M月d日 HH:mm", "MMM d, HH:mm", "d MMM HH:mm", "M月d日 HH:mm"))}）");
        }
        else sb.AppendLine(Lang.T("最近 7 天没有新加或更新的 mod。",
            "No mods were added or updated in the last 7 days.",
            "За последние 7 дней моды не добавлялись и не обновлялись.",
            "過去7日間に追加または更新されたModはありません。"));
        Log.Write("monitor events last game: " + events.Count);
        return sb.ToString().TrimEnd();
    }

    static string MonitorWhat(string what) => what switch
    {
        "浏览器保存的密码或登录信息" => Lang.T(what, "browser passwords or sign-in details", "пароли или данные входа браузера", "ブラウザーに保存されたパスワードやログイン情報"),
        "Steam 登录信息" => Lang.T(what, "Steam sign-in details", "данные входа Steam", "Steamのログイン情報"),
        "Discord 登录信息" => Lang.T(what, "Discord sign-in details", "данные входа Discord", "Discordのログイン情報"),
        "Telegram 登录信息" => Lang.T(what, "Telegram sign-in details", "данные входа Telegram", "Telegramのログイン情報"),
        "加密货币钱包" => Lang.T(what, "digital currency wallet", "цифровой кошелёк", "暗号資産ウォレット"),
        "Windows 保存的密码" => Lang.T(what, "passwords saved by Windows", "пароли, сохранённые в Windows", "Windowsに保存されたパスワード"),
        "服务器登录信息" => Lang.T(what, "server sign-in details", "данные входа на сервер", "サーバーのログイン情報"),
        _ => what,
    };

    // The watcher saw a fake Steam message last game but cannot tell which mod showed it. Nothing is disabled on a
    // guess; the player gets the mods that were added or updated most recently as the first ones to check.
    static string FakeSteam(GamePaths paths, RunReport rr, bool consume)
    {
        var events = Runtime.ReadEvents(paths);
        var fake = events.Where(e => e.Kind == "fakesteam").Select(e => e.What).Distinct().ToList();
        // The guard's own warning quotes the fake text, so the watcher must not report it again this game.
        var known = MemoryScan.KnownPath(paths);
        if (fake.Count == 0)
        {
            if (consume) File.Delete(known);
            return null;
        }
        if (consume) File.WriteAllLines(known, fake.Select(f => f.TrimEnd('…')));
        if (consume)
            File.WriteAllLines(Runtime.EventsPath(paths), events.Where(e => e.Kind != "fakesteam").Select(e => $"{e.Kind}\t{e.Root}\t{e.What}"));
        var recent = Recent(paths, rr);
        var sb = new StringBuilder();
        sb.AppendLine(Lang.T("上一局游戏里出现了冒充 Steam 的内容：",
            "Something pretending to be Steam appeared last time:",
            "В прошлый раз появилось сообщение, выдающее себя за Steam:",
            "前回、Steamになりすました内容が表示されました："));
        foreach (var f in fake.Take(3)) sb.AppendLine("  「" + f + "」");
        sb.AppendLine(Lang.T("这不是 Steam 发出的。不要打开里面的网址，也不要输入账号、密码或验证码。",
            "This was not sent by Steam. Do not open its links or enter your account name, password, or verification code.",
            "Это сообщение отправлено не Steam. Не открывайте ссылки и не вводите имя учётной записи, пароль или код подтверждения.",
            "これはSteamが送ったものではありません。リンクを開いたり、アカウント名、パスワード、確認コードを入力したりしないでください。"));
        sb.AppendLine(Lang.T("守卫查不出是哪个 mod，所以没有关掉任何 mod。",
            "The guard cannot tell which mod showed it, so it did not turn off any mods.",
            "Защитник не может определить, какой мод показал сообщение, поэтому не отключил моды.",
            "GuardはどのModが表示したか特定できないため、Modをオフにしていません。"));
        if (recent.Count > 0)
        {
            sb.AppendLine(Lang.T("最可能是最近新加或更新的 mod，建议先取消订阅你不确定的：",
                "The most likely cause is a recently added or updated mod. Unsubscribe from any you are unsure about:",
                "Вероятнее всего, причина — недавно добавленный или обновлённый мод. Отпишитесь от тех, в которых сомневаетесь:",
                "最近追加または更新したModが原因の可能性があります。心当たりのないModの登録を解除してください："));
            foreach (var r in recent) sb.AppendLine($"  {r.Name}（{r.When.ToLocalTime().ToString(Lang.T("M月d日 HH:mm", "MMM d, HH:mm", "d MMM HH:mm", "M月d日 HH:mm"))}）");
        }
        else sb.AppendLine(Lang.T("最近 7 天没有新加或更新的 mod。",
            "No mods were added or updated in the last 7 days.",
            "За последние 7 дней моды не добавлялись и не обновлялись.",
            "過去7日間に追加または更新されたModはありません。"));
        Log.Write("fake steam last game: " + string.Join(" | ", fake) + " ; recent: " + string.Join(", ", recent.Select(r => r.Name)));
        return sb.ToString().TrimEnd();
    }

    // Program files in folders the game does not load for this version (other versions, source code). Their findings
    // count only if the mod's loaded code can load files itself, or one of them was loaded last game.
    public static readonly HashSet<string> Demoted = new(StringComparer.OrdinalIgnoreCase);

    static void DemoteInactive(ModReport m, ISet<string> loadedLastGame)
    {
        try
        {
            if (m.Mod.Dirs.Any(d => loadedLastGame.Contains(Path.GetFullPath(d).TrimEnd('\\')))) return;
            var inactive = m.Mod.Dirs.ToDictionary(d => d, Host.Game.InactiveFolders);
            bool Inactive(string f)
            {
                var d = m.Mod.Dirs.FirstOrDefault(x => f.StartsWith(x + "\\", StringComparison.OrdinalIgnoreCase));
                var full = Path.GetFullPath(f);
                return d != null && inactive[d].Any(i => full.StartsWith(i + "\\", StringComparison.OrdinalIgnoreCase));
            }
            if (m.Judged.Any(j => !Inactive(j.Path) && j.Effective.Any(f => f.Rule is "memload" or "loader-info"))) return;
            for (int i = 0; i < m.Judged.Count; i++)
            {
                var (path, scan, eff) = m.Judged[i];
                if (!eff.Any(f => !Scanner.InfoRules.Contains(f.Rule)) || !Inactive(path)) continue;
                lock (Demoted) Demoted.Add(Path.GetFullPath(path));
                m.Judged[i] = (path, scan, eff.Select(f => Scanner.InfoRules.Contains(f.Rule) ? f
                    : new Finding { Rule = "inactive-info", Detail = $"游戏不加载的文件夹（{f.Rule}）：{f.Detail}" }).ToList());
            }
        }
        catch (Exception e) { Log.Write($"load folders of {m.Mod.PackageId}: {e.Message}"); }
    }

    // Copies of assemblies the game already provides are never loaded (the runtime reuses the first
    // assembly with a given name), so their internal calls are not counted as the mod's own abilities.
    static List<Finding> Judge(ModInfo mod, FileScan s, HashSet<string> gameNames)
    {
        var special = Host.Game.SpecialAssemblyFinding(mod, s);
        if (special != null) return new() { special };
        if (s.AssemblyName != null && s.Kind != "reference" && (gameNames.Contains(s.AssemblyName) || s.AssemblyName == "0Harmony"))
            return new() { new Finding { Rule = "libcopy", Detail = $"自带 {s.AssemblyName} 的副本，游戏只会用已加载的那份" } };
        return s.Findings;
    }

    static readonly HashSet<string> TextExt = new(StringComparer.OrdinalIgnoreCase) { ".xml", ".txt", ".json", ".cfg", ".ini", ".yaml", ".yml", ".csv", ".lua", ".py", ".md" };
    static readonly HashSet<string> ScriptExt = new(StringComparer.OrdinalIgnoreCase) { ".ps1", ".psm1", ".bat", ".cmd", ".vbs", ".vbe", ".hta", ".js", ".jse", ".wsf", ".wsh", ".scr", ".lnk", ".url", ".reg", ".msi", ".com", ".pif" };

    // Non-PE files: script/shortcut files are suspicious by type; XML and text are searched for script commands.
    // Other data files: a mod's code can read any of them, so look for a program or encrypted data hidden inside.
    // Common media/archive formats are recognised by their header and skipped.
    public static int BinaryScanned;
    static FileScan BinaryScan(string path, FileStream fs)
    {
        if (fs.Length < 1024 || fs.Length > 64 << 20) return null;
        fs.Position = 0;
        var head = new byte[16]; fs.ReadExactly(head);
        if (Scanner.KnownFormat(head)) return null;
        Interlocked.Increment(ref BinaryScanned);
        fs.Position = 0;
        var data = new byte[fs.Length]; fs.ReadExactly(data);
        var r = new FileScan { Kind = "text" };
        Scanner.CheckBlob(data, (rule, d) => r.Findings.Add(new Finding { Rule = rule, Detail = d }), "", loose: true);
        // Mods published straight from a git checkout ship .git with old builds inside; only well-formed git data is let through.
        if (r.Findings.Count > 0 && IsGitData(path, data))
            for (int i = 0; i < r.Findings.Count; i++) r.Findings[i] = new Finding { Rule = "git-info", Detail = "开发者留下的 git 仓库：" + r.Findings[i].Detail };
        return r.Findings.Count > 0 ? r : null;
    }

    static bool IsGitData(string path, byte[] data)
    {
        if (!path.Contains(Path.DirectorySeparatorChar + ".git" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        if (data.AsSpan().StartsWith("PACK"u8) || data.AsSpan().StartsWith(new byte[] { 0xFF, 0x74, 0x4F, 0x63 })) return true;
        var z = Scanner.Inflate(data);
        return z != null && (z.AsSpan().StartsWith("blob "u8) || z.AsSpan().StartsWith("tree "u8) || z.AsSpan().StartsWith("commit "u8) || z.AsSpan().StartsWith("tag "u8));
    }

    static FileScan TextScan(string path, FileStream fs, bool gameReads)
    {
        var ext = Path.GetExtension(path);
        bool script = ScriptExt.Contains(ext);
        if (!script && !TextExt.Contains(ext)) return BinaryScan(path, fs);
        var r = new FileScan { Kind = "text" };
        void Add(string rule, string d) { if (!r.Findings.Any(f => f.Rule == rule && f.Detail == d)) r.Findings.Add(new Finding { Rule = rule, Detail = d }); }
        if (script) Add("script", $"自带脚本或快捷方式文件（{ext}）");
        if (fs.Length <= 4 << 20)
        {
            fs.Position = 0;
            using var sr = new StreamReader(fs, Encoding.UTF8, true, 65536, leaveOpen: true);
            Scanner.CheckString(sr.ReadToEnd(), Add, loose: true);
        }
        if (!gameReads)
            r.Findings = r.Findings.Select(f => f.Rule is "payload" or "blob" ? f : new Finding { Rule = "text-info", Detail = "游戏不读的位置：" + f.Detail }).ToList();
        return r.Findings.Count > 0 ? r : null;
    }

    static ConcurrentDictionary<string, FileScan> LoadCache(string path)
    {
        try { if (File.Exists(path)) return new(JsonSerializer.Deserialize<Dictionary<string, FileScan>>(File.ReadAllText(path))); }
        catch (Exception e) { Log.Write("cache ignored: " + e.Message); }
        return new();
    }

    static void SaveCache(string path, ConcurrentDictionary<string, FileScan> cache)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(new Dictionary<string, FileScan>(cache)));
        File.Move(tmp, path, true);
    }

    static string NetworkSummary(GamePaths p, RunReport rr)
    {
        var path = Runtime.NetworkPath(p);
        if (!File.Exists(path)) return "";
        string Name(string root) => rr.Mods.FirstOrDefault(m => m.Mod.Dirs.Any(d => string.Equals(d.TrimEnd('\\'), root, StringComparison.OrdinalIgnoreCase)))?.Mod.Name
            ?? (root == "?" ? "游戏本身或认不出的代码" : root);
        var rows = File.ReadAllLines(path).Select(l => l.Split('\t')).Where(a => a.Length == 4)
            .GroupBy(a => a[3]).Select(g => $"  {Name(g.Key)}：{string.Join("、", g.Select(a => a[2]).Distinct().Take(20))}");
        return Environment.NewLine + "== 之前的游戏里的联网记录（只记录，不拦截）" + Environment.NewLine + string.Join(Environment.NewLine, rows) + Environment.NewLine;
    }

    public static string Format(RunReport rr)
    {
        var sb = new StringBuilder();
        var sus = rr.Mods.Where(m => m.Suspicious).ToList();
        sb.AppendLine($"{Edition.Current.ProductName} 报告（{(rr.Enforced ? $"已停用 {rr.Disabled.Count} 个 mod" : "只报告，未停用任何 mod")}）  {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"启用的第三方 mod {rr.Mods.Count} 个，程序文件 {rr.PeFiles} 个（共 {rr.AllFiles} 个文件），本次新扫描 {rr.Rescanned} 个，检查数据文件 {BinaryScanned} 个，用时 {rr.Seconds:F2} 秒");
        sb.AppendLine($"可疑的 mod：{sus.Count} 个，{(rr.Enforced ? "已" : "会")}停用 {rr.Disabled.Count} 个，其中 {rr.Dependents} 个是因为依赖被停用的 mod（可疑但已放行且文件没变的不停用）");
        foreach (var g in rr.Mods.SelectMany(m => m.Judged.SelectMany(f => f.Effective).Select(x => x.Rule).Distinct().Select(r => (r, m))).GroupBy(x => x.r).OrderByDescending(g => g.Count()))
            sb.AppendLine($"  {g.Key,-12} {g.Count()}{(Scanner.InfoRules.Contains(g.Key) ? "（仅提示，不停用）" : "")}");
        if (rr.Recovery != null) sb.AppendLine(rr.Recovery);
        if (rr.Deferred.Count > 0)
        {
            var names = rr.Mods.Where(m => rr.Deferred.Contains(m.Mod.PackageId)).Select(m => m.Mod.Name);
            sb.AppendLine($"高置信度名单（被 {Enforcer.CoreLibraryMinAuthors} 个以上作者的 mod 依赖，共 {rr.Libraries.Count} 个）里的可疑 mod：{rr.Deferred.Count} 个，照常加载，进游戏后请玩家确认：{string.Join("、", names)}");
        }
        foreach (var kv in rr.LibraryRejected)
            sb.AppendLine($"没进高置信度名单：{rr.Mods.First(m => m.Mod.PackageId == kv.Key).Mod.Name}（{kv.Value}）");
        if (rr.MissingActive.Count > 0) sb.AppendLine("启用列表里找不到目录的：" + string.Join(", ", rr.MissingActive));
        sb.AppendLine();
        foreach (var m in sus.OrderBy(m => m.Mod.Name))
        {
            sb.AppendLine($"== {m.Mod.Name}  [{m.Mod.PackageId}]  {string.Join(" ; ", m.Mod.Dirs)}");
            foreach (var (path, scan, eff) in m.Judged.Where(f => f.Effective.Count > 0))
            {
                sb.AppendLine($"   {Path.GetRelativePath(m.Mod.Dirs.First(d => path.StartsWith(d, StringComparison.OrdinalIgnoreCase)), path)}  ({scan.Kind}{(scan.AssemblyName != null ? ", " + scan.AssemblyName : "")})");
                foreach (var g in eff.GroupBy(f => f.Rule))
                    sb.AppendLine($"      {g.Key}: {string.Join("; ", g.Select(f => f.Detail).Take(6))}{(g.Count() > 6 ? $" …共 {g.Count()} 条" : "")}");
            }
        }
        if (rr.TrustChanges.Count > 0)
        {
            sb.AppendLine("== 更新后信任失效的 mod ==");
            var byId = rr.Mods.Concat(rr.Earlier).GroupBy(m => m.Mod.PackageId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            var language = Lang.Current;
            Lang.Current = Lang.Zh;
            try
            {
                foreach (var (id, change) in rr.TrustChanges.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var name = byId.TryGetValue(id, out var mod) ? mod.Mod.Name : id;
                    sb.AppendLine($"  {name} [{id}]  {change.Level}");
                    foreach (var line in Notifier.ChangeLines(change)) sb.AppendLine("    " + line);
                    sb.AppendLine("    " + Notifier.ChangeVerdict(change));
                }
            }
            finally { Lang.Current = language; }
        }
        return sb.ToString();
    }
}
