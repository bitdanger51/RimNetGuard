using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;

#pragma warning disable CA1416

namespace ModGuard;

// Checks, from the player's side, what the elevated admin program set up: the game folder and the protected copy of
// the guard are only writable by administrators, and nothing else hooks into the game before the guard.
public static class Protection
{
    public static string Root => Edition.Current.AdminRoot;
    public static string StatePath => Path.Combine(Root, "state.txt");
    public static string HookPath => Path.Combine(Root, "guard", Edition.Current.HookFileName);
    public static string AdminPath => Path.Combine(Root, "admin", Edition.Current.AdminExeName);
    public static string BlockPath => Path.Combine(Root, "block.txt");
    public static string MonitorEventsPath => Path.Combine(Root, "monitor-events.txt");
    public static bool Installed => File.Exists(StatePath);

    public sealed class State
    {
        public string Game;
        public bool Locked;
        public string[] Writable = Array.Empty<string>();
    }

    // Null unless the guard is installed for this game folder.
    public static State Load(GamePaths p)
    {
        if (!File.Exists(StatePath)) return null;
        var s = new State();
        foreach (var line in File.ReadAllLines(StatePath))
        {
            var i = line.IndexOf('=');
            if (i < 0) continue;
            var (k, v) = (line[..i], line[(i + 1)..]);
            if (k == "game") s.Game = v;
            else if (k == "locked") s.Locked = v == "1";
            else if (k == "writable") s.Writable = v.Split('|', StringSplitOptions.RemoveEmptyEntries);
        }
        return Same(s.Game, p.GameDir) ? s : null;
    }

    static bool Same(string a, string b) =>
        !string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    static bool IsHookPath(string path, string gameDir) =>
        Same(path, HookPath) || Same(path, Path.Combine(gameDir, Edition.Current.StubFileName));

    // Settings that make the runtime load code before the guard.
    static readonly string[] EntryVars =
    {
        "DOTNET_STARTUP_HOOKS", "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER", "CORECLR_PROFILER_PATH", "CORECLR_PROFILER_PATH_64",
        "COR_ENABLE_PROFILING", "COR_PROFILER", "COR_PROFILER_PATH", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE",
    };

    static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    static readonly SecurityIdentifier SystemSid = new(WellKnownSidType.LocalSystemSid, null);
    static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");
    const FileSystemRights Writes = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
    const int GenericAllOrWrite = 0x10000000 | 0x40000000;
    const int MaxListed = 5;

    // inProcess: also check what only the game process can see (how the guard itself was started).
    public static List<string> Check(GamePaths p, State s, bool inProcess)
    {
        var probs = new List<string>();
        if (inProcess)
        {
            foreach (var v in EntryVars)
            {
                var val = Environment.GetEnvironmentVariable(v);
                if (string.IsNullOrWhiteSpace(val) || val == "0") continue;
                if (v == "DOTNET_STARTUP_HOOKS" && val.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    .All(h => IsHookPath(h.Trim(), p.GameDir))) continue;
                probs.Add($"有程序设置了抢在游戏前运行的入口（{v}={val}）");
            }
            if (!TestSwitches.Enabled)
            {
                var prefix = Edition.Current.EnvPrefix + "_";
                foreach (var name in Environment.GetEnvironmentVariables().Keys.Cast<string>()
                    .Where(name => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                    probs.Add($"有程序设置了守卫的测试开关（{name}）");
            }
            var hooks = (AppContext.GetData("STARTUP_HOOKS") as string ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var h in hooks.Where(h => !IsHookPath(h, p.GameDir)))
                probs.Add("游戏的启动配置里多了别的启动程序：" + h);
            var self = typeof(Protection).Assembly.Location;
            if (!Same(self, HookPath)) probs.Add("守卫不是从受保护的位置启动的：" + self);
            var stub = Path.Combine(p.GameDir, Edition.Current.StubFileName);
            if (File.Exists(stub))
            {
                var trustedStub = Path.Combine(Root, "guard", Edition.Current.StubFileName);
                try
                {
                    if (!File.Exists(trustedStub) ||
                        !SHA256.HashData(File.ReadAllBytes(stub)).SequenceEqual(SHA256.HashData(File.ReadAllBytes(trustedStub))))
                        probs.Add("游戏文件夹里的守卫启动文件被换过");
                }
                catch { probs.Add("游戏文件夹里的守卫启动文件被换过"); }
            }
            using var me = WindowsIdentity.GetCurrent();
            if (new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator))
                probs.Add("游戏是以管理员身份运行的，这样 mod 能改动电脑上的任何东西。请去掉启动器（比如 RimSort）的“以管理员身份运行”");
        }
        // Written by the SYSTEM monitor, which sees settings the game process cannot be trusted to report.
        if (File.Exists(BlockPath))
            probs.AddRange(File.ReadAllLines(BlockPath).Where(l => l.Trim().Length > 0));
        if (!s.Locked) return probs;

        var mine = Mine();
        var weak = new List<string>();
        void Probe(string path, bool dir)
        {
            var w = Weak(path, dir, mine);
            if (w != null) weak.Add($"{path}（{w}）");
        }
        Probe(p.GameDir, true);
        foreach (var f in Directory.GetFiles(p.GameDir)) Probe(f, false);
        foreach (var d in Directory.GetDirectories(p.GameDir))
        {
            if (s.Writable.Any(w => w.Equals(Path.GetFileName(d), StringComparison.OrdinalIgnoreCase))) continue;
            Probe(d, true);
            foreach (var sub in Directory.EnumerateDirectories(d, "*", SearchOption.AllDirectories)) Probe(sub, true);
            foreach (var f in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories).Where(IsCode)) Probe(f, false);
        }
        Probe(Root, true);
        foreach (var sub in Directory.EnumerateDirectories(Root, "*", SearchOption.AllDirectories)) Probe(sub, true);
        foreach (var f in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories)) Probe(f, false);
        if (weak.Count > 0)
            probs.Add("游戏文件夹或守卫的文件可以被普通程序改动：" + string.Join("；", weak.Take(MaxListed)) + (weak.Count > MaxListed ? $"……共 {weak.Count} 处" : ""));
        probs.AddRange(Baseline(p));
        return probs;
    }

    static bool IsCode(string f) => Path.GetExtension(f).ToLowerInvariant() is ".dll" or ".exe" or ".json";

    static HashSet<SecurityIdentifier> Mine()
    {
        using var id = WindowsIdentity.GetCurrent();
        var set = new HashSet<SecurityIdentifier> { id.User };
        foreach (var g in id.Groups) if (g is SecurityIdentifier sid) set.Add(sid);
        set.Remove(Admins);
        set.Remove(SystemSid);
        return set;
    }

    static string Name(IdentityReference r)
    {
        try { return r.Translate(typeof(NTAccount)).Value; }
        catch { return r?.Value ?? "?"; }
    }

    // Writable by the player: owned by someone other than SYSTEM/administrators/TrustedInstaller (owners can rewrite
    // permissions), or an allow entry for one of the player's groups includes a write right.
    static string Weak(string path, bool dir, HashSet<SecurityIdentifier> mine)
    {
        FileSystemSecurity sec = dir ? new DirectoryInfo(path).GetAccessControl() : new FileInfo(path).GetAccessControl();
        var owner = sec.GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (owner == null || !(owner == Admins || owner == SystemSid || owner == TrustedInstaller)) return "所有者是 " + Name(owner);
        foreach (FileSystemAccessRule r in sec.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            if (r.AccessControlType != AccessControlType.Allow || (r.PropagationFlags & PropagationFlags.InheritOnly) != 0) continue;
            if ((r.FileSystemRights & Writes) == 0 && ((int)r.FileSystemRights & GenericAllOrWrite) == 0) continue;
            if (r.IdentityReference is SecurityIdentifier sid && mine.Contains(sid)) return Name(sid) + " 能写入";
        }
        return null;
    }

    static IEnumerable<string> Baseline(GamePaths p)
    {
        var path = Path.Combine(Root, "root-files.txt");
        if (!File.Exists(path)) { yield return "找不到游戏文件夹的锁定记录"; yield break; }
        var known = File.ReadAllLines(path).Select(l => l.Split('\t')).Where(a => a.Length == 3)
            .ToDictionary(a => a[0], a => a, StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.GetFiles(p.GameDir).Where(IsCode))
        {
            var i = new FileInfo(f);
            if (!known.TryGetValue(i.Name, out var k)) yield return "游戏文件夹里多了程序文件 " + i.Name;
            else if (k[1] != i.Length.ToString() || k[2] != i.LastWriteTimeUtc.Ticks.ToString()) yield return "游戏文件夹里的 " + i.Name + " 被换过";
        }
    }

    // Runs before any mod is read. A problem puts the game in lockdown: only official content and approved mods load
    // until it is gone, then the previous list comes back. Throws to the caller's safe mode if it cannot decide.
    public static void AtStartup(GamePaths p, State s, Dictionary<string, HashSet<string>> allow)
    {
        var cfg = Host.Game.ActiveListPath(p);
        var backup = Path.Combine(p.GuardDir, "lockdown-backup.xml");
        var request = Path.Combine(p.GuardDir, "lockdown-request.txt");
        var probs = Check(p, s, inProcess: true);
        if (probs.Count > 0)
        {
            foreach (var x in probs) Log.Write("lockdown: " + x);
            File.WriteAllLines(request, probs);
            if (!File.Exists(backup)) File.Copy(cfg, backup);
            var off = Enforcer.Disable(p, Enforcer.SafeModeTargets(p, Host.Game.ReadActive(p), allow), "lockdown");
            var visible = string.Join("\n", probs.Take(MaxListed).Select(x => "• " + Host.Game.DisplayProblem(x)));
            Notifier.Alert(Lang.T("守卫发现游戏的保护被改动了，可能有程序想抢在守卫之前运行：\n\n" +
                    string.Join("\n", probs.Take(MaxListed).Select(x => "• " + x)) +
                    $"\n\n这一局只打开官方内容和你确认过的 mod（关掉了 {off.Count} 个）。建议用杀毒软件扫描一次电脑。\n\n问题解决后，守卫会自动恢复你原来的 mod 列表。",
                "The guard found that the game's protection may have been changed by a program trying to run first:\n\n" + visible +
                    $"\n\nThis time, only official content and mods you approved will load (turned off: {off.Count}). Scan your computer with antivirus software.\n\nThe guard will restore your original mod list after the problem is fixed.",
                "Защитник обнаружил, что защита игры могла быть изменена программой, пытающейся запуститься раньше него:\n\n" + visible +
                    $"\n\nВ этот раз загрузятся только официальные материалы и одобренные вами моды. Отключено модов: {off.Count}. Проверьте компьютер антивирусом.\n\nПосле устранения проблемы защитник восстановит исходный список модов.",
                "Guardは、先に実行しようとするプログラムによってゲームの保護が変更された可能性を確認しました：\n\n" + visible +
                    $"\n\n今回は公式コンテンツと確認済みのModのみ読み込みます（オフにしたMod：{off.Count}個）。ウイルス対策ソフトでPCを確認してください。\n\n問題が解決するとGuardが元のModリストを復元します。"),
                "守卫发现游戏的保护被改动了，可能有程序想抢在守卫之前运行。");
            return;
        }
        if (File.Exists(backup))
        {
            File.Copy(backup, cfg, true);
            File.Delete(backup);
            File.Delete(request);
            Log.Write("lockdown cleared, mod list restored");
            Notifier.Alert(Lang.T("之前发现的问题已经没有了，守卫恢复了你原来的 mod 列表。",
                "The problem has been fixed. The guard restored your original mod list.",
                "Проблема устранена. Защитник восстановил исходный список модов.",
                "問題が解決したため、Guardは元のModリストを復元しました。"),
                "之前发现的问题已经没有了，守卫恢复了你原来的 mod 列表。");
        }
        if (!s.Locked)
        {
            if (Notifier.Confirm(Lang.T("游戏文件夹现在没有保护（之前为了让 Steam 更新游戏，临时打开了）。\n\n现在重新保护吗？\n点“是”后 Windows 会弹出一个窗口问是否允许更改，再点“是”。",
                "The game folder is not protected right now (it was temporarily unlocked for a Steam update).\n\nProtect it again now?\nAfter you click “Yes”, Windows will ask “Do you want to allow this app to make changes to your device?” Click “Yes” there too.",
                "Папка игры сейчас не защищена (её временно разблокировали для обновления Steam).\n\nЗащитить её снова?\nПосле нажатия «Да» Windows спросит: «Разрешить этому приложению вносить изменения на вашем устройстве?» Нажмите «Да» и там.",
                "ゲームフォルダーは現在保護されていません（Steamの更新のため一時的にロックを解除しました）。\n\n今すぐ再び保護しますか？\n「はい」を選ぶと、Windowsが「このアプリがデバイスに変更を加えることを許可しますか?」と尋ねます。こちらでも「はい」を選んでください。"),
                "游戏文件夹现在没有保护（之前为了让 Steam 更新游戏，临时打开了）。\n\n现在重新保护吗？"))
                RunAdmin("lock");
        }
        else if (UpdatePending(p))
        {
            if (Notifier.Confirm(Edition.Current.UpdatePermissionText, Edition.Current.UpdatePermissionLogText))
                RunAdmin("update");
        }
    }

    static bool UpdatePending(GamePaths p)
    {
        var m = Path.GetFullPath(Path.Combine(p.GameDir, "..", "..", $"appmanifest_{Edition.Current.SteamAppId}.acf"));
        if (!File.Exists(m)) return false;
        var t = File.ReadAllText(m);
        int flags = int.TryParse(Regex.Match(t, "\"StateFlags\"\\s+\"(\\d+)\"").Groups[1].Value, out var f) ? f : 4;
        var res = Regex.Match(t, "\"UpdateResult\"\\s+\"(\\d+)\"").Groups[1].Value;
        return (flags & (2 | 256 | 512 | 1024)) != 0 || (res != "" && res != "0");
    }

    // Must run before the job object is set up: afterwards the game cannot start programs.
    static void RunAdmin(string verb)
    {
        try
        {
            Process.Start(new ProcessStartInfo(AdminPath, verb) { UseShellExecute = true, Verb = "runas" });
            Log.Write("admin " + verb + " started");
        }
        catch (Exception e) { Log.Write("admin " + verb + " not started: " + e.Message); }
    }
}

#pragma warning restore CA1416
