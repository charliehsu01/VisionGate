using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VisionGate.Application.Common;

namespace VisionGate.Application.Recognizers;

/// <summary>參數型別：string、number、boolean、enum（從 Options 擇一）。</summary>
public sealed record ParameterDefinition(
    string Name,
    string? Label = null,
    string Type = "string",
    bool Required = false,
    string? Default = null,
    IReadOnlyList<string>? Options = null,
    string? Description = null);

public static partial class ParameterRules
{
    public static readonly IReadOnlyList<string> Types = ["string", "number", "boolean", "enum"];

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
            else if (!seen.Add(d.Name!))
                bag.Add("parameters", $"參數名稱「{d.Name}」重複。");
            if (!Types.Contains(d.Type))
                bag.Add("parameters", $"參數「{d.Name}」的型別必須是 {string.Join(" / ", Types)}。");
            if (d.Type == "enum" && (d.Options is null || d.Options.Count == 0))
                bag.Add("parameters", $"參數「{d.Name}」是選項型別，請至少設定一個選項。");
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
}
