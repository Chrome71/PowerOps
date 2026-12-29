using System.Text.Json;

using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class ConformCommandTests : IDisposable
{
    private readonly string temp = Directory.CreateTempSubdirectory("powerops-conform").FullName;
    private string Plan => Path.Combine(temp, "plan.md");
    private static string Solution => Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed", "v1");

    public void Dispose() => Directory.Delete(temp, true);

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (Program.Run(["conform", .. args], o, e), o.ToString(), e.ToString());
    }

    [Fact]
    public void Json_golden_covers_finding_and_unchecked_evidence()
    {
        File.WriteAllText(Plan, """
            ---
            status: draft
            review: none
            ---
            ```powerops-contract
            {"schemaVersion":1,"solution":{"version":"9.0.0.0"},"flowTests":[{"flow":"Example"}]}
            ```
            """);
        var result = Run(temp, Solution, "--format", "json");
        Assert.Equal(1, result.Code);
        Assert.Empty(result.Err);
        Golden.Verify(result.Out, "conform.json");
        var target = Path.Combine(temp, "report.md");
        var saved = Run(Plan, Solution, "--format", "markdown", "--out", target);
        Assert.Equal(1, saved.Code);
        Assert.Empty(saved.Out);
        var markdown = File.ReadAllText(target);
        Assert.Contains("## Conformance", markdown);
        Assert.Contains("Not checked", markdown);
        Assert.Contains("solution-version", Run(Plan, Solution).Out);
    }

    [Fact]
    public void Tamper_wins_over_unreadable_artifacts_and_refusal_precedes_both()
    {
        File.WriteAllText(Plan, $"---\nstatus: signed-off\nreview: skipped\nsigned-off-hash: {new string('0', 64)}\n---\nbody\n");
        var missing = Path.Combine(temp, "missing");
        var r = Run(temp, missing, "--settings", missing, "--require-signed-off", "--format", "json");
        Assert.Equal(1, r.Code);
        using var doc = JsonDocument.Parse(r.Out);
        Assert.True(doc.RootElement.GetProperty("planTampered").GetBoolean());
        Assert.Equal(2, doc.RootElement.GetProperty("findings").GetArrayLength());
        Assert.Equal(new string('0', 64), doc.RootElement.GetProperty("findings")[0].GetProperty("expected").GetString());
        var before = File.ReadAllBytes(Plan);
        Assert.Equal(2, Run(temp, missing, "--out", Plan).Code);
        Assert.Equal(before, File.ReadAllBytes(Plan));
        Assert.Equal(2, Run(temp, missing, "--settings", missing, "--out", missing).Code);
    }

    [Fact]
    public void Output_refusal_protects_implicit_solution_and_flow_test_inputs_before_reading()
    {
        var solution = Path.Combine(temp, "source");
        var manifest = Path.Combine(solution, "Other", "Solution.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, "malformed input");
        var test = Path.Combine(temp, "case.flowtest.json");
        File.WriteAllText(test, "malformed test");
        foreach (var target in new[] { manifest, test })
        {
            var before = File.ReadAllBytes(target);
            Assert.Equal(2, Run(Plan, solution, "--flowtests", temp, "--out", target).Code);
            Assert.Equal(before, File.ReadAllBytes(target));
        }
    }

    [Fact]
    public void A_valid_signature_does_not_supply_a_missing_solution_requirement()
    {
        Assert.Equal(0, Program.Run(["plan", "init", temp], TextWriter.Null, TextWriter.Null));
        File.WriteAllText(Plan, File.ReadAllText(Plan).Replace("status: draft", "status: approved").Replace("review: none", "review: skipped"));
        Assert.Equal(0, Program.Run(["plan", "sign-off", temp], TextWriter.Null, TextWriter.Null));
        var result = Run(temp, Solution, "--require-signed-off", "--format", "json");
        Assert.Equal(1, result.Code);
        using var report = JsonDocument.Parse(result.Out);
        Assert.Equal("incomplete", report.RootElement.GetProperty("status").GetString());
        Assert.Empty(report.RootElement.GetProperty("findings").EnumerateArray());
        Assert.Single(report.RootElement.GetProperty("notChecked").EnumerateArray());
    }

    [Fact]
    public void Read_errors_and_success_have_distinct_exit_codes()
    {
        Assert.Equal(3, Run(temp, Solution).Code);
        Assert.Equal(0, Program.Run(["plan", "init", temp], TextWriter.Null, TextWriter.Null));
        var draft = Run(temp, Solution, "--format", "json");
        Assert.Equal(1, draft.Code);
        using var json = JsonDocument.Parse(draft.Out);
        Assert.Equal("incomplete", json.RootElement.GetProperty("status").GetString());
        Assert.Single(json.RootElement.GetProperty("notChecked").EnumerateArray());
        var contract = Path.Combine(temp, "contract.json");
        File.WriteAllText(contract, """{"schemaVersion":1,"solution":{"uniqueName":"PowerOpsSeed"}}""");
        Assert.Equal(0, Program.Run(["plan", "log", temp, "--contract", contract], TextWriter.Null, TextWriter.Null));
        Assert.Equal(0, Run(temp, Solution).Code);
        Assert.Equal(1, Run(temp, Solution, "--require-signed-off").Code);
        Assert.Equal(3, Run(temp, Path.Combine(temp, "absent")).Code);
        var bad = Path.Combine(temp, "bad.json");
        File.WriteAllText(bad, "{");
        Assert.Equal(3, Run(temp, Solution, "--settings", bad).Code);
        Assert.Equal(3, Run(temp, Solution, "--flowtests", bad).Code);
        Assert.Equal(2, Run(temp, Solution, "--format", "xls").Code);
    }
}