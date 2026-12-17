using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Domain.Clients;

namespace VisionGate.Application.Admin;

public sealed record ClientDto(
    Guid Id,
    string Name,
    string? Description,
    string KeyPrefix,
    bool IsEnabled,
    IReadOnlyList<string> AllowedRecognizers,
    bool AllowModelOverride,
    int MaxPendingJobs,
    int RequestsPerMinute,
    OverflowMode OverflowMode,
    string? CallbackUrl,
    bool HasCallbackSecret,
    DateTimeOffset CreatedAt,
    DateTimeOffset? LastUsedAt);

public sealed record ClientInput(
    string Name,
    string? Description,
    bool IsEnabled,
    IReadOnlyList<string>? AllowedRecognizers,
    bool AllowModelOverride,
    int MaxPendingJobs,
    int RequestsPerMinute,
    OverflowMode OverflowMode,
    string? CallbackUrl);

/// <summary>金鑰只在建立 / 重新產生時回傳一次。</summary>
public sealed record ClientWithSecret(ClientDto Client, string? ApiKey, string? CallbackSecret);

public sealed class ClientAppService(IAppDbContext db, ISecretProtector secrets, IMemoryCache cache)
{
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789";
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(60);

    public async Task<IReadOnlyList<ClientDto>> ListAsync(CancellationToken ct) =>
        (await db.ClientApps.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<ClientWithSecret> CreateAsync(ClientInput input, CancellationToken ct)
    {
        var entity = new ClientApp();
        await ApplyAsync(entity, input, ct);
        var key = NewKey();
        entity.KeyPrefix = key[..10];
        entity.KeyHash = Hash(key);
        var callbackSecret = string.IsNullOrWhiteSpace(entity.CallbackUrl) ? null : NewSecret();
        entity.CallbackSecretProtected = callbackSecret is null ? null : secrets.Protect(callbackSecret);
        db.ClientApps.Add(entity);
        await db.SaveChangesAsync(ct);
        return new ClientWithSecret(ToDto(entity), key, callbackSecret);
    }

    public async Task<ClientDto> UpdateAsync(Guid id, ClientInput input, CancellationToken ct)
    {
        var entity = await db.ClientApps.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("找不到此呼叫端。");
        await ApplyAsync(entity, input, ct);
        if (!string.IsNullOrWhiteSpace(entity.CallbackUrl) && entity.CallbackSecretProtected is null)
            entity.CallbackSecretProtected = secrets.Protect(NewSecret());
        await db.SaveChangesAsync(ct);
        cache.Remove(CacheKey(entity.KeyHash));
        return ToDto(entity);
    }

    private async Task ApplyAsync(ClientApp entity, ClientInput input, CancellationToken ct)
    {
        var bag = new ValidationBag().Require("name", input.Name, "名稱");
        if (await db.ClientApps.AnyAsync(c => c.Name == input.Name && c.Id != entity.Id, ct)) bag.Add("name", "名稱已被使用。");
        if (!string.IsNullOrWhiteSpace(input.CallbackUrl)
            && (!Uri.TryCreate(input.CallbackUrl, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp)))
            bag.Add("callbackUrl", "結果通知網址必須是 http(s) 網址。");
        bag.ThrowIfAny();

        entity.Name = input.Name.Trim();
        entity.Description = input.Description;
        entity.IsEnabled = input.IsEnabled;
        entity.AllowedRecognizersJson = AppJson.Serialize((input.AllowedRecognizers ?? [])
            .Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.Trim().ToLowerInvariant()).Distinct().ToList());
        entity.AllowModelOverride = input.AllowModelOverride;
        entity.MaxPendingJobs = Math.Clamp(input.MaxPendingJobs, 0, 100_000);
        entity.RequestsPerMinute = Math.Clamp(input.RequestsPerMinute, 0, 1_000_000);
        entity.OverflowMode = input.OverflowMode;
        entity.CallbackUrl = string.IsNullOrWhiteSpace(input.CallbackUrl) ? null : input.CallbackUrl.Trim();
        entity.UpdatedAt = DateTimeOffset.UtcNow;
    }

    public async Task<ClientWithSecret> RegenerateKeyAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.ClientApps.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("找不到此呼叫端。");
        cache.Remove(CacheKey(entity.KeyHash));
        var key = NewKey();
        entity.KeyPrefix = key[..10];
        entity.KeyHash = Hash(key);
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return new ClientWithSecret(ToDto(entity), key, null);
    }

    public async Task<ClientWithSecret> RegenerateCallbackSecretAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.ClientApps.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("找不到此呼叫端。");
        var secret = NewSecret();
        entity.CallbackSecretProtected = secrets.Protect(secret);
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return new ClientWithSecret(ToDto(entity), null, secret);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.ClientApps.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("找不到此呼叫端。");
        cache.Remove(CacheKey(entity.KeyHash));
        db.ClientApps.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>以 API 金鑰找出呼叫端（快取 60 秒）。回傳的實體不受追蹤。</summary>
    public async Task<ClientApp?> AuthenticateAsync(string? apiKey, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(apiKey) || apiKey.Length > 200) return null;
        var hash = Hash(apiKey.Trim());
        if (!cache.TryGetValue(CacheKey(hash), out ClientApp? client))
        {
            client = await db.ClientApps.AsNoTracking().FirstOrDefaultAsync(c => c.KeyHash == hash, ct);
            cache.Set(CacheKey(hash), client, CacheTtl);
        }
        if (client is null || !client.IsEnabled) return null;

        // 最後使用時間：每 5 分鐘最多寫一次
        if (client.LastUsedAt is null || DateTimeOffset.UtcNow - client.LastUsedAt > TimeSpan.FromMinutes(5))
        {
            var now = DateTimeOffset.UtcNow;
            client.LastUsedAt = now;
            var tracked = await db.ClientApps.FirstOrDefaultAsync(c => c.Id == client.Id, ct);
            if (tracked is not null)
            {
                tracked.LastUsedAt = now;
                await db.SaveChangesAsync(ct);
            }
        }
        return client;
    }

    public string? GetCallbackSecret(ClientApp client) => secrets.TryUnprotect(client.CallbackSecretProtected);

    public static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static string NewKey() => "vg_" + RandomNumberGenerator.GetString(Alphabet, 40);

    private static string NewSecret() => "whsec_" + RandomNumberGenerator.GetString(Alphabet, 32);

    private static string CacheKey(string hash) => "client:" + hash;

    private static ClientDto ToDto(ClientApp c) => new(
        c.Id, c.Name, c.Description, c.KeyPrefix, c.IsEnabled,
        AppJson.Deserialize<List<string>>(c.AllowedRecognizersJson, []) ?? [], c.AllowModelOverride, c.MaxPendingJobs,
        c.RequestsPerMinute, c.OverflowMode, c.CallbackUrl, c.CallbackSecretProtected is not null, c.CreatedAt, c.LastUsedAt);
}
