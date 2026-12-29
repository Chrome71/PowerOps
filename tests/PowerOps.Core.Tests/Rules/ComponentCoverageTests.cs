using PowerOps.Core.Diff;
using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Core.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Rules;

public class ComponentCoverageTests
{
    private const string FlowId = "4c8dd007-dfcb-f111-a05c-0022480697a8";

    private static Solution Seed() => B.Empty() with
    {
        RootComponents = [new RootComponent("29", null, "{" + FlowId.ToUpperInvariant() + "}")],
        Workflows = [B.Flow(id: FlowId)],
        ConnectionReferences = [B.Ref("demo_spare")],
        Roles = [B.SecurityRole("Clerk", "id", "prvWritedemo_unseen")],
        StructureLoaded = true,
    };

    [Theory]
    [InlineData("metadata")]
    [InlineData("category")]
    [InlineData("definition")]
    public void An_omitted_workflow_part_is_unknown_not_evidence_of_unused_references_or_tables(string part)
    {
        var full = Seed();
        var flow = Assert.Single(full.Workflows);
        var partial = full with
        {
            Workflows = part switch
            {
                "metadata" => [],
                "category" => [flow with { Category = null, ClientData = null }],
                _ => [flow with { ClientData = null }],
            },
        };

        Assert.Contains(Analyzer.Run(full), f => f.RuleId == "PO005");
        Assert.Contains(Analyzer.Run(full), f => f.RuleId == "PO034");
        Assert.DoesNotContain(Analyzer.Run(partial), f => f.RuleId is "PO005" or "PO034");
        var note = Assert.Single(Analyzer.NotChecked(partial), line => line.Contains("PO001"));
        Assert.Contains(part, note);
        Assert.Contains("PO005", note);
        Assert.Contains("PO042", note);
        Assert.Equal(part != "definition", note.Contains("PO011"));

        foreach (var (left, right, side) in new[] { (full, partial, "new"), (partial, full, "old"), (partial, partial, "both") })
        {
            var diff = SolutionDiff.Compare(left, right);
            Assert.False(diff.Complete);
            Assert.Equal(new UncomparedEntry("file", $"Workflows/{FlowId} ({part})", side, 1), Assert.Single(diff.Uncompared));
            Assert.Contains(FlowId, Assert.Single(diff.NotCompared));
            if (part == "metadata" || side == "both")
            {
                Assert.Empty(diff.Changes);
            }
            else
            {
                var change = Assert.Single(diff.Changes);
                Assert.Equal((ChangeKind.Changed, "workflow", FlowId), (change.Kind, change.Component, change.Key));
                Assert.Contains($"definition missing in the {side} version", change.Detail);
                Assert.DoesNotContain("definition changed", change.Detail);
            }
        }

        var removed = full with { RootComponents = [], Workflows = [] };
        var real = SolutionDiff.Compare(full, removed);
        Assert.True(real.Complete);
        Assert.Contains(real.Changes, c => c.Component == "workflow" && c.Kind == ChangeKind.Removed);
    }

    [Fact]
    public void A_gap_keeps_unrelated_errors_and_never_implies_a_called_child_is_absent()
    {
        var caller = B.Flow(refs: ["missing"], children: [FlowId, "other"]);
        var s = Seed() with { Workflows = [caller] };
        var findings = Analyzer.Run(s);
        Assert.Contains(findings, f => f.RuleId == "PO001" && f.Component == "missing");
        Assert.Equal("other", Assert.Single(findings, f => f.RuleId == "PO004").Component);
        Assert.Contains(Analyzer.NotChecked(s), n => n.Contains("PO004"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void A_classic_workflow_or_business_rule_without_JSON_does_not_lose_metadata_coverage(int category)
    {
        var s = Seed() with { Workflows = [B.Flow(id: FlowId, category: category) with { ClientData = null }] };
        Assert.DoesNotContain(Analyzer.NotChecked(s), n => n.Contains("PO001"));
        Assert.True(SolutionDiff.Compare(s, s).Complete);
    }

    [Fact]
    public void A_declared_app_can_be_missing_without_looking_removed()
    {
        var declared = B.Empty() with
        {
            RootComponents = [new RootComponent("300", "demo_App", null)],
            ConnectionReferences = [B.Ref("demo_spare")],
            StructureLoaded = true,
        };
        var held = declared with
        {
            CanvasApps = [B.Canvas("demo_app")],
            CanvasAppTexts = ["<CanvasApp><Name>demo_app</Name></CanvasApp>"],
        };
        Assert.Contains(Analyzer.NotChecked(declared), n => n.Contains("demo_App") && n.Contains("PO014") && n.Contains("PO005"));
        Assert.DoesNotContain(Analyzer.Run(declared), f => f.RuleId == "PO005");
        Assert.DoesNotContain(Analyzer.NotChecked(held), n => n.Contains("PO005"));
        foreach (var (left, right, side) in new[] { (held, declared, "new"), (declared, held, "old"), (declared, declared, "both") })
        {
            var diff = SolutionDiff.Compare(left, right);
            Assert.False(diff.Complete);
            Assert.Empty(diff.Changes);
            Assert.Equal(new UncomparedEntry("file", "CanvasApps/demo_App (metadata)", side, 1), Assert.Single(diff.Uncompared));
        }

        var removed = declared with { RootComponents = [] };
        Assert.Contains(SolutionDiff.Compare(held, removed).Changes, c => c.Component == "canvasApp" && c.Kind == ChangeKind.Removed);
    }

    [Fact]
    public void The_trimmed_Makers_fixture_names_both_missing_apps()
    {
        var solution = SolutionLoader.Load(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "alm-makers"), new LoadContext { IncludeStructure = true });
        var diff = SolutionDiff.Compare(solution, solution);
        foreach (var app in new[] { "cat_powerappsgithubalm_742d6", "cat_poweropsadmin_3c171" })
        {
            Assert.Contains(Analyzer.NotChecked(solution), n => n.Contains(app) && n.Contains("PO014"));
            Assert.Contains(new UncomparedEntry("file", $"CanvasApps/{app} (metadata)", "both", 1), diff.Uncompared);
        }
    }
}