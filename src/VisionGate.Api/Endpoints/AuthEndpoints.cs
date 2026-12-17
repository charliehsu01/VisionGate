using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Caching.Memory;
using VisionGate.Api.Infrastructure;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Application.Settings;
using VisionGate.Domain.Users;

namespace VisionGate.Api.Endpoints;

public sealed record LoginRequest(string Username, string Password);

public sealed record ChangePasswordRequest(string CurrentPassword, string NewPassword);

public sealed record MeDto(Guid Id, string Username, string DisplayName, bool MustChangePassword);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this RouteGroupBuilder api)
    {
        var auth = api.MapGroup("/auth");

        auth.MapPost("/login", async (LoginRequest body, UserService users, HttpContext http, CancellationToken ct) =>
        {
            var user = await users.AuthenticateAsync(body.Username ?? "", body.Password ?? "", ct);
            if (user is null)
            {
                await Task.Delay(Random.Shared.Next(300, 700), ct); // 減緩暴力嘗試
                throw new AppValidationException("password", "帳號或密碼不正確。") { Code = "invalid_credentials" };
            }
            await SignInAsync(http, user);
            return Results.Ok(ToMe(user));
        }).AllowAnonymous();

        // 登入頁的「帶入 Demo 帳號」：停用時不回傳帳密（系統設定 → 登入）
        auth.MapGet("/quick-login", (QuickLoginService quick, CancellationToken ct) => quick.GetForLoginPageAsync(ct))
            .AllowAnonymous();

        auth.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.NoContent();
        }).AllowAnonymous();

        auth.MapGet("/me", (ClaimsPrincipal principal) =>
        {
            if (principal.Identity?.IsAuthenticated != true) return Results.Unauthorized();
            return Results.Ok(new MeDto(
                Guid.Parse(principal.FindFirstValue(ClaimTypes.NameIdentifier)!),
                principal.Identity.Name ?? "",
                principal.FindFirstValue(ClaimTypes.GivenName) ?? "",
                principal.FindFirstValue(Policies.MustChangePasswordClaim) == "true"));
        }).AllowAnonymous();

        auth.MapPost("/change-password", async (ChangePasswordRequest body, UserService users, QuickLoginService quick, IMemoryCache cache, HttpContext http, CancellationToken ct) =>
        {
            var user = await users.ChangePasswordAsync(CurrentUserId(http.User), body.CurrentPassword ?? "", body.NewPassword ?? "", ct);
            await quick.SyncPasswordAsync(user.Username, body.NewPassword ?? "", ct);
            ForgetStamp(cache, user.Id);
            await SignInAsync(http, user);
            return Results.Ok(ToMe(user));
        });
    }

    public static void ForgetStamp(IMemoryCache cache, Guid userId) => cache.Remove($"user-stamp:{userId}");

    public static Guid CurrentUserId(ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : Guid.Empty;

    private static MeDto ToMe(AppUser u) => new(u.Id, u.Username, u.DisplayName, u.MustChangePassword);

    private static Task SignInAsync(HttpContext http, AppUser user)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim(ClaimTypes.Name, user.Username),
            new Claim(ClaimTypes.GivenName, user.DisplayName),
            new Claim(ClaimTypes.Role, Policies.Admin),
            new Claim(Policies.SecurityStampClaim, user.SecurityStamp),
            new Claim(Policies.MustChangePasswordClaim, user.MustChangePassword ? "true" : "false"),
        ], CookieAuthenticationDefaults.AuthenticationScheme);
        return http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
    }

    /// <summary>每個請求檢查使用者仍存在、啟用中，且密碼未變更（security stamp 相同）。結果快取 30 秒。</summary>
    public static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        if (principal is null || !Guid.TryParse(principal.FindFirstValue(ClaimTypes.NameIdentifier), out var id))
        {
            context.RejectPrincipal();
            return;
        }

        var cache = context.HttpContext.RequestServices.GetRequiredService<IMemoryCache>();
        var stamp = await cache.GetOrCreateAsync($"user-stamp:{id}", async entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30);
            var users = context.HttpContext.RequestServices.GetRequiredService<UserService>();
            var user = await users.FindAsync(id, context.HttpContext.RequestAborted);
            return user is { IsEnabled: true } ? user.SecurityStamp : null;
        });

        if (stamp is null || stamp != principal.FindFirstValue(Policies.SecurityStampClaim))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
    }

    /// <summary>第一次登入必須先改密碼：除了 /api/auth 以外的管理 API 一律回 403。</summary>
    public static IApplicationBuilder UseMustChangePassword(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var path = context.Request.Path;
        if (context.User.Identity?.IsAuthenticated == true
            && context.User.FindFirstValue(Policies.MustChangePasswordClaim) == "true"
            && path.StartsWithSegments("/api/admin"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new { title = "請先修改密碼。", code = "must_change_password", status = 403 });
            return;
        }
        await next();
    });
}
