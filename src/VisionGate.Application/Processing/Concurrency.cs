using System.Collections.Concurrent;
using VisionGate.Application.Common;
using VisionGate.Domain.Models;

namespace VisionGate.Application.Processing;

/// <summary>可隨時調整上限的非同步併發閘門（FIFO）。上限 0 表示不限制。</summary>
public sealed class ConcurrencyGate
{
    private readonly object _lock = new();
    private readonly LinkedList<TaskCompletionSource> _waiters = new();
    private int _running;
    private int _limit;

    public int Limit
    {
        get { lock (_lock) return _limit; }
        set { lock (_lock) { _limit = Math.Max(0, value); Pump(); } }
    }

    public int Running { get { lock (_lock) return _running; } }

    public int Waiting { get { lock (_lock) return _waiters.Count; } }

    public async Task WaitAsync(CancellationToken ct)
    {
        TaskCompletionSource tcs;
        lock (_lock)
        {
            if (_limit <= 0 || _running < _limit)
            {
                _running++;
                return;
            }
            tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.AddLast(tcs);
        }

        using (ct.Register(() =>
        {
            lock (_lock)
            {
                if (_waiters.Remove(tcs)) tcs.TrySetCanceled(ct);
            }
        }))
        {
            await tcs.Task.ConfigureAwait(false);
        }
    }

    public void Release()
    {
        lock (_lock)
        {
            if (_running > 0) _running--;
            Pump();
        }
    }

    private void Pump()
    {
        while (_waiters.First is { } first && (_limit <= 0 || _running < _limit))
        {
            _waiters.RemoveFirst();
            _running++;
            first.Value.TrySetResult();
        }
    }
}

/// <summary>每個模型一個閘門，對應模型服務端的速率 / 併發限制。</summary>
public sealed class ModelLimiter
{
    private readonly ConcurrentDictionary<Guid, ConcurrencyGate> _gates = new();

    public ConcurrencyGate Get(AiModel model)
    {
        var gate = _gates.GetOrAdd(model.Id, _ => new ConcurrencyGate());
        gate.Limit = model.MaxConcurrency;
        return gate;
    }

    public IReadOnlyDictionary<Guid, (int Running, int Waiting, int Limit)> Snapshot() =>
        _gates.ToDictionary(kv => kv.Key, kv => (kv.Value.Running, kv.Value.Waiting, kv.Value.Limit));
}

/// <summary>每個呼叫端每分鐘的請求數上限（固定視窗，存在記憶體，每台服務各自計算）。</summary>
public sealed class ClientRateLimiter
{
    private sealed class Window
    {
        public long Minute;
        public int Count;
    }

    private readonly ConcurrentDictionary<Guid, Window> _windows = new();

    public void Check(Guid clientId, int perMinute)
    {
        if (perMinute <= 0) return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var minute = now / 60;
        var w = _windows.GetOrAdd(clientId, _ => new Window());
        lock (w)
        {
            if (w.Minute != minute)
            {
                w.Minute = minute;
                w.Count = 0;
            }
            if (w.Count >= perMinute)
            {
                var retry = (int)(60 - now % 60);
                throw new AdmissionRejectedException("rate_limited",
                    $"已達每分鐘 {perMinute} 次的呼叫上限，請 {retry} 秒後再試。", Math.Max(1, retry));
            }
            w.Count++;
        }
    }
}
