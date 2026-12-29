using PowerOps.Core.Model;
using PowerOps.Core.Readers;

using static PowerOps.Core.Tests.Readers.C1Layouts;

namespace PowerOps.Core.Tests.Readers;

/// <summary>C1: each role privilege's depth (`level`), from the XML folder, the zip and the YAML layout, by one parser.</summary>
public class RoleDepthReaderTests
{
    private const string DeskXml = """
        <Role id="{ABCDEF01-0000-0000-0000-00000000000A}" name="Desk">
          <RolePrivileges>
            <RolePrivilege name="prvReadpops_Loan" level="Global" />
            <RolePrivilege name=" prvWritepops_Loan " level=" Deep " />
            <RolePrivilege name="prvCreatepops_Loan" />
            <RolePrivilege name="prvDeletepops_Loan" level="  " />
            <RolePrivilege name="" level="Global" />
            <RolePrivilege level="Basic" />
            <RolePrivilege name="prvAppendpops_Loan" level="Local" />
            <RolePrivilege name="prvSharepops_Loan" level="Basic" />
          </RolePrivileges>
        </Role>
        """;

    private const string EmptyXml = """<Role id="00000000-0000-0000-0000-00000000000b" name="Empty"><RolePrivileges /></Role>""";

    private const string NoneXml = """<Role id="00000000-0000-0000-0000-00000000000c" name="None" />""";

    private static readonly RolePrivilege[] DeskDetails =
    [
        new("prvReadpops_Loan", "Global"),
        new("prvWritepops_Loan", "Deep"),
        new("prvCreatepops_Loan", null),
        new("prvDeletepops_Loan", null),
        new("prvAppendpops_Loan", "Local"),
        new("prvSharepops_Loan", "Basic"),
    ];

    private const string DeskYml = """
        Role:
          '@id': '{ABCDEF01-0000-0000-0000-00000000000A}'
          '@name': Desk
          RolePrivileges:
            RolePrivilege:
            - '@name': prvReadpops_Loan
              '@level': Global
            - '@name': ' prvWritepops_Loan '
              '@level': ' Deep '
            - '@name': prvCreatepops_Loan
            - '@name': prvDeletepops_Loan
              '@level': ''
            - '@name': ''
              '@level': Global
            - '@level': Basic
            - '@name': prvAppendpops_Loan
              '@level': Local
            - '@name': prvSharepops_Loan
              '@level': Basic
        """;

    private static string Describe(Solution s) => string.Join(
        "\n",
        s.Roles.Select(r => $"{r.Id}|{r.Name}|{(r.Privileges is null ? "null" : string.Join(",", r.Privileges))}|{(r.PrivilegeDetails is null ? "null" : string.Join(",", r.PrivilegeDetails.Select(d => $"{d.Name}={d.Level ?? "<null>"}")))}")
            .Order(StringComparer.Ordinal));

    [Fact]
    public void Each_privilege_keeps_its_trimmed_level_and_a_missing_or_empty_level_is_null()
    {
        using var t = Xml().Write("Roles/Desk.xml", DeskXml);

        var role = Assert.Single(ReadFolder(t).Roles);

        Assert.Equal(DeskDetails, role.PrivilegeDetails);
    }

    [Fact]
    public void PrivilegeDetails_holds_the_names_of_Privileges_in_the_same_order()
    {
        using var t = Xml().Write("Roles/Desk.xml", DeskXml);

        var role = Assert.Single(ReadFolder(t).Roles);

        Assert.Equal(role.Privileges, role.PrivilegeDetails!.Select(d => d.Name));
    }

    [Fact]
    public void An_empty_RolePrivileges_gives_no_details_and_a_missing_one_gives_null()
    {
        using var t = Xml().Write("Roles/Empty.xml", EmptyXml).Write("Roles/None.xml", NoneXml);

        var roles = ReadFolder(t).Roles.ToDictionary(r => r.Name);

        Assert.NotNull(roles["Empty"].PrivilegeDetails);
        Assert.Empty(roles["Empty"].PrivilegeDetails!);
        Assert.Null(roles["None"].PrivilegeDetails);
        Assert.Null(roles["None"].Privileges);
    }

    [Fact]
    public void A_zip_whose_customizations_holds_the_roles_gives_the_same_details()
    {
        using var folder = Xml().Write("Roles/Desk.xml", DeskXml).Write("Roles/Empty.xml", EmptyXml).Write("Roles/None.xml", NoneXml);
        using var exported = Xml().Write("Other/Customizations.xml", SolutionXml.Customizations($"<Roles>{DeskXml}{EmptyXml}{NoneXml}</Roles>"));

        var fromZip = ReadZip(exported);

        Assert.Equal(Describe(ReadFolder(folder)), Describe(fromZip));
        Assert.Equal(DeskDetails, fromZip.Roles.Single(r => r.Name == "Desk").PrivilegeDetails);
    }

    [Fact]
    public void A_yaml_role_file_gives_the_same_role_and_details()
    {
        using var folder = Xml().Write("Roles/Desk.xml", DeskXml).Write("Roles/None.xml", NoneXml);
        using var yaml = Yaml("/roles/desk", "/roles/none")
            .Write("roles/desk/role.yml", DeskYml)
            .Write("roles/none/role.yml", "Role:\n  '@id': '00000000-0000-0000-0000-00000000000c'\n  '@name': None\n");

        var s = ReadYaml(yaml);

        Assert.Equal(Describe(ReadFolder(folder)), Describe(s));
        Assert.Equal(["roles/desk/role.yml", "roles/none/role.yml"], s.Roles.Select(r => r.File));
    }

    [Fact]
    public void A_yaml_RolePrivileges_empty_list_gives_empty_privileges_and_no_key_gives_null()
    {
        using var t = Yaml("/roles/empty", "/roles/blank", "/roles/none")
            .Write("roles/empty/role.yml", "Role:\n  '@id': '00000000-0000-0000-0000-00000000000b'\n  '@name': Empty\n  RolePrivileges: []\n")
            .Write("roles/blank/role.yml", "Role:\n  '@id': '00000000-0000-0000-0000-00000000000d'\n  '@name': Blank\n  RolePrivileges:\n    RolePrivilege: []\n")
            .Write("roles/none/role.yml", "Role:\n  '@id': '00000000-0000-0000-0000-00000000000c'\n  '@name': None\n");

        var roles = ReadYaml(t).Roles.ToDictionary(r => r.Name);

        foreach (var name in new[] { "Empty", "Blank" })
        {
            Assert.NotNull(roles[name].Privileges);
            Assert.Empty(roles[name].Privileges!);
            Assert.Empty(roles[name].PrivilegeDetails!);
        }

        Assert.Null(roles["None"].Privileges);
        Assert.Null(roles["None"].PrivilegeDetails);
    }

    [Fact]
    public void A_yaml_role_whose_empty_list_is_some_other_key_still_has_unknown_privileges()
    {
        using var t = Yaml("/roles/other").Write("roles/other/role.yml", "Role:\n  '@id': '00000000-0000-0000-0000-00000000000e'\n  '@name': Other\n  Tags: []\n");

        Assert.Null(Assert.Single(ReadYaml(t).Roles).Privileges);
    }

    [Fact]
    public void A_yaml_role_outside_the_solutions_components_is_not_read()
    {
        using var t = Yaml().Write("roles/desk/role.yml", DeskYml);

        Assert.Empty(ReadYaml(t).Roles);
    }

    [Theory]
    [InlineData("Other: 1\n", "missing Role element")]
    [InlineData("Role:\n  '@name': x\n", "missing id attribute")]
    [InlineData("Role:\n  '@id': '00000000-0000-0000-0000-00000000000b'\n", "missing name attribute")]
    public void A_yaml_role_of_an_unknown_shape_is_refused_with_its_path(string yml, string message)
    {
        using var t = Yaml("/roles/x").Write("roles/x/role.yml", yml);

        var e = Assert.Throws<InvalidDataException>(() => ReadYaml(t));

        Assert.Contains($"roles/x/role.yml: {message}", e.Message);
    }

    [Fact]
    public void Fixture_equipment_checkout_reads_every_privilege_at_global_depth()
    {
        var s = SolutionLoader.Load(Fixture("fixtures", "equipment-checkout"));

        var desk = Assert.Single(s.Roles, r => r.Name == "Front desk");
        Assert.Equal(12, desk.PrivilegeDetails!.Count);
        Assert.All(desk.PrivilegeDetails, p => Assert.Equal("Global", p.Level));
        Assert.Equal(new RolePrivilege("prvWritepops_Loan", "Global"), desk.PrivilegeDetails.Single(p => p.Name == "prvWritepops_Loan"));
        Assert.All(s.Roles, r => Assert.Equal(r.Privileges, r.PrivilegeDetails?.Select(p => p.Name)));
    }
}