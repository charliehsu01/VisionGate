using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Domain.Users;

namespace VisionGate.Application.Admin;

public sealed record UserDto(Guid Id, string Username, string DisplayName, bool IsEnabled, bool MustChangePassword, DateTimeOffset CreatedAt, DateTimeOffset? LastLoginAt);

public sealed record UserInput(string Username, string? DisplayName, bool IsEnabled, string? Password);

public sealed record DefaultAdmin(string Username, string Password);

/// <summary>PBKDF2-SHA256 密碼雜湊，格式：pbkdf2$迭代次數$salt$hash（Base64）。</summary>
public static class PasswordHasher
{
    private const int Iterations = 210_000;

    public static string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Verify(string password, string stored)
    {
        var parts = stored.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2" || !int.TryParse(parts[1], out var iterations)) return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

public sealed class UserService(IAppDbContext db)
{
    public const int MinPasswordLength = 8;

    public async Task<IReadOnlyList<UserDto>> ListAsync(CancellationToken ct) =>
        (await db.Users.AsNoTracking().OrderBy(u => u.Username).ToListAsync(ct)).Select(ToDto).ToList();

    public async Task<AppUser?> FindAsync(Guid id, CancellationToken ct) =>
        await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct);

    public async Task<AppUser?> AuthenticateAsync(string username, string password, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Username == username.Trim().ToLowerInvariant(), ct);
        if (user is null || !user.IsEnabled || !PasswordHasher.Verify(password, user.PasswordHash)) return null;
        user.LastLoginAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return user;
    }

    public async Task<UserDto> CreateAsync(UserInput input, CancellationToken ct)
    {
        var username = (input.Username ?? "").Trim().ToLowerInvariant();
        var bag = new ValidationBag().Require("username", username, "帳號");
        if (await db.Users.AnyAsync(u => u.Username == username, ct)) bag.Add("username", "帳號已存在。");
        ValidatePassword(input.Password, bag);
        bag.ThrowIfAny();

        var user = new AppUser
        {
            Username = username,
            DisplayName = string.IsNullOrWhiteSpace(input.DisplayName) ? username : input.DisplayName.Trim(),
            IsEnabled = input.IsEnabled,
            PasswordHash = PasswordHasher.Hash(input.Password!),
            MustChangePassword = true,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(ct);
        return ToDto(user);
    }

    /// <summary>更新顯示名稱、啟用狀態；Password 有值時重設密碼（下次登入需修改）。</summary>
    public async Task<UserDto> UpdateAsync(Guid id, UserInput input, Guid currentUserId, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("找不到此使用者。");
        var bag = new ValidationBag();
        if (!input.IsEnabled && id == currentUserId) bag.Add("isEnabled", "不能停用自己。");
        if (!string.IsNullOrEmpty(input.Password)) ValidatePassword(input.Password, bag);
        bag.ThrowIfAny();

        user.DisplayName = string.IsNullOrWhiteSpace(input.DisplayName) ? user.Username : input.DisplayName.Trim();
        if (user.IsEnabled != input.IsEnabled) user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.IsEnabled = input.IsEnabled;
        if (!string.IsNullOrEmpty(input.Password))
        {
            user.PasswordHash = PasswordHasher.Hash(input.Password);
            user.MustChangePassword = id != currentUserId;
            user.SecurityStamp = Guid.NewGuid().ToString("N");
        }
        await db.SaveChangesAsync(ct);
        return ToDto(user);
    }

    public async Task DeleteAsync(Guid id, Guid currentUserId, CancellationToken ct)
    {
        if (id == currentUserId) throw new ConflictException("不能刪除自己。");
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("找不到此使用者。");
        db.Users.Remove(user);
        await db.SaveChangesAsync(ct);
    }

    public async Task<AppUser> ChangePasswordAsync(Guid id, string currentPassword, string newPassword, CancellationToken ct)
    {
        var user = await db.Users.FirstOrDefaultAsync(u => u.Id == id, ct) ?? throw new NotFoundException("找不到此使用者。");
        var bag = new ValidationBag();
        if (!PasswordHasher.Verify(currentPassword ?? "", user.PasswordHash)) bag.Add("currentPassword", "目前密碼不正確。");
        ValidatePassword(newPassword, bag);
        if (newPassword == currentPassword) bag.Add("newPassword", "新密碼不能與目前密碼相同。");
        bag.ThrowIfAny();

        user.PasswordHash = PasswordHasher.Hash(newPassword);
        user.MustChangePassword = false;
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        await db.SaveChangesAsync(ct);
        return user;
    }

    /// <summary>沒有任何使用者時建立預設管理員（第一次登入需改密碼）。</summary>
    public async Task<bool> EnsureDefaultAdminAsync(DefaultAdmin admin, CancellationToken ct)
    {
        if (await db.Users.AnyAsync(ct)) return false;
        db.Users.Add(new AppUser
        {
            Username = admin.Username.Trim().ToLowerInvariant(),
            DisplayName = "系統管理員",
            PasswordHash = PasswordHasher.Hash(admin.Password),
            MustChangePassword = true,
        });
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static void ValidatePassword(string? password, ValidationBag bag)
    {
        if (string.IsNullOrEmpty(password) || password.Length < MinPasswordLength)
            bag.Add("password", $"密碼至少 {MinPasswordLength} 個字元。");
    }

    public static UserDto ToDto(AppUser u) => new(u.Id, u.Username, u.DisplayName, u.IsEnabled, u.MustChangePassword, u.CreatedAt, u.LastLoginAt);
}
