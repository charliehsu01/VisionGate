using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Processing;
using VisionGate.Domain.Jobs;

namespace VisionGate.Application.Admin;

public sealed record DashboardTotals(int Total, int Succeeded, int Failed, int Canceled, int InProgress, int NeedsReview, double? AvgConfidence, double? AvgDurationMs, double? P95DurationMs, long InputTokens, long OutputTokens, decimal? EstimatedCost);

public sealed record HourBucket(DateTimeOffset Hour, int Succeeded, int Failed);

public sealed record RecognizerUsage(string Code, int Total, int Failed, double? AvgDurationMs);

public sealed record ModelUsage(string Model, int Total, int Failed, int Running, int Waiting, int Limit);

public sealed record DashboardDto(
    DashboardTotals Last24h,
    IReadOnlyList<HourBucket> Hourly,
    IReadOnlyList<RecognizerUsage> Recognizers,
    IReadOnlyList<ModelUsage> Models,
    QueueSnapshot Queue,
    IReadOnlyList<JobSummaryDto> RecentFailures);

public sealed class DashboardService(IAppDbContext db, JobQueue queue, ModelLimiter limiter)
{
    public async Task<DashboardDto> GetAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        var since = now.AddHours(-24);
        var rows = await db.Jobs.AsNoTracking()
            .Where(j => j.CreatedAt >= since)
            .Select(j => new
            {
                j.Status,
                j.RecognizerCode,
                j.ModelId,
                j.ModelName,
                j.DurationMs,
                j.InputTokens,
                j.OutputTokens,
                j.EstimatedCost,
                j.CreatedAt,
                j.NeedsReview,
                j.Confidence,
            })
            .ToListAsync(ct);

        var durations = rows.Where(r => r.DurationMs is not null).Select(r => (double)r.DurationMs!.Value).OrderBy(d => d).ToList();
        var confidences = rows.Where(r => r.Confidence is not null).Select(r => r.Confidence!.Value).ToList();
        var costs = rows.Where(r => r.EstimatedCost is not null).Select(r => r.EstimatedCost!.Value).ToList();
        var totals = new DashboardTotals(
            rows.Count,
            rows.Count(r => r.Status == JobStatus.Succeeded),
            rows.Count(r => r.Status == JobStatus.Failed),
            rows.Count(r => r.Status == JobStatus.Canceled),
            rows.Count(r => r.Status is JobStatus.Queued or JobStatus.Running),
            rows.Count(r => r.NeedsReview == true),
            confidences.Count == 0 ? null : confidences.Average(),
            durations.Count == 0 ? null : durations.Average(),
            durations.Count == 0 ? null : durations[(int)Math.Min(durations.Count - 1, Math.Ceiling(durations.Count * 0.95) - 1)],
            rows.Sum(r => (long)r.InputTokens),
            rows.Sum(r => (long)r.OutputTokens),
            costs.Count == 0 ? null : costs.Sum());

        var startHour = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, 0, 0, TimeSpan.Zero).AddHours(-23);
        var hourly = Enumerable.Range(0, 24).Select(i =>
        {
            var h = startHour.AddHours(i);
            var inHour = rows.Where(r => r.CreatedAt >= h && r.CreatedAt < h.AddHours(1)).ToList();
            return new HourBucket(h, inHour.Count(r => r.Status == JobStatus.Succeeded), inHour.Count(r => r.Status == JobStatus.Failed));
        }).ToList();

        var recognizers = rows.GroupBy(r => r.RecognizerCode)
            .Select(g => new RecognizerUsage(g.Key, g.Count(), g.Count(r => r.Status == JobStatus.Failed),
                g.Where(r => r.DurationMs is not null).Select(r => (double)r.DurationMs!.Value).DefaultIfEmpty().Average()))
            .OrderByDescending(r => r.Total).ToList();

        var gates = limiter.Snapshot();
        var models = await db.Models.AsNoTracking().Select(m => new { m.Id, m.Name }).ToListAsync(ct);
        var modelUsage = models.Select(m =>
        {
            var used = rows.Where(r => r.ModelId == m.Id).ToList();
            var g = gates.TryGetValue(m.Id, out var x) ? x : (0, 0, 0);
            return new ModelUsage(m.Name, used.Count, used.Count(r => r.Status == JobStatus.Failed), g.Item1, g.Item2, g.Item3);
        }).OrderByDescending(m => m.Total).ToList();

        var failures = await db.Jobs.AsNoTracking().Where(j => j.Status == JobStatus.Failed)
            .OrderByDescending(j => j.CreatedAt).Take(10).ToListAsync(ct);

        return new DashboardDto(totals, hourly, recognizers, modelUsage, queue.Snapshot(),
            failures.Select(JobQueryService.ToSummary).ToList());
    }
}
