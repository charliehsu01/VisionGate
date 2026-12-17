namespace VisionGate.Application.Inputs;

public enum FileKind
{
    Image,
    Pdf,
}

/// <summary>呼叫端送來的檔案，只存在記憶體中，處理完即釋放。</summary>
public sealed record InputFile(string Name, string MediaType, byte[] Data)
{
    public FileKind Kind => MediaType == FileInspector.Pdf ? FileKind.Pdf : FileKind.Image;
}

/// <summary>寫進工作紀錄的檔案摘要（不含內容）。</summary>
public sealed record FileSummary(string Name, string MediaType, long Bytes, int? Pages);

/// <summary>依檔頭判斷檔案類型，不信任呼叫端提供的 Content-Type 或副檔名。</summary>
public static class FileInspector
{
    public const string Pdf = "application/pdf";
    public const string Png = "image/png";
    public const string Jpeg = "image/jpeg";
    public const string Gif = "image/gif";
    public const string Webp = "image/webp";

    public static readonly IReadOnlyList<string> Supported = [Png, Jpeg, Gif, Webp, Pdf];

    public static string? Detect(ReadOnlySpan<byte> d)
    {
        if (d.Length >= 5 && d[0] == 0x25 && d[1] == 0x50 && d[2] == 0x44 && d[3] == 0x46 && d[4] == 0x2D) return Pdf; // %PDF-
        if (d.Length >= 8 && d[0] == 0x89 && d[1] == 0x50 && d[2] == 0x4E && d[3] == 0x47) return Png;
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return Jpeg;
        if (d.Length >= 6 && d[0] == 0x47 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x38) return Gif;
        if (d.Length >= 12 && d[0] == 0x52 && d[1] == 0x49 && d[2] == 0x46 && d[3] == 0x46
            && d[8] == 0x57 && d[9] == 0x45 && d[10] == 0x42 && d[11] == 0x50) return Webp; // RIFF....WEBP
        return null;
    }

    /// <summary>清理檔名（只用於顯示與紀錄）。</summary>
    public static string SafeName(string? name, int index)
    {
        var n = Path.GetFileName(name ?? "");
        if (string.IsNullOrWhiteSpace(n)) n = $"file{index + 1}";
        return n.Length > 120 ? n[..120] : n;
    }
}
