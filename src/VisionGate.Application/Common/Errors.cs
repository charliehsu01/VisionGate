namespace VisionGate.Application.Common;

/// <summary>輸入驗證失敗（HTTP 400）。</summary>
public sealed class AppValidationException : Exception
{
    public AppValidationException(string message, IDictionary<string, string[]>? errors = null)
        : base(message)
    {
        Errors = errors ?? new Dictionary<string, string[]>();
    }

    public AppValidationException(string field, string message)
        : this(message, new Dictionary<string, string[]> { [field] = [message] })
    {
    }

    public IDictionary<string, string[]> Errors { get; }

    /// <summary>給呼叫端判斷的錯誤代碼。</summary>
    public string Code { get; init; } = "invalid_request";
}

/// <summary>找不到資源（HTTP 404）。</summary>
public sealed class NotFoundException(string message) : Exception(message);

/// <summary>資源狀態衝突，例如代碼重複（HTTP 409）。</summary>
public sealed class ConflictException(string message) : Exception(message);

/// <summary>沒有權限（HTTP 403）。</summary>
public sealed class ForbiddenException(string message) : Exception(message);

/// <summary>流量控制拒絕（HTTP 429）。</summary>
public sealed class AdmissionRejectedException(string code, string message, int retryAfterSeconds) : Exception(message)
{
    public string Code { get; } = code;

    public int RetryAfterSeconds { get; } = retryAfterSeconds;
}

/// <summary>簡單的欄位驗證收集器。</summary>
public sealed class ValidationBag
{
    private readonly Dictionary<string, List<string>> _errors = new(StringComparer.Ordinal);

    public bool HasErrors => _errors.Count > 0;

    public ValidationBag Add(string field, string message)
    {
        if (!_errors.TryGetValue(field, out var list)) _errors[field] = list = [];
        list.Add(message);
        return this;
    }

    public ValidationBag Require(string field, string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)) Add(field, $"請輸入{label}。");
        return this;
    }

    public void ThrowIfAny(string message = "輸入資料有誤，請檢查標示的欄位。")
    {
        if (HasErrors)
            throw new AppValidationException(message, _errors.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray()));
    }
}
