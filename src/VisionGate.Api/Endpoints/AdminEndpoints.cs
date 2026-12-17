using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Caching.Memory;
using VisionGate.Api.Infrastructure;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Application.Processing;
using VisionGate.Application.Settings;
using VisionGate.Domain.Jobs;
using VisionGate.Infrastructure;
using VisionGate.Infrastructure.Persistence;

namespace VisionGate.Api.Endpoints;

public sealed record DatabaseInfoDto(DatabaseProvider Provider, string ConnectionString, string Source, string DataDirectory, bool PendingRestart, DatabaseProvider? PendingProvider);

public sealed record DatabaseInput(DatabaseProvider Provider, string? ConnectionString);

public sealed record SystemInfoDto(
    string Version,
    string InstanceName,
    string Environment,
    string OperatingSystem,
    string Runtime,
    DatabaseProvider DatabaseProvider,
    string DataDirectory,
    DateTimeOffset StartedAt,
    QueueSnapshot Queue);

/// <summary>管理介面 API（/api/admin），需登入。</summary>
public static class AdminEndpoints
{
    private static readonly DateTimeOffset StartedAt = DateTimeOffset.UtcNow;

    public static void MapAdminEndpoints(this RouteGroupBuilder api)
    {
        var admin = api.MapGroup("/admin").RequireAuthorization(Policies.Admin).WithTags("管理");

        admin.MapGet("/dashboard", (DashboardService s, CancellationToken ct) => s.GetAsync(ct));

        admin.MapGet("/system", (JobQueue queue, StoragePaths paths, DatabaseConfig db, JobInstance instance, IWebHostEnvironment env) =>
            new SystemInfoDto(
                typeof(AdminEndpoints).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev",
                instance.Name,
                env.EnvironmentName,
                RuntimeInformation.OSDescription,
                RuntimeInformation.FrameworkDescription,
                db.Provider,
                paths.DataDirectory,
                StartedAt,
                queue.Snapshot()));

        MapConnections(admin.MapGroup("/connections"));
        MapModels(admin.MapGroup("/models"));
        MapRecognizers(admin.MapGroup("/recognizers"));
        MapClients(admin.MapGroup("/clients"));
        MapJobs(admin.MapGroup("/jobs"));
        MapSettings(admin.MapGroup("/settings"));
        MapUsers(admin.MapGroup("/users"));

        admin.MapPost("/playground", async (HttpContext http, PlaygroundService playground, CancellationToken ct) =>
        {
            var input = await RequestReader.ReadAsync(http.Request, ct);
            if (!Guid.TryParse(input.Fields.GetValueOrDefault("recognizerId"), out var recognizerId))
                throw new AppValidationException("recognizerId", "請選擇辨識設定。");
            _ = int.TryParse(input.Fields.GetValueOrDefault("version"), out var version);
            var modelIds = (input.Fields.GetValueOrDefault("modelIds") ?? "")
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => Guid.TryParse(s, out var g) ? g : Guid.Empty).Where(g => g != Guid.Empty).Distinct().ToList();

            // 測試台的參數只取 params 欄位（表單上的其他欄位是控制用）
            var parameters = input.Fields.TryGetValue("params", out var raw) && !string.IsNullOrWhiteSpace(raw)
                ? AppJson.ParseNode(raw) as JsonObject ?? throw new AppValidationException("params", "params 必須是 JSON 物件。")
                : input.Parameters;
            var runs = await playground.RunAsync(
                new PlaygroundRequest(recognizerId, version, modelIds, parameters, input.Files), http.User.Identity?.Name ?? "", ct);
            return Results.Ok(runs);
        }).DisableAntiforgery();
    }

    private static void MapConnections(RouteGroupBuilder g)
    {
        g.MapGet("", (ConnectionService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapGet("/{id:guid}", (Guid id, ConnectionService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapPost("", (ConnectionInput body, ConnectionService s, CancellationToken ct) => s.SaveAsync(null, body, ct));
        g.MapPut("/{id:guid}", (Guid id, ConnectionInput body, ConnectionService s, CancellationToken ct) => s.SaveAsync(id, body, ct));
        g.MapPost("/{id:guid}/test", (Guid id, ConnectionService s, CancellationToken ct) => s.TestAsync(id, ct));
        g.MapPost("/test", (ConnectionTestRequest body, ConnectionService s, CancellationToken ct) => s.TestInputAsync(body, ct));
        g.MapDelete("/{id:guid}", async (Guid id, ConnectionService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });
    }

    private static void MapModels(RouteGroupBuilder g)
    {
        g.MapGet("", (ModelService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapGet("/{id:guid}", (Guid id, ModelService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapPost("", (ModelInput body, ModelService s, CancellationToken ct) => s.SaveAsync(null, body, ct));
        g.MapPut("/{id:guid}", (Guid id, ModelInput body, ModelService s, CancellationToken ct) => s.SaveAsync(id, body, ct));
        g.MapDelete("/{id:guid}", async (Guid id, ModelService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        g.MapPost("/{id:guid}/test", (Guid id, ModelService s, CancellationToken ct) => s.TestAsync(id, ct));
    }

    private static void MapRecognizers(RouteGroupBuilder g)
    {
        g.MapGet("", (RecognizerService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapPost("", (RecognizerInfoInput body, RecognizerService s, CancellationToken ct) => s.CreateAsync(body, ct));
        g.MapGet("/{id:guid}", (Guid id, RecognizerService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapPut("/{id:guid}", (Guid id, RecognizerInfoInput body, RecognizerService s, CancellationToken ct) => s.UpdateInfoAsync(id, body, ct));
        g.MapDelete("/{id:guid}", async (Guid id, RecognizerService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        g.MapPost("/{id:guid}/draft", (Guid id, RecognizerService s, CancellationToken ct) => s.CreateDraftAsync(id, ct));
        g.MapPut("/{id:guid}/draft", (Guid id, VersionInput body, RecognizerService s, CancellationToken ct) => s.SaveDraftAsync(id, body, ct));
        g.MapDelete("/{id:guid}/draft", (Guid id, RecognizerService s, CancellationToken ct) => s.DiscardDraftAsync(id, ct));
        g.MapPost("/{id:guid}/publish", (Guid id, RecognizerService s, CancellationToken ct) => s.PublishAsync(id, ct));
        g.MapPost("/{id:guid}/versions/{version:int}/activate", (Guid id, int version, RecognizerService s, CancellationToken ct) =>
            s.ActivateAsync(id, version, ct));
    }

    private static void MapClients(RouteGroupBuilder g)
    {
        g.MapGet("", (ClientAppService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapPost("", (ClientInput body, ClientAppService s, CancellationToken ct) => s.CreateAsync(body, ct));
        g.MapPut("/{id:guid}", (Guid id, ClientInput body, ClientAppService s, CancellationToken ct) => s.UpdateAsync(id, body, ct));
        g.MapDelete("/{id:guid}", async (Guid id, ClientAppService s, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, ct);
            return Results.NoContent();
        });
        g.MapPost("/{id:guid}/regenerate-key", (Guid id, ClientAppService s, CancellationToken ct) => s.RegenerateKeyAsync(id, ct));
        g.MapPost("/{id:guid}/regenerate-callback-secret", (Guid id, ClientAppService s, CancellationToken ct) =>
            s.RegenerateCallbackSecretAsync(id, ct));
    }

    private static void MapJobs(RouteGroupBuilder g)
    {
        g.MapGet("", (JobQueryService s, JobStatus? status, JobSource? source, string? recognizer, Guid? clientAppId,
                DateTimeOffset? from, DateTimeOffset? to, bool? needsReview, int? page, int? pageSize, CancellationToken ct) =>
            s.SearchAsync(new JobFilter(status, source, recognizer, clientAppId, from, to, needsReview, page ?? 1, pageSize ?? 50), ct));
        g.MapGet("/{id:guid}", (Guid id, JobQueryService s, CancellationToken ct) => s.GetAsync(id, ct));
        g.MapPost("/{id:guid}/cancel", (Guid id, JobQueryService s, CancellationToken ct) => s.CancelAsync(id, ct));
    }

    private static void MapSettings(RouteGroupBuilder g)
    {
        g.MapGet("/queue", (SettingsService s, CancellationToken ct) => s.GetQueueAsync(ct));
        g.MapPut("/queue", async (QueueSettings body, SettingsService s, JobQueue queue, CancellationToken ct) =>
        {
            var saved = await s.SaveQueueAsync(body, ct);
            queue.Workers.Limit = saved.WorkerCount;
            return saved;
        });

        g.MapGet("/quick-login", (QuickLoginService s, CancellationToken ct) => s.GetAsync(ct));
        g.MapPut("/quick-login", (QuickLoginInput body, QuickLoginService s, CancellationToken ct) => s.SaveAsync(body, ct));

        g.MapGet("/database", (DatabaseConfig current, StoragePaths paths, IConfiguration configuration) =>
            DescribeDatabase(current, paths, configuration));

        g.MapPost("/database/test", (DatabaseInput body, StoragePaths paths, CancellationToken ct) =>
            DatabaseConfigLoader.TestAsync(body.Provider, body.ConnectionString ?? "", paths.DataDirectory, ct));

        g.MapPut("/database", async (DatabaseInput body, DatabaseConfig current, StoragePaths paths, IConfiguration configuration, CancellationToken ct) =>
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VISIONGATE_DB_PROVIDER")))
                throw new ConflictException("資料庫目前由環境變數 VISIONGATE_DB_PROVIDER 指定，請修改環境變數。");
            if (body.Provider == DatabaseProvider.SqlServer && string.IsNullOrWhiteSpace(body.ConnectionString))
                throw new AppValidationException("connectionString", "請輸入 SQL Server 連線字串。");

            var test = await DatabaseConfigLoader.TestAsync(body.Provider, body.ConnectionString ?? "", paths.DataDirectory, ct);
            if (!test.Ok) throw new AppValidationException("connectionString", test.Message);

            DatabaseConfigLoader.Save(paths.DataDirectory, body.Provider, body.ConnectionString ?? "");
            return DescribeDatabase(current, paths, configuration);
        });
    }

    private static DatabaseInfoDto DescribeDatabase(DatabaseConfig current, StoragePaths paths, IConfiguration configuration)
    {
        var configured = DatabaseConfigLoader.Load(configuration, paths.DataDirectory);
        var pending = configured.Provider != current.Provider || configured.ConnectionString != current.ConnectionString;
        return new DatabaseInfoDto(current.Provider, DatabaseConfigLoader.Mask(current), current.Source, paths.DataDirectory,
            pending, pending ? configured.Provider : null);
    }

    private static void MapUsers(RouteGroupBuilder g)
    {
        g.MapGet("", (UserService s, CancellationToken ct) => s.ListAsync(ct));
        g.MapPost("", (UserInput body, UserService s, CancellationToken ct) => s.CreateAsync(body, ct));
        g.MapPut("/{id:guid}", async (Guid id, UserInput body, UserService s, QuickLoginService quick, IMemoryCache cache, HttpContext http, CancellationToken ct) =>
        {
            var result = await s.UpdateAsync(id, body, AuthEndpoints.CurrentUserId(http.User), ct);
            if (!string.IsNullOrEmpty(body.Password)) await quick.SyncPasswordAsync(result.Username, body.Password, ct);
            AuthEndpoints.ForgetStamp(cache, id);
            return result;
        });
        g.MapDelete("/{id:guid}", async (Guid id, UserService s, IMemoryCache cache, HttpContext http, CancellationToken ct) =>
        {
            await s.DeleteAsync(id, AuthEndpoints.CurrentUserId(http.User), ct);
            AuthEndpoints.ForgetStamp(cache, id);
            return Results.NoContent();
        });
    }
}
