using PowerOps.Core.Model;
using PowerOps.Core.Rules;

namespace PowerOps.Core.Tests.Rules;

/// <summary>C1: the privilege depth and table helpers of <see cref="SecurityRoles"/>.</summary>
public class SecurityRolesTests
{
    [Theory]
    [InlineData("Basic", PrivilegeDepth.Basic)]
    [InlineData("Local", PrivilegeDepth.Local)]
    [InlineData("Deep", PrivilegeDepth.Deep)]
    [InlineData("Global", PrivilegeDepth.Global)]
    [InlineData(" global ", PrivilegeDepth.Global)]
    [InlineData("DEEP", PrivilegeDepth.Deep)]
    public void A_known_level_reads_as_its_depth(string level, PrivilegeDepth depth) =>
        Assert.Equal(depth, SecurityRoles.Depth(level));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("0")]
    [InlineData("3")]
    [InlineData("Organization")]
    [InlineData("Basic, Global")]
    [InlineData("None")]
    public void Any_other_level_has_no_depth(string? level) =>
        Assert.Null(SecurityRoles.Depth(level));

    [Fact]
    public void Depths_order_from_the_users_own_records_to_the_organization() =>
        Assert.Equal(
            [PrivilegeDepth.Basic, PrivilegeDepth.Local, PrivilegeDepth.Deep, PrivilegeDepth.Global],
            new[] { PrivilegeDepth.Global, PrivilegeDepth.Basic, PrivilegeDepth.Deep, PrivilegeDepth.Local }.Order());

    [Theory]
    [InlineData("prvReadpops_Loan", "Read", "pops_Loan")]
    [InlineData("prvAppendTopops_Loan", "AppendTo", "pops_Loan")]
    [InlineData("prvAppendpops_Loan", "Append", "pops_Loan")]
    [InlineData("prvSharepops_Loan", "Share", "pops_Loan")]
    public void A_table_privilege_splits_into_its_verb_and_table(string privilege, string verb, string table) =>
        Assert.Equal((verb, table), SecurityRoles.TablePrivilege(privilege));

    [Theory]
    [InlineData("prvRead")]
    [InlineData("prvAppendTo")]
    [InlineData("prvExportToExcel")]
    [InlineData("ReadAccount")]
    [InlineData("")]
    public void Another_privilege_has_no_verb_and_table(string privilege) =>
        Assert.Null(SecurityRoles.TablePrivilege(privilege));

    [Fact]
    public void The_deepest_depth_of_a_verb_on_a_table_ignores_unknown_levels_and_table_case()
    {
        var role = new Role("r", "R", ["prvReadpops_Loan", "prvReadPOPS_LOAN", "prvReadpops_Loan", "prvWritepops_Loan"], "Roles/R.xml")
        {
            PrivilegeDetails = [new("prvReadpops_Loan", "Local"), new("prvReadPOPS_LOAN", "Deep"), new("prvReadpops_Loan", null), new("prvWritepops_Loan", "odd")],
        };

        Assert.Equal(PrivilegeDepth.Deep, SecurityRoles.DeepestDepth(role, "Read", "pops_loan"));
        Assert.Null(SecurityRoles.DeepestDepth(role, "Write", "pops_Loan"));
        Assert.Null(SecurityRoles.DeepestDepth(role, "Create", "pops_Loan"));
        Assert.Null(SecurityRoles.DeepestDepth(role with { PrivilegeDetails = null }, "Read", "pops_Loan"));
    }

    [Theory]
    [InlineData("read")]
    [InlineData("READ")]
    [InlineData("Read")]
    public void The_deepest_depth_ignores_the_case_of_the_verb_asked_for(string verb)
    {
        var role = new Role("r", "R", ["prvReadpops_Loan"], "Roles/R.xml") { PrivilegeDetails = [new("prvReadpops_Loan", "Global")] };

        Assert.Equal(PrivilegeDepth.Global, SecurityRoles.DeepestDepth(role, verb, "pops_loan"));
    }
}