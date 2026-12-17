using System.Diagnostics;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Models;

namespace VisionGate.Application.Admin;

public sealed record ModelDto(
    Guid Id,
    string Name,
    Guid ConnectionId,
    string ConnectionName,
    ConnectionKind ConnectionKind,
    WireProtocol Protocol,
    string ModelName,
    double? Temperature,
    int MaxOutputTokens,
    string? ReasoningEffort,
    string ImageDetail,
    PdfMode PdfMode,
    int PdfDpi,
    int MaxPdfPages,
    int MaxImageEdge,
    int MaxConcurrency,
    decimal? InputCostPerMillion,
    decimal? OutputCostPerMillion,
    bool IsEnabled,
    string? Notes,
    DateTimeOffset UpdatedAt);

public sealed record ModelInput(
    string Name,
    Guid ConnectionId,
    string ModelName,
    double? Temperature,
    int MaxOutputTokens,
    string? ReasoningEffort,
    string? ImageDetail,
    PdfMode PdfMode,
    int PdfDpi,
    int MaxPdfPages,
    int MaxImageEdge,
    int MaxConcurrency,
    decimal? InputCostPerMillion,
    decimal? OutputCostPerMillion,
    bool IsEnabled,
    string? Notes);

public sealed record ModelTestResult(bool Ok, int LatencyMs, JsonNode? Output, string? Error, int InputTokens, int OutputTokens);

public sealed class ModelService(IAppDbContext db, IVisionClientFactory clients)
{
    private static readonly string[] ImageDetails = ["auto", "low", "high"];
    private static readonly string[] Efforts = ["minimal", "low", "medium", "high"];

    public async Task<IReadOnlyList<ModelDto>> ListAsync(CancellationToken ct)
    {
        var list = await db.Models.AsNoTracking().Include(m => m.Connection).OrderBy(m => m.Name).ToListAsync(ct);
        return list.Select(ToDto).ToList();
    }

    public async Task<ModelDto> GetAsync(Guid id, CancellationToken ct)
    {
        var m = await db.Models.AsNoTracking().Include(x => x.Connection).FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException("找不到此模型。");
        return ToDto(m);
    }

    public async Task<ModelDto> SaveAsync(Guid? id, ModelInput input, CancellationToken ct)
    {
        var bag = new ValidationBag().Require("name", input.Name, "名稱").Require("modelName", input.ModelName, "部署名稱 / 模型 ID");
        var connection = await db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == input.ConnectionId, ct);
        if (connection is null) bag.Add("connectionId", "請選擇連線。");
        if (input.Temperature is < 0 or > 2) bag.Add("temperature", "Temperature 必須介於 0 到 2。");
        if (!string.IsNullOrWhiteSpace(input.ReasoningEffort) && !Efforts.Contains(input.ReasoningEffort))
            bag.Add("reasoningEffort", "推理強度必須是 minimal / low / medium / high。");
        AiModel entity;
        if (id is null) entity = new AiModel();
        else entity = await db.Models.FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw new NotFoundException("找不到此模型。");
        if (await db.Models.AnyAsync(m => m.Name == input.Name && m.Id != entity.Id, ct))
            bag.Add("name", "名稱已被使用（呼叫端用名稱指定模型，必須唯一）。");
        bag.ThrowIfAny();

        entity.Name = input.Name.Trim();
        entity.ConnectionId = input.ConnectionId;
        entity.ModelName = input.ModelName.Trim();
        entity.Temperature = input.Temperature;
        entity.MaxOutputTokens = Math.Clamp(input.MaxOutputTokens, 256, 200_000);
        entity.ReasoningEffort = string.IsNullOrWhiteSpace(input.ReasoningEffort) ? null : input.ReasoningEffort;
        entity.ImageDetail = ImageDetails.Contains(input.ImageDetail) ? input.ImageDetail! : "auto";
        entity.PdfMode = input.PdfMode;
        entity.PdfDpi = Math.Clamp(input.PdfDpi, 72, 400);
        entity.MaxPdfPages = Math.Clamp(input.MaxPdfPages, 1, 500);
        entity.MaxImageEdge = input.MaxImageEdge <= 0 ? 0 : Math.Clamp(input.MaxImageEdge, 256, 10_000);
        entity.MaxConcurrency = Math.Clamp(input.MaxConcurrency, 0, 1000);
        entity.InputCostPerMillion = input.InputCostPerMillion;
        entity.OutputCostPerMillion = input.OutputCostPerMillion;
        entity.IsEnabled = input.IsEnabled;
        entity.Notes = input.Notes;
        entity.UpdatedAt = DateTimeOffset.UtcNow;
        if (id is null) db.Models.Add(entity);
        await db.SaveChangesAsync(ct);
        return await GetAsync(entity.Id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var entity = await db.Models.FirstOrDefaultAsync(m => m.Id == id, ct) ?? throw new NotFoundException("找不到此模型。");
        var key = id.ToString();
        var used = (await db.RecognizerVersions.AsNoTracking()
                .Where(v => v.ModelIdsJson.Contains(key))
                .Select(v => new { v.RecognizerId, v.Version })
                .ToListAsync(ct))
            .Select(v => v.RecognizerId).Distinct().ToList();
        if (used.Count > 0)
        {
            var codes = await db.Recognizers.AsNoTracking().Where(r => used.Contains(r.Id)).Select(r => r.Code).ToListAsync(ct);
            throw new ConflictException($"此模型仍被辨識設定使用：{string.Join("、", codes)}。可以改為停用。");
        }
        db.Models.Remove(entity);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>送一個純文字的小請求，確認端點、金鑰、部署名稱與結構化輸出都可用。</summary>
    public async Task<ModelTestResult> TestAsync(Guid id, CancellationToken ct)
    {
        var model = await db.Models.AsNoTracking().Include(m => m.Connection).FirstOrDefaultAsync(m => m.Id == id, ct)
            ?? throw new NotFoundException("找不到此模型。");
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["ok"] = new JsonObject { ["type"] = "boolean" },
                ["model"] = new JsonObject { ["type"] = "string", ["description"] = "你的模型名稱" },
            },
            ["required"] = new JsonArray("ok", "model"),
            ["additionalProperties"] = false,
        };
        var request = new VisionRequest("你是連線測試助手。", [new TextPart("請回覆 ok=true，並填入你的模型名稱。")], schema, true);
        var sw = Stopwatch.StartNew();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(Math.Max(10, model.Connection!.TimeoutSeconds)));
            var resp = await clients.Create(model.Connection!, model).CompleteAsync(request, cts.Token);
            var ok = resp.Output is JsonObject o && o["ok"]?.GetValueKind() == System.Text.Json.JsonValueKind.True;
            return new ModelTestResult(ok, (int)sw.ElapsedMilliseconds, resp.Output ?? (resp.RawText is null ? null : JsonValue.Create(resp.RawText)),
                ok ? null : "模型有回應，但輸出不符合預期。", resp.InputTokens, resp.OutputTokens);
        }
        catch (Exception ex) when (ex is ProviderException or HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            var message = ex is OperationCanceledException ? "連線逾時。" : ex.Message;
            return new ModelTestResult(false, (int)sw.ElapsedMilliseconds, null, message, 0, 0);
        }
    }

    private static ModelDto ToDto(AiModel m) => new(
        m.Id, m.Name, m.ConnectionId, m.Connection?.Name ?? "", m.Connection?.Kind ?? ConnectionKind.AzureOpenAi,
        m.Connection?.Protocol ?? WireProtocol.OpenAiChatCompletions, m.ModelName, m.Temperature, m.MaxOutputTokens,
        m.ReasoningEffort, m.ImageDetail, m.PdfMode, m.PdfDpi, m.MaxPdfPages, m.MaxImageEdge, m.MaxConcurrency,
        m.InputCostPerMillion, m.OutputCostPerMillion, m.IsEnabled, m.Notes, m.UpdatedAt);
}
