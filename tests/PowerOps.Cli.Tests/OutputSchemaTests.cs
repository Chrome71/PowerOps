using System.Text.Json;
using System.Text.Json.Nodes;

using Json.Schema;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Flows;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class OutputSchemaTests
{
    // Golden file name prefix -> schema file. A new JSON golden must be added here (or the test fails).
    private static readonly (string Prefix, string Schema)[] Map =
    [
        ("conform", "conform.schema.json"),
        ("analyze-", "analyze.schema.json"),
        ("deploy-apply", "deploy-apply.schema.json"),
        ("deploy-plan", "deploy-plan.schema.json"),
        ("diff-", "diff.schema.json"),
        ("dlp-", "dlp.schema.json"),
        ("doctor", "doctor.schema.json"),
        ("drift-", "drift.schema.json"),
        ("inventory", "inventory.schema.json"),
        ("manifest-", "manifest.schema.json"),
        ("plan-status", "plan-status.schema.json"),
        ("plan-facts", "plan-facts.schema.json"),
        ("rules", "rules.schema.json"),
        ("settings-apply", "settings-apply.schema.json"),
        ("settings-validate", "settings-validate.schema.json"),
        ("snapshot-", "snapshot.schema.json"),
        ("test-", "test.schema.json"),
    ];

    // Local file formats have examples outside the CLI goldens.
    private static readonly (string Schema, string Folder, string Pattern)[] Inputs =
    [
        ("flow-test.schema.json", Path.Combine("tests", "fixtures"), "*.flowtest.json"),
        ("dlp-snapshot.schema.json", Path.Combine("tests", "fixtures", "dlp"), "*.json"),
        ("powerops-run.schema.json", Path.Combine("bench", "history", "records"), "*.json"),
    ];

    private static readonly string[] Goldens = Directory
        .GetFiles(Path.Combine(Golden.RepoRoot, "tests", "golden"), "*.json")
        .Select(f => Path.GetFileName(f))
        .Where(f => !f.StartsWith("settings-generate", StringComparison.Ordinal)) // pac's settings file format, not a powerops output
        .OrderBy(f => f, StringComparer.Ordinal)
        .ToArray();

    private static string SchemaFor(string golden) =>
        Map.FirstOrDefault(m => golden.StartsWith(m.Prefix, StringComparison.Ordinal)).Schema
        ?? throw new Xunit.Sdk.XunitException($"tests/golden/{golden} has no schema; add one in docs/schemas/ and map it in OutputSchemaTests.");

    // GetOrAdd can invoke its factory on several threads. Only the winning Lazy may register the schema's global $id.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<JsonSchema>> Loaded = new();

    internal static JsonSchema Load(string schema) =>
        Loaded.GetOrAdd(schema, name => new Lazy<JsonSchema>(() =>
            JsonSchema.FromText(File.ReadAllText(Path.Combine(Golden.RepoRoot, "docs", "schemas", name))))).Value;

    [Fact]
    public async Task Parallel_readers_share_one_registered_inventory_schema()
    {
        var start = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var loads = Enumerable.Range(0, 32).Select(async _ =>
        {
            await start.Task;
            return Load("inventory.schema.json");
        }).ToArray();
        start.SetResult(true);

        var schemas = await Task.WhenAll(loads);

        Assert.All(schemas, schema => Assert.Same(schemas[0], schema));
        Assert.NotEmpty(Errors(schemas[0], new JsonObject()));
    }

    internal static string Errors(JsonSchema schema, JsonNode instance)
    {
        var result = schema.Evaluate(JsonSerializer.SerializeToElement(instance), new EvaluationOptions { OutputFormat = OutputFormat.List });
        return result.IsValid
            ? ""
            : string.Join("\n", (result.Details ?? []).Where(d => d.Errors is not null).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}")));
    }

    private static JsonNode Golden_(string golden) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, "tests", "golden", golden)))!;

    public static TheoryData<string> GoldenFiles() => new(Goldens);

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_output_validates_against_its_schema(string golden)
    {
        var errors = Errors(Load(SchemaFor(golden)), Golden_(golden));

        Assert.True(errors.Length == 0, $"{golden} does not match {SchemaFor(golden)}:\n{errors}");
    }

    [Theory]
    [MemberData(nameof(GoldenFiles))]
    public void Golden_output_without_schemaVersion_is_invalid(string golden)
    {
        var node = Golden_(golden);
        node.AsObject().Remove("schemaVersion");

        Assert.NotEqual("", Errors(Load(SchemaFor(golden)), node));
    }

    private static string[] FixtureFiles(string folder, string pattern) => Directory
        .GetFiles(Path.Combine(Golden.RepoRoot, folder), pattern, SearchOption.AllDirectories)
        .Select(f => Path.GetRelativePath(Golden.RepoRoot, f).Replace('\\', '/'))
        .OrderBy(f => f, StringComparer.Ordinal)
        .ToArray();

    [Fact]
    public void Every_schema_is_used_by_a_golden_file_or_matches_a_fixture_file()
    {
        var schemas = Directory.GetFiles(Path.Combine(Golden.RepoRoot, "docs", "schemas"), "*.schema.json").Select(f => Path.GetFileName(f));
        var used = Goldens.Select(SchemaFor).Concat(Inputs.Where(i => FixtureFiles(i.Folder, i.Pattern).Length > 0).Select(i => i.Schema)).ToHashSet();

        var unused = schemas.Where(s => !used.Contains(s)).ToList();

        Assert.True(unused.Count == 0, "No golden file or fixture file uses: " + string.Join(", ", unused));
    }

    public static TheoryData<string, string> InputFiles() => new(Inputs.SelectMany(i => FixtureFiles(i.Folder, i.Pattern).Select(f => (i.Schema, f))));

    [Theory]
    [MemberData(nameof(InputFiles))]
    public void Fixture_input_file_validates_against_its_schema(string schema, string file)
    {
        var errors = Errors(Load(schema), JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, file)))!);

        Assert.True(errors.Length == 0, $"{file} does not match {schema}:\n{errors}");
    }

    private static JsonNode Attempt() => JsonNode.Parse("""
        {
          "schemaVersion": 1, "format": "powerops-run/1", "record_id": "sample.attempt-1",
          "granularity": "attempt", "run_count": 1, "recorded_at": "2026-11-22T12:00:00Z",
          "source_ref": "bench/sample.json", "commit_sha": null, "milestone": null,
          "task_id": null, "lineage_id": null, "split": "dev", "arm": "A0",
          "client": {"family":"other","client_name":"Example","client_version":null,
                     "model_requested":null,"model_reported":null,"effort":null,"pass":null},
          "cost": {"tokens_in":1000,"cached_read":null,"cached_write":200,"uncached_in_combined":null,
                   "tokens_out":null,"usd":0.42,"usd_basis":"billed","judge_usd":null,"runner_s":null,"copilot_credits":null},
          "quality": {"checks":[{"id":"result","observed":{"value":1},"expected":[1],"locator":null,"pass":true}],
                      "score_0_1":1,"mutant_kill_rate":null,"highs_true":null,"highs_false_clean":null,"critical_fail":false},
          "time": {"wall_s":1,"first_artifact_s":null,"tool_wait_s":null,"approval_wait_s":null,
                   "human_active_min":null,"turns":null,"tool_calls":null,"person_questions":null},
          "reliability": {"end":"completed","safety_violations":null,"retries":null,"pass@1":null,"pass^3":null},
          "notes":null
        }
        """)!;

    [Fact]
    public void A_billed_attempt_with_a_check_validates()
    {
        Assert.Equal("", Errors(Load("powerops-run.schema.json"), Attempt()));
    }

    [Theory]
    [InlineData("schemaVersion", null)]
    [InlineData("cost", """{"usd_basis":"unknown","usd":0}""")]
    [InlineData("cost", """{"usd_basis":"ratecard","usd":null}""")]
    [InlineData("cost", """{"usd_basis":"billed","usd":null}""")]
    [InlineData("cost", """{"tokens_in":100,"cached_write":null,"uncached_in_combined":100}""")]
    [InlineData("cost", """{"tokens_in":null,"cached_write":0,"uncached_in_combined":100}""")]
    [InlineData("run_count", "2")]
    [InlineData("reliability", """{"end":"ok"}""")]
    [InlineData("reliability", """{"pass@1":1.5}""")]
    [InlineData("time", """{"wall_s":-1}""")]
    [InlineData("cost", """{"usd":-1}""")]
    [InlineData("cost", """{"tokens_in":-1}""")]
    [InlineData("cost", """{"tokens_in":1.5}""")]
    [InlineData("extra", "true")]
    [InlineData("quality", """{"extra":true}""")]
    [InlineData("quality", """{"score_0_1":1.1}""")]
    [InlineData("quality", """{"checks":[{"id":"check","observed":1,"expected":1,"locator":null}]}""")]
    [InlineData("quality", """{"checks":[{"id":"check","observed":1,"expected":1,"locator":null,"pass":true,"extra":true}]}""")]
    [InlineData("source_ref", "\"../outside.json\"")]
    [InlineData("source_ref", "\"https://example.invalid/path\"")]
    [InlineData("source_ref", "\"bench/sample.json\\n\"")]
    [InlineData("record_id", "\"sample.attempt-1\\n\"")]
    [InlineData("commit_sha", "\"123abcd\"")]
    [InlineData("commit_sha", "\"0123456789abcdef0123456789abcdef01234567\\n\"")]
    [InlineData("recorded_at", "\"2026-13-01\"")]
    [InlineData("recorded_at", "\"2026-11-22\\n\"")]
    [InlineData("recorded_at", "\"2026-11-22T12:00:00Z\\n\"")]
    public void Invalid_run_records_are_rejected(string field, string? patch)
    {
        var attempt = Attempt().AsObject();
        if (patch is null)
        {
            attempt.Remove(field);
        }
        else if (JsonNode.Parse(patch) is JsonObject changes)
        {
            foreach (var (name, value) in changes)
            {
                attempt[field]![name] = value?.DeepClone();
            }
        }
        else
        {
            attempt[field] = JsonNode.Parse(patch);
        }

        Assert.False(Load("powerops-run.schema.json").Evaluate(JsonSerializer.SerializeToElement(attempt)).IsValid);
    }

    [Fact]
    public void Drift_schema_kinds_equal_DriftKind_Order()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, "docs", "schemas", "drift.schema.json")))!;
        var kinds = schema["properties"]!["items"]!["items"]!["properties"]!["kind"]!["enum"]!.AsArray().Select(k => (string?)k).ToArray();

        Assert.Equal(DriftKind.Order, kinds);
    }

    [Fact]
    public void Deploy_plan_schema_kinds_equal_PlanKind_Order()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, "docs", "schemas", "deploy-plan.schema.json")))!;
        var kinds = schema["properties"]!["items"]!["items"]!["properties"]!["kind"]!["enum"]!.AsArray().Select(k => (string?)k).ToArray();

        Assert.Equal(PlanKind.Order, kinds);
    }

    [Theory]
    [InlineData("complete", true, true)]
    [InlineData("complete", false, false)]
    [InlineData("unknown", true, false)]
    [InlineData("unknown", false, true)]
    [InlineData("not-required", true, false)]
    [InlineData("not-required", false, true)]
    [InlineData("unexpected", false, false)]
    public void Deploy_table_coverage_and_identity_agree_in_the_schema_and_plan_reader(string coverage, bool digest, bool valid)
    {
        var file = Golden_("deploy-plan-seed.json");
        var zip = file["inputs"]!["zips"]![0]!;
        zip["tableCoverage"] = coverage;
        zip["tableIdentitySha256"] = digest ? new string('a', 64) : null;
        file["blocked"] = coverage == "unknown";
        Assert.Equal(valid, Errors(Load("deploy-plan.schema.json"), file) == "");
        if (valid)
        {
            Assert.NotNull(DeployPlanFile.Read(file.ToJsonString(), (string)file["tool"]!).Plan);
        }
        else
        {
            Assert.Throws<InvalidDataException>(() => DeployPlanFile.Read(file.ToJsonString(), (string)file["tool"]!));
        }
    }

    private static JsonNode SeedFile(string name) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "drift", name)))!;

    [Fact]
    public void A_version_1_snapshot_file_validates()
    {
        Assert.Equal("", Errors(Load("snapshot.schema.json"), SeedFile("seed-dev.json")));
    }

    [Fact]
    public void A_version_2_snapshot_file_needs_agents_and_names_on_every_component()
    {
        var schema = Load("snapshot.schema.json");
        var v2 = SeedFile("seed-dev.json");
        v2["schemaVersion"] = 2;
        v2["agents"] = new JsonArray();

        Assert.NotEqual("", Errors(schema, v2));

        foreach (var c in v2["components"]!.AsArray())
        {
            c!["name"] = null;
            c["schemaName"] = null;
        }

        Assert.Equal("", Errors(schema, v2));
        v2.AsObject().Remove("agents");
        Assert.NotEqual("", Errors(schema, v2));
    }

    private const string Run = """{"kind":"runStatus","equals":"Succeeded"}""";

    private static string Flow(string extra = "", string assertions = "[" + Run + "]") => "{\"flow\":\"F\"," + extra + "\"assertions\":" + assertions + "}";

    private static string Assertion(string assertion) => Flow(assertions: "[" + assertion + "]");

    private static string Mock(string mock) => Flow("\"mocks\":{\"A\":" + mock + "},");

    // One text per rejection rule a schema can express (the 4 MB limit and invalid JSON are the code's alone).
    public static TheoryData<string> InvalidFlowTests() =>
    [
        "[]",
        """{"assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""",
        """{"flow":"F"}""",
        """{"flow":"F","assertions":[]}""",
        """{"flow":"F","assertions":[{"kind":"runStatus","equals":"Succeeded"}],"extra":1}""",
        """{"flow":1,"assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""",
        """{"flow":"","assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""",
        Flow("\"trigger\":[],"),
        Flow("\"trigger\":{\"x\":1},"),
        Flow("\"trigger\":{\"headers\":[]},"),
        Flow("\"mocks\":[],"),
        Mock("\"x\""),
        Mock("""{"outputs":{}}"""),
        Mock("""{"status":"Cancelled"}"""),
        Mock("""[{"status":"Succeeded"},{"status":"Skipped"}]"""),
        Mock("""{"status":"Succeeded","error":{"code":"x"}}"""),
        Mock("""{"status":"Failed","error":{"other":"x"}}"""),
        Mock("""{"status":"Succeeded","outputs":[]}"""),
        Mock("""{"status":"Succeeded","extra":1}"""),
        Flow("\"environmentVariables\":[],"),
        Flow("\"utcNow\":1,"),
        Flow("\"guid\":true,"),
        Flow("\"workflow\":\"w\","),
        """{"flow":"F","assertions":{}}""",
        """{"flow":"F","assertions":[1]}""",
        Assertion("""{"equals":"Succeeded"}"""),
        Assertion("""{"kind":"other","equals":1}"""),
        Assertion("""{"kind":"runStatus"}"""),
        Assertion("""{"kind":"runStatus","equals":"TimedOut"}"""),
        Assertion("""{"kind":"runStatus","equals":"Succeeded","action":"A"}"""),
        Assertion("""{"kind":"runStatus","equals":"Succeeded","call":0}"""),
        Assertion("""{"kind":"runStatus","equals":"Succeeded","path":["a"]}"""),
        Assertion("""{"kind":"runStatus","equals":"Succeeded","name":"v"}"""),
        Assertion("""{"kind":"runStatus","equals":"Succeeded","other":1}"""),
        Assertion("""{"kind":"actionStatus","equals":"Succeeded"}"""),
        Assertion("""{"kind":"actionStatus","action":"A","equals":"Cancelled"}"""),
        Assertion("""{"kind":"actionStatus","action":"A","equals":"Succeeded","path":["a"]}"""),
        Assertion("""{"kind":"actionStatus","action":"A","equals":"Succeeded","name":"v"}"""),
        Assertion("""{"kind":"actionStatus","action":1,"equals":"Succeeded"}"""),
        Assertion("""{"kind":"inputs","equals":1}"""),
        Assertion("""{"kind":"inputs","action":"A","equals":1,"name":"v"}"""),
        Assertion("""{"kind":"outputs","action":"A","call":-1,"equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","call":1.5,"equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","call":"1","equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","path":"a","equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","path":[true],"equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","path":[-1],"equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","path":[1.5],"equals":1}"""),
        Assertion("""{"kind":"outputs","action":"A","path":[null],"equals":1}"""),
        Assertion("""{"kind":"variable","equals":1}"""),
        Assertion("""{"kind":"variable","name":"v","action":"A","equals":1}"""),
        Assertion("""{"kind":"variable","name":"v","call":0,"equals":1}"""),
        Assertion("""{"kind":"response","action":"A","equals":1}"""),
        Assertion("""{"kind":"response","call":0,"equals":1}"""),
        Assertion("""{"kind":"response","name":"v","equals":1}"""),
    ];

    [Theory]
    [MemberData(nameof(InvalidFlowTests))]
    public void An_invalid_flow_test_is_rejected_by_both_the_schema_and_the_parser(string text)
    {
        Assert.NotEqual("", Errors(Load("flow-test.schema.json"), JsonNode.Parse(text)!));
        var e = Assert.Throws<InvalidDataException>(() => FlowTestFile.Parse(text, "x.flowtest.json"));
        Assert.StartsWith("x.flowtest.json:", e.Message);
    }

    [Fact]
    public void A_valid_flow_test_is_accepted_by_both_the_schema_and_the_parser()
    {
        var text = Flow(
            "\"$schema\":\"x\",\"trigger\":{\"headers\":{},\"body\":null},\"mocks\":{\"A\":[{\"status\":\"Failed\",\"error\":{\"code\":\"c\",\"message\":\"m\"}},{\"status\":\"TimedOut\"},{\"status\":\"TimedOut\",\"error\":{\"code\":\"RequestTimeout\"}},{\"status\":\"Succeeded\",\"outputs\":{}}]},\"environmentVariables\":{\"a\":null},\"utcNow\":\"t\",\"guid\":\"g\",\"workflow\":{},",
            "[" + Run + ",{\"kind\":\"actionStatus\",\"action\":\"A\",\"call\":0,\"equals\":\"Skipped\"},{\"kind\":\"actionStatus\",\"action\":\"A\",\"equals\":\"TimedOut\"},{\"kind\":\"outputs\",\"action\":\"A\",\"path\":[\"a\",0],\"equals\":null},{\"kind\":\"variable\",\"name\":\"v\",\"equals\":[1]},{\"kind\":\"response\",\"equals\":{}}]");

        Assert.Equal("", Errors(Load("flow-test.schema.json"), JsonNode.Parse(text)!));
        Assert.Equal(6, FlowTestFile.Parse(text, "x.flowtest.json").Assertions.Count);
    }
}