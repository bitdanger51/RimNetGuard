using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Management;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Microsoft.Win32;
using ModGuard;

namespace ModGuard.Admin
{
    // Runs as SYSTEM from a scheduled task, outside the game, where mods cannot stop it.
    // - Kernel file events: a game process opening browser, Steam login, chat or wallet files ends the game.
    // - Every 30 s: settings that would run code before the guard. Problems go to block.txt, which the guard turns into
    //   a lockdown at the next start; the file is removed once they are gone.
    static class Monitor
    {
        static string Root => Program.Root;
        public static string BlockPath => Path.Combine(Root, "block.txt");
        public static string EventsPath => Path.Combine(Root, "monitor-events.txt");
        public static string FileSessionName => Edition.Current.ProductName + "-Files";
        static string CfgPath => Path.Combine(Root, "monitor.cfg");
        static string TrustDir => Path.Combine(Root, Trust.ProtectedDirName);
        static string Game;
        static string LastTrustWarning;
        static volatile bool KillOnHit = true;
        static readonly ConcurrentDictionary<int, bool> IsGame = new ConcurrentDictionary<int, bool>();
        static readonly ConcurrentDictionary<int, bool> Killed = new ConcurrentDictionary<int, bool>();
        static readonly object FileLock = new object();

        public static int Run(string game)
        {
            var playerConfig = Path.Combine(Root, "player-config.txt");
            var configDir = File.Exists(playerConfig) ? File.ReadAllText(playerConfig).Trim() : null;
            if (!string.IsNullOrEmpty(configDir)) Lang.Current = AdminProfile.Current.LanguageFromConfig(configDir);
            using (var single = Program.SharedMutex("Global\\" + Edition.Current.ProductName + "Monitor"))
            {
                if (single == null) return 0;
                try { if (!single.WaitOne(0)) return 0; }
                catch (AbandonedMutexException) { }
                Game = game;
                Program.Log("monitor started");
                new Thread(FileEvents) { IsBackground = true, Name = "file-events" }.Start();
                new Thread(TrustRequests) { IsBackground = true, Name = "trust-requests" }.Start();
                var steamSigs = new Dictionary<string, (DateTime, string)>(StringComparer.OrdinalIgnoreCase);
                while (true)
                {
                    try
                    {
                        KillOnHit = !(File.Exists(CfgPath) && File.ReadAllText(CfgPath).Contains("action=log"));
                        var probs = Checks(steamSigs);
                        var text = string.Join("\r\n", probs);
                        var old = File.Exists(BlockPath) ? File.ReadAllText(BlockPath) : null;
                        if (probs.Count == 0 && old != null) { File.Delete(BlockPath); Program.Log("monitor: problems gone"); }
                        else if (probs.Count > 0 && old != text)
                        {
                            File.WriteAllText(BlockPath, text, new UTF8Encoding(false));
                            foreach (var p in probs) Program.Log("monitor: " + p);
                            var logText = "守卫发现电脑上有设置会让程序抢在守卫之前运行：\n\n" + string.Join("\n", probs.Take(5).Select(p => "• " + p)) +
                                          "\n\n下次打开游戏时只会开启官方内容和你确认过的 mod。建议用杀毒软件扫描一次电脑。";
                            Notify(Lang.T("守卫发现电脑上有设置会让程序抢在守卫之前运行：\n\n" + string.Join("\n", probs.Take(5).Select(p => "• " + VisibleProblem(p))) +
                                           "\n\n下次打开游戏时只会开启官方内容和你确认过的 mod。建议用杀毒软件扫描一次电脑。",
                                "The guard found a setting that could let a program run before it:\n\n" + string.Join("\n", probs.Take(5).Select(p => "• " + VisibleProblem(p))) +
                                           "\n\nNext time you open the game, only official content and mods you approved will load. Scan your computer with antivirus software.",
                                "Защитник обнаружил настройку, позволяющую программе запуститься раньше него:\n\n" + string.Join("\n", probs.Take(5).Select(p => "• " + VisibleProblem(p))) +
                                           "\n\nПри следующем запуске загрузятся только официальные материалы и одобренные вами моды. Проверьте компьютер антивирусом.",
                                "Guardより先にプログラムを実行できる設定が見つかりました：\n\n" + string.Join("\n", probs.Take(5).Select(p => "• " + VisibleProblem(p))) +
                                           "\n\n次回ゲーム起動時は、公式コンテンツと確認済みのModのみ読み込みます。ウイルス対策ソフトでPCを確認してください。"), logText);
                        }
                    }
                    catch (Exception e) { Program.Log("monitor check failed: " + e.Message); }
                    Thread.Sleep(30000);
                }
            }
        }

        static void TrustRequests()
        {
            var playerConfig = Path.Combine(Root, "player-config.txt");
            while (true)
            {
                try
                {
                    if (GameRunning(out var activeConfigDir) && !string.IsNullOrEmpty(activeConfigDir))
                    {
                        var currentConfigDir = File.Exists(playerConfig) ? File.ReadAllText(playerConfig).Trim() : "";
                        if (!currentConfigDir.Equals(activeConfigDir, StringComparison.OrdinalIgnoreCase))
                        {
                            Program.WriteAtomic(playerConfig, activeConfigDir);
                            Lang.Current = AdminProfile.Current.LanguageFromConfig(activeConfigDir);
                        }
                    }
                    var configDir = File.Exists(playerConfig) ? File.ReadAllText(playerConfig).Trim() : null;
                    ProcessTrustRequests(configDir);
                }
                catch (Exception e) { Program.Log("trust requests failed: " + e.Message); }
                Thread.Sleep(2000);
            }
        }

        static void ProcessTrustRequests(string configDir)
        {
            if (string.IsNullOrWhiteSpace(configDir)) return;
            var requestPath = Path.Combine(configDir, Edition.Current.LocalRootName, Trust.RequestFile);
            if (!File.Exists(requestPath)) { LastTrustWarning = null; return; }
            if (GameRunning()) return;
            if (HasReparsePoint(configDir, requestPath, out var reparsePath))
            {
                TrustWarning("refused reparse point: " + reparsePath);
                return;
            }

            var info = new FileInfo(requestPath);
            var lastWrite = info.LastWriteTimeUtc;
            var length = info.Length;
            if (length > 64 * 1024)
            {
                TrustWarning("refused oversized request file");
                return;
            }

            string text;
            using (var stream = new FileStream(requestPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length != length || stream.Length > 64 * 1024)
                {
                    TrustWarning("request file changed while opening");
                    return;
                }
                using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    text = reader.ReadToEnd();
            }

            var requests = Trust.Net(Trust.Parse(text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)));
            var allowPath = Path.Combine(TrustDir, "allow.txt");
            var distrustPath = Path.Combine(TrustDir, "distrust.txt");
            var allowLines = File.Exists(allowPath) ? File.ReadAllLines(allowPath).ToList() : new List<string>();
            var distrustLines = File.Exists(distrustPath) ? File.ReadAllLines(distrustPath).ToList() : new List<string>();
            var adds = Trust.NeedsConfirm(requests, ReadTrustAllow(allowLines), ReadTrustDistrust(distrustLines));
            var confirmed = false;
            if (adds.Count > 0)
            {
                var options = File.Exists(CfgPath)
                    ? File.ReadAllText(CfgPath).Split(new[] { ' ', '\t', '\r', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries)
                    : new string[0];
                if (options.Contains("quiet", StringComparer.OrdinalIgnoreCase))
                {
                    confirmed = options.Contains("trust=yes", StringComparer.OrdinalIgnoreCase);
                    Program.Log("trust requests: quiet confirmation=" + confirmed);
                }
                else
                    confirmed = Ask(Trust.ConfirmText(adds));
            }

            Trust.Apply(allowLines, distrustLines, requests, confirmed);
            Directory.CreateDirectory(TrustDir);
            Program.WriteAtomic(allowPath, LinesText(allowLines));
            Program.WriteAtomic(distrustPath, LinesText(distrustLines));

            if (UnchangedRequest(requestPath, configDir, lastWrite, length))
            {
                File.Delete(requestPath);
                LastTrustWarning = null;
                Program.Log($"trust requests processed: {requests.Count}, confirmed={confirmed}");
            }
            else
                TrustWarning("request file changed while processing; leaving it for the next round");
        }

        static Dictionary<string, HashSet<string>> ReadTrustAllow(IEnumerable<string> lines)
        {
            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                var parts = line.Split('\t');
                if (line.StartsWith("#", StringComparison.Ordinal) || parts[0].Trim().Length == 0) continue;
                result[parts[0].Trim()] = new HashSet<string>(
                    (parts.Length > 1 ? parts[1] : "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(h => h.Trim()),
                    StringComparer.OrdinalIgnoreCase);
            }
            return result;
        }

        static HashSet<string> ReadTrustDistrust(IEnumerable<string> lines) =>
            new HashSet<string>(lines.Select(line => line.Trim()).Where(line => line.Length > 0 && !line.StartsWith("#", StringComparison.Ordinal)),
                StringComparer.OrdinalIgnoreCase);

        static string LinesText(List<string> lines) => lines.Count == 0 ? "" : string.Join("\r\n", lines) + "\r\n";

        static bool HasReparsePoint(string configDir, string requestPath, out string affected)
        {
            var config = Path.GetFullPath(configDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var full = Path.GetFullPath(requestPath);
            var prefix = config + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                affected = full;
                return true;
            }

            var dir = Path.GetDirectoryName(full);
            while (dir != null && (dir.Equals(config, StringComparison.OrdinalIgnoreCase) || dir.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                if ((File.GetAttributes(dir) & FileAttributes.ReparsePoint) != 0)
                {
                    affected = dir;
                    return true;
                }
                if (dir.Equals(config, StringComparison.OrdinalIgnoreCase)) break;
                dir = Path.GetDirectoryName(dir);
            }
            if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            {
                affected = full;
                return true;
            }
            affected = null;
            return false;
        }

        static bool UnchangedRequest(string requestPath, string configDir, DateTime lastWrite, long length)
        {
            try
            {
                return File.Exists(requestPath)
                    && !HasReparsePoint(configDir, requestPath, out _)
                    && new FileInfo(requestPath).Length == length
                    && File.GetLastWriteTimeUtc(requestPath) == lastWrite;
            }
            catch { return false; }
        }

        static void TrustWarning(string message)
        {
            if (LastTrustWarning != message) Program.Log("trust requests: " + message);
            LastTrustWarning = message;
        }

        static bool Ask(string text)
        {
            var title = Edition.Current.Title;
            var result = WTSSendMessageW(IntPtr.Zero, WTSGetActiveConsoleSessionId(), title, title.Length * 2,
                text, text.Length * 2, 0x4 | 0x30 | 0x100 | 0x10000 | 0x40000, 120000, out var response, true);
            return result && response == 6;
        }

        static bool GameRunning() => GameRunning(out _);

        static bool GameRunning(out string activeConfigDir)
        {
            activeConfigDir = null;
            foreach (var process in Process.GetProcesses())
            {
                try
                {
                    if (!GameProcess(process.Id)) continue;
                    if (!TryCommandLine(process.Id, out var commandLine, out var sid)) return true;
                    if (commandLine.IndexOf(Edition.Current.WatchArg, StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    activeConfigDir = ConfigDirFromCommandLine(commandLine, sid);
                    return true;
                }
                catch { }
                finally { process.Dispose(); }
            }
            return false;
        }

        static string ConfigDirFromCommandLine(string commandLine, string sid)
        {
            var savedataArg = Edition.Current.SavedataArg;
            var match = string.IsNullOrEmpty(savedataArg)
                ? Match.Empty
                : Regex.Match(commandLine, Regex.Escape(savedataArg) + "(?:\"([^\"]+)\"|([^\\s]+))", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                var profile = Player.ProfileOf(sid);
                return profile == null ? null : AdminProfile.Current.ConfigDirFor(profile);
            }
            var saveDataDir = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
            if (!Path.IsPathRooted(saveDataDir)) saveDataDir = Path.Combine(Game, saveDataDir);
            return Path.Combine(Path.GetFullPath(saveDataDir), "Config");
        }

        static bool TryCommandLine(int pid, out string commandLine, out string sid)
        {
            commandLine = null;
            sid = null;
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT Handle, CommandLine FROM Win32_Process WHERE ProcessId = " + pid))
                using (var results = searcher.Get())
                    foreach (ManagementObject process in results)
                    {
                        using (process)
                        {
                            commandLine = process["CommandLine"] as string;
                            try
                            {
                                using (var owner = process.InvokeMethod("GetOwnerSid", null, null) as ManagementBaseObject)
                                    sid = owner?["Sid"] as string;
                            }
                            catch { sid = null; }
                            return !string.IsNullOrEmpty(commandLine);
                        }
                    }
            }
            catch { return false; }
            return false;
        }

        static readonly string[] EntryVars =
        {
            "DOTNET_STARTUP_HOOKS", "CORECLR_ENABLE_PROFILING", "CORECLR_PROFILER", "CORECLR_PROFILER_PATH", "CORECLR_PROFILER_PATH_64",
            "COR_ENABLE_PROFILING", "COR_PROFILER", "COR_PROFILER_PATH", "DOTNET_ADDITIONAL_DEPS", "DOTNET_SHARED_STORE",
        };

        static List<string> Checks(Dictionary<string, (DateTime, string)> sigs)
        {
            var probs = new List<string>();
            void Env(RegistryKey k, string where)
            {
                if (k == null) return;
                foreach (var v in EntryVars)
                {
                    var val = k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
                    if (!string.IsNullOrWhiteSpace(val) && val != "0") probs.Add($"{where}的环境变量 {v}={val}");
                }
                var prefix = Edition.Current.EnvPrefix + "_";
                foreach (var v in k.GetValueNames().Where(v => v.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                {
                    var val = k.GetValue(v, null, RegistryValueOptions.DoNotExpandEnvironmentNames)?.ToString() ?? "";
                    probs.Add($"{where}的环境变量 {v}={val}");
                }
            }
            using (var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment")) Env(k, "系统");
            foreach (var sid in Registry.Users.GetSubKeyNames().Where(n => n.StartsWith("S-1-5-21-") && !n.EndsWith("_Classes")))
            {
                using (var k = Registry.Users.OpenSubKey(sid + @"\Environment")) Env(k, "用户");
                using (var k = Registry.Users.OpenSubKey(sid + @"\Volatile Environment")) Env(k, "用户");
                string steam;
                using (var k = Registry.Users.OpenSubKey(sid + @"\Software\Valve\Steam")) steam = k?.GetValue("SteamPath") as string;
                if (steam != null) probs.AddRange(Steam(steam.Replace('/', '\\'), sigs));
            }
            using (var k = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Image File Execution Options\" + Edition.Current.GameExeName))
                if (k?.GetValue("Debugger") is string dbg && dbg.Length > 0) probs.Add("有程序设置了在 " + Edition.Current.GameFolderName + " 启动时先运行：" + dbg);

            var st = Program.ReadState();
            if (st != null && st.Locked)
            {
                var sd = Acl.Get(st.Game);
                if (sd.Owner != Acl.Admins || (sd.ControlFlags & ControlFlags.DiscretionaryAclProtected) == 0 ||
                    sd.DiscretionaryAcl.OfType<CommonAce>().Any(a => a.AceQualifier == AceQualifier.AccessAllowed && a.SecurityIdentifier != Acl.Admins && a.SecurityIdentifier != Acl.SystemSid && (a.AccessMask & 0x40000056) != 0))
                    probs.Add("游戏文件夹的保护被去掉了");
                    var cfg = File.ReadAllText(Path.Combine(st.Game, Edition.Current.RuntimeConfigName));
                    foreach (Match m in Regex.Matches(cfg, @"""STARTUP_HOOKS""\s*:\s*""((?:[^""\\]|\\.)*)"""))
                    foreach (var h in m.Groups[1].Value.Replace(@"\\", @"\").Split(';').Where(h => h.Trim().Length > 0))
                        if (!string.Equals(h.Trim(), Program.HookPath, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(h.Trim(), Program.StubPath(st.Game), StringComparison.OrdinalIgnoreCase))
                            probs.Add("游戏的启动配置里多了别的启动程序：" + h);
            }
            return probs;
        }

        // Steam's own DLLs are loaded into the game, and the Steam folder is writable by the player so Steam can update
        // itself; they must carry Valve's signature. Launch options must not wrap the game in another program.
        static IEnumerable<string> Steam(string steam, Dictionary<string, (DateTime, string)> sigs)
        {
            foreach (var name in new[] { "GameOverlayRenderer64.dll", "steamclient64.dll", "tier0_s64.dll", "vstdlib_s64.dll" })
            {
                var f = Path.Combine(steam, name);
                if (!File.Exists(f)) continue;
                var t = File.GetLastWriteTimeUtc(f);
                if (!sigs.TryGetValue(f, out var c) || c.Item1 != t) sigs[f] = c = (t, Signature(f));
                if (c.Item2 != null) yield return $"Steam 的文件 {name} {c.Item2}";
            }
            var ud = Path.Combine(steam, "userdata");
            if (!Directory.Exists(ud)) yield break;
            foreach (var cfg in Directory.GetDirectories(ud).Select(d => Path.Combine(d, "config", "localconfig.vdf")).Where(File.Exists))
            {
                var opt = LaunchOptions(File.ReadAllText(cfg));
                if (opt != null && Regex.IsMatch(opt, @"%command%|\.(dll|exe|bat|cmd|ps1|vbs)\b|DOTNET_|CORECLR_|COR_PROF", RegexOptions.IgnoreCase))
                    yield return "Steam 里 " + Edition.Current.GameFolderName + " 的启动选项被改成了：" + opt;
            }
        }

        static string LaunchOptions(string vdf)
        {
            foreach (Match m in Regex.Matches(vdf, "\"" + Edition.Current.SteamAppId + "\"\\s*\\{"))
            {
                int depth = 1, i = m.Index + m.Length;
                for (; i < vdf.Length && depth > 0; i++) { if (vdf[i] == '{') depth++; else if (vdf[i] == '}') depth--; }
                var block = vdf.Substring(m.Index, i - m.Index);
                var o = Regex.Match(block, @"""LaunchOptions""\s+""((?:[^""\\]|\\.)*)""", RegexOptions.IgnoreCase);
                if (o.Success) return o.Groups[1].Value.Replace(@"\""", @"""").Replace(@"\\", @"\");
            }
            return null;
        }

        // Null when the file is signed by Valve and the signature checks out.
        static string Signature(string f)
        {
            if (!WinTrust.Verify(f)) return "没有有效的数字签名";
            try
            {
                var subject = new X509Certificate2(X509Certificate.CreateFromSignedFile(f)).GetNameInfo(X509NameType.SimpleName, false);
                return subject != null && subject.IndexOf("Valve", StringComparison.OrdinalIgnoreCase) >= 0 ? null : "的签名不是 Valve 的（" + subject + "）";
            }
            catch (Exception e) { return "的签名读不出来（" + e.Message + "）"; }
        }

        static void FileEvents()
        {
            while (true)
            {
                try
                {
                    using (var s = new TraceEventSession(FileSessionName))
                    {
                        s.StopOnDispose = true;
                        s.EnableKernelProvider(KernelTraceEventParser.Keywords.FileIOInit | KernelTraceEventParser.Keywords.Process);
                        s.Source.Kernel.FileIOCreate += e => OnFile(e.ProcessID, e.FileName);
                        s.Source.Kernel.ProcessStop += e => { IsGame.TryRemove(e.ProcessID, out _); Killed.TryRemove(e.ProcessID, out _); };
                        Program.Log("monitor: file events on");
                        s.Source.Process();
                    }
                }
                catch (Exception e) { Program.Log("monitor: file events failed: " + e.Message); }
                Thread.Sleep(10000);
            }
        }

        static void OnFile(int pid, string file)
        {
            if (string.IsNullOrEmpty(file) || !IsGame.GetOrAdd(pid, GameProcess)) return;
            var what = Sensitive(file.ToLowerInvariant());
            if (what == null) return;
            if (!Killed.TryAdd(pid, true)) return;
            Record($"sensitive\t{pid}\t{what}\t{file}");
            Program.Log($"monitor: game pid={pid} opened {file} ({what}) kill={KillOnHit}");
            if (!KillOnHit) return;
            foreach (var g in IsGame.Where(x => x.Value).Select(x => x.Key).ToList())
                try { Process.GetProcessById(g).Kill(); } catch { }
            var visibleWhat = VisibleSensitive(what);
            Notify(Lang.T($"守卫发现游戏里有 mod 在读取你的{what}，已经结束了游戏。\n\n这是盗号木马常见的做法。下次打开游戏时，守卫会列出最近新加或更新的 mod，请先取消订阅你不确定的那些，并修改相关账号的密码。",
                $"The guard found a mod reading your {visibleWhat} and ended the game.\n\nThis is common behavior for a password-stealing program. Next time you open the game, the guard will list recently added or updated mods. Unsubscribe from any you are unsure about and change the affected account passwords.",
                $"Защитник обнаружил, что мод читает данные: {visibleWhat}, и завершил игру.\n\nТак часто действуют программы для кражи паролей. При следующем запуске защитник покажет недавно добавленные или обновлённые моды. Отпишитесь от незнакомых и смените пароли затронутых учётных записей.",
                $"GuardはModが{visibleWhat}を読み取っていることを確認し、ゲームを終了しました。\n\nこれはパスワードを盗むプログラムによくある動作です。次回起動時に最近追加または更新したModを表示します。心当たりのないModの登録を解除し、該当アカウントのパスワードを変更してください。"),
                $"守卫发现游戏里有 mod 在读取你的{what}，已经结束了游戏。\n\n这是盗号木马常见的做法。下次打开游戏时，守卫会列出最近新加或更新的 mod，请先取消订阅你不确定的那些，并修改相关账号的密码。");
        }

        static bool GameProcess(int pid)
        {
            var path = ImagePath(pid);
            return path != null && Game != null && path.StartsWith(Game + "\\", StringComparison.OrdinalIgnoreCase);
        }

        static readonly (Regex Re, string What)[] Rules =
        {
            (new Regex(@"\\user data\\.*\\(login data|login data for account|web data|cookies|local state)$|\\opera software\\.*\\(login data|cookies|web data)$"), "浏览器保存的密码或登录信息"),
            (new Regex(@"\\mozilla\\firefox\\profiles\\.*\\(logins\.json|key[34]\.db|cookies\.sqlite)$"), "浏览器保存的密码或登录信息"),
            (new Regex(@"\\steam\\(config\\(loginusers|config)\.vdf|ssfn[^\\]*)$|\\appdata\\local\\steam\\local\.vdf$"), "Steam 登录信息"),
            (new Regex(@"\\(discord|discordcanary|discordptb)\\local storage\\leveldb\\"), "Discord 登录信息"),
            (new Regex(@"\\telegram desktop\\tdata\\"), "Telegram 登录信息"),
            (new Regex(@"\\appdata\\roaming\\(exodus|electrum|atomic|ethereum\\keystore|bitcoin\\wallets?|armory|coinomi|guarda|jaxx)\\|\\local extension settings\\(nkbihfbeogaeaoehlefnkodbefgpgknn|bfnaelmomeimhlpmgjnjophhpkkoljpa|ibnejdfjmmkpcnlpebklmnkoeoihofec)\\"), "加密货币钱包"),
            (new Regex(@"\\microsoft\\(credentials|vault)\\"), "Windows 保存的密码"),
            (new Regex(@"\\filezilla\\(sitemanager|recentservers)\.xml$|\\\.ssh\\id_[^\\]*$"), "服务器登录信息"),
        };

        static string Sensitive(string f)
        {
            foreach (var r in Rules) if (r.Re.IsMatch(f)) return r.What;
            return null;
        }

        static string VisibleSensitive(string what) => what switch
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

        static string VisibleProblem(string problem)
        {
            if (problem.StartsWith("系统的环境变量 ", StringComparison.Ordinal))
                return Lang.T(problem, problem.Replace("系统的环境变量 ", "System environment setting "), problem.Replace("系统的环境变量 ", "Переменная среды системы "), problem.Replace("系统的环境变量 ", "システム環境設定 "));
            if (problem.StartsWith("用户的环境变量 ", StringComparison.Ordinal))
                return Lang.T(problem, problem.Replace("用户的环境变量 ", "User environment setting "), problem.Replace("用户的环境变量 ", "Переменная среды пользователя "), problem.Replace("用户的环境变量 ", "ユーザー環境設定 "));
            var debuggerPrefix = "有程序设置了在 " + Edition.Current.GameFolderName + " 启动时先运行：";
            if (problem.StartsWith(debuggerPrefix, StringComparison.Ordinal))
            {
                var value = problem.Substring(debuggerPrefix.Length);
                return Program.Text(AdminMessage.DebuggerAdded, problem, value);
            }
            if (problem == "游戏文件夹的保护被去掉了")
                return Lang.T(problem, "The game folder is no longer protected", "Защита папки игры отключена", "ゲームフォルダーの保護が解除されています");
            if (problem.StartsWith("游戏的启动配置里多了别的启动程序：", StringComparison.Ordinal))
            {
                var value = problem.Substring("游戏的启动配置里多了别的启动程序：".Length);
                return Lang.T(problem, "Another program was added to the game's startup settings: " + value, "В настройки запуска игры добавлена другая программа: " + value, "ゲームの起動設定に別のプログラムが追加されています：" + value);
            }
            if (problem.StartsWith("Steam 的文件 ", StringComparison.Ordinal))
            {
                var value = problem.Substring("Steam 的文件 ".Length);
                value = value.Replace("没有有效的数字签名", Lang.T("没有有效的数字签名", "has no valid signature", "нет действительной подписи", "有効な署名がありません"))
                    .Replace("的签名不是 Valve 的（", Lang.T("的签名不是 Valve 的（", " has a signature from someone other than Valve (", " подписан не Valve (", "の署名はValveのものではありません（"))
                    .Replace("的签名读不出来（", Lang.T("的签名读不出来（", " has a signature that cannot be read (", " не удалось прочитать подпись (", "の署名を読み取れません（"));
                return Lang.T(problem, "Steam file " + value, "Файл Steam " + value, "Steamのファイル " + value);
            }
            var launchPrefix = "Steam 里 " + Edition.Current.GameFolderName + " 的启动选项被改成了：";
            if (problem.StartsWith(launchPrefix, StringComparison.Ordinal))
            {
                var value = problem.Substring(launchPrefix.Length);
                return Program.Text(AdminMessage.SteamLaunchOptions, problem, value);
            }
            return problem;
        }

        public static void Record(string line)
        {
            lock (FileLock) File.AppendAllText(EventsPath, DateTime.UtcNow.Ticks + "\t" + line.Replace("\r", " ").Replace("\n", " ") + "\r\n", new UTF8Encoding(false));
        }

        // A window on the player's desktop; SYSTEM has no desktop of its own.
        static void Notify(string text, string logText)
        {
            if (File.Exists(CfgPath) && File.ReadAllText(CfgPath).Contains("quiet")) { Program.Log("notify (quiet): " + logText.Replace("\n", " | ")); return; }
            var session = WTSGetActiveConsoleSessionId();
            var title = Edition.Current.Title;
            WTSSendMessageW(IntPtr.Zero, session, title, title.Length * 2, text, text.Length * 2, 0x30 | 0x10000 | 0x40000, 0, out _, false);
        }

        static string ImagePath(int pid)
        {
            var h = OpenProcess(0x1000, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int n = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : null;
            }
            finally { CloseHandle(h); }
        }

        [DllImport("kernel32", SetLastError = true)] static extern IntPtr OpenProcess(int access, bool inherit, int pid);
        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32")] static extern int WTSGetActiveConsoleSessionId();
        [DllImport("wtsapi32", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool WTSSendMessageW(IntPtr server, int session, string title, int titleLen, string msg, int msgLen, int style, int timeout, out int response, bool wait);
    }

    static class WinTrust
    {
        static readonly Guid Action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfo { public int Size; public string Path; public IntPtr Handle; public IntPtr Subject; }

        [StructLayout(LayoutKind.Sequential)]
        struct Data
        {
            public int Size; public IntPtr Policy, Sip; public int UI, Revocation, Choice; public IntPtr File; public int StateAction;
            public IntPtr State; public IntPtr Url; public int ProvFlags, Context; public IntPtr Signature;
        }

        [DllImport("wintrust", CharSet = CharSet.Unicode)]
        static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref Data data);

        public static bool Verify(string path)
        {
            var fi = new FileInfo { Size = Marshal.SizeOf(typeof(FileInfo)), Path = path };
            var pFile = Marshal.AllocHGlobal(fi.Size);
            try
            {
                Marshal.StructureToPtr(fi, pFile, false);
                // no UI, no revocation check (works offline), whole chain, cache-only URL retrieval
                var d = new Data { Size = Marshal.SizeOf(typeof(Data)), UI = 2, Revocation = 0, Choice = 1, File = pFile, StateAction = 0, ProvFlags = 0x1000 };
                return WinVerifyTrust(new IntPtr(-1), Action, ref d) == 0;
            }
            finally { Marshal.FreeHGlobal(pFile); }
        }
    }
}
