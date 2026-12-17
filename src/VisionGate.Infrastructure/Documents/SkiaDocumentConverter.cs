using PDFtoImage;
using SkiaSharp;
using VisionGate.Application.Abstractions;
using VisionGate.Application.Inputs;

namespace VisionGate.Infrastructure.Documents;

/// <summary>
/// PDF 轉圖片（PDFium）與圖片縮放（SkiaSharp）。兩者都內含 Windows / Linux / macOS 的原生程式庫，不需要另外安裝。
/// </summary>
#pragma warning disable CA1416 // PDFtoImage 標示了支援的作業系統（Windows / Linux / macOS），本服務只在這些平台執行
public sealed class SkiaDocumentConverter : IDocumentConverter
{
    /// <summary>Claude 單張圖片上限約 5 MB，保留餘裕。</summary>
    private const int MaxEncodedBytes = 4 * 1024 * 1024;

    // PDFium 不是執行緒安全，同一時間只處理一份 PDF
    private static readonly object PdfLock = new();

    public int GetPdfPageCount(byte[] pdf)
    {
        lock (PdfLock) return Conversion.GetPageCount(pdf);
    }

    public IReadOnlyList<byte[]> RenderPdfPages(byte[] pdf, int dpi, int maxPages)
    {
        var pages = new List<byte[]>();
        lock (PdfLock)
        {
            foreach (var bitmap in Conversion.ToImages(pdf, options: new RenderOptions(Dpi: dpi, WithAnnotations: true)))
            {
                using (bitmap)
                {
                    pages.Add(Encode(bitmap, preferPng: true));
                }
                if (pages.Count >= maxPages) break;
            }
        }
        return pages;
    }

    public (byte[] Data, string MediaType) Downscale(byte[] image, string mediaType, int maxEdge)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(image));
        if (codec is null) throw new InvalidDataException("無法解讀圖片內容。");
        var longest = Math.Max(codec.Info.Width, codec.Info.Height);
        var tooLarge = maxEdge > 0 && longest > maxEdge;
        if (!tooLarge && image.Length <= MaxEncodedBytes) return (image, mediaType);

        using var bitmap = SKBitmap.Decode(image) ?? throw new InvalidDataException("無法解讀圖片內容。");
        SKBitmap target = bitmap;
        SKBitmap? resized = null;
        if (tooLarge)
        {
            var scale = (double)maxEdge / longest;
            var w = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var h = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
            resized = bitmap.Resize(new SKImageInfo(w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
            if (resized is not null) target = resized;
        }

        try
        {
            var preferPng = mediaType == FileInspector.Png;
            var data = Encode(target, preferPng);
            return (data, preferPng && data.Length <= MaxEncodedBytes && IsPng(data) ? FileInspector.Png : FileInspector.Jpeg);
        }
        finally
        {
            resized?.Dispose();
        }
    }

    /// <summary>PNG 太大時改用 JPEG；JPEG 仍太大則逐步降低品質。</summary>
    private static byte[] Encode(SKBitmap bitmap, bool preferPng)
    {
        if (preferPng)
        {
            using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var bytes = png.ToArray();
            if (bytes.Length <= MaxEncodedBytes) return bytes;
        }
        byte[] jpeg = [];
        foreach (var quality in new[] { 90, 80, 70, 55 })
        {
            using var data = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
            jpeg = data.ToArray();
            if (jpeg.Length <= MaxEncodedBytes) break;
        }
        return jpeg;
    }

    private static bool IsPng(byte[] data) => data.Length > 4 && data[0] == 0x89 && data[1] == 0x50;
}
#pragma warning restore CA1416
