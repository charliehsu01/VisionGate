using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using VisionGate.Api.Endpoints;
using VisionGate.Api.Infrastructure;
using VisionGate.Application;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Infrastructure;
using VisionGate.Infrastructure.Persistence;

// 敏感設定可放在 .env（不進版控）。依序找：VISIONGATE_ENV_FILE、程式所在資料夾、目前資料夾、專案根目錄。已存在的環境變數優先。
DotEnv.Load(
    Environment.GetEnvironmentVariable("VISIONGATE_ENV_FILE") ?? "",
    Path.Combine(AppContext.BaseDirectory, ".env"),
    ".env",
    "../../.env");

var builder = WebApplication.CreateBuilder(new WebApplicationOptions
{
    Args = args,
    // 以 Windows 服務執行時，工作目錄是 System32，改用程式所在資料夾
    ContentRootPath = Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService() ? AppContext.BaseDirectory : default,
});

// Windows 服務 / Linux systemd（在其他平台上不會有作用）
builder.Host.UseWindowsService(o => o.ServiceName = "VisionGate");
builder.Host.UseSystemd();

var instanceName = Environment.GetEnvironmentVariable("VISIONGATE_INSTANCE") is { Length: > 0 } envInstance
    ? envInstance
    : builder.Configuration["InstanceName"] is { Length: > 0 } configured ? configured : Environment.MachineName;

builder.Services
    .AddVisionGateApplication(instanceName)
    .AddVisionGateInfrastructure(builder.Configuration, builder.Environment, out var database);

// 上傳大小：預設 200 MB（IIS 另需在 web.config 設定 maxAllowedContentLength）
var maxBodyMb = builder.Configuration.GetValue("Limits:MaxRequestBodyMegabytes", 200);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = maxBodyMb * 1024L * 1024L);
builder.Services.Configure<FormOptions>(o =>
{
    o.MultipartBodyLengthLimit = maxBodyMb * 1024L * 1024L;
    o.ValueLengthLimit = 64 * 1024 * 1024;
});
builder.Services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = maxBodyMb * 1024L * 1024L);

builder.Services.ConfigureHttpJsonOptions(o => AppJson.Configure(o.SerializerOptions));
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddHealthChecks();
builder.Services.AddOpenApi("v1");

builder.Services.AddSingleton(new DefaultAdmin(
    Environment.GetEnvironmentVariable("VISIONGATE_ADMIN_USERNAME") is { Length: > 0 } user ? user : "admin",
    Environment.GetEnvironmentVariable("VISIONGATE_ADMIN_PASSWORD") is { Length: > 0 } pass ? pass : "VisionGate@admin"));

// 管理介面：帳號密碼 + Cookie。API 未登入回 401、權限不足回 403（不轉址）。
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "visiongate.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = StatusCodes.Status401Unauthorized; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = StatusCodes.Status403Forbidden; return Task.CompletedTask; };
        o.Events.OnValidatePrincipal = AuthEndpoints.ValidatePrincipalAsync;
    });
builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.Admin, p => p.RequireRole(Policies.Admin));

builder.Services.AddCors(o => o.AddPolicy("dev", p => p
    .WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
    .AllowAnyHeader()
    .AllowAnyMethod()
    .AllowCredentials()));

builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

var app = builder.Build();

app.Logger.LogInformation("VisionGate 啟動：執行個體 {Instance}，資料庫 {Provider}（來源：{Source}）", instanceName, database.Provider, database.Source);
await DatabaseInitializer.InitializeAsync(app.Services, app.Services.GetRequiredService<DefaultAdmin>(), app.Logger);

if (builder.Configuration.GetValue("ForwardedHeaders:Enabled", false)) app.UseForwardedHeaders();

// 反向代理（非 IIS）掛在子路徑時可設定 PathBase，例如 "/visiongate"；IIS 虛擬目錄會自動帶入
if (builder.Configuration["PathBase"] is { Length: > 0 } pathBase) app.UsePathBase(pathBase);
app.UseRouting();

app.UseExceptionHandler();
app.UseStatusCodePages();
if (app.Environment.IsDevelopment()) app.UseCors("dev");

app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();
app.UseMustChangePassword();

app.MapHealthChecks("/healthz");
app.MapOpenApi("/openapi/{documentName}.json");

// 管理介面 API（需登入）；登入相關端點個別開放匿名
var api = app.MapGroup("/api").RequireAuthorization();
api.MapAuthEndpoints();
api.MapAdminEndpoints();

// 呼叫端 API（API 金鑰）
app.MapPublicEndpoints();

// 其餘路徑交給前端路由
app.MapSpaFallback();

await app.RunAsync();

/// <summary>供整合測試（WebApplicationFactory）使用。</summary>
public partial class Program;
