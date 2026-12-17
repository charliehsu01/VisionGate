using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Domain.Users;

namespace VisionGate.Application.Settings;

/// <summary>登入頁的「帶入 Demo 帳號」。啟用時任何人都能在登入頁看到這組帳號密碼，正式上線前請關閉。</summary>
public sealed record QuickLoginInfo(bool Enabled, string? Username, string? Password);

/// <summary>管理介面看到的設定（不回傳密碼原文）。</summary>
public sealed record QuickLoginSettingsDto(bool Enabled, string Username, bool HasPassword);

/// <param name="Password">null = 保留原本的密碼。</param>
public sealed record QuickLoginInput(bool Enabled, string Username, string? Password);

/// <summary>
/// 快速登入設定，存在資料庫（Settings 資料表，key = quickLogin），密碼以 Data Protection 加密。
/// 尚未設定過時：預設啟用，帶入預設管理員（VISIONGATE_ADMIN_USERNAME / PASSWORD）。
/// 該帳號改密碼時（第一次登入強制修改、管理員重設）會自動同步，demo 不會因此失效。
/// </summary>
public sealed class QuickLoginService(IAppDbContext db, ISecretProtector secrets, DefaultAdmin defaultAdmin)
{
    public const string Key = "quickLogin";

    private sealed record Stored(bool Enabled, string Username, string? PasswordProtected);

    /// <summary>登入頁使用（匿名）。停用時不回傳帳密。</summary>
    public async Task<QuickLoginInfo> GetForLoginPageAsync(CancellationToken ct)
    {
        var s = await LoadAsync(ct);
        if (!s.Enabled) return new QuickLoginInfo(false, null, null);
        return new QuickLoginInfo(true, s.Username, secrets.TryUnprotect(s.PasswordProtected));
    }

    public async Task<QuickLoginSettingsDto> GetAsync(CancellationToken ct)
    {
        var s = await LoadAsync(ct);
        return new QuickLoginSettingsDto(s.Enabled, s.Username, s.PasswordProtected is not null);
    }

    public async Task<QuickLoginSettingsDto> SaveAsync(QuickLoginInput input, CancellationToken ct)
    {
        var current = await LoadAsync(ct);
        var username = (input.Username ?? "").Trim().ToLowerInvariant();
        if (input.Enabled && username.Length == 0)
            throw new AppValidationException("username", "請輸入要帶入的帳號。");

        var protectedPassword = string.IsNullOrEmpty(input.Password) ? current.PasswordProtected : secrets.Protect(input.Password);
        await WriteAsync(new Stored(input.Enabled, username, protectedPassword), ct);
        return await GetAsync(ct);
    }

    /// <summary>使用者改密碼後呼叫：若是快速登入的帳號，同步更新帶入的密碼。</summary>
    public async Task SyncPasswordAsync(string username, string newPassword, CancellationToken ct)
    {
        var current = await LoadAsync(ct);
        if (!string.Equals(current.Username, username, StringComparison.OrdinalIgnoreCase)) return;
        await WriteAsync(current with { PasswordProtected = secrets.Protect(newPassword) }, ct);
    }

    private async Task<Stored> LoadAsync(CancellationToken ct)
    {
        var row = await db.Settings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == Key, ct);
        var stored = AppJson.Deserialize<Stored>(row?.Value);
        return stored ?? new Stored(true, defaultAdmin.Username.Trim().ToLowerInvariant(), secrets.Protect(defaultAdmin.Password));
    }

    private async Task WriteAsync(Stored value, CancellationToken ct)
    {
        var row = await db.Settings.FirstOrDefaultAsync(s => s.Key == Key, ct);
        if (row is null)
        {
            row = new SystemSetting { Key = Key };
            db.Settings.Add(row);
        }
        row.Value = AppJson.Serialize(value);
        row.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
    }
}
