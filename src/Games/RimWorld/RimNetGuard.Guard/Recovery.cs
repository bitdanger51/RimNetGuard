using System.Diagnostics;
using System.Text;
using System.Xml;
using ModGuard;

namespace RimNetGuard;

// When mods we disabled leave others broken, the game logs "Resetting mods config and trying again" and keeps only
// Core. On the next start we put back the list the guard last left (it never contains mods the guard disabled), then
// scan it as usual. Restored only once in a row, so a list that keeps breaking cannot loop.
public static class Recovery
{
    const string ResetMessage = "Resetting mods config and trying again";

    public static string LogDir =>
        TestSwitches.Get("LOGDIR") ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs");

    static string Expected(GamePaths p) => Path.Combine(p.GuardDir, "ModsConfig.expected.xml");
    static string Marker(GamePaths p) => Path.Combine(p.GuardDir, "reset-restored.txt");
    static bool Official(string id) => id.StartsWith("ludeon.rimworld", StringComparison.Ordinal);

    static XmlDocument Load(string path)
    {
        var d = new XmlDocument { XmlResolver = null, PreserveWhitespace = true };
        d.Load(path);
        return d;
    }

    static List<string> Active(XmlDocument d) =>
        d.SelectNodes("/ModsConfigData/activeMods/li").Cast<XmlNode>().Select(n => n.InnerText.Trim().ToLowerInvariant()).ToList();

    // The newest log written before this process started belongs to the previous session.
    static bool PreviousSessionReset()
    {
        var start = Process.GetCurrentProcess().StartTime;
        foreach (var name in new[] { "Player.log", "Player-prev.log" })
        {
            var f = Path.Combine(LogDir, name);
            if (!File.Exists(f) || File.GetLastWriteTime(f) >= start) continue;
            using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            string line;
            while ((line = r.ReadLine()) != null)
                if (line.Contains(ResetMessage)) return true;
            return false;
        }
        return false;
    }

    public static string RestoreAfterGameReset(GamePaths p)
    {
        var cfg = Path.Combine(p.ConfigDir, "ModsConfig.xml");
        if (!File.Exists(cfg) || !File.Exists(Expected(p))) return null;
        var cur = Load(cfg);
        if (Active(cur).Any(id => !Official(id)))
        {
            File.Delete(Marker(p));
            return null;
        }
        var exp = Load(Expected(p));
        int restore = Active(exp).Count(id => !Official(id));
        if (restore == 0 || !PreviousSessionReset()) return null;
        if (File.Exists(Marker(p)))
        {
            Log.Write("game reset the mod list again; not restoring twice in a row");
            return Lang.T("游戏连续两次把 mod 列表重置成只剩官方内容，守卫这次没有再恢复",
                "The game reset the mod list to official content twice in a row. The guard did not restore it again.",
                "Игра дважды подряд сбросила список модов до официальных. Защитник больше не восстанавливал список.",
                "ゲームが2回続けてModリストを公式コンテンツだけに戻したため、Guardは再度復元しませんでした。");
        }

        var curList = cur.SelectSingleNode("/ModsConfigData/activeMods");
        var expList = exp.SelectSingleNode("/ModsConfigData/activeMods");
        if (curList == null || expList == null) return null;
        curList.ParentNode.ReplaceChild(cur.ImportNode(expList, true), curList);
        File.Copy(cfg, Path.Combine(p.GuardDir, "ModsConfig.reset.xml"), true);
        var tmp = cfg + ".rimnetguard.tmp";
        using (var w = XmlWriter.Create(tmp, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = false }))
            cur.Save(w);
        File.Move(tmp, cfg, true);
        File.WriteAllText(Marker(p), $"{DateTime.Now:s}\t{restore}\n");
        Log.Write($"restored {restore} mods after the game reset the mod list");
        return Lang.T($"上一局游戏把 mod 列表重置成只剩官方内容，守卫已按备份恢复 {restore} 个 mod",
            $"The game reset the mod list to official content last time. The guard restored {restore} mod(s) from the backup.",
            $"В прошлый раз игра сбросила список до официальных модов. Защитник восстановил модов из копии: {restore}.",
            $"前回、ゲームがModリストを公式コンテンツだけに戻したため、Guardはバックアップから{restore}個のModを復元しました。");
    }

    // A Core-only list (a reset we did not undo, or the player turning everything off) never replaces the saved one.
    public static void SaveExpected(GamePaths p)
    {
        var cfg = Path.Combine(p.ConfigDir, "ModsConfig.xml");
        if (Active(Load(cfg)).Any(id => !Official(id))) File.Copy(cfg, Expected(p), true);
    }
}
