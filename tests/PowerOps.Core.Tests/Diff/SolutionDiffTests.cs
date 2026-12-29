using System.Xml.Linq;

using PowerOps.Core.Diff;
using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Readers;
using PowerOps.Core.Tests.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Diff;

public class SolutionDiffTests
{
    private static string Fx(params string[] parts) => Path.Combine([Golden.RepoRoot, "tests", "fixtures", .. parts]);

    private static string[] Lines(IEnumerable<Change> changes) =>
        changes.Select(c => $"{c.Kind} {c.Component} {c.Key}" + (c.Name is null ? "" : $" [{c.Name}]") + (c.Detail is null ? "" : $": {c.Detail}") + (c.Risks.Count == 0 ? "" : $" ({string.Join(",", c.Risks)})")).ToArray();

    private static string[] Diff(Solution a, Solution b) => Lines(SolutionDiff.Compare(a, b).Changes);

    private static string[] DiffPaths(string a, string b)
    {
        var ctx = new LoadContext { IncludeStructure = true };
        return Diff(SolutionLoader.Load(a, ctx), SolutionLoader.Load(b, ctx));
    }

    [Fact]
    public void Managed_and_unmanaged_sample_differ_only_in_the_managed_flag_since_the_form_labels_the_managed_export_empties_are_not_changes() =>
        Assert.Equal(
            ["Changed solution managed: unmanaged → managed (same-version)"],
            DiffPaths(Fx("zips", "ColumnLevelSecuritySampleSolution.zip"), Fx("zips", "ColumnLevelSecuritySampleSolution_managed.zip")));

    [Fact]
    public void Seed_v1_to_v2_adds_a_connection_reference_and_changes_the_flow_definition() =>
        Assert.Equal(
            [
                "Added connectionReference pops_SpareDataverse (connection-reference,same-version)",
                "Changed workflow 4c8dd007-dfcb-f111-a05c-0022480697a8 [Stamp work item status]: definition changed (same-version)",
            ],
            DiffPaths(Fx("powerops-seed", "v1"), Fx("powerops-seed", "v2")));

    [Fact]
    public void A_change_at_an_equal_version_carries_same_version_after_its_other_risks()
    {
        var a = B.Empty();
        var b = B.Empty() with { ConnectionReferences = [B.Ref("demo_c")] };

        Assert.Equal(["Added connectionReference demo_c (connection-reference,same-version)"], Diff(a, b));
        Assert.Equal(["Removed connectionReference demo_c (removed-component,connection-reference,same-version)"], Diff(b, a));
    }

    [Fact]
    public void A_changed_version_or_two_unique_names_or_no_change_give_no_same_version()
    {
        var a = B.Empty() with { Version = "1.0.0.0" };
        var added = new[] { B.Ref("demo_c") };

        Assert.Equal(
            ["Changed solution version: 1.0.0.0 → 1.0.0.1", "Added connectionReference demo_c (connection-reference)"],
            Diff(a, a with { Version = "1.0.0.1", ConnectionReferences = added }));
        Assert.Equal(
            ["Changed solution uniqueName: " + a.UniqueName + " → Other", "Added connectionReference demo_c (connection-reference)"],
            Diff(a, a with { UniqueName = "Other", ConnectionReferences = added }));
        Assert.Empty(Diff(a, a));
    }

    [Fact]
    public void The_unique_name_match_for_same_version_ignores_case()
    {
        var a = B.Empty() with { UniqueName = "App" };

        Assert.Equal(
            ["Changed solution uniqueName: App → APP (same-version)", "Added connectionReference demo_c (connection-reference,same-version)"],
            Diff(a, a with { UniqueName = "APP", ConnectionReferences = [B.Ref("demo_c")] }));
    }

    [Fact]
    public void Versions_that_are_not_four_numeric_parts_give_no_same_version()
    {
        var a = B.Empty() with { Version = "1.0.0" };

        Assert.Equal(["Added connectionReference demo_c (connection-reference)"], Diff(a, a with { ConnectionReferences = [B.Ref("demo_c")] }));
    }

    [Fact]
    public void A_version_written_in_another_spelling_is_a_change_that_carries_same_version()
    {
        var a = B.Empty() with { Version = "1.0.0.0" };

        Assert.Equal(["Changed solution version: 1.0.0.0 → 1.0.0.00 (same-version)"], Diff(a, a with { Version = "1.0.0.00" }));
    }

    [Fact]
    public void A_solution_diffed_with_itself_has_no_changes()
    {
        foreach (var path in new[] { Fx("powerops-seed", "v2"), Fx("alm-sample"), Fx("zips", "Contoso_sample_1_0_0_1_managed.zip") })
        {
            Assert.Empty(DiffPaths(path, path));
        }
    }

    [Fact]
    public void An_unpacked_folder_and_its_exported_zip_have_no_changes()
    {
        var zip = Path.Combine(Path.GetTempPath(), $"powerops-diff-{Guid.NewGuid():N}.zip");
        try
        {
            SolutionZip.Create(Fx("alm-sample"), zip);

            Assert.Empty(DiffPaths(Fx("alm-sample"), zip));
        }
        finally
        {
            File.Delete(zip);
        }
    }

    private static Solution S(Action<List<Workflow>>? flows = null)
    {
        var list = new List<Workflow>();
        flows?.Invoke(list);
        return B.Empty() with { Workflows = list };
    }

    [Fact]
    public void Solution_version_and_publisher_changes_are_reported()
    {
        var a = B.Empty();
        var b = a with { Version = "1.1.0.0", Publisher = new Publisher("other", "oth") };

        Assert.Equal(["Changed solution version: 1.0.0.0 → 1.1.0.0", "Changed solution publisher: demopub (demo) → other (oth)"], Diff(a, b));
    }

    [Fact]
    public void Root_components_and_missing_dependencies_are_compared_as_sets()
    {
        var a = B.Empty() with { RootComponents = [new("1", "demo_a", null), new("29", null, "id-1")], MissingDependencies = [B.Dep("1", "gone")] };
        var b = B.Empty() with { RootComponents = [new("29", null, "id-1"), new("1", "demo_b", null)], MissingDependencies = [] };

        Assert.Equal(
            [
                "Removed rootComponent 1:demo_a (removed-component,same-version)",
                "Added rootComponent 1:demo_b (same-version)",
                "Removed missingDependency 1:gone required by 29:x (same-version)",
            ],
            Diff(a, b));
    }

    [Fact]
    public void Removing_a_flow_carries_the_removed_component_risk()
    {
        var a = S(f => f.Add(B.Flow(name: "Old")));

        Assert.Equal(["Removed workflow 11111111-1111-1111-1111-111111111111 [Old] (removed-component,same-version)"], Diff(a, S()));
    }

    [Fact]
    public void Adding_a_flow_has_no_risk()
    {
        var b = S(f => f.Add(B.Flow(name: "New")));

        Assert.Equal(["Added workflow 11111111-1111-1111-1111-111111111111 [New] (same-version)"], Diff(S(), b));
    }

    [Fact]
    public void Turning_a_cloud_flow_on_or_off_carries_the_flow_state_risk()
    {
        var on = S(f => f.Add(B.Flow(state: 1)));
        var off = S(f => f.Add(B.Flow(state: 0)));

        Assert.Equal(["Changed workflow 11111111-1111-1111-1111-111111111111 [Flow]: state: on → off (flow-state,same-version)"], Diff(on, off));
        Assert.Equal(["Changed workflow 11111111-1111-1111-1111-111111111111 [Flow]: state: off → on (flow-state,same-version)"], Diff(off, on));
    }

    [Fact]
    public void A_state_change_of_something_that_is_not_a_cloud_flow_has_no_flow_state_risk()
    {
        var on = S(f => f.Add(B.Flow(state: 1, category: 2)));
        var off = S(f => f.Add(B.Flow(state: 0, category: 2)));

        Assert.Equal(["Changed workflow 11111111-1111-1111-1111-111111111111 [Flow]: state: on → off (same-version)"], Diff(on, off));
    }

    [Fact]
    public void Flows_are_matched_by_id_ignoring_case_and_renames_are_changes()
    {
        var a = S(f => f.Add(B.Flow(id: "AAAAAAAA-1111-1111-1111-111111111111", name: "One")));
        var b = S(f => f.Add(B.Flow(id: "aaaaaaaa-1111-1111-1111-111111111111", name: "Two")));

        Assert.Equal(["Changed workflow aaaaaaaa-1111-1111-1111-111111111111 [Two]: name: One → Two (same-version)"], Diff(a, b));
    }

    [Fact]
    public void File_paths_are_not_identity()
    {
        var flow = B.Flow();
        var a = B.Empty() with { Workflows = [flow], ConnectionReferences = [B.Ref("demo_c")], EnvironmentVariables = [B.Env("demo_v")] };
        var b = B.Empty() with
        {
            Workflows = [flow with { File = "customizations.xml" }],
            ConnectionReferences = [B.Ref("demo_c") with { File = "elsewhere.xml" }],
            EnvironmentVariables = [B.Env("demo_v") with { File = "other/path.xml", ValuesFile = "other/values.json" }],
        };

        Assert.Empty(Diff(a, b));
    }

    [Fact]
    public void Reordered_keys_and_whitespace_in_the_flow_definition_are_not_a_change()
    {
        var a = S(f => f.Add(B.Flow() with { ClientData = """{"a":1,"b":{"x":[1,2],"y":"z"}}""" }));
        var b = S(f => f.Add(B.Flow() with { ClientData = "{\n  \"b\": { \"y\": \"z\", \"x\": [1, 2] },\n  \"a\": 1\n}" }));

        Assert.Empty(Diff(a, b));
    }

    [Fact]
    public void Regenerated_operationMetadataIds_in_the_flow_definition_are_not_a_change()
    {
        const string Template = """{"properties":{"definition":{"actions":{"A":{"type":"Compose","inputs":"x","metadata":{"operationMetadataId":"{0}"}}},"triggers":{"T":{"type":"Request","metadata":{"operationMetadataId":"{1}"}}}}}}""";
        var a = S(f => f.Add(B.Flow() with { ClientData = Template.Replace("{0}", "aaaaaaaa-0000-0000-0000-000000000001").Replace("{1}", "aaaaaaaa-0000-0000-0000-000000000002") }));
        var b = S(f => f.Add(B.Flow() with { ClientData = Template.Replace("{0}", "bbbbbbbb-0000-0000-0000-000000000001").Replace("{1}", "bbbbbbbb-0000-0000-0000-000000000002") }));

        Assert.Empty(Diff(a, b));
        Assert.Single(Diff(a, S(f => f.Add(B.Flow() with { ClientData = Template.Replace("{0}", "a").Replace("{1}", "b").Replace("\"Compose\"", "\"Response\"") }))));
    }

    private static string[] FlowDiff(string template) =>
        Diff(S(f => f.Add(B.Flow() with { ClientData = template.Replace("{0}", "aaaaaaaa-0000-0000-0000-000000000001") })),
            S(f => f.Add(B.Flow() with { ClientData = template.Replace("{0}", "bbbbbbbb-0000-0000-0000-000000000002") })));

    [Theory]
    [InlineData("""{"properties":{"definition":{"actions":{"A":{"type":"Compose","inputs":{"operationMetadataId":"{0}"}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"A":{"type":"Compose","inputs":{"metadata":{"operationMetadataId":"{0}"}}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":"Request","inputs":{"operationMetadataId":"{0}"}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"A":{"type":"Compose","operationMetadataId":"{0}"}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"A":{"type":"Compose","metadata":{"other":{"operationMetadataId":"{0}"}}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"operationMetadataId":"{0}"}}}""")]
    [InlineData("""{"properties":{"operationMetadataId":"{0}"}}""")]
    [InlineData("""{"operationMetadataId":"{0}"}""")]
    [InlineData("""{"properties":{"connectionReferences":{"c":{"operationMetadataId":"{0}"}},"parameters":{"p":{"operationMetadataId":"{0}"}}}}""")]
    [InlineData("""{"definition":{"actions":{"A":{"metadata":{"operationMetadataId":"{0}"}}}}}""")]
    public void An_operationMetadataId_outside_the_metadata_of_an_action_or_trigger_is_compared(string template) =>
        Assert.Equal(["Changed workflow 11111111-1111-1111-1111-111111111111 [Flow]: definition changed (same-version)"], FlowDiff(template));

    [Theory]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"metadata":{"operationMetadataId":"{0}"}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"S":{"type":"Scope","actions":{"A":{"metadata":{"operationMetadataId":"{0}"}}}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"C":{"type":"If","else":{"actions":{"E":{"metadata":{"operationMetadataId":"{0}"}}}}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"W":{"type":"Switch","cases":{"X":{"actions":{"K":{"metadata":{"operationMetadataId":"{0}"}}}}}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"W":{"type":"Switch","default":{"actions":{"D":{"metadata":{"operationMetadataId":"{0}"}}}}}}}}}""")]
    [InlineData("""{"properties":{"definition":{"actions":{"S":{"actions":{"C":{"else":{"actions":{"W":{"cases":{"X":{"actions":{"D":{"default":{"actions":{"Z":{"metadata":{"operationMetadataId":"{0}"}}}}}}}}}}}}}}}}}}""")]
    public void An_operationMetadataId_in_the_metadata_of_an_action_or_trigger_at_any_nesting_is_not_a_change(string template) =>
        Assert.Empty(FlowDiff(template));

    [Fact]
    public void A_changed_value_or_array_order_in_the_flow_definition_is_a_change()
    {
        var a = S(f => f.Add(B.Flow() with { ClientData = """{"a":[1,2]}""" }));

        Assert.Single(Diff(a, S(f => f.Add(B.Flow() with { ClientData = """{"a":[1,3]}""" }))));
        Assert.Single(Diff(a, S(f => f.Add(B.Flow() with { ClientData = """{"a":[2,1]}""" }))));
        Assert.Single(Diff(a, S(f => f.Add(B.Flow() with { ClientData = null }))));
    }

    [Fact]
    public void Flow_definitions_that_are_not_json_are_compared_as_raw_text()
    {
        var a = S(f => f.Add(B.Flow() with { ClientData = "not json" }));

        Assert.Empty(Diff(a, S(f => f.Add(B.Flow() with { ClientData = "not json" }))));
        Assert.Equal(["Changed workflow 11111111-1111-1111-1111-111111111111 [Flow]: definition changed (same-version)"], Diff(a, S(f => f.Add(B.Flow() with { ClientData = "not  json" }))));
    }

    [Fact]
    public void A_flow_definition_with_a_lone_surrogate_key_is_compared_as_raw_text()
    {
        // The key parses, but reading the node (a lookup or the comparison) throws InvalidOperationException.
        var a = S(f => f.Add(B.Flow() with { ClientData = """{"\ud800":1}""" }));

        Assert.Empty(Diff(a, S(f => f.Add(B.Flow() with { ClientData = """{"\ud800":1}""" }))));
        Assert.Equal(["Changed workflow 11111111-1111-1111-1111-111111111111 [Flow]: definition changed (same-version)"], Diff(a, S(f => f.Add(B.Flow() with { ClientData = """{"\ud800":2}""" }))));
    }

    [Fact]
    public void Adding_or_removing_a_connection_reference_carries_its_risk()
    {
        var a = B.Empty();
        var b = B.Empty() with { ConnectionReferences = [B.Ref("demo_c")] };

        Assert.Equal(["Added connectionReference demo_c (connection-reference,same-version)"], Diff(a, b));
        Assert.Equal(["Removed connectionReference demo_c (removed-component,connection-reference,same-version)"], Diff(b, a));
    }

    [Fact]
    public void A_changed_connector_is_a_change_without_risk()
    {
        var a = B.Empty() with { ConnectionReferences = [B.Ref("demo_c", "/providers/x")] };
        var b = B.Empty() with { ConnectionReferences = [B.Ref("demo_c", "/providers/y")] };

        Assert.Equal(["Changed connectionReference demo_c: connectorId: /providers/x → /providers/y (same-version)"], Diff(a, b));
    }

    [Fact]
    public void Adding_or_removing_an_environment_variable_carries_its_risk()
    {
        var a = B.Empty();
        var b = B.Empty() with { EnvironmentVariables = [B.Env("demo_v")] };

        Assert.Equal(["Added environmentVariable demo_v (environment-variable,same-version)"], Diff(a, b));
        Assert.Equal(["Removed environmentVariable demo_v (removed-component,environment-variable,same-version)"], Diff(b, a));
    }

    [Fact]
    public void Environment_variable_type_required_default_and_current_value_are_compared()
    {
        var a = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", required: false, def: "a", cur: null)] };
        var b = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", required: true, def: "b", cur: "c") with { Type = "100000002" }] };

        Assert.Equal(
            ["Changed environmentVariable demo_v: type: 100000000 → 100000002; required: false → true; defaultValue: a → b; currentValue added (same-version)"],
            Diff(a, b));
    }

    [Theory]
    [InlineData(null, "x", "defaultValue added", "defaultValue: (none) → x")]
    [InlineData("x", null, "defaultValue removed", "defaultValue: x → (none)")]
    [InlineData("x", "y", "defaultValue changed", "defaultValue: x → y")]
    public void Redacted_default_values_read_added_removed_or_changed_and_the_other_fields_as_before(string? before, string? after, string redacted, string plain)
    {
        var a = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", def: before, cur: "c")] };
        var b = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", required: true, def: after, cur: "d") with { Type = "100000002" }] };

        Assert.Equal($"type: 100000000 → 100000002; required: false → true; {plain}; currentValue changed", SolutionDiff.Compare(a, b).Changes.Single().Detail);
        Assert.Equal($"type: 100000000 → 100000002; required: false → true; {redacted}; currentValue changed", SolutionDiff.Compare(a, b, redact: true).Changes.Single().Detail);
        Assert.Empty(SolutionDiff.Compare(a, a, redact: true).Changes);
    }

    private static string App(string name, string version, string display = "App") =>
        $"<CanvasApp><Name>{name}</Name><AppVersion>{version}</AppVersion><DisplayName>{display}</DisplayName></CanvasApp>";

    [Fact]
    public void Canvas_apps_are_matched_by_name_and_a_new_AppVersion_is_reported_as_a_republish()
    {
        var a = B.Empty() with { CanvasAppTexts = [App("demo_a", "2026-01-01T00:00:00Z"), App("demo_b", "2026-01-01T00:00:00Z"), App("demo_c", "1")] };
        var b = B.Empty() with { CanvasAppTexts = [App("demo_c", "2"), App("demo_b", "2026-02-02T00:00:00Z", "Renamed"), App("demo_d", "1")] };

        Assert.Equal(
            [
                "Removed canvasApp demo_a (removed-component,same-version)",
                "Changed canvasApp demo_b: definition changed; republished (AppVersion 2026-01-01T00:00:00Z → 2026-02-02T00:00:00Z) (same-version)",
                "Changed canvasApp demo_c: republished (AppVersion 1 → 2) (same-version)",
                "Added canvasApp demo_d (same-version)",
            ],
            Diff(a, b));
    }

    [Fact]
    public void Reindented_canvas_app_metadata_is_not_a_change()
    {
        var a = B.Empty() with { CanvasAppTexts = ["<CanvasApp><Name>demo_a</Name><AppVersion>1</AppVersion><DisplayName>App</DisplayName></CanvasApp>"] };
        var b = B.Empty() with { CanvasAppTexts = ["<CanvasApp>\n    <Name>demo_a</Name>\n  <AppVersion>1</AppVersion>\n\t<DisplayName>App</DisplayName>\n</CanvasApp>"] };

        Assert.Empty(Diff(a, b));
    }

    [Fact]
    public void Flow_definitions_with_duplicate_json_keys_fall_back_to_raw_text_instead_of_throwing()
    {
        var a = S(f => f.Add(B.Flow() with { ClientData = """{"a":1,"a":2}""" }));

        Assert.Empty(Diff(a, S(f => f.Add(B.Flow() with { ClientData = """{"a":1,"a":2}""" }))));
        Assert.Single(Diff(a, S(f => f.Add(B.Flow() with { ClientData = """{"a":1,"a":3}""" }))));
    }

    [Fact]
    public void Solution_unique_name_is_compared()
    {
        Assert.Equal(["Changed solution uniqueName: Demo → Other"], Diff(B.Empty(), B.Empty() with { UniqueName = "Other" }));
    }

    [Fact]
    public void Long_values_are_cut_without_splitting_a_surrogate_pair()
    {
        var value = new string('a', 99) + "\U0001F600tail";
        var a = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", def: "x")] };
        var b = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", def: value)] };

        var detail = SolutionDiff.Compare(a, b).Changes.Single().Detail!;

        Assert.Equal("defaultValue: x → " + new string('a', 99) + "…", detail);
        Assert.Equal(new string('a', 100) + "…", SolutionDiff.Truncate(new string('a', 100) + "\U0001F600tail", 101));
    }

    [Fact]
    public void Environment_variable_current_values_are_never_in_the_output()
    {
        var a = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", cur: "https://secret-old.example")] };
        var b = B.Empty() with { EnvironmentVariables = [B.Env("demo_v", cur: "https://secret-new.example")] };
        var none = B.Empty() with { EnvironmentVariables = [B.Env("demo_v")] };

        Assert.Equal(["Changed environmentVariable demo_v: currentValue changed (same-version)"], Diff(a, b));
        Assert.Equal(["Changed environmentVariable demo_v: currentValue removed (same-version)"], Diff(a, none));
    }

    [Fact]
    public void A_canvas_app_inside_customizations_xml_equals_the_same_app_in_a_meta_file()
    {
        // Real exports keep the app in customizations.xml, where xmlns:xsi is declared on the root; unpacking writes it to CanvasApps/*.meta.xml.
        var dir = Directory.CreateTempSubdirectory("powerops-diff-").FullName;
        var zip = dir + ".zip";
        try
        {
            var src = Fx("powerops-seed", "v1");
            foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
            {
                var target = Path.Combine(dir, Path.GetRelativePath(src, file));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(file, target);
            }

            Directory.Delete(Path.Combine(dir, "CanvasApps"), recursive: true);
            var meta = XDocument.Load(Directory.GetFiles(Path.Combine(src, "CanvasApps"), "*.meta.xml").Single()).Root!;
            var custom = XDocument.Load(Path.Combine(src, "Other", "Customizations.xml"));
            custom.Root!.Element("CanvasApps")!.Add(new XElement("CanvasApp", meta.Elements()));
            custom.Save(Path.Combine(dir, "Other", "Customizations.xml"));
            SolutionZip.Create(dir, zip);

            Assert.Empty(DiffPaths(src, zip));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            File.Delete(zip);
        }
    }

    private static Solution WithAgents(params Agent[] agents) => B.Empty() with { Agents = agents };

    [Fact]
    public void An_added_agent_tool_carries_agent_tool_and_a_removed_one_also_removed_component()
    {
        var none = WithAgents(B.Agent());
        var one = WithAgents(B.Agent(tools: [B.Tool()]));

        Assert.Equal(["Added agentTool demo_agent.topic.Orders (agent-tool,same-version)"], Diff(none, one));
        Assert.Equal(["Removed agentTool demo_agent.topic.Orders (removed-component,agent-tool,same-version)"], Diff(one, none));
    }

    [Fact]
    public void Changed_instructions_carry_agent_instructions_and_never_show_the_text()
    {
        Assert.Equal(
            ["Changed agent demo_agent: instructions changed (agent-instructions,same-version)"],
            Diff(WithAgents(B.Agent(instructions: "Old text.")), WithAgents(B.Agent(instructions: "New text."))));
        Assert.Equal(
            ["Changed agent demo_agent: instructions changed (agent-instructions,same-version)"],
            Diff(WithAgents(B.Agent(instructions: null)), WithAgents(B.Agent(instructions: "New text."))));
        Assert.Equal(
            ["Changed agent demo_agent: instructions changed (agent-instructions,same-version)"],
            Diff(WithAgents(B.Agent(instructions: "Old text.")), WithAgents(B.Agent(instructions: null))));
    }

    [Theory]
    [InlineData("Answer questions.", "answer questions.")]
    [InlineData("Answer questions.", "Answer questions.\n")]
    public void The_instructions_compare_is_exact(string before, string after) =>
        Assert.Equal(
            ["Changed agent demo_agent: instructions changed (agent-instructions,same-version)"],
            Diff(WithAgents(B.Agent(instructions: before)), WithAgents(B.Agent(instructions: after))));

    [Fact]
    public void The_same_instructions_or_none_in_both_are_no_change()
    {
        Assert.Empty(Diff(WithAgents(B.Agent()), WithAgents(B.Agent())));
        Assert.Empty(Diff(WithAgents(B.Agent(instructions: null)), WithAgents(B.Agent(instructions: null))));
    }

    [Fact]
    public void A_tool_whose_mcp_flag_or_action_changed_is_one_detail_with_no_risk()
    {
        Assert.Equal(
            ["Changed agentTool demo_agent.topic.Orders: action: A → B (same-version)"],
            Diff(WithAgents(B.Agent(tools: [B.Tool(action: "A")])), WithAgents(B.Agent(tools: [B.Tool(action: "B")]))));
        Assert.Equal(
            ["Changed agentTool demo_agent.topic.Orders: action: InvokeConnectorTaskAction → InvokeExternalAgentTaskAction; mcp: false → true (same-version)"],
            Diff(WithAgents(B.Agent(tools: [B.Tool(mcp: false)])), WithAgents(B.Agent(tools: [B.Tool(mcp: true)]))));
    }

    private const string Readable = "instructions PowerOps can read (the text of a single Custom GPT component, or of configuration.json's segments when the agent has no Custom GPT component)";

    private static IReadOnlyList<string> NotCompared(Solution a, Solution b) => SolutionDiff.Compare(a, b).NotCompared;

    private static Agent NewUi(string name = "demo_agent", params AgentComponent[] other) => B.Agent(name, instructions: null, recognizer: "CLICopilotRecognizer") with { OtherComponents = other };

    private static AgentComponent Other(string? kind, string name) => new(kind, $"botcomponents/{name}/data");

    [Fact]
    public void Instructions_not_read_in_either_version_of_a_kept_agent_are_listed()
    {
        Assert.Equal(
            [$"agent 'demo_agent': instructions not compared: neither version has {Readable}"],
            NotCompared(WithAgents(NewUi()), WithAgents(NewUi())));
        Assert.Equal(
            [$"agent 'demo_agent': instructions not compared: the old version has no {Readable}"],
            NotCompared(WithAgents(NewUi()), WithAgents(B.Agent())));
        Assert.Equal(
            [$"agent 'demo_agent': instructions not compared: the new version has no {Readable}"],
            NotCompared(WithAgents(B.Agent()), WithAgents(NewUi("DEMO_AGENT"))));
    }

    [Fact]
    public void Agents_are_listed_in_name_order_and_a_duplicate_name_uses_the_first()
    {
        var first = NewUi("demo_agent", Other("McpTool", "demo_agent.tool.Docs"));
        var duplicate = NewUi("DEMO_AGENT", Other("IQCapability", "demo_agent.iq.mail"));

        Assert.Equal(
            [
                $"agent 'a_agent': instructions not compared: neither version has {Readable}",
                $"agent 'demo_agent': instructions not compared: neither version has {Readable}",
                "agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'McpTool'",
            ],
            NotCompared(WithAgents(first, duplicate, NewUi("a_agent")), WithAgents(first, duplicate, NewUi("a_agent"))));
    }

    [Fact]
    public void A_long_agent_name_is_cut()
    {
        var name = new string('n', 150);

        Assert.StartsWith($"agent '{new string('n', 100)}…': instructions not compared", Assert.Single(NotCompared(WithAgents(NewUi(name)), WithAgents(NewUi(name)))));
    }

    [Fact]
    public void A_standard_agent_and_no_agent_list_nothing()
    {
        Assert.Empty(NotCompared(WithAgents(B.Agent(tools: [B.Tool()])), WithAgents(B.Agent(instructions: "Other.", tools: [B.Tool(mcp: true)]))));
        Assert.Empty(NotCompared(B.Empty(), B.Empty()));
    }

    private static AgentCapability Cap(string name, string access = "Write", string? schema = null) => new(schema ?? $"demo_agent.iq.{name}", name, access, $"botcomponents/{schema ?? $"demo_agent.iq.{name}"}/data");

    private static Agent WithCaps(string? instructions, params AgentCapability[] caps) => B.Agent(instructions: instructions) with { Capabilities = caps };

    [Fact]
    public void The_not_compared_instructions_line_has_the_exact_wording()
    {
        Assert.Equal(
            ["agent 'demo_agent': instructions not compared: the old version has no instructions PowerOps can read (the text of a single Custom GPT component, or of configuration.json's segments when the agent has no Custom GPT component)"],
            NotCompared(WithAgents(NewUi()), WithAgents(B.Agent())));
    }

    [Fact]
    public void A_work_iq_workload_removed_added_or_changed_is_a_part_of_the_agent_change_with_no_risk()
    {
        Assert.Equal(
            ["Changed agent demo_agent: IQCapability demo_agent.iq.mail: mail Write → (none) (same-version)"],
            Diff(WithAgents(WithCaps("Text.", Cap("mail"))), WithAgents(WithCaps("Text."))));
        Assert.Equal(
            ["Changed agent demo_agent: IQCapability demo_agent.iq.mail: (none) → mail Write (same-version)"],
            Diff(WithAgents(WithCaps("Text.")), WithAgents(WithCaps("Text.", Cap("mail")))));
        Assert.Equal(
            ["Changed agent demo_agent: IQCapability demo_agent.iq.mail: mail Write → mail Read (same-version)"],
            Diff(WithAgents(WithCaps("Text.", Cap("mail"))), WithAgents(WithCaps("Text.", Cap("mail", "Read")))));
    }

    [Fact]
    public void Parts_are_joined_with_a_semicolon_in_schema_name_order_and_changed_instructions_come_first_with_their_risk()
    {
        Assert.Equal(
            ["Changed agent demo_agent: instructions changed; IQCapability demo_agent.iq.files: files Write → (none); IQCapability demo_agent.iq.mail: mail Write → mail Read (agent-instructions,same-version)"],
            Diff(
                WithAgents(WithCaps("Old.", Cap("mail"), Cap("files"))),
                WithAgents(WithCaps("New.", Cap("mail", "Read")))));
    }

    [Fact]
    public void Equal_workloads_are_no_change_and_their_schema_names_match_ignoring_case()
    {
        Assert.Empty(Diff(WithAgents(WithCaps("Text.", Cap("mail"), Cap("files"))), WithAgents(WithCaps("Text.", Cap("files"), Cap("mail")))));
        Assert.Empty(Diff(WithAgents(WithCaps("Text.", Cap("mail"))), WithAgents(WithCaps("Text.", Cap("mail", schema: "DEMO_AGENT.IQ.MAIL")))));
    }

    [Fact]
    public void A_workload_re_added_under_a_new_schema_name_is_one_part_removed_and_one_added()
    {
        Assert.Equal(
            ["Changed agent demo_agent: IQCapability demo_agent.iq.mail_a: mail Write → (none); IQCapability demo_agent.iq.mail_b: (none) → mail Write (same-version)"],
            Diff(WithAgents(WithCaps("Text.", Cap("mail", schema: "demo_agent.iq.mail_a"))), WithAgents(WithCaps("Text.", Cap("mail", schema: "demo_agent.iq.mail_b")))));
    }

    [Fact]
    public void A_workload_side_and_a_schema_name_are_cut_to_one_hundred_characters()
    {
        var long_ = new AgentCapability(new string('n', 150), new string('c', 150), "Write", "f");

        Assert.Equal(
            [$"Changed agent demo_agent: IQCapability {new string('n', 100)}…: {new string('c', 100)}… → (none) (same-version)"],
            Diff(WithAgents(WithCaps("Text.", long_)), WithAgents(WithCaps("Text."))));
    }

    [Fact]
    public void An_unread_workload_on_one_side_shows_as_none_and_is_listed_in_the_components_line()
    {
        var unread = B.Agent(instructions: "Text.") with { OtherComponents = [Other("IQCapability", "demo_agent.iq.mail")] };

        Assert.Equal(
            ["Changed agent demo_agent: IQCapability demo_agent.iq.mail: mail Write → (none) (same-version)"],
            Diff(WithAgents(WithCaps("Text.", Cap("mail"))), WithAgents(unread)));
        Assert.Equal(
            ["agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'IQCapability'"],
            NotCompared(WithAgents(WithCaps("Text.", Cap("mail"))), WithAgents(unread)));
    }

    [Fact]
    public void A_tool_whose_connection_reference_or_operation_id_changed_is_one_detail_after_the_mode()
    {
        static AgentTool Mcp(string? mode = "Invoker", string? reference = "demo_agent.cr.a", string? operation = "search") =>
            new("demo_agent.tool.Docs", null, true, mode, "botcomponents/demo_agent.tool.Docs/data", reference, operation, "McpTool");

        Assert.Equal(
            ["Changed agentTool demo_agent.tool.Docs: operationId: search → fetch (same-version)"],
            Diff(WithAgents(B.Agent(tools: [Mcp()])), WithAgents(B.Agent(tools: [Mcp(operation: "fetch")]))));
        Assert.Equal(
            ["Changed agentTool demo_agent.tool.Docs: mode: Invoker → Maker; connectionReference: demo_agent.cr.a → demo_agent.cr.b; operationId: search → (none) (agent-tool,same-version)"],
            Diff(WithAgents(B.Agent(tools: [Mcp()])), WithAgents(B.Agent(tools: [Mcp("Maker", "demo_agent.cr.b", null)]))));
        Assert.Empty(Diff(WithAgents(B.Agent(tools: [Mcp()])), WithAgents(B.Agent(tools: [Mcp()]))));
    }

    [Theory]
    [InlineData("Invoker", "Maker")]
    [InlineData("Maker", "Invoker")]
    [InlineData(null, "Maker")]
    public void A_tool_whose_mode_changed_carries_agent_tool(string? before, string? after) =>
        Assert.Equal(
            [$"Changed agentTool demo_agent.topic.Orders: mode: {before ?? "(none)"} → {after} (agent-tool,same-version)"],
            Diff(WithAgents(B.Agent(tools: [B.Tool(mode: before)])), WithAgents(B.Agent(tools: [B.Tool(mode: after)]))));

    [Fact]
    public void A_configuration_conflict_in_a_kept_agent_is_listed_for_the_old_the_new_or_both_versions_and_never_for_an_added_agent()
    {
        var conflict = B.Agent() with { InstructionsConflict = true };
        var plain = B.Agent();
        const string Tail = "they differ from the Custom GPT component's or can't be read, and only the component's are compared";

        Assert.Equal([$"agent 'demo_agent': configuration.json instructions not compared: in the old version {Tail}"], NotCompared(WithAgents(conflict), WithAgents(plain)));
        Assert.Equal([$"agent 'demo_agent': configuration.json instructions not compared: in the new version {Tail}"], NotCompared(WithAgents(plain), WithAgents(conflict)));
        Assert.Equal([$"agent 'demo_agent': configuration.json instructions not compared: in both versions {Tail}"], NotCompared(WithAgents(conflict), WithAgents(conflict)));
        Assert.Empty(NotCompared(B.Empty(), WithAgents(conflict)));
        Assert.Empty(NotCompared(WithAgents(conflict), B.Empty()));
        Assert.Empty(NotCompared(WithAgents(plain), WithAgents(plain)));
    }

    [Fact]
    public void The_conflict_line_comes_after_the_instructions_line_and_before_the_components_line()
    {
        var a = NewUi("demo_agent", Other("Widget", "demo_agent.x")) with { InstructionsConflict = true };

        Assert.Equal(
            [
                $"agent 'demo_agent': instructions not compared: neither version has {Readable}",
                "agent 'demo_agent': configuration.json instructions not compared: in both versions they differ from the Custom GPT component's or can't be read, and only the component's are compared",
                "agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'Widget'",
            ],
            NotCompared(WithAgents(a), WithAgents(a)));
    }

    [Fact]
    public void An_added_agent_gets_no_instructions_line_but_its_other_components_are_listed()
    {
        Assert.Equal(
            ["agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'McpTool'"],
            NotCompared(B.Empty(), WithAgents(NewUi("demo_agent", Other("McpTool", "demo_agent.tool.Docs")))));
        Assert.Equal(
            ["agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'McpTool'"],
            NotCompared(WithAgents(NewUi("demo_agent", Other("McpTool", "demo_agent.tool.Docs"))), B.Empty()));
    }

    [Fact]
    public void Other_components_are_counted_once_across_versions_by_kind_and_a_removed_one_still_counts()
    {
        AgentComponent[] v1 = [Other("McpTool", "a.tool.Docs"), Other("McpTool", "a.tool.Work"), Other("IQCapability", "a.iq.mail"), Other(null, "a.odd")];
        AgentComponent[] v2 = [Other("McpTool", "A.TOOL.DOCS"), Other("IQCapability", "a.iq.mail"), Other(null, "a.odd")];

        Assert.Equal(
            [
                $"agent 'demo_agent': instructions not compared: neither version has {Readable}",
                "agent 'demo_agent': 4 components not read as tools, so a change to them is not compared: 1 'IQCapability', 2 'McpTool', 1 with no kind",
            ],
            NotCompared(WithAgents(NewUi("demo_agent", v1)), WithAgents(NewUi("demo_agent", v2))));
    }

    [Fact]
    public void Unread_tool_files_are_listed_and_a_long_kind_is_cut()
    {
        var unread = B.Agent(unread: ["botcomponents/demo_agent.topic.Odd/data"]);
        var odd = B.Agent("demo_two") with { OtherComponents = [Other(new string('k', 150), "demo_two.x")] };

        Assert.Equal(
            [
                "agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'TaskDialog' with keys PowerOps can't map",
                $"agent 'demo_two': 1 component not read as tools, so a change to it is not compared: 1 '{new string('k', 100)}…'",
            ],
            NotCompared(WithAgents(unread, odd), WithAgents(unread, odd)));
    }

    [Fact]
    public void An_added_or_removed_agent_has_no_risk_of_its_own_beyond_removed_component()
    {
        Assert.Equal(["Added agent demo_agent (same-version)"], Diff(B.Empty(), WithAgents(B.Agent())));
        Assert.Equal(["Removed agent demo_agent (removed-component,same-version)"], Diff(WithAgents(B.Agent()), B.Empty()));
    }

    [Fact]
    public void Tools_of_two_agents_are_compared_as_one_set_and_keys_ignore_case()
    {
        var a = WithAgents(B.Agent("demo_a", tools: [B.Tool("demo_a.topic.One")]), B.Agent("demo_b"));
        var b = WithAgents(B.Agent("demo_a"), B.Agent("demo_b", tools: [B.Tool("DEMO_A.TOPIC.ONE")]));

        Assert.Empty(Diff(a, b));
    }

    [Fact]
    public void A_solution_with_no_agents_has_no_agent_lines() =>
        Assert.Empty(Diff(B.Empty(), B.Empty() with { Version = "1.0.0.0" }));

    [Fact]
    public void The_agent_risk_ids_have_descriptions()
    {
        Assert.Equal("An agent tool was added or removed, or its mode (whose credentials it uses) changed.", Risk.Describe(Risk.AgentTool));
        Assert.Equal("An agent's instructions changed.", Risk.Describe(Risk.AgentInstructions));
    }

    [Fact]
    public void An_added_agent_with_two_tools_gives_the_agent_and_each_tool_and_removing_it_the_reverse()
    {
        var agent = WithAgents(B.Agent(tools: [B.Tool("demo_agent.topic.One"), B.Tool("demo_agent.topic.Two", mcp: true)]));

        Assert.Equal(
            ["Added agent demo_agent (same-version)", "Added agentTool demo_agent.topic.One (agent-tool,same-version)", "Added agentTool demo_agent.topic.Two (agent-tool,same-version)"],
            Diff(B.Empty(), agent));
        Assert.Equal(
            ["Removed agent demo_agent (removed-component,same-version)", "Removed agentTool demo_agent.topic.One (removed-component,agent-tool,same-version)", "Removed agentTool demo_agent.topic.Two (removed-component,agent-tool,same-version)"],
            Diff(agent, B.Empty()));
    }

    [Fact]
    public void With_a_schema_name_twice_in_one_solution_the_first_agent_and_the_first_tool_count()
    {
        var first = WithAgents(B.Agent(instructions: "A"), B.Agent(instructions: "B"));

        Assert.Empty(Diff(first, WithAgents(B.Agent(instructions: "A"))));
        Assert.Equal(["Changed agent demo_agent: instructions changed (agent-instructions,same-version)"], Diff(first, WithAgents(B.Agent(instructions: "B"))));

        var tools = WithAgents(B.Agent(tools: [B.Tool(mode: "Invoker"), B.Tool(mode: "Maker")]));

        Assert.Empty(Diff(tools, WithAgents(B.Agent(tools: [B.Tool(mode: "Invoker")]))));
        Assert.Equal(["Changed agentTool demo_agent.topic.Orders: mode: Maker → Invoker (agent-tool,same-version)"], Diff(WithAgents(B.Agent(tools: [B.Tool(mode: "Maker")])), tools));
    }

    [Fact]
    public void Agent_names_that_differ_only_in_case_are_the_same_agent() =>
        Assert.Empty(Diff(WithAgents(B.Agent("demo_agent")), WithAgents(B.Agent("DEMO_AGENT"))));

    [Fact]
    public void Empty_instructions_and_missing_instructions_are_a_change() =>
        Assert.Equal(
            ["Changed agent demo_agent: instructions changed (agent-instructions,same-version)"],
            Diff(WithAgents(B.Agent(instructions: "")), WithAgents(B.Agent(instructions: null))));

    [Fact]
    public void A_tool_moved_to_another_agent_under_the_same_schema_name_is_no_change() =>
        Assert.Empty(Diff(
            WithAgents(B.Agent("demo_a", tools: [B.Tool("demo_x.topic.One")]), B.Agent("demo_b")),
            WithAgents(B.Agent("demo_a"), B.Agent("demo_b", tools: [B.Tool("demo_x.topic.One")]))));

    [Fact]
    public void Compare_refuses_solutions_loaded_without_IncludeStructure()
    {
        var unloaded = SolutionLoader.Load(Fx("powerops-seed", "v1"));
        var loaded = SolutionLoader.Load(Fx("powerops-seed", "v2"), new LoadContext { IncludeStructure = true });

        Assert.Throws<InvalidOperationException>(() => SolutionDiff.Compare(unloaded, loaded));
        Assert.Throws<InvalidOperationException>(() => SolutionDiff.Compare(loaded, unloaded));
        Assert.Throws<InvalidOperationException>(() => SolutionDiff.Compare(unloaded, unloaded));
    }

    [Fact]
    public void Wholly_added_or_removed_table_and_role_suppress_children_and_compute_composite_digests()
    {
        var col1 = new SolutionColumn("stx_a", "nvarchar", "none", "colS1", "colD1");
        var col2 = new SolutionColumn("stx_a", "nvarchar", "none", "colS1", "colD2");
        var form1 = new SolutionForm("00000000-0000-0000-0000-000000000001", "stx_Item", "main", "fD1", "f");
        var view1 = new SolutionView("00000000-0000-0000-0000-000000000002", "stx_Item", "stx_Item: V", "vD1", "v");
        var t1 = new SolutionTable("stx_Item", "Entity.xml", "tS1", "rD1", [col1]);
        var t2 = new SolutionTable("stx_Item", "Entity.xml", "tS1", "rD1", [col2]);

        var r1 = new Role("r1", "Reader", ["prvRead"], "Roles/R.xml") { PrivilegeLevels = [("prvRead", "Basic")], SettingsDigest = "rS1", BodyDigest = "rB1" };
        var r2 = new Role("r1", "Reader", ["prvRead"], "Roles/R.xml") { PrivilegeLevels = [("prvRead", "Global")], SettingsDigest = "rS1", BodyDigest = "rB1" };

        var addedT1 = SolutionDiff.Compare(B.Empty(), B.Empty() with { Tables = [t1], Forms = [form1], Views = [view1] });
        var addedT2 = SolutionDiff.Compare(B.Empty(), B.Empty() with { Tables = [t2], Forms = [form1], Views = [view1] });
        var tChange1 = Assert.Single(addedT1.Changes);
        var tChange2 = Assert.Single(addedT2.Changes);
        Assert.Equal(("table", ChangeKind.Added, "canonical-structured"), (tChange1.Component, tChange1.Kind, tChange1.Mode));
        Assert.Null(tChange1.BeforeDigest);
        Assert.NotNull(tChange1.AfterDigest);
        Assert.NotEqual(tChange1.AfterDigest, tChange2.AfterDigest);

        var removedR1 = SolutionDiff.Compare(B.Empty() with { Roles = [r1] }, B.Empty());
        var removedR2 = SolutionDiff.Compare(B.Empty() with { Roles = [r2] }, B.Empty());
        var rChange1 = Assert.Single(removedR1.Changes);
        var rChange2 = Assert.Single(removedR2.Changes);
        Assert.Equal(("role", ChangeKind.Removed, "canonical-structured"), (rChange1.Component, rChange1.Kind, rChange1.Mode));
        Assert.Null(rChange1.AfterDigest);
        Assert.NotEqual(rChange1.BeforeDigest, rChange2.BeforeDigest);
        Assert.Contains(Risk.RemovedComponent, rChange1.Risks);
    }

    [Fact]
    public void RolePrivilege_removal_has_no_removed_component_risk_while_relationship_removal_does()
    {
        var rA = new Role("r1", "Reader", ["prvRead"], "Roles/R.xml") { PrivilegeLevels = [("prvRead", "Global"), ("prvWrite", "Basic")], SettingsDigest = "s", BodyDigest = "b" };
        var rB = new Role("r1", "Reader", ["prvRead"], "Roles/R.xml") { PrivilegeLevels = [("prvRead", "Global")], SettingsDigest = "s", BodyDigest = "b" };
        var rel = new SolutionRelationship("rel1", "OneToMany", "a", "b", "rs", "rd", "rel.xml");

        var privDiff = SolutionDiff.Compare(B.Empty() with { Roles = [rA] }, B.Empty() with { Roles = [rB] });
        var priv = Assert.Single(privDiff.Changes);
        Assert.Equal(("rolePrivilege", ChangeKind.Removed, "semantic"), (priv.Component, priv.Kind, priv.Mode));
        Assert.DoesNotContain(Risk.RemovedComponent, priv.Risks);
        Assert.Null(priv.BeforeDigest);

        var relDiff = SolutionDiff.Compare(B.Empty() with { Relationships = [rel] }, B.Empty());
        var relChange = Assert.Single(relDiff.Changes);
        Assert.Equal(("relationship", ChangeKind.Removed, "canonical-structured"), (relChange.Component, relChange.Kind, relChange.Mode));
        Assert.Contains(Risk.RemovedComponent, relChange.Risks);
        Assert.NotNull(relChange.BeforeDigest);
    }

    [Fact]
    public void Hybrid_components_omit_definition_changed_when_only_named_fields_change_and_ribbon_only_table_change_emits_definition_changed()
    {
        var r1 = new Role("r1", "Old Name", [], "R.xml") { SettingsDigest = "same-settings", BodyDigest = "body-old" };
        var r2 = new Role("r1", "New Name", [], "R.xml") { SettingsDigest = "same-settings", BodyDigest = "body-new" };
        var roleChange = Assert.Single(SolutionDiff.Compare(B.Empty() with { Roles = [r1] }, B.Empty() with { Roles = [r2] }).Changes);
        Assert.Equal("name: Old Name → New Name", roleChange.Detail);
        Assert.Equal(("canonical-structured", "body-old", "body-new"), (roleChange.Mode, roleChange.BeforeDigest, roleChange.AfterDigest));

        var rel1 = new SolutionRelationship("rel1", "OneToMany", "a", "b", "same-settings", "digest-old", "r.xml");
        var rel2 = new SolutionRelationship("rel1", "ManyToMany", "a", "b", "same-settings", "digest-new", "r.xml");
        var relChange = Assert.Single(SolutionDiff.Compare(B.Empty() with { Relationships = [rel1] }, B.Empty() with { Relationships = [rel2] }).Changes);
        Assert.Equal("type: OneToMany → ManyToMany", relChange.Detail);
        Assert.Equal(("canonical-structured", "digest-old", "digest-new"), (relChange.Mode, relChange.BeforeDigest, relChange.AfterDigest));

        // Watch Note 2: ribbon-only change emits changed table with definition changed and distinct digests.
        var t1 = new SolutionTable("stx_Item", "Entity.xml", "same-table-settings", "ribbon-1", []);
        var t2 = new SolutionTable("stx_Item", "Entity.xml", "same-table-settings", "ribbon-2", []);
        var tChange = Assert.Single(SolutionDiff.Compare(B.Empty() with { Tables = [t1] }, B.Empty() with { Tables = [t2] }).Changes);
        Assert.Equal((ChangeKind.Changed, "table", "definition changed", "canonical-structured"), (tChange.Kind, tChange.Component, tChange.Detail, tChange.Mode));
        Assert.NotNull(tChange.BeforeDigest);
        Assert.NotNull(tChange.AfterDigest);
        Assert.NotEqual(tChange.BeforeDigest, tChange.AfterDigest);
    }

    [Fact]
    public void AppModule_set_details_join_in_fixed_order_and_retyped_column_emits_column_only()
    {
        var m1 = new AppModule("app1", ["sm1", "sm2"], ["p1"], "a") { Roles = ["r1"], SettingsDigest = "s1", Digest = "d1" };
        var m2 = new AppModule("app1", ["sm2", "sm3"], ["p1", "p2"], "a") { Roles = ["r2"], SettingsDigest = "s2", Digest = "d2" };
        var appChange = Assert.Single(SolutionDiff.Compare(B.Empty() with { AppModules = [m1] }, B.Empty() with { AppModules = [m2] }).Changes);
        Assert.Equal("siteMaps: +sm3, -sm1; pages: +p2; roles: +r2, -r1; definition changed", appChange.Detail);

        var mLong1 = new AppModule("app2", ["sm1", "sm2"], ["p1"], "a") { Roles = ["00000000-0000-0000-0000-000000000001"], SettingsDigest = "s1", Digest = "d1" };
        var mLong2 = new AppModule("app2", ["sm2", "sm3"], ["p1", "p2"], "a") { Roles = ["00000000-0000-0000-0000-000000000002"], SettingsDigest = "s2", Digest = "d2" };
        var appLong = Assert.Single(SolutionDiff.Compare(B.Empty() with { AppModules = [mLong1] }, B.Empty() with { AppModules = [mLong2] }).Changes);
        Assert.Equal(101, appLong.Detail!.Length);
        Assert.EndsWith("…", appLong.Detail);

        // Retyped column gives one column change and no table change.
        var c1 = new SolutionColumn("stx_col", "nvarchar", "none", "colSame", "cd1");
        var c2 = new SolutionColumn("stx_col", "int", "required", "colSame", "cd2");
        var tA = new SolutionTable("stx_Item", "E.xml", "tableSame", "ribSame", [c1]);
        var tB = new SolutionTable("stx_Item", "E.xml", "tableSame", "ribSame", [c2]);
        var colDiff = SolutionDiff.Compare(B.Empty() with { Tables = [tA] }, B.Empty() with { Tables = [tB] });
        var cChange = Assert.Single(colDiff.Changes);
        Assert.Equal(("column", "stx_Item.stx_col", "type: nvarchar → int; required: none → required"), (cChange.Component, cChange.Key, cChange.Detail));
    }

    [Fact]
    public void Structural_unread_suppresses_counterparts_while_unread_ribbon_keeps_comparing_parent_table()
    {
        var form = new SolutionForm("f1", "stx_Item", "main", "d1", "f.xml");
        var withForm = B.Empty() with { Tables = [new SolutionTable("stx_Item", "E.xml", "ts", null, [])], Forms = [form] };
        var badForm = B.Empty() with
        {
            Tables = [new SolutionTable("stx_Item", "E.xml", "ts", null, [])],
            Unread = [new UnreadItem("form", "f1", "unreadable-xml")],
        };

        var formUnreadResult = SolutionDiff.Compare(badForm, withForm);
        Assert.Empty(formUnreadResult.Changes);
        Assert.Equal(new UnreadEntry("form", "f1", "old", "unreadable-xml"), Assert.Single(formUnreadResult.Unread));
        Assert.Single(formUnreadResult.NotCompared);
        Assert.False(formUnreadResult.Complete);

        // Unreadable ribbon on one side omits ribbon digest on both sides so parent table still compares equal.
        var ribbonClean = B.Empty() with { Tables = [new SolutionTable("stx_Item", "E.xml", "ts", "ribHash", [])] };
        var ribbonBad = B.Empty() with
        {
            Tables = [new SolutionTable("stx_Item", "E.xml", "ts", null, [])],
            Unread = [new UnreadItem("ribbon", "stx_Item", "unreadable-xml")],
        };
        var ribbonResult = SolutionDiff.Compare(ribbonBad, ribbonClean);
        Assert.Empty(ribbonResult.Changes);
        Assert.Equal(new UnreadEntry("ribbon", "stx_Item", "old", "unreadable-xml"), Assert.Single(ribbonResult.Unread));
    }

    [Fact]
    public void Duplicate_keys_reject_the_eight_new_kinds_and_preserve_Both_unpack_and_redaction_and_truncation()
    {
        // Duplicate table, column, relationship, role, rolePrivilege, form, view, appModule.
        var dup = B.Empty() with
        {
            Tables =
            [
                new SolutionTable("stx_A", "1", "s1", null, [new SolutionColumn("c1", "nvarchar", "none", "s", "d"), new SolutionColumn("C1", "int", "none", "s2", "d2")]),
                new SolutionTable("STX_A", "2", "s2", null, []),
                new SolutionTable("stx_Ok", "3", "s3", null, [new SolutionColumn("col", "nvarchar", "none", "cs1", "cd1"), new SolutionColumn("COL", "int", "none", "cs2", "cd2")]),
            ],
            Relationships = [new SolutionRelationship("rel", "OneToMany", "a", "b", "s", "d", "1"), new SolutionRelationship("REL", "OneToMany", "a", "b", "s", "d", "2")],
            Roles =
            [
                new Role("rdup", "One", [], "1"),
                new Role("RDUP", "Two", [], "2"),
                new Role("rok", "Ok", [], "3") { PrivilegeLevels = [("prvA", "Basic"), ("PRVA", "Global")] },
            ],
            Forms = [new SolutionForm("f1", "stx_Ok", "main", "d1", "1"), new SolutionForm("F1", "stx_Ok", "main", "d2", "2")],
            Views = [new SolutionView("v1", "stx_Ok", "n", "d1", "1"), new SolutionView("V1", "stx_Ok", "n", "d2", "2")],
            AppModules = [new AppModule("app1", [], [], "1"), new AppModule("APP1", [], [], "2")],
        };

        var dupRes = SolutionDiff.Compare(dup, B.Empty());
        Assert.DoesNotContain(dupRes.Changes, c => c.Component is "table" or "relationship" or "role" or "form" or "view" or "appModule" && c.Key is "stx_A" or "rel" or "rdup" or "f1" or "v1" or "app1");
        Assert.Contains(new UnreadEntry("table", "stx_A", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("column", "stx_Ok.col", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("relationship", "rel", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("role", "rdup", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("rolePrivilege", "rok/prvA", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("form", "f1", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("view", "v1", "old", "duplicate-key"), dupRes.Unread);
        Assert.Contains(new UnreadEntry("appModule", "app1", "old", "duplicate-key"), dupRes.Unread);

        // Redaction + 100-char Truncate on unread.Key and uncompared.Source + 1-to-1 NotCompared parity.
        var longKey = new string('x', 120);
        var secretSol = B.Empty() with
        {
            Unread = [new UnreadItem("table", longKey, "unreadable-xml")],
            Uncompared = [new UncomparedItem("file", "https://secret.example/path", 1)],
        };
        var redacted = SolutionDiff.Compare(secretSol, B.Empty(), redact: true);
        Assert.EndsWith("…", Assert.Single(redacted.Unread).Key);
        Assert.Equal(101, Assert.Single(redacted.Unread).Key.Length);
        Assert.Equal("[redacted URL]", Assert.Single(redacted.Uncompared).Source);
        Assert.Equal(redacted.Unread.Count + redacted.Uncompared.Count, redacted.NotCompared.Count);

        // Both unpack X.xml + X_managed.xml pairs do not trigger duplicate-key.
        using var t = new TempFolder();
        t.Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write("Entities/stx_Item/FormXml/main/{00000000-0000-0000-0000-000000000001}.xml", "<forms><systemform><formid>{00000000-0000-0000-0000-000000000001}</formid></systemform></forms>")
            .Write("Entities/stx_Item/FormXml/main/{00000000-0000-0000-0000-000000000001}_managed.xml", "<forms><systemform><formid>{00000000-0000-0000-0000-000000000001}</formid></systemform></forms>")
            .Write("Roles/R.xml", "<Role id=\"{00000000-0000-0000-0000-000000000005}\" name=\"R\"><RolePrivileges /></Role>")
            .Write("Roles/R_managed.xml", "<Role id=\"{00000000-0000-0000-0000-000000000005}\" name=\"R\"><RolePrivileges /></Role>")
            .Write("AppModules/A/AppModule.xml", "<AppModule><UniqueName>A</UniqueName></AppModule>")
            .Write("AppModules/A/AppModule_managed.xml", "<AppModule><UniqueName>A</UniqueName></AppModule>");
        var loadedBoth = SolutionLoader.Load(t.Path, new LoadContext { IncludeStructure = true });
        Assert.Empty(SolutionDiff.Compare(loadedBoth, loadedBoth).Unread);
    }

    [Fact]
    public void Workflows_and_canvasApps_set_modes_and_digests_including_null_ClientData_raw_text_fallback_and_equal_metadata_edits()
    {
        var wfCanonA = new Workflow("w1", "Old Flow Name", 5, 1, "a.json", "{\"properties\":{\"definition\":{\"triggers\":{\"manual\":{\"metadata\":{\"operationMetadataId\":\"11111111-1111-1111-1111-111111111111\"},\"type\":\"Request\"}}}}}");
        var wfCanonB = new Workflow("w1", "New Flow Name", 5, 1, "a.json", "{\"properties\":{\"definition\":{\"triggers\":{\"manual\":{\"type\":\"Request\",\"metadata\":{\"operationMetadataId\":\"22222222-2222-2222-2222-222222222222\"}}}}}}");
        var wfNullA = new Workflow("w2", "Old BR", 2, 0, "b.xaml.data.xml", null);
        var wfNullB = new Workflow("w2", "New BR", 2, 0, "b.xaml.data.xml", null);
        var wfBadA = new Workflow("w3", "Bad", 5, 1, "c.json", "{not json");
        var wfBadB = new Workflow("w3", "Bad", 5, 1, "c.json", "{still not json");

        var appOkA = "<CanvasApp><Name>appOk</Name><AppVersion>2026-01-01</AppVersion></CanvasApp>";
        var appOkB = "<CanvasApp><Name>appOk</Name><AppVersion>2026-01-02</AppVersion></CanvasApp>";
        var appBadA = "<CanvasApp><broken1";
        var appBadB = "<CanvasApp><broken2";

        var oldSol = B.Empty() with
        {
            Workflows = [wfCanonA, wfNullA, wfBadA],
            CanvasAppTexts = [appOkA, appBadA],
        };
        var newSol = B.Empty() with
        {
            Workflows = [wfCanonB, wfNullB, wfBadB],
            CanvasAppTexts = [appOkB, appBadB],
        };

        var res = SolutionDiff.Compare(oldSol, newSol);
        var c1 = Assert.Single(res.Changes, c => c.Key == "w1");
        Assert.Equal("canonical-structured", c1.Mode);
        Assert.Equal(c1.BeforeDigest, c1.AfterDigest); // only display name + operationMetadataId changed

        var c2 = Assert.Single(res.Changes, c => c.Key == "w2");
        Assert.Equal("canonical-structured", c2.Mode);
        Assert.Equal(c2.BeforeDigest, c2.AfterDigest); // ClientData == null, only display name changed

        var c3 = Assert.Single(res.Changes, c => c.Key == "w3");
        Assert.Equal("raw-text", c3.Mode);
        Assert.NotEqual(c3.BeforeDigest, c3.AfterDigest);

        var caOk = Assert.Single(res.Changes, c => c.Component == "canvasApp" && c.Key == "appOk");
        Assert.Equal("canonical-structured", caOk.Mode);
        Assert.Equal(caOk.BeforeDigest, caOk.AfterDigest); // republish-only AppVersion change

        var caBad = Assert.Single(res.Changes, c => c.Component == "canvasApp" && c.Key == "(unnamed)");
        Assert.Equal("raw-text", caBad.Mode);
        Assert.NotEqual(caBad.BeforeDigest, caBad.AfterDigest);
    }

    [Fact]
    public void FieldSecurityProfiles_unpacked_vs_export_produce_identical_uncompared_notCompared_and_complete()
    {
        using var t = new TempFolder();
        t.Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Other/FieldSecurityProfiles.xml", "<FieldSecurityProfiles><FieldSecurityProfile fieldsecurityprofileid=\"{00000000-0000-0000-0000-000000000010}\" name=\"P\" /></FieldSecurityProfiles>");
        using var z = new TempFolder();
        var exportZip = Path.Combine(z.Path, "export.zip");
        SolutionZip.CreateExport(t.Path, exportZip);

        var ctx = new LoadContext { IncludeStructure = true };
        var unpacked = SolutionLoader.Load(t.Path, ctx);
        var exported = SolutionLoader.Load(exportZip, ctx);
        var diff = SolutionDiff.Compare(unpacked, exported);

        Assert.Equal([new UncomparedEntry("customizationsElement", "FieldSecurityProfiles", "both", 1)], diff.Uncompared);
        Assert.Equal(["FieldSecurityProfiles: 1 element not compared by diff"], diff.NotCompared);
        Assert.False(diff.Complete);
    }

    [Fact]
    public void Structure_xml_fixture_covers_all_structural_changes_reorders_and_unreads()
    {
        var diff = SolutionDiff.Compare(
            SolutionLoader.Load(Fx("structure", "v1"), new LoadContext { IncludeStructure = true }),
            SolutionLoader.Load(Fx("structure", "v2"), new LoadContext { IncludeStructure = true }));

        Assert.Contains(diff.Changes, c => c is { Component: "table", Kind: ChangeKind.Added, Key: "stx_Extra", Mode: "canonical-structured" });
        Assert.Contains(diff.Changes, c => c is { Component: "table", Kind: ChangeKind.Removed, Key: "stx_Legacy", Mode: "canonical-structured" } && c.Risks.Contains(Risk.RemovedComponent));
        Assert.DoesNotContain(diff.Changes, c => c.Key is "00000000-0000-0000-0000-000000000026" or "00000000-0000-0000-0000-000000000035" or "stx_Extra.stx_extraid" or "stx_Legacy.stx_legacyid");
        Assert.Contains(diff.Changes, c => c is { Component: "column", Kind: ChangeKind.Changed, Key: "stx_Item.stx_name", Detail: "required: none → required" });
        Assert.Contains(diff.Changes, c => c is { Component: "column", Kind: ChangeKind.Changed, Key: "stx_Item.stx_quantity", Detail: "type: nvarchar → int" });
        Assert.Contains(diff.Changes, c => c is { Component: "column", Kind: ChangeKind.Added, Key: "stx_Item.stx_notes" });
        Assert.Contains(diff.Changes, c => c is { Component: "column", Kind: ChangeKind.Removed, Key: "stx_Item.stx_oldcode" });
        Assert.Contains(diff.Changes, c => c is { Component: "relationship", Kind: ChangeKind.Changed, Key: "stx_category_stx_item", Detail: "definition changed" });
        Assert.Contains(diff.Changes, c => c is { Component: "relationship", Kind: ChangeKind.Added, Key: "stx_extra_stx_item" });
        Assert.Contains(diff.Changes, c => c is { Component: "relationship", Kind: ChangeKind.Removed, Key: "stx_legacy_stx_item" });
        Assert.Contains(diff.Changes, c => c is { Component: "role", Kind: ChangeKind.Added, Key: "00000000-0000-0000-0000-000000000013" });
        Assert.Contains(diff.Changes, c => c is { Component: "role", Kind: ChangeKind.Removed, Key: "00000000-0000-0000-0000-000000000012" });
        Assert.Contains(diff.Changes, c => c is { Component: "rolePrivilege", Kind: ChangeKind.Changed, Key: "00000000-0000-0000-0000-000000000011/prvReadstx_item", Detail: "level: Basic → Global" });
        Assert.Contains(diff.Changes, c => c is { Component: "rolePrivilege", Kind: ChangeKind.Added, Key: "00000000-0000-0000-0000-000000000011/prvWritestx_item" });
        Assert.Contains(diff.Changes, c => c is { Component: "rolePrivilege", Kind: ChangeKind.Removed, Key: "00000000-0000-0000-0000-000000000011/prvDeletestx_item" } && c.Risks.Count == 0);
        Assert.Contains(diff.Changes, c => c is { Component: "form", Kind: ChangeKind.Changed, Key: "00000000-0000-0000-0000-000000000021", Detail: "definition changed" });
        Assert.Contains(diff.Changes, c => c is { Component: "form", Kind: ChangeKind.Removed, Key: "00000000-0000-0000-0000-000000000022" });
        Assert.Contains(diff.Changes, c => c is { Component: "form", Kind: ChangeKind.Added, Key: "00000000-0000-0000-0000-000000000023" });
        Assert.Contains(diff.Changes, c => c is { Component: "view", Kind: ChangeKind.Changed, Key: "00000000-0000-0000-0000-000000000031", Detail: "definition changed" });
        Assert.Contains(diff.Changes, c => c is { Component: "view", Kind: ChangeKind.Removed, Key: "00000000-0000-0000-0000-000000000032" });
        Assert.Contains(diff.Changes, c => c is { Component: "view", Kind: ChangeKind.Added, Key: "00000000-0000-0000-0000-000000000033" });
        Assert.Contains(diff.Changes, c => c is { Component: "appModule", Kind: ChangeKind.Changed, Key: "stx_OperationsApp" });
        Assert.Contains(diff.Changes, c => c is { Component: "appModule", Kind: ChangeKind.Removed, Key: "stx_LegacyApp" });
        Assert.Contains(diff.Changes, c => c is { Component: "appModule", Kind: ChangeKind.Added, Key: "stx_PortalApp" });

        // Reordered items and unreadable counterparts produce no change.
        Assert.DoesNotContain(diff.Changes, c => c.Key is "00000000-0000-0000-0000-000000000024" or "00000000-0000-0000-0000-000000000034" or "stx_ReorderApp" or "stx_reorder_stx_item" or "stx_Shell" or "00000000-0000-0000-0000-000000000025" or "stx_Item");

        Assert.Contains(new UnreadEntry("table", "stx_Shell", "new", "missing-entity-info"), diff.Unread);
        Assert.Contains(new UnreadEntry("form", "00000000-0000-0000-0000-000000000025", "new", "unreadable-xml"), diff.Unread);
        Assert.Equal([new UncomparedEntry("folder", "WebResources/", "new", 1)], diff.Uncompared);
        Assert.False(diff.Complete);
    }

    [Fact]
    public void Structure_yaml_fixture_and_pure_reorder_and_export_zip_parity_and_canvas_editor_state_behave_as_specified()
    {
        var yamlDiff = SolutionDiff.Compare(
            SolutionLoader.Load(Fx("structure-yaml", "v1", "solutions", "StructureYamlSample", "solution.yml"), new LoadContext { IncludeStructure = true }),
            SolutionLoader.Load(Fx("structure-yaml", "v2", "solutions", "StructureYamlSample", "solution.yml"), new LoadContext { IncludeStructure = true }));

        Assert.Contains(yamlDiff.Changes, c => c is { Component: "table", Kind: ChangeKind.Added, Key: "stx_extra" });
        Assert.Contains(yamlDiff.Changes, c => c is { Component: "table", Kind: ChangeKind.Removed, Key: "stx_legacy" });
        Assert.Contains(yamlDiff.Changes, c => c is { Component: "column", Kind: ChangeKind.Changed, Key: "stx_item.stx_name", Detail: "required: none → required" });
        Assert.Contains(yamlDiff.Changes, c => c is { Component: "column", Kind: ChangeKind.Changed, Key: "stx_item.stx_quantity", Detail: "type: nvarchar → int" });
        Assert.Contains(yamlDiff.Changes, c => c is { Component: "relationship", Kind: ChangeKind.Changed, Key: "stx_category_stx_item", Detail: "definition changed" });
        Assert.Contains(yamlDiff.Changes, c => c is { Component: "form", Kind: ChangeKind.Changed, Key: "00000000-0000-0000-0000-000000000021" });
        Assert.Contains(yamlDiff.Changes, c => c is { Component: "view", Kind: ChangeKind.Changed, Key: "00000000-0000-0000-0000-000000000031" });
        Assert.DoesNotContain(yamlDiff.Changes, c => c.Key is "00000000-0000-0000-0000-000000000024" or "00000000-0000-0000-0000-000000000034" or "stx_reorder_stx_item" or "stx_Shell" or "00000000-0000-0000-0000-000000000025" or "stx_item");
        Assert.Contains(new UnreadEntry("table", "stx_Shell", "new", "missing-entity-info"), yamlDiff.Unread);
        Assert.Contains(new UnreadEntry("form", "00000000-0000-0000-0000-000000000025", "new", "unreadable-xml"), yamlDiff.Unread);
        Assert.Equal([new UncomparedEntry("folder", "WebResources/", "new", 1)], yamlDiff.Uncompared);
        Assert.False(yamlDiff.Complete);

        // Pure reorder of filenames, column order, privilege order, appModule siteMap/page/role map order, attribute order, namespaces and whitespace produces no changes.
        using var origMaps = new TempFolder();
        using var reorderedMaps = new TempFolder();
        foreach (var file in Directory.EnumerateFiles(Fx("structure", "v1"), "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Fx("structure", "v1"), file).Replace('\\', '/');
            var origText = File.ReadAllText(file);
            var reorderedRel = rel;
            var reorderedText = origText;
            if (rel.Equals("AppModules/stx_ReorderApp/AppModule.xml", StringComparison.Ordinal))
            {
                origText = """
                    <AppModule>
                      <UniqueName>stx_ReorderApp</UniqueName>
                      <AppModuleComponents>
                        <AppModuleComponent type="62" schemaName="stx_MapA" />
                        <AppModuleComponent type="62" schemaName="stx_MapB" />
                      </AppModuleComponents>
                      <appelements>
                        <appelement><canvasappid><name>stx_page1</name></canvasappid></appelement>
                        <appelement><canvasappid><name>stx_page2</name></canvasappid></appelement>
                      </appelements>
                      <AppModuleRoleMaps>
                        <Role id="{00000000-0000-0000-0000-000000000011}" />
                        <Role id="{627090ff-40a3-4053-8790-584edc5be201}" />
                      </AppModuleRoleMaps>
                    </AppModule>
                    """;
                reorderedText = """
                    <AppModule xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance">
                      <UniqueName>stx_ReorderApp</UniqueName>
                      <AppModuleComponents>
                        <AppModuleComponent schemaName="stx_MapB" type="62" />
                        <AppModuleComponent schemaName="stx_MapA" type="62" />
                      </AppModuleComponents>
                      <appelements>
                        <appelement><canvasappid><name>stx_page2</name></canvasappid></appelement>
                        <appelement><canvasappid><name>stx_page1</name></canvasappid></appelement>
                      </appelements>
                      <AppModuleRoleMaps>
                        <Role id="{627090ff-40a3-4053-8790-584edc5be201}" />
                        <Role id="{00000000-0000-0000-0000-000000000011}" />
                      </AppModuleRoleMaps>
                    </AppModule>
                    """;
            }
            else if (rel.Equals("Other/Relationships/A_Reorder.xml", StringComparison.Ordinal))
            {
                reorderedRel = "Other/Relationships/Z_Renamed.xml";
                reorderedText = origText.Replace("<EntityRelationships xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">", "<EntityRelationships>").Replace("<EntityRelationship Name=\"stx_reorder_stx_item\">", "<EntityRelationship Name=\"stx_reorder_stx_item\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">");
            }
            else if (rel.Equals("Roles/Item Clerk.xml", StringComparison.Ordinal))
            {
                reorderedText = origText
                    .Replace(
                        "    <RolePrivilege name=\"prvReadAppModule\" level=\"Global\" />\n    <RolePrivilege name=\"prvReadstx_item\" level=\"Basic\" />\n    <RolePrivilege name=\"prvDeletestx_item\" level=\"Basic\" />",
                        "    <RolePrivilege level=\"Basic\" name=\"prvDeletestx_item\" />\n    <RolePrivilege name=\"prvReadstx_item\" level=\"Basic\" />\n    <RolePrivilege name=\"prvReadAppModule\" level=\"Global\" />");
            }
            else if (rel.Equals("Entities/stx_Item/Entity.xml", StringComparison.Ordinal))
            {
                reorderedText = origText
                    .Replace("<attribute PhysicalName=\"stx_ItemId\">", "<attribute PhysicalName=\"stx_ItemId\"  >")
                    .Replace("<displayname description=\"Name\" languagecode=\"1033\" />", "<displayname languagecode=\"1033\" description=\"Name\" />");
            }

            origMaps.Write(rel, origText);
            reorderedMaps.Write(reorderedRel, reorderedText);
        }

        var v1Loaded = SolutionLoader.Load(Fx("structure", "v1"), new LoadContext { IncludeStructure = true });
        var reorderedDiff = SolutionDiff.Compare(
            SolutionLoader.Load(origMaps.Path, new LoadContext { IncludeStructure = true }),
            SolutionLoader.Load(reorderedMaps.Path, new LoadContext { IncludeStructure = true }));
        Assert.Empty(reorderedDiff.Changes);
        Assert.True(reorderedDiff.Complete);

        // Disk-loaded AppModule siteMaps/pages/roles diff formatting.
        reorderedMaps.Write("AppModules/stx_ReorderApp/AppModule.xml", """
            <AppModule>
              <UniqueName>stx_ReorderApp</UniqueName>
              <AppModuleComponents><AppModuleComponent type="62" schemaName="stx_MapB" /><AppModuleComponent type="62" schemaName="stx_MapC" /></AppModuleComponents>
              <appelements><appelement><canvasappid><name>stx_page2</name></canvasappid></appelement><appelement><canvasappid><name>stx_page3</name></canvasappid></appelement></appelements>
              <AppModuleRoleMaps><Role id="{00000000-0000-0000-0000-000000000011}" /></AppModuleRoleMaps>
            </AppModule>
            """);
        var appMapDiff = SolutionDiff.Compare(
            SolutionLoader.Load(origMaps.Path, new LoadContext { IncludeStructure = true }),
            SolutionLoader.Load(reorderedMaps.Path, new LoadContext { IncludeStructure = true }));
        var appMapChange = Assert.Single(appMapDiff.Changes, c => c is { Component: "appModule", Key: "stx_ReorderApp" });
        Assert.StartsWith("siteMaps: +stx_MapC, -stx_MapA; pages: +stx_page3, -stx_page1; roles: -627090ff-40a3-4053-8790-5", appMapChange.Detail);

        // Structure v1 unpacked folder vs export-shaped managed zip matches on every Row 1 structural kind.
        using var z = new TempFolder();
        var exportZip = Path.Combine(z.Path, "structure-export.zip");
        SolutionZip.CreateExport(Fx("structure", "v1"), exportZip, managed: true);
        var exportDiff = SolutionDiff.Compare(v1Loaded, SolutionLoader.Load(exportZip, new LoadContext { IncludeStructure = true }));
        var onlyManaged = Assert.Single(exportDiff.Changes);
        Assert.Equal(("solution", "managed", "unmanaged → managed"), (onlyManaged.Component, onlyManaged.Key, onlyManaged.Detail));
        Assert.True(exportDiff.Complete);

        // powerops-seed-yaml v1 vs v2 is complete, _EditorState.pa.yaml edits are ignored, and Screen1.pa.yaml edits emit definition changed.
        var seedYamlDiff = SolutionDiff.Compare(
            SolutionLoader.Load(Fx("powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"), new LoadContext { IncludeStructure = true }),
            SolutionLoader.Load(Fx("powerops-seed-yaml", "v2", "solutions", "PowerOpsSeed", "solution.yml"), new LoadContext { IncludeStructure = true }));
        Assert.True(seedYamlDiff.Complete);
        Assert.Empty(seedYamlDiff.Unread);
        Assert.Empty(seedYamlDiff.Uncompared);

        using var yamlCopy = new TempFolder();
        foreach (var file in Directory.EnumerateFiles(Fx("powerops-seed-yaml", "v1"), "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(Fx("powerops-seed-yaml", "v1"), file).Replace('\\', '/');
            var text = File.ReadAllText(file);
            if (rel.EndsWith("_EditorState.pa.yaml", StringComparison.OrdinalIgnoreCase))
            {
                text += "\n# editor-only change\n";
            }

            yamlCopy.Write(rel, text);
        }

        var seedV1 = SolutionLoader.Load(Fx("powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"), new LoadContext { IncludeStructure = true });
        var editorDiff = SolutionDiff.Compare(seedV1, SolutionLoader.Load(Path.Combine(yamlCopy.Path, "solutions", "PowerOpsSeed", "solution.yml"), new LoadContext { IncludeStructure = true }));
        Assert.Empty(editorDiff.Changes);
        Assert.True(editorDiff.Complete);

        var screenRel = Directory.EnumerateFiles(yamlCopy.Path, "*.pa.yaml", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(yamlCopy.Path, f).Replace('\\', '/'))
            .First(p => !p.EndsWith("_EditorState.pa.yaml", StringComparison.OrdinalIgnoreCase));
        yamlCopy.Write(screenRel, File.ReadAllText(Path.Combine(yamlCopy.Path, screenRel)).Replace("Label", "UpdatedLabel", StringComparison.Ordinal) + "\n  Screen2:\n    Properties:\n      Fill: =Color.White\n");
        var screenDiff = SolutionDiff.Compare(seedV1, SolutionLoader.Load(Path.Combine(yamlCopy.Path, "solutions", "PowerOpsSeed", "solution.yml"), new LoadContext { IncludeStructure = true }));
        var screenChange = Assert.Single(screenDiff.Changes);
        Assert.Equal((ChangeKind.Changed, "canvasApp", "pops_workitems_2af60", "definition changed"), (screenChange.Kind, screenChange.Component, screenChange.Key, screenChange.Detail));
    }

    [Fact]
    public void Long_duplicate_keys_suppress_counterparts_orphan_in_memory_children_mark_unread_and_notCompared_is_sorted()
    {
        // M2: duplicate column and rolePrivilege keys > 100 chars must still suppress counterparts.
        var longColName = "stx_" + new string('a', 110);
        var longPriv = "prv_" + new string('b', 105);
        var roleId = "00000000-0000-0000-0000-000000000099";

        var oldDup = B.Empty() with
        {
            Tables =
            [
                new SolutionTable("stx_Item", "E.xml", "ts", null,
                [
                    new SolutionColumn(longColName, "nvarchar", "none", "s1", "d1"),
                    new SolutionColumn(longColName, "int", "none", "s2", "d2"),
                ]),
            ],
            Roles =
            [
                new Role(roleId, "Custom Role", [longPriv], "R.xml")
                {
                    PrivilegeLevels = [(longPriv, "Basic"), (longPriv, "Global")],
                    SettingsDigest = "rs",
                    BodyDigest = "rb",
                },
            ],
        };
        var newClean = B.Empty() with
        {
            Tables =
            [
                new SolutionTable("stx_Item", "E.xml", "ts", null,
                [
                    new SolutionColumn(longColName, "nvarchar", "none", "s1", "d1"),
                ]),
            ],
            Roles =
            [
                new Role(roleId, "Custom Role", [longPriv], "R.xml")
                {
                    PrivilegeLevels = [(longPriv, "Basic")],
                    SettingsDigest = "rs",
                    BodyDigest = "rb",
                },
            ],
        };

        var dupDiff = SolutionDiff.Compare(oldDup, newClean);
        Assert.Empty(dupDiff.Changes);
        Assert.False(dupDiff.Complete);
        Assert.Equal(2, dupDiff.Unread.Count);
        Assert.All(dupDiff.Unread, u =>
        {
            Assert.Equal("duplicate-key", u.Reason);
            Assert.Equal(101, u.Key.Length);
            Assert.EndsWith("…", u.Key);
        });

        // M1: direct in-memory orphan form/view mark unread, and unpacked orphan child edits mark complete: false.
        var inMemoryOrphan = SolutionDiff.Compare(
            B.Empty() with
            {
                Forms = [new SolutionForm("f-orphan", "stx_Missing", "main", "d1", "f.xml")],
                Views = [new SolutionView("v-orphan", "stx_Missing", "V", "d1", "v.xml")],
            },
            B.Empty());
        Assert.False(inMemoryOrphan.Complete);
        Assert.Contains(new UnreadEntry("form", "f-orphan", "old", "unreadable-xml"), inMemoryOrphan.Unread);
        Assert.Contains(new UnreadEntry("view", "v-orphan", "old", "unreadable-xml"), inMemoryOrphan.Unread);

        using var orphanV1 = new TempFolder();
        orphanV1.Write("Other/Solution.xml", SolutionXml.Manifest("OrphanV1", "1.0.0.0", "0", "sample", "stx"))
            .Write("Entities/stx_Orphan/FormXml/main/{00000000-0000-0000-0000-000000000010}.xml", "<forms><systemform><formid>{00000000-0000-0000-0000-000000000010}</formid></systemform></forms>");
        using var orphanV2 = new TempFolder();
        orphanV2.Write("Other/Solution.xml", SolutionXml.Manifest("OrphanV1", "1.0.0.0", "0", "sample", "stx"))
            .Write("Entities/stx_Orphan/FormXml/main/{00000000-0000-0000-0000-000000000010}.xml", "<forms><systemform><formid>{00000000-0000-0000-0000-000000000010}</formid><label>v2</label></systemform></forms>");
        var orphanDiskDiff = SolutionDiff.Compare(
            SolutionLoader.Load(orphanV1.Path, new LoadContext { IncludeStructure = true }),
            SolutionLoader.Load(orphanV2.Path, new LoadContext { IncludeStructure = true }));
        Assert.False(orphanDiskDiff.Complete);
        Assert.Contains("Entities/: 1 file not compared by diff (content differs)", orphanDiskDiff.NotCompared);

        // L1: notCompared matches the canonical sorted order of unread then uncompared.
        var unsortedOld = B.Empty() with
        {
            Unread = [new UnreadItem("view", "z", "unreadable-xml"), new UnreadItem("table", "a", "unreadable-xml")],
            Uncompared = [new UncomparedItem("file", "z.bin", 1), new UncomparedItem("folder", "WebResources/", 2)],
        };
        var sortedDiff = SolutionDiff.Compare(unsortedOld, B.Empty());
        Assert.Equal(4, sortedDiff.NotCompared.Count);
        Assert.StartsWith("table 'a':", sortedDiff.NotCompared[0]);
        Assert.StartsWith("view 'z':", sortedDiff.NotCompared[1]);
        Assert.StartsWith("WebResources/:", sortedDiff.NotCompared[2]);
        Assert.StartsWith("z.bin:", sortedDiff.NotCompared[3]);
    }

    [Fact]
    public void Workflow_modern_flow_type_change_emits_change_and_distinct_digest()
    {
        var w0 = new Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json", """{"properties":{"definition":{"triggers":{},"actions":{}}}}""", ModernFlowType: 0);
        var w1 = w0 with { ModernFlowType = 1 };
        var w2 = w0 with { ModernFlowType = 2 };

        var diff01 = SolutionDiff.Compare(B.Empty() with { Workflows = [w0] }, B.Empty() with { Workflows = [w1] });
        Assert.True(diff01.Complete);
        Assert.Empty(diff01.Unread);
        var change01 = Assert.Single(diff01.Changes);
        Assert.Equal("modernFlowType: 0 \u2192 1", change01.Detail);
        Assert.NotEqual(change01.BeforeDigest, change01.AfterDigest);

        var diff02 = SolutionDiff.Compare(B.Empty() with { Workflows = [w0] }, B.Empty() with { Workflows = [w2] });
        var change02 = Assert.Single(diff02.Changes);
        Assert.Equal("modernFlowType: 0 \u2192 2", change02.Detail);
        Assert.NotEqual(change02.BeforeDigest, change02.AfterDigest);

        var sameDiff = SolutionDiff.Compare(B.Empty() with { Workflows = [w0] }, B.Empty() with { Workflows = [w0 with { }] });
        Assert.True(sameDiff.Complete);
        Assert.Empty(sameDiff.Changes);

        var absentDiff = SolutionDiff.Compare(B.Empty() with { Workflows = [w0 with { ModernFlowType = null }] }, B.Empty() with { Workflows = [w0] });
        var changeAbsent = Assert.Single(absentDiff.Changes);
        Assert.Equal("modernFlowType: (none) \u2192 0", changeAbsent.Detail);
        Assert.NotEqual(changeAbsent.BeforeDigest, changeAbsent.AfterDigest);
    }

    [Fact]
    public void Workflow_json_numeric_int_vs_float_difference_is_detected_while_float_precision_eq_and_formatting_normalize()
    {
        var intFlow = new Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json",
            """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":2,"metadata":{"operationMetadataId":"aaa"}}}}}}""");
        var floatFlow = intFlow with
        {
            ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":2.0,"metadata":{"operationMetadataId":"bbb"}}}}}}""",
        };
        var floatPrecFlow = intFlow with
        {
            ClientData = """{"properties":{"definition":{"actions":{"N":{"metadata":{"operationMetadataId":"ccc"},"inputs":2.00,"type":"Compose"}},"triggers":{}}}}""",
        };

        var diffIntFloat = SolutionDiff.Compare(B.Empty() with { Workflows = [intFlow] }, B.Empty() with { Workflows = [floatFlow] });
        var change = Assert.Single(diffIntFloat.Changes);
        Assert.Equal("definition changed", change.Detail);
        Assert.NotEqual(change.BeforeDigest, change.AfterDigest);

        var diffSameFloat = SolutionDiff.Compare(B.Empty() with { Workflows = [floatFlow] }, B.Empty() with { Workflows = [floatPrecFlow] });
        Assert.True(diffSameFloat.Complete);
        Assert.Empty(diffSameFloat.Changes);

        var threeFlow = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":3}}}}}""" };
        var dFloatA = Assert.Single(SolutionDiff.Compare(B.Empty() with { Workflows = [floatFlow] }, B.Empty() with { Workflows = [threeFlow] }).Changes);
        var dFloatB = Assert.Single(SolutionDiff.Compare(B.Empty() with { Workflows = [floatPrecFlow] }, B.Empty() with { Workflows = [threeFlow] }).Changes);
        Assert.Equal(dFloatA.BeforeDigest, dFloatB.BeforeDigest);

        var longPrecisionFlow = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":1.00000000000000000001}}}}}""" };
        var onePointZeroFlow = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":1.0}}}}}""" };
        var diffLossless = SolutionDiff.Compare(B.Empty() with { Workflows = [longPrecisionFlow] }, B.Empty() with { Workflows = [onePointZeroFlow] });
        var cLossless = Assert.Single(diffLossless.Changes);
        Assert.NotEqual(cLossless.BeforeDigest, cLossless.AfterDigest);

        var zeroHugeExpFlow = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":0e99999999999999999999}}}}}""" };
        var zeroPointZeroFlow = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":0.0}}}}}""" };
        var diffZeroHuge = SolutionDiff.Compare(B.Empty() with { Workflows = [zeroHugeExpFlow] }, B.Empty() with { Workflows = [zeroPointZeroFlow] });
        Assert.True(diffZeroHuge.Complete);
        Assert.Empty(diffZeroHuge.Changes);

        var hugeA = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":1.0e99999999999999999999}}}}}""" };
        var hugeB = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":10e99999999999999999998}}}}}""" };
        var diffHuge = SolutionDiff.Compare(B.Empty() with { Workflows = [hugeA] }, B.Empty() with { Workflows = [hugeB] });
        Assert.True(diffHuge.Complete);
        Assert.Empty(diffHuge.Changes);

        var padExpA = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":1e__Z__}}}}}""".Replace("__Z__", new string('0', 10_001), StringComparison.Ordinal) };
        var padExpB = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":1.0}}}}}""" };
        var diffPadExp = SolutionDiff.Compare(B.Empty() with { Workflows = [padExpA] }, B.Empty() with { Workflows = [padExpB] });
        Assert.True(diffPadExp.Complete);
        Assert.Empty(diffPadExp.Changes);

        var colA = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":{"ab":1,"AB":2}}}}}}""" };
        var colB = intFlow with { ClientData = """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":{"AB":2,"ab":1}}}}}}""" };
        var diffCollision = SolutionDiff.Compare(B.Empty() with { Workflows = [colA] }, B.Empty() with { Workflows = [colB] });
        var cCollision = Assert.Single(diffCollision.Changes);
        Assert.Equal("definition changed", cCollision.Detail);
        Assert.NotEqual(cCollision.BeforeDigest, cCollision.AfterDigest);
    }

    [Fact]
    public void Swapping_ready_workflow_action_map_order_at_any_nesting_is_a_change_while_data_objects_stay_order_insensitive()
    {
        static Solution WithBody(string json) => B.Empty() with { Workflows = [B.Flow() with { ClientData = json }] };

        var siblingAb = WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"Init":{"type":"InitializeVariable","inputs":{"variables":[{"name":"s","type":"string","value":""}]},"runAfter":{}},"A":{"type":"SetVariable","inputs":{"name":"s","value":"A"},"runAfter":{"Init":["Succeeded"]}},"B":{"type":"SetVariable","inputs":{"name":"s","value":"B"},"runAfter":{"Init":["Succeeded"]}}}}}}""");
        var siblingBa = WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"Init":{"type":"InitializeVariable","inputs":{"variables":[{"name":"s","type":"string","value":""}]},"runAfter":{}},"B":{"type":"SetVariable","inputs":{"name":"s","value":"B"},"runAfter":{"Init":["Succeeded"]}},"A":{"type":"SetVariable","inputs":{"name":"s","value":"A"},"runAfter":{"Init":["Succeeded"]}}}}}}""");
        var topSwap = SolutionDiff.Compare(siblingAb, siblingBa);
        var cTop = Assert.Single(topSwap.Changes);
        Assert.True(topSwap.Complete);
        Assert.Equal("definition changed", cTop.Detail);
        Assert.NotEqual(cTop.BeforeDigest, cTop.AfterDigest);

        var scopeSwap = SolutionDiff.Compare(
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope","actions":{"A":{"type":"SetVariable"},"B":{"type":"SetVariable"}}}}}}}"""),
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"S":{"type":"Scope","actions":{"B":{"type":"SetVariable"},"A":{"type":"SetVariable"}}}}}}}"""));
        Assert.NotEqual(Assert.Single(scopeSwap.Changes).BeforeDigest, scopeSwap.Changes[0].AfterDigest);

        var elseSwap = SolutionDiff.Compare(
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"I":{"type":"If","else":{"actions":{"A":{"type":"Compose"},"B":{"type":"Compose"}}}}}}}}"""),
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"I":{"type":"If","else":{"actions":{"B":{"type":"Compose"},"A":{"type":"Compose"}}}}}}}}"""));
        Assert.NotEqual(Assert.Single(elseSwap.Changes).BeforeDigest, elseSwap.Changes[0].AfterDigest);

        var caseSwap = SolutionDiff.Compare(
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"W":{"type":"Switch","cases":{"C1":{"actions":{"A":{"type":"Compose"},"B":{"type":"Compose"}}}}}}}}}"""),
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"W":{"type":"Switch","cases":{"C1":{"actions":{"B":{"type":"Compose"},"A":{"type":"Compose"}}}}}}}}}"""));
        Assert.NotEqual(Assert.Single(caseSwap.Changes).BeforeDigest, caseSwap.Changes[0].AfterDigest);

        var defaultSwap = SolutionDiff.Compare(
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"W":{"type":"Switch","default":{"actions":{"A":{"type":"Compose"},"B":{"type":"Compose"}}}}}}}}"""),
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"W":{"type":"Switch","default":{"actions":{"B":{"type":"Compose"},"A":{"type":"Compose"}}}}}}}}"""));
        Assert.NotEqual(Assert.Single(defaultSwap.Changes).BeforeDigest, defaultSwap.Changes[0].AfterDigest);

        // An ordinary JSON object in inputs — even one named "actions" — remains order-insensitive.
        var dataReordered = SolutionDiff.Compare(
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"Compose","inputs":{"b":2,"actions":{"B":1,"A":2},"a":1}}}}}}"""),
            WithBody("""{"properties":{"definition":{"triggers":{},"actions":{"C":{"type":"Compose","inputs":{"a":1,"actions":{"A":2,"B":1},"b":2}}}}}}"""));
        Assert.True(dataReordered.Complete);
        Assert.Empty(dataReordered.Changes);
    }

    [Fact]
    public void App_module_compact_role_id_preserves_canonicalizer_v6_digest()
    {
        const string compactRole = "11111111222243338444555566667777";
        const string appXml = """
            <AppModule>
              <UniqueName>demo_app</UniqueName>
              <AppModuleComponents />
              <AppModuleRoleMaps><Role id="__ROLE__" /></AppModuleRoleMaps>
            </AppModule>
            """;
        using var empty = new TempFolder().Write("Other/Solution.xml", "<ImportExportXml><SolutionManifest><UniqueName>Demo</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher><RootComponents /><MissingDependencies /></SolutionManifest></ImportExportXml>");
        using var withApp = new TempFolder()
            .Write("Other/Solution.xml", "<ImportExportXml><SolutionManifest><UniqueName>Demo</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher><RootComponents /><MissingDependencies /></SolutionManifest></ImportExportXml>")
            .Write("AppModules/demo_app/AppModule.xml", appXml.Replace("__ROLE__", compactRole, StringComparison.Ordinal));

        var loadedNew = SolutionLoader.Load(withApp.Path, new LoadContext { IncludeStructure = true });
        var module = Assert.Single(loadedNew.AppModules);
        Assert.Equal([compactRole], module.Roles);

        var diff = SolutionDiff.Compare(SolutionLoader.Load(empty.Path, new LoadContext { IncludeStructure = true }), loadedNew);
        var added = Assert.Single(diff.Changes, c => c is { Component: "appModule", Key: "demo_app" });
        var expectedDigest = PowerOps.Core.Readers.CanonicalXml.AppModuleDigests(
            System.Xml.Linq.XElement.Parse(appXml.Replace("__ROLE__", compactRole, StringComparison.Ordinal)), [], [], [compactRole]).Digest;
        Assert.Equal(expectedDigest, added.AfterDigest);
    }

    [Fact]
    public void Type29_dependency_and_root_keys_use_guid_equivalence_and_authoritative_id()
    {
        const string id1D = "aaaaaaaa-1111-4222-8333-444455556666";
        const string id1Compact = "{AAAAAAAA111142228333444455556666}";
        const string id2D = "bbbbbbbb-1111-4222-8333-444455556666";

        // Same Required.SchemaName with changed type-29 Required.Id must emit a diff (not false-clean).
        var depOld = B.Empty() with { MissingDependencies = [new DependencyNode("29", "demo_child", id1D, null, "Ext") is var r1 ? new(r1, new DependencyNode("29", null, "parent", null, null)) : null!] };
        var depNew = B.Empty() with { MissingDependencies = [new(new DependencyNode("29", "demo_child", id2D, null, "Ext"), new DependencyNode("29", null, "parent", null, null))] };
        var depDiff = SolutionDiff.Compare(depOld, depNew);
        Assert.NotEmpty(depDiff.Changes);

        // Equivalent GUID spellings in RootComponent type="29" and MissingDependency type="29" yield empty diffs in both directions.
        const string manifestTemplate = """
            <ImportExportXml>
              <SolutionManifest>
                <UniqueName>Demo</UniqueName>
                <Version>1.0.0.0</Version>
                <Managed>0</Managed>
                <Publisher><UniqueName>pub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
                <RootComponents><RootComponent type="29" id="__ID__" behavior="0" /></RootComponents>
                <MissingDependencies>
                  <MissingDependency>
                    <Required type="29" schemaName="demo_child" id="__ID__" solution="Ext" />
                    <Dependent type="29" id="parent" />
                  </MissingDependency>
                </MissingDependencies>
              </SolutionManifest>
            </ImportExportXml>
            """;
        using var dirA = new TempFolder().Write("Other/Solution.xml", manifestTemplate.Replace("__ID__", id1D, StringComparison.Ordinal));
        using var dirB = new TempFolder().Write("Other/Solution.xml", manifestTemplate.Replace("__ID__", id1Compact, StringComparison.Ordinal));
        using var zipDir = new TempFolder();
        var zipAPath = Path.Combine(zipDir.Path, "a.zip");
        var zipBPath = Path.Combine(zipDir.Path, "b.zip");
        SolutionZip.Create(dirA.Path, zipAPath);
        SolutionZip.Create(dirB.Path, zipBPath);
        var solA = SolutionLoader.Load(zipAPath, new LoadContext { IncludeStructure = true });
        var solB = SolutionLoader.Load(zipBPath, new LoadContext { IncludeStructure = true });
        Assert.Empty(SolutionDiff.Compare(solA, solB).Changes);
        Assert.Empty(SolutionDiff.Compare(solB, solA).Changes);
    }
}