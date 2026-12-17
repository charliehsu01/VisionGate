using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Processing;
using VisionGate.Domain.Jobs;

namespace VisionGate.Application.Admin;

public sealed record JobSummaryDto(
    Guid Id,
    JobSource Source,
    string? ClientAppName,
    string RecognizerCode,
    int Version,
    JobStatus Status,
    bool Synchronous,
    string? ModelName,
    bool? IsValid,
    double? Confidence,
    bool? NeedsReview,
    int FileCount,
    long TotalBytes,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCost,
    string? ErrorCode,
    string? Error,
    DateTimeOffset CreatedAt,
    int? QueueMs,
    int? DurationMs);

public sealed record JobDetailDto(
    JobSummaryDto Summary,
    JsonNode? Parameters,
    IReadOnlyList<FileSummary> Files,
    IReadOnlyList<AttemptRecord> Attempts,
    IReadOnlyList<string> Warnings,
    JsonNode? Result,
    IReadOnlyList<string> ValidationErrors,
    ConfidenceReport? ConfidenceDetail,
    string? RequestedModel,
    string? CallbackStatus,
    string InstanceName,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt);

public sealed record JobFilter(
    JobStatus? Status,
    JobSource? Source,
    string? Recognizer,
    Guid? ClientAppId,
    DateTimeOffset? From,
    DateTimeOffset? To,
    bool? NeedsReview = null,
    int Page = 1,
    int PageSize = 50);

public sealed record PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize);

public sealed class JobQueryService(IAppDbContext db, JobService jobs)
{
    public async Task<PagedResult<JobSummaryDto>> SearchAsync(JobFilter f, CancellationToken ct)
    {
        var q = db.Jobs.AsNoTracking().AsQueryable();
        if (f.Status is { } s) q = q.Where(j => j.Status == s);
        if (f.Source is { } src) q = q.Where(j => j.Source == src);
        if (!string.IsNullOrWhiteSpace(f.Recognizer)) q = q.Where(j => j.RecognizerCode == f.Recognizer);
        if (f.ClientAppId is { } cid) q = q.Where(j => j.ClientAppId == cid);
        if (f.From is { } from) q = q.Where(j => j.CreatedAt >= from);
        if (f.To is { } to) q = q.Where(j => j.CreatedAt < to);
        if (f.NeedsReview is { } review) q = q.Where(j => j.NeedsReview == review);

        var page = Math.Max(1, f.Page);
        var size = Math.Clamp(f.PageSize, 1, 200);
        var total = await q.CountAsync(ct);
        var items = await q.OrderByDescending(j => j.CreatedAt).Skip((page - 1) * size).Take(size).ToListAsync(ct);
        return new PagedResult<JobSummaryDto>(items.Select(ToSummary).ToList(), total, page, size);
    }

    public async Task<JobDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var j = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到此工作。");
        var meta = AppJson.ParseNode(j.AttemptsJson) as JsonObject;
        var attempts = meta?["attempts"] is JsonArray a ? AppJson.Deserialize<List<AttemptRecord>>(a.ToJsonString()) ?? [] : [];
        var warnings = meta?["warnings"] is JsonArray w ? w.Select(x => x?.ToString() ?? "").ToList() : [];
        return new JobDetailDto(
            ToSummary(j),
            AppJson.ParseNode(j.ParamsJson),
            AppJson.Deserialize<List<FileSummary>>(j.FilesJson, []) ?? [],
            attempts,
            warnings,
            AppJson.ParseNode(j.ResultJson),
            AppJson.Deserialize<List<string>>(j.ValidationErrorsJson, []) ?? [],
            AppJson.Deserialize<ConfidenceReport>(j.ConfidenceJson),
            j.RequestedModel,
            j.CallbackStatus,
            j.InstanceName,
            j.StartedAt,
            j.CompletedAt);
    }

    public Task<PublicJobDto> CancelAsync(Guid id, CancellationToken ct) => jobs.CancelAsync(id, null, ct);

    public static JobSummaryDto ToSummary(RecognitionJob j) => new(
        j.Id, j.Source, j.ClientAppName, j.RecognizerCode, j.Version, j.Status, j.Synchronous, j.ModelName, j.IsValid,
        j.Confidence, j.NeedsReview, j.FileCount, j.TotalBytes, j.InputTokens, j.OutputTokens, j.EstimatedCost, j.ErrorCode, j.Error, j.CreatedAt,
        j.QueueMs, j.DurationMs);
}
