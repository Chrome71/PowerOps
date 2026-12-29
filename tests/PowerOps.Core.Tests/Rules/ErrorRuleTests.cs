using PowerOps.Core.Model;
using PowerOps.Core.Rules;

namespace PowerOps.Core.Tests.Rules;

public class ErrorRuleTests
{
    private static IReadOnlyList<Finding> Run(IRule rule, Solution s) => rule.Evaluate(s).ToList();

    [Fact]
    public void PO001_fires_for_undefined_reference()
    {
        var s = B.Empty() with { Workflows = [B.Flow(refs: ["demo_missing"])] };

        var f = Assert.Single(Run(new PO001UndefinedConnectionReference(), s));

        Assert.Equal("demo_missing", f.Component);
        Assert.Equal(Severity.Error, f.Severity);
        Assert.Equal("Workflows/Flow-11111111-1111-1111-1111-111111111111.json", f.File);
    }

    [Fact]
    public void PO001_quiet_when_defined()
    {
        var s = B.Empty() with { Workflows = [B.Flow(refs: ["demo_a"])], ConnectionReferences = [B.Ref("DEMO_A")] };

        Assert.Empty(Run(new PO001UndefinedConnectionReference(), s));
    }

    [Fact]
    public void PO001_quiet_when_declared_dependency()
    {
        var s = B.Empty() with { Workflows = [B.Flow(refs: ["demo_a"])], MissingDependencies = [B.Dep("connectionreference", "Demo_A")] };

        Assert.Empty(Run(new PO001UndefinedConnectionReference(), s));
    }

    [Fact]
    public void PO001_ignores_non_cloud_flows()
    {
        var s = B.Empty() with { Workflows = [B.Flow(refs: ["demo_a"], category: 0)] };

        Assert.Empty(Run(new PO001UndefinedConnectionReference(), s));
    }

    [Fact]
    public void PO002_fires_for_required_without_values()
    {
        var s = B.Empty() with { EnvironmentVariables = [B.Env("demo_a", required: true)] };

        var f = Assert.Single(Run(new PO002RequiredEnvironmentVariableWithoutValue(), s));

        Assert.Equal("demo_a", f.Component);
    }

    [Theory]
    [InlineData(true, "x", null)]
    [InlineData(true, null, "x")]
    [InlineData(false, null, null)]
    public void PO002_quiet_when_not_required_or_has_value(bool required, string? def, string? cur)
    {
        var s = B.Empty() with { EnvironmentVariables = [B.Env("demo_a", required, def, cur)] };

        Assert.Empty(Run(new PO002RequiredEnvironmentVariableWithoutValue(), s));
    }

    [Fact]
    public void PO003_fires_without_owning_solution()
    {
        var s = B.Empty() with { MissingDependencies = [B.Dep("29", null, "abc", owner: null)] };

        var f = Assert.Single(Run(new PO003DependencyWithoutOwningSolution(), s));

        Assert.Equal("Other/Solution.xml", f.File);
        Assert.Equal("abc", f.Component);
    }

    [Fact]
    public void PO003_reports_one_finding_per_required_component_without_listing_dependents()
    {
        var required = new DependencyNode("29", "admin_AdminMail", null, null, null);
        var s = B.Empty() with
        {
            MissingDependencies =
            [
                new(required, new DependencyNode("29", null, "b", "Flow B", null)),
                new(required, new DependencyNode("29", null, "a", "Flow A", null)),
                new(required with { SchemaName = "ADMIN_adminmail" }, new DependencyNode("29", null, "a", "Flow A", null)),
            ],
        };

        var f = Assert.Single(Run(new PO003DependencyWithoutOwningSolution(), s));

        Assert.Equal("Missing dependency 'admin_AdminMail' has no owning solution; the import will fail.", f.Message);
    }

    [Fact]
    public void PO003_quiet_with_owning_solution()
    {
        var s = B.Empty() with { MissingDependencies = [B.Dep("29", null, "abc")] };

        Assert.Empty(Run(new PO003DependencyWithoutOwningSolution(), s));
    }

    [Fact]
    public void PO004_fires_for_unknown_child()
    {
        var s = B.Empty() with { Workflows = [B.Flow(children: ["AAAA"])] };

        var f = Assert.Single(Run(new PO004UndefinedChildFlow(), s));

        Assert.Equal("aaaa", f.Component);
    }

    [Fact]
    public void PO004_quiet_when_child_in_solution()
    {
        var child = B.Flow(id: "aaaa", name: "Child");
        var s = B.Empty() with { Workflows = [B.Flow(children: ["AAAA"]), child] };

        Assert.Empty(Run(new PO004UndefinedChildFlow(), s));
    }

    [Fact]
    public void PO004_quiet_when_declared_dependency()
    {
        var s = B.Empty() with { Workflows = [B.Flow(children: ["AAAA"])], MissingDependencies = [B.Dep("29", null, "aaaa")] };

        Assert.Empty(Run(new PO004UndefinedChildFlow(), s));
    }

    [Theory]
    [InlineData("d1d1d1d1222243338444555566667777", "{d1d1d1d1222243338444555566667777}", true)]
    [InlineData("d1d1d1d1222243338444555566667777", "(d1d1d1d1222243338444555566667777)", true)]
    [InlineData("d1d1d1d1-2222-4333-8444-555566667777", "(d1d1d1d1-2222-4333-8444-555566667777}", false)]
    [InlineData("d1d1d1d1-2222-4333-8444-555566667777", "d1d1d1d1-2222-4333-8444-555566667777)", false)]
    [InlineData("d1d1d1d1-2222-4333-8444-555566667777", "{d1d1d1d1-2222-4333-8444-555566667777", false)]
    [InlineData("d1d1d1d1222243338444555566667777", "{{d1d1d1d1222243338444555566667777}}", false)]
    [InlineData("d1d1d1d1222243338444555566667777", "{ {d1d1d1d1222243338444555566667777} }", false)]
    public void PO004_accepts_matched_wrappers_and_rejects_mismatched_wrappers(string childId, string callRef, bool resolves)
    {
        var s = B.Empty() with { Workflows = [B.Flow(children: [callRef]), B.Flow(id: childId, name: "Child")] };
        var findings = Run(new PO004UndefinedChildFlow(), s);
        if (resolves)
        {
            Assert.Empty(findings);
        }
        else
        {
            Assert.Single(findings);
        }
    }

    [Fact]
    public void PO004_normalizes_braced_guids_and_ignores_compose_payload_workflowReferenceName()
    {
        var childId = "11111111-2222-3333-4444-555555555555";
        var absentId = "99999999-2222-3333-4444-555555555555";
        var child = B.Flow(id: $"{{{childId}}}", name: "Child");
        var bracedCall = B.Flow(children: [$"{{{childId.ToUpperInvariant()}}}"]);
        Assert.Empty(Run(new PO004UndefinedChildFlow(), B.Empty() with { Workflows = [bracedCall, child] }));

        var declaredBraced = B.Empty() with { Workflows = [bracedCall], MissingDependencies = [B.Dep("29", null, childId)] };
        Assert.Empty(Run(new PO004UndefinedChildFlow(), declaredBraced));

        var composePayload = B.Empty() with
        {
            Workflows = [B.Flow() with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"Compose","inputs":{"workflowReferenceName":"__ID__"}}}}}}""".Replace("__ID__", absentId, StringComparison.Ordinal) }],
        };
        Assert.Empty(Run(new PO004UndefinedChildFlow(), composePayload));

        var realMissing = B.Empty() with { Workflows = [B.Flow(children: [$"{{{absentId.ToUpperInvariant()}}}"])] };
        Assert.Equal(absentId, Assert.Single(Run(new PO004UndefinedChildFlow(), realMissing)).Component);
    }

    [Theory]
    [InlineData("22222222-3333-4444-5555-666666666666")]
    [InlineData("{22222222-3333-4444-5555-666666666666}")]
    public void PO004_requires_category5_local_cloud_flow_and_type29_dependency(string callRef)
    {
        const string canonicalId = "22222222-3333-4444-5555-666666666666";
        var parent = B.Flow(children: [callRef]);

        var localCloud = B.Empty() with { Workflows = [parent, B.Flow(id: canonicalId, name: "CloudChild", category: 5)] };
        Assert.Empty(Run(new PO004UndefinedChildFlow(), localCloud));

        var localClassic = B.Empty() with { Workflows = [parent, new Workflow(canonicalId, "ClassicChild", 0, 1, "Workflows/ClassicChild.xaml", null)] };
        var classicHit = Assert.Single(Run(new PO004UndefinedChildFlow(), localClassic));
        Assert.Equal(canonicalId, classicHit.Component);

        var tableDep = B.Empty() with { Workflows = [parent], MissingDependencies = [B.Dep("1", null, canonicalId)] };
        var tableHit = Assert.Single(Run(new PO004UndefinedChildFlow(), tableDep));
        Assert.Equal(canonicalId, tableHit.Component);

        var workflowDep = B.Empty() with { Workflows = [parent], MissingDependencies = [B.Dep("29", null, canonicalId)] };
        Assert.Empty(Run(new PO004UndefinedChildFlow(), workflowDep));

        const string otherId = "99999999-3333-4444-5555-666666666666";
        var contradictoryDep = B.Empty() with { Workflows = [parent], MissingDependencies = [B.Dep("29", canonicalId, otherId)] };
        var contradictoryHit = Assert.Single(Run(new PO004UndefinedChildFlow(), contradictoryDep));
        Assert.Equal(canonicalId, contradictoryHit.Component);
    }

    private const string Manifest = "solutions/Demo/solution.yml";

    private static Solution Yaml(string[] folders, params RootComponent[] roots) =>
        B.Empty() with { RootComponents = roots, SourceFolders = folders, ManifestFile = Manifest };

    [Fact]
    public void PO013_fires_for_root_component_without_source_folder()
    {
        var s = Yaml(["entities/demo_other"], new RootComponent("1", "demo_item", null));

        var f = Assert.Single(Run(new PO013RootComponentWithoutSourceFolder(), s));

        Assert.Equal("Root component 'demo_item' (type 1) has no source folder 'entities/demo_item'.", f.Message);
        Assert.Equal("demo_item", f.Component);
        Assert.Equal("solutions/Demo/rootcomponents.yml", f.File);
        Assert.Equal(Severity.Error, f.Severity);
    }

    [Fact]
    public void PO013_fires_with_empty_source_folders()
    {
        var s = Yaml([], new RootComponent("300", "demo_app", null));

        var f = Assert.Single(Run(new PO013RootComponentWithoutSourceFolder(), s));

        Assert.Contains("'canvasapps/demo_app'", f.Message);
    }

    [Fact]
    public void PO013_names_cloud_flow_by_normalized_id()
    {
        var s = Yaml([], new RootComponent("29", null, "{ABCD-1}"));

        var f = Assert.Single(Run(new PO013RootComponentWithoutSourceFolder(), s));

        Assert.Equal("abcd-1", f.Component);
        Assert.Contains("'modernflows/abcd-1'", f.Message);
    }

    [Fact]
    public void PO013_ignores_case_of_folder()
    {
        var s = Yaml(["entities/DEMO_Item", "modernflows/abcd-1", "environmentvariabledefinitions/Demo_Var"],
            new RootComponent("1", "demo_item", null),
            new RootComponent("29", null, "ABCD-1"),
            new RootComponent("380", "demo_var", null));

        Assert.Empty(Run(new PO013RootComponentWithoutSourceFolder(), s));
    }

    [Fact]
    public void PO013_quiet_for_xml_layout()
    {
        var s = B.Empty() with { RootComponents = [new RootComponent("1", "demo_item", null)] };

        Assert.Empty(Run(new PO013RootComponentWithoutSourceFolder(), s));
    }

    [Fact]
    public void PO013_skips_unchecked_types_and_missing_names()
    {
        var s = Yaml([], new RootComponent("61", "demo_web", null), new RootComponent("29", null, null), new RootComponent("1", null, null));

        Assert.Empty(Run(new PO013RootComponentWithoutSourceFolder(), s));
    }

    [Theory]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "aaaaaaaa-1111-4222-8333-444455556666", true)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "{AAAAAAAA-1111-4222-8333-444455556666}", true)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "(aaaaaaaa-1111-4222-8333-444455556666)", true)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "aaaaaaaa111142228333444455556666", true)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "{aaaaaaaa111142228333444455556666}", true)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "(aaaaaaaa111142228333444455556666)", true)]
    [InlineData("modernflows/aaaaaaaa111142228333444455556666", "aaaaaaaa-1111-4222-8333-444455556666", true)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "(aaaaaaaa-1111-4222-8333-444455556666}", false)]
    [InlineData("modernflows/aaaaaaaa-1111-4222-8333-444455556666", "bbbbbbbb-1111-4222-8333-444455556666", false)]
    public void PO013_matches_type29_folder_by_guid_equivalence_and_rejects_malformed_wrappers(string folder, string rootId, bool quiet)
    {
        var s = Yaml([folder], new RootComponent("29", null, rootId));
        var findings = Run(new PO013RootComponentWithoutSourceFolder(), s);
        if (quiet)
        {
            Assert.Empty(findings);
        }
        else
        {
            Assert.Single(findings);
        }
    }

    [Theory]
    [InlineData(1, "demo_status")]
    [InlineData("1", "demo_status,demo_note")]
    public void PO015_fires_for_create_trigger_with_filter_columns(object message, string filter)
    {
        var s = B.Empty() with { Workflows = [B.Flow(name: "Cre", triggers: B.RowTrigger(message, filter))] };

        var f = Assert.Single(Run(new PO015CreateTriggerWithFilterColumns(), s));

        Assert.Equal("When_a_row", f.Component);
        Assert.Equal(Severity.Error, f.Severity);
        Assert.Equal("Flow 'Cre' has filter columns on a create-only trigger of 'demo_item'; in observed runs such a flow never started.", f.Message);
    }

    [Theory]
    [InlineData(1, null)]
    [InlineData(1, "")]
    [InlineData(1, "  ")]
    [InlineData(2, "demo_status")]
    [InlineData(3, "demo_status")]
    [InlineData(4, "demo_status")]
    [InlineData(5, "demo_status")]
    [InlineData(6, "demo_status")]
    [InlineData(7, "demo_status")]
    public void PO015_quiet_for_other_change_types_or_no_filter(object message, string? filter)
    {
        var s = B.Empty() with { Workflows = [B.Flow(triggers: B.RowTrigger(message, filter))] };

        Assert.Empty(Run(new PO015CreateTriggerWithFilterColumns(), s));
    }

    [Fact]
    public void PO015_quiet_for_another_operation()
    {
        var trigger = new Dictionary<string, object>
        {
            ["Other"] = new
            {
                type = "OpenApiConnectionWebhook",
                inputs = new
                {
                    host = new { operationId = "OtherTrigger" },
                    parameters = new Dictionary<string, object> { ["subscriptionRequest/message"] = 1, ["subscriptionRequest/entityname"] = "demo_item", ["subscriptionRequest/filteringattributes"] = "demo_status" },
                },
            },
        };
        var s = B.Empty() with { Workflows = [B.Flow(triggers: trigger)] };

        Assert.Empty(Run(new PO015CreateTriggerWithFilterColumns(), s));
    }

    [Fact]
    public void Analyzer_sorts_findings_ordinally_by_rule_then_component_message_file()
    {
        var s = B.Empty() with
        {
            Workflows = [B.Flow(refs: ["demo_b"], children: ["bbbb"])],
            EnvironmentVariables = [B.Env("demo_a", required: true)],
        };

        var ids = Analyzer.Run(s).Select(f => f.RuleId + "|" + f.Component + "|" + f.Message + "|" + f.File).ToList();

        Assert.Equal(ids.Order(StringComparer.Ordinal).ToList(), ids);
        Assert.Equal(3, ids.Count);
    }

    private static Solution Maps(SiteMap map, params CanvasAppMeta[] canvas) => B.Empty() with { SiteMaps = [map], CanvasApps = canvas };

    [Fact]
    public void PO024_fires_for_a_page_target_the_solution_does_not_hold_when_it_holds_canvas_apps()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["demo_missing"]), B.Canvas("demo_other"));

        var f = Assert.Single(Run(new PO024SiteMapPageMissing(), s));

        Assert.Equal("PO024", f.RuleId);
        Assert.Equal(Severity.Error, f.Severity);
        Assert.Equal("Site map 'demo_map' opens custom page 'demo_missing', which is not in the solution or its dependencies.", f.Message);
        Assert.Equal("demo_missing", f.Component);
        Assert.Equal("AppModuleSiteMaps/demo_map/AppModuleSiteMap.xml", f.File);
        Assert.Empty(new PO024SiteMapPageMissing().NotChecked(s));
    }

    [Fact]
    public void PO024_quiet_for_a_held_page_ignoring_case()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["DEMO_page"]), B.Canvas("demo_PAGE"));

        Assert.Empty(Run(new PO024SiteMapPageMissing(), s));
        Assert.Empty(new PO024SiteMapPageMissing().NotChecked(s));
    }

    [Fact]
    public void PO024_quiet_for_a_page_declared_by_schema_name()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["demo_missing"]), B.Canvas("demo_other")) with { MissingDependencies = [B.Dep("300", "Demo_Missing")] };

        Assert.Empty(Run(new PO024SiteMapPageMissing(), s));
        Assert.Empty(new PO024SiteMapPageMissing().NotChecked(s));
    }

    [Fact]
    public void PO024_quiet_for_a_site_map_with_no_page_target()
    {
        var s = Maps(B.SiteMap("demo_map"), B.Canvas("demo_other"));

        Assert.Empty(Run(new PO024SiteMapPageMissing(), s));
        Assert.Empty(new PO024SiteMapPageMissing().NotChecked(s));
    }

    [Fact]
    public void PO024_gives_a_note_and_no_finding_when_the_solution_holds_no_canvas_app()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["demo_missing", "DEMO_MISSING", "demo_declared"])) with { MissingDependencies = [B.Dep("300", "demo_declared")] };

        Assert.Empty(Run(new PO024SiteMapPageMissing(), s));
        Assert.Equal(
            ["PO024 not checked for site map 'demo_map': custom page 'demo_missing' is not in the solution, and the solution holds no canvas apps to check it against."],
            Analyzer.NotChecked(s));
    }

    [Fact]
    public void PO024_gives_a_note_for_a_generative_page_unless_it_is_declared()
    {
        var map = B.SiteMap("demo_map", genPageIds: [B.Guid(1), B.Guid(2)]);
        var s = Maps(map, B.Canvas("demo_other")) with { MissingDependencies = [B.Dep("300", null, id: B.Guid(2))] };

        Assert.Empty(Run(new PO024SiteMapPageMissing(), s));
        Assert.Equal(
            [$"PO024 not checked for site map 'demo_map': generative page '{B.Guid(1)}' is not checked, because uxagentprojects/ is not read."],
            Analyzer.NotChecked(s));
    }

    [Fact]
    public void PO024_gives_one_finding_for_a_target_named_twice_in_one_site_map()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["demo_missing", "DEMO_Missing"]), B.Canvas("demo_other"));

        Assert.Single(Run(new PO024SiteMapPageMissing(), s));
    }

    [Fact]
    public void PO024_checks_each_site_map()
    {
        var s = B.Empty() with
        {
            SiteMaps = [B.SiteMap("demo_a", pages: ["demo_missing"]), B.SiteMap("demo_b", pages: ["demo_missing"])],
            CanvasApps = [B.Canvas("demo_other")],
        };

        Assert.Equal(["demo_a", "demo_b"], Run(new PO024SiteMapPageMissing(), s).Select(f => f.File!.Split('/')[1]));
    }

    [Fact]
    public void PO024_quiet_for_a_page_held_only_as_a_custom_page_root_component()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["Demo_Held", "demo_other_type"]), B.Canvas("demo_other")) with
        {
            RootComponents = [new RootComponent("300", "demo_held", null), new RootComponent("29", "demo_other_type", null)],
        };

        Assert.Equal(["demo_other_type"], Run(new PO024SiteMapPageMissing(), s).Select(f => f.Component));
    }

    [Fact]
    public void PO024_gives_two_findings_for_one_missing_page_in_two_site_maps()
    {
        var s = B.Empty() with
        {
            SiteMaps = [B.SiteMap("demo_a", pages: ["demo_missing"]), B.SiteMap("demo_b", pages: ["demo_missing"])],
            CanvasApps = [B.Canvas("demo_other")],
        };

        Assert.Equal(2, Run(new PO024SiteMapPageMissing(), s).Count);
    }

    [Fact]
    public void PO024_note_with_a_line_break_and_a_forged_command_is_one_cleaned_line()
    {
        var s = Maps(B.SiteMap("demo_map", pages: ["demo_x\n::error::forged"]));
        var error = new StringWriter();

        PowerOps.Core.Output.TextReport.WriteNotChecked(new PowerOps.Core.Output.AnalysisResult([new PowerOps.Core.Output.SolutionResult("a/b", s, []) { NotChecked = Analyzer.NotChecked(s) }]), error);

        var line = Assert.Single(error.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.StartsWith("note: a/b: PO024 not checked for site map 'demo_map': custom page 'demo_x ::error::forged' is not in the solution", line);
    }

    [Fact]
    public void PO024_runs_in_linear_time_on_50000_targets_and_50000_unrelated_dependencies()
    {
        var s = B.Empty() with
        {
            SiteMaps = [B.SiteMap("demo_map", pages: [.. Enumerable.Range(0, 50_000).Select(i => $"demo_page{i}")], genPageIds: [.. Enumerable.Range(0, 50_000).Select(B.Guid)])],
            CanvasApps = [B.Canvas("demo_other")],
            MissingDependencies = [.. Enumerable.Range(0, 50_000).Select(i => B.Dep("300", $"demo_unrelated{i}", B.Guid(100_000 + i)))],
        };

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var findings = Run(new PO024SiteMapPageMissing(), s);
        var notes = new PO024SiteMapPageMissing().NotChecked(s).ToList();

        Assert.Equal(50_000, findings.Count);
        Assert.Equal(50_000, notes.Count);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed}");
    }

    private static Solution WithAgents(params Agent[] agents) => B.Empty() with { Agents = agents };

    [Fact]
    public void PO027_evaluates_an_mcptool_kind_tool_of_a_standard_harness_agent()
    {
        var tool = B.Tool("demo_agent.tool.Docs", mcp: true, mode: "Maker") with { Action = null, Kind = "McpTool" };
        var rule = new PO027McpToolWithoutGenerativeOrchestration();

        var f = Assert.Single(Run(rule, WithAgents(B.Agent(generative: false, tools: [tool]))));
        Assert.Equal("PO027", f.RuleId);
        Assert.Equal("demo_agent.tool.Docs", f.Component);
        Assert.Empty(rule.NotChecked(WithAgents(B.Agent(generative: false, tools: [tool]))));
        Assert.Equal(
            ["PO027 not checked for agent 'demo_agent': its configuration.json doesn't say whether generative orchestration is on."],
            rule.NotChecked(WithAgents(B.Agent(generative: null, tools: [tool]))));
    }

    [Fact]
    public void Analyzer_evaluates_mcptool_and_configuration_instructions_for_a_standard_harness_agent()
    {
        var toolNoMode = B.Tool("demo_agent.tool.Docs", mcp: true, mode: null) with { Action = null, Kind = "McpTool" };
        var s = WithAgents(B.Agent(generative: true, instructions: "", tools: [toolNoMode]) with
        {
            InstructionsFromConfiguration = true,
            InstructionsFile = "bots/demo_agent/configuration.json",
        });

        var findings = Analyzer.Run(s);
        var notes = Analyzer.NotChecked(s);

        Assert.Contains(findings, f => f.RuleId == "PO028" && f.File == "bots/demo_agent/configuration.json");
        Assert.Contains("PO030 not checked for McpTool components without authMode on agent 'demo_agent': verify connector authentication mode in Copilot Studio.", notes);
        Assert.Contains("PO031 not checked for agent 'demo_agent': it has at least one MCP server, and the exports read here don't list the tools an MCP server publishes.", notes);
    }

    [Fact]
    public void PO027_fires_for_an_mcp_tool_when_generative_orchestration_is_off()
    {
        var s = WithAgents(B.Agent(generative: false, tools: [B.Tool("demo_agent.topic.Orders", mcp: true)]));

        var f = Assert.Single(Run(new PO027McpToolWithoutGenerativeOrchestration(), s));

        Assert.Equal("PO027", f.RuleId);
        Assert.Equal(Severity.Error, f.Severity);
        Assert.Equal("Agent 'demo_agent' has MCP server 'demo_agent.topic.Orders', but its generative orchestration is off, which MCP needs.", f.Message);
        Assert.Equal("demo_agent.topic.Orders", f.Component);
        Assert.Equal("botcomponents/demo_agent.topic.Orders/data", f.File);
    }

    [Fact]
    public void PO027_fires_for_an_agent_with_the_default_virtual_agents_recognizer()
    {
        var s = WithAgents(B.Agent(generative: false, recognizer: "VirtualAgentsRecognizer", tools: [B.Tool(mcp: true)]));

        Assert.Single(Run(new PO027McpToolWithoutGenerativeOrchestration(), s));
    }

    [Fact]
    public void PO027_is_quiet_when_generative_orchestration_is_on_or_the_tool_is_not_mcp()
    {
        Assert.Empty(Run(new PO027McpToolWithoutGenerativeOrchestration(), WithAgents(B.Agent(generative: true, tools: [B.Tool(mcp: true)]))));
        Assert.Empty(Run(new PO027McpToolWithoutGenerativeOrchestration(), WithAgents(B.Agent(generative: false, tools: [B.Tool(mcp: false)]))));
    }

    [Fact]
    public void PO027_says_not_checked_when_generative_orchestration_is_unknown_and_an_mcp_tool_is_present()
    {
        var rule = new PO027McpToolWithoutGenerativeOrchestration();
        var withMcp = WithAgents(B.Agent(generative: null, tools: [B.Tool(mcp: true)]));
        var withoutMcp = WithAgents(B.Agent(generative: null, tools: [B.Tool(mcp: false)]));

        Assert.Empty(Run(rule, withMcp));
        Assert.Equal(["PO027 not checked for agent 'demo_agent': its configuration.json doesn't say whether generative orchestration is on."], rule.NotChecked(withMcp));
        Assert.Empty(rule.NotChecked(withoutMcp));
    }

    [Theory]
    [InlineData("CLIAgentRecognizer")]
    [InlineData("")]
    public void PO027_is_quiet_for_an_agent_outside_the_standard_harness_and_gives_the_harness_note(string recognizer)
    {
        var rule = new PO027McpToolWithoutGenerativeOrchestration();
        var s = WithAgents(B.Agent(generative: false, recognizer: recognizer, tools: [B.Tool(mcp: true)]));

        Assert.Empty(Run(rule, s));
        Assert.Equal([$"PO027 to PO031 not checked for agent 'demo_agent': its recognizer is '{recognizer}', not GenerativeAIRecognizer or VirtualAgentsRecognizer, so it may not run on the standard harness that these rules read."], rule.NotChecked(s));
    }

    [Fact]
    public void PO027_gives_the_harness_note_for_an_agent_without_a_configuration()
    {
        var rule = new PO027McpToolWithoutGenerativeOrchestration();
        var s = WithAgents(B.Agent(tools: [B.Tool(mcp: true)]) with { Configuration = null });

        Assert.Empty(Run(rule, s));
        Assert.Equal(["PO027 to PO031 not checked for agent 'demo_agent': its configuration.json is missing or isn't a JSON object."], rule.NotChecked(s));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("GenerativeAIRecognizer")]
    [InlineData("VirtualAgentsRecognizer")]
    public void PO027_gives_no_harness_note_for_a_placed_agent(string? recognizer) =>
        Assert.Empty(new PO027McpToolWithoutGenerativeOrchestration().NotChecked(WithAgents(B.Agent(recognizer: recognizer))));

    [Fact]
    public void PO027_says_not_checked_for_each_unread_file_of_a_placed_agent_and_has_no_finding_from_it()
    {
        var rule = new PO027McpToolWithoutGenerativeOrchestration();
        var s = WithAgents(B.Agent(generative: false, unread: ["botcomponents/demo_agent.topic.Z/data", "botcomponents/demo_agent.topic.A/data"]));

        Assert.Empty(Run(rule, s));
        Assert.Equal(
            [
                "PO027 not checked for agent 'demo_agent': 'botcomponents/demo_agent.topic.Z/data' is valid YAML whose keys PowerOps can't map, so the tool it may hold isn't read, and PO030 and PO031 don't check it either.",
                "PO027 not checked for agent 'demo_agent': 'botcomponents/demo_agent.topic.A/data' is valid YAML whose keys PowerOps can't map, so the tool it may hold isn't read, and PO030 and PO031 don't check it either.",
            ],
            rule.NotChecked(s));
    }

    [Fact]
    public void PO027_gives_only_the_harness_note_for_an_unplaced_agent_with_an_unread_file()
    {
        var rule = new PO027McpToolWithoutGenerativeOrchestration();
        var s = WithAgents(B.Agent(recognizer: "CLIAgentRecognizer", unread: ["botcomponents/demo_agent.topic.A/data"]));

        Assert.Equal([$"PO027 to PO031 not checked for agent 'demo_agent': its recognizer is 'CLIAgentRecognizer', not GenerativeAIRecognizer or VirtualAgentsRecognizer, so it may not run on the standard harness that these rules read."], rule.NotChecked(s));
    }

    [Fact]
    public void PO027_gives_findings_in_file_order()
    {
        var s = WithAgents(
            B.Agent("demo_b", generative: false, tools: [B.Tool("demo_b.topic.Z", mcp: true), B.Tool("demo_b.topic.A", mcp: true)]),
            B.Agent("demo_a", generative: false, tools: [B.Tool("demo_a.topic.X", mcp: true)]));

        var findings = Run(new PO027McpToolWithoutGenerativeOrchestration(), s);

        Assert.Equal(["demo_a.topic.X", "demo_b.topic.A", "demo_b.topic.Z"], findings.Select(f => f.Component));
    }
}