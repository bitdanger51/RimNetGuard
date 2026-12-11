using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using ModGuard;
using RimNetGuard;

internal class StartupHook
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "MessageBoxW")]
    static extern int MessageBox(IntPtr hWnd, string text, string caption, uint type);

    public static void Initialize()
    {
        var dir = Path.GetDirectoryName(typeof(StartupHook).Assembly.Location);
        try
        {
            InstallResolver(dir);
            InitializeCore();
        }
        catch (Exception e) { CoreMissing(e); }
    }

    static void CoreMissing(Exception e)
    {
        if (Environment.GetCommandLineArgs().Any(a => a.StartsWith("-rimnetguard-watch=", StringComparison.Ordinal)))
            Environment.Exit(0);
        try
        {
            File.AppendAllText(Path.Combine(Path.GetTempPath(), "RimNetGuard.log"),
                DateTime.Now.ToString("s", CultureInfo.InvariantCulture) + " startup hook failed: " + e + Environment.NewLine);
        }
        catch { }

        var text = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName switch
        {
            "zh" => "RimNetGuard 的守卫文件不完整（可能被杀毒软件移走了），这一局守卫没法检查 mod。\n\n点“是”：不受保护地继续打开游戏。\n点“否”：退出游戏。之后在 Steam 里取消订阅再重新订阅 RimNetGuard，或者重新运行安装程序。",
            "ru" => "Файлы защитника RimNetGuard неполные (возможно, антивирус удалил их), поэтому в этой игре моды не будут проверены.\n\nНажмите «Да», чтобы продолжить игру без защиты.\nНажмите «Нет», чтобы выйти. Затем отмените подписку на RimNetGuard в Steam и подпишитесь снова или запустите установщик ещё раз.",
            "ja" => "RimNetGuardのGuardファイルが不完全です（ウイルス対策ソフトによって移動された可能性があります）。このゲームではModを確認できません。\n\n「はい」を選ぶと、保護なしでゲームを続行します。\n「いいえ」を選ぶとゲームを終了します。その後、SteamでRimNetGuardの登録を解除して再登録するか、インストーラーをもう一度実行してください。",
            _ => "RimNetGuard's guard files are incomplete (antivirus software may have moved them), so mods cannot be checked in this session.\n\nChoose “Yes” to continue the game without protection.\nChoose “No” to exit. Then unsubscribe and resubscribe to RimNetGuard in Steam, or run the installer again.",
        };
        try
        {
            if (MessageBox(IntPtr.Zero, text, "RimNetGuard", 0x4 | 0x30 | 0x100 | 0x10000 | 0x40000) != 6)
                Environment.Exit(1);
        }
        catch { Environment.Exit(1); }
    }

    static void InstallResolver(string dir)
    {
        AssemblyLoadContext.Default.Resolving += (_, name) =>
        {
            var file = Path.Combine(dir, name.Name + ".dll");
            return File.Exists(file) ? AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file)) : null;
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void InitializeCore()
    {
        Edition.Current = RimWorldEdition.Create();
        Host.Game = new RimWorldGame();
        var watch = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith(Runtime.WatchArg, StringComparison.Ordinal));
        if (watch != null)
        {
            try { Watcher.Run(int.Parse(watch.Substring(Runtime.WatchArg.Length))); }
            catch (Exception e) { try { Log.Write("WATCHER FAILED " + e); } catch { } }
            Environment.Exit(0);
        }
        try
        {
            GuardRunner.RunAtStartup();
        }
        catch (Exception e)
        {
            try { Log.Write("FATAL " + e); } catch { }
        }
    }
}
