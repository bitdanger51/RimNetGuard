using System.Diagnostics;
using System.Diagnostics.Tracing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32;

namespace ModGuard;

// In-game layer. The game may not start other programs (job object); code loaded from memory is recorded against the
// mod that loaded it and judged at the next start; a watcher started before the job relaunches the game for its own
// restart button (which needs a new process) and watches the autostart locations.
public static class Runtime
{
    public static string WatchArg => Edition.Current.WatchArg;
    static GamePaths P;
    static Process WatcherProcess;
    static IntPtr Job, Port;
    static readonly object EventLock = new();
    static NetAudit Net;

    public static string RestartPath(GamePaths p) => Path.Combine(p.GuardDir, "restart-request.txt");
    // Written by the settings page: "advanced" or "normal", then the game's arguments for opening it again.
    public static string ModeRequestPath(GamePaths p) => Path.Combine(p.GuardDir, "mode-request.txt");
    public static string EventsPath(GamePaths p) => Path.Combine(p.GuardDir, "runtime-events.txt");

    // Folders of the mods the player trusts (approved, unchanged since).
    static List<string> TrustedDirs = new();
    static string PatchLibraryRoot;
    public static bool HasTrustedMods => TrustedDirs.Count > 0;

    public static void Protect(GamePaths p)
    {
        P = p;
        var trusted = GuardRunner.Last?.Trusted ?? new();
        TrustedDirs = trusted.SelectMany(m => m.Mod.Dirs).Select(d => Path.GetFullPath(d).TrimEnd('\\')).ToList();
        AppDomain.CurrentDomain.AssemblyLoad += OnLoad;
        AppDomain.CurrentDomain.ProcessExit += OnExit;
        try { Net = new NetAudit(); }
        catch (Exception e) { Log.Write("network record failed: " + e.Message); }
        try { File.Delete(RestartPath(p)); } catch { }
        try
        {
            var si = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = p.GameDir, RedirectStandardInput = true };
            si.ArgumentList.Add(WatchArg + Environment.ProcessId);
            si.ArgumentList.Add(Edition.Current.SavedataArg + p.SaveDataDir);
            WatcherProcess = Process.Start(si);
            // Handed over before any mod runs, so a mod cannot add itself to the watcher's list.
            using (var w = WatcherProcess.StandardInput)
            {
                foreach (var d in TrustedDirs) w.WriteLine("dir\t" + d);
                foreach (var f in trusted.SelectMany(m => m.Files).Where(f => f.Scan.Kind != "text" && f.Scan.Sha != null)) w.WriteLine("sha\t" + f.Scan.Sha);
                if (GuardRunner.Last?.SelfDir != null) w.WriteLine("self\t" + GuardRunner.Last.SelfDir);
            }
            Log.Write($"watcher started pid={WatcherProcess.Id} trusted mods={trusted.Count}");
        }
        catch (Exception e) { Log.Write("watcher failed: " + e.Message); }
        try { AssignJob(); }
        catch (Exception e) { Log.Write("job object failed: " + e.Message); }
        if (WatcherProcess != null) new Thread(CheckWatcher) { IsBackground = true, Name = "rimnetguard-watcher-check" }.Start();
    }

    public static void AddEvent(GamePaths p, string kind, string modRoot, string what)
    {
        var line = $"{kind}\t{modRoot ?? "?"}\t{what.Replace('\t', ' ').Replace('\n', ' ')}";
        lock (EventLock)
        {
            var path = EventsPath(p);
            if (File.Exists(path) && File.ReadAllLines(path).Contains(line)) return;
            File.AppendAllText(path, line + Environment.NewLine);
        }
    }

    public static List<(string Kind, string Root, string What)> ReadEvents(GamePaths p)
    {
        var path = EventsPath(p);
        if (!File.Exists(path)) return new();
        return File.ReadAllLines(path).Select(l => l.Split('\t')).Where(a => a.Length == 3).Select(a => (a[0], a[1], a[2])).ToList();
    }

    public static string NetworkPath(GamePaths p) => Path.Combine(p.GuardDir, "network.txt");

    public static void RecordNetwork(string kind, string target, string modRoot)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}\t{kind}\t{target}\t{modRoot ?? "?"}";
        Log.Write("network " + line);
        lock (EventLock) File.AppendAllText(NetworkPath(P), line + Environment.NewLine);
    }

    // First frame on the current thread whose code comes from a mod folder.
    public static string CallerMod()
    {
        foreach (var f in new StackTrace(false).GetFrames())
        {
            var asm = f.GetMethod()?.DeclaringType?.Assembly;
            if (asm == null || asm.IsDynamic) continue;
            var root = ModRoot(asm.Location);
            if (root != null) return root;
        }
        return null;
    }

    // Every mod folder with code on the current thread's stack (the patch library's own frames aside).
    public static List<string> CallerMods()
    {
        var list = new List<string>();
        foreach (var f in new StackTrace(false).GetFrames())
        {
            var asm = f.GetMethod()?.DeclaringType?.Assembly;
            if (asm == null || asm.IsDynamic) continue;
            var root = ModRoot(asm.Location);
            if (root != null && !root.Equals(PatchLibraryRoot, StringComparison.OrdinalIgnoreCase) && !list.Contains(root, StringComparer.OrdinalIgnoreCase)) list.Add(root);
        }
        return list;
    }

    public static bool IsTrusted(string root) => TrustedDirs.Contains(Path.GetFullPath(root).TrimEnd('\\'), StringComparer.OrdinalIgnoreCase);

    static string ModRoot(string file)
    {
        if (string.IsNullOrEmpty(file)) return null;
        foreach (var top in new[] { P.WorkshopDir, P.LocalModsDir })
        {
            var rel = Path.GetRelativePath(top, file);
            if (rel.StartsWith("..") || Path.IsPathRooted(rel)) continue;
            return Path.Combine(top, rel.Split(Path.DirectorySeparatorChar)[0]);
        }
        return null;
    }

    // Mods are loaded from their files, so an assembly without a file was built from bytes in memory. The caller of the
    // Load method is the first frame outside the runtime library after it.
    static void OnLoad(object sender, AssemblyLoadEventArgs e)
    {
        Host.Game.OnAssemblyLoaded(e.LoadedAssembly);
        try
        {
            var loc = e.LoadedAssembly.IsDynamic ? null : e.LoadedAssembly.Location;
            if (!string.IsNullOrEmpty(loc) && GuardRunner.Demoted.Contains(Path.GetFullPath(loc)))
            {
                Log.Write("loaded a file from a folder the game does not load: " + loc);
                AddEvent(P, "inactiveload", ModRoot(loc), loc);
            }
        }
        catch { }
        try
        {
            var a = e.LoadedAssembly;
            if (a.IsDynamic || !string.IsNullOrEmpty(a.Location)) return;
            var core = typeof(object).Assembly;
            bool seenLoad = false;
            Assembly caller = null;
            foreach (var f in new StackTrace(false).GetFrames())
            {
                var m = f.GetMethod();
                var t = m?.DeclaringType;
                if (t == null) continue;
                if (!seenLoad)
                {
                    seenLoad = t.Assembly == core && m.Name.StartsWith("Load", StringComparison.Ordinal)
                        && (t == typeof(Assembly) || t.FullName.StartsWith("System.Runtime.Loader.AssemblyLoadContext", StringComparison.Ordinal));
                    continue;
                }
                if (t.Assembly == core) continue;
                caller = t.Assembly; break;
            }
            var root = ModRoot(caller?.Location);
            Log.Write($"memory load {a.GetName().Name} by {caller?.GetName().Name ?? "?"} ({caller?.Location})");
            var name = a.GetName().Name;
            bool generated = Host.Game.IsGeneratedAssembly(caller?.GetName().Name, name);
            if (root != null && !generated) AddEvent(P, "memload", root, name);
        }
        catch { }
    }

    static Assembly PatchLibrary;

    public static void SetPatchLibrary(Assembly assembly)
    {
        PatchLibrary = assembly;
        PatchLibraryRoot = ModRoot(assembly.Location);
    }

    public static void Patch(MethodBase original, MethodInfo prefix, MethodInfo postfix = null)
    {
        var harmonyType = PatchLibrary.GetType("HarmonyLib.Harmony", true);
        var method = PatchLibrary.GetType("HarmonyLib.HarmonyMethod", true);
        var harmony = Activator.CreateInstance(harmonyType, Edition.Current.PatchId);
        var patch = harmonyType.GetMethods().First(m => m.Name == "Patch" && m.GetParameters()[0].ParameterType == typeof(MethodBase));
        var args = new object[patch.GetParameters().Length];
        args[0] = original ?? throw new ArgumentNullException(nameof(original));
        if (prefix != null) args[1] = Activator.CreateInstance(method, prefix);
        if (postfix != null) args[2] = Activator.CreateInstance(method, postfix);
        patch.Invoke(harmony, args);
    }

    static void OnExit(object sender, EventArgs e)
    {
        try
        {
            var f = Type.GetType("Waylith.RestartManager, Waylith")?.GetField("_restartRequested", BindingFlags.NonPublic | BindingFlags.Static);
            if (f?.GetValue(null) is true)
            {
                var args = Environment.GetCommandLineArgs().Skip(1).Where(a => !a.StartsWith("-WaitForExitingPid", StringComparison.OrdinalIgnoreCase));
                File.WriteAllLines(RestartPath(P), args);
                Log.Write("restart requested: handed to watcher");
            }
        }
        catch (Exception x) { Log.Write("exit hook failed: " + x.Message); }
    }

    static void CheckWatcher()
    {
        while (!WatcherProcess.WaitForExit(5000)) { }
        Log.Write("watcher exited while the game was running");
        Notifier.Alert(Lang.T("守卫的后台检查被意外关掉了，可能有 mod 在对抗守卫。\n\n建议保存游戏后退出，下次启动时守卫会重新检查。",
            "The guard's background check stopped unexpectedly. A mod may be interfering with it.\n\nSave your game and quit. The guard will check again next time.",
            "Фоновая проверка защитника неожиданно остановилась. Возможно, ей мешает мод.\n\nСохраните игру и выйдите. При следующем запуске защитник проверит снова.",
            "Guardのバックグラウンド確認が予期せず停止しました。Modが妨害している可能性があります。\n\nゲームを保存して終了してください。次回起動時にGuardが再確認します。"),
            "守卫的后台检查被意外关掉了，可能有 mod 在对抗守卫。");
    }

    static void AssignJob()
    {
        Job = CreateJobObjectW(IntPtr.Zero, null);
        if (Job == IntPtr.Zero) throw new InvalidOperationException("CreateJobObject " + Marshal.GetLastWin32Error());
        var info = new BasicLimit { LimitFlags = JobObjectLimitActiveProcess, ActiveProcessLimit = 1 };
        if (!SetInformationJobObject(Job, JobObjectBasicLimitInformation, ref info, Marshal.SizeOf<BasicLimit>()))
            throw new InvalidOperationException("SetInformationJobObject " + Marshal.GetLastWin32Error());
        Port = CreateIoCompletionPort(new IntPtr(-1), IntPtr.Zero, UIntPtr.Zero, 1);
        var assoc = new AssociatePort { CompletionKey = IntPtr.Zero, CompletionPort = Port };
        if (Port != IntPtr.Zero && SetInformationJobObject(Job, JobObjectAssociateCompletionPortInformation, ref assoc, Marshal.SizeOf<AssociatePort>()))
            new Thread(WatchJob) { IsBackground = true, Name = "rimnetguard-job" }.Start();
        if (!AssignProcessToJobObject(Job, GetCurrentProcess()))
            throw new InvalidOperationException("AssignProcessToJobObject " + Marshal.GetLastWin32Error());
        Log.Write("job object: the game can no longer start other programs");
    }

    static void WatchJob()
    {
        while (GetQueuedCompletionStatus(Port, out uint msg, out _, out _, uint.MaxValue))
            if (msg == JobMsgActiveProcessLimit) Log.Write("blocked an attempt to start another program");
    }

    const int JobObjectBasicLimitInformation = 2, JobObjectAssociateCompletionPortInformation = 7;
    const uint JobObjectLimitActiveProcess = 0x8, JobMsgActiveProcessLimit = 3;

    [StructLayout(LayoutKind.Sequential)]
    struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AssociatePort { public IntPtr CompletionKey, CompletionPort; }

    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObjectW(IntPtr attributes, string name);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref BasicLimit info, int length);
    [DllImport("kernel32", SetLastError = true)] static extern bool SetInformationJobObject(IntPtr job, int infoClass, ref AssociatePort info, int length);
    [DllImport("kernel32", SetLastError = true)] static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateIoCompletionPort(IntPtr file, IntPtr existingPort, UIntPtr key, uint threads);
    [DllImport("kernel32", SetLastError = true)] static extern bool GetQueuedCompletionStatus(IntPtr port, out uint bytes, out UIntPtr key, out IntPtr overlapped, uint timeout);
}

// Records where the game connects to (web requests, name lookups, socket connects) and which mod asked. The runtime
// writes these events on the calling thread, so the stack shows the mod. Nothing is blocked.
sealed class NetAudit : EventListener
{
    readonly HashSet<string> seen = new();
    // Name lookups and connects of a web request run in later async steps; the request's mod flows to them.
    static readonly AsyncLocal<string> RequestMod = new();

    protected override void OnEventSourceCreated(EventSource s)
    {
        if (s.Name is "System.Net.Http" or "System.Net.NameResolution" or "System.Net.Sockets")
            EnableEvents(s, EventLevel.Informational);
    }

    protected override void OnEventWritten(EventWrittenEventArgs e)
    {
        try
        {
            var a = e.Payload;
            string target = e.EventName switch
            {
                "RequestStart" when a?.Count >= 3 => $"{a[0]}://{a[1]}:{a[2]}",
                "ResolutionStart" when a?.Count >= 1 => a[0]?.ToString(),
                "ConnectStart" when a?.Count >= 1 => Address(a[0]?.ToString()),
                _ => null,
            };
            if (string.IsNullOrEmpty(target)) return;
            var mod = Runtime.CallerMod() ?? RequestMod.Value;
            if (e.EventName == "RequestStart") RequestMod.Value = mod;
            lock (seen) if (!seen.Add(e.EventName + target + mod)) return;
            Runtime.RecordNetwork(e.EventName, target, mod);
        }
        catch { }
    }

    // "InterNetworkV6:28:{port,port,flow x4,address x16,scope x4}" or "InterNetwork:16:{port,port,address x4,...}" -> "ip:port"
    static string Address(string s)
    {
        try
        {
            int open = s.IndexOf('{');
            var b = s.Substring(open + 1, s.Length - open - 2).Split(',').Select(byte.Parse).ToArray();
            int port = b[0] << 8 | b[1];
            var ip = s.StartsWith("InterNetworkV6:") ? new System.Net.IPAddress(b[6..22]) : new System.Net.IPAddress(b[2..6]);
            if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
            return $"{ip}:{port}";
        }
        catch { return s; }
    }
}

public static class UrlBroker
{
    public static string RequestDir(GamePaths p) => Path.Combine(p.GuardDir, "open-requests");
    static GamePaths Paths;

    public static bool Prefix(string url)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(url)) return false;
            Write(".txt", url);
        }
        catch (Exception e) { Log.Write("open request failed: " + e.Message); }
        return false;
    }

    public static void Write(string ext, string content)
    {
        Paths ??= Host.Game.Detect();
        var dir = RequestDir(Paths);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, $"{DateTime.UtcNow.Ticks}-{Guid.NewGuid():N}{ext}"), content);
    }
}

public sealed class ProgramRequest
{
    public string Mod { get; set; }
    public string File { get; set; }
    public string Arguments { get; set; }
    public List<string> Args { get; set; }
    public string Dir { get; set; }
}

// A program started by a mod the player trusts goes to the watcher, which is outside the job object. Any mod could
// fake such a request, so the watcher only opens links, folders and documents, and runs programs that are part of the
// trusted mod's checked files.
public static class ProcessBroker
{
    public static bool Prefix(Process __instance, ref bool __result)
    {
        try
        {
            var mods = Runtime.CallerMods();
            if (mods.Count == 0 || !mods.All(Runtime.IsTrusted)) return true;
            var si = __instance.StartInfo;
            if (string.IsNullOrWhiteSpace(si.FileName)) return true;
            UrlBroker.Write(".proc", JsonSerializer.Serialize(new ProgramRequest
            {
                Mod = Path.GetFullPath(mods[0]).TrimEnd('\\'), File = si.FileName, Arguments = si.Arguments, Args = si.ArgumentList.ToList(), Dir = si.WorkingDirectory,
            }));
            Log.Write($"program of a trusted mod handed to the watcher: {si.FileName} ({mods[0]})");
            __result = true;
            return false;
        }
        catch (Exception e) { Log.Write("program request failed: " + e.Message); return true; }
    }
}

// Runs in a second game process started before the job object, so it can still start the game again.
// The startup hook sends it here before the game's own code runs.
#pragma warning disable CA1416

public static class Watcher
{
    public static void Run(int gamePid)
    {
        var p = Host.Game.Detect();
        Lang.Current = Host.Game.Language(p);
        Directory.CreateDirectory(p.GuardDir);
        Log.FilePath = Path.Combine(p.GuardDir, "watch.log");
        Process game;
        try { game = Process.GetProcessById(gamePid); }
        catch { Log.Write("game not found: " + gamePid); return; }
        var started = game.StartTime;
        var read = Task.Run(ReadTrusted);
        if (read.Wait(5000)) (TrustedDirs, TrustedShas) = read.Result;
        Log.Write($"watching game pid={gamePid} trusted folders={TrustedDirs.Count}");
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
        new Thread(() => MemoryScan.Loop(gamePid, p, () => !game.HasExited)) { IsBackground = true, Name = "rimnetguard-memory" }.Start();

        var test = TestSwitches.Get("TEST_AUTOSTART");
        var dirs = test != null
            ? new[] { test }
            : new[] { Environment.GetFolderPath(Environment.SpecialFolder.Startup), Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup) };
        const string run = @"Software\Microsoft\Windows\CurrentVersion\";
        var keys = test != null
            ? new[] { (Registry.CurrentUser, @"Software\" + Edition.Current.ProductName + @"Test\Run") }
            : new[] { (Registry.CurrentUser, run + "Run"), (Registry.CurrentUser, run + "RunOnce"), (Registry.LocalMachine, run + "Run"), (Registry.LocalMachine, run + "RunOnce") };

        var seen = Snapshot(dirs, keys);
        bool killed = false;
        while (!game.WaitForExit(1000))
        {
            HandleOpenRequests(p);
            var now = Snapshot(dirs, keys);
            var added = now.Where(kv => !seen.ContainsKey(kv.Key)).ToList();
            if (added.Count > 0)
            {
                killed = true;
                try { game.Kill(); Log.Write("autostart change: game ended"); }
                catch (Exception e) { Log.Write("kill failed: " + e.Message); }
                var names = added.Select(kv => Quarantine(p, kv.Value)).ToList();
                foreach (var n in names) Runtime.AddEvent(p, "autostart", null, n);
                Notifier.Alert(Lang.T("守卫发现：游戏运行的时候，有程序把下面的东西加进了开机自动运行：\n\n"
                    + string.Join("\n", names.Select(n => "• " + n))
                    + "\n\n这很可能是某个 mod 干的。守卫已经关掉游戏，并把它移走了，它不会再自动运行。"
                    + "\n\n建议用杀毒软件全盘扫描一次。最近新订阅或更新过的 mod，请先取消订阅。",
                    "The guard found that a program was added to start automatically while the game was running:\n\n"
                    + string.Join("\n", names.Select(n => "• " + n))
                    + "\n\nA mod may have done this. The guard closed the game and moved the program, so it will not start automatically again."
                    + "\n\nScan your computer with antivirus software. Unsubscribe from mods you recently added or updated.",
                    "Защитник обнаружил, что во время игры программа была добавлена в автозапуск:\n\n"
                    + string.Join("\n", names.Select(n => "• " + n))
                    + "\n\nЭто мог сделать мод. Защитник закрыл игру и переместил программу, поэтому она больше не запустится автоматически."
                    + "\n\nПроверьте компьютер антивирусом. Отпишитесь от недавно добавленных или обновлённых модов.",
                    "ゲーム中にプログラムが自動起動に追加されたことをGuardが確認しました：\n\n"
                    + string.Join("\n", names.Select(n => "• " + n))
                    + "\n\nModが行った可能性があります。Guardはゲームを終了してプログラムを移動したため、自動起動しません。"
                    + "\n\nウイルス対策ソフトでPC全体を確認してください。最近追加または更新したModの登録を解除してください。"),
                    "守卫发现：游戏运行的时候，有程序把下面的东西加进了开机自动运行：\n\n" + string.Join("\n", names.Select(n => "• " + n)));
                break;
            }
            seen = now;
        }

        var trustRequest = Path.Combine(p.GuardDir, Trust.RequestFile);
        if (!killed && Enforcer.Advanced(p) && File.Exists(trustRequest))
        {
            Log.Write("waiting for the SYSTEM monitor to process trust requests");
            int waited = 0;
            while (waited < 150 && File.Exists(trustRequest))
            {
                Thread.Sleep(1000);
                waited++;
            }
            Log.Write(File.Exists(trustRequest)
                ? $"SYSTEM monitor wait timed out after {waited}s"
                : $"SYSTEM monitor finished after {waited}s");
        }

        var mode = Runtime.ModeRequestPath(p);
        bool modeRequested = !killed && File.Exists(mode) && File.GetLastWriteTime(mode) >= started;
        var updateExe = SelfDir == null ? null : Path.Combine(SelfDir, Edition.Current.InstallerDirName, Edition.Current.AdminExeName);
        bool updateNeeded = !killed && !modeRequested && SelfDir != null && Protection.Load(p) == null &&
            GuardRunner.GuardUpdateIn(SelfDir) && File.Exists(updateExe);
        var req = Runtime.RestartPath(p);
        bool restartRequested = !killed && File.Exists(req) && File.GetLastWriteTime(req) >= started;
        bool updateStarted = false;
        if (restartRequested)
        {
            var args = File.ReadAllLines(req);
            File.Delete(req);
            if (updateNeeded)
            {
                var si = new ProcessStartInfo(updateExe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(updateExe) };
                foreach (var a in new[] { "switch", "update-guard", p.GameDir, "--config", p.ConfigDir, "--restart" }.Concat(args))
                    si.ArgumentList.Add(a);
                Process.Start(si)?.Dispose();
                updateStarted = true;
                Log.Write("guard update handed restart to " + updateExe);
            }
            else
            {
                var si = new ProcessStartInfo(Environment.ProcessPath) { UseShellExecute = false, WorkingDirectory = p.GameDir };
                foreach (var a in args) si.ArgumentList.Add(a);
                var g = Process.Start(si);
                Log.Write("restarted the game for its restart button, pid=" + g?.Id);
            }
        }
        if (modeRequested)
            try
            {
                var lines = File.ReadAllLines(mode);
                File.Delete(mode);
                var target = lines.FirstOrDefault() is "advanced" or "update" or "uninstall" or "advanced-update" ? lines[0] : "normal";
                // The admin program of the mode that is installed now; it asks Windows for rights once the game is gone.
                var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Edition.Current.LocalRootName, "app", Edition.Current.AdminExeName);
                var admin = Path.Combine(Edition.Current.AdminRoot, "admin", Edition.Current.AdminExeName);
                var fromMod = SelfDir == null ? "" : Path.Combine(SelfDir, Edition.Current.InstallerDirName, Edition.Current.AdminExeName);
                var exe = target == "advanced-update" ? fromMod : target == "advanced" ? local : target == "uninstall" && !File.Exists(admin) ? local : admin;
                if (!File.Exists(exe))
                    Notifier.Alert(Edition.Current.ManagerMissingText, Edition.Current.ManagerMissingLogText);
                else
                {
                    var si = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
                    si.ArgumentList.Add("switch");
                    si.ArgumentList.Add(target);
                    si.ArgumentList.Add(p.GameDir);
                    si.ArgumentList.Add("--config");
                    si.ArgumentList.Add(p.ConfigDir);
                    foreach (var a in lines.Skip(1)) si.ArgumentList.Add(a);
                    Process.Start(si)?.Dispose();
                    Log.Write("mode switch to " + target + " handed to " + exe);
                }
            }
            catch (Exception e) { Log.Write("mode switch failed: " + e.Message); }
        if (!killed && !modeRequested && !updateStarted && SelfDir != null) UpdateGuard(p);
        Log.Write("game exited, watcher done");
    }

    // Normal mode: a different guard build in the edition package replaces the installed one after the game closes, silently.
    static void UpdateGuard(GamePaths p)
    {
        try
        {
            if (Protection.Load(p) != null || !GuardRunner.GuardUpdateIn(SelfDir)) return;
            var exe = Path.Combine(SelfDir, Edition.Current.InstallerDirName, Edition.Current.AdminExeName);
            if (!File.Exists(exe)) return;
            var si = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
            foreach (var a in new[] { "switch", "update-guard", p.GameDir, "--config", p.ConfigDir }) si.ArgumentList.Add(a);
            Process.Start(si)?.Dispose();
            Log.Write("the mod has another guard build, updating from " + SelfDir);
        }
        catch (Exception e) { Log.Write("guard update failed: " + e.Message); }
    }

    static string SelfDir;
    static List<string> TrustedDirs = new();
    static HashSet<string> TrustedShas = new(StringComparer.OrdinalIgnoreCase);

    static (List<string>, HashSet<string>) ReadTrusted()
    {
        var dirs = new List<string>();
        var shas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            string l;
            while ((l = Console.In.ReadLine()) != null)
            {
                var a = l.Split('\t');
                if (a.Length != 2) continue;
                if (a[0] == "dir") dirs.Add(a[1]);
                else if (a[0] == "sha") shas.Add(a[1]);
                else if (a[0] == "self") SelfDir = a[1];
            }
        }
        catch { }
        return (dirs, shas);
    }

    static readonly Queue<DateTime> RecentOpens = new();

    static void HandleOpenRequests(GamePaths p)
    {
        var dir = UrlBroker.RequestDir(p);
        if (!Directory.Exists(dir)) return;
        foreach (var f in Directory.GetFiles(dir).OrderBy(x => x, StringComparer.Ordinal))
        {
            string url;
            try { url = File.ReadAllText(f).Trim(); File.Delete(f); }
            catch { continue; }
            while (RecentOpens.Count > 0 && (DateTime.Now - RecentOpens.Peek()).TotalSeconds > 10) RecentOpens.Dequeue();
            if (RecentOpens.Count >= 3) { Log.Write("open refused, too many at once: " + url); continue; }
            if (f.EndsWith(".proc", StringComparison.OrdinalIgnoreCase))
            {
                RecentOpens.Enqueue(DateTime.Now);
                StartProgram(p, url);
                continue;
            }
            var target = OpenTarget(p, url);
            if (target == null) { Log.Write("open refused: " + url); continue; }
            RecentOpens.Enqueue(DateTime.Now);
            try { Process.Start(target)?.Dispose(); Log.Write("opened: " + url); }
            catch (Exception e) { Log.Write("open failed " + url + ": " + e.Message); }
        }
    }

    // Only web links (in the default browser) and folders of the game, its mods and its save data (in Explorer).
    // A file path opens the folder that contains it; nothing is ever run.
    static ProcessStartInfo OpenTarget(GamePaths p, string url)
    {
        if (url.Length > 2048 || !Uri.TryCreate(url, UriKind.Absolute, out var u)) return null;
        if (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            return new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true };
        if (!u.IsFile || u.IsUnc) return null;
        var path = Path.GetFullPath(u.LocalPath).TrimEnd('\\');
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (dir == null || !Directory.Exists(dir)) return null;
        var roots = new[] { p.GameDir, p.WorkshopDir, p.SaveDataDir, Host.Game.Detect(p.GameDir).SaveDataDir };
        if (!roots.Any(r => dir.Equals(r, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(r.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
            return null;
        var si = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        si.ArgumentList.Add(dir);
        return si;
    }

    static readonly HashSet<string> DocumentExt = new(StringComparer.OrdinalIgnoreCase)
    {
        ".txt", ".log", ".md", ".xml", ".json", ".csv", ".ini", ".cfg", ".yaml", ".yml", ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".webp", ".pdf", ".htm", ".html", ".rws",
    };

    // Only for a mod in the trusted list: links and folders (anywhere), documents with their default program, and
    // .exe files inside that mod whose content was approved.
    static void StartProgram(GamePaths p, string json)
    {
        ProgramRequest r;
        try { r = JsonSerializer.Deserialize<ProgramRequest>(json); }
        catch { Log.Write("program request unreadable"); return; }
        if (r?.Mod == null || r.File == null || !TrustedDirs.Contains(r.Mod, StringComparer.OrdinalIgnoreCase)) { Log.Write("program refused, not a trusted mod: " + r?.File); return; }
        var file = r.File.Trim().Trim('"');
        var args = r.Args is { Count: > 0 } ? r.Args : SplitArgs(r.Arguments);
        FileStream held = null;
        try
        {
            ProcessStartInfo si = null;
            if (Uri.TryCreate(file, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
                si = new ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true };
            else
            {
                if (Path.GetFileName(file).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase) || file.Equals("explorer", StringComparison.OrdinalIgnoreCase))
                    file = args.Select(a => a.StartsWith("/select,", StringComparison.OrdinalIgnoreCase) ? a.Substring(8) : a).FirstOrDefault(a => !a.StartsWith('/'))?.Trim('"') ?? "";
                var baseDir = !string.IsNullOrEmpty(r.Dir) && Directory.Exists(r.Dir) ? r.Dir : r.Mod;
                var path = file.Length == 0 ? null : Path.GetFullPath(Path.Combine(baseDir, file));
                if (path != null && Directory.Exists(path)) si = Explorer(path);
                else if (path != null && File.Exists(path))
                {
                    if (path.StartsWith(r.Mod + "\\", StringComparison.OrdinalIgnoreCase) && Path.GetExtension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(held));
                        if (TrustedShas.Contains(sha))
                        {
                            si = new ProcessStartInfo(path) { UseShellExecute = false, WorkingDirectory = baseDir };
                            foreach (var a in args) si.ArgumentList.Add(a);
                        }
                    }
                    else if (DocumentExt.Contains(Path.GetExtension(path)))
                    {
                        var roots = new[] { r.Mod, p.SaveDataDir, p.GameDir }.Where(root => !string.IsNullOrEmpty(root))
                            .Select(root => Path.GetFullPath(root).TrimEnd('\\')).ToList();
                        if (roots.Any(root => path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                            path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)))
                            si = new ProcessStartInfo(path) { UseShellExecute = true };
                    }
                }
            }
            if (si == null) { Log.Write($"program refused: {r.File} {r.Arguments} ({r.Mod})"); return; }
            Process.Start(si)?.Dispose();
            Log.Write($"started for trusted mod {r.Mod}: {si.FileName} {string.Join(" ", si.ArgumentList)}");
        }
        catch (Exception e) { Log.Write("program start failed " + r.File + ": " + e.Message); }
        finally { held?.Dispose(); }
    }

    static ProcessStartInfo Explorer(string dir)
    {
        var si = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")) { UseShellExecute = false };
        si.ArgumentList.Add(dir);
        return si;
    }

    // Windows command-line rules, close enough for paths in quotes.
    static List<string> SplitArgs(string s)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(s)) return list;
        var cur = new System.Text.StringBuilder();
        bool quoted = false, any = false;
        foreach (var c in s)
        {
            if (c == '"') { quoted = !quoted; any = true; }
            else if (char.IsWhiteSpace(c) && !quoted) { if (any) list.Add(cur.ToString()); cur.Clear(); any = false; }
            else { cur.Append(c); any = true; }
        }
        if (any) list.Add(cur.ToString());
        return list;
    }

    // key -> what it is (file path or registry value). Changing an entry gives it a new key.
    static Dictionary<string, (string File, RegistryKey Hive, string Key, string Name)> Snapshot(string[] dirs, (RegistryKey, string)[] keys)
    {
        var d = new Dictionary<string, (string, RegistryKey, string, string)>();
        foreach (var dir in dirs)
        {
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.EnumerateFiles(dir))
                d["file:" + f + "|" + File.GetLastWriteTimeUtc(f).Ticks] = (f, null, null, null);
        }
        foreach (var (hive, key) in keys)
        {
            using var k = hive.OpenSubKey(key);
            if (k == null) continue;
            foreach (var n in k.GetValueNames())
                d[$"reg:{hive.Name}\\{key}\\{n}={k.GetValue(n)}"] = (null, hive, key, n);
        }
        return d;
    }


    static string Quarantine(GamePaths p, (string File, RegistryKey Hive, string Key, string Name) e)
    {
        var q = Path.Combine(p.GuardDir, "quarantine");
        Directory.CreateDirectory(q);
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        if (e.File != null)
        {
            try { File.Move(e.File, Path.Combine(q, stamp + "_" + Path.GetFileName(e.File)), true); Log.Write("quarantined file " + e.File); }
            catch (Exception x) { Log.Write("quarantine failed " + e.File + ": " + x.Message); }
            return Path.GetFileName(e.File);
        }
        try
        {
            using var k = e.Hive.OpenSubKey(e.Key, writable: true);
            var v = k?.GetValue(e.Name);
            File.AppendAllText(Path.Combine(q, "registry.txt"), $"{stamp}\t{e.Hive.Name}\\{e.Key}\t{e.Name}\t{v}{Environment.NewLine}");
            k?.DeleteValue(e.Name, false);
            Log.Write($"removed autostart value {e.Hive.Name}\\{e.Key}\\{e.Name}={v}");
        }
        catch (Exception x) { Log.Write("remove value failed " + e.Name + ": " + x.Message); }
        return e.Name;
    }
}

#pragma warning restore CA1416
