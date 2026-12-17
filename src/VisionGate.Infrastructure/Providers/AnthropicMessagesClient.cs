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
        var body = BuildBody(request);

        var bearer = connection.AuthMode == ConnectionAuthMode.EntraId
            ? await tokens.GetTokenAsync(connection.EffectiveTokenScope, ct)
            : null;
        if (bearer is null && string.IsNullOrEmpty(apiKey))
            throw new ProviderException($"連線「{connection.Name}」沒有 API 金鑰（或金鑰無法解密，請重新輸入）。", 401, false);

        var json = await ProviderHttp.SendAsync(http, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            else req.Headers.Add("x-api-key", apiKey);
            req.Headers.Add("anthropic-version", ApiVersion);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return req;
        }, connection.Name, logger, ct);

        JsonNode? output = null;
        var text = new StringBuilder();
        foreach (var block in (json["content"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (block["type"]?.ToString() == "text") text.Append(block["text"]?.ToString());
        }
        var raw = text.Length > 0 ? text.ToString() : null;
        output = ProviderHttp.ParseJsonText(raw);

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

    private string BuildBody(VisionRequest request)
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

        var body = new JsonObject
        {
            ["model"] = model.ModelName,
            ["max_tokens"] = model.MaxOutputTokens,
            ["system"] = request.SystemPrompt,
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "user", ["content"] = content },
            },
            ["output_config"] = new JsonObject
            {
                ["format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["schema"] = AnthropicSchema.Prepare(request.OutputSchema),
                },
            },
        };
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
    private static readonly string[] MovedToDescription =
        ["minimum", "maximum", "exclusiveMinimum", "exclusiveMaximum", "multipleOf", "minLength", "maxLength", "maxItems"];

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
