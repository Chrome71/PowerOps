using System.Text.Json;
using System.Text.Json.Nodes;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;

namespace PowerOps.Cli.Tests;

public class ManagedTableCommandTests : DeployTestBase
{
    private static readonly Guid A = Guid.Parse("00000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("00000000-0000-0000-0000-00000000000b");
    private static readonly Guid SolutionId = DeployFixtures.SolutionId;

    private static readonly Snapshot Snapshot = new("Contoso Test", "App", true, "1.0.0.0", true, true,
        [new(1, A, false), new(1, B, false)], [], [], []);

    private static object Member(Guid id) => new
    {
        componenttype = 1,
        objectid = id,
        solutionid = SolutionId,
        solutioncomponentid = id == A ? "00000000-0000-0000-0000-00000000001a" : "00000000-0000-0000-0000-00000000001b",
        rootsolutioncomponentid = (string?)null,
        rootcomponentbehavior = 0,
    };

    private static object Metadata(Guid id, string name) => new { MetadataId = id, LogicalName = name.ToLowerInvariant(), SchemaName = name };

    private static WebResult Rows(params object[] rows) => LiveFakes.Ok(JsonSerializer.Serialize(new { value = rows }));

    private static WebResult Members => Rows(Member(B), Member(A));

    private static WebResult Names => Rows(Metadata(A, "demo_A"), Metadata(B, "demo_B"), Metadata(Guid.Empty, "unrelated"));

    private static FakeTarget Target(WebResult? metadata = null, WebResult? members = null) => new()
    {
        Snaps = { ["App"] = Snapshot },
        Tables = target => DriftLiveReader.ProjectTables(target.Id, SolutionId, Snapshot, members ?? Members, metadata ?? Names) is { } map
            ? target with { TableMaps = [map] }
            : target,
    };

    private void Prepare(FakeTarget target)
    {
        const string roots = """
            <RootComponents>
              <RootComponent type="1" schemaName="demo_A" behavior="0"/>
              <RootComponent type="1" schemaName="demo_C" behavior="0"/>
            </RootComponents>
            """;
        var xml = Manifest("App", "2.0.0.0", true).Replace("</SolutionManifest>", roots + "</SolutionManifest>");
        var zip = SmallZip(Folder, "App", files: [("Other/Solution.xml", xml)]);
        Reviewed(zip);
        MakePlan(target);
    }

    private Outcome DryRun(FakeTarget target, FakePac pac) =>
        Run(target, pac, "deploy", "apply", PlanFile, "--target", TargetValue, "--require-reviews", "--format", "json");

    [Fact]
    public void A_plus_B_to_A_plus_C_names_B_in_the_saved_plan_and_checks_again_before_a_guarded_dry_run()
    {
        var fake = Target();
        Prepare(fake);
        var text = File.ReadAllText(PlanFile);
        var doc = JsonNode.Parse(text)!;
        Assert.Equal(5, (int)doc["schemaVersion"]!);
        Assert.False((bool)doc["blocked"]!);
        var item = Assert.Single(doc["items"]!.AsArray(), i => (string?)i!["kind"] == "deletes");
        Assert.Equal("demo_B", (string?)item!["subject"]);
        Assert.DoesNotContain(SolutionId.ToString(), text);
        Assert.DoesNotContain(A.ToString(), text);
        Assert.DoesNotContain("unrelated", text);
        var read = DeployPlanFile.Read(text, (string)doc["tool"]!);
        Assert.Equal("complete", Assert.Single(read.Plan!.Inputs.Zips).TableCoverage);
        var pac = new FakePac();
        var run = DryRun(fake, pac);
        Assert.True(run.Code == 0, run.Err + run.Out);
        Assert.Equal("planned", (string?)JsonNode.Parse(run.Out)!["status"]);
        Assert.Equal(2, fake.Calls);
        Assert.Empty(pac.Calls);
    }

    [Fact]
    public void Same_target_snapshot_and_different_table_evidence_invalidate_the_review()
    {
        Prepare(Target());
        var pac = new FakePac();
        var swapped = Rows(Metadata(B, "demo_A"), Metadata(A, "demo_B"));
        var result = DryRun(Target(swapped), pac);
        Assert.Equal(1, result.Code);
        Assert.Contains("target table identities", result.Out + result.Err);
        Assert.Empty(pac.Calls);
    }

    [Theory]
    [InlineData("denied")]
    [InlineData("timeout")]
    [InlineData("transport")]
    [InlineData("malformed")]
    [InlineData("missing")]
    [InlineData("duplicate")]
    [InlineData("duplicate-key")]
    [InlineData("continuation")]
    [InlineData("more")]
    [InlineData("partial-membership")]
    [InlineData("foreign-solution")]
    [InlineData("oversize")]
    public void Incomplete_reads_are_redacted_and_the_rebuilt_plan_refuses_even_when_blocked_is_edited(string reason)
    {
        var metadata = reason switch
        {
            "denied" => new WebResult(403, "SENTINEL", false),
            "timeout" => new WebResult(200, "SENTINEL", true),
            "transport" => new WebResult(200, Names.Body, false, "SENTINEL"),
            "malformed" => LiveFakes.Ok("SENTINEL"),
            "missing" => Rows(Metadata(A, "demo_A")),
            "duplicate" => Rows(Metadata(A, "demo_A"), Metadata(B, "demo_B"), Metadata(B, "SENTINEL")),
            "duplicate-key" => LiveFakes.Ok(Names.Body.Replace("{\"value\"", "{\"value\":[],\"value\"")),
            "continuation" => LiveFakes.Ok(Names.Body.Insert(1, "\"@odata.nextLink\":\"SENTINEL\",")),
            "more" => LiveFakes.Ok(Names.Body.Insert(1, "\"@Microsoft.Dynamics.CRM.morerecords\":true,")),
            "oversize" => LiveFakes.Ok(Names.Body + new string(' ', 16 * 1024 * 1024)),
            _ => Names,
        };
        var members = reason switch
        {
            "partial-membership" => Rows(Member(A)),
            "foreign-solution" => LiveFakes.Ok(Members.Body.Replace(SolutionId.ToString(), B.ToString())),
            _ => Members,
        };
        var fake = Target(metadata, members);
        Prepare(fake);
        var doc = JsonNode.Parse(File.ReadAllText(PlanFile))!;
        Assert.True((bool)doc["blocked"]!);
        Assert.Equal("unknown", (string?)doc["inputs"]!["zips"]![0]!["tableCoverage"]);
        Assert.Contains("table-identity-unknown", doc.ToJsonString());
        doc["blocked"] = false;
        File.WriteAllText(PlanFile, doc.ToJsonString());
        var pac = new FakePac();
        var result = DryRun(fake, pac);
        Assert.Equal(1, result.Code);
        Assert.Contains("blocked now", result.Out + result.Err);
        Assert.DoesNotContain("SENTINEL", doc.ToJsonString() + result.Out + result.Err);
        Assert.Empty(pac.Calls);
    }

    [Theory]
    [InlineData("digest")]
    [InlineData("coverage")]
    [InlineData("old-schema")]
    public void Editing_the_inputs_without_changing_the_saved_hash_never_earns_a_dry_run(string change)
    {
        var fake = Target();
        Prepare(fake);
        var doc = JsonNode.Parse(File.ReadAllText(PlanFile))!;
        var zip = doc["inputs"]!["zips"]![0]!;
        if (change == "old-schema")
        {
            doc["schemaVersion"] = 3;
        }
        else if (change == "digest")
        {
            zip["tableIdentitySha256"] = new string('0', 64);
        }
        else
        {
            zip["tableCoverage"] = "not-required";
            zip["tableIdentitySha256"] = null;
        }

        File.WriteAllText(PlanFile, doc.ToJsonString());
        var pac = new FakePac();
        var result = DryRun(fake, pac);
        Assert.Equal(1, result.Code);
        Assert.Contains(change == "old-schema" ? "plan again with this version" : "target table identities", result.Out + result.Err);
        Assert.Empty(pac.Calls);
    }
}