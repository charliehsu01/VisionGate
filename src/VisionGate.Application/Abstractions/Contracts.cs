using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using VisionGate.Domain.Clients;
using VisionGate.Domain.Connections;
using VisionGate.Domain.Jobs;
using VisionGate.Domain.Models;
using VisionGate.Domain.Recognizers;
using VisionGate.Domain.Users;

namespace VisionGate.Application.Abstractions;

// =====================================================================
// 資料存取（EF Core；SQLite 或 SQL Server 由 Infrastructure 決定）
// =====================================================================

public interface IAppDbContext
{
    DbSet<ModelConnection> Connections { get; }

    DbSet<AiModel> Models { get; }

    DbSet<Recognizer> Recognizers { get; }

    DbSet<RecognizerVersion> RecognizerVersions { get; }

    DbSet<ClientApp> ClientApps { get; }

    DbSet<RecognitionJob> Jobs { get; }

    DbSet<AppUser> Users { get; }

    DbSet<SystemSetting> Settings { get; }

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

// =====================================================================
// 機密
// =====================================================================

public interface ISecretProtector
{
    string Protect(string plainText);

    /// <summary>解密；失敗（例如金鑰環遺失）回傳 null。</summary>
    string? TryUnprotect(string? cipherText);

    /// <summary>遮罩顯示，例如 ••••••••abcd；無法解密回傳 null。</summary>
    string? Mask(string? cipherText);
}

// =====================================================================
// 視覺模型（每種協定一個實作）
// =====================================================================

public abstract record ContentPart;

public sealed record TextPart(string Text) : ContentPart;

public sealed record ImagePart(string MediaType, byte[] Data) : ContentPart;

public sealed record PdfPart(string FileName, byte[] Data) : ContentPart;

/// <summary>一次結構化輸出請求：系統提示、使用者內容（文字 / 圖片 / PDF）、輸出 JSON Schema。</summary>
public sealed record VisionRequest(
    string SystemPrompt,
    IReadOnlyList<ContentPart> UserContent,
    JsonObject OutputSchema,
    bool StrictSchema);

public sealed record VisionResponse(
    JsonNode? Output,
    string? RawText,
    string? StopReason,
    int InputTokens,
    int OutputTokens);

public interface IVisionModelClient
{
    Task<VisionResponse> CompleteAsync(VisionRequest request, CancellationToken ct);
}

public interface IVisionClientFactory
{
    /// <summary>依連線與模型設定建立 client（connection 與 model 需為已載入的實體）。</summary>
    IVisionModelClient Create(ModelConnection connection, AiModel model);
}

/// <summary>模型服務回應錯誤。<see cref="Retryable"/> 表示換一個模型可能成功（逾時、429、5xx）。</summary>
public sealed class ProviderException(string message, int? statusCode = null, bool retryable = true, Exception? inner = null)
    : Exception(message, inner)
{
    public int? StatusCode { get; } = statusCode;

    public bool Retryable { get; } = retryable;
}

/// <summary>連線測試結果。Models 為服務端回報的可用模型 / 部署（有提供時）。</summary>
public sealed record ConnectionTestResult(bool Ok, string Message, int LatencyMs, int? StatusCode, IReadOnlyList<string> Models);

/// <summary>測試連線（不需要模型）：呼叫服務的「列出模型」API，確認網址可達、認證有效。</summary>
public interface IConnectionTester
{
    Task<ConnectionTestResult> TestAsync(ModelConnection connection, string? apiKey, CancellationToken ct);
}

// =====================================================================
// 文件轉換（PDF 轉圖、圖片縮小）
// =====================================================================

public interface IDocumentConverter
{
    int GetPdfPageCount(byte[] pdf);

    /// <summary>把 PDF 前 <paramref name="maxPages"/> 頁轉成 PNG。</summary>
    IReadOnlyList<byte[]> RenderPdfPages(byte[] pdf, int dpi, int maxPages);

    /// <summary>長邊超過 maxEdge 時等比縮小；不需要縮小時回傳原圖。</summary>
    (byte[] Data, string MediaType) Downscale(byte[] image, string mediaType, int maxEdge);
}

// =====================================================================
// 非同步工作完成通知（Webhook）
// =====================================================================

public interface ICallbackQueue
{
    void Enqueue(Guid jobId);
}
