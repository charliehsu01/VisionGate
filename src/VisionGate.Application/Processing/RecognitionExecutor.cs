using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Recognizers;
using VisionGate.Domain.Models;
using VisionGate.Domain.Recognizers;

namespace VisionGate.Application.Processing;

/// <summary>執行一次辨識所需的全部資訊（受理時決定，之後不再讀設定）。</summary>
public sealed record ExecutionPlan(
    Guid RecognizerId,
    string RecognizerCode,
    int Version,
    string SystemPrompt,
    string UserPrompt,
    JsonObject OutputSchema,
    bool StrictSchema,
    ModelStrategy Strategy,
    int RepairAttempts,
    IReadOnlyList<AiModel> Models,
    IReadOnlyList<FileSummary> Files,
    IReadOnlyDictionary<string, string> Parameters,
    bool ConfidenceEnabled = false,
    double ReviewThreshold = 0.8);

public sealed record AttemptRecord(
    Guid ModelId,
    string Model,
    bool Ok,
    bool? Valid,
    int Repairs,
    int DurationMs,
    int InputTokens,
    int OutputTokens,
    string? Error);

public sealed record ExecutionOutcome(
    bool Succeeded,
    JsonNode? Result,
    bool? IsValid,
    IReadOnlyList<string> ValidationErrors,
    AiModel? Model,
    IReadOnlyList<AttemptRecord> Attempts,
    IReadOnlyList<string> Warnings,
    int InputTokens,
    int OutputTokens,
    decimal? EstimatedCost,
    string? ErrorCode,
    string? Error,
    ConfidenceReport? Confidence = null);

/// <summary>
/// 辨識核心：準備內容（圖片縮小、PDF 原生或轉圖）→ 依序呼叫模型 → 驗證輸出結構 → 必要時要求修正 → 失敗換下一個模型。
/// </summary>
public sealed class RecognitionExecutor(
    IVisionClientFactory clients,
    IDocumentConverter converter,
    ModelLimiter limiter,
    ILogger<RecognitionExecutor> logger)
{
    public const string StandardInstruction =
        "\n\n---\n系統規則：只根據提供的圖片 / 文件內容作答，不要臆測。輸出必須完全符合指定的 JSON 結構；" +
        "看不清楚或文件中沒有的欄位，若結構允許請填 null，否則填空字串。";

    /// <summary>系統自動附上的背景資訊（不需在提示詞裡設定）：今天日期與檔案數量。</summary>
    public static string ContextLine(IReadOnlyList<InputFile> files) =>
        $"\n今天日期：{DateTime.Now.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}；本次共 {files.Count} 個檔案" +
        (files.Count > 1 ? "，每個檔案前標有【檔案 N：檔名】。" : "。");

    public async Task<ExecutionOutcome> ExecuteAsync(ExecutionPlan plan, IReadOnlyList<InputFile> files, CancellationToken ct)
    {
        var attempts = new List<AttemptRecord>();
        var warnings = new List<string>();
        var contentCache = new Dictionary<string, List<ContentPart>>(StringComparer.Ordinal);
        int inTokens = 0, outTokens = 0;
        decimal? cost = null;
        ExecutionOutcome? lastInvalid = null;
        string? lastError = null;
        string lastCode = "no_model";

        var models = plan.Strategy == ModelStrategy.Single ? plan.Models.Take(1).ToList() : plan.Models.ToList();
        foreach (var model in models)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            var gate = limiter.Get(model);
            await gate.WaitAsync(ct).ConfigureAwait(false);
            int mIn = 0, mOut = 0, repairs = 0;
            try
            {
                var content = BuildContent(plan, files, model, warnings, contentCache);
                var client = clients.Create(model.Connection!, model);
                // 啟用信心分數時，送給模型的結構包一層 { result, confidence }，使用者的結構放在 result 裡不變
                var system = plan.SystemPrompt + StandardInstruction + ContextLine(files) + (plan.ConfidenceEnabled ? ConfidenceWrapper.Instruction : "");
                var requestSchema = plan.ConfidenceEnabled ? ConfidenceWrapper.Wrap(plan.OutputSchema) : plan.OutputSchema;
                var request = new VisionRequest(system, content, requestSchema, plan.StrictSchema);

                var response = await CallAsync(client, request, model, ct).ConfigureAwait(false);
                mIn += response.InputTokens;
                mOut += response.OutputTokens;
                var ev = Evaluate(plan, response);

                while (ev.Errors.Count > 0 && repairs < plan.RepairAttempts)
                {
                    repairs++;
                    var repairContent = new List<ContentPart>(content) { new TextPart(RepairMessage(response, ev.Errors)) };
                    response = await CallAsync(client, request with { UserContent = repairContent }, model, ct).ConfigureAwait(false);
                    mIn += response.InputTokens;
                    mOut += response.OutputTokens;
                    ev = Evaluate(plan, response);
                }

                inTokens += mIn;
                outTokens += mOut;
                cost = Add(cost, model.EstimateCost(mIn, mOut));
                var valid = ev.Errors.Count == 0;
                attempts.Add(new AttemptRecord(model.Id, model.Name, true, valid, repairs, (int)sw.ElapsedMilliseconds, mIn, mOut,
                    valid ? null : $"輸出不符合結構：{string.Join("；", ev.Errors.Take(5))}"));
                var confidence = plan.ConfidenceEnabled
                    ? ConfidenceWrapper.Compute(ev.Overall, ev.Fields, valid, repairs, plan.ReviewThreshold)
                    : null;

                if (valid)
                    return new ExecutionOutcome(true, ev.Result, true, [], model, attempts, warnings, inTokens, outTokens, cost, null, null, confidence);

                lastInvalid = new ExecutionOutcome(false, ev.Result, false, ev.Errors, model, attempts, warnings, inTokens, outTokens, cost,
                    "invalid_output", $"模型「{model.Name}」的輸出不符合輸出結構（已要求修正 {repairs} 次）。", confidence);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex) when (ex is ProviderException or InvalidDataException or InvalidOperationException or HttpRequestException)
            {
                inTokens += mIn;
                outTokens += mOut;
                cost = Add(cost, model.EstimateCost(mIn, mOut));
                lastError = ex.Message;
                lastCode = ex is ProviderException ? "provider_error" : "input_error";
                logger.LogWarning("模型 {Model} 辨識失敗：{Error}", model.Name, ex.Message);
                attempts.Add(new AttemptRecord(model.Id, model.Name, false, null, repairs, (int)sw.ElapsedMilliseconds, mIn, mOut, ex.Message));
                if (ex is InvalidDataException) break; // 檔案本身有問題，換模型也沒用
            }
            finally
            {
                gate.Release();
            }
        }

        if (lastInvalid is not null)
            return lastInvalid with { Attempts = attempts, InputTokens = inTokens, OutputTokens = outTokens, EstimatedCost = cost };

        return new ExecutionOutcome(false, null, null, [], null, attempts, warnings, inTokens, outTokens, cost, lastCode,
            lastError ?? "沒有可用的模型。");
    }

    private static async Task<VisionResponse> CallAsync(IVisionModelClient client, VisionRequest request, AiModel model, CancellationToken ct)
    {
        var timeout = TimeSpan.FromSeconds(Math.Max(10, model.Connection?.TimeoutSeconds ?? 180));
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            return await client.CompleteAsync(request, cts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new ProviderException($"模型「{model.Name}」在 {timeout.TotalSeconds:0} 秒內沒有回應。", null, true);
        }
    }

    private sealed record Evaluation(JsonNode? Result, IReadOnlyList<string> Errors, double? Overall, IReadOnlyList<FieldConfidence> Fields);

    /// <summary>拆開（啟用信心分數時）並以使用者定義的結構驗證 result。</summary>
    private static Evaluation Evaluate(ExecutionPlan plan, VisionResponse response)
    {
        if (response.Output is null)
        {
            var reason = response.StopReason is "max_tokens" or "length"
                ? "輸出被截斷（超過最大輸出 token 數），請調高模型的最大輸出 token。"
                : "模型沒有回傳 JSON。";
            return new Evaluation(null, [reason], null, []);
        }

        var (result, overall, fields) = plan.ConfidenceEnabled
            ? ConfidenceWrapper.Unwrap(response.Output)
            : (response.Output, (double?)null, new List<FieldConfidence>());
        if (result is null) return new Evaluation(null, ["模型沒有回傳 result。"], overall, fields);

        var errors = SchemaValidator.Validate(plan.OutputSchema, result).Select(e => e.ToString()).ToList();
        return new Evaluation(result, errors, overall, fields);
    }

    private static string RepairMessage(VisionResponse previous, IReadOnlyList<string> errors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("你上一次的輸出不符合要求的 JSON 結構。");
        if (previous.Output is not null)
        {
            var json = previous.Output.ToJsonString(AppJson.Options);
            sb.AppendLine("上一次的輸出：").AppendLine(json.Length > 8000 ? json[..8000] + "…" : json);
        }
        else if (!string.IsNullOrWhiteSpace(previous.RawText))
        {
            sb.AppendLine("上一次的輸出：").AppendLine(previous.RawText.Length > 4000 ? previous.RawText[..4000] + "…" : previous.RawText);
        }
        sb.AppendLine("問題：");
        foreach (var e in errors.Take(20)) sb.Append("- ").AppendLine(e);
        sb.Append("請重新檢視文件內容，修正後輸出完整的結果。");
        return sb.ToString();
    }

    private List<ContentPart> BuildContent(
        ExecutionPlan plan, IReadOnlyList<InputFile> files, AiModel model, List<string> warnings, Dictionary<string, List<ContentPart>> cache)
    {
        var key = $"{model.PdfMode}|{model.PdfDpi}|{model.MaxPdfPages}|{model.MaxImageEdge}";
        if (cache.TryGetValue(key, out var cached)) return cached;

        var parts = new List<ContentPart>();
        var labelFiles = files.Count > 1 || files.Any(f => f.Kind == FileKind.Pdf);
        for (var i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (labelFiles) parts.Add(new TextPart($"【檔案 {i + 1}：{f.Name}】"));

            if (f.Kind == FileKind.Image)
            {
                var (data, mediaType) = converter.Downscale(f.Data, f.MediaType, model.MaxImageEdge);
                parts.Add(new ImagePart(mediaType, data));
                continue;
            }

            int total;
            try { total = converter.GetPdfPageCount(f.Data); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                throw new InvalidDataException($"無法讀取 PDF「{f.Name}」：{ex.Message}", ex);
            }

            if (model.PdfMode == PdfMode.Native)
            {
                parts.Add(new PdfPart(f.Name, f.Data));
                continue;
            }

            var limit = Math.Max(1, model.MaxPdfPages);
            if (total > limit)
            {
                var w = $"「{f.Name}」共 {total} 頁，模型「{model.Name}」只處理前 {limit} 頁。";
                if (!warnings.Contains(w)) warnings.Add(w);
            }
            var pages = converter.RenderPdfPages(f.Data, model.PdfDpi, limit);
            for (var p = 0; p < pages.Count; p++)
            {
                if (pages.Count > 1) parts.Add(new TextPart($"第 {p + 1} 頁"));
                parts.Add(new ImagePart(FileInspector.Detect(pages[p]) ?? FileInspector.Png, pages[p]));
            }
        }

        parts.Add(new TextPart(string.IsNullOrWhiteSpace(plan.UserPrompt) ? "請依照系統提示詞的規則辨識以上檔案，並輸出成指定的格式。" : plan.UserPrompt));
        cache[key] = parts;
        return parts;
    }

    private static decimal? Add(decimal? a, decimal? b) => a is null && b is null ? null : (a ?? 0) + (b ?? 0);
}
