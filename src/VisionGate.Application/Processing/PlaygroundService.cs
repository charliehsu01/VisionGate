using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Settings;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Application.Processing;

/// <param name="Version">0 = 草稿；其他為版本號。</param>
/// <param name="ModelIds">要比較的模型；空 = 依版本設定（含備援）。每個模型各跑一次。</param>
public sealed record PlaygroundRequest(
    Guid RecognizerId,
    int Version,
    IReadOnlyList<Guid> ModelIds,
    JsonObject? Parameters,
    IReadOnlyList<InputFile> Files);

public sealed record PlaygroundRun(Guid JobId, string Label, PublicJobDto Job, IReadOnlyList<AttemptRecord> Attempts);

/// <summary>
/// 管理介面的實驗室：不經過佇列直接執行（仍受各模型的併發上限約束），可同時比較多個模型。
/// 結果記錄為來源「實驗室」的工作。
/// </summary>
public sealed class PlaygroundService(
    IAppDbContext db,
    PlanBuilder plans,
    SettingsService settingsService,
    RecognitionExecutor executor,
    IServiceScopeFactory scopes,
    JobInstance instance)
{
    public async Task<IReadOnlyList<PlaygroundRun>> RunAsync(PlaygroundRequest request, string user, CancellationToken ct)
    {
        var settings = await settingsService.GetQueueAsync(ct);
        var recognizer = await db.Recognizers.AsNoTracking().FirstOrDefaultAsync(r => r.Id == request.RecognizerId, ct)
            ?? throw new NotFoundException("找不到辨識設定。");
        var version = await db.RecognizerVersions.AsNoTracking()
            .Where(v => v.RecognizerId == recognizer.Id)
            .Where(v => request.Version == 0 ? v.Status == VersionStatus.Draft : v.Version == request.Version)
            .FirstOrDefaultAsync(ct)
            ?? throw new NotFoundException(request.Version == 0 ? "目前沒有草稿。" : $"找不到第 {request.Version} 版。");

        plans.ValidateFiles(request.Files, version, settings);
        var summaries = plans.Summarize(request.Files);

        // 比較模式：每個模型各自單獨執行；否則依版本設定（含備援順序）執行一次
        var runs = new List<(string Label, ExecutionPlan Plan)>();
        if (request.ModelIds.Count > 0)
        {
            var models = await plans.LoadModelsAsync(version, request.ModelIds, ct);
            foreach (var m in models)
            {
                var plan = plans.Build(recognizer, version, request.Parameters, request.Files, [m], summaries)
                    with { Strategy = ModelStrategy.Single };
                runs.Add((m.Name, plan));
            }
            if (runs.Count == 0) throw new AppValidationException("modelIds", "選擇的模型都已停用。");
        }
        else
        {
            var models = await plans.LoadModelsAsync(version, null, ct);
            runs.Add(("依版本設定", plans.Build(recognizer, version, request.Parameters, request.Files, models, summaries)));
        }

        var timeout = TimeSpan.FromSeconds(settings.JobTimeoutSeconds);
        var tasks = runs.Select(r => RunOneAsync(r.Label, r.Plan, request.Files, user, timeout, ct)).ToList();
        return await Task.WhenAll(tasks);
    }

    private async Task<PlaygroundRun> RunOneAsync(
        string label, ExecutionPlan plan, IReadOnlyList<InputFile> files, string user, TimeSpan timeout, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var scopedDb = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var job = new RecognitionJob
        {
            Source = JobSource.Playground,
            ClientAppName = $"實驗室（{user}）",
            RecognizerId = plan.RecognizerId,
            RecognizerCode = plan.RecognizerCode,
            Version = plan.Version,
            Synchronous = true,
            ParamsJson = AppJson.Serialize(plan.Parameters),
            FileCount = files.Count,
            TotalBytes = files.Sum(f => f.Data.LongLength),
            FilesJson = AppJson.Serialize(plan.Files),
            InstanceName = instance.Name,
            Status = JobStatus.Running,
            StartedAt = DateTimeOffset.UtcNow,
            QueueMs = 0,
        };
        scopedDb.Jobs.Add(job);
        await scopedDb.SaveChangesAsync(ct);

        var sw = Stopwatch.StartNew();
        IReadOnlyList<AttemptRecord> attempts = [];
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            var outcome = await executor.ExecuteAsync(plan, files, cts.Token);
            JobMapper.Apply(job, outcome);
            attempts = outcome.Attempts;
        }
        catch (OperationCanceledException)
        {
            job.Status = JobStatus.Failed;
            job.ErrorCode = ct.IsCancellationRequested ? "canceled" : "timeout";
            job.Error = ct.IsCancellationRequested ? "已取消。" : $"超過 {timeout.TotalSeconds:0} 秒未完成。";
        }
        catch (AppValidationException ex)
        {
            job.Status = JobStatus.Failed;
            job.ErrorCode = ex.Code;
            job.Error = ex.Message;
        }

        job.CompletedAt = DateTimeOffset.UtcNow;
        job.DurationMs = (int)sw.ElapsedMilliseconds;
        await scopedDb.SaveChangesAsync(CancellationToken.None);
        return new PlaygroundRun(job.Id, label, JobService.ToPublic(job), attempts);
    }
}
