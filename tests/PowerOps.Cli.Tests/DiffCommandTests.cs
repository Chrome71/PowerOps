using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class DiffCommandTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");
    private static readonly string V1 = Path.Combine(Fixtures, "powerops-seed", "v1");
    private static readonly string V2 = Path.Combine(Fixtures, "powerops-seed", "v2");
    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-cli-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (Program.Run(args, o, e), o.ToString(), e.ToString());
    }

    [Fact]
    public void Same_solution_exits_zero_with_no_changes()
    {
        var (code, output, _) = Run("diff", V1, V1);

        Assert.Equal(0, code);
        Assert.Contains("no changes", output);
    }

    [Fact]
    public void Unpacked_folder_and_its_exported_zip_exit_zero()
    {
        var zip = Path.Combine(_temp, "seed.zip");
        SolutionZip.Create(V1, zip);

        Assert.Equal(0, Run("diff", V1, zip).Code);
    }

    [Fact]
    public void Differences_exit_one_and_match_the_text_golden()
    {
        var (code, output, err) = Run("diff", V1, V2);

        Assert.Equal(1, code);
        Assert.Equal($"note: {SeedCanvas}\n", err.ReplaceLineEndings("\n"));
        Golden.Verify(output, "diff-seed.txt");
    }

    [Fact]
    public void Json_matches_golden() => Golden.Verify(Run("diff", V1, V2, "--format", "json").Out, "diff-seed.json");

    [Fact]
    public void Markdown_matches_golden() => Golden.Verify(Run("diff", V1, V2, "--format", "markdown").Out, "diff-seed.md");

    [Fact]
    public void Structure_diff_matches_text_json_and_markdown_goldens()
    {
        var s1 = Path.Combine(Fixtures, "structure", "v1");
        var s2 = Path.Combine(Fixtures, "structure", "v2");

        var text = Run("diff", s1, s2);
        Assert.Equal(1, text.Code);
        Assert.NotEqual("", text.Err);
        Golden.Verify(text.Out, "diff-structure.txt");
        Golden.Verify(Run("diff", s1, s2, "--format", "json").Out, "diff-structure.json");
        Golden.Verify(Run("diff", s1, s2, "--format", "markdown").Out, "diff-structure.md");
    }

    [Fact]
    public void Out_writes_the_report_to_a_file_and_still_exits_one()
    {
        var file = Path.Combine(_temp, "diff.json");

        var (code, output, _) = Run("diff", V1, V2, "--format", "json", "--out", file);

        Assert.Equal(1, code);
        Assert.Equal("", output);
        Assert.Contains("\"schemaVersion\": 8", File.ReadAllText(file));
    }

    [Fact]
    public void Missing_path_bad_format_and_missing_argument_exit_two()
    {
        var (code, _, err) = Run("diff", V1, Path.Combine(_temp, "nope.zip"));

        Assert.Equal(2, code);
        Assert.Contains("path not found", err);
        Assert.Equal(2, Run("diff", V1, V2, "--format", "sarif").Code);
        Assert.Equal(2, Run("diff", V1).Code);
    }

    [Fact]
    public void Yaml_layout_root_folders_are_diffed_with_the_canvas_app_named()
    {
        var yaml = Path.Combine(Fixtures, "powerops-seed-yaml");

        var (code, output, err) = Run("diff", Path.Combine(yaml, "v1"), Path.Combine(yaml, "v2"));

        Assert.Equal(1, code);
        Assert.Equal("", err);
        // Unlike powerops-seed, the YAML v2 canvas app was edited (a button added) and republished.
        Assert.Equal(
            [
                "  added connectionReference pops_SpareDataverse [risk: connection-reference, same-version]",
                "  changed workflow Stamp work item status (4c8dd007-dfcb-f111-a05c-0022480697a8): definition changed [risk: same-version]",
                "  changed canvasApp pops_workitems_2af60: definition changed; republished (AppVersion 2026-10-19T17:09:47.0000000Z → 2026-10-20T04:41:27.0000000Z) [risk: same-version]",
            ],
            output.Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal)));
    }

    [Fact]
    public void Folder_with_several_solutions_exits_two()
    {
        var (code, _, err) = Run("diff", Path.Combine(Fixtures, "powerops-seed-yaml"), V1);

        Assert.Equal(2, code);
        Assert.Contains("holds 2 solutions", err);
    }

    [Fact]
    public void Unreadable_input_exits_three_and_names_the_file()
    {
        var bad = Path.Combine(_temp, "bad.zip");
        File.WriteAllText(bad, "not a zip");

        var (code, _, err) = Run("diff", V1, bad);

        Assert.Equal(3, code);
        Assert.StartsWith($"error: {bad}", err);
    }

    /// <summary>A copy of `powerops-seed/v1` with a hand-built agent: authentication 2, generative orchestration on, the given instructions and tools.</summary>
    private string SeedWithAgent(string name, string instructions, params (string Schema, string Data)[] tools)
    {
        var copy = Path.Combine(_temp, name);
        foreach (var file in Directory.EnumerateFiles(V1, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(V1, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        void Write(string path, string text)
        {
            var full = Path.Combine(copy, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        const string Component = "<botcomponent schemaname=\"{0}\"><componenttype>{1}</componenttype><parentbotid><schemaname>demo_agent</schemaname></parentbotid></botcomponent>";
        Write("bots/demo_agent/bot.xml", "<bot schemaname=\"demo_agent\"><authenticationmode>2</authenticationmode></bot>");
        Write("bots/demo_agent/configuration.json", """{"settings":{"GenerativeActionsEnabled":true},"recognizer":{"$kind":"GenerativeAIRecognizer"}}""");
        Write("botcomponents/demo_agent.gpt.default/botcomponent.xml", string.Format(Component, "demo_agent.gpt.default", 15));
        Write("botcomponents/demo_agent.gpt.default/data", "kind: GptComponentMetadata\ninstructions: " + instructions + "\n");
        foreach (var (schema, data) in tools)
        {
            Write($"botcomponents/{schema}/botcomponent.xml", string.Format(Component, schema, 9));
            Write($"botcomponents/{schema}/data", data);
        }

        return copy;
    }

    private (string Old, string New) AgentPair() =>
    (
        SeedWithAgent("agent-old", "Answer questions about orders.",
            ("demo_agent.topic.Orders", "kind: TaskDialog\naction:\n  kind: InvokeConnectorTaskAction\n  connectionProperties:\n    mode: Invoker\n")),
        SeedWithAgent("agent-new", "Answer questions about orders and refunds.",
            ("demo_agent.topic.Orders", "kind: TaskDialog\naction:\n  kind: InvokeConnectorTaskAction\n  connectionProperties:\n    mode: Maker\n"),
            ("demo_agent.topic.Refunds", "kind: TaskDialog\naction:\n  kind: InvokeExternalAgentTaskAction\n  connectionProperties:\n    mode: Invoker\n  operationDetails:\n    kind: ModelContextProtocolMetadata\n"))
    );

    /// <summary>
    /// A copy of `powerops-seed/v1` with an agent shaped like one from Copilot Studio's new authoring UI that M51 still doesn't fully read: no Custom GPT component, segments with no `$kind` in `configuration.json`, `McpTool` tools,
    /// and a component of a kind no reader knows.
    /// </summary>
    private string SeedWithNewUiAgent(string name, string instructions, params string[] mcpTools)
    {
        var copy = SeedWithAgent(name, "unused");
        File.Delete(Path.Combine(copy, "botcomponents", "demo_agent.gpt.default", "data"));
        File.Delete(Path.Combine(copy, "botcomponents", "demo_agent.gpt.default", "botcomponent.xml"));
        void Write(string path, string text)
        {
            var full = Path.Combine(copy, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        const string Component = "<botcomponent schemaname=\"{0}\"><componenttype>9</componenttype><parentbotid><schemaname>demo_agent</schemaname></parentbotid></botcomponent>";
        Write("bots/demo_agent/configuration.json", """{"recognizer":{"$kind":"CLICopilotRecognizer"},"agentSettings":{"instructions":{"segments":[{"value":""" + System.Text.Json.JsonSerializer.Serialize(instructions) + "}]}}}");
        Write("botcomponents/demo_agent.widget.mail/botcomponent.xml", string.Format(Component, "demo_agent.widget.mail"));
        Write("botcomponents/demo_agent.widget.mail/data", "kind: Widget\nname: mail\n");
        foreach (var tool in mcpTools)
        {
            Write($"botcomponents/{tool}/botcomponent.xml", string.Format(Component, tool));
            Write($"botcomponents/{tool}/data", "kind: McpTool\nauthMode: Invoker\nconnectorId: /providers/Microsoft.PowerApps/apis/shared_demo\noperationId: search\n");
        }

        return copy;
    }

    [Fact]
    public void An_unread_agent_is_listed_in_notCompared()
    {
        var old = SeedWithNewUiAgent("new-ui-old", "Answer questions about loans.", "demo_agent.tool.Docs", "demo_agent.tool.Work");
        var @new = SeedWithNewUiAgent("new-ui-new", "Answer questions about loans. Be brief.", "demo_agent.tool.Docs");
        string[] notes =
        [
            "agent 'demo_agent': instructions not compared: neither version has instructions PowerOps can read (the text of a single Custom GPT component, or of configuration.json's segments when the agent has no Custom GPT component)",
            "agent 'demo_agent': 1 component not read as tools, so a change to it is not compared: 1 'Widget'",
            SeedCanvas,
        ];

        foreach (var (a, b, line) in new[] { (old, @new, "removed agentTool demo_agent.tool.Work [risk: removed-component, agent-tool, same-version]"), (@new, old, "added agentTool demo_agent.tool.Work [risk: agent-tool, same-version]") })
        {
            var (code, output, err) = Run("diff", a, b);
            Assert.Equal(1, code); // the McpTool tools are read, the segments are not
            Assert.Contains(line, output);
            Assert.Equal(string.Concat(notes.Select(n => $"note: {n}\n")), err.ReplaceLineEndings("\n"));

            using var json = System.Text.Json.JsonDocument.Parse(Run("diff", a, b, "--format", "json").Out);
            Assert.Single(json.RootElement.GetProperty("changes").EnumerateArray());
            Assert.Equal(notes, json.RootElement.GetProperty("notCompared").EnumerateArray().Select(e => e.GetString()));

            var markdown = Run("diff", a, b, "--format", "markdown").Out;
            Assert.Contains("**Not compared:**\n\n" + string.Concat(notes.Select(n => $"- {n.Replace("_", "\\_")}\n")), markdown);
        }
    }

    private static readonly string NewUi = Path.Combine(Fixtures, "agents", "new-ui");

    private static readonly string Learn = "cr123_loanhelper_abc123.tool.MicrosoftLearnDocsMCP-MicrosoftLearnDocsMCPServer_Liw";

    // The new-UI agent's settings component (type 18) is not compared, so every diff of it says so, once.
    // Neither seed version holds its canvas app's package, so its formulas are not compared (Wave I).
    private const string SeedCanvas = "canvas app 'pops_workitems_2af60' source: neither version holds readable .msapp source, so its formulas are not compared";

    private const string NewUiSettings = "agent 'cr123_loanhelper_abc123': 1 component not read as tools, so a change to it is not compared: 1 'componenttype 18'";

    [Theory]
    [InlineData("v1.zip", "v2.zip")]
    [InlineData("v2.zip", "v1.zip")]
    public void Changed_instructions_of_a_new_ui_agent_exit_one_with_the_risk_and_only_the_settings_note(string from, string to)
    {
        var (code, output, err) = Run("diff", Path.Combine(NewUi, from), Path.Combine(NewUi, to));

        Assert.Equal(1, code);
        Assert.Contains("  changed agent cr123_loanhelper_abc123: instructions changed [risk: agent-instructions, same-version]\n", output.ReplaceLineEndings("\n"));
        Assert.Contains("1 change (0 added, 0 removed, 1 changed)", output);
        Assert.Equal($"note: {NewUiSettings}\n", err.ReplaceLineEndings("\n"));
        using var json = System.Text.Json.JsonDocument.Parse(Run("diff", Path.Combine(NewUi, from), Path.Combine(NewUi, to), "--format", "json").Out);
        Assert.Equal([NewUiSettings], json.RootElement.GetProperty("notCompared").EnumerateArray().Select(e => e.GetString()));
        Assert.Equal(["agent-instructions", "same-version"], json.RootElement.GetProperty("changes")[0].GetProperty("risks").EnumerateArray().Select(e => e.GetString()));
    }

    [Theory]
    [InlineData("v1.zip", "v1-no-learn-tool.zip", "  removed agentTool cr123_loanhelper_abc123.tool.MicrosoftLearnDocsMCP-MicrosoftLearnDocsMCPServer_Liw [risk: removed-component, agent-tool, same-version]\n", "1 change (0 added, 1 removed, 0 changed)")]
    [InlineData("v1-no-learn-tool.zip", "v1.zip", "  added agentTool cr123_loanhelper_abc123.tool.MicrosoftLearnDocsMCP-MicrosoftLearnDocsMCPServer_Liw [risk: agent-tool, same-version]\n", "1 change (1 added, 0 removed, 0 changed)")]
    public void A_removed_or_added_learn_tool_of_a_new_ui_agent_exits_one_with_the_tool_risks_and_only_the_settings_note(string from, string to, string line, string summary)
    {
        var (code, output, err) = Run("diff", Path.Combine(NewUi, from), Path.Combine(NewUi, to));

        Assert.Equal(1, code);
        Assert.Contains(line, output.ReplaceLineEndings("\n"));
        Assert.Contains(summary, output);
        Assert.Equal($"note: {NewUiSettings}\n", err.ReplaceLineEndings("\n"));
        using var json = System.Text.Json.JsonDocument.Parse(Run("diff", Path.Combine(NewUi, from), Path.Combine(NewUi, to), "--format", "json").Out);
        Assert.Equal([NewUiSettings], json.RootElement.GetProperty("notCompared").EnumerateArray().Select(e => e.GetString()));
        var change = Assert.Single(json.RootElement.GetProperty("changes").EnumerateArray());
        Assert.Equal(Learn, change.GetProperty("key").GetString());
    }

    [Fact]
    public void A_changed_mode_of_a_dataverse_tool_is_compared_and_no_tool_is_left_unread()
    {
        var folder = Path.Combine(Fixtures, "agents", "dataverse-tools");
        var copy = Path.Combine(_temp, "dataverse-tools");
        foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(copy, Path.GetRelativePath(folder, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }

        const string Tool = "demo_Helper.action.MicrosoftDataverse-AddNewRow";
        var data = Path.Combine(copy, "botcomponents", Tool, "data");
        File.WriteAllText(data, File.ReadAllText(data).Replace("mode: Invoker", "mode: Maker", StringComparison.Ordinal));

        var (code, output, err) = Run("diff", folder, copy);

        Assert.Equal(1, code);
        Assert.Contains($"  changed agentTool {Tool}: mode: Invoker → Maker [risk: agent-tool, same-version]\n", output.ReplaceLineEndings("\n"));
        // No tool is left unread; the agent's one topic is not compared, and says so.
        const string Topic = "agent 'demo_Helper': 1 component not read as tools, so a change to it is not compared: 1 'AdaptiveDialog'";
        Assert.Equal($"note: {Topic}\n", err.ReplaceLineEndings("\n"));
        using var json = System.Text.Json.JsonDocument.Parse(Run("diff", folder, copy, "--format", "json").Out);
        Assert.Equal([Topic], json.RootElement.GetProperty("notCompared").EnumerateArray().Select(e => e.GetString()));
        Assert.False(json.RootElement.GetProperty("complete").GetBoolean());
    }

    [Fact]
    public void A_new_ui_agent_against_itself_exits_zero_with_only_the_settings_note()
    {
        var (code, output, err) = Run("diff", Path.Combine(NewUi, "v1.zip"), Path.Combine(NewUi, "v1.zip"));

        Assert.Equal(0, code);
        Assert.Contains("no changes in the parts compared; 1 not compared", output);
        Assert.Equal($"note: {NewUiSettings}\n", err.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Agent_instructions_and_tools_exit_one_and_match_the_text_golden()
    {
        var (old, @new) = AgentPair();

        var (code, output, err) = Run("diff", old, @new);

        Assert.Equal(1, code);
        Assert.Equal($"note: {SeedCanvas}\n", err.ReplaceLineEndings("\n"));
        Golden.Verify(output, "diff-agents.txt");
    }

    [Fact]
    public void Agent_diff_json_matches_golden()
    {
        var (old, @new) = AgentPair();

        Golden.Verify(Run("diff", old, @new, "--format", "json").Out, "diff-agents.json");
    }

    [Fact]
    public void Agent_diff_markdown_matches_golden()
    {
        var (old, @new) = AgentPair();

        Golden.Verify(Run("diff", old, @new, "--format", "markdown").Out, "diff-agents.md");
    }

    private string EnvPair(string name, string defaultValue)
    {
        var folder = Path.Combine(_temp, name);
        Directory.CreateDirectory(Path.Combine(folder, "Other"));
        File.WriteAllText(Path.Combine(folder, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest>
              <UniqueName>Demo</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
              <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
            </SolutionManifest></ImportExportXml>
            """);
        var envDir = Path.Combine(folder, "environmentvariabledefinitions", "demo_A");
        Directory.CreateDirectory(envDir);
        File.WriteAllText(
            Path.Combine(envDir, "environmentvariabledefinition.xml"),
            $"""<environmentvariabledefinition schemaname="demo_A"><defaultvalue>{defaultValue}</defaultvalue></environmentvariabledefinition>""");
        return folder;
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    [InlineData("markdown")]
    public void A_changed_default_is_a_word_by_default_and_both_values_show_with_show_values(string format)
    {
        var (old, @new) = (EnvPair("old", "https://m61sentinel-old.example"), EnvPair("new", "https://m61sentinel-new.example"));
        var file = Path.Combine(_temp, "report.out");

        var hidden = Run("diff", old, @new, "--format", format);
        var redact = Run("diff", old, @new, "--format", format, "--redact");
        var shown = Run("diff", old, @new, "--format", format, "--show-values");
        var both = Run("diff", old, @new, "--format", format, "--redact", "--show-values");
        Assert.Equal(1, Run("diff", old, @new, "--format", format, "--out", file).Code);

        Assert.DoesNotContain("m61sentinel", hidden.Out);
        Assert.Contains("defaultValue changed", hidden.Out);
        Assert.Equal(hidden.Out, redact.Out);
        Assert.Equal(hidden.Out, File.ReadAllText(file));
        Assert.Equal("", hidden.Err);
        Assert.Contains("m61sentinel-old", shown.Out);
        Assert.Contains("m61sentinel-new", shown.Out);
        Assert.Equal(shown.Out, both.Out);
    }

    [Fact]
    public void Urls_are_replaced_on_stderr_by_default_and_shown_with_show_values()
    {
        var (code, _, err) = Run("diff", "https://m61sentinel.example/x", V1);

        Assert.Equal(2, code);
        Assert.Contains("path not found: [redacted URL]", err);
        Assert.DoesNotContain("m61sentinel", err);
        Assert.Contains("m61sentinel", Run("diff", "https://m61sentinel.example/x", V1, "--show-values").Err);
    }

    [Fact]
    public void Workflow_modern_flow_type_change_exits_1_and_same_type_exits_0()
    {
        string MakeSol(int modernType)
        {
            var dir = Path.Combine(_temp, $"mft-{modernType}-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(dir, "Other"));
            Directory.CreateDirectory(Path.Combine(dir, "Workflows"));
            File.WriteAllText(Path.Combine(dir, "Other", "Solution.xml"), """
                <ImportExportXml><SolutionManifest>
                  <UniqueName>MftDiff</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
                  <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
                </SolutionManifest></ImportExportXml>
                """);
            File.WriteAllText(Path.Combine(dir, "Other", "Customizations.xml"),
                $"<ImportExportXml><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"F\"><Category>5</Category><ModernFlowType>{modernType}</ModernFlowType><JsonFileName>/Workflows/F.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            File.WriteAllText(Path.Combine(dir, "Workflows", "F.json"), """{"properties":{"definition":{"triggers":{},"actions":{}}}}""");
            return dir;
        }

        var d0a = MakeSol(0);
        var d0b = MakeSol(0);
        var d1 = MakeSol(1);
        var d2 = MakeSol(2);

        Assert.Equal(0, Run("diff", d0a, d0b, "--format", "json").Code);

        var (c01, o01, _) = Run("diff", d0a, d1, "--format", "json");
        Assert.Equal(1, c01);
        Assert.Contains("modernFlowType: 0 \u2192 1", o01, StringComparison.Ordinal);

        var (c02, o02, _) = Run("diff", d0a, d2, "--format", "json");
        Assert.Equal(1, c02);
        Assert.Contains("modernFlowType: 0 \u2192 2", o02, StringComparison.Ordinal);

        var dAbsent = Path.Combine(_temp, $"mft-none-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(dAbsent, "Other"));
        Directory.CreateDirectory(Path.Combine(dAbsent, "Workflows"));
        File.WriteAllText(Path.Combine(dAbsent, "Other", "Solution.xml"), """
            <ImportExportXml><SolutionManifest>
              <UniqueName>MftDiff</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
              <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
            </SolutionManifest></ImportExportXml>
            """);
        File.WriteAllText(Path.Combine(dAbsent, "Other", "Customizations.xml"),
            "<ImportExportXml><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"F\"><Category>5</Category><JsonFileName>/Workflows/F.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
        File.WriteAllText(Path.Combine(dAbsent, "Workflows", "F.json"), """{"properties":{"definition":{"triggers":{},"actions":{}}}}""");
        var (cNone0, oNone0, _) = Run("diff", dAbsent, d0a, "--format", "json");
        Assert.Equal(1, cNone0);
        using var doc = System.Text.Json.JsonDocument.Parse(oNone0);
        Assert.Equal(8, doc.RootElement.GetProperty("schemaVersion").GetInt32());
        Assert.Equal(5, doc.RootElement.GetProperty("canonicalizerVersion").GetInt32());
        var wfChange = Assert.Single(doc.RootElement.GetProperty("changes").EnumerateArray());
        Assert.Equal("modernFlowType: (none) \u2192 0", wfChange.GetProperty("detail").GetString());
        Assert.NotEqual(wfChange.GetProperty("beforeDigest").GetString(), wfChange.GetProperty("afterDigest").GetString());
    }

    [Fact]
    public void Workflow_int_vs_float_literal_changes_diff_with_exit_1()
    {
        string MakeNumSol(string val)
        {
            var dir = Path.Combine(_temp, $"num-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(dir, "Other"));
            Directory.CreateDirectory(Path.Combine(dir, "Workflows"));
            File.WriteAllText(Path.Combine(dir, "Other", "Solution.xml"), """
                <ImportExportXml><SolutionManifest>
                  <UniqueName>NumDiff</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
                  <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
                </SolutionManifest></ImportExportXml>
                """);
            File.WriteAllText(Path.Combine(dir, "Other", "Customizations.xml"),
                "<ImportExportXml><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"F\"><Category>5</Category><JsonFileName>/Workflows/F.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            File.WriteAllText(Path.Combine(dir, "Workflows", "F.json"),
                """{"properties":{"definition":{"triggers":{},"actions":{"N":{"type":"Compose","inputs":__VAL__}}}}}""".Replace("__VAL__", val, StringComparison.Ordinal));
            return dir;
        }

        var dInt = MakeNumSol("2");
        var dFloat = MakeNumSol("2.0");
        var dFloat2 = MakeNumSol("2.00");

        var (c1, o1, _) = Run("diff", dInt, dFloat, "--format", "json");
        Assert.Equal(1, c1);
        using var j1 = System.Text.Json.JsonDocument.Parse(o1);
        var ch = Assert.Single(j1.RootElement.GetProperty("changes").EnumerateArray());
        Assert.Equal("definition changed", ch.GetProperty("detail").GetString());
        Assert.NotEqual(ch.GetProperty("beforeDigest").GetString(), ch.GetProperty("afterDigest").GetString());

        Assert.Equal(0, Run("diff", dFloat, dFloat2, "--format", "json").Code);

        var d3 = MakeNumSol("3");
        var dLongA = MakeNumSol("1.00000000000000000001");
        var dLongB = MakeNumSol("1.0");
        var (cf1, of1, _) = Run("diff", dFloat, d3, "--format", "json");
        var (cf2, of2, _) = Run("diff", dFloat2, d3, "--format", "json");
        Assert.Equal(1, cf1);
        Assert.Equal(1, cf2);
        using var jf1 = System.Text.Json.JsonDocument.Parse(of1);
        using var jf2 = System.Text.Json.JsonDocument.Parse(of2);
        Assert.Equal(
            Assert.Single(jf1.RootElement.GetProperty("changes").EnumerateArray()).GetProperty("beforeDigest").GetString(),
            Assert.Single(jf2.RootElement.GetProperty("changes").EnumerateArray()).GetProperty("beforeDigest").GetString());

        var (cl, ol, _) = Run("diff", dLongA, dLongB, "--format", "json");
        Assert.Equal(1, cl);
        using var jl = System.Text.Json.JsonDocument.Parse(ol);
        var clChange = Assert.Single(jl.RootElement.GetProperty("changes").EnumerateArray());
        Assert.NotEqual(clChange.GetProperty("beforeDigest").GetString(), clChange.GetProperty("afterDigest").GetString());
    }
}