using System.Text.Json;
using System.Text.Json.Nodes;

using Json.Schema;

using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Rules;
using PowerOps.Core.Tests.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Output;

public class SarifReportTests
{
    // The official schema is draft-04, which JsonSchema.Net does not support. It uses no draft-04-only
    // keywords, so evaluate it as draft-07 (the vendored file stays untouched).
    private static readonly JsonSchema Schema = LoadSchema();

    private static JsonSchema LoadSchema()
    {
        var node = JsonNode.Parse(File.ReadAllText(Path.Combine(Golden.RepoRoot, "tests", "schemas", "sarif-schema-2.1.0.json")))!.AsObject();
        node["$schema"] = "http://json-schema.org/draft-07/schema#";
        return JsonSchema.FromText(node.ToJsonString());
    }

    private static string Sarif(string path, params Finding[] findings)
    {
        var w = new StringWriter();
        SarifReport.Write(new AnalysisResult([new SolutionResult(path, B.Empty(), findings)]), w, "1.2.3");
        return w.ToString();
    }

    private static bool IsValid(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return Schema.Evaluate(doc.RootElement).IsValid;
    }

    [Fact]
    public void Fixture_report_is_valid_sarif_and_an_incomplete_log_is_not()
    {
        var w = new StringWriter();
        SarifReport.Write(AnalysisResult.Run([Path.Combine(Golden.RepoRoot, "tests", "fixtures")], Golden.RepoRoot), w, "1.2.3");
        var json = w.ToString();
        Assert.True(IsValid(json));

        var broken = JsonNode.Parse(json)!.AsObject();
        broken.Remove("version");
        Assert.False(IsValid(broken.ToJsonString()));
    }

    [Fact]
    public void Not_checked_lines_are_notes_of_the_invocation_located_at_the_solution_and_validate()
    {
        var w = new StringWriter();
        SarifReport.Write(new AnalysisResult([new SolutionResult("my sol/ö.zip", B.Empty(), []) { NotChecked = ["PO020 not checked for table 'x'.", "PO024 not checked for site map 'y'."] }]), w, "1.2.3");
        var json = w.ToString();

        Assert.True(IsValid(json));
        using var doc = JsonDocument.Parse(json);
        var invocation = Assert.Single(doc.RootElement.GetProperty("runs")[0].GetProperty("invocations").EnumerateArray());
        Assert.True(invocation.GetProperty("executionSuccessful").GetBoolean());
        var notes = invocation.GetProperty("toolExecutionNotifications").EnumerateArray().ToList();
        Assert.Equal(["PO020 not checked for table 'x'.", "PO024 not checked for site map 'y'."], notes.Select(n => n.GetProperty("message").GetProperty("text").GetString()));
        Assert.All(notes, n => Assert.Equal("note", n.GetProperty("level").GetString()));
        var location = notes[0].GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("my%20sol/%C3%B6.zip", location.GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.False(location.TryGetProperty("region", out _));
        Assert.False(invocation.TryGetProperty("workingDirectory", out _)); // the one invocation property GitHub reads
    }

    [Fact]
    public void A_note_of_a_solution_at_the_current_folder_has_no_location()
    {
        var w = new StringWriter();
        SarifReport.Write(new AnalysisResult([new SolutionResult(".", B.Empty(), []) { NotChecked = ["PO020 not checked for table 'x'."] }]), w, "1.2.3");

        Assert.True(IsValid(w.ToString()));
        using var doc = JsonDocument.Parse(w.ToString());
        Assert.False(doc.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("toolExecutionNotifications")[0].TryGetProperty("locations", out _));
    }

    [Fact]
    public void A_run_with_nothing_unchecked_has_an_empty_notification_list_and_validates()
    {
        var json = Sarif("sol");

        Assert.True(IsValid(json));
        using var doc = JsonDocument.Parse(json);
        Assert.Empty(doc.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("toolExecutionNotifications").EnumerateArray());
    }

    [Fact]
    public void Yaml_findings_point_at_existing_files()
    {
        var w = new StringWriter();
        SarifReport.Write(AnalysisResult.Run([Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v2")], Golden.RepoRoot), w, "1.2.3");

        using var doc = JsonDocument.Parse(w.ToString());
        var uris = doc.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Select(r => r.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString()!)
            .ToList();
        Assert.NotEmpty(uris);
        Assert.All(uris, u => Assert.True(File.Exists(Path.Combine(Golden.RepoRoot, Uri.UnescapeDataString(u))), u));
    }

    [Fact]
    public void Folder_solution_points_at_the_file_with_escaped_segments()
    {
        var json = Sarif("my sol/ö", new Finding("PO001", Severity.Error, "m \"q\"", "Other/a b.xml", "c"));

        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0];
        var loc = r.GetProperty("locations")[0];
        Assert.Equal("my%20sol/%C3%B6/Other/a%20b.xml", loc.GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal(1, loc.GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.True(IsValid(json));
        Assert.False(loc.TryGetProperty("logicalLocations", out _));
        Assert.Equal("error", r.GetProperty("level").GetString());
        Assert.Equal(0, r.GetProperty("ruleIndex").GetInt32());
        Assert.Equal("m \"q\"", r.GetProperty("message").GetProperty("text").GetString());
    }

    [Fact]
    public void A_finding_with_a_line_reports_that_start_line()
    {
        var json = Sarif("sol", new Finding("PO001", Severity.Error, "m", "Other/a.xml", "c") { Line = 42 });

        Assert.True(IsValid(json));
        using var doc = JsonDocument.Parse(json);
        var region = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region");
        Assert.Equal(42, region.GetProperty("startLine").GetInt32());
    }

    // A multi-line flow: each finding on an action or trigger starts at the line of its name; \r\n and multi-byte text before it don't move it.
    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public void Flow_findings_start_at_the_line_of_their_action_or_trigger(string newline)
    {
        string[] lines =
        [
            "{",
            "  \"properties\": {",
            "    \"definition\": {",
            "      \"triggers\": {",
            "        \"Récurrence\": { \"type\": \"Recurrence\", \"recurrence\": { \"frequency\": \"Month\", \"interval\": 6 } }",
            "      },",
            "      \"actions\": {",
            "        \"Scope\": {",
            "          \"type\": \"Scope\",",
            "          \"actions\": {",
            "            \"Ünïcode ✓\": {",
            "              \"type\": \"Compose\", \"inputs\": \"x\",",
            "              \"runtimeConfiguration\": { \"staticResult\": { \"staticResultOptions\": \"Enabled\" } }",
            "            }",
            "          }",
            "        }",
            "      }",
            "    }",
            "  }",
            "}",
        ];
        var flow = new Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json", string.Join(newline, lines));
        var solution = B.Empty() with { Workflows = [flow] };
        var findings = Analyzer.Run(solution).Where(f => f.RuleId is "PO038" or "PO039").OrderBy(f => f.RuleId, StringComparer.Ordinal).ToArray();
        var w = new StringWriter();
        SarifReport.Write(new AnalysisResult([new SolutionResult("sol", solution, findings)]), w, "1.2.3");
        var json = w.ToString();

        Assert.True(IsValid(json));
        using var doc = JsonDocument.Parse(json);
        var starts = doc.RootElement.GetProperty("runs")[0].GetProperty("results").EnumerateArray()
            .Select(r => (r.GetProperty("ruleId").GetString(), r.GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32()));
        Assert.Equal([("PO038", 11), ("PO039", 5)], starts);
    }

    [Fact]
    public void Solution_at_the_repo_root_has_no_leading_dot_slash()
    {
        var json = Sarif(".", new Finding("PO001", Severity.Error, "m", "Other/Customizations.xml", "c"));

        using var doc = JsonDocument.Parse(json);
        var loc = doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("locations")[0];
        Assert.Equal("Other/Customizations.xml", loc.GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
    }

    private static string ResultUri(string json) =>
        JsonDocument.Parse(json).RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("locations")[0]
            .GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString()!;

    [Fact]
    public void A_rooted_solution_path_is_an_absolute_file_uri_with_escaped_segments()
    {
        var (root, uri) = OperatingSystem.IsWindows() ? ("C:/pr/my sol", "file:///C:/pr/my%20sol") : ("/tmp/pr/my sol", "file:///tmp/pr/my%20sol");
        var finding = new Finding("PO001", Severity.Error, "m", "Other/Solution.xml", "c");

        Assert.Equal(uri + "/Other/Solution.xml", ResultUri(Sarif(root, finding)));
        Assert.Equal(uri + "/%2541%23.zip", ResultUri(Sarif(root + "/%41#.zip", finding)));
        var w = new StringWriter();
        SarifReport.Write(new AnalysisResult([new SolutionResult(root, B.Empty(), []) { NotChecked = ["PO020 not checked for table 'x'."] }]), w, "1.2.3");
        Assert.True(IsValid(w.ToString()));
        using var doc = JsonDocument.Parse(w.ToString());
        Assert.Equal(uri, doc.RootElement.GetProperty("runs")[0].GetProperty("invocations")[0].GetProperty("toolExecutionNotifications")[0]
            .GetProperty("locations")[0].GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
    }

    [Theory]
    [InlineData("../pr/sol")]
    [InlineData("sub/../../pr/sol")]
    public void A_solution_path_through_dot_dot_is_the_absolute_file_uri_of_the_resolved_path(string path)
    {
        var uri = ResultUri(Sarif(path, new Finding("PO001", Severity.Error, "m", "Other/Solution.xml", "c")));

        Assert.StartsWith("file:///", uri);
        Assert.DoesNotContain("..", uri);
        Assert.Equal(Path.GetFullPath(Path.Combine("..", "pr", "sol", "Other", "Solution.xml")), new Uri(uri).LocalPath);
    }

    [Fact]
    public void Zip_solution_points_at_the_zip_names_the_inner_file_and_keeps_start_line_1()
    {
        var json = Sarif("x/S.ZIP", new Finding("PO001", Severity.Error, "m", "customizations.xml", null), new Finding("PO038", Severity.Warning, "m", "Workflows/f.json", "A") { Line = 59 });

        Assert.True(IsValid(json));
        using var doc = JsonDocument.Parse(json);
        var results = doc.RootElement.GetProperty("runs")[0].GetProperty("results");
        var first = results[0].GetProperty("locations")[0];
        Assert.Equal("x/S.ZIP", first.GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal(1, first.GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.Equal("customizations.xml", first.GetProperty("logicalLocations")[0].GetProperty("fullyQualifiedName").GetString());

        var flowLoc = results[1].GetProperty("locations")[0];
        Assert.Equal("x/S.ZIP", flowLoc.GetProperty("physicalLocation").GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal(1, flowLoc.GetProperty("physicalLocation").GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.Equal("Workflows/f.json", flowLoc.GetProperty("logicalLocations")[0].GetProperty("fullyQualifiedName").GetString());
    }

    [Fact]
    public void Fingerprint_ignores_file_and_layout()
    {
        static string Fp(string path, string file)
        {
            using var doc = JsonDocument.Parse(Sarif(path, new Finding("PO001", Severity.Error, "m", file, "c")));
            return doc.RootElement.GetProperty("runs")[0].GetProperty("results")[0].GetProperty("partialFingerprints").GetProperty("poFinding/v1").GetString()!;
        }

        Assert.Equal(Fp("a.zip", "customizations.xml"), Fp("a", "Other/Customizations.xml"));
        Assert.Matches("^[0-9a-f]{64}$", Fp("a", "f"));
    }
}