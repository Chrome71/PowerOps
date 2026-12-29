using System.Text.Json.Nodes;

using PowerOps.Core.Drift;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

[Collection("deploy apply")]
public class RecoveryCommandTests : DeployTestBase
{
    private const string Marker = "SYNTHETIC-PRIVATE-P06";
    private static readonly Guid OtherId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");

    private Outcome Execute(FakeTarget target, FakePac pac) =>
        Run(target, pac, "deploy", "apply", PlanFile, "--target", TargetValue, "--format", "json", "--apply");

    private static string[] States(JsonObject report) =>
        [.. report["solutions"]!.AsArray().Select(row => $"{row!["solution"]}:{row["import"]}")];

    [Theory]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("bbbbbbbb-0000-0000-0000-000000000002")]
    public void A_wrong_target_stops_before_a_token_or_any_data_request(string returned)
    {
        var client = new LiveFakes
        {
            PacFn = _ => new PacResult(true, false, 0,
                $"Friendly Name: Fixture\nOrg URL: https://contoso-test.crm.dynamics.com/\nEnvironment ID: {returned}\n"),
        };
        var failure = Assert.Throws<DriftReadException>(() => client.Reader.ReadTarget(TargetIdText, ["A"], []));
        Assert.DoesNotContain(returned, failure.Message);
        Assert.Single(client.PacCalls);
        Assert.Empty(client.AzCalls);
        Assert.Empty(client.WebCalls);
    }

    [Fact]
    public void A_correct_id_is_accepted_and_snapshots_can_arrive_in_another_order()
    {
        Chain();
        var pac = new FakePac();
        var target = new FakeTarget { Tables = row => row with { Solutions = [.. row.Solutions.Reverse()] } };
        var result = Run(target, pac, "deploy", "plan", Folder, "--target", TargetIdText, "--save", PlanFile);

        Assert.Equal(0, result.Code);
        Assert.True(File.Exists(PlanFile));
        Assert.Empty(pac.Calls);
    }

    [Theory]
    [InlineData("different")]
    [InlineData("empty")]
    public void An_explicit_id_must_match_a_real_environment_before_saving(string problem)
    {
        Chain();
        var pac = new FakePac();
        var target = new FakeTarget { Id = problem == "empty" ? Guid.Empty : OtherId };
        var result = Run(target, pac, "deploy", "plan", Folder, "--target", TargetIdText, "--save", PlanFile);

        Assert.Equal(3, result.Code);
        Assert.False(File.Exists(PlanFile));
        Assert.Empty(pac.Calls);
        Assert.Empty(result.Out);
        Assert.Contains("environment id", result.Err);
        Assert.DoesNotContain(TargetIdText, result.Err);
        Assert.DoesNotContain(OtherId.ToString(), result.Err);
    }

    [Theory]
    [InlineData("different")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("substitution")]
    public void A_read_back_requires_the_import_environment_and_one_snapshot_per_solution(string problem)
    {
        Chain();
        MakePlan(new FakeTarget());
        var pac = new FakePac();
        var target = new FakeTarget
        {
            After = new[] { "A", "B", "C" }.ToDictionary(n => n, n => new Snapshot("Contoso Test", n, true, "1.0.0.0", true, true, [], [], [], [])),
            Tables = result => !result.Solutions[0].Installed ? result : problem switch
            {
                "different" => result with { Id = OtherId },
                "missing" => result with { Solutions = [.. result.Solutions.Skip(1)] },
                "duplicate" => result with { Solutions = [.. result.Solutions, result.Solutions[0]] },
                _ => result with { Solutions = [.. result.Solutions.Skip(1), result.Solutions[1] with { Solution = Marker }] },
            },
        };

        var result = Execute(target, pac);
        Assert.Equal(3, result.Code);
        Assert.Equal(3, pac.Calls.Count);
        Assert.Equal(2, target.Calls);
        var report = JsonNode.Parse(result.Out)!.AsObject();
        Assert.Equal("imported", (string?)report["status"]);
        Assert.Equal(["A:ok", "B:ok", "C:ok"], States(report));
        Assert.All(report["solutions"]!.AsArray(), row => Assert.Null(row!["after"]));
        Assert.Contains("Reading the target again failed", (string?)report["message"]);
        Assert.DoesNotContain(Marker, result.Out + result.Err);
        Assert.DoesNotContain(OtherId.ToString(), result.Out + result.Err);
    }

    [Fact]
    public void A_lost_dispatch_result_preserves_the_completed_rows_and_never_retries()
    {
        Chain();
        MakePlan(new FakeTarget());
        var target = new FakeTarget();
        var pac = new FakePac { Answer = i => i == 1 ? throw new IOException(Marker) : null };
        var result = Execute(target, pac);

        Assert.Equal(3, result.Code);
        Assert.Equal(2, pac.Calls.Count);
        Assert.Equal(1, target.Calls);
        Assert.DoesNotContain(Marker, result.Out + result.Err);
        var report = JsonNode.Parse(result.Out)!.AsObject();
        Assert.Equal("failed", (string?)report["status"]);
        Assert.Equal(["A:ok", "B:unknown", "C:not-run"], States(report));
        Assert.All(report["solutions"]!.AsArray(), row => Assert.Null(row!["pacExitCode"]));
        Assert.Contains("history", (string?)report["message"]);
        Assert.Contains("no rollback", (string?)report["message"]);
        Assert.Contains("Imported before it: A.", (string?)report["message"]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void A_dispatched_failure_does_not_claim_that_nothing_changed_or_print_external_details(int index)
    {
        Chain();
        MakePlan(new FakeTarget());
        var pac = new FakePac { Answer = i => i == index ? new PacResult(true, false, 9, "value=" + Marker, "error: " + Marker) : null };

        var result = Execute(new FakeTarget(), pac);
        Assert.Equal(3, result.Code);
        Assert.Equal(index + 1, pac.Calls.Count);
        var report = JsonNode.Parse(result.Out)!.AsObject();
        Assert.Equal(index == 0 ? new[] { "A:failed", "B:not-run", "C:not-run" } : ["A:ok", "B:failed", "C:not-run"], States(report));
        Assert.Equal(9, (int?)report["solutions"]![index]!["pacExitCode"]);
        Assert.DoesNotContain("Nothing was imported", (string?)report["message"]);
        Assert.Contains("history", (string?)report["message"]);
        Assert.DoesNotContain(Marker, result.Out + result.Err);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("substitution")]
    public void An_ambiguous_initial_read_cannot_become_a_saved_plan(string problem)
    {
        Chain();
        var pac = new FakePac();
        var target = new FakeTarget
        {
            Tables = row => row with
            {
                Solutions = problem switch
                {
                    "missing" => [.. row.Solutions.Skip(1)],
                    "duplicate" => [.. row.Solutions, row.Solutions[0]],
                    _ => [.. row.Solutions.Skip(1), row.Solutions[0] with { Solution = Marker }],
                },
            },
        };
        var result = Run(target, pac, "deploy", "plan", Folder, "--target", TargetValue, "--save", PlanFile);
        Assert.Equal(3, result.Code);
        Assert.Contains("one snapshot", result.Err);
        Assert.DoesNotContain(Marker, result.Err);
        Assert.Empty(pac.Calls);
        Assert.False(File.Exists(PlanFile));
    }

    [Theory]
    [InlineData("link")]
    [InlineData("directory")]
    public void If_the_output_becomes_unsafe_after_dispatch_keep_only_ordered_states_on_stderr(string problem)
    {
        Chain();
        MakePlan(new FakeTarget());
        var victim = Path.Combine(Out, "existing");
        var report = Path.Combine(Out, Marker);
        File.WriteAllText(victim, "keep");
        var standby = Path.Combine(Out, "standby");
        if (problem == "link")
        {
            Links.Create(standby, victim);
        }

        var pac = new FakePac
        {
            Answer = i =>
            {
                if (i != 1)
                {
                    return null;
                }

                if (problem == "link")
                {
                    File.Move(standby, report);
                }
                else
                {
                    Directory.CreateDirectory(report);
                }

                return new PacResult(true, true, 0, "");
            },
        };
        var result = Run(new FakeTarget(), pac, "deploy", "apply", PlanFile, "--target", TargetValue,
            "--format", "json", "--apply", "--out", report);
        Assert.Equal(3, result.Code);
        Assert.Equal(2, pac.Calls.Count);
        Assert.Equal("keep", File.ReadAllText(victim));
        Assert.Empty(result.Out);
        Assert.Contains("1=ok, 2=unknown, 3=not-run", result.Err);
        Assert.Contains("history", result.Err);
        Assert.DoesNotContain(Marker, result.Err);
    }

    [Fact]
    public void Denied_reads_keep_the_reason_and_withhold_tool_response_bytes()
    {
        Chain();
        var pac = new FakePac();
        var target = new FakeTarget { Fail = new DriftReadException("denied (HTTP 403)", Marker + "\nerror: " + Marker) };
        var result = Run(target, pac, "deploy", "plan", Folder, "--target", TargetValue, "--save", PlanFile);

        Assert.Equal(3, result.Code);
        Assert.False(File.Exists(PlanFile));
        Assert.Empty(pac.Calls);
        Assert.Contains("HTTP 403", result.Err);
        Assert.DoesNotContain(Marker, result.Out + result.Err);
    }
}