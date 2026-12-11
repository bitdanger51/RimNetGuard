namespace ModGuard;

public sealed class Edition
{
    public static Edition Current { get; set; }

    public string ProductName;
    public string TitleZh;
    public string TitleEn;
    public string TitleRu;
    public string TitleJa;
    public long SteamAppId;
    public string GameExeName;
    public string GameFolderName;
    public string RuntimeConfigName;
    public string ActiveListBackupName;
    public string[] WritableDirs;
    public string AdminRoot;
    public string LocalRootName;
    public string HookFileName;
    public string StubFileName;
    public string AdminExeName;
    public string InstallerDirName;
    public string WatchArg;
    public string SavedataArg;
    public string EnvPrefix;
    public string PatchId;
    public string SelfPackageId;
    public string SelfWorkshopId;
    public string PagePlaceZh;
    public string PagePlaceEn;
    public string PagePlaceRu;
    public string PagePlaceJa;
    public string UpdatePermissionZh;
    public string UpdatePermissionEn;
    public string UpdatePermissionRu;
    public string UpdatePermissionJa;
    public string UpdatePermissionLogText;
    public string ManagerMissingZh;
    public string ManagerMissingEn;
    public string ManagerMissingRu;
    public string ManagerMissingJa;
    public string ManagerMissingLogText;
    public string TaskName;
    public string AppsKey;

    public string Title => Lang.T(TitleZh, TitleEn, TitleRu, TitleJa);
    public string PagePlace => Lang.T(PagePlaceZh, PagePlaceEn, PagePlaceRu, PagePlaceJa);
    public string UpdatePermissionText => Lang.T(UpdatePermissionZh, UpdatePermissionEn, UpdatePermissionRu, UpdatePermissionJa);
    public string ManagerMissingText => Lang.T(ManagerMissingZh, ManagerMissingEn, ManagerMissingRu, ManagerMissingJa);
}
