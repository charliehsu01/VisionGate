using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using VisionGate.Application.Abstractions;
using VisionGate.Domain.Connections;

namespace VisionGate.Infrastructure.Providers;

/// <summary>
/// 以「列出模型」API 測試連線：
/// Anthropic：GET /v1/models；Foundry（Claude）：GET /anthropic/v1/models；
/// Azure OpenAI / Foundry（OpenAI 相容）：GET /openai/v1/models，或傳統路由 GET /openai/models?api-version=…
/// OpenAI 相容：GET {基底網址}/models（Bearer 金鑰，可不填）。
/// 部分端點不提供模型清單（404），此時只能確認網址可達，認證需在模型頁測試。
/// </summary>
public sealed class ConnectionTester(IHttpClientFactory httpFactory, AzureTokenProvider tokens) : IConnectionTester
{
    public async Task<ConnectionTestResult> TestAsync(ModelConnection connection, string? apiKey, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var baseUrl = connection.Endpoint.TrimEnd('/');
        var compatible = connection.Kind == ConnectionKind.OpenAiCompatible;
        var url = compatible
            ? $"{baseUrl}/models"
            : connection.Protocol == WireProtocol.AnthropicMessages
                ? connection.Kind == ConnectionKind.Foundry ? $"{baseUrl}/anthropic/v1/models" : $"{baseUrl}/v1/models"
                : connection.Kind == ConnectionKind.AzureOpenAi && !string.IsNullOrWhiteSpace(connection.ApiVersion)
                    ? $"{baseUrl}/openai/models?api-version={Uri.EscapeDataString(connection.ApiVersion!)}"
                    : $"{baseUrl}/openai/v1/models";

        string? bearer = null;
        try
        {
            if (connection.AuthMode == ConnectionAuthMode.EntraId)
                bearer = await tokens.GetTokenAsync(connection.EffectiveTokenScope, ct);
            else if (string.IsNullOrWhiteSpace(apiKey) && !compatible)
                return Fail("沒有 API 金鑰（或已儲存的金鑰無法解密，請重新輸入）。");
        }
        catch (ProviderException ex)
        {
            return Fail(ex.Message);
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        else if (compatible)
        {
            if (!string.IsNullOrWhiteSpace(apiKey)) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }
        else if (connection.Protocol == WireProtocol.AnthropicMessages) request.Headers.Add("x-api-key", apiKey);
        else request.Headers.Add("api-key", apiKey);
        if (connection.Protocol == WireProtocol.AnthropicMessages) request.Headers.Add("anthropic-version", AnthropicMessagesClient.ApiVersion);

        HttpResponseMessage response;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(connection.TimeoutSeconds, 5, 30)));
            response = await httpFactory.CreateClient(VisionClientFactory.HttpClientName).SendAsync(request, cts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail("連線逾時，請確認端點網址與網路（防火牆、Proxy）。");
        }
        catch (HttpRequestException ex)
        {
            return Fail($"無法連線到 {new Uri(url).Host}：{ex.Message}");
        }

        using (response)
        {
            var status = (int)response.StatusCode;
            var text = await response.Content.ReadAsStringAsync(ct);
            var ms = (int)sw.ElapsedMilliseconds;

            if (response.IsSuccessStatusCode)
            {
                var models = ParseModels(text);
                var message = models.Count > 0
                    ? $"連線成功，認證有效。可用模型 / 部署 {models.Count} 個。"
                    : "連線成功，認證有效。";
                return new ConnectionTestResult(true, message, ms, status, models);
            }

            var detail = ExtractError(text);
            return status switch
            {
                401 or 403 => new ConnectionTestResult(false, $"認證失敗（HTTP {status}）：金鑰錯誤、已撤銷，或沒有權限。{detail}", ms, status, []),
                404 => new ConnectionTestResult(true,
                    "網址可以連線，但這個端點不提供模型清單，無法在這裡確認金鑰。請建立模型後在「模型」頁按「測試」。", ms, status, []),
                429 => new ConnectionTestResult(true, "連線與認證正常，但目前達到速率上限（HTTP 429）。", ms, status, []),
                _ => new ConnectionTestResult(false, $"服務回應 HTTP {status}。{detail}", ms, status, []),
            };
        }

        ConnectionTestResult Fail(string message) => new(false, message, (int)sw.ElapsedMilliseconds, null, []);
    }

    private static List<string> ParseModels(string text)
    {
        try
        {
            if (JsonNode.Parse(text)?["data"] is not JsonArray data) return [];
            return data.OfType<JsonObject>()
                .Select(m => m["id"]?.ToString())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .Distinct()
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase)
                .Take(200)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string ExtractError(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject o)
            {
                var msg = o["error"]?["message"]?.ToString() ?? o["message"]?.ToString();
                if (!string.IsNullOrWhiteSpace(msg)) return msg;
            }
        }
        catch (JsonException)
        {
        }
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
