using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VisionGate.Application.Common;

namespace VisionGate.Application.Recognizers;

/// <summary>
/// 參數型別：string、number、boolean、enum（從 Options 擇一）。
/// PromptTarget：有值時把 PromptText 組好後附加到哪裡 —— none（不附加）、system（系統提示詞）、user（辨識指示，即使用者訊息）。
/// PromptText：附加的字串，用 {{value}} 代表參數值，也可用其他參數與內建變數；空白時為「顯示名稱：值」。
/// </summary>
public sealed record ParameterDefinition(
    string Name,
    string? Label = null,
    string Type = "string",
    bool Required = false,
    string? Default = null,
    IReadOnlyList<string>? Options = null,
    string? Description = null,
    string? PromptTarget = null,
    string? PromptText = null);

public static class PromptTargets
{
    public const string None = "none";
    public const string System = "system";
    public const string User = "user";
    public static readonly IReadOnlyList<string> All = [None, System, User];
    public static string Normalize(string? target) => All.Contains(target ?? "") ? target! : None;
}

public static partial class ParameterRules
{
    /// <summary>enum：從選項挑一個；multi：從選項挑多個（呼叫端傳陣列或逗號分隔字串，代入時以「、」串接）。</summary>
    public static readonly IReadOnlyList<string> Types = ["string", "number", "boolean", "enum", "multi"];
    public static readonly IReadOnlyList<string> ReservedNames = ["value", "today", "fileCount", "fileNames"];

    [GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,49}$")]
    public static partial Regex NamePattern();

    public static IReadOnlyList<ParameterDefinition> Parse(string? json) =>
        AppJson.Deserialize<List<ParameterDefinition>>(json, []) ?? [];

    /// <summary>檢查定義本身（儲存草稿時）。</summary>
    public static void ValidateDefinitions(IReadOnlyList<ParameterDefinition> defs, ValidationBag bag)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var d in defs)
        {
            if (!NamePattern().IsMatch(d.Name ?? ""))
                bag.Add("parameters", $"參數名稱「{d.Name}」只能使用英文字母、數字與底線，且不能以數字開頭。");
            else if (ReservedNames.Contains(d.Name!))
                bag.Add("parameters", $"參數名稱「{d.Name}」是保留字（{string.Join("、", ReservedNames)}），請換一個名稱。");
            else if (!seen.Add(d.Name!))
                bag.Add("parameters", $"參數名稱「{d.Name}」重複。");
            if (!Types.Contains(d.Type))
                bag.Add("parameters", $"參數「{d.Name}」的型別必須是 {string.Join(" / ", Types)}。");
            if (d.Type is "enum" or "multi" && (d.Options is null || d.Options.Count == 0))
                bag.Add("parameters", $"參數「{d.Name}」是選項型別，請至少設定一個選項。");
            if (d.PromptTarget is not null && !PromptTargets.All.Contains(d.PromptTarget))
                bag.Add("parameters", $"參數「{d.Name}」的帶入位置必須是 {string.Join(" / ", PromptTargets.All)}。");
            if ((d.PromptText?.Length ?? 0) > 2000)
                bag.Add("parameters", $"參數「{d.Name}」的帶入字串最多 2000 字。");
        }
    }

    /// <summary>
    /// 依定義檢查呼叫端參數、套用預設值，回傳要代入範本的字串值。
    /// 未定義的參數視為錯誤，避免呼叫端打錯字卻沒發現。
    /// </summary>
    public static Dictionary<string, string> Bind(IReadOnlyList<ParameterDefinition> defs, JsonObject? input)
    {
        input ??= new JsonObject();
        var bag = new ValidationBag();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var known = defs.Select(d => d.Name).ToHashSet(StringComparer.Ordinal);

        foreach (var (key, _) in input)
            if (!known.Contains(key)) bag.Add($"params.{key}", $"未定義的參數「{key}」。");

        foreach (var d in defs)
        {
            var node = input[d.Name];
            string? raw = node switch
            {
                null => null,
                JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
                JsonValue v when v.GetValueKind() == JsonValueKind.Null => null,
                _ => node.ToJsonString(),
            };
            if (d.Type == "multi")
            {
                var items = SplitList(raw);
                if (items.Count == 0) items = SplitList(d.Default);
                if (items.Count == 0)
                {
                    if (d.Required) bag.Add($"params.{d.Name}", $"缺少必要參數「{d.Label ?? d.Name}」。");
                    else result[d.Name] = "";
                    continue;
                }
                var invalid = items.Where(x => d.Options is not null && !d.Options.Contains(x)).ToList();
                if (invalid.Count > 0)
                    bag.Add($"params.{d.Name}", $"參數「{d.Label ?? d.Name}」只能是 {string.Join(" / ", d.Options!)}，不接受：{string.Join("、", invalid)}。");
                result[d.Name] = string.Join("、", items);
                continue;
            }

            if (string.IsNullOrEmpty(raw)) raw = d.Default;

            if (string.IsNullOrEmpty(raw))
            {
                if (d.Required) bag.Add($"params.{d.Name}", $"缺少必要參數「{d.Label ?? d.Name}」。");
                else result[d.Name] = "";
                continue;
            }

            switch (d.Type)
            {
                case "number" when !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _):
                    bag.Add($"params.{d.Name}", $"參數「{d.Label ?? d.Name}」必須是數字。");
                    break;
                case "boolean" when !bool.TryParse(raw, out _):
                    bag.Add($"params.{d.Name}", $"參數「{d.Label ?? d.Name}」必須是 true 或 false。");
                    break;
                case "enum" when d.Options is not null && !d.Options.Contains(raw):
                    bag.Add($"params.{d.Name}", $"參數「{d.Label ?? d.Name}」必須是 {string.Join(" / ", d.Options)} 其中之一。");
                    break;
            }
            result[d.Name] = d.Type == "boolean" && bool.TryParse(raw, out var b) ? (b ? "true" : "false") : raw;
        }

        bag.ThrowIfAny("參數有誤。");
        return result;
    }

    /// <summary>多選值：接受 JSON 陣列（["a","b"]）或以逗號、頓號、分號分隔的字串；去除空白與重複。</summary>
    public static List<string> SplitList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return [];
        var text = raw.Trim();
        IEnumerable<string> parts;
        if (text.StartsWith('['))
        {
            try
            {
                parts = (JsonNode.Parse(text) as JsonArray ?? [])
                    .Select(n => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : n?.ToJsonString() ?? "");
            }
            catch (JsonException)
            {
                parts = text.Split([',', '，', '、', ';', '；']);
            }
        }
        else parts = text.Split([',', '，', '、', ';', '；']);
        return parts.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToList();
    }
}

/// <summary>把 {{name}} 代入參數值。內建：{{today}}、{{fileCount}}、{{fileNames}}。</summary>
public static partial class PromptRenderer
{
    [GeneratedRegex(@"\{\{\s*([A-Za-z_][A-Za-z0-9_]*)\s*\}\}")]
    private static partial Regex Placeholder();

    public static string Render(string template, IReadOnlyDictionary<string, string> values, IReadOnlyList<string> fileNames)
    {
        return Placeholder().Replace(template ?? "", m =>
        {
            var key = m.Groups[1].Value;
            if (values.TryGetValue(key, out var v)) return v;
            return key switch
            {
                "today" => DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "fileCount" => fileNames.Count.ToString(CultureInfo.InvariantCulture),
                "fileNames" => string.Join("、", fileNames),
                _ => "",
            };
        });
    }

    /// <summary>
    /// 組出最終提示詞：先代入範本中的 {{name}}，再把「帶入位置」為 target 且有值的參數，
    /// 依參數順序把 PromptText（{{value}} = 參數值）一行一行附加在後面。沒有值的參數整行省略。
    /// </summary>
    public static string Compose(
        string template, string target, IReadOnlyList<ParameterDefinition> defs,
        IReadOnlyDictionary<string, string> values, IReadOnlyList<string> fileNames)
    {
        var body = Render(template, values, fileNames).TrimEnd();
        var lines = AppendedLines(target, defs, values, fileNames);
        if (lines.Count == 0) return body;
        return body.Length == 0 ? string.Join("\n", lines) : body + "\n\n" + string.Join("\n", lines);
    }

    public static List<string> AppendedLines(
        string target, IReadOnlyList<ParameterDefinition> defs,
        IReadOnlyDictionary<string, string> values, IReadOnlyList<string> fileNames)
    {
        var lines = new List<string>();
        foreach (var d in defs)
        {
            if (PromptTargets.Normalize(d.PromptTarget) != target || target == PromptTargets.None) continue;
            if (!values.TryGetValue(d.Name, out var value) || string.IsNullOrWhiteSpace(value)) continue;
            var text = string.IsNullOrWhiteSpace(d.PromptText) ? $"{d.Label ?? d.Name}：{{{{value}}}}" : d.PromptText!;
            var scoped = new Dictionary<string, string>(values, StringComparer.Ordinal) { ["value"] = value };
            var line = Render(text, scoped, fileNames).Trim();
            if (line.Length > 0) lines.Add(line);
        }
        return lines;
    }
}
