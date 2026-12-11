using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Diagnostics.Runtime;

namespace ModGuard;

// Watcher side. Text a mod keeps encrypted in its files is plain in the game's memory once it is shown, so the
// watcher reads the game's strings (live, without pausing: the job object rules out a snapshot) and looks for fake
// Steam warnings and look-alike Steam domains. The string cannot be traced back to a mod, so nothing is disabled.
public static class MemoryScan
{
    static readonly string[] OfficialDomains =
    {
        "steampowered.com", "steamcommunity.com", "steamstatic.com", "steamgames.com", "steamusercontent.com",
        "steamcontent.com", "steamserver.net", "steamchina.com", "steam-chat.com", "steamdeck.com", "valvesoftware.com", "s.team", "akamaihd.net",
    };

    // Hosts are only taken from web addresses; bare dotted names in game memory are mostly code and def names.
    static readonly Regex Url = new(@"(?i)(?:https?://|www\.)((?:[a-z0-9-]+\.)+[a-z]{2,})", RegexOptions.Compiled);
    static readonly Regex Bare = new(@"(?i)(?<![a-z0-9.-])((?:[a-z0-9-]+\.)*(st[a-z0-9-]{8,16})\.([a-z]{2,6}))(?![a-z0-9-])", RegexOptions.Compiled);
    static readonly string[] Brands = { "steamcommunity", "steampowered" };

    static int Distance(string a, string b)
    {
        var d = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) d[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int prev = d[0]; d[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int t = d[j];
                d[j] = Math.Min(Math.Min(d[j] + 1, d[j - 1] + 1), prev + (a[i - 1] == b[j - 1] ? 0 : 1));
                prev = t;
            }
        }
        return d[b.Length];
    }

    static bool Official(string host) => OfficialDomains.Any(d => host == d || host.EndsWith("." + d));
    static bool LooksLikeBrand(string label) => Brands.Any(b => Distance(label, b) <= 3);

    static string FakeDomain(string s)
    {
        if (s.Contains("://") || s.Contains("www.", StringComparison.OrdinalIgnoreCase))
            foreach (Match m in Url.Matches(s))
            {
                var host = m.Groups[1].Value.ToLowerInvariant();
                if (Official(host)) continue;
                var labels = host.Split('.');
                if (labels[..^1].Any(l => l.Contains("steam") || l.Contains("st3am") || LooksLikeBrand(l))) return host;
            }
        foreach (Match m in Bare.Matches(s))
        {
            var host = m.Groups[1].Value.ToLowerInvariant();
            if (!Official(host) && LooksLikeBrand(m.Groups[2].Value.ToLowerInvariant())) return host;
        }
        return null;
    }

    static readonly string[] Threats =
    {
        "账户受限", "账号受限", "账户已被", "账号已被", "交易封禁", "交易限制", "验证身份", "身份验证", "账户异常", "账号异常",
        "account restricted", "account has been", "account is restricted", "trade ban", "trade restricted",
        "verify your account", "verify your identity", "account suspended", "community ban",
    };

    // Returns why the text looks like a fake Steam message, with a score: domain and warning together rank first.
    public static (string Why, int Score)? Check(string s)
    {
        if (s.Length < 8) return null;
        bool steam = s.Contains("steam", StringComparison.OrdinalIgnoreCase);
        var host = s.Contains('.') ? FakeDomain(s) : null;
        var threat = steam ? Threats.FirstOrDefault(t => s.Contains(t, StringComparison.OrdinalIgnoreCase)) : null;
        if (host != null && threat != null) return ("冒充 Steam 的提示，带仿冒网址 " + host, 2);
        if (host != null) return ("仿冒的 Steam 网址 " + host, 1);
        if (threat != null) return ("冒充 Steam 的提示（" + threat + "）", 0);
        return null;
    }

    public static string KnownPath(GamePaths p) => Path.Combine(p.GuardDir, "memory-known.txt");

    public static void Loop(int pid, GamePaths p, Func<bool> alive)
    {
        int delay = int.TryParse(TestSwitches.Get("MEMSCAN_DELAY"), out var d) ? d : 60;
        bool Wait(int seconds)
        {
            for (int i = 0; i < seconds; i++) { if (!alive()) return false; Thread.Sleep(1000); }
            return alive();
        }
        var reported = new HashSet<string>();
        bool alerted = false;
        if (!Wait(delay)) return;
        do
        {
            try { ScanOnce(pid, p, reported, ref alerted); }
            catch (Exception e) { Log.Write("memory scan failed: " + e.GetType().Name + " " + e.Message); }
        }
        while (Wait(delay));
    }

    static void ScanOnce(int pid, GamePaths p, HashSet<string> reported, ref bool alerted)
    {
        var sw = Stopwatch.StartNew();
        using var dt = DataTarget.AttachToProcess(pid, suspend: false);
        var clr = dt.ClrVersions[0];
        ClrRuntime rt;
        try { rt = clr.CreateRuntime(); }
        catch { rt = clr.CreateRuntime(Path.Combine(Path.GetDirectoryName(clr.ModuleInfo.FileName), "mscordaccore.dll"), ignoreMismatch: true); }
        using var _ = rt;
        long strings = 0;
        var known = File.Exists(KnownPath(p)) ? File.ReadAllLines(KnownPath(p)).Where(l => l.Length >= 8).ToArray() : Array.Empty<string>();
        bool Known(string s)
        {
            var flat = s.Replace('\n', ' ').Replace('\r', ' ');
            return known.Any(k => flat.Contains(k));
        }
        var hits = new List<(string Why, int Score, string Text)>();
        foreach (var o in rt.Heap.EnumerateObjects())
        {
            if (o.Type?.IsString != true) continue;
            strings++;
            string s;
            try { s = o.AsString(2048); }
            catch { continue; }
            if (s == null) continue;
            if (Check(s) is { } c && !Known(s) && reported.Add(s)) hits.Add((c.Why, c.Score, s));
        }
        Log.Write($"memory scan: {strings} strings, {hits.Count} new hits, {sw.Elapsed.TotalSeconds:F0}s");
        if (hits.Count == 0) return;
        hits.Sort((x, y) => y.Score - x.Score);
        foreach (var (why, _, text) in hits) Log.Write($"memory hit {why}: {Short(text, 300)}");
        if (hits[0].Score == 0) return;
        Runtime.AddEvent(p, "fakesteam", null, Short(hits[0].Text, 200));
        if (alerted) return;
        alerted = true;
        var quote = Short(hits[0].Text, 120);
        var notice = Lang.T("游戏里出现了冒充 Steam 的内容：\n\n「" + quote + "」\n\n"
            + "这不是 Steam 发出的，是某个 mod 冒充的。不要打开里面的网址，也不要输入账号、密码或验证码。\n\n"
            + "守卫查不出是哪个 mod。建议退出游戏，先取消订阅最近新加或更新的 mod，再用杀毒软件扫描一次。",
            "Something pretending to be Steam appeared in the game:\n\n“" + quote + "”\n\n"
            + "This was not sent by Steam; a mod is pretending to be Steam. Do not open its links or enter your account name, password, or verification code.\n\n"
            + "The guard cannot tell which mod showed it. Quit the game, unsubscribe from mods you recently added or updated, and scan your computer with antivirus software.",
            "В игре появилось сообщение, выдающее себя за Steam:\n\n«" + quote + "»\n\n"
            + "Это сообщение отправлено не Steam — мод притворяется Steam. Не открывайте ссылки и не вводите имя учётной записи, пароль или код подтверждения.\n\n"
            + "Защитник не может определить, какой мод показал сообщение. Выйдите из игры, отпишитесь от недавно добавленных или обновлённых модов и проверьте компьютер антивирусом.",
            "ゲーム内にSteamになりすました内容が表示されました：\n\n「" + quote + "」\n\n"
            + "これはSteamが送ったものではなく、ModがSteamになりすましています。リンクを開いたり、アカウント名、パスワード、確認コードを入力したりしないでください。\n\n"
            + "GuardはどのModが表示したか特定できません。ゲームを終了し、最近追加または更新したModの登録を解除して、ウイルス対策ソフトでPCを確認してください。");
        Notifier.Alert(notice, "游戏里出现了冒充 Steam 的内容：" + quote);
    }

    static string Short(string s, int n) => (s.Length <= n ? s : s[..n] + "…").Replace('\n', ' ').Replace('\r', ' ');
}
