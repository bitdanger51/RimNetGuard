using RimWorld;
using UnityEngine;
using Verse;
using ModGuard;
using RimNetGuard;
using Log = ModGuard.Log;

namespace RimNetGuard.Ui;

// The short report for players: what was turned off, in plain words, with one clear choice per mod. Choices are saved
// when the window closes and take effect at the next start (the guard puts reopened mods back in their old place).
sealed class SafetyPage
{
    enum Risk { Clean, Medium, High, Identity }

    sealed class Item
    {
        public ModReport Report;
        public string Id, Name, Why;
        public Risk Risk;
        public bool Impersonates;
        public readonly List<string> DepIds = new(), DepNames = new();
        public bool Reopen, Allowed;
        public float Height = 140f;
    }

    // Mods that keep loading. Ask (advanced mode, core libraries): 0 = decide later, 1 = trust, 2 = do not trust.
    // Otherwise (normal mode, only unusual): 0 = keep using, 2 = turn off at the next start.
    sealed class Lib
    {
        public ModReport Report;
        public string Id, Name, Why;
        public bool Ask;
        public int Choice;
        public bool Allowed;
        public float Height = 140f;
    }

    // A line of allow.txt. Revoke removes it when the window closes; choosing "keep" again writes the same files back.
    sealed class Trusted
    {
        public string Id, Name, State;
        public Color Color;
        public HashSet<string> Hashes;
        public bool Revoke, Removed;
        public float Height = 100f;
    }

    static readonly HashSet<string> HighRules = new() { "process", "memload", "dyncode", "payload", "persistence", "sysdir", "workshop", "obfuscation" };
    static readonly Color Red = new(0.95f, 0.4f, 0.35f), Yellow = new(0.95f, 0.8f, 0.35f), Green = new(0.5f, 0.85f, 0.5f), Gray = new(0.72f, 0.72f, 0.72f);
    const int MaxDepNames = 5;

    List<Item> items;
    List<Lib> libs;
    List<Trusted> trusted;
    bool built, dirty;
    // "advanced" or "normal" when the player picked the other mode; it is switched after the game closes.
    string switchTo;
    // Advanced mode: the Workshop mod brought another guard build; installing it needs the player's yes.
    bool guardUpdate;
    bool pendingTrust;
    float modeHeight = 140f;
    Vector2 scroll;
    float viewHeight = 600f;

    static RunReport R => GuardRunner.Last;
    static GamePaths P => GuardRunner.LastPaths;
    static string Norm(string id) => ModResolver.Normalize(id.Trim().ToLowerInvariant());
    static string TrustChangeNote => Lang.T("你信任过它，这次更新后信任失效了，变化见下方“你信任过的 mod”。",
        "You trusted this mod before, but the update voided that trust. See the changes below under “Mods you trust.”",
        "Вы доверяли этому моду, но после обновления доверие утратило силу. Изменения приведены ниже в разделе «Моды, которым вы доверяете».",
        "以前はこのModを信頼していましたが、更新により信頼が無効になりました。変更内容は下の「信頼しているMod」をご覧ください。");

    void Build()
    {
        if (built) return;
        built = true;
        var byId = new Dictionary<string, ModReport>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in R.Mods.Concat(R.Earlier)) byId.TryAdd(Norm(m.Mod.PackageId), m);
        var reasons = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in R.EarlierReasons) reasons[Norm(kv.Key)] = kv.Value;
        foreach (var kv in R.Reasons) reasons[Norm(kv.Key)] = kv.Value;
        bool IsDep(string id) => reasons.TryGetValue(id, out var r) && r.StartsWith("depends:", StringComparison.Ordinal);
        string Root(string id)
        {
            for (int i = 0; i < 50 && IsDep(id); i++) id = Norm(reasons[id].Substring("depends:".Length));
            return id;
        }
        var closed = R.Disabled.Concat(R.Earlier.Select(m => m.Mod.PackageId)).Select(Norm).Distinct().ToList();
        var restore = Enforcer.ReadList(P, Enforcer.RestoreList);

        items = new();
        foreach (var id in closed.Where(id => !IsDep(id)))
        {
            if (!byId.TryGetValue(id, out var m)) continue;
            var rules = Notifier.Rules(m);
            var risk = Enforcer.IdentityIssue(m) ? Risk.Identity
                : rules.Count == 0 ? Risk.Clean
                : rules.Any(HighRules.Contains) ? Risk.High : Risk.Medium;
            items.Add(new Item
            {
                Report = m, Id = id, Name = m.Mod.Name ?? id, Why = Notifier.Why(m), Risk = risk,
                Impersonates = rules.Contains("impersonate") && m.Mod.Dirs.Count == 1,
                Reopen = risk != Risk.Identity && restore.Contains(id),
            });
        }
        var byRoot = items.ToDictionary(i => i.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var id in closed.Where(IsDep))
            if (byRoot.TryGetValue(Root(id), out var it))
            {
                it.DepIds.Add(id);
                it.DepNames.Add(byId.TryGetValue(id, out var m) ? m.Mod.Name : id);
            }
        items = items.OrderByDescending(i => i.Risk).ThenBy(i => i.Name).ToList();

        var kept = R.Advanced ? R.Deferred : R.Deferred.Concat(R.Flagged);
        libs = kept.Select(Norm).Where(byId.ContainsKey).Distinct()
            .Select(id => new Lib { Report = byId[id], Id = id, Name = byId[id].Mod.Name ?? id, Why = Notifier.Why(byId[id]), Ask = R.Advanced })
            .OrderBy(l => l.Name).ToList();

        trusted = new();
        foreach (var (id, hashes) in Enforcer.LoadAllow(P))
        {
            byId.TryGetValue(Norm(id), out var m);
            var t = new Trusted { Id = id, Name = m?.Mod.Name ?? id, Hashes = hashes };
            if (m == null) (t.State, t.Color) = (Lang.T("现在没有启用它。", "It is not currently enabled.", "Сейчас мод не включён.", "現在有効ではありません。"), Gray);
            else if (!m.Suspicious) (t.State, t.Color) = (Lang.T("现在没有发现它做游戏以外的事，不需要信任也会照常加载。", "It is not doing anything outside the game, so it will load without needing your trust.", "Мод не делает ничего вне игры и загрузится без подтверждения доверия.", "ゲーム外の動作は見つかっていないため、信頼しなくても読み込まれます。"), Green);
            else if (hashes.SetEquals(m.Files.Where(f => f.Scan.Kind != "text").Select(f => f.Scan.Sha)))
                (t.State, t.Color) = (Lang.T("守卫发现它" + Notifier.Why(m) + "。因为你信任它，而且它的文件没变，所以照常加载。它要打开网页、文件夹、文档或者自带的程序时，守卫会替它打开。",
                    "The guard found that it " + Notifier.Why(m) + ". You trust it and its files have not changed, so it will load. The guard will open websites, folders, documents, or included programs for it.",
                    "Защитник обнаружил, что мод " + Notifier.Why(m) + ". Вы доверяете ему, и его файлы не менялись, поэтому он загрузится. Защитник будет открывать для него сайты, папки, документы и встроенные программы.",
                    "Guardは「" + Notifier.Why(m) + "」ことを確認しました。信頼済みでファイルも変わっていないため読み込みます。Webサイト、フォルダー、文書、同梱プログラムを開く操作はGuardが行います。"), Yellow);
            else (t.State, t.Color) = (Lang.T("它更新过，之前的信任已经失效，守卫这次重新检查了它。", "It was updated, so your previous trust no longer applies. The guard checked it again this time.", "Мод обновился, поэтому прежнее доверие больше не действует. Защитник проверил его снова.", "更新されたため、以前の信頼は無効になりました。Guardが今回再確認しました。"), Gray);
            trusted.Add(t);
        }
        trusted = trusted.OrderBy(t => t.Name).ToList();
        guardUpdate = R.Advanced && R.SelfDir != null && GuardRunner.GuardUpdateIn(R.SelfDir);
        pendingTrust = Enforcer.PendingTrust(P).Count > 0;
    }

    public void Save()
    {
        if (!built || !dirty || P == null) return;
        try
        {
            var restore = Enforcer.ReadList(P, Enforcer.RestoreList);
            var distrust = Enforcer.ReadList(P, Enforcer.DistrustList);
            foreach (var t in trusted)
            {
                if (t.Revoke && !t.Removed) { Enforcer.RemoveAllow(P, t.Id); t.Removed = true; }
                else if (!t.Revoke && t.Removed) { Enforcer.AddAllow(P, t.Id, t.Hashes); t.Removed = false; }
            }
            foreach (var it in items)
            {
                var ids = it.DepIds.Prepend(it.Id).ToList();
                if (it.Reopen && it.Risk != Risk.Identity)
                {
                    Enforcer.AddAllow(P, it.Report);
                    it.Allowed = true;
                    restore.UnionWith(ids);
                    distrust.Remove(it.Id);
                }
                else
                {
                    if (it.Allowed) { Enforcer.RemoveAllow(P, it.Report.Mod.PackageId); it.Allowed = false; }
                    restore.ExceptWith(ids);
                }
            }
            foreach (var l in libs)
            {
                if (l.Choice == 1)
                {
                    Enforcer.AddAllow(P, l.Report);
                    l.Allowed = true;
                }
                else if (l.Allowed) { Enforcer.RemoveAllow(P, l.Report.Mod.PackageId); l.Allowed = false; }
                if (l.Choice == 2) distrust.Add(l.Id); else distrust.Remove(l.Id);
            }
            Enforcer.WriteList(P, Enforcer.RestoreList, restore);
            Enforcer.WriteList(P, Enforcer.DistrustList, distrust);
            Log.Write($"player choices saved: untrust={string.Join(",", trusted.Where(t => t.Revoke).Select(t => t.Id))} " +
                      $"reopen={string.Join(",", items.Where(i => i.Reopen).Select(i => i.Id))} " +
                      $"trust={string.Join(",", libs.Where(l => l.Choice == 1).Select(l => l.Id))} distrust={string.Join(",", libs.Where(l => l.Choice == 2).Select(l => l.Id))}");
            dirty = false;
        }
        catch (Exception e) { Log.Write("saving player choices failed: " + e); }
        finally
        {
            try { pendingTrust = Enforcer.PendingTrust(P).Count > 0; }
            catch (Exception e) { Log.Write("checking pending trust failed: " + e.Message); }
        }
    }

    public void Draw(Rect inRect)
    {
        Lang.Current = RimWorldLang.FromName(LanguageDatabase.activeLanguage?.folderName);
        if (R == null || P == null) return;
        Build();
        const float footer = 44f;
        var outRect = new Rect(inRect.x, inRect.y, inRect.width, inRect.height - footer - 8f);
        var view = new Rect(0f, 0f, outRect.width - 16f, Math.Max(viewHeight, outRect.height - 1f));
        Widgets.BeginScrollView(outRect, ref scroll, view);
        float y = 0f, w = view.width;
        Header(ref y, w);
        if (libs.Any(l => l.Ask))
        {
            Section(ref y, w, Lang.T("需要你决定：很多 mod 都依赖的 mod", "Your decision: mods used by many others", "Ваше решение: моды, от которых зависят другие", "確認が必要：多くのModが使うMod"));
            Para(ref y, 0f, w, Lang.T("很多 mod 依赖它们，直接关掉会让别的 mod 一起出错，所以这一局先照常加载了。" +
                                      "订阅的人多只说明受欢迎，不代表安全：作者的账号可能被盗，更新里也可能被加进坏东西。",
                                      "Many mods depend on these. Turning them off could break other mods, so they will load this time. " +
                                      "Many subscribers only means they are popular, not safe: an author's account could be stolen or harmful changes could be added.",
                                      "От этих модов зависят другие, поэтому их отключение может навредить другим модам. Сейчас они загрузятся. " +
                                      "Много подписчиков означает лишь популярность, а не безопасность: аккаунт автора могут украсть или добавить вредоносные изменения.",
                                      "多くのModがこれらに依存しているため、オフにすると他のModに問題が起きることがあります。今回は読み込みます。 " +
                                      "登録者が多くても安全とは限りません。作者のアカウントが盗まれたり、悪い変更が加えられたりすることがあります。"), Gray);
            foreach (var l in libs.Where(l => l.Ask)) LibCard(ref y, w, l);
        }
        if (items.Count > 0)
        {
            Section(ref y, w, Lang.T("守卫关掉的 mod", "Mods turned off by the guard", "Отключённые защитником моды", "GuardがオフにしたMod"));
            foreach (var it in items) ItemCard(ref y, w, it);
        }
        if (libs.Any(l => !l.Ask))
        {
            Section(ref y, w, Lang.T("照常加载、可以留意一下的 mod", "Mods still on, but worth a look", "Загруженные моды, на которые стоит обратить внимание", "読み込み中・確認できるMod"));
            Para(ref y, 0f, w, Lang.T("这些 mod 做了些不常见的事，比如打开网页、带着系统程序。很多正常的 mod 也会这样做，所以守卫没有关掉它们，你不用做什么。" +
                                      "其中有些会联网，但被很多 mod 依赖，关掉会让依赖它们的 mod 一起失效，所以也照常加载。" +
                                      "不认识或者不需要的，可以选“下次关掉”。",
                                      "These mods do unusual things, such as opening websites or including system programs. Many normal mods do this, too, so the guard left them on; you do not need to do anything. " +
                                      "Some connect to the internet, but many mods depend on them, so they will load this time. " +
                                      "Choose “Turn off next time” for any you do not know or need.",
                                      "Эти моды делают необычные вещи, например открывают сайты или содержат системные программы. Так поступают и многие обычные моды, поэтому защитник оставил их включёнными. " +
                                      "Некоторые подключаются к интернету, но от них зависят другие моды, поэтому сейчас они загрузятся. " +
                                      "Для незнакомых или ненужных модов выберите «Отключить при следующем запуске».",
                                      "これらのModはWebサイトを開く、システムプログラムを含むなど、珍しい動作をします。正常なModにもよくあるため、Guardはオフにしていません。何もしなくて大丈夫です。 " +
                                      "インターネットに接続するものもありますが、多くのModが依存しているため今回は読み込みます。 " +
                                      "知らない、または不要な場合は「次回オフ」を選んでください。"), Gray);
            foreach (var l in libs.Where(l => !l.Ask)) LibCard(ref y, w, l);
        }
        if (trusted.Count > 0)
        {
            Section(ref y, w, Lang.T("你信任过的 mod", "Mods you trust", "Моды, которым вы доверяете", "信頼しているMod"));
            Para(ref y, 0f, w, Lang.T("这些是你之前点过“重新打开”或“信任它”的 mod。取消信任后，下次启动时守卫会重新检查它，" +
                                      "如果它会做游戏以外的事，就会被关掉。",
                                      "These are mods you chose to turn back on or trust. If you stop trusting one, the guard will check it next time and turn it off if it does things outside the game.",
                                      "Это моды, которые вы решили включить снова или которым доверяете. Если отменить доверие, защитник проверит мод при следующем запуске и отключит его, если он делает что-то вне игры.",
                                      "以前に再び有効にした、または信頼したModです。信頼を取り消すと次回起動時にGuardが確認し、ゲーム外の動作があればオフにします。"), Gray);
            foreach (var t in trusted) TrustedCard(ref y, w, t);
        }
        Section(ref y, w, Lang.T("保护模式", "Protection mode", "Режим защиты", "保護モード"));
        ModeCard(ref y, w);
        Widgets.EndScrollView();
        viewHeight = y + 8f;
        Footer(new Rect(inRect.x, inRect.yMax - footer, inRect.width, footer));
        Text.Font = GameFont.Small;
        Text.Anchor = TextAnchor.UpperLeft;
        GUI.color = Color.white;
    }

    void Header(ref float y, float w)
    {
        foreach (var notice in new[] { GuardRunner.MonitorNotice, GuardRunner.FakeSteamNotice }.Where(n => n != null))
            Banner(ref y, w, notice);
        if (R.Recovery != null) Para(ref y, 0f, w, R.Recovery + "。", Yellow);
        if (pendingTrust)
            Para(ref y, 0f, w, R.Advanced
                ? Lang.T("你刚才选的信任还没生效：游戏关掉后，守卫会在桌面上问你一次，点“是”才生效。",
                    "The trust you just chose is not active yet: after the game closes, the guard will ask you once on the desktop. It takes effect only if you choose “Yes”.",
                    "Выбранное доверие ещё не действует: после закрытия игры защитник один раз спросит вас на рабочем столе. Оно вступит в силу, только если вы выберете «Да».",
                    "選んだ信頼はまだ有効ではありません。ゲーム終了後、デスクトップでGuardが一度確認します。「はい」を選んだ場合のみ有効になります。")
                : Lang.T("你刚才选的信任还没生效：下次打开游戏时，守卫会先在桌面上问你一次，点“是”才生效。",
                    "The trust you just chose is not active yet: next time you open the game, the guard will ask you once on the desktop first. It takes effect only if you choose “Yes”.",
                    "Выбранное доверие ещё не действует: при следующем запуске игры защитник сначала один раз спросит вас на рабочем столе. Оно вступит в силу, только если вы выберете «Да».",
                    "選んだ信頼はまだ有効ではありません。次回起動時、最初にデスクトップでGuardが一度確認します。「はい」を選んだ場合のみ有効になります。"), Gray);
        int own = items.Count, deps = items.Sum(i => i.DepIds.Count), ask = libs.Count(l => l.Ask);
        if (own == 0 && ask == 0)
            Para(ref y, 0f, w, Lang.T("没有发现危险的 mod，可以放心玩。", "No dangerous mods found. Enjoy the game!", "Опасных модов не найдено. Приятной игры!", "危険なModは見つかりませんでした。安心して遊べます。"), Green, GameFont.Medium);
        else
        {
            var title = own > 0
                ? Lang.T($"守卫关掉了 {own} 个可能有危险的 mod" + (deps > 0 ? $"，另有 {deps} 个依赖它们的 mod 也一起关掉了" : ""),
                    $"The guard turned off {own} possibly dangerous mod(s)" + (deps > 0 ? $", and {deps} dependent mod(s)" : ""),
                    $"Отключено модов: {own}" + (deps > 0 ? $". Зависимых модов: {deps}" : ""),
                    $"Guardが危険な可能性のあるModを{own}個オフにしました" + (deps > 0 ? $"。依存するModも{deps}個オフにしました" : ""))
                : Lang.T($"有 {ask} 个 mod 需要你决定信不信任", $"{ask} mod(s) need your decision", $"Модов, которым нужно решить, доверять ли: {ask}", $"{ask}個のModについて信頼するか選んでください");
            Para(ref y, 0f, w, title, Yellow, GameFont.Medium);
            Para(ref y, 0f, w, Lang.T("每一项都写了它会做什么，以及守卫建议怎么做。你的选择在重启游戏后生效。拿不准的，保持现在的选择就好。",
                "Each entry explains what the mod does and what the guard recommends. Your choices take effect after restarting the game. If unsure, leave things as they are.",
                "В описании указано, что делает мод и что советует защитник. Ваш выбор вступит в силу после перезапуска игры. Если сомневаетесь, оставьте всё как есть.",
                "各項目にModの動作とGuardのおすすめを記載しています。選択はゲーム再起動後に反映されます。迷ったら今のままにしてください。"), Gray);
        }
        Para(ref y, 0f, w, Lang.T($"这次启动检查了 {R.Mods.Count} 个 mod，用时 {R.Seconds:F1} 秒。",
            $"Checked {R.Mods.Count} mod(s) in {R.Seconds:F1} seconds.",
            $"Проверено модов: {R.Mods.Count}. Время: {R.Seconds:F1} сек.",
            $"{R.Mods.Count}個のModを{R.Seconds:F1}秒で確認しました。"), Gray, GameFont.Tiny);
        y += 6f;
    }

    void LibCard(ref float y, float w, Lib l)
    {
        float top = y, x = 12f, iw = w - 24f;
        Widgets.DrawMenuSection(new Rect(0f, y, w, l.Height));
        y += 10f;
        Para(ref y, x, iw, l.Name, Color.white, GameFont.Medium);
        Para(ref y, x, iw, Lang.T("守卫发现它" + l.Why + "。", "The guard found that it " + l.Why + ".",
            "Защитник обнаружил: " + l.Why + ".", "Guardが確認しました：" + l.Why + "。"), l.Ask ? Yellow : Gray);
        if (R.TrustChanges.ContainsKey(l.Id)) Para(ref y, x, iw, TrustChangeNote, Gray);
        var row = new Row(x, y);
        if (l.Ask)
        {
            if (row.Choice(Lang.T("信任它", "Trust", "Доверять", "信頼する"), l.Choice == 1)) { l.Choice = 1; dirty = true; }
            if (row.Choice(Lang.T("先不决定", "Decide later", "Решить позже", "あとで決める"), l.Choice == 0)) { l.Choice = 0; dirty = true; }
            if (row.Choice(Lang.T("不信任，下次关掉", "Do not trust; turn off next time", "Не доверять; отключить при следующем запуске", "信頼しない・次回オフ"), l.Choice == 2)) { l.Choice = 2; dirty = true; }
        }
        else
        {
            if (row.Choice(Lang.T("照常使用", "Keep using", "Оставить включённым", "このまま使う"), l.Choice == 0)) { l.Choice = 0; dirty = true; }
            if (row.Choice(Lang.T("下次关掉", "Turn off next time", "Отключить при следующем запуске", "次回オフ"), l.Choice == 2)) { l.Choice = 2; dirty = true; }
        }
        y = row.Bottom + 6f;
        Para(ref y, x, iw, l.Choice switch
        {
            1 => Lang.T("以后不再问。它更新以后，守卫会重新检查，有问题再问你。", "No more questions. The guard will check it again after an update.", "Больше не спрашивать. После обновления защитник проверит мод снова.", "今後は確認しません。更新後にGuardが再確認します。"),
            2 => Lang.T("下次启动时，它和依赖它的 mod 会一起关掉。用到这些 mod 的存档可能读不了。", "It and mods that depend on it will turn off next time. Saves using them may not load.", "При следующем запуске он и зависящие от него моды будут отключены. Сохранения с ними могут не загрузиться.", "次回起動時に、このModと依存Modをオフにします。これらを使うセーブを読み込めない場合があります。"),
            _ when l.Ask => Lang.T("这一局照常加载，下次启动时再问你。", "It will load this time. You will be asked again next time.", "Сейчас мод загрузится. При следующем запуске вас спросят снова.", "今回は読み込みます。次回起動時にもう一度確認します。"),
            _ => Lang.T("照常加载，不用做什么。", "It will load as usual. Nothing else is needed.", "Мод загрузится как обычно. Больше ничего делать не нужно.", "通常どおり読み込みます。操作は不要です。"),
        }, Gray);
        y += 4f;
        l.Height = y - top;
        y += 10f;
    }

    void TrustedCard(ref float y, float w, Trusted t)
    {
        float top = y, x = 12f, iw = w - 24f;
        Widgets.DrawMenuSection(new Rect(0f, y, w, t.Height));
        y += 10f;
        Para(ref y, x, iw, t.Name, Color.white, GameFont.Medium);
        Para(ref y, x, iw, t.State, t.Color);
        if (R.TrustChanges.TryGetValue(t.Id, out var change))
        {
            foreach (var line in Notifier.ChangeLines(change)) Para(ref y, x, iw, line, Color.white);
            var color = change.Level switch { "green" => Green, "yellow" => Yellow, "red" => Red, _ => Gray };
            Para(ref y, x, iw, Notifier.ChangeVerdict(change), color);
            if (items.Any(i => i.Id.Equals(Norm(t.Id), StringComparison.OrdinalIgnoreCase)))
                Para(ref y, x, iw, Lang.T("要重新信任，在上面它的卡片里点“重新打开”。",
                    "To trust it again, click “Turn back on” in its card above.",
                    "Чтобы снова доверять ему, нажмите «Включить снова» в его карточке выше.",
                    "もう一度信頼するには、上のカードで「再び有効にする」を選んでください。"), Color.white);
            else if (libs.FirstOrDefault(l => l.Id.Equals(Norm(t.Id), StringComparison.OrdinalIgnoreCase)) is { Ask: true })
                Para(ref y, x, iw, Lang.T("要重新信任，在上面它的卡片里选“信任它”。",
                    "To trust it again, choose “Trust” in its card above.",
                    "Чтобы снова доверять ему, выберите «Доверять» в его карточке выше.",
                    "もう一度信頼するには、上のカードで「信頼する」を選んでください。"), Color.white);
        }
        var row = new Row(x, y);
        if (row.Choice(Lang.T("继续信任", "Keep trusting", "Продолжить доверять", "信頼を続ける"), !t.Revoke)) { t.Revoke = false; dirty = true; }
        if (row.Choice(Lang.T("取消信任", "Stop trusting", "Отменить доверие", "信頼を取り消す"), t.Revoke)) { t.Revoke = true; dirty = true; }
        y = row.Bottom + 6f;
        if (t.Revoke) Para(ref y, x, iw, Lang.T("重启游戏后，守卫会重新检查它。", "The guard will check it again after restarting the game.", "Защитник проверит мод после перезапуска игры.", "ゲーム再起動後にGuardが再確認します。"), Green);
        y += 4f;
        t.Height = y - top;
        y += 10f;
    }

    void ItemCard(ref float y, float w, Item it)
    {
        float top = y, x = 12f, iw = w - 24f;
        Widgets.DrawMenuSection(new Rect(0f, y, w, it.Height));
        y += 10f;
        Para(ref y, x, iw, it.Name, Color.white, GameFont.Medium);
        switch (it.Risk)
        {
            case Risk.Identity:
                Para(ref y, x, iw, it.Impersonates
                    ? Lang.T("身份可疑：它冒充游戏的官方内容。", "Suspicious identity: it pretends to be official game content.", "Подозрительное имя: мод выдаёт себя за официальный контент игры.", "識別名に注意：ゲームの公式コンテンツになりすましています。")
                    : Lang.T("身份可疑：有别的 mod 用了和它一样的身份，守卫分不清哪个是真的。", "Suspicious identity: another mod uses the same identity, so the guard cannot tell which is genuine.", "Подозрительное имя: другой мод использует такое же имя, и защитник не может понять, какой из них настоящий.", "識別名に注意：別のModも同じ識別名を使っているため、どちらが本物かGuardには分かりません。"), Red);
                Para(ref y, x, iw, it.Impersonates
                    ? Lang.T("不能在这里重新打开。如果你不认识它，请在创意工坊取消订阅。", "You cannot turn this back on here. If you do not recognize it, unsubscribe in the Workshop.", "Этот мод нельзя включить здесь. Если вы его не узнаёте, отпишитесь от него в Мастерской.", "ここでは再び有効にできません。見覚えがなければワークショップで登録を解除してください。")
                    : Lang.T("不能在这里重新打开。请在创意工坊取消订阅你不认识的那个，下次启动时守卫会重新检查留下的那个。", "You cannot turn these back on here. Unsubscribe from the one you do not recognize in the Workshop. The guard will check the one left next time.", "Эти моды нельзя включить здесь. Отпишитесь в Мастерской от незнакомого мода. Защитник проверит оставшийся при следующем запуске.", "ここでは再び有効にできません。ワークショップで見覚えのない方の登録を解除してください。次回起動時にGuardが残った方を確認します。"), Color.white);
                break;
            case Risk.High:
                Para(ref y, x, iw, Lang.T("危险：守卫发现它" + it.Why + "。", "Danger: the guard found that it " + it.Why + ".", "Опасно: защитник обнаружил, что мод " + it.Why + ".", "危険：Guardが「" + it.Why + "」ことを確認しました。"), Red);
                Para(ref y, x, iw, Lang.T("建议保持关闭。正常的游戏 mod 很少需要这样做。", "We recommend leaving it off. Normal game mods rarely need to do this.", "Рекомендуем оставить мод отключённым. Обычным игровым модам это редко нужно.", "オフのままにすることをおすすめします。正常なゲームModではほとんど必要ありません。"), Color.white);
                break;
            case Risk.Medium:
                Para(ref y, x, iw, Lang.T("需要留意：守卫发现它" + it.Why + "。", "Worth a look: the guard found that it " + it.Why + ".", "Обратите внимание: защитник обнаружил, что мод " + it.Why + ".", "確認してください：Guardが「" + it.Why + "」ことを確認しました。"), Yellow);
                Para(ref y, x, iw, Lang.T("有些正常的 mod 也会这样做。如果你认识这个 mod，也确实需要它，可以重新打开；拿不准就保持关闭。", "Some normal mods do this too. If you know and need this mod, you can turn it back on. If unsure, leave it off.", "Так могут поступать и обычные моды. Если вы знаете этот мод и он вам нужен, включите его снова. Если сомневаетесь, оставьте отключённым.", "正常なModにも同じ動作をするものがあります。知っていて必要なら再び有効にできます。迷ったらオフのままにしてください。"), Color.white);
                break;
            default:
                Para(ref y, x, iw, Lang.T("现在没发现问题：它更新以后，守卫没有再发现游戏以外的行为。", "No issues found: after its update, the guard found no more activity outside the game.", "Проблем не найдено: после обновления защитник больше не обнаружил действий вне игры.", "問題は見つかりません：更新後、Guardはゲーム外の動作を確認していません。"), Green);
                Para(ref y, x, iw, Lang.T("可以重新打开。", "You can turn it back on.", "Мод можно включить снова.", "再び有効にできます。"), Color.white);
                break;
        }
        if (it.DepNames.Count > 0)
        {
            var names = string.Join(Lang.T("、", ", ", ", ", "、"), it.DepNames.Take(MaxDepNames)) + (it.DepNames.Count > MaxDepNames ? Lang.T(" 等", " and others", " и другие", " など") : "");
            Para(ref y, x, iw, Lang.T($"另有 {it.DepNames.Count} 个 mod 依赖它，已经一起关掉了：{names}。" +
                                      (it.Risk == Risk.Identity ? "" : "重新打开它，这些 mod 也会一起回来。"),
                                      $"{it.DepNames.Count} other mod(s) depend on it and were turned off too: {names}." +
                                      (it.Risk == Risk.Identity ? "" : " Turning it back on will also turn them back on."),
                                      $"Отключено зависимых модов: {it.DepNames.Count}: {names}." +
                                      (it.Risk == Risk.Identity ? "" : " При включении этого мода они тоже включатся."),
                                      $"依存するModも{it.DepNames.Count}個オフにしました：{names}。" +
                                      (it.Risk == Risk.Identity ? "" : "これを再び有効にすると、依存Modも有効になります。")), Gray);
        }
        if (R.TrustChanges.ContainsKey(it.Id)) Para(ref y, x, iw, TrustChangeNote, Gray);
        var row = new Row(x, y);
        if (it.Risk == Risk.Identity)
        {
            var dirs = it.Report.Mod.Dirs;
            for (int i = 0; i < dirs.Count; i++)
            {
                var name = Path.GetFileName(dirs[i].TrimEnd('\\', '/'));
                bool workshop = name.Length > 0 && name.All(char.IsDigit);
                var which = dirs.Count > 1 ? Lang.T($"第 {i + 1} 个", $"#{i + 1}", $"№ {i + 1}", $"{i + 1}つ目の") : "";
                if (row.Button(workshop
                    ? Lang.T($"打开{which}创意工坊页面", $"Open Workshop page {which}", $"Открыть страницу {which} в Мастерской", $"ワークショップページを開く（{which}）")
                    : Lang.T($"打开{which}所在的文件夹", $"Open {which}folder", $"Открыть папку {which}", $"{which}フォルダーを開く")))
                    Application.OpenURL(workshop ? "https://steamcommunity.com/sharedfiles/filedetails/?id=" + name : dirs[i]);
            }
        }
        else
        {
            if (row.Choice(Lang.T("保持关闭", "Leave off", "Оставить отключённым", "オフのまま"), !it.Reopen)) { it.Reopen = false; dirty = true; }
            if (row.Choice(Lang.T("重新打开", "Turn back on", "Включить снова", "再び有効にする"), it.Reopen))
            {
                if (it.Risk == Risk.High)
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        Lang.T($"确定要重新打开“{it.Name}”吗？\n\n守卫发现它{it.Why}。正常的游戏 mod 很少需要这样做。\n\n只有在你确定需要它、并且相信作者的时候，才重新打开。",
                            $"Turn “{it.Name}” back on?\n\nThe guard found that it {it.Why}. Normal game mods rarely need to do this.\n\nOnly do this if you know you need it and trust its author.",
                            $"Включить «{it.Name}» снова?\n\nЗащитник обнаружил, что мод {it.Why}. Обычным игровым модам это редко нужно.\n\nВключайте его, только если он вам нужен и вы доверяете автору.",
                            $"「{it.Name}」を再び有効にしますか？\n\nGuardは「{it.Why}」ことを確認しました。正常なゲームModではほとんど必要ありません。\n\n必要であり、作者を信頼できる場合のみ有効にしてください。"),
                        () => { it.Reopen = true; dirty = true; }, destructive: true));
                else { it.Reopen = true; dirty = true; }
            }
        }
        y = row.Bottom + 6f;
        if (it.Reopen) Para(ref y, x, iw, Lang.T("重启游戏后会重新打开。", "It will turn back on after restarting the game.", "Мод включится после перезапуска игры.", "ゲーム再起動後に有効になります。"), Green);
        y += 4f;
        it.Height = y - top;
        y += 10f;
    }

    static string NormalText => Lang.T("普通模式（推荐）：自动关掉会联网、会运行别的程序这类明显危险的 mod。不用管理员权限，玩的时候基本不打扰你。",
        "Normal mode (recommended): automatically turns off clearly dangerous mods, such as those that connect to the internet or run other programs. No administrator permission needed, and little interruption while you play.",
        "Обычный режим (рекомендуется): автоматически отключает явно опасные моды, например подключающиеся к интернету или запускающие другие программы. Права администратора не нужны, игре это почти не мешает.",
        "通常モード（おすすめ）：インターネット接続や他のプログラム実行など、明らかに危険なModを自動でオフにします。管理者権限は不要で、プレイ中の邪魔にもなりません。");
    static string AdvancedText => Lang.T("进阶模式：所有可疑的 mod 都先关掉，由你决定。另外锁定游戏文件夹，mod 偷读浏览器密码、Steam 登录信息时立刻结束游戏。" +
                                           "Steam 更新游戏时，要你允许一次。",
        "Advanced mode: turns off all suspicious mods for you to decide. It also locks the game folder and ends the game if a mod reads browser passwords or Steam sign-in details. You must allow Steam updates once.",
        "Расширенный режим: отключает все подозрительные моды, а вы решаете, включать ли их снова. Также защищает папку игры и завершает игру, если мод читает пароли браузера или данные входа Steam. Для обновления Steam нужно ваше разрешение.",
        "拡張モード：不審なModをすべてオフにし、有効に戻すかどうか選べます。ゲームフォルダーも保護し、ModがブラウザーのパスワードやSteamのログイン情報を読み取るとゲームを終了します。Steamの更新時に一度許可が必要です。");

    static string[] ToAdvanced =>
    [
        Lang.T("所有可疑的 mod 都先关掉，在这个页面里由你决定要不要重新打开。很多 mod 都依赖的库，会问你信不信任。",
            "Turns off all suspicious mods so you can choose on this page whether to turn them back on. You will be asked whether you trust libraries used by many mods.",
            "Отключает все подозрительные моды, а на этой странице вы решаете, включать ли их снова. Для библиотек, нужных многим модам, будет предложено выбрать, доверяете ли вы им.",
            "不審なModをすべてオフにします。このページで再び有効にするか選べます。多くのModが使うライブラリは信頼するか確認します。"),
        Lang.T("锁定游戏文件夹：mod 和其他程序都改不了游戏文件和守卫的启动设置。Mods 文件夹和存档照常能用。",
            "Locks the game folder so mods and other programs cannot change game files or the guard's startup settings. The Mods folder and saves still work as usual.",
            "Защищает папку игры от изменений модами и другими программами, включая настройки запуска защитника. Папка Mods и сохранения работают как обычно.",
            "ゲームフォルダーをロックし、Modや他のプログラムがゲームファイルやGuardの起動設定を変更できないようにします。Modsフォルダーとセーブデータは通常どおり使えます。"),
        Lang.T("守卫的文件搬到只有管理员能改的位置（C:\\ProgramData\\RimNetGuard）。",
            "Moves the guard's files to a folder only an administrator can change (C:\\ProgramData\\RimNetGuard).",
            "Перемещает файлы защитника в папку, доступную для изменений только администратору (C:\\ProgramData\\RimNetGuard).",
            "Guardのファイルを管理者のみが変更できる場所（C:\\ProgramData\\RimNetGuard）に移動します。"),
        Lang.T("装一个系统权限的后台监视：游戏运行时，如果 mod 读浏览器密码、Steam 登录文件或加密货币钱包，立刻结束游戏。",
            "Adds a background monitor: while the game runs, it ends the game if a mod reads browser passwords, Steam sign-in files, or a digital currency wallet.",
            "Устанавливает фоновую защиту: во время игры она завершает игру, если мод читает пароли браузера, данные входа Steam или цифровой кошелёк.",
            "バックグラウンド監視を追加します。ゲーム中にModがブラウザーのパスワード、Steamのログイン情報、暗号資産ウォレットを読み取るとゲームを終了します。"),
        Lang.T("守卫的保护被削弱时（比如启动设置被改掉），只打开官方内容和你确认过的 mod。",
            "If the guard's protection is weakened, such as by changed startup settings, only official content and mods you approved will load.",
            "Если защиту ослабят, например изменят настройки запуска, загрузятся только официальные материалы и одобренные вами моды.",
            "起動設定が変更されるなどGuardの保護が弱まった場合、公式コンテンツと確認済みのModのみ読み込みます。"),
        Lang.T("Steam 更新 RimWorld 之前要先允许一次（在这个页面点“允许 Steam 更新”）。",
            "You must allow Steam to update RimWorld once (choose “Allow Steam update” on this page).",
            "Перед обновлением RimWorld в Steam нужно дать разрешение (нажмите «Разрешить обновление Steam» на этой странице).",
            "SteamでRimWorldを更新する前に一度許可が必要です（このページで「Steamの更新を許可」を選択）。"),
    ];
    static string ToAdvancedSteps => Lang.T("点下面的“切换并重启游戏”后，游戏会先关闭。接着 Windows 会问你“你要允许此应用对你的设备进行更改吗”，点“是”。" +
                                                "切换好以后，游戏会自动重新打开。以后想改回普通模式，在这里点“普通模式”就行，游戏文件夹会恢复原样。",
        "Choose “Switch and restart game” below. The game will close, then Windows will ask, “Do you want to allow this app to make changes to your device?” Choose “Yes”. The game will reopen when the switch is done. To return to normal mode, choose “Normal mode” here; the game folder will be restored.",
        "Нажмите ниже «Переключить и перезапустить игру». Игра закроется, затем Windows спросит: «Разрешить этому приложению вносить изменения на вашем устройстве?» Нажмите «Да». После переключения игра запустится снова. Чтобы вернуться в обычный режим, выберите здесь «Обычный режим»; папка игры будет восстановлена.",
        "下の「切り替えてゲームを再起動」を選ぶと、ゲームが終了し、Windowsが「このアプリがデバイスに変更を加えることを許可しますか?」と尋ねます。「はい」を選んでください。切り替え後、ゲームは自動で再起動します。通常モードに戻すには、ここで「通常モード」を選ぶとゲームフォルダーが元に戻ります。");
    static string[] ToNormal =>
    [
        Lang.T("只自动关掉明显危险的 mod（会联网、会运行别的程序等），其他可疑的 mod 照常加载，只在这个页面里提示。",
            "Only clearly dangerous mods (such as those connecting to the internet or running other programs) are turned off automatically. Other suspicious mods load as usual, with a notice on this page.",
            "Автоматически отключаются только явно опасные моды (например, подключающиеся к интернету или запускающие другие программы). Остальные подозрительные моды загружаются, предупреждение появится на этой странице.",
            "明らかに危険なMod（インターネット接続や他のプログラム実行など）のみ自動でオフにします。他の不審なModは通常どおり読み込み、このページに表示します。"),
        Lang.T("解锁游戏文件夹，恢复成原来的权限。Steam 更新游戏不再需要你允许。",
            "Unlocks the game folder and restores its original permissions. Steam updates no longer need your approval.",
            "Снимает защиту папки игры и возвращает прежние права. Для обновлений Steam больше не нужно разрешение.",
            "ゲームフォルダーのロックを解除し、元の権限に戻します。Steam更新時の許可は不要になります。"),
        Lang.T("删掉系统权限的后台监视。", "Removes the background monitor.", "Удаляет фоновую защиту.", "バックグラウンド監視を削除します。"),
        Lang.T("守卫的文件搬回你自己的用户文件夹。", "Moves the guard's files back to your user folder.", "Перемещает файлы защитника обратно в вашу папку пользователя.", "Guardのファイルをユーザーフォルダーに戻します。"),
    ];
    static string ToNormalSteps => Lang.T("点下面的“切换并重启游戏”后，游戏会先关闭，守卫会再问你一次。接着 Windows 会问你" +
                                              "“你要允许此应用对你的设备进行更改吗”，点“是”。切换好以后，游戏会自动重新打开。",
        "Choose “Switch and restart game” below. The game will close and the guard will ask you again. Then Windows will ask, “Do you want to allow this app to make changes to your device?” Choose “Yes”. The game will reopen when the switch is done.",
        "Нажмите ниже «Переключить и перезапустить игру». Игра закроется, и защитник спросит вас ещё раз. Затем Windows спросит: «Разрешить этому приложению вносить изменения на вашем устройстве?» Нажмите «Да». После переключения игра запустится снова.",
        "下の「切り替えてゲームを再起動」を選ぶとゲームが終了し、Guardがもう一度確認します。続いてWindowsが「このアプリがデバイスに変更を加えることを許可しますか?」と尋ねます。「はい」を選ぶと切り替え後にゲームが再起動します。");

    void ModeCard(ref float y, float w)
    {
        float top = y, x = 12f, iw = w - 24f;
        Widgets.DrawMenuSection(new Rect(0f, y, w, modeHeight));
        y += 10f;
        bool adv = switchTo == null ? R.Advanced : switchTo == "advanced";
        var row = new Row(x, y);
        if (row.Choice(Lang.T("普通模式", "Normal mode", "Обычный режим", "通常モード"), !adv)) switchTo = R.Advanced ? "normal" : null;
        if (row.Choice(Lang.T("进阶模式", "Advanced mode", "Расширенный режим", "拡張モード"), adv)) switchTo = R.Advanced ? null : "advanced";
        y = row.Bottom + 8f;
        Para(ref y, x, iw, adv ? AdvancedText : NormalText, Gray);
        if (switchTo != null)
        {
            y += 4f;
            var (head, points, steps) = switchTo == "advanced"
                ? (Lang.T("开启进阶模式会做这些事：", "Advanced mode will:", "В расширенном режиме:", "拡張モードでは次のことを行います："), ToAdvanced, ToAdvancedSteps)
                : (Lang.T("改回普通模式会做这些事：", "Returning to normal mode will:", "При возврате в обычный режим:", "通常モードに戻すと次のようになります："), ToNormal, ToNormalSteps);
            Para(ref y, x, iw, head, Color.white);
            foreach (var p in points) Para(ref y, x + 12f, iw - 12f, "• " + p, Gray);
            y += 4f;
            Para(ref y, x, iw, steps, Green);
        }
        else if (R.Advanced)
        {
            if (guardUpdate)
            {
                y += 6f;
                Para(ref y, x, iw, Lang.T("创意工坊里的 RimNetGuard 更新了，守卫还是旧版。点“更新守卫”后，游戏会先关闭，Windows 会问你一次，点“是”。" +
                                          "更新好以后，游戏会自动重新打开。",
                                          "RimNetGuard was updated in the Workshop, but the guard is out of date. Choose “Update guard”; the game will close and Windows will ask once. Choose “Yes”. The game will reopen when the update is done.",
                                          "В Мастерской обновился RimNetGuard, но защитник устарел. Нажмите «Обновить защитника»: игра закроется, и Windows задаст вопрос. Нажмите «Да». После обновления игра запустится снова.",
                                          "ワークショップのRimNetGuardが更新されましたが、Guardは古いままです。「Guardを更新」を選ぶとゲームが終了し、Windowsが一度確認します。「はい」を選ぶと、更新後にゲームが再起動します。"), Yellow);
                var row1 = new Row(x, y);
                if (row1.Button(Lang.T("更新守卫", "Update guard", "Обновить защитник", "Guardを更新")))
                    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                        (Current.ProgramState == ProgramState.Playing ? Lang.T("没有存档的进度会丢失。\n\n", "Unsaved progress will be lost.\n\n", "Несохранённый прогресс будет потерян.\n\n", "保存していない進行状況は失われます。\n\n") : "") +
                        Lang.T("游戏会先关闭，然后 Windows 会弹出“是否允许”的窗口，请点“是”。更新完成后游戏会自动重新打开。确定吗？",
                            "The game will close. Windows will ask for permission; choose “Yes”. The game will reopen after the update. Continue?",
                            "Игра закроется. Windows запросит разрешение — нажмите «Да». После обновления игра запустится снова. Продолжить?",
                            "ゲームが終了し、Windowsが許可を求めます。「はい」を選んでください。更新後にゲームが再起動します。続けますか？"),
                        () => RequestAndQuit("advanced-update")));
                y = row1.Bottom + 6f;
            }
            y += 6f;
            Para(ref y, x, iw, Lang.T("进阶模式锁着游戏文件夹，Steam 更新 RimWorld 之前要先允许一次。守卫一般会在打开游戏时提醒你；" +
                                      "如果 Steam 说更新失败，点下面的按钮。",
                                      "Advanced mode locks the game folder, so you must allow Steam to update RimWorld once. The guard usually reminds you when you open the game. If Steam says the update failed, choose the button below.",
                                      "В расширенном режиме папка игры защищена, поэтому для обновления RimWorld в Steam нужно один раз дать разрешение. Защитник обычно напомнит об этом при запуске игры. Если Steam сообщает об ошибке, нажмите кнопку ниже.",
                                      "拡張モードではゲームフォルダーをロックするため、SteamでRimWorldを更新する際に一度許可が必要です。通常はゲーム起動時にGuardが知らせます。Steamが更新に失敗した場合は下のボタンを選んでください。"), Gray);
            var row2 = new Row(x, y);
            if (row2.Button(Lang.T("允许 Steam 更新", "Allow Steam update", "Разрешить обновление Steam", "Steamの更新を許可")))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    (Current.ProgramState == ProgramState.Playing ? Lang.T("没有存档的进度会丢失。\n\n", "Unsaved progress will be lost.\n\n", "Несохранённый прогресс будет потерян.\n\n", "保存していない進行状況は失われます。\n\n") : "") +
                    Lang.T("游戏会先关闭，守卫会再问你一次，然后 Windows 会弹出“是否允许”的窗口，请点“是”。之后 Steam 就能更新游戏，" +
                           "更新完守卫会自动重新锁上游戏文件夹。确定吗？",
                        "The game will close and the guard will ask you again. Windows will then ask for permission; choose “Yes”. Steam can then update the game, and the guard will lock the folder again afterwards. Continue?",
                        "Игра закроется, и защитник спросит вас ещё раз. Затем Windows запросит разрешение — нажмите «Да». После этого Steam обновит игру, а защитник снова закроет папку. Продолжить?",
                        "ゲームが終了し、Guardがもう一度確認します。続いてWindowsが許可を求めます。「はい」を選ぶとSteamが更新でき、完了後にGuardがゲームフォルダーを再びロックします。続けますか？"), () => RequestAndQuit("update")));
            y = row2.Bottom + 6f;
        }
        if (switchTo == null)
        {
            y += 6f;
            var row3 = new Row(x, y);
            if (row3.Button(Lang.T("卸载守卫", "Uninstall guard", "Удалить защитник", "Guardをアンインストール")))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    (Current.ProgramState == ProgramState.Playing ? Lang.T("没有存档的进度会丢失。\n\n", "Unsaved progress will be lost.\n\n", "Несохранённый прогресс будет потерян.\n\n", "保存していない進行状況は失われます。\n\n") : "") +
                    Lang.T("卸载后，守卫不再检查 mod。游戏会先关闭，守卫会再问你一次",
                        "After uninstalling, the guard will no longer check mods. The game will close and the guard will ask you again",
                        "После удаления защитник больше не будет проверять моды. Игра закроется, и защитник спросит вас ещё раз",
                        "アンインストールするとGuardはModを確認しなくなります。ゲームが終了し、Guardがもう一度確認します") +
                    (R.Advanced
                        ? Lang.T("，然后 Windows 会弹出“是否允许”的窗口，请点“是”，游戏文件夹会恢复成原来的样子。",
                            ". Windows will then ask for permission; choose “Yes”. The game folder will be restored.",
                            ". Затем Windows запросит разрешение — нажмите «Да». Папка игры вернётся в исходное состояние.",
                            "。続いてWindowsが許可を求めるので「はい」を選んでください。ゲームフォルダーは元に戻ります。")
                        : Lang.T("。", ".", ".", "。")) +
                    Lang.T("\n\n守卫关掉的 mod 不会自动打开，需要的话在游戏的模组列表里自己打开。确定要卸载吗？",
                        "\n\nMods turned off by the guard will not turn back on automatically. Turn them on yourself in the mod list if you need them. Uninstall?",
                        "\n\nОтключённые защитником моды не включатся сами. При необходимости включите их в списке модов. Удалить?",
                        "\n\nModは自動では再び有効になりません。必要ならModリストから有効にしてください。アンインストールしますか？"),
                    () => RequestAndQuit("uninstall"), destructive: true));
            y = row3.Bottom + 6f;
        }
        y += 4f;
        modeHeight = y - top;
        y += 10f;
    }

    // The game closes first: the admin program can only lock the game folder and swap the guard once it is gone.
    // "update" (advanced mode) opens the game folder for Steam, "uninstall" removes the guard; neither opens the game again.
    void RequestAndQuit(string what)
    {
        Save();
        try
        {
            var args = what is "update" or "uninstall" ? Enumerable.Empty<string>() : Environment.GetCommandLineArgs().Skip(1);
            File.WriteAllLines(Runtime.ModeRequestPath(P), args.Prepend(what));
            Log.Write("player chose: " + what);
            Root.Shutdown();
        }
        catch (Exception e) { Log.Write("mode switch request failed: " + e); }
    }

    void Footer(Rect r)
    {
        bool pending = dirty || items.Any(i => i.Reopen) || libs.Any(l => l.Choice != 0) || trusted.Any(t => t.Revoke);
        Text.Anchor = TextAnchor.MiddleLeft;
        GUI.color = Gray;
        var switchLabel = Lang.T("切换并重启游戏", "Switch and restart game", "Переключить и перезапустить игру", "切り替えてゲームを再起動");
        var saveLabel = Lang.T("保存并重启游戏", "Save and restart game", "Сохранить и перезапустить игру", "保存してゲームを再起動");
        var buttonLabel = switchTo != null ? switchLabel : saveLabel;
        var buttonWidth = Math.Max(220f, Text.CalcSize(buttonLabel).x + 32f);
        Widgets.Label(new Rect(r.x, r.y, pending || switchTo != null ? r.width - buttonWidth - 10f : r.width, r.height),
            switchTo != null ? Lang.T("切换模式要重启游戏，还要点一次 Windows 的确认。", "Switching modes restarts the game and needs one Windows confirmation.", "Для смены режима нужно перезапустить игру и подтвердить действие в Windows.", "モード切り替えにはゲームの再起動とWindowsでの確認が必要です。")
            : pending ? Lang.T("你的选择会在重启游戏后生效。", "Your choices take effect after restarting the game.", "Ваш выбор вступит в силу после перезапуска игры.", "選択はゲームの再起動後に反映されます。")
            : Lang.T("不想改的话，直接关掉这个窗口就行。", "Close this window if you do not want to make changes.", "Если не хотите ничего менять, просто закройте это окно.", "変更しない場合は、このウィンドウを閉じてください。"));
        GUI.color = Color.white;
        Text.Anchor = TextAnchor.UpperLeft;
        if (switchTo != null)
        {
            if (Widgets.ButtonText(new Rect(r.xMax - buttonWidth, r.y + 4f, buttonWidth, 36f), switchLabel))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(
                    (Current.ProgramState == ProgramState.Playing ? Lang.T("没有存档的进度会丢失。\n\n", "Unsaved progress will be lost.\n\n", "Несохранённый прогресс будет потерян.\n\n", "保存していない進行状況は失われます。\n\n") : "") +
                    (switchTo == "advanced"
                        ? Lang.T("开启进阶模式会锁定游戏文件夹，装上系统权限的后台监视，并先关掉所有可疑的 mod。游戏会先关闭，",
                            "Advanced mode locks the game folder, adds a background monitor, and turns off all suspicious mods. The game will close, ",
                            "Расширенный режим защитит папку игры, установит фоновую защиту и отключит все подозрительные моды. Игра закроется, ",
                            "拡張モードではゲームフォルダーをロックし、バックグラウンド監視を追加し、不審なModをすべてオフにします。ゲームが終了し、")
                        : Lang.T("改回普通模式会解锁游戏文件夹，删掉后台监视。游戏会先关闭，守卫会再问你一次，",
                            "Returning to normal mode unlocks the game folder and removes the background monitor. The game will close and the guard will ask you again, ",
                            "При возврате в обычный режим папка игры будет разблокирована, а фоновая защита удалена. Игра закроется, и защитник спросит вас ещё раз, ",
                            "通常モードに戻すとゲームフォルダーのロックを解除し、バックグラウンド監視を削除します。ゲームが終了し、Guardがもう一度確認します。"))
                    + Lang.T("然后 Windows 会弹出“是否允许”的窗口，请点“是”。切换完成后游戏会自动重新打开。确定吗？",
                        "then Windows will ask for permission. Choose “Yes”. The game will reopen when the switch is done. Continue?",
                        "затем Windows запросит разрешение. Нажмите «Да». После переключения игра запустится снова. Продолжить?",
                        "続いてWindowsが許可を求めます。「はい」を選んでください。切り替え後にゲームが再起動します。続けますか？"), () => RequestAndQuit(switchTo)));
            return;
        }
        if (!pending) return;
        if (Widgets.ButtonText(new Rect(r.xMax - buttonWidth, r.y + 4f, buttonWidth, 36f), saveLabel))
        {
            Save();
            var msg = Current.ProgramState == ProgramState.Playing
                ? Lang.T("游戏会马上重启，没有存档的进度会丢失。确定吗？", "The game will restart now. Unsaved progress will be lost. Continue?", "Игра будет перезапущена. Несохранённый прогресс будет потерян. Продолжить?", "ゲームをすぐに再起動します。保存していない進行状況は失われます。続けますか？")
                : Lang.T("游戏会马上重启。确定吗？", "The game will restart now. Continue?", "Игра будет перезапущена. Продолжить?", "ゲームをすぐに再起動します。続けますか？");
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(msg, GenCommandLine.Restart));
        }
    }

    static void Section(ref float y, float w, string title)
    {
        y += 6f;
        Para(ref y, 0f, w, title, Color.white, GameFont.Medium);
        Widgets.DrawLineHorizontal(0f, y, w);
        y += 8f;
    }

    static void Banner(ref float y, float w, string text)
    {
        Text.Font = GameFont.Small;
        var h = Text.CalcHeight(text, w - 24f) + 20f;
        Widgets.DrawBoxSolid(new Rect(0f, y, w, h), new Color(0.45f, 0.12f, 0.1f));
        Widgets.Label(new Rect(12f, y + 10f, w - 24f, h - 20f), text);
        y += h + 10f;
    }

    static void Para(ref float y, float x, float w, string text, Color color, GameFont font = GameFont.Small)
    {
        Text.Font = font;
        var h = Text.CalcHeight(text, w);
        var old = GUI.color;
        GUI.color = color;
        Widgets.Label(new Rect(x, y, w, h), text);
        GUI.color = old;
        Text.Font = GameFont.Small;
        y += h + 4f;
    }

    sealed class Row
    {
        float x;
        readonly float y;
        public Row(float x, float y) { this.x = x; this.y = y; }
        public float Bottom => y + 32f;

        Rect Next(string label)
        {
            Text.Font = GameFont.Small;
            var r = new Rect(x, y, Text.CalcSize(label).x + 52f, 32f);
            x = r.xMax + 8f;
            return r;
        }

        public bool Button(string label) => Widgets.ButtonText(Next(label), label);

        // A selected choice is a green box with a tick, the same size as a button; clicking it again does nothing.
        public bool Choice(string label, bool selected)
        {
            var r = Next(label);
            if (!selected) return Widgets.ButtonText(r, label);
            Widgets.DrawBoxSolid(r, new Color(0.2f, 0.36f, 0.22f));
            GUI.color = new Color(0.55f, 0.85f, 0.55f);
            Widgets.DrawBox(r);
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(r.x + 10f, r.y + 8f, 16f, 16f), Widgets.CheckboxOnTex);
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleCenter;
            Widgets.Label(new Rect(r.x + 20f, r.y, r.width - 20f, r.height), label);
            Text.Anchor = TextAnchor.UpperLeft;
            return false;
        }
    }
}
