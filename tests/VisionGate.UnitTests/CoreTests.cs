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
    [Fact]
    public void Multi_accepts_array_or_comma_string_and_validates_options()
    {
        var defs = new List<ParameterDefinition>
        {
            new("categories", "類別", "multi", Default: "發票,收據", Options: ["發票", "收據", "合約"]),
        };
        var fromArray = ParameterRules.Bind(defs, new JsonObject { ["categories"] = new JsonArray("合約", "發票") });
        Assert.Equal("合約、發票", fromArray["categories"]);

        var fromString = ParameterRules.Bind(defs, new JsonObject { ["categories"] = "收據、合約" });
        Assert.Equal("收據、合約", fromString["categories"]);

        var fromDefault = ParameterRules.Bind(defs, new JsonObject());
        Assert.Equal("發票、收據", fromDefault["categories"]);

        Assert.ThrowsAny<Exception>(() => ParameterRules.Bind(defs, new JsonObject { ["categories"] = new JsonArray("發票", "訂單") }));
    }

    [Fact]
    public void Compose_appends_param_lines_to_target_and_skips_empty()
    {
        var defs = new List<ParameterDefinition>
        {
            new("language", "文件語言", PromptTarget: "system", PromptText: "文件語言為 {{value}}，請以此判讀。"),
            new("outputLanguage", "輸出語言", PromptTarget: "system"),
            new("note", "補充", PromptTarget: "user", PromptText: "補充說明：{{value}}（共 {{fileCount}} 個檔案）"),
            new("hidden", PromptTarget: "none"),
        };
        var values = new Dictionary<string, string> { ["language"] = "ja", ["outputLanguage"] = "", ["note"] = "只看第一頁", ["hidden"] = "x" };
        var files = new[] { "a.pdf" };

        var system = PromptRenderer.Compose("你是辨識專家。", PromptTargets.System, defs, values, files);
        var user = PromptRenderer.Compose("請辨識。", PromptTargets.User, defs, values, files);

        Assert.Equal("你是辨識專家。\n\n文件語言為 ja，請以此判讀。", system);
        Assert.Equal("請辨識。\n\n補充說明：只看第一頁（共 1 個檔案）", user);
        Assert.DoesNotContain("x", system + user);
    }

    [Fact]
    public void Compose_uses_label_when_prompt_text_blank()
    {
        var defs = new List<ParameterDefinition> { new("currency", "預設幣別", PromptTarget: "user") };
        var result = PromptRenderer.Compose("", PromptTargets.User, defs, new Dictionary<string, string> { ["currency"] = "TWD" }, []);
        Assert.Equal("預設幣別：TWD", result);
    }

    [Fact]
    public void Reserved_parameter_names_are_rejected()
    {
        var bag = new ValidationBag();
        ParameterRules.ValidateDefinitions([new ParameterDefinition("value")], bag);
        Assert.True(bag.HasErrors);
    }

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
    [InlineData("https://x.services.ai.azure.com/api/projects/my-project", "https://x.services.ai.azure.com")]
    [InlineData("https://x.services.ai.azure.com/openai/v1/chat/completions", "https://x.services.ai.azure.com")]
    [InlineData("https://x.cognitiveservices.azure.com/openai/deployments/gpt-4o/chat/completions?api-version=2024-10-21", "https://x.cognitiveservices.azure.com")]
    [InlineData("https://x.services.ai.azure.com/models", "https://x.services.ai.azure.com")]
    public void Normalizes_endpoints(string input, string expected) =>
        Assert.Equal(expected, ConnectionService.NormalizeEndpoint(input, ConnectionKind.Foundry));

    [Theory]
    [InlineData("https://api.openai.com/v1", "https://api.openai.com/v1")]
    [InlineData("https://api.openai.com/v1/", "https://api.openai.com/v1")]
    [InlineData("https://api.openai.com/v1/chat/completions", "https://api.openai.com/v1")]
    [InlineData("http://localhost:11434/v1/models", "http://localhost:11434/v1")]
    [InlineData("https://generativelanguage.googleapis.com/v1beta/openai/", "https://generativelanguage.googleapis.com/v1beta/openai")]
    public void Normalize_openai_compatible_keeps_base_path(string input, string expected) =>
        Assert.Equal(expected, ConnectionService.NormalizeEndpoint(input, ConnectionKind.OpenAiCompatible));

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
    private static JsonObject ManyNullables(int count, int optionalExtra = 0)
    {
        var props = new JsonObject();
        var req = new JsonArray();
        for (var i = 0; i < count; i++)
        {
            props[$"f{i}"] = new JsonObject { ["type"] = new JsonArray("string", "null") };
            req.Add($"f{i}");
        }
        for (var i = 0; i < optionalExtra; i++) props[$"o{i}"] = new JsonObject { ["type"] = "string" };
        return new JsonObject { ["type"] = "object", ["properties"] = props, ["required"] = req };
    }

    [Fact]
    public void Fit_keeps_schema_within_limits_untouched()
    {
        var fit = AnthropicSchema.Fit(AnthropicSchema.Prepare(ManyNullables(10)));
        Assert.NotNull(fit.Schema);
        Assert.Equal(0, fit.Relaxed);
    }

    [Fact]
    public void Fit_relaxes_extra_nullable_fields_and_fill_restores_nulls()
    {
        var original = ManyNullables(31);
        var fit = AnthropicSchema.Fit(AnthropicSchema.Prepare(original));
        Assert.NotNull(fit.Schema);
        Assert.Equal(15, fit.Relaxed);
        Assert.Equal(16, fit.Unions);
        Assert.Equal("string", fit.Schema!["properties"]!["f0"]!["type"]!.ToString());
        Assert.Equal(16, ((JsonArray)fit.Schema["required"]!).Count);

        var output = new JsonObject { ["f20"] = "x" };
        AnthropicSchema.FillMissingNulls(output, original);
        Assert.True(output.ContainsKey("f0"));
        Assert.Null(output["f0"]);
        Assert.Equal("x", output["f20"]!.ToString());
    }

    [Fact]
    public void Fit_falls_back_to_prompt_mode_when_optional_budget_exhausted()
    {
        var fit = AnthropicSchema.Fit(AnthropicSchema.Prepare(ManyNullables(31, optionalExtra: 20)));
        Assert.Null(fit.Schema);
    }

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
