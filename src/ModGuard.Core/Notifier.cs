using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ModGuard;

// Plain-language Windows dialogs shown before the game window appears, only when something new happened.
public static class Notifier
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

    const uint YesNo = 0x4, IconWarning = 0x30, IconInfo = 0x40, DefaultNo = 0x100, SetForeground = 0x10000, TopMost = 0x40000;
    const int IdYes = 6;
    static string Title => Edition.Current.Title;
    const int MaxListed = 10;

    static string Plain(string rule) => rule switch
    {
        "network" => Lang.T("会连接网络", "Connects to the internet", "Подключается к интернету", "インターネットに接続する"),
        "process" => Lang.T("会在游戏外运行别的程序", "Runs other programs outside the game", "Запускает другие программы вне игры", "ゲーム外で別のプログラムを実行する"),
        "url" => Lang.T("会打开网页或别的程序", "Opens websites or other programs", "Открывает сайты или другие программы", "Webサイトや別のプログラムを開く"),
        "native" => Lang.T("带有守卫看不懂的系统程序", "Contains a system program the guard cannot check", "Содержит системную программу, которую защитник не может проверить", "Guardが確認できないシステムプログラムを含む"),
        "memload" => Lang.T("会加载藏起来的程序", "Loads a hidden program", "Загружает скрытую программу", "隠されたプログラムを読み込む"),
        "dyncode" => Lang.T("会联网并在运行时生成新代码", "Connects to the internet and creates new code while running", "Подключается к интернету и создаёт новый код во время работы", "インターネットに接続し、実行中に新しいコードを作る"),
        "workshop" => Lang.T("会改动你的创意工坊订阅", "Changes your Workshop subscriptions", "Меняет ваши подписки в Мастерской", "ワークショップの登録を変更する"),
        "script" => Lang.T("带有系统命令", "Contains system commands", "Содержит системные команды", "システムコマンドを含む"),
        "unparsable" => Lang.T("守卫检查不了它的文件", "The guard cannot check its files", "Защитник не может проверить его файлы", "Guardがファイルを確認できない"),
        "obfuscation" => Lang.T("把自己的代码藏了起来", "Hides its code", "Скрывает свой код", "コードを隠している"),
        "payload" => Lang.T("藏着别的程序", "Contains another program", "Содержит другую программу", "別のプログラムを含む"),
        "blob" => Lang.T("藏着看不懂的加密数据", "Contains data the guard cannot read", "Содержит данные, которые защитник не может прочитать", "Guardが読み取れないデータを含む"),
        "sysdir" => Lang.T("会往系统文件夹里写东西", "Writes files to system folders", "Записывает файлы в системные папки", "システムフォルダーにファイルを書き込む"),
        "persistence" => Lang.T("会让程序开机自动运行", "Makes a program start when Windows starts", "Добавляет программу в автозапуск Windows", "Windowsの起動時にプログラムを実行する"),
        "duplicate" => Lang.T("有别的 mod 用了和它一样的身份，可能是冒充", "Another mod uses the same identity; one may be pretending to be the other", "У другого мода такое же имя; один может выдавать себя за другой", "別のModが同じ識別名を使っている。なりすましの可能性がある"),
        "impersonate" => Lang.T("冒充官方内容", "Pretends to be official content", "Выдаёт себя за официальный контент", "公式コンテンツになりすましている"),
        _ => Lang.T("有游戏以外的行为", "Does things outside the game", "Делает что-то вне игры", "ゲーム外の動作をする"),
    };

    // An edition-specific answer variable can suppress windows during tests.
    static bool Ask(string text, uint icon, string logText)
    {
        Log.Write("window: " + logText.Replace("\n", " | "));
        var auto = TestSwitches.Get("ANSWER");
        if (auto != null) return auto.Equals("yes", StringComparison.OrdinalIgnoreCase);
        return MessageBoxW(IntPtr.Zero, text, Title, YesNo | icon | DefaultNo | SetForeground | TopMost) == IdYes;
    }

    public static bool Confirm(string text, string logText) => Ask(text, IconWarning, logText);

    public static void Alert(string text, string logText)
    {
        Log.Write("alert: " + logText.Replace("\n", " | "));
        if (TestSwitches.Get("ANSWER") != null) return;
        MessageBoxW(IntPtr.Zero, text, Title, IconWarning | SetForeground | TopMost);
    }

    public static List<string> Rules(ModReport m) =>
        m.Judged.SelectMany(j => j.Effective).Select(f => f.Rule).Where(r => !Scanner.InfoRules.Contains(r)).Distinct().ToList();

    public static string Why(ModReport m) =>
        string.Join(Lang.T("、", ", ", ", ", "、"), Rules(m).Select(Plain).Distinct());

    public static List<string> ChangeLines(TrustChange c)
    {
        var lines = new List<string>();
        if (c == null) return lines;
        var ruleOrder = new[] { "network", "process", "url", "memload", "dyncode", "workshop", "sysdir", "persistence", "inject", "com", "wmi", "powershell" };
        var visibleRules = new HashSet<string>(ruleOrder, StringComparer.Ordinal);
        if (c.HasProfile && c.ChangedPercent.HasValue)
            lines.Add(c.ChangedPercent.Value == 0
                ? Lang.T("这次更新几乎没改代码（不到 1%）", "This update barely changed its code (under 1%)",
                    "Это обновление почти не изменило код (менее 1%)", "今回の更新でコードはほとんど変わっていません（1%未満）")
                : Lang.T($"这次更新改了全部代码的约 {c.ChangedPercent.Value}%",
                    $"This update changed about {c.ChangedPercent.Value}% of its code",
                    $"В этом обновлении изменилось около {c.ChangedPercent.Value}% всего кода",
                    $"今回の更新でコード全体の約{c.ChangedPercent.Value}%が変わりました"));

        foreach (var rule in ruleOrder)
        {
            var r = c.Rules.FirstOrDefault(r => r.Rule == rule && (r.Now > 0 || r.Before > 0));
            if (r == null) continue;
            if (!c.HasProfile)
            {
                lines.Add(Lang.T($"{Plain(r.Rule)}：现在 {r.Now} 处",
                    $"{Plain(r.Rule)}: {r.Now} place(s) now",
                    $"{Plain(r.Rule)}: сейчас {r.Now}",
                    $"{Plain(r.Rule)}：現在 {r.Now} 件"));
                continue;
            }

            int before = r.Before ?? 0;
            var zh = new List<string>();
            var en = new List<string>();
            var ru = new List<string>();
            var ja = new List<string>();
            if (r.Changed > 0)
            {
                zh.Add($"改了 {r.Changed} 处"); en.Add($"{r.Changed} changed"); ru.Add($"изменено {r.Changed}"); ja.Add($"変更 {r.Changed} 件");
            }
            if (r.Added > 0)
            {
                zh.Add($"新增 {r.Added} 处"); en.Add($"{r.Added} new"); ru.Add($"добавлено {r.Added}"); ja.Add($"追加 {r.Added} 件");
            }
            if (r.Removed > 0)
            {
                zh.Add($"去掉 {r.Removed} 处"); en.Add($"{r.Removed} removed"); ru.Add($"удалено {r.Removed}"); ja.Add($"削除 {r.Removed} 件");
            }
            string zhExtra = zh.Count == 0 ? "" : $"（{string.Join("，", zh)}）";
            string enExtra = en.Count == 0 ? "" : $" ({string.Join(", ", en)})";
            string ruExtra = ru.Count == 0 ? "" : $" ({string.Join(", ", ru)})";
            string jaExtra = ja.Count == 0 ? "" : $"（{string.Join("、", ja)}）";
            lines.Add(Lang.T($"{Plain(r.Rule)}：信任时 {before} 处，现在 {r.Now} 处{zhExtra}",
                $"{Plain(r.Rule)}: {before} place(s) when trusted, {r.Now} now{enExtra}",
                $"{Plain(r.Rule)}: {before} при доверии, сейчас {r.Now}{ruExtra}",
                $"{Plain(r.Rule)}：信頼時 {before} 件、現在 {r.Now} 件{jaExtra}"));
        }
        if (c.HasProfile)
        {
            var hiddenRules = c.Rules.Where(r => !visibleRules.Contains(r.Rule)).ToList();
            int changed = hiddenRules.Sum(r => r.Changed);
            int added = hiddenRules.Sum(r => r.Added);
            int removed = hiddenRules.Sum(r => r.Removed);
            var zh = new List<string>();
            var en = new List<string>();
            var ru = new List<string>();
            var ja = new List<string>();
            if (changed > 0)
            {
                zh.Add($"改了 {changed} 处"); en.Add($"{changed} changed"); ru.Add($"изменено {changed}"); ja.Add($"変更 {changed} 件");
            }
            if (added > 0)
            {
                zh.Add($"新增 {added} 处"); en.Add($"{added} new"); ru.Add($"добавлено {added}"); ja.Add($"追加 {added} 件");
            }
            if (removed > 0)
            {
                zh.Add($"去掉 {removed} 处"); en.Add($"{removed} removed"); ru.Add($"удалено {removed}"); ja.Add($"削除 {removed} 件");
            }
            if (changed + added + removed > 0)
                lines.Add(Lang.T($"其他可疑的地方：{string.Join("，", zh)}",
                    $"Other suspicious parts: {string.Join(", ", en)}",
                    $"Другие подозрительные части: {string.Join(", ", ru)}",
                    $"その他の不審な箇所：{string.Join("、", ja)}"));
        }
        if (c.RelatedChanged + c.RelatedAdded > 0)
        {
            var zh = new List<string>();
            var en = new List<string>();
            var ru = new List<string>();
            var ja = new List<string>();
            if (c.RelatedChanged > 0)
            {
                zh.Add($"改了 {c.RelatedChanged} 处"); en.Add($"{c.RelatedChanged} changed"); ru.Add($"изменено {c.RelatedChanged}"); ja.Add($"変更 {c.RelatedChanged} 件");
            }
            if (c.RelatedAdded > 0)
            {
                zh.Add($"新增 {c.RelatedAdded} 处"); en.Add($"{c.RelatedAdded} new"); ru.Add($"добавлено {c.RelatedAdded}"); ja.Add($"追加 {c.RelatedAdded} 件");
            }
            lines.Add(Lang.T($"调用这些功能的代码：{string.Join("，", zh)}",
                $"Code that uses these: {string.Join(", ", en)}",
                $"Код, который их использует: {string.Join(", ", ru)}",
                $"これらを使うコード：{string.Join("、", ja)}"));
        }
        var newRules = c.NewRules.Select(Plain).Distinct().ToList();
        if (newRules.Count > 0)
        {
            var rules = string.Join(Lang.T("、", ", ", ", ", "、"), newRules);
            lines.Add(Lang.T($"多了信任时没有的能力：{rules}", $"New since you trusted it: {rules}",
                $"Новые возможности с момента доверия: {rules}", $"信頼した時になかった機能：{rules}"));
        }
        if (c.NewHosts.Count > 0)
        {
            var hosts = c.NewHosts.Take(5).ToList();
            int more = c.NewHosts.Count - hosts.Count;
            lines.Add(Lang.T($"新增的网址：{string.Join("、", hosts)}{(more > 0 ? $"等 {more} 个" : "")}",
                $"New web addresses: {string.Join(", ", hosts)}{(more > 0 ? $", and {more} more" : "")}",
                $"Новые веб-адреса: {string.Join(", ", hosts)}{(more > 0 ? $", ещё {more}" : "")}",
                $"新しいWebアドレス：{string.Join("、", hosts)}{(more > 0 ? $"、ほか {more} 件" : "")}"));
        }
        if (c.AddedFiles.Count > 0)
            lines.Add(Lang.T($"多了 {c.AddedFiles.Count} 个程序文件：{string.Join("、", c.AddedFiles.Take(3))}",
                $"{c.AddedFiles.Count} program file(s) added: {string.Join(", ", c.AddedFiles.Take(3))}",
                $"Добавлено файлов программы: {c.AddedFiles.Count} ({string.Join(", ", c.AddedFiles.Take(3))})",
                $"プログラムファイルを {c.AddedFiles.Count} 個追加：{string.Join("、", c.AddedFiles.Take(3))}"));
        if (c.RemovedFiles.Count > 0)
            lines.Add(Lang.T($"少了 {c.RemovedFiles.Count} 个程序文件：{string.Join("、", c.RemovedFiles.Take(3))}",
                $"{c.RemovedFiles.Count} program file(s) removed: {string.Join(", ", c.RemovedFiles.Take(3))}",
                $"Удалено файлов программы: {c.RemovedFiles.Count} ({string.Join(", ", c.RemovedFiles.Take(3))})",
                $"プログラムファイルを {c.RemovedFiles.Count} 個削除：{string.Join("、", c.RemovedFiles.Take(3))}"));
        if (c.ResidueNow && c.Level != "red")
            lines.Add(Lang.T("有些可疑的地方没法逐处比较", "Some suspicious parts can't be compared one by one",
                "Некоторые подозрительные части нельзя сравнить по отдельности",
                "一部の不審な箇所は個別に比較できません"));
        return lines;
    }

    public static string ChangeVerdict(TrustChange c) => (c?.Level) switch
    {
        "green" => Lang.T("建议：可疑的部分没有变化。如果你还需要它，可以重新信任。",
            "Advice: the suspicious parts did not change. If you still need it, you can trust it again.",
            "Совет: подозрительные части не изменились. Если мод вам нужен, ему можно снова доверять.",
            "おすすめ：不審な部分に変化はありません。必要であれば、もう一度信頼できます。"),
        "yellow" when c.Rules.All(r => r.Changed == 0 && r.Added == 0) && c.RelatedChanged == 0 && c.RelatedAdded == 0 =>
            Lang.T("建议：能比较的可疑部分没有变化，但有些地方没法逐处比较。了解这次更新的话可以重新信任，拿不准就先保持关闭。",
            "Advice: the suspicious parts that can be compared did not change, but some cannot be compared. Trust it again if you know what this update did; if unsure, leave it off.",
            "Совет: подозрительные части, которые можно сравнить, не изменились, но некоторые сравнить нельзя. Доверяйте моду снова, только если знаете, что изменилось; если сомневаетесь, оставьте его выключенным.",
            "おすすめ：比較できる不審な部分に変化はありませんが、比較できない部分があります。更新内容が分かる場合は再び信頼し、迷ったらオフのままにしてください。"),
        "yellow" => Lang.T("建议：可疑的部分有改动，但没有新的能力。了解这次更新的话可以重新信任，拿不准就先保持关闭。",
            "Advice: the suspicious parts changed, but it gained no new abilities. Trust it again if you know what this update did; if unsure, leave it off.",
            "Совет: подозрительные части изменились, но новых возможностей не появилось. Доверяйте моду снова, только если знаете, что изменилось; если сомневаетесь, оставьте его выключенным.",
            "おすすめ：不審な部分に変更がありますが、新しい機能は増えていません。更新内容が分かる場合は再び信頼し、迷ったらオフのままにしてください。"),
        "red" => Lang.T("建议：它多了信任时没有的能力或网址，先别信任。",
            "Advice: it gained abilities or web addresses it did not have when you trusted it. Do not trust it for now.",
            "Совет: появились возможности или веб-адреса, которых не было, когда вы доверяли моду. Пока не доверяйте ему.",
            "おすすめ：信頼した時になかった機能やWebアドレスが増えています。今は信頼しないでください。"),
        _ => Lang.T("没有信任时的记录，没法对比，只能看现在的情况。",
            "There is no record from when you trusted it, so only its current state is shown.",
            "Нет записи о том, каким мод был при доверии, поэтому показано только его текущее состояние.",
            "信頼した時の記録がないため、現在の状態のみ表示します。"),
    };

    static void AppendTrustChanges(StringBuilder sb, IEnumerable<string> ids, RunReport rr, Func<string, string> name, bool pointer)
    {
        var all = ids.Distinct(StringComparer.OrdinalIgnoreCase).Where(rr.TrustChanges.ContainsKey).ToList();
        if (all.Count == 0) return;
        sb.AppendLine().AppendLine(Lang.T($"其中 {all.Count} 个是你信任过、这次更新后信任失效的：",
            $"{all.Count} of them were trusted by you, but this update voided that trust:",
            $"После обновления доверие было отозвано для {all.Count} модов:",
            $"このうち {all.Count} 個は以前信頼していましたが、今回の更新で信頼が無効になりました："));
        foreach (var id in all.Take(3))
        {
            var change = rr.TrustChanges[id];
            sb.Append("• ").AppendLine(name(id));
            foreach (var line in ChangeLines(change)) sb.Append("  ").AppendLine(line);
            sb.Append("  ").AppendLine(ChangeVerdict(change));
        }
        if (all.Count > 3)
            sb.AppendLine(Lang.T($"……还有 {all.Count - 3} 个", $"…and {all.Count - 3} more",
                $"Ещё модов: {all.Count - 3}", $"…ほか {all.Count - 3} 件"));
        if (pointer)
            sb.AppendLine().Append(Lang.T($"可以在“{PagePlace}”里查看详情并重新信任。",
                $"See details and trust it again in {PagePlace}.",
                $"Подробнее и снова доверять модам можно в разделе «{PagePlace}».",
                $"「{PagePlace}」で詳細を確認し、もう一度信頼できます。"));
    }

    static void List(StringBuilder sb, IEnumerable<string> lines)
    {
        var all = lines.ToList();
        foreach (var l in all.Take(MaxListed)) sb.Append("• ").AppendLine(l);
        if (all.Count > MaxListed) sb.AppendLine(Lang.T($"……还有 {all.Count - MaxListed} 个", $"…and {all.Count - MaxListed} more", $"Ещё модов: {all.Count - MaxListed}", $"…ほか {all.Count - MaxListed} 件"));
    }

    // With the game page available, this only says where to find it.
    public static string PagePlace => Edition.Current.PagePlace;

    static void ShowPointer(RunReport rr) =>
        Alert(PointerText(rr), "守卫在游戏页面列出了需要你查看的 mod。");

    public static string PointerText(RunReport rr)
    {
        var byId = rr.Mods.Concat(rr.Earlier).GroupBy(m => m.Mod.PackageId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        string Name(string id) => byId.TryGetValue(id, out var m) ? m.Mod.Name : id;
        var own = rr.Disabled.Count(id => !rr.Reasons.TryGetValue(id, out var r) || !r.StartsWith("depends:"));
        var deps = rr.Disabled.Count - own;
        var sb = new StringBuilder();
        if (rr.Recovery != null) sb.AppendLine(rr.Recovery + "。").AppendLine();
        if (own > 0)
            sb.AppendLine(Lang.T($"守卫这次关掉了 {own} 个可能有危险的 mod" + (deps > 0 ? $"，还有 {deps} 个依赖它们的 mod 也一起关掉了。" : "。"),
                $"The guard turned off {own} possibly dangerous mod(s)" + (deps > 0 ? $", along with {deps} mod(s) that depend on them." : "."),
                $"Отключено модов: {own}" + (deps > 0 ? $". Также отключено зависимых модов: {deps}." : "."),
                $"Guardが危険な可能性のあるModを{own}個オフにしました" + (deps > 0 ? $"。依存するModも{deps}個オフにしました。" : "。"))).AppendLine();
        if (own > 0) AppendTrustChanges(sb, rr.Disabled, rr, Name, pointer: false);
        if (rr.Advanced && rr.Deferred.Count > 0)
        {
            sb.AppendLine(Lang.T($"另有 {rr.Deferred.Count} 个很多 mod 都依赖的 mod 也有可疑的地方。这一局先照常加载，需要你决定信不信任它们。",
                $"Some of the {rr.Deferred.Count} mods used by many others also look unusual. They will load this time; you can decide whether to trust them.",
                $"Есть модов с подозрительным поведением, от которых зависят другие: {rr.Deferred.Count}. Сейчас они загрузятся, а вы сможете решить, доверять ли им.",
                $"多くのModが使うModにも不審な点があります（{rr.Deferred.Count}個）。今回は読み込み、信頼するかどうかを選べます。")).AppendLine();
            AppendTrustChanges(sb, rr.Deferred, rr, Name, pointer: false);
        }
        sb.AppendLine().Append(Lang.T($"进入游戏后，打开“{PagePlace}”，可以看到原因，并决定要不要重新打开。",
            $"After the game starts, open “{PagePlace}” to see why and choose whether to turn them back on.",
            $"После запуска игры откройте «{PagePlace}», чтобы узнать причины и решить, включать ли моды снова.",
            $"ゲーム起動後、「{PagePlace}」を開くと理由を確認し、再び有効にするか選べます。"));
        return sb.ToString();
    }

    // Normal mode asks nothing: at most one window, and only when this start turned mods off.
    public static void Show(GamePaths p, RunReport rr)
    {
        if (Host.Game.HasGamePage(rr))
        {
            if (rr.Disabled.Count > 0 || (rr.Advanced && rr.Deferred.Count > 0) || rr.Recovery != null) ShowPointer(rr);
            return;
        }
        var byId = rr.Mods.GroupBy(m => m.Mod.PackageId).ToDictionary(g => g.Key, g => g.First());
        string Name(string id) => byId.TryGetValue(id, out var m) ? m.Mod.Name : id;

        if (rr.Advanced && rr.Deferred.Count > 0)
        {
            var sb = new StringBuilder();
            sb.AppendLine(Lang.T("下面这些 mod 被很多其他 mod 依赖，守卫发现它们会做游戏以外的事：",
                "These mods are used by many others, but the guard found they do things outside the game:",
                "Эти моды нужны многим другим, но защитник обнаружил, что они делают что-то вне игры:",
                "次のModは多くのModに使われていますが、Guardがゲーム外の動作を見つけました：")).AppendLine();
            List(sb, rr.Deferred.Select(id => $"{Name(id)}：{Why(byId[id])}"));
            AppendTrustChanges(sb, rr.Deferred, rr, Name, pointer: true);
            sb.AppendLine().AppendLine(Lang.T("直接关掉它们，依赖它们的很多 mod 也会出错，所以这一局先照常加载。",
                "Turning them off could break many mods that depend on them, so they will load this time.",
                "Если отключить их, могут перестать работать многие зависимые моды, поэтому сейчас они загрузятся.",
                "オフにすると依存している多くのModが動かなくなるため、今回は読み込みます。"));
            sb.AppendLine().AppendLine(Lang.T("它们在创意工坊都有 1000 人以上订阅。使用人数多只说明受欢迎，不代表安全：作者的账号可能被盗，坏人也可能往热门 mod 的更新里加入恶意内容。",
                "Each has over 1,000 Workshop subscribers. Popularity does not mean safety: an author's account could be stolen, or harmful changes could be added to a popular mod.",
                "У каждого более 1000 подписчиков в Мастерской. Популярность не означает безопасность: аккаунт автора могут украсть или добавить вредоносные изменения в популярный мод.",
                "それぞれワークショップで1000人以上が登録しています。人気でも安全とは限りません。作者のアカウントが盗まれたり、人気Modに悪い変更が加えられたりすることがあります。"));
            sb.AppendLine().AppendLine(Lang.T("信任它们吗？", "Do you trust these mods?", "Доверяете ли вы этим модам?", "これらのModを信頼しますか？"));
            sb.AppendLine(Lang.T("点“是”：信任，以后不再问（它们更新后会重新问你）", "Choose “Yes” to trust them. You will be asked again after an update.", "Нажмите «Да», чтобы доверять им. После обновления вопрос появится снова.", "「はい」を選ぶと信頼し、更新後にもう一度確認します。"));
            sb.Append(Lang.T("点“否”：先不决定，下次启动再问", "Choose “No” to decide later; you will be asked next time.", "Нажмите «Нет», чтобы решить позже. Вопрос появится при следующем запуске.", "「いいえ」を選ぶと保留し、次回起動時に確認します。"));
            if (Ask(sb.ToString(), IconWarning, "下面这些 mod 需要你确认是否信任。"))
            {
                foreach (var id in rr.Deferred) Enforcer.AddAllow(p, byId[id]);
                Log.Write($"user trusted {rr.Deferred.Count} core libraries"); File.Delete(Path.Combine(p.GuardDir, "confirm-pending.txt"));
            }
        }

        if (rr.Disabled.Count > 0 || rr.Recovery != null)
        {
            var sb = new StringBuilder();
            if (rr.Recovery != null) sb.AppendLine(rr.Recovery + "。").AppendLine();
            if (rr.Disabled.Count > 0)
            {
                var own = rr.Disabled.Where(id => !rr.Reasons.TryGetValue(id, out var r) || !r.StartsWith("depends:")).ToList();
                var deps = rr.Disabled.Except(own).ToList();
                sb.AppendLine(Lang.T($"守卫这次关掉了 {rr.Disabled.Count} 个 mod，因为它们会做游戏以外的事：",
                    $"The guard turned off {rr.Disabled.Count} mod(s) because they do things outside the game:",
                    $"Отключено модов: {rr.Disabled.Count}. Они делают что-то вне игры:",
                    $"ゲーム外の動作が見つかったため、Guardが{rr.Disabled.Count}個のModをオフにしました：")).AppendLine();
                List(sb, own.Select(id => byId.TryGetValue(id, out var m) ? $"{m.Mod.Name}：{Why(m)}" : id));
                AppendTrustChanges(sb, rr.Disabled, rr, Name, pointer: true);
                if (deps.Count > 0)
                    sb.AppendLine().AppendLine(Lang.T($"另外 {deps.Count} 个 mod 依赖上面这些 mod，不关掉会出错，也一起关掉了。",
                        $"Another {deps.Count} mod(s) depend on these and could break, so they were turned off too.",
                        $"Также отключено зависимых модов: {deps.Count}. Без этого они могут работать неправильно.",
                        $"依存するModも{deps.Count}個あります。動作に問題が起きるため、一緒にオフにしました。"));
                if (own.Any(id => byId.TryGetValue(id, out var m) && Enforcer.IdentityIssue(m)))
                    sb.AppendLine().AppendLine(Lang.T("有 mod 被别的 mod 冒充了身份。请到创意工坊取消订阅你不认识的那个（位置在详细说明里），之后守卫会照常检查原来那个。",
                        "One mod is pretending to be another. Unsubscribe from the one you do not recognize in the Workshop (its location is in the details). The guard will keep checking the original.",
                        "Один мод выдаёт себя за другой. Отпишитесь в Мастерской от того, который вы не узнаёте (его расположение указано в подробностях). Защитник продолжит проверять настоящий мод.",
                        "別のModになりすましたModがあります。ワークショップで見覚えのない方の登録を解除してください（場所は詳細に表示されます）。Guardは元のModを引き続き確認します。"));
            }
            if (!rr.Advanced)
            {
                Alert(sb.ToString().TrimEnd(), "守卫关闭了可能有危险的 mod。");
                return;
            }
            sb.AppendLine().Append(Lang.T("要查看详细说明吗？", "Would you like to see the details?", "Показать подробности?", "詳細を表示しますか？"));
            if (Ask(sb.ToString(), IconInfo, "要查看详细说明吗？"))
            {
                if (TestSwitches.Get("ANSWER") == null)
                    try { Process.Start(new ProcessStartInfo(Path.Combine(p.GuardDir, "report.txt")) { UseShellExecute = true }); }
                catch (Exception e) { Log.Write("open report failed: " + e.Message); }
            }
        }
    }
}
