using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Models;

namespace VisionGate.Infrastructure.Providers;

/// <summary>
/// OpenAI Chat Completions 協定：Azure OpenAI（v1 路由或傳統 deployments 路由）、Foundry 的 /openai/v1，
/// 以及任何 OpenAI 相容服務（{基底網址}/chat/completions，Bearer 金鑰）。
/// 結構化輸出使用 response_format = json_schema；PDF 以 file 內容區塊送出（需模型支援），或在伺服器端先轉圖片。
/// OpenAI 相容服務的支援程度不一，遇到 HTTP 400 / 422 會依序降級重試（見 <see cref="Ladder"/>），
/// 並記住每個連線＋模型可用的組合，之後直接使用。
/// </summary>
public sealed class OpenAiChatClient(
    HttpClient http,
    ModelConnection connection,
    AiModel model,
    string? apiKey,
    AzureTokenProvider tokens,
    ILogger logger) : IVisionModelClient
{
    private enum OutputStyle
    {
        /// <summary>response_format = json_schema（強制符合結構）</summary>
        JsonSchema,
        /// <summary>response_format = json_object（只保證是 JSON，結構寫在提示詞）</summary>
        JsonObject,
        /// <summary>不帶 response_format，結構寫在提示詞</summary>
        Prompt,
    }

    private sealed record Profile(OutputStyle Style, bool MaxCompletionTokens, string Label);

    /// <summary>OpenAI 相容服務的降級順序：先用最嚴格、最新的參數，不支援再放寬。</summary>
    private static readonly Profile[] Ladder =
    [
        new(OutputStyle.JsonSchema, true, "json_schema + max_completion_tokens"),
        new(OutputStyle.JsonSchema, false, "json_schema + max_tokens"),
        new(OutputStyle.JsonObject, false, "json_object（結構寫在提示詞）"),
        new(OutputStyle.Prompt, false, "提示詞模式"),
    ];

    /// <summary>已試出可用的組合：連線 + 端點 + 模型 → Ladder 索引（服務重啟後重新偵測）。</summary>
    private static readonly ConcurrentDictionary<string, int> Learned = new();

    public async Task<VisionResponse> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        var compatible = connection.Kind == ConnectionKind.OpenAiCompatible;
        var classic = connection.Kind == ConnectionKind.AzureOpenAi && !string.IsNullOrWhiteSpace(connection.ApiVersion);
        var baseUrl = connection.Endpoint.TrimEnd('/');
        var url = compatible
            ? $"{baseUrl}/chat/completions"
            : classic
                ? $"{baseUrl}/openai/deployments/{Uri.EscapeDataString(model.ModelName)}/chat/completions?api-version={Uri.EscapeDataString(connection.ApiVersion!)}"
                : $"{baseUrl}/openai/v1/chat/completions";

        var bearer = connection.AuthMode == ConnectionAuthMode.EntraId
            ? await tokens.GetTokenAsync(connection.EffectiveTokenScope, ct)
            : compatible && !string.IsNullOrWhiteSpace(apiKey) ? apiKey : null;
        if (bearer is null && string.IsNullOrEmpty(apiKey) && !compatible)
            throw new ProviderException($"連線「{connection.Name}」沒有 API 金鑰（或金鑰無法解密，請重新輸入）。", 401, false);

        Task<JsonObject> Send(string body) => ProviderHttp.SendAsync(http, () =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            if (bearer is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            else if (!compatible) req.Headers.Add("api-key", apiKey);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return req;
        }, connection.Name, logger, ct);

        JsonObject json;
        if (!compatible)
        {
            json = await Send(BuildBody(request, includeModel: !classic, Ladder[0]));
        }
        else
        {
            var key = $"{connection.Id}|{baseUrl}|{model.ModelName}";
            var start = Learned.GetValueOrDefault(key, 0);
            ProviderException? firstError = null;
            JsonObject? result = null;
            for (var i = start; i < Ladder.Length && result is null; i++)
            {
                try
                {
                    result = await Send(BuildBody(request, includeModel: true, Ladder[i]));
                    if (i != start || !Learned.ContainsKey(key))
                    {
                        Learned[key] = i;
                        if (i > 0)
                            logger.LogInformation("連線「{Connection}」模型 {Model} 改用 {Profile}。", connection.Name, model.ModelName, Ladder[i].Label);
                    }
                }
                catch (ProviderException ex) when (ex.StatusCode is 400 or 422)
                {
                    // 參數不支援：放寬一級再試；全部失敗時回報第一個錯誤（通常最能說明原因）
                    firstError ??= ex;
                    logger.LogWarning("連線「{Connection}」不接受 {Profile}（{Message}），改用下一種方式。", connection.Name, Ladder[i].Label, ex.Message);
                }
            }
            json = result ?? throw firstError!;
        }

        var choice = json["choices"]?[0];
        var message = choice?["message"];
        var finish = choice?["finish_reason"]?.ToString();
        var refusal = message?["refusal"]?.ToString();
        if (!string.IsNullOrWhiteSpace(refusal))
            throw new ProviderException($"模型拒絕回答：{refusal}", null, false);
        if (finish == "content_filter")
            throw new ProviderException(compatible ? "內容被服務的安全篩選擋下。" : "內容被 Azure 內容篩選器擋下。", null, false);

        var text = message?["content"]?.ToString();
        var usage = json["usage"];
        var output = ProviderHttp.ParseJsonText(text);
        // 非強制格式時，模型可能省略可為 null 的欄位：補回 null，讓結果符合原本的結構
        if (compatible && output is JsonObject outObj) AnthropicSchema.FillMissingNulls(outObj, request.OutputSchema);
        return new VisionResponse(
            output,
            text,
            finish,
            usage?["prompt_tokens"]?.GetValue<int>() ?? 0,
            usage?["completion_tokens"]?.GetValue<int>() ?? 0);
    }

    private string BuildBody(VisionRequest request, bool includeModel, Profile profile)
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
                        ["type"] = "image_url",
                        ["image_url"] = new JsonObject
                        {
                            ["url"] = $"data:{i.MediaType};base64,{Convert.ToBase64String(i.Data)}",
                            ["detail"] = model.ImageDetail,
                        },
                    });
                    break;
                case PdfPart p:
                    content.Add(new JsonObject
                    {
                        ["type"] = "file",
                        ["file"] = new JsonObject
                        {
                            ["filename"] = p.FileName,
                            ["file_data"] = $"data:application/pdf;base64,{Convert.ToBase64String(p.Data)}",
                        },
                    });
                    break;
            }
        }

        var system = request.SystemPrompt;
        if (profile.Style != OutputStyle.JsonSchema)
        {
            // 不能強制結構：把結構寫進提示詞，結果仍由系統端驗證、不符時要求修正
            system += "\n\n## 輸出格式\n只輸出一個 JSON 物件，不要加 markdown 標記或任何其他文字。JSON 必須符合以下 JSON Schema（沒有值的欄位填 null）：\n"
                + request.OutputSchema.ToJsonString();
        }

        var body = new JsonObject
        {
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = system },
                new JsonObject { ["role"] = "user", ["content"] = content },
            },
        };
        switch (profile.Style)
        {
            case OutputStyle.JsonSchema:
                body["response_format"] = new JsonObject
                {
                    ["type"] = "json_schema",
                    ["json_schema"] = new JsonObject
                    {
                        ["name"] = "recognition_result",
                        ["schema"] = request.OutputSchema.DeepClone(),
                        ["strict"] = request.StrictSchema,
                    },
                };
                break;
            case OutputStyle.JsonObject:
                body["response_format"] = new JsonObject { ["type"] = "json_object" };
                break;
        }
        // 新模型（o 系列、GPT-5）只接受 max_completion_tokens；舊版相容服務只認得 max_tokens
        body[profile.MaxCompletionTokens ? "max_completion_tokens" : "max_tokens"] = model.MaxOutputTokens;
        if (includeModel) body["model"] = model.ModelName;
        if (model.Temperature is double temperature) body["temperature"] = temperature;
        if (!string.IsNullOrWhiteSpace(model.ReasoningEffort)) body["reasoning_effort"] = model.ReasoningEffort;
        return body.ToJsonString();
    }
}
