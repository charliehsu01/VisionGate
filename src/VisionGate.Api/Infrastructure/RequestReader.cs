using System.Text.Json;
using System.Text.Json.Nodes;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;

namespace VisionGate.Api.Infrastructure;

/// <summary>呼叫端送來的內容：檔案（記憶體）、參數、模型與其他欄位。</summary>
public sealed record RecognitionInput(
    IReadOnlyList<InputFile> Files,
    JsonObject Parameters,
    string? Model,
    IReadOnlyDictionary<string, string> Fields);

/// <summary>
/// 支援兩種格式：
/// 1. multipart/form-data：檔案欄位（任意名稱，可多個）、params（JSON 字串）、model；其他文字欄位也視為參數。
/// 2. application/json：{ "files": [{ "name": "a.jpg", "data": "base64 或 data URL" }], "params": {…}, "model": "…" }
/// 檔案類型一律依檔頭判斷（PNG / JPEG / GIF / WebP / PDF）。
/// </summary>
public static class RequestReader
{
    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "params", "model", "recognizerId", "version", "modelIds", "wait",
    };

    public static async Task<RecognitionInput> ReadAsync(HttpRequest request, CancellationToken ct)
    {
        if (request.HasFormContentType) return await ReadFormAsync(request, ct);
        if (request.HasJsonContentType()) return await ReadJsonAsync(request, ct);
        throw new AppValidationException("body", "請以 multipart/form-data 或 application/json 送出。") { Code = "unsupported_content_type" };
    }

    private static async Task<RecognitionInput> ReadFormAsync(HttpRequest request, CancellationToken ct)
    {
        var form = await request.ReadFormAsync(ct);
        var files = new List<InputFile>();
        for (var i = 0; i < form.Files.Count; i++)
        {
            var f = form.Files[i];
            using var ms = new MemoryStream((int)Math.Min(f.Length, int.MaxValue));
            await f.CopyToAsync(ms, ct);
            files.Add(Create(f.FileName, ms.ToArray(), i));
        }

        var parameters = ParseParams(form["params"].ToString());
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in form)
        {
            fields[key] = value.ToString();
            if (!Reserved.Contains(key) && !parameters.ContainsKey(key)) parameters[key] = value.ToString();
        }

        var model = form["model"].ToString();
        return new RecognitionInput(files, parameters, string.IsNullOrWhiteSpace(model) ? null : model, fields);
    }

    private static async Task<RecognitionInput> ReadJsonAsync(HttpRequest request, CancellationToken ct)
    {
        JsonNode? body;
        try { body = await JsonNode.ParseAsync(request.Body, cancellationToken: ct); }
        catch (JsonException ex) { throw new AppValidationException("body", $"JSON 格式錯誤：{ex.Message}") { Code = "invalid_json" }; }
        if (body is not JsonObject obj) throw new AppValidationException("body", "內容必須是 JSON 物件。") { Code = "invalid_json" };

        var files = new List<InputFile>();
        if (obj["files"] is JsonArray array)
        {
            for (var i = 0; i < array.Count; i++)
            {
                if (array[i] is not JsonObject f) continue;
                var data = f["data"]?.ToString() ?? f["base64"]?.ToString() ?? "";
                var comma = data.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? data.IndexOf(',', StringComparison.Ordinal) : -1;
                if (comma >= 0) data = data[(comma + 1)..];
                byte[] bytes;
                try { bytes = Convert.FromBase64String(data); }
                catch (FormatException) { throw new AppValidationException($"files[{i}].data", $"第 {i + 1} 個檔案的 data 不是有效的 Base64。") { Code = "invalid_file" }; }
                files.Add(Create(f["name"]?.ToString(), bytes, i));
            }
        }

        var parameters = obj["params"] as JsonObject is { } p ? (JsonObject)p.DeepClone() : new JsonObject();
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in obj)
            if (key is not ("files" or "params") && value is JsonValue) fields[key] = value.ToString();

        var model = obj["model"]?.ToString();
        return new RecognitionInput(files, parameters, string.IsNullOrWhiteSpace(model) ? null : model, fields);
    }

    private static InputFile Create(string? name, byte[] data, int index)
    {
        var safeName = FileInspector.SafeName(name, index);
        var mediaType = FileInspector.Detect(data)
            ?? throw new AppValidationException("files", $"不支援的檔案類型：「{safeName}」。支援 PNG、JPEG、GIF、WebP、PDF。") { Code = "unsupported_file_type" };
        return new InputFile(safeName, mediaType, data);
    }

    private static JsonObject ParseParams(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new JsonObject();
        try
        {
            return JsonNode.Parse(json) as JsonObject
                ?? throw new AppValidationException("params", "params 必須是 JSON 物件。") { Code = "invalid_params" };
        }
        catch (JsonException ex)
        {
            throw new AppValidationException("params", $"params 不是有效的 JSON：{ex.Message}") { Code = "invalid_params" };
        }
    }
}
