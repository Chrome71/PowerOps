using System.IO.Compression;
using System.Text;

using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Readers;

public class ZipReaderTests
{
    private static string Fixture(string name) => Path.Combine(Golden.RepoRoot, "tests", "fixtures", "zips", name);

    private static TempFolder Zip(out string zipPath, params (string Name, string Content)[] entries)
    {
        var t = new TempFolder();
        zipPath = System.IO.Path.Combine(t.Path, "test.zip");
        using var fs = File.Create(zipPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var w = zip.CreateEntry(name).Open();
            w.Write(Encoding.UTF8.GetBytes(content));
        }

        return t;
    }

    [Fact]
    public void Fixture_unmanaged_column_level_security()
    {
        var s = ZipReader.Read(Fixture("ColumnLevelSecuritySampleSolution.zip"));

        Assert.Equal("ColumnLevelSecuritySampleSolution", s.UniqueName);
        Assert.Equal("1.0.0.0", s.Version);
        Assert.False(s.Managed);
        Assert.Equal(new Publisher("ColumnLevelSecuritySamplePublisher", "sample"), s.Publisher);
        Assert.Equal("solution.xml", s.ManifestFile);
        Assert.Equal(3, s.RootComponents.Count);
    }

    [Fact]
    public void Fixture_contoso_has_default_publisher_connection_reference_and_env_var_value()
    {
        var s = ZipReader.Read(Fixture("Contoso_sample_1_0_0_1_managed.zip"));

        Assert.Equal("Contoso_sample", s.UniqueName);
        Assert.True(s.Managed);
        Assert.Equal("DefaultPublisherorg8a403877", s.Publisher.UniqueName);
        Assert.Equal("new", s.Publisher.Prefix);
        Assert.Equal("new_D365connection", Assert.Single(s.ConnectionReferences).LogicalName);
        var v = Assert.Single(s.EnvironmentVariables);
        Assert.Equal("new_ContosoURL", v.SchemaName);
        Assert.Equal("https://contoso.com", v.CurrentValue);
        Assert.Null(v.DefaultValue);
    }

    [Fact]
    public void Reads_workflows_from_customizations_with_backslash_entry_names()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations("""
                <Workflows>
                  <Workflow WorkflowId="{AA-11}" Name="Flow">
                    <JsonFileName>/Workflows/Flow-AA.json</JsonFileName><Category>5</Category><StateCode>1</StateCode>
                  </Workflow>
                </Workflows>
                """)),
            ("Workflows\\Flow-AA.json", "{}"));

        var w = Assert.Single(ZipReader.Read(zip).Workflows);

        Assert.Equal("aa-11", w.Id);
        Assert.Equal(1, w.StateCode);
        Assert.Equal("Workflows/Flow-AA.json", w.File);
        Assert.Equal("{}", w.ClientData);
    }

    [Fact]
    public void Reads_the_primary_entity_of_a_workflow_in_customizations_and_none_is_null()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations("""
                <Workflows>
                  <Workflow WorkflowId="{AA-11}" Name="Rule"><Category>2</Category><PrimaryEntity>account</PrimaryEntity></Workflow>
                  <Workflow WorkflowId="{BB-22}" Name="Flow"><Category>5</Category><PrimaryEntity>none</PrimaryEntity></Workflow>
                </Workflows>
                """)));

        var wfs = ZipReader.Read(zip).Workflows;

        Assert.Equal("account", Assert.Single(wfs, w => w.Id == "aa-11").PrimaryEntity);
        Assert.Null(Assert.Single(wfs, w => w.Id == "bb-22").PrimaryEntity);
    }

    [Theory]
    [InlineData("../evil/environmentvariabledefinitions/evil_A/environmentvariabledefinition.xml", "'..' segment")]
    [InlineData("a/../../environmentvariabledefinitions/evil_B/environmentvariabledefinition.xml", "'..' segment")]
    [InlineData("/environmentvariabledefinitions/evil_C/environmentvariabledefinition.xml", "rooted path")]
    [InlineData("\\environmentvariabledefinitions/evil_C/environmentvariabledefinition.xml", "rooted path")]
    [InlineData("C:/environmentvariabledefinitions/evil_D/environmentvariabledefinition.xml", "rooted path")]
    [InlineData("./.", "empty name")]
    public void Refuses_entries_with_parent_segments_rooted_paths_or_empty_names(string entry, string why)
    {
        using var t = Zip(out var zip, ("solution.xml", SolutionXml.Manifest(prefix: "good")), (entry, "<x />"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));

        Assert.StartsWith(zip + ": entry ", e.Message);
        Assert.Contains(why, e.Message);
    }

    [Fact]
    public void Dot_segments_and_doubled_slashes_name_the_same_entry_and_two_spellings_of_one_name_are_refused()
    {
        using var t = Zip(out var zip,
            ("./solution.xml", SolutionXml.Manifest(prefix: "dotted")),
            ("environmentvariabledefinitions//demo_A/./environmentvariabledefinition.xml", "<environmentvariabledefinition schemaname=\"demo_A\" />"));

        var s = ZipReader.Read(zip);

        Assert.Equal("dotted", s.Publisher.Prefix);
        Assert.Equal("environmentvariabledefinitions/demo_A/environmentvariabledefinition.xml", Assert.Single(s.EnvironmentVariables).File);

        using var dup = Zip(out var dupZip, ("solution.xml", SolutionXml.Manifest()), ("a/b.xml", "<x />"), ("./a//B.xml", "<x />"));
        Assert.Contains("is listed more than once", Assert.Throws<InvalidDataException>(() => ZipReader.Read(dupZip)).Message);
    }

    [Fact]
    public void A_zipped_unpack_folder_is_read_from_other_solution_xml_and_a_root_manifest_wins_when_both_exist()
    {
        using var unpacked = Zip(out var zip,
            ("Other/Solution.xml", SolutionXml.Manifest(prefix: "unpacked")),
            ("Other/Customizations.xml", "<ImportExportXml><connectionreferences><connectionreference connectionreferencelogicalname=\"demo_ref\" /></connectionreferences></ImportExportXml>"));

        var s = ZipReader.Read(zip);

        Assert.Equal("unpacked", s.Publisher.Prefix);
        Assert.Equal("Other/Solution.xml", s.ManifestFile);
        Assert.Equal("demo_ref", Assert.Single(s.ConnectionReferences).LogicalName);
        Assert.Equal([zip], SolutionDiscovery.Find(zip));
        Assert.Equal([zip], SolutionDiscovery.Find(Path.GetDirectoryName(zip)!));

        using var both = Zip(out var bothZip, ("solution.xml", SolutionXml.Manifest(prefix: "root")), ("Other/Solution.xml", SolutionXml.Manifest(prefix: "other")));
        Assert.Equal("root", ZipReader.Read(bothZip).Publisher.Prefix);
    }

    [Fact]
    public void Evil_solution_xml_alone_is_not_a_solution()
    {
        using var t = Zip(out var zip, ("../evil/solution.xml", SolutionXml.Manifest()));

        Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
    }

    [Fact]
    public void Tolerates_bom_and_crlf_in_solution_xml()
    {
        var xml = SolutionXml.Manifest(prefix: "bom").Replace("\n", "\r\n");
        using var t = new TempFolder();
        var zipPath = System.IO.Path.Combine(t.Path, "bom.zip");
        using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        using (var w = zip.CreateEntry("solution.xml").Open())
        {
            w.Write(new UTF8Encoding(true).GetPreamble());
            w.Write(Encoding.UTF8.GetBytes(xml));
        }

        var s = ZipReader.Read(zipPath);

        Assert.Equal("bom", s.Publisher.Prefix);
        Assert.Equal("1.2.3.4", s.Version);
    }

    [Fact]
    public void Malformed_solution_xml_throws_InvalidDataException_naming_the_file()
    {
        using var t = Zip(out var zip, ("solution.xml", "<ImportExportXml><oops>"));

        var ex = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));

        Assert.Contains("solution.xml", ex.Message);
    }

    [Fact]
    public void Not_a_zip_throws_InvalidDataException()
    {
        using var t = new TempFolder().Write("bad.zip", "this is not a zip");

        Assert.Throws<InvalidDataException>(() => ZipReader.Read(System.IO.Path.Combine(t.Path, "bad.zip")));
    }

    [Fact]
    public void Entry_over_the_size_cap_throws_InvalidDataException()
    {
        using var t = Zip(out var zip, ("solution.xml", "<ImportExportXml>" + new string(' ', 51 * 1024 * 1024) + "</ImportExportXml>"));

        Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
    }

    [Fact]
    public void Entry_referenced_by_many_workflows_is_read_once()
    {
        var workflows = string.Concat(Enumerable.Range(0, 1000).Select(i =>
            $"<Workflow WorkflowId=\"w{i}\" Name=\"F{i}\"><JsonFileName>/Workflows/big.json</JsonFileName><Category>5</Category><StateCode>1</StateCode></Workflow>"));
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations($"<Workflows>{workflows}</Workflows>")),
            ("Workflows/big.json", "{\"pad\":\"" + new string('x', 100_000) + "\"}"));

        // Re-reading big.json per Workflow would cost 100 MB; one read plus the XML fits in 1 MB.
        var s = ZipReader.Read(zip, new ReadBudget(maxTotalBytes: 1024 * 1024));

        Assert.Equal(1000, s.Workflows.Count);
        Assert.All(s.Workflows, w => Assert.NotNull(w.ClientData));
    }

    [Fact]
    public void Solution_over_the_total_budget_throws_InvalidDataException()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(new string(' ', 2000))));

        var ex = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip, new ReadBudget(maxTotalBytes: 1500)));

        Assert.Contains("customizations.xml", ex.Message);
    }

    [Fact]
    public void Doctype_in_solution_xml_is_rejected()
    {
        using var t = Zip(out var zip, ("solution.xml", Xxe));

        Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
    }

    internal const string Xxe = "<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e SYSTEM \"file:///etc/passwd\">]><ImportExportXml><SolutionManifest><UniqueName>&e;</UniqueName></SolutionManifest></ImportExportXml>";

    [Theory]
    [InlineData("Other/Solution.xml", "Other/solution.xml")]
    [InlineData("Other/a.xml", "Other/a.xml")]
    [InlineData("A\\b.xml", "a/B.xml")]
    public void Duplicate_entry_names_are_refused_even_when_they_differ_only_in_case(string first, string second)
    {
        using var t = Zip(out var zip, ("solution.xml", SolutionXml.Manifest()), (first, "x"), (second, "y"));

        var e = Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(zip));

        Assert.StartsWith(zip + ":", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_navigation_properties_from_the_customizations_relationships_and_tables()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                $"<Entities>{SolutionXml.Entity("demo_expense", "demo_expenses")}</Entities><EntityRelationships>{SolutionXml.Relationships}</EntityRelationships>")));

        Assert.Equal(
            [
                new NavigationProperty("demo_CostCentre", "demo_Expense", "demo_expenses"),
                new NavigationProperty("demo_Expense_CostCentre_demo_CostCentre", "demo_CostCentre", null),
            ],
            ZipReader.Read(zip).NavigationProperties);
    }

    [Fact]
    public void Loader_and_discovery_handle_zips()
    {
        using var t = Zip(out var zip, ("solution.xml", SolutionXml.Manifest()));

        Assert.Equal([zip], SolutionDiscovery.Find(t.Path));
        Assert.Equal("Demo", SolutionLoader.Load(zip).UniqueName);
    }

    [Fact]
    public void Nonnumeric_workflow_category_is_refused_with_source_member_and_field()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                """<Workflows><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="BadCat"><Category>invalid</Category><JsonFileName>/Workflows/Bad.json</JsonFileName></Workflow></Workflows>""")),
            ("Workflows/Bad.json", "{}"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("customizations.xml", e.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Category", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Category_zero_workflow_continues_to_load_normally()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                """<Workflows><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="ClassicProcess"><Category>0</Category></Workflow></Workflows>""")));

        var wf = Assert.Single(ZipReader.Read(zip).Workflows);
        Assert.Equal(0, wf.Category);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<Category/>")]
    [InlineData("<Category>   </Category>")]
    public void Json_workflow_without_category_is_refused(string categoryXml)
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                "<Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"MissingCat\">" + categoryXml + "<JsonFileName>/Workflows/Http.json</JsonFileName></Workflow></Workflows>")),
            ("Workflows/Http.json", "{}"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("Category", e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<ModernFlowType>unknown</ModernFlowType>")]
    [InlineData("<ModernFlowType/>")]
    [InlineData("<ModernFlowType>  </ModernFlowType>")]
    public void Blank_or_noninteger_modern_flow_type_in_zip_is_refused(string mftXml)
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                "<Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"BadMft\"><Category>5</Category>" + mftXml + "</Workflow></Workflows>")));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("ModernFlowType", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_category_element_without_json_is_refused_and_absent_category_is_null()
    {
        using var tEmpty = Zip(out var emptyZip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                """<Workflows><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="EmptyCat"><Category/></Workflow></Workflows>""")));
        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(emptyZip));
        Assert.Contains("Category", e.Message, StringComparison.Ordinal);

        using var tAbsent = Zip(out var absentZip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                """<Workflows><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="NoCat"/></Workflows>""")));
        var wf = Assert.Single(ZipReader.Read(absentZip).Workflows);
        Assert.Null(wf.Category);
    }

    [Theory]
    [InlineData("<Category>0</Category><Category>5</Category>", "Category")]
    [InlineData("<Category>5</Category><Category>0</Category>", "Category")]
    [InlineData("<Category>5</Category><ModernFlowType>0</ModernFlowType><ModernFlowType>1</ModernFlowType>", "ModernFlowType")]
    [InlineData("<Category>5</Category><StateCode>0</StateCode><StateCode>1</StateCode>", "StateCode")]
    [InlineData("<Category>5</Category><StateCode>1</StateCode><StateCode>0</StateCode>", "StateCode")]
    public void Duplicate_workflow_metadata_elements_in_zip_throw_InvalidDataException(string elementsXml, string expectedField)
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                "<Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"DupWf\">" + elementsXml + "<JsonFileName>/Workflows/Http.json</JsonFileName></Workflow></Workflows>")),
            ("Workflows/Http.json", "{}"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("DupWf", e.Message, StringComparison.Ordinal);
        Assert.Contains(expectedField, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_workflows_containers_or_ids_in_zip_throw_InvalidDataException()
    {
        using var tDupContainer = Zip(out var zipDupContainer,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                """<Workflows><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="W0"><Category>0</Category><StateCode>1</StateCode></Workflow></Workflows><Workflows><Workflow WorkflowId="{22222222-2222-2222-2222-222222222222}" Name="W5"><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows>""")));
        var e1 = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zipDupContainer));
        Assert.Contains("multiple Workflows elements", e1.Message, StringComparison.Ordinal);

        using var tDupIds = Zip(out var zipDupIds,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", SolutionXml.Customizations(
                """<Workflows><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="W0"><Category>0</Category></Workflow><Workflow WorkflowId="{11111111-1111-1111-1111-111111111111}" Name="W5"><Category>5</Category></Workflow></Workflows>""")));
        var e2 = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zipDupIds));
        Assert.Contains("duplicate WorkflowId", e2.Message, StringComparison.Ordinal);

        const string hyphenated = "11111111-1111-1111-1111-111111111111";
        const string compact = "11111111111111111111111111111111";
        const string wrappedCompact = "{" + compact + "}";
        foreach (var variant in new[] { compact, wrappedCompact })
        {
            foreach (var (first, second) in new[] { (hyphenated, variant), (variant, hyphenated) })
            {
                using var tDupVariant = Zip(out var zipDupVariant,
                    ("solution.xml", SolutionXml.Manifest()),
                    ("customizations.xml", SolutionXml.Customizations(
                        $"<Workflows><Workflow WorkflowId=\"{first}\" Name=\"W0\"><Category>5</Category></Workflow><Workflow WorkflowId=\"{second}\" Name=\"W1\"><Category>5</Category></Workflow></Workflows>")));
                var eVariant = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zipDupVariant));
                Assert.Contains("duplicate WorkflowId", eVariant.Message, StringComparison.Ordinal);
            }
        }

        using var tDupRoot = Zip(out var zipDupRoot,
            ("solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>DupRoot</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents/><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>"));
        var e3 = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zipDupRoot));
        Assert.Contains("multiple RootComponents elements", e3.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<UniqueName>A</UniqueName><UniqueName>B</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>p</UniqueName><CustomizationPrefix>p</CustomizationPrefix></Publisher>", "multiple UniqueName elements")]
    [InlineData("<UniqueName>A</UniqueName><Version>1.0.0.0</Version><Version>2.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>p</UniqueName><CustomizationPrefix>p</CustomizationPrefix></Publisher>", "multiple Version elements")]
    [InlineData("<UniqueName>A</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Managed>1</Managed><Publisher><UniqueName>p</UniqueName><CustomizationPrefix>p</CustomizationPrefix></Publisher>", "multiple Managed elements")]
    [InlineData("<UniqueName>A</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>p</UniqueName><UniqueName>q</UniqueName><CustomizationPrefix>p</CustomizationPrefix></Publisher>", "multiple UniqueName elements")]
    [InlineData("<UniqueName>A</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>p</UniqueName><CustomizationPrefix>p</CustomizationPrefix><CustomizationPrefix>q</CustomizationPrefix></Publisher>", "multiple CustomizationPrefix elements")]
    public void Duplicate_manifest_scalar_elements_throw_InvalidDataException(string body, string expectedText)
    {
        using var t = Zip(out var zip, ("solution.xml", $"<ImportExportXml version=\"9.2.0.0\"><SolutionManifest>{body}<RootComponents/><MissingDependencies/></SolutionManifest></ImportExportXml>"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains(expectedText, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<type>100000000</type><defaultvalue>hello</defaultvalue><defaultvalue>https://contoso.crm.dynamics.com/api</defaultvalue>", "multiple defaultvalue elements")]
    [InlineData("<type>100000000</type><defaultvalue>https://contoso.crm.dynamics.com/api</defaultvalue><defaultvalue>hello</defaultvalue>", "multiple defaultvalue elements")]
    [InlineData("<type>100000000</type><type>100000001</type>", "multiple type elements")]
    [InlineData("<type>100000000</type><isrequired>0</isrequired><isrequired>1</isrequired>", "multiple isrequired elements")]
    public void Duplicate_xml_environment_variable_elements_throw_InvalidDataException(string inner, string expectedText)
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("environmentvariabledefinitions/demo_var/environmentvariabledefinition.xml", $"<environmentvariabledefinition schemaname=\"demo_var\">{inner}</environmentvariabledefinition>"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("environmentvariabledefinition.xml", e.Message, StringComparison.Ordinal);
        Assert.Contains(expectedText, e.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(
        "<connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_teams</connectorid></connectionreference>"
        + "<connectionreference connectionreferencelogicalname=\"DEMO_REF\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_sharepointonline</connectorid></connectionreference>",
        "duplicate connectionreference 'DEMO_REF'")]
    [InlineData(
        "<connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_teams</connectorid><connectorid>/providers/Microsoft.PowerApps/apis/shared_sharepointonline</connectorid></connectionreference>",
        "multiple connectorid elements")]
    [InlineData(
        "<connectionreference connectionreferencelogicalname=\"\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_teams</connectorid></connectionreference>"
        + "<connectionreference connectionreferencelogicalname=\"\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_sharepointonline</connectorid></connectionreference>",
        "duplicate connectionreference ''")]
    public void Duplicate_connection_references_or_connector_ids_throw_InvalidDataException(string connRefsXml, string expectedText)
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("customizations.xml", $"<ImportExportXml><connectionreferences>{connRefsXml}</connectionreferences></ImportExportXml>"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains(expectedText, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_canvas_app_connection_references_element_throws_InvalidDataException()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("CanvasApps/demo_app.meta.xml", """<CanvasApp><Name>demo_app</Name><CanvasAppType>0</CanvasAppType><ConnectionReferences>{"k":{"id":"/providers/Microsoft.PowerApps/apis/shared_teams"}}</ConnectionReferences><ConnectionReferences>{"k":{"id":"/providers/Microsoft.PowerApps/apis/shared_sharepointonline"}}</ConnectionReferences></CanvasApp>"""));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("multiple ConnectionReferences elements", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Duplicate_canvas_app_connection_reference_json_key_marks_connections_unread()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("CanvasApps/demo_app.meta.xml", """<CanvasApp><Name>demo_app</Name><CanvasAppType>0</CanvasAppType><ConnectionReferences>{"k":{"id":"/providers/Microsoft.PowerApps/apis/shared_teams"},"k":{"id":"/providers/Microsoft.PowerApps/apis/shared_sharepointonline"}}</ConnectionReferences></CanvasApp>"""));

        var s = ZipReader.Read(zip);
        var app = Assert.Single(s.CanvasApps);
        Assert.Null(app.Connections);
    }

    [Fact]
    public void Duplicate_xml_environment_variable_schemaname_throws_InvalidDataException()
    {
        using var t = Zip(out var zip,
            ("solution.xml", SolutionXml.Manifest()),
            ("environmentvariabledefinitions/ev_a/environmentvariabledefinition.xml", "<environmentvariabledefinition schemaname=\"demo_same\"><type>100000000</type></environmentvariabledefinition>"),
            ("environmentvariabledefinitions/ev_b/environmentvariabledefinition.xml", "<environmentvariabledefinition schemaname=\"DEMO_SAME\"><type>100000000</type></environmentvariabledefinition>"));

        var e = Assert.Throws<InvalidDataException>(() => ZipReader.Read(zip));
        Assert.Contains("duplicate environmentvariabledefinition", e.Message, StringComparison.Ordinal);
    }
}