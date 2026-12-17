using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Application.Processing;
using VisionGate.Application.Settings;

namespace VisionGate.Infrastructure.Jobs;

/// <summary>
/// 從佇列取出工作並執行。同時執行數 = 系統設定的「工作者數量」（每 10 秒同步一次，可即時調整）。
/// </summary>
public sealed class JobDispatcher(JobQueue queue, JobRunner runner, IServiceScopeFactory scopes, ILogger<JobDispatcher> logger)
    : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, Task> _running = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RefreshWorkerLimitAsync(stoppingToken);
        _ = RefreshLoopAsync(stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await queue.Workers.WaitAsync(stoppingToken);
                QueuedJob job;
                try
                {
                    job = await queue.DequeueAsync(stoppingToken);
                }
                catch
                {
                    queue.Workers.Release();
                    throw;
                }

                _running[job.JobId] = Task.Run(async () =>
                {
                    try
                    {
                        await runner.RunAsync(job, stoppingToken);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "工作 {JobId} 發生未預期的錯誤", job.JobId);
                    }
                    finally
                    {
                        queue.Workers.Release();
                        queue.Finish(job);
                        _running.TryRemove(job.JobId, out _);
                    }
                }, CancellationToken.None);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }

        // 等待執行中的工作把狀態寫回（它們收到停止訊號後會盡快結束）
        await Task.WhenAll(_running.Values.ToArray());
    }

    private async Task RefreshLoopAsync(CancellationToken ct)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(ct)) await RefreshWorkerLimitAsync(ct);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RefreshWorkerLimitAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var settings = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetQueueAsync(ct);
            queue.Workers.Limit = settings.WorkerCount;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "讀取佇列設定失敗");
        }
    }
}

/// <summary>非同步工作完成後，POST 結果到呼叫端設定的結果通知網址（含 HMAC 簽章，失敗重試 3 次）。</summary>
public sealed class CallbackDispatcher(IServiceScopeFactory scopes, IHttpClientFactory httpFactory, ILogger<CallbackDispatcher> logger)
    : BackgroundService, ICallbackQueue
{
    public const string HttpClientName = "callback";
    private readonly Channel<Guid> _channel = Channel.CreateUnbounded<Guid>();

    public void Enqueue(Guid jobId) => _channel.Writer.TryWrite(jobId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var jobId in _channel.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    await DeliverAsync(jobId, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "工作 {JobId} 的結果通知處理失敗", jobId);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task DeliverAsync(Guid jobId, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job?.ClientAppId is null) return;
        var client = await db.ClientApps.AsNoTracking().FirstOrDefaultAsync(c => c.Id == job.ClientAppId, ct);
        if (client is null || string.IsNullOrWhiteSpace(client.CallbackUrl)) return;

        var secret = scope.ServiceProvider.GetRequiredService<ClientAppService>().GetCallbackSecret(client) ?? "";
        var body = AppJson.Serialize(new { @event = "job.completed", job = JobService.ToPublic(job) });
        var http = httpFactory.CreateClient(HttpClientName);

        string status = "";
        for (var attempt = 1; attempt <= 4; attempt++)
        {
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
            var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{timestamp}.{body}")));
            using var request = new HttpRequestMessage(HttpMethod.Post, client.CallbackUrl)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };
            request.Headers.Add("X-VisionGate-Event", "job.completed");
            request.Headers.Add("X-VisionGate-Job", job.Id.ToString());
            request.Headers.Add("X-VisionGate-Signature", $"t={timestamp},v1={signature}");

            var sw = Stopwatch.StartNew();
            try
            {
                using var response = await http.SendAsync(request, ct);
                status = $"{DateTimeOffset.UtcNow:O} 第 {attempt} 次：HTTP {(int)response.StatusCode}（{sw.ElapsedMilliseconds} ms）";
                if (response.IsSuccessStatusCode) break;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                status = $"{DateTimeOffset.UtcNow:O} 第 {attempt} 次：{ex.Message}";
            }
            if (attempt < 4) await Task.Delay(TimeSpan.FromSeconds(Math.Pow(5, attempt - 1)), ct);
        }

        job.CallbackStatus = status.Length > 500 ? status[..500] : status;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>每小時刪除超過保存天數的工作紀錄。</summary>
public sealed class RetentionService(IServiceScopeFactory scopes, ILogger<RetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1));
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var settings = await scope.ServiceProvider.GetRequiredService<SettingsService>().GetQueueAsync(stoppingToken);
                    if (settings.ResultRetentionDays <= 0) continue;
                    var cutoff = DateTimeOffset.UtcNow.AddDays(-settings.ResultRetentionDays);
                    var db = scope.ServiceProvider.GetRequiredService<IAppDbContext>();
                    var deleted = await db.Jobs.Where(j => j.CreatedAt < cutoff).ExecuteDeleteAsync(stoppingToken);
                    if (deleted > 0) logger.LogInformation("已刪除 {Count} 筆超過 {Days} 天的工作紀錄。", deleted, settings.ResultRetentionDays);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "清除過期工作紀錄失敗");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }
}
