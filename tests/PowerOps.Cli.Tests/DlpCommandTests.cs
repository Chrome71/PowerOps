using System.Diagnostics;
using System.Text.Json.Nodes;

using PowerOps.Core.Output;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class DlpCommandTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");
    private static readonly string DlpFixtures = Path.Combine(Fixtures, "dlp");
    private static readonly string V1 = Path.Combine(Fixtures, "powerops-seed", "v1");
    private static readonly string V2 = Path.Combine(Fixtures, "powerops-seed", "v2");
    private static readonly string FlowLimits = Path.Combine(Fixtures, "flow-limits");
    private static readonly string YamlV1 = Path.Combine(Fixtures, "powerops-seed-yaml", "v1");
    private static readonly string PermittedSnapshot = Path.Combine(DlpFixtures, "complete-permitted.json");
    private static readonly string SplitGroupsSnapshot = Path.Combine(DlpFixtures, "split-groups.json");
    private static readonly string AcpPresentSnapshot = Path.Combine(DlpFixtures, "acp-present.json");
    private static readonly string RepoPrefix = Golden.RepoRoot.Replace('\\', '/').TrimEnd('/') + "/";

    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-dlp-cli-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var o = new StringWriter();
        var e = new StringWriter();
        return (Program.Run(args, o, e), o.ToString().Replace("\r\n", "\n"), e.ToString().Replace("\r\n", "\n"));
    }

    private static (int Code, string Out, string Err) RunChild(
        string workingDirectory,
        IDictionary<string, string?>? extraEnv,
        params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment["DOTNET_NOLOGO"] = "1";
        start.Environment["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1";
        if (extraEnv is not null)
        {
            foreach (var (key, value) in extraEnv)
            {
                if (value is null)
                {
                    start.Environment.Remove(key);
                }
                else
                {
                    start.Environment[key] = value;
                }
            }
        }

        start.ArgumentList.Add(typeof(Program).Assembly.Location);
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var errTask = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output.Replace("\r\n", "\n"), errTask.Result.Replace("\r\n", "\n"));
    }

    private static string Shown(string output) =>
        output
            .Replace(RepoPrefix, "", StringComparison.Ordinal)
            .Replace(Golden.RepoRoot.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, "", StringComparison.Ordinal);

    private static void WriteMinimalSolution(string dir, string uniqueName = "MinimalDlp")
    {
        Directory.CreateDirectory(Path.Combine(dir, "Other"));
        File.WriteAllText(Path.Combine(dir, "Other", "Solution.xml"), $"""
            <ImportExportXml><SolutionManifest><UniqueName>{uniqueName}</UniqueName><Version>1.0.0.0</Version><Managed>0</Managed>
            <Publisher><UniqueName>demopub</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher></SolutionManifest></ImportExportXml>
            """);
    }

    private static string WriteSnapshot(string path, string source, string environmentId = "00000000-0000-0000-0000-000000000001")
    {
        var json = $$"""
            {
              "schemaVersion": 1,
              "capturedAt": "2026-12-01T12:00:00Z",
              "source": "{{source}}",
              "environment": {
                "id": "{{environmentId}}",
                "name": "Contoso Test"
              },
              "enumeration": "complete",
              "advancedConnectorPolicies": "none",
              "policies": []
            }
            """;
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Permitted_text_matches_golden_and_exits_0()
    {
        var (code, output, err) = Run("dlp", V1, "--policies", PermittedSnapshot);

        Assert.Equal(0, code);
        Assert.Equal("", err);
        Golden.Verify(Shown(output), "dlp-permitted.txt");
    }

    [Fact]
    public void Out_writes_the_report_to_the_file_and_refuses_the_snapshot_as_target()
    {
        var target = Path.Combine(_temp, "dlp.json");
        var (code, output, err) = Run("dlp", V1, "--policies", PermittedSnapshot, "--format", "json", "--out", target);
        var (stdoutCode, stdout, _) = Run("dlp", V1, "--policies", PermittedSnapshot, "--format", "json");

        Assert.Equal(0, code);
        Assert.Equal("", output);
        Assert.Equal("", err);
        Assert.Equal(0, stdoutCode);
        Assert.Equal(stdout, File.ReadAllText(target).Replace("\r\n", "\n"));

        var snapshot = Path.Combine(_temp, "snap.json");
        File.Copy(PermittedSnapshot, snapshot);
        var before = File.ReadAllText(snapshot);
        var (refusedCode, refusedOut, refusedErr) = Run("dlp", V1, "--policies", snapshot, "--out", snapshot);

        Assert.Equal(2, refusedCode);
        Assert.Equal("", refusedOut);
        Assert.StartsWith("error: ", refusedErr, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(snapshot));
    }

    [Fact]
    public void Permitted_json_matches_golden_schema_and_exits_0()
    {
        var (code, output, err) = Run("dlp", V1, "--policies", PermittedSnapshot, "--format", "json");

        Assert.Equal(0, code);
        Assert.Equal("", err);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("dlp.schema.json"), JsonNode.Parse(output)!));
        Golden.Verify(Shown(output), "dlp-permitted.json");
    }

    [Fact]
    public void Prohibited_json_matches_golden_schema_and_exits_1()
    {
        var (code, output, err) = Run("dlp", V2, "--policies", SplitGroupsSnapshot, "--format", "json");

        Assert.Equal(1, code);
        Assert.Equal("", err);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("dlp.schema.json"), JsonNode.Parse(output)!));
        Golden.Verify(Shown(output), "dlp-prohibited.json");
    }

    [Fact]
    public void Incomplete_json_matches_golden_schema_and_exits_1()
    {
        var (code, output, err) = Run("dlp", FlowLimits, "--policies", AcpPresentSnapshot, "--format", "json");

        Assert.Equal(1, code);
        Assert.Equal("", err);
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("dlp.schema.json"), JsonNode.Parse(output)!));
        Golden.Verify(Shown(output), "dlp-incomplete.json");
    }

    [Fact]
    public void Fail_on_prohibited_lets_incomplete_exit_0_but_keeps_prohibited_at_1_and_the_verdict_in_the_report()
    {
        var (incompleteCode, incomplete, _) = Run("dlp", FlowLimits, "--policies", AcpPresentSnapshot, "--format", "json", "--fail-on", "prohibited");
        var (prohibitedCode, _, _) = Run("dlp", V2, "--policies", SplitGroupsSnapshot, "--fail-on", "prohibited");
        var (badCode, _, badErr) = Run("dlp", V1, "--policies", PermittedSnapshot, "--fail-on", "permitted");

        Assert.Equal(0, incompleteCode);
        Assert.Equal("incomplete", JsonNode.Parse(incomplete)!["result"]!.GetValue<string>());
        Assert.Equal(1, prohibitedCode);
        Assert.Equal(2, badCode);
        Assert.NotEqual("", badErr);
    }

    [Fact]
    public void Incomplete_text_prints_solutions_resource_reasons_notes_and_summary()
    {
        var (code, output, err) = Run("dlp", FlowLimits, "--policies", AcpPresentSnapshot, "--format", "text");

        Assert.Equal(1, code);
        Assert.Equal("", err);
        Assert.Contains("solution: ", output, StringComparison.Ordinal);
        Assert.Contains(": incomplete (", output, StringComparison.Ordinal);
        Assert.Contains("note: advancedConnectorPolicies is 'present'\n", output, StringComparison.Ordinal);
        Assert.EndsWith("dlp: incomplete for Contoso Test (policies captured 2026-12-01T12:00:00Z)\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Yaml_layout_exits_1_as_incomplete_with_root_folder_path_and_notRead_note()
    {
        var (code, output, err) = Run("dlp", YamlV1, "--policies", PermittedSnapshot, "--format", "json");

        Assert.Equal(1, code);
        Assert.Contains(InventoryReport.YamlNotRead, err, StringComparison.Ordinal);
        var doc = JsonNode.Parse(output)!;
        Assert.Equal("", OutputSchemaTests.Errors(OutputSchemaTests.Load("dlp.schema.json"), doc));
        Assert.Equal("incomplete", doc["result"]!.GetValue<string>());
        Assert.EndsWith("tests/fixtures/powerops-seed-yaml/v1", Shown(doc["solutions"]![0]!["path"]!.GetValue<string>()), StringComparison.Ordinal);
        Assert.Contains(doc["reasons"]!.AsArray().Select(n => n!.GetValue<string>()), r => r.Contains(InventoryReport.YamlNotRead, StringComparison.Ordinal));
    }

    [Fact]
    public void Skipped_symbolic_link_inside_solution_strips_format_chars_before_guid_redaction_identically_on_stdout_and_stderr()
    {
        var solDir = Path.Combine(_temp, "sol");
        var workflowsDir = Path.Combine(solDir, "Workflows");
        WriteMinimalSolution(solDir);
        Directory.CreateDirectory(workflowsDir);
        var target = Path.Combine(_temp, "outside-target.json");
        File.WriteAllText(target, "{}");

        // Zero-width space inside a GUID must be cleaned before GUID redaction on both stdout and stderr.
        var linkPath = Path.Combine(workflowsDir, "flow-11111111-1111-1111-1111-\u200B111111111111.json");
        try
        {
            File.CreateSymbolicLink(linkPath, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Symbolic links are not available here.");
        }

        var (code, output, err) = Run("dlp", solDir, "--policies", PermittedSnapshot);

        Assert.Equal(1, code);
        var expectedNoteLine = "note: " + InventoryReport.Redact(TextReport.Clean(linkPath.Replace('\\', '/'))) + ": a link inside the solution, not followed and not read\n";
        Assert.Contains("[id]", expectedNoteLine, StringComparison.Ordinal);
        Assert.Contains(expectedNoteLine, output, StringComparison.Ordinal);
        Assert.Equal(expectedNoteLine, err);
    }

    [Fact]
    public void Symlinked_solution_directory_is_skipped_by_discovery_and_absent_from_solutions()
    {
        var scanRoot = Path.Combine(_temp, "scan");
        var realSol = Path.Combine(scanRoot, "real");
        WriteMinimalSolution(realSol, "RealSolution");

        var linkedSol = Path.Combine(scanRoot, "linked");
        try
        {
            Directory.CreateSymbolicLink(linkedSol, V1);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Symbolic links are not available here.");
        }

        var (code, output, err) = Run("dlp", scanRoot, "--policies", PermittedSnapshot, "--format", "json");

        Assert.Equal(0, code);
        Assert.Equal("", err);
        var doc = JsonNode.Parse(output)!;
        var sols = doc["solutions"]!.AsArray();
        Assert.Single(sols);
        Assert.Equal("RealSolution", sols[0]!["uniqueName"]!.GetValue<string>());
        Assert.DoesNotContain("linked", sols[0]!["path"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void Default_dot_path_resolves_cwd_when_solution_is_present_and_exits_2_when_absent()
    {
        var (missingCode, missingOut, missingErr) = Run("dlp", "--policies", PermittedSnapshot);

        Assert.Equal(2, missingCode);
        Assert.Equal("", missingOut);
        Assert.StartsWith("error: no solutions found under \".\".", missingErr, StringComparison.Ordinal);

        var (dotCode, dotOut, dotErr) = RunChild(V1, null, "dlp", "--policies", PermittedSnapshot, "--format", "json");

        Assert.Equal(0, dotCode);
        Assert.Equal("", dotErr);
        var doc = JsonNode.Parse(dotOut)!;
        Assert.Equal("permitted", doc["result"]!.GetValue<string>());
        Assert.Equal(".", doc["solutions"]![0]!["path"]!.GetValue<string>());
    }

    [Fact]
    public void Environment_option_matches_case_insensitively_and_trims_whitespace()
    {
        var snap = WriteSnapshot(Path.Combine(_temp, "snap.json"), "Synthetic source", "00000000-0000-0000-0000-00000000abcd");
        var solDir = Path.Combine(_temp, "sol");
        WriteMinimalSolution(solDir);

        var (code, output, err) = Run("dlp", solDir, "--policies", snap, "--environment", " 00000000-0000-0000-0000-00000000ABCD ");

        Assert.Equal(0, code);
        Assert.Equal("", err);
        Assert.Contains("dlp: permitted for Contoso Test", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Usage_errors_return_exit_2_and_empty_stdout()
    {
        var missingPolicy = Path.Combine(_temp, "missing.json");
        var missingSol = Path.Combine(_temp, "missing-sol");
        var emptyDir = Directory.CreateDirectory(Path.Combine(_temp, "empty")).FullName;

        var cases = new[]
        {
            Run("dlp", V1),
            Run("dlp", V1, "--policies", missingPolicy),
            Run("dlp", V1, "--policies", _temp),
            Run("dlp", V1, "--policies", PermittedSnapshot, "--environment", "00000000-0000-0000-0000-000000009999"),
            Run("dlp", V1, "--policies", PermittedSnapshot, "--environment", ""),
            Run("dlp", V1, "--policies", PermittedSnapshot, "--environment", "   "),
            Run("dlp", V1, "--policies", PermittedSnapshot, "--format", "xml"),
            Run("dlp", missingSol, "--policies", PermittedSnapshot),
            Run("dlp", emptyDir, "--policies", PermittedSnapshot),
        };

        foreach (var (code, output, err) in cases)
        {
            Assert.Equal(2, code);
            Assert.Equal("", output);
            Assert.False(string.IsNullOrWhiteSpace(err));
        }
    }

    [Fact]
    public void Corrupt_solution_exits_3_matching_analyze_error()
    {
        var solDir = Path.Combine(_temp, "bad-sol");
        WriteMinimalSolution(solDir);
        Directory.CreateDirectory(Path.Combine(solDir, "Workflows"));
        File.WriteAllText(Path.Combine(solDir, "Workflows", "Flow-AA.json.data.xml"), """
            <Workflow WorkflowId="{AA-11}" Name="BadFlow"><JsonFileName>/Workflows/Flow-AA.json</JsonFileName><Category>5</Category><StateCode>0</StateCode></Workflow>
            """);
        File.WriteAllText(Path.Combine(solDir, "Workflows", "Flow-AA.json"), "[1]");

        var (code, output, err) = Run("dlp", solDir, "--policies", PermittedSnapshot);

        Assert.Equal(3, code);
        Assert.Equal("", output);
        Assert.StartsWith($"error: {solDir}: Workflows/Flow-AA.json: ", err, StringComparison.Ordinal);
        Assert.Equal(Run("analyze", solDir).Err, err);
    }

    [Fact]
    public void Snapshot_errors_never_leak_source_or_raw_fields_even_under_powerops_debug()
    {
        const string sourceSentinel = "secret-admin-note-sentinel";
        const string keySentinel = "secretKeySentinel";
        const string valSentinel = "secretValSentinel";
        var badSnapshot = Path.Combine(_temp, "bad-snapshot.json");
        File.WriteAllText(badSnapshot, $$"""
            {
              "schemaVersion": 1,
              "capturedAt": "2026-12-01T12:00:00Z",
              "source": "{{sourceSentinel}}",
              "environment": { "id": "00000000-0000-0000-0000-000000000001", "name": "Contoso Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "none",
              "policies": [],
              "{{keySentinel}}": "{{valSentinel}}"
            }
            """);

        var (code, output, err) = Run("dlp", V1, "--policies", badSnapshot);
        Assert.Equal(3, code);
        Assert.Equal("", output);
        Assert.StartsWith($"error: {badSnapshot}: ", err, StringComparison.Ordinal);
        Assert.DoesNotContain(sourceSentinel, err, StringComparison.Ordinal);
        Assert.DoesNotContain(keySentinel, err, StringComparison.Ordinal);
        Assert.DoesNotContain(valSentinel, err, StringComparison.Ordinal);

        var (debugCode, debugOut, debugErr) = RunChild(
            _temp,
            new Dictionary<string, string?> { ["POWEROPS_DEBUG"] = "1" },
            "dlp", V1, "--policies", badSnapshot);
        Assert.Equal(3, debugCode);
        Assert.Equal("", debugOut);
        Assert.DoesNotContain(sourceSentinel, debugErr, StringComparison.Ordinal);
        Assert.DoesNotContain(keySentinel, debugErr, StringComparison.Ordinal);
        Assert.DoesNotContain(valSentinel, debugErr, StringComparison.Ordinal);
        Assert.DoesNotContain("JsonException", debugErr, StringComparison.Ordinal);
    }

    [Fact]
    public void Source_is_never_printed_and_stderr_urls_are_redacted()
    {
        const string sourceSentinel = "do-not-print-source-sentinel";
        var snap = WriteSnapshot(Path.Combine(_temp, "source-sentinel.json"), sourceSentinel);

        var (_, textOut, textErr) = Run("dlp", V1, "--policies", snap, "--format", "text");
        var (_, jsonOut, jsonErr) = Run("dlp", V1, "--policies", snap, "--format", "json");
        Assert.DoesNotContain(sourceSentinel, textOut, StringComparison.Ordinal);
        Assert.DoesNotContain(sourceSentinel, textErr, StringComparison.Ordinal);
        Assert.DoesNotContain(sourceSentinel, jsonOut, StringComparison.Ordinal);
        Assert.DoesNotContain(sourceSentinel, jsonErr, StringComparison.Ordinal);

        const string url = "https://contoso.example/secret";
        var (code, _, err) = Run("dlp", url, "--policies", snap);
        Assert.Equal(2, code);
        Assert.Equal($"error: path not found: {Redaction.Placeholder}\n", err);
    }

    [Theory]
    [InlineData("{}", true)]
    [InlineData("""{"properties":null}""", true)]
    [InlineData("""{"properties":{"definition":null}}""", true)]
    [InlineData("""{"properties":{"definition":{"actions":[]}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"S":{"type":"Scope","actions":[]}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"C":{"type":"If","expression":true,"actions":{},"else":[]}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"Sw":{"type":"Switch","expression":1,"cases":[]}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"Sw":{"type":"Switch","expression":1,"cases":{},"default":[]}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"S":{"type":"Scope","actions":{"Bad":null}}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"Empty":{}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"NullType":{"type":null}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"S":{"type":"Scope"}}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{}},"actions":{}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":null}},"actions":{}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"T":{"type":"  "}},"actions":{}}}}""", true)]
    [InlineData("""{"properties":{"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"L":{"type":"Foreach"}}}}}""", true)]
    [InlineData("""{"properties":{"connectionReferences":{},"definition":{"triggers":{"m":{"type":"Recurrence","recurrence":{"frequency":"Day","interval":1}}},"actions":{"c":{"type":"Compose","inputs":1}}}}}""", false)]
    public void Malformed_cloud_flow_in_zip_exits_3_and_names_workflow_member(string clientData, bool expectError)
    {
        var zipPath = Path.Combine(_temp, $"flow-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            static void Add(System.IO.Compression.ZipArchive z, string name, string text)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }

            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>BadFlowZip</UniqueName><LocalizedNames><LocalizedName description=\"BadFlowZip\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents/><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", "<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"Bad\"><JsonFileName>/Workflows/Bad.json</JsonFileName><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            Add(archive, "Workflows/Bad.json", clientData);
        }

        var (code, stdout, stderr) = Run("dlp", zipPath, "--policies", PermittedSnapshot, "--format", "json");
        if (expectError)
        {
            Assert.Equal(3, code);
            Assert.StartsWith($"error: {zipPath}: Workflows/Bad.json:", stderr, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(0, code);
            Assert.Contains("\"result\": \"permitted\"", stdout, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Malformed_action_name_with_url_is_redacted_in_dlp_error()
    {
        var zipPath = Path.Combine(_temp, $"redact-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            static void Add(System.IO.Compression.ZipArchive z, string name, string text)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }

            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>RedactBad</UniqueName><LocalizedNames><LocalizedName description=\"RedactBad\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents/><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", "<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"Bad\"><JsonFileName>/Workflows/Bad.json</JsonFileName><Category>5</Category><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            Add(archive, "Workflows/Bad.json", """{"properties":{"definition":{"triggers":{},"actions":{"https://secret.example/hook":{}}}}}""");
        }

        var (code, _, stderr) = Run("dlp", zipPath, "--policies", PermittedSnapshot, "--format", "json");
        Assert.Equal(3, code);
        Assert.Contains(Redaction.Placeholder, stderr, StringComparison.Ordinal);
        Assert.DoesNotContain("https://secret.example", stderr, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<Category>not-a-number</Category>")]
    [InlineData("<Category/>")]
    [InlineData("<Category>  </Category>")]
    [InlineData("")]
    public void Unreadable_or_missing_workflow_category_with_json_exits_3_in_dlp(string categoryXml)
    {
        var zipPath = Path.Combine(_temp, $"bad-cat-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
        {
            static void Add(System.IO.Compression.ZipArchive z, string name, string text)
            {
                using var w = new StreamWriter(z.CreateEntry(name).Open());
                w.Write(text);
            }

            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>BadCat</UniqueName><LocalizedNames><LocalizedName description=\"BadCat\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents/><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", $"<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"HttpBadCat\"><JsonFileName>/Workflows/Http.json</JsonFileName>{categoryXml}<StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            Add(archive, "Workflows/Http.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Request"}},"actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}""");
        }

        var (code, _, stderr) = Run("dlp", zipPath, "--policies", PermittedSnapshot, "--format", "json");
        Assert.Equal(3, code);
        Assert.Contains("Category", stderr, StringComparison.Ordinal);
    }

    [Fact]
    public void Orphaned_manifest_workflow_with_unreferenced_json_body_yields_incomplete_while_matched_category_zero_stays_permitted()
    {
        static void Add(System.IO.Compression.ZipArchive z, string name, string text)
        {
            using var w = new StreamWriter(z.CreateEntry(name).Open());
            w.Write(text);
        }

        var orphanZip = Path.Combine(_temp, $"orphan-wf-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(orphanZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>OrphanWf</UniqueName><LocalizedNames><LocalizedName description=\"OrphanWf\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", "<ImportExportXml><Entities/><Roles/><Workflows/></ImportExportXml>");
            Add(archive, "Workflows/Http.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Request"}},"actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}""");
        }

        var (code, stdout, _) = Run("dlp", orphanZip, "--policies", PermittedSnapshot, "--format", "json");
        Assert.Equal(1, code);
        using var doc = System.Text.Json.JsonDocument.Parse(stdout);
        Assert.Equal("incomplete", doc.RootElement.GetProperty("result").GetString());
        Assert.Contains(doc.RootElement.GetProperty("reasons").EnumerateArray().Select(e => e.GetString() ?? ""), r => r.Contains("declared in the solution manifest has no workflow metadata", StringComparison.Ordinal));

        var matchedCat0Zip = Path.Combine(_temp, $"matched-cat0-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(matchedCat0Zip, System.IO.Compression.ZipArchiveMode.Create))
        {
            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>MatchedCat0</UniqueName><LocalizedNames><LocalizedName description=\"MatchedCat0\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", "<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"ClassicProcess\"><Category>0</Category></Workflow></Workflows></ImportExportXml>");
        }

        var (c0Code, c0Out, _) = Run("dlp", matchedCat0Zip, "--policies", PermittedSnapshot, "--format", "json");
        Assert.Equal(0, c0Code);
        using var c0Doc = System.Text.Json.JsonDocument.Parse(c0Out);
        Assert.Equal("permitted", c0Doc.RootElement.GetProperty("result").GetString());

        foreach (var extraXml in new[] { "", "<ModernFlowType>1</ModernFlowType>" })
        {
            var incompleteZip = Path.Combine(_temp, $"incomplete-row-{Guid.NewGuid():N}.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(incompleteZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>IncompleteRow</UniqueName><LocalizedNames><LocalizedName description=\"IncompleteRow\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
                Add(archive, "customizations.xml", $"<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"NoCatRow\">{extraXml}<StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
                Add(archive, "Workflows/Http.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Request"}},"actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}""");
            }

            var (iCode, iOut, _) = Run("dlp", incompleteZip, "--policies", PermittedSnapshot, "--format", "json");
            Assert.Equal(1, iCode);
            using var iDoc = System.Text.Json.JsonDocument.Parse(iOut);
            Assert.Equal("incomplete", iDoc.RootElement.GetProperty("result").GetString());
            Assert.Contains(iDoc.RootElement.GetProperty("reasons").EnumerateArray().Select(e => e.GetString() ?? ""), r => r.Contains("its Category is absent", StringComparison.Ordinal));
        }

        foreach (var dupCats in new[] { "<Category>0</Category><Category>5</Category>", "<Category>5</Category><Category>0</Category>" })
        {
            var dupZip = Path.Combine(_temp, $"dup-cat-{Guid.NewGuid():N}.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(dupZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>DupCat</UniqueName><LocalizedNames><LocalizedName description=\"DupCat\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
                Add(archive, "customizations.xml", $"<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"DupCatWf\">{dupCats}<JsonFileName>/Workflows/Http.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
                Add(archive, "Workflows/Http.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Request"}},"actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}""");
            }

            var (dCode, _, dErr) = Run("dlp", dupZip, "--policies", PermittedSnapshot, "--format", "json");
            Assert.Equal(3, dCode);
            Assert.Contains("Category", dErr, StringComparison.Ordinal);
        }

        foreach (var order in new[] { (0, 5), (5, 0) })
        {
            var twoContainersZip = Path.Combine(_temp, $"dup-wfs-{Guid.NewGuid():N}.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(twoContainersZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>DupWfs</UniqueName><LocalizedNames><LocalizedName description=\"DupWfs\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
                Add(archive, "customizations.xml", $"<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"W1\"><Category>{order.Item1}</Category><JsonFileName>/Workflows/Http.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"W1\"><Category>{order.Item2}</Category><JsonFileName>/Workflows/Http.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
                Add(archive, "Workflows/Http.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Request"}},"actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}""");
            }

            var (cCode, _, cErr) = Run("dlp", twoContainersZip, "--policies", PermittedSnapshot, "--format", "json");
            Assert.Equal(3, cCode);
            Assert.Contains("multiple Workflows elements", cErr, StringComparison.Ordinal);
        }

        var badSwitchZip = Path.Combine(_temp, $"bad-switch-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(badSwitchZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>BadSw</UniqueName><LocalizedNames><LocalizedName description=\"BadSw\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", "<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"SwWf\"><Category>5</Category><JsonFileName>/Workflows/Sw.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            Add(archive, "Workflows/Sw.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Recurrence"}},"actions":{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":1,"Http":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}}}}""");
        }

        var (sCode, _, sErr) = Run("dlp", badSwitchZip, "--policies", PermittedSnapshot, "--format", "json");
        Assert.Equal(3, sCode);
        Assert.Contains("actions", sErr, StringComparison.Ordinal);

        var badElseZip = Path.Combine(_temp, $"bad-else-{Guid.NewGuid():N}.zip");
        using (var archive = System.IO.Compression.ZipFile.Open(badElseZip, System.IO.Compression.ZipArchiveMode.Create))
        {
            Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>BadElse</UniqueName><LocalizedNames><LocalizedName description=\"BadElse\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
            Add(archive, "customizations.xml", "<ImportExportXml><Entities/><Roles/><Workflows><Workflow WorkflowId=\"{11111111-1111-1111-1111-111111111111}\" Name=\"ElseWf\"><Category>5</Category><JsonFileName>/Workflows/Else.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
            Add(archive, "Workflows/Else.json", """{"properties":{"definition":{"triggers":{"manual":{"type":"Recurrence"}},"actions":{"C":{"type":"If","expression":false,"actions":{},"else":{"Http":{"type":"Http","inputs":{"method":"GET","uri":"https://example.com"}}}}}}}}""");
        }

        var (eCode, _, eErr) = Run("dlp", badElseZip, "--policies", PermittedSnapshot, "--format", "json");
        Assert.Equal(3, eCode);
        Assert.Contains("actions", eErr, StringComparison.Ordinal);

        var splitPolicy = Path.Combine(_temp, $"split-policy-{Guid.NewGuid():N}.json");
        File.WriteAllText(splitPolicy, """
            {
              "schemaVersion": 1,
              "capturedAt": "2026-12-01T12:00:00Z",
              "source": "Synthetic",
              "environment": { "id": "00000000-0000-0000-0000-000000000001", "name": "Test" },
              "enumeration": "complete",
              "advancedConnectorPolicies": "none",
              "policies": [{
                "name": "Split",
                "scope": "all-environments",
                "environments": [],
                "defaultGroup": "non-business",
                "business": ["shared_teams"],
                "nonBusiness": [],
                "blocked": [],
                "unsupported": []
              }]
            }
            """);
        const string teamsFirst = "<connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_teams</connectorid></connectionreference><connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_sharepointonline</connectorid></connectionreference>";
        const string spFirst = "<connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_sharepointonline</connectorid></connectionreference><connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/shared_teams</connectorid></connectionreference>";
        foreach (var refsXml in new[] { teamsFirst, spFirst })
        {
            var dupRefZip = Path.Combine(_temp, $"dup-connref-{Guid.NewGuid():N}.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(dupRefZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>DupRef</UniqueName><LocalizedNames><LocalizedName description=\"DupRef\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
                Add(archive, "customizations.xml", $"<ImportExportXml><Entities/><Roles/><connectionreferences>{refsXml}</connectionreferences><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"W\"><Category>5</Category><JsonFileName>/Workflows/W.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
                Add(archive, "Workflows/W.json", """{"properties":{"connectionReferences":{"shared_teams":{"connection":{"connectionReferenceLogicalName":"demo_ref"},"api":{"name":"shared_teams"}}},"definition":{"triggers":{"m":{"type":"Recurrence"}},"actions":{"C":{"type":"Compose","inputs":1}}}}}""");
            }

            var (crCode, _, crErr) = Run("dlp", dupRefZip, "--policies", splitPolicy, "--format", "json");
            Assert.Equal(3, crCode);
            Assert.Contains("demo_ref", crErr, StringComparison.Ordinal);
        }

        // Single-mapping controls hold deterministic Business=permitted vs NonBusiness+Business=prohibited.
        foreach (var (connId, expCode) in new[] { ("shared_teams", 0), ("shared_sharepointonline", 1) })
        {
            var ctrlZip = Path.Combine(_temp, $"ctrl-connref-{Guid.NewGuid():N}.zip");
            using (var archive = System.IO.Compression.ZipFile.Open(ctrlZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                Add(archive, "solution.xml", "<ImportExportXml version=\"9.2.0.0\"><SolutionManifest><UniqueName>CtrlRef</UniqueName><LocalizedNames><LocalizedName description=\"CtrlRef\" languagecode=\"1033\"/></LocalizedNames><Version>1.0.0.0</Version><Managed>0</Managed><Publisher><UniqueName>pub</UniqueName><LocalizedNames><LocalizedName description=\"pub\" languagecode=\"1033\"/></LocalizedNames><CustomizationPrefix>p</CustomizationPrefix></Publisher><RootComponents><RootComponent type=\"29\" id=\"{11111111-1111-1111-1111-111111111111}\" behavior=\"0\"/></RootComponents><MissingDependencies/></SolutionManifest></ImportExportXml>");
                Add(archive, "customizations.xml", $"<ImportExportXml><Entities/><Roles/><connectionreferences><connectionreference connectionreferencelogicalname=\"demo_ref\"><connectorid>/providers/Microsoft.PowerApps/apis/{connId}</connectorid></connectionreference></connectionreferences><Workflows><Workflow WorkflowId=\"{{11111111-1111-1111-1111-111111111111}}\" Name=\"W\"><Category>5</Category><JsonFileName>/Workflows/W.json</JsonFileName><StateCode>1</StateCode></Workflow></Workflows></ImportExportXml>");
                Add(archive, "Workflows/W.json", """{"properties":{"connectionReferences":{"shared_teams":{"connection":{"connectionReferenceLogicalName":"demo_ref"},"api":{"name":"shared_teams"}}},"definition":{"triggers":{"m":{"type":"Recurrence"}},"actions":{"C":{"type":"Compose","inputs":1}}}}}""");
            }

            Assert.Equal(expCode, Run("dlp", ctrlZip, "--policies", splitPolicy, "--format", "json").Code);
        }
    }
}