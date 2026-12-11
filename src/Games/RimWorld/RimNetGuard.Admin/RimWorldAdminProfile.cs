using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using ModGuard;
using ModGuard.Admin;
using RimNetGuard;

namespace RimNetGuard.Admin;

internal static class RimWorldAdminProfile
{
    public static AdminProfile Create() => new AdminProfile
    {
        FindGame = FindGame,
        Text = Text,
        ConfigDirFor = RimWorldLang.ConfigDirFor,
        ActiveListPath = dir => Path.Combine(dir, "ModsConfig.xml"),
        LanguageFromConfig = RimWorldLang.FromConfig,
        SetHook = SetHook,
    };

    static string FindGame()
    {
        string steam;
        using (var key = Player.OpenUserKeyReadOnly(@"Software\Valve\Steam"))
            steam = key?.GetValue("SteamPath") as string;
        var libs = new List<string>();
        if (steam != null)
        {
            libs.Add(steam);
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), @"""path""\s+""([^""]+)"""))
                    libs.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
        }
        foreach (var library in libs)
        {
            var game = Path.Combine(library.Replace('/', '\\'), "steamapps", "common", Edition.Current.GameFolderName);
            if (File.Exists(Path.Combine(game, Edition.Current.GameExeName))) return game;
        }
        throw new InvalidOperationException(ModGuard.Lang.T("找不到 RimWorld 的安装位置", "RimWorld's install location was not found.",
            "Не удалось найти папку установки RimWorld.", "RimWorldのインストール先が見つかりません。"));
    }

    static string Text(AdminMessage message, string[] args)
    {
        string text;
        switch (message)
        {
            case AdminMessage.GameRunning:
                text = ModGuard.Lang.T("RimWorld 还开着。请先关掉游戏，再试一次。", "RimWorld is still running. Close the game and try again.",
                    "RimWorld ещё запущена. Закройте игру и повторите попытку.", "RimWorldはまだ起動中です。ゲームを終了してからもう一度お試しください。");
                break;
            case AdminMessage.GameNotFound:
                text = ModGuard.Lang.T("找不到 RimWorld：" + args[0], "RimWorld was not found: " + args[0], "RimWorld не найдена: " + args[0], "RimWorldが見つかりません：" + args[0]);
                break;
            case AdminMessage.AdvancedInstalled:
                text = ModGuard.Lang.T("进阶保护已经开启。以后每次打开游戏，守卫都会先检查 mod。游戏文件夹也保护起来了，mod 改不了里面的文件。\n\n" +
                         "Steam 要更新 RimWorld 时，守卫会提醒你允许一次。如果游戏没开时 Steam 更新失败，双击桌面上的“允许 RimWorld 更新”。\n\n" +
                         "以后想查看或卸载，在开始菜单里找“RimNetGuard 模组安全检查”，也可以在 Windows 的“设置 > 应用”里卸载。",
                    "Advanced protection is on. The guard will check mods before each game launch, and mods cannot change files in the game folder.\n\n" +
                    "When Steam needs to update RimWorld, the guard will ask you to allow it once. If Steam cannot update while the game is closed, double-click “Allow RimWorld Update” on your desktop.\n\n" +
                    "To check the guard or uninstall it later, open “RimNetGuard Mod Safety Check” from the Start menu, or uninstall it in Windows “Settings > Apps”.",
                    "Расширенная защита включена. Перед каждым запуском игры защитник будет проверять моды. Моды не смогут менять файлы в папке игры.\n\n" +
                    "Когда Steam потребуется обновить RimWorld, защитник попросит разрешить это. Если Steam не может обновить игру при закрытой игре, дважды щёлкните «Разрешить обновление RimWorld» на рабочем столе.\n\n" +
                    "Чтобы проверить защиту или удалить программу, откройте «RimNetGuard — проверка безопасности модов» в меню «Пуск» или удалите её в «Параметры > Приложения» Windows.",
                    "進階保護が有効になりました。ゲーム起動前にGuardがModを確認し、Modはゲームフォルダー内のファイルを変更できません。\n\n" +
                    "SteamがRimWorldを更新するとき、Guardが一度だけ許可を求めます。ゲームを終了してもSteamが更新できない場合は、デスクトップの「RimWorldの更新を許可」をダブルクリックしてください。\n\n" +
                    "Guardの確認やアンインストールは、スタートメニューの「RimNetGuard Mod安全チェック」から行えます。Windowsの「設定 > アプリ」からアンインストールすることもできます。");
                break;
            case AdminMessage.UpdateCompleted:
                text = ModGuard.Lang.T("已经允许 Steam 更新 RimWorld。\n\n关掉游戏后 Steam 就能开始更新。更新完成后，守卫会自动重新保护游戏文件夹，你不用再做什么。",
                    "Steam can now update RimWorld after you close the game. The guard will protect the game folder again when the update is done; you do not need to do anything else.",
                    "Теперь Steam сможет обновить RimWorld после закрытия игры. По завершении защитник снова заблокирует папку игры. Больше ничего делать не нужно.",
                    "ゲームを終了するとSteamがRimWorldを更新できます。更新完了後、Guardが自動でゲームフォルダーを再び保護します。ほかに操作は必要ありません。");
                break;
            case AdminMessage.NormalInstalled:
                text = ModGuard.Lang.T("装好了。以后每次打开游戏，守卫都会先检查 mod，自动关掉会联网、会运行别的程序这类明显危险的 mod。\n\n" +
                         "检查结果在游戏里的“选项 > 模组设置 > RimNetGuard 模组安全检查”。\n\n" +
                         "以后想开启进阶保护或卸载，在开始菜单里找“RimNetGuard 模组安全检查”，也可以在 Windows 的“设置 > 应用”里卸载。",
                    "The guard is installed. It will check mods before each game launch and turn off clearly risky ones, such as mods that connect to the internet or run other programs.\n\n" +
                    "See the results in the game under “Options > Mod Settings > RimNetGuard Mod Safety Check”.\n\n" +
                    "To turn on advanced protection or uninstall later, open “RimNetGuard Mod Safety Check” from the Start menu, or uninstall it in Windows “Settings > Apps”.",
                    "Защитник установлен. Перед каждым запуском игры он будет проверять моды и отключать явно опасные, например подключающиеся к интернету или запускающие другие программы.\n\n" +
                    "Результаты доступны в игре: «Настройки > Настройки модов > RimNetGuard — проверка безопасности модов».\n\n" +
                    "Чтобы включить расширенную защиту или удалить программу, откройте «RimNetGuard — проверка безопасности модов» в меню «Пуск» или удалите её в «Параметры > Приложения» Windows.",
                    "Guardをインストールしました。ゲーム起動前にModを確認し、インターネットに接続したり別のプログラムを実行したりする明らかに危険なModをオフにします。\n\n" +
                    "結果はゲーム内の「オプション > Mod設定 > RimNetGuard Mod安全チェック」で確認できます。\n\n" +
                    "進階保護を有効にするかアンインストールするには、スタートメニューの「RimNetGuard Mod安全チェック」を開いてください。Windowsの「設定 > アプリ」からアンインストールすることもできます。");
                break;
            case AdminMessage.AdvancedInstalledStatus:
                bool locked = args[1] == "1";
                text = ModGuard.Lang.T("进阶保护已经开启，正在保护：\n" + args[0] + "\n\n" +
                         (locked ? "游戏文件夹已经锁定，mod 改不了里面的文件。" : "现在允许 Steam 更新游戏，更新完成后会自动重新锁定。") +
                         "\n\nSteam 要更新 RimWorld 时，守卫会在打开游戏时提醒你。如果没有提醒，Steam 却更新失败，点“允许 Steam 更新”。" +
                         "\n\n觉得麻烦，可以改回普通模式：不再锁定游戏文件夹，Steam 更新时也不用再点确认。",
                    "Advanced protection is on for:\n" + args[0] + "\n\n" +
                    (locked ? "The game folder is locked, so mods cannot change its files." : "Steam can update the game now. The folder will be locked again when the update is done.") +
                    "\n\nWhen Steam needs to update RimWorld, the guard will remind you when you open the game. If there is no reminder but the update fails, click “Allow Steam update”.\n\n" +
                    "If this is inconvenient, switch back to normal mode. The game folder will no longer be locked, and Steam updates will not need your approval.",
                    "Расширенная защита включена для:\n" + args[0] + "\n\n" +
                    (locked ? "Папка игры заблокирована, поэтому моды не могут менять её файлы." : "Steam может обновить игру. После обновления папка снова будет заблокирована.") +
                    "\n\nКогда Steam потребуется обновить RimWorld, защитник напомнит об этом при запуске игры. Если напоминания нет, но обновление не удаётся, нажмите «Разрешить обновление Steam».\n\n" +
                    "Если это неудобно, вернитесь к обычному режиму. Папка игры больше не будет заблокирована, и подтверждать обновления Steam не придётся.",
                    "進階保護が有効です。保護中のゲーム：\n" + args[0] + "\n\n" +
                    (locked ? "ゲームフォルダーはロックされているため、Modは中のファイルを変更できません。" : "Steamは現在ゲームを更新できます。完了後、フォルダーは自動で再びロックされます。") +
                    "\n\nSteamがRimWorldを更新するとき、ゲーム起動時にGuardがお知らせします。通知がないのに更新できない場合は、「Steamの更新を許可」をクリックしてください。\n\n" +
                    "不便な場合は通常モードに戻せます。ゲームフォルダーはロックされず、Steamの更新時に確認も不要になります。");
                break;
            case AdminMessage.UpdateQuestion:
                text = ModGuard.Lang.T("要允许 Steam 更新 RimWorld 吗？\n\n游戏文件夹会暂时解锁，Steam 更新完后守卫会自动重新锁上。\n\n" +
                                       "如果你没有在游戏设置里点过“允许 Steam 更新”，请点“否”。",
                    "Allow Steam to update RimWorld?\n\nThe game folder will be unlocked temporarily. The guard will lock it again when the update is done.\n\n" +
                    "If you did not choose “Allow Steam update” in the game settings, click “No”.",
                    "Разрешить Steam обновить RimWorld?\n\nПапка игры будет временно разблокирована. После обновления защитник снова её заблокирует.\n\n" +
                    "Если вы не выбирали «Разрешить обновление Steam» в настройках игры, нажмите «Нет».",
                    "SteamによるRimWorldの更新を許可しますか？\n\nゲームフォルダーは一時的にロック解除され、更新後にGuardが再びロックします。\n\n" +
                    "ゲーム設定で「Steamの更新を許可」を選んでいない場合は、「いいえ」をクリックしてください。");
                break;
            case AdminMessage.UpdateShortcutName:
                text = ModGuard.Lang.T("允许 RimWorld 更新", "Allow RimWorld Update", "Разрешить обновление RimWorld", "RimWorldの更新を許可");
                break;
            case AdminMessage.UpdateShortcutDescription:
                text = ModGuard.Lang.T("Steam 更新 RimWorld 前点一下，更新完会自动重新保护",
                    "Click before Steam updates RimWorld. Protection will resume automatically when the update is done.",
                    "Нажмите перед обновлением RimWorld в Steam. После обновления защита включится автоматически.",
                    "SteamでRimWorldを更新する前にクリックしてください。更新後、自動で保護が再開します。");
                break;
            case AdminMessage.GameNotFoundPrompt:
                text = ModGuard.Lang.T("守卫还没有装。\n\n没有找到 RimWorld。请点“选择游戏文件夹”，选装着 RimWorld.exe 的文件夹。",
                    "The guard is not installed.\n\nRimWorld was not found. Click “Choose game folder” and select the folder containing RimWorld.exe.",
                    "Защитник не установлен.\n\nRimWorld не найдена. Нажмите «Выбрать папку игры» и укажите папку с RimWorld.exe.",
                    "Guardはインストールされていません。\n\nRimWorldが見つかりません。「ゲームフォルダーを選択」をクリックし、RimWorld.exeがあるフォルダーを選択してください。");
                break;
            case AdminMessage.NormalInstallPrompt:
                text = ModGuard.Lang.T("守卫还没有装。\n\n普通模式（推荐）：每次打开 RimWorld，守卫先检查 mod，自动关掉会联网、会运行别的程序这类明显危险的 mod。" +
                                       "不用管理员权限，玩的时候基本不打扰你。\n\n" + args[1] + "\n\n要保护的游戏：" + args[0],
                    "The guard is not installed.\n\nNormal mode (recommended): Every time you open RimWorld, the guard checks mods and turns off clearly risky ones, such as mods that connect to the internet or run other programs. " +
                    "No administrator permission is needed, and it stays out of the way while you play.\n\n" + args[1] + "\n\nGame to protect: " + args[0],
                    "Защитник не установлен.\n\nОбычный режим (рекомендуется): при каждом запуске RimWorld защитник проверяет моды и отключает явно опасные — например, подключающиеся к интернету или запускающие другие программы. " +
                    "Права администратора не нужны, и во время игры защитник почти не мешает.\n\n" + args[1] + "\n\nИгра для защиты: " + args[0],
                    "Guardはインストールされていません。\n\n通常モード（おすすめ）：RimWorldを起動するたびにModを確認し、インターネットに接続したり別のプログラムを実行したりする明らかに危険なModをオフにします。 " +
                    "管理者権限は不要で、プレイ中もほとんど邪魔しません。\n\n" + args[1] + "\n\n保護するゲーム：" + args[0]);
                break;
            case AdminMessage.ChooseGameFolder:
                text = ModGuard.Lang.T("选择装着 RimWorld.exe 的文件夹", "Choose the folder containing RimWorld.exe",
                    "Выберите папку с RimWorld.exe", "RimWorld.exeがあるフォルダーを選択してください");
                break;
            case AdminMessage.MissingGameExe:
                text = ModGuard.Lang.T("这个文件夹里没有 RimWorld.exe，请重新选择。", "RimWorld.exe is not in this folder. Please choose another folder.",
                    "В этой папке нет RimWorld.exe. Выберите другую папку.", "このフォルダーにRimWorld.exeがありません。別のフォルダーを選択してください。");
                break;
            case AdminMessage.TrustMigration:
                text = ModGuard.Lang.T("你在普通模式下信任过下面这些 mod：\n\n" + args[0] +
                                       "\n\n要在进阶模式下继续信任它们吗？\n点“否”：进阶模式会重新检查它们，可疑的先关掉，你可以在游戏设置里再决定。",
                    "In normal mode you trusted these mods:\n\n" + args[0] +
                    "\n\nKeep trusting them in advanced mode?\nChoose “No” to have advanced mode check them again; suspicious ones are turned off first, and you can decide again in the game settings.",
                    "В обычном режиме вы доверяли этим модам:\n\n" + args[0] +
                    "\n\nПродолжить доверять им в расширенном режиме?\nНажмите «Нет», чтобы расширенный режим проверил их снова и сначала отключил подозрительные. Вы сможете решить в настройках игры.",
                    "通常モードで信頼していたModです：\n\n" + args[0] +
                    "\n\n拡張モードでも信頼を続けますか？\n「いいえ」を選ぶと、拡張モードで再確認し、不審なModを先にオフにします。ゲーム設定で改めて選べます。");
                break;
            case AdminMessage.DebuggerAdded:
                text = ModGuard.Lang.T(args[0], "A program is set to run before RimWorld starts: " + args[1],
                    "Перед запуском RimWorld настроен запуск программы: " + args[1], "RimWorld起動前に実行するプログラムが設定されています：" + args[1]);
                break;
            case AdminMessage.SteamLaunchOptions:
                text = ModGuard.Lang.T(args[0], "RimWorld's Steam launch options were changed to: " + args[1],
                    "Изменены параметры запуска RimWorld в Steam: " + args[1], "SteamでRimWorldの起動オプションが変更されています：" + args[1]);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(message), message, null);
        }
        var title = Edition.Current.Title;
        return text.Replace("RimWorld.exe", Edition.Current.GameExeName)
            .Replace("RimWorld", Edition.Current.GameFolderName)
            .Replace("RimNetGuard 模组安全检查", title)
            .Replace("RimNetGuard Mod Safety Check", title)
            .Replace("RimNetGuard — проверка безопасности модов", title)
            .Replace("RimNetGuard Mod安全チェック", title);
    }

    static void SetHook(string config, string hook)
    {
        var json = File.ReadAllText(config);
        const string prop = @"""STARTUP_HOOKS""\s*:\s*""((?:[^""\\]|\\.)*)""";
        foreach (Match match in Regex.Matches(json, prop))
            if (hook == null || match.Groups[1].Value.Replace(@"\\", @"\") != hook) ModGuard.Admin.Program.Log("removed startup hook: " + match.Groups[1].Value);
        var text = Regex.Replace(json, @"\s*" + prop + @"\s*,?", "");
        text = Regex.Replace(text, @",(\s*})", "$1");
        if (hook != null)
        {
            var match = Regex.Match(text, @"""configProperties""\s*:\s*\{");
            if (!match.Success) throw new InvalidOperationException(ModGuard.Lang.T("看不懂游戏的启动配置", "The game's startup settings could not be read.",
                "Не удалось прочитать настройки запуска игры.", "ゲームの起動設定を読み取れませんでした。"));
            bool empty = Regex.IsMatch(text.Substring(match.Index + match.Length), @"^\s*}");
            text = text.Insert(match.Index + match.Length, "\n      \"STARTUP_HOOKS\": \"" + hook.Replace(@"\", @"\\") + "\"" + (empty ? "" : ","));
        }
        if (text != json) ModGuard.Admin.Program.WriteAtomic(config, text);
    }
}
