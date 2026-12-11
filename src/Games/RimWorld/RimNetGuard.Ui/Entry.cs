using System.Reflection;
using System.Runtime.CompilerServices;
using ModGuard;
using RimNetGuard;
using RimWorld;
using Verse;
using Log = ModGuard.Log;

namespace RimNetGuard.Ui;

// Adds the guard's page to Options > Mod settings. The game only lists Mod classes from mod folders, so the page is put
// into that list while the options window is open and taken out again when it closes.
public static class Entry
{
    static GuardMod Page;
    static ModContentPack Pack;
    static ModMetaData Meta;

    static Dictionary<Type, Mod> Running =>
        (Dictionary<Type, Mod>)typeof(LoadedModManager).GetField("runningModClasses", BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);

    public static void Install()
    {
        if (GuardRunner.Last == null || GuardRunner.LastPaths == null) return;
        var pack = (ModContentPack)RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
        Set(pack, "rootDirInt", new DirectoryInfo(Path.GetDirectoryName(typeof(Entry).Assembly.Location)));
        Set(pack, "nameInt", "RimNetGuard");
        Set(pack, "packageIdInt", "rimnetguard.guard");
        Set(pack, "packageIdPlayerFacingInt", "RimNetGuard.Guard");
        var meta = (ModMetaData)RuntimeHelpers.GetUninitializedObject(typeof(ModMetaData));
        Set(meta, "iconImageWasLoaded", true);
        Pack = pack; Meta = meta;
        Page = new GuardMod(pack);
        Runtime.Patch(typeof(Dialog_Options).GetMethod(nameof(Dialog_Options.PostOpen)), typeof(Entry).GetMethod(nameof(Add)));
        Runtime.Patch(typeof(Dialog_Options).GetMethod(nameof(Dialog_Options.PreClose)), null, typeof(Entry).GetMethod(nameof(Remove)));
        Runtime.Patch(typeof(ModContentPack).GetProperty(nameof(ModContentPack.ModMetaData)).GetMethod, typeof(Entry).GetMethod(nameof(MetaPrefix)));
    }

    static void Set(object o, string field, object value) =>
        (o.GetType().GetField(field, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
         ?? throw new MissingFieldException(o.GetType().Name, field)).SetValue(o, value);

    public static void Add()
    {
        try { Running[typeof(GuardMod)] = Page; }
        catch (Exception e) { Log.Write("mod settings page: " + e); }
    }

    public static void Remove()
    {
        try { Running.Remove(typeof(GuardMod)); }
        catch (Exception e) { Log.Write("mod settings page: " + e); }
    }

    // The page has no folder in the game's mod list, so the options window asks for its details here.
    public static bool MetaPrefix(ModContentPack __instance, ref ModMetaData __result)
    {
        if (Pack == null || !ReferenceEquals(__instance, Pack)) return true;
        __result = Meta;
        return false;
    }
}

sealed class GuardMod : Mod
{
    readonly SafetyPage page = new();
    public GuardMod(ModContentPack content) : base(content) { }
    public override string SettingsCategory()
    {
        Lang.Current = RimWorldLang.FromName(LanguageDatabase.activeLanguage?.folderName);
        return Lang.T("RimNetGuard 模组安全检查", "RimNetGuard Mod Safety Check", "RimNetGuard — проверка безопасности модов", "RimNetGuard Mod安全チェック");
    }
    public override void DoSettingsWindowContents(UnityEngine.Rect inRect) => page.Draw(inRect);
    public override void WriteSettings() => page.Save();
}
