using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Model;
using PowerOps.Core.Tests.Rules;

namespace PowerOps.Core.Tests.Deploy;

public class A03AndCanvasContractTests
{
    private static readonly Guid EnvId = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid AppId = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    [Fact]
    public void Managed_upgrade_same_count_canvas_app_replacement_emits_explicit_components_not_checked_note()
    {
        var snap = new Snapshot(
            "Test",
            "ContosoApp",
            Installed: true,
            Version: "1.0.0.0",
            Managed: true,
            LayersRead: true,
            Components: [new SnapshotComponent(300, AppId, false)],
            Variables: [],
            References: [],
            Flows: []);
        var incoming = B.Empty() with
        {
            UniqueName = "ContosoApp",
            Version = "1.0.0.1",
            Managed = true,
            RootComponents = [new RootComponent("300", null, "demo_NewCanvasApp", 0)],
        };
        var target = new DeployTarget("Test", EnvId, [snap], new Dictionary<string, string?>());
        var zip = new DeployZip("ContosoApp_managed.zip", new string('a', 64), incoming, null, null, null);

        var plan = DeployPlan.Build([zip], target);

        Assert.Contains(plan.Items, i => i.Kind == PlanKind.ComponentsNotChecked
            && i.Subject == "1 canvas app(s)"
            && i.Message.Contains("checked by count only", StringComparison.Ordinal)
            && i.Message.Contains("replaced under another name is not seen", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Items, i => i.Kind == PlanKind.Deletes && i.Subject.Contains("canvas app", StringComparison.Ordinal));
    }
}