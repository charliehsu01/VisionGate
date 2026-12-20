namespace VisionGate.Domain.Recognizers;

/// <summary>一個辨識設定。呼叫端以 <see cref="Code"/> 呼叫。</summary>
public sealed class Recognizer
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>呼叫代碼：小寫英數、連字號、底線，例如 invoice、id-card。</summary>
    public string Code { get; set; } = "";

    public string Name { get; set; } = "";

    public string? Description { get; set; }

    public bool IsEnabled { get; set; } = true;

    /// <summary>目前對外的版本；null 表示尚未發佈。</summary>
    public int? PublishedVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public List<RecognizerVersion> Versions { get; set; } = [];
}

public enum VersionStatus
{
    Draft,
    Published,
    Archived,
}

public enum ModelStrategy
{
    /// <summary>只使用第一個模型。</summary>
    Single,

    /// <summary>依序嘗試：前一個模型失敗或逾時才換下一個。</summary>
    Fallback,
}

/// <summary>
/// 辨識設定的一個版本。已發佈的版本內容不再變動；修改時建立新的草稿。
/// </summary>
public sealed class RecognizerVersion
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid RecognizerId { get; set; }

    public Recognizer? Recognizer { get; set; }

    public int Version { get; set; }

    public VersionStatus Status { get; set; } = VersionStatus.Draft;

    public string SystemPrompt { get; set; } = "";

    /// <summary>辨識指示（送給模型的使用者訊息，放在檔案之後），可用 {{參數名稱}} 代入呼叫端參數（系統提示詞也可以）。</summary>
    public string UserPromptTemplate { get; set; } = "";

    /// <summary>參數定義（JSON 陣列，見 ParameterDefinition）。</summary>
    public string ParametersJson { get; set; } = "[]";

    /// <summary>輸出結構（JSON Schema，根節點必須是 object）。</summary>
    public string OutputSchemaJson { get; set; } = "{\"type\":\"object\",\"properties\":{}}";

    /// <summary>OpenAI 結構化輸出的 strict 模式（所有欄位必須 required 且 additionalProperties=false）。</summary>
    public bool StrictSchema { get; set; }

    public ModelStrategy ModelStrategy { get; set; } = ModelStrategy.Fallback;

    /// <summary>依優先順序排列的模型 Id（JSON 陣列）。</summary>
    public string ModelIdsJson { get; set; } = "[]";

    /// <summary>輸出不符合結構時，把錯誤回饋給模型修正的次數。</summary>
    public int RepairAttempts { get; set; } = 1;

    /// <summary>單次最多幾個檔案。</summary>
    public int MaxFiles { get; set; } = 10;

    /// <summary>是否請模型回報信心分數（結果外層另外回傳，不影響輸出結構）。</summary>
    public bool ConfidenceEnabled { get; set; } = true;

    /// <summary>信心分數低於此值（0–1）時標記為「待複核」。</summary>
    public double ReviewThreshold { get; set; } = 0.8;

    public string? Notes { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? PublishedAt { get; set; }
}
