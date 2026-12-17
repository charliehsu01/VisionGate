using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Models;

namespace VisionGate.Infrastructure.Providers;

/// <summary>
/// OpenAI Chat Completions 協定：Azure OpenAI（v1 路由或傳統 deployments 路由）與 Foundry 的 /openai/v1。
/// 結構化輸出使用 response_format = json_schema；PDF 以 file 內容區塊送出（需模型支援），或在伺服器端先轉圖片。
/// </summary>
public sealed class OpenAiChatClient(
    HttpClient http,
    ModelConnection connection,
    AiModel model,
    string? apiKey,
    AzureTokenProvider tokens,
    ILogger logger) : IVisionModelClient
{
    public async Task<VisionResponse> CompleteAsync(VisionRequest request, CancellationToken ct)
    {
        var classic = connection.Kind == ConnectionKind.AzureOpenAi && !string.IsNullOrWhiteSpace(connection.ApiVersion);
        var url = classic
            ? $"{connection.Endpoint.TrimEnd('/')}/openai/deployments/{Uri.EscapeDataString(model.ModelName)}/chat/completions?api-version={Uri.EscapeDataString(connection.ApiVersion!)}"
            : $"{connection.Endpoint.TrimEnd('/')}/openai/v1/chat/completions";

        var body = BuildBody(request, includeModel: !classic);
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
            else req.Headers.Add("api-key", apiKey);
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return req;
        }, connection.Name, logger, ct);

        var choice = json["choices"]?[0];
        var message = choice?["message"];
        var finish = choice?["finish_reason"]?.ToString();
        var refusal = message?["refusal"]?.ToString();
        if (!string.IsNullOrWhiteSpace(refusal))
            throw new ProviderException($"模型拒絕回答：{refusal}", null, false);
        if (finish == "content_filter")
            throw new ProviderException("內容被 Azure 內容篩選器擋下。", null, false);

        var text = message?["content"]?.ToString();
        var usage = json["usage"];
        return new VisionResponse(
            ProviderHttp.ParseJsonText(text),
            text,
            finish,
            usage?["prompt_tokens"]?.GetValue<int>() ?? 0,
            usage?["completion_tokens"]?.GetValue<int>() ?? 0);
    }

    private string BuildBody(VisionRequest request, bool includeModel)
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

        var body = new JsonObject
        {
            ["messages"] = new JsonArray
            {
                new JsonObject { ["role"] = "system", ["content"] = request.SystemPrompt },
                new JsonObject { ["role"] = "user", ["content"] = content },
            },
            ["response_format"] = new JsonObject
            {
                ["type"] = "json_schema",
                ["json_schema"] = new JsonObject
                {
                    ["name"] = "recognition_result",
                    ["schema"] = request.OutputSchema.DeepClone(),
                    ["strict"] = request.StrictSchema,
                },
            },
            ["max_completion_tokens"] = model.MaxOutputTokens,
        };
        if (includeModel) body["model"] = model.ModelName;
        if (model.Temperature is double temperature) body["temperature"] = temperature;
        if (!string.IsNullOrWhiteSpace(model.ReasoningEffort)) body["reasoning_effort"] = model.ReasoningEffort;
        return body.ToJsonString();
    }
}
