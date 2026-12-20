using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Domain.Connections;

namespace VisionGate.Application.Admin;

public sealed record ConnectionDto(
    Guid Id,
    string Name,
    ConnectionKind Kind,
    WireProtocol FoundryProtocol,
    WireProtocol Protocol,
    string Endpoint,
    ConnectionAuthMode AuthMode,
    bool HasApiKey,
    string? ApiKeyMasked,
    string? ApiVersion,
    string? TokenScope,
    string EffectiveTokenScope,
    int TimeoutSeconds,
    bool IsEnabled,
    string? Notes,
    int ModelCount,
    DateTimeOffset UpdatedAt);

/// <param name="ApiKey">null = 保留原本的金鑰；空字串 = 清除；其他 = 更新。</param>
public sealed record ConnectionInput(
    string Name,
    ConnectionKind Kind,
    WireProtocol FoundryProtocol,
    string Endpoint,
    ConnectionAuthMode AuthMode,
    string? ApiKey,
    string? ApiVersion,
    string? TokenScope,
    int TimeoutSeconds,
    bool IsEnabled,
    string? Notes);

/// <param name="Id">編輯中的連線；API 金鑰留空時使用已儲存的金鑰。</param>
public sealed record ConnectionTestRequest(Guid? Id, ConnectionInput Input);

public sealed class ConnectionService(IAppDbContext db, ISecretProtector secrets, IConnectionTester tester)
{
    public async Task<IReadOnlyList<ConnectionDto>> ListAsync(CancellationToken ct)
    {
        var list = await db.Connections.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var counts = await db.Models.AsNoTracking().GroupBy(m => m.ConnectionId)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.Count, ct);
        return list.Select(c => ToDto(c, counts.GetValueOrDefault(c.Id))).ToList();
    }

    public async Task<ConnectionDto> GetAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Connections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException("找不到此連線。");
        return ToDto(c, await db.Models.CountAsync(m => m.ConnectionId == id, ct));
    }

    public async Task<ConnectionDto> SaveAsync(Guid? id, ConnectionInput input, CancellationToken ct)
    {
        var bag = new ValidationBag().Require("name", input.Name, "名稱").Require("endpoint", input.Endpoint, "端點網址");
        var endpoint = NormalizeEndpoint(input.Endpoint ?? "", input.Kind);
        if (!string.IsNullOrWhiteSpace(input.Endpoint)
            && (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)))
            bag.Add("endpoint", "端點網址格式不正確，例如 https://contoso.openai.azure.com。");
        if (input.Kind == ConnectionKind.Anthropic && input.AuthMode == ConnectionAuthMode.EntraId)
            bag.Add("authMode", "Anthropic API 只支援 API 金鑰。");
        if (input.Kind == ConnectionKind.OpenAiCompatible && input.AuthMode == ConnectionAuthMode.EntraId)
            bag.Add("authMode", "OpenAI 相容服務只支援 API 金鑰（本機服務可不填）。");

        ModelConnection entity;
        if (id is null)
        {
            entity = new ModelConnection();
            // OpenAI 相容的本機服務（Ollama、LM Studio、vLLM）通常不需要金鑰
            if (input.AuthMode == ConnectionAuthMode.ApiKey && string.IsNullOrWhiteSpace(input.ApiKey)
                && input.Kind != ConnectionKind.OpenAiCompatible)
                bag.Add("apiKey", "請輸入 API 金鑰。");
        }
        else
        {
            entity = await db.Connections.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("找不到此連線。");
        }
        if (await db.Connections.AnyAsync(c => c.Name == input.Name && c.Id != entity.Id, ct))
            bag.Add("name", "名稱已被使用。");
        bag.ThrowIfAny();

        entity.Name = input.Name.Trim();
        entity.Kind = input.Kind;
        entity.FoundryProtocol = input.FoundryProtocol;
        entity.Endpoint = endpoint;
        entity.AuthMode = input.AuthMode;
        if (input.ApiKey is not null)
            entity.ApiKeyProtected = input.ApiKey.Length == 0 ? null : secrets.Protect(input.ApiKey.Trim());
        entity.ApiVersion = string.IsNullOrWhiteSpace(input.ApiVersion) ? null : input.ApiVersion.Trim();
        entity.TokenScope = string.IsNullOrWhiteSpace(input.TokenScope) ? null : input.TokenScope.Trim();
        entity.TimeoutSeconds = Math.Clamp(input.TimeoutSeconds, 10, 1800);
        entity.IsEnabled = input.IsEnabled;
        entity.Notes = input.Notes;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        if (id is null) db.Connections.Add(entity);
        await db.SaveChangesAsync(ct);
        return await GetAsync(entity.Id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.Connections.FirstOrDefaultAsync(c => c.Id == id, ct) ?? throw new NotFoundException("找不到此連線。");
        if (await db.Models.AnyAsync(m => m.ConnectionId == id, ct))
            throw new ConflictException("此連線還有模型在使用，請先刪除或改掉那些模型。");
        db.Connections.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>測試已儲存的連線。</summary>
    public async Task<ConnectionTestResult> TestAsync(Guid id, CancellationToken ct)
    {
        var c = await db.Connections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException("找不到此連線。");
        return await tester.TestAsync(c, secrets.TryUnprotect(c.ApiKeyProtected), ct);
    }

    /// <summary>以表單上尚未儲存的內容測試（新增或編輯時）。</summary>
    public async Task<ConnectionTestResult> TestInputAsync(ConnectionTestRequest request, CancellationToken ct)
    {
        var input = request.Input;
        if (string.IsNullOrWhiteSpace(input.Endpoint)) throw new AppValidationException("endpoint", "請輸入端點網址。");
        var endpoint = NormalizeEndpoint(input.Endpoint, input.Kind);
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            throw new AppValidationException("endpoint", "端點網址格式不正確。");

        var apiKey = string.IsNullOrWhiteSpace(input.ApiKey) ? null : input.ApiKey.Trim();
        if (apiKey is null && request.Id is Guid id)
        {
            var saved = await db.Connections.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
            apiKey = secrets.TryUnprotect(saved?.ApiKeyProtected);
        }

        var transient = new ModelConnection
        {
            Name = string.IsNullOrWhiteSpace(input.Name) ? "（測試）" : input.Name,
            Kind = input.Kind,
            FoundryProtocol = input.FoundryProtocol,
            Endpoint = endpoint,
            AuthMode = input.AuthMode,
            ApiVersion = string.IsNullOrWhiteSpace(input.ApiVersion) ? null : input.ApiVersion.Trim(),
            TokenScope = string.IsNullOrWhiteSpace(input.TokenScope) ? null : input.TokenScope.Trim(),
            TimeoutSeconds = input.TimeoutSeconds,
        };
        return await tester.TestAsync(transient, apiKey, ct);
    }

    /// <summary>使用者常貼上完整網址（含 /openai/v1、/anthropic），統一去掉，只保留資源根網址。</summary>
    public static string NormalizeEndpoint(string endpoint, ConnectionKind kind)
    {
        var e = endpoint.Trim().TrimEnd('/');
        if (kind == ConnectionKind.OpenAiCompatible)
        {
            // 基底網址要保留 /v1（或 /v1beta/openai 等），只去掉貼上的 API 路徑
            foreach (var suffix in new[] { "/chat/completions", "/completions", "/models" })
                if (e.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    e = e[..^suffix.Length];
                    break;
                }
            return e.TrimEnd('/');
        }
        foreach (var suffix in new[] { "/anthropic/v1/messages", "/anthropic/v1", "/anthropic", "/openai/v1", "/openai", "/v1/messages", "/v1", "/models" })
        {
            if (e.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                e = e[..^suffix.Length];
                break;
            }
        }
        if (kind == ConnectionKind.Anthropic && e.Length == 0) e = "https://api.anthropic.com";
        return e;
    }

    private ConnectionDto ToDto(ModelConnection c, int modelCount) => new(
        c.Id, c.Name, c.Kind, c.FoundryProtocol, c.Protocol, c.Endpoint, c.AuthMode,
        c.ApiKeyProtected is not null, secrets.Mask(c.ApiKeyProtected), c.ApiVersion, c.TokenScope, c.EffectiveTokenScope,
        c.TimeoutSeconds, c.IsEnabled, c.Notes, modelCount, c.UpdatedAt);
}
