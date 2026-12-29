using PowerOps.Core.Model;
using PowerOps.Core.Plans;
using PowerOps.Core.Tests.Rules;

namespace PowerOps.Core.Tests.Plans;

public class PlanConformReviewFixTests
{
    private static PlanDocument PlanWithContract(string contractJson) =>
        PlanDocument.Parse(PlanContractTests.Plan(contractJson));

    [Fact]
    public void AllowExtraFlows_false_reports_incomplete_when_workflow_metadata_or_category_is_missing()
    {
        var doc = PlanWithContract("""{"schemaVersion":1,"solution":{"allowExtraFlows":false}}""");

        // Missing workflow metadata for declared type-29 root component.
        var missingMeta = B.Empty() with
        {
            RootComponents = [new RootComponent("29", null, "{11111111-1111-1111-1111-111111111111}")],
        };
        var r1 = PlanConform.Evaluate(doc, missingMeta);
        Assert.Equal("incomplete", r1.Status);
        Assert.Contains(r1.NotChecked, n => n.Reason.Contains("metadata unavailable", StringComparison.Ordinal));

        // Workflow with missing Category.
        var missingCat = B.Empty() with
        {
            Workflows = [new Workflow("11111111-1111-1111-1111-111111111111", "MysteryFlow", null, 1, "Workflows/Mystery.json", null)],
        };
        var r2 = PlanConform.Evaluate(doc, missingCat);
        Assert.Equal("incomplete", r2.Status);
        Assert.Contains(r2.NotChecked, n => n.Reason.Contains("category unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void Canvas_package_with_hosts_but_missing_formula_source_reports_incomplete_under_host_restriction()
    {
        var doc = PlanWithContract("""{"schemaVersion":1,"canvasApps":[{"name":"demo_app","allowedHosts":["api.contoso.com"]}]}""");
        var solution = B.Empty() with
        {
            CanvasPackageHosts = [new CanvasPackageHost("demo_app", "CanvasApps/demo_app.msapp", "Header.json", "api.contoso.com", "Endpoint")],
            CanvasSourceGaps = [("demo_app", "demo_app", "CanvasApps/demo_app.msapp")],
        };

        var result = PlanConform.Evaluate(doc, solution);

        Assert.Equal("incomplete", result.Status);
        Assert.Contains(result.NotChecked, n => n.Subject == "demo_app" && n.Reason.Contains("Formula source unavailable", StringComparison.Ordinal));
    }

    [Fact]
    public void Flow_test_conformance_uses_exact_runner_name_matching_and_resolves_authored_guid_tokens()
    {
        var dir = Directory.CreateTempSubdirectory("powerops-conform-ft-").FullName;
        try
        {
            var flowId = "11111111-2222-3333-4444-555555555555";
            var flow = B.Flow(id: flowId, name: "Notify");
            var solution = B.Empty() with { Workflows = [flow] };

            // Lowercase "notify" disagrees with FlowTest runner's exact match on "Notify".
            File.WriteAllText(Path.Combine(dir, "case1.flowtest.json"), """{"flow":"notify","trigger":{},"assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""");
            var mismatchDoc = PlanWithContract("""{"schemaVersion":1,"flowTests":[{"flow":"Notify"}]}""");
            var mismatch = PlanConform.Evaluate(mismatchDoc, solution, flowTests: dir);
            Assert.Equal("non-conforming", mismatch.Status);
            Assert.Contains(mismatch.Findings, f => f.Id == "C070" && f.Category == "missing-flow-test");

            // Exact runner match via authored id-<sha256> token in contract.
            File.WriteAllText(Path.Combine(dir, "case2.flowtest.json"), """{"flow":"Notify","trigger":{},"assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""");
            var token = PlanAuthoring.GuidToken(flowId);
            var tokenDoc = PlanWithContract($$"""{"schemaVersion":1,"flowTests":[{"flow":"{{token}}"}]}""");
            var matched = PlanConform.Evaluate(tokenDoc, solution, flowTests: dir);
            Assert.Equal("conforms", matched.Status);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Yaml_canvas_app_names_satisfy_presence_only_contract_with_allowUnknownPackageHosts()
    {
        var doc = PlanWithContract("""{"schemaVersion":1,"canvasApps":[{"name":"queue","allowUnknownPackageHosts":true}]}""");
        var solution = B.Empty() with
        {
            ManifestFile = "solutions/Demo/solution.yml",
            YamlCanvasAppNames = ["queue"],
        };

        var result = PlanConform.Evaluate(doc, solution);

        Assert.Equal("conforms", result.Status);
    }
}