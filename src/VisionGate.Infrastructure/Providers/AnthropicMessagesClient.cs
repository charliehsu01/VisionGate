using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Models;

namespace VisionGate.Infrastructure.Providers;

/// <summary>
/// Anthropic Messages 協定：Anthropic 直連（/v1/messages）與 Foundry 上的 Claude（/anthropic/v1/messages）。
/// 結構化輸出使用 output_config.format（type = json_schema），結果在 text 區塊；PDF 以 document 區塊原生送出。
/// （新模型不支援 tool_choice = tool / any 的強制工具呼叫，所以不用工具。）
/// schema 送出前經 <see cref="AnthropicSchema.Prepare"/> 轉換：每個物件補 additionalProperties=false、
/// 移除 API 不支援的數值 / 長度限制（改寫進 description）；完整限制仍由系統端驗證。
/// 再經 <see cref="AnthropicSchema.Fit"/> 處理複雜度上限（union 型別 ≤ 16、非必填 ≤ 24）：
/// 超過時把部分「可為 null」欄位改成可省略、回來後補 null；仍超過則改用提示詞模式（不用強制格式）。
/// </summary>
public sealed class AnthropicMessagesClient(
    HttpClient http,
    ModelConnection connection,
    AiModel model,
    string? apiKey,
    AzureTokenProvider tokens,
    ILogger logger) : IVisionModelClient
{
    public const string ApiVersion = "2023-06-01";

    public async Task<VisionResponse> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        var baseUrl = connection.Endpoint.TrimEnd('/');
        var url = connection.Kind == ConnectionKind.Foundry ? $"{baseUrl}/anthropic/v1/messages" : $"{baseUrl}/v1/messages";
        var body = BuildBody(request, forcePromptMode: false);

        var bearer = connection.AuthMode == ConnectionAuthMode.EntraId
            ? await tokens.GetTokenAsync(connection.EffectiveTokenScope, ct)
            : null;
        if (bearer is null && string.IsNullOrEmpty(apiKey))
            throw new ProviderException($"連線「{connection.Name}」沒有 API 金鑰（或金鑰無法解密，請重新輸入）。", 401, false);

        Task<JsonObject> Send(string payload) => ProviderHttp.SendAsync(http, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json"),
            };
            if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            else req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", ApiVersion);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return req;
        }, connection.Name, logger, ct);

        JsonObject json;
        try
        {
            json = await Send(body);
        }
        catch (ProviderException ex) when (ex.StatusCode == 400 && IsSchemaTooComplex(ex.Message))
        {
            // Claude 還有未公開的內部上限：結構被判定太複雜時，改用提示詞模式重送一次
            logger.LogWarning("Claude 拒絕輸出結構（{Message}），改用提示詞模式重試。", ex.Message);
            json = await Send(BuildBody(request, forcePromptMode: true));
        }

        JsonNode? output = null;
        var text = new StringBuilder();
        foreach (var block in (json["content"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (block["type"]?.ToString() == "text") text.Append(block["text"]?.ToString());
        }
        var raw = text.Length > 0 ? text.ToString() : null;
        output = ProviderHttp.ParseJsonText(raw);
        // 被改成可省略的欄位（或提示詞模式下漏掉的欄位）補回 null，讓結果符合原本的結構
        if (output is JsonObject outObj) AnthropicSchema.FillMissingNulls(outObj, request.OutputSchema);

        var stopReason = json["stop_reason"]?.ToString();
        if (stopReason == "refusal")
            throw new ProviderException("模型拒絕回答這份內容（stop_reason = refusal）。", null, false);

        var usage = json["usage"];
        return new VisionResponse(
            output,
            raw ?? output?.ToJsonString(),
            stopReason,
            usage?["input_tokens"]?.GetValue<int>() ?? 0,
            usage?["output_tokens"]?.GetValue<int>() ?? 0);
    }

    private static bool IsSchemaTooComplex(string message) =>
        message.Contains("union types", StringComparison.OrdinalIgnoreCase)
        || message.Contains("optional parameters", StringComparison.OrdinalIgnoreCase)
        || message.Contains("too complex", StringComparison.OrdinalIgnoreCase)
        || message.Contains("compilation", StringComparison.OrdinalIgnoreCase);

    private string BuildBody(VisionRequest request, bool forcePromptMode)
    {
        var content = new JsonArray();
        foreach (var part in request.UserContent)
        {
            switch (part)
            {
                case TextPart t:
                    content.Add(new JsonObject { ["type"] = "text", ["text"] = t.Text });
                    break;
                case ImagePart i:
                    content.Add(new JsonObject
                    {
                        ["type"] = "image",
                        ["source"] = new JsonObject
                        {
                            ["type"] = "base64",
                            ["media_type"] = i.MediaType,
                            ["data"] = Convert.ToBase64String(i.Data),
                        },
                    });
                    break;
                case PdfPart p:
                    content.Add(new JsonObject
                    {
                        ["type"] = "document",
                        ["title"] = p.FileName,
                        ["source"] = new JsonObject
                        {
                            ["type"] = "base64",
                            ["media_type"] = "application/pdf",
                            ["data"] = Convert.ToBase64String(p.Data),
                        },
                    });
                    break;
            }
        }

        var fit = forcePromptMode
            ? new AnthropicSchema.FitResult(null, 0, 0, 0)
            : AnthropicSchema.Fit(AnthropicSchema.Prepare(request.OutputSchema));
        var system = request.SystemPrompt;
        if (fit.Schema is null)
        {
            // 結構太複雜，Claude 無法強制格式：把結構寫進提示詞，結果仍由系統端驗證與要求修正
            logger.LogInformation("輸出結構超過 Claude 結構化輸出的複雜度上限（union {Unions}、非必填 {Optional}），改用提示詞模式。", fit.Unions, fit.Optional);
            system += "\n\n## 輸出格式\n只輸出一個 JSON 物件，不要加 markdown 標記或任何其他文字。JSON 必須符合以下 JSON Schema（沒有值的欄位填 null）：\n"
                + request.OutputSchema.ToJsonString();
        }
        else if (fit.Relaxed > 0)
        {
            logger.LogInformation("輸出結構有 {Unions} 個 union 型別欄位，超過 Claude 上限，已將 {Relaxed} 個可為 null 的欄位改為可省略。", fit.Unions, fit.Relaxed);
        }

        var body = new JsonObject
        {
            ["model"] = model.ModelName,
            ["max_tokens"] = model.MaxOutputTokens,
            ["system"] = system,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["content"] = content },
            },
        };
        if (fit.Schema is not null)
        {
            body["output_config"] = new JsonObject
            {
                ["format"] = new JsonObject { ["type"] = "json_schema", ["schema"] = fit.Schema },
            };
        }
        if (model.Temperature is double temperature) body["temperature"] = temperature;
        return body.ToJsonString();
    }
}

/// <summary>
/// 把使用者的 JSON Schema 轉成 Claude 結構化輸出可接受的形式（不修改原物件）：
/// 1. 每個物件補上 additionalProperties: false（任意鍵的字典型物件不支援，一律改為 false）
/// 2. 移除 API 不支援 / 不強制的限制（minimum、maximum、multipleOf、minLength、maxLength…），改寫進 description
/// 系統端在收到結果後，仍會用原本完整的 schema 驗證。
/// </summary>
internal static class AnthropicSchema
{
    /// <summary>Claude 結構化輸出的複雜度上限（整份 schema 合計）。</summary>
    public const int MaxUnionParameters = 16;
    public const int MaxOptionalParameters = 24;

    /// <param name="Schema">可送出的 schema；null 表示太複雜，應改用提示詞模式</param>
    /// <param name="Relaxed">改成「可省略」的可為 null 欄位數</param>
    public sealed record FitResult(JsonObject? Schema, int Unions, int Optional, int Relaxed);

    /// <summary>
    /// 讓 schema 符合複雜度上限。union 型別欄位超過上限時，把 ["T","null"] 這類單純的可為 null 欄位
    /// 改成 "T" 並從 required 移除（模型沒有值時省略，收到後由 <see cref="FillMissingNulls"/> 補 null）。
    /// 非必填欄位也不夠用時回傳 Schema = null。輸入的物件會被修改。
    /// </summary>
    public static FitResult Fit(JsonObject prepared)
    {
        var props = new List<(JsonObject Parent, string Name, JsonObject Node)>();
        CollectProperties(prepared, props, 0);
        int unions = props.Count(p => IsUnion(p.Node));
        int optional = props.Count(p => !IsRequired(p.Parent, p.Name));
        if (unions <= MaxUnionParameters && optional <= MaxOptionalParameters)
            return new FitResult(prepared, unions, optional, 0);

        var need = unions - MaxUnionParameters;
        var room = MaxOptionalParameters - optional;
        var candidates = props.Where(p => SimpleNullableType(p.Node) is not null && IsRequired(p.Parent, p.Name)).ToList();
        if (need > room || need > candidates.Count)
            return new FitResult(null, unions, optional, 0);

        foreach (var (parent, name, node) in candidates.Take(need))
        {
            node["type"] = SimpleNullableType(node);
            if (node["enum"] is JsonArray en)
                foreach (var v in en.Where(v => v is null).ToList()) en.Remove(v);
            var desc = node["description"]?.ToString();
            node["description"] = string.IsNullOrWhiteSpace(desc) ? "（沒有值時省略此欄位）" : $"{desc}（沒有值時省略此欄位）";
            if (parent["required"] is JsonArray req)
                foreach (var r in req.Where(r => r?.ToString() == name).ToList()) req.Remove(r);
        }
        return new FitResult(prepared, unions - need, optional + need, need);
    }

    /// <summary>原 schema 中「必填且可為 null」但結果缺少的欄位，補上 null（遞迴處理物件與陣列）。</summary>
    public static void FillMissingNulls(JsonNode? output, JsonNode? schema, int depth = 0)
    {
        if (depth > 64 || schema is not JsonObject s || output is null) return;
        if (output is JsonObject obj && s["properties"] is JsonObject props)
        {
            var required = (s["required"] as JsonArray)?.Select(r => r?.ToString()).ToHashSet() ?? [];
            foreach (var (name, child) in props)
            {
                if (!obj.ContainsKey(name))
                {
                    if (required.Contains(name) && AllowsNull(child)) obj[name] = null;
                }
                else FillMissingNulls(obj[name], child, depth + 1);
            }
        }
        else if (output is JsonArray arr && s["items"] is JsonObject items)
        {
            foreach (var el in arr) FillMissingNulls(el, items, depth + 1);
        }
    }

    private static void CollectProperties(JsonObject node, List<(JsonObject, string, JsonObject)> list, int depth)
    {
        if (depth > 64) return;
        if (node["properties"] is JsonObject props)
            foreach (var (name, child) in props)
                if (child is JsonObject c)
                {
                    list.Add((node, name, c));
                    CollectProperties(c, list, depth + 1);
                }
        if (node["items"] is JsonObject items) CollectProperties(items, list, depth + 1);
        foreach (var key in new[] { "anyOf", "oneOf", "allOf" })
            if (node[key] is JsonArray arr)
                foreach (var child in arr.OfType<JsonObject>()) CollectProperties(child, list, depth + 1);
        foreach (var key in new[] { "$defs", "definitions" })
            if (node[key] is JsonObject defs)
                foreach (var (_, child) in defs)
                    if (child is JsonObject c) CollectProperties(c, list, depth + 1);
    }

    private static bool IsUnion(JsonObject node) =>
        node["type"] is JsonArray { Count: > 1 } || node["anyOf"] is JsonArray || node["oneOf"] is JsonArray;

    private static bool IsRequired(JsonObject parent, string name) =>
        parent["required"] is JsonArray req && req.Any(r => r?.ToString() == name);

    /// <summary>["T","null"] → "T"；其他情況回傳 null。</summary>
    private static string? SimpleNullableType(JsonObject node)
    {
        if (node.ContainsKey("anyOf") || node.ContainsKey("oneOf")) return null;
        if (node["type"] is not JsonArray { Count: 2 } types) return null;
        var names = types.Select(t => t?.ToString()).ToList();
        if (!names.Contains("null")) return null;
        var other = names.First(n => n != "null");
        return other is null or "null" ? null : other;
    }

    private static bool AllowsNull(JsonNode? schema) => schema switch
    {
        JsonObject o when o["type"] is JsonArray ts => ts.Any(t => t?.ToString() == "null"),
        JsonObject o when o["type"] is JsonValue t => t.ToString() == "null",
        JsonObject o when o["anyOf"] is JsonArray any => any.Any(AllowsNull),
        JsonObject o when o["oneOf"] is JsonArray one => one.Any(AllowsNull),
        _ => false,
    };

    private static readonly string[] MovedToDescription =
        ["minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf", "minLength", "maxLength", "maxItems", "pattern"];

    public static JsonObject Prepare(JsonObject schema)
    {
        var copy = (JsonObject)schema.DeepClone();
        Visit(copy, 0);
        return copy;
    }

    private static void Visit(JsonNode? node, int depth)
    {
        if (depth > 64 || node is not JsonObject obj) return;

        var hints = new List<string>();
        foreach (var key in MovedToDescription)
        {
            if (obj[key] is { } value)
            {
                hints.Add($"{key}: {value.ToJsonString()}");
                obj.Remove(key);
            }
        }
        if (obj["minItems"] is JsonValue minItems && minItems.TryGetValue<double>(out var min) && min > 1)
        {
            hints.Add($"minItems: {min}");
            obj["minItems"] = 1;
        }
        if (hints.Count > 0)
        {
            var desc = obj["description"]?.ToString();
            obj["description"] = string.IsNullOrWhiteSpace(desc) ? $"（{string.Join("，", hints)}）" : $"{desc}（{string.Join("，", hints)}）";
        }

        var isObject = obj["type"] switch
        {
            JsonValue t => t.ToString() == "object",
            JsonArray ts => ts.Any(t => t?.ToString() == "object"),
            _ => obj.ContainsKey("properties"),
        };
        if (isObject) obj["additionalProperties"] = false;

        if (obj["properties"] is JsonObject props)
            foreach (var (_, child) in props.ToList()) Visit(child, depth + 1);
        if (obj["items"] is JsonObject items) Visit(items, depth + 1);
        foreach (var key in new[] { "anyOf", "oneOf", "allOf" })
            if (obj[key] is JsonArray arr)
                foreach (var child in arr.ToList()) Visit(child, depth + 1);
        foreach (var key in new[] { "$defs", "definitions" })
            if (obj[key] is JsonObject defs)
                foreach (var (_, child) in defs.ToList()) Visit(child, depth + 1);
    }
}
