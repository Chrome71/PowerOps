using PowerOps.Core.Dlp;
using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Rules;

namespace PowerOps.Core.Tests.Dlp;

public class DlpAcpV2Tests
{
    private const string TargetEnv = "00000000-0000-0000-0000-000000000001";
    private const string GroupId = "11111111-1111-1111-1111-111111111111";

    private static LoadedSolution FlowSolution(string connector, string operationId)
    {
        var json = $$"""
            {
              "properties": {
                "connectionReferences": {
                  "shared_conn": { "api": { "name": "{{connector}}" }, "connection": { "connectionReferenceLogicalName": "demo_ref" } }
                },
                "definition": {
                  "triggers": { "manual": { "type": "Recurrence" } },
                  "actions": {
                    "RunOp": {
                      "type": "OpenApiConnection",
                      "inputs": {
                        "host": { "connectionName": "shared_conn", "operationId": "{{operationId}}", "apiId": "/providers/Microsoft.PowerApps/apis/{{connector}}" }
                      }
                    }
                  }
                }
              }
            }
            """;
        var s = B.Empty() with
        {
            ConnectionReferences = [B.Ref("demo_ref", $"/providers/Microsoft.PowerApps/apis/{connector}")],
            Workflows = [new Workflow("11111111-1111-1111-1111-111111111111", "OrderFlow", 5, 1, "Workflows/OrderFlow.json", json)],
        };
        return new LoadedSolution("demo", s, FromYaml: false);
    }

    private static LoadedSolution AgentMcpSolution(string connector)
    {
        var s = B.Empty() with
        {
            ConnectionReferences = [B.Ref("demo_mcp", $"/providers/Microsoft.PowerApps/apis/{connector}")],
            Agents = [B.Agent("demo_bot", tools: [new AgentTool("demo_bot.tool.Docs", null, true, "Invoker", "botcomponents/demo_bot.tool.Docs/data", ConnectionReference: "demo_mcp", Kind: "McpTool")])],
        };
        return new LoadedSolution("demo", s, FromYaml: false);
    }

    [Fact]
    public void V2_acp_only_allows_listed_connector_and_allowed_action_and_blocks_disallowed_action()
    {
        const string json = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "environmentGroups": [{ "id": "{{GroupId}}", "name": "Prod Group" }],
              "acpEnforcementMode": "acp-only",
              "acpEnumeration": "complete",
              "acpPolicies": [
                {
                  "name": "Group ACP",
                  "version": "1.0",
                  "assignmentScope": "environment-group",
                  "environments": [],
                  "environmentGroups": ["{{GroupId}}"],
                  "allowedConnectors": [
                    {
                      "connector": "shared_sharepointonline",
                      "allowedActionsMode": "only",
                      "allowedActions": ["GetItems"]
                    }
                  ],
                  "unsupported": []
                }
              ]
            }
            """;

        var snapshot = DlpSnapshot.Parse(json, "snap.json");
        var ok = DlpEvaluator.Evaluate(snapshot, [FlowSolution("shared_sharepointonline", "GetItems")]);
        Assert.Equal("permitted", ok.Result);

        var badAction = DlpEvaluator.Evaluate(snapshot, [FlowSolution("shared_sharepointonline", "DeleteItem")]);
        Assert.Equal("prohibited", badAction.Result);
        Assert.Contains(badAction.Reasons, r => r.Contains("DeleteItem", StringComparison.Ordinal));

        var unlisted = DlpEvaluator.Evaluate(snapshot, [FlowSolution("shared_sql", "GetRows")]);
        Assert.Equal("prohibited", unlisted.Result);
        Assert.Contains(unlisted.Reasons, r => r.Contains("not in allowedConnectors", StringComparison.Ordinal));
    }

    [Fact]
    public void V2_mixed_mode_takes_most_restrictive_across_classic_and_acp()
    {
        const string json = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [
                {
                  "name": "Classic Strict",
                  "scope": "only",
                  "environments": ["{{TargetEnv}}"],
                  "defaultGroup": "non-business",
                  "business": [],
                  "nonBusiness": [],
                  "blocked": ["shared_sql"],
                  "unsupported": []
                }
              ],
              "acpEnforcementMode": "mixed",
              "acpEnumeration": "complete",
              "acpPolicies": [
                {
                  "name": "Env ACP",
                  "assignmentScope": "environment",
                  "environments": ["{{TargetEnv}}"],
                  "environmentGroups": [],
                  "allowedConnectors": [
                    { "connector": "shared_sql", "allowedActionsMode": "all" }
                  ],
                  "unsupported": []
                }
              ]
            }
            """;

        var snapshot = DlpSnapshot.Parse(json, "snap.json");
        var eval = DlpEvaluator.Evaluate(snapshot, [FlowSolution("shared_sql", "GetRows")]);
        Assert.Equal("prohibited", eval.Result);
        Assert.Contains(eval.Resources[0].Policies, p => p.Name == "Classic Strict" && p.Result == "prohibited");
        Assert.Contains(eval.Resources[0].Policies, p => p.Name == "Env ACP" && p.Result == "permitted");
    }

    [Fact]
    public void V2_mcp_server_block_prohibits_agent_tool()
    {
        const string json = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "acpEnforcementMode": "acp-only",
              "acpEnumeration": "complete",
              "acpPolicies": [
                {
                  "name": "No MCP",
                  "assignmentScope": "environment",
                  "environments": ["{{TargetEnv}}"],
                  "environmentGroups": [],
                  "allowedConnectors": [
                    { "connector": "shared_demo_docs", "allowedActionsMode": "all", "mcpServerBlocked": true }
                  ],
                  "unsupported": []
                }
              ]
            }
            """;

        var snapshot = DlpSnapshot.Parse(json, "snap.json");
        var eval = DlpEvaluator.Evaluate(snapshot, [AgentMcpSolution("shared_demo_docs")]);
        Assert.Equal("prohibited", eval.Result);
        Assert.Contains(eval.Reasons, r => r.Contains("blocked at server level", StringComparison.Ordinal));
    }

    [Fact]
    public void V2_unresolved_environment_group_or_unknown_scope_or_unsupported_returns_incomplete()
    {
        const string missingGroups = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "acpEnforcementMode": "acp-only",
              "acpEnumeration": "complete",
              "acpPolicies": [
                {
                  "name": "Group ACP",
                  "assignmentScope": "environment-group",
                  "environments": [],
                  "environmentGroups": ["{{GroupId}}"],
                  "allowedConnectors": [{ "connector": "shared_sharepointonline", "allowedActionsMode": "all" }],
                  "unsupported": []
                }
              ]
            }
            """;

        var eval = DlpEvaluator.Evaluate(DlpSnapshot.Parse(missingGroups, "snap.json"), [FlowSolution("shared_sharepointonline", "GetItems")]);
        Assert.Equal("incomplete", eval.Result);
        Assert.Contains(eval.OverallNotes, n => n.Contains("environmentGroups not provided", StringComparison.Ordinal));
    }

    [Fact]
    public void V2_rejects_duplicate_json_keys_and_v1_rejects_v2_fields()
    {
        const string dup = $$"""
            {
              "schemaVersion": 2,
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "none",
              "policies": []
            }
            """;
        Assert.Throws<InvalidDataException>(() => DlpSnapshot.Parse(dup, "dup.json"));

        const string v1WithV2Field = $$"""
            {
              "schemaVersion": 1,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "none",
              "policies": [],
              "acpPolicies": []
            }
            """;
        Assert.Throws<InvalidDataException>(() => DlpSnapshot.Parse(v1WithV2Field, "bad-v1.json"));
    }

    [Fact]
    public void V2_mixed_mode_omitting_or_emptying_acpPolicies_fails_closed_as_incomplete()
    {
        const string omitted = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "acpEnforcementMode": "mixed",
              "acpEnumeration": "complete"
            }
            """;
        var resOmitted = DlpEvaluator.Evaluate(DlpSnapshot.Parse(omitted, "omitted.json"), [FlowSolution("shared_sharepointonline", "GetItems")]);
        Assert.Equal("incomplete", resOmitted.Result);
        Assert.Contains(resOmitted.OverallNotes, n => n.Contains("without acpPolicies", StringComparison.Ordinal));

        const string emptyPresent = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "acpEnforcementMode": "mixed",
              "acpEnumeration": "complete",
              "acpPolicies": []
            }
            """;
        var resEmpty = DlpEvaluator.Evaluate(DlpSnapshot.Parse(emptyPresent, "empty.json"), [FlowSolution("shared_sharepointonline", "GetItems")]);
        Assert.Equal("incomplete", resEmpty.Result);
        Assert.Contains(resEmpty.OverallNotes, n => n.Contains("no applicable ACP policy", StringComparison.Ordinal));
    }

    [Fact]
    public void V2_acp_does_not_prohibit_recognized_custom_connectors_and_rejects_null_mcpServerBlocked()
    {
        const string mixedWithCustom = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "acpEnforcementMode": "mixed",
              "acpEnumeration": "complete",
              "acpPolicies": [
                {
                  "name": "Certified Only ACP",
                  "assignmentScope": "environment",
                  "environments": ["{{TargetEnv}}"],
                  "environmentGroups": [],
                  "allowedConnectors": [{ "connector": "shared_sharepointonline", "allowedActionsMode": "all" }],
                  "unsupported": []
                }
              ]
            }
            """;
        var eval = DlpEvaluator.Evaluate(DlpSnapshot.Parse(mixedWithCustom, "custom.json"), [FlowSolution("shared_new-api-5fabc", "CallApi")]);
        Assert.Equal("incomplete", eval.Result);
        Assert.Contains(eval.Resources[0].Policies, p => p.Name == "Certified Only ACP" && p.Result == "incomplete");

        const string nullBool = $$"""
            {
              "schemaVersion": 2,
              "capturedAt": "2026-12-29T12:00:00Z",
              "source": "offline-test",
              "environment": { "id": "{{TargetEnv}}", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "present",
              "policies": [],
              "acpEnforcementMode": "acp-only",
              "acpEnumeration": "complete",
              "acpPolicies": [
                {
                  "name": "Null Bool ACP",
                  "assignmentScope": "environment",
                  "environments": ["{{TargetEnv}}"],
                  "environmentGroups": [],
                  "allowedConnectors": [{ "connector": "shared_sharepointonline", "mcpServerBlocked": null }],
                  "unsupported": []
                }
              ]
            }
            """;
        Assert.Throws<InvalidDataException>(() => DlpSnapshot.Parse(nullBool, "null-bool.json"));
    }
}