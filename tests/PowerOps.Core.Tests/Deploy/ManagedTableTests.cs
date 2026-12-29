using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Model;

namespace PowerOps.Core.Tests.Deploy;

public class ManagedTableTests
{
    private static readonly Guid EnvironmentId = Guid.Parse("10000000-0000-0000-0000-000000000001");
    private static readonly Guid A = Guid.Parse("10000000-0000-0000-0000-00000000000a");
    private static readonly Guid B = Guid.Parse("10000000-0000-0000-0000-00000000000b");

    private static Snapshot Installed => new("Test", "App", true, "1.0.0.0", true, true,
        [new(1, A, false), new(1, B, false)], [], [], []);

    private static DeployTarget Target(Snapshot snapshot) =>
        new("Test", EnvironmentId, [snapshot], new Dictionary<string, string?>());

    private static DeployZip Upgrade(params string[] names) => new("App.zip", new string('1', 64),
        new Solution("App", "2.0.0.0", true, new("Demo", "demo"),
            [.. names.Select(n => new RootComponent("1", n, null, 0))], [], [], [], [], []), null, null, null);

    [Fact]
    public void Replacing_B_with_C_must_not_clear_an_upgrade_when_only_ids_are_known()
    {
        var result = DeployPlan.Build([Upgrade("demo_A", "demo_C")], Target(Installed));
        Assert.True(result.Blocked);
        Assert.Contains(result.Items, i => i.Kind == "table-identity-unknown" && i.Severity == PlanSeverity.Block);
        Assert.DoesNotContain(result.Items, i => i.Kind == PlanKind.Deletes);
    }

    [Fact]
    public void Skipped_layers_alone_block_an_upgrade_even_if_there_are_no_tables()
    {
        var snap = Installed with { Components = [], LayersRead = false };
        var result = DeployPlan.Build([Upgrade()], Target(snap));
        Assert.True(result.Blocked);
        Assert.Contains(result.Items, i => i.Kind == PlanKind.LayersNotRead && i.Severity == PlanSeverity.Block);
    }

    [Fact]
    public void First_install_and_unmanaged_update_do_not_need_target_table_identity()
    {
        var zip = Upgrade("demo_A", "demo_C");
        var first = Installed with { Installed = false, Version = null, Managed = null, Components = [] };
        var install = DeployPlan.Build([zip], Target(first));
        var update = DeployPlan.Build([zip with { Solution = zip.Solution with { Managed = false } }], Target(Installed with { Managed = false }));
        Assert.False(install.Blocked);
        Assert.False(update.Blocked);
    }

    private static DeployTable Table(Guid id, string name) =>
        new(id, id == A ? Guid.Parse("20000000-0000-0000-0000-00000000000a") : Guid.Parse("20000000-0000-0000-0000-00000000000b"), null, 0, name.ToLowerInvariant(), name);

    private static DeployTableMap Map => new(EnvironmentId, Installed.Solution, DeployPlan.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(SnapshotFile.Write(Installed))),
        [Table(A, "demo_A"), Table(B, "demo_B")]);

    private static DeployTarget Mapped(params DeployTableMap[] maps) => Target(Installed) with { TableMaps = maps };

    [Theory]
    [InlineData("demo_A,demo_C", "demo_B")]
    [InlineData("demo_B,demo_A", "")]
    [InlineData("DEMO_a,DEMO_b", "")]
    [InlineData("demo_A", "demo_B")]
    [InlineData("demo_A,demo_B,demo_C", "")]
    [InlineData("", "demo_A,demo_B")]
    public void Complete_membership_compares_names_even_at_equal_count(string names, string expected)
    {
        var zip = Upgrade(names.Split(',', StringSplitOptions.RemoveEmptyEntries));
        var result = DeployPlan.Build([zip], Mapped(Map));
        Assert.False(result.Blocked);
        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), result.Items.Where(i => i.Kind == PlanKind.Deletes).Select(i => i.Subject));
        Assert.Contains(result.Items, i => i.Kind == PlanKind.TablesChecked);
        var input = Assert.Single(result.Inputs.Zips);
        Assert.Equal("complete", input.TableCoverage);
        Assert.Matches("^[0-9a-f]{64}$", input.TableIdentitySha256);
    }

    [Fact]
    public void Reordering_is_stable_but_swapping_the_names_bound_to_two_ids_invalidates_a_review()
    {
        var zip = Upgrade("demo_A", "demo_B");
        var result = DeployPlan.Build([zip], Mapped(Map));
        var reverse = Map with { Tables = [.. Map.Tables.Reverse()] };
        var same = DeployPlan.Build([zip], Mapped(reverse) with { Solutions = [Installed with { Components = [.. Installed.Components.Reverse()] }] });
        Assert.Equal(result.Hash, same.Hash);
        Assert.Null(DeployApply.ChangedInput(result.Inputs, same.Inputs));

        var swapped = Map with { Tables = [Table(A, "demo_B"), Table(B, "demo_A")] };
        var changed = DeployPlan.Build([zip], Mapped(swapped));
        Assert.False(changed.Blocked);
        Assert.DoesNotContain(changed.Items, i => i.Kind == PlanKind.Deletes);
        Assert.Equal(result.Inputs.Zips.Single().SnapshotSha256, changed.Inputs.Zips.Single().SnapshotSha256);
        Assert.NotEqual(result.Hash, changed.Hash);
        Assert.Contains("target table identities", DeployApply.ChangedInput(result.Inputs, changed.Inputs));
        Assert.NotEqual(result.Hash, DeployPlan.Build([zip], Target(Installed)).Hash);
    }

    [Fact]
    public void A_new_object_id_for_the_same_schema_name_is_not_a_deletion()
    {
        var replacement = Guid.Parse("30000000-0000-0000-0000-00000000000b");
        var snap = Installed with { Components = [new(1, A, false), new(1, replacement, false)] };
        var map = Map with
        {
            SnapshotSha256 = DeployPlan.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(SnapshotFile.Write(snap))),
            Tables = [Table(A, "demo_A"), Table(replacement, "demo_B")],
        };
        var result = DeployPlan.Build([Upgrade("demo_A", "demo_B")], Target(snap) with { TableMaps = [map] });
        Assert.False(result.Blocked);
        Assert.DoesNotContain(result.Items, i => i.Kind == PlanKind.Deletes);
    }

    [Fact]
    public void Foreign_duplicate_missing_stale_and_segmented_membership_cannot_prove_a_safe_upgrade()
    {
        var first = Table(A, "demo_A");
        var second = Table(B, "demo_B");
        DeployTarget[] bad =
        [
            Mapped(Map, Map),
            Mapped(Map with { Solution = "Other" }),
            Mapped(Map with { EnvironmentId = A }),
            Mapped(Map with { SnapshotSha256 = new string('f', 64) }),
            Mapped(Map) with { Solutions = [Installed with { Version = "1.0.0.1" }] },
            Mapped(Map with { Tables = [first] }),
            Mapped(Map with { Tables = [first, first] }),
            Mapped(Map with { Tables = [first, second with { ComponentId = first.ComponentId }] }),
            Mapped(Map with { Tables = [first, second with { ObjectId = Guid.Empty }] }),
            Mapped(Map with { Tables = [first, second with { ObjectId = EnvironmentId }] }),
            Mapped(Map with { Tables = [first, Table(B, "DEMO_a")] }),
            Mapped(Map with { Tables = [first, Table(B, "")] }),
            Mapped(Map with { Tables = [first, Table(B, "secret\nvalue")] }),
            Mapped(Map with { Tables = [first, second with { LogicalName = "different" }] }),
            Mapped(Map with { Tables = [first, second with { ParentId = A }] }),
            Mapped(Map with { Tables = [first, second with { Behavior = 1 }] }),
            Mapped(Map with { Tables = [first, second with { Behavior = 2 }] }),
        ];
        foreach (var target in bad)
        {
            var result = DeployPlan.Build([Upgrade("demo_A", "demo_C")], target);
            Assert.True(result.Blocked);
            Assert.Equal("unknown", result.Inputs.Zips.Single().TableCoverage);
            Assert.Null(result.Inputs.Zips.Single().TableIdentitySha256);
            Assert.DoesNotContain(result.Items, i => i.Kind is PlanKind.Deletes or PlanKind.TablesChecked);
            Assert.DoesNotContain(result.Items, i => i.Message.Contains("secret", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData("", 0)]
    [InlineData("DEMO_a", 0)]
    [InlineData("demo_B", 1)]
    [InlineData("demo_B", 2)]
    [InlineData("demo_B", null)]
    [InlineData("demo_B", -1)]
    public void An_ambiguous_or_segmented_zip_does_not_claim_deletion_or_safety(string? name, int? behavior)
    {
        var zip = Upgrade("demo_A");
        var changed = zip.Solution with { RootComponents = [.. zip.Solution.RootComponents, new("1", name, null, behavior)] };
        var result = DeployPlan.Build([zip with { Solution = changed }], Mapped(Map));
        Assert.True(result.Blocked);
        Assert.Contains(result.Items, i => i.Kind == PlanKind.TableIdentityUnknown);
        Assert.DoesNotContain(result.Items, i => i.Kind is PlanKind.TablesChecked or PlanKind.Deletes);
    }

    [Fact]
    public void A_complete_name_map_does_not_mask_a_missing_layer_or_claim_canvas_coverage()
    {
        var snap = Installed with { Components = [new(1, A, null), new(1, B, false), new(300, B, false)] };
        var map = Map with { SnapshotSha256 = DeployPlan.Sha256Hex(System.Text.Encoding.UTF8.GetBytes(SnapshotFile.Write(snap))) };
        var plan = DeployPlan.Build([Upgrade("demo_A", "demo_B")], Target(snap) with { TableMaps = [map] });
        Assert.True(plan.Blocked);
        Assert.Equal("complete", plan.Inputs.Zips.Single().TableCoverage);
        Assert.Contains(plan.Items, i => i.Kind == PlanKind.LayersNotRead);
        Assert.Contains(plan.Items, i => i.Kind == PlanKind.ComponentsNotChecked && i.Subject == "1 canvas app(s)");
    }
}