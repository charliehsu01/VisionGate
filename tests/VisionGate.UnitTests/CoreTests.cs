using System.Text.Json.Nodes;
using VisionGate.Application.Admin;
using VisionGate.Application.Common;
using VisionGate.Application.Inputs;
using VisionGate.Application.Processing;
using VisionGate.Application.Recognizers;
using VisionGate.Application.Settings;
using VisionGate.Domain.Clients;
using VisionGate.Domain.Connections;
using VisionGate.Infrastructure.Persistence;
using VisionGate.Infrastructure.Providers;

namespace VisionGate.UnitTests;

public class SchemaValidatorTests
{
    private static JsonObject Schema(string json) => (JsonObject)JsonNode.Parse(json)!;

    [Fact]
    public void Root_must_be_object()
    {
        Assert.NotNull(SchemaValidator.CheckSchema("""{"type":"array"}""", out _));
        Assert.NotNull(SchemaValidator.CheckSchema("not json", out _));
        Assert.Null(SchemaValidator.CheckSchema("""{"type":"object"}""", out var s));
        Assert.NotNull(s);
    }

    [Fact]
    public void Reports_missing_required_and_wrong_types()
    {
        var schema = Schema("""
            {"type":"object","properties":{"name":{"type":"string"},"total":{"type":["number","null"]}},"required":["name","total"]}
            """);
        Assert.Empty(SchemaValidator.Validate(schema, JsonNode.Parse("""{"name":"a","total":null}""")));
        var errors = SchemaValidator.Validate(schema, JsonNode.Parse("""{"total":"x"}"""));
        Assert.Contains(errors, e => e.Path == "name");
        Assert.Contains(errors, e => e.Path == "total");
    }

    [Fact]
    public void Validates_arrays_enum_and_additional_properties()
    {
        var schema = Schema("""
            {"type":"object","additionalProperties":false,
             "properties":{"items":{"type":"array","minItems":1,"items":{"type":"object","properties":{"kind":{"enum":["a","b"]}}}}}}
            """);
        Assert.Empty(SchemaValidator.Validate(schema, JsonNode.Parse("""{"items":[{"kind":"a"}]}""")));
        var errors = SchemaValidator.Validate(schema, JsonNode.Parse("""{"items":[{"kind":"c"}],"extra":1}"""));
        Assert.Contains(errors, e => e.Path == "items[0].kind");
        Assert.Contains(errors, e => e.Path == "extra");
        Assert.NotEmpty(SchemaValidator.Validate(schema, JsonNode.Parse("""{"items":[]}""")));
    }

    [Fact]
    public void Resolves_local_refs()
    {
        var schema = Schema("""
            {"type":"object","$defs":{"money":{"type":"number","minimum":0}},"properties":{"total":{"$ref":"#/$defs/money"}}}
            """);
        Assert.Empty(SchemaValidator.Validate(schema, JsonNode.Parse("""{"total":5}""")));
        Assert.NotEmpty(SchemaValidator.Validate(schema, JsonNode.Parse("""{"total":-1}""")));
    }
}

public class ParameterTests
{
    private static readonly IReadOnlyList<ParameterDefinition> Defs =
    [
        new("language", Type: "enum", Options: ["zh-TW", "en"], Default: "zh-TW"),
        new("pages", Type: "number", Required: true),
        new("strict", Type: "boolean"),
    ];

    [Fact]
    public void Binds_defaults_and_validates_types()
    {
        var values = ParameterRules.Bind(Defs, (JsonObject)JsonNode.Parse("""{"pages":3,"strict":true}""")!);
        Assert.Equal("zh-TW", values["language"]);
        Assert.Equal("3", values["pages"]);
        Assert.Equal("true", values["strict"]);
    }

    [Fact]
    public void Rejects_missing_required_unknown_and_invalid_enum()
    {
        var ex = Assert.Throws<AppValidationException>(() =>
            ParameterRules.Bind(Defs, (JsonObject)JsonNode.Parse("""{"language":"ja","oops":1}""")!));
        Assert.Contains("params.pages", ex.Errors.Keys);
        Assert.Contains("params.oops", ex.Errors.Keys);
        Assert.Contains("params.language", ex.Errors.Keys);
    }

    [Fact]
    public void Renders_template_with_builtins()
    {
        var text = PromptRenderer.Render("語言 {{ language }}，共 {{fileCount}} 個檔案：{{fileNames}}，{{unknown}}。",
            new Dictionary<string, string> { ["language"] = "en" }, ["a.pdf", "b.png"]);
        Assert.Equal("語言 en，共 2 個檔案：a.pdf、b.png，。", text);
    }
}

public class FileInspectorTests
{
    [Theory]
    [InlineData(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D, 0x31 }, "application/pdf")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "image/png")]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "image/jpeg")]
    [InlineData(new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x45, 0x42, 0x50 }, "image/webp")]
    public void Detects_by_magic_bytes(byte[] data, string expected) => Assert.Equal(expected, FileInspector.Detect(data));

    [Fact]
    public void Rejects_unknown() => Assert.Null(FileInspector.Detect("hello"u8));
}

public class QueueTests
{
    private static readonly QueueSettings Settings = new() { MaxQueueLength = 2, AdmissionWaitSeconds = 1 };

    [Fact]
    public async Task Rejects_when_queue_full_in_reject_mode()
    {
        var queue = new JobQueue();
        var client = new ClientApp { MaxPendingJobs = 0, OverflowMode = OverflowMode.Reject };
        await queue.AdmitAsync(client, 10, Settings, CancellationToken.None);
        await queue.AdmitAsync(client, 10, Settings, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<AdmissionRejectedException>(() => queue.AdmitAsync(client, 10, Settings, CancellationToken.None));
        Assert.Equal("queue_full", ex.Code);
    }

    [Fact]
    public async Task Wait_mode_gets_slot_when_released()
    {
        var queue = new JobQueue();
        var client = new ClientApp { MaxPendingJobs = 1, OverflowMode = OverflowMode.Wait };
        var first = await queue.AdmitAsync(client, 10, Settings with { AdmissionWaitSeconds = 5 }, CancellationToken.None);
        var waiting = queue.AdmitAsync(client, 10, Settings with { AdmissionWaitSeconds = 5 }, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(waiting.IsCompleted);
        queue.Release(first);
        var second = await waiting.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.NotNull(second);
    }

    [Fact]
    public async Task Client_limit_applies_per_client()
    {
        var queue = new JobQueue();
        var a = new ClientApp { MaxPendingJobs = 1 };
        var b = new ClientApp { MaxPendingJobs = 1 };
        await queue.AdmitAsync(a, 1, Settings, CancellationToken.None);
        await queue.AdmitAsync(b, 1, Settings, CancellationToken.None);
        var ex = await Assert.ThrowsAsync<AdmissionRejectedException>(() => queue.AdmitAsync(a, 1, Settings, CancellationToken.None));
        Assert.Equal("client_busy", ex.Code);
    }

    [Fact]
    public async Task Concurrency_gate_limits_and_adjusts()
    {
        var gate = new ConcurrencyGate { Limit = 1 };
        await gate.WaitAsync(CancellationToken.None);
        var second = gate.WaitAsync(CancellationToken.None);
        Assert.False(second.IsCompleted);
        gate.Limit = 2;
        await second.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.Equal(2, gate.Running);
    }

    [Fact]
    public void Rate_limiter_rejects_over_limit()
    {
        var limiter = new ClientRateLimiter();
        var id = Guid.NewGuid();
        limiter.Check(id, 2);
        limiter.Check(id, 2);
        Assert.Throws<AdmissionRejectedException>(() => limiter.Check(id, 2));
    }
}

public class MiscTests
{
    [Theory]
    [InlineData("invoice", "invoice", null)]
    [InlineData("Invoice@3", "invoice", 3)]
    [InlineData("a@b", "a@b", null)]
    public void Parses_code_and_version(string input, string code, int? version)
    {
        var (c, v) = PlanBuilder.ParseCode(input);
        Assert.Equal(code, c);
        Assert.Equal(version, v);
    }

    [Theory]
    [InlineData("https://x.services.ai.azure.com/anthropic/v1/messages", "https://x.services.ai.azure.com")]
    [InlineData("https://x.openai.azure.com/openai/v1/", "https://x.openai.azure.com")]
    [InlineData("https://api.anthropic.com/v1", "https://api.anthropic.com")]
    public void Normalizes_endpoints(string input, string expected) =>
        Assert.Equal(expected, ConnectionService.NormalizeEndpoint(input, ConnectionKind.Foundry));

    [Fact]
    public void Password_hash_roundtrip()
    {
        var hash = PasswordHasher.Hash("correct horse");
        Assert.True(PasswordHasher.Verify("correct horse", hash));
        Assert.False(PasswordHasher.Verify("wrong", hash));
    }

    [Fact]
    public void Parses_json_from_fenced_text()
    {
        Assert.Equal(1, ProviderHttp.ParseJsonText("```json\n{\"a\":1}\n```")?["a"]?.GetValue<int>());
        Assert.Equal(2, ProviderHttp.ParseJsonText("結果如下：{\"a\":2} 以上")?["a"]?.GetValue<int>());
        Assert.Null(ProviderHttp.ParseJsonText("沒有 JSON"));
    }

    [Fact]
    public void Sqlite_relative_path_goes_to_data_directory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vg-test");
        var config = DatabaseConfigLoader.Normalize(new DatabaseConfig(DatabaseProvider.Sqlite, "Data Source=x.db", "test"), dir);
        Assert.Contains(Path.Combine(dir, "x.db"), config.ConnectionString, StringComparison.Ordinal);
    }
}

public class ConfidenceTests
{
    private static readonly JsonObject Schema = (JsonObject)JsonNode.Parse("""
        {"type":"object","$defs":{"m":{"type":"number"}},"properties":{"total":{"$ref":"#/$defs/m"}},"required":["total"]}
        """)!;

    [Fact]
    public void Wrap_keeps_user_schema_under_result_and_lifts_defs()
    {
        var wrapped = ConfidenceWrapper.Wrap(Schema);
        Assert.Equal("object", wrapped["properties"]?["result"]?["type"]?.GetValue<string>());
        Assert.NotNull(wrapped["$defs"]?["m"]);
        Assert.Null(wrapped["properties"]?["result"]?["$defs"]);
        Assert.NotNull(Schema["$defs"]); // 原本的結構不被修改
    }

    [Fact]
    public void Unwrap_reads_scores_and_normalizes_percentages()
    {
        var output = JsonNode.Parse("""
            {"result":{"total":12},"confidence":{"overall":92,"fields":[{"path":"total","score":0.4,"reason":"模糊"}]}}
            """);
        var (result, overall, fields) = ConfidenceWrapper.Unwrap(output);
        Assert.Equal(12, result?["total"]?.GetValue<int>());
        Assert.Equal(0.92, overall!.Value, 3);
        Assert.Single(fields);
        Assert.Equal("模糊", fields[0].Reason);
    }

    [Fact]
    public void Unwrap_without_wrapper_treats_whole_output_as_result()
    {
        var (result, overall, fields) = ConfidenceWrapper.Unwrap(JsonNode.Parse("""{"total":1}"""));
        Assert.Equal(1, result?["total"]?.GetValue<int>());
        Assert.Null(overall);
        Assert.Empty(fields);
    }

    [Fact]
    public void Compute_flags_review_for_low_fields_repairs_and_invalid()
    {
        Assert.False(ConfidenceWrapper.Compute(0.95, [], true, 0, 0.8).NeedsReview);
        Assert.True(ConfidenceWrapper.Compute(0.95, [new FieldConfidence("total", 0.5, null)], true, 0, 0.8).NeedsReview);
        var repaired = ConfidenceWrapper.Compute(0.9, [], true, 1, 0.8);
        Assert.Equal(0.765, repaired.Overall, 3);
        Assert.True(repaired.NeedsReview);
        var invalid = ConfidenceWrapper.Compute(0.99, [], false, 0, 0.8);
        Assert.Equal(0, invalid.Overall);
        Assert.True(invalid.NeedsReview);
    }
}

public class AnthropicSchemaTests
{
    [Fact]
    public void Prepare_adds_additional_properties_false_and_moves_constraints()
    {
        var schema = (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "total":{"type":"number","minimum":0,"description":"總金額"},
              "items":{"type":"array","minItems":2,"items":{"type":"object","properties":{"name":{"type":"string","maxLength":50}}}}
            }}
            """)!;
        var prepared = AnthropicSchema.Prepare(schema);

        Assert.False(prepared["additionalProperties"]!.GetValue<bool>());
        Assert.False(prepared["properties"]!["items"]!["items"]!["additionalProperties"]!.GetValue<bool>());
        Assert.Null(prepared["properties"]!["total"]!["minimum"]);
        Assert.Contains("minimum", prepared["properties"]!["total"]!["description"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.Equal(1, prepared["properties"]!["items"]!["minItems"]!.GetValue<int>());
        Assert.Null(prepared["properties"]!["items"]!["items"]!["properties"]!["name"]!["maxLength"]);
        Assert.NotNull(schema["properties"]!["total"]!["minimum"]); // 原物件不被修改
    }
}
