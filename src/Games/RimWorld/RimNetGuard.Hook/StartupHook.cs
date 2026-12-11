using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using System.Text.RegularExpressions;

internal class StartupHook
{
    const string ProductName = "RimNetGuard";
    const string GuardFileName = "RimNetGuard.dll";
    const string StubFileName = "RimNetGuard.Hook.dll";
    const string RuntimeConfigName = "RimWorld.runtimeconfig.json";
    const string WatchArg = "-rimnetguard-watch=";
    const uint MessageBoxYesNoWarningDefaultNoTopMostForeground = 0x4 | 0x30 | 0x100 | 0x10000 | 0x40000;
    const uint MessageBoxOkInformation = 0x40;

    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    public static void Initialize()
    {
        var stubPath = Assembly.GetExecutingAssembly().Location;
        var game = Path.GetDirectoryName(stubPath);
        var common = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), ProductName);
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);
        var advanced = File.Exists(Path.Combine(common, "state.txt"));
        var guard = Path.Combine(advanced ? common : local, "guard", GuardFileName);
        if (File.Exists(guard))
        {
            try
            {
                var assembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(guard));
                var type = assembly.GetType("StartupHook", true);
                var initialize = type.GetMethod("Initialize", BindingFlags.Public | BindingFlags.Static)
                    ?? throw new MissingMethodException("StartupHook.Initialize");
                initialize.Invoke(null, null);
            }
            catch (Exception e) { Incomplete(e); }
            return;
        }

        if (advanced || File.Exists(Path.Combine(local, "normal.txt")))
        {
            Incomplete(new FileNotFoundException("The installed RimNetGuard guard assembly was not found.", guard));
            return;
        }

        if (IsWatchProcess()) Environment.Exit(0);
        try
        {
            if (RemoveStartupHook(game, stubPath))
            {
                Log("removed stale startup hook from " + Path.Combine(game, RuntimeConfigName));
                try { MessageBox(IntPtr.Zero, SelfHealText(), ProductName, MessageBoxOkInformation); }
                catch { }
            }
        }
        catch (Exception e) { Log("could not remove stale startup hook: " + e); }
    }

    static bool RemoveStartupHook(string game, string stubPath)
    {
        var config = Path.Combine(game, RuntimeConfigName);
        var json = File.ReadAllText(config);
        const string property = @"""STARTUP_HOOKS""\s*:\s*""((?:[^""\\]|\\.)*)""";
        var matches = Regex.Matches(json, property);
        var entries = matches.Cast<Match>()
            .SelectMany(m => m.Groups[1].Value.Replace(@"\\", @"\")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .ToArray();
        if (entries.Length == 0) return false;
        var expected = Path.GetFullPath(stubPath);
        if (entries.Any(entry => !SamePath(entry, expected))) return false;

        var text = Regex.Replace(json, @"\s*" + property + @"\s*,?", "");
        text = Regex.Replace(text, @",(\s*})", "$1");
        if (text == json) return false;

        var temp = config + ".tmp";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        if (File.Exists(config)) File.Replace(temp, config, null);
        else File.Move(temp, config, true);
        return true;
    }

    static bool SamePath(string left, string right) =>
        string.Equals(Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    static bool IsWatchProcess() =>
        Environment.GetCommandLineArgs().Any(arg => arg.StartsWith(WatchArg, StringComparison.Ordinal));

    static void Incomplete(Exception error)
    {
        if (IsWatchProcess()) Environment.Exit(0);
        Log("startup hook failed: " + error);
        try
        {
            if (MessageBox(IntPtr.Zero, IncompleteText(), ProductName, MessageBoxYesNoWarningDefaultNoTopMostForeground) != 6)
                Environment.Exit(1);
        }
        catch { Environment.Exit(1); }
    }

    static void Log(string message)
    {
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), ProductName + ".log"),
                DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " " + message + Environment.NewLine);
        }
        catch { }
    }

    static string IncompleteText() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "zh" => "RimNetGuard 的守卫文件不完整（可能被杀毒软件移走了），这一局守卫没法检查 mod。\n\n点“是”：不受保护地继续打开游戏。\n点“否”：退出游戏。之后在 Steam 里取消订阅再重新订阅 RimNetGuard，或者重新运行安装程序。",
        "ru" => "Файлы защитника RimNetGuard неполные (возможно, антивирус удалил их), поэтому в этой игре моды не будут проверены.\n\nНажмите «Да», чтобы продолжить игру без защиты.\nНажмите «Нет», чтобы выйти. Затем отмените подписку на RimNetGuard в Steam и подпишитесь снова или запустите установщик ещё раз.",
        "ja" => "RimNetGuardのGuardファイルが不完全です（ウイルス対策ソフトによって移動された可能性があります）。このゲームではModを確認できません。\n\n「はい」を選ぶと、保護なしでゲームを続行します。\n「いいえ」を選ぶとゲームを終了します。その後、SteamでRimNetGuardの登録を解除して再登録するか、インストーラーをもう一度実行してください。",
        _ => "RimNetGuard's guard files are incomplete (antivirus software may have moved them), so mods cannot be checked in this session.\n\nChoose “Yes” to continue the game without protection.\nChoose “No” to exit. Then unsubscribe and resubscribe to RimNetGuard in Steam, or run the installer again.",
    };

    static string SelfHealText() => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
    {
        "zh" => "找不到 RimNetGuard 的守卫文件（可能被手动删掉了）。已经把它从游戏的启动设置里拿掉，游戏会照常打开，但不再检查 mod。想继续使用，请在“选项 > 模组设置”里重新一键安装。",
        "ru" => "Файлы защитника RimNetGuard не найдены (возможно, они были удалены вручную). Защитник удалён из настроек запуска игры. Игра запустится как обычно, но моды проверяться не будут. Чтобы снова использовать защиту, выберите «Установить» в разделе «Настройки > Настройки модов».",
        "ja" => "RimNetGuardのGuardファイルが見つかりません（手動で削除された可能性があります）。ゲームの起動設定から削除しました。ゲームは通常どおり起動しますが、Modは確認されません。再び使用するには、「オプション > Mod設定」で「今すぐインストール」を選択してください。",
        _ => "RimNetGuard's guard files were not found (they may have been deleted manually). The startup setting has been removed, and the game will open normally without checking mods. To keep using the guard, choose “Install now” under Options > Mod Settings.",
    };
}
