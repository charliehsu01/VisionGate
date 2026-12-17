using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Settings;
using VisionGate.Domain.Clients;
using VisionGate.Domain.Jobs;

namespace VisionGate.Application.Processing;

public sealed record SubmitRequest(
    string Recognizer,
    IReadOnlyList<InputFile> Files,
    JsonObject? Parameters,
    string? Model,
    bool Synchronous);

public sealed record JobUsage(int InputTokens, int OutputTokens, decimal? EstimatedCost);

public sealed record JobError(string Code, string Message);

/// <summary>回給呼叫端的工作狀態與結果。</summary>
public sealed record PublicJobDto(
    Guid JobId,
    JobStatus Status,
    string Recognizer,
    int Version,
    string? Model,
    bool? Valid,
    JsonNode? Result,
    IReadOnlyList<string>? ValidationErrors,
    ConfidenceReport? Confidence,
    JobError? Error,
    JobUsage Usage,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CreatedAt,
    DateTimeOffset? CompletedAt,
    int? QueueMs,
    int? DurationMs);

public sealed record JobInstance(string Name);

/// <summary>呼叫端 API 的工作受理、查詢與取消。</summary>
public sealed class JobService(
    IAppDbContext db,
    PlanBuilder plans,
    SettingsService settingsService,
    JobQueue queue,
    ClientRateLimiter rateLimiter,
    JobInstance instance)
{
    public async Task<(RecognitionJob Job, QueuedJob Queued)> SubmitAsync(SubmitRequest request, ClientApp client, CancellationToken ct)
    {
        var settings = await settingsService.GetQueueAsync(ct);
        var (recognizer, version) = await plans.ResolvePublishedAsync(request.Recognizer, ct);

        var allowed = AppJson.Deserialize<List<string>>(client.AllowedRecognizersJson, []) ?? [];
        if (allowed.Count > 0 && !allowed.Contains(recognizer.Code, StringComparer.OrdinalIgnoreCase))
            throw new ForbiddenException($"此呼叫端沒有權限使用辨識設定「{recognizer.Code}」。");

        plans.ValidateFiles(request.Files, version, settings);

        var models = await plans.LoadModelsAsync(version, null, ct);
        if (!string.IsNullOrWhiteSpace(request.Model))
        {
            if (!client.AllowModelOverride)
                throw new ForbiddenException("此呼叫端不允許指定模型。");
            var chosen = models.FirstOrDefault(m => string.Equals(m.Name, request.Model, StringComparison.OrdinalIgnoreCase))
                ?? throw new AppValidationException("model", $"模型「{request.Model}」不在此辨識設定的模型清單中，或已停用。") { Code = "invalid_model" };
            models = [chosen];
        }

        var summaries = plans.Summarize(request.Files);
        var plan = plans.Build(recognizer, version, request.Parameters, request.Files, models, summaries);

        rateLimiter.Check(client.Id, client.RequestsPerMinute);
        var bytes = request.Files.Sum(f => f.Data.LongLength);
        var ticket = await queue.AdmitAsync(client, bytes, settings, ct);

        try
        {
            var job = new RecognitionJob
            {
                Source = JobSource.Api,
                ClientAppId = client.Id,
                ClientAppName = client.Name,
                RecognizerId = recognizer.Id,
                RecognizerCode = recognizer.Code,
                Version = plan.Version,
                Synchronous = request.Synchronous,
                ParamsJson = AppJson.Serialize(plan.Parameters),
                RequestedModel = string.IsNullOrWhiteSpace(request.Model) ? null : request.Model,
                FileCount = request.Files.Count,
                TotalBytes = bytes,
                FilesJson = AppJson.Serialize(summaries),
                InstanceName = instance.Name,
                Status = JobStatus.Queued,
            };
            db.Jobs.Add(job);
            await db.SaveChangesAsync(ct);

            var queued = new QueuedJob { JobId = job.Id, Plan = plan, Files = request.Files, Ticket = ticket };
            queue.Enqueue(queued);
            return (job, queued);
        }
        catch
        {
            queue.Release(ticket);
            throw;
        }
    }

    public async Task<PublicJobDto> GetAsync(Guid jobId, Guid? clientId, CancellationToken ct)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null || (clientId is not null && job.ClientAppId != clientId))
            throw new NotFoundException("找不到此工作。");
        return ToPublic(job);
    }

    public async Task<PublicJobDto> CancelAsync(Guid jobId, Guid? clientId, CancellationToken ct)
    {
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null || (clientId is not null && job.ClientAppId != clientId))
            throw new NotFoundException("找不到此工作。");
        if (job.IsFinished) return ToPublic(job);

        if (!queue.RequestCancel(jobId))
        {
            // 不在這台服務的記憶體中（可能是重啟前的工作或在其他執行個體上）
            if (job.InstanceName != instance.Name)
                throw new ConflictException("此工作由其他服務執行個體處理中，無法從這裡取消。");
            job.Status = JobStatus.Canceled;
            job.ErrorCode = "canceled";
            job.Error = "工作已取消。";
            job.CompletedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync(ct);
        }
        return ToPublic(job);
    }

    public static PublicJobDto ToPublic(RecognitionJob job)
    {
        var meta = AppJson.ParseNode(job.AttemptsJson) as JsonObject;
        var warnings = meta?["warnings"] is JsonArray w ? w.Select(x => x?.ToString() ?? "").ToList() : [];
        return new PublicJobDto(
            job.Id,
            job.Status,
            job.RecognizerCode,
            job.Version,
            job.ModelName,
            job.IsValid,
            AppJson.ParseNode(job.ResultJson),
            AppJson.Deserialize<List<string>>(job.ValidationErrorsJson),
            AppJson.Deserialize<ConfidenceReport>(job.ConfidenceJson),
            job.ErrorCode is null ? null : new JobError(job.ErrorCode, job.Error ?? ""),
            new JobUsage(job.InputTokens, job.OutputTokens, job.EstimatedCost),
            warnings,
            job.CreatedAt,
            job.CompletedAt,
            job.QueueMs,
            job.DurationMs);
    }
}
