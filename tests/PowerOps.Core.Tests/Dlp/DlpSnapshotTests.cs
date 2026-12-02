using System.Text;
using System.Text.Json.Nodes;

using Json.Schema;

using PowerOps.Core.Dlp;
using PowerOps.Core.Tests.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Dlp;

public class DlpSnapshotTests
{
    private static readonly Lazy<JsonSchema> SnapshotSchema = new(() =>
        JsonSchema.FromText(File.ReadAllText(Path.Combine(Golden.RepoRoot, "docs", "schemas", "dlp-snapshot.schema.json"))));

    private static string ValidJson(
        string schemaVersion = "1",
        string capturedAt = "\"2026-12-01T12:00:00Z\"",
        string source = "\"SECRET_SOURCE_TOKEN\"",
        string environment = """{"id":"00000000-0000-0000-0000-000000000001","name":"Contoso Test"}""",
        string enumeration = "\"complete\"",
        string acp = "\"none\"",
        string? policies = null,
        string rootExtra = "") =>
        $$"""
        {
          {{rootExtra}}
          "schemaVersion": {{schemaVersion}},
          "capturedAt": {{capturedAt}},
          "source": {{source}},
          "environment": {{environment}},
          "enumeration": {{enumeration}},
          "advancedConnectorPolicies": {{acp}},
          "policies": {{policies ?? PolicyArray()}}
        }
        """;

    private static string PolicyArray(
        string name = "\"Baseline\"",
        string scope = "\"all-environments\"",
        string environments = "[]",
        string defaultGroup = "\"non-business\"",
        string business = """["shared_commondataserviceforapps"]""",
        string nonBusiness = """["shared_msnweather"]""",
        string blocked = """["shared_twitter"]""",
        string unsupported = "[]",
        string extra = "") =>
        $$"""
        [
          {
            "name": {{name}},
            "scope": {{scope}},
            "environments": {{environments}},
            "defaultGroup": {{defaultGroup}},
            "business": {{business}},
            "nonBusiness": {{nonBusiness}},
            "blocked": {{blocked}},
            "unsupported": {{unsupported}}
            {{extra}}
          }
        ]
        """;

    private static string SchemaErrors(string json)
    {
        var result = SnapshotSchema.Value.Evaluate(
            System.Text.Json.JsonSerializer.SerializeToElement(JsonNode.Parse(json)!),
            new EvaluationOptions { OutputFormat = OutputFormat.List });
        return result.IsValid
            ? ""
            : string.Join("\n", (result.Details ?? []).Where(d => d.Errors is not null).SelectMany(d => d.Errors!.Select(e => $"{d.InstanceLocation}: {e.Value}")));
    }

    [Fact]
    public void Synthetic_fixtures_load_cleanly_and_match_schema()
    {
        var dir = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "dlp");
        foreach (var file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var raw = File.ReadAllText(file);
            Assert.Equal("", SchemaErrors(raw));
            var snap = DlpSnapshot.Load(file);
            Assert.Equal(1, snap.SchemaVersion);
        }
    }

    [Fact]
    public void Accepted_variants_with_bom_crlf_and_zero_policies_parse_identically()
    {
        var lf = ValidJson(
            capturedAt: "\"2026-12-01T12:00:00.1234567Z\"",
            policies: "[]",
            rootExtra: "\"$schema\": \"./dlp-snapshot.schema.json\",");
        Assert.Equal("", SchemaErrors(lf));
        var crlf = lf.Replace("\n", "\r\n");

        using var tmp = new TempFolder();
        var lfPath = Path.Combine(tmp.Path, "lf.json");
        var bomCrlfPath = Path.Combine(tmp.Path, "bom-crlf.json");
        File.WriteAllText(lfPath, lf, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.WriteAllText(bomCrlfPath, crlf, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        var s1 = DlpSnapshot.Load(lfPath);
        var s2 = DlpSnapshot.Load(bomCrlfPath);

        Assert.Equal("2026-12-01T12:00:00.1234567Z", s1.CapturedAt);
        Assert.Equal(s1.CapturedAt, s2.CapturedAt);
        Assert.Equal(s1.Source, s2.Source);
        Assert.Equal(s1.Environment, s2.Environment);
        Assert.Empty(s1.Policies);
        Assert.Empty(s2.Policies);
    }

    public static TheoryData<string, string> BothRejectCases() => new()
    {
        { "not-an-object", "[]" },
        { "schemaVersion-2", ValidJson(schemaVersion: "2") },
        { "schemaVersion-string", ValidJson(schemaVersion: "\"1\"") },
        { "missing-source", """{"schemaVersion":1,"capturedAt":"2026-12-01T12:00:00Z","environment":{"id":"00000000-0000-0000-0000-000000000001","name":"Contoso"},"enumeration":"complete","advancedConnectorPolicies":"none","policies":[]}""" },
        { "empty-dollar-schema", ValidJson(rootExtra: "\"$schema\": \"   \",") },
        { "root-extra-prop", ValidJson(rootExtra: "\"SECRET_EXTRA_KEY\": true,") },
        { "env-extra-prop", ValidJson(environment: """{"id":"e1","name":"Contoso","SECRET_EXTRA":1}""") },
        { "policy-extra-prop", ValidJson(policies: PolicyArray(extra: ",\"SECRET_POL_EXTRA\":1")) },
        { "unsupported-extra-prop", ValidJson(policies: PolicyArray(unsupported: """[{"kind":"endpoint-filtering","connector":null,"SECRET_U":1}]""")) },
        { "bad-enumeration", ValidJson(enumeration: "\"full\"") },
        { "bad-acp", ValidJson(acp: "\"enabled\"") },
        { "bad-scope", ValidJson(policies: PolicyArray(scope: "\"tenant\"")) },
        { "bad-defaultGroup", ValidJson(policies: PolicyArray(defaultGroup: "\"ignore\"")) },
        { "capturedAt-no-Z", ValidJson(capturedAt: "\"2026-12-01T12:00:00+00:00\"") },
        { "capturedAt-second-60", ValidJson(capturedAt: "\"2026-12-01T12:00:60Z\"") },
        { "source-empty", ValidJson(source: "\"\"") },
        { "source-whitespace", ValidJson(source: "\"   \"") },
        { "source-over-200", ValidJson(source: $"\"SECRET_{new string('a', 195)}\"") },
        { "env-id-whitespace", ValidJson(environment: """{"id":"   ","name":"Contoso"}""") },
        { "env-name-whitespace", ValidJson(environment: """{"id":"e1","name":" \t "}""") },
        { "policy-name-whitespace", ValidJson(policies: PolicyArray(name: "\"   \"")) },
        { "environments-item-whitespace", ValidJson(policies: PolicyArray(scope: "\"only\"", environments: """["  "]""")) },
        { "unsupported-kind-whitespace", ValidJson(policies: PolicyArray(unsupported: """[{"kind":"  ","connector":null}]""")) },
        { "unsupported-kind-over-100", ValidJson(policies: PolicyArray(unsupported: $$"""[{"kind":"{{new string('k', 101)}}","connector":null}]""")) },
        { "connector-with-slash", ValidJson(policies: PolicyArray(business: """["/providers/Microsoft.PowerApps/apis/shared_x"]""")) },
        { "connector-uppercase", ValidJson(policies: PolicyArray(blocked: """["Shared_X"]""")) },
        { "unsupported-bad-connector", ValidJson(policies: PolicyArray(unsupported: """[{"kind":"endpoint","connector":"Bad/Id"}]""")) },
        { "scope-only-empty-envs", ValidJson(policies: PolicyArray(scope: "\"only\"", environments: "[]")) },
        { "scope-all-except-empty-envs", ValidJson(policies: PolicyArray(scope: "\"all-except\"", environments: "[]")) },
        { "scope-all-env-nonempty", ValidJson(policies: PolicyArray(scope: "\"all-environments\"", environments: """["00000000-0000-0000-0000-000000000001"]""")) },
        { "scope-unknown-nonempty", ValidJson(policies: PolicyArray(scope: "\"unknown\"", environments: """["00000000-0000-0000-0000-000000000001"]""")) },
    };

    [Theory]
    [MemberData(nameof(BothRejectCases))]
    public void Rejected_by_both_schema_and_reader(string _, string json)
    {
        Assert.NotEqual("", SchemaErrors(json));
        var ex = Assert.Throws<InvalidDataException>(() => DlpSnapshot.Parse(json, "snap.json"));
        Assert.StartsWith("snap.json:", ex.Message);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain("SECRET_", ex.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> ParserOnlySchemaAcceptsCases() => new()
    {
        { "schemaVersion-1.0", ValidJson(schemaVersion: "1.0") },
        { "capturedAt-trailing-newline", ValidJson(capturedAt: "\"2026-12-01T12:00:00Z\\n\"") },
        { "capturedAt-feb-30", ValidJson(capturedAt: "\"2026-02-30T12:00:00Z\"") },
        { "capturedAt-8-fractional-digits", ValidJson(capturedAt: "\"2026-12-01T12:00:00.12345678Z\"") },
        { "source-nonbmp-utf16-over-200", ValidJson(source: $"\"{string.Concat(Enumerable.Repeat("😀", 101))}\"") },
        { "duplicate-connector-same-array", ValidJson(policies: PolicyArray(business: """["shared_approvals","shared_approvals"]""")) },
        { "duplicate-connector-across-arrays", ValidJson(policies: PolicyArray(business: """["shared_approvals"]""", blocked: """["shared_approvals"]""")) },
        {
            "duplicate-policy-name-trimmed-case",
            ValidJson(policies: """
            [
              { "name": " Policy A ", "scope": "all-environments", "environments": [], "defaultGroup": "non-business", "business": [], "nonBusiness": [], "blocked": [], "unsupported": [] },
              { "name": "policy a", "scope": "all-environments", "environments": [], "defaultGroup": "non-business", "business": [], "nonBusiness": [], "blocked": [], "unsupported": [] }
            ]
            """)
        },
        { "control-char-env-id", ValidJson(environment: """{"id":"SECRET_id\u0001","name":"Contoso"}""") },
        { "control-char-env-name", ValidJson(environment: """{"id":"e1","name":"SECRET_name\u007F"}""") },
        { "control-char-policy-name", ValidJson(policies: PolicyArray(name: "\"SECRET_pol\\u0007\"")) },
        { "control-char-environments-item", ValidJson(policies: PolicyArray(scope: "\"only\"", environments: """["SECRET_env\u0002"]""")) },
        { "control-char-unsupported-kind", ValidJson(policies: PolicyArray(unsupported: """[{"kind":"SECRET_kind\u0001","connector":null}]""")) },
    };

    [Theory]
    [MemberData(nameof(ParserOnlySchemaAcceptsCases))]
    public void Accepted_by_schema_but_rejected_by_parser_without_leaking_values(string _, string json)
    {
        Assert.Equal("", SchemaErrors(json));
        var ex = Assert.Throws<InvalidDataException>(() => DlpSnapshot.Parse(json, "snap.json"));
        Assert.StartsWith("snap.json:", ex.Message);
        Assert.Null(ex.InnerException);
        Assert.DoesNotContain("SECRET_", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("😀", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reader_enforces_duplicate_keys_and_4mb_cap_without_inner_exception_or_values()
    {
        var duplicate = """{"schemaVersion":1,"schemaVersion":1,"capturedAt":"2026-12-01T12:00:00Z","source":"SECRET_SRC","environment":{"id":"e1","name":"c"},"enumeration":"complete","advancedConnectorPolicies":"none","policies":[]}""";
        var dupEx = Assert.Throws<InvalidDataException>(() => DlpSnapshot.Parse(duplicate, "dup.json"));
        Assert.StartsWith("dup.json:", dupEx.Message);
        Assert.Null(dupEx.InnerException);
        Assert.DoesNotContain("SECRET_SRC", dupEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("schemaVersion", dupEx.Message, StringComparison.Ordinal);

        using var tmp = new TempFolder();
        var bigPath = Path.Combine(tmp.Path, "big.json");
        var padding = new string(' ', (int)(4 * 1024 * 1024));
        File.WriteAllText(bigPath, ValidJson(source: "\"SECRET_SRC\"") + padding);

        var bigEx = Assert.Throws<InvalidDataException>(() => DlpSnapshot.Load(bigPath));
        Assert.StartsWith($"{bigPath}:", bigEx.Message);
        Assert.Null(bigEx.InnerException);
        Assert.DoesNotContain("SECRET_SRC", bigEx.Message, StringComparison.Ordinal);
    }
}