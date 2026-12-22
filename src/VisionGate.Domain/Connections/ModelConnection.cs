namespace VisionGate.Domain.Connections;

/// <summary>模型服務的種類（UI 上的選項）。</summary>
public enum ConnectionKind
{
    /// <summary>Azure OpenAI 資源（https://{name}.openai.azure.com）。</summary>
    AzureOpenAi,

    /// <summary>Microsoft Foundry 資源（https://{name}.services.ai.azure.com）。</summary>
    Foundry,

    /// <summary>Anthropic Claude API（https://api.anthropic.com）。</summary>
    Anthropic,

    /// <summary>
    /// 任何 OpenAI 相容的 Chat Completions 服務：OpenAI 官方、Ollama、vLLM、LM Studio、Gemini、OpenRouter…
    /// Endpoint 為基底網址（通常以 /v1 結尾），呼叫 {Endpoint}/chat/completions，金鑰用 Bearer（本機服務可不填）。
    /// </summary>
    OpenAiCompatible,
}

/// <summary>
/// 實際送出請求時使用的協定。Foundry 依部署的模型不同，
/// OpenAI 系列與開源模型走 OpenAI v1，Claude 走 Anthropic Messages。
/// </summary>
public enum WireProtocol
{
    OpenAiChatCompletions,
    AnthropicMessages,
}

public enum ConnectionAuthMode
{
    /// <summary>API 金鑰。</summary>
    ApiKey,

    /// <summary>Microsoft Entra ID（DefaultAzureCredential：受控識別、環境變數、az login…）。</summary>
    EntraId,
}

/// <summary>一組模型服務的端點與認證。</summary>
public sealed class ModelConnection
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    public ConnectionKind Kind { get; set; }

    /// <summary>Foundry 專用：此連線上的模型使用哪一種協定。其他種類由 Kind 決定。</summary>
    public WireProtocol FoundryProtocol { get; set; } = WireProtocol.OpenAiChatCompletions;

    /// <summary>
    /// 資源根網址，例如 https://contoso.openai.azure.com、https://contoso.services.ai.azure.com、https://api.anthropic.com；
    /// OpenAI 相容服務則為基底網址，例如 https://api.openai.com/v1、http://localhost:11434/v1。
    /// </summary>
    public string Endpoint { get; set; } = "";

    /// <summary>
    /// 實際呼叫用的根網址。Azure OpenAI、Foundry、Anthropic 只取「https://主機名稱」，
    /// 不論入口網站給的是專案端點（/api/projects/…）或含 /openai/v1/chat/completions 的完整網址都能用；
    /// OpenAI 相容服務保留路徑（基底網址通常以 /v1 結尾）。
    /// </summary>
    public string BaseUrl => RootUrl(Endpoint, Kind);

    public static string RootUrl(string endpoint, ConnectionKind kind)
    {
        var e = endpoint.Trim().TrimEnd('/');
        if (kind == ConnectionKind.OpenAiCompatible) return e;
        return Uri.TryCreate(e, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http"
            ? uri.GetLeftPart(UriPartial.Authority)
            : e;
    }

    public ConnectionAuthMode AuthMode { get; set; } = ConnectionAuthMode.ApiKey;

    /// <summary>以 Data Protection 加密後的 API 金鑰。</summary>
    public string? ApiKeyProtected { get; set; }

    /// <summary>
    /// Azure OpenAI 專用：留空使用 v1 路由（/openai/v1，不帶 api-version，部署名稱放在 model 欄位）；
    /// 填入版本（例如 2024-10-21）則使用傳統路由 /openai/deployments/{deployment}/chat/completions。
    /// </summary>
    public string? ApiVersion { get; set; }

    /// <summary>Entra ID 權杖範圍；留空依種類使用預設值。</summary>
    public string? TokenScope { get; set; }

    /// <summary>單次請求逾時（秒）。</summary>
    public int TimeoutSeconds { get; set; } = 180;

    public bool IsEnabled { get; set; } = true;

    public string? Notes { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public WireProtocol Protocol => Kind switch
    {
        ConnectionKind.Anthropic => WireProtocol.AnthropicMessages,
        ConnectionKind.Foundry => FoundryProtocol,
        _ => WireProtocol.OpenAiChatCompletions,
    };

    public string EffectiveTokenScope => !string.IsNullOrWhiteSpace(TokenScope)
        ? TokenScope!
        : Kind == ConnectionKind.Foundry ? "https://ai.azure.com/.default" : "https://cognitiveservices.azure.com/.default";
}
