namespace VisionGate.Domain.Users;

/// <summary>管理介面的使用者（皆為管理員）。</summary>
public sealed class AppUser
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Username { get; set; } = "";

    public string DisplayName { get; set; } = "";

    public string PasswordHash { get; set; } = "";

    public bool IsEnabled { get; set; } = true;

    public bool MustChangePassword { get; set; }

    /// <summary>每次改密碼或停用時更新，讓舊的登入 cookie 失效。</summary>
    public string SecurityStamp { get; set; } = Guid.NewGuid().ToString("N");

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastLoginAt { get; set; }
}

/// <summary>鍵值設定（例如佇列設定），值為 JSON。</summary>
public sealed class SystemSetting
{
    public string Key { get; set; } = "";

    public string Value { get; set; } = "";

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
