using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Model;

namespace PowerOps.Cli.Tests;

public class A03LiveJoinAndBatchShimTests
{
    private static readonly Guid EnvId = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private static readonly Guid SolId = Guid.Parse("22222222-3333-4444-5555-666666666666");
    private static readonly Guid OldTableId = Guid.Parse("33333333-4444-5555-6666-777777777777");
    private static readonly Guid CompRowId = Guid.Parse("44444444-5555-6666-7777-888888888888");

    private static readonly string OrgWho = $"""
        Friendly Name:              Contoso Test
        Org URL:                    https://contoso-test.crm.dynamics.com/
        Environment ID:             {EnvId:D}
        """;

    private static DriftLiveReader Reader(Func<Uri, WebResult> web) => new(
        pac: (_, _) => new(true, false, 0, OrgWho),
        az: (_, _) => new(true, false, 0, "fake-token\n"),
        web: (uri, _, _) => web(uri));

    private static WebResult BaseReads(Uri uri, WebResult? membership = null, WebResult? metadata = null)
    {
        var path = uri.AbsolutePath;
        var query = Uri.UnescapeDataString(uri.Query);
        if (path.EndsWith("/solutions", StringComparison.Ordinal))
        {
            return new(200, $$"""{"value":[{"solutionid":"{{SolId:D}}","version":"1.0.0.0","ismanaged":true}]}""", false);
        }

        if (path.EndsWith("/solutioncomponents", StringComparison.Ordinal))
        {
            if (query.Contains("rootcomponentbehavior", StringComparison.Ordinal))
            {
                // Documented Dataverse FetchXML shape: _solutionid_value lookup and omitted null rootsolutioncomponentid.
                return membership ?? new(200, $$"""{"value":[{"solutioncomponentid":"{{CompRowId:D}}","_solutionid_value":"{{SolId:D}}","componenttype":1,"objectid":"{{OldTableId:D}}","rootcomponentbehavior":0}]}""", false);
            }

            return new(200, $$"""{"value":[{"componenttype":1,"objectid":"{{OldTableId:D}}","rootsolutioncomponentid":null}]}""", false);
        }

        if (path.EndsWith("/EntityDefinitions", StringComparison.Ordinal))
        {
            return metadata ?? new(200, $$"""{"value":[{"MetadataId":"{{OldTableId:D}}","LogicalName":"demo_oldtable","SchemaName":"demo_OldTable"}]}""", false);
        }

        if (path.EndsWith("/msdyn_componentlayers", StringComparison.Ordinal))
        {
            return new(200, """{"value":[{"msdyn_solutionname":"ContosoApp"}]}""", false);
        }

        return new(200, """{"value":[]}""", false);
    }

    [Fact]
    public void ReadTarget_production_default_withholds_unqualified_table_mapping()
    {
        var calls = new List<Uri>();
        var reader = Reader(uri =>
        {
            calls.Add(uri);
            return BaseReads(uri);
        });

        var target = reader.ReadTarget(EnvId.ToString("D"), ["ContosoApp"], []);

        Assert.Empty(target.TableMaps);
        Assert.DoesNotContain(calls, u => u.AbsolutePath.EndsWith("/EntityDefinitions", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadTarget_opt_in_batches_entity_metadata_and_accepts_documented_fetchxml_shape()
    {
        var entityQueries = new List<string>();
        var reader = Reader(uri =>
        {
            if (uri.AbsolutePath.EndsWith("/EntityDefinitions", StringComparison.Ordinal))
            {
                entityQueries.Add(Uri.UnescapeDataString(uri.Query));
            }

            return BaseReads(uri);
        });

        var target = reader.ReadTarget(EnvId.ToString("D"), ["ContosoApp"], [], enableTableMapping: true);

        var query = Assert.Single(entityQueries);
        Assert.Contains($"$filter=MetadataId eq {OldTableId:D}", query);

        var map = Assert.Single(target.TableMaps);
        Assert.Equal(EnvId, map.EnvironmentId);
        Assert.Equal("ContosoApp", map.Solution);
        var table = Assert.Single(map.Tables);
        Assert.Equal(OldTableId, table.ObjectId);
        Assert.Null(table.ParentId);
        Assert.Equal("demo_OldTable", table.SchemaName);

        var incoming = new Solution(
            "ContosoApp",
            "1.0.0.1",
            Managed: true,
            new Publisher("demo", "demo"),
            [new RootComponent("1", "demo_NewTable", null, 0)],
            [],
            [],
            [],
            [],
            []);
        var plan = DeployPlan.Build([new DeployZip("ContosoApp_managed.zip", new string('b', 64), incoming, null, null, null)], target);

        Assert.Contains(plan.Items, i => i.Kind == PlanKind.TablesChecked);
        Assert.Contains(plan.Items, i => i.Kind == PlanKind.Deletes && i.Subject == "demo_OldTable");
    }

    [Fact]
    public void ReadTarget_fails_closed_when_metadata_is_paged_null_named_or_errors()
    {
        var paged = Reader(uri => BaseReads(uri, metadata: new(200, """{"@odata.nextLink":"https://next","value":[]}""", false)));
        Assert.Empty(paged.ReadTarget(EnvId.ToString("D"), ["ContosoApp"], [], enableTableMapping: true).TableMaps);

        var nullName = Reader(uri => BaseReads(uri, metadata: new(200, $$"""{"value":[{"MetadataId":"{{OldTableId:D}}","LogicalName":null,"SchemaName":"demo_OldTable"}]}""", false)));
        Assert.Empty(nullName.ReadTarget(EnvId.ToString("D"), ["ContosoApp"], [], enableTableMapping: true).TableMaps);

        var blankName = Reader(uri => BaseReads(uri, metadata: new(200, $$"""{"value":[{"MetadataId":"{{OldTableId:D}}","LogicalName":"demo_oldtable","SchemaName":"   "}]}""", false)));
        Assert.Empty(blankName.ReadTarget(EnvId.ToString("D"), ["ContosoApp"], [], enableTableMapping: true).TableMaps);

        var failed = Reader(uri => BaseReads(uri, metadata: new(500, "err", false)));
        Assert.Empty(failed.ReadTarget(EnvId.ToString("D"), ["ContosoApp"], [], enableTableMapping: true).TableMaps);
    }

    [Theory]
    [InlineData("pac.cmd", "contoso & calc")]
    [InlineData("C:\\tools\\pac.bat", "env|whoami")]
    [InlineData("az.cmd", "https://contoso.crm.dynamics.com%OS%")]
    [InlineData("pac.bat", "bad^arg")]
    [InlineData("pac.cmd", "bad\"quote")]
    public void Batch_shim_guard_refuses_cmd_exe_metacharacters(string shim, string badArg)
    {
        Assert.True(PacRunner.IsBatchShim(shim));
        Assert.NotNull(PacRunner.UnsafeBatchArgument(shim, ["org", "who", "--environment", badArg]));
    }

    [Fact]
    public void PacRunner_batch_shim_refusal_reports_not_started_and_refused()
    {
        var dir = Directory.CreateTempSubdirectory("powerops-shim-").FullName;
        try
        {
            var shim = Path.Combine(dir, "pac.cmd");
            File.WriteAllText(shim, "@echo off\r\n");
            var res = new PacRunner(shim).Run(["solution", "import", "--path", "C:\\R&D\\a.zip"]);
            Assert.False(res.Started);
            Assert.True(res.Refused);
            Assert.Contains("metacharacter", res.Stderr);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("pac.cmd", "https://contoso-test.crm.dynamics.com")]
    [InlineData("az.cmd", "value[].skuPartNumber")]
    [InlineData("pac.exe", "contoso & safe-native")]
    [InlineData("/usr/bin/pac", "contoso & safe-unix")]
    public void Batch_shim_guard_allows_safe_arguments_and_native_executables(string exe, string arg)
    {
        Assert.Null(PacRunner.UnsafeBatchArgument(exe, ["org", "who", "--environment", arg]));
    }
}