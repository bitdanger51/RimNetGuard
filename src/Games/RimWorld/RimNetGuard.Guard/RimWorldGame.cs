using System.Diagnostics;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Xml;
using ModGuard;

namespace RimNetGuard;

public sealed class RimWorldGame : IGame
{
    Assembly HarmonyAsm;
    int Patched;

    public GamePaths Detect(string gameDir = null, string saveDataDir = null)
    {
        gameDir ??= AppContext.BaseDirectory.TrimEnd('\\', '/');
        var p = new GamePaths { GameDir = Path.GetFullPath(gameDir) };
        p.LocalModsDir = Path.Combine(p.GameDir, "Mods");
        var steamapps = Directory.GetParent(Directory.GetParent(p.GameDir).FullName).FullName;
        p.WorkshopDir = Path.Combine(steamapps, "workshop", "content", Edition.Current.SteamAppId.ToString());
        saveDataDir ??= SaveDataFromCommandLine();
        p.SaveDataDir = saveDataDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios");
        p.ConfigDir = Path.Combine(p.SaveDataDir, "Config");
        p.GuardDir = Path.Combine(p.ConfigDir, Edition.Current.LocalRootName);
        return p;
    }

    static string SaveDataFromCommandLine()
    {
        foreach (var a in Environment.GetCommandLineArgs())
        {
            var key = Edition.Current.SavedataArg;
            if (a.StartsWith(key, StringComparison.OrdinalIgnoreCase))
            {
                var v = a.Substring(key.Length).Trim('"');
                return Path.IsPathRooted(v) ? v : Path.GetFullPath(v);
            }
        }
        return null;
    }

    public string ActiveListPath(GamePaths p) => Path.Combine(p.ConfigDir, "ModsConfig.xml");

    public List<string> ReadActive(GamePaths p) => ModResolver.ReadActive(ActiveListPath(p));

    public List<(string Raw, int Index, string Previous)> ReadActiveEntries(GamePaths p)
    {
        var doc = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        doc.Load(ActiveListPath(p));
        var lis = doc.SelectNodes("/ModsConfigData/activeMods/li").Cast<XmlNode>().ToList();
        return lis.Select((n, i) => (n.InnerText.Trim().ToLowerInvariant(), i, i > 0 ? lis[i - 1].InnerText.Trim() : "")).ToList();
    }

    public string Normalize(string activeId) => ModResolver.Normalize(activeId);

    public void RemoveActive(GamePaths p, ICollection<string> rawIds)
    {
        var path = ActiveListPath(p);
        var doc = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        doc.Load(path);
        var remove = new HashSet<string>(rawIds, StringComparer.OrdinalIgnoreCase);
        foreach (var n in doc.SelectNodes("/ModsConfigData/activeMods/li").Cast<XmlNode>().ToList())
            if (remove.Contains(n.InnerText.Trim().ToLowerInvariant())) RemoveWithWhitespace(n);
        SaveActiveList(path, doc);
    }

    static void RemoveWithWhitespace(XmlNode n)
    {
        var parent = n.ParentNode;
        if (n.PreviousSibling is XmlWhitespace ws) parent.RemoveChild(ws);
        parent.RemoveChild(n);
    }

    public void InsertActive(GamePaths p, IList<(string Raw, int Index)> items)
    {
        var path = ActiveListPath(p);
        var doc = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        doc.Load(path);
        var parent = doc.SelectSingleNode("/ModsConfigData/activeMods");
        foreach (var item in items)
        {
            var lis = parent.SelectNodes("li").Cast<XmlNode>().ToList();
            var anchor = lis[Math.Clamp(item.Index, 1, lis.Count) - 1];
            var li = doc.CreateElement("li");
            li.InnerText = item.Raw;
            parent.InsertAfter(li, anchor);
            parent.InsertAfter(doc.CreateWhitespace(anchor.PreviousSibling is XmlWhitespace ws ? ws.Value : "\n    "), anchor);
        }
        SaveActiveList(path, doc);
    }

    static void SaveActiveList(string path, XmlDocument doc)
    {
        var tmp = path + ".rimnetguard.tmp";
        using (var w = XmlWriter.Create(tmp, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
            doc.Save(w);
        File.Move(tmp, path, true);
    }

    public HashSet<string> OfficialIds(GamePaths p) => ModResolver.OfficialIds(p);
    public Dictionary<string, ModInfo> Index(GamePaths p) => ModResolver.Index(p);
    public List<string> LoadFolders(string modRoot) => ModResolver.LoadFolders(modRoot);
    public List<string> InactiveFolders(string modRoot) => ModResolver.InactiveFolders(modRoot);

    public bool GameReads(ModInfo mod, string path)
    {
        var root = mod.Dirs.FirstOrDefault(d => path.StartsWith(d + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (root == null) return true;
        var parts = Path.GetRelativePath(root, path).Split(Path.DirectorySeparatorChar);
        return parts.Take(parts.Length - 1).Any(RimWorldGameReadFolders.Contains);
    }

    static readonly HashSet<string> RimWorldGameReadFolders = new(StringComparer.OrdinalIgnoreCase) { "Defs", "Patches", "Languages", "About" };

    public HashSet<string> GameAssemblyNames(GamePaths p)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in Directory.EnumerateFiles(p.GameDir, "*.dll"))
        {
            try
            {
                using var pe = new PEReader(File.OpenRead(f));
                if (!pe.HasMetadata) continue;
                var md = PEReaderExtensions.GetMetadataReader(pe);
                if (md.IsAssembly) set.Add(md.GetString(md.GetAssemblyDefinition().Name));
            }
            catch { }
        }
        set.RemoveWhere(n => n.StartsWith("System", StringComparison.Ordinal) || n.StartsWith("Microsoft.", StringComparison.Ordinal) || n is "mscorlib" or "netstandard");
        return set;
    }

    public IEnumerable<Finding> IdentityFindings(ModInfo mod, ISet<string> officialIds)
    {
        if (mod.PackageId.Contains("ludeon", StringComparison.OrdinalIgnoreCase))
            yield return new Finding { Rule = "impersonate", Detail = "packageId 冒用官方内容的名字：" + mod.PackageId };
    }

    public string IdentityPath(ModInfo mod) => Path.Combine(mod.Dirs[0], "About", "About.xml");

    public Finding SpecialAssemblyFinding(ModInfo mod, FileScan scan)
    {
        if (scan.AssemblyName == "0Harmony" && mod.PackageId == "brrainz.harmony")
            return new Finding { Rule = "harmony", Detail = "Harmony 本体（正式版按官方哈希核对后默认放行）" };
        return null;
    }

    public bool IsGeneratedAssembly(string callerName, string loadedName) =>
        callerName == "0Harmony" && (loadedName == "HarmonySharedState" || loadedName.StartsWith("MonoMod.", StringComparison.Ordinal));

    public bool IsOfficial(string id) => id.StartsWith("ludeon.", StringComparison.Ordinal);

    public bool IsOfficialContentPath(GamePaths p, string path) =>
        path.StartsWith(Path.Combine(p.GameDir, "Data") + "\\", StringComparison.OrdinalIgnoreCase);

    public string DisplayProblem(string problem)
    {
        if (problem == "游戏文件夹里的守卫启动文件被换过")
            return Lang.T(problem, "The startup stub in the game folder was replaced.",
                "Стартовый модуль защитника в папке игры был заменён.",
                "ゲームフォルダー内のGuard起動ファイルが置き換えられています。");
        if (problem.StartsWith("有程序设置了守卫的测试开关（", StringComparison.Ordinal))
        {
            var value = problem.Substring("有程序设置了守卫的测试开关（".Length).TrimEnd('）');
            return Lang.T(problem, "A program set a guard test switch (" + value + ")",
                "Программа задала тестовый параметр защитника (" + value + ")",
                "プログラムがGuardのテスト用スイッチを設定しました（" + value + "）");
        }
        if (problem.StartsWith("有程序设置了抢在游戏前运行的入口（", StringComparison.Ordinal))
        {
            var value = problem.Substring("有程序设置了抢在游戏前运行的入口（".Length).TrimEnd('）');
            return Lang.T(problem, "A program is set to run before the game (" + value + ")", "Перед игрой настроен запуск программы (" + value + ")", "ゲームの前にプログラムを実行する設定があります（" + value + "）");
        }
        if (problem.StartsWith("游戏的启动配置里多了别的启动程序：", StringComparison.Ordinal))
        {
            var value = problem.Substring("游戏的启动配置里多了别的启动程序：".Length);
            return Lang.T(problem, "Another program was added to the game's startup settings: " + value, "В настройки запуска игры добавлена другая программа: " + value, "ゲームの起動設定に別のプログラムが追加されています：" + value);
        }
        if (problem.StartsWith("守卫不是从受保护的位置启动的：", StringComparison.Ordinal))
        {
            var value = problem.Substring("守卫不是从受保护的位置启动的：".Length);
            return Lang.T(problem, "The guard was not started from its protected location: " + value, "Защитник запущен не из защищённой папки: " + value, "Guardが保護された場所から起動されていません：" + value);
        }
        if (problem == "游戏是以管理员身份运行的，这样 mod 能改动电脑上的任何东西。请去掉启动器（比如 RimSort）的“以管理员身份运行”")
            return Lang.T(problem, "The game is running as an administrator, so mods could change anything on your computer. Turn off “Run as administrator” for the launcher (such as RimSort).",
                "Игра запущена от имени администратора, поэтому моды могут менять что угодно на компьютере. Отключите запуск от имени администратора для программы запуска (например, RimSort).",
                "ゲームが管理者として実行されているため、ModがPC上のあらゆるものを変更できる状態です。ランチャー（RimSortなど）の「管理者として実行」をオフにしてください。");
        if (problem.StartsWith("游戏文件夹或守卫的文件可以被普通程序改动：", StringComparison.Ordinal))
        {
            var value = problem.Substring("游戏文件夹或守卫的文件可以被普通程序改动：".Length)
                .Replace("所有者是 ", Lang.T("所有者是 ", "owned by ", "владелец: ", "所有者："))
                .Replace(" 能写入", Lang.T(" 能写入", " can write to", " может изменять", " は書き込めます"));
            return Lang.T(problem, "The game folder or guard files can be changed by ordinary programs: " + value,
                "Обычные программы могут менять папку игры или файлы защитника: " + value,
                "通常のプログラムがゲームフォルダーまたはGuardのファイルを変更できます：" + value);
        }
        if (problem == "找不到游戏文件夹的锁定记录")
            return Lang.T(problem, "The game folder's lock record was not found", "Не найдена запись о блокировке папки игры", "ゲームフォルダーのロック記録が見つかりません");
        if (problem.StartsWith("游戏文件夹里多了程序文件 ", StringComparison.Ordinal))
        {
            var value = problem.Substring("游戏文件夹里多了程序文件 ".Length);
            return Lang.T(problem, "An unexpected program file is in the game folder: " + value, "В папке игры появился неизвестный файл программы: " + value, "ゲームフォルダーに予期しないプログラムファイルがあります：" + value);
        }
        if (problem.StartsWith("游戏文件夹里的 ", StringComparison.Ordinal) && problem.EndsWith(" 被换过", StringComparison.Ordinal))
        {
            var value = problem.Substring("游戏文件夹里的 ".Length, problem.Length - "游戏文件夹里的 ".Length - " 被换过".Length);
            return Lang.T(problem, "A file in the game folder was changed: " + value, "Изменён файл в папке игры: " + value, "ゲームフォルダー内のファイルが変更されています：" + value);
        }
        if (problem.StartsWith("系统的环境变量 ", StringComparison.Ordinal))
            return Lang.T(problem, problem.Replace("系统的环境变量 ", "System environment setting "), problem.Replace("系统的环境变量 ", "Переменная среды системы "), problem.Replace("系统的环境变量 ", "システム環境設定 "));
        if (problem.StartsWith("用户的环境变量 ", StringComparison.Ordinal))
            return Lang.T(problem, problem.Replace("用户的环境变量 ", "User environment setting "), problem.Replace("用户的环境变量 ", "Переменная среды пользователя "), problem.Replace("用户的环境变量 ", "ユーザー環境設定 "));
        if (problem.StartsWith("有程序设置了在 RimWorld 启动时先运行：", StringComparison.Ordinal))
        {
            var value = problem.Substring("有程序设置了在 RimWorld 启动时先运行：".Length);
            return Lang.T(problem, "A program is set to run before RimWorld starts: " + value, "Перед запуском RimWorld настроен запуск программы: " + value, "RimWorld起動前に実行するプログラムが設定されています：" + value);
        }
        if (problem == "游戏文件夹的保护被去掉了")
            return Lang.T(problem, "The game folder is no longer protected", "Защита папки игры отключена", "ゲームフォルダーの保護が解除されています");
        if (problem.StartsWith("Steam 的文件 ", StringComparison.Ordinal))
        {
            var value = problem.Substring("Steam 的文件 ".Length)
                .Replace("没有有效的数字签名", Lang.T("没有有效的数字签名", "has no valid signature", "нет действительной подписи", "有効な署名がありません"))
                .Replace("的签名不是 Valve 的（", Lang.T("的签名不是 Valve 的（", " has a signature from someone other than Valve (", " подписан не Valve (", "の署名はValveのものではありません（"))
                .Replace("的签名读不出来（", Lang.T("的签名读不出来（", " has a signature that cannot be read (", " не удалось прочитать подпись (", "の署名を読み取れません（"));
            return Lang.T(problem, "Steam file " + value, "Файл Steam " + value, "Steamのファイル " + value);
        }
        if (problem.StartsWith("Steam 里 RimWorld 的启动选项被改成了：", StringComparison.Ordinal))
        {
            var value = problem.Substring("Steam 里 RimWorld 的启动选项被改成了：".Length);
            return Lang.T(problem, "RimWorld's Steam launch options were changed to: " + value, "Изменены параметры запуска RimWorld в Steam: " + value, "SteamでRimWorldの起動オプションが変更されています：" + value);
        }
        return problem;
    }

    public string AfterGameReset(GamePaths p) => Recovery.RestoreAfterGameReset(p);
    public void SaveExpected(GamePaths p) => Recovery.SaveExpected(p);
    public int Language(GamePaths p) => RimWorldLang.FromConfig(p.ConfigDir);

    public void OnAssemblyLoaded(Assembly loaded)
    {
        if (Patched != 0) return;
        if (HarmonyAsm == null)
        {
            if (loaded.GetName().Name == "0Harmony" && !string.IsNullOrEmpty(loaded.Location))
            {
                HarmonyAsm = loaded;
                Runtime.SetPatchLibrary(loaded);
            }
            return;
        }
        if (Interlocked.Exchange(ref Patched, 1) != 0) return;
        try
        {
            var original = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UnityEngine.Application"))
                .FirstOrDefault(t => t != null)?.GetMethod("OpenURL", BindingFlags.Public | BindingFlags.Static, new[] { typeof(string) })
                ?? throw new InvalidOperationException("Application.OpenURL not found");
            Runtime.Patch(original, typeof(UrlBroker).GetMethod(nameof(UrlBroker.Prefix)));
            Log.Write("links and folders now open through the watcher");
        }
        catch (Exception x) { Log.Write("open-url patch failed: " + x); }
        if (Runtime.HasTrustedMods)
            try
            {
                Runtime.Patch(typeof(Process).GetMethod(nameof(Process.Start), BindingFlags.Public | BindingFlags.Instance, Type.EmptyTypes),
                    typeof(ProcessBroker).GetMethod(nameof(ProcessBroker.Prefix)));
                Log.Write("programs of trusted mods now start through the watcher");
            }
            catch (Exception x) { Log.Write("program patch failed: " + x); }
        LoadGamePage();
    }

    public string GamePagePath => Path.Combine(Path.GetDirectoryName(typeof(RimWorldGame).Assembly.Location), "RimNetGuard.Ui.dll");

    public bool HasGamePage(RunReport rr) =>
        File.Exists(GamePagePath) &&
        rr.Active.Any(a => ModResolver.Normalize(a).Equals("brrainz.harmony", StringComparison.OrdinalIgnoreCase)) &&
        !rr.Disabled.Contains("brrainz.harmony", StringComparer.OrdinalIgnoreCase);

    void LoadGamePage()
    {
        if (!File.Exists(GamePagePath)) return;
        try
        {
            Assembly.LoadFrom(GamePagePath).GetType("RimNetGuard.Ui.Entry", true).GetMethod("Install").Invoke(null, null);
            Log.Write("page added under Options > Mod settings");
        }
        catch (Exception x) { Log.Write("mod settings page failed: " + x); }
    }
}
