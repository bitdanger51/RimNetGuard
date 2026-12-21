using System.Diagnostics;
using Microsoft.Win32;
using ModGuard;
using RimNetGuard;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimNetGuard.Workshop;

// The Workshop mod. Loading it does not start the guard: the player installs it from this page, and from the next start
// the guard runs before every mod and shows its own page under the same name instead.
public sealed class InstallerMod : Verse.Mod
{
    static readonly (bool GuardLoaded, bool Normal, bool Advanced) Session = DetectSession();
    static readonly bool Leftovers = DetectLeftovers();
    Vector2 scroll;
    float viewHeight = 600f;
    string result;

    public InstallerMod(ModContentPack content) : base(content)
    {
        if (!Session.GuardLoaded && (Session.Normal || Session.Advanced))
            LongEventHandler.ExecuteWhenFinished(ShowMissingGuardDialog);
    }

    static (bool GuardLoaded, bool Normal, bool Advanced) DetectSession()
    {
        var edition = RimWorldEdition.Create();
        var localRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), edition.LocalRootName);
        var advanced = File.Exists(Path.Combine(edition.AdminRoot, "state.txt"));
        return (
            AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "ModGuard.Core"),
            !advanced && File.Exists(Path.Combine(localRoot, "normal.txt")),
            advanced);
    }

    static bool DetectLeftovers()
    {
        if (Session.Normal || Session.Advanced) return false;
        var edition = RimWorldEdition.Create();
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var apps = Registry.CurrentUser.OpenSubKey(edition.AppsKey);
                if (apps != null) return true;
            }
            catch { }
            try
            {
                using var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                if (run?.GetValue(edition.ProductName) != null) return true;
            }
            catch { }
        }
        try
        {
            var programs = Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            if (new[] { edition.TitleZh, edition.TitleEn, edition.TitleRu, edition.TitleJa }
                .Any(title => File.Exists(Path.Combine(programs, title + ".lnk")))) return true;
        }
        catch { }
        try
        {
            var game = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrEmpty(game) && File.Exists(Path.Combine(game, edition.StubFileName))) return true;
        }
        catch { }
        return false;
    }

    static bool GuardRunning => Session.GuardLoaded;

    void ShowMissingGuardDialog()
    {
        Lang.Current = RimWorldLang.FromName(LanguageDatabase.activeLanguage?.folderName);
        if (Session.Normal)
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                Lang.T("守卫已经装好，但这一局没有运行（游戏更新后，启动设置可能被 Steam 改回去了），这一局的 mod 没有经过检查。\n\n点“确定”修复并重启游戏。",
                    "The guard is installed but did not run this session (a game update may have let Steam restore the startup settings), so this session's mods were not checked.\n\nChoose “OK” to repair and restart the game.",
                    "Защитник установлен, но в этом сеансе не запустился (после обновления игры Steam мог восстановить настройки запуска), поэтому моды не проверены.\n\nНажмите «ОК», чтобы исправить это и перезапустить игру.",
                    "Guardはインストールされていますが、今回は起動しませんでした（ゲーム更新後にSteamが起動設定を元に戻した可能性があります）。このセッションのModは確認されていません。\n\n「OK」を選ぶと修復してゲームを再起動します。"),
                RepairAndRestart));
        else if (Session.Advanced)
            Find.WindowStack.Add(new Dialog_MessageBox(
                Lang.T("进阶保护已经装好，但这一局守卫没有运行，mod 没有经过检查。建议退出游戏，从开始菜单打开“RimNetGuard 模组安全检查”查看。",
                    "Advanced protection is installed, but the guard did not run this session, so mods were not checked. Exit the game and open “RimNetGuard Mod Safety Check” from the Start menu.",
                    "Расширенная защита установлена, но защитник не запустился в этом сеансе, поэтому моды не проверены. Выйдите из игры и откройте «RimNetGuard — проверка безопасности модов» в меню «Пуск».",
                    "進階保護はインストールされていますが、今回はGuardが起動せず、Modは確認されていません。ゲームを終了し、スタートメニューから「RimNetGuard Mod安全チェック」を開いてください。")));
    }

    void RepairAndRestart()
    {
        var edition = RimWorldEdition.Create();
        var localRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), edition.LocalRootName);
        if (Session.Normal && !File.Exists(Path.Combine(localRoot, "guard", "RimNetGuard.dll")))
        {
            Install();
            return;
        }
        var exe = Path.Combine(localRoot, "app", edition.AdminExeName);
        if (!File.Exists(exe))
        {
            result = Lang.T("管理程序没有找到。请点本页的“一键安装”。",
                "The manager executable is missing. Click “Install now” on this page.",
                "Исполняемый файл программы управления не найден. Нажмите «Установить» на этой странице.",
                "管理プログラムが見つかりません。このページの「今すぐインストール」を選んでください。");
            return;
        }
        try
        {
            var start = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("repair");
            start.ArgumentList.Add(Path.GetDirectoryName(Environment.ProcessPath));
            start.ArgumentList.Add("--quiet");
            using (var process = Process.Start(start)) process?.WaitForExit(30000);
            GenCommandLine.Restart();
        }
        catch (Exception e)
        {
            result = Lang.T("修复没有成功：" + e.Message, "Repair failed: " + e.Message,
                "Не удалось выполнить исправление: " + e.Message, "修復に失敗しました：" + e.Message);
        }
    }

    public override string SettingsCategory()
    {
        Lang.Current = RimWorldLang.FromName(LanguageDatabase.activeLanguage?.folderName);
        return GuardRunning ? null : Lang.T("RimNetGuard 模组安全检查", "RimNetGuard Mod Safety Check", "RimNetGuard — проверка безопасности модов", "RimNetGuard Mod安全チェック");
    }

    string Installer => Path.Combine(Content.RootDir, "Installer");

    public override void DoSettingsWindowContents(Rect inRect)
    {
        Lang.Current = RimWorldLang.FromName(LanguageDatabase.activeLanguage?.folderName);
        var outRect = new Rect(inRect.x, inRect.y, inRect.width, inRect.height - 52f);
        var view = new Rect(0f, 0f, outRect.width - 16f, Math.Max(viewHeight, outRect.height - 1f));
        Widgets.BeginScrollView(outRect, ref scroll, view);
        float y = 0f, w = view.width;
        if (!Session.GuardLoaded && (Session.Normal || Session.Advanced))
            Para(ref y, w, Session.Normal
                ? Lang.T("守卫已经装好，但这一局没有运行，mod 没有经过检查。", "The guard is installed but did not run this session; mods were not checked.",
                    "Защитник установлен, но не запустился в этом сеансе; моды не проверены.", "Guardはインストールされていますが、今回は起動せず、Modは確認されていません。")
                : Lang.T("进阶保护已经装好，但这一局守卫没有运行，mod 没有经过检查。", "Advanced protection is installed, but the guard did not run this session; mods were not checked.",
                    "Расширенная защита установлена, но защитник не запустился в этом сеансе; моды не проверены.", "進階保護はインストールされていますが、今回はGuardが起動せず、Modは確認されていません。"), Red);
        if (Leftovers)
            Para(ref y, w, Lang.T("上次卸载没有完成，或者守卫的文件被手动删掉了，电脑上还留着一些守卫的设置。点“清理残留”可以删干净；想继续用守卫，点“一键安装”就行。",
                "The last uninstall may not have finished, or some guard files may have been deleted by hand. A few settings are still on this computer. Choose “Clean up leftovers” to remove them, or “Install now” to keep using the guard.",
                "Возможно, удаление не завершилось или файлы защитника удалили вручную. На компьютере остались настройки. Нажмите «Удалить остатки», чтобы убрать их, или «Установить», чтобы продолжить пользоваться защитником.",
                "前回のアンインストールが完了しなかったか、Guardのファイルが手動で削除されたため、設定が一部残っています。「残りを削除」で消すか、Guardを使い続ける場合は「今すぐインストール」を選んでください。"), Red);
        Para(ref y, w, Lang.T("守卫还没有开始工作", "The guard is not running yet", "Защитник ещё не работает", "Guardはまだ動作していません"), Color.white, GameFont.Medium);
        Para(ref y, w, Lang.T("现在它只是一个普通的 mod，不检查也不关掉任何 mod。点下面的“一键安装”，从下次打开游戏开始：",
            "Right now this is just a normal mod. It does not check or turn off other mods. Choose “Install now” below. Starting next time you open the game:",
            "Сейчас это обычный мод: он не проверяет и не отключает другие моды. Нажмите ниже «Установить», и со следующего запуска игры:",
            "現在は普通のModで、他のModの確認や無効化は行いません。下の「今すぐインストール」を選ぶと、次回のゲーム起動から："), Gray);
        Bullet(ref y, w, Lang.T("每次打开游戏，守卫都会在所有 mod 之前先检查一遍，自动关掉会联网、会在游戏外运行别的程序这类明显危险的 mod。",
            "The guard checks before all mods each time the game opens and automatically turns off clearly dangerous mods, such as those that connect to the internet or run other programs.",
            "При каждом запуске игры защитник проверит моды до их загрузки и отключит явно опасные, например подключающиеся к интернету или запускающие другие программы.",
            "ゲーム起動時にすべてのModより先に確認し、インターネット接続やゲーム外でのプログラム実行など、明らかに危険なModを自動でオフにします。"));
        Bullet(ref y, w, Lang.T("关掉之前会先备份你的模组列表。被关掉的 mod 都会列在这个页面里，写明原因，你可以选择重新打开。",
            "Your mod list is backed up before anything is turned off. Mods that are turned off appear on this page with a reason, and you can choose to turn them back on.",
            "Перед отключением будет сохранена копия списка модов. Отключённые моды с причинами появятся на этой странице, и вы сможете включить их снова.",
            "オフにする前にModリストをバックアップします。オフにしたModと理由はこのページに表示され、再び有効にするか選べます。"));
        Bullet(ref y, w, Lang.T("检查只要几秒钟，第一次会久一点。", "Checks take only a few seconds; the first one takes a little longer.", "Проверка занимает несколько секунд. Первая проверка длится немного дольше.", "確認は数秒で終わります。初回は少し長くかかります。"));
        y += 8f;
        Para(ref y, w, Lang.T("安装会做这些事，都不需要管理员权限：", "Installation makes these changes. Administrator permission is not needed:", "При установке будут выполнены следующие действия. Права администратора не нужны:", "インストールでは次の変更を行います。管理者権限は不要です："), Gray);
        Bullet(ref y, w, Lang.T("把守卫的文件放进你自己的用户文件夹（%LOCALAPPDATA%\\RimNetGuard）。", "Puts the guard's files in your user folder (%LOCALAPPDATA%\\RimNetGuard).", "Помещает файлы защитника в вашу папку пользователя (%LOCALAPPDATA%\\RimNetGuard).", "Guardのファイルをユーザーフォルダー（%LOCALAPPDATA%\\RimNetGuard）に置きます。"));
        Bullet(ref y, w, Lang.T("改动游戏文件夹里的一个启动设置文件（RimWorld.runtimeconfig.json），让守卫比所有 mod 都先运行。", "Changes one startup settings file in the game folder (RimWorld.runtimeconfig.json) so the guard runs before all mods.", "Меняет файл настроек запуска в папке игры (RimWorld.runtimeconfig.json), чтобы защитник запускался раньше всех модов.", "ゲームフォルダーの起動設定ファイル（RimWorld.runtimeconfig.json）を変更し、GuardをすべてのModより先に起動します。"));
        Bullet(ref y, w, Lang.T("每次登录 Windows 时检查一次这个启动设置，Steam 更新游戏把它改回去时自动补上。", "Checks this setting each time you sign in to Windows and restores it if a Steam update changes it.", "При каждом входе в Windows проверяет эту настройку и восстанавливает её, если обновление Steam изменило файл.", "Windowsへのサインイン時に設定を確認し、Steamの更新で変わっていたら元に戻します。"));
        Bullet(ref y, w, Lang.T("在开始菜单和 Windows 的“设置 > 应用”里加一个入口。", "Adds an entry to the Start menu and Windows “Settings > Apps”.", "Добавляет пункт в меню «Пуск» и в раздел Windows «Параметры > Приложения».", "スタートメニューとWindowsの「設定 > アプリ」に項目を追加します。"));
        Bullet(ref y, w, Lang.T("这个 mod 在创意工坊更新后，关掉游戏时守卫会自动更新自己。", "When this mod is updated in the Workshop, the guard updates itself after you close the game.", "После обновления этого мода в Мастерской защитник обновится, когда вы закроете игру.", "このModがワークショップで更新されると、ゲーム終了後にGuardも自動更新されます。"));
        y += 8f;
        Para(ref y, w, Lang.T("想要更强的保护（锁定游戏文件夹，mod 偷读密码时立刻结束游戏），装好后可以在这个页面开启进阶模式，那时需要点一次 Windows 的确认。",
            "For stronger protection (locks the game folder and ends the game if a mod reads passwords), turn on advanced mode on this page after installation. Windows will ask you to confirm once.",
            "Для более надёжной защиты (папка игры будет закрыта, а игра завершится, если мод читает пароли) включите расширенный режим на этой странице после установки. Windows один раз запросит подтверждение.",
            "さらに保護を強化するには（ゲームフォルダーをロックし、Modがパスワードを読み取るとゲームを終了）、インストール後にこのページで拡張モードを有効にしてください。Windowsで一度確認が必要です。"), Gray);
        Para(ref y, w, Lang.T("以后想卸载，在这个页面点“卸载守卫”，或者在 Windows 的“设置 > 应用”里卸载。",
            "To uninstall later, choose “Uninstall guard” on this page or uninstall it from Windows “Settings > Apps”.",
            "Чтобы удалить защитник, нажмите «Удалить защитник» на этой странице или удалите его в разделе Windows «Параметры > Приложения».",
            "アンインストールするには、このページの「Guardをアンインストール」を選ぶか、Windowsの「設定 > アプリ」から削除してください。"), Gray);
        if (result != null) { y += 8f; Para(ref y, w, result, Red); }
        Widgets.EndScrollView();
        viewHeight = y + 8f;
        var installLabel = Lang.T("一键安装", "Install now", "Установить", "今すぐインストール");
        var buttonWidth = Math.Max(220f, Text.CalcSize(installLabel).x + 32f);
        var installRect = new Rect(inRect.xMax - buttonWidth, inRect.yMax - 40f, buttonWidth, 36f);
        if (!Session.GuardLoaded && (Session.Normal || Session.Advanced || Leftovers))
        {
            var uninstallLabel = Session.Normal || Session.Advanced
                ? Lang.T("卸载守卫", "Uninstall guard", "Удалить защитник", "Guardをアンインストール")
                : Lang.T("清理残留", "Clean up leftovers", "Удалить остатки", "残りを削除");
            var uninstallWidth = Math.Max(220f, Text.CalcSize(uninstallLabel).x + 32f);
            var uninstallRect = new Rect(installRect.x - uninstallWidth - 8f, installRect.y, uninstallWidth, installRect.height);
            if (Widgets.ButtonText(uninstallRect, uninstallLabel))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(UninstallConfirmationText(), StartUninstall, destructive: true));
        }
        if (Widgets.ButtonText(installRect, installLabel)) Install();
        Text.Font = GameFont.Small;
        GUI.color = Color.white;
    }

    string UninstallConfirmationText() =>
        (Current.ProgramState == ProgramState.Playing
            ? Lang.T("没有存档的进度会丢失。\n\n", "Unsaved progress will be lost.\n\n", "Несохранённый прогресс будет потерян.\n\n", "保存していない進行状況は失われます。\n\n")
            : "") +
        Lang.T("游戏会先关闭，然后守卫会再问你一次。卸载后守卫不再检查 mod；守卫关掉的 mod 不会自动打开。",
            "The game will close first, then the guard will ask you again. After uninstalling, the guard will no longer check mods; mods turned off by the guard will not turn back on automatically.",
            "Сначала игра закроется, затем защитник ещё раз спросит вас. После удаления защитник перестанет проверять моды; отключённые им моды не включатся автоматически.",
            "ゲームが先に終了し、その後Guardがもう一度確認します。アンインストール後、GuardはModを確認しなくなり、GuardがオフにしたModも自動では再び有効になりません。") +
        (Session.Advanced
            ? Lang.T("\n\n然后 Windows 会弹出“是否允许”的窗口，请点“是”，游戏文件夹会恢复成原来的样子。",
                "\n\nWindows will then ask for permission; choose “Yes”. The game folder will be restored.",
                "\n\nЗатем Windows запросит разрешение — нажмите «Да». Папка игры вернётся в исходное состояние.",
                "\n\n続いてWindowsが許可を求めるので「はい」を選んでください。ゲームフォルダーは元に戻ります。")
            : "") +
        Lang.T("\n\n确定要卸载吗？", "\n\nUninstall?", "\n\nУдалить программу?", "\n\nアンインストールしますか？");

    void StartUninstall()
    {
        try
        {
            var edition = RimWorldEdition.Create();
            var exe = Session.Advanced
                ? Path.Combine(edition.AdminRoot, "admin", edition.AdminExeName)
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    edition.LocalRootName, "app", edition.AdminExeName);
            if (!File.Exists(exe)) exe = Path.Combine(Installer, "RimNetGuard.Admin.exe");
            if (!File.Exists(exe))
            {
                result = IncompleteFilesMessage();
                return;
            }
            var start = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe),
            };
            foreach (var arg in new[] { "switch", "uninstall", Path.GetDirectoryName(Environment.ProcessPath), "--config", GenFilePaths.ConfigFolderPath })
                start.ArgumentList.Add(arg);
            Process.Start(start);
            Root.Shutdown();
        }
        catch (Exception e)
        {
            result = Lang.T("卸载没有成功：" + e.Message, "Uninstall failed: " + e.Message,
                "Не удалось удалить программу: " + e.Message, "アンインストールに失敗しました：" + e.Message);
        }
    }

    static string IncompleteFilesMessage() =>
        Lang.T("这个 mod 的文件不完整。请在创意工坊里取消订阅，再重新订阅一次。",
            "Some mod files are missing. Unsubscribe from it in the Workshop, then subscribe again.",
            "Не все файлы мода на месте. Отпишитесь от него в Мастерской, затем подпишитесь снова.",
            "Modのファイルが不足しています。ワークショップで登録を解除し、もう一度登録してください。");

    void Install()
    {
        var exe = Path.Combine(Installer, "RimNetGuard.Admin.exe");
        var from = Path.Combine(Installer, "guard");
        var game = Path.GetDirectoryName(Environment.ProcessPath);
        if (!File.Exists(exe) || !File.Exists(Path.Combine(from, "RimNetGuard.dll")))
        {
            result = IncompleteFilesMessage();
            return;
        }
        var resultPath = Path.Combine(Path.GetTempPath(), "RimNetGuard-setup-" + Guid.NewGuid().ToString("N") + ".txt");
        try
        {
            var si = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Installer };
            foreach (var a in new[] { "setup", "--game", game, "--from", from, "--from-game", "--quiet",
                         "--game-pid", Process.GetCurrentProcess().Id.ToString(), "--result", resultPath }) si.ArgumentList.Add(a);
            using var p = Process.Start(si);
            if (!p.WaitForExit(60000)) { result = Lang.T("安装用的时间太长，没有完成。请重启游戏后再试一次。", "Installation took too long and did not finish. Restart the game and try again.", "Установка заняла слишком много времени и не завершилась. Перезапустите игру и попробуйте снова.", "インストールに時間がかかりすぎて完了しませんでした。ゲームを再起動してもう一度お試しください。"); return; }
            if (p.ExitCode != 0)
            {
                string text = null;
                try { if (File.Exists(resultPath)) text = File.ReadAllText(resultPath).Trim(); } catch { }
                result = !string.IsNullOrWhiteSpace(text)
                    ? Lang.T("安装没有成功：", "Installation failed: ", "Не удалось установить: ", "インストールに失敗しました：") + text
                    : Lang.T($"安装没有成功（代码 {p.ExitCode}）。详细原因在 %LOCALAPPDATA%\\RimNetGuard 文件夹的 admin.log 里。",
                        $"Installation failed (code {p.ExitCode}). See admin.log in %LOCALAPPDATA%\\RimNetGuard for details.",
                        $"Не удалось установить (код {p.ExitCode}). Подробности см. в admin.log в папке %LOCALAPPDATA%\\RimNetGuard.",
                        $"インストールに失敗しました（コード {p.ExitCode}）。詳しくは%LOCALAPPDATA%\\RimNetGuardのadmin.logを確認してください。");
                return;
            }
            result = null;
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                Lang.T("装好了。重启游戏以后，守卫就会开始检查 mod。\n\n现在重启游戏吗？",
                    "Installed. The guard will start checking mods after you restart the game.\n\nRestart the game now?",
                    "Установка завершена. Защитник начнёт проверять моды после перезапуска игры.\n\nПерезапустить игру сейчас?",
                    "インストールしました。ゲームを再起動するとGuardがModの確認を始めます。\n\n今すぐ再起動しますか？") +
                (Current.ProgramState == ProgramState.Playing ? Lang.T("没有存档的进度会丢失。", " Unsaved progress will be lost.", " Несохранённый прогресс будет потерян.", " 保存していない進行状況は失われます。") : ""), GenCommandLine.Restart));
        }
        catch (Exception e) { result = Lang.T("安装没有成功：" + e.Message, "Installation failed: " + e.Message, "Не удалось установить: " + e.Message, "インストールに失敗しました：" + e.Message); }
        finally { try { File.Delete(resultPath); } catch { } }
    }

    static readonly Color Gray = new(0.72f, 0.72f, 0.72f), Red = new(0.95f, 0.4f, 0.35f);

    static void Bullet(ref float y, float w, string text)
    {
        Text.Font = GameFont.Small;
        var h = Text.CalcHeight(text, w - 20f);
        Widgets.Label(new Rect(4f, y, 16f, h), "•");
        Widgets.Label(new Rect(20f, y, w - 20f, h), text);
        y += h + 4f;
    }

    static void Para(ref float y, float w, string text, Color color, GameFont font = GameFont.Small)
    {
        Text.Font = font;
        var h = Text.CalcHeight(text, w);
        GUI.color = color;
        Widgets.Label(new Rect(0f, y, w, h), text);
        GUI.color = Color.white;
        Text.Font = GameFont.Small;
        y += h + 4f;
    }
}
