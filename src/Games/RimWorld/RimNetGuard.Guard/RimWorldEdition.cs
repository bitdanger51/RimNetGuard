using ModGuard;

namespace RimNetGuard;

public static class RimWorldEdition
{
    public static Edition Create() => new()
    {
        ProductName = "RimNetGuard",
        TitleZh = "RimNetGuard 模组安全检查",
        TitleEn = "RimNetGuard Mod Safety Check",
        TitleRu = "RimNetGuard — проверка безопасности модов",
        TitleJa = "RimNetGuard Mod安全チェック",
        SteamAppId = 294100L,
        GameExeName = "RimWorld.exe",
        GameFolderName = "RimWorld",
        RuntimeConfigName = "RimWorld.runtimeconfig.json",
        ActiveListBackupName = "ModsConfig.backup.xml",
        WritableDirs = new[] { "Mods", "MyBuildings" },
        AdminRoot = @"C:\ProgramData\RimNetGuard",
        LocalRootName = "RimNetGuard",
        HookFileName = "RimNetGuard.dll",
        StubFileName = "RimNetGuard.Hook.dll",
        AdminExeName = "RimNetGuard.Admin.exe",
        InstallerDirName = "Installer",
        WatchArg = "-rimnetguard-watch=",
        SavedataArg = "-savedatafolder=",
        EnvPrefix = "RIMNETGUARD",
        PatchId = "rimnetguard",
        SelfPackageId = "rimnetguard.mod",
        SelfWorkshopId = "",
        PagePlaceZh = "选项 > 模组设置 > RimNetGuard 模组安全检查",
        PagePlaceEn = "Options > Mod Settings > RimNetGuard Mod Safety Check",
        PagePlaceRu = "Настройки > Настройки модов > RimNetGuard — проверка безопасности модов",
        PagePlaceJa = "オプション > Mod設定 > RimNetGuard Mod安全チェック",
        UpdatePermissionZh = "Steam 想更新 RimWorld，需要你允许一次。\n\n点“是”后 Windows 会弹出一个窗口问是否允许更改，再点“是”。\n关掉游戏后 Steam 就能更新，更新完守卫会自动重新保护游戏文件夹。",
        UpdatePermissionEn = "Steam needs your permission to update RimWorld.\n\nAfter you click “Yes”, Windows will ask “Do you want to allow this app to make changes to your device?” Click “Yes” there too.\nClose the game to let Steam update it. The guard will protect the game folder again when the update is done.",
        UpdatePermissionRu = "Steam требуется ваше разрешение для обновления RimWorld.\n\nПосле нажатия «Да» Windows спросит: «Разрешить этому приложению вносить изменения на вашем устройстве?» Нажмите «Да» и там.\nЗакройте игру, чтобы Steam выполнил обновление. После этого защитник снова заблокирует папку игры.",
        UpdatePermissionJa = "SteamによるRimWorldの更新には許可が必要です。\n\n「はい」を選ぶと、Windowsが「このアプリがデバイスに変更を加えることを許可しますか?」と尋ねます。こちらでも「はい」を選んでください。\nゲームを終了するとSteamが更新できます。更新後、Guardがゲームフォルダーを再び保護します。",
        UpdatePermissionLogText = "Steam 想更新 RimWorld，需要你允许一次。\n\n点“是”后 Windows 会弹出一个窗口问是否允许更改，再点“是”。\n关掉游戏后 Steam 就能更新，更新完守卫会自动重新保护游戏文件夹。",
        ManagerMissingZh = "没找到守卫的管理程序，没能切换模式。可以在开始菜单里打开“RimNetGuard 模组安全检查”切换。",
        ManagerMissingEn = "The guard's manager was not found, so the mode could not be changed. Open “RimNetGuard Mod Safety Check” from the Start menu to switch modes.",
        ManagerMissingRu = "Не удалось найти программу управления защитником, поэтому режим не изменён. Откройте «RimNetGuard — проверка безопасности модов» в меню «Пуск», чтобы сменить режим.",
        ManagerMissingJa = "Guardの管理プログラムが見つからないため、モードを切り替えられませんでした。スタートメニューの「RimNetGuard Mod安全チェック」から切り替えてください。",
        ManagerMissingLogText = "没找到守卫的管理程序，没能切换模式。可以在开始菜单里打开“RimNetGuard 模组安全检查”切换。",
        TaskName = @"RimNetGuard\Monitor",
        AppsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\RimNetGuard",
    };
}
