using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Recognizers;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Application.Admin;

public sealed record RecognizerSummaryDto(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    bool IsEnabled,
    int? PublishedVersion,
    bool HasDraft,
    int LatestVersion,
    DateTimeOffset UpdatedAt);

public sealed record VersionDto(
    Guid Id,
    int Version,
    VersionStatus Status,
    string SystemPrompt,
    string UserPromptTemplate,
    IReadOnlyList<ParameterDefinition> Parameters,
    JsonNode? OutputSchema,
    bool StrictSchema,
    ModelStrategy ModelStrategy,
    IReadOnlyList<Guid> ModelIds,
    int RepairAttempts,
    int MaxFiles,
    bool ConfidenceEnabled,
    double ReviewThreshold,
    string? Notes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? PublishedAt);

public sealed record RecognizerDetailDto(
    Guid Id,
    string Code,
    string Name,
    string? Description,
    bool IsEnabled,
    int? PublishedVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<VersionDto> Versions);

public sealed record RecognizerInfoInput(string Code, string Name, string? Description, bool IsEnabled);

public sealed record VersionInput(
    string? SystemPrompt,
    string? UserPromptTemplate,
    IReadOnlyList<ParameterDefinition>? Parameters,
    JsonNode? OutputSchema,
    bool StrictSchema,
    ModelStrategy ModelStrategy,
    IReadOnlyList<Guid>? ModelIds,
    int RepairAttempts,
    int MaxFiles,
    string? Notes,
    bool ConfidenceEnabled = true,
    double ReviewThreshold = 0.8);

/// <summary>
/// 辨識設定與版本管理。編輯一律作用在草稿；發佈後草稿變成新版本、原版本封存。
/// 呼叫端可用 code@版本 呼叫封存的舊版本，方便逐步切換。
/// </summary>
public sealed partial class RecognizerService(IAppDbContext db)
{
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{1,63}$")]
    private static partial Regex CodePattern();

    public const string DefaultSchema = """
        {
          "type": "object",
          "properties": {
            "summary": { "type": "string", "description": "內容摘要" }
          },
          "required": ["summary"]
        }
        """;

    public async Task<IReadOnlyList<RecognizerSummaryDto>> ListAsync(CancellationToken ct)
    {
        var list = await db.Recognizers.AsNoTracking().OrderBy(r => r.Code).ToListAsync(ct);
        var versions = await db.RecognizerVersions.AsNoTracking()
            .Select(v => new { v.RecognizerId, v.Version, v.Status }).ToListAsync(ct);
        return list.Select(r =>
        {
            var vs = versions.Where(v => v.RecognizerId == r.Id).ToList();
            return new RecognizerSummaryDto(r.Id, r.Code, r.Name, r.Description, r.IsEnabled, r.PublishedVersion,
                vs.Any(v => v.Status == VersionStatus.Draft), vs.Count == 0 ? 0 : vs.Max(v => v.Version), r.UpdatedAt);
        }).ToList();
    }

    public async Task<RecognizerDetailDto> GetAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Recognizers.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct)
            ?? throw new NotFoundException("找不到辨識設定。");
        var versions = await db.RecognizerVersions.AsNoTracking().Where(v => v.RecognizerId == id)
            .OrderByDescending(v => v.Version).ToListAsync(ct);
        return new RecognizerDetailDto(r.Id, r.Code, r.Name, r.Description, r.IsEnabled, r.PublishedVersion, r.CreatedAt, r.UpdatedAt,
            versions.Select(ToDto).ToList());
    }

    public async Task<RecognizerDetailDto> CreateAsync(RecognizerInfoInput input, CancellationToken ct)
    {
        await ValidateInfoAsync(null, input, ct);
        var r = new Recognizer
        {
            Code = input.Code.Trim().ToLowerInvariant(),
            Name = input.Name.Trim(),
            Description = input.Description,
            IsEnabled = input.IsEnabled,
        };
        r.Versions.Add(new RecognizerVersion
        {
            Version = 1,
            Status = VersionStatus.Draft,
            SystemPrompt = "你是一個文件辨識助手，負責從圖片或 PDF 中擷取資訊。",
            UserPromptTemplate = "請辨識這份文件，依照輸出結構回傳結果。",
            OutputSchemaJson = DefaultSchema,
        });
        db.Recognizers.Add(r);
        await db.SaveChangesAsync(ct);
        return await GetAsync(r.Id, ct);
    }

    public async Task<RecognizerDetailDto> UpdateInfoAsync(Guid id, RecognizerInfoInput input, CancellationToken ct)
    {
        var r = await db.Recognizers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到辨識設定。");
        await ValidateInfoAsync(id, input, ct);
        r.Code = input.Code.Trim().ToLowerInvariant();
        r.Name = input.Name.Trim();
        r.Description = input.Description;
        r.IsEnabled = input.IsEnabled;
        r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private async Task ValidateInfoAsync(Guid? id, RecognizerInfoInput input, CancellationToken ct)
    {
        var bag = new ValidationBag().Require("name", input.Name, "名稱");
        var code = (input.Code ?? "").Trim().ToLowerInvariant();
        if (!CodePattern().IsMatch(code))
            bag.Add("code", "呼叫代碼需為 2–64 個字元，只能使用小寫英文、數字、- 與 _，且以英數開頭。");
        else if (await db.Recognizers.AnyAsync(r => r.Code == code && r.Id != id, ct))
            bag.Add("code", "呼叫代碼已被使用。");
        bag.ThrowIfAny();
    }

    /// <summary>儲存草稿；沒有草稿時以最新版本為基礎建立。</summary>
    public async Task<RecognizerDetailDto> SaveDraftAsync(Guid id, VersionInput input, CancellationToken ct)
    {
        var r = await db.Recognizers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到辨識設定。");
        var draft = await GetOrCreateDraftAsync(r, ct);

        var bag = new ValidationBag();
        var parameters = input.Parameters ?? [];
        ParameterRules.ValidateDefinitions(parameters, bag);
        var schemaText = input.OutputSchema?.ToJsonString() ?? "";
        var schemaError = SchemaValidator.CheckSchema(schemaText, out _);
        if (schemaError is not null) bag.Add("outputSchema", schemaError);
        var modelIds = (input.ModelIds ?? []).Distinct().ToList();
        if (modelIds.Count > 0)
        {
            var existing = await db.Models.Where(m => modelIds.Contains(m.Id)).Select(m => m.Id).ToListAsync(ct);
            if (existing.Count != modelIds.Count) bag.Add("modelIds", "有模型已被刪除，請重新選擇。");
        }
        bag.ThrowIfAny();

        draft.SystemPrompt = input.SystemPrompt ?? "";
        draft.UserPromptTemplate = input.UserPromptTemplate ?? "";
        draft.ParametersJson = AppJson.Serialize(parameters);
        draft.OutputSchemaJson = input.OutputSchema!.ToJsonString(AppJson.Options);
        draft.StrictSchema = input.StrictSchema;
        draft.ModelStrategy = input.ModelStrategy;
        draft.ModelIdsJson = AppJson.Serialize(modelIds);
        draft.RepairAttempts = Math.Clamp(input.RepairAttempts, 0, 3);
        draft.MaxFiles = Math.Clamp(input.MaxFiles, 1, 500);
        draft.ConfidenceEnabled = input.ConfidenceEnabled;
        draft.ReviewThreshold = Math.Round(Math.Clamp(input.ReviewThreshold, 0, 1), 2);
        draft.Notes = input.Notes;
        draft.UpdatedAt = DateTimeOffset.UtcNow;
        r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task<RecognizerDetailDto> CreateDraftAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Recognizers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到辨識設定。");
        await GetOrCreateDraftAsync(r, ct);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private async Task<RecognizerVersion> GetOrCreateDraftAsync(Recognizer r, CancellationToken ct)
    {
        var draft = await db.RecognizerVersions.FirstOrDefaultAsync(v => v.RecognizerId == r.Id && v.Status == VersionStatus.Draft, ct);
        if (draft is not null) return draft;

        var latest = await db.RecognizerVersions.AsNoTracking().Where(v => v.RecognizerId == r.Id)
            .OrderByDescending(v => v.Version).FirstOrDefaultAsync(ct);
        var basis = r.PublishedVersion is int pv
            ? await db.RecognizerVersions.AsNoTracking().FirstOrDefaultAsync(v => v.RecognizerId == r.Id && v.Version == pv, ct)
            : latest;
        draft = new RecognizerVersion
        {
            RecognizerId = r.Id,
            Version = (latest?.Version ?? 0) + 1,
            Status = VersionStatus.Draft,
            SystemPrompt = basis?.SystemPrompt ?? "",
            UserPromptTemplate = basis?.UserPromptTemplate ?? "",
            ParametersJson = basis?.ParametersJson ?? "[]",
            OutputSchemaJson = basis?.OutputSchemaJson ?? DefaultSchema,
            StrictSchema = basis?.StrictSchema ?? false,
            ModelStrategy = basis?.ModelStrategy ?? ModelStrategy.Fallback,
            ModelIdsJson = basis?.ModelIdsJson ?? "[]",
            RepairAttempts = basis?.RepairAttempts ?? 1,
            MaxFiles = basis?.MaxFiles ?? 10,
            ConfidenceEnabled = basis?.ConfidenceEnabled ?? true,
            ReviewThreshold = basis?.ReviewThreshold ?? 0.8,
        };
        db.RecognizerVersions.Add(draft);
        return draft;
    }

    public async Task<RecognizerDetailDto> PublishAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Recognizers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到辨識設定。");
        var draft = await db.RecognizerVersions.FirstOrDefaultAsync(v => v.RecognizerId == id && v.Status == VersionStatus.Draft, ct)
            ?? throw new ConflictException("目前沒有草稿可以發佈。");

        var bag = new ValidationBag();
        if (SchemaValidator.CheckSchema(draft.OutputSchemaJson, out _) is { } err) bag.Add("outputSchema", err);
        var ids = AppJson.Deserialize<List<Guid>>(draft.ModelIdsJson, []) ?? [];
        if (ids.Count == 0) bag.Add("modelIds", "發佈前請至少選擇一個模型。");
        bag.ThrowIfAny("草稿還不能發佈。");

        await ArchiveCurrentAsync(r, ct);
        draft.Status = VersionStatus.Published;
        draft.PublishedAt = DateTimeOffset.UtcNow;
        r.PublishedVersion = draft.Version;
        r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    /// <summary>把對外版本切回某個封存版本。</summary>
    public async Task<RecognizerDetailDto> ActivateAsync(Guid id, int version, CancellationToken ct)
    {
        var r = await db.Recognizers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到辨識設定。");
        var target = await db.RecognizerVersions.FirstOrDefaultAsync(v => v.RecognizerId == id && v.Version == version, ct)
            ?? throw new NotFoundException($"找不到第 {version} 版。");
        if (target.Status == VersionStatus.Draft) throw new ConflictException("草稿請用「發佈」。");

        await ArchiveCurrentAsync(r, ct);
        target.Status = VersionStatus.Published;
        r.PublishedVersion = target.Version;
        r.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    private async Task ArchiveCurrentAsync(Recognizer r, CancellationToken ct)
    {
        var current = await db.RecognizerVersions.Where(v => v.RecognizerId == r.Id && v.Status == VersionStatus.Published).ToListAsync(ct);
        foreach (var v in current) v.Status = VersionStatus.Archived;
    }

    public async Task<RecognizerDetailDto> DiscardDraftAsync(Guid id, CancellationToken ct)
    {
        var draft = await db.RecognizerVersions.FirstOrDefaultAsync(v => v.RecognizerId == id && v.Status == VersionStatus.Draft, ct)
            ?? throw new NotFoundException("目前沒有草稿。");
        if (!await db.RecognizerVersions.AnyAsync(v => v.RecognizerId == id && v.Status != VersionStatus.Draft, ct))
            throw new ConflictException("這是唯一的版本，不能捨棄。可以直接刪除整個辨識設定。");
        db.RecognizerVersions.Remove(draft);
        await db.SaveChangesAsync(ct);
        return await GetAsync(id, ct);
    }

    public async Task DeleteAsync(Guid id, CancellationToken ct)
    {
        var r = await db.Recognizers.FirstOrDefaultAsync(x => x.Id == id, ct) ?? throw new NotFoundException("找不到辨識設定。");
        var running = await db.Jobs.AnyAsync(j => j.RecognizerId == id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running), ct);
        if (running) throw new ConflictException("還有進行中的工作，請稍後再刪除。");
        db.Recognizers.Remove(r);
        await db.SaveChangesAsync(ct);
    }

    public static VersionDto ToDto(RecognizerVersion v) => new(
        v.Id, v.Version, v.Status, v.SystemPrompt, v.UserPromptTemplate,
        ParameterRules.Parse(v.ParametersJson), AppJson.ParseNode(v.OutputSchemaJson), v.StrictSchema, v.ModelStrategy,
        AppJson.Deserialize<List<Guid>>(v.ModelIdsJson, []) ?? [], v.RepairAttempts, v.MaxFiles,
        v.ConfidenceEnabled, v.ReviewThreshold, v.Notes,
        v.CreatedAt, v.UpdatedAt, v.PublishedAt);
}
