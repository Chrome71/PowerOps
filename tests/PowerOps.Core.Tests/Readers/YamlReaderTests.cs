using PowerOps.Core.Diff;
using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;
using PowerOps.Core.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Readers;

public class YamlReaderTests
{
    private static TempFolder Layout(string managed = "0", bool publisher = true, bool components = true, string listed = "/publishers/demopub")
    {
        var t = new TempFolder().Write("solutions/Demo/solution.yml", $"""
            ImportExportXml:
              SolutionManifest:
                UniqueName: Demo
                Version: 1.2.3.4
                Managed: {managed}
                Publisher:
                  UniqueName: demopub
            """);
        if (publisher)
        {
            t.Write("publishers/demopub/publisher.yml", """
                Publisher:
                  UniqueName: demopub
                  CustomizationPrefix: demo
                """);
        }

        if (components)
        {
            t.Write("solutions/Demo/solutioncomponents.yml", $"""
                SolutionComponents:
                  Component:
                  - '@path': {listed}
                """);
        }

        return t;
    }

    private static string SolutionYml(TempFolder t) => Path.Combine(t.Path, "solutions", "Demo", "solution.yml");

    [Fact]
    public void Two_files_whose_names_differ_only_in_case_are_refused()
    {
        using var t = Layout();
        Assert.SkipWhen(t.IgnoresCase, "this file system ignores case, so the two files cannot both exist");
        t.Write("workflows/A.yml", "a: 1").Write("workflows/a.yml", "a: 1");

        var e = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith(t.Path, e.Message);
        Assert.EndsWith("workflows/a.yml is listed more than once (names are compared without case).", e.Message);
    }

    [Fact]
    public void Inline_managed_one_is_managed()
    {
        using var t = Layout(managed: "1");

        var s = SolutionLoader.Load(SolutionYml(t));

        Assert.True(s.Managed);
        Assert.Equal("Demo", s.UniqueName);
        Assert.Equal("1.2.3.4", s.Version);
        Assert.Equal(new Publisher("demopub", "demo"), s.Publisher);
        Assert.Equal("solutions/Demo/solution.yml", s.ManifestFile);
    }

    [Fact]
    public void One_segment_entry_gives_the_component_folders_below_it()
    {
        using var t = Layout(listed: "/entities").Write("entities/demo_thing/entity.yml", "Entity:\n");

        Assert.Equal(["entities/demo_thing"], SolutionLoader.Load(SolutionYml(t)).SourceFolders);
    }

    [Fact]
    public void Reserved_xml_name_is_an_error_starting_with_the_path()
    {
        using var t = Layout().Write("publishers/demopub/publisher.yml", """
            Publisher:
              '@xmlns': http://www.w3.org/2000/xmlns/
              UniqueName: demopub
            """);

        var e = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Cloud_flow_definition_is_found_and_parsed()
    {
        using var t = Layout(listed: "/modernflows/f1")
            .Write("modernflows/f1/workflow.yml", """
                Workflow:
                  '@WorkflowId': '{00000000-0000-0000-0000-000000000001}'
                  '@Name': Demo flow
                  JsonFileName: /modernflows/f1/flow.json
                  Category: 5
                  StateCode: 1
                """)
            .Write("modernflows/f1/flow.json", """{"properties":{"definition":{}}}""");

        var w = Assert.Single(SolutionLoader.Load(SolutionYml(t)).Workflows);

        Assert.NotNull(w.ClientData);
        Assert.Equal("modernflows/f1/flow.json", w.File);
        Assert.Equal("00000000-0000-0000-0000-000000000001", w.Id);
        Assert.Equal(1, w.StateCode);
    }

    [Fact]
    public void Missing_publisher_names_the_solution_yml()
    {
        using var t = Layout(publisher: false);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith(SolutionYml(t), ex.Message);
    }

    [Fact]
    public void Missing_solutioncomponents_names_the_solution_yml()
    {
        using var t = Layout(components: false);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith(SolutionYml(t), ex.Message);
    }

    [Fact]
    public void Anchors_and_aliases_are_rejected()
    {
        using var t = Layout().Write("solutions/Demo/rootcomponents.yml", """
            RootComponents:
              RootComponent:
              - &first
                '@type': 1
              - *first
            """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith(SolutionYml(t), ex.Message);
        Assert.Contains("anchors", ex.Message);
    }

    [Theory]
    [InlineData("'@a':\n  b: c\n", "YAML key '@a' must have a plain text value.")]
    [InlineData("'#text':\n  b: c\n", "YAML key '#text' must have a plain text value.")]
    [InlineData("? [a, b]\n: c\n", "YAML keys must be plain text.")]
    [InlineData("\"\": x\n", "YAML keys must not be empty.")]
    public void A_key_the_converter_cannot_map_is_refused_with_both_paths_and_the_message_text(string yaml, string message)
    {
        using var t = Layout().Write("solutions/Demo/rootcomponents.yml", yaml);

        var e = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.Equal($"{SolutionYml(t)}: solutions/Demo/rootcomponents.yml: {message}", e.Message);
    }

    [Fact]
    public void Nesting_deeper_than_the_xml_cap_is_rejected()
    {
        var deep = string.Concat(Enumerable.Range(0, 300).Select(i => new string(' ', i) + "a:\n")) + new string(' ', 300) + "b: 1\n";
        using var t = Layout().Write("solutions/Demo/rootcomponents.yml", deep);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith(SolutionYml(t), ex.Message);
        Assert.Contains("deeper", ex.Message);
    }

    private static string Manifest(string name, string publisher) => $"""
        ImportExportXml:
          SolutionManifest:
            UniqueName: {name}
            Version: 1.0.0.0
            Managed: 0
            Publisher:
              UniqueName: {publisher}
        """;

    // Two solutions of one YAML root: a shared connection reference, and a table only B lists.
    private static TempFolder TwoSolutionRoot() => new TempFolder()
        .Write("solutions/A/solution.yml", Manifest("A", "pubA"))
        .Write("solutions/A/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /publishers/pubA\n  - '@path': /connectionreferences/shared\n")
        .Write("solutions/B/solution.yml", Manifest("B", "pubB"))
        .Write("solutions/B/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /publishers/pubB\n  - '@path': /connectionreferences/shared\n  - '@path': /entities/thing\n")
        .Write("publishers/pubA/publisher.yml", "Publisher:\n  UniqueName: pubA\n  CustomizationPrefix: aa\n")
        .Write("publishers/pubB/publisher.yml", "Publisher:\n  UniqueName: pubB\n  CustomizationPrefix: bb\n")
        .Write("connectionreferences/shared/connectionreference.yml", "connectionreference:\n  '@connectionreferencelogicalname': shared\n  connectorid: /providers/Microsoft.PowerApps/apis/shared_x\n")
        .Write("entities/thing/entity.yml", "Entity:\n  Name: thing\n");

    private static string Yml(TempFolder t, string name) => Path.Combine(t.Path, "solutions", name, "solution.yml");

    [Fact]
    public void Solutions_of_one_root_keep_their_own_publisher_and_components()
    {
        using var t = TwoSolutionRoot();
        var context = new LoadContext();

        var a = SolutionLoader.Load(Yml(t, "A"), context);
        var b = SolutionLoader.Load(Yml(t, "B"), context);

        Assert.Equal("aa", a.Publisher.Prefix);
        Assert.Equal("bb", b.Publisher.Prefix);
        Assert.DoesNotContain("entities/thing", a.SourceFolders!);
        Assert.Contains("entities/thing", b.SourceFolders!);
        Assert.Single(a.ConnectionReferences);
        Assert.Single(b.ConnectionReferences);
    }

    [Fact]
    public void A_file_shared_by_solutions_of_one_root_counts_against_the_budget_once()
    {
        using var t = TwoSolutionRoot();
        string[] read =
        [
            "solutions/A/solution.yml", "solutions/A/solutioncomponents.yml", "solutions/B/solution.yml", "solutions/B/solutioncomponents.yml",
            "publishers/pubA/publisher.yml", "publishers/pubB/publisher.yml", "connectionreferences/shared/connectionreference.yml",
            "entities/thing/entity.yml", // B's table, read for its tables since C1
        ];
        var once = read.Sum(r => new FileInfo(Path.Combine(t.Path, Path.Combine(r.Split('/')))).Length);

        var enough = new LoadContext(() => new ReadBudget(once));
        SolutionLoader.Load(Yml(t, "A"), enough);
        SolutionLoader.Load(Yml(t, "B"), enough);

        var tooSmall = new LoadContext(() => new ReadBudget(once - 1));
        SolutionLoader.Load(Yml(t, "A"), tooSmall);
        Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(Yml(t, "B"), tooSmall));
    }

    [Fact]
    public void A_flow_definition_outside_the_listed_entries_is_not_read()
    {
        using var t = Layout(listed: "/modernflows/f1/workflow.yml")
            .Write("modernflows/f1/workflow.yml", """
                Workflow:
                  '@Name': Demo flow
                  JsonFileName: /modernflows/f1/flow.json
                  Category: 5
                """)
            .Write("modernflows/f1/flow.json", """{"properties":{"definition":{}}}""");

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith(SolutionYml(t), ex.Message);
        Assert.Contains("which is missing", ex.Message);
    }

    [Fact]
    public void Run_reports_the_yaml_root_and_names_the_solution_yml_in_errors()
    {
        using var t = TwoSolutionRoot();

        var result = AnalysisResult.Run([t.Path], t.Path);

        Assert.Equal([".", "."], result.Solutions.Select(s => s.Path));
        Assert.Equal(["A", "B"], result.Solutions.Select(s => s.Solution.UniqueName));

        File.Delete(Path.Combine(t.Path, "publishers", "pubB", "publisher.yml"));
        var ex = Assert.Throws<InvalidDataException>(() => AnalysisResult.Run([t.Path], t.Path));
        Assert.StartsWith(Yml(t, "B"), ex.Message);
    }

    [Fact]
    public void A_solution_yml_outside_a_solutions_folder_is_rejected()
    {
        using var t = new TempFolder().Write("other/Demo/solution.yml", "ImportExportXml:\n");
        var path = Path.Combine(t.Path, "other", "Demo", "solution.yml");

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(path));

        Assert.StartsWith(path, ex.Message);
    }

    [Fact]
    public void Reads_the_modern_flow_type_of_the_committed_fixture()
    {
        var path = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml");

        Assert.Equal(0, Assert.Single(SolutionLoader.Load(path).Workflows, w => w.Category == 5).ModernFlowType);
    }

    [Fact]
    public void Reads_the_committed_fixture()
    {
        var path = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v2", "solutions", "PowerOpsSeed", "solution.yml");

        var s = SolutionLoader.Load(path);

        Assert.Equal("PowerOpsSeed", s.UniqueName);
        Assert.Equal(new Publisher("powerops", "pops"), s.Publisher);
        Assert.Equal("solutions/PowerOpsSeed/solution.yml", s.ManifestFile);
        Assert.Collection(
            s.RootComponents,
            c => Assert.Equal(new RootComponent("1", "pops_workitem", null, 0), c),
            c => Assert.Equal(new RootComponent("29", null, "4c8dd007-dfcb-f111-a05c-0022480697a8", 0), c),
            c => Assert.Equal(new RootComponent("300", "pops_workitems_2af60", null, 0), c));
        Assert.Equal(2, s.ConnectionReferences.Count);
        Assert.NotNull(Assert.Single(s.Workflows).ClientData);
        var v = Assert.Single(s.EnvironmentVariables);
        Assert.Equal("pops_DefaultStatus", v.SchemaName);
        Assert.Equal("New", v.DefaultValue);
        Assert.StartsWith("<CanvasApp><Name>pops_workitems_2af60</Name>", Assert.Single(s.CanvasAppTexts));
        Assert.Contains("entities/pops_workitem", s.SourceFolders!);
        Assert.Contains("modernflows/4c8dd007-dfcb-f111-a05c-0022480697a8", s.SourceFolders!);
    }

    private const string SrcDir = "canvasapps/app1/app1_DocumentUri/Src/";

    private static TempFolder CanvasLayout(string appYml = "CanvasApp:\n  Name: app1\n  DisplayName: Contoso Tracker\n") =>
        Layout(listed: "/canvasapps/app1").Write("canvasapps/app1/canvasapp.yml", appYml);

    private static IReadOnlyList<CanvasFormula> Formulas(TempFolder t) => SolutionLoader.Load(SolutionYml(t)).CanvasFormulas;

    [Fact]
    public void Block_scalar_formula_is_read()
    {
        using var t = CanvasLayout().Write(SrcDir + "Screen1.pa.yaml", """
            Screens:
              Screen1:
                Children:
                  - Gallery1:
                      Control: Gallery@2.15.0
                      Properties:
                        Items: |
                          ='Work Items'
            """);

        var f = Assert.Single(Formulas(t));

        Assert.Equal(new CanvasFormula("Contoso Tracker", "Gallery1", "Items", "='Work Items'", SrcDir + "Screen1.pa.yaml", "Screen1") { ControlPath = "Screen1/Gallery1" }, f);
    }

    [Fact]
    public void Nested_control_property_gives_control_and_property()
    {
        using var t = CanvasLayout().Write(SrcDir + "Screen1.pa.yaml", """
            Screens:
              Screen1:
                Properties:
                  OnVisible: =Set(a, 1)
                Children:
                  - Gallery1:
                      Properties:
                        Items: =Table1
                      Children:
                        - Button1:
                            Control: Button@2.2.0
                            Properties:
                              OnSelect: =Launch("https://contoso.sharepoint.com")
            """);

        Assert.Equal(
            [("Screen1", "OnVisible"), ("Gallery1", "Items"), ("Button1", "OnSelect")],
            Formulas(t).Select(f => (f.Control, f.Property)));
    }

    [Fact]
    public void App_and_component_definitions_are_read()
    {
        using var t = CanvasLayout().Write(SrcDir + "App.pa.yaml", """
            App:
              Properties:
                OnStart: =Set(a, 1)
            ComponentDefinitions:
              Header:
                Properties:
                  Text: =Left("x", 1)
                Children:
                  - Label1:
                      Properties:
                        Text: =Parent.Text
            """);

        Assert.Equal(
            [("App", "OnStart"), ("Header", "Text"), ("Label1", "Text")],
            Formulas(t).Select(f => (f.Control, f.Property)));
    }

    [Fact]
    public void A_value_without_a_leading_equals_is_skipped()
    {
        using var t = CanvasLayout().Write(SrcDir + "Screen1.pa.yaml", """
            Screens:
              Screen1:
                Properties:
                  Fill: red
                  Visible: =true
            """);

        Assert.Equal("Visible", Assert.Single(Formulas(t)).Property);
    }

    [Fact]
    public void A_file_without_controls_gives_no_formulas()
    {
        using var t = CanvasLayout().Write(SrcDir + "_EditorState.pa.yaml", "EditorState:\n  ScreensOrder:\n    - Screen1\n");

        Assert.Empty(Formulas(t));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_declared_app_without_yaml_source_is_incomplete_for_diff_and_analysis(bool editorOnly)
    {
        using var t = CanvasLayout("CanvasApp:\n  Name: app_schema\n  DisplayName: App Title\n  DocumentUri: /canvasapps/app1/app1_DocumentUri.msapp\n");
        if (editorOnly)
        {
            t.Write(SrcDir + "_EditorState.pa.yaml", "EditorState: 2\n");
        }

        var path = SolutionYml(t);
        var options = new LoadContext { IncludeStructure = true };
        var missing = SolutionLoader.Load(path, options);
        var result = SolutionDiff.Compare(missing, missing);
        Assert.Empty(result.Changes);
        Assert.False(result.Complete);
        Assert.Equal([new UncomparedEntry("file", "CanvasApps/app_schema (source)", "both", 1)], result.Uncompared);
        Assert.Contains("app_schema", Assert.Single(result.NotCompared));
        var note = Assert.Single(Analyzer.NotChecked(SolutionLoader.Load(path)), n => n.Contains("PO018"));
        Assert.Contains("App Title", note);
        Assert.Contains(SrcDir, note);

        // No formulas is valid when the export does include a readable source file.
        t.Write(SrcDir + "Screen1.pa.yaml", "Screens:\n  Screen1:\n    Children: []\n");
        var complete = SolutionLoader.Load(path, new LoadContext { IncludeStructure = true });
        Assert.True(SolutionDiff.Compare(complete, complete).Complete);
        Assert.DoesNotContain(Analyzer.NotChecked(SolutionLoader.Load(path)), n => n.Contains("PO018"));
        Assert.Equal("old", Assert.Single(SolutionDiff.Compare(missing, complete).Uncompared).Side);
        Assert.Equal("new", Assert.Single(SolutionDiff.Compare(complete, missing).Uncompared).Side);
    }

    [Theory]
    [InlineData("")]
    [InlineData("false")]
    [InlineData("FutureLayout:\n  Screen1: {}")]
    [InlineData("Screens: damaged")]
    [InlineData("Screens:\n  Broken: damaged")]
    public void An_unreadable_screen_keeps_the_other_formulas_and_blocks_completeness(string content)
    {
        using var t = CanvasLayout()
            .Write(SrcDir + "App.pa.yaml", "App:\n  Properties:\n    OnStart: =true\n")
            .Write(SrcDir + "Screen1.pa.yaml", content);
        var path = SolutionYml(t);
        var analyze = SolutionLoader.Load(path);
        Assert.Equal("=true", Assert.Single(analyze.CanvasFormulas).Formula);
        Assert.Contains("Screen1.pa.yaml", Assert.Single(Analyzer.NotChecked(analyze), n => n.Contains("PO018")));
        var diff = SolutionLoader.Load(path, new LoadContext { IncludeStructure = true });
        Assert.Empty(diff.CanvasSourceDigests);
        var result = SolutionDiff.Compare(diff, diff);
        Assert.False(result.Complete);
        Assert.Equal([new UncomparedEntry("file", "CanvasApps/app1 (source)", "both", 1)], result.Uncompared);
    }

    [Fact]
    public void App_name_falls_back_to_name_then_folder()
    {
        const string yml = "Screens:\n  S:\n    Properties:\n      Fill: =red\n";
        using var named = CanvasLayout("CanvasApp:\n  Name: schema_name\n").Write(SrcDir + "S.pa.yaml", yml);
        using var bare = CanvasLayout("CanvasApp:\n  Status: Ready\n").Write(SrcDir + "S.pa.yaml", yml);

        Assert.Equal("schema_name", Assert.Single(Formulas(named)).App);
        Assert.Equal("app1", Assert.Single(Formulas(bare)).App);
    }

    [Fact]
    public void Formulas_are_ordered_by_file_path_then_document_order()
    {
        using var t = CanvasLayout()
            .Write(SrcDir + "b.pa.yaml", "Screens:\n  B:\n    Properties:\n      Z: =1\n      A: =2\n")
            .Write(SrcDir + "Components/a.pa.yaml", "Screens:\n  A:\n    Properties:\n      P: =3\n");

        Assert.Equal(
            [(SrcDir + "Components/a.pa.yaml", "P"), (SrcDir + "b.pa.yaml", "Z"), (SrcDir + "b.pa.yaml", "A")],
            Formulas(t).Select(f => (f.File, f.Property)));
    }

    [Fact]
    public void A_pa_yaml_outside_the_src_folder_is_ignored()
    {
        const string yml = "Screens:\n  S:\n    Properties:\n      Fill: =red\n";
        using var t = CanvasLayout()
            .Write("canvasapps/app1/app1_DocumentUri/Other/S.pa.yaml", yml)
            .Write("canvasapps/app1/S.pa.yaml", yml);

        Assert.Empty(Formulas(t));
    }

    [Fact]
    public void A_pa_yaml_with_an_anchor_names_the_file()
    {
        using var t = CanvasLayout().Write(SrcDir + "S.pa.yaml", "Screens:\n  S:\n    Properties: &p\n      Fill: =red\n");

        var ex = Assert.Throws<InvalidDataException>(() => Formulas(t));

        Assert.StartsWith(SolutionYml(t), ex.Message);
        Assert.Contains(SrcDir + "S.pa.yaml", ex.Message);
    }

    [Fact]
    public void Many_properties_in_a_pa_yaml_are_refused_by_the_node_budget_naming_the_file()
    {
        var many = "App:\n  Properties:\n" + string.Concat(Enumerable.Range(0, 300).Select(i => $"    P{i}: =1\n"));
        using var t = CanvasLayout().Write(SrcDir + "App.pa.yaml", many);
        var yml = SolutionYml(t);

        Assert.Equal(300, SolutionLoader.Load(yml).CanvasFormulas.Count);
        var ex = Assert.Throws<InvalidDataException>(() => YamlReader.Read(yml, new YamlRoot(t.Path, new ReadBudget(maxNodes: 240))));

        Assert.StartsWith(SrcDir + "App.pa.yaml: ", ex.Message);
        Assert.Contains("XML nodes", ex.Message);
    }

    [Fact]
    public void The_xml_layout_has_no_canvas_formulas()
    {
        var path = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed", "v2");

        Assert.Empty(SolutionLoader.Load(path).CanvasFormulas);
    }

    private const string RelationshipYml = """
        EntityRelationship:
          '@Name': demo_Expense_CostCentre_demo_CostCentre
          EntityRelationshipType: OneToMany
          ReferencingEntityName: demo_Expense
          ReferencedEntityName: demo_CostCentre
          EntityRelationshipRoles:
            EntityRelationshipRole:
            - NavigationPropertyName: demo_CostCentre
              RelationshipRoleType: 1
            - NavigationPropertyName: demo_Expense_CostCentre_demo_CostCentre
              RelationshipRoleType: 0
        """;

    private const string RelationshipWithoutRolesYml = """
        EntityRelationship:
          '@Name': business_unit_demo_expense
          EntityRelationshipType: OneToMany
          ReferencingEntityName: demo_Expense
          ReferencedEntityName: BusinessUnit
        """;

    private const string EntityYml = """
        Entity:
          Name: demo_Expense
          EntityInfo:
            entity:
              '@Name': demo_Expense
              EntitySetName: demo_expenses
        """;

    private const string RelationshipFile = "entityrelationships/demo_expense_costcentre/entityrelationship.yml";

    private const string EntityFile = "entities/demo_expense/entity.yml";

    /// <summary>A solution whose components list one relationship and one table.</summary>
    private static TempFolder Relationships(string relationship, string entity = EntityYml) => Layout()
        .Write("solutions/Demo/solutioncomponents.yml", """
            SolutionComponents:
              Component:
              - '@path': /publishers/demopub
              - '@path': /entityrelationships/demo_expense_costcentre
              - '@path': /entities/demo_expense
            """)
        .Write(RelationshipFile, relationship)
        .Write(EntityFile, entity);

    [Fact]
    public void A_relationship_with_a_role_list_and_its_table_give_the_navigation_properties()
    {
        using var t = Relationships(RelationshipYml);

        Assert.Equal(
            [
                new NavigationProperty("demo_CostCentre", "demo_Expense", "demo_expenses"),
                new NavigationProperty("demo_Expense_CostCentre_demo_CostCentre", "demo_CostCentre", null),
            ],
            SolutionLoader.Load(SolutionYml(t)).NavigationProperties);
    }

    [Fact]
    public void A_relationship_outside_the_solutions_components_gives_none()
    {
        using var t = Layout().Write(RelationshipFile, RelationshipYml).Write(EntityFile, EntityYml);

        Assert.Empty(SolutionLoader.Load(SolutionYml(t)).NavigationProperties);
    }

    [Fact]
    public void A_relationship_file_without_its_key_is_skipped()
    {
        using var t = Relationships("Other: 1\n");

        Assert.Empty(SolutionLoader.Load(SolutionYml(t)).NavigationProperties);
    }

    [Fact]
    public void A_table_file_without_its_key_is_skipped()
    {
        using var t = Relationships(RelationshipYml, "Other: 1\n");

        Assert.All(SolutionLoader.Load(SolutionYml(t)).NavigationProperties, n => Assert.Null(n.EntitySet));
        Assert.Equal(2, SolutionLoader.Load(SolutionYml(t)).NavigationProperties.Count);
    }

    [Fact]
    public void A_malformed_relationship_file_is_refused_with_its_path()
    {
        using var t = Relationships("a: [b\n");

        var e = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

        Assert.StartsWith($"{SolutionYml(t)}: {RelationshipFile}: ", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_malformed_table_file_is_refused_with_its_path_whether_or_not_a_relationship_has_roles()
    {
        // Since C1 every table file is read for the solution's tables, so a malformed one is refused even when no relationship needs its entity set.
        using var roles = Relationships(RelationshipYml, "a: [b\n");
        using var none = Relationships(RelationshipWithoutRolesYml, "a: [b\n");

        foreach (var t in new[] { roles, none })
        {
            var e = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));

            Assert.StartsWith($"{SolutionYml(t)}: {EntityFile}: ", e.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_fixture_has_the_launch_formula()
    {
        var path = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v2", "solutions", "PowerOpsSeed", "solution.yml");

        var s = SolutionLoader.Load(path);

        var f = Assert.Single(s.CanvasFormulas, f => f.Property == "OnSelect" && f.Formula.StartsWith("=Launch", StringComparison.Ordinal));
        Assert.Equal("Work Items", f.App);
        Assert.Equal("Button1", f.Control);
        Assert.Equal("=Launch(\"https://contoso.sharepoint.com/sites/ops\")", f.Formula);
        Assert.StartsWith("canvasapps/pops_workitems_2af60/pops_workitems_2af60_DocumentUri/Src/", f.File);
    }

    [Fact]
    public void Duplicate_workflow_id_across_yaml_workflows_throws_InvalidDataException()
    {
        using var t = Layout(components: false)
            .Write("solutions/Demo/solutioncomponents.yml", """
                SolutionComponents:
                  Component:
                  - '@path': /publishers/demopub
                  - '@path': /modernflows/f1/workflow.yml
                  - '@path': /modernflows/f2/workflow.yml
                """)
            .Write("modernflows/f1/workflow.yml", """
                Workflow:
                  '@WorkflowId': '{11111111-1111-1111-1111-111111111111}'
                  '@Name': First
                  Category: 5
                  StateCode: 1
                """)
            .Write("modernflows/f2/workflow.yml", """
                Workflow:
                  '@WorkflowId': '{11111111-1111-1111-1111-111111111111}'
                  '@Name': Second
                  Category: 5
                  StateCode: 0
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicate WorkflowId", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_workflow_ids_across_compact_and_hyphenated_spellings_in_yaml_throw_InvalidDataException()
    {
        using var t = Layout(components: false)
            .Write("solutions/Demo/solutioncomponents.yml", """
                SolutionComponents:
                  Component:
                  - '@path': /publishers/demopub
                  - '@path': /modernflows/f1/workflow.yml
                  - '@path': /modernflows/f2/workflow.yml
                """)
            .Write("modernflows/f1/workflow.yml", """
                Workflow:
                  '@WorkflowId': '11111111111111111111111111111111'
                  '@Name': First
                  Category: 5
                  StateCode: 1
                """)
            .Write("modernflows/f2/workflow.yml", """
                Workflow:
                  '@WorkflowId': '{11111111-1111-1111-1111-111111111111}'
                  '@Name': Second
                  Category: 5
                  StateCode: 0
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicate WorkflowId", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_workflow_ids_across_wrapped_compact_and_hyphenated_spellings_in_yaml_throw_InvalidDataException()
    {
        using var t = Layout(components: false)
            .Write("solutions/Demo/solutioncomponents.yml", """
                SolutionComponents:
                  Component:
                  - '@path': /publishers/demopub
                  - '@path': /modernflows/f1/workflow.yml
                  - '@path': /modernflows/f2/workflow.yml
                """)
            .Write("modernflows/f1/workflow.yml", """
                Workflow:
                  '@WorkflowId': '{11111111111111111111111111111111}'
                  '@Name': First
                  Category: 5
                  StateCode: 1
                """)
            .Write("modernflows/f2/workflow.yml", """
                Workflow:
                  '@WorkflowId': '11111111-1111-1111-1111-111111111111'
                  '@Name': Second
                  Category: 5
                  StateCode: 0
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicate WorkflowId", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Demo", "Changed")]
    [InlineData("Changed", "Demo")]
    public void Duplicate_yaml_mapping_keys_throw_InvalidDataException(string first, string second)
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /publishers/demopub\n")
            .Write("solutions/Demo/solution.yml", $"""
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: {first}
                    UniqueName: {second}
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicate YAML key 'UniqueName'", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_connection_reference_logical_name_across_yaml_files_throws_InvalidDataException()
    {
        using var t = Layout(components: false)
            .Write("solutions/Demo/solutioncomponents.yml", """
                SolutionComponents:
                  Component:
                  - '@path': /publishers/demopub
                  - '@path': /connectionreferences/a/connectionreference.yml
                  - '@path': /connectionreferences/b/connectionreference.yml
                """)
            .Write("connectionreferences/a/connectionreference.yml", """
                connectionreference:
                  '@connectionreferencelogicalname': demo_shared
                  connectorid: /providers/Microsoft.PowerApps/apis/shared_teams
                """)
            .Write("connectionreferences/b/connectionreference.yml", """
                connectionreference:
                  '@connectionreferencelogicalname': DEMO_SHARED
                  connectorid: /providers/Microsoft.PowerApps/apis/shared_sharepointonline
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), ex.Message, StringComparison.Ordinal);
        Assert.Contains("duplicate connectionreference 'DEMO_SHARED'", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[Demo, Changed]", "multiple UniqueName elements")]
    [InlineData("[Changed, Demo]", "multiple UniqueName elements")]
    [InlineData("{first: Demo, last: Changed}", "must be a scalar value")]
    [InlineData("{a: De, b: mo}", "must be a scalar value")]
    [InlineData("[]", "missing UniqueName")]
    [InlineData("\"\"", "empty UniqueName")]
    public void Malformed_or_non_scalar_manifest_uniquename_throws_InvalidDataException(string expr, string expectedText)
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /publishers/demopub\n")
            .Write("solutions/Demo/solution.yml", $"""
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: {expr}
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.StartsWith(SolutionYml(t), ex.Message, StringComparison.Ordinal);
        Assert.Contains(expectedText, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""
        SolutionComponents:
        - Component:
          - '@path': /publishers/demopub
        - Component:
          - '@path': /publishers/demopub
        """)]
    [InlineData("""
        SolutionComponents:
        - Component:
          - '@path': /connectionreferences/cr_a
        - Component:
          - '@path': /connectionreferences/cr_b
        """)]
    public void Duplicate_solution_components_container_throws_InvalidDataException(string yaml)
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("connectionreferences/cr_a/connectionreference.yml", "connectionreference:\n  '@connectionreferencelogicalname': cr_a\n  connectorid: /providers/Microsoft.PowerApps/apis/shared_teams\n")
            .Write("connectionreferences/cr_b/connectionreference.yml", "connectionreference:\n  '@connectionreferencelogicalname': cr_b\n  connectorid: /providers/Microsoft.PowerApps/apis/shared_sharepointonline\n")
            .Write("solutions/Demo/solutioncomponents.yml", yaml)
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.Contains("solutions/Demo/solutioncomponents.yml", ex.Message, StringComparison.Ordinal);
        Assert.Contains("multiple SolutionComponents elements", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("defaultvalue: [hello, 'https://contoso.crm.dynamics.com/api']", "multiple defaultvalue elements")]
    [InlineData("defaultvalue: ['https://contoso.crm.dynamics.com/api', hello]", "multiple defaultvalue elements")]
    [InlineData("type: [100000000, 100000001]", "multiple type elements")]
    [InlineData("isrequired: [0, 1]", "multiple isrequired elements")]
    public void Duplicate_yaml_environment_variable_field_throws_InvalidDataException(string line, string expectedText)
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /environmentvariabledefinitions/demo_var\n")
            .Write("environmentvariabledefinitions/demo_var/environmentvariabledefinition.yml", $"""
                environmentvariabledefinition:
                  '@schemaname': demo_var
                  {line}
                """)
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.Contains("environmentvariabledefinition.yml", ex.Message, StringComparison.Ordinal);
        Assert.Contains(expectedText, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_yaml_environment_variable_value_throws_InvalidDataException()
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /environmentvariabledefinitions/demo_var\n")
            .Write("environmentvariabledefinitions/demo_var/environmentvariabledefinition.yml", "environmentvariabledefinition:\n  '@schemaname': demo_var\n  type: 100000000\n")
            .Write("environmentvariabledefinitions/demo_var/environmentvariablevalues/environmentvariablevalue.yml", "environmentvariablevalue:\n  value: [a, b]\n")
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.Contains("environmentvariablevalue.yml", ex.Message, StringComparison.Ordinal);
        Assert.Contains("multiple value elements", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("---\nImportExportXml:\n  SolutionManifest:\n    UniqueName: Second\n")]
    [InlineData("---\ninvalid: [\n")]
    public void Multiple_or_malformed_trailing_yaml_document_throws_InvalidDataException(string tail)
    {
        using var t = Layout();
        var solPath = SolutionYml(t);
        File.WriteAllText(solPath, File.ReadAllText(solPath) + "\n" + tail);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(solPath));
        Assert.StartsWith(solPath, ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("- path: /publishers/demopub\n")]
    [InlineData("- /publishers/demopub\n")]
    [InlineData("- '@path': \"\"\n")]
    public void Component_row_missing_path_attribute_throws_InvalidDataException(string compRows)
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", $"SolutionComponents:\n  Component:\n  {compRows}")
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.Contains("solutioncomponents.yml", ex.Message, StringComparison.Ordinal);
        Assert.Contains("missing required '@path' attribute", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_empty_yaml_connection_references_throw_InvalidDataException()
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /connectionreferences/cr_a\n  - '@path': /connectionreferences/cr_b\n")
            .Write("connectionreferences/cr_a/connectionreference.yml", "connectionreference:\n  '@connectionreferencelogicalname': \"\"\n  connectorid: /providers/Microsoft.PowerApps/apis/shared_teams\n")
            .Write("connectionreferences/cr_b/connectionreference.yml", "connectionreference:\n  connectorid: /providers/Microsoft.PowerApps/apis/shared_sharepointonline\n")
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.Contains("duplicate connectionreference ''", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_yaml_environment_variable_schemaname_throws_InvalidDataException()
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /environmentvariabledefinitions/ev_a\n  - '@path': /environmentvariabledefinitions/ev_b\n")
            .Write("environmentvariabledefinitions/ev_a/environmentvariabledefinition.yml", "environmentvariabledefinition:\n  '@schemaname': demo_same\n  type: 100000000\n")
            .Write("environmentvariabledefinitions/ev_b/environmentvariabledefinition.yml", "environmentvariabledefinition:\n  '@schemaname': DEMO_SAME\n  type: 100000000\n")
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var ex = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(SolutionYml(t)));
        Assert.Contains("duplicate environmentvariabledefinition", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Self_aliasing_sequence_is_rejected_without_expanding()
    {
        const string yaml = "&a [*a]";

        var convertEx = Assert.Throws<InvalidDataException>(() => YamlXml.Convert(yaml, _ => { }));
        var readEx = Assert.Throws<InvalidDataException>(() => YamlXml.Read(yaml, _ => { }, attributes: false));

        Assert.Contains("anchors", convertEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("aliases", convertEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("anchors", readEx.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("aliases", readEx.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Solutioncomponents_missing_path_is_recorded_for_analyze_and_diff()
    {
        using var t = new TempFolder()
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /canvasapps/demo_missing\n")
            .Write("solutions/Demo/solution.yml", """
                ImportExportXml:
                  SolutionManifest:
                    UniqueName: Demo
                    Version: 1.2.3.4
                    Managed: 0
                    Publisher:
                      UniqueName: demopub
                """);

        var loaded = SolutionLoader.Load(SolutionYml(t), new LoadContext { IncludeStructure = true });

        Assert.Equal(["canvasapps/demo_missing"], loaded.MissingComponentPaths);
        Assert.Contains(loaded.Unread, u => u.Kind == "component" && u.Key == "canvasapps/demo_missing" && u.Reason == "missing-path");
        Assert.Contains(Analyzer.NotChecked(loaded), n => n.Contains("canvasapps/demo_missing", StringComparison.Ordinal) && n.Contains("pac solution pack", StringComparison.Ordinal));
    }
}