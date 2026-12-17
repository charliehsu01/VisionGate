using VisionGate.Domain.Connections;

namespace VisionGate.Domain.Models;

/// <summary>PDF 交給模型的方式。</summary>
public enum PdfMode
{
    /// <summary>直接把 PDF 交給模型（Claude 原生支援；OpenAI 系列需模型支援 file 輸入）。</summary>
    Native,

    /// <summary>在伺服器端把每一頁轉成圖片再送出（所有視覺模型都適用）。</summary>
    Images,
}

/// <summary>連線上的一個模型（Azure 的部署名稱或 Anthropic 的模型 ID）與預設參數。</summary>
public sealed class AiModel
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>顯示名稱，也是呼叫端指定模型時使用的名稱（唯一）。</summary>
    public string Name { get; set; } = "";

    public Guid ConnectionId { get; set; }

    public ModelConnection? Connection { get; set; }

    /// <summary>Azure 的部署名稱或 Anthropic 的模型 ID。</summary>
    public string ModelName { get; set; } = "";

    /// <summary>留空表示不送出（推理模型不支援 temperature）。</summary>
    public double? Temperature { get; set; }

    public int MaxOutputTokens { get; set; } = 4096;

    /// <summary>OpenAI 推理模型：minimal / low / medium / high；留空不送出。</summary>
    public string? ReasoningEffort { get; set; }

    /// <summary>OpenAI 圖片解析度：auto / low / high。</summary>
    public string ImageDetail { get; set; } = "auto";

    public PdfMode PdfMode { get; set; } = PdfMode.Images;

    /// <summary>PDF 轉圖片的解析度。</summary>
    public int PdfDpi { get; set; } = 150;

    /// <summary>單一 PDF 最多處理幾頁（超過的頁數忽略並在結果中提示）。</summary>
    public int MaxPdfPages { get; set; } = 20;

    /// <summary>圖片長邊超過此像素會先縮小；0 表示不縮。</summary>
    public int MaxImageEdge { get; set; } = 2048;

    /// <summary>此模型同時最多幾個請求（對應服務端的速率限制）；0 表示不限制。</summary>
    public int MaxConcurrency { get; set; } = 4;

    /// <summary>每百萬輸入 token 的成本（用於估算，幣別自訂）。</summary>
    public decimal? InputCostPerMillion { get; set; }

    public decimal? OutputCostPerMillion { get; set; }

    public bool IsEnabled { get; set; } = true;

    public string? Notes { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;

    public decimal? EstimateCost(int inputTokens, int outputTokens)
    {
        if (InputCostPerMillion is null && OutputCostPerMillion is null) return null;
        return ((InputCostPerMillion ?? 0) * inputTokens + (OutputCostPerMillion ?? 0) * outputTokens) / 1_000_000m;
    }
}
