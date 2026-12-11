using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ModGuard;

public sealed class TrustRequest
{
    public string Kind;
    public string Id;
    public string Name;
    public string[] Hashes;
}

public static class Trust
{
    public const string RequestFile = "trust-request.txt", ProtectedDirName = "trust";

    static readonly Regex IdPattern = new("^[a-z0-9._\\-]{1,200}$", RegexOptions.CultureInvariant);
    static readonly Regex HashPattern = new("^[0-9A-Fa-f]{64}$", RegexOptions.CultureInvariant);

    public static string Format(TrustRequest request)
    {
        if (request == null) throw new ArgumentNullException(nameof(request));
        var kind = (request.Kind ?? "").ToLowerInvariant();
        var id = NormalizeId(request.Id);
        switch (kind)
        {
            case "allow":
                var hashes = NormalizeHashes(request.Hashes);
                return "allow\t" + id + "\t" + CleanName(request.Name, id) + "\t" + string.Join(",", hashes);
            case "unallow":
            case "distrust":
                return kind + "\t" + id;
            case "undistrust":
                return "undistrust\t" + id + "\t" + CleanName(request.Name, id);
            default:
                throw new ArgumentException("Unknown trust request kind.", nameof(request));
        }
    }

    public static List<TrustRequest> Parse(IEnumerable<string> lines)
    {
        var result = new List<TrustRequest>();
        foreach (var line in lines ?? Array.Empty<string>())
        {
            var parts = (line ?? "").Split('\t');
            try
            {
                var id = parts.Length > 1 ? NormalizeId(parts[1]) : null;
                switch (parts[0])
                {
                    case "allow" when parts.Length == 4:
                        result.Add(new TrustRequest
                        {
                            Kind = "allow",
                            Id = id,
                            Name = CleanName(parts[2], id),
                            Hashes = ParseHashes(parts[3]),
                        });
                        break;
                    case "unallow" when parts.Length == 2:
                    case "distrust" when parts.Length == 2:
                        result.Add(new TrustRequest { Kind = parts[0], Id = id });
                        break;
                    case "undistrust" when parts.Length == 3:
                        result.Add(new TrustRequest { Kind = "undistrust", Id = id, Name = CleanName(parts[2], id) });
                        break;
                }
            }
            catch (ArgumentException) { }
        }
        return result;
    }

    public static List<TrustRequest> Net(IEnumerable<TrustRequest> requests)
    {
        var result = new List<TrustRequest>();
        foreach (var request in requests ?? Array.Empty<TrustRequest>())
        {
            if (request == null) continue;
            var kind = (request.Kind ?? "").ToLowerInvariant();
            string id;
            try { id = NormalizeId(request.Id); }
            catch (ArgumentException) { continue; }
            TrustRequest item;
            try
            {
                item = kind switch
                {
                    "allow" => new TrustRequest { Kind = kind, Id = id, Name = CleanName(request.Name, id), Hashes = NormalizeHashes(request.Hashes) },
                    "unallow" or "distrust" => new TrustRequest { Kind = kind, Id = id },
                    "undistrust" => new TrustRequest { Kind = kind, Id = id, Name = CleanName(request.Name, id) },
                    _ => null,
                };
            }
            catch (ArgumentException) { continue; }
            if (item == null) continue;
            var allowList = kind == "allow" || kind == "unallow";
            result.RemoveAll(existing => (existing.Kind == "allow" || existing.Kind == "unallow") == allowList
                && existing.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            result.Add(item);
        }
        return result;
    }

    public static List<TrustRequest> NeedsConfirm(IEnumerable<TrustRequest> net, IDictionary<string, HashSet<string>> allow, ISet<string> distrust)
    {
        var result = new List<TrustRequest>();
        foreach (var request in net ?? Array.Empty<TrustRequest>())
        {
            if (request.Kind == "allow")
            {
                HashSet<string> existing = null;
                if (allow != null)
                {
                    if (!allow.TryGetValue(request.Id, out existing))
                        existing = allow.FirstOrDefault(kv => kv.Key.Equals(request.Id, StringComparison.OrdinalIgnoreCase)).Value;
                }
                var hashes = new HashSet<string>(request.Hashes ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
                if (existing == null || !new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase).SetEquals(hashes))
                    result.Add(request);
            }
            else if (request.Kind == "undistrust" && ContainsId(distrust, request.Id))
                result.Add(request);
        }
        return result;
    }

    public static void Apply(List<string> allowLines, List<string> distrustLines, IEnumerable<TrustRequest> net, bool confirmed)
    {
        if (allowLines == null) throw new ArgumentNullException(nameof(allowLines));
        if (distrustLines == null) throw new ArgumentNullException(nameof(distrustLines));
        foreach (var request in Net(net))
        {
            switch (request.Kind)
            {
                case "unallow":
                    RemoveIdLines(allowLines, request.Id);
                    break;
                case "allow" when confirmed:
                    RemoveIdLines(allowLines, request.Id);
                    allowLines.Add(request.Id + "\t" + string.Join(",", request.Hashes ?? Array.Empty<string>()));
                    break;
                case "distrust":
                    RemoveIdLines(distrustLines, request.Id);
                    distrustLines.Add(request.Id);
                    break;
                case "undistrust" when confirmed:
                    RemoveIdLines(distrustLines, request.Id);
                    break;
            }
        }
    }

    public static string ConfirmText(IEnumerable<TrustRequest> adds)
    {
        var items = Net(adds).Where(r => r.Kind == "allow" || r.Kind == "undistrust").ToList();
        string List(string suffix) => string.Join("\n", items.Select(r =>
            "• " + CleanName(r.Name, r.Id) + "（" + r.Id + "）" + (r.Kind == "undistrust" ? suffix : "")));
        var zh = List("（改回“先不决定”）");
        var en = List(" (back to \"decide later\")");
        var ru = List("（вернуть к «Решить позже»）");
        var ja = List("（「あとで決める」に戻す）");
        return Lang.T(
            $"信任列表里要加进下面这些 mod：\n\n{zh}\n\n信任后，守卫不再检查它们，还会替它们打开网页、文件夹、文档和自带程序。\n\n这是你在游戏设置里选的吗？\n点“是”：信任它们。\n点“否”：撤销，守卫照常检查它们。\n\n如果你没有在游戏设置里选过，请点“否”：可能有 mod 在冒充你。",
            $"These mods are about to be added to your trusted list:\n\n{en}\n\nOnce trusted, the guard stops checking them and opens websites, folders, documents and included programs for them.\n\nDid you choose this in the game settings?\nChoose “Yes” to trust them.\nChoose “No” to undo it; the guard will keep checking them.\n\nIf you did not choose this in the game settings, choose “No”: a mod may be pretending to be you.",
            $"В список доверенных будут добавлены эти моды:\n\n{ru}\n\nПосле этого защитник перестанет их проверять и будет открывать для них сайты, папки, документы и встроенные программы.\n\nВы выбрали это в настройках игры?\nНажмите «Да», чтобы доверять им.\nНажмите «Нет», чтобы отменить это; защитник продолжит их проверять.\n\nЕсли вы не выбирали это в настройках игры, нажмите «Нет»: мод может выдавать себя за вас.",
            $"次のModが信頼リストに追加されます：\n\n{ja}\n\n信頼すると、Guardはこれらを確認せず、Webサイト、フォルダー、文書、同梱プログラムを開きます。\n\nこれはゲーム設定で選びましたか？\n「はい」を選ぶと信頼します。\n「いいえ」を選ぶと取り消し、Guardは確認を続けます。\n\nゲーム設定で選んでいない場合は「いいえ」を選んでください。Modがあなたになりすましている可能性があります。");
    }

    public static string SeenPath(string localAppData, string localRootName, string guardDir)
    {
        var full = Path.GetFullPath(guardDir).ToLowerInvariant();
        byte[] hash;
        using (var sha = SHA256.Create()) hash = sha.ComputeHash(Encoding.UTF8.GetBytes(full));
        var prefix = BitConverter.ToString(hash).Replace("-", "").Substring(0, 16);
        return Path.Combine(localAppData, localRootName, "trust-seen", prefix + ".txt");
    }

    static string[] ParseHashes(string value)
    {
        if (value.Length == 0) return Array.Empty<string>();
        var hashes = value.Split(',');
        if (hashes.Any(h => !HashPattern.IsMatch(h))) throw new ArgumentException("Invalid hash.");
        return hashes.Select(h => h.ToUpperInvariant()).ToArray();
    }

    static string[] NormalizeHashes(IEnumerable<string> hashes)
    {
        var values = (hashes ?? Array.Empty<string>()).ToArray();
        if (values.Any(h => h == null || !HashPattern.IsMatch(h))) throw new ArgumentException("Invalid hash.", nameof(hashes));
        return values.Select(h => h.ToUpperInvariant()).ToArray();
    }

    static string NormalizeId(string id)
    {
        var normalized = (id ?? "").ToLowerInvariant();
        if (!IdPattern.IsMatch(normalized)) throw new ArgumentException("Invalid package id.", nameof(id));
        return normalized;
    }

    static string CleanName(string name, string id)
    {
        var clean = new string((name ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (clean.Length > 80) clean = clean.Substring(0, 80).Trim();
        return clean.Length == 0 ? id : clean;
    }

    static bool ContainsId(ISet<string> values, string id) =>
        values != null && (values.Contains(id) || values.Any(v => v.Equals(id, StringComparison.OrdinalIgnoreCase)));

    static void RemoveIdLines(List<string> lines, string id) =>
        lines.RemoveAll(line => !string.IsNullOrEmpty(line) && !line.StartsWith("#", StringComparison.Ordinal)
            && line.Split('\t')[0].Trim().Equals(id, StringComparison.OrdinalIgnoreCase));
}
