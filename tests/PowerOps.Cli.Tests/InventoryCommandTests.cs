using System.Text.Json.Nodes;

using PowerOps.Core.Output;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class InventoryCommandTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");
    private static readonly string Alm = Path.Combine(Fixtures, "alm-makers");
    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-inventory-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (Program.Run(args, o, e), o.ToString().Replace("\r\n", "\n"), e.ToString().Replace("\r\n", "\n"));
    }

    [Fact]
    public void A_solution_gives_a_report_and_exit_0()
    {
        var (code, output, err) = Run("inventory", Alm);

        Assert.Equal(0, code);
        // The two Canvas folders were deliberately trimmed from this fixture (tests/fixtures/NOTICE.md).
        Assert.Collection(err.Split('\n', StringSplitOptions.RemoveEmptyEntries),
            note => Assert.Contains("canvas app 'cat_powerappsgithubalm_742d6' declared in the solution manifest", note),
            note => Assert.Contains("canvas app 'cat_poweropsadmin_3c171' declared in the solution manifest", note));
        Assert.Contains("  licenceDrivers (1):\n    http-action: ", output, StringComparison.Ordinal);
        Assert.EndsWith(InventoryReport.Footer + "\n", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    [InlineData("markdown")]
    public void Every_fixture_exits_0_never_1_and_the_yaml_layout_is_noted_on_stderr(string format)
    {
        var (code, output, err) = Run("inventory", Fixtures, "--format", format);

        Assert.Equal(0, code);
        Assert.NotEqual("", output);
        Assert.Contains("powerops-seed-yaml/v1: " + InventoryReport.YamlNotRead + "\n", err, StringComparison.Ordinal);
        if (format == "json")
        {
            Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("inventory.schema.json"), JsonNode.Parse(output)!));
        }
    }

    [Fact]
    public void A_missing_path_exits_2()
    {
        var missing = Path.Combine(_temp, "nope");

        var (code, output, err) = Run("inventory", missing);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Equal($"error: path not found: {missing}\n", err);
    }

    [Fact]
    public void A_folder_with_no_solution_exits_2()
    {
        var (code, _, err) = Run("inventory", _temp);

        Assert.Equal(2, code);
        Assert.StartsWith($"error: no solutions found under \"{_temp}\".", err, StringComparison.Ordinal);
    }

    [Fact]
    public void Out_onto_a_named_input_is_refused_before_any_load()
    {
        // Not a valid zip: had it been loaded, the exit would be 3.
        var zip = Path.Combine(_temp, "bad.zip");
        File.WriteAllText(zip, "not a zip");

        var (code, output, err) = Run("inventory", zip, "--out", zip);

        Assert.Equal(2, code);
        Assert.Equal("", output);
        Assert.Equal($"error: {zip}: {SafeWrite.InputReason}\n", err);
        Assert.Equal("not a zip", File.ReadAllText(zip));
        Assert.Equal(3, Run("inventory", zip).Code);
    }

    [Fact]
    public void Out_to_a_new_file_writes_the_report_and_prints_nothing()
    {
        var file = Path.Combine(_temp, "inventory.md");

        var (code, output, _) = Run("inventory", Alm, "--format", "markdown", "--out", file);

        Assert.Equal(0, code);
        Assert.Equal("", output);
        Assert.Equal(Run("inventory", Alm, "--format", "markdown").Out, File.ReadAllText(file));
    }

    [Fact]
    public void An_unreadable_flow_exits_3_naming_the_solution_then_the_flow_file()
    {
        Directory.CreateDirectory(Path.Combine(_temp, "Other"));
        Directory.CreateDirectory(Path.Combine(_temp, "Workflows"));
        File.WriteAllText(Path.Combine(_temp, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>Demo</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(_temp, "Workflows", "Flow-AA.json.data.xml"), """
            <Workflow WorkflowId="{AA-11}" Name="My flow"><JsonFileName>/Workflows/Flow-AA.json</JsonFileName><Category>5</Category><StateCode>0</StateCode></Workflow>
            """);
        File.WriteAllText(Path.Combine(_temp, "Workflows", "Flow-AA.json"), "[1]");

        var (code, output, err) = Run("inventory", _temp);

        Assert.Equal(3, code);
        Assert.Equal("", output);
        Assert.StartsWith($"error: {_temp}: Workflows/Flow-AA.json: ", err, StringComparison.Ordinal);
        Assert.Equal(Run("analyze", _temp).Err, err);
    }

    [Fact]
    public void Stderr_is_redacted_unless_values_are_shown()
    {
        const string url = "https://contoso.example/x";

        Assert.Equal($"error: path not found: {Redaction.Placeholder}\n", Run("inventory", url).Err);
        Assert.Equal($"error: path not found: {url}\n", Run("inventory", url, "--show-values").Err);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"properties":{"definition":null}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"If","expression":true,"actions":{},"else":[]}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"Empty":{}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"NullType":{"type":null}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":null}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":" "}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"L":{"type":"Foreach"}}}}}""")]
    public void Malformed_cloud_flow_envelope_exits_3_and_names_workflow_file(string clientData)
    {
        Directory.CreateDirectory(Path.Combine(_temp, "Other"));
        Directory.CreateDirectory(Path.Combine(_temp, "Workflows"));
        File.WriteAllText(Path.Combine(_temp, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>BadEnv</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(_temp, "Workflows", "BadEnv.json.data.xml"), """
            <Workflow WorkflowId="{AA-11}" Name="Bad env"><JsonFileName>/Workflows/BadEnv.json</JsonFileName><Category>5</Category><StateCode>0</StateCode></Workflow>
            """);
        File.WriteAllText(Path.Combine(_temp, "Workflows", "BadEnv.json"), clientData);

        var (code, output, err) = Run("inventory", _temp);

        Assert.Equal(3, code);
        Assert.Equal("", output);
        Assert.StartsWith($"error: {_temp}: Workflows/BadEnv.json:", err, StringComparison.Ordinal);
    }

    [Fact]
    public void Nonnumeric_category_exits_3_and_cat5_without_body_reports_not_read()
    {
        var badDir = Path.Combine(_temp, "badcat");
        Directory.CreateDirectory(Path.Combine(badDir, "Other"));
        Directory.CreateDirectory(Path.Combine(badDir, "Workflows"));
        File.WriteAllText(Path.Combine(badDir, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>BadCat</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(badDir, "Other", "Customizations.xml"), """
            <ImportExportXml><Workflows><Workflow WorkflowId="{AA-12}" Name="HttpBadCat"><JsonFileName>/Workflows/Http.json</JsonFileName><Category>bad</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(badDir, "Workflows", "Http.json"), """{"properties":{"definition":{"triggers":{"m":{"type":"Request"}},"actions":{"H":{"type":"Http"}}}}}""");

        var (badCode, badOut, badErr) = Run("inventory", badDir);
        Assert.Equal(3, badCode);
        Assert.Equal("", badOut);
        Assert.Contains("Category", badErr, StringComparison.Ordinal);

        var noBodyDir = Path.Combine(_temp, "nobody");
        Directory.CreateDirectory(Path.Combine(noBodyDir, "Other"));
        File.WriteAllText(Path.Combine(noBodyDir, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>NoBody</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(noBodyDir, "Other", "Customizations.xml"), """
            <ImportExportXml><Workflows><Workflow WorkflowId="{AA-13}" Name="MissingDefFlow"><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>
            """);

        var (nbCode, nbOut, _) = Run("inventory", noBodyDir, "--format", "json");
        Assert.Equal(0, nbCode);
        Assert.Contains("MissingDefFlow", nbOut, StringComparison.Ordinal);
        Assert.Contains("\"notRead\":", nbOut, StringComparison.Ordinal);

        foreach (var badMft in new[] { "<ModernFlowType>unknown</ModernFlowType>", "<ModernFlowType/>", "<ModernFlowType>  </ModernFlowType>" })
        {
            var badMftDir = Path.Combine(_temp, $"badmft-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(badMftDir, "Other"));
            File.WriteAllText(Path.Combine(badMftDir, "Other", "Solution.xml"), """
                <ImportExportXml><SolutionManifest><UniqueName>BadMft</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
                <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
                """);
            File.WriteAllText(Path.Combine(badMftDir, "Other", "Customizations.xml"),
                $"<ImportExportXml><Workflows><Workflow WorkflowId=\"{{AA-14}}\" Name=\"BadMft\"><Category>5</Category>{badMft}<StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");

            var (bmCode, bmOut, bmErr) = Run("inventory", badMftDir);
            Assert.Equal(3, bmCode);
            Assert.Equal("", bmOut);
            Assert.Contains("ModernFlowType", bmErr, StringComparison.Ordinal);
        }

        var orphanDir = Path.Combine(_temp, "orphanwf");
        Directory.CreateDirectory(Path.Combine(orphanDir, "Other"));
        File.WriteAllText(Path.Combine(orphanDir, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>OrphanWf</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
            <RootComponents><RootComponent type="29" id="{AA-15}" behavior="0"/></RootComponents></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(orphanDir, "Other", "Customizations.xml"), "<ImportExportXml><Workflows/></ImportExportXml>");

        var (oCode, oOut, _) = Run("inventory", orphanDir, "--format", "json");
        Assert.Equal(0, oCode);
        Assert.Contains("declared in the solution manifest has no workflow metadata", oOut, StringComparison.Ordinal);

        var absentCatDir = Path.Combine(_temp, "absentcat");
        Directory.CreateDirectory(Path.Combine(absentCatDir, "Other"));
        File.WriteAllText(Path.Combine(absentCatDir, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>AbsentCat</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
            <RootComponents><RootComponent type="29" id="{AA-16}" behavior="0"/></RootComponents></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(absentCatDir, "Other", "Customizations.xml"), "<ImportExportXml><Workflows><Workflow WorkflowId=\"{AA-16}\" Name=\"NoCatRow\"><ModernFlowType>1</ModernFlowType><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");

        var (acCode, acOut, _) = Run("inventory", absentCatDir, "--format", "json");
        Assert.Equal(0, acCode);
        Assert.Contains("its Category is absent", acOut, StringComparison.Ordinal);
        Assert.DoesNotContain("agent-flow", acOut, StringComparison.Ordinal);

        foreach (var dupCats in new[] { "<Category>0</Category><Category>5</Category>", "<Category>5</Category><Category>0</Category>" })
        {
            var dupDir = Path.Combine(_temp, $"dupcat-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(dupDir, "Other"));
            File.WriteAllText(Path.Combine(dupDir, "Other", "Solution.xml"), """
                <ImportExportXml><SolutionManifest><UniqueName>DupCat</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
                <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
                """);
            File.WriteAllText(Path.Combine(dupDir, "Other", "Customizations.xml"),
                $"<ImportExportXml><Workflows><Workflow WorkflowId=\"{{AA-17}}\" Name=\"DupCatWf\">{dupCats}<StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");

            var (dcCode, dcOut, dcErr) = Run("inventory", dupDir);
            Assert.Equal(3, dcCode);
            Assert.Equal("", dcOut);
            Assert.Contains("Category", dcErr, StringComparison.Ordinal);
        }

        var badSwitchDir = Path.Combine(_temp, "bad-switch-inv");
        Directory.CreateDirectory(Path.Combine(badSwitchDir, "Other"));
        Directory.CreateDirectory(Path.Combine(badSwitchDir, "Workflows"));
        File.WriteAllText(Path.Combine(badSwitchDir, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>BadSwInv</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(badSwitchDir, "Other", "Customizations.xml"),
            "<ImportExportXml><Workflows><Workflow WorkflowId=\"{AA-18}\" Name=\"BadSwWf\"><Category>5</Category><JsonFileName>/Workflows/Sw.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
        File.WriteAllText(Path.Combine(badSwitchDir, "Workflows", "Sw.json"),
            """{"properties":{"definition":{"triggers":{"manual":{"type":"Recurrence"}},"actions":{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":1,"Http":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}}}}""");

        var (bsCode, _, bsErr) = Run("inventory", badSwitchDir, "--format", "json");
        Assert.Equal(3, bsCode);
        Assert.Contains("actions", bsErr, StringComparison.Ordinal);

        var dupRootDir = Path.Combine(_temp, "dup-root-inv");
        Directory.CreateDirectory(Path.Combine(dupRootDir, "Other"));
        File.WriteAllText(Path.Combine(dupRootDir, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest><UniqueName>DupRootInv</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
            <RootComponents/><RootComponents><RootComponent type="29" id="{AA-19}" behavior="0"/></RootComponents></SolutionManifest></ImportExportXml>
            """);
        var (drCode, _, drErr) = Run("inventory", dupRootDir, "--format", "json");
        Assert.Equal(3, drCode);
        Assert.Contains("multiple RootComponents", drErr, StringComparison.Ordinal);
    }
}