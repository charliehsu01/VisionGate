using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Domain.Users;

namespace VisionGate.Application.Settings;

/// <summary>佇列、流量與保存期限設定。存在資料庫，修改後立即生效。</summary>
public sealed record QueueSettings
{
    /// <summary>同時執行的工作數（整台服務）。</summary>
    public int WorkerCount { get; init; } = 4;

    /// <summary>佇列中最多等待的工作數，超過即依呼叫端的溢出模式處理。</summary>
    public int MaxQueueLength { get; init; } = 200;

    /// <summary>佇列中檔案合計最多佔用多少記憶體（MB）。檔案只存在記憶體，不落地。</summary>
    public int MaxQueuedMegabytes { get; init; } = 512;

    /// <summary>溢出模式為「等候」時，最多等多久（秒）。</summary>
    public int AdmissionWaitSeconds { get; init; } = 30;

    /// <summary>同步呼叫最多等多久（秒），逾時改回 202 與工作編號，結果之後查詢。</summary>
    public int SyncWaitSeconds { get; init; } = 60;

    /// <summary>單一工作最長執行時間（秒，含所有模型嘗試）。</summary>
    public int JobTimeoutSeconds { get; init; } = 600;

    public int MaxFileSizeMegabytes { get; init; } = 20;

    public int MaxFilesPerJob { get; init; } = 20;

    /// <summary>工作紀錄與結果保存天數；0 表示永久保存。</summary>
    public int ResultRetentionDays { get; init; } = 30;

    public QueueSettings Normalize() => this with
    {
        WorkerCount = Math.Clamp(WorkerCount, 1, 256),
        MaxQueueLength = Math.Clamp(MaxQueueLength, 1, 100_000),
        MaxQueuedMegabytes = Math.Clamp(MaxQueuedMegabytes, 16, 64 * 1024),
        AdmissionWaitSeconds = Math.Clamp(AdmissionWaitSeconds, 0, 600),
        SyncWaitSeconds = Math.Clamp(SyncWaitSeconds, 0, 600),
        JobTimeoutSeconds = Math.Clamp(JobTimeoutSeconds, 10, 7200),
        MaxFileSizeMegabytes = Math.Clamp(MaxFileSizeMegabytes, 1, 500),
        MaxFilesPerJob = Math.Clamp(MaxFilesPerJob, 1, 500),
        ResultRetentionDays = Math.Clamp(ResultRetentionDays, 0, 3650),
    };
}

/// <summary>讀寫系統設定。設定值快取在記憶體，多台部署時最多延遲 30 秒同步。</summary>
public sealed class SettingsService(IAppDbContext db, IMemoryCache cache)
{
    public const string QueueKey = "queue";
    private const string CacheKey = "settings:queue";

    public async Task<QueueSettings> GetQueueAsync(CancellationToken ct)
    {
        if (cache.TryGetValue(CacheKey, out QueueSettings? cached) && cached is not null) return cached;
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == QueueKey, ct);
        var value = (AppJson.Deserialize<QueueSettings>(row?.Value) ?? new QueueSettings()).Normalize();
        cache.Set(CacheKey, value, TimeSpan.FromSeconds(30));
        return value;
    }

    public async Task<QueueSettings> SaveQueueAsync(QueueSettings settings, CancellationToken ct)
    {
        var value = settings.Normalize();
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == QueueKey, ct);
        if (row is null)
        {
            row = new SystemSetting { Key = QueueKey };
            db.Settings.Add(row);
        }
        row.Value = AppJson.Serialize(value);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        cache.Set(CacheKey, value, TimeSpan.FromSeconds(30));
        return value;
    }
}
