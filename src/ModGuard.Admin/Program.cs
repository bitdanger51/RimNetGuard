using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Win32;
using ModGuard;

namespace ModGuard.Admin
{
    // Normal mode runs as the player: the guard sits in the player's own folder and nothing asks for administrator rights.
    // Advanced mode runs elevated and owns what a mod running as the player must not be able to change: the protected
    // copy of the guard, the game folder's permissions and the game's startup configuration.
    //   (no arguments): the window players use to install, switch modes, allow an update or uninstall
    //   setup [--game <dir>] [--from <guard dir>] | remove | repair          normal mode
    //   install [--game <dir>] [--from <guard build dir>] [--no-shortcuts]  advanced mode (asks Windows for rights)
    //   lock | unlock | update | uninstall | downgrade | status            (all accept --quiet: no windows)
    public static class Program
    {
        public static string Root => Edition.Current.AdminRoot;
        internal static string Title => Edition.Current.Title;
        internal static string Text(AdminMessage message, params string[] args) => AdminProfile.Current.Text(message, args);
        static string AppsKey => Edition.Current.AppsKey;
        static string StatePath => Path.Combine(Root, "state.txt");
        static string BaselinePath => Path.Combine(Root, "root-files.txt");
        static string AclBackupPath => Path.Combine(Root, "acl-backup.txt");
        static string GuardDir => Path.Combine(Root, "guard");
        public static string HookPath => Path.Combine(GuardDir, Edition.Current.HookFileName);
        internal static string StubPath(string game) => Path.Combine(game, Edition.Current.StubFileName);
        static string AdminDir => Path.Combine(Root, "admin");
        static string AdminPath => Path.Combine(AdminDir, Edition.Current.AdminExeName);
        static string TaskName => Edition.Current.TaskName;
        static string OriginalConfig => Path.Combine(Root, "runtimeconfig.original.json");
        static bool Quiet;
        internal static int GamePid;
        static string ResultPath;
        static string Step;

        static string LocalRoot => Path.Combine(Player.LocalAppData, Edition.Current.LocalRootName);
        internal static string LocalGuardDir => Path.Combine(LocalRoot, "guard");
        static string LocalHookPath => Path.Combine(LocalGuardDir, Edition.Current.HookFileName);
        static string LocalAppDir => Path.Combine(LocalRoot, "app");
        static string LocalAppPath => Path.Combine(LocalAppDir, Edition.Current.AdminExeName);
        static string LocalStatePath => Path.Combine(LocalRoot, "normal.txt");
        static string NormalShortcutPath => Path.Combine(Player.Programs, Title + ".lnk");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        internal const int Cancelled = 1223;
        internal static readonly bool Elevated = IsElevated();
        static readonly HashSet<string> AdminCommands = new HashSet<string>
        {
            "install", "lock", "unlock", "update", "uninstall", "downgrade", "status", "monitor", "monitor-action",
        };

        static bool IsElevated()
        {
            using (var id = WindowsIdentity.GetCurrent()) return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static string[] DefaultWritable => Edition.Current.WritableDirs;
        // DLL names Windows looks for in the game folder before System32; the game ships none of them.
        static readonly HashSet<string> HijackNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "winhttp.dll", "version.dll", "winmm.dll", "dinput8.dll", "dxgi.dll", "d3d9.dll", "d3d11.dll", "d3d12.dll",
            "dsound.dll", "xinput1_3.dll", "xinput1_4.dll", "wininet.dll", "iphlpapi.dll", "dbghelp.dll", "userenv.dll",
            "cryptbase.dll", "uxtheme.dll", "dwmapi.dll", "msimg32.dll", "hid.dll", "opengl32.dll", "secur32.dll",
            "profapi.dll", "wtsapi32.dll", "mswsock.dll", "dnsapi.dll", "winspool.drv", "dbgcore.dll", "wer.dll",
        };

        const uint MbInfo = 0x40, MbError = 0x10;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int MessageBoxW(IntPtr h, string text, string caption, uint type);

        public static int Main(string[] args)
        {
            var filtered = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                if ((args[i] == "--player-sid" || args[i] == "--config" || args[i] == "--game-pid" || args[i] == "--result") && i + 1 < args.Length)
                {
                    if (args[i] == "--player-sid") Player.Sid = args[++i];
                    else if (args[i] == "--config") Player.ConfigOverride = args[++i];
                    else if (args[i] == "--game-pid") GamePid = int.Parse(args[++i]);
                    else ResultPath = args[++i];
                }
                else filtered.Add(args[i]);
            }
            args = filtered.ToArray();
            Lang.Current = AdminProfile.Current.LanguageFromConfig(Player.ConfigDir);
            Quiet = args.Contains("--quiet");
            var cmd = args.Length > 0 ? args[0] : "ui";
            try
            {
                if (AdminCommands.Contains(cmd) && !Elevated)
                    return RunElevated(string.Join(" ", args.Select(Quote)), true);
                if (Elevated)
                {
                    Acl.EnablePrivileges();
                    if (cmd != "uninstall" || File.Exists(StatePath) || Directory.Exists(Root)) PrepareRoot();
                }
                Log("run " + string.Join(" ", args));
                switch (cmd)
                {
                    case "ui": return Ui.Run();
                    case "setup":
                        return Setup(Opt(args, "--game") ?? FindGame(), Opt(args, "--from") ?? PackagedGuard ?? throw new InvalidOperationException(Lang.T("找不到守卫文件", "Guard files were not found.", "Файлы защитника не найдены.", "Guardのファイルが見つかりません。")), args.Contains("--from-game"));
                    case "remove": return Remove(Opt(args, "--game"));
                    case "repair": return Repair(args.Skip(1).FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal)));
                    case "downgrade": return Downgrade(LoadState());
                    case "install":
                        return Install(Opt(args, "--game") ?? FindGame(), Opt(args, "--from") ?? Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "guard"), !args.Contains("--no-shortcuts"));
                    case "lock": return Lock(LoadState(), "lock");
                    case "unlock": return Unlock(LoadState());
                    case "update": return Update(LoadState());
                    case "uninstall": return Uninstall(ReadState());
                    case "status": return Status();
                    case "switch": return Switch(args[1], args[2], args.Skip(3).Where(a => a != "--quiet").ToArray());
                    case "monitor": return Monitor.Run(LoadState().Game);
                    // test switch: "action=log" only records, "quiet" sends no windows
                    case "monitor-action": File.WriteAllText(Path.Combine(Root, "monitor.cfg"), string.Join(" ", args.Skip(1).Where(a => a != "--quiet"))); return 0;
                    default: Show(Lang.T("不认识的命令：" + cmd, "Unknown command: " + cmd, "Неизвестная команда: " + cmd, "不明なコマンド：" + cmd), MbError); return 2;
                }
            }
            catch (Exception e)
            {
                Fail(e);
                if (ResultPath != null)
                    try { File.WriteAllText(ResultPath, Reason(e), new UTF8Encoding(false)); } catch { }
                return 1;
            }
        }

        internal static void Fail(Exception e)
        {
            try { Log("FAILED " + e); } catch { }
            Show(Lang.T("守卫的管理程序出错了：" + e.Message, "The guard manager encountered a problem: " + e.Message,
                "В программе управления защитником произошла ошибка: " + e.Message, "Guardの管理プログラムで問題が発生しました：" + e.Message), MbError);
        }

        internal static string Reason(Exception e)
        {
            if (e is SetupException || e is InvalidOperationException) return e.Message;
            if (e is UnauthorizedAccessException || e is SecurityException)
            {
                if (Step == null) return e.Message;
                var steps = StepNames;
                return Lang.T($"在“{steps[Lang.Zh]}”这一步没有权限。常见原因是杀毒软件拦住了。请在杀毒软件里允许 RimNetGuard，再点一次“一键安装”。",
                    $"RimNetGuard does not have permission while {steps[Lang.En]}. Antivirus software may be blocking it. Allow RimNetGuard in your antivirus software, then click “Install with one click” again.",
                    $"У RimNetGuard нет доступа на этапе «{steps[Lang.Ru]}». Возможно, его блокирует антивирус. Разрешите RimNetGuard в антивирусе и снова нажмите «Установить одним нажатием».",
                    $"「{steps[Lang.Ja]}」の段階でRimNetGuardに権限がありません。ウイルス対策ソフトにブロックされている可能性があります。ウイルス対策ソフトでRimNetGuardを許可してから、もう一度「ワンクリックでインストール」を押してください。");
            }
            if (e is IOException && (e.HResult == unchecked((int)0x80070070u) || e.HResult == unchecked((int)0x80070027u)))
                return Lang.T("磁盘空间不够，装不下守卫。请清理出一些空间，再点一次“一键安装”。",
                    "There is not enough disk space to install the guard. Free up some space, then click “Install with one click” again.",
                    "Недостаточно места на диске для установки защитника. Освободите место и снова нажмите «Установить одним нажатием».",
                    "Guardをインストールするためのディスク容量が不足しています。空き容量を増やしてから、もう一度「ワンクリックでインストール」を押してください。");
            if (Step == null) return e.Message;
            var names = StepNames;
            return Lang.T($"安装在“{names[Lang.Zh]}”这一步出错了：{e.Message}",
                $"Installation failed while {names[Lang.En]}: {e.Message}",
                $"Ошибка при {names[Lang.Ru]}: {e.Message}",
                $"「{names[Lang.Ja]}」の段階でインストール中にエラーが発生しました：{e.Message}");
        }

        static string[] StepNames => Step switch
        {
            "复制守卫文件" => new[] { "复制守卫文件", "copying the guard files", "копировании файлов защитника", "Guardファイルのコピー" },
            "复制管理程序" => new[] { "复制管理程序", "copying the manager", "копировании программы управления", "管理プログラムのコピー" },
            "在游戏文件夹里放启动文件" => new[] { "在游戏文件夹里放启动文件", "putting the startup file in the game folder", "размещении файла запуска в папке игры", "ゲームフォルダーへの起動ファイルの配置" },
            "修改游戏的启动设置" => new[] { "修改游戏的启动设置", "changing the game's startup settings", "изменении параметров запуска игры", "ゲームの起動設定の変更" },
            "添加开始菜单和“设置 > 应用”里的入口" => new[] { "添加开始菜单和“设置 > 应用”里的入口", "adding entries to the Start menu and “Settings > Apps”", "добавлении пунктов в меню «Пуск» и раздел «Параметры > Приложения»", "スタートメニューと「設定 > アプリ」への項目の追加" },
            "记录安装状态" => new[] { "记录安装状态", "saving the installation status", "сохранении состояния установки", "インストール状態の記録" },
            _ => new[] { Step, Step, Step, Step },
        };

        // The guard files shipped next to this program, when it runs from the downloaded package rather than the installed copy.
        internal static string PackagedGuard
        {
            get
            {
                var self = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
                var d = Path.Combine(self, "guard");
                return !Same(self, AdminDir) && !Same(self, LocalAppDir) && File.Exists(Path.Combine(d, Edition.Current.HookFileName)) ? d : null;
            }
        }

        internal static string TryFindGame() { try { return FindGame(); } catch { return null; } }
        static string FindGame() => AdminProfile.Current.FindGame();

        // Waiting for the game to close and for Steam can take hours; that runs as its own process, the window stays free.
        internal static int StartUpdate() => RunElevated("update", false);

        internal static string Quote(string a) =>
            a.Length > 0 && a.IndexOfAny(new[] { ' ', '"', '\t' }) < 0 ? a : "\"" + a.Replace("\"", "\\\"") + "\"";

        // Exit code of the elevated run (0 when not waiting), or Cancelled when the player said no to the Windows prompt.
        internal static int RunElevated(string args, bool wait)
        {
            var exe = Process.GetCurrentProcess().MainModule.FileName;
            args += " --player-sid " + Quote(Player.Sid ?? Player.CurrentSid);
            if (Player.ConfigOverride != null) args += " --config " + Quote(Player.ConfigOverride);
            try
            {
                using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" }))
                {
                    if (!wait) return 0;
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Win32Exception e) when (e.NativeErrorCode == Cancelled) { return Cancelled; }
        }

        static bool AskGameClosed(string game)
        {
            if (!GameRunning(game)) return true;
            Show(Text(AdminMessage.GameRunning), MbInfo);
            return false;
        }

        // The protected folder: a planted link is removed, then everything in it gets administrator-only permissions.
        static void PrepareRoot()
        {
            var di = new DirectoryInfo(Root);
            if (di.Exists && (di.Attributes & FileAttributes.ReparsePoint) != 0) di.Delete();
            Directory.CreateDirectory(Root);
            Acl.ApplyTree(Root, (rel, dir, parent) => rel.Length == 0 ? Acl.LockedRoot(false) : Acl.Child(parent, dir, Acl.Admins), new string[0], _ => { });
        }

        internal static int Install(string game, string from, bool shortcuts)
        {
            game = Path.GetFullPath(game).TrimEnd('\\');
            from = Path.GetFullPath(from);
            if (!File.Exists(Path.Combine(game, Edition.Current.GameExeName))) throw new InvalidOperationException(Text(AdminMessage.GameNotFound, game));
            if (!File.Exists(Path.Combine(from, Edition.Current.HookFileName))) throw new InvalidOperationException(Lang.T("找不到守卫文件：" + from, "Guard files were not found: " + from, "Файлы защитника не найдены: " + from, "Guardのファイルが見つかりません：" + from));
            State s = File.Exists(StatePath) ? LoadState() : null;
            if (s != null && !Same(s.Game, game)) throw new InvalidOperationException(Lang.T("守卫已经装在另一个游戏文件夹：" + s.Game,
                "The guard is already installed in another game folder: " + s.Game, "Защитник уже установлен в другой папке игры: " + s.Game, "Guardは別のゲームフォルダーにインストール済みです：" + s.Game));
            if (!AskGameClosed(game)) return 4;

            StopMonitor();
            if (Directory.Exists(GuardDir)) Directory.Delete(GuardDir, true);
            ModGuard.Admin.Unlock.CopyTree(from, GuardDir);
            var selfDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (!Same(selfDir, AdminDir))
            {
                if (Directory.Exists(AdminDir)) Directory.Delete(AdminDir, true);
                ModGuard.Admin.Unlock.CopyTree(selfDir, AdminDir);
            }
            var old = Path.Combine(Root, Edition.Current.AdminExeName);
            if (File.Exists(old)) File.Delete(old);
            PrepareRoot();
            Directory.CreateDirectory(Path.Combine(Root, Trust.ProtectedDirName));
            MigrateTrustToAdvanced();
            // The monitor runs as SYSTEM and cannot see the player's game language otherwise.
            File.WriteAllText(Path.Combine(Root, "player-config.txt"), Player.ConfigDir);

            s = s ?? new State { Game = game, Writable = DefaultWritable.ToList() };
            if (!File.Exists(AclBackupPath)) Log($"saved permissions of {Acl.Save(game, s.Writable, AclBackupPath)} items");
            var cfg = Path.Combine(game, Edition.Current.RuntimeConfigName);
            if (!File.Exists(OriginalConfig)) File.Copy(cfg, OriginalConfig);
            Lock(s, "install");
            StartMonitor();
            RemoveNormalBits();
            if (shortcuts) Shortcuts(true);
            AppsEntry(true);
            Show(Text(AdminMessage.AdvancedInstalled), MbInfo);
            return 0;
        }

        static string UserConfigGuardDir => Path.Combine(Player.ConfigDir, Edition.Current.LocalRootName);

        static void MigrateTrustToAdvanced()
        {
            var userGuard = UserConfigGuardDir;
            var allowSource = Path.Combine(userGuard, "allow.txt");
            var allowTarget = Path.Combine(Root, Trust.ProtectedDirName, "allow.txt");
            if (!File.Exists(allowTarget) && File.Exists(allowSource))
            {
                var lines = ReadAllowForMigration(File.ReadAllLines(allowSource), out var ids);
                if (ids.Count > 0 && !Quiet)
                {
                    var list = string.Join("\n", ids.Select(id => "• " + id));
                    var answer = MessageBoxW(IntPtr.Zero, Text(AdminMessage.TrustMigration, list), Title,
                        0x4 | 0x30 | 0x100 | 0x10000 | 0x40000);
                    if (answer == 6)
                    {
                        WriteAtomic(allowTarget, LinesText(lines));
                        Log("migrated " + ids.Count + " normal-mode allow entries");
                    }
                    else Log("normal-mode allow migration declined");
                }
                else if (ids.Count > 0) Log("normal-mode allow migration skipped in quiet mode");
            }

            var distrustSource = Path.Combine(userGuard, "distrust.txt");
            if (File.Exists(distrustSource))
            {
                File.Copy(distrustSource, Path.Combine(Root, Trust.ProtectedDirName, "distrust.txt"), true);
                Log("migrated normal-mode distrust list");
            }
            var request = Path.Combine(userGuard, Trust.RequestFile);
            if (File.Exists(request)) File.Delete(request);
        }

        static List<string> ReadAllowForMigration(IEnumerable<string> source, out List<string> ids)
        {
            var comments = new List<string>();
            var entries = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in source)
            {
                if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#", StringComparison.Ordinal))
                {
                    comments.Add(line);
                    continue;
                }
                var parts = line.Split('\t');
                var id = parts[0].Trim();
                if (id.Length > 0) entries[id] = parts.Length > 1 ? parts[1] : "";
            }

            var safeEntries = new List<string>();
            ids = new List<string>();
            foreach (var entry in entries)
            {
                var request = "allow\t" + entry.Key.ToLowerInvariant() + "\t" + entry.Key + "\t" + entry.Value;
                var parsed = Trust.Parse(new[] { request }).FirstOrDefault();
                if (parsed == null) continue;
                ids.Add(parsed.Id);
                safeEntries.Add(parsed.Id + "\t" + string.Join(",", parsed.Hashes));
            }
            ids.Sort(StringComparer.OrdinalIgnoreCase);
            return comments.Concat(safeEntries).ToList();
        }

        static string LinesText(IEnumerable<string> lines)
        {
            var all = lines.ToList();
            return all.Count == 0 ? "" : string.Join("\r\n", all) + "\r\n";
        }

        // SYSTEM task started at boot and right after install; restarted if it ever exits, never stopped for running long.
        static void StartMonitor()
        {
            var xml = $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo><Description>{Edition.Current.ProductName}: watches {Edition.Current.GameFolderName} from outside the game</Description></RegistrationInfo>
  <Triggers><BootTrigger><Enabled>true</Enabled></BootTrigger></Triggers>
  <Principals><Principal id=""Author""><UserId>S-1-5-18</UserId><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
    <Priority>7</Priority>
    <RestartOnFailure><Interval>PT1M</Interval><Count>999</Count></RestartOnFailure>
  </Settings>
  <Actions Context=""Author""><Exec><Command>{AdminPath}</Command><Arguments>monitor --quiet</Arguments></Exec></Actions>
</Task>";
            var tmp = Path.Combine(Root, "task.xml");
            File.WriteAllText(tmp, xml, Encoding.Unicode);
            Schtasks("/Create", "/TN", TaskName, "/XML", tmp, "/F");
            File.Delete(tmp);
            Schtasks("/Run", "/TN", TaskName);
        }

        static void StopMonitor()
        {
            Schtasks("/End", "/TN", TaskName);
            foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Edition.Current.AdminExeName)))
                try
                {
                    if (p.Id != Process.GetCurrentProcess().Id && Same(p.MainModule.FileName, AdminPath)) { p.Kill(); p.WaitForExit(5000); }
                }
                catch { }
            try
            {
                if (TraceEventSession.GetActiveSessionNames().Contains(Monitor.FileSessionName))
                    using (var s = new TraceEventSession(Monitor.FileSessionName, TraceEventSessionOptions.Attach)) s.Stop();
            }
            catch (Exception e) { Log("could not stop file trace: " + e.Message); }
        }

        static void Schtasks(params string[] a)
        {
            var si = new ProcessStartInfo("schtasks.exe", string.Join(" ", a.Select(x => "\"" + x + "\""))) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (var p = Process.Start(si))
            {
                var output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                Log($"schtasks {a[0]} exit={p.ExitCode} {output.Trim()}");
            }
        }

        static bool ScheduledTaskExists()
        {
            try
            {
                var si = new ProcessStartInfo("schtasks.exe", "/Query /TN \"" + TaskName + "\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(si))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    p.WaitForExit();
                    return p.ExitCode == 0;
                }
            }
            catch (Exception e)
            {
                Log("uninstall: could not query monitor task: " + e.Message);
                return false;
            }
        }

        static void InstallStub(string game, string guardDir)
        {
            var source = Path.Combine(guardDir, Edition.Current.StubFileName);
            if (!File.Exists(source)) throw new FileNotFoundException("The startup stub was not found.", source);
            var destination = StubPath(game);
            if (File.Exists(destination))
            {
                using (var sha = SHA256.Create())
                using (var existing = File.OpenRead(destination))
                using (var packaged = File.OpenRead(source))
                    if (sha.ComputeHash(existing).SequenceEqual(sha.ComputeHash(packaged))) return;
                // A stub loaded by the running game cannot be replaced; the old one still finds the guard.
                try { File.Copy(source, destination, true); }
                catch (IOException e) { Log("could not replace startup stub (in use?): " + e.Message); }
                return;
            }
            File.Copy(source, destination, true);
        }

        static void RemoveStub(string game)
        {
            try
            {
                var stub = StubPath(game);
                if (File.Exists(stub)) File.Delete(stub);
            }
            catch (Exception e) { Log("uninstall: could not remove startup stub: " + e.Message); }
        }

        static int Lock(State s, string why)
        {
            var game = s.Game;
            Quarantine(game);
            InstallStub(game, GuardDir);
            AdminProfile.Current.SetHook(Path.Combine(game, Edition.Current.RuntimeConfigName), StubPath(game));
            if (!Directory.GetDirectories(game).Any(d => Path.GetFileName(d).Equals("Mods", StringComparison.OrdinalIgnoreCase)))
                Directory.CreateDirectory(Path.Combine(game, "Mods"));
            var sw = Stopwatch.StartNew();
            var n = ApplyGame(s, steamCanWrite: false);
            s.Locked = true;
            SaveState(s);
            WriteBaseline(game);
            Log($"{why}: locked {game}, {n} items, {sw.Elapsed.TotalSeconds:F1}s");
            return 0;
        }

        static int ApplyGame(State s, bool steamCanWrite) =>
            Acl.ApplyTree(s.Game, (rel, dir, parent) =>
            {
                if (rel.Length == 0) return Acl.LockedRoot(steamCanWrite);
                var child = Acl.Child(parent, dir, Acl.Admins);
                bool writable = dir && rel.IndexOf('\\') < 0 && s.Writable.Any(w => w.Equals(rel, StringComparison.OrdinalIgnoreCase));
                return writable ? Acl.Writable(child) : child;
            }, s.Writable, Log);

        static int Unlock(State s)
        {
            var n = ApplyGame(s, steamCanWrite: true);
            s.Locked = false;
            SaveState(s);
            Log($"unlocked {s.Game}, {n} items");
            return 0;
        }

        // One confirmation per update: unlock, wait for Steam to finish, lock again. Running elevated, mods cannot stop it.
        static int Update(State s)
        {
            // Mods run inside the game; the folder opens only once every game process from it has exited.
            if (!Quiet)
                new Thread(() => Show(Text(AdminMessage.UpdateCompleted), MbInfo)) { IsBackground = true }.Start();
            var t0 = DateTime.UtcNow;
            while (GameRunning(s.Game))
            {
                if (DateTime.UtcNow - t0 > TimeSpan.FromHours(12)) { Log("update: game still running after 12h, gave up"); return 3; }
                Thread.Sleep(1000);
            }
            Unlock(s);
            var manifest = Path.GetFullPath(Path.Combine(s.Game, "..", "..", "appmanifest_" + Edition.Current.SteamAppId + ".acf"));
            int poll = int.TryParse(TestSwitches.Get("POLL"), out var x) && x > 0 ? x : 10;
            var start = SteamState.Read(manifest);
            bool seen = start.Pending;
            t0 = DateTime.UtcNow;
            Log($"update: waiting for Steam (flags={start.Flags} build={start.Build} result={start.Result})");
            while (DateTime.UtcNow - t0 < TimeSpan.FromHours(6))
            {
                Thread.Sleep(poll * 1000);
                var m = SteamState.Read(manifest);
                if (m.Pending) { seen = true; continue; }
                if (seen || m.Build != start.Build || DateTime.UtcNow - t0 > TimeSpan.FromMinutes(30))
                {
                    Log($"update: Steam done (flags={m.Flags} build={m.Build} result={m.Result})");
                    break;
                }
            }
            return Lock(s, "update");
        }

        static bool GameRunning(string game)
        {
            foreach (var p in Process.GetProcesses())
                try
                {
                    var path = p.MainModule?.FileName;
                    if (path != null && path.StartsWith(game + "\\", StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch { }
                finally { p.Dispose(); }
            return false;
        }

        internal static int Uninstall(State s)
        {
            if (s == null && !Directory.Exists(Root) && !ScheduledTaskExists()) return 0;
            if (!Quiet && MessageBoxW(IntPtr.Zero, Lang.T("卸载后，守卫不再检查 mod，游戏文件夹也不再受保护。\n\n确定要卸载吗？",
                    "After uninstalling, the guard will no longer check mods or protect the game folder.\n\nAre you sure you want to uninstall?",
                    "После удаления защитник перестанет проверять моды и защищать папку игры.\n\nУдалить программу?",
                    "アンインストールすると、GuardはModを確認せず、ゲームフォルダーも保護しなくなります。\n\nアンインストールしますか？"), Title, 0x4 | 0x20 | 0x10000 | 0x40000) != 6)
                return 5;
            if (!Elevated) return RunElevated("uninstall", true);
            if (s == null) return UninstallWithoutState();
            if (Directory.Exists(s.Game))
            {
                if (!AskGameClosed(s.Game)) return 4;
            }
            else Log("uninstall: game directory is missing: " + s.Game);
            KeepPlayerData(true);
            UninstallCore(s);
            Show(Lang.T("已经卸载守卫，游戏文件夹恢复成了原来的样子。", "The guard was uninstalled. The game folder has been restored.",
                "Защитник удалён. Папка игры восстановлена.", "Guardをアンインストールし、ゲームフォルダーを元の状態に戻しました。") +
                Lang.T("\n\n守卫的检查报告和信任列表留在了游戏存档的 Config\\RimNetGuard 文件夹里，不需要的话可以直接删掉。",
                    "\n\nThe guard's reports and trust list were kept in the RimNetGuard folder inside the game's Config folder. You can delete it if you don't need it.",
                    "\n\nОтчёты защитника и список доверенных модов остались в папке RimNetGuard внутри папки Config игры. Если они не нужны, её можно удалить.",
                    "\n\nGuardのレポートと信頼リストは、ゲームのConfigフォルダー内のRimNetGuardフォルダーに残しています。不要なら削除してかまいません。"), MbInfo);
            MovePlayerLogs(true, includeLocal: true);
            CleanupRoot(true);
            return 0;
        }

        static void UninstallCore(State s)
        {
            try { StopMonitor(); }
            catch (Exception e) { Log("uninstall: could not stop monitor: " + e.Message); }
            try { Schtasks("/Delete", "/TN", TaskName, "/F"); }
            catch (Exception e) { Log("uninstall: could not delete monitor task: " + e.Message); }
            if (!Directory.Exists(s.Game))
                Log("uninstall: game directory is missing; skipped startup hook removal, permission restore, and stub deletion: " + s.Game);
            else
            {
                var cfg = Path.Combine(s.Game, Edition.Current.RuntimeConfigName);
                if (File.Exists(cfg))
                {
                    try
                    {
                        AdminProfile.Current.SetHook(cfg, null);
                        RemoveStub(s.Game);
                    }
                    catch (Exception e) { Log("uninstall: could not remove startup hook: " + e.Message); }
                }
                else
                {
                    Log("uninstall: runtime configuration is missing; skipped startup hook removal: " + cfg);
                    RemoveStub(s.Game);
                }
                if (File.Exists(AclBackupPath))
                {
                    try
                    {
                        var saved = Acl.Load(AclBackupPath);
                        var n = Acl.ApplyTree(s.Game, (rel, dir, parent) =>
                            saved.TryGetValue(rel, out var sd) ? sd : Acl.Child(parent, dir, Acl.Admins), s.Writable, Log);
                        Log($"uninstall: restored permissions of {n} items");
                    }
                    catch (Exception e) { Log("uninstall: could not restore game permissions: " + e.Message); }
                }
            }
            try { Shortcuts(false); }
            catch (Exception e) { Log("uninstall: could not remove shortcuts: " + e.Message); }
            try { AppsEntry(false); }
            catch (Exception e) { Log("uninstall: could not remove Apps entry: " + e.Message); }
            try { NormalBits(false); }
            catch (Exception e) { Log("uninstall: could not remove normal-mode entries: " + e.Message); }
            foreach (var f in new[] { StatePath, BaselinePath, AclBackupPath, OriginalConfig })
            {
                try { if (File.Exists(f)) File.Delete(f); }
                catch (Exception e) { Log("uninstall: could not remove " + f + ": " + e.Message); }
            }
            try { if (Directory.Exists(GuardDir)) Directory.Delete(GuardDir, true); }
            catch (Exception e) { Log("could not remove guard files (game still running?): " + e.Message); }
            Log("uninstalled from " + s.Game);
        }

        static int UninstallWithoutState()
        {
            KeepPlayerData(true);
            try { StopMonitor(); }
            catch (Exception e) { Log("uninstall: could not stop monitor: " + e.Message); }
            try { Schtasks("/Delete", "/TN", TaskName, "/F"); }
            catch (Exception e) { Log("uninstall: could not delete monitor task: " + e.Message); }
            var game = TryFindGame();
            RemoveUnrecordedHook(game);
            try { NormalBits(false); }
            catch (Exception e) { Log("uninstall: could not remove normal-mode entries: " + e.Message); }
            try { Shortcuts(false); }
            catch (Exception e) { Log("uninstall: could not remove shortcuts: " + e.Message); }
            try { AppsEntry(false); }
            catch (Exception e) { Log("uninstall: could not remove Apps entry: " + e.Message); }
            MovePlayerLogs(advanced: true, includeLocal: true);
            Show(Lang.T("已经卸载守卫，游戏文件夹恢复成了原来的样子。", "The guard was uninstalled. The game folder has been restored.",
                "Защитник удалён. Папка игры восстановлена.", "Guardをアンインストールし、ゲームフォルダーを元の状態に戻しました。") +
                Lang.T("\n\n守卫的检查报告和信任列表留在了游戏存档的 Config\\RimNetGuard 文件夹里，不需要的话可以直接删掉。",
                    "\n\nThe guard's reports and trust list were kept in the RimNetGuard folder inside the game's Config folder. You can delete it if you don't need it.",
                    "\n\nОтчёты защитника и список доверенных модов остались в папке RimNetGuard внутри папки Config игры. Если они не нужны, её можно удалить.",
                    "\n\nGuardのレポートと信頼リストは、ゲームのConfigフォルダー内のRimNetGuardフォルダーに残しています。不要なら削除してかまいません。"), MbInfo);
            CleanupRoot(true);
            return 0;
        }

        // This program cannot delete itself while running; a short-lived cmd removes it afterwards.
        static void CleanupRoot(bool deleteLocalRoot)
        {
            var del = $"rmdir /s /q \"{Root}\"";
            if (deleteLocalRoot && Directory.Exists(LocalRoot)) del += $" & rmdir /s /q \"{LocalRoot}\"";
            Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 3 127.0.0.1 >nul & " + del) { CreateNoWindow = true, UseShellExecute = false });
        }

        internal static string ReadNormal()
        {
            if (!File.Exists(LocalStatePath)) return null;
            var line = File.ReadAllLines(LocalStatePath).FirstOrDefault(l => l.StartsWith("game="));
            return line?.Substring(5);
        }

        // Normal mode: the guard runs from the player's own folder; nothing asks for administrator rights.
        // fromGame: the mod's install button. The game is running but the guard is not, so nothing it uses is replaced.
        internal static int Setup(string game, string from, bool fromGame = false)
        {
            game = Path.GetFullPath(game).TrimEnd('\\');
            from = Path.GetFullPath(from);
            if (!File.Exists(Path.Combine(game, Edition.Current.GameExeName))) throw new InvalidOperationException(Text(AdminMessage.GameNotFound, game));
            if (!File.Exists(Path.Combine(from, Edition.Current.HookFileName))) throw new InvalidOperationException(Lang.T("找不到守卫文件：" + from, "Guard files were not found: " + from, "Файлы защитника не найдены: " + from, "Guardのファイルが見つかりません：" + from));
            if (ReadState() != null) throw new InvalidOperationException(Lang.T("已经开了进阶保护，不用再装普通模式。", "Advanced protection is already on. Normal mode is not needed.",
                "Расширенная защита уже включена. Обычный режим устанавливать не нужно.", "進階保護はすでに有効です。通常モードをインストールする必要はありません。"));
            if (!fromGame && !AskGameClosed(game)) return 4;
            Step = "复制守卫文件";
            Directory.CreateDirectory(LocalRoot);
            if (!Same(from, LocalGuardDir))
            {
                ModGuard.Admin.Unlock.ReplaceDir(from, LocalGuardDir, h => IsOldGuard(h, GamePid));
            }
            var selfDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            if (!Same(selfDir, LocalAppDir))
            {
                Step = "复制管理程序";
                ModGuard.Admin.Unlock.ReplaceDir(selfDir, LocalAppDir, h => IsOldGuard(h, GamePid));
            }
            Step = "在游戏文件夹里放启动文件";
            InstallStub(game, LocalGuardDir);
            Step = "修改游戏的启动设置";
            try { AdminProfile.Current.SetHook(Path.Combine(game, Edition.Current.RuntimeConfigName), StubPath(game)); }
            catch (UnauthorizedAccessException) { throw new InvalidOperationException(Lang.T("没有权限改动游戏文件夹，可以改用“安装进阶模式”。", "There is no permission to change the game folder. Try installing advanced mode.",
                "Нет разрешения на изменение папки игры. Попробуйте установить расширенный режим.", "ゲームフォルダーを変更する権限がありません。進階モードをインストールしてください。")); }
            Step = "记录安装状态";
            WriteAtomic(LocalStatePath, "game=" + game + "\r\n");
            Step = "添加开始菜单和“设置 > 应用”里的入口";
            NormalBits(true);
            Show(Text(AdminMessage.NormalInstalled), MbInfo);
            return 0;
        }

        public static bool IsOldGuard(Holder holder, int gamePid)
        {
            if (holder == null || holder.Pid == gamePid) return false;
            if (!string.IsNullOrEmpty(holder.Path))
                try { if (IsWithin(holder.Path, LocalRoot)) return true; } catch { }
            return string.Equals(Path.GetFileName(holder.Path), Edition.Current.GameExeName, StringComparison.OrdinalIgnoreCase) &&
                (holder.CommandLine ?? "").IndexOf(Edition.Current.WatchArg, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal static int Remove(string gameHint)
        {
            var recordedGame = ReadNormal();
            if (recordedGame == null)
            {
                if (ReadState() != null) return 0;
                return RemoveWithoutState(gameHint);
            }
            var game = IsGameDirectory(recordedGame) ? recordedGame :
                IsGameDirectory(gameHint) ? Path.GetFullPath(gameHint) : TryFindGame();
            if (!Quiet && MessageBoxW(IntPtr.Zero, Lang.T("卸载后，守卫不再检查 mod。\n\n确定要卸载吗？",
                    "After uninstalling, the guard will no longer check mods.\n\nAre you sure you want to uninstall?",
                    "После удаления защитник перестанет проверять моды.\n\nУдалить программу?",
                    "アンインストールすると、GuardはModを確認しなくなります。\n\nアンインストールしますか？"), Title, 0x4 | 0x20 | 0x10000 | 0x40000) != 6)
                return 5;
            if (IsGameDirectory(game))
            {
                if (!AskGameClosed(game)) return 4;
            }
            else Log("normal uninstall: game directory is missing: " + recordedGame);
            KeepPlayerData(false);
            if (ReadState() == null && IsGameDirectory(game))
            {
                var cfg = Path.Combine(game, Edition.Current.RuntimeConfigName);
                bool hookRemoved = !File.Exists(cfg);
                if (File.Exists(cfg))
                {
                    try { AdminProfile.Current.SetHook(cfg, null); hookRemoved = true; }
                    catch (Exception e) { Log("normal uninstall: could not remove startup hook: " + e.Message); }
                }
                if (hookRemoved) RemoveStub(game);
            }
            try { RemoveNormalBits(); }
            catch (Exception e) { Log("normal uninstall: could not remove normal-mode files: " + e.Message); }
            Log("normal mode removed from " + game);
            Show(Lang.T("已经卸载守卫。", "The guard was uninstalled.", "Защитник удалён.", "Guardをアンインストールしました。") +
                Lang.T("\n\n守卫的检查报告和信任列表留在了游戏存档的 Config\\RimNetGuard 文件夹里，不需要的话可以直接删掉。",
                    "\n\nThe guard's reports and trust list were kept in the RimNetGuard folder inside the game's Config folder. You can delete it if you don't need it.",
                    "\n\nОтчёты защитника и список доверенных модов остались в папке RimNetGuard внутри папки Config игры. Если они не нужны, её можно удалить.",
                    "\n\nGuardのレポートと信頼リストは、ゲームのConfigフォルダー内のRimNetGuardフォルダーに残しています。不要なら削除してかまいません。"), MbInfo);
            MovePlayerLogs(advanced: false, includeLocal: true);
            DeleteLocalRoot();
            return 0;
        }

        static int RemoveWithoutState(string gameHint)
        {
            if (!Quiet && MessageBoxW(IntPtr.Zero, Lang.T("卸载后，守卫不再检查 mod。\n\n确定要卸载吗？",
                    "After uninstalling, the guard will no longer check mods.\n\nAre you sure you want to uninstall?",
                    "После удаления защитник перестанет проверять моды.\n\nУдалить программу?",
                    "アンインストールすると、GuardはModを確認しなくなります。\n\nアンインストールしますか？"), Title, 0x4 | 0x20 | 0x10000 | 0x40000) != 6)
                return 5;
            try { NormalBits(false); }
            catch (Exception e) { Log("normal uninstall: could not remove normal-mode entries: " + e.Message); }
            KeepPlayerData(false);
            var game = IsGameDirectory(gameHint) ? Path.GetFullPath(gameHint) : TryFindGame();
            RemoveUnrecordedHook(game);
            MovePlayerLogs(advanced: false, includeLocal: true);
            DeleteLocalRoot();
            Show(Lang.T("已经卸载守卫。", "The guard was uninstalled.", "Защитник удалён.", "Guardをアンインストールしました。") +
                Lang.T("\n\n守卫的检查报告和信任列表留在了游戏存档的 Config\\RimNetGuard 文件夹里，不需要的话可以直接删掉。",
                    "\n\nThe guard's reports and trust list were kept in the RimNetGuard folder inside the game's Config folder. You can delete it if you don't need it.",
                    "\n\nОтчёты защитника и список доверенных модов остались в папке RimNetGuard внутри папки Config игры. Если они не нужны, её можно удалить.",
                    "\n\nGuardのレポートと信頼リストは、ゲームのConfigフォルダー内のRimNetGuardフォルダーに残しています。不要なら削除してかまいません。"), MbInfo);
            return 0;
        }

        static void DeleteLocalRoot()
        {
            if (Same(AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\'), LocalAppDir))
            {
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe", $"/c ping -n 3 127.0.0.1 >nul & rmdir /s /q \"{LocalRoot}\"")
                    {
                        CreateNoWindow = true,
                        UseShellExecute = false,
                    });
                }
                catch (Exception e) { Log("could not schedule LocalRoot removal: " + e.Message); }
            }
            else
            {
                try { if (Directory.Exists(LocalRoot)) Directory.Delete(LocalRoot, true); }
                catch (Exception e) { Log("could not remove LocalRoot: " + e.Message); }
            }
        }

        static void RemoveUnrecordedHook(string game)
        {
            if (!IsGameDirectory(game))
            {
                if (!string.IsNullOrEmpty(game)) Log("uninstall: game directory is missing: " + game);
                return;
            }
            var cfg = Path.Combine(game, Edition.Current.RuntimeConfigName);
            if (!File.Exists(cfg))
            {
                RemoveStub(game);
                return;
            }
            try
            {
                const string property = @"""STARTUP_HOOKS""\s*:\s*""((?:[^""\\]|\\.)*)""";
                var entries = Regex.Matches(File.ReadAllText(cfg), property).Cast<Match>()
                    .SelectMany(m => m.Groups[1].Value.Replace(@"\\", @"\")
                        .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(h => h.Trim()))
                    .ToArray();
                if (entries.Length == 0)
                {
                    RemoveStub(game);
                    return;
                }
                if (entries.Any(h => !IsManagedStartupHook(h, game))) return;
                AdminProfile.Current.SetHook(cfg, null);
                RemoveStub(game);
                Log("uninstall: removed managed stale startup hook from " + cfg);
            }
            catch (Exception e) { Log("uninstall: could not remove stale startup hook: " + e.Message); }
        }

        static bool IsManagedStartupHook(string hook, string game) =>
            Same(hook, StubPath(game)) || IsWithin(hook, LocalGuardDir) || IsWithin(hook, GuardDir);

        static bool IsWithin(string path, string directory)
        {
            var fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var prefix = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;
            return fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        // Also used when switching to advanced mode; the running program stays where it is.
        static void RemoveNormalBits()
        {
            NormalBits(false);
            try { if (Directory.Exists(LocalGuardDir)) Directory.Delete(LocalGuardDir, true); }
            catch (Exception e) { Log("could not remove " + LocalGuardDir + ": " + e.Message); }
            if (File.Exists(LocalStatePath)) File.Delete(LocalStatePath);
        }

        // Start menu and "Settings > Apps" entries, plus a check at sign-in that puts the guard back into the game's
        // startup configuration if a Steam update replaced it.
        static void NormalBits(bool add)
        {
            Lnk(NormalShortcutPath, add, LocalAppPath, "", Lang.T("查看守卫状态、开启进阶保护或卸载",
                "Check guard status, turn on advanced protection, or uninstall", "Проверить защиту, включить расширенный режим или удалить программу",
                "Guardの状態確認、進階保護の有効化、アンインストール"));
            using (var run = Player.OpenUserKey(RunKey))
            {
                if (run != null)
                {
                    if (add) run.SetValue(Edition.Current.ProductName, "\"" + LocalAppPath + "\" repair --quiet");
                    else run.DeleteValue(Edition.Current.ProductName, false);
                }
            }
            if (!add)
            {
                using (var parent = Player.OpenUserKey(Path.GetDirectoryName(AppsKey)))
                    parent?.DeleteSubKeyTree(Path.GetFileName(AppsKey), false);
                return;
            }
            using (var k = Player.OpenUserKey(AppsKey))
            {
                if (k == null) return;
                k.SetValue("DisplayName", Title);
                k.SetValue("DisplayIcon", LocalAppPath);
                k.SetValue("DisplayVersion", typeof(Program).Assembly.GetName().Version.ToString(3));
                k.SetValue("Publisher", Edition.Current.ProductName);
                k.SetValue("InstallLocation", LocalRoot);
                k.SetValue("UninstallString", UninstallCommandBuilder.Build(
                    LocalAppPath, RunKey, Edition.Current.ProductName, NormalShortcutPath, AppsKey));
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }

        static int Repair(string requestedGame)
        {
            if (ReadState() != null || !File.Exists(LocalHookPath)) return 0;
            var recorded = ReadNormal();
            var game = IsGameDirectory(requestedGame) ? Path.GetFullPath(requestedGame) : recorded;
            if (!IsGameDirectory(game)) game = TryFindGame();
            if (!IsGameDirectory(game)) return 0;
            if (string.IsNullOrEmpty(recorded) || !Same(recorded, game))
                WriteAtomic(LocalStatePath, "game=" + game + "\r\n");
            InstallStub(game, LocalGuardDir);
            var cfg = Path.Combine(game, Edition.Current.RuntimeConfigName);
            if (File.Exists(cfg)) AdminProfile.Current.SetHook(cfg, StubPath(game));
            return 0;
        }

        static bool IsGameDirectory(string game) =>
            !string.IsNullOrEmpty(game) && File.Exists(Path.Combine(game, Edition.Current.GameExeName));

        // Advanced back to normal: the guard moves to the player's folder and the game folder gets its old permissions.
        static int Downgrade(State s)
        {
            if (!AskGameClosed(s.Game)) return 4;
            if (Directory.Exists(LocalGuardDir)) Directory.Delete(LocalGuardDir, true);
            ModGuard.Admin.Unlock.CopyTree(GuardDir, LocalGuardDir);
            if (Directory.Exists(LocalAppDir)) Directory.Delete(LocalAppDir, true);
            ModGuard.Admin.Unlock.CopyTree(AdminDir, LocalAppDir);
            RestoreTrustForNormal();
            UninstallCore(s);
            InstallStub(s.Game, LocalGuardDir);
            AdminProfile.Current.SetHook(Path.Combine(s.Game, Edition.Current.RuntimeConfigName), StubPath(s.Game));
            WriteAtomic(LocalStatePath, "game=" + s.Game + "\r\n");
            NormalBits(true);
            Show(Lang.T("已经改回普通模式。游戏文件夹恢复成了原来的权限，守卫照常在每次打开游戏时检查 mod。",
                "Switched back to normal mode. The game folder permissions are restored, and the guard will keep checking mods at each game launch.",
                "Включён обычный режим. Права доступа к папке игры восстановлены, защитник продолжит проверять моды при каждом запуске.",
                "通常モードに戻しました。ゲームフォルダーのアクセス権を元に戻し、Guardは引き続き起動時にModを確認します。"), MbInfo);
            AppendQuarantineListing();
            MovePlayerLogs(advanced: true, includeLocal: false);
            CleanupRoot(false);
            return 0;
        }

        static void RestoreTrustForNormal()
        {
            var userGuard = UserConfigGuardDir;
            Directory.CreateDirectory(userGuard);
            foreach (var name in new[] { "allow.txt", "distrust.txt" })
            {
                var source = Path.Combine(Root, Trust.ProtectedDirName, name);
                var target = Path.Combine(userGuard, name);
                if (File.Exists(source)) File.Copy(source, target, true);
                else if (File.Exists(target)) File.Delete(target);
            }

            var allowPath = Path.Combine(userGuard, "allow.txt");
            var lines = File.Exists(allowPath) ? File.ReadAllLines(allowPath) : Array.Empty<string>();
            var seenPath = Trust.SeenPath(Player.LocalAppData,
                Edition.Current.LocalRootName, userGuard);
            Directory.CreateDirectory(Path.GetDirectoryName(seenPath));
            WriteAtomic(seenPath, LinesText(lines));
            Log("restored protected trust files for normal mode");
        }

        static void KeepPlayerData(bool advanced)
        {
            string userGuard;
            try { userGuard = UserConfigGuardDir; }
            catch (Exception e) { Log("uninstall: could not locate player config guard directory: " + e.Message); return; }
            try { Directory.CreateDirectory(userGuard); }
            catch (Exception e) { Log("uninstall: could not create player config guard directory: " + e.Message); }

            if (advanced)
            {
                foreach (var name in new[] { "allow.txt", "distrust.txt" })
                {
                    try
                    {
                        var source = Path.Combine(Root, Trust.ProtectedDirName, name);
                        var target = Path.Combine(userGuard, name);
                        if (File.Exists(source)) File.Copy(source, target, true);
                        else if (File.Exists(target)) File.Delete(target);
                    }
                    catch (Exception e) { Log("uninstall: could not keep " + name + ": " + e.Message); }
                }
            }

            var lockdownBackup = Path.Combine(userGuard, "lockdown-backup.xml");
            var lockdownRequest = Path.Combine(userGuard, "lockdown-request.xml");
            var lockdownRequestText = Path.Combine(userGuard, "lockdown-request.txt");
            var hasLockdownBackup = false;
            try { hasLockdownBackup = File.Exists(lockdownBackup); }
            catch (Exception e) { Log("uninstall: could not check lockdown backup: " + e.Message); }
            if (hasLockdownBackup)
            {
                var restored = false;
                try
                {
                    var activeList = AdminProfile.Current.ActiveListPath(Player.ConfigDir);
                    File.Copy(lockdownBackup, activeList, true);
                    restored = true;
                    Log("uninstall: restored mod list from lockdown");
                }
                catch (Exception e) { Log("uninstall: could not restore mod list from lockdown: " + e.Message); }

                if (restored)
                {
                    try { File.Delete(lockdownBackup); }
                    catch (Exception e) { Log("uninstall: could not delete lockdown backup: " + e.Message); }
                    try { if (File.Exists(lockdownRequest)) File.Delete(lockdownRequest); }
                    catch (Exception e) { Log("uninstall: could not delete lockdown request: " + e.Message); }
                    try { if (File.Exists(lockdownRequestText)) File.Delete(lockdownRequestText); }
                    catch (Exception e) { Log("uninstall: could not delete lockdown request: " + e.Message); }
                }
            }

            try
            {
                var request = Path.Combine(userGuard, Trust.RequestFile);
                if (File.Exists(request)) File.Delete(request);
            }
            catch (Exception e) { Log("uninstall: could not delete trust request: " + e.Message); }
        }

        static void MovePlayerLogs(bool advanced, bool includeLocal)
        {
            string userGuard;
            try { userGuard = UserConfigGuardDir; }
            catch (Exception e) { Log("uninstall: could not locate player config guard directory for logs: " + e.Message); return; }
            try { Directory.CreateDirectory(userGuard); }
            catch (Exception e) { Log("uninstall: could not create player config guard directory for logs: " + e.Message); }

            if (includeLocal)
                AppendUninstallLog(Path.Combine(LocalRoot, "admin.log"), Path.Combine(userGuard, "admin.log"));
            if (advanced)
            {
                AppendUninstallLog(Path.Combine(Root, "admin.log"), Path.Combine(userGuard, "admin.log"));
                AppendUninstallLog(Monitor.EventsPath, Path.Combine(userGuard, "monitor-events.txt"));
            }

            var earlyLog = Path.Combine(Path.GetTempPath(), Edition.Current.ProductName + ".log");
            if (AppendUninstallLog(earlyLog, Path.Combine(userGuard, "early.log")))
            {
                try { File.Delete(earlyLog); }
                catch (Exception e) { Log("uninstall: could not delete temporary log: " + e.Message); }
            }
        }

        static void AppendQuarantineListing()
        {
            try
            {
                var quarantine = Path.Combine(Root, "quarantine");
                var userGuard = UserConfigGuardDir;
                Directory.CreateDirectory(userGuard);
                var entries = Directory.Exists(quarantine)
                    ? Directory.EnumerateFiles(quarantine, "*", SearchOption.AllDirectories)
                        .Select(file =>
                        {
                            var prefix = Path.GetFullPath(quarantine).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                                + Path.DirectorySeparatorChar;
                            var name = Path.GetFullPath(file).Substring(prefix.Length);
                            return name + "\t" + new FileInfo(file).Length.ToString(System.Globalization.CultureInfo.InvariantCulture);
                        })
                        .OrderBy(line => line, StringComparer.OrdinalIgnoreCase).ToList()
                    : new List<string>();
                var header = "---- quarantine listing before downgrade from " + quarantine + " " +
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " ----\r\n";
                var listing = entries.Count == 0 ? "(empty)\r\n" : string.Join("\r\n", entries) + "\r\n";
                File.AppendAllText(Path.Combine(userGuard, "admin.log"), header + listing, new UTF8Encoding(false));
            }
            catch (Exception e) { Log("downgrade: could not save quarantine listing: " + e.Message); }
        }

        static bool AppendUninstallLog(string source, string target)
        {
            try
            {
                if (!File.Exists(source)) return false;
                var text = File.ReadAllText(source);
                var prefix = File.Exists(target) && new FileInfo(target).Length > 0 ? "\r\n" : "";
                var header = "---- moved at uninstall from " + source + " " +
                             DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + " ----\r\n";
                var ending = text.EndsWith("\n", StringComparison.Ordinal) ? "" : "\r\n";
                File.AppendAllText(target, prefix + header + text + ending, new UTF8Encoding(false));
                return true;
            }
            catch (Exception e)
            {
                Log("uninstall: could not move log from " + source + ": " + e.Message);
                return false;
            }
        }

        // From the game's settings page: the watcher starts this after the game has closed, so the Windows prompt shows on
        // the desktop and the game folder is free. The game opens again afterwards, with the same arguments.
        static int Switch(string target, string game, string[] gameArgs)
        {
            for (int i = 0; i < 120 && GameRunning(game); i++) System.Threading.Thread.Sleep(500);
            int code;
            if (target == "update-guard")
            {
                bool restart = gameArgs.Length > 0 && gameArgs[0] == "--restart";
                if (restart) gameArgs = gameArgs.Skip(1).ToArray();
                Quiet = true;
                code = Setup(game, PackagedGuard ?? throw new InvalidOperationException(Lang.T("找不到守卫文件", "Guard files were not found.", "Файлы защитника не найдены.", "Guardのファイルが見つかりません。")));
                Log("switch update-guard: " + code);
                if (restart) StartGame(game, gameArgs);
                return code;
            }
            if (target == "uninstall")
            {
                // Both ask "are you sure" first, so a request a mod faked still needs the player's yes.
                code = ReadState() != null ? RunElevated("uninstall", true) : Remove(game);
                if (code == Cancelled) Show(Lang.T("没有得到管理员权限，守卫没有卸载。", "Administrator permission was not granted. The guard was not uninstalled.",
                    "Права администратора не предоставлены. Защитник не удалён.", "管理者権限が許可されなかったため、Guardはアンインストールされていません。"), MbInfo);
                Log("switch uninstall: " + code);
                return code;
            }
            if (target == "update")
            {
                if (MessageBoxW(IntPtr.Zero, Text(AdminMessage.UpdateQuestion), Title, 0x4 | 0x20 | 0x10000 | 0x40000) != 6) return 5;
                code = StartUpdate();
                if (code == Cancelled) Show(Lang.T("没有得到管理员权限，游戏文件夹还锁着，Steam 暂时更新不了。",
                    "Administrator permission was not granted. The game folder is still locked, so Steam cannot update it yet.",
                    "Права администратора не предоставлены. Папка игры всё ещё заблокирована, Steam пока не сможет её обновить.",
                    "管理者権限が許可されなかったため、ゲームフォルダーはロックされたままで、Steamはまだ更新できません。"), MbInfo);
                Log("switch update: " + code);
                return code;
            }
            if (target == "normal")
                code = MessageBoxW(IntPtr.Zero, Lang.T("要改回普通模式吗？\n\n改回后，游戏文件夹不再锁定，mod 偷读密码时也不会立刻结束游戏。\n\n" +
                                                       "如果你没有在游戏设置里选过“普通模式”，请点“否”。",
                    "Switch back to normal mode?\n\nThe game folder will no longer be locked, and the game will not end immediately if a mod reads passwords.\n\n" +
                    "If you did not choose “Normal mode” in the game settings, click “No”.",
                    "Вернуться к обычному режиму?\n\nПапка игры больше не будет заблокирована, и игра не завершится сразу, если мод прочитает пароли.\n\n" +
                    "Если вы не выбирали «Обычный режим» в настройках игры, нажмите «Нет».",
                    "通常モードに戻しますか？\n\nゲームフォルダーはロックされず、Modがパスワードを読み取ってもゲームはすぐに終了しません。\n\n" +
                    "ゲーム設定で「通常モード」を選んでいない場合は、「いいえ」をクリックしてください。"), Title, 0x4 | 0x30 | 0x10000 | 0x40000) == 6
                    ? RunElevated("downgrade", true) : 5;
            else
                code = RunElevated($"install --game {Quote(game)} --from {Quote(target == "advanced-update" ? PackagedGuard : LocalGuardDir)}", true);
            if (code == Cancelled) Show(Lang.T("没有得到管理员权限，什么都没有改。游戏会照常打开。",
                "Administrator permission was not granted. Nothing was changed, and the game will open as usual.",
                "Права администратора не предоставлены. Ничего не изменено. Игра запустится как обычно.",
                "管理者権限が許可されなかったため、変更はありません。ゲームは通常どおり起動します。"), MbInfo);
            Log($"switch to {target}: {code}");
            StartGame(game, gameArgs);
            return code;
        }

        static void StartGame(string game, string[] gameArgs)
        {
            Process.Start(new ProcessStartInfo(Path.Combine(game, Edition.Current.GameExeName), string.Join(" ", gameArgs.Select(Quote)))
            {
                UseShellExecute = false, WorkingDirectory = game,
            })?.Dispose();
        }

        static int Status()
        {
            var sb = new StringBuilder();
            if (!File.Exists(StatePath)) sb.AppendLine("not installed");
            else
            {
                var s = LoadState();
                sb.AppendLine($"game={s.Game} locked={s.Locked} writable={string.Join("|", s.Writable)}");
                sb.AppendLine("root=" + Acl.Get(s.Game).GetSddlForm(AccessControlSections.Owner | AccessControlSections.Access));
            }
            File.WriteAllText(Path.Combine(Root, "status.txt"), sb.ToString(), new UTF8Encoding(false));
            return 0;
        }

        static void Quarantine(string game)
        {
            string dir = null;
            foreach (var f in Directory.GetFiles(game).Where(f => HijackNames.Contains(Path.GetFileName(f))))
            {
                dir = dir ?? Directory.CreateDirectory(Path.Combine(Root, "quarantine", DateTime.Now.ToString("yyyyMMdd-HHmmss"))).FullName;
                File.Move(f, Path.Combine(dir, Path.GetFileName(f)));
                Log("quarantined " + f);
            }
        }

        static bool IsCode(string f)
        {
            var e = Path.GetExtension(f).ToLowerInvariant();
            return e == ".dll" || e == ".exe" || e == ".json";
        }

        // Code files in the game folder root as of the last lock; the guard compares against it at every start.
        static void WriteBaseline(string game)
        {
            var sb = new StringBuilder();
            foreach (var f in Directory.GetFiles(game).Where(IsCode).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var i = new FileInfo(f);
                sb.Append(i.Name).Append('\t').Append(i.Length).Append('\t').Append(i.LastWriteTimeUtc.Ticks).Append("\r\n");
            }
            WriteAtomic(BaselinePath, sb.ToString());
        }

        static void Shortcuts(bool create)
        {
            var desktop = Player.Desktop;
            var programs = Player.Programs;
            var updateName = Text(AdminMessage.UpdateShortcutName);
            var update = Text(AdminMessage.UpdateShortcutDescription);
            Lnk(Path.Combine(desktop, updateName + ".lnk"), create, AdminPath, "update", update);
            Lnk(Path.Combine(programs, updateName + ".lnk"), create, AdminPath, "update", update);
            Lnk(Path.Combine(programs, Title + ".lnk"), create, AdminPath, "", Lang.T("查看守卫状态、允许 Steam 更新、改回普通模式或卸载",
                "Check guard status, allow Steam updates, switch to normal mode, or uninstall",
                "Проверить защиту, разрешить обновления Steam, вернуться к обычному режиму или удалить программу",
                "Guardの状態確認、Steam更新の許可、通常モードへの切り替え、アンインストール"));
        }

        static void Lnk(string lnk, bool create, string target, string args, string description)
        {
            if (!create) { if (File.Exists(lnk)) File.Delete(lnk); return; }
            var t = Type.GetTypeFromProgID("WScript.Shell");
            var shell = Activator.CreateInstance(t);
            var sc = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { lnk });
            var st = sc.GetType();
            st.InvokeMember("TargetPath", BindingFlags.SetProperty, null, sc, new object[] { target });
            st.InvokeMember("Arguments", BindingFlags.SetProperty, null, sc, new object[] { args });
            st.InvokeMember("Description", BindingFlags.SetProperty, null, sc, new object[] { description });
            st.InvokeMember("Save", BindingFlags.InvokeMethod, null, sc, null);
        }

        // Listed in Windows "Settings > Apps", so players can uninstall the usual way.
        static void AppsEntry(bool add)
        {
            using (var hk = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            {
                if (!add) { hk.DeleteSubKeyTree(AppsKey, false); return; }
                using (var k = hk.CreateSubKey(AppsKey))
                {
                    k.SetValue("DisplayName", Title);
                    k.SetValue("DisplayIcon", AdminPath);
                    k.SetValue("DisplayVersion", AdminProfile.Current.ManagerAssembly.GetName().Version.ToString(3));
                    k.SetValue("Publisher", Edition.Current.ProductName);
                    k.SetValue("InstallLocation", Root);
                    k.SetValue("UninstallString", "\"" + AdminPath + "\" uninstall");
                    k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
        }

        internal sealed class State
        {
            public string Game;
            public bool Locked;
            public List<string> Writable = new List<string>();
        }

        internal static State ReadState() => File.Exists(StatePath) ? LoadState() : null;

        static State LoadState()
        {
            if (!File.Exists(StatePath)) throw new InvalidOperationException(Lang.T("守卫还没有安装", "The guard is not installed.",
                "Защитник не установлен.", "Guardはインストールされていません。"));
            var s = new State();
            foreach (var line in File.ReadAllLines(StatePath))
            {
                var i = line.IndexOf('=');
                if (i < 0) continue;
                var k = line.Substring(0, i);
                var v = line.Substring(i + 1);
                if (k == "game") s.Game = v;
                else if (k == "locked") s.Locked = v == "1";
                else if (k == "writable") s.Writable = v.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries).ToList();
            }
            if (s.Game == null) throw new InvalidOperationException(Lang.T("守卫的安装记录坏了", "The guard's installation record is damaged.",
                "Запись об установке защитника повреждена.", "Guardのインストール記録が壊れています。"));
            return s;
        }

        static void SaveState(State s) =>
            WriteAtomic(StatePath, $"game={s.Game}\r\nlocked={(s.Locked ? 1 : 0)}\r\nwritable={string.Join("|", s.Writable)}\r\nhook={StubPath(s.Game)}\r\n");

        public static void WriteAtomic(string path, string text)
        {
            File.WriteAllText(path + ".tmp", text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(path + ".tmp", path, null);
            else File.Move(path + ".tmp", path);
        }

        static string Opt(string[] args, string key)
        {
            var i = Array.IndexOf(args, key);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        static bool Same(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        // Shared by the SYSTEM monitor and elevated runs; must be openable by both, and logging must never fail startup.
        static readonly Mutex LogLock = SharedMutex("Global\\" + Edition.Current.ProductName + "AdminLog");

        public static Mutex SharedMutex(string name)
        {
            try
            {
                var sec = new MutexSecurity();
                sec.AddAccessRule(new MutexAccessRule(Acl.SystemSid, MutexRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new MutexAccessRule(Acl.Admins, MutexRights.FullControl, AccessControlType.Allow));
                return new Mutex(false, name, out _, sec);
            }
            catch (Exception)
            {
                try { return Mutex.OpenExisting(name); } catch { return null; }
            }
        }

        public static void Log(string line)
        {
            try
            {
                try { LogLock?.WaitOne(2000); } catch (AbandonedMutexException) { }
                if (!Elevated) Directory.CreateDirectory(LocalRoot);
                File.AppendAllText(Path.Combine(Elevated ? Root : LocalRoot, "admin.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Process.GetCurrentProcess().Id}] {line}\r\n", new UTF8Encoding(false));
            }
            catch { }
            finally { try { LogLock.ReleaseMutex(); } catch { } }
        }

        static void Show(string text, uint icon)
        {
            if (!Quiet) MessageBoxW(IntPtr.Zero, text, Title, icon | 0x10000 | 0x40000);
        }
    }

    struct SteamState
    {
        public int Flags;
        public string Build, Result;

        // StateFlags bits: 2 update required, 256 update running, 512 paused, 1024 started. A non-zero UpdateResult
        // means the last attempt failed (e.g. the folder was still locked).
        public bool Pending => (Flags & (2 | 256 | 512 | 1024)) != 0 || (Result != null && Result != "0");

        public static SteamState Read(string manifest)
        {
            var s = new SteamState { Flags = 4 };
            if (!File.Exists(manifest)) return s;
            var t = File.ReadAllText(manifest);
            string V(string key) { var m = Regex.Match(t, "\"" + key + "\"\\s+\"([^\"]*)\""); return m.Success ? m.Groups[1].Value : null; }
            if (int.TryParse(V("StateFlags"), out var f)) s.Flags = f;
            s.Build = V("buildid");
            s.Result = V("UpdateResult");
            return s;
        }
    }
}
