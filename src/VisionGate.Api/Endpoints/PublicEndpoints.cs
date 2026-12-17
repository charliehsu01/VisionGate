using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VisionGate.Api.Infrastructure;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Application.Processing;
using VisionGate.Application.Recognizers;
using VisionGate.Application.Settings;
using VisionGate.Domain.Clients;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Api.Endpoints;

public sealed record PublicRecognizerDto(
    string Code,
    string Name,
    string? Description,
    int Version,
    IReadOnlyList<ParameterDefinition> Parameters,
    System.Text.Json.Nodes.JsonNode? OutputSchema,
    int MaxFiles,
    IReadOnlyList<string>? Models);

/// <summary>
/// 呼叫端 API（/api/v1）。以 API 金鑰認證：X-Api-Key 標頭，或 Authorization: Bearer vg_…。
/// </summary>
public static class PublicEndpoints
{
    private const string ClientItemKey = "vg:client";

    public static void MapPublicEndpoints(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/api/v1")
            .AllowAnonymous() // 不使用 cookie，改由 API 金鑰認證
            .AddEndpointFilter(ApiKeyFilter)
            .WithTags("呼叫端 API");

        // 同步：在同一個請求等候結果；超過等待秒數改回 202 與工作編號
        v1.MapPost("/recognize/{recognizer}", async (string recognizer, HttpContext http, JobService jobs, SettingsService settings, CancellationToken ct) =>
        {
            var client = Client(http);
            var input = await RequestReader.ReadAsync(http.Request, ct);
            var (job, queued) = await jobs.SubmitAsync(new SubmitRequest(recognizer, input.Files, input.Parameters, input.Model, true), client, ct);

            var s = await settings.GetQueueAsync(ct);
            var wait = s.SyncWaitSeconds;
            if (http.Request.Query.TryGetValue("wait", out var w) && int.TryParse(w, out var requested))
                wait = Math.Clamp(requested, 0, s.SyncWaitSeconds);

            var finished = await Task.WhenAny(queued.Completion.Task, Task.Delay(TimeSpan.FromSeconds(wait), ct)) == queued.Completion.Task;
            var dto = await jobs.GetAsync(job.Id, client.Id, CancellationToken.None);
            if (finished) return Results.Ok(dto);
            return Results.Accepted(JobUrl(http, job.Id), dto);
        })
        .WithSummary("辨識（同步等候結果）")
        .WithDescription("multipart/form-data：檔案（可多個）、params（JSON）、model；或 application/json。查詢參數 wait 可縮短等候秒數。逾時回 202，之後以 GET /api/v1/jobs/{id} 取得結果。")
        .DisableAntiforgery();

        // 非同步：立即回 202 與工作編號
        v1.MapPost("/jobs/{recognizer}", async (string recognizer, HttpContext http, JobService jobs, CancellationToken ct) =>
        {
            var client = Client(http);
            var input = await RequestReader.ReadAsync(http.Request, ct);
            var (job, _) = await jobs.SubmitAsync(new SubmitRequest(recognizer, input.Files, input.Parameters, input.Model, false), client, ct);
            return Results.Accepted(JobUrl(http, job.Id), JobService.ToPublic(job));
        })
        .WithSummary("建立非同步辨識工作")
        .WithDescription("立即回 202 與工作編號。完成後可查詢 GET /api/v1/jobs/{id}，或由呼叫端設定的結果通知網址接收結果。")
        .DisableAntiforgery();

        v1.MapGet("/jobs/{id:guid}", async (Guid id, HttpContext http, JobService jobs, CancellationToken ct) =>
        {
            var dto = await jobs.GetAsync(id, Client(http).Id, ct);
            if (dto.Status is JobStatus.Queued or JobStatus.Running)
                http.Response.Headers.RetryAfter = "2";
            return Results.Ok(dto);
        }).WithSummary("查詢工作狀態與結果");

        v1.MapDelete("/jobs/{id:guid}", async (Guid id, HttpContext http, JobService jobs, CancellationToken ct) =>
            Results.Ok(await jobs.CancelAsync(id, Client(http).Id, ct)))
            .WithSummary("取消工作（佇列中或執行中）");

        v1.MapGet("/recognizers", async (HttpContext http, IAppDbContext db, CancellationToken ct) =>
        {
            var client = Client(http);
            var allowed = AppJson.Deserialize<List<string>>(client.AllowedRecognizersJson, []) ?? [];
            var recognizers = await db.Recognizers.AsNoTracking()
                .Where(r => r.IsEnabled && r.PublishedVersion != null).OrderBy(r => r.Code).ToListAsync(ct);
            var list = new List<PublicRecognizerDto>();
            foreach (var r in recognizers.Where(x => allowed.Count == 0 || allowed.Contains(x.Code)))
                list.Add(await DescribeAsync(db, r, client, ct));
            return Results.Ok(list);
        }).WithSummary("可使用的辨識設定（含參數與輸出結構）");

        v1.MapGet("/recognizers/{code}", async (string code, HttpContext http, PlanBuilder plans, IAppDbContext db, CancellationToken ct) =>
        {
            var client = Client(http);
            var (recognizer, _) = await plans.ResolvePublishedAsync(code, ct);
            var allowed = AppJson.Deserialize<List<string>>(client.AllowedRecognizersJson, []) ?? [];
            if (allowed.Count > 0 && !allowed.Contains(recognizer.Code)) throw new ForbiddenException("沒有權限使用此辨識設定。");
            return Results.Ok(await DescribeAsync(db, recognizer, client, ct));
        }).WithSummary("辨識設定說明");
    }

    private static async Task<PublicRecognizerDto> DescribeAsync(IAppDbContext db, Recognizer r, ClientApp client, CancellationToken ct)
    {
        var v = await db.RecognizerVersions.AsNoTracking().FirstAsync(x => x.RecognizerId == r.Id && x.Version == r.PublishedVersion, ct);
        List<string>? models = null;
        if (client.AllowModelOverride)
        {
            var ids = AppJson.Deserialize<List<Guid>>(v.ModelIdsJson, []) ?? [];
            models = await db.Models.AsNoTracking().Where(m => ids.Contains(m.Id) && m.IsEnabled).Select(m => m.Name).ToListAsync(ct);
        }
        return new PublicRecognizerDto(r.Code, r.Name, r.Description, v.Version, ParameterRules.Parse(v.ParametersJson),
            AppJson.ParseNode(v.OutputSchemaJson), v.MaxFiles, models);
    }

    private static async ValueTask<object?> ApiKeyFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        var http = context.HttpContext;
        var key = http.Request.Headers["X-Api-Key"].ToString();
        if (string.IsNullOrEmpty(key))
        {
            var auth = http.Request.Headers.Authorization.ToString();
            if (auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) key = auth["Bearer ".Length..].Trim();
        }

        var clients = http.RequestServices.GetRequiredService<ClientAppService>();
        var client = await clients.AuthenticateAsync(key, http.RequestAborted);
        if (client is null)
        {
            return Results.Problem(
                title: string.IsNullOrEmpty(key) ? "缺少 API 金鑰（X-Api-Key 標頭）。" : "API 金鑰無效或呼叫端已停用。",
                statusCode: StatusCodes.Status401Unauthorized,
                extensions: new Dictionary<string, object?> { ["code"] = "unauthorized" });
        }
        http.Items[ClientItemKey] = client;
        return await next(context);
    }

    private static ClientApp Client(HttpContext http) =>
        http.Items[ClientItemKey] as ClientApp ?? throw new InvalidOperationException("缺少呼叫端資訊。");

    private static string JobUrl(HttpContext http, Guid id) =>
        string.Create(CultureInfo.InvariantCulture, $"{http.Request.PathBase}/api/v1/jobs/{id}");
}
