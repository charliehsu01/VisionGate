using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Settings;
using VisionGate.Domain.Jobs;

namespace VisionGate.Application.Processing;

/// <summary>執行佇列中的一個工作，並把結果寫回資料庫。</summary>
public sealed class JobRunner(
    IServiceScopeFactory scopes,
    RecognitionExecutor executor,
    ICallbackQueue callbacks,
    ILogger<JobRunner> logger)
{
    public async Task RunAsync(QueuedJob job, CancellationToken stopping)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var settings = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetQueueAsync(stopping);

        var entity = await db.Jobs.FirstOrDefaultAsync(j => j.Id == job.JobId, stopping);
        if (entity is null) return;

        if (job.Cancellation.IsCancellationRequested)
        {
            entity.Status = JobStatus.Canceled;
            entity.ErrorCode = "canceled";
            entity.Error = "工作在開始前已取消。";
            entity.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
            return;
        }

        var started = DateTimeOffset.UtcNow;
        entity.Status = JobStatus.Running;
        entity.StartedAt = started;
        entity.QueueMs = (int)(started - entity.CreatedAt).TotalMilliseconds;
        await db.SaveChangesAsync(stopping);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(stopping, job.Cancellation.Token);
        cts.CancelAfter(TimeSpan.FromSeconds(settings.JobTimeoutSeconds));
        try
        {
            var outcome = await executor.ExecuteAsync(job.Plan, job.Files, cts.Token);
            JobMapper.Apply(entity, outcome);
        }
        catch (OperationCanceledException)
        {
            if (job.Cancellation.IsCancellationRequested)
            {
                entity.Status = JobStatus.Canceled;
                entity.ErrorCode = "canceled";
                entity.Error = "工作已取消。";
            }
            else if (stopping.IsCancellationRequested)
            {
                entity.Status = JobStatus.Failed;
                entity.ErrorCode = "service_stopping";
                entity.Error = "服務正在停止，工作未完成。檔案不會保存，請重新送出。";
            }
            else
            {
                entity.Status = JobStatus.Failed;
                entity.ErrorCode = "timeout";
                entity.Error = $"工作超過 {settings.JobTimeoutSeconds} 秒未完成。";
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "工作 {JobId} 執行失敗", job.JobId);
            entity.Status = JobStatus.Failed;
            entity.ErrorCode = "internal_error";
            entity.Error = $"系統錯誤：{ex.Message}";
        }

        entity.CompletedAt = DateTimeOffset.UtcNow;
        entity.DurationMs = (int)(entity.CompletedAt.Value - started).TotalMilliseconds;
        await db.SaveChangesAsync(CancellationToken.None);

        if (entity is { Source: JobSource.Api, Synchronous: false, ClientAppId: not null })
            callbacks.Enqueue(entity.Id);
    }
}

public static class JobMapper
{
    public static void Apply(RecognitionJob entity, ExecutionOutcome outcome)
    {
        entity.Status = outcome.Succeeded ? JobStatus.Succeeded : JobStatus.Failed;
        entity.ResultJson = outcome.Result?.ToJsonString(AppJson.Options);
        entity.IsValid = outcome.IsValid;
        entity.ValidationErrorsJson = outcome.ValidationErrors.Count > 0 ? AppJson.Serialize(outcome.ValidationErrors) : null;
        entity.ModelId = outcome.Model?.Id ?? outcome.Attempts.LastOrDefault()?.ModelId;
        entity.ModelName = outcome.Model?.Name ?? outcome.Attempts.LastOrDefault()?.Model;
        entity.AttemptsJson = AppJson.Serialize(new { attempts = outcome.Attempts, warnings = outcome.Warnings });
        entity.InputTokens = outcome.InputTokens;
        entity.OutputTokens = outcome.OutputTokens;
        entity.EstimatedCost = outcome.EstimatedCost;
        entity.ErrorCode = outcome.ErrorCode;
        entity.Error = outcome.Error;
        entity.Confidence = outcome.Confidence?.Overall;
        entity.NeedsReview = outcome.Confidence?.NeedsReview ?? (outcome.Result is not null && outcome.IsValid == false ? true : null);
        entity.ConfidenceJson = outcome.Confidence is null ? null : AppJson.Serialize(outcome.Confidence);
    }
}
