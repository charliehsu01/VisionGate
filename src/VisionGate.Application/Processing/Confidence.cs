using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VisionGate.Application.Processing;

/// <summary>單一欄位的信心分數。Path 例如 total、items[1].amount。</summary>
public sealed record FieldConfidence(string Path, double Score, string? Reason);

/// <summary>
/// 回給呼叫端的信心分數（放在 result 外層，不影響使用者定義的輸出結構）。
/// </summary>
/// <param name="Overall">整體信心 0–1（模型回報，再依修正次數、驗證結果調整）。</param>
/// <param name="ModelReported">模型自己回報的整體信心（調整前）。</param>
/// <param name="NeedsReview">是否需要人工複核。</param>
/// <param name="Threshold">此版本的複核門檻。</param>
/// <param name="Fields">信心低於 0.9 的欄位（模型回報）。</param>
/// <param name="Reasons">需要複核的原因。</param>
public sealed record ConfidenceReport(
    double Overall,
    double? ModelReported,
    bool NeedsReview,
    double Threshold,
    IReadOnlyList<FieldConfidence> Fields,
    IReadOnlyList<string> Reasons);

/// <summary>
/// 信心分數的做法：送給模型的結構包一層 { result: 使用者結構, confidence: {…} }，
/// 模型在輸出結果的同時回報整體信心與沒把握的欄位；系統拆開後只用 result 做結構驗證，
/// 再依修正次數、驗證結果調整分數，低於門檻標記為待複核。
/// 包裝後的結構仍符合 OpenAI strict 模式的限制（所有屬性 required、additionalProperties=false）。
/// </summary>
public static class ConfidenceWrapper
{
    public const string ResultKey = "result";
    public const string ConfidenceKey = "confidence";

    /// <summary>每修正一次，整體信心乘上這個係數。</summary>
    public const double RepairPenalty = 0.85;

    public const string Instruction =
        "\n\n---\n信心回報規則：把辨識結果放在 result，並在 confidence 回報你的把握程度。" +
        "overall 是整份結果的整體信心（0 到 1，1 = 完全確定）；fields 只列出信心低於 0.9 的欄位，" +
        "path 用欄位路徑（例如 total、items[1].amount），score 為 0 到 1，reason 簡短說明不確定的原因（例如模糊、遮擋、推測）。" +
        "請誠實評估：看不清楚、需要推測、或文件中找不到的欄位都要列出並給較低的分數。";

    public static JsonObject Wrap(JsonObject userSchema)
    {
        var defs = userSchema["$defs"]?.DeepClone();
        var inner = (JsonObject)userSchema.DeepClone();
        inner.Remove("$defs");

        var wrapped = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                [ResultKey] = inner,
                [ConfidenceKey] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "辨識結果的信心評估",
                    ["properties"] = new JsonObject
                    {
                        ["overall"] = new JsonObject { ["type"] = "number", ["description"] = "整體信心，0 到 1" },
                        ["fields"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "信心低於 0.9 的欄位",
                            ["items"] = new JsonObject
                            {
                                ["type"] = "object",
                                ["properties"] = new JsonObject
                                {
                                    ["path"] = new JsonObject { ["type"] = "string", ["description"] = "欄位路徑，例如 items[1].amount" },
                                    ["score"] = new JsonObject { ["type"] = "number", ["description"] = "0 到 1" },
                                    ["reason"] = new JsonObject { ["type"] = new JsonArray("string", "null"), ["description"] = "不確定的原因" },
                                },
                                ["required"] = new JsonArray("path", "score", "reason"),
                                ["additionalProperties"] = false,
                            },
                        },
                    },
                    ["required"] = new JsonArray("overall", "fields"),
                    ["additionalProperties"] = false,
                },
            },
            ["required"] = new JsonArray(ResultKey, ConfidenceKey),
            ["additionalProperties"] = false,
        };

        // 使用者結構中的 $ref（#/$defs/…）要能在包裝後的根節點解析
        if (defs is not null) wrapped["$defs"] = defs;
        return wrapped;
    }

    /// <summary>拆開模型輸出。模型沒照包裝格式回傳時，整份當作 result、沒有信心資訊。</summary>
    public static (JsonNode? Result, double? Overall, List<FieldConfidence> Fields) Unwrap(JsonNode? output)
    {
        if (output is not JsonObject obj || !obj.ContainsKey(ResultKey))
            return (output, null, []);

        var result = obj[ResultKey]?.DeepClone();
        double? overall = null;
        var fields = new List<FieldConfidence>();
        if (obj[ConfidenceKey] is JsonObject c)
        {
            overall = ReadScore(c["overall"]);
            if (c["fields"] is JsonArray arr)
            {
                foreach (var f in arr.OfType<JsonObject>())
                {
                    var path = f["path"]?.ToString();
                    var score = ReadScore(f["score"]);
                    if (string.IsNullOrWhiteSpace(path) || score is null) continue;
                    var reason = f["reason"] is JsonValue r && r.GetValueKind() == JsonValueKind.String ? r.GetValue<string>() : null;
                    fields.Add(new FieldConfidence(path, score.Value, string.IsNullOrWhiteSpace(reason) ? null : reason));
                }
            }
        }
        return (result, overall, fields);
    }

    /// <summary>綜合模型回報與系統觀察，算出最終分數與是否需要複核。</summary>
    public static ConfidenceReport Compute(
        double? modelOverall, IReadOnlyList<FieldConfidence> fields, bool valid, int repairs, double threshold)
    {
        var reasons = new List<string>();
        var lowestField = fields.Count == 0 ? (double?)null : fields.Min(f => f.Score);

        // 模型沒回報整體信心時，用最低的欄位分數推估；都沒有就給中間值
        var baseScore = modelOverall ?? lowestField ?? 0.5;
        if (modelOverall is null) reasons.Add("模型沒有回報整體信心");

        var overall = baseScore * Math.Pow(RepairPenalty, repairs);
        if (repairs > 0) reasons.Add($"輸出經過 {repairs} 次修正才符合結構");
        if (!valid)
        {
            overall = 0;
            reasons.Add("輸出不符合結構");
        }

        overall = Math.Round(Math.Clamp(overall, 0, 1), 3);
        if (overall < threshold)
            reasons.Add($"整體信心 {overall.ToString("0.00", CultureInfo.InvariantCulture)} 低於門檻 {threshold.ToString("0.00", CultureInfo.InvariantCulture)}");

        var lowFields = fields.Where(f => f.Score < threshold).ToList();
        if (lowFields.Count > 0)
            reasons.Add($"{lowFields.Count} 個欄位信心低於門檻：{string.Join("、", lowFields.Take(5).Select(f => f.Path))}");

        var needsReview = !valid || overall < threshold || lowFields.Count > 0;
        return new ConfidenceReport(overall, modelOverall, needsReview, threshold,
            fields.OrderBy(f => f.Score).ToList(), needsReview ? reasons : []);
    }

    private static double? ReadScore(JsonNode? node)
    {
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return null;
        var d = v.GetValue<double>();
        if (double.IsNaN(d)) return null;
        // 有些模型會回 0–100
        if (d > 1 && d <= 100) d /= 100;
        return Math.Clamp(d, 0, 1);
    }
}
