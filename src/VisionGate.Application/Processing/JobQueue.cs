using System.Collections.Concurrent;
using System.Threading.Channels;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Settings;
using VisionGate.Domain.Clients;

namespace VisionGate.Application.Processing;

/// <summary>排進佇列的工作。檔案只存在這裡（記憶體），工作結束即釋放。</summary>
public sealed class QueuedJob
{
    public required Guid JobId { get; init; }

    public required ExecutionPlan Plan { get; init; }

    public required IReadOnlyList<InputFile> Files { get; set; }

    public required AdmissionTicket Ticket { get; init; }

    public DateTimeOffset EnqueuedAt { get; } = DateTimeOffset.UtcNow;

    /// <summary>工作結束（成功、失敗、取消）時完成，供同步呼叫等待。</summary>
    public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public CancellationTokenSource Cancellation { get; } = new();
}

/// <summary>佇列名額。受理時保留，工作結束時歸還。</summary>
public sealed class AdmissionTicket(Guid? clientId, long bytes)
{
    public Guid? ClientId { get; } = clientId;

    public long Bytes { get; } = bytes;

    internal bool Dequeued { get; set; }

    internal bool Released { get; set; }
}

public sealed record QueueSnapshot(int Queued, int Running, int WorkerLimit, long QueuedBytes, int ClientsWithPending);

/// <summary>
/// 記憶體內的工作佇列與受理控制。
/// 受理（Admit）時檢查：呼叫端進行中的工作數、佇列長度、佇列佔用的記憶體；
/// 超過時依呼叫端的溢出模式立即拒絕（429）或等候空位。
/// 實際同時執行數由 <see cref="Workers"/> 控制（系統設定的工作者數量）。
/// </summary>
public sealed class JobQueue
{
    private readonly Channel<QueuedJob> _channel = Channel.CreateUnbounded<QueuedJob>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, QueuedJob> _active = new();
    private readonly Dictionary<Guid, int> _pendingByClient = [];
    private readonly object _lock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _queued;
    private long _queuedBytes;

    public ConcurrencyGate Workers { get; } = new() { Limit = 4 };

    public async Task<AdmissionTicket> AdmitAsync(ClientApp? client, long bytes, QueueSettings settings, CancellationToken ct)
    {
        var mode = client?.OverflowMode ?? OverflowMode.Reject;
        var deadline = DateTimeOffset.UtcNow.AddSeconds(mode == OverflowMode.Wait ? settings.AdmissionWaitSeconds : 0);

        while (true)
        {
            Task changed;
            (string Code, string Message)? reason;
            lock (_lock)
            {
                reason = Check(client, bytes, settings);
                if (reason is null)
                {
                    _queued++;
                    _queuedBytes += bytes;
                    if (client is not null)
                        _pendingByClient[client.Id] = _pendingByClient.GetValueOrDefault(client.Id) + 1;
                    return new AdmissionTicket(client?.Id, bytes);
                }
                changed = _changed.Task;
            }

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                var retry = Math.Clamp(settings.AdmissionWaitSeconds, 5, 60);
                var suffix = mode == OverflowMode.Wait ? $"（已等候 {settings.AdmissionWaitSeconds} 秒）" : "";
                throw new AdmissionRejectedException(reason.Value.Code, reason.Value.Message + suffix, retry);
            }

            await Task.WhenAny(changed, Task.Delay(remaining, ct)).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
        }
    }

    private (string Code, string Message)? Check(ClientApp? client, long bytes, QueueSettings s)
    {
        if (client is { MaxPendingJobs: > 0 } && _pendingByClient.GetValueOrDefault(client.Id) >= client.MaxPendingJobs)
            return ("client_busy", $"此呼叫端進行中的工作已達上限（{client.MaxPendingJobs} 個），請稍後再試。");
        if (_queued >= s.MaxQueueLength)
            return ("queue_full", $"系統佇列已滿（{s.MaxQueueLength} 個），請稍後再試。");
        var maxBytes = (long)s.MaxQueuedMegabytes * 1024 * 1024;
        if (_queued > 0 && _queuedBytes + bytes > maxBytes)
            return ("queue_memory_full", $"佇列中的檔案已達 {s.MaxQueuedMegabytes} MB 上限，請稍後再試。");
        return null;
    }

    /// <summary>受理後但未能排入佇列（例如寫入資料庫失敗）時歸還名額。</summary>
    public void Release(AdmissionTicket ticket)
    {
        lock (_lock)
        {
            if (ticket.Released) return;
            ticket.Released = true;
            if (!ticket.Dequeued)
            {
                _queued--;
                _queuedBytes -= ticket.Bytes;
            }
            if (ticket.ClientId is Guid id && _pendingByClient.TryGetValue(id, out var n))
            {
                if (n <= 1) _pendingByClient.Remove(id);
                else _pendingByClient[id] = n - 1;
            }
            Signal();
        }
    }

    public void Enqueue(QueuedJob job)
    {
        _active[job.JobId] = job;
        if (!_channel.Writer.TryWrite(job))
        {
            _active.TryRemove(job.JobId, out _);
            Release(job.Ticket);
            throw new InvalidOperationException("佇列已關閉。");
        }
    }

    public async ValueTask<QueuedJob> DequeueAsync(CancellationToken ct)
    {
        var job = await _channel.Reader.ReadAsync(ct).ConfigureAwait(false);
        lock (_lock)
        {
            job.Ticket.Dequeued = true;
            _queued--;
            _queuedBytes -= job.Ticket.Bytes;
            Signal();
        }
        return job;
    }

    /// <summary>工作結束：歸還呼叫端名額、釋放檔案記憶體、通知等待者。</summary>
    public void Finish(QueuedJob job)
    {
        _active.TryRemove(job.JobId, out _);
        job.Files = [];
        Release(job.Ticket);
        job.Completion.TrySetResult();
    }

    public bool TryGetActive(Guid jobId, out QueuedJob? job) => _active.TryGetValue(jobId, out job);

    /// <summary>要求取消（佇列中或執行中的工作）。</summary>
    public bool RequestCancel(Guid jobId)
    {
        if (!_active.TryGetValue(jobId, out var job)) return false;
        job.Cancellation.Cancel();
        return true;
    }

    public QueueSnapshot Snapshot()
    {
        lock (_lock)
            return new QueueSnapshot(_queued, Workers.Running, Workers.Limit, _queuedBytes, _pendingByClient.Count);
    }

    private void Signal()
    {
        var old = _changed;
        _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        old.TrySetResult();
    }
}
