using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Readers;

public class XmlUnpackReaderTests
{
    private static Solution Read(TempFolder t) => XmlUnpackReader.Read(t.Path);

    [Fact]
    public void Two_files_whose_names_differ_only_in_case_are_refused()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest());
        Assert.SkipWhen(t.IgnoresCase, "this file system ignores case, so the two files cannot both exist");
        t.Write("Workflows/A.data.xml", "<a/>").Write("Workflows/a.data.xml", "<a/>");

        var e = Assert.Throws<InvalidDataException>(() => Read(t));

        Assert.Equal("Workflows/A.data.xml: Workflows/a.data.xml is listed more than once (names are compared without case).", e.Message);
    }

    [Fact]
    public void A_backslash_in_a_file_name_is_part_of_the_name_on_Linux()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "a backslash separates folders on Windows");
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Workflows\\a.data.xml", "<a/>");

        var s = Read(t);

        Assert.Empty(s.Workflows);
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    [InlineData("2", false)]
    public void Reads_publisher_version_and_managed(string managed, bool expected)
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest(managed: managed));

        var s = Read(t);

        Assert.Equal("Demo", s.UniqueName);
        Assert.Equal("1.2.3.4", s.Version);
        Assert.Equal(expected, s.Managed);
        Assert.Equal(new Publisher("demopub", "demo"), s.Publisher);
        Assert.Equal("Other/Solution.xml", s.ManifestFile);
    }

    [Fact]
    public void Reads_root_components_with_normalized_ids()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest(inner: """
            <RootComponents>
              <RootComponent type="1" schemaName="demo_thing" behavior="0" />
              <RootComponent type="29" id="{ABC-DEF}" behavior="2" />
              <RootComponent type="60" schemaName="demo_form" behavior="x" />
            </RootComponents>
            """));

        var s = Read(t);

        Assert.Equal(
            [new RootComponent("1", "demo_thing", null, 0), new RootComponent("29", null, "abc-def", 2), new RootComponent("60", "demo_form", null)],
            s.RootComponents);
    }

    [Fact]
    public void Reads_missing_dependencies_with_and_without_solution()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest(inner: """
            <MissingDependencies>
              <MissingDependency>
                <Required type="1" schemaName="core_app" displayName="App" solution="Core (1.0)" />
                <Dependent type="29" displayName="Flow" id="{AA-BB}" />
              </MissingDependency>
              <MissingDependency>
                <Required type="connectionreference" displayName="core_conn" id.connectionreferencelogicalname="core_conn" />
                <Dependent type="connectionreference" displayName="x" id.connectionreferencelogicalname="x" />
              </MissingDependency>
            </MissingDependencies>
            """));

        var deps = Read(t).MissingDependencies;

        Assert.Equal(2, deps.Count);
        Assert.Equal(new DependencyNode("1", "core_app", null, "App", "Core (1.0)"), deps[0].Required);
        Assert.Equal(new DependencyNode("29", null, "aa-bb", "Flow", null), deps[0].Dependent);
        Assert.Equal(new DependencyNode("connectionreference", "core_conn", null, "core_conn", null), deps[1].Required);
        Assert.Null(deps[1].Required.Solution);
    }

    [Fact]
    public void Reads_connection_references()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Other/Customizations.xml", SolutionXml.Customizations("""
                <connectionreferences>
                  <connectionreference connectionreferencelogicalname="demo_conn">
                    <connectorid>/providers/Microsoft.PowerApps/apis/shared_office365</connectorid>
                  </connectionreference>
                  <connectionreference connectionreferencelogicalname="demo_bare" />
                </connectionreferences>
                """));

        var refs = Read(t).ConnectionReferences;

        Assert.Equal(
            [
                new ConnectionReference("demo_conn", "/providers/Microsoft.PowerApps/apis/shared_office365", "Other/Customizations.xml"),
                new ConnectionReference("demo_bare", null, "Other/Customizations.xml"),
            ],
            refs);
    }

    [Fact]
    public void Reads_environment_variable_with_default_required_flag_and_no_value()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("environmentvariabledefinitions/demo_A/environmentvariabledefinition.xml", """
                <environmentvariabledefinition schemaname="demo_A">
                  <defaultvalue>hello</defaultvalue><isrequired>1</isrequired><type>100000000</type>
                </environmentvariabledefinition>
                """)
            .Write("environmentvariabledefinitions/demo_B/environmentvariabledefinition.xml", """
                <environmentvariabledefinition schemaname="demo_B"><isrequired>0</isrequired></environmentvariabledefinition>
                """);

        var vars = Read(t).EnvironmentVariables;

        Assert.Equal(2, vars.Count);
        var a = Assert.Single(vars, v => v.SchemaName == "demo_A");
        Assert.True(a.IsRequired);
        Assert.Equal("hello", a.DefaultValue);
        Assert.Equal("100000000", a.Type);
        Assert.Null(a.CurrentValue);
        Assert.Null(a.ValuesFile);
        Assert.Equal("environmentvariabledefinitions/demo_A/environmentvariabledefinition.xml", a.File);
        var b = Assert.Single(vars, v => v.SchemaName == "demo_B");
        Assert.False(b.IsRequired);
        Assert.Null(b.DefaultValue);
    }

    [Fact]
    public void Reads_environment_variable_value_from_json_with_bom_and_crlf()
    {
        var json = "{\r\n  \"environmentvariablevalues\": {\r\n    \"environmentvariablevalue\": {\r\n      \"value\": \"current\"\r\n    }\r\n  }\r\n}";
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("environmentvariabledefinitions/demo_A/environmentvariabledefinition.xml",
                "<environmentvariabledefinition schemaname=\"demo_A\">\r\n  <defaultvalue>d</defaultvalue>\r\n</environmentvariabledefinition>", bom: true)
            .Write("environmentvariabledefinitions/demo_A/environmentvariablevalues.json", json, bom: true);

        var v = Assert.Single(Read(t).EnvironmentVariables);

        Assert.Equal("d", v.DefaultValue);
        Assert.Equal("current", v.CurrentValue);
        Assert.Equal("environmentvariabledefinitions/demo_A/environmentvariablevalues.json", v.ValuesFile);
    }

    [Fact]
    public void Reads_workflows_with_state_category_and_client_data()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Flow-AA.json.data.xml", """
                <Workflow WorkflowId="{AA-11}" Name="My flow">
                  <JsonFileName>/Workflows/Flow-AA.json</JsonFileName>
                  <Category>5</Category><StateCode>0</StateCode>
                </Workflow>
                """, bom: true)
            .Write("Workflows/Flow-AA.json", "{\"properties\":{}}", bom: true)
            .Write("Workflows/Classic.xaml.data.xml", """
                <Workflow WorkflowId="{BB-22}" Name="Classic"><Category>0</Category></Workflow>
                """);

        var wfs = Read(t).Workflows;

        var flow = Assert.Single(wfs, w => w.Id == "aa-11");
        Assert.Equal("My flow", flow.Name);
        Assert.Equal(5, flow.Category);
        Assert.Equal(0, flow.StateCode);
        Assert.Equal("Workflows/Flow-AA.json", flow.File);
        Assert.Equal("{\"properties\":{}}", flow.ClientData);
        var classic = Assert.Single(wfs, w => w.Id == "bb-22");
        Assert.Null(classic.StateCode);
        Assert.Null(classic.ClientData);
    }

    [Fact]
    public void Reads_the_primary_entity_of_a_workflow_and_none_is_null()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Rule-AA.xaml.data.xml", "<Workflow WorkflowId=\"{AA-11}\" Name=\"Rule\"><Category>2</Category><PrimaryEntity>account</PrimaryEntity></Workflow>")
            .Write("Workflows/Flow-BB.json.data.xml", "<Workflow WorkflowId=\"{BB-22}\" Name=\"Flow\"><Category>5</Category><PrimaryEntity>none</PrimaryEntity></Workflow>")
            .Write("Workflows/Empty-CC.xaml.data.xml", "<Workflow WorkflowId=\"{CC-33}\" Name=\"Empty\"><Category>2</Category><PrimaryEntity> </PrimaryEntity></Workflow>")
            .Write("Workflows/Missing-DD.xaml.data.xml", "<Workflow WorkflowId=\"{DD-44}\" Name=\"Missing\"><Category>2</Category></Workflow>");

        var wfs = Read(t).Workflows;

        Assert.Equal("account", Assert.Single(wfs, w => w.Id == "aa-11").PrimaryEntity);
        Assert.All(wfs.Where(w => w.Id != "aa-11"), w => Assert.Null(w.PrimaryEntity));
    }

    [Fact]
    public void Reads_the_modern_flow_type_of_a_workflow_and_an_absent_one_is_null()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Zero-AA.json.data.xml", "<Workflow WorkflowId=\"{AA-11}\" Name=\"Zero\"><Category>5</Category><ModernFlowType>0</ModernFlowType></Workflow>")
            .Write("Workflows/One-BB.json.data.xml", "<Workflow WorkflowId=\"{BB-22}\" Name=\"One\"><Category>5</Category><ModernFlowType>1</ModernFlowType></Workflow>")
            .Write("Workflows/Absent-CC.json.data.xml", "<Workflow WorkflowId=\"{CC-33}\" Name=\"Absent\"><Category>5</Category></Workflow>");

        var wfs = Read(t).Workflows;

        Assert.Equal(0, Assert.Single(wfs, w => w.Id == "aa-11").ModernFlowType);
        Assert.Equal(1, Assert.Single(wfs, w => w.Id == "bb-22").ModernFlowType);
        Assert.Null(Assert.Single(wfs, w => w.Id == "cc-33").ModernFlowType);
    }

    [Theory]
    [InlineData("<ModernFlowType>unknown</ModernFlowType>")]
    [InlineData("<ModernFlowType/>")]
    [InlineData("<ModernFlowType>  </ModernFlowType>")]
    public void Non_integer_modern_flow_type_throws_InvalidDataException(string mftXml)
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Bad-DD.json.data.xml", "<Workflow WorkflowId=\"{DD-44}\" Name=\"Bad\"><Category>5</Category>" + mftXml + "</Workflow>");

        var e = Assert.Throws<InvalidDataException>(() => Read(t));
        Assert.Contains("ModernFlowType", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Category>0</Category><Category>5</Category>", "Category")]
    [InlineData("<Category>5</Category><Category>0</Category>", "Category")]
    [InlineData("<Category>5</Category><ModernFlowType>0</ModernFlowType><ModernFlowType>1</ModernFlowType>", "ModernFlowType")]
    [InlineData("<Category>5</Category><JsonFileName>/Workflows/A.json</JsonFileName><JsonFileName>/Workflows/B.json</JsonFileName>", "JsonFileName")]
    [InlineData("<Category>5</Category><StateCode>0</StateCode><StateCode>1</StateCode>", "StateCode")]
    [InlineData("<Category>5</Category><StateCode>1</StateCode><StateCode>0</StateCode>", "StateCode")]
    public void Duplicate_workflow_metadata_elements_throw_InvalidDataException(string elementsXml, string expectedField)
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Dup-EE.json.data.xml", "<Workflow WorkflowId=\"{EE-55}\" Name=\"DupWf\">" + elementsXml + "</Workflow>");

        var e = Assert.Throws<InvalidDataException>(() => Read(t));
        Assert.Contains("DupWf", e.Message, StringComparison.Ordinal);
        Assert.Contains(expectedField, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_customizations_containers_or_duplicate_workflow_ids_throw_InvalidDataException()
    {
        using var dupWorkflows = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Other/Customizations.xml", "<ImportExportXml><Workflows><Workflow WorkflowId=\"{AA-11}\" Name=\"W0\"><Category>0</Category><StateCode>1</StateCode></Workflow></Workflows><Workflows><Workflow WorkflowId=\"{BB-22}\" Name=\"W5\"><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
        var e1 = Assert.Throws<InvalidDataException>(() => Read(dupWorkflows));
        Assert.Contains("multiple Workflows elements", e1.Message, StringComparison.Ordinal);

        using var dupCanvas = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Other/Customizations.xml", "<ImportExportXml><CanvasApps/><CanvasApps/></ImportExportXml>");
        var e2 = Assert.Throws<InvalidDataException>(() => Read(dupCanvas));
        Assert.Contains("multiple CanvasApps elements", e2.Message, StringComparison.Ordinal);

        using var dupIds = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/A.json.data.xml", "<Workflow WorkflowId=\"{EE-55}\" Name=\"One\"><Category>5</Category><StateCode>1</StateCode></Workflow>")
            .Write("Other/Customizations.xml", "<ImportExportXml><Workflows><Workflow WorkflowId=\"{EE-55}\" Name=\"Two\"><Category>0</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
        var e3 = Assert.Throws<InvalidDataException>(() => Read(dupIds));
        Assert.Contains("duplicate WorkflowId", e3.Message, StringComparison.Ordinal);

        const string hyphenated = "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee";
        const string compact = "aaaaaaaabbbb4ccc8dddeeeeeeeeeeee";
        const string wrappedCompact = "{" + compact + "}";
        foreach (var variant in new[] { compact, wrappedCompact })
        {
            foreach (var (first, second) in new[] { (hyphenated, variant), (variant, hyphenated) })
            {
                using var compactVsHyphen = new TempFolder()
                    .Write("Other/Solution.xml", SolutionXml.Manifest())
                    .Write("Other/Customizations.xml", $"<ImportExportXml><Workflows><Workflow WorkflowId=\"{first}\" Name=\"One\"><Category>5</Category><StateCode>1</StateCode></Workflow><Workflow WorkflowId=\"{second}\" Name=\"Two\"><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
                var e4 = Assert.Throws<InvalidDataException>(() => Read(compactVsHyphen));
                Assert.Contains("duplicate WorkflowId", e4.Message, StringComparison.Ordinal);
            }

            using var singleVariant = new TempFolder()
                .Write("Other/Solution.xml", SolutionXml.Manifest())
                .Write("Other/Customizations.xml", $"<ImportExportXml><Workflows><Workflow WorkflowId=\"{variant}\" Name=\"One\"><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            Assert.Equal(hyphenated, Assert.Single(Read(singleVariant).Workflows).Id);
        }
    }

    [Fact]
    public void Reads_canvas_app_metadata_text()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("CanvasApps/app_1.meta.xml", "<CanvasApp><Name>app_1</Name></CanvasApp>");

        Assert.Contains("app_1", Assert.Single(Read(t).CanvasAppTexts));
    }

    [Fact]
    public void Missing_optional_files_give_empty_lists()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest());

        var s = Read(t);

        Assert.Empty(s.RootComponents);
        Assert.Empty(s.MissingDependencies);
        Assert.Empty(s.ConnectionReferences);
        Assert.Empty(s.EnvironmentVariables);
        Assert.Empty(s.Workflows);
        Assert.Empty(s.CanvasAppTexts);
    }

    [Fact]
    public void Malformed_manifest_throws_InvalidDataException_naming_the_file()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", "<ImportExportXml><oops>");

        var ex = Assert.Throws<InvalidDataException>(() => Read(t));

        Assert.Contains("Other/Solution.xml", ex.Message);
    }

    [Fact]
    public void Folder_without_manifest_throws_InvalidDataException()
    {
        using var t = new TempFolder();

        Assert.Throws<InvalidDataException>(() => Read(t));
    }

    [Fact]
    public void Malformed_environment_values_json_throws_InvalidDataException()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("environmentvariabledefinitions/demo_A/environmentvariabledefinition.xml", "<environmentvariabledefinition schemaname=\"demo_A\" />")
            .Write("environmentvariabledefinitions/demo_A/environmentvariablevalues.json", "{ nope");

        var ex = Assert.Throws<InvalidDataException>(() => Read(t));

        Assert.Contains("environmentvariablevalues.json", ex.Message);
    }

    [Fact]
    public void Doctype_in_solution_xml_is_rejected()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", ZipReaderTests.Xxe);

        Assert.Throws<InvalidDataException>(() => Read(t));
    }

    [Fact]
    public void File_over_the_size_cap_throws_InvalidDataException()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", "<ImportExportXml>" + new string(' ', 51 * 1024 * 1024) + "</ImportExportXml>");

        Assert.Throws<InvalidDataException>(() => Read(t));
    }

    [Fact]
    public void Solution_over_the_total_budget_throws_InvalidDataException()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Other/Customizations.xml", SolutionXml.Customizations(new string(' ', 2000)));

        var ex = Assert.Throws<InvalidDataException>(() => XmlUnpackReader.Read(t.Path, new ReadBudget(maxTotalBytes: 1500)));

        Assert.Contains("Customizations.xml", ex.Message);
    }

    [Fact]
    public void Symlinked_files_are_not_read()
    {
        using var outside = new TempFolder().Write("def.xml", "<environmentvariabledefinition schemaname=\"evil_A\" />");
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest());
        Directory.CreateDirectory(Path.Combine(t.Path, "environmentvariabledefinitions", "evil_A"));
        if (!TrySymlink(Path.Combine(t.Path, "environmentvariabledefinitions", "evil_A", "environmentvariabledefinition.xml"), Path.Combine(outside.Path, "def.xml")))
        {
            Assert.Skip("Symbolic links are not available here.");
        }

        Assert.Empty(Read(t).EnvironmentVariables);
    }

    internal static bool TrySymlink(string link, string target)
    {
        try
        {
            if (Directory.Exists(target))
            {
                Directory.CreateSymbolicLink(link, target);
            }
            else
            {
                File.CreateSymbolicLink(link, target);
            }

            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    [Fact]
    public void Workflow_json_name_is_matched_with_backslashes_and_case_and_reports_the_actual_file()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Flow-AA.json.data.xml", """
                <Workflow WorkflowId="{AA-11}" Name="F"><JsonFileName>\workflows\flow-aa.json</JsonFileName><Category>5</Category></Workflow>
                """)
            .Write("Workflows/Flow-AA.json", "{}");

        var w = Assert.Single(Read(t).Workflows);

        Assert.Equal("Workflows/Flow-AA.json", w.File);
        Assert.Equal("{}", w.ClientData);
    }

    [Fact]
    public void Cloud_flow_with_missing_json_file_throws_InvalidDataException_naming_it()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Flow-AA.json.data.xml", """
                <Workflow WorkflowId="{AA-11}" Name="F"><JsonFileName>/Workflows/Flow-AA.json</JsonFileName><Category>5</Category></Workflow>
                """);

        var ex = Assert.Throws<InvalidDataException>(() => Read(t));

        Assert.Contains("Workflows/Flow-AA.json", ex.Message);
    }

    [Fact]
    public void Deeply_nested_xml_throws_InvalidDataException_naming_the_file()
    {
        var nested = string.Concat(Enumerable.Repeat("<a>", 1000)) + string.Concat(Enumerable.Repeat("</a>", 1000));
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Other/Customizations.xml", $"<ImportExportXml>{nested}</ImportExportXml>");

        var ex = Assert.Throws<InvalidDataException>(() => Read(t));

        Assert.StartsWith("Other/Customizations.xml: ", ex.Message);
        Assert.Contains("nested", ex.Message);
    }

    private static TempFolder WithRelationships(string relationships, string relationshipFile = "Other/Relationships/demo_CostCentre.xml") => new TempFolder()
        .Write("Other/Solution.xml", SolutionXml.Manifest())
        .Write(relationshipFile, $"<EntityRelationships>{relationships}</EntityRelationships>");

    [Fact]
    public void Reads_the_navigation_properties_of_one_to_many_relationship_roles_with_their_tables_entity_sets()
    {
        // The table name differs in case from the relationship's, as matching ignores case.
        using var t = WithRelationships(SolutionXml.Relationships).Write("Entities/demo_Expense/Entity.xml", SolutionXml.Entity("demo_expense", "demo_expenses"));

        Assert.Equal(
            [
                new NavigationProperty("demo_CostCentre", "demo_Expense", "demo_expenses"),
                new NavigationProperty("demo_Expense_CostCentre_demo_CostCentre", "demo_CostCentre", null),
            ],
            Read(t).NavigationProperties);
    }

    [Fact]
    public void The_relationships_list_file_alone_gives_no_navigation_properties()
    {
        using var t = WithRelationships(SolutionXml.Relationships, "Other/Relationships.xml");

        Assert.Empty(Read(t).NavigationProperties);
    }

    [Fact]
    public void A_malformed_relationship_file_is_refused_with_its_path()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Other/Relationships/x.xml", "<EntityRelationships>");

        Assert.StartsWith("Other/Relationships/x.xml: ", Assert.Throws<InvalidDataException>(() => Read(t)).Message);
    }

    [Fact]
    public void A_malformed_entity_file_is_refused_with_its_path_whether_or_not_a_relationship_has_roles()
    {
        // Since C1 every table file is read for the solution's tables, so a malformed one is refused even when no relationship needs its entity set.
        const string Path = "Entities/demo_Expense/Entity.xml";
        using var roles = WithRelationships(SolutionXml.Relationships).Write(Path, "<Entity><Name>");
        using var none = WithRelationships(SolutionXml.RelationshipWithoutRoles).Write(Path, "<Entity><Name>");

        Assert.StartsWith(Path + ": ", Assert.Throws<InvalidDataException>(() => Read(roles)).Message);
        Assert.StartsWith(Path + ": ", Assert.Throws<InvalidDataException>(() => Read(none)).Message);
    }

    private static string Fixture(string name) => Path.Combine(Golden.RepoRoot, "tests", "fixtures", name);

    [Fact]
    public void Fixture_alm_makers_env_var_default_and_current_value()
    {
        var s = XmlUnpackReader.Read(Fixture("alm-makers"));

        var v = Assert.Single(s.EnvironmentVariables, e => e.SchemaName == "cat_DependentEnvironmentUrl");
        Assert.Equal("https://githubdevops.crm.dynamics.com/", v.DefaultValue);
        Assert.Equal("https://githubdevops.crm.dynamics.com/", v.CurrentValue);
        Assert.Equal("environmentvariabledefinitions/cat_DependentEnvironmentUrl/environmentvariablevalues.json", v.ValuesFile);
        Assert.Equal("cat", s.Publisher.Prefix);
    }

    [Theory]
    [InlineData("""{"environmentvariablevalues":{"environmentvariablevalue":{"value":"x","value":""}}}""")]
    [InlineData("""{"environmentvariablevalues":{"environmentvariablevalue":[{"value":"x"},{"value":""}]}}""")]
    public void Ambiguous_environment_values_json_throws_InvalidDataException(string json)
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("environmentvariabledefinitions/demo_A/environmentvariabledefinition.xml", "<environmentvariabledefinition schemaname=\"demo_A\" />")
            .Write("environmentvariabledefinitions/demo_A/environmentvariablevalues.json", json);

        var ex = Assert.Throws<InvalidDataException>(() => Read(t));
        Assert.StartsWith("environmentvariabledefinitions/demo_A/environmentvariablevalues.json: ", ex.Message, StringComparison.Ordinal);
    }
}