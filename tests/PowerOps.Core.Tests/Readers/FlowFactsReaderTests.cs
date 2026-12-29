using PowerOps.Core.Model;
using PowerOps.Core.Readers;

using static PowerOps.Core.Tests.Readers.C1Layouts;

namespace PowerOps.Core.Tests.Readers;

/// <summary>C1: a cloud flow's triggers (with the Dataverse scope) and its connection bindings (a connection reference or a direct connection), from the XML folder, the zip and the YAML layout.</summary>
public class FlowFactsReaderTests
{
    private const string Json = """
        {
          "properties": {
            "connectionReferences": {
              "shared_commondataserviceforapps": {
                "runtimeSource": "embedded",
                "connection": { "connectionReferenceLogicalName": "demo_Dataverse" },
                "api": { "name": "shared_commondataserviceforapps" }
              },
              "shared_office365": {
                "runtimeSource": "embedded",
                "connection": { "name": "shared-office365-00000000-0000-0000-0000-000000000001" },
                "api": { "name": "shared_office365" }
              },
              "shared_teams": {
                "connection": { "connectionName": "shared-teams-1" },
                "api": { "name": "shared_teams" }
              },
              "shared_legacy": {
                "connectionName": "shared-legacy-1",
                "source": "Embedded",
                "id": "/providers/Microsoft.PowerApps/apis/shared_legacy"
              },
              "shared_odd": { "connection": { "connectionReferenceLogicalName": 7 }, "api": "shared_odd" },
              "shared_text": "not an object"
            },
            "definition": {
              "triggers": {
                "When_a_row_changes": {
                  "type": "OpenApiConnectionWebhook",
                  "inputs": {
                    "host": { "connectionName": "shared_commondataserviceforapps", "operationId": "SubscribeWebhookTrigger" },
                    "parameters": { "subscriptionRequest/message": 3, "subscriptionRequest/entityname": "demo_thing", "subscriptionRequest/scope": 4 }
                  }
                },
                "Recurrence": { "type": "Recurrence", "recurrence": { "frequency": "Day", "interval": 1 } },
                "manual": { "type": "Request", "kind": "PowerAppV2", "inputs": { "schema": {} } },
                "Odd": { "type": 5, "inputs": { "parameters": { "subscriptionRequest/scope": true, "subscriptionRequest/message": "x" } } }
              }
            }
          }
        }
        """;

    private static readonly FlowTriggerInfo[] Triggers =
    [
        new("When_a_row_changes", "OpenApiConnectionWebhook", null, "SubscribeWebhookTrigger", "demo_thing", 3, 4),
        new("Recurrence", "Recurrence", null, null, null, null, null),
        new("manual", "Request", "PowerAppV2", null, null, null, null),
        new("Odd", null, null, null, null, null, null),
    ];

    private static readonly FlowConnectionBinding[] Bindings =
    [
        new("shared_commondataserviceforapps", "shared_commondataserviceforapps", "demo_Dataverse", null, "embedded"),
        new("shared_office365", "shared_office365", null, "shared-office365-00000000-0000-0000-0000-000000000001", "embedded"),
        new("shared_teams", "shared_teams", null, "shared-teams-1", null),
        new("shared_legacy", null, null, "shared-legacy-1", null),
        new("shared_odd", null, null, null, null),
        new("shared_text", null, null, null, null),
    ];

    private static string DataXml(string category = "5", string file = "/Workflows/Flow-1.json") =>
        $"""<Workflow WorkflowId="00000000-0000-0000-0000-0000000000F1" Name="Flow"><JsonFileName>{file}</JsonFileName><Category>{category}</Category><StateCode>1</StateCode></Workflow>""";

    private static TempFolder Folder(string json = Json, string category = "5") => Xml()
        .Write("Workflows/Flow-1.json.data.xml", DataXml(category))
        .Write("Workflows/Flow-1.json", json);

    private static string Describe(Solution s) => string.Join(
        "\n",
        s.Workflows.Select(w => $"{w.Id}|{string.Join(",", w.Triggers)}|{string.Join(",", w.ConnectionBindings)}"));

    [Fact]
    public void A_cloud_flow_gives_its_triggers_and_bindings_in_definition_order()
    {
        using var t = Folder();

        var flow = Assert.Single(ReadFolder(t).Workflows);

        Assert.Equal(Triggers, flow.Triggers);
        Assert.Equal(Bindings, flow.ConnectionBindings);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("2", 2)]
    [InlineData("3", 3)]
    [InlineData("4", 4)]
    [InlineData("\"2\"", 2)]
    [InlineData("\" 3 \"", 3)]
    [InlineData("\"Organization\"", null)]
    [InlineData("4.5", null)]
    [InlineData("null", null)]
    [InlineData("false", null)]
    public void The_scope_is_an_integer_or_a_string_holding_one_and_null_otherwise(string scope, int? expected)
    {
        var parameters = $$"""{"subscriptionRequest/scope":{{scope}},"subscriptionRequest/message":"1"}""";
        using var t = Folder("""{"properties":{"definition":{"triggers":{"T":{"type":"OpenApiConnectionWebhook","inputs":{"parameters":P}}}}}}""".Replace("P", parameters, StringComparison.Ordinal));

        var trigger = Assert.Single(Assert.Single(ReadFolder(t).Workflows).Triggers);

        Assert.Equal(expected, trigger.Scope);
        Assert.Equal(1, trigger.Message);
    }

    [Fact]
    public void A_trigger_without_a_scope_has_a_null_scope()
    {
        using var t = Folder("""{"properties":{"definition":{"triggers":{"T":{"type":"OpenApiConnectionWebhook","inputs":{"parameters":{"subscriptionRequest/entityname":"demo_thing"}}}}}}}""");

        var trigger = Assert.Single(Assert.Single(ReadFolder(t).Workflows).Triggers);

        Assert.Equal(new FlowTriggerInfo("T", "OpenApiConnectionWebhook", null, null, "demo_thing", null, null), trigger);
    }

    [Theory]
    [InlineData("not json {")]
    [InlineData("[1, 2]")]
    [InlineData("\"text\"")]
    [InlineData("{}")]
    [InlineData("{\"properties\": 5}")]
    [InlineData("{\"properties\": {\"connectionReferences\": [], \"definition\": {\"triggers\": []}}}")]
    public void Client_data_that_is_malformed_or_of_another_shape_gives_empty_lists_and_still_loads(string json)
    {
        using var t = Folder(json);

        var flow = Assert.Single(ReadFolder(t).Workflows);

        Assert.Equal(json, flow.ClientData);
        Assert.Empty(flow.Triggers);
        Assert.Empty(flow.ConnectionBindings);
    }

    [Fact]
    public void Valid_json_cut_short_gives_empty_lists_and_no_partial_facts()
    {
        using var t = Folder(Json[..(Json.Length / 2)]);

        var flow = Assert.Single(ReadFolder(t).Workflows);

        Assert.Empty(flow.Triggers);
        Assert.Empty(flow.ConnectionBindings);
    }

    [Fact]
    public void A_workflow_of_another_category_has_no_flow_facts()
    {
        using var t = Folder(category: "0");

        var workflow = Assert.Single(ReadFolder(t).Workflows);

        Assert.NotNull(workflow.ClientData);
        Assert.Empty(workflow.Triggers);
        Assert.Empty(workflow.ConnectionBindings);
    }

    [Fact]
    public void A_bom_at_the_start_of_the_definition_is_read_past()
    {
        using var t = Xml().Write("Workflows/Flow-1.json.data.xml", DataXml()).Write("Workflows/Flow-1.json", Json, bom: true);

        Assert.Equal(Triggers, Assert.Single(ReadFolder(t).Workflows).Triggers);
    }

    [Fact]
    public void A_zip_whose_customizations_holds_the_workflow_gives_the_same_facts()
    {
        using var folder = Folder();
        using var exported = Xml()
            .Write("Other/Customizations.xml", SolutionXml.Customizations($"<Workflows>{DataXml()}</Workflows>"))
            .Write("Workflows/Flow-1.json", Json);

        var fromZip = ReadZip(exported);

        Assert.Equal(Describe(ReadFolder(folder)), Describe(fromZip));
        Assert.Equal(Bindings, Assert.Single(fromZip.Workflows).ConnectionBindings);
    }

    [Fact]
    public void A_yaml_modern_flow_gives_the_same_facts()
    {
        using var folder = Folder();
        using var yaml = Yaml("/modernflows/f1")
            .Write("modernflows/f1/workflow.yml", """
                Workflow:
                  '@WorkflowId': '{00000000-0000-0000-0000-0000000000F1}'
                  '@Name': Flow
                  JsonFileName: /modernflows/f1/Flow-1.json
                  Category: 5
                  StateCode: 1
                """)
            .Write("modernflows/f1/Flow-1.json", Json);

        var s = ReadYaml(yaml);

        Assert.Equal(Describe(ReadFolder(folder)), Describe(s));
        Assert.Equal(Triggers, Assert.Single(s.Workflows).Triggers);
    }

    // H1: many workflows naming one definition share one parse, and its values are charged to the node budget once.
    private static string Padded(int values) => Json.TrimEnd()[..^1] + $", \"padding\": [{string.Join(',', Enumerable.Repeat(0, values))}]}}";

    private static TempFolder Sharing(int workflows, string json)
    {
        var t = Xml().Write("Workflows/Flow-1.json", json);
        for (var i = 1; i <= workflows; i++)
        {
            t.Write($"Workflows/Flow-{i}.json.data.xml", DataXml().Replace("0F1\"", $"0F{i}\"", StringComparison.Ordinal));
        }

        return t;
    }

    [Fact]
    public void Workflows_naming_the_same_definition_share_one_read_of_its_facts()
    {
        using var t = Sharing(3, Json);

        var flows = ReadFolder(t).Workflows;

        Assert.Equal(3, flows.Count);
        Assert.Equal(Triggers, flows[0].Triggers);
        Assert.All(flows, f => Assert.Same(flows[0].Triggers, f.Triggers));
        Assert.All(flows, f => Assert.Same(flows[0].ConnectionBindings, f.ConnectionBindings));
        Assert.IsNotType<List<FlowTriggerInfo>>(flows[0].Triggers); // read-only: no workflow can change what the others hold
        Assert.IsNotType<List<FlowConnectionBinding>>(flows[0].ConnectionBindings);
    }

    [Fact]
    public void A_definition_named_by_many_workflows_is_charged_to_the_node_budget_once()
    {
        const int Values = 5000;
        using var one = Sharing(1, Padded(Values));
        using var many = Sharing(20, Padded(Values));
        var forOne = new ReadBudget();
        var forMany = new ReadBudget();

        ReadFolder(one, forOne);
        ReadFolder(many, forMany);

        Assert.True(forOne.NodesUsed > Values, $"the definition's values are charged ({forOne.NodesUsed})");
        Assert.True(forMany.NodesUsed - forOne.NodesUsed < Values, $"once, not per workflow ({forOne.NodesUsed} then {forMany.NodesUsed})");
    }

    [Fact]
    public void A_definition_with_more_values_than_the_node_budget_is_refused_with_its_path()
    {
        using var t = Sharing(1, Padded(5000));

        var e = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxNodes: 2000)));

        Assert.StartsWith("Workflows/Flow-1.json: ", e.Message);
        Assert.Contains("XML nodes", e.Message);
    }

    [Theory]
    [InlineData("""{"properties":{"connectionReferences":{"\uD800":{"connection":{"connectionReferenceLogicalName":"demo_x"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"\uDC00x":{"type":"Request"}}}}}""")]
    public void A_key_that_is_not_valid_utf16_text_gives_empty_lists_and_still_loads(string json)
    {
        using var t = Folder(json);

        var flow = Assert.Single(ReadFolder(t).Workflows);

        Assert.Equal(json, flow.ClientData);
        Assert.Empty(flow.Triggers);
        Assert.Empty(flow.ConnectionBindings);
    }

    // M4: the key lies outside triggers and connectionReferences, so only the forward-only pass sees it; the valid trigger and binding are dropped with it.
    private const string LoneSurrogateInAnAction = """
        {"properties":{
          "connectionReferences":{"shared_x":{"connection":{"connectionReferenceLogicalName":"demo_x"},"api":{"name":"shared_x"}}},
          "definition":{
            "triggers":{"manual":{"type":"Request","kind":"Button"}},
            "actions":{"Compose":{"type":"Compose","inputs":{"\uD800":"x"}}}}}}
        """;

    [Fact]
    public void A_key_that_is_not_valid_utf16_text_in_an_unrelated_action_gives_empty_lists()
    {
        using var valid = Folder(LoneSurrogateInAnAction.Replace(@"\uD800", "ok", StringComparison.Ordinal));
        using var t = Folder(LoneSurrogateInAnAction);

        Assert.Equal("manual", Assert.Single(Assert.Single(ReadFolder(valid).Workflows).Triggers).Name);
        var flow = Assert.Single(ReadFolder(t).Workflows);

        Assert.Equal(LoneSurrogateInAnAction, flow.ClientData);
        Assert.Empty(flow.Triggers);
        Assert.Empty(flow.ConnectionBindings);
    }

    [Fact]
    public void A_key_that_is_not_valid_utf16_text_does_not_hide_a_spent_node_budget()
    {
        var json = Padded(5000)[..^1] + ", \"\\uD800\": 1}";
        using var t = Folder(json);

        Assert.Empty(Assert.Single(ReadFolder(t).Workflows).Triggers);
        var e = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxNodes: 2000)));

        Assert.StartsWith("Workflows/Flow-1.json: ", e.Message);
        Assert.Contains("XML nodes", e.Message);
    }

    [Fact]
    public void An_entry_naming_a_connection_reference_has_no_direct_connection_even_with_a_connection_name()
    {
        using var t = Folder("""
            {"properties":{"connectionReferences":{
              "both":{"connection":{"connectionReferenceLogicalName":"demo_Ref","connectionName":"shared-x-1","name":"shared-x-2"},"connectionName":"shared-x-3","api":{"name":"shared_x"}},
              "direct":{"connection":{"connectionName":"shared-x-1"},"api":{"name":"shared_x"}}}}}
            """);

        var bindings = Assert.Single(ReadFolder(t).Workflows).ConnectionBindings;

        Assert.Equal(
            [new FlowConnectionBinding("both", "shared_x", "demo_Ref", null, null), new FlowConnectionBinding("direct", "shared_x", null, "shared-x-1", null)],
            bindings);
    }

    [Fact]
    public void Fixture_solution_04_has_a_direct_connection_and_a_connection_reference()
    {
        var s = XmlUnpackReader.Read(Fixture("eval", "roles", "cases", "solution-04", "solution", "current"));

        var summary = Assert.Single(s.Workflows, w => w.Name.StartsWith("Email daily", StringComparison.Ordinal));
        Assert.Contains(new FlowConnectionBinding("shared_office365", "shared_office365", null, "shared-office365-00000000-0000-0000-0000-000000000001", "embedded"), summary.ConnectionBindings);
        Assert.All(s.Workflows.SelectMany(w => w.ConnectionBindings).Where(b => b.Key == "shared_commondataserviceforapps"), b => Assert.Equal(("pops_SeedDataverse", (string?)null), (b.ConnectionReferenceLogicalName!, b.DirectConnectionName)));
    }

    [Fact]
    public void Fixture_solution_01_reads_the_organization_scope_of_its_dataverse_trigger()
    {
        var s = XmlUnpackReader.Read(Fixture("eval", "roles", "cases", "solution-01", "solution", "current"));

        var trigger = s.Workflows.SelectMany(w => w.Triggers).First(t => t.Name == "When_a_work_item_changes");

        Assert.Equal(new FlowTriggerInfo("When_a_work_item_changes", "OpenApiConnectionWebhook", null, "SubscribeWebhookTrigger", "pops_workitem", 1, 4), trigger);
        Assert.Contains(s.Workflows.SelectMany(w => w.Triggers), t => t is { Name: "Recurrence", Type: "Recurrence", Scope: null });
    }

    [Fact]
    public void Fixture_seed_yaml_flow_has_the_same_facts_as_its_xml_twin()
    {
        var xml = XmlUnpackReader.Read(Fixture("fixtures", "powerops-seed", "v1"));
        var yaml = SolutionLoader.Load(Fixture("fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"));

        var flow = Assert.Single(yaml.Workflows);
        Assert.NotEmpty(flow.Triggers);
        Assert.NotEmpty(flow.ConnectionBindings);
        Assert.Equal(Describe(xml), Describe(yaml));
    }
}