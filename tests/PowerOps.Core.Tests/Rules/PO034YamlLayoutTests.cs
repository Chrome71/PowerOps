using PowerOps.Core.Rules;
using PowerOps.Core.Tests.Readers;

using static PowerOps.Core.Tests.Readers.C1Layouts;

namespace PowerOps.Core.Tests.Rules;

/// <summary>C1 (M3): the YAML layout reads roles but not its canvas apps' CdsDependencies or its agents, so PO034 must give a note, never a finding, when a YAML solution holds either.</summary>
public class PO034YamlLayoutTests
{
    private const string RoleYml = """
        Role:
          '@id': '{ABCDEF01-0000-0000-0000-00000000000A}'
          '@name': Desk
          RolePrivileges:
            RolePrivilege:
            - '@name': prvCreatedemo_Thing
              '@level': Global
            - '@name': prvWritedemo_Thing
              '@level': Global
        """;

    // As canvasapp.yml writes it: the app uses demo_thing, which is what PowerOps doesn't read here.
    private const string CanvasYml = """
        CanvasApp:
          Name: demo_app
          DisplayName: Desk app
          CdsDependencies: '{"cdsdependencies":[{"logicalname":"demo_thing","componenttype":1}]}'
        """;

    private static readonly PO034RoleWritesUnusedTable Rule = new();

    private static string Note(string reason) =>
        $"PO034 not checked for role 'Desk': 1 of the tables it can create or write are used by no component PowerOps reads, and the solution holds {reason}, whose table use isn't read.";

    [Fact]
    public void A_yaml_role_writing_a_table_that_only_a_canvas_app_uses_gives_a_note_and_no_finding()
    {
        using var t = Yaml("/roles/desk", "/canvasapps/demo_app").Write("roles/desk/role.yml", RoleYml).Write("canvasapps/demo_app/canvasapp.yml", CanvasYml);

        var s = ReadYaml(t);

        Assert.Single(s.CanvasAppTexts);
        Assert.Empty(s.CanvasApps);
        Assert.Empty(Rule.Evaluate(s));
        Assert.Equal([Note("a canvas app of the YAML layout")], Rule.NotChecked(s));
    }

    [Fact]
    public void A_yaml_role_writing_a_table_in_a_solution_with_an_agent_folder_gives_a_note_and_no_finding()
    {
        using var t = Yaml("/roles/desk", "/bots/demo_agent").Write("roles/desk/role.yml", RoleYml).Write("bots/demo_agent/bot.yml", "bot:\n  '@schemaname': demo_agent\n");

        var s = ReadYaml(t);

        Assert.Empty(Rule.Evaluate(s));
        Assert.Equal([Note("the YAML agent folder 'bots/demo_agent'")], Rule.NotChecked(s));
    }

    // M3: a canvas app root component and its `Src/*.pa.yaml`, but no canvasapp.yml, so CanvasAppTexts and CanvasApps are both empty.
    private const string CanvasRootYml = """
        RootComponents:
          RootComponent:
          - '@type': 300
            '@schemaName': demo_app
            '@behavior': 0
        """;

    [Fact]
    public void A_yaml_role_writing_a_table_in_a_solution_with_a_canvas_root_component_and_no_canvasapp_yml_gives_a_note_and_no_finding()
    {
        using var t = Yaml("/roles/desk", "/canvasapps/demo_app")
            .Write("roles/desk/role.yml", RoleYml)
            .Write("solutions/Demo/rootcomponents.yml", CanvasRootYml)
            .Write("canvasapps/demo_app/demo_app_DocumentUri/Src/App.pa.yaml", "App:\n  Properties:\n    OnStart: =Patch(demo_thing, Defaults(demo_thing), {})\n");

        var s = ReadYaml(t);

        Assert.Equal("300", Assert.Single(s.RootComponents).Type);
        Assert.Empty(s.CanvasAppTexts);
        Assert.Empty(s.CanvasApps);
        Assert.Empty(Rule.Evaluate(s));
        Assert.Equal([Note("a canvas app of the YAML layout")], Rule.NotChecked(s));
    }

    [Fact]
    public void A_yaml_role_writing_a_table_in_a_solution_with_only_a_canvas_root_component_gives_a_note_and_no_finding()
    {
        using var t = Yaml("/roles/desk").Write("roles/desk/role.yml", RoleYml).Write("solutions/Demo/rootcomponents.yml", CanvasRootYml);

        var s = ReadYaml(t);

        Assert.Empty(Rule.Evaluate(s));
        Assert.Equal([Note("a canvas app of the YAML layout")], Rule.NotChecked(s));
    }

    [Fact]
    public void An_xml_solution_with_a_canvas_root_component_and_a_readable_canvas_app_is_judged_as_before()
    {
        using var t = Xml()
            .Write("Other/Solution.xml", SolutionXml.Manifest(inner: """<RootComponents><RootComponent type="300" schemaName="demo_app" behavior="0" /></RootComponents>"""))
            .Write("Roles/Desk.xml", """<Role id="{ABCDEF01-0000-0000-0000-00000000000A}" name="Desk"><RolePrivileges><RolePrivilege name="prvCreatedemo_Other" level="Global" /></RolePrivileges></Role>""")
            .Write("CanvasApps/demo_app.meta.xml", """<CanvasApp><Name>demo_app</Name><CdsDependencies>{"cdsdependencies":[{"logicalname":"demo_thing","componenttype":1}]}</CdsDependencies></CanvasApp>""");

        var s = ReadFolder(t);

        Assert.Contains(s.RootComponents, c => c.Type == "300");
        Assert.Contains("has Create on 'demo_Other'", Assert.Single(Rule.Evaluate(s)).Message);
        Assert.Empty(Rule.NotChecked(s));
    }

    [Fact]
    public void A_yaml_role_writing_a_table_nothing_uses_in_a_solution_without_apps_or_agents_still_gives_the_finding()
    {
        using var t = Yaml("/roles/desk").Write("roles/desk/role.yml", RoleYml);

        var s = ReadYaml(t);

        var f = Assert.Single(Rule.Evaluate(s));
        Assert.Equal(("Desk", "roles/desk/role.yml"), (f.Component, f.File));
        Assert.Contains("has Create and Write on 'demo_Thing'", f.Message);
        Assert.Empty(Rule.NotChecked(s));
    }

    [Fact]
    public void An_xml_solution_with_a_readable_canvas_app_is_judged_as_before()
    {
        using var t = Xml()
            .Write("Roles/Desk.xml", """<Role id="{ABCDEF01-0000-0000-0000-00000000000A}" name="Desk"><RolePrivileges><RolePrivilege name="prvCreatedemo_Other" level="Global" /></RolePrivileges></Role>""")
            .Write("CanvasApps/demo_app.meta.xml", """<CanvasApp><Name>demo_app</Name><CdsDependencies>{"cdsdependencies":[{"logicalname":"demo_thing","componenttype":1}]}</CdsDependencies></CanvasApp>""");

        var s = ReadFolder(t);

        Assert.Contains("has Create on 'demo_Other'", Assert.Single(Rule.Evaluate(s)).Message);
        Assert.Empty(Rule.NotChecked(s));
    }
}