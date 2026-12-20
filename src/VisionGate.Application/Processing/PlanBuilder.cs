using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Recognizers;
using VisionGate.Application.Settings;
using VisionGate.Domain.Models;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Application.Processing;

/// <summary>把「辨識版本 + 參數 + 檔案 + 模型選擇」組成 <see cref="ExecutionPlan"/>，並做所有輸入檢查。</summary>
public sealed class PlanBuilder(IAppDbContext db, IDocumentConverter converter)
{
    public const string DefaultInstruction = "請依照系統提示詞的規則辨識以上檔案，並輸出成指定的格式。";

    /// <summary>依呼叫代碼取得版本。code 可寫成 invoice@3 指定版本；未指定時使用已發佈版本。</summary>
    public async Task<(Recognizer Recognizer, RecognizerVersion Version)> ResolvePublishedAsync(string codeWithVersion, CancellationToken ct)
    {
        var (code, version) = ParseCode(codeWithVersion);
        var recognizer = await db.Recognizers.AsNoTracking().FirstOrDefaultAsync(r => r.Code == code, ct)
            ?? throw new NotFoundException($"找不到辨識設定「{code}」。");
        if (!recognizer.IsEnabled) throw new NotFoundException($"辨識設定「{code}」已停用。");

        var number = version ?? recognizer.PublishedVersion
            ?? throw new NotFoundException($"辨識設定「{code}」尚未發佈。");
        var v = await db.RecognizerVersions.AsNoTracking()
            .FirstOrDefaultAsync(x => x.RecognizerId == recognizer.Id && x.Version == number && x.Status != VersionStatus.Draft, ct)
            ?? throw new NotFoundException($"辨識設定「{code}」沒有已發佈的第 {number} 版。");
        return (recognizer, v);
    }

    public static (string Code, int? Version) ParseCode(string value)
    {
        var s = (value ?? "").Trim();
        var at = s.LastIndexOf('@');
        if (at > 0 && int.TryParse(s[(at + 1)..], out var v) && v > 0) return (s[..at].ToLowerInvariant(), v);
        return (s.ToLowerInvariant(), null);
    }

    /// <summary>依版本設定載入模型（含連線），依優先順序排列，只保留啟用中的模型。</summary>
    public async Task<List<AiModel>> LoadModelsAsync(RecognizerVersion version, IReadOnlyList<Guid>? onlyThese, CancellationToken ct)
    {
        var ids = (onlyThese ?? AppJson.Deserialize<List<Guid>>(version.ModelIdsJson, []) ?? []).ToList();
        var models = await db.Models.AsNoTracking().Include(m => m.Connection)
            .Where(m => ids.Contains(m.Id) && m.IsEnabled)
            .ToListAsync(ct);
        return models
            .Where(m => m.Connection is { IsEnabled: true })
            .OrderBy(m => ids.IndexOf(m.Id))
            .ToList();
    }

    public void ValidateFiles(IReadOnlyList<InputFile> files, RecognizerVersion version, QueueSettings settings)
    {
        var max = Math.Min(Math.Max(1, version.MaxFiles), settings.MaxFilesPerJob);
        if (files.Count == 0) throw new AppValidationException("files", "請至少上傳一個檔案（圖片或 PDF）。") { Code = "no_files" };
        if (files.Count > max) throw new AppValidationException("files", $"一次最多 {max} 個檔案。") { Code = "too_many_files" };
        var maxBytes = (long)settings.MaxFileSizeMegabytes * 1024 * 1024;
        foreach (var f in files)
            if (f.Data.LongLength > maxBytes)
                throw new AppValidationException("files", $"檔案「{f.Name}」超過 {settings.MaxFileSizeMegabytes} MB。") { Code = "file_too_large" };
    }

    public List<FileSummary> Summarize(IReadOnlyList<InputFile> files)
    {
        var list = new List<FileSummary>();
        foreach (var f in files)
        {
            int? pages = null;
            if (f.Kind == FileKind.Pdf)
            {
                try { pages = converter.GetPdfPageCount(f.Data); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new AppValidationException("files", $"無法讀取 PDF「{f.Name}」，檔案可能損毀或有密碼保護。") { Code = "invalid_pdf" };
                }
            }
            list.Add(new FileSummary(f.Name, f.MediaType, f.Data.LongLength, pages));
        }
        return list;
    }

    public ExecutionPlan Build(
        Recognizer recognizer, RecognizerVersion version, JsonObject? parameters, IReadOnlyList<InputFile> files,
        IReadOnlyList<AiModel> models, IReadOnlyList<FileSummary> summaries)
    {
        if (models.Count == 0)
            throw new AppValidationException("models", $"辨識設定「{recognizer.Code}」沒有可用的模型（模型或連線可能已停用）。") { Code = "no_model" };

        var schemaError = SchemaValidator.CheckSchema(version.OutputSchemaJson, out var schema);
        if (schemaError is not null || schema is null)
            throw new AppValidationException("outputSchema", $"輸出結構有誤：{schemaError}") { Code = "invalid_schema" };

        var defs = ParameterRules.Parse(version.ParametersJson);
        var values = ParameterRules.Bind(defs, parameters);
        var fileNames = files.Select(f => f.Name).ToList();
        var systemPrompt = PromptRenderer.Compose(version.SystemPrompt ?? "", PromptTargets.System, defs, values, fileNames);
        // 辨識指示固定為預設句，不使用版本中的自訂內容（舊版本的內容一併忽略）。
        var userPrompt = PromptRenderer.Compose(DefaultInstruction, PromptTargets.User, defs, values, fileNames);

        return new ExecutionPlan(
            recognizer.Id, recognizer.Code, version.Status == VersionStatus.Draft ? 0 : version.Version,
            systemPrompt, userPrompt, schema, version.StrictSchema, version.ModelStrategy,
            Math.Clamp(version.RepairAttempts, 0, 3), models, summaries, values,
            version.ConfidenceEnabled, Math.Clamp(version.ReviewThreshold, 0, 1));
    }
}
