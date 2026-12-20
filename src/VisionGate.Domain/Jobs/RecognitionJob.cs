namespace VisionGate.Domain.Jobs;

public enum JobStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Canceled,
}

public enum JobSource
{
    /// <summary>呼叫端 API。</summary>
    Api,

    /// <summary>管理介面的實驗室。</summary>
    Playground,
}

/// <summary>
/// 一次辨識工作。只保存檔案摘要（名稱、類型、大小、頁數），不保存檔案內容。
/// </summary>
public sealed class RecognitionJob
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public JobSource Source { get; set; }

    public Guid? ClientAppId { get; set; }

    public string? ClientAppName { get; set; }

    public Guid RecognizerId { get; set; }

    public string RecognizerCode { get; set; } = "";

    /// <summary>0 表示草稿（只會出現在實驗室）。</summary>
    public int Version { get; set; }

    public JobStatus Status { get; set; } = JobStatus.Queued;

    /// <summary>呼叫端是否在同一個請求中等待結果。</summary>
    public bool Synchronous { get; set; }

    public string ParamsJson { get; set; } = "{}";

    /// <summary>呼叫端指定的模型名稱（若有）。</summary>
    public string? RequestedModel { get; set; }

    public int FileCount { get; set; }

    public long TotalBytes { get; set; }

    /// <summary>檔案摘要（JSON 陣列）。</summary>
    public string FilesJson { get; set; } = "[]";

    /// <summary>最後產生結果（或最後嘗試）的模型。</summary>
    public Guid? ModelId { get; set; }

    public string? ModelName { get; set; }

    /// <summary>每次模型嘗試的紀錄（JSON 陣列）。</summary>
    public string AttemptsJson { get; set; } = "[]";

    public string? ResultJson { get; set; }

    /// <summary>結果是否符合輸出結構；null 表示沒有結果。</summary>
    public bool? IsValid { get; set; }

    public string? ValidationErrorsJson { get; set; }

    /// <summary>整體信心分數（0–1）；未啟用或沒有結果時為 null。</summary>
    public double? Confidence { get; set; }

    /// <summary>是否需要人工複核（信心低於門檻、結構不符…）。</summary>
    public bool? NeedsReview { get; set; }

    /// <summary>信心分數明細（JSON，見 ConfidenceReport）。</summary>
    public string? ConfidenceJson { get; set; }

    public string? ErrorCode { get; set; }

    public string? Error { get; set; }

    public int InputTokens { get; set; }

    public int OutputTokens { get; set; }

    public decimal? EstimatedCost { get; set; }

    /// <summary>受理此工作的服務執行個體（多台部署時用來回收重啟前未完成的工作）。</summary>
    public string InstanceName { get; set; } = "";

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? StartedAt { get; set; }

    public DateTimeOffset? CompletedAt { get; set; }

    public int? QueueMs { get; set; }

    public int? DurationMs { get; set; }

    public string? CallbackStatus { get; set; }

    public bool IsFinished => Status is JobStatus.Succeeded or JobStatus.Failed or JobStatus.Canceled;
}
