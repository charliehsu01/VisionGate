namespace VisionGate.Domain.Clients;

/// <summary>超過上限時的處理方式。</summary>
public enum OverflowMode
{
    /// <summary>立即回 429（附 Retry-After）。</summary>
    Reject,

    /// <summary>等候空位，最多等待系統設定的「排隊等候秒數」，仍無空位才回 429。</summary>
    Wait,
}

/// <summary>呼叫端應用程式，每個呼叫端有一把 API 金鑰。</summary>
public sealed class ClientApp
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    /// <summary>金鑰前 10 碼，用於辨認（不可用來呼叫）。</summary>
    public string KeyPrefix { get; set; } = "";

    /// <summary>金鑰的 SHA-256（十六進位）。系統不保存金鑰原文。</summary>
    public string KeyHash { get; set; } = "";

    public bool IsEnabled { get; set; } = true;

    /// <summary>允許呼叫的辨識代碼（JSON 陣列）；空陣列表示全部允許。</summary>
    public string AllowedRecognizersJson { get; set; } = "[]";

    /// <summary>是否允許呼叫端指定模型（還需辨識設定也允許該模型）。</summary>
    public bool AllowModelOverride { get; set; }

    /// <summary>此呼叫端同時在佇列中 + 執行中的工作上限；0 表示不限制（仍受全域上限約束）。</summary>
    public int MaxPendingJobs { get; set; } = 20;

    /// <summary>每分鐘最多送出幾個工作；0 表示不限制。</summary>
    public int RequestsPerMinute { get; set; } = 120;

    public OverflowMode OverflowMode { get; set; } = OverflowMode.Reject;

    /// <summary>非同步工作完成後通知的網址（POST JSON）；留空不通知。只能由管理員設定，避免 SSRF。</summary>
    public string? CallbackUrl { get; set; }

    /// <summary>結果通知簽章用的密鑰（加密保存）。</summary>
    public string? CallbackSecretProtected { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastUsedAt { get; set; }
}
