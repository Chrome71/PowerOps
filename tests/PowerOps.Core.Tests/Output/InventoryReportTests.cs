using System.Diagnostics;
using System.Text.Json;

using PowerOps.Core.Flows;
using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Readers;
using PowerOps.Core.Tests.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Output;

public class InventoryReportTests
{
    // Made-up ids, not of the 0000000x-0000-... form, so a leak would be visible.
    private const string G1 = "3f2a9c1e-7b4d-4e8a-9c2f-1a2b3c4d5e6f";
    private const string G2 = "8d7c6b5a-4e3f-4a2b-8c1d-9e8f7a6b5c4d";
    private const string Hex32 = "0a1b2c3d4e5f60718293a4b5c6d7e8f9";
    private const string Apis = "/providers/Microsoft.PowerApps/apis/";

    private static int _flowId;

    private static Workflow Flow(
        string name,
        Dictionary<string, object>? actions = null,
        Dictionary<string, object>? triggers = null,
        (string Key, string? Logical, string Api)[]? refs = null,
        string? id = null)
    {
        var connectionReferences = (refs ?? []).ToDictionary(
            r => r.Key,
            r => (object)new { connection = new { connectionReferenceLogicalName = r.Logical }, api = new { name = r.Api } });
        var json = JsonSerializer.Serialize(new { properties = new { connectionReferences, definition = new { triggers = triggers ?? [], actions = actions ?? [] } } });
        return new Workflow(id ?? $"a1b2c3d4-1111-4222-8333-{Interlocked.Increment(ref _flowId):x12}", name, 5, 1, $"Workflows/flow{_flowId}.json", json);
    }

    private static object Http(string uri, object? headers = null) => new { type = "Http", inputs = new { method = "GET", uri, headers } };

    private static object Op(string operationId, string apiId = Apis + "shared_commondataserviceforapps") =>
        new { type = "OpenApiConnection", inputs = new { host = new { apiId, operationId, connectionName = "x" } } };

    private const string AgentFlowNeed = "An agent flow is billed in Copilot Credits for each action and its trigger, needs no Power Automate licence, and starts no new run when the environment has no credits available.";

    private const string AiBuilderNeed = "An AI Builder action uses the environment's AI Builder credits, then Copilot Credits, and is blocked when neither is available (in an agent flow, Copilot Credits only); no new seeded or add-on AI Builder credits come from 2026-11-01, existing ones last to the end of their contract, and Learn's pages disagree on whether the flow also needs Power Automate Premium.";

    private static CanvasAppMeta Canvas(string name, int? type = null, Dictionary<string, string>? connections = null, string[]? tables = null, string[]? connectors = null) =>
        new(name, type, connections ?? [], $"CanvasApps/{name}.meta.xml", tables ?? [], connectors ?? [], []);

    private static Inventory Build(Solution s, bool showValues = false, bool yaml = false) =>
        InventoryReport.Build([new LoadedSolution("demo", s, yaml)], showValues);

    private static InventorySolution One(Solution s, bool showValues = false, bool yaml = false) =>
        Assert.Single(Build(s, showValues, yaml).Solutions);

    private static string Text(Inventory i)
    {
        var w = new StringWriter();
        InventoryReport.WriteText(w, i);
        return w.ToString();
    }

    private static string Json(Inventory i)
    {
        var w = new StringWriter();
        InventoryReport.WriteJson(w, i);
        return w.ToString();
    }

    private static string Markdown(Inventory i)
    {
        var w = new StringWriter();
        InventoryReport.WriteMarkdown(w, i);
        return w.ToString();
    }

    private static string Notes(Inventory i)
    {
        var w = new StringWriter();
        InventoryReport.WriteNotes(w, i);
        return w.ToString();
    }

    private static string[] Formats(Inventory i) => [Text(i), Json(i), Markdown(i)];

    private static string[] Ids(InventorySolution s) => [.. s.LicenceDrivers.Select(d => d.Id)];

    [Fact]
    public void Connectors_gather_references_flows_apps_and_agent_tools_sorted()
    {
        var s = B.Empty() with
        {
            ConnectionReferences =
            [
                B.Ref("demo_RefB", Apis + "shared_office365"),
                B.Ref("demo_refA", Apis + "shared_Office365"),
                B.Ref("demo_Mcp", Apis + "shared_demo"),
                new ConnectionReference("demo_NoConnector", null, "Other/Customizations.xml"),
            ],
            Workflows =
            [
                Flow("Zeta flow", refs: [("shared_office365", "demo_RefB", "shared_office365"), ("shared_sharepointonline", null, "shared_sharepointonline")]),
                Flow("Alpha flow", refs: [("shared_office365", "demo_refa", "shared_office365")]),
            ],
            CanvasApps =
            [
                Canvas("Orders", connections: new() { ["a"] = Apis + "shared_sharepointonline", ["b"] = "" }),
                Canvas("Page", 2, new() { ["a"] = Apis + "shared_office365" }),
                Canvas("Code", 4, new() { ["a"] = "shared_office365" }),
            ],
            Agents = [B.Agent(tools: [new AgentTool("demo_agent.tool.Search", null, true, "Invoker", "botcomponents/x/data", ConnectionReference: "demo_mcp", Kind: "McpTool")])],
        };

        var c = One(s).Connectors;

        Assert.Equal(["shared_demo", "shared_office365", "shared_sharepointonline"], c.Select(x => x.Id));
        Assert.Equal(["demo_Mcp"], c[0].References);
        Assert.Equal([new InventoryUser("agentTool", "demo_agent.tool.Search")], c[0].Users);
        Assert.Equal(["demo_refA", "demo_RefB"], c[1].References);
        Assert.Equal(
            [new InventoryUser("codeApp", "Code"), new InventoryUser("customPage", "Page"), new InventoryUser("flow", "Alpha flow"), new InventoryUser("flow", "Zeta flow")],
            c[1].Users);
        Assert.Empty(c[2].References);
        Assert.Equal([new InventoryUser("canvasApp", "Orders"), new InventoryUser("flow", "Zeta flow")], c[2].Users);
        Assert.Equal(["shared_demo", "shared_office365", "shared_sharepointonline"], One(s).NotClassified.Select(n => n.Id));
    }

    [Fact]
    public void Custom_connectors_come_from_root_components_missing_dependencies_and_canvas_apps()
    {
        var s = B.Empty() with
        {
            RootComponents = [new RootComponent("372", "demo_Zed", null), new RootComponent("372", null, "x"), new RootComponent("1", "demo_table", null)],
            MissingDependencies = [B.Dep("372", "demo_Other"), B.Dep("372", "DEMO_ZED")],
            CanvasApps = [Canvas("App", connectors: ["demo_alpha", "demo_zed"])],
        };

        var r = One(s);

        Assert.Equal(
            [
                new InventoryCustomConnector("(no schema name)", true),
                new InventoryCustomConnector("demo_alpha", false),
                new InventoryCustomConnector("demo_Other", false),
                new InventoryCustomConnector("demo_Zed", true),
            ],
            r.CustomConnectors);
        var driver = Assert.Single(r.LicenceDrivers);
        Assert.Equal("custom-connector", driver.Id);
        Assert.Equal(["(no schema name)", "demo_alpha", "demo_Other", "demo_Zed"], driver.Where);
    }

    [Fact]
    public void A_missing_dependency_of_type_372_alone_fires_custom_connector()
    {
        var r = One(B.Empty() with { MissingDependencies = [B.Dep("372", "demo_Other")] });

        Assert.Equal([new InventoryCustomConnector("demo_Other", false)], r.CustomConnectors);
        Assert.Equal(["custom-connector"], Ids(r));
    }

    [Fact]
    public void Http_actions_in_flow_then_walk_order_with_host_only_when_shown()
    {
        var b = Flow("B flow", new()
        {
            ["Get"] = Http("https://api.contoso.com/v1/x"),
            ["Cond"] = new
            {
                type = "If",
                actions = new { },
                @else = new { actions = new { Inner = new { type = "HttpWebhook", inputs = new { subscribe = new { method = "POST", uri = "@parameters('demo_Base (demo_Base)')" } } } } },
            },
            ["Compose"] = new { type = "Compose", inputs = "x" },
        });
        var a = Flow("A flow", new() { ["Call"] = Http("@{variables('u')}") });
        var s = B.Empty() with { Workflows = [b, a] };

        Assert.Equal(
            [
                new InventoryHttpAction("B flow", "Get", "Http", "literal", null),
                new InventoryHttpAction("B flow", "Inner", "HttpWebhook", "variable", null),
                new InventoryHttpAction("A flow", "Call", "Http", "expression", null),
            ],
            One(s).HttpActions);
        Assert.Equal("api.contoso.com", One(s, showValues: true).HttpActions[0].Host);
        var driver = Assert.Single(One(s).LicenceDrivers);
        Assert.Equal("http-action", driver.Id);
        Assert.Equal(["flow 'B flow' action 'Get'", "flow 'B flow' action 'Inner'", "flow 'A flow' action 'Call'"], driver.Where);
    }

    [Fact]
    public void Request_triggers_in_key_order_with_kind_or_null()
    {
        var s = B.Empty() with
        {
            Workflows =
            [
                Flow("Triggers", triggers: new()
                {
                    ["manual"] = new { type = "Request", kind = "Http" },
                    ["button"] = new { type = "request", kind = "Button" },
                    ["nokind"] = new { type = "Request" },
                    ["rec"] = new { type = "Recurrence", recurrence = new { frequency = "Day", interval = 1 } },
                }),
            ],
        };

        var r = One(s);

        Assert.Equal(
            [new InventoryRequestTrigger("Triggers", "manual", "Http"), new InventoryRequestTrigger("Triggers", "button", "Button"), new InventoryRequestTrigger("Triggers", "nokind", null)],
            r.RequestTriggers);

        // Only the kind Http ("When an HTTP request is received") is a driver, ignoring case.
        var driver = Assert.Single(r.LicenceDrivers);
        Assert.Equal("http-action", driver.Id);
        Assert.Equal(["flow 'Triggers' trigger 'manual'"], driver.Where);
    }

    [Fact]
    public void Child_flows_give_the_name_in_the_solution_and_no_id_outside_it()
    {
        const string inside = "c1c1c1c1-2222-4333-8444-955566677788";
        const string outside = "d4d4d4d4-5555-4666-8777-988899900011";
        var child = new Workflow(inside, "Child flow", 5, 1, "Workflows/child.json", null);
        var parent = Flow("Parent", new()
        {
            ["CallIn"] = new { type = "Workflow", inputs = new { host = new { workflowReferenceName = "{" + inside.ToUpperInvariant() + "}" } } },
            ["CallOut"] = new { type = "Workflow", inputs = new { host = new { workflowReferenceName = outside } } },
        });
        var s = B.Empty() with { Workflows = [parent, child] };

        Assert.Equal([new InventoryChildFlow("Parent", "Child flow"), new InventoryChildFlow("Parent", null)], One(s).ChildFlows);
        foreach (var output in Formats(Build(s, showValues: true)))
        {
            Assert.DoesNotContain(outside, output, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("a flow not in this solution", Text(Build(s)), StringComparison.Ordinal);
        Assert.Contains("a flow not in this solution", Markdown(Build(s)), StringComparison.Ordinal);
    }

    [Fact]
    public void Dataverse_in_canvas_app_fires_on_a_table_but_not_for_code_apps_or_custom_pages()
    {
        var s = B.Empty() with
        {
            CanvasApps =
            [
                Canvas("Canvas Tables", tables: ["demo_item"]),
                Canvas("Code", 4, tables: ["demo_item"]),
                Canvas("Page", 2, new() { ["d"] = Apis + "shared_commondataserviceforapps" }, tables: ["demo_item"]),
            ],
        };

        var r = One(s);

        Assert.Equal(["dataverse-in-canvas-app", "code-app"], Ids(r));
        Assert.Equal(["Canvas Tables"], r.LicenceDrivers[0].Where);
        Assert.Equal(["Code"], r.LicenceDrivers[1].Where);
        Assert.Equal([new InventoryUser("customPage", "Page")], Assert.Single(r.Connectors).Users);
    }

    [Fact]
    public void Dataverse_in_canvas_app_fires_on_a_Dataverse_connection()
    {
        var r = One(B.Empty() with { CanvasApps = [Canvas("Orders", 0, new() { ["cds"] = Apis + "shared_commondataserviceforapps" })] });

        Assert.Equal(["dataverse-in-canvas-app"], Ids(r));
        Assert.Equal(["shared_commondataserviceforapps"], r.NotClassified.Select(n => n.Id));
    }

    [Fact]
    public void An_app_module_fires_model_driven_app()
    {
        var driver = Assert.Single(One(B.Empty() with { AppModules = [B.App("demo_orders")] }).LicenceDrivers);

        Assert.Equal("model-driven-app", driver.Id);
        Assert.Equal(["demo_orders"], driver.Where);
    }

    [Fact]
    public void The_observed_custom_connector_id_forms_resolve_from_an_app_and_a_flow()
    {
        var s = B.Empty() with
        {
            RootComponents = [new RootComponent("372", "cat_5Fenvironmentvariableconnector", null)],
            MissingDependencies = [B.Dep("372", "admin_5Foffice-20365-20management-20api")],
            CanvasApps = [Canvas("Env", connections: new() { ["c"] = Apis + "shared_cat-5fenvironmentvariableconnector-5f4c1d2e3f4a5b6c7d" })],
            Workflows = [Flow("Audit", refs: [("shared_admin", "demo_Audit", "shared_admin-5foffice-20365-20management-20api-5f8a9b0c1d2e3f4a5b")])],
        };

        var r = One(s);

        Assert.Equal(["admin_5foffice-20365-20management-20api", "cat_5fenvironmentvariableconnector"], r.Connectors.Select(c => c.Id));
        Assert.Equal([new InventoryUser("flow", "Audit")], r.Connectors[0].Users);
        Assert.Equal(["demo_Audit"], r.Connectors[0].References);
        Assert.Equal([new InventoryUser("canvasApp", "Env")], r.Connectors[1].Users);
        Assert.Empty(r.NotClassified);
        Assert.Equal(["custom-connector"], Ids(r));
    }

    [Fact]
    public void A_connector_id_equal_to_a_custom_connector_name_resolves()
    {
        var r = One(B.Empty() with
        {
            RootComponents = [new RootComponent("372", "demo_Custom", null)],
            ConnectionReferences = [B.Ref("demo_ref", Apis + "DEMO_custom")],
        });

        Assert.Equal(["demo_custom"], r.Connectors.Select(c => c.Id));
        Assert.Empty(r.NotClassified);
    }

    [Fact]
    public void When_two_custom_connector_names_prefix_an_id_the_longest_wins()
    {
        var r = One(B.Empty() with
        {
            RootComponents = [new RootComponent("372", "demo_a", null), new RootComponent("372", "demo_a_5Fb", null)],
            Workflows = [Flow("F", refs: [("k", "demo_ref", "shared_demo-a-5fb-5f0123456789abcdef")])],
        });

        Assert.Equal(["demo_a_5fb"], r.Connectors.Select(c => c.Id));
        Assert.Empty(r.NotClassified);
    }

    [Fact]
    public void A_desktop_flow_call_named_only_by_its_connection_reference_fires_desktop_flow_call()
    {
        var s = B.Empty() with
        {
            Workflows =
            [
                Flow(
                    "Desk",
                    new() { ["Run"] = new { type = "OpenApiConnection", inputs = new { host = new { operationId = "RunUIFlow_V2", connectionName = "shared_uiflow" } } } },
                    refs: [("shared_uiflow", "demo_ui", "shared_uiflow")]),
            ],
        };

        Assert.Equal(["flow 'Desk' action 'Run'"], Assert.Single(One(s).LicenceDrivers, d => d.Id == "desktop-flow-call").Where);
    }

    [Fact]
    public void A_desktop_flow_call_fires_desktop_flow_call_and_shared_uiflow_is_classified()
    {
        static object Ui(string op) => new { type = "OpenApiConnection", inputs = new { host = new { apiId = Apis + "shared_uiflow", operationId = op, connectionName = "x" } } };
        var s = B.Empty() with
        {
            Workflows =
            [
                Flow("Desk", new() { ["Run"] = Ui("RunUIFlow_V2"), ["Old"] = Ui("executedesktopuiflow"), ["Other"] = Ui("GetSomething") }, refs: [("shared_uiflow", "demo_ui", "shared_uiflow")]),
            ],
        };

        var r = One(s);

        var driver = Assert.Single(r.LicenceDrivers);
        Assert.Equal("desktop-flow-call", driver.Id);
        Assert.Equal(["flow 'Desk' action 'Run'", "flow 'Desk' action 'Old'"], driver.Where);
        Assert.Equal(["shared_uiflow"], r.Connectors.Select(c => c.Id));
        Assert.Empty(r.NotClassified);
    }

    [Fact]
    public void A_solution_with_none_of_these_has_no_driver_and_an_unlisted_connector_is_not_classified()
    {
        var r = One(B.Empty() with { Workflows = [Flow("Plain", new() { ["Compose"] = new { type = "Compose", inputs = "x" } }, refs: [("k", "demo_ref", "shared_demo")])] });

        Assert.Empty(r.LicenceDrivers);
        Assert.Equal([new InventoryNotClassified("shared_demo", "tier not classified: check the connector's reference page")], r.NotClassified);
    }

    [Fact]
    public void A_yaml_solution_gives_its_not_read_sentence_in_every_format_and_on_stderr()
    {
        var i = Build(B.Empty(), yaml: true);
        const string sentence = "canvas apps, model-driven apps and agents are not read in the YAML layout, so dataverse-in-canvas-app, model-driven-app and their users are not reported";

        Assert.Equal([sentence], Assert.Single(i.Solutions).NotRead);
        Assert.All(Formats(i), o => Assert.Contains(sentence, o, StringComparison.Ordinal));
        Assert.Equal($"note: demo: {sentence}\n", Notes(i).ReplaceLineEndings("\n"));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_canvas_app_with_unreadable_connections_or_tables_reports_nothing_of_it_but_its_sentence(bool connectionsNull, bool tablesNull)
    {
        var app = new CanvasAppMeta(
            "Orders",
            null,
            connectionsNull ? null : new Dictionary<string, string> { ["cds"] = Apis + "shared_commondataserviceforapps" },
            "CanvasApps/Orders.meta.xml",
            tablesNull ? null : ["demo_item"],
            tablesNull ? null : ["demo_cc"],
            null);
        var i = Build(B.Empty() with { CanvasApps = [app] });
        var r = Assert.Single(i.Solutions);
        const string sentence = "canvas app 'Orders': its connections or tables can't be read, so its connectors and drivers are not reported";

        Assert.Empty(r.Connectors);
        Assert.Empty(r.CustomConnectors);
        Assert.Empty(r.LicenceDrivers);
        Assert.Equal([sentence], r.NotRead);
        Assert.All(Formats(i), o => Assert.Contains(sentence, o, StringComparison.Ordinal));
        Assert.Equal($"note: demo: {sentence}\n", Notes(i).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void An_agent_flow_fires_agent_flow_with_the_flow_as_where()
    {
        var r = One(B.Empty() with { Workflows = [Flow("Answer", triggers: new() { ["manual"] = new { type = "Request", kind = "Skills" } }) with { ModernFlowType = 1 }] });

        var driver = Assert.Single(r.LicenceDrivers);
        Assert.Equal("agent-flow", driver.Id);
        Assert.Equal(AgentFlowNeed, driver.Need);
        Assert.Equal(["flow 'Answer'"], driver.Where);
        Assert.Equal([new InventoryRequestTrigger("Answer", "manual", "Skills")], r.RequestTriggers);
        Assert.Empty(r.NotRead);
    }

    [Fact]
    public void A_modern_flow_type_of_0_2_or_null_gives_no_agent_flow()
    {
        var r = One(B.Empty() with { Workflows = [Flow("Zero") with { ModernFlowType = 0 }, Flow("Two") with { ModernFlowType = 2 }, Flow("Null")] });

        Assert.DoesNotContain("agent-flow", Ids(r));
    }

    [Fact]
    public void An_ai_builder_action_fires_ai_builder_action_whatever_its_api_id_and_in_an_agent_flow_too()
    {
        var s = B.Empty() with
        {
            Workflows =
            [
                Flow("Prompts", new()
                {
                    ["Run"] = Op("aibuilderpredict_customprompt"),
                    ["Keys"] = Op("AIBuilderPredict_keyphraseextraction"),
                    ["Group"] = Op("aibuilderpredict_customprompt", "providers/Microsoft.ProcessSimple/operationGroups/aibuilder"),
                }) with { ModernFlowType = 0 },
                Flow("Plain", new() { ["Run"] = Op("aibuilderpredict_customprompt") }),
                Flow("Agent", new() { ["Prompt"] = Op("aibuilderpredict_customprompt", "providers/Microsoft.ProcessSimple/operationGroups/aibuilder") }) with { ModernFlowType = 1 },
            ],
        };

        var r = One(s);

        Assert.Equal(["agent-flow", "ai-builder-action"], Ids(r));
        Assert.Equal(["flow 'Agent'"], r.LicenceDrivers[0].Where);
        Assert.Equal(AiBuilderNeed, r.LicenceDrivers[1].Need);
        Assert.Equal(
            ["flow 'Prompts' action 'Run'", "flow 'Prompts' action 'Keys'", "flow 'Prompts' action 'Group'", "flow 'Plain' action 'Run'", "flow 'Agent' action 'Prompt'"],
            r.LicenceDrivers[1].Where);
    }

    [Fact]
    public void Other_dataverse_operations_and_a_bare_aibuilder_give_no_ai_builder_action()
    {
        var r = One(B.Empty() with
        {
            Workflows = [Flow("Rows", new() { ["Update"] = Op("UpdateOnlyRecord"), ["Bound"] = Op("PerformBoundAction"), ["Bare"] = Op("aibuilder") })],
        });

        Assert.Empty(r.LicenceDrivers);
    }

    [Fact]
    public void An_agent_flow_fires_no_http_action_or_desktop_flow_call_but_its_http_action_is_listed()
    {
        static Dictionary<string, object> Actions() => new()
        {
            ["Get"] = Http("https://api.contoso.com/v1/x"),
            ["Run"] = Op("RunUIFlow_V2", Apis + "shared_uiflow"),
        };

        var agent = One(B.Empty() with { Workflows = [Flow("Agent", Actions()) with { ModernFlowType = 1 }] });
        var cloud = One(B.Empty() with { Workflows = [Flow("Cloud", Actions()) with { ModernFlowType = 0 }] });

        Assert.Equal(["agent-flow"], Ids(agent));
        Assert.Equal([new InventoryHttpAction("Agent", "Get", "Http", "literal", null)], agent.HttpActions);
        Assert.Equal(["http-action", "desktop-flow-call"], Ids(cloud));
        Assert.Equal(["flow 'Cloud' action 'Get'"], cloud.LicenceDrivers[0].Where);
        Assert.Equal(["flow 'Cloud' action 'Run'"], cloud.LicenceDrivers[1].Where);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    public void Another_modern_flow_type_fires_no_driver_and_gives_its_sentence_in_every_format_and_on_stderr(int type)
    {
        var i = Build(B.Empty() with
        {
            Workflows =
            [
                Flow("Copilot", new() { ["Get"] = Http("https://api.contoso.com/v1/x"), ["Prompt"] = Op("aibuilderpredict_customprompt") }, new() { ["manual"] = new { type = "Request", kind = "Skills" } }) with { ModernFlowType = type },
            ],
        });
        var r = Assert.Single(i.Solutions);
        var sentence = $"flow 'Copilot' has modern flow type {type}, which is neither a cloud flow nor a Copilot Studio agent flow and whose licensing no source states, so its drivers are not reported";

        Assert.Empty(r.LicenceDrivers);
        Assert.Equal([sentence], r.NotRead);
        Assert.Equal([new InventoryHttpAction("Copilot", "Get", "Http", "literal", null)], r.HttpActions);
        Assert.Equal([new InventoryRequestTrigger("Copilot", "manual", "Skills")], r.RequestTriggers);
        Assert.All(Formats(i), o => Assert.Contains(sentence, o, StringComparison.Ordinal));
        Assert.Equal($"note: demo: {sentence}\n", Notes(i).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void The_driver_set_is_closed_and_its_text_never_says_standard()
    {
        Assert.Equal(["http-action", "custom-connector", "dataverse-in-canvas-app", "model-driven-app", "code-app", "desktop-flow-call", "agent-flow", "ai-builder-action"], InventoryReport.Drivers.Select(d => d.Id));
        Assert.Equal(
            [
                "A flow with a premium connector, such as HTTP, needs Power Automate Premium for its users or a Process licence for the flow.",
                "Custom connectors are premium: an app's users need Power Apps Premium or per app, and a flow needs Power Automate Premium or a Process licence.",
                "A canvas app that uses Dataverse needs Power Apps Premium or per app for its users.",
                "A model-driven app is premium: its users need Power Apps Premium or per app.",
                "A code app's users sign in with Microsoft Entra ID and each needs a qualifying licence: Power Apps Premium, pay-as-you-go, an App Pass, or a Dynamics licence with Power Apps use rights (auto-claim can assign an available Premium licence).",
                "Running a desktop flow from a cloud flow needs Power Automate Premium for the connection's user; an unattended run also needs a Process licence or the unattended RPA add-on.",
                AgentFlowNeed,
                AiBuilderNeed,
            ],
            InventoryReport.Drivers.Select(d => d.Need));
        const string designation = "https://learn.microsoft.com/power-apps/maker/canvas-apps/license-designation";
        const string types = "https://learn.microsoft.com/power-platform/admin/power-automate-licensing/types";
        const string appsFaq = "https://learn.microsoft.com/power-platform/admin/powerapps-licensing-faq";
        Assert.Equal(
            [
                [designation, "https://learn.microsoft.com/training/modules/http-connectors/2-webhook", types],
                [designation, types],
                [appsFaq],
                [appsFaq],
                ["https://learn.microsoft.com/power-apps/developer/code-apps/overview"],
                ["https://learn.microsoft.com/connectors/uiflow/", "https://learn.microsoft.com/troubleshoot/power-platform/power-automate/desktop-flows/desktop-flow-run-time-license-check", types],
                [
                    "https://learn.microsoft.com/microsoft-copilot-studio/flows-overview",
                    "https://learn.microsoft.com/microsoft-copilot-studio/requirements-messages-management",
                    "https://learn.microsoft.com/microsoft-copilot-studio/flows-faqs",
                ],
                ["https://learn.microsoft.com/ai-builder/endofaibcredits", "https://learn.microsoft.com/ai-builder/credit-management", "https://learn.microsoft.com/ai-builder/administer-licensing"],
            ],
            InventoryReport.Drivers.Select(d => d.Sources));
        Assert.Equal(["2026-11-12", "2026-11-12", "2026-11-12", "2026-11-12", "2026-12-02", "2026-11-12", "2026-11-22", "2026-11-22"], InventoryReport.Drivers.Select(d => d.Verified));

        // Every section, the footer and both notRead sentences in all three formats.
        var i = InventoryReport.Build(
            [
                new LoadedSolution("demo", Everything(), false),
                new LoadedSolution("yaml", B.Empty(), true),
            ],
            showValues: false);
        Assert.All(Formats(i), o => Assert.DoesNotContain("standard", o, StringComparison.OrdinalIgnoreCase));
        Assert.Contains(InventoryReport.Footer, Text(i), StringComparison.Ordinal);
        Assert.Contains(InventoryReport.Footer, Markdown(i), StringComparison.Ordinal);
        Assert.Equal(InventoryReport.Drivers.Select(d => d.Id), Ids(i.Solutions[0]));
    }

    /// <summary>A solution that fills every section and fires every driver.</summary>
    private static Solution Everything() => B.Empty() with
    {
        RootComponents = [new RootComponent("372", "demo_Custom", null)],
        ConnectionReferences = [B.Ref("demo_ref", Apis + "shared_demo")],
        Workflows =
        [
            Flow(
                "Main",
                new()
                {
                    ["Get"] = Http("https://api.contoso.com/v1/x"),
                    ["Run"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = Apis + "shared_uiflow", operationId = "RunUIFlow_V2" } } },
                    ["Call"] = new { type = "Workflow", inputs = new { host = new { workflowReferenceName = "d4d4d4d4-5555-4666-8777-988899900011" } } },
                    ["Prompt"] = Op("aibuilderpredict_customprompt"),
                },
                new() { ["manual"] = new { type = "Request", kind = "Http" } },
                [("k", "demo_ref", "shared_demo")]),
            Flow("Agent", triggers: new() { ["manual"] = new { type = "Request", kind = "Skills" } }) with { ModernFlowType = 1 },
        ],
        CanvasApps = [Canvas("Orders", tables: ["demo_item"]), Canvas("Coder", 4), new CanvasAppMeta("Broken", null, null, "CanvasApps/Broken.meta.xml", null, null, null)],
        AppModules = [B.App("demo_orders")],
    };

    [Fact]
    public void Json_has_schema_version_3_every_array_and_the_nullable_fields()
    {
        using var doc = JsonDocument.Parse(Json(Build(Everything())));
        var root = doc.RootElement;

        Assert.Equal(["schemaVersion", "solutions"], root.EnumerateObject().Select(p => p.Name));
        Assert.Equal(3, root.GetProperty("schemaVersion").GetInt32());
        var s = Assert.Single(root.GetProperty("solutions").EnumerateArray().ToList());
        Assert.Equal(
            ["path", "uniqueName", "licenceDrivers", "notClassified", "connectors", "customConnectors", "httpActions", "requestTriggers", "childFlows", "notRead"],
            s.EnumerateObject().Select(p => p.Name));
        Assert.Equal(["id", "need", "sources", "verified", "where"], s.GetProperty("licenceDrivers")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["id", "references", "users"], s.GetProperty("connectors")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["kind", "name"], s.GetProperty("connectors")[0].GetProperty("users")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(["name", "inSolution"], s.GetProperty("customConnectors")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, s.GetProperty("httpActions")[0].GetProperty("host").ValueKind);
        Assert.Equal(JsonValueKind.Null, s.GetProperty("childFlows")[0].GetProperty("child").ValueKind);

        using var empty = JsonDocument.Parse(Json(Build(B.Empty() with { Workflows = [Flow("T", triggers: new() { ["t"] = new { type = "Request" } })] })));
        var e = empty.RootElement.GetProperty("solutions")[0];
        Assert.Equal(JsonValueKind.Null, e.GetProperty("requestTriggers")[0].GetProperty("kind").ValueKind);
        Assert.All(e.EnumerateObject().Where(p => p.Name is not ("path" or "uniqueName" or "requestTriggers")), p => Assert.Equal(0, p.Value.GetArrayLength()));
        Assert.DoesNotContain('\r', Json(Build(Everything())));
    }

    [Fact]
    public void Text_lists_each_section_with_none_when_empty_and_the_footer()
    {
        var s = B.Empty() with { Workflows = [Flow("F", new() { ["Get"] = Http("https://api.contoso.com/v1/x") })] };
        var text = Text(Build(s));

        Assert.Equal(
            "demo (Demo)\n" +
            "  licenceDrivers (1):\n" +
            "    http-action: A flow with a premium connector, such as HTTP, needs Power Automate Premium for its users or a Process licence for the flow. " +
            "where: flow 'F' action 'Get' sources: https://learn.microsoft.com/power-apps/maker/canvas-apps/license-designation " +
            "https://learn.microsoft.com/training/modules/http-connectors/2-webhook https://learn.microsoft.com/power-platform/admin/power-automate-licensing/types\n" +
            "  notClassified (0):\n    none\n" +
            "  connectors (0):\n    none\n" +
            "  customConnectors (0):\n    none\n" +
            "  httpActions (1):\n    flow 'F' action 'Get' Http literal host not shown (--show-values)\n" +
            "  requestTriggers (0):\n    none\n" +
            "  childFlows (0):\n    none\n" +
            "  notRead (0):\n    none\n" +
            "Drivers come from a closed set with sources; a solution with no driver listed may still need a premium licence.\n",
            text);
        Assert.Contains("    flow 'F' action 'Get' Http literal host api.contoso.com\n", Text(Build(s, showValues: true)), StringComparison.Ordinal);
    }

    [Fact]
    public void Text_prints_connectors_custom_connectors_triggers_and_child_flows()
    {
        var text = Text(Build(Everything()));

        Assert.Contains("    shared_demo: references demo_ref; users flow 'Main'\n", text, StringComparison.Ordinal);
        Assert.Contains("    shared_demo: tier not classified: check the connector's reference page\n", text, StringComparison.Ordinal);
        Assert.Contains("    demo_Custom (in solution)\n", text, StringComparison.Ordinal);
        Assert.Contains("    flow 'Main' trigger 'manual' kind Http\n", text, StringComparison.Ordinal);
        Assert.Contains("    flow 'Main' calls a flow not in this solution\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_has_a_table_per_section_none_when_empty_and_escaped_cells()
    {
        var s = B.Empty() with { Workflows = [Flow("F|*x*", new() { ["Get"] = Http("https://api.contoso.com/v1/x") })] };
        var md = Markdown(Build(s));

        Assert.StartsWith("## demo (Demo)\n\n### licenceDrivers\n\n| Driver | Needs | Where | Sources |\n|---|---|---|---|\n| http-action | ", md, StringComparison.Ordinal);
        Assert.Contains("\n### httpActions\n\n| Flow | Action | Type | Endpoint | Host |\n|---|---|---|---|---|\n| F\\|\\*x\\* | Get | Http | literal | not shown |\n", md, StringComparison.Ordinal);
        Assert.Contains("\n### notClassified\n\nNone.\n", md, StringComparison.Ordinal);
        Assert.EndsWith("\n\nDrivers come from a closed set with sources; a solution with no driver listed may still need a premium licence.\n", md, StringComparison.Ordinal);
        Assert.Contains("| F\\|\\*x\\* | Get | Http | literal | api.contoso.com |\n", Markdown(Build(s, showValues: true)), StringComparison.Ordinal);

        var expression = Markdown(Build(B.Empty() with { Workflows = [Flow("F", new() { ["Get"] = Http("@{variables('u')}") })] }));
        Assert.Contains("| F | Get | Http | expression |  |\n", expression, StringComparison.Ordinal);
    }

    [Fact]
    public void Default_output_holds_no_host_path_id_address_or_header_value_and_show_values_adds_the_host_only()
    {
        // An '@' would make the URL an expression, so the address is percent-encoded as a query holds it.
        var s = B.Empty() with
        {
            Workflows =
            [
                Flow("Fetch", new() { ["Get"] = Http($"https://api.contoso.com/v1/orders?id={G1}&to=pat%40contoso.com", new Dictionary<string, string> { ["X-Api-Key"] = "hdr-value-71" }) }),
            ],
        };
        string[] never = ["/v1/orders", G1, "pat%40", "pat@", "hdr-value-71"];

        foreach (var output in Formats(Build(s)))
        {
            Assert.DoesNotContain("contoso", output, StringComparison.OrdinalIgnoreCase);
            Assert.All(never, v => Assert.DoesNotContain(v, output, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var output in Formats(Build(s, showValues: true)))
        {
            Assert.Contains("api.contoso.com", output, StringComparison.Ordinal);
            Assert.All(never, v => Assert.DoesNotContain(v, output, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Names_holding_a_url_an_id_or_an_address_are_replaced_unless_shown()
    {
        var flow = $"Sync https://contoso.sharepoint.com/sites/x {G1} pat@contoso.com";
        var action = $"Post {{{G2}}} {Hex32} ops@contoso.com";
        var s = B.Empty() with { Workflows = [Flow(flow, new() { [action] = Http("@{variables('u')}") })] };

        var r = One(s);
        Assert.Equal(new InventoryHttpAction("Sync [redacted URL] [id] [redacted address]", "Post [id] [id] [redacted address]", "Http", "expression", null), Assert.Single(r.HttpActions));
        foreach (var output in Formats(Build(s)))
        {
            Assert.All(["sharepoint", G1, G2, Hex32, "pat@", "ops@", "contoso"], v => Assert.DoesNotContain(v, output, StringComparison.OrdinalIgnoreCase));
            Assert.Contains("redacted URL", output, StringComparison.Ordinal);
            Assert.Contains("redacted address", output, StringComparison.Ordinal);
        }

        var shown = Build(s, showValues: true);
        Assert.Equal(new InventoryHttpAction(flow, action, "Http", "expression", null), Assert.Single(shown.Solutions[0].HttpActions));
        Assert.Contains(flow, Text(shown), StringComparison.Ordinal);
        Assert.Contains(action, Text(shown), StringComparison.Ordinal);
        Assert.Contains(G1, Markdown(shown), StringComparison.Ordinal);
        Assert.Contains(Hex32, Markdown(shown), StringComparison.Ordinal);
        Assert.Contains(G2, Json(shown), StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_with_the_word_Standard_prints_as_written()
    {
        var i = Build(B.Empty() with { Workflows = [Flow("Standard approvals", triggers: new() { ["manual"] = new { type = "Request", kind = "Button" } })] });

        Assert.All(Formats(i), o => Assert.Contains("Standard approvals", o, StringComparison.Ordinal));
    }

    [Fact]
    public void References_and_users_that_redact_alike_get_a_numbered_suffix()
    {
        var r = One(B.Empty() with
        {
            ConnectionReferences = [B.Ref($"demo_ref_{G1}", Apis + "shared_demo"), B.Ref($"demo_ref_{G2}", Apis + "shared_demo")],
            Workflows =
            [
                Flow($"Sync {G1}", refs: [("a", null, "shared_demo")]),
                Flow($"Sync {G2}", refs: [("a", null, "shared_demo")]),
            ],
            CanvasApps = [Canvas($"Sync {G1}", connections: new() { ["k"] = Apis + "shared_demo" })],
        });

        var c = Assert.Single(r.Connectors);
        Assert.Equal(["demo_ref_[id]", "demo_ref_[id] (2)"], c.References);
        Assert.Equal([new InventoryUser("canvasApp", "Sync [id]"), new InventoryUser("flow", "Sync [id]"), new InventoryUser("flow", "Sync [id] (2)")], c.Users);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a.")]
    [InlineData("a@")]
    [InlineData("0-")]
    [InlineData("f")]
    [InlineData("x://")]
    public void Redaction_of_a_very_long_name_runs_in_linear_time(string unit)
    {
        var name = string.Concat(Enumerable.Repeat(unit, 200_000 / unit.Length));
        var watch = Stopwatch.StartNew();

        var result = InventoryReport.Redact(name);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
        Assert.NotNull(result);
        Assert.Equal("[id]", InventoryReport.Redact(new string('f', 200_000)));
    }

    [Fact]
    public void Solutions_keep_the_order_given()
    {
        var i = InventoryReport.Build([new LoadedSolution("z", B.Empty(), false), new LoadedSolution("a", B.Empty() with { UniqueName = "Other" }, false)]);

        Assert.Equal(["z", "a"], i.Solutions.Select(s => s.Path));
        Assert.Equal(["Demo", "Other"], i.Solutions.Select(s => s.UniqueName));
    }

    private static Inventory FixturesInventory() =>
        InventoryReport.Build(AnalysisResult.LoadFound(SolutionDiscovery.Find(Path.Combine(Golden.RepoRoot, "tests", "fixtures")), Golden.RepoRoot));

    // The one writer of the inventory goldens (M107, Data row 8).
    [Fact]
    public void The_fixtures_match_the_goldens()
    {
        var i = FixturesInventory();

        Golden.Verify(Text(i), "inventory.txt");
        Golden.Verify(Json(i), "inventory.json");
        Golden.Verify(Markdown(i), "inventory.md");
    }

    [Fact]
    public void The_flow_credits_fixture_fires_agent_flow_and_ai_builder_action_only()
    {
        var r = Assert.Single(FixturesInventory().Solutions, s => s.Path == "tests/fixtures/flow-credits");

        Assert.Equal(["agent-flow", "ai-builder-action"], Ids(r));
        Assert.Equal(["flow 'Answer order question'"], r.LicenceDrivers[0].Where);
        Assert.Equal(["flow 'Read invoice' action 'Run_a_prompt'"], r.LicenceDrivers[1].Where);
        Assert.Empty(r.NotRead);
    }

    [Fact]
    public void By_default_the_fixtures_print_no_id_address_other_url_or_standard_in_any_format()
    {
        var sources = InventoryReport.Drivers.SelectMany(d => d.Sources).ToHashSet(StringComparer.Ordinal);

        foreach (var output in Formats(FixturesInventory()))
        {
            Assert.DoesNotMatch(@"(?i)[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", output);
            Assert.DoesNotMatch(@"(?i)[0-9a-f]{32}", output);
            Assert.DoesNotMatch(@"(?i)[a-z0-9._%+-]+@\u200B?[a-z0-9-]+\.[a-z0-9.-]+", output);
            Assert.DoesNotContain("standard", output, StringComparison.OrdinalIgnoreCase);
            // A URL is a scheme and "://", possibly broken by Markdown's zero-width space; each must be one of the drivers' sources.
            var urls = System.Text.RegularExpressions.Regex.Matches(output, @"(?i)\b[a-z][a-z0-9+.-]*:/\u200B?/[^\s|)""]*").Select(m => m.Value).ToList();
            Assert.All(urls, u => Assert.Contains(u, sources));
        }
    }

    [Fact]
    public void LoadFound_shows_a_yaml_solution_as_its_root_and_reads_each_path_once()
    {
        var root = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v1");
        var found = SolutionDiscovery.Find(root);

        var loaded = AnalysisResult.LoadFound([.. found, .. found], Golden.RepoRoot);

        var s = Assert.Single(loaded);
        Assert.True(s.FromYaml);
        Assert.Equal("tests/fixtures/powerops-seed-yaml/v1", s.Path);
        Assert.Equal(AnalysisResult.RunFound(found, Golden.RepoRoot).Solutions[0].Path, s.Path);
    }

    [Fact]
    public void LoadFound_names_the_solution_then_the_flow_file_for_an_unreadable_flow_as_analyze_does()
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Workflows/Flow-AA.json.data.xml", """
                <Workflow WorkflowId="{AA-11}" Name="My flow">
                  <JsonFileName>/Workflows/Flow-AA.json</JsonFileName>
                  <Category>5</Category><StateCode>0</StateCode>
                </Workflow>
                """)
            .Write("Workflows/Flow-AA.json", "[1]");

        var inventory = Assert.Throws<InvalidDataException>(() => AnalysisResult.LoadFound([t.Path], t.Path));
        var analyze = Assert.Throws<InvalidDataException>(() => AnalysisResult.RunFound([t.Path], t.Path));

        Assert.StartsWith($"{t.Path}: Workflows/Flow-AA.json: ", inventory.Message, StringComparison.Ordinal);
        Assert.Equal(analyze.Message, inventory.Message);
    }

    [Fact]
    public void A_connector_only_a_trigger_or_action_host_names_is_listed()
    {
        var r = One(B.Empty() with
        {
            Workflows =
            [
                Flow(
                    "Hosted",
                    new() { ["Post"] = Op("PostMessage", Apis + "shared_teams") },
                    new() { ["When"] = new { type = "OpenApiConnectionWebhook", inputs = new { host = new { apiId = Apis + "shared_sharepointonline", operationId = "OnNewItem" } } } }),
            ],
        });

        Assert.Equal(["shared_sharepointonline", "shared_teams"], r.Connectors.Select(c => c.Id));
        Assert.All(r.Connectors, c => Assert.Equal([new InventoryUser("flow", "Hosted")], c.Users));
        Assert.Equal(["shared_sharepointonline", "shared_teams"], r.NotClassified.Select(c => c.Id));
    }

    [Fact]
    public void An_operation_group_counts_through_its_backing_reference_and_is_not_read_without_one()
    {
        static object Group(string connectionName) => new
        {
            type = "OpenApiConnection",
            inputs = new { host = new { apiId = "providers/Microsoft.ProcessSimple/operationGroups/aibuilder", operationId = "aibuilderpredict_customprompt", connectionName } },
        };
        var r = One(B.Empty() with
        {
            Workflows =
            [
                Flow("Backed", new() { ["Predict"] = Group("shared_commondataserviceforapps") }, refs: [("shared_commondataserviceforapps", "demo_dv", "shared_commondataserviceforapps")]),
                Flow("BackedByApi", new() { ["Predict"] = Group("shared_commondataserviceforapps") }, refs: [("demo_dv_key", "demo_dv", "shared_commondataserviceforapps")]),
                Flow("Unbacked", new() { ["Predict"] = Group("missing") }),
            ],
        });

        Assert.Equal(["shared_commondataserviceforapps"], r.Connectors.Select(c => c.Id));
        Assert.Empty(r.CustomConnectors);
        Assert.DoesNotContain("custom-connector", Ids(r));
        Assert.Equal(["flow 'Unbacked' step 'Predict' has no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it, so that connector is not reported"], r.NotRead);
    }

    [Fact]
    public void A_connector_step_with_no_api_id_counts_through_its_backing_reference_and_other_steps_are_not_unresolved()
    {
        static object Legacy(string type, string? connectionName) => new { type, inputs = new { host = new { connectionName } } };
        var r = One(B.Empty() with
        {
            Workflows =
            [
                Flow(
                    "Legacy",
                    new()
                    {
                        ["Send"] = Legacy("ApiConnection", "shared_office365"),
                        ["Hook"] = Legacy("OpenApiConnectionNotification", "teams_key"),
                        ["Compose"] = new { type = "Compose", inputs = "x" },
                        ["Scope"] = new { type = "Scope", actions = new { } },
                    },
                    new() { ["Every"] = new { type = "Recurrence", recurrence = new { frequency = "Day", interval = 1 } } },
                    refs: [("shared_office365", null, "shared_office365"), ("teams_key", null, "shared_teams")]),
                Flow("Lost", new() { ["Send"] = Legacy("OpenApiConnection", null), ["Post"] = Legacy("ApiConnectionWebhook", "missing") }),
            ],
        });

        Assert.Equal(["shared_office365", "shared_teams"], r.Connectors.Select(c => c.Id));
        Assert.Equal(
            [
                "flow 'Lost' step 'Post' has no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it, so that connector is not reported",
                "flow 'Lost' step 'Send' has no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it, so that connector is not reported",
            ],
            r.NotRead.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_classic_api_connection_step_resolves_through_host_connection_name()
    {
        static object Classic(string type, string name) => new { type, inputs = new { host = new { connection = new { name } } } };
        var r = One(B.Empty() with
        {
            Workflows =
            [
                Flow(
                    "Classic",
                    new()
                    {
                        ["Send"] = Classic("ApiConnection", "@parameters('$connections')['shared_office365']['connectionId']"),
                        ["Post"] = Classic("ApiConnection", "@{parameters('$Connections')['teams_key']}"),
                        ["Plain"] = Classic("ApiConnection", "sql_key"),
                    },
                    new() { ["When"] = Classic("ApiConnectionWebhook", "@parameters('$connections')['shared_sharepointonline']['connectionId']") },
                    refs: [("shared_office365", null, "shared_office365"), ("teams_key", null, "shared_teams"), ("sql_key", null, "shared_sql"), ("shared_sharepointonline", null, "shared_sharepointonline")]),
                Flow("Expression", new() { ["Send"] = Classic("ApiConnection", "@variables('c')") }),
            ],
        });

        Assert.Equal(["shared_office365", "shared_sharepointonline", "shared_sql", "shared_teams"], r.Connectors.Select(c => c.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["flow 'Expression' step 'Send' has no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it, so that connector is not reported"], r.NotRead);
    }

    [Theory]
    [InlineData("Compose", null, null, null, false)]
    [InlineData("Recurrence", null, "k", null, false)]
    [InlineData(null, null, "k", null, false)]
    [InlineData("OpenApiConnection", "/providers/Microsoft.PowerApps/apis/shared_Teams", null, "shared_teams", false)]
    [InlineData("CustomApiStep", "/providers/Microsoft.PowerApps/apis/shared_teams", null, "shared_teams", false)]
    [InlineData("Compose", "/providers/Microsoft.PowerApps/apis/shared_teams", null, null, false)]
    [InlineData("InitializeVariable", "/providers/Microsoft.PowerApps/apis/shared_teams", null, null, false)]
    [InlineData("openapiconnection", null, "K", "shared_sql", false)]
    [InlineData("ApiConnection", null, "shared_sql", "shared_sql", false)]
    [InlineData("ApiConnection", null, "nope", null, true)]
    [InlineData("OpenApiConnectionWebhook", null, null, null, true)]
    [InlineData("OpenApiConnection", "providers/Microsoft.ProcessSimple/operationGroups/aibuilder", "k", "shared_sql", false)]
    [InlineData("CustomApiStep", "providers/Microsoft.ProcessSimple/operationGroups/aibuilder", "nope", null, true)]
    [InlineData("Compose", "providers/Microsoft.ProcessSimple/operationGroups/aibuilder", "nope", null, false)]
    [InlineData("OpenApiConnection", "/providers/Microsoft.PowerApps/apis/", "k", "shared_sql", false)]
    [InlineData("OpenApiConnection", "/providers/Microsoft.PowerApps/apis/", null, null, true)]
    [InlineData("CustomApiStep", "/providers/Microsoft.PowerApps/apis/", "nope", null, true)]
    [InlineData("Compose", "/providers/Microsoft.PowerApps/apis/", "nope", null, false)]
    public void HostConnector_reads_apis_paths_and_backs_connector_steps_by_their_reference(string? type, string? apiId, string? connectionName, string? expected, bool unresolved)
    {
        var flow = FlowDefinition.Parse("""{"properties":{"connectionReferences":{"k":{"api":{"name":"shared_sql"}}},"definition":{}}}""");

        Assert.Equal(expected, InventoryReport.HostConnector(type, apiId, connectionName, flow, out var u));
        Assert.Equal(unresolved, u);
    }

    [Fact]
    public void An_undeclared_encoded_custom_connector_fires_custom_connector_and_is_not_unclassified()
    {
        var r = One(B.Empty() with
        {
            Workflows = [Flow("Custom", refs: [("a", "demo_a", "shared_new-api-5f0123"), ("b", "demo_b", "shared_cat_5fother"), ("c", "demo_c", "shared_office365")])],
        });

        var driver = Assert.Single(r.LicenceDrivers);
        Assert.Equal("custom-connector", driver.Id);
        Assert.Equal(["shared_cat_5fother (inferred from connector id)", "shared_new-api-5f0123 (inferred from connector id)"], driver.Where);
        Assert.Equal(["shared_office365"], r.NotClassified.Select(n => n.Id));
        Assert.Empty(r.CustomConnectors);
    }

    [Fact]
    public void A_declared_custom_connector_named_with_or_without_its_publisher_prefix_is_listed_once()
    {
        var r = One(B.Empty() with
        {
            RootComponents = [new RootComponent("372", "ba_api-2dfootball", null)],
            Workflows = [Flow("Scores", refs: [("a", "demo_a", "shared_api-2dfootball-5f0123456789abcdef"), ("b", "demo_b", "shared_other-5f42")])],
        });

        Assert.Equal(["ba_api-2dfootball", "shared_other-5f42 (inferred from connector id)"], Assert.Single(r.LicenceDrivers).Where);
        Assert.Equal(["ba_api-2dfootball", "shared_other-5f42"], r.Connectors.Select(c => c.Id));
        Assert.Equal([new InventoryCustomConnector("ba_api-2dfootball", true)], r.CustomConnectors);
    }

    [Theory]
    [InlineData("new_myapi", "new_myapi", true)]
    [InlineData("shared_new-myapi-5f0123", "new_myapi", true)]
    [InlineData("shared_myapi-5f0123", "New_MyApi", true)]
    [InlineData("shared_my-api-5f0123", "new_my_api", true)]
    [InlineData("shared_myapi-5f0123", "myapi", true)]
    [InlineData("shared_myapi-5f0123", "_myapi", false)]
    [InlineData("shared_myapix-5f0123", "new_myapi", false)]
    [InlineData("shared_office365", "new_office365", false)]
    public void MatchesDeclaredCustom_takes_the_name_with_or_without_its_publisher_prefix(string id, string name, bool expected) =>
        Assert.Equal(expected, InventoryReport.MatchesDeclaredCustom(id, name));

    [Theory]
    [InlineData(1, "desktop flow action in agent flow 'Agent' action 'Run'")]
    [InlineData(7, "desktop flow action in flow 'Agent' (modern flow type 7) action 'Run'")]
    public void A_desktop_flow_call_outside_a_cloud_flow_is_not_classified_and_not_read_without_the_driver(int type, string start)
    {
        var r = One(B.Empty() with
        {
            Workflows = [Flow("Agent", new() { ["Run"] = Op("RunUIFlow_V2", Apis + "shared_uiflow") }, refs: [("shared_uiflow", "demo_ui", "shared_uiflow")]) with { ModernFlowType = type }],
        });

        Assert.DoesNotContain("desktop-flow-call", Ids(r));
        Assert.Equal(["shared_uiflow"], r.Connectors.Select(c => c.Id));
        Assert.Equal([new InventoryNotClassified("shared_uiflow", InventoryReport.NotClassifiedNote)], r.NotClassified);
        Assert.Contains(r.NotRead, n => n.StartsWith(start + ": ", StringComparison.Ordinal) && n.EndsWith("so desktop-flow-call is not reported and shared_uiflow is listed as not classified", StringComparison.Ordinal));
    }

    [Fact]
    public void Connector_ids_that_redact_alike_get_a_numbered_suffix_and_keep_their_references()
    {
        var s = B.Empty() with
        {
            Workflows = [Flow("Twins", refs: [("a", "demo_one", $"shared_new-api-{G1}"), ("b", "demo_two", $"shared_new-api-{G2}")])],
        };

        var r = One(s);

        Assert.Equal(["shared_new-api-[id]", "shared_new-api-[id] (2)"], r.Connectors.Select(c => c.Id));
        Assert.Equal(["demo_one"], r.Connectors[0].References);
        Assert.Equal(["demo_two"], r.Connectors[1].References);
        Assert.Equal(["shared_new-api-[id]", "shared_new-api-[id] (2)"], r.NotClassified.Select(n => n.Id));
        Assert.Equal([$"shared_new-api-{G1}", $"shared_new-api-{G2}"], One(s, showValues: true).Connectors.Select(c => c.Id));
    }

    [Fact]
    public void Markdown_longer_than_the_limit_stops_at_a_whole_line_with_totals_and_the_footer()
    {
        var flows = Enumerable.Range(0, 400).Select(n => Flow($"Flow number {n:D4}", new() { ["Get"] = Http("https://api.contoso.com/v1/x") })).ToList();
        var i = Build(B.Empty() with { Workflows = flows });

        var full = new StringWriter();
        InventoryReport.WriteMarkdown(full, i);
        Assert.DoesNotContain("truncated", full.ToString(), StringComparison.Ordinal);

        var w = new StringWriter();
        InventoryReport.WriteMarkdown(w, i, maxChars: 5_000);
        var md = w.ToString();

        Assert.True(md.Length <= 5_000, $"length {md.Length}");
        Assert.Contains("_Report truncated at 5000 characters. In total: 1 solutions, 1 licence drivers, 0 not classified, 0 connectors, 0 custom connectors, 400 HTTP actions, 0 request triggers, 0 child flows, 0 not read. Run with --format json for the full report._\n", md, StringComparison.Ordinal);
        Assert.EndsWith("\n" + InventoryReport.Footer + "\n", md, StringComparison.Ordinal);
        Assert.StartsWith(full.ToString()[..md.IndexOf("\n_Report truncated", StringComparison.Ordinal)], md, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveHostConnector_prefers_exact_connection_key_over_api_segment_match_and_handles_request_apiconnection()
    {
        // Reversed connectionReferences order: "other" references shared_uiflow first, "shared_uiflow" references shared_office365 second.
        var flowReversed = Flow(
            "Reversed",
            refs: [("other", "cr_other", "shared_uiflow"), ("shared_uiflow", "cr_o365", "shared_office365")],
            actions: new()
            {
                ["Call"] = new
                {
                    type = "OpenApiConnection",
                    inputs = new { host = new { operationId = "RunUIFlow_V2", connectionName = "shared_uiflow" } },
                },
            });

        var reversedReport = One(B.Empty() with { Workflows = [flowReversed] });
        Assert.DoesNotContain(reversedReport.LicenceDrivers, d => d.Id == "desktop-flow-call");

        // Exact key with null/empty ApiName stays unresolved rather than stealing another entry's matching ApiName.
        var flowNullApi = new Workflow(
            G1,
            "NullKeyApi",
            5,
            1,
            "Workflows/NullKeyApi.json",
            JsonSerializer.Serialize(new
            {
                properties = new
                {
                    connectionReferences = new Dictionary<string, object>
                    {
                        ["other"] = new { api = new { name = "shared_uiflow" } },
                        ["shared_uiflow"] = new { connection = new { connectionReferenceLogicalName = "cr_bad" } },
                    },
                    definition = new
                    {
                        triggers = new { },
                        actions = new
                        {
                            Call = new { type = "OpenApiConnection", inputs = new { host = new { operationId = "RunUIFlow_V2", connectionName = "shared_uiflow" } } },
                        },
                    },
                },
            }));

        var nullKeyReport = One(B.Empty() with { Workflows = [flowNullApi] });
        Assert.DoesNotContain(nullKeyReport.LicenceDrivers, d => d.Id == "desktop-flow-call");
        Assert.Contains(nullKeyReport.NotRead, n => n.Contains("has no readable connector id", StringComparison.Ordinal));

        // Ref-only Request trigger with kind ApiConnection resolves through connectionName without apiId.
        var reqTrigger = Flow(
            "ReqTrigger",
            refs: [("myref", "cr_teams", "shared_teams")],
            triggers: new()
            {
                ["When"] = new { type = "Request", kind = "ApiConnection", inputs = new { host = new { connectionName = "myref" } } },
            });
        var reqReport = One(B.Empty() with { Workflows = [reqTrigger] });
        Assert.Contains(reqReport.Connectors, c => c.Id == "shared_teams");
        Assert.Empty(reqReport.NotRead);

        // Ordinal exact key match beats case-insensitive collision regardless of property order; ambiguous case-only match reports uncertainty.
        foreach (var reversed in new[] { false, true })
        {
            var refs = reversed
                ? new Dictionary<string, object> { ["key"] = new { api = new { name = "shared_uiflow" } }, ["KEY"] = new { api = new { name = "shared_office365" } } }
                : new Dictionary<string, object> { ["KEY"] = new { api = new { name = "shared_office365" } }, ["key"] = new { api = new { name = "shared_uiflow" } } };

            var exactFlow = new Workflow(
                G1,
                "ExactKey",
                5,
                1,
                "Workflows/ExactKey.json",
                JsonSerializer.Serialize(new
                {
                    properties = new
                    {
                        connectionReferences = refs,
                        definition = new
                        {
                            triggers = new { },
                            actions = new { Call = new { type = "OpenApiConnection", inputs = new { host = new { operationId = "RunUIFlow_V2", connectionName = "key" } } } },
                        },
                    },
                }));
            Assert.Contains(One(B.Empty() with { Workflows = [exactFlow] }).LicenceDrivers, d => d.Id == "desktop-flow-call");

            var ambigFlow = new Workflow(
                G2,
                "AmbigKey",
                5,
                1,
                "Workflows/AmbigKey.json",
                JsonSerializer.Serialize(new
                {
                    properties = new
                    {
                        connectionReferences = refs,
                        definition = new
                        {
                            triggers = new { },
                            actions = new { Call = new { type = "OpenApiConnection", inputs = new { host = new { operationId = "RunUIFlow_V2", connectionName = "KeY" } } } },
                        },
                    },
                }));
            var ambigReport = One(B.Empty() with { Workflows = [ambigFlow] });
            Assert.DoesNotContain(ambigReport.LicenceDrivers, d => d.Id == "desktop-flow-call");
            Assert.Contains(ambigReport.NotRead, n => n.Contains("has no readable connector id", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"properties":null}""")]
    [InlineData("""{"properties":{"definition":null}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope","actions":[]}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"Empty":{}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"NullType":{"type":null}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":null}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":" "}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"L":{"type":"Foreach"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"U":{"type":"Until"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"If","expression":true}}}}}""")]
    public void Malformed_cloud_flow_envelope_throws_InvalidDataException(string clientData)
    {
        var bad = new Workflow(G1, "BadEnv", 5, 1, "Workflows/BadEnv.json", clientData);

        var ex = Assert.Throws<InvalidDataException>(() => One(B.Empty() with { Workflows = [bad] }));
        Assert.StartsWith("demo: Workflows/BadEnv.json:", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Category_5_workflow_without_client_data_adds_not_read_note_and_keeps_agent_flow_driver()
    {
        var missingBody = new Workflow(G1, "NoBodyFlow", 5, 1, "Other/Customizations.xml", null);
        var missingAgentBody = new Workflow("22222222-2222-4333-8444-955566677788", "NoBodyAgentFlow", 5, 1, "Other/Customizations.xml", null, ModernFlowType: 1);

        var report = One(B.Empty() with { Workflows = [missingBody, missingAgentBody] });

        Assert.Contains(report.NotRead, n => n.Contains("NoBodyFlow", StringComparison.Ordinal));
        Assert.Contains(report.NotRead, n => n.Contains("NoBodyAgentFlow", StringComparison.Ordinal));
        var driver = Assert.Single(report.LicenceDrivers);
        Assert.Equal("agent-flow", driver.Id);
        Assert.Equal(["flow 'NoBodyAgentFlow'"], driver.Where);
    }

    [Fact]
    public void Manifest_declared_workflow_without_metadata_adds_not_read_note_while_matched_workflows_stay_clean()
    {
        var s = B.Empty() with
        {
            RootComponents = [new RootComponent("29", null, "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", 0)],
        };

        var report = One(s);
        Assert.Contains(report.NotRead, n => n.Contains("declared in the solution manifest has no workflow metadata", StringComparison.Ordinal));

        var matchedClassic = new Workflow("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", "Classic", 0, 1, "Other/Customizations.xml", null);
        var clean = One(s with { Workflows = [matchedClassic] });
        Assert.Empty(clean.NotRead);

        var absentCategory = One(s with { Workflows = [new Workflow("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", "NoCat", null, 1, "Other/Customizations.xml", null, ModernFlowType: 1)] });
        Assert.Contains(absentCategory.NotRead, n => n.Contains("its Category is absent", StringComparison.Ordinal));
        Assert.Empty(absentCategory.LicenceDrivers);
    }

    [Theory]
    [InlineData("c2c2c2c2-2222-4333-8444-955566677788")]
    [InlineData("{C2C2C2C2-2222-4333-8444-955566677788}")]
    public void Child_flow_requires_category5_local_cloud_flow_while_classic_and_external_stay_null(string callRef)
    {
        const string canonicalId = "c2c2c2c2-2222-4333-8444-955566677788";
        var parent = Flow("Parent", new() { ["Call"] = new { type = "Workflow", inputs = new { host = new { workflowReferenceName = callRef } } } });

        var localCloud = One(B.Empty() with { Workflows = [parent, new Workflow(canonicalId, "CloudChild", 5, 1, "Workflows/child.json", null)] });
        Assert.Equal([new InventoryChildFlow("Parent", "CloudChild")], localCloud.ChildFlows);

        var localClassic = One(B.Empty() with { Workflows = [parent, new Workflow(canonicalId, "ClassicChild", 0, 1, "Workflows/classic.xaml", null)] });
        Assert.Equal([new InventoryChildFlow("Parent", null)], localClassic.ChildFlows);

        var externalDep = One(B.Empty() with { Workflows = [parent], MissingDependencies = [B.Dep("29", null, canonicalId)] });
        Assert.Equal([new InventoryChildFlow("Parent", null)], externalDep.ChildFlows);
    }

    [Fact]
    public void Data_only_builtin_payload_host_apiId_does_not_report_connector_or_aiBuilder()
    {
        var flow = Flow("PayloadTest", new()
        {
            ["DataverseStep"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps" } } },
            ["SpoofCompose"] = new { type = "Compose", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_sql", operationId = "aibuilderpredict_test" } } },
            ["SpoofVar"] = new { type = "InitializeVariable", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_teams" } } },
        });

        var report = One(B.Empty() with { Workflows = [flow] });
        Assert.Equal(["shared_commondataserviceforapps"], report.Connectors.Select(c => c.Id));
        Assert.Empty(report.LicenceDrivers);
        Assert.DoesNotContain(report.LicenceDrivers, d => d.Id == "ai-builder-action");

        var realAi = Flow("RealAi", new()
        {
            ["DataverseStep"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps", operationId = "aibuilderpredict_test" } } },
        });
        var aiReport = One(B.Empty() with { Workflows = [realAi] });
        Assert.Contains(aiReport.LicenceDrivers, d => d.Id == "ai-builder-action");

        var realSql = Flow("RealSql", new()
        {
            ["DataverseStep"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps" } } },
            ["SqlStep"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_sql" } } },
        });
        var realReport = One(B.Empty() with { Workflows = [realSql] });
        Assert.Equal(["shared_commondataserviceforapps", "shared_sql"], realReport.Connectors.Select(c => c.Id).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Malformed_child_wrapper_stays_unresolved_and_duplicate_orphan_type29_roots_collapse()
    {
        const string childId = "c2c2c2c2-2222-4333-8444-955566677788";
        var parent = Flow("Parent", new() { ["Call"] = new { type = "Workflow", inputs = new { host = new { workflowReferenceName = $"({childId}}}" } } } });
        var child = new Workflow(childId, "CloudChild", 5, 1, "Workflows/child.json", null);
        var report = One(B.Empty() with
        {
            Workflows = [parent, child],
            RootComponents =
            [
                new RootComponent("29", null, "aaaaaaaa-1111-4222-8333-444455556666"),
                new RootComponent("29", null, "{AAAAAAAA111142228333444455556666}"),
            ],
        });

        Assert.Equal([new InventoryChildFlow("Parent", null)], report.ChildFlows);
        var orphanNote = Assert.Single(report.NotRead, n => n.Contains("declared in the solution manifest has no workflow metadata", StringComparison.Ordinal));
        Assert.Contains("[id]", orphanNote, StringComparison.Ordinal);
    }
}