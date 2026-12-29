using PowerOps.Core.Model;
using PowerOps.Core.Plans;
using PowerOps.Core.Tests.Readers;
using PowerOps.Core.Tests.Rules;

namespace PowerOps.Core.Tests.Plans;

public class ContractRoleTests
{
    private const string A = "00000000-0000-0000-0000-00000000000a";
    private const string BId = "00000000-0000-0000-0000-00000000000b";
    private const string DeskContract = """{"schemaVersion":1,"roles":[{"name":"Desk","privileges":[]}]}""";
    private const string DeskXml = """<Role id="{00000000-0000-0000-0000-00000000000A}" name="Desk"><RolePrivileges /></Role>""";
    private const string OtherXml = """<Role id="00000000-0000-0000-0000-00000000000a" name="Other"><RolePrivileges><RolePrivilege name="prvWrite" level="Global"/></RolePrivileges></Role>""";

    private static Role Desk(string id, string name = "Desk") => new(id, name, [], "desk.xml") { PrivilegeDetails = [] };

    private static Solution SolutionWith(Role[] roles, params string[] ids) => B.Empty() with
    {
        Roles = roles,
        AppModules = [new AppModule("Demo", [], [], "app.xml") { Roles = ids }],
    };

    private static ConformResult Check(Solution solution, string contract = DeskContract) =>
        PlanConform.Evaluate(PlanDocument.Parse(PlanContractTests.Plan(contract)), solution);

    private static ConformResult App(Solution solution, string selector, bool allowExtra = false) =>
        Check(solution, $$"""{"schemaVersion":1,"apps":[{"uniqueName":"Demo","allowedRoles":["{{selector}}"],"allowExtraRoles":{{(allowExtra ? "true" : "false")}}}]}""");

    private static void Incomplete(ConformResult result)
    {
        Assert.Equal("incomplete", result.Status);
        Assert.Empty(result.Findings);
        Assert.NotEmpty(result.NotChecked);
    }

    [Theory]
    [InlineData("Desk", BId)]
    [InlineData("dEsk", BId)]
    [InlineData("Desk", "")]
    [InlineData("Other", A)]
    [InlineData("Other", "{00000000-0000-0000-0000-00000000000A}")]
    [InlineData("Other", "0000000000000000000000000000000a")]
    public void Identity_must_be_unique_before_checking_privileges_or_app_access(string name, string id)
    {
        var other = Desk(id, name) with { PrivilegeDetails = [new("prvWrite", "Global")] };
        foreach (var solution in new[] { SolutionWith([Desk(A), other], A), SolutionWith([other, Desk(A)], A) })
        {
            Incomplete(Check(solution));
            Incomplete(App(solution, "Desk"));
            Incomplete(App(solution, "Desk", allowExtra: true));
        }
    }

    [Fact]
    public void An_explicit_map_id_distinguishes_names_but_never_duplicate_ids()
    {
        var solution = SolutionWith([Desk(A), Desk(BId)], A);
        foreach (var selector in new[] { A, "{" + A.ToUpperInvariant() + "}", A.Replace("-", ""), PlanAuthoring.GuidToken(A) })
        {
            Assert.Equal("conforms", App(solution, selector).Status);
            Incomplete(App(SolutionWith([Desk(A), Desk(A, "Other")], A), selector));
            Assert.Equal("conforms", App(SolutionWith([], A), selector).Status);
        }
        Assert.Equal("non-conforming", App(solution, BId).Status);
        Assert.Equal("non-conforming", App(SolutionWith([Desk(A), Desk(BId)], A, BId), A).Status);
    }

    [Fact]
    public void A_name_that_is_also_another_roles_id_or_token_cannot_authorize_access()
    {
        foreach (var selector in new[] { A, PlanAuthoring.GuidToken(A) })
        {
            Incomplete(App(SolutionWith([Desk(A), Desk(BId, selector)], BId), selector));
        }
    }

    [Fact]
    public void Several_selectors_for_one_unique_role_resolve_to_the_same_mapping()
    {
        var contract = $$"""{"schemaVersion":1,"apps":[{"uniqueName":"Demo","allowedRoles":["Desk","DESK","{{A}}","{{PlanAuthoring.GuidToken(A)}}"]}]}""";
        Assert.Equal("conforms", Check(SolutionWith([Desk(A)], A), contract).Status);
    }

    [Fact]
    public void A_token_cannot_be_shadowed_by_a_literal_id_or_a_name_in_an_incomplete_export()
    {
        var token = PlanAuthoring.GuidToken(A);
        foreach (var selector in new[] { A, token })
        {
            Incomplete(App(SolutionWith([Desk(BId, selector)], BId), selector));
        }

        Incomplete(App(SolutionWith([Desk(A), Desk(token, "Shadow")], token), token));
        Incomplete(App(SolutionWith([Desk(token, "Shadow"), Desk(A)], A), token));
    }

    [Fact]
    public void An_ambiguous_name_does_not_suppress_a_proven_extra_grant_to_an_unrelated_role()
    {
        const string extra = "00000000-0000-0000-0000-00000000000c";
        var result = App(SolutionWith([Desk(A), Desk(BId), Desk(extra, "Admin")], A, extra), "Desk");

        Assert.Equal("non-conforming", result.Status);
        Assert.Equal("Admin", Assert.Single(result.Findings).Observed);
        Assert.NotEmpty(result.NotChecked);
    }

    [Fact]
    public void A_missing_app_map_id_is_distinct_from_an_empty_map()
    {
        using var folder = C1Layouts.Xml().Write("AppModules/Demo/AppModule.xml",
            """<AppModule><UniqueName>Demo</UniqueName><AppModuleRoleMaps><Role /></AppModuleRoleMaps></AppModule>""");
        const string empty = """{"schemaVersion":1,"apps":[{"uniqueName":"Demo","allowedRoles":[]}]}""";
        Incomplete(Check(C1Layouts.ReadFolder(folder), empty));
        Incomplete(Check(C1Layouts.ReadZip(folder), empty));
        Assert.Equal("conforms", Check(SolutionWith([]), empty).Status);
        Incomplete(App(SolutionWith([Desk(A)], ""), "Desk"));
    }

    [Fact]
    public void Missing_role_ids_in_the_supplied_model_cannot_identify_a_unique_role()
    {
        Incomplete(Check(SolutionWith([Desk("")])));
        Incomplete(App(SolutionWith([Desk("")], A), "Desk"));
    }

    [Fact]
    public void Preserve_conflicting_files_for_conformance_without_counting_a_managed_sibling_twice()
    {
        using var folder = C1Layouts.Xml().Write("Roles/A.xml", DeskXml).Write("Roles/A_managed.xml", OtherXml);
        Assert.Equal("conforms", Check(C1Layouts.ReadFolder(folder)).Status);
        folder.Write("Roles/B.xml", OtherXml);
        foreach (var solution in new[] { C1Layouts.ReadFolder(folder), C1Layouts.ReadZip(folder) })
        {
            Assert.Single(solution.Roles);
            Incomplete(Check(solution));
            Incomplete(Check(solution, DeskContract.Replace("Desk", "Other")));
        }
    }

    [Fact]
    public void Repeated_yaml_ids_are_retained_for_conformance_even_if_the_first_role_is_clean()
    {
        using var folder = C1Layouts.Yaml("/roles/a", "/roles/b")
            .Write("roles/a/role.yml", $"Role:\n  '@id': '{A}'\n  '@name': Desk\n  RolePrivileges: []\n")
            .Write("roles/b/role.yml", $"Role:\n  '@id': '{A}'\n  '@name': Other\n  RolePrivileges: []\n");
        var s = C1Layouts.ReadYaml(folder);
        Assert.Single(s.Roles);
        Incomplete(Check(s));
        Incomplete(Check(s, DeskContract.Replace("Desk", "Other")));
    }
}