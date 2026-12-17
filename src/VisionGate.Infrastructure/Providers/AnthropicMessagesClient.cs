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
/// 結構化輸出使用強制工具呼叫（tool_choice = submit_result，input_schema = 輸出結構）；PDF 以 document 區塊原生送出。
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
    public const string ToolName = "submit_result";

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
            switch (block["type"]?.ToString())
            {
                case "tool_use" when block["name"]?.ToString() == ToolName:
                    output = block["input"]?.DeepClone();
                    break;
                case "text":
                    text.Append(block["text"]?.ToString());
                    break;
            }
        }
        var raw = text.Length > 0 ? text.ToString() : null;
        output ??= ProviderHttp.ParseJsonText(raw);

        var usage = json["usage"];
        return new VisionResponse(
            output,
            raw ?? output?.ToJsonString(),
            json["stop_reason"]?.ToString(),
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
            ["tools"] = new JsonArray
            {
                new JsonObject
                {
                    ["name"] = ToolName,
                    ["description"] = "回傳辨識結果。必須呼叫此工具，參數即為完整的辨識結果。",
                    ["input_schema"] = request.OutputSchema.DeepClone(),
                },
            },
            ["tool_choice"] = new JsonObject { ["type"] = "tool", ["name"] = ToolName },
        };
        if (model.Temperature is double temperature) body["temperature"] = temperature;
        return body.ToJsonString();
    }
}
