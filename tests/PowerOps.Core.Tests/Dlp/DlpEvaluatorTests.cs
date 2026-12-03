using System.Text.Json;

using PowerOps.Core.Dlp;
using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Readers;
using PowerOps.Core.Tests.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Dlp;

public class DlpEvaluatorTests
{
    private const string EnvId = "00000000-0000-0000-0000-000000000001";
    private const string OtherEnvId = "00000000-0000-0000-0000-000000000002";

    private static DlpSnapshot Snapshot(
        string envId = EnvId,
        string envName = "Contoso Test",
        string enumeration = "complete",
        string acp = "none",
        params DlpPolicy[] policies) =>
        new(1, "2026-12-01T12:00:00Z", "Synthetic test", new DlpEnvironment(envId, envName), enumeration, acp, policies);

    private static DlpPolicy Policy(
        string name = "Baseline",
        string scope = "all-environments",
        string[]? environments = null,
        string? defaultGroup = "non-business",
        string[]? business = null,
        string[]? nonBusiness = null,
        string[]? blocked = null,
        params DlpUnsupported[] unsupported) =>
        new(name, scope, environments ?? [], defaultGroup, business ?? [], nonBusiness ?? [], blocked ?? [], unsupported);

    private static LoadedSolution Loaded(Solution s, string path = "sol", bool fromYaml = false) => new(path, s, fromYaml);

    private static Workflow CustomFlow(
        string id = "11111111-1111-1111-1111-111111111111",
        string name = "FlowA",
        Dictionary<string, object>? connectionReferences = null,
        object? triggers = null,
        Dictionary<string, object>? actions = null)
    {
        var json = JsonSerializer.Serialize(new
        {
            properties = new
            {
                connectionReferences = connectionReferences ?? new Dictionary<string, object>(),
                definition = new
                {
                    triggers = triggers ?? new { },
                    actions = (object?)actions ?? new { },
                },
            },
        });
        return new Workflow(id, name, 5, 1, $"Workflows/{name}-{id}.json", json);
    }

    private static DlpEvaluation Eval(DlpSnapshot snapshot, params LoadedSolution[] solutions) =>
        DlpEvaluator.Evaluate(snapshot, solutions, []);

    [Fact]
    public void Permitted_when_certified_connectors_are_in_same_group_and_app_tables_allowed()
    {
        var flow = CustomFlow(
            connectionReferences: new()
            {
                ["r1"] = new { connection = new { connectionReferenceLogicalName = "demo_dv" }, api = new { name = "shared_commondataserviceforapps" } },
                ["r2"] = new { connection = new { connectionReferenceLogicalName = "demo_app" }, api = new { name = "shared_approvals" } },
            });
        var app = B.CodeApp("MyApp", tables: ["account"], connectors: [], type: null);
        var s = B.Empty() with
        {
            Workflows = [flow],
            CanvasApps = [app],
            ConnectionReferences =
            [
                B.Ref("demo_dv", "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"),
                B.Ref("demo_app", "/providers/Microsoft.PowerApps/apis/shared_approvals"),
                B.Ref("demo_unused", "/providers/Microsoft.PowerApps/apis/shared_msnweather"),
            ],
        };
        var snap = Snapshot(policies: Policy(
            business: ["shared_commondataserviceforapps", "shared_approvals"],
            nonBusiness: ["shared_msnweather"]));

        var result = Eval(snap, Loaded(s, "solution-dir"));

        Assert.Equal("permitted", result.Result);
        Assert.Empty(result.Reasons);
        Assert.Single(result.Solutions);
        Assert.Equal(new DlpEvaluatedSolution("solution-dir", "Demo"), result.Solutions[0]);
        Assert.Equal(3, result.Resources.Count);
        Assert.All(result.Resources, r => Assert.Equal("permitted", r.Result));
        Assert.Contains(result.Resources, r => r.Kind == "connectionReference" && r.Name == "demo_unused" && r.Connectors.SequenceEqual(["shared_msnweather"]));
        Assert.Contains(result.Resources, r => r.Kind == "canvasApp" && r.Connectors.SequenceEqual(["shared_commondataserviceforapps"]));
    }

    [Fact]
    public void Prohibited_when_connector_is_blocked_or_groups_split_including_canvas_tables_and_unused_ref()
    {
        var splitFlow = CustomFlow(
            name: "SplitFlow",
            connectionReferences: new()
            {
                ["r1"] = new { api = new { name = "shared_commondataserviceforapps" } },
                ["r2"] = new { api = new { name = "shared_msnweather" } },
            });
        var appWithTableAndNonBusiness = new CanvasAppMeta(
            "MixedApp",
            null,
            new Dictionary<string, string> { ["c1"] = "/providers/Microsoft.PowerApps/apis/shared_msnweather" },
            "CanvasApps/MixedApp.meta.xml",
            ["contact"],
            [],
            []);
        var unusedBlocked = B.Ref("demo_blocked_unused", "/providers/Microsoft.PowerApps/apis/shared_twitter");
        var s = B.Empty() with
        {
            Workflows = [splitFlow],
            CanvasApps = [appWithTableAndNonBusiness],
            ConnectionReferences = [unusedBlocked],
        };
        var snap = Snapshot(policies: Policy(
            business: ["shared_commondataserviceforapps"],
            nonBusiness: ["shared_msnweather"],
            blocked: ["shared_twitter"]));

        var result = Eval(snap, Loaded(s));

        Assert.Equal("prohibited", result.Result);
        Assert.All(result.Resources, r => Assert.Equal("prohibited", r.Result));
        Assert.Contains(result.Resources, r => r.Kind == "flow" && r.Reasons.Any(m => m.Contains("combines business")));
        Assert.Contains(result.Resources, r => r.Kind == "canvasApp" && r.Reasons.Any(m => m.Contains("combines business")));
        Assert.Contains(result.Resources, r => r.Kind == "connectionReference" && r.Reasons.Any(m => m.Contains("is blocked")));
    }

    [Fact]
    public void Conflicting_policies_report_prohibited_and_name_both_while_excluded_policy_is_ignored()
    {
        var flow = CustomFlow(connectionReferences: new()
        {
            ["r1"] = new { api = new { name = "shared_commondataserviceforapps" } },
        });
        var s = B.Empty() with { Workflows = [flow] };
        var pBlock = Policy(name: "Strict Tenant", scope: "all-except", environments: [OtherEnvId], blocked: ["shared_commondataserviceforapps"]);
        var pAllow = Policy(name: "Allow Env", scope: "only", environments: [$"  {EnvId.ToUpperInvariant()}  "], business: ["shared_commondataserviceforapps"]);
        var pIgnoredOnly = Policy(name: "Ignored Only", scope: "only", environments: [OtherEnvId], blocked: ["shared_commondataserviceforapps"]);
        var pIgnoredExcept = Policy(name: "Ignored Except", scope: "all-except", environments: [EnvId], blocked: ["shared_commondataserviceforapps"]);
        var snap = Snapshot(envId: $" {EnvId} ", policies: [pBlock, pAllow, pIgnoredOnly, pIgnoredExcept]);

        var result = Eval(snap, Loaded(s));

        Assert.Equal("prohibited", result.Result);
        var res = Assert.Single(result.Resources);
        Assert.Equal(["Strict Tenant", "Allow Env"], res.Policies.Select(p => p.Name).ToArray());
        Assert.Equal(["prohibited", "permitted"], res.Policies.Select(p => p.Result).ToArray());
        Assert.Contains(res.Reasons, r => r.Contains("conflicting policies: prohibited by Strict Tenant, permitted by Allow Env"));
    }

    [Fact]
    public void Zero_applicable_policies_with_complete_enumeration_returns_permitted()
    {
        var flow = CustomFlow(connectionReferences: new() { ["r1"] = new { api = new { name = "shared_commondataserviceforapps" } } });
        var snap = Snapshot(policies: Policy(name: "Other", scope: "only", environments: [OtherEnvId], blocked: ["shared_commondataserviceforapps"]));

        var result = Eval(snap, Loaded(B.Empty() with { Workflows = [flow] }));

        Assert.Equal("permitted", result.Result);
        var res = Assert.Single(result.Resources);
        Assert.Empty(res.Policies);
    }

    [Theory]
    [InlineData("partial", "none")]
    [InlineData("unknown", "none")]
    [InlineData("complete", "present")]
    [InlineData("complete", "unknown")]
    public void Incomplete_snapshot_flags_overall_result(string enumeration, string acp)
    {
        var snap = Snapshot(enumeration: enumeration, acp: acp);

        var result = Eval(snap, Loaded(B.Empty()));

        Assert.Equal("incomplete", result.Result);
        Assert.NotEmpty(result.Reasons);
    }

    [Fact]
    public void Scope_unknown_skips_blocked_checks_and_zero_resource_clean_solution_stays_permitted()
    {
        var unknownPolicy = Policy(name: "UnknownPol", scope: "unknown", blocked: ["shared_commondataserviceforapps"]);
        var snap = Snapshot(policies: unknownPolicy);

        var cleanEmpty = Eval(snap, Loaded(B.Empty()));
        Assert.Equal("permitted", cleanEmpty.Result);

        var withFlow = Eval(snap, Loaded(B.Empty() with
        {
            Workflows = [CustomFlow(connectionReferences: new() { ["r1"] = new { api = new { name = "shared_commondataserviceforapps" } } })],
        }));
        Assert.Equal("incomplete", withFlow.Result);
        var res = Assert.Single(withFlow.Resources);
        Assert.Equal("incomplete", res.Result);
        Assert.Equal(["policy 'UnknownPol': scope unknown"], res.Reasons);
        Assert.Equal("incomplete", Assert.Single(res.Policies).Result);
    }

    [Fact]
    public void Null_default_group_and_unsupported_items_mark_incomplete_unless_prohibited_outranks()
    {
        var flow = CustomFlow(
            name: "F1",
            connectionReferences: new() { ["r1"] = new { api = new { name = "shared_sharepointonline" } } });
        var s = B.Empty() with { Workflows = [flow] };

        var snapIncomplete = Snapshot(policies: Policy(
            defaultGroup: null,
            unsupported: [new DlpUnsupported("endpoint-filtering", "shared_sharepointonline"), new DlpUnsupported("connector-action-rule", null)]));
        var incomplete = Eval(snapIncomplete, Loaded(s));
        Assert.Equal("incomplete", incomplete.Result);
        var r1 = Assert.Single(incomplete.Resources);
        Assert.Contains(r1.Reasons, m => m.Contains("defaultGroup is null"));
        Assert.Contains(r1.Reasons, m => m.Contains("unsupported restriction 'endpoint-filtering' on 'shared_sharepointonline'"));
        Assert.Contains(r1.Reasons, m => m.Contains("unsupported restriction 'connector-action-rule'"));

        var snapMixed = Snapshot(policies:
        [
            Policy(name: "Incomp", defaultGroup: null),
            Policy(name: "Block", blocked: ["shared_sharepointonline"]),
        ]);
        var prohibited = Eval(snapMixed, Loaded(s));
        Assert.Equal("prohibited", prohibited.Result);
    }

    [Theory]
    [InlineData("Http")]
    [InlineData("HttpWebhook")]
    public void Flow_with_http_action_or_http_trigger_without_actions_is_incomplete(string triggerType)
    {
        var httpTriggerFlow = CustomFlow(
            name: "TrigOnly",
            triggers: new Dictionary<string, object> { ["trig"] = new { type = triggerType } });
        var httpActionFlow = CustomFlow(
            id: "22222222-2222-2222-2222-222222222222",
            name: "ActOnly",
            actions: new Dictionary<string, object>
            {
                ["Call"] = new { type = "Http", inputs = new { uri = "https://api.example.com" } },
            });
        var snap = Snapshot(policies: Policy());

        var result = Eval(snap, Loaded(B.Empty() with { Workflows = [httpTriggerFlow, httpActionFlow] }));

        Assert.Equal("incomplete", result.Result);
        Assert.Equal(2, result.Resources.Count);
        Assert.All(result.Resources, r => Assert.Equal("incomplete", r.Result));
    }

    [Theory]
    [InlineData("Http")]
    [InlineData("Button")]
    [InlineData("PowerApp")]
    [InlineData(null)]
    public void Request_trigger_always_marks_incomplete_regardless_of_kind(string? kind)
    {
        var triggerObj = kind is null
            ? (object)new { type = "Request" }
            : new { type = "Request", kind };
        var flow = CustomFlow(triggers: new Dictionary<string, object> { ["manual"] = triggerObj });
        var result = Eval(Snapshot(policies: Policy()), Loaded(B.Empty() with { Workflows = [flow] }));

        Assert.Equal("incomplete", result.Result);
        var res = Assert.Single(result.Resources);
        Assert.Contains(res.Reasons, r => r.Contains("Request trigger"));
    }

    [Fact]
    public void A_request_trigger_of_kind_ApiConnection_is_judged_by_its_connector_when_it_resolves()
    {
        var resolved = CustomFlow(
            name: "Resolved",
            connectionReferences: new() { ["k"] = new { api = new { name = "shared_office365" } } },
            triggers: new Dictionary<string, object> { ["When"] = new { type = "Request", kind = "apiconnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/", connectionName = "k" } } } });
        var unresolved = CustomFlow(
            id: "22222222-2222-2222-2222-222222222222",
            name: "Unresolved",
            triggers: new Dictionary<string, object> { ["When"] = new { type = "Request", kind = "ApiConnection" } });

        var result = Eval(Snapshot(policies: Policy(business: ["shared_office365"])), Loaded(B.Empty() with { Workflows = [resolved, unresolved] }));

        var r = Assert.Single(result.Resources, x => x.Name == "Resolved");
        Assert.Equal("permitted", r.Result);
        Assert.Equal(["shared_office365"], r.Connectors);
        var u = Assert.Single(result.Resources, x => x.Name == "Unresolved");
        Assert.Equal("incomplete", u.Result);
        Assert.Contains("flow uses a Request trigger (kind: ApiConnection) whose classic data-policy classification is not evaluated offline", u.Reasons);
    }

    [Fact]
    public void Action_apiId_outside_connectionReferences_and_logical_name_resolution_are_evaluated()
    {
        var flow = CustomFlow(
            connectionReferences: new()
            {
                ["badRef"] = new { connection = new { connectionReferenceLogicalName = "demo_solRef" } },
            },
            actions: new Dictionary<string, object>
            {
                ["HiddenAction"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_twitter" } } },
            });
        var s = B.Empty() with
        {
            Workflows = [flow],
            ConnectionReferences = [B.Ref("demo_solRef", "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps")],
        };

        var snap = Snapshot(policies: Policy(business: ["shared_commondataserviceforapps"], blocked: ["shared_twitter"]));
        var result = Eval(snap, Loaded(s));

        Assert.Equal("prohibited", result.Result);
        var res = Assert.Single(result.Resources);
        Assert.Equal(["shared_commondataserviceforapps", "shared_twitter"], res.Connectors);
        Assert.Contains(res.Reasons, r => r.Contains("no readable connector id"));
        Assert.Contains(res.Reasons, r => r.Contains("'shared_twitter' is blocked"));
    }

    [Fact]
    public void Unreadable_connector_ids_emit_incomplete_resources_even_when_connector_set_is_empty()
    {
        var flow = CustomFlow(name: "BadFlow", connectionReferences: new() { ["r1"] = new { api = new { name = "" } } });
        var app = B.Canvas("BadApp", ("connKey", ""));
        var badRef = B.Ref("demo_emptyRef", "");
        var s = B.Empty() with
        {
            Workflows = [flow],
            CanvasApps = [app],
            ConnectionReferences = [badRef],
        };

        var result = Eval(Snapshot(policies: Policy()), Loaded(s));

        Assert.Equal("incomplete", result.Result);
        Assert.Equal(3, result.Resources.Count);
        Assert.All(result.Resources, r =>
        {
            Assert.Empty(r.Connectors);
            Assert.Equal("incomplete", r.Result);
        });
    }

    [Fact]
    public void Custom_connectors_match_pre_redaction_skip_default_group_and_prohibit_only_when_explicitly_listed()
    {
        var flowDeclared = CustomFlow(
            name: "DeclaredCustom",
            connectionReferences: new()
            {
                ["r1"] = new { api = new { name = "shared_new-myapi-5f12345678" } },
            });
        var flowUndeclared = CustomFlow(
            id: "22222222-2222-2222-2222-222222222222",
            name: "UndeclaredCustom",
            connectionReferences: new()
            {
                ["r1"] = new { api = new { name = "shared_cat_5fother" } },
                ["r2"] = new { api = new { name = "custom_nonslashed" } },
            });
        var s = B.Empty() with
        {
            RootComponents = [new RootComponent("372", "new_myapi", null)],
            Workflows = [flowDeclared, flowUndeclared],
        };

        var snapDefaultBlocked = Snapshot(policies: Policy(defaultGroup: "blocked"));
        var res1 = Eval(snapDefaultBlocked, Loaded(s));
        Assert.Equal("incomplete", res1.Result);
        Assert.DoesNotContain(res1.Reasons, r => r.Contains("no evaluated resource binding"));
        Assert.All(res1.Resources, r => Assert.Equal("incomplete", r.Result));

        var snapExplicitBlocked = Snapshot(policies: Policy(blocked: ["shared_new-myapi-5f12345678"]));
        var res2 = Eval(snapExplicitBlocked, Loaded(s));
        Assert.Equal("prohibited", res2.Result);
        Assert.Contains(res2.Resources, r => r.Name == "DeclaredCustom" && r.Result == "prohibited");
    }

    [Fact]
    public void Unbound_custom_connector_non_cloud_workflow_agents_agent_tools_and_yaml_notread_give_incomplete()
    {
        var s = B.Empty() with
        {
            RootComponents = [new RootComponent("372", "new_unreferenced", null)],
            Workflows = [new Workflow("33333333-3333-3333-3333-333333333333", "DesktopWf", 6, 1, "Workflows/DesktopWf.json", null)],
            Agents =
            [
                B.Agent("demo_bot", tools: [new AgentTool("tool1", null, true, "invoker", "botcomponents/tool1/data", ConnectionReference: "demo_missing", Kind: "McpTool")]),
            ],
        };

        var result = Eval(Snapshot(policies: Policy()), Loaded(s));

        Assert.Equal("incomplete", result.Result);
        Assert.Contains(result.Resources, r => r.Kind == "agentTool" && r.Result == "incomplete");
        Assert.Contains(result.OverallNotes, n => n.Contains("no evaluated resource binding"));
        Assert.Contains(result.OverallNotes, n => n.Contains("category 6"));
        Assert.Contains(result.OverallNotes, n => n.Contains("Copilot Studio agents"));

        var yamlResult = Eval(Snapshot(policies: Policy()), Loaded(B.Empty(), path: "yaml-sol", fromYaml: true));
        Assert.Equal("incomplete", yamlResult.Result);
        Assert.Contains(yamlResult.OverallNotes, n => n.Contains("not read in the YAML layout"));
    }

    [Fact]
    public void Manifest_declared_workflow_without_metadata_yields_incomplete_instead_of_permitted()
    {
        var missingMeta = B.Empty() with
        {
            RootComponents = [new RootComponent("29", null, "aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", 0)],
        };

        var res = Eval(Snapshot(policies: Policy()), Loaded(missingMeta));
        Assert.Equal("incomplete", res.Result);
        Assert.Contains(res.Reasons, r => r.Contains("declared in the solution manifest has no workflow metadata", StringComparison.Ordinal));

        var matchedCat0 = Eval(Snapshot(policies: Policy()), Loaded(missingMeta with
        {
            Workflows = [new Workflow("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", "Classic", 0, 1, "Other/Customizations.xml", null)],
        }));
        Assert.Equal("permitted", matchedCat0.Result);

        var absentCategory = Eval(Snapshot(policies: Policy()), Loaded(missingMeta with
        {
            Workflows = [new Workflow("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee", "NoCat", null, 1, "Other/Customizations.xml", null, ModernFlowType: 1)],
        }));
        Assert.Equal("incomplete", absentCategory.Result);
        Assert.Contains(absentCategory.Reasons, r => r.Contains("its Category is absent", StringComparison.Ordinal));
    }

    [Fact]
    public void Skipped_links_duplicate_unique_names_and_redaction_are_handled_deterministically()
    {
        var guid = "12345678-1234-1234-1234-123456789abc";
        var s1 = B.Empty() with
        {
            UniqueName = $"Same_{guid}",
            Workflows =
            [
                CustomFlow(id: "11111111-1111-1111-1111-111111111111", name: $"Flow {guid}", connectionReferences: new() { ["r"] = new { api = new { name = "shared_approvals" } } }),
                CustomFlow(id: "22222222-2222-2222-2222-222222222222", name: $"Flow {guid}", connectionReferences: new() { ["r"] = new { api = new { name = $"shared_id-{guid}" } } }),
            ],
        };
        var s2 = B.Empty() with { UniqueName = $"Same_{guid}" };
        var links = Enumerable.Range(1, 22).Select(i => $"sol/Workflows/Link-{i}-{guid}.json").ToArray();

        var snap = Snapshot(policies: Policy(business: ["shared_approvals"]));
        var result = DlpEvaluator.Evaluate(snap, [Loaded(s1, "path-a"), Loaded(s2, "path-b")], links);

        Assert.Equal("incomplete", result.Result);
        Assert.Equal(2, result.Solutions.Count);
        Assert.Equal(["path-a", "path-b"], result.Solutions.Select(x => x.Path).ToArray());
        Assert.All(result.Solutions, x => Assert.Equal("Same_[id]", x.UniqueName));
        Assert.Equal(2, result.Resources.Count);
        Assert.All(result.Resources, r => Assert.Equal("Flow [id]", r.Name));
        Assert.Contains(result.Resources[1].Connectors, c => c == "shared_id-[id]");
        Assert.Equal(21, result.OverallNotes.Count);
        Assert.All(result.OverallNotes, n => Assert.DoesNotContain(guid, n, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("and 2 more links, not followed and not read", result.OverallNotes[^1]);
    }

    [Fact]
    public void Post_redaction_connectors_are_deduplicated_and_sorted_ordinally()
    {
        var g1 = "11111111-1111-1111-1111-111111111111";
        var g2 = "22222222-2222-2222-2222-222222222222";
        var s = B.Empty() with
        {
            Workflows =
            [
                CustomFlow(
                    id: "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa",
                    name: "SortedRedacted",
                    connectionReferences: new()
                    {
                        ["c1"] = new { api = new { name = $"shared_a-{g1}" } },
                        ["c2"] = new { api = new { name = $"shared_a-{g2}" } },
                        ["c3"] = new { api = new { name = "shared_a_b" } },
                    }),
            ],
        };

        var snap = Snapshot(policies: Policy(business: [$"shared_a-{g1}", $"shared_a-{g2}"], nonBusiness: ["shared_a_b"]));
        var result = Eval(snap, Loaded(s));

        Assert.Equal("prohibited", result.Result);
        var res = Assert.Single(result.Resources);
        // Raw ordinal order puts "shared_a-..." (0x2D) before "shared_a_b" (0x5F), and after redaction '[' (0x5B) < '_' (0x5F).
        // Two distinct raw GUID connectors collapsing to "shared_a-[id]" must deduplicate and remain strictly sorted.
        Assert.Equal(["shared_a-[id]", "shared_a_b"], res.Connectors);
    }

    [Fact]
    public void Unblockable_connectors_are_non_business_under_a_blocked_default_group()
    {
        var flow = CustomFlow(connectionReferences: new()
        {
            ["r1"] = new { api = new { name = "shared_office365" } },
            ["r2"] = new { api = new { name = "shared_approvals" } },
        });
        var other = CustomFlow(id: "22222222-2222-2222-2222-222222222222", name: "FlowB", connectionReferences: new() { ["r1"] = new { api = new { name = "shared_twitter" } } });
        var snap = Snapshot(policies: Policy(defaultGroup: "blocked"));

        var result = Eval(snap, Loaded(B.Empty() with { Workflows = [flow, other] }));

        Assert.Equal("permitted", Assert.Single(result.Resources, r => r.Name == "FlowA").Result);
        var blocked = Assert.Single(result.Resources, r => r.Name == "FlowB");
        Assert.Equal("prohibited", blocked.Result);
        Assert.Contains(blocked.Reasons, r => r.Contains("'shared_twitter' is blocked"));

        // An unblockable connector with a business connector under a blocked default mixes groups.
        var mixed = Eval(Snapshot(policies: Policy(defaultGroup: "blocked", business: ["shared_approvals"])), Loaded(B.Empty() with { Workflows = [flow] }));
        Assert.Equal("prohibited", mixed.Result);
        Assert.Contains(Assert.Single(mixed.Resources).Reasons, r => r.Contains("non-business (shared_office365)"));
    }

    [Fact]
    public void An_unlisted_custom_connector_makes_that_policy_incomplete_not_permitted()
    {
        var flow = CustomFlow(connectionReferences: new() { ["r1"] = new { api = new { name = "shared_new-api-5fabc" } } });

        var result = Eval(Snapshot(policies: Policy(defaultGroup: "business")), Loaded(B.Empty() with { Workflows = [flow] }));

        var res = Assert.Single(result.Resources);
        Assert.Equal("incomplete", res.Result);
        Assert.Equal([new DlpPolicyVerdict("Baseline", "incomplete")], res.Policies);
        Assert.Contains(res.Reasons, r => r == "policy 'Baseline': custom connector 'shared_new-api-5fabc' is in no group, and defaultGroup is not applied to custom connectors offline");
    }

    [Theory]
    [InlineData("Recurrence", "permitted")]
    [InlineData("Request", "incomplete")]
    public void An_ai_builder_operation_group_counts_through_its_connection_reference_not_as_a_custom_connector(string triggerType, string expected)
    {
        var flow = CustomFlow(
            connectionReferences: new() { ["shared_commondataserviceforapps"] = new { connection = new { connectionReferenceLogicalName = "demo_dv" }, api = new { name = "shared_commondataserviceforapps" } } },
            triggers: new Dictionary<string, object> { ["t"] = new { type = triggerType } },
            actions: new Dictionary<string, object>
            {
                ["Predict"] = new
                {
                    type = "OpenApiConnection",
                    inputs = new { host = new { apiId = "providers/Microsoft.ProcessSimple/operationGroups/aibuilder", operationId = "aibuilderpredict_customprompt", connectionName = "shared_commondataserviceforapps" } },
                },
            });
        var s = B.Empty() with { Workflows = [flow with { ModernFlowType = 1 }] };

        var result = Eval(Snapshot(policies: Policy(business: ["shared_commondataserviceforapps"])), Loaded(s));

        var res = Assert.Single(result.Resources);
        Assert.Equal(expected, res.Result);
        Assert.Equal(["shared_commondataserviceforapps"], res.Connectors);
        Assert.DoesNotContain(res.Reasons, r => r.Contains("aibuilder") || r.Contains("custom connector"));
        Assert.DoesNotContain(result.Reasons, r => r.Contains("aibuilder"));
    }

    [Fact]
    public void A_classic_api_connection_step_resolves_through_host_connection_name_and_is_judged()
    {
        var classic = CustomFlow(
            connectionReferences: new Dictionary<string, object> { ["shared_twitter"] = new { api = new { name = "shared_twitter" } } },
            actions: new Dictionary<string, object>
            {
                ["Post"] = new { type = "ApiConnection", inputs = new { host = new { connection = new { name = "@parameters('$connections')['shared_twitter']['connectionId']" } } } },
            });
        var snap = Snapshot(policies: Policy(blocked: ["shared_twitter"]));

        var flow = Assert.Single(Eval(snap, Loaded(B.Empty() with { Workflows = [classic] })).Resources, r => r.Name == "FlowA");

        Assert.Equal("prohibited", flow.Result);
        Assert.Equal(["shared_twitter"], flow.Connectors);
        Assert.DoesNotContain(flow.Reasons, r => r.Contains("no readable connector id"));
    }

    [Fact]
    public void An_operation_group_with_no_backing_connection_reference_is_unresolved_and_trigger_connectors_count()
    {
        var unbacked = CustomFlow(actions: new Dictionary<string, object>
        {
            ["Predict"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "providers/Microsoft.ProcessSimple/operationGroups/aibuilder", connectionName = "missing" } } },
        });
        var triggerOnly = CustomFlow(
            id: "22222222-2222-2222-2222-222222222222",
            name: "TriggerOnly",
            triggers: new Dictionary<string, object>
            {
                ["When"] = new { type = "OpenApiConnectionWebhook", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_twitter", connectionName = "x" } } },
            });
        var snap = Snapshot(policies: Policy(blocked: ["shared_twitter"]));

        var result = Eval(snap, Loaded(B.Empty() with { Workflows = [unbacked, triggerOnly] }));

        var a = Assert.Single(result.Resources, r => r.Name == "FlowA");
        Assert.Equal("incomplete", a.Result);
        Assert.Empty(a.Connectors);
        Assert.Contains(a.Reasons, r => r.Contains("no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it"));
        var t = Assert.Single(result.Resources, r => r.Name == "TriggerOnly");
        Assert.Equal("prohibited", t.Result);
        Assert.Equal(["shared_twitter"], t.Connectors);
    }

    [Theory]
    [InlineData(0, null, "permitted")]
    [InlineData(1, null, "permitted")]
    [InlineData(2, null, "permitted")]
    [InlineData(3, null, "permitted")]
    [InlineData(4, null, "permitted")]
    [InlineData(5, null, "incomplete")]
    [InlineData(6, null, "incomplete")]
    [InlineData(9, null, "incomplete")]
    [InlineData(6, "{}", "incomplete")]
    public void Dataverse_server_side_workflows_are_not_incomplete_but_desktop_unreadable_and_unknown_categories_are(int category, string? clientData, string expected)
    {
        var s = B.Empty() with { Workflows = [new Workflow("33333333-3333-3333-3333-333333333333", "Wf", category, 1, "Workflows/Wf.xaml", clientData)] };

        var result = Eval(Snapshot(policies: Policy()), Loaded(s));

        Assert.Equal(expected, result.Result);
        Assert.Equal(expected == "incomplete", result.OverallNotes.Any(n => n.Contains($"(category {category}) has no readable cloud-flow definition")));
    }

    [Fact]
    public void A_request_trigger_reason_names_its_sorted_distinct_kinds()
    {
        static Workflow Requests(string id, string name, params string?[] kinds) => CustomFlow(
            id: id,
            name: name,
            triggers: kinds.Select((k, i) => (k, i)).ToDictionary(x => $"t{x.i}", x => (object)(x.k is null ? new { type = "Request" } : new { type = "request", kind = x.k })));
        var s = B.Empty() with
        {
            Workflows =
            [
                Requests("11111111-1111-1111-1111-111111111111", "Kinds", "PowerApp", "Http", "Http", ""),
                Requests("22222222-2222-2222-2222-222222222222", "NoKind", [null]),
            ],
        };

        var result = Eval(Snapshot(policies: Policy()), Loaded(s));

        Assert.Contains("flow uses a Request trigger (kind: Http, PowerApp) whose classic data-policy classification is not evaluated offline", Assert.Single(result.Resources, r => r.Name == "Kinds").Reasons);
        Assert.Contains("flow uses a Request trigger whose classic data-policy classification is not evaluated offline", Assert.Single(result.Resources, r => r.Name == "NoKind").Reasons);
        Assert.All(result.Resources, r => Assert.Equal("incomplete", r.Result));
    }

    [Theory]
    [InlineData("shared_teams")]
    [InlineData("shared_sharepointonline")]
    [InlineData("shared_cloudappsecurity")]
    [InlineData("shared_powervirtualagents")]
    [InlineData("shared_yammer")]
    public void An_unblockable_connector_is_non_business_under_a_blocked_default_unless_the_policy_blocks_it_by_name(string connector)
    {
        var s = B.Empty() with { Workflows = [CustomFlow(connectionReferences: new() { ["r"] = new { api = new { name = connector } } })] };

        Assert.Equal("permitted", Eval(Snapshot(policies: Policy(defaultGroup: "blocked")), Loaded(s)).Result);
        Assert.Equal("prohibited", Eval(Snapshot(policies: Policy(defaultGroup: "blocked", nonBusiness: [connector], blocked: [connector])), Loaded(s)).Result);
    }

    [Theory]
    [InlineData("shared_microsoftdefenderforcloudapps")]
    [InlineData("shared_microsoftcopilotstudio")]
    public void A_connector_learn_does_not_list_as_unblockable_is_blocked_by_a_blocked_default(string connector)
    {
        var s = B.Empty() with { Workflows = [CustomFlow(connectionReferences: new() { ["r"] = new { api = new { name = connector } } })] };

        Assert.Equal("prohibited", Eval(Snapshot(policies: Policy(defaultGroup: "blocked")), Loaded(s)).Result);
    }

    [Fact]
    public void A_connector_step_with_no_api_id_counts_through_its_reference_and_is_incomplete_without_one()
    {
        var backed = CustomFlow(
            name: "Backed",
            connectionReferences: new() { ["shared_office365"] = new { api = new { name = "shared_office365" } } },
            actions: new Dictionary<string, object>
            {
                ["Send"] = new { type = "ApiConnection", inputs = new { host = new { connectionName = "shared_office365" } } },
                ["Wait"] = new { type = "Compose", inputs = "x" },
            },
            triggers: new Dictionary<string, object> { ["Every"] = new { type = "Recurrence", recurrence = new { frequency = "Day", interval = 1 } } });
        var lost = CustomFlow(
            id: "22222222-2222-2222-2222-222222222222",
            name: "Lost",
            actions: new Dictionary<string, object> { ["Send"] = new { type = "OpenApiConnection", inputs = new { host = new { operationId = "SendEmailV2" } } } });

        var result = Eval(Snapshot(policies: Policy(business: ["shared_office365"])), Loaded(B.Empty() with { Workflows = [backed, lost] }));

        var b = Assert.Single(result.Resources, r => r.Name == "Backed");
        Assert.Equal("permitted", b.Result);
        Assert.Equal(["shared_office365"], b.Connectors);
        var l = Assert.Single(result.Resources, r => r.Name == "Lost");
        Assert.Equal("incomplete", l.Result);
        Assert.Empty(l.Connectors);
        Assert.Contains(l.Reasons, r => r.StartsWith("flow action or trigger has no readable connector id", StringComparison.Ordinal));
    }

    [Fact]
    public void The_evaluation_carries_the_inventory_it_built()
    {
        var result = Eval(Snapshot(policies: Policy()), Loaded(B.Empty(), path: "yaml-sol", fromYaml: true));

        var inv = Assert.Single(result.Inventory.Solutions);
        Assert.Equal("yaml-sol", inv.Path);
        Assert.Equal([InventoryReport.YamlNotRead], inv.NotRead);
        Assert.False(result.Inventory.ShowValues);
    }

    [Fact]
    public void Request_trigger_with_kind_ApiConnection_resolves_through_connection_reference_only()
    {
        var backed = CustomFlow(
            id: "11111111-1111-1111-1111-111111111111",
            name: "BackedReq",
            connectionReferences: new() { ["myref"] = new { api = new { name = "shared_office365" } } },
            triggers: new Dictionary<string, object>
            {
                ["When"] = new { type = "Request", kind = "ApiConnection", inputs = new { host = new { connectionName = "myref" } } },
            });
        var unbacked = CustomFlow(
            id: "22222222-2222-2222-2222-222222222222",
            name: "UnbackedReq",
            triggers: new Dictionary<string, object>
            {
                ["When"] = new { type = "Request", kind = "ApiConnection", inputs = new { host = new { connectionName = "missingref" } } },
            });

        var result = Eval(Snapshot(policies: Policy(business: ["shared_office365"])), Loaded(B.Empty() with { Workflows = [backed, unbacked] }));

        var b = Assert.Single(result.Resources, r => r.Name == "BackedReq");
        Assert.Equal("permitted", b.Result);
        Assert.Equal(["shared_office365"], b.Connectors);
        Assert.Empty(b.Reasons);

        var u = Assert.Single(result.Resources, r => r.Name == "UnbackedReq");
        Assert.Equal("incomplete", u.Result);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"properties":{"definition":null}}""")]
    [InlineData("""{"properties":{"definition":{"actions":[]}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":[]}}}""")]
    [InlineData("""{"properties":{"connectionReferences":[]}}""")]
    public void Malformed_cloud_flow_envelope_throws_InvalidDataException_naming_workflow_file(string clientData)
    {
        var bad = new Workflow("11111111-1111-1111-1111-111111111111", "BadEnvelope", 5, 1, "Workflows/BadEnvelope.json", clientData);

        var ex = Assert.Throws<InvalidDataException>(() => Eval(Snapshot(policies: Policy()), Loaded(B.Empty() with { Workflows = [bad] })));
        Assert.StartsWith("sol: Workflows/BadEnvelope.json:", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Well_formed_connector_free_cloud_flow_stays_permitted()
    {
        var clean = CustomFlow(
            name: "CleanCompose",
            triggers: new Dictionary<string, object> { ["m"] = new { type = "Recurrence", recurrence = new { frequency = "Day", interval = 1 } } },
            actions: new Dictionary<string, object> { ["c"] = new { type = "Compose", inputs = 1 } });

        var result = Eval(Snapshot(policies: Policy()), Loaded(B.Empty() with { Workflows = [clean] }));

        Assert.Equal("permitted", result.Result);
        Assert.Empty(result.Resources);
    }

    [Theory]
    [InlineData("""{"properties":null}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope","actions":[]}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"If","expression":true,"actions":{},"else":[]}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"Sw":{"type":"Switch","expression":1,"cases":[]}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"Sw":{"type":"Switch","expression":1,"cases":{},"default":[]}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope","actions":{"Bad":null}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"Empty":{}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"NullType":{"type":null}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":null}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":" "}},"actions":{}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"L":{"type":"Foreach"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"U":{"type":"Until"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"If","expression":true}}}}}""")]
    public void Nested_malformed_cloud_flow_envelope_throws_InvalidDataException(string clientData)
    {
        var bad = new Workflow("11111111-1111-1111-1111-111111111111", "BadNested", 5, 1, "Workflows/BadNested.json", clientData);

        var ex = Assert.Throws<InvalidDataException>(() => Eval(Snapshot(policies: Policy()), Loaded(B.Empty() with { Workflows = [bad] })));
        Assert.StartsWith("sol: Workflows/BadNested.json:", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Conflicting_duplicate_connection_reference_mappings_throw_InvalidDataException()
    {
        var flow = CustomFlow(
            connectionReferences: new() { ["teams"] = new { connection = new { connectionReferenceLogicalName = "demo_ref" }, api = new { name = "shared_teams" } } },
            triggers: new Dictionary<string, object> { ["m"] = new { type = "Recurrence" } });
        var s = B.Empty() with
        {
            Workflows = [flow],
            ConnectionReferences =
            [
                B.Ref("demo_ref", "/providers/Microsoft.PowerApps/apis/shared_teams"),
                B.Ref("DEMO_REF", "/providers/Microsoft.PowerApps/apis/shared_sharepointonline"),
            ],
        };

        var ex = Assert.Throws<InvalidDataException>(() => Eval(Snapshot(policies: Policy(business: ["shared_teams"])), Loaded(s)));
        Assert.Contains("demo_ref", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Data_only_builtin_payload_host_apiId_does_not_trigger_prohibited_connector()
    {
        var snap = Snapshot(policies: Policy(business: ["shared_commondataserviceforapps"], nonBusiness: ["shared_sql"]));

        var spoofFlow = CustomFlow(actions: new()
        {
            ["Dv"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps" } } },
            ["C"] = new { type = "Compose", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_sql" } } },
        });
        var ok = Eval(snap, Loaded(B.Empty() with { Workflows = [spoofFlow] }));
        Assert.Equal("permitted", ok.Result);

        var realSplit = CustomFlow(actions: new()
        {
            ["Dv"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps" } } },
            ["Sql"] = new { type = "OpenApiConnection", inputs = new { host = new { apiId = "/providers/Microsoft.PowerApps/apis/shared_sql" } } },
        });
        var bad = Eval(snap, Loaded(B.Empty() with { Workflows = [realSplit] }));
        Assert.Equal("prohibited", bad.Result);
    }

    [Fact]
    public void Malformed_switch_cases_report_lowest_ordinal_case_regardless_of_json_order()
    {
        const string zFirst = """{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence"}},"actions":{"Sw":{"type":"Switch","expression":"@variables('x')","cases":{"Z":{"actions":{"Ok":{"type":"Compose"}}},"A":"bad","M":{"actions":{"Ok2":{"type":"Compose"}}}},"default":{"actions":{}}}}}}}""";
        const string aFirst = """{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence"}},"actions":{"Sw":{"type":"Switch","expression":"@variables('x')","cases":{"A":"bad","M":{"actions":{"Ok2":{"type":"Compose"}}},"Z":{"actions":{"Ok":{"type":"Compose"}}}},"default":{"actions":{}}}}}}}""";

        var wfZ = new Workflow("11111111-1111-1111-1111-111111111111", "SwZ", 5, 1, "Workflows/SwZ.json", zFirst);
        var wfA = new Workflow("11111111-1111-1111-1111-111111111111", "SwA", 5, 1, "Workflows/SwA.json", aFirst);
        // Both Switch bodies wrap A and Z in valid object vs non-object order; let's check both Z and A both malformed!
        const string zFirstBothBad = """{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence"}},"actions":{"Sw":{"type":"Switch","expression":"@variables('x')","cases":{"Z":"bad","A":"bad"},"default":{"actions":{}}}}}}}""";
        const string aFirstBothBad = """{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence"}},"actions":{"Sw":{"type":"Switch","expression":"@variables('x')","cases":{"A":"bad","Z":"bad"},"default":{"actions":{}}}}}}}""";

        var ex1 = Assert.Throws<InvalidDataException>(() => Eval(Snapshot(policies: Policy()), Loaded(B.Empty() with { Workflows = [wfZ with { ClientData = zFirstBothBad }] })));
        var ex2 = Assert.Throws<InvalidDataException>(() => Eval(Snapshot(policies: Policy()), Loaded(B.Empty() with { Workflows = [wfA with { ClientData = aFirstBothBad }] })));
        Assert.Contains("case 'A'", ex1.Message, StringComparison.Ordinal);
        Assert.Contains("case 'A'", ex2.Message, StringComparison.Ordinal);
    }
}