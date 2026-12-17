using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;
using Azure.Identity;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;

namespace VisionGate.Infrastructure.Providers;

internal static class ProviderHttp
{
    /// <summary>送出請求；429 / 5xx 依 Retry-After 退避重試（最多 3 次），其他錯誤轉成 <see cref="ProviderException"/>。</summary>
    public static async Task<JsonObject> SendAsync(
        HttpClient http, Func<HttpRequestMessage> createRequest, string provider, ILogger logger, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            using var request = createRequest();
            HttpResponseMessage response;
            try
            {
                response = await http.SendAsync(request, ct);
            }
            catch (HttpRequestException ex)
            {
                if (attempt < 3)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt), ct);
                    continue;
                }
                throw new ProviderException($"{provider} 無法連線：{ex.Message}", null, true, ex);
            }

            using (response)
            {
                var text = await response.Content.ReadAsStringAsync(ct);
                var status = (int)response.StatusCode;
                if ((status == 429 || status >= 500) && attempt < 3)
                {
                    var delay = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(Math.Pow(2, attempt));
                    if (delay > TimeSpan.FromSeconds(30)) delay = TimeSpan.FromSeconds(30);
                    logger.LogWarning("{Provider} 回應 {Status}，{Delay} 後重試", provider, status, delay);
                    await Task.Delay(delay, ct);
                    continue;
                }

                if (!response.IsSuccessStatusCode)
                {
                    var retryable = status is 408 or 429 or >= 500;
                    throw new ProviderException($"{provider} 回應 HTTP {status}：{ExtractError(text)}", status, retryable);
                }

                try
                {
                    return JsonNode.Parse(text) as JsonObject ?? throw new ProviderException($"{provider} 回應不是 JSON 物件。");
                }
                catch (JsonException ex)
                {
                    throw new ProviderException($"{provider} 回應不是 JSON：{ex.Message}", status, true, ex);
                }
            }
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
        return text.Length > 600 ? text[..600] + "…" : text;
    }

    /// <summary>從模型輸出的文字中取出 JSON（容忍 ```json 包裝）。</summary>
    public static JsonNode? ParseJsonText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim();
        if (s.StartsWith("```", StringComparison.Ordinal))
        {
            var firstNewLine = s.IndexOf('\n', StringComparison.Ordinal);
            var lastFence = s.LastIndexOf("```", StringComparison.Ordinal);
            if (firstNewLine > 0 && lastFence > firstNewLine) s = s[(firstNewLine + 1)..lastFence].Trim();
        }
        try { return JsonNode.Parse(s); }
        catch (JsonException)
        {
            var start = s.IndexOf('{', StringComparison.Ordinal);
            var end = s.LastIndexOf('}');
            if (start >= 0 && end > start)
            {
                try { return JsonNode.Parse(s[start..(end + 1)]); }
                catch (JsonException) { }
            }
            return null;
        }
    }
}

/// <summary>Microsoft Entra ID 權杖（DefaultAzureCredential），依範圍快取到到期前 5 分鐘。</summary>
public sealed class AzureTokenProvider
{
    private readonly Lazy<TokenCredential> _credential = new(() => new DefaultAzureCredential());
    private readonly ConcurrentDictionary<string, AccessToken> _cache = new(StringComparer.Ordinal);

    public async Task<string> GetTokenAsync(string scope, CancellationToken ct)
    {
        if (_cache.TryGetValue(scope, out var cached) && cached.ExpiresOn > DateTimeOffset.UtcNow.AddMinutes(5))
            return cached.Token;
        try
        {
            var token = await _credential.Value.GetTokenAsync(new TokenRequestContext([scope]), ct);
            _cache[scope] = token;
            return token.Token;
        }
        catch (AuthenticationFailedException ex)
        {
            throw new ProviderException($"Entra ID 取得權杖失敗：{ex.Message}", (int)HttpStatusCode.Unauthorized, false, ex);
        }
    }
}
