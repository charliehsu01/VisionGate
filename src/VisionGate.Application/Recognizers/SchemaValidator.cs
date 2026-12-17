using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace VisionGate.Application.Recognizers;

/// <summary>
/// JSON Schema 常用子集的驗證器（type、properties、required、additionalProperties、items、enum、const、
/// minimum / maximum、minLength / maxLength、pattern、minItems / maxItems、anyOf / oneOf / allOf、$defs + 本地 $ref）。
/// 不支援的關鍵字會被忽略。模型端的結構化輸出已經會約束格式，這裡是最後一道把關。
/// </summary>
public static class SchemaValidator
{
    public sealed record SchemaError(string Path, string Message)
    {
        public override string ToString() => $"{(Path.Length == 0 ? "$" : Path)}：{Message}";
    }

    /// <summary>檢查 schema 本身是否可用（儲存草稿時）。</summary>
    public static string? CheckSchema(string? json, out JsonObject? schema)
    {
        schema = null;
        JsonNode? node;
        try { node = JsonNode.Parse(json ?? ""); }
        catch (JsonException ex) { return $"不是有效的 JSON：{ex.Message}"; }

        if (node is not JsonObject obj) return "輸出結構必須是 JSON 物件。";
        var type = obj["type"];
        if (type is not JsonValue tv || tv.GetValueKind() != JsonValueKind.String || tv.GetValue<string>() != "object")
            return "輸出結構的根節點必須是 \"type\": \"object\"（模型的結構化輸出與工具呼叫都要求物件）。";
        schema = obj;
        return null;
    }

    public static IReadOnlyList<SchemaError> Validate(JsonObject schema, JsonNode? instance)
    {
        var errors = new List<SchemaError>();
        Check(schema, schema, instance, "", errors, 0);
        return errors;
    }

    private static void Check(JsonObject root, JsonObject schema, JsonNode? value, string path, List<SchemaError> errors, int depth)
    {
        if (depth > 64) return;

        if (schema["$ref"] is JsonValue refValue && refValue.TryGetValue<string>(out var reference))
        {
            if (Resolve(root, reference) is JsonObject target) Check(root, target, value, path, errors, depth + 1);
            else errors.Add(new(path, $"無法解析 $ref「{reference}」。"));
            return;
        }

        if (schema["type"] is { } typeNode)
        {
            var allowed = typeNode is JsonArray arr
                ? arr.Select(t => t?.GetValue<string>() ?? "").ToList()
                : [typeNode.GetValue<string>()];
            if (!allowed.Any(t => IsType(value, t)))
            {
                errors.Add(new(path, $"型別應為 {string.Join(" / ", allowed)}，實際為 {TypeOf(value)}。"));
                return;
            }
        }

        if (schema["enum"] is JsonArray enumValues && !enumValues.Any(e => JsonNode.DeepEquals(e, value)))
            errors.Add(new(path, $"值必須是 {string.Join(" / ", enumValues.Select(e => e?.ToJsonString() ?? "null"))} 其中之一。"));

        if (schema.ContainsKey("const") && !JsonNode.DeepEquals(schema["const"], value))
            errors.Add(new(path, $"值必須是 {schema["const"]?.ToJsonString() ?? "null"}。"));

        if (schema["allOf"] is JsonArray allOf)
            foreach (var sub in allOf.OfType<JsonObject>()) Check(root, sub, value, path, errors, depth + 1);

        if (schema["anyOf"] is JsonArray anyOf)
        {
            var subs = anyOf.OfType<JsonObject>().ToList();
            if (subs.Count > 0 && !subs.Any(s => Validate(root, s, value, path, depth)))
                errors.Add(new(path, "不符合 anyOf 中任何一個結構。"));
        }

        if (schema["oneOf"] is JsonArray oneOf)
        {
            var matched = oneOf.OfType<JsonObject>().Count(s => Validate(root, s, value, path, depth));
            if (matched != 1) errors.Add(new(path, $"必須恰好符合 oneOf 中的一個結構（符合 {matched} 個）。"));
        }

        switch (value)
        {
            case JsonObject obj:
                CheckObject(root, schema, obj, path, errors, depth);
                break;
            case JsonArray array:
                CheckArray(root, schema, array, path, errors, depth);
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                CheckString(schema, v.GetValue<string>(), path, errors);
                break;
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                CheckNumber(schema, v.GetValue<double>(), path, errors);
                break;
        }
    }

    private static bool Validate(JsonObject root, JsonObject schema, JsonNode? value, string path, int depth)
    {
        var tmp = new List<SchemaError>();
        Check(root, schema, value, path, tmp, depth + 1);
        return tmp.Count == 0;
    }

    private static void CheckObject(JsonObject root, JsonObject schema, JsonObject obj, string path, List<SchemaError> errors, int depth)
    {
        var props = schema["properties"] as JsonObject;

        if (schema["required"] is JsonArray required)
            foreach (var r in required)
                if (r?.GetValue<string>() is { } name && !obj.ContainsKey(name))
                    errors.Add(new(Join(path, name), "缺少必要欄位。"));

        foreach (var (key, child) in obj)
        {
            if (props?[key] is JsonObject propSchema)
            {
                Check(root, propSchema, child, Join(path, key), errors, depth + 1);
            }
            else if (schema["additionalProperties"] is JsonValue ap && ap.GetValueKind() == JsonValueKind.False)
            {
                errors.Add(new(Join(path, key), "不允許的欄位。"));
            }
            else if (schema["additionalProperties"] is JsonObject apSchema)
            {
                Check(root, apSchema, child, Join(path, key), errors, depth + 1);
            }
        }
    }

    private static void CheckArray(JsonObject root, JsonObject schema, JsonArray array, string path, List<SchemaError> errors, int depth)
    {
        if (schema["minItems"] is JsonValue min && array.Count < min.GetValue<double>())
            errors.Add(new(path, $"至少要有 {min} 個項目。"));
        if (schema["maxItems"] is JsonValue max && array.Count > max.GetValue<double>())
            errors.Add(new(path, $"最多 {max} 個項目。"));
        if (schema["items"] is JsonObject items)
            for (var i = 0; i < array.Count; i++)
                Check(root, items, array[i], $"{path}[{i}]", errors, depth + 1);
    }

    private static void CheckString(JsonObject schema, string s, string path, List<SchemaError> errors)
    {
        var length = new StringInfo(s).LengthInTextElements;
        if (schema["minLength"] is JsonValue min && length < min.GetValue<double>())
            errors.Add(new(path, $"長度至少 {min}。"));
        if (schema["maxLength"] is JsonValue max && length > max.GetValue<double>())
            errors.Add(new(path, $"長度最多 {max}。"));
        if (schema["pattern"] is JsonValue p && p.TryGetValue<string>(out var pattern))
        {
            try
            {
                if (!Regex.IsMatch(s, pattern, RegexOptions.None, TimeSpan.FromMilliseconds(200)))
                    errors.Add(new(path, $"格式不符合 {pattern}。"));
            }
            catch (ArgumentException) { /* schema 的 pattern 本身無效時略過 */ }
            catch (RegexMatchTimeoutException) { errors.Add(new(path, "格式檢查逾時。")); }
        }
    }

    private static void CheckNumber(JsonObject schema, double n, string path, List<SchemaError> errors)
    {
        if (schema["minimum"] is JsonValue min && n < min.GetValue<double>()) errors.Add(new(path, $"不可小於 {min}。"));
        if (schema["maximum"] is JsonValue max && n > max.GetValue<double>()) errors.Add(new(path, $"不可大於 {max}。"));
        if (schema["exclusiveMinimum"] is JsonValue emin && emin.GetValueKind() == JsonValueKind.Number && n <= emin.GetValue<double>())
            errors.Add(new(path, $"必須大於 {emin}。"));
        if (schema["exclusiveMaximum"] is JsonValue emax && emax.GetValueKind() == JsonValueKind.Number && n >= emax.GetValue<double>())
            errors.Add(new(path, $"必須小於 {emax}。"));
    }

    private static bool IsType(JsonNode? v, string type) => type switch
    {
        "null" => v is null || (v is JsonValue nv && nv.GetValueKind() == JsonValueKind.Null),
        "object" => v is JsonObject,
        "array" => v is JsonArray,
        "string" => v is JsonValue s && s.GetValueKind() == JsonValueKind.String,
        "boolean" => v is JsonValue b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
        "number" => v is JsonValue n && n.GetValueKind() == JsonValueKind.Number,
        "integer" => v is JsonValue i && i.GetValueKind() == JsonValueKind.Number && Math.Abs(i.GetValue<double>() % 1) < double.Epsilon,
        _ => true,
    };

    private static string TypeOf(JsonNode? v) => v switch
    {
        null => "null",
        JsonObject => "object",
        JsonArray => "array",
        JsonValue x => x.GetValueKind() switch
        {
            JsonValueKind.String => "string",
            JsonValueKind.Number => "number",
            JsonValueKind.True or JsonValueKind.False => "boolean",
            _ => "null",
        },
        _ => "unknown",
    };

    private static JsonNode? Resolve(JsonObject root, string reference)
    {
        if (!reference.StartsWith("#/", StringComparison.Ordinal)) return reference == "#" ? root : null;
        JsonNode? current = root;
        foreach (var raw in reference[2..].Split('/'))
        {
            var part = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            current = current is JsonObject o ? o[part] : null;
            if (current is null) return null;
        }
        return current;
    }

    private static string Join(string path, string key) => path.Length == 0 ? key : $"{path}.{key}";
}
