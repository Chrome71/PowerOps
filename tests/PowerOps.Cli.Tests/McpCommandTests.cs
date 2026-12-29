using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Plans;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public sealed class McpCommandTests : IAsyncLifetime
{
    private static readonly string Fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");
    private static readonly string V1 = Path.Combine(Fixtures, "powerops-seed", "v1");
    private static readonly string V2 = Path.Combine(Fixtures, "powerops-seed", "v2");
    private static readonly string Alm = Path.Combine(Fixtures, "alm-makers");
    private static readonly string AlmTests = Path.Combine(Fixtures, "flowtests", "alm-makers");
    private static readonly string Valid = Path.Combine(Fixtures, "settings", "powerops-seed-v1.valid.json");
    private static readonly string DevFile = Path.Combine(Fixtures, "drift", "seed-dev.json");
    private static readonly string TestFile = Path.Combine(Fixtures, "drift", "seed-test.json");
    private static readonly string OrgWho = Path.Combine(Fixtures, "pac", "org-who.txt");
    private static readonly string[] ToolNames = ["analyze", "rules", "baseline", "diff", "inventory", "dlp", "manifest", "test", "settings_generate", "settings_validate", "conform", "plan_status", "plan_facts", "drift", "deploy_plan", "deploy_apply"];

    private const string SolutionTable = """
        Unique Name           Friendly Name                         Version Managed
        ContosoCore           Contoso Core                          3.0.1.0 True
        """;

    private const string Secret = "https://secret-host-7f3a.crm.dynamics.com/";

    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-mcp-").FullName;
    private readonly Fakes _fakes = new();
    private readonly ConcurrentQueue<string[]> _ran = [];
    private McpServer _server = null!;
    private Task _run = null!;
    private McpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var options = McpCommand.Options(_fakes.Pac, _fakes.Live, _fakes.Target, _ran.Enqueue, _fakes.Agents);
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        _server = McpServer.Create(new StreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()), options);
        _run = _server.RunAsync();
        _client = await McpClient.CreateAsync(new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()), new McpClientOptions { DiscoverProbeTimeout = NoProbeTimeout });
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _server.DisposeAsync();
        try
        {
            await _run;
        }
        catch (OperationCanceledException)
        {
        }

        Directory.Delete(_temp, recursive: true);
        Assert.Equal(0, _fakes.Unexpected);
    }

    // The three functions a tool reaches a tenant through. A function with no behavior set is a call the test did not expect: it fails the test.
    private sealed class Fakes
    {
        private int _pac;
        private int _live;
        private int _target;
        private int _agents;
        private int _unexpected;

        public Func<IReadOnlyList<string>, PacResult>? PacBehavior { get; set; }

        public Func<string, string, Snapshot>? LiveBehavior { get; set; }

        public Func<string, IReadOnlyList<string>, IReadOnlyList<string>, DeployTarget>? TargetBehavior { get; set; }

        /// <summary>What the agent read-back answers; no rows by default, and a call is counted, not unexpected.</summary>
        public Func<string, Guid, IReadOnlyList<string>, IReadOnlyList<(string SchemaName, bool PublishedOn)>>? AgentsBehavior { get; set; }

        public int Unexpected => _unexpected;

        public int Pacs => _pac;

        public int Lives => _live;

        public int Targets => _target;

        public int AgentCalls => _agents;

        public int Total => _pac + _live + _target + _agents;

        public PacResult Pac(IReadOnlyList<string> args, TimeSpan timeout)
        {
            Interlocked.Increment(ref _pac);
            return PacBehavior?.Invoke(args) ?? Unexpect<PacResult>("pac");
        }

        public Snapshot Live(string solution, string env)
        {
            Interlocked.Increment(ref _live);
            return LiveBehavior?.Invoke(solution, env) ?? Unexpect<Snapshot>("the live read");
        }

        public DeployTarget Target(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies)
        {
            Interlocked.Increment(ref _target);
            return TargetBehavior?.Invoke(target, solutions, dependencies) ?? Unexpect<DeployTarget>("the target read");
        }

        public IReadOnlyList<(string SchemaName, bool PublishedOn)> Agents(string target, Guid environmentId, IReadOnlyList<string> names)
        {
            Interlocked.Increment(ref _agents);
            return AgentsBehavior?.Invoke(target, environmentId, names) ?? [];
        }

        private T Unexpect<T>(string what)
        {
            Interlocked.Increment(ref _unexpected);
            throw new InvalidOperationException($"{what} was called");
        }
    }

    private static PacResult Ok(string stdout) => new(true, false, 0, stdout);

    private static Fakes PlanFactsFakes() => new() { PacBehavior = a => Ok(a[0] == "org" ? File.ReadAllText(OrgWho) : SolutionTable) };

    private static Fakes DriftFakes() => new() { LiveBehavior = (_, _) => SnapshotFile.Load(TestFile) };

    private static DeployTarget ReadTarget(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies) =>
        DeployFixtures.SeedTables(new("Contoso Test", Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), [.. solutions.Select(_ => SnapshotFile.Load(TestFile))], dependencies.ToDictionary(d => d, _ => (string?)null)));

    private static Fakes TargetFakes() => new() { TargetBehavior = ReadTarget };

    // The seed as a zip one version higher (managed unless told otherwise), with its valid settings file, in a new folder.
    private string DeployFolder(string version = "1.0.0.1", bool managed = true)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp, "deploy-" + Guid.NewGuid().ToString("N"))).FullName;
        var dir = Path.Combine(_temp, "seed-" + Guid.NewGuid().ToString("N"));
        foreach (var f in Directory.EnumerateFiles(V1, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dir, Path.GetRelativePath(V1, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }

        var xml = Path.Combine(dir, "Other", "Solution.xml");
        File.WriteAllText(xml, File.ReadAllText(xml).Replace("<Managed>0</Managed>", managed ? "<Managed>1</Managed>" : "<Managed>0</Managed>").Replace("<Version>1.0.0.0</Version>", $"<Version>{version}</Version>"));
        DeployTestBase.AddCanvasSource(dir);
        SolutionZip.Create(dir, Path.Combine(folder, "PowerOpsSeed.zip"));
        File.Copy(Valid, Path.Combine(folder, "PowerOpsSeed.settings.json"));
        return folder;
    }

    private static (int Code, string Out, string Err) CliWith(Fakes fakes, params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (Program.Run(args, o, e, fakes.Pac, fakes.Live, fakes.Target, deployAgents: fakes.Agents), o.ToString(), e.ToString());
    }

    private async Task<CallToolResult> Call(string tool, Dictionary<string, object?>? arguments = null) => await _client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);

    private static string Text(CallToolResult result, int block = 0) => ((TextContentBlock)result.Content[block]).Text;

    private static (int Code, string Out, string Err) Cli(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (Program.Run(args, o, e), o.ToString(), e.ToString());
    }

    private string PlanFolder(string header)
    {
        var folder = Path.Combine(_temp, "repo", "docs", "plans", "x");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "plan.md"), $"---\n{header}\n---\n# Plan\n");
        return Path.Combine(_temp, "repo");
    }

    private async Task Refused(string tool, Dictionary<string, object?>? arguments, params string[] lines)
    {
        AssertRefused(await Call(tool, arguments), lines);
    }

    private static void AssertRefused(CallToolResult result, params string[] lines)
    {
        Assert.True(result.IsError);
        Assert.Single(result.Content);
        Assert.Equal(string.Join("\n", lines), Text(result));
    }

    // 1

    [Fact]
    public async Task The_tool_list_equals_the_golden_and_every_tool_has_all_four_annotations()
    {
        var tools = (await _client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Select(t => t.ProtocolTool).ToList();

        Assert.Equal(ToolNames, tools.Select(t => t.Name));
        foreach (var tool in tools)
        {
            // readOnlyHint, destructiveHint, idempotentHint, openWorldHint
            var expected = tool.Name switch
            {
                "plan_facts" or "drift" => new bool?[] { true, false, true, true },
                "deploy_plan" => [false, false, false, true],
                "deploy_apply" => [false, true, false, true],
                _ => [true, false, true, false],
            };
            Assert.Equal(expected, [tool.Annotations!.ReadOnlyHint, tool.Annotations.DestructiveHint, tool.Annotations.IdempotentHint, tool.Annotations.OpenWorldHint]);
        }

        Assert.Contains("deploy_apply", tools.Single(t => t.Name == "deploy_plan").Description);
        Assert.Equal("2026-07-28", _client.NegotiatedProtocolVersion);
        Golden.Verify(JsonSerializer.Serialize(tools, new JsonSerializerOptions(McpJsonUtilities.DefaultOptions) { WriteIndented = true }), "mcp-tools.txt");
    }

    [Fact]
    public async Task Drift_deploy_plan_deploy_apply_and_plan_facts_say_to_use_them_only_on_an_environment_the_user_named()
    {
        const string named = "Use it only on an environment the user named in the session.";
        const string signedIn = "It reads the environment pac is signed in to; use it only when that is an environment the user named in the session.";
        var tools = (await _client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Select(t => t.ProtocolTool).ToList();

        foreach (var tool in tools)
        {
            Assert.Equal(tool.Name is "drift" or "deploy_plan" or "deploy_apply", tool.Description!.EndsWith(" " + named, StringComparison.Ordinal));
            Assert.Equal(tool.Name == "plan_facts", tool.Description.EndsWith(" " + signedIn, StringComparison.Ordinal));
            Assert.Equal(tool.Name is "drift" or "deploy_plan" or "deploy_apply", tool.Description.Contains(named, StringComparison.Ordinal));
            Assert.Equal(tool.Name == "plan_facts", tool.Description.Contains(signedIn, StringComparison.Ordinal));
        }
    }

    // 2

    [Theory]
    [InlineData("analyze", "analyze.schema.json")]
    [InlineData("rules", "rules.schema.json")]
    [InlineData("diff", "diff.schema.json")]
    [InlineData("test", "test.schema.json")]
    [InlineData("settings_validate", "settings-validate.schema.json")]
    [InlineData("conform", "conform.schema.json")]
    [InlineData("plan_status", "plan-status.schema.json")]
    [InlineData("drift", "drift.schema.json")]
    [InlineData("dlp", "dlp.schema.json")]
    [InlineData("manifest", "manifest.schema.json")]
    public async Task A_tool_returns_the_stdout_of_the_command_and_it_matches_its_schema(string tool, string schema)
    {
        var plans = PlanFolder("status: draft\nreview: pending");
        var policies = Path.Combine(Fixtures, "dlp", "complete-permitted.json");
        var plan = Path.Combine(plans, "docs", "plans", "x");
        var (arguments, cli) = tool switch
        {
            "dlp" => (new Dictionary<string, object?> { ["paths"] = new[] { V1 }, ["policies"] = policies }, new[] { "dlp", "--format", "json", "--policies", policies, "--", V1 }),
            "manifest" => (new Dictionary<string, object?> { ["path"] = V1, ["new"] = V2 }, ["manifest", "--format", "json", "--", V1, V2]),
            "analyze" => (new Dictionary<string, object?> { ["paths"] = new[] { Fixtures } }, new[] { "analyze", "--format", "json", "--", Fixtures }),
            "conform" => (new Dictionary<string, object?> { ["plan"] = plan, ["solution"] = V1 }, ["conform", "--format", "json", "--", plan, V1]),
            "rules" => ([], ["rules", "--json"]),
            "diff" => (new Dictionary<string, object?> { ["old"] = V1, ["new"] = V2 }, ["diff", "--format", "json", "--", V1, V2]),
            "test" => (new Dictionary<string, object?> { ["path"] = Alm, ["tests"] = AlmTests }, ["test", "--format", "json", "--tests", AlmTests, "--", Alm]),
            "settings_validate" => (new Dictionary<string, object?> { ["solution"] = V1, ["settings"] = Valid }, ["settings", "validate", "--settings", Valid, "--format", "json", "--", V1]),
            "drift" => (new Dictionary<string, object?> { ["solution"] = "PowerOpsSeed", ["envs"] = new[] { DevFile, TestFile } }, ["drift", "--solution", "PowerOpsSeed", "--env", DevFile, "--env", TestFile, "--format", "json"]),
            _ => (new Dictionary<string, object?> { ["path"] = plans }, ["plan", "status", "--json", "--", plans]),
        };

        var result = await Call(tool, arguments);

        var expected = Cli(cli);
        Assert.False(result.IsError);
        // Analyze also returns its notes: alm-sample's .msapp has no Src (M44). Drift returns what it did not compare: the seed holds a table (M50).
        // Diff returns what it did not compare: neither seed version holds its canvas app's package (Wave I).
        Assert.Equal(tool is "analyze" or "drift" or "diff" ? 2 : 1, result.Content.Count);
        Assert.Equal(expected.Out, Text(result));
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load(schema), JsonNode.Parse(Text(result))!));
    }

    [Fact]
    public async Task Inventory_returns_the_http_actions_and_driver_of_alm_makers_and_none_of_its_hosts()
    {
        // The hosts of the fixture's literal HTTP URLs, read from its flow files so no host is written here.
        var hosts = Directory.GetFiles(Path.Combine(Alm, "Workflows"), "*.json")
            .SelectMany(f => System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(f), "\"uri\":\\s*\"([^\"@]*)\"").Select(m => m.Groups[1].Value))
            .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" ? uri.Host : null)
            .OfType<string>().Distinct().ToList();
        Assert.NotEmpty(hosts);

        var result = await Call("inventory", new() { ["paths"] = new[] { Alm } });

        Assert.False(result.IsError);
        var text = Text(result);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("inventory.schema.json"), JsonNode.Parse(text)!));
        var solution = JsonNode.Parse(text)!["solutions"]![0]!;
        Assert.NotEmpty(solution["httpActions"]!.AsArray());
        Assert.Contains("http-action", solution["licenceDrivers"]!.AsArray().Select(d => (string?)d!["id"]));
        Assert.All(hosts, h => Assert.DoesNotContain(h, text, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Cli(["inventory", "--format", "json", "--", Alm]).Out, text);
    }

    [Fact]
    public async Task Inventory_replaces_the_ids_in_the_agent_zips_reference_names()
    {
        var zip = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "new-ui", "v1.zip");

        var text = Text(await Call("inventory", new() { ["paths"] = new[] { zip } }));

        Assert.Contains("[id]", text, StringComparison.Ordinal);
        Assert.DoesNotMatch("[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}|[0-9a-fA-F]{32}", text);
    }

    [Fact]
    public async Task Plan_status_carries_the_reports_list_and_it_matches_the_schema()
    {
        var plans = PlanFolder("status: draft\nreview: pending");
        var folder = Path.Combine(plans, "docs", "plans", "x");
        File.WriteAllText(Path.Combine(folder, "verify.md"), $"state: ready\nplan-hash: {new string('a', 64)}\ninput: solutions/demo\nsolution-hash: {new string('b', 64)}\n");
        File.WriteAllText(Path.Combine(folder, "security-solution.md"), "state: blocked\n");

        var result = await Call("plan_status", new() { ["path"] = plans });

        Assert.False(result.IsError);
        var node = JsonNode.Parse(Text(result))!;
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("plan-status.schema.json"), node));
        var reports = node["plans"]![0]!["reports"]!.AsArray();
        Assert.Equal(["security-solution.md", "verify.md"], reports.Select(r => (string?)r!["file"]));
        Assert.Equal(["blocked", "ready"], reports.Select(r => (string?)r!["state"]));
        Assert.Null(reports[0]!["stale"]);
        Assert.True((bool?)reports[1]!["stale"]);
        Assert.Equal([null, "solutions/demo"], reports.Select(r => (string?)r!["input"]));
        Assert.Equal(["unknown", new string('b', 64)], reports.Select(r => (string?)r!["solutionHash"]));
        Assert.All(reports, r => Assert.Null(r!["solutionStale"]));
    }

    [Fact]
    public async Task Settings_generate_returns_the_settings_file_the_cli_prints()
    {
        var result = await Call("settings_generate", new() { ["solution"] = V1 });

        Assert.False(result.IsError);
        Assert.Equal(Cli("settings", "generate", "--", V1).Out, Text(result));
    }

    [Fact]
    public async Task Baseline_returns_the_file_the_cli_writes()
    {
        var file = Path.Combine(_temp, "baseline.json");
        Assert.Equal(0, Cli("baseline", Fixtures, "--out", file).Code);

        var result = await Call("baseline", new() { ["paths"] = new[] { Fixtures } });

        Assert.False(result.IsError);
        Assert.Equal(2, result.Content.Count);
        Assert.Equal(File.ReadAllText(file), Text(result));
        // The note of alm-sample's .msapp, which has no Src (M44), the PO034 note for its role (M60: it holds a plugin assembly), and, last, the seed's canvas package that the folder doesn't hold (M96).
        Assert.Contains("whose table use isn't read.\n", Text(result, 1));
        Assert.EndsWith("is not in the solution (canvas packages are kept out of Git by default; analyze the exported zip to check it).", Text(result, 1));
        Assert.Contains(": PO014, PO018 and PO036 not checked for canvas app 'CanvasApps/cat_devopskitsamplecanvasapp_c7ec5_DocumentUri.msapp': no Src/*.pa.yaml was read from its .msapp (an older app has none until it is resaved in Studio, and a file that isn't a zip, such as a Git LFS pointer, is not opened).", Text(result, 1));
    }

    [Fact]
    public async Task Analyze_and_diff_always_hide_urls_and_default_values_while_baseline_keeps_the_url()
    {
        var seed = Path.Combine(Fixtures, "powerops-seed-yaml", "v2");
        var analyze = await Call("analyze", new() { ["paths"] = new[] { seed } });
        var baseline = await Call("baseline", new() { ["paths"] = new[] { seed } });
        var (old, @new) = (EnvPair("old", "https://m61sentinel-old.example"), EnvPair("new", "https://m61sentinel-new.example"));
        var diff = await Call("diff", new() { ["old"] = old, ["new"] = @new });

        Assert.DoesNotContain("contoso.sharepoint.com", Text(analyze));
        Assert.Contains("[redacted URL]", Text(analyze));
        Assert.DoesNotContain("m61sentinel", Text(diff));
        Assert.Contains("defaultValue changed", Text(diff));
        Assert.Contains("contoso.sharepoint.com", Text(baseline));
    }

    private string EnvPair(string name, string defaultValue)
    {
        var folder = Path.Combine(_temp, name);
        Directory.CreateDirectory(Path.Combine(folder, "Other"));
        File.WriteAllText(Path.Combine(folder, "Other", "Solution.xml"), "<ImportExportXml><SolutionManifest><UniqueName>Demo</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>");
        var envDir = Path.Combine(folder, "environmentvariabledefinitions", "demo_A");
        Directory.CreateDirectory(envDir);
        File.WriteAllText(Path.Combine(envDir, "environmentvariabledefinition.xml"), $"<environmentvariabledefinition schemaname=\"demo_A\"><defaultvalue>{defaultValue}</defaultvalue></environmentvariabledefinition>");
        return folder;
    }

    // 3

    [Fact]
    public async Task Plan_facts_equals_the_cli_run_with_the_same_fake_and_matches_its_schema()
    {
        _fakes.PacBehavior = PlanFactsFakes().PacBehavior;

        var result = await Call("plan_facts");

        var expected = CliWith(PlanFactsFakes(), "plan", "facts");
        Assert.False(result.IsError);
        Assert.Single(result.Content);
        Assert.Equal(expected.Out, Text(result));
        Assert.Equal(2, _fakes.Pacs);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("plan-facts.schema.json"), JsonNode.Parse(Text(result))!));
    }

    [Fact]
    public async Task Drift_with_one_live_environment_and_one_snapshot_file_equals_the_cli_and_matches_its_schema()
    {
        _fakes.LiveBehavior = DriftFakes().LiveBehavior;

        var result = await Call("drift", new() { ["solution"] = "PowerOpsSeed", ["envs"] = new[] { "live-env", DevFile } });

        var expected = CliWith(DriftFakes(), "drift", "--solution", "PowerOpsSeed", "--env", "live-env", "--env", DevFile, "--format", "json");
        Assert.False(result.IsError);
        Assert.Equal(expected.Out, Text(result));
        Assert.Equal(1, _fakes.Lives);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("drift.schema.json"), JsonNode.Parse(Text(result))!));
    }

    [Fact]
    public async Task Deploy_plan_equals_the_cli_and_matches_its_schema_and_writes_nothing_without_save()
    {
        var folder = DeployFolder();
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;

        var result = await Call("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret });

        var expected = CliWith(TargetFakes(), "deploy", "plan", "--target", Secret, "--format", "json", "--planned-by", "agent", "--", folder);
        Assert.False(result.IsError);
        Assert.Single(result.Content);
        Assert.Equal(expected.Out, Text(result));
        Assert.Equal("agent", (string?)JsonNode.Parse(Text(result))!["plannedBy"]);
        Assert.Equal(1, _fakes.Targets);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("deploy-plan.schema.json"), JsonNode.Parse(Text(result))!));
        Assert.Equal(["PowerOpsSeed.settings.json", "PowerOpsSeed.zip"], Files(folder));
    }

    [Fact]
    public async Task Deploy_plan_of_an_unmanaged_zip_over_an_unmanaged_install_lists_what_stays()
    {
        var folder = DeployFolder(managed: false);
        static DeployTarget Unmanaged(string t, IReadOnlyList<string> s, IReadOnlyList<string> d) =>
            ReadTarget(t, s, d) with { Solutions = [.. ReadTarget(t, s, d).Solutions.Select(x => x with { Managed = false })] };
        _fakes.TargetBehavior = Unmanaged;

        var result = await Call("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret });

        var expected = CliWith(new Fakes { TargetBehavior = Unmanaged }, "deploy", "plan", "--target", Secret, "--format", "json", "--planned-by", "agent", "--", folder);
        Assert.False(result.IsError);
        Assert.Equal(expected.Out, Text(result));
        var plan = JsonNode.Parse(Text(result))!;
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("deploy-plan.schema.json"), plan));
        Assert.Equal(5, (int)plan["schemaVersion"]!);
        Assert.False((bool)plan["blocked"]!);
        var item = Assert.Single(plan["items"]!.AsArray())!;
        Assert.Equal(("stays", "info", "pops_sharedoffice365_6a2f1"), ((string?)item["kind"], (string?)item["severity"], (string?)item["subject"]));
    }

    private static string[] Files(string folder) => [.. Directory.EnumerateFileSystemEntries(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal)!];

    // 4

    [Fact]
    public async Task Exit_two_and_three_are_errors_with_the_error_line()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_temp, "empty")).FullName;
        var notZip = Path.Combine(_temp, "not.zip");
        File.WriteAllText(notZip, "not a zip");

        var analyze = await Call("analyze", new() { ["paths"] = new[] { empty } });
        var diff = await Call("diff", new() { ["old"] = notZip, ["new"] = V1 });

        Assert.True(analyze.IsError);
        Assert.StartsWith("error: no solutions found", Text(analyze));
        Assert.True(diff.IsError);
        Assert.StartsWith("error:", Text(diff));
    }

    [Fact]
    public async Task A_successful_plan_status_response_can_still_report_a_missing_review_or_body_change()
    {
        var repo = PlanFolder("status: approved\nreview: done");
        var folder = Path.Combine(repo, "docs", "plans", "x");
        var path = Path.Combine(folder, "plan.md");
        var review = Path.Combine(folder, "review.md");
        var hash = PowerOps.Core.Plans.PlanChecker.Check(path, repo).BodyHash;
        File.WriteAllText(review, $"plan-hash: {hash}\nmodel: test-fixture\nfresh-context: yes\n");
        Assert.Equal(0, Cli("plan", "sign-off", path).Code);
        Assert.Equal(0, Cli("plan", "status", path, "--json").Code);

        async Task CheckReport(string expectedSignature)
        {
            var cli = Cli("plan", "status", "--json", "--", path);
            Assert.Equal(1, cli.Code);
            var result = await Call("plan_status", new() { ["path"] = path });
            Assert.False(result.IsError);
            Assert.Equal(cli.Out, Text(result));
            var row = JsonNode.Parse(Text(result))!["plans"]![0]!;
            Assert.Equal("signed-off", (string?)row["status"]);
            Assert.Equal(expectedSignature, (string?)row["signOff"]);
            Assert.NotEmpty(row["violations"]!.AsArray());
        }

        var held = Path.Combine(repo, "withdrawn.md");
        File.Move(review, held);
        await CheckReport("valid");
        File.Move(held, review);
        File.AppendAllText(path, "Edited after review.\n");
        await CheckReport("changed");
        var tools = await _client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);
        var help = tools.Single(t => t.Name == "plan_status").Description;
        foreach (var field in new[] { "isError", "violations", "signOff", "review", "approval" })
        {
            Assert.Contains(field, help);
        }
    }

    [Fact]
    public async Task A_successful_conform_call_can_return_an_incomplete_draft()
    {
        var folder = Path.Combine(_temp, "empty-contract");
        Assert.Equal(0, Cli("plan", "init", folder).Code);
        var expected = Cli("conform", "--format", "json", "--", folder, V1);
        var result = await Call("conform", new() { ["plan"] = folder, ["solution"] = V1 });
        Assert.False(result.IsError);
        Assert.Equal(expected.Out, Text(result));
        Assert.Equal(1, expected.Code);
        using var report = JsonDocument.Parse(Text(result));
        Assert.Equal("incomplete", report.RootElement.GetProperty("status").GetString());
        Assert.Single(report.RootElement.GetProperty("notChecked").EnumerateArray());
    }

    [Fact]
    public async Task A_malformed_plan_is_an_error_that_still_holds_the_json()
    {
        var plans = PlanFolder("status: aproved\nreview: pending");

        var result = await Call("plan_status", new() { ["path"] = plans });

        Assert.True(result.IsError);
        Assert.Equal(2, result.Content.Count);
        Assert.Equal(Cli("plan", "status", "--json", "--", plans).Out, Text(result));
        using var doc = JsonDocument.Parse(Text(result));
        Assert.True(doc.RootElement.TryGetProperty("plans", out _));
        Assert.Equal("error: the command failed (exit code 2)", Text(result, 1));
    }

    [Fact]
    public async Task A_path_that_looks_like_a_help_option_is_a_path_not_found()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "/h is not an absolute path on Windows");

        await Refused("analyze", new() { ["paths"] = new[] { "/h" } }, "error: path not found: /h");
        await Refused("diff", new() { ["old"] = "/?", ["new"] = "/?" }, "error: path not found: /?");
        await Refused("settings_validate", new() { ["solution"] = "/h", ["settings"] = Valid }, "error: path not found: /h");
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;
        await Refused("deploy_plan", new() { ["folder"] = "/?", ["target"] = Secret }, "error: the folder argument is not an existing folder");
        Assert.Equal(0, _fakes.Targets);
    }

    private static int Findings(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.GetProperty("solutions").EnumerateArray().Sum(s => s.GetProperty("findings").GetArrayLength());
    }

    [Fact]
    public async Task Analyze_of_flow_limits_returns_PO037_to_PO040()
    {
        var result = await Call("analyze", new() { ["paths"] = new[] { Path.Combine(Fixtures, "flow-limits") } });

        Assert.False(result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var ids = doc.RootElement.GetProperty("solutions").EnumerateArray()
            .SelectMany(s => s.GetProperty("findings").EnumerateArray()).Select(f => f.GetProperty("ruleId").GetString());
        Assert.Equal(["PO037", "PO038", "PO039", "PO040"], ids.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Analyze_of_flow_secrets_returns_PO041_and_PO042()
    {
        var result = await Call("analyze", new() { ["paths"] = new[] { Path.Combine(Fixtures, "flow-secrets") } });

        Assert.False(result.IsError);
        using var doc = JsonDocument.Parse(Text(result));
        var ids = doc.RootElement.GetProperty("solutions").EnumerateArray()
            .SelectMany(s => s.GetProperty("findings").EnumerateArray()).Select(f => f.GetProperty("ruleId").GetString());
        Assert.Equal(["PO041", "PO042", "PO042"], ids.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Analyze_with_a_baseline_equals_the_cli_and_lists_fewer_findings()
    {
        var baseline = Path.Combine(_temp, "baseline.json");
        File.WriteAllText(baseline, Text(await Call("baseline", new() { ["paths"] = new[] { Fixtures } })));

        var without = await Call("analyze", new() { ["paths"] = new[] { Fixtures } });
        var with = await Call("analyze", new() { ["paths"] = new[] { Fixtures }, ["baseline"] = baseline });

        Assert.False(with.IsError);
        Assert.Equal(Cli("analyze", "--format", "json", "--baseline", baseline, "--", Fixtures).Out, Text(with));
        Assert.True(Findings(Text(with)) < Findings(Text(without)));
    }

    // 5

    [Fact]
    public async Task A_value_that_starts_with_a_dash_is_refused()
    {
        await Refused("analyze", new() { ["paths"] = new[] { "--help" } }, "error: paths 1: a value that starts with - or @ is refused");
        await Refused("analyze", new() { ["paths"] = new[] { V1 }, ["baseline"] = "-x" }, "error: baseline: a value that starts with - or @ is refused");
    }

    [Fact]
    public async Task Problems_are_all_reported_at_once_with_field_names_only()
    {
        await Refused("diff", new() { ["old"] = 5, ["extra"] = 1 }, "error: extra: unknown field", "error: old: must be a string", "error: new: missing");
        await Refused("analyze", new() { ["paths"] = new[] { V1, "relative", "" } }, "error: paths 3: must not be empty", "error: paths 2: must be an absolute path");
    }

    [Fact]
    public async Task An_unknown_field_is_named_by_its_first_64_characters_at_most()
    {
        var plain = new string('k', 100_000);
        var paired = new string('k', 63) + "\U0001F600" + new string('k', 100);
        foreach (var (key, echoed) in new[] { (plain, plain[..64]), (paired, paired[..63]) })
        {
            var result = await Call("rules", new() { [key] = 1 });

            Assert.True(result.IsError);
            Assert.Equal($"error: {echoed}: unknown field", Text(result));
            Assert.True(Text(result).Length <= 7 + 64 + 15);
        }
    }

    [Fact]
    public async Task A_relative_path_is_refused()
    {
        await Refused("diff", new() { ["old"] = "old.zip", ["new"] = V2 }, "error: old: must be an absolute path");
    }

    [Fact]
    public async Task A_wrong_type_is_refused()
    {
        await Refused("analyze", new() { ["paths"] = V1 }, "error: paths: must be a list of strings");
        await Refused("analyze", new() { ["paths"] = new object[] { V1, 1 } }, "error: paths: must be a list of strings");
        await Refused("diff", new() { ["old"] = 5, ["new"] = V2 }, "error: old: must be a string");
    }

    [Fact]
    public async Task A_missing_or_null_required_field_is_refused()
    {
        await Refused("diff", new() { ["old"] = V1 }, "error: new: missing");
        await Refused("diff", new() { ["old"] = V1, ["new"] = null }, "error: new: missing");
        await Refused("plan_status", null, "error: path: missing");
        await Refused("analyze", new() { ["paths"] = Array.Empty<string>() }, "error: paths: give at least 1");
    }

    [Fact]
    public async Task An_empty_string_is_refused()
    {
        await Refused("plan_status", new() { ["path"] = "" }, "error: path: must not be empty");
        await Refused("plan_status", new() { ["path"] = "  " }, "error: path: must not be empty");
    }

    [Fact]
    public async Task An_unknown_field_is_refused()
    {
        await Refused("rules", new() { ["format"] = "text" }, "error: format: unknown field");
    }

    [Fact]
    public async Task Null_for_an_optional_field_is_the_same_as_leaving_it_out()
    {
        var absent = await Call("analyze", new() { ["paths"] = new[] { V1 } });
        var given = await Call("analyze", new() { ["paths"] = new[] { V1 }, ["baseline"] = null });

        Assert.False(given.IsError);
        Assert.Equal(Text(absent), Text(given));
    }

    [Fact]
    public async Task An_unknown_tool_is_a_protocol_error_not_a_tool_error()
    {
        await Assert.ThrowsAsync<McpProtocolException>(async () => await Call("nope"));
    }

    // 5, with fakes

    [Theory]
    [InlineData(@"\\host\share\x")]
    public async Task A_network_path_is_refused_as_a_path_and_as_an_env_entry_and_nothing_runs(string path)
    {
        await Refused("analyze", new() { ["paths"] = new[] { path } }, @"error: paths 1: a network or device path (starting with two \ or / characters) is refused");
        await Refused("drift", new() { ["solution"] = "S", ["envs"] = new[] { path, DevFile } }, @"error: envs 1: a network or device path (starting with two \ or / characters) is refused");

        Assert.Equal(0, _fakes.Total);
    }

    // S-5: a control character in any string is refused with the field's label, never the value (an LF would forge an error: line).
    [Theory]
    [InlineData("plan_status", "path", "NUL", "path")]
    [InlineData("plan_status", "path", "LF", "path")]
    [InlineData("plan_status", "path", "CR", "path")]
    [InlineData("drift", "solution", "TAB", "solution")]
    [InlineData("drift", "solution", "DEL", "solution")]
    [InlineData("drift", "solution", "NEL", "solution")]
    [InlineData("drift", "envs", "LF", "envs 1")]
    [InlineData("deploy_plan", "target", "LF", "target")]
    public async Task A_string_with_a_control_character_is_refused_and_nothing_runs(string tool, string field, string character, string label)
    {
        var bad = character switch
        {
            "NUL" => "\0",
            "LF" => "\nerror: forged",
            "CR" => "\r",
            "TAB" => "\t",
            "DEL" => "\u007f",
            _ => "\u0085",
        };
        var value = (field == "path" ? Path.Combine(_temp, "a") : "a") + bad + "b";
        Dictionary<string, object?> arguments = (tool, field) switch
        {
            ("plan_status", _) => new() { ["path"] = value },
            ("drift", "solution") => new() { ["solution"] = value, ["envs"] = new[] { DevFile, TestFile } },
            ("drift", _) => new() { ["solution"] = "S", ["envs"] = new[] { value, TestFile } },
            _ => new() { ["folder"] = _temp, ["target"] = value },
        };

        await Refused(tool, arguments, $"error: {label}: must not hold a control character");

        Assert.Equal(0, _fakes.Total);
        Assert.Empty(_ran);
    }

    [Theory]
    [InlineData(4097, true)]
    [InlineData(4096, false)]
    public async Task A_string_over_4096_characters_is_refused_and_one_of_4096_is_not_refused_by_the_cap(int length, bool refused)
    {
        var path = Path.Combine(_temp, new string('a', length - _temp.Length - 1));
        Assert.Equal(length, path.Length);

        var result = await Call("plan_status", new() { ["path"] = path });

        if (refused)
        {
            AssertRefused(result, "error: path: longer than 4096 characters");
            Assert.Empty(_ran);
        }
        else
        {
            Assert.DoesNotContain("longer than", Text(result, result.Content.Count - 1));
        }
    }

    [Fact]
    public async Task The_length_cap_counts_code_points_as_the_schemas_maxLength_does()
    {
        var path = Path.Combine(_temp, string.Concat(Enumerable.Repeat("\U0001F600", 4096 - _temp.Length - 1)));
        Assert.Equal(4096, path.EnumerateRunes().Count());

        var result = await Call("plan_status", new() { ["path"] = path });

        Assert.DoesNotContain("longer than", Text(result, result.Content.Count - 1));
    }

    [Fact]
    public async Task Every_text_field_advertises_the_length_cap_and_every_list_its_item_cap()
    {
        var tools = (await _client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken)).Select(t => t.ProtocolTool).ToList();

        foreach (var (name, property) in tools.SelectMany(t => t.InputSchema.GetProperty("properties").EnumerateObject().Select(p => (p.Name, p.Value))))
        {
            switch (property.GetProperty("type").GetString())
            {
                case "string":
                    Assert.Equal(4096, property.GetProperty("maxLength").GetInt32());
                    break;
                case "array":
                    Assert.Equal(4096, property.GetProperty("items").GetProperty("maxLength").GetInt32());
                    Assert.Equal(name == "envs" ? 10 : 50, property.GetProperty("maxItems").GetInt32());
                    break;
                default:
                    Assert.False(property.TryGetProperty("maxLength", out _));
                    break;
            }
        }
    }

    [Theory]
    [InlineData("analyze", 51, true)]
    [InlineData("analyze", 50, false)]
    [InlineData("drift", 11, true)]
    [InlineData("drift", 10, false)]
    public async Task More_than_50_paths_or_10_envs_are_refused_and_that_many_are_not_refused_by_the_cap(string tool, int count, bool refused)
    {
        Dictionary<string, object?> arguments = tool == "analyze"
            ? new() { ["paths"] = Enumerable.Repeat(V1, count).ToArray() }
            : new() { ["solution"] = "S", ["envs"] = Enumerable.Repeat(DevFile, count).ToArray() };

        var result = await Call(tool, arguments);

        if (refused)
        {
            AssertRefused(result, tool == "analyze" ? "error: paths: give at most 50" : "error: envs: give at most 10");
            Assert.Equal(0, _fakes.Total);
            Assert.Empty(_ran);
        }
        else
        {
            Assert.DoesNotContain("give at most", Text(result, result.Content.Count - 1));
        }
    }

    [Fact]
    public async Task A_pair_of_surrogates_that_spells_one_character_is_valid_text()
    {
        var result = await Call("plan_status", new() { ["path"] = Path.Combine(_temp, "\U0001F600") });

        var text = Text(result, result.Content.Count - 1);
        Assert.DoesNotContain("unpaired surrogate", text);
        Assert.DoesNotContain("control character", text);
    }

    [Fact]
    public async Task A_response_file_in_target_or_folder_is_refused_and_nothing_runs_or_is_written()
    {
        var folder = DeployFolder();
        var (a, b) = (Path.Combine(_temp, "a.json"), Path.Combine(_temp, "b.json"));
        var response = Path.Combine(_temp, "args.rsp");
        File.WriteAllText(response, string.Join("\n", "--save", a, "--out", b, "--apply") + "\n");

        await Refused("deploy_plan", new() { ["folder"] = folder, ["target"] = "@" + response }, "error: target: a value that starts with - or @ is refused");
        await Refused("deploy_plan", new() { ["folder"] = "@" + response, ["target"] = Secret }, "error: folder: a value that starts with - or @ is refused");

        Assert.Equal(0, _fakes.Total);
        Assert.False(File.Exists(a));
        Assert.False(File.Exists(b));
    }

    [Fact]
    public async Task A_bad_env_entry_is_refused_and_nothing_runs()
    {
        var file = Path.Combine(_temp, "snapshot.txt");
        File.WriteAllText(file, "{}");

        await Refused("drift", new() { ["solution"] = "S", ["envs"] = new[] { "-x", DevFile } }, "error: envs 1: a value that starts with - or @ is refused");
        await Refused("drift", new() { ["solution"] = "S", ["envs"] = new[] { DevFile, "" } }, "error: envs 2: must not be empty");
        await Refused("drift", new() { ["solution"] = "S", ["envs"] = new[] { "rel/snap.json", DevFile } }, "error: envs 1: must be an absolute path");
        await Refused("drift", new() { ["solution"] = "S", ["envs"] = new[] { file, DevFile } }, "error: envs 1: an entry that names a file must end in .json");
        await Refused("drift", new() { ["solution"] = "S", ["envs"] = new[] { DevFile } }, "error: envs: give at least 2");

        Assert.Equal(0, _fakes.Total);
    }

    [Fact]
    public async Task A_drift_env_with_a_path_separator_that_is_not_a_url_or_a_file_is_a_tool_error_and_nothing_is_read()
    {
        await Refused("drift", new() { ["solution"] = "PowerOpsSeed", ["envs"] = new[] { DevFile, "bad/emptydir" } },
            "error: --env 2: not a snapshot file or an environment; a value with a path separator must be a URL or an existing file");

        Assert.Equal(0, _fakes.Total);
    }

    [Fact]
    public async Task The_same_calls_with_clean_values_reach_the_fakes_once()
    {
        _fakes.LiveBehavior = DriftFakes().LiveBehavior;
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;

        Assert.False((await Call("drift", new() { ["solution"] = "PowerOpsSeed", ["envs"] = new[] { "live-env", DevFile } })).IsError);
        Assert.Equal((1, 0), (_fakes.Lives, _fakes.Targets));
        Assert.False((await Call("deploy_plan", new() { ["folder"] = DeployFolder(), ["target"] = Secret })).IsError);
        Assert.Equal((1, 1), (_fakes.Lives, _fakes.Targets));
    }

    // 6

    [Fact]
    public async Task Save_writes_exactly_one_new_file_holding_the_result()
    {
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;
        var folder = DeployFolder();
        var before = Files(folder);

        var result = await Call("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "plan.json" });

        Assert.False(result.IsError);
        Assert.Single(result.Content);
        Assert.Equal([.. before, "plan.json"], Files(folder));
        var bytes = File.ReadAllBytes(Path.Combine(folder, "plan.json"));
        Assert.NotEqual(0xEF, bytes[0]);
        Assert.Equal(Text(result), new System.Text.UTF8Encoding(false).GetString(bytes));
        Assert.Equal("agent", (string?)JsonNode.Parse(bytes)!["plannedBy"]);
    }

    [Fact]
    public async Task Save_refuses_an_existing_file_or_folder_before_the_target_is_read()
    {
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;
        var folder = DeployFolder();
        File.WriteAllText(Path.Combine(folder, "plan.json"), "keep");
        Directory.CreateDirectory(Path.Combine(folder, "dir.json"));

        await Refused("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "plan.json" }, "error: save: the file already exists in folder");
        await Refused("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "dir.json" }, "error: save: the file already exists in folder");

        Assert.Equal(0, _fakes.Targets);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(folder, "plan.json")));
    }

    // M28: a link at `save` is not written through; CreateNew already refuses it.
    [Fact]
    public async Task Save_onto_a_link_to_an_existing_file_is_refused_and_the_file_is_unchanged()
    {
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;
        var folder = DeployFolder();
        var victim = Path.Combine(_temp, "victim.txt");
        File.WriteAllText(victim, "victim");
        Links.Create(Path.Combine(folder, "plan.json"), victim);
        var before = Files(folder);

        await Refused("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "plan.json" }, "error: save: the file already exists in folder");

        Assert.Equal("victim", File.ReadAllText(victim));
        Assert.Equal(before, Files(folder));
    }

    [Fact]
    public async Task Save_onto_a_dangling_link_is_refused_and_nothing_is_created_behind_it()
    {
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;
        var folder = DeployFolder();
        var missing = Path.Combine(_temp, "missing.txt");
        Links.Create(Path.Combine(folder, "plan.json"), missing);
        var before = Files(folder);

        await Refused("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "plan.json" }, "error: save: the file already exists in folder");

        Assert.False(File.Exists(missing));
        Assert.Equal(before, Files(folder));
        Assert.Equal(missing, new FileInfo(Path.Combine(folder, "plan.json")).LinkTarget);
    }

    [Theory]
    [InlineData("..\\plan.json", "error: save: must be a file name of letters, digits, '.', '_' and '-' that ends in .json")]
    [InlineData("../plan.json", "error: save: must be a file name of letters, digits, '.', '_' and '-' that ends in .json")]
    [InlineData("plan.txt", "error: save: must be a file name of letters, digits, '.', '_' and '-' that ends in .json")]
    [InlineData("plan.json\n", "error: save: must not hold a control character")]
    [InlineData("plan.Settings.json", "error: save: a name that ends in .settings.json is refused")]
    [InlineData("nul.plan.json", "error: save: a Windows device name is refused")]
    [InlineData("Lpt1.json", "error: save: a Windows device name is refused")]
    [InlineData("Plan.Settings.JSON", "error: save: must be a file name of letters, digits, '.', '_' and '-' that ends in .json")]
    public async Task Save_refuses_a_bad_name_before_the_target_is_read(string save, string line)
    {
        _fakes.TargetBehavior = TargetFakes().TargetBehavior;
        var folder = DeployFolder();

        await Refused("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = save }, line);

        Assert.Equal(0, _fakes.Targets);
        Assert.Equal(["PowerOpsSeed.settings.json", "PowerOpsSeed.zip"], Files(folder));
    }

    [Fact]
    public async Task A_save_that_cannot_be_written_is_an_error_after_the_json_and_never_replaces_the_file()
    {
        var folder = DeployFolder();
        _fakes.TargetBehavior = (t, s, d) =>
        {
            // The file appears between the check and the write: CreateNew must not replace it.
            File.WriteAllText(Path.Combine(folder, "plan.json"), "late");
            return ReadTarget(t, s, d);
        };

        var result = await Call("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "plan.json" });

        Assert.True(result.IsError);
        Assert.Equal(2, result.Content.Count);
        Assert.StartsWith("{", Text(result));
        Assert.Equal("error: save: the plan file was not saved (it exists, or the folder is not writable)", Text(result, 1));
        Assert.Equal("late", File.ReadAllText(Path.Combine(folder, "plan.json")));
    }

    [Fact]
    public async Task A_plan_that_exits_2_writes_no_file()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp, "no-zips")).FullName;

        var result = await Call("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret, ["save"] = "plan.json" });

        Assert.True(result.IsError);
        Assert.Empty(Files(folder));
        Assert.Equal(0, _fakes.Targets);
    }

    // 7, through the server

    // A forwarded line that starts with "error:" must not pass the filter: the CLI prefixes every forwarded line.
    private static readonly string Forwarded = $"az said {Secret} account admin@contoso.com\nerror: {Secret} admin@contoso.com";

    private static void AssertNoForwardedText(CallToolResult result)
    {
        Assert.True(result.IsError);
        var all = string.Concat(result.Content.Select(c => ((TextContentBlock)c).Text));
        Assert.DoesNotContain("secret-host", all);
        Assert.DoesNotContain("admin@contoso.com", all);
        Assert.DoesNotContain("az said", all);
    }

    [Fact]
    public async Task Text_forwarded_from_a_failed_live_read_never_reaches_the_result()
    {
        _fakes.LiveBehavior = (_, _) => throw new DriftReadException("the read failed", Forwarded);

        var result = await Call("drift", new() { ["solution"] = "PowerOpsSeed", ["envs"] = new[] { "live-env", DevFile } });

        Assert.Equal(1, _fakes.Lives);
        AssertNoForwardedText(result);
    }

    [Fact]
    public async Task Text_forwarded_from_a_failed_target_read_never_reaches_the_result()
    {
        _fakes.TargetBehavior = (_, _, _) => throw new DriftReadException("the read failed", Forwarded);

        var result = await Call("deploy_plan", new() { ["folder"] = DeployFolder(), ["target"] = Secret });

        Assert.Equal(1, _fakes.Targets);
        AssertNoForwardedText(result);
    }

    // 8

    [Fact]
    public async Task A_blocked_deploy_plan_does_not_hold_up_the_other_requests()
    {
        var folder = DeployFolder();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var timeout = TimeSpan.FromSeconds(20);
        _fakes.TargetBehavior = (t, s, d) =>
        {
            entered.Set();
            Assert.True(release.Wait(timeout, TestContext.Current.CancellationToken), "the test never released the target read");
            return ReadTarget(t, s, d);
        };

        var first = Call("deploy_plan", new() { ["folder"] = folder, ["target"] = Secret });
        try
        {
            Assert.True(entered.Wait(timeout, TestContext.Current.CancellationToken));
            var tools = await _client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken).AsTask().WaitAsync(timeout, TestContext.Current.CancellationToken);
            var rules = await Call("rules").WaitAsync(timeout, TestContext.Current.CancellationToken);
            Assert.Equal(ToolNames.Length, tools.Count);
            Assert.False(rules.IsError);
            Assert.False(first.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.False((await first.WaitAsync(timeout, TestContext.Current.CancellationToken)).IsError);
    }

    // The SDK's own client sends no notifications/cancelled, so this speaks JSON-RPC over the pipes.
    [Fact]
    public async Task A_cancelled_deploy_plan_does_not_write_the_plan_file()
    {
        var folder = DeployFolder();
        var timeout = TimeSpan.FromSeconds(20);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        var seen = new TaskCompletionSource<CancellationToken>();
        var fakes = new Fakes
        {
            TargetBehavior = (t, s, d) =>
            {
                entered.Set();
                Assert.True(release.Wait(timeout), "the test never released the target read");
                return ReadTarget(t, s, d);
            },
        };
        var options = McpCommand.Options(fakes.Pac, fakes.Live, fakes.Target, deployAgents: fakes.Agents);
        var inner = options.Handlers.CallToolHandler!;
        options.Handlers.CallToolHandler = async (context, token) =>
        {
            seen.TrySetResult(token);
            try
            {
                return await inner(context, token);
            }
            finally
            {
                done.Set();
            }
        };
        var clientToServer = new Pipe();
        var serverToClient = new Pipe();
        await using var server = McpServer.Create(new StreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()), options);
        var run = server.RunAsync(TestContext.Current.CancellationToken);
        using var writer = new StreamWriter(clientToServer.Writer.AsStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
        using var reader = new StreamReader(serverToClient.Reader.AsStream(), Encoding.UTF8);
        try
        {
            await Send(writer, """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""");
            Assert.NotNull(await reader.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(timeout, TestContext.Current.CancellationToken));
            await Send(writer, """{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            await Send(writer, JsonSerializer.Serialize(new
            {
                jsonrpc = "2.0",
                id = 2,
                method = "tools/call",
                @params = new { name = "deploy_plan", arguments = new { folder, target = Secret, save = "plan.json" } },
            }));
            Assert.True(entered.Wait(timeout, TestContext.Current.CancellationToken));

            await Send(writer, """{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2,"reason":"test"}}""");
            var token = await seen.Task.WaitAsync(timeout, TestContext.Current.CancellationToken);
            Assert.True(token.WaitHandle.WaitOne(timeout), "the handler's token was never cancelled");
        }
        finally
        {
            release.Set();
        }

        Assert.True(done.Wait(timeout, TestContext.Current.CancellationToken));
        Assert.Equal(["PowerOpsSeed.settings.json", "PowerOpsSeed.zip"], Files(folder));
        writer.Close();
        try
        {
            await run.WaitAsync(timeout, TestContext.Current.CancellationToken);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static Task Send(StreamWriter writer, string line) => writer.WriteLineAsync(line.AsMemory(), TestContext.Current.CancellationToken);

    // 7

    [Fact]
    public void Exit_one_with_no_output_is_an_error()
    {
        var result = McpCommand.Result(1, "", "");

        Assert.True(result.IsError);
        Assert.Equal("error: the command failed (exit code 1)", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public void An_error_with_no_error_line_gets_one()
    {
        var result = McpCommand.Result(3, "", "pac said something\n  | and more\n");

        Assert.True(result.IsError);
        Assert.Equal("error: the command failed (exit code 3)", Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text);
    }

    [Fact]
    public void Only_the_error_lines_of_stderr_are_kept_after_the_output()
    {
        var result = McpCommand.Result(2, "{}", "forwarded text\r\nerror: one\r\n  | indented\nerror: two\n");

        Assert.True(result.IsError);
        Assert.Equal(["{}", "error: one\nerror: two"], result.Content.Select(c => ((TextContentBlock)c).Text));
    }

    [Fact]
    public void Note_and_warning_lines_are_kept_after_the_output_and_forwarded_text_is_not()
    {
        var result = McpCommand.Result(0, "{}", "note: x\n  | note: forwarded\nwarning: y\nsomething else\n");

        Assert.False(result.IsError);
        Assert.Equal(["{}", "note: x\nwarning: y"], result.Content.Select(c => ((TextContentBlock)c).Text));
    }

    [Fact]
    public void Error_lines_come_before_note_lines_and_a_note_alone_still_gets_the_generic_error()
    {
        Assert.Equal(["error: e\nnote: n"], Result(2, "", "note: n\nerror: e\n"));
        Assert.Equal(["error: the command failed (exit code 3)\nnote: x"], Result(3, "", "note: x"));
        Assert.True(McpCommand.Result(3, "", "note: x").IsError);

        static string[] Result(int code, string stdout, string stderr) => [.. McpCommand.Result(code, stdout, stderr).Content.Select(c => ((TextContentBlock)c).Text)];
    }

    [Fact]
    public async Task Analyze_returns_the_note_for_a_link_inside_the_solution()
    {
        var sol = Path.Combine(_temp, "linked");
        Directory.CreateDirectory(sol);
        foreach (var file in Directory.EnumerateFiles(V1, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(sol, Path.GetRelativePath(V1, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        try
        {
            File.CreateSymbolicLink(Path.Combine(sol, "Link.txt"), Path.Combine(sol, "Other", "Solution.xml"));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Symbolic links are not available here.");
        }

        var result = await Call("analyze", new() { ["paths"] = new[] { sol } });

        Assert.Equal(2, result.Content.Count);
        // The note names the link with "/" on every OS; the seed's missing canvas package (M96) gives the second.
        var notes = Text(result, 1).Split('\n');
        Assert.Equal($"note: {sol.Replace('\\', '/')}/Link.txt: a link inside the solution, not followed and not read", notes[0]);
        Assert.EndsWith("its package CanvasApps/pops_workitems_2af60_DocumentUri.msapp is not in the solution (canvas packages are kept out of Git by default; analyze the exported zip to check it).", Assert.Single(notes[1..]));
    }

    [Fact]
    public async Task Analyze_returns_the_not_checked_note()
    {
        var folder = Path.Combine(_temp, "viewfields");
        Directory.CreateDirectory(Path.Combine(folder, "Other"));
        File.WriteAllText(Path.Combine(folder, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest>
              <UniqueName>Demo</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
              <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
            </SolutionManifest></ImportExportXml>
            """);
        foreach (var (id, name, value) in new[] { ("00000000-0000-0000-0000-0000000000d1", "Webapi/demo_item/enabled", "true"), ("00000000-0000-0000-0000-0000000000d2", "Webapi/demo_item/UseFieldsFromView", "True") })
        {
            Directory.CreateDirectory(Path.Combine(folder, "powerpagecomponents", id));
            File.WriteAllText(Path.Combine(folder, "powerpagecomponents", id, "powerpagecomponent.xml"), $$"""
                <powerpagecomponent powerpagecomponentid="{{id}}">
                  <content>{"value":"{{value}}"}</content>
                  <name>{{name}}</name>
                  <powerpagecomponenttype>9</powerpagecomponenttype>
                </powerpagecomponent>
                """);
        }

        var result = await Call("analyze", new() { ["paths"] = new[] { folder } });

        Assert.False(result.IsError);
        Assert.Equal(2, result.Content.Count);
        Assert.StartsWith("note: ", Text(result, 1));
        Assert.EndsWith(": PO020 not checked for table 'demo_item': UseFieldsFromView is True, and the view that holds the columns is not read.", Text(result, 1));
    }

    [Fact]
    public async Task Analyze_returns_the_canvas_note()
    {
        var folder = Path.Combine(_temp, "canvas-seed");
        foreach (var f in Directory.EnumerateFiles(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed", "v2"), "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(folder, Path.GetRelativePath(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed", "v2"), f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }

        SolutionZip.Msapp(Path.Combine(folder, "CanvasApps", "pops_workitems_2af60_DocumentUri.msapp"), ("Header.json", "{}"));

        var result = await Call("analyze", new() { ["paths"] = new[] { folder } });

        Assert.False(result.IsError);
        Assert.Equal(2, result.Content.Count);
        Assert.StartsWith("note: ", Text(result, 1));
        Assert.EndsWith(": PO014, PO018 and PO036 not checked for canvas app 'CanvasApps/pops_workitems_2af60_DocumentUri.msapp': no Src/*.pa.yaml was read from its .msapp (an older app has none until it is resaved in Studio, and a file that isn't a zip, such as a Git LFS pointer, is not opened).", Text(result, 1));
    }

    [Fact]
    public void Exit_one_with_a_report_is_not_an_error_and_a_code_beyond_three_is()
    {
        Assert.False(McpCommand.Result(1, "{}", "").IsError);
        Assert.True(McpCommand.Result(4, "{}", "").IsError);
    }

    // M19: deploy_apply. Each elicitation test builds its own server and client over the same fakes (a client declares its capabilities at connect).

    private const string TargetName = "Contoso Test";
    private const string GuardLine = "error: apply: an import is already running in this server; nothing was imported";
    private const string Hint = "error: apply: to import without the form, the user runs: powerops deploy apply <plan file> --target <environment id or URL> --apply";
    private const string AskAgainHint = "error: apply: tell the user about this refusal; only after their yes to that environment given after it, and never if they declined the form, run: powerops deploy apply <plan file> --target <environment id or URL> --apply --require-reviews";
    private const string Declined = "error: apply: the confirmation form was declined; nothing was imported";
    private const string Cancelled = "error: apply: the confirmation form was cancelled; nothing was imported";
    private const string WrongName = "error: apply: the name typed in the form is not the plan's target; nothing was imported";
    private const string FormFailed = "error: apply: the confirmation form failed; nothing was imported";
    private const string NotApplicable = "error: apply: the plan file cannot be applied; nothing was imported";
    private const string DryRunFailed = "error: apply: the dry run did not pass, so no form was sent; nothing was imported";
    private const string OtherName = "Other Name";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

    // The server here answers server/discover, but a loaded runner can take longer than the SDK's 5 s probe timeout, and the client then falls back to initialize, which a pinned 2026-07-28 refuses.
    private static readonly TimeSpan NoProbeTimeout = Timeout.InfiniteTimeSpan;

    private static readonly string[] Revisions = ["2026-07-28", "2025-06-18"];

    private readonly ConcurrentQueue<string[]> _imports = [];

    // What the client's form handler does: answers at once, or (with no answer function) holds each form open until the test answers it.
    private sealed class Forms(Func<ElicitRequestParams, ElicitResult>? answer = null)
    {
        private readonly ConcurrentQueue<TaskCompletionSource<ElicitResult>> _held = [];
        private readonly SemaphoreSlim _opened = new(0);

        public ConcurrentQueue<ElicitRequestParams> Seen { get; } = [];

        public async ValueTask<ElicitResult> Handle(ElicitRequestParams? request, CancellationToken cancellationToken)
        {
            Seen.Enqueue(request!);
            if (answer is not null)
            {
                return answer(request!);
            }

            var held = new TaskCompletionSource<ElicitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _held.Enqueue(held);
            _opened.Release();
            return await held.Task.WaitAsync(cancellationToken);
        }

        // The oldest form that is open, to be answered by the test.
        public async Task<TaskCompletionSource<ElicitResult>> Next()
        {
            Assert.True(await _opened.WaitAsync(Wait, TestContext.Current.CancellationToken), "no form was sent");
            Assert.True(_held.TryDequeue(out var held));
            return held;
        }
    }

    // For a call that must not send a form: if it does, the test fails on what it sees instead of waiting for an answer.
    private static Forms NoFormExpected() => new(_ => new ElicitResult { Action = "cancel" });

    private sealed class Pair(McpServer server, Task run, McpClient client, ConcurrentQueue<string[]> ran, PipeWriter input) : IAsyncDisposable
    {
        public McpClient Client => client;

        // The server's run, and the client's end of its input: completing the writer is what a client that closes stdin does.
        public Task Run => run;

        public PipeWriter Input => input;

        // Every argument list the server passed to Program.Run.
        public ConcurrentQueue<string[]> Ran => ran;

        public async ValueTask DisposeAsync()
        {
            await client.DisposeAsync();
            await server.DisposeAsync();
            try
            {
                await run;
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    private static async Task<Pair> Connect(Fakes fakes, string revision, Forms forms, ElicitationCapability? elicitation = null, Action<string[]>? onRan = null)
    {
        var ran = new ConcurrentQueue<string[]>();
        var (clientToServer, serverToClient) = (new Pipe(), new Pipe());
        var server = McpServer.Create(new StreamServerTransport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()), McpCommand.Options(fakes.Pac, fakes.Live, fakes.Target, a =>
        {
            ran.Enqueue(a);
            onRan?.Invoke(a);
        }, fakes.Agents));
        var run = server.RunAsync();
        var client = await McpClient.CreateAsync(
            new StreamClientTransport(clientToServer.Writer.AsStream(), serverToClient.Reader.AsStream()),
            new McpClientOptions { ProtocolVersion = revision, DiscoverProbeTimeout = NoProbeTimeout, Capabilities = elicitation is null ? null : new ClientCapabilities { Elicitation = elicitation }, Handlers = new McpClientHandlers { ElicitationHandler = forms.Handle } },
            cancellationToken: TestContext.Current.CancellationToken);
        return new Pair(server, run, client, ran, clientToServer.Writer);
    }

    private static Task<CallToolResult> Apply(Pair pair, Dictionary<string, object?> arguments) => pair.Client.CallToolAsync("deploy_apply", arguments, cancellationToken: TestContext.Current.CancellationToken).AsTask();

    private static Dictionary<string, object?> ApplyArgs(string planFile, bool? apply = true)
    {
        var arguments = new Dictionary<string, object?> { ["planFile"] = planFile, ["target"] = Secret };
        if (apply is not null)
        {
            arguments["apply"] = apply;
        }

        return arguments;
    }

    private static ElicitResult Accepted(string name) => new() { Action = "accept", Content = new Dictionary<string, JsonElement> { ["environment"] = JsonSerializer.SerializeToElement(name) } };

    // A plan file saved by deploy plan --save with the fakes, beside the seed zip and its settings file.
    private (string Folder, string PlanFile) SavedPlan(bool reviewed = true)
    {
        var folder = DeployFolder();
        var planFile = Path.Combine(folder, "plan.json");
        if (reviewed)
        {
            Reviewed(Path.Combine(folder, "PowerOpsSeed.zip"));
        }

        Assert.Equal(0, CliWith(TargetFakes(), "deploy", "plan", "--target", Secret, "--save", planFile, "--", folder).Code);
        return (folder, planFile);
    }

    private string Reviewed(string zip, string? deployZip = null) =>
        DeployTestBase.WriteReviews(_temp, zip, "m-" + Guid.NewGuid().ToString("N"), deployZip);

    private static void EditPlan(string planFile, Action<JsonObject> edit)
    {
        var plan = JsonNode.Parse(File.ReadAllText(planFile))!.AsObject();
        edit(plan);
        File.WriteAllText(planFile, plan.ToJsonString());
    }

    // The target once an import has run: the seed at the version of DeployFolder's zip.
    private static DeployTarget ReadAfterImport(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies)
    {
        var read = ReadTarget(target, solutions, dependencies);
        return read with { Solutions = [.. read.Solutions.Select(s => s with { Version = "1.0.0.1" })] };
    }

    // The fakes of a tenant that matches the plan, and a pac that records the imports it is asked for.
    // The first read after an import returned answers the import's version: keyed on an import having run, not on a read count (through the form the target is read twice before any import),
    // and only that read, so a later call of the same test, and a read made while an import is still running, start from the plan's tenant again.
    private void ImportFakes(Func<int, PacResult>? pac = null)
    {
        var imported = 0;
        _fakes.TargetBehavior = (t, s, d) => Interlocked.Exchange(ref imported, 0) == 1 ? ReadAfterImport(t, s, d) : ReadTarget(t, s, d);
        _fakes.PacBehavior = a =>
        {
            _imports.Enqueue([.. a]);
            var result = pac?.Invoke(_imports.Count) ?? Ok("imported\n");
            Interlocked.Exchange(ref imported, 1);
            return result;
        };
    }

    // The in-process route the tool takes (mcp, and the approved hash for an apply), so its output can be compared with the tool's.
    private static (int Code, string Out, string Err) ViaTool(Fakes fakes, string? approvedHash, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        return (Program.Run(args, o, e, fakes.Pac, fakes.Live, fakes.Target, approvedHash: approvedHash, mcp: true), o.ToString(), e.ToString());
    }

    private (int Code, string Out, string Err) CliApply(string planFile, bool apply, PacResult? pac = null)
    {
        string[] args = ["deploy", "apply", planFile, "--target", Secret, "--format", "json", "--require-reviews", .. (apply ? new[] { "--apply" } : [])];
        var imported = false;
        var fakes = new Fakes
        {
            TargetBehavior = (t, s, d) => imported ? ReadAfterImport(t, s, d) : ReadTarget(t, s, d),
            PacBehavior = _ =>
            {
                imported = true;
                return pac ?? Ok("imported\n");
            },
        };
        return ViaTool(fakes, apply ? (string)JsonNode.Parse(File.ReadAllText(planFile))!["hash"]! : null, args);
    }

    // The time of an apply is the second it started; the comparison with the tool's report leaves it out.
    private static string WithoutTime(string json) => System.Text.RegularExpressions.Regex.Replace(json, "\"appliedAt\": \"[^\"]*\"", "\"appliedAt\": \"T\"");

    // What a refusal after a failed dry run holds: the CLI's stdout for the same arguments, then its error lines and the tool's line.
    private static string[] DryRunThen(Fakes fakes, string planFile, string line)
    {
        var dry = ViaTool(fakes, null, "deploy", "apply", planFile, "--target", Secret, "--format", "json", "--require-reviews");
        var errors = dry.Err.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("error:", StringComparison.Ordinal));
        return [.. (dry.Out.Length > 0 ? new[] { dry.Out } : []), string.Join("\n", [.. errors, line])];
    }

    private static void AssertNoApply(Pair pair) => Assert.DoesNotContain(pair.Ran, a => a.Contains("--apply"));

    private static string Status(CallToolResult result) => (string)JsonNode.Parse(Text(result))!["status"]!;

    // 2

    [Theory]
    [InlineData("absent")]
    [InlineData("false")]
    public async Task Without_apply_the_tool_is_a_dry_run_that_imports_nothing_and_sends_no_form(string apply)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var arguments = ApplyArgs(planFile, apply == "false" ? false : null);

        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var results = new[] { await Call("deploy_apply", arguments), await Apply(pair, arguments) };

        string[] ran = ["deploy", "apply", "--target", Secret, "--format", "json", "--require-reviews", "--", planFile];
        foreach (var result in results)
        {
            Assert.False(result.IsError);
            Assert.Single(result.Content);
            Assert.Equal(CliApply(planFile, apply: false).Out, Text(result));
            Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("deploy-apply.schema.json"), JsonNode.Parse(Text(result))!));
            var doc = JsonNode.Parse(Text(result))!;
            Assert.Equal("mcp", (string?)doc["executor"]);
            Assert.Null(doc["approval"]);
            Assert.Null(doc["appliedAt"]);
        }

        Assert.Equal(0, _fakes.Pacs);
        Assert.Empty(forms.Seen);
        Assert.Equal(ran, Assert.Single(_ran));
        Assert.Equal(ran, Assert.Single(pair.Ran));
    }

    // 3

    [Fact]
    public async Task Apply_from_a_client_that_cannot_show_the_form_is_refused_before_anything_runs()
    {
        var (_, planFile) = SavedPlan();

        await Refused("deploy_apply", ApplyArgs(planFile), "error: apply: this client cannot show the confirmation form; nothing was imported", AskAgainHint);

        // A client that declares only url elicitation can't show a form either (if the SDK added a form capability, the call would reach the form and these lines would differ).
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms, new ElicitationCapability { Url = new() });
        AssertRefused(await Apply(pair, ApplyArgs(planFile)), "error: apply: this client cannot show the confirmation form; nothing was imported", AskAgainHint);

        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Total);
        Assert.Empty(_ran);
        Assert.Empty(pair.Ran);
    }

    // 4

    public static TheoryData<string, string, string> NotTheYes()
    {
        var data = new TheoryData<string, string, string>();
        foreach (var revision in Revisions)
        {
            foreach (var (kind, line) in new[]
            {
                ("decline", Declined), ("cancel", Cancelled), ("action-case", Cancelled), ("name-case", WrongName), ("trailing-space", WrongName), ("empty-name", WrongName),
                ("no-content", WrongName), ("empty-content", WrongName), ("number", WrongName),
            })
            {
                data.Add(revision, kind, line);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(NotTheYes))]
    public async Task Anything_but_an_accept_with_the_exact_name_imports_nothing(string revision, string kind, string line)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var forms = new Forms(_ => kind switch
        {
            "decline" => new ElicitResult { Action = "decline" },
            "cancel" => new ElicitResult { Action = "cancel" },
            "action-case" => new ElicitResult { Action = "Accept", Content = Accepted(TargetName).Content },
            "name-case" => Accepted("contoso test"),
            "trailing-space" => Accepted("Contoso Test "),
            "empty-name" => Accepted(""),
            "no-content" => new ElicitResult { Action = "accept" },
            "empty-content" => new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement>() },
            _ => new ElicitResult { Action = "accept", Content = new Dictionary<string, JsonElement> { ["environment"] = JsonSerializer.SerializeToElement(5) } },
        });
        await using var pair = await Connect(_fakes, revision, forms);

        AssertRefused(await Apply(pair, ApplyArgs(planFile)), line, line == WrongName ? Hint : AskAgainHint);

        Assert.Single(forms.Seen);
        Assert.Equal(0, _fakes.Pacs);
        AssertNoApply(pair);
    }

    [Fact]
    public async Task A_client_whose_form_handler_fails_imports_nothing()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        await using var pair = await Connect(_fakes, "2025-06-18", new Forms(_ => throw new InvalidOperationException("boom")));

        AssertRefused(await Apply(pair, ApplyArgs(planFile)), FormFailed, AskAgainHint);

        Assert.Equal(0, _fakes.Pacs);
        AssertNoApply(pair);
    }

    // 5

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-06-18")]
    public async Task The_exact_name_in_an_accepted_form_imports_the_plan_and_the_form_holds_what_the_user_must_see(string revision)
    {
        var (folder, planFile) = SavedPlan();
        ImportFakes();
        var forms = new Forms(_ => Accepted(TargetName));
        await using var pair = await Connect(_fakes, revision, forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.False(result.IsError);
        Assert.Single(result.Content);
        Assert.Equal(WithoutTime(CliApply(planFile, apply: true).Out), WithoutTime(Text(result)));
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("deploy-apply.schema.json"), JsonNode.Parse(Text(result))!));
        var report = JsonNode.Parse(Text(result))!;
        Assert.Equal("mcp", (string?)report["executor"]);
        Assert.Equal("form", (string?)report["approval"]!["mode"]);
        Assert.Null(report["approval"]!["receipt"]);
        Assert.NotNull(report["appliedAt"]);
        var import = Assert.Single(_imports);
        Assert.Equal(["solution", "import"], import.Take(2));
        Assert.Equal(Path.Combine(folder, "PowerOpsSeed.settings.json"), import[(Array.IndexOf(import, "--settings-file") + 1)]);
        var apply = Assert.Single(pair.Ran, a => a.Contains("--apply"));
        Assert.Equal(["deploy", "apply", "--target", Secret, "--format", "json", "--require-reviews", "--apply", "--", planFile], apply);

        var form = Assert.Single(forms.Seen);
        var property = Assert.Single(form.RequestedSchema!.Properties);
        var field = Assert.IsType<ElicitRequestParams.StringSchema>(property.Value);
        var hash = (string)JsonNode.Parse(File.ReadAllText(planFile))!["hash"]!;
        Assert.Equal("form", form.Mode);
        Assert.Equal("environment", property.Key);
        Assert.Null(field.Default);
        Assert.Equal(["environment"], form.RequestedSchema.Required);
        Assert.Null(form.Meta);
        Assert.Contains($"Target environment: {TargetName}\nPlan hash: {hash}\nSolution zips: PowerOpsSeed.zip\n", form.Message);
        Assert.DoesNotContain("Copilot Studio agents", form.Message);
        Assert.DoesNotContain(McpCommand.AgentFormNote, form.Message);
        Assert.DoesNotContain("secret-host", form.Message);
        Assert.DoesNotContain("plan.json", form.Message);
        Assert.DoesNotContain(folder, form.Message);
    }

    [Fact]
    public async Task An_accepted_form_reports_the_solution_as_the_target_shows_it_after_the_import()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        await using var pair = await Connect(_fakes, "2026-07-28", new Forms(_ => Accepted(TargetName)));

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.False(result.IsError);
        var report = JsonNode.Parse(Text(result))!;
        Assert.Equal("imported", (string?)report["status"]);
        Assert.Null((string?)report["message"]);
        Assert.Equal("""{"installed":true,"version":"1.0.0.1","managed":true}""", report["solutions"]![0]!["after"]?.ToJsonString());
        Assert.Single(_imports);
    }

    [Fact]
    public async Task An_accepted_form_whose_read_after_the_import_shows_the_old_version_reports_it_and_is_no_error()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        _fakes.TargetBehavior = ReadTarget;
        await using var pair = await Connect(_fakes, "2026-07-28", new Forms(_ => Accepted(TargetName)));

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.False(result.IsError);
        var report = JsonNode.Parse(Text(result))!;
        Assert.Equal("imported", (string?)report["status"]);
        Assert.Equal("pac reported success, but the target shows PowerOpsSeed at version 1.0.0.0; check the solution's import history.", (string?)report["message"]);
        Assert.Equal("1.0.0.0", (string?)report["solutions"]![0]!["after"]?["version"]);
        Assert.Single(_imports);
    }

    // The made agent fixture (solution PowerOpsAgentTools, agent demo_Helper) as a zip with its settings file, planned as an install into an empty target.
    private static DeployTarget EmptyTarget(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies) =>
        new("Contoso Test", Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), [.. solutions.Select(n => new Snapshot("Contoso Test", n, false, null, null, true, [], [], [], []))], dependencies.ToDictionary(d => d, _ => (string?)null));

    // `edit` changes a copy of the fixture's unpacked folder before it is zipped.
    private string SavedAgentPlan(Action<string>? edit = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_temp, "agent-" + Guid.NewGuid().ToString("N"))).FullName;
        var source = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools");
        if (edit is not null)
        {
            source = Path.Combine(folder, "unpacked");
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools"), "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(source, Path.GetRelativePath(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools"), file));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(file, to);
            }

            edit(source);
        }

        SolutionZip.Create(source, Path.Combine(folder, "PowerOpsAgentTools.zip"));
        File.WriteAllText(
            Path.Combine(folder, "PowerOpsAgentTools.settings.json"),
            """{"ConnectionReferences":[{"LogicalName":"demo_Helper.shared_commondataserviceforapps.shared-commondataser-0000001","ConnectionId":"fake-connection-id","ConnectorId":"/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"}]}""");
        var planFile = Path.Combine(folder, "plan.json");
        Reviewed(Path.Combine(folder, "PowerOpsAgentTools.zip"));
        Assert.Equal(0, CliWith(new Fakes { TargetBehavior = EmptyTarget }, "deploy", "plan", "--target", Secret, "--save", planFile, "--", folder).Code);
        ImportFakes();
        _fakes.TargetBehavior = EmptyTarget;
        return planFile;
    }

    [Fact]
    public async Task The_form_for_a_zip_with_an_agent_names_it_and_the_publication_note_and_the_import_reads_it_back()
    {
        var planFile = SavedAgentPlan();
        // The read after the import shows the zip's version.
        _fakes.TargetBehavior = (t, s, d) => _imports.IsEmpty ? EmptyTarget(t, s, d)
            : EmptyTarget(t, s, d) with { Solutions = [.. s.Select(n => new Snapshot("Contoso Test", n, true, "1.0.0.0", false, true, [], [], [], []))] };
        var forms = new Forms(_ => Accepted(TargetName));
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.False(result.IsError);
        Assert.Null((string?)JsonNode.Parse(Text(result))!["message"]);
        var form = Assert.Single(forms.Seen);
        Assert.Contains($"\nSolution zips: PowerOpsAgentTools.zip\nCopilot Studio agents: demo_Helper (PowerOpsAgentTools)\n{McpCommand.AgentFormNote}\n\nTo import, type the target environment's name", form.Message);
        Assert.Single(_imports);
        Assert.Equal(1, _fakes.AgentCalls);
        Assert.Equal("demo_Helper", (string?)JsonNode.Parse(Text(result))!["agents"]![0]!["name"]);
    }

    [Fact]
    public async Task The_form_shows_fixed_text_for_an_agent_name_that_is_not_a_plain_name()
    {
        const string crafted = "). Reviewed (x";
        var planFile = SavedAgentPlan(unpacked =>
        {
            var bot = Path.Combine(unpacked, "bots", "demo_Helper", "bot.xml");
            DeployTestBase.AgentInstructions(unpacked, crafted);
            File.WriteAllText(bot, File.ReadAllText(bot).Replace("schemaname=\"demo_Helper\"", $"schemaname=\"{crafted}\""));
        });
        var forms = new Forms(_ => new ElicitResult { Action = "decline" });
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        AssertRefused(await Apply(pair, ApplyArgs(planFile)), Declined, AskAgainHint);

        var message = Assert.Single(forms.Seen).Message;
        Assert.Contains("Copilot Studio agents: (name not shown: not only letters, digits and underscores, or over 100 characters) (PowerOpsAgentTools)\n", message);
        Assert.DoesNotContain(crafted, message);
    }

    [Fact]
    public async Task The_form_lists_at_most_ten_agents_and_counts_the_rest()
    {
        var planFile = SavedAgentPlan(unpacked =>
        {
            var bots = Path.Combine(unpacked, "bots");
            for (var i = 1; i <= 11; i++)
            {
                var folder = Directory.CreateDirectory(Path.Combine(bots, $"demo_Extra{i:D2}")).FullName;
                DeployTestBase.AgentInstructions(unpacked, $"demo_Extra{i:D2}");
                File.Copy(Path.Combine(bots, "demo_Helper", "configuration.json"), Path.Combine(folder, "configuration.json"));
                File.WriteAllText(Path.Combine(folder, "bot.xml"), File.ReadAllText(Path.Combine(bots, "demo_Helper", "bot.xml")).Replace("schemaname=\"demo_Helper\"", $"schemaname=\"demo_Extra{i:D2}\""));
            }
        });
        var forms = new Forms(_ => new ElicitResult { Action = "decline" });
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        AssertRefused(await Apply(pair, ApplyArgs(planFile)), Declined, AskAgainHint);

        var line = Assert.Single(Assert.Single(forms.Seen).Message.Split('\n'), l => l.StartsWith("Copilot Studio agents: ", StringComparison.Ordinal));
        Assert.Equal(10, line.Split(" (PowerOpsAgentTools)").Length - 1);
        Assert.EndsWith(", and 2 more", line);
    }

    [Fact]
    public async Task A_declined_form_for_a_zip_with_an_agent_makes_no_import_call_and_no_agent_read()
    {
        var planFile = SavedAgentPlan();
        var forms = new Forms(_ => new ElicitResult { Action = "decline" });
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        AssertRefused(await Apply(pair, ApplyArgs(planFile)), Declined, AskAgainHint);

        Assert.Contains("Copilot Studio agents: demo_Helper (PowerOpsAgentTools)", Assert.Single(forms.Seen).Message);
        Assert.Empty(_imports);
        Assert.Equal(0, _fakes.Pacs);
        Assert.Equal(0, _fakes.AgentCalls);
        AssertNoApply(pair);
    }

    // 6

    private static Func<string, IReadOnlyList<string>, IReadOnlyList<string>, DeployTarget> ChangedTarget(string kind) => (_, solutions, dependencies) =>
        DeployFixtures.SeedTables(new(kind == "name" ? OtherName : TargetName, Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"), [.. solutions.Select(_ => SnapshotFile.Load(kind == "snapshot" ? DevFile : TestFile))], dependencies.ToDictionary(d => d, _ => (string?)null)));

    [Theory]
    [InlineData("snapshot")]
    [InlineData("name")]
    public async Task A_target_that_changed_since_the_plan_fails_the_dry_run_so_no_form_is_sent(string kind)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        _fakes.TargetBehavior = ChangedTarget(kind);
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.True(result.IsError);
        Assert.Equal(DryRunThen(new Fakes { TargetBehavior = ChangedTarget(kind) }, planFile, DryRunFailed), result.Content.Select(c => ((TextContentBlock)c).Text));
        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Pacs);
        AssertNoApply(pair);
    }

    // The plan file changes between the tool's own read and the dry run's, so the dry run passes (exit 0, planned) but its report differs from what the tool read: each comparison is pinned alone.
    [Theory]
    [InlineData("target")]
    [InlineData("hash")]
    public async Task A_dry_run_that_passes_for_another_target_or_hash_than_the_tool_read_sends_no_form(string field)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var real = (string)JsonNode.Parse(File.ReadAllText(planFile))![field]!;
        EditPlan(planFile, plan => plan[field] = field == "target" ? "Contoso Dev" : new string('b', 64));
        var changed = false;
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms, onRan: a =>
        {
            if (!changed && !a.Contains("--apply"))
            {
                changed = true;
                EditPlan(planFile, plan => plan[field] = real);
            }
        });

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.True(changed);
        Assert.True(result.IsError);
        Assert.Equal("planned", Status(result));
        Assert.Equal(DryRunFailed, Text(result, result.Content.Count - 1));
        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Pacs);
        AssertNoApply(pair);
    }

    [Theory]
    [InlineData("snapshot")]
    [InlineData("name")]
    public async Task A_target_that_changes_while_the_form_is_open_is_refused_after_the_yes_and_imports_nothing(string kind)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        await using var pair = await Connect(_fakes, "2026-07-28", new Forms(_ =>
        {
            _fakes.TargetBehavior = ChangedTarget(kind);
            return Accepted(TargetName);
        }));

        var result = await Apply(pair, ApplyArgs(planFile));

        var cli = ViaTool(new Fakes { TargetBehavior = ChangedTarget(kind), PacBehavior = _ => Ok("imported\n") }, (string)JsonNode.Parse(File.ReadAllText(planFile))!["hash"]!, "deploy", "apply", planFile, "--target", Secret, "--format", "json", "--require-reviews", "--apply");
        Assert.Equal(kind == "snapshot" ? 1 : 2, cli.Code);
        Assert.Equal(kind == "name", result.IsError);
        Assert.Equal(cli.Code == 1 ? cli.Out : string.Join("\n", cli.Err.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("error:", StringComparison.Ordinal))), Text(result));
        if (kind == "snapshot")
        {
            Assert.Equal("refused", Status(result));
        }

        Assert.Equal(0, _fakes.Pacs);
    }

    [Theory]
    [InlineData("2026-07-28")]
    [InlineData("2025-06-18")]
    public async Task A_plan_file_and_zip_swapped_as_a_consistent_pair_after_the_yes_imports_nothing(string revision)
    {
        var (folder, planFile) = SavedPlan();
        ImportFakes();
        var other = DeployFolder("1.0.0.2");
        var swapped = false;

        // onRan fires for the --apply run before Program.Run starts, which is after the tool's last recheck of the plan file.
        await using var pair = await Connect(_fakes, revision, new Forms(_ => Accepted(TargetName)), onRan: args =>
        {
            if (!args.Contains("--apply"))
            {
                return;
            }

            File.Copy(Path.Combine(other, "PowerOpsSeed.zip"), Path.Combine(folder, "PowerOpsSeed.zip"), overwrite: true);
            File.Delete(planFile);
            Assert.Equal(0, CliWith(TargetFakes(), "deploy", "plan", "--target", Secret, "--save", planFile, "--", folder).Code);
            swapped = true;
        });

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.True(swapped);
        Assert.Equal("refused", Status(result));
        Assert.Contains("the plan is not the one that was approved", (string)JsonNode.Parse(Text(result))!["message"]!);
        Assert.Equal(0, _fakes.Pacs);
        Assert.Empty(_imports);
    }

    [Fact]
    public async Task An_apply_for_a_folder_no_review_covers_is_refused_before_any_form_with_the_dry_runs_message()
    {
        // The .git folder ends the upward walk here, so no docs/plans above the test's folder can be found.
        Directory.CreateDirectory(Path.Combine(_temp, ".git"));
        var (_, planFile) = SavedPlan(reviewed: false);
        ImportFakes();
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        var dry = ViaTool(new Fakes { TargetBehavior = ReadTarget }, null, "deploy", "apply", planFile, "--target", Secret, "--format", "json", "--require-reviews");
        Assert.Equal(1, dry.Code);
        Assert.True(result.IsError);
        Assert.Equal("refused", Status(result));
        Assert.StartsWith("no docs/plans folder at or above", (string)JsonNode.Parse(Text(result))!["message"]!);
        Assert.Equal(dry.Out, Text(result));
        Assert.Contains(DryRunFailed, Text(result, result.Content.Count - 1));
        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Pacs);
        AssertNoApply(pair);
    }

    // M114: a plan with no valid sign-off, or a ready report that lists an open High, is refused before the form, with no pac call.
    [Theory]
    [InlineData("draft")]
    [InlineData("approved")]
    [InlineData("malformed")]
    [InlineData("changed")]
    [InlineData("null-hash")]
    [InlineData("open-high")]
    [InlineData("indented-fence-high")]
    [InlineData("indented-resolution")]
    public async Task An_apply_under_a_plan_with_no_valid_sign_off_or_with_an_open_high_is_refused_before_any_form(string kind)
    {
        var (folder, planFile) = SavedPlan(reviewed: false);
        var plan = Reviewed(Path.Combine(folder, "PowerOpsSeed.zip"));
        var sentence = DeployTestBase.Unsign(plan, kind);
        ImportFakes();
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.True(result.IsError);
        Assert.Equal("refused", Status(result));
        Assert.Equal($"no review covers PowerOpsSeed.zip: docs/plans/{Path.GetFileName(plan)}: {sentence}; nothing was imported.", (string)JsonNode.Parse(Text(result))!["message"]!);
        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Pacs);
        Assert.Empty(_imports);
        AssertNoApply(pair);
    }

    // All-unverified reports must stop before a form or any import.
    [Fact]
    public async Task Reports_with_checks_not_verified_stop_before_the_form()
    {
        var (folder, planFile) = SavedPlan(reviewed: false);
        Assert.Null(DeployTestBase.Unsign(Reviewed(Path.Combine(folder, "PowerOpsSeed.zip")), "not-verified"));
        ImportFakes();
        var forms = new Forms(_ => Accepted(TargetName));
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.True(result.IsError);
        Assert.Equal("refused", Status(result));
        Assert.Empty(forms.Seen);
        Assert.Empty(_imports);
    }

    [Fact]
    public async Task A_security_report_set_to_blocked_while_the_form_is_open_gives_a_refused_apply_and_no_import()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var forms = new Forms(_ =>
        {
            foreach (var report in Directory.EnumerateFiles(Path.Combine(_temp, "docs", "plans"), "security-solution.md", SearchOption.AllDirectories))
            {
                File.WriteAllText(report, File.ReadAllText(report).Replace("state: ready", "state: blocked", StringComparison.Ordinal));
            }

            return Accepted(TargetName);
        });
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.Single(forms.Seen);
        Assert.Single(pair.Ran, a => a.Contains("--apply"));
        Assert.Equal("refused", Status(result));
        Assert.StartsWith("no review covers PowerOpsSeed.zip", (string)JsonNode.Parse(Text(result))!["message"]!);
        Assert.Null(JsonNode.Parse(Text(result))!["appliedAt"]);
        Assert.Equal(0, _fakes.Pacs);
        Assert.Empty(_imports);
    }

    // M96 [R-C]: the settings file edited after the review and deploy plan saved again, with the same reports; linked by solution-hash (no pac call)
    // or by deploy-hash (one unpack, no import).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_settings_file_changed_after_the_review_is_refused_before_the_form_with_no_import(bool deployHash)
    {
        var (folder, planFile) = SavedPlan(reviewed: false);
        var zip = Path.Combine(folder, "PowerOpsSeed.zip");
        var review = Path.Combine(_temp, "review", "seed-" + Guid.NewGuid().ToString("N"));
        if (deployHash)
        {
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, review);
            Reviewed(review, zip);
        }
        else
        {
            Reviewed(zip);
        }

        var unpacks = new ConcurrentQueue<string>();
        _fakes.TargetBehavior = ReadTarget;
        _fakes.PacBehavior = a =>
        {
            if (a[1] != "unpack")
            {
                _imports.Enqueue([.. a]);
                return Ok("imported\n");
            }

            var to = a[a.ToList().IndexOf("--folder") + 1];
            unpacks.Enqueue(to);
            foreach (var f in Directory.EnumerateFiles(review, "*", SearchOption.AllDirectories))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(to, Path.GetRelativePath(review, f)))!);
                File.Copy(f, Path.Combine(to, Path.GetRelativePath(review, f)));
            }

            return Ok("");
        };
        var settings = Path.Combine(folder, "PowerOpsSeed.settings.json");
        File.WriteAllText(settings, File.ReadAllText(settings).Replace("fake-connection-id", "another-connection-id", StringComparison.Ordinal));
        Assert.Equal(0, CliWith(_fakes, "deploy", "plan", "--target", Secret, "--save", planFile, "--", folder).Code);
        unpacks.Clear();
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.Equal("refused", Status(result));
        Assert.EndsWith(
            "verify.md's settings-hash is not the SHA-256 of this deployment's settings file; security-solution.md's settings-hash is not the SHA-256 of this deployment's settings file; nothing was imported.",
            (string)JsonNode.Parse(Text(result))!["message"]!);
        Assert.Empty(forms.Seen);
        Assert.Empty(_imports);
        Assert.Equal(deployHash ? 1 : 0, unpacks.Count);
        AssertNoApply(pair);
    }

    // M83: reports that record the zip as their deploy-hash but reviewed a folder its unpack doesn't give are no cover.
    [Fact]
    public async Task A_review_of_another_folder_than_the_zips_unpack_is_refused_before_the_form_with_no_import()
    {
        var (folder, planFile) = SavedPlan(reviewed: false);
        var review = Directory.CreateDirectory(Path.Combine(_temp, "review", "seed")).FullName;
        File.WriteAllText(Path.Combine(review, "Solution.xml"), "<reviewed />");
        Reviewed(review, Path.Combine(folder, "PowerOpsSeed.zip"));
        var unpacks = new ConcurrentQueue<string>();
        _fakes.TargetBehavior = ReadTarget;
        _fakes.PacBehavior = a =>
        {
            if (a[1] != "unpack")
            {
                _imports.Enqueue([.. a]);
                return Ok("imported\n");
            }

            var to = a[a.ToList().IndexOf("--folder") + 1];
            unpacks.Enqueue(to);
            Directory.CreateDirectory(to);
            File.WriteAllText(Path.Combine(to, "Solution.xml"), "<unpacked />");
            return Ok("");
        };
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.Equal("refused", Status(result));
        Assert.EndsWith("'s solution-hash is not the digest of this zip's unpack, so it reviewed another folder; nothing was imported.", (string)JsonNode.Parse(Text(result))!["message"]!);
        Assert.Empty(forms.Seen);
        Assert.Empty(_imports);
        Assert.NotEmpty(unpacks);
        Assert.All(unpacks, u => Assert.False(Directory.Exists(Path.GetDirectoryName(u))));
        AssertNoApply(pair);
    }

    // S-8: this pins what SDK 2.3.0 does when the client closes the server's input during an import; it is not a fix.
    [Fact]
    public async Task A_server_whose_input_closes_during_an_import_finishes_the_import_then_exits()
    {
        var (_, planFile) = SavedPlan();
        var (inImport, release) = (new SemaphoreSlim(0), new ManualResetEventSlim());
        var finished = 0;
        ImportFakes();
        // The read after the import shows the zip's version.
        _fakes.TargetBehavior = (t, s, d) => Volatile.Read(ref finished) == 1 ? ReadAfterImport(t, s, d) : ReadTarget(t, s, d);
        _fakes.PacBehavior = args =>
        {
            _imports.Enqueue([.. args]);
            inImport.Release();
            release.Wait(Wait, TestContext.Current.CancellationToken);
            Interlocked.Exchange(ref finished, 1);
            return Ok("imported\n");
        };
        await using var pair = await Connect(_fakes, "2026-07-28", new Forms(_ => Accepted(TargetName)));
        var call = Apply(pair, ApplyArgs(planFile));
        _ = call.ContinueWith(static t => t.Exception, TaskScheduler.Default);
        Assert.True(await inImport.WaitAsync(Wait, TestContext.Current.CancellationToken), "the import never started");

        await pair.Input.CompleteAsync();

        Assert.NotSame(pair.Run, await Task.WhenAny(pair.Run, Task.Delay(500, TestContext.Current.CancellationToken)));
        Assert.Equal(0, Volatile.Read(ref finished));
        release.Set();
        await pair.Run.WaitAsync(Wait, TestContext.Current.CancellationToken);
        Assert.Equal(1, Volatile.Read(ref finished));
        Assert.Single(_imports);
    }

    // 7

    [Fact]
    public async Task A_failed_import_is_an_error_with_the_failed_report()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes(_ => new PacResult(true, false, 1, "", "boom"));
        await using var pair = await Connect(_fakes, "2026-07-28", new Forms(_ => Accepted(TargetName)));

        var result = await Apply(pair, ApplyArgs(planFile));

        Assert.True(result.IsError);
        Assert.Equal("failed", Status(result));
        Assert.DoesNotContain("boom", string.Concat(result.Content.Select(c => ((TextContentBlock)c).Text)));
    }

    // 8

    [Fact]
    public async Task One_import_runs_at_a_time_and_the_guard_is_released_once_by_the_call_that_took_it()
    {
        var (_, planFile) = SavedPlan();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        ImportFakes(n =>
        {
            if (n == 1)
            {
                entered.Set();
                Assert.True(release.Wait(Wait), "the test never released the first import");
            }

            return Ok("imported\n");
        });
        var forms = new Forms();
        await using var pair = await Connect(_fakes, "2025-06-18", forms);
        Task<CallToolResult>? first = null;
        try
        {
            first = Apply(pair, ApplyArgs(planFile));
            var firstForm = await forms.Next();
            var second = Apply(pair, ApplyArgs(planFile));
            var secondForm = await forms.Next();

            firstForm.SetResult(Accepted(TargetName));
            Assert.True(entered.Wait(Wait, TestContext.Current.CancellationToken));
            secondForm.SetResult(Accepted(TargetName));
            AssertRefused(await second.WaitAsync(Wait, TestContext.Current.CancellationToken), GuardLine);

            AssertRefused(await Apply(pair, ApplyArgs(planFile)).WaitAsync(Wait, TestContext.Current.CancellationToken), GuardLine);
            Assert.Equal(2, forms.Seen.Count);
            var dry = await Apply(pair, ApplyArgs(planFile, apply: null)).WaitAsync(Wait, TestContext.Current.CancellationToken);
            Assert.False(dry.IsError);
            Assert.False(first.IsCompleted);
        }
        finally
        {
            release.Set();
        }

        Assert.False((await first.WaitAsync(Wait, TestContext.Current.CancellationToken)).IsError);
        var fourth = Apply(pair, ApplyArgs(planFile));
        (await forms.Next()).SetResult(Accepted(TargetName));
        Assert.False((await fourth.WaitAsync(Wait, TestContext.Current.CancellationToken)).IsError);
        Assert.Equal(2, _imports.Count);
    }

    [Theory]
    [InlineData("verify.md")]
    [InlineData("review.md")]
    [InlineData("security-solution.md")]
    public async Task A_valid_report_edited_while_the_form_is_open_invalidates_the_confirmation(string name)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var forms = new Forms(_ =>
        {
            var folder = Assert.Single(Directory.GetDirectories(Path.Combine(_temp, "docs", "plans")));
            File.AppendAllText(Path.Combine(folder, name), "\n");
            return Accepted(TargetName);
        });
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(planFile));

        // Like a changed target after confirmation, a structured CLI refusal is a result with exit 1.
        Assert.Empty(_imports);
        Assert.False(result.IsError);
        Assert.Equal("refused", Status(result));
        Assert.Contains("review evidence", Text(result));
        Assert.Null(JsonNode.Parse(Text(result))!["approval"]);
        Assert.Single(forms.Seen);
    }

    // 9

    [Theory]
    [InlineData("hash")]
    [InlineData("action")]
    [InlineData("whitespace")]
    [InlineData("target")]
    public async Task A_plan_file_rewritten_while_the_form_is_open_is_refused_and_nothing_runs(string field)
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        await using var pair = await Connect(_fakes, "2026-07-28", new Forms(_ =>
        {
            if (field == "action")
            {
                EditPlan(planFile, plan => plan["solutions"]![0]!["action"] = "skip");
            }
            else if (field == "whitespace")
            {
                File.AppendAllText(planFile, " ");
            }
            else
            {
                EditPlan(planFile, plan => plan[field] = field == "hash" ? new string('a', 64) : OtherName);
            }
            return Accepted(TargetName);
        }));

        AssertRefused(await Apply(pair, ApplyArgs(planFile)), "error: planFile: the plan file changed while the form was open; nothing was imported");

        Assert.Equal(0, _fakes.Pacs);
        AssertNoApply(pair);
    }

    // 10

    [Theory]
    [InlineData("blocked")]
    [InlineData("version")]
    [InlineData("missing")]
    [InlineData("malformed")]
    [InlineData("symlink")]
    [InlineData("surrogate")]
    public async Task A_plan_file_that_cannot_be_applied_gets_the_dry_run_report_and_a_line_and_no_form(string kind)
    {
        var (folder, planFile) = SavedPlan();
        EditPlan(planFile, plan =>
        {
            if (kind == "blocked")
            {
                plan["blocked"] = true;
            }
            else if (kind == "version")
            {
                plan["tool"] = "9.9.9";
            }
            else if (kind == "surrogate")
            {
                plan["target"] = "MARK";
            }
        });
        var file = kind switch
        {
            "missing" => Path.Combine(folder, "nope.json"),
            "symlink" => Path.Combine(folder, "link.json"),
            _ => planFile,
        };
        if (kind == "malformed")
        {
            File.WriteAllText(planFile, "{not json");
        }
        else if (kind == "surrogate")
        {
            File.WriteAllText(planFile, File.ReadAllText(planFile).Replace("MARK", "\\ud800"));
        }
        else if (kind == "symlink")
        {
            try
            {
                File.CreateSymbolicLink(file, planFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                Assert.Skip("This OS refuses to create a symbolic link here.");
            }
        }

        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        var result = await Apply(pair, ApplyArgs(file));

        Assert.True(result.IsError);
        Assert.Equal(DryRunThen(new Fakes(), file, NotApplicable), result.Content.Select(c => ((TextContentBlock)c).Text));
        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Total);
        Assert.DoesNotContain("--apply", Assert.Single(pair.Ran));
    }

    [Theory]
    [InlineData("zero-width")]
    [InlineData("leading-space")]
    [InlineData("trailing-space")]
    [InlineData("long")]
    [InlineData("line-separator")]
    [InlineData("paragraph-separator")]
    [InlineData("private-use")]
    public async Task A_target_name_the_user_cannot_read_and_type_is_refused_without_a_form(string kind)
    {
        var (_, planFile) = SavedPlan();
        EditPlan(planFile, plan => plan["target"] = kind switch
        {
            "zero-width" => "Contoso\u200BTest",
            "leading-space" => " Contoso Test",
            "trailing-space" => "Contoso Test ",
            "line-separator" => "Contoso\u2028Test",
            "paragraph-separator" => "Contoso\u2029Test",
            "private-use" => "Contoso\uE000Test",
            _ => new string('x', 201),
        });
        var forms = NoFormExpected();
        await using var pair = await Connect(_fakes, "2026-07-28", forms);

        AssertRefused(
            await Apply(pair, ApplyArgs(planFile)),
            "error: planFile: the plan's target name cannot be shown in the form (too long, characters that can't be typed, or white space at either end); nothing was imported", Hint);

        Assert.Empty(forms.Seen);
        Assert.Equal(0, _fakes.Total);
        Assert.Empty(pair.Ran);
    }

    // 11: raw lines. The SDK's client resolves forms inside CallToolAsync and sends no cancellation.

    private sealed class Raw : IAsyncDisposable
    {
        private readonly McpServer _server;
        private readonly Task _run;
        private readonly StreamWriter _writer;
        private readonly StreamReader _reader;

        public Raw(Fakes fakes, ConcurrentQueue<string[]> ran)
        {
            var options = McpCommand.Options(fakes.Pac, fakes.Live, fakes.Target, ran.Enqueue, fakes.Agents);
            var inner = options.Handlers.CallToolHandler!;
            options.Handlers.CallToolHandler = async (context, token) =>
            {
                // Registered while the SDK's token source is alive (it disposes it once the handler returns). Not disposed here:
                // the handler can return inside Cancel(), before this callback's turn, and disposing it then would drop it.
                _ = token.Register(() => Cancelled.Release());
                try
                {
                    return await inner(context, token);
                }
                finally
                {
                    Done.Release();
                }
            };
            var (clientToServer, serverToClient) = (new Pipe(), new Pipe());
            _server = McpServer.Create(McpCommand.Transport(clientToServer.Reader.AsStream(), serverToClient.Writer.AsStream()), options);
            _run = _server.RunAsync();
            _writer = new StreamWriter(clientToServer.Writer.AsStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
            _reader = new StreamReader(serverToClient.Reader.AsStream(), Encoding.UTF8);
        }

        // Released each time a tools/call handler returns.
        public SemaphoreSlim Done { get; } = new(0);

        // Released each time a tools/call handler's token is cancelled.
        public SemaphoreSlim Cancelled { get; } = new(0);

        public Task Send(JsonNode message) => _writer.WriteLineAsync(message.ToJsonString().AsMemory(), TestContext.Current.CancellationToken);

        // A line as written: a client library cannot write a lone surrogate and JsonNode would not serialize one.
        public Task SendRaw(string line) => _writer.WriteLineAsync(line.AsMemory(), TestContext.Current.CancellationToken);

        public async Task<JsonNode> Read() => JsonNode.Parse(await _reader.ReadLineAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(Wait, TestContext.Current.CancellationToken) ?? throw new EndOfStreamException())!;

        public async ValueTask DisposeAsync()
        {
            _writer.Close();
            try
            {
                await _run.WaitAsync(Wait);
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                await _server.DisposeAsync();
                _reader.Dispose();
            }
        }
    }

    private static JsonObject ToolCall(int id, string planFile, JsonObject? meta = null, string? requestState = null)
    {
        var parameters = new JsonObject { ["name"] = "deploy_apply", ["arguments"] = new JsonObject { ["planFile"] = planFile, ["target"] = Secret, ["apply"] = true } };
        if (meta is not null)
        {
            parameters["_meta"] = meta;
        }

        if (requestState is not null)
        {
            parameters["requestState"] = requestState;
        }

        return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = "tools/call", ["params"] = parameters };
    }

    [Fact]
    public async Task At_2026_07_28_the_form_is_an_input_required_result_and_a_retry_with_no_answer_imports_nothing()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var ran = new ConcurrentQueue<string[]>();
        await using var raw = new Raw(_fakes, ran);
        static JsonObject Meta() => new()
        {
            ["io.modelcontextprotocol/protocolVersion"] = "2026-07-28",
            ["io.modelcontextprotocol/clientCapabilities"] = new JsonObject { ["elicitation"] = new JsonObject { ["form"] = new JsonObject() } },
        };

        await raw.Send(ToolCall(1, planFile, Meta()));
        var first = (await raw.Read())["result"]!;
        Assert.Equal("input_required", (string)first["resultType"]!);
        Assert.Equal("elicitation/create", (string)Assert.Single(first["inputRequests"]!.AsObject()).Value!["method"]!);

        await raw.Send(ToolCall(2, planFile, Meta(), (string)first["requestState"]!));
        var second = (await raw.Read())["result"]!;

        Assert.True((bool)second["isError"]!);
        Assert.Equal(string.Join("\n", FormFailed, AskAgainHint), (string)second["content"]![0]!["text"]!);
        Assert.Equal(0, _fakes.Pacs);
        Assert.DoesNotContain(ran, a => a.Contains("--apply"));
    }

    [Fact]
    public async Task At_2025_06_18_a_cancelled_call_imports_nothing_even_when_the_form_is_answered_after_it()
    {
        var (_, planFile) = SavedPlan();
        ImportFakes();
        var ran = new ConcurrentQueue<string[]>();
        await using var raw = new Raw(_fakes, ran);
        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{"elicitation":{"form":{}}},"clientInfo":{"name":"t","version":"1"}}}""")!);
        await raw.Read();
        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")!);
        await raw.Send(ToolCall(2, planFile));
        var form = await raw.Read();
        Assert.Equal("elicitation/create", (string)form["method"]!);

        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":2,"reason":"test"}}""")!);
        Assert.True(await raw.Cancelled.WaitAsync(Wait, TestContext.Current.CancellationToken), "the handler's token was never cancelled");
        await raw.Send(new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = form["id"]!.DeepClone(),
            ["result"] = new JsonObject { ["action"] = "accept", ["content"] = new JsonObject { ["environment"] = TargetName } },
        });

        Assert.True(await raw.Done.WaitAsync(Wait, TestContext.Current.CancellationToken), "the handler never returned");
        Assert.Equal(0, _fakes.Pacs);
        Assert.DoesNotContain(ran, a => a.Contains("--apply"));
    }

    // S-5: the SDK answers -32603 before any handler runs when a request holds a lone surrogate, so an incoming filter turns it into a tool error.
    [Theory]
    [InlineData("2026-07-28", "value")]
    [InlineData("2026-07-28", "item")]
    [InlineData("2026-07-28", "key")]
    [InlineData("2025-06-18", "value")]
    [InlineData("2025-06-18", "item")]
    [InlineData("2025-06-18", "key")]
    public async Task A_lone_surrogate_in_a_value_a_list_item_or_a_key_is_a_tool_error_and_runs_nothing(string revision, string where)
    {
        var ran = new ConcurrentQueue<string[]>();
        await using var raw = new Raw(_fakes, ran);
        var (tool, arguments) = where switch
        {
            "value" => ("plan_status", """{"path":"/tmp/\ud800x"}"""),
            "item" => ("analyze", """{"paths":["\ud800"]}"""),
            _ => ("plan_status", """{"\ud800":"x"}"""),
        };

        string meta;
        if (revision == "2026-07-28")
        {
            meta = "\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\",\"io.modelcontextprotocol/clientCapabilities\":{}},";
        }
        else
        {
            meta = "";
            await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")!);
            await raw.Read();
            await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")!);
        }

        await raw.SendRaw("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{" + meta + "\"name\":\"" + tool + "\",\"arguments\":" + arguments + "}}");
        var reply = await raw.Read();

        Assert.Equal(7, (int)reply["id"]!);
        Assert.Null(reply["error"]);
        var result = reply["result"]!;
        Assert.True((bool)result["isError"]!);
        Assert.Equal("error: arguments: a string holds an unpaired surrogate", (string)result["content"]![0]!["text"]!);
        Assert.Equal(revision == "2026-07-28" ? "complete" : null, (string?)result["resultType"]);
        Assert.Equal(0, _fakes.Total);
        Assert.Empty(ran);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":3,")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\"}}")]
    public async Task A_line_that_is_not_json_gets_a_parse_error_and_the_server_keeps_serving(string line)
    {
        var ran = new ConcurrentQueue<string[]>();
        await using var raw = new Raw(_fakes, ran);

        await raw.SendRaw(line);
        var reply = await raw.Read();

        Assert.Equal(-32700, (int)reply["error"]!["code"]!);
        Assert.True(reply.AsObject().TryGetPropertyValue("id", out var id) && id is null);
        Assert.Equal("2.0", (string)reply["jsonrpc"]!);
        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")!);
        Assert.Equal(1, (int)(await raw.Read())["id"]!);
        Assert.Equal(0, _fakes.Total);
        Assert.Empty(ran);
    }

    [Theory]
    [InlineData("[{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/list\"}]", null)]
    [InlineData("42", null)]
    [InlineData("\"str\"", null)]
    [InlineData("null", null)]
    [InlineData("true", null)]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":3}", "3")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":5}", "\"a\"")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1.5}", null)]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":[1]}", null)]
    [InlineData("{\"id\":4,\"method\":\"tools/list\"}", "4")]
    [InlineData("{\"jsonrpc\":\"1.0\",\"id\":\"b\",\"method\":\"tools/list\"}", "\"b\"")]
    [InlineData("{\"jsonrpc\":2.0,\"id\":5,\"method\":\"ping\"}", "5")]
    public async Task Json_that_is_not_one_request_gets_an_invalid_request_error_and_the_server_keeps_serving(string line, string? id)
    {
        var ran = new ConcurrentQueue<string[]>();
        await using var raw = new Raw(_fakes, ran);

        await raw.SendRaw(line);
        var reply = await raw.Read();

        Assert.Equal(-32600, (int)reply["error"]!["code"]!);
        Assert.Equal("Invalid Request: expected a single JSON-RPC 2.0 object.", (string)reply["error"]!["message"]!);
        Assert.True(reply.AsObject().TryGetPropertyValue("id", out var echoed));
        Assert.Equal(id, echoed?.ToJsonString());
        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")!);
        Assert.Equal(1, (int)(await raw.Read())["id"]!);
        Assert.Equal(0, _fakes.Total);
        Assert.Empty(ran);
    }

    // Wave G: one session takes bad lines, a message with no or another jsonrpc version and a client's try at the stand-in names, and still answers ping.
    [Fact]
    public async Task One_session_answers_each_bad_line_ignores_forged_stand_ins_and_still_answers_ping()
    {
        var ran = new ConcurrentQueue<string[]>();
        await using var raw = new Raw(_fakes, ran);
        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"t","version":"1"}}}""")!);
        Assert.Equal(1, (int)(await raw.Read())["id"]!);
        await raw.Send(JsonNode.Parse("""{"jsonrpc":"2.0","method":"notifications/initialized"}""")!);

        await raw.SendRaw("{not json");
        var parse = await raw.Read();
        Assert.Equal(-32700, (int)parse["error"]!["code"]!);
        Assert.True(parse.AsObject().TryGetPropertyValue("id", out var none) && none is null);

        await raw.SendRaw("{\"id\":2,\"method\":\"ping\"}");
        var missing = await raw.Read();
        Assert.Equal(-32600, (int)missing["error"]!["code"]!);
        Assert.Equal(2, (int)missing["id"]!);

        await raw.SendRaw("{\"jsonrpc\":\"1.0\",\"id\":3,\"method\":\"ping\"}");
        var old = await raw.Read();
        Assert.Equal(-32600, (int)old["error"]!["code"]!);
        Assert.Equal(3, (int)old["id"]!);

        // The stand-in names are new in each process, so these are unknown notifications, which get no answer.
        await raw.SendRaw("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/powerops/parse-error\"}");
        await raw.SendRaw("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/powerops/invalid-request\",\"params\":{\"id\":9}}");
        await raw.SendRaw("{\"jsonrpc\":\"2.0\",\"method\":\"__powerops_parse_error_00000000000000000000000000000000\"}");

        await raw.SendRaw("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"ping\"}");
        var ping = await raw.Read();
        Assert.Equal(4, (int)ping["id"]!);
        Assert.Null(ping["error"]);
        Assert.NotNull(ping["result"]);
        Assert.Equal(0, _fakes.Total);
        Assert.Empty(ran);
    }

    // 12

    [Fact]
    public async Task Input_that_the_checks_refuse_gives_the_servers_error_lines_and_runs_nothing()
    {
        var (_, planFile) = SavedPlan();
        var response = Path.Combine(_temp, "args.rsp");
        File.WriteAllText(response, "--apply\n");

        await Refused("deploy_apply", ApplyArgs("plan.json"), "error: planFile: must be an absolute path");
        await Refused("deploy_apply", ApplyArgs("-plan.json"), "error: planFile: a value that starts with - or @ is refused");
        await Refused("deploy_apply", ApplyArgs("@" + response), "error: planFile: a value that starts with - or @ is refused");
        await Refused("deploy_apply", ApplyArgs(@"\\host\share\x"), @"error: planFile: a network or device path (starting with two \ or / characters) is refused");
        await Refused("deploy_apply", new() { ["planFile"] = planFile, ["target"] = "@" + response }, "error: target: a value that starts with - or @ is refused");
        await Refused("deploy_apply", new() { ["planFile"] = planFile, ["target"] = Secret, ["apply"] = "true" }, "error: apply: must be true or false");
        await Refused("deploy_apply", new() { ["planFile"] = planFile, ["target"] = Secret, ["extra"] = 1 }, "error: extra: unknown field");

        Assert.Equal(0, _fakes.Total);
        Assert.Empty(_ran);
    }
}