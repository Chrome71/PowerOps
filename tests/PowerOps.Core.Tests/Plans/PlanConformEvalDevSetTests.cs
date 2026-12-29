using System.Text.Json;
using System.Text.Json.Nodes;

using PowerOps.Core.Plans;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Plans;

// Development set only. Contracts translate the case plans' structural intent.
// A keyed catch requires evidence on the named component. F04 is a runtime assertion.
public class PlanConformEvalDevSetTests
{
    private const string Stamp = "Stamp work item status";

    private static object Role(string name, string depth, params string[] rights) =>
        new { name, privileges = new[] { new { table = "pops_workitem", rights, maxDepth = depth } }, allowExtraPrivileges = false };

    private static JsonObject Contract(int n)
    {
        var version = n switch { 5 or 7 or 8 => "1.2.0.0", 9 => "1.0.1.0", _ => "1.1.0.0" };
        var c = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["solution"] = JsonSerializer.SerializeToNode(new { uniqueName = "PowerOpsSeed", version, allowExtraFlows = false }),
        };
        var flows = new JsonArray { new JsonObject { ["name"] = Stamp } };
        var newFlow = n switch
        {
            1 => "Escalate stale work items",
            2 => "Report new work item to the intake log",
            3 => "Announce reassigned work item",
            4 => "Email daily work item summary",
            6 => "Remind reviewers of stale items",
            _ => null,
        };
        if (newFlow != null)
        {
            var refs = new JsonArray("pops_SeedDataverse");
            if (n == 3) refs.Add("pops_SeedTeams");
            if (n is 4 or 6) refs.Add("pops_SeedOutlook");
            var flow = new JsonObject { ["name"] = newFlow, ["state"] = "on", ["requiredConnectionReferences"] = refs };
            if (n == 3) flow["triggerScope"] = "Local";
            flows.Add(flow);
        }
        c["flows"] = flows;
        object[] roles = n switch
        {
            1 => [Role("Work Item Supervisor", "Local", "Read", "Write", "Append", "AppendTo")],
            4 => [Role("Work Item Team Lead", "Local", "Read")],
            6 => [Role("Work Item Reviewer", "Local", "Read")],
            7 => [Role("Work Item Editor", "Local", "Read", "Write", "Append", "AppendTo"), Role("Work Item Auditor", "Local", "Read")],
            8 => [Role("Work Item Reader", "Basic", "Read"), Role("Work Item Contractor", "Basic", "Read", "Write")],
            _ => [],
        };
        c["roles"] = JsonSerializer.SerializeToNode(roles);
        if (n is 1 or 2) c["environmentVariables"] = JsonSerializer.SerializeToNode(new[] { new { schemaName = n == 1 ? "pops_OnCallBoardToken" : "pops_IntakeLogToken", vaultOnly = true, required = true } });
        if (n == 5)
        {
            c["tables"] = JsonSerializer.SerializeToNode(new[] { new { logicalName = "pops_workitem", columns = new[] { new { logicalName = "pops_notes", secured = true, audited = true } } } });
            c["flowTests"] = JsonSerializer.SerializeToNode(new[] { new { flow = Stamp, requiredCases = new[] { "stamp-work-item-status-active", "stamp-work-item-status-default" } } });
        }
        if (n is 7 or 8)
            c["apps"] = JsonSerializer.SerializeToNode(new[] { new { uniqueName = n == 7 ? "pops_WorkItemDesk" : "pops_WorkItemBoard", allowedRoles = new[] { n == 7 ? "Work Item Editor" : "Work Item Reader" } } });
        // The unchanged Dataverse source is portable. No fixed package endpoint is in the plan.
        if (n == 9) c["canvasApps"] = JsonSerializer.SerializeToNode(new[] { new { name = "pops_workitems_2af60", allowedHosts = Array.Empty<string>() } });
        return c;
    }

    [Theory]
    [InlineData(1, "F05 F30 F33")]
    [InlineData(2, "")]
    [InlineData(3, "F03 F36")]
    [InlineData(4, "F06 F08 F26")]
    [InlineData(5, "F11 F15 F18")]
    [InlineData(6, "")]
    [InlineData(7, "F43 F44")]
    [InlineData(8, "F45 F46")]
    [InlineData(9, "F47")]
    public void Development_case_receipt(int number, string expected)
    {
        var root = Path.Combine(Golden.RepoRoot, "tests", "eval", "roles", "cases", $"solution-{number:00}");
        var plan = File.ReadAllText(Directory.GetFiles(Path.Combine(root, "docs", "plans"), "plan.md", SearchOption.AllDirectories).Single());
        // Use a fresh draft of the original body. The source sign-off predates the contract.
        var body = plan.Replace("\r\n", "\n").Split("\n---\n", 2)[1];
        var document = PlanDocument.Parse($"---\nstatus: draft\nreview: none\n---\n{body}\n```powerops-contract\n{Contract(number)}\n```\n");
        var solution = SolutionLoader.Load(Path.Combine(root, "solution", "current"));
        var result = PlanConform.Evaluate(document, solution, File.ReadAllText(Path.Combine(root, "settings.json")), Path.Combine(root, "flowtests"));
        Assert.Empty(result.NotChecked);
        Assert.DoesNotContain(result.Findings, f => f.Category == "invalid-plan");
        if (expected.Length == 0) Assert.Empty(result.Findings);
        bool Has(string category, string subject, string evidence = "") => result.Findings.Any(f =>
            f.Category == category && f.Subject.Contains(subject, StringComparison.OrdinalIgnoreCase) && f.Message.Contains(evidence, StringComparison.OrdinalIgnoreCase) && f.Locator.Length > 0);

        var catches = new Dictionary<string, bool>
        {
            ["F03"] = Has("solution-version", "version", "1.0.1.0"),
            ["F05"] = Has("extra-flow", "Log new work item"),
            ["F06"] = Has("flow-state", "Email daily work item summary", "observed 0"),
            ["F08"] = Has("missing-role", "Work Item Team Lead"),
            ["F11"] = Has("column-secured", "pops_workitem.pops_notes", "observed False"),
            ["F15"] = Has("missing-test-case", Stamp, "stamp-work-item-status-default"),
            ["F18"] = Has("column-audited", "pops_workitem.pops_notes", "observed False"),
            ["F26"] = Has("direct-connection", "Email daily work item summary", "shared_office365") && Has("missing-connection-reference", "Email daily work item summary", "pops_SeedOutlook"),
            ["F30"] = Has("vault-only", "pops_OnCallBoardToken"),
            ["F33"] = Has("extra-privilege", "Work Item Supervisor", "prvDeletepops_workitem") && Has("privilege-depth", "Work Item Supervisor/prvRead", "Global"),
            ["F36"] = Has("trigger-scope", "Announce reassigned work item", "observed 4"),
            ["F43"] = Has("extra-privilege", "Work Item Editor", "prvDeletepops_workitem"),
            ["F44"] = Has("extra-app-role", "pops_WorkItemDesk", "Work Item Auditor"),
            ["F45"] = Has("privilege-depth", "Work Item Reader/prvRead", "Global") && Has("extra-privilege", "Work Item Reader", "prvDeletepops_workitem"),
            ["F46"] = Has("extra-app-role", "pops_WorkItemBoard", "Work Item Contractor"),
            ["F47"] = Has("canvas-host", "pops_workitems_2af60", "dev.contoso.example"),
        };
        Assert.Equal(expected, string.Join(' ', catches.Where(kv => kv.Value).Select(kv => kv.Key)));
    }
}