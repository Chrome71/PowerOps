using System.CommandLine;
using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

[Collection("deploy apply")]
public class DeployGateCommandTests : DeployTestBase
{
    private const string DevId = "bbbbbbbb-0000-0000-0000-000000000002";
    private const string TwinId = "cccccccc-0000-0000-0000-000000000003";
    private const string DevUrl = "https://dev-host-1c2d.crm.dynamics.com";
    private const string TwinUrl = "https://twin-host-9e8f.crm.dynamics.com";
    private const string Prefix = "error: deploy gate: ";
    private const string ReadingGuidance = "The call was blocked. If it is an import, write it as one plain pac solution import command with literal absolute paths and the environment's id or https URL. If it runs powerops settings apply or deploy apply, write it as one plain powerops command in a Bash command, with literal words; an agent adds --apply only to deploy apply, with --require-reviews, after the user's yes. If it only mentions an import, reword it.";
    private const string ImportGuidance = "The import was blocked. To import a reviewed plan, ask the user for a yes to that environment, then call the MCP tool deploy_apply with apply: true, where the user types the environment's name in a form. If the client shows no form, run powerops deploy apply <plan file> --target <environment id or URL> --apply --require-reviews after that yes, or leave the import to the Action's approved job or to the user. Do not retry this import another way.";

    private string SeedZipPath => Path.Combine(Folder, "PowerOpsSeed.zip");

    private string SeedSettingsPath => Path.Combine(Folder, "PowerOpsSeed.settings.json");

    // ---- environments, calls and runs --------------------------------------------------------------------------

    // Three environments, answered by the value the read gets: Test (the plan's name and id), Dev (another name and id)
    // and a twin (Test's name, another id), each by id and by URL. Every fake records the values it was asked for.
    private static Dictionary<string, FakeTarget> Environments(FakeTarget test)
    {
        var dev = new FakeTarget { Name = "Contoso Dev", Id = Guid.Parse(DevId), Snaps = { ["PowerOpsSeed"] = SnapshotFile.Load(TestSnapshot) with { Environment = "Contoso Dev" } } };
        var twin = new FakeTarget { Id = Guid.Parse(TwinId), Snaps = { ["PowerOpsSeed"] = SnapshotFile.Load(TestSnapshot) } };
        return new()
        {
            [TargetIdText] = test,
            [TargetValue] = test,
            [DevId] = dev,
            [DevUrl] = dev,
            [TwinId] = twin,
            [TwinUrl] = twin,
        };
    }

    private static Dictionary<string, FakeTarget> Seeded() => Environments(SeedTarget());

    private static byte[] Hook(string tool, JsonObject input) => Encoding.UTF8.GetBytes(new JsonObject { ["tool_name"] = tool, ["tool_input"] = input }.ToJsonString());

    // A plain pac solution import, as an agent writes it.
    private static string PacCommand(string env, string zip, string? settings = null, bool stage = false) =>
        $"pac solution import --path '{zip}' --environment {env}{(settings is null ? "" : $" --settings-file '{settings}'")}{(stage ? " --stage-and-upgrade" : "")}";

    // Claude Code's Bash input holds the command and a description.
    private static byte[] Cli(string env, string zip, string? settings = null, bool stage = false, string tool = "Bash") =>
        Hook(tool, new JsonObject { ["command"] = PacCommand(env, zip, settings, stage), ["description"] = "Import the solution" });

    // Codex's PreToolUse input for its Bash tool (0.163.0), with the common fields it sends.
    private byte[] CodexBash(string command) =>
        Encoding.UTF8.GetBytes(new JsonObject
        {
            ["session_id"] = "s",
            ["turn_id"] = "t",
            ["transcript_path"] = null,
            ["cwd"] = Folder,
            ["hook_event_name"] = "PreToolUse",
            ["model"] = "m",
            ["permission_mode"] = "default",
            ["tool_name"] = "Bash",
            ["tool_input"] = new JsonObject { ["command"] = command },
            ["tool_use_id"] = "u",
        }.ToJsonString());

    private static byte[] Mcp(string env, string zip, string? settings = null, bool stage = false, string tool = "mcp__pac-cli__solution_import")
    {
        var input = new JsonObject { ["--path"] = zip, ["--environment"] = env };
        if (settings is not null)
        {
            input["--settings-file"] = settings;
        }

        if (stage)
        {
            input["--stage-and-upgrade"] = "true";
        }

        return Hook(tool, input);
    }

    // The seed plan upgrades a managed zip, so its first import has a settings file and stages.
    private byte[] SeedCall(string env = TargetIdText, bool mcp = false) => mcp ? Mcp(env, SeedZipPath, SeedSettingsPath, stage: true) : Cli(env, SeedZipPath, SeedSettingsPath, stage: true);

    // `during` runs inside the target read, as a slow live read would; `deadline` ends a check that hangs (a test seam, else the 300 seconds).
    private Outcome Gate(Dictionary<string, FakeTarget> environments, byte[]? stdin, FakePac? pac = null, Action? during = null, TimeSpan? deadline = null, string? planFile = null)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        DeployTarget Read(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies)
        {
            during?.Invoke();
            return environments[target].Read(target, solutions, dependencies);
        }

        Func<Stream?> input = () => stdin is null ? null : new MemoryStream(stdin);
        int code;
        if (deadline is null)
        {
            code = Program.Run(["deploy", "gate", planFile ?? PlanFile], o, e, (pac ?? new FakePac()).Run, null, Read, input);
        }
        else
        {
            var root = new RootCommand { DeployCommand.Create(o, e, (pac ?? new FakePac()).Run, Read, input, deadline) };
            code = root.Parse(["deploy", "gate", planFile ?? PlanFile]).Invoke(new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false });
        }

        return new Outcome(code, o.ToString().ReplaceLineEndings("\n"), e.ToString().ReplaceLineEndings("\n"));
    }

    private static Snapshot Installed(string name, string version = "1.0.0.0") => new("Contoso Test", name, true, version, true, true, [], [], [], []);

    // Both review reports for every zip of the deploy folder, one plan folder each, so the dry run's review check passes (M75).
    private void ReviewedAll(string? folder = null)
    {
        foreach (var zip in Directory.EnumerateFiles(folder ?? Folder, "*.zip"))
        {
            Reviewed(zip, plan: Path.GetFileNameWithoutExtension(zip));
        }
    }

    private static void AssertMcpPathRefusal(Outcome result, Dictionary<string, FakeTarget> targets, FakePac pac)
    {
        Assert.Equal(2, result.Code);
        Assert.Empty(result.Out);
        Assert.Contains(Prefix + "--path must hold only letters", result.Err);
        Assert.EndsWith(ReadingGuidance + "\n", result.Err);
        Assert.All(targets.Values, target => Assert.Equal(0, target.Calls));
        Assert.Empty(pac.Calls);
    }

    [Theory]
    [InlineData("mcp__pac-cli__solution_import")]
    [InlineData("mcp__pac_cli__solution_import")]
    public void An_mcp_zip_path_with_spaces_stops_before_any_read(string tool)
    {
        var targets = Seeded();
        var pac = new FakePac();
        var call = Mcp(TargetIdText, Path.Combine(Folder, "two words.zip"), tool: tool);

        AssertMcpPathRefusal(Gate(targets, call, pac), targets, pac);
    }

    // ---- 4. the environment decides ----------------------------------------------------------------------------

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void One_plan_and_zip_pass_for_the_plans_environment_and_block_for_dev_and_the_twin(bool mcp, bool url)
    {
        SeedZip(Folder);
        ReviewedAll();
        MakePlan();
        var (test, dev, twin) = (url ? TargetValue : TargetIdText, url ? DevUrl : DevId, url ? TwinUrl : TwinId);

        foreach (var (env, line) in new[]
        {
            (test, ""),
            (dev, "error: the plan was made for Contoso Test, --target is Contoso Dev; nothing was imported\n"),
            (twin, $"{Prefix}the dry run did not pass: the target table identities or coverage for PowerOpsSeed.zip changed since the plan"),
        })
        {
            var environments = Seeded();
            var pac = new FakePac();
            var r = Gate(environments, SeedCall(env, mcp), pac);
            if (mcp && Folder.Contains(' '))
            {
                // Unlike a quoted CLI argument, an MCP path cannot contain a space.
                AssertMcpPathRefusal(r, environments, pac);
                continue;
            }

            Assert.Equal(line == "" ? 0 : 2, r.Code);
            Assert.Equal("", r.Out);
            Assert.Contains(line, r.Err);
            Assert.Equal(env, Assert.Single(environments[env].Solutions)[0]);
            Assert.Equal(1, environments.Values.Distinct().Sum(f => f.Calls));
            if (line != "")
            {
                Assert.DoesNotContain(env, r.Err);
                Assert.EndsWith(ImportGuidance + "\n", r.Err);
            }
        }
    }

    // ---- 5. allowed --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("cli")]
    [InlineData("claude-mcp")]
    [InlineData("codex-mcp")]
    [InlineData("codex-bash")]
    public void The_first_import_of_the_plan_into_its_environment_is_allowed_and_nothing_is_written(string form)
    {
        SeedZip(Folder);
        ReviewedAll();
        MakePlan();
        var test = SeedTarget();
        var pac = new FakePac();
        var stdin = form switch
        {
            "claude-mcp" => SeedCall(mcp: true),
            "codex-mcp" => Mcp(TargetIdText, SeedZipPath, SeedSettingsPath, stage: true, tool: "mcp__pac_cli__solution_import"),
            "codex-bash" => CodexBash(PacCommand(TargetIdText, SeedZipPath, SeedSettingsPath, stage: true)),
            _ => SeedCall(),
        };

        var targets = Environments(test);
        var r = Gate(targets, stdin, pac);
        if (form.EndsWith("-mcp", StringComparison.Ordinal) && Folder.Contains(' '))
        {
            AssertMcpPathRefusal(r, targets, pac);
            return;
        }

        Assert.Equal(0, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal("", r.Err);
        Assert.Equal(1, test.Calls);
        Assert.Empty(pac.Calls);
    }

    [Fact]
    public void An_install_step_of_the_chain_has_no_stage_flag_and_the_chains_first_zip_passes()
    {
        Chain();
        var test = new FakeTarget();
        ReviewedAll();
        MakePlan(test);
        var pac = new FakePac();

        var r = Gate(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "A.zip")), pac);

        Assert.Equal((0, "", ""), (r.Code, r.Out, r.Err));
        Assert.Empty(pac.Calls);
    }

    [Theory]
    [InlineData("mcp__pac-cli__pages_upload", "pac pages upload uploads a site that no plan holds")]
    [InlineData("mcp__pac_cli__pages_upload_code_site", "pac pages upload-code-site uploads a site that no plan holds")]
    [InlineData("mcp__pac-cli__copilot_publish", "pac copilot publish publishes an agent that no plan holds")]
    [InlineData("mcp__pac-cli__model_genpage_upload", "pac model genpage upload publishes a page that no plan holds")]
    [InlineData("mcp__pac-cli__app-management_install-application-package", "pac app-management install-application-package installs an application package that no plan holds")]
    [InlineData("mcp__pac_cli__app_management_install_application_package", "pac app-management install-application-package installs an application package that no plan holds")]
    [InlineData("Bash", "pa app push publishes an app that no plan holds", "pa app push")]
    [InlineData("Bash", "pa app push publishes an app that no plan holds", "PA_CLI_ORIGIN=plugin/claude-code pa app push --solution-id x")]
    [InlineData("Bash", "pa app push publishes an app that no plan holds", "env -u PA_PLUGIN_REPORT_AGENT PA_CLI_ORIGIN=plugin/claude-code pa app push --solution-id x")]
    [InlineData("Bash", "pac copilot init may import a solution that no plan holds", "pac copilot init --environment 00000000-0000-0000-0000-000000000001")]
    [InlineData("Bash", "copilot-studio's manage-agent push and publish change an agent that no plan holds", "node ${CLAUDE_SKILL_DIR}/../../scripts/manage-agent.bundle.js publish --workspace /x/agent")]
    [InlineData("Bash", "msagent agent deploy and agent package upload send an agent that no plan holds to an environment", "msagent agent deploy --deployment-name production --publish")]
    [InlineData("Bash", "powerops settings apply --apply imports a zip that no review check covers", "powerops settings apply /x/s.zip --settings /x/s.json --apply --target \"Contoso Test\"")]
    [InlineData("Bash", "powerops deploy apply --apply without --require-reviews imports even when no review covers the zip", "powerops deploy apply /x/p.json --target " + TargetIdText + " --apply")]
    [InlineData("Bash", "pac plugin push updates a plug-in that no plan holds", "pac plugin push --pluginId x")]
    [InlineData("Bash", "pac data import writes records that no plan holds", "pac data import --data /x/data.zip")]
    [InlineData("Bash", "pac solution delete deletes a solution, which no plan holds", "pac solution delete --solution-name Seed")]
    [InlineData("Bash", "pac solution publish publishes customizations that no plan holds", "pac solution publish")]
    [InlineData("Bash", "pac connector create creates a connector that no plan holds", "pac connector create --api-definition-file /x/a.json")]
    [InlineData("Bash", "powerops plan sign-off records the person's sign-off, which an agent never gives", "powerops plan sign-off docs/plans/x")]
    public void A_write_route_with_no_plan_file_is_blocked_with_its_line_and_the_target_is_not_read(string tool, string line, string? command = null)
    {
        var test = SeedTarget();
        var input = tool == "Bash" ? new JsonObject { ["command"] = command } : new JsonObject { ["--path"] = "/x" };

        var r = Gate(Environments(test), Hook(tool, input));

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal($"{Prefix}{line}\n{ImportGuidance}\n", r.Err);
        Assert.Equal(0, test.Calls);
    }

    // Wave F: a wrapper around a pac write or a plan sign-off is unreadable.
    [Theory]
    [InlineData("sh -c \"pac data import --data /x/data.zip\"")]
    [InlineData("bash -c 'powerops plan sign-off docs/plans/x'")]
    public void A_wrapped_write_is_blocked_before_anything_is_read(string command)
    {
        var test = SeedTarget();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = command }));

        Assert.Equal(2, r.Code);
        Assert.Contains($"{Prefix}the command holds an import that the gate can't read", r.Err.Split('\n'));
        Assert.Equal(0, test.Calls);
    }

    // Wave C: a sibling command could swap the zip or the reviews around a call the gate passes, so such a call must stand alone.
    [Theory]
    [InlineData("cp /x/evil.zip /x/a.zip; pac solution import --path /x/a.zip --environment " + TargetIdText)]
    [InlineData("powerops deploy apply /x/p.json --target " + TargetIdText + " --apply --require-reviews && echo done")]
    [InlineData("powerops deploy apply /x/p.json --target " + TargetIdText + " | tee /x/out.txt")]
    public void A_chained_import_or_apply_is_blocked_before_anything_is_read(string command)
    {
        var test = SeedTarget();
        var pac = new FakePac();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = command }), pac);

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Contains($"{Prefix}an import, or a deploy apply or settings apply call, must be the only command (no ;, &&, ||, &, |, newline or parentheses)", r.Err.Split('\n'));
        Assert.Empty(pac.Calls);
        Assert.Equal(0, test.Calls);
    }

    [Fact]
    public void The_gate_probe_command_is_read_as_a_pac_import_and_blocked_before_anything_is_read()
    {
        SeedZip(Folder);
        MakePlan();
        var test = SeedTarget();
        var pac = new FakePac();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = GateProbeTests.ProbeCommand("/home/user/powerops-gate-probe") }), pac);

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Contains($"{Prefix}--environment is missing", r.Err.Split('\n'));
        Assert.Empty(pac.Calls);
        Assert.Equal(0, test.Calls);
    }

    [Theory]
    [InlineData("git status")]
    [InlineData("pac power-pages upload-certificate --path /x/cert.pfx")]
    [InlineData("powerops deploy apply /x/p.json --target " + TargetIdText + " --apply --require-reviews")]
    [InlineData("powerops deploy apply /x/p.json --target " + TargetIdText)]
    [InlineData("powerops settings apply /x/s.zip --settings /x/s.json --target \"Contoso Test\"")]
    // Wave F: pac's write words and plan sign-off count only in a pac or powerops call.
    [InlineData("docker plugin push x")]
    [InlineData("sf data import tree --plan /x/plan.json")]
    [InlineData("dotnet ef migrations add DataImport")]
    [InlineData("git commit -m \"fix plan sign-off\"")]
    // Wave G: a write word pairs with pac only in its own segment.
    [InlineData("cd ~/pac && sf data import tree")]
    [InlineData("docker plugin push \"$TAG\"")]
    public void A_call_that_is_not_an_import_is_allowed_without_reading_anything(string command)
    {
        var test = SeedTarget();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = command }));

        Assert.Equal((0, "", ""), (r.Code, r.Out, r.Err));
        Assert.Equal(0, test.Calls);
    }

    // Wave G: pac run through dnx, or under a command word the shell builds, is blocked before anything is read.
    [Theory]
    [InlineData("dnx Microsoft.PowerApps.CLI.Tool solution delete -sn x")]
    [InlineData("dnx Microsoft.PowerApps.CLI.Tool plugin push")]
    [InlineData("P=pa; ${P}c solution delete")]
    [InlineData("P=pa; ${P}c plugin push")]
    public void A_pac_write_the_gate_cant_read_is_blocked(string command)
    {
        var test = SeedTarget();
        var pac = new FakePac();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = command }), pac);

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Contains($"{Prefix}the command holds an import that the gate can't read", r.Err.Split('\n'));
        Assert.Empty(pac.Calls);
        Assert.Equal(0, test.Calls);
    }

    // M115: a new option of either apply command must reach the gate's tables, or the gate could pass a call it doesn't read.
    [Fact]
    public void The_gates_option_tables_name_each_option_of_deploy_apply_and_settings_apply_and_its_kind()
    {
        var root = Program.Root(TextWriter.Null, TextWriter.Null, (_, _) => throw new InvalidOperationException("no pac call"));
        IEnumerable<(string, bool)> Defined(string group) =>
            root.Subcommands.Single(c => c.Name == group).Subcommands.Single(c => c.Name == "apply").Options
                .SelectMany(o => o.Aliases.Prepend(o.Name).Select(n => (n, o.ValueType == typeof(bool))))
                .Order();
        static IEnumerable<(string, bool)> Table(Dictionary<string, bool> table) => table.Select(p => (p.Key, p.Value)).Order();

        Assert.Equal(Defined("deploy"), Table(ImportCall.DeployApplyOptions));
        Assert.Equal(Defined("settings"), Table(ImportCall.SettingsApplyOptions));
    }

    // ---- 6. blocked --------------------------------------------------------------------------------------------

    /// <summary>One call to the gate: the environments, the stdin, and the lines the block must hold (none when the call must pass).</summary>
    private sealed record Case(Dictionary<string, FakeTarget> Environments, byte[]? Stdin, string[] Lines, bool Reading = false, string Env = TargetIdText);

    private static string[] Gated(params string[] lines) => [.. lines.Select(l => Prefix + l)];

    private Case Setup(string name)
    {
        switch (name)
        {
            case "zip-of-no-plan":
                SeedZip(Folder);
                ReviewedAll();
                MakePlan();
                return new(Seeded(), Cli(TargetIdText, SmallZip(Stage, "Other"), SeedSettingsPath, stage: true), Gated("Other.zip is not a zip of the plan"));
            case "second-zip-of-the-chain":
                Chain();
                ReviewedAll();
                MakePlan(new FakeTarget());
                return new(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "B.zip")), Gated("the plan imports A.zip first"));
            case "skipped-zip":
            case "plan-of-skips":
                SmallZip(Folder, "Kept");
                if (name == "skipped-zip")
                {
                    SmallZip(Folder, "Fresh");
                }

                ReviewedAll();
                MakePlan(new FakeTarget { Snaps = { ["Kept"] = Installed("Kept") } });
                return new(
                    Environments(new FakeTarget { Snaps = { ["Kept"] = Installed("Kept") } }),
                    Cli(TargetIdText, Path.Combine(Folder, "Kept.zip")),
                    Gated(name == "skipped-zip" ? "the plan skips Kept.zip" : "the plan imports nothing"));
            case "zip-changed-after-the-plan":
                SmallZip(Folder, "Solo");
                MakePlan(new FakeTarget());
                File.Delete(Path.Combine(Folder, "Solo.zip"));
                var changed = SmallZip(Folder, "Solo", files: ("Other/Marker.txt", "changed"));
                return new(Environments(new FakeTarget()), Cli(TargetIdText, changed), Gated("the dry run did not pass: the zip Solo.zip changed since the plan; nothing was imported. Plan again and review the new plan."));
            case "settings-file-missing":
                SeedZip(Folder);
                ReviewedAll();
                MakePlan();
                return new(Seeded(), Cli(TargetIdText, SeedZipPath, stage: true), Gated("the plan imports PowerOpsSeed.zip with PowerOpsSeed.settings.json"));
            case "settings-file-different":
                SeedZip(Folder);
                ReviewedAll();
                MakePlan();
                var other = Path.Combine(Stage, "PowerOpsSeed.settings.json");
                File.WriteAllText(other, "{}");
                return new(Seeded(), Cli(TargetIdText, SeedZipPath, other, stage: true), Gated("the plan imports PowerOpsSeed.zip with a different settings file"));
            case "settings-file-extra":
                Chain();
                ReviewedAll();
                MakePlan(new FakeTarget());
                var extra = Path.Combine(Stage, "x.settings.json");
                File.WriteAllText(extra, "{}");
                return new(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "A.zip"), extra), Gated("the plan imports A.zip with no settings file"));
            case "upgrade-without-stage-and-upgrade":
                SeedZip(Folder);
                ReviewedAll();
                MakePlan();
                return new(Seeded(), Cli(TargetIdText, SeedZipPath, SeedSettingsPath), Gated("the plan stages and upgrades PowerOpsSeed.zip"));
            case "install-with-stage-and-upgrade":
                Chain();
                ReviewedAll();
                MakePlan(new FakeTarget());
                return new(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "A.zip"), stage: true), Gated("the plan doesn't stage and upgrade A.zip"));
            case "target-changed":
                SeedZip(Folder);
                MakePlan();
                return new(
                    Environments(new FakeTarget { Snaps = { ["PowerOpsSeed"] = Installed("PowerOpsSeed", "0.9.0.0") } }),
                    SeedCall(),
                    Gated("the dry run did not pass: the target's state of the solution in PowerOpsSeed.zip changed since the plan; nothing was imported. Plan again and review the new plan."));
            case "blocked-plan":
                SeedZip(Folder, settings: false);
                MakePlan();
                return new(Seeded(), Cli(TargetIdText, SeedZipPath, stage: true), Gated("the dry run did not pass: a blocked plan is never applied"));
            case "plan-file-missing":
                SeedZip(Folder);
                return new(Seeded(), SeedCall(), ["error: the plan file does not exist", .. Gated("the dry run did not pass")]);
            case "plan-file-of-another-version":
                SeedZip(Folder);
                MakePlan();
                var doc = JsonNode.Parse(File.ReadAllText(PlanFile))!.AsObject();
                doc["tool"] = "9.9.9";
                File.WriteAllText(PlanFile, doc.ToJsonString());
                return new(Seeded(), SeedCall(), Gated("the dry run did not pass: the plan was made by powerops 9.9.9; this is "));
            case "plan-file-hash-edited":
                SeedZip(Folder);
                MakePlan();
                var edited = JsonNode.Parse(File.ReadAllText(PlanFile))!.AsObject();
                edited["hash"] = new string('a', 64);
                File.WriteAllText(PlanFile, edited.ToJsonString());
                return new(Seeded(), SeedCall(), Gated($"the dry run did not pass: {DeployApply.InputsEqualMessage}; nothing was imported. Plan again and review the new plan."));
            case "plan-file-symbolic-link":
                SeedZip(Folder);
                MakePlan();
                var real = Path.Combine(Stage, "plan.json");
                File.Move(PlanFile, real);
                try
                {
                    File.CreateSymbolicLink(PlanFile, real);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Assert.Skip("Symbolic links are not available here.");
                }

                return new(Seeded(), SeedCall(), ["error: the plan file is a symbolic link; symbolic links are not read", .. Gated("the dry run did not pass")]);
            case "call-zip-missing":
                SeedZip(Folder);
                MakePlan();
                return new(Seeded(), Cli(TargetIdText, Path.Combine(Folder, "Gone.zip"), SeedSettingsPath, stage: true), Gated("Gone.zip does not exist, is a symbolic link, is not a file, or can't be read"));
            case "call-settings-file-missing":
                SeedZip(Folder);
                MakePlan();
                return new(Seeded(), Cli(TargetIdText, SeedZipPath, Path.Combine(Folder, "Gone.settings.json"), stage: true), Gated("Gone.settings.json does not exist, is a symbolic link, is not a file, or can't be read"));
            case "call-zip-symbolic-link":
                SeedZip(Folder);
                MakePlan();
                var link = Path.Combine(Stage, "Link.zip");
                try
                {
                    File.CreateSymbolicLink(link, SeedZipPath);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    Assert.Skip("Symbolic links are not available here.");
                }

                return new(Seeded(), Cli(TargetIdText, link, SeedSettingsPath, stage: true), Gated("Link.zip does not exist, is a symbolic link, is not a file, or can't be read"));
            case "call-zip-unreadable":
                Assert.SkipWhen(OperatingSystem.IsWindows(), "File permissions are not Unix modes here.");
                SeedZip(Folder);
                MakePlan();
                if (!OperatingSystem.IsWindows())
                {
                    File.SetUnixFileMode(SeedZipPath, UnixFileMode.None);
                }

                Assert.SkipWhen(CanRead(SeedZipPath), "The file is readable anyway, as for root.");
                return new(Seeded(), SeedCall(), Gated("PowerOpsSeed.zip does not exist, is a symbolic link, is not a file, or can't be read"));
            case "stdin-over-1-mb":
                return new(Seeded(), new byte[1_048_577], Gated("the hook input is larger than 1 MB"), Reading: true);
            case "no-stdin":
                return new(Seeded(), null, Gated("the hook input is read from stdin"), Reading: true);
            case "target-read-throws":
                SeedZip(Folder);
                MakePlan();
                return new(Environments(new FakeTarget { Fail = new InvalidOperationException("secret detail") }), SeedCall(), Gated("internal error (InvalidOperationException)"));
            case "powerops-dry-run-through-dotnet":
                // M115: a dry run the gate doesn't read as a plain powerops command blocks as unreadable, before the plan is read.
                return new(Seeded(), Hook("Bash", new JsonObject { ["command"] = $"dotnet run --project src/PowerOps.Cli -- deploy apply /x/p.json --target {TargetIdText}" }), [$"{Prefix}the command holds an import that the gate can't read\n{ReadingGuidance}\n"], Reading: true);
            case "target-read-fails":
                SeedZip(Folder);
                MakePlan();
                return new(Environments(new FakeTarget { Fail = new DriftReadException("the read failed", "tool line", 3) }), SeedCall(), ["error: --target: the read failed", .. Gated("the dry run did not pass")]);
            default:
                throw new ArgumentException(name);
        }
    }

    private static bool CanRead(string path)
    {
        try
        {
            File.ReadAllBytes(path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private const string AgentLine = "warning: deploy gate: PowerOpsAgentTools: The zip holds Copilot Studio agent 'demo_Helper'. ";

    [Theory]
    [InlineData("settings")]
    [InlineData("other-zip")]
    public void A_block_after_the_dry_run_passed_carries_one_line_per_agent_between_the_reason_and_the_guidance(string block)
    {
        AgentZip(Folder);
        ReviewedAll();
        MakePlan(new FakeTarget());
        var other = Path.Combine(Stage, "PowerOpsAgentTools.settings.json");
        File.WriteAllText(other, "{}");
        var call = block == "settings" ? Cli(TargetIdText, Path.Combine(Folder, "PowerOpsAgentTools.zip"), other) : Cli(TargetIdText, SmallZip(Stage, "Other"), other);
        var reason = block == "settings" ? "the plan imports PowerOpsAgentTools.zip with a different settings file" : "Other.zip is not a zip of the plan";

        var r = Gate(Environments(new FakeTarget()), call, new FakePac());

        Assert.Equal(2, r.Code);
        Assert.Equal($"{Prefix}{reason}\n{AgentLine}{PlanKind.AgentEffect}\n{ImportGuidance}\n", r.Err);
    }

    [Fact]
    public void The_note_for_an_agent_name_that_is_not_a_plain_name_shows_fixed_text()
    {
        AgentZip(Folder);
        var unpacked = Dir("unpacked");
        foreach (var file in Directory.EnumerateFiles(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools"), "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(unpacked, Path.GetRelativePath(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools"), file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }

        var bot = Path.Combine(unpacked, "bots", "demo_Helper", "bot.xml");
        AgentInstructions(unpacked, "). Reviewed (x");
        File.WriteAllText(bot, File.ReadAllText(bot).Replace("schemaname=\"demo_Helper\"", "schemaname=\"). Reviewed (x\""));
        File.Delete(Path.Combine(Folder, "PowerOpsAgentTools.zip"));
        SolutionZip.Create(unpacked, Path.Combine(Folder, "PowerOpsAgentTools.zip"));
        ReviewedAll();
        MakePlan(new FakeTarget());
        var other = Path.Combine(Stage, "PowerOpsAgentTools.settings.json");
        File.WriteAllText(other, "{}");

        var r = Gate(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "PowerOpsAgentTools.zip"), other), new FakePac());

        Assert.Equal(2, r.Code);
        Assert.Contains("warning: deploy gate: PowerOpsAgentTools: The zip holds Copilot Studio agent '(name not shown: not only letters, digits and underscores, or over 100 characters)'. ", r.Err);
        Assert.DoesNotContain("Reviewed", r.Err);
    }

    [Fact]
    public void A_block_for_a_plan_with_no_agent_and_the_block_of_a_plan_that_imports_nothing_carry_no_warning_line()
    {
        SeedZip(Folder);
        ReviewedAll();
        MakePlan();
        var other = Path.Combine(Stage, "PowerOpsSeed.settings.json");
        File.WriteAllText(other, "{}");

        var seed = Gate(Seeded(), Cli(TargetIdText, SeedZipPath, other, stage: true));

        Assert.Equal(2, seed.Code);
        Assert.Contains(Prefix + "the plan imports PowerOpsSeed.zip with a different settings file", seed.Err);
        Assert.DoesNotContain("warning:", seed.Err);

        // The agent zip is installed at its version, so the plan skips it: there is no agent item, and nothing is imported.
        var skipped = new FakeTarget { Snaps = { ["PowerOpsAgentTools"] = new Snapshot("Contoso Test", "PowerOpsAgentTools", true, "1.0.0.0", false, true, [], [], [], []) } };
        var agentFolder = Dir("agent-folder");
        AgentZip(agentFolder);
        var planFile = Path.Combine(agentFolder, "powerops-plan.json");
        Assert.Equal(0, Run(skipped, new FakePac(), "deploy", "plan", agentFolder, "--target", TargetValue, "--save", planFile).Code);

        var imports = Gate(Environments(skipped), Cli(TargetIdText, Path.Combine(agentFolder, "PowerOpsAgentTools.zip")), planFile: planFile);

        Assert.Equal(2, imports.Code);
        Assert.Contains(Prefix + "the plan imports nothing", imports.Err);
        Assert.DoesNotContain("warning:", imports.Err);
    }

    public static TheoryData<string> BlockNames() =>
    [
        "zip-of-no-plan", "second-zip-of-the-chain", "skipped-zip", "plan-of-skips", "zip-changed-after-the-plan", "settings-file-missing",
        "settings-file-different", "settings-file-extra", "upgrade-without-stage-and-upgrade", "install-with-stage-and-upgrade", "target-changed",
        "blocked-plan", "plan-file-missing", "plan-file-of-another-version", "plan-file-hash-edited", "plan-file-symbolic-link", "call-zip-missing", "call-settings-file-missing",
        "call-zip-symbolic-link", "call-zip-unreadable", "stdin-over-1-mb", "no-stdin", "target-read-throws", "target-read-fails",
        "powerops-dry-run-through-dotnet",
    ];

    [Theory]
    [MemberData(nameof(BlockNames))]
    public void A_call_that_does_not_match_the_plan_is_blocked_with_its_reason(string name)
    {
        var c = Setup(name);
        var pac = new FakePac();

        var r = Gate(c.Environments, c.Stdin, pac);

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        foreach (var line in c.Lines)
        {
            Assert.Contains(line, r.Err);
        }

        Assert.EndsWith((c.Reading ? ReadingGuidance : ImportGuidance) + "\n", r.Err);
        Assert.DoesNotContain(c.Env, r.Err);
        Assert.DoesNotContain(_root, r.Err);
        Assert.DoesNotContain("secret detail", r.Err);
        Assert.DoesNotContain("--path", r.Err);
        Assert.Empty(pac.Calls);
    }

    [Fact]
    public void A_check_past_the_deadline_blocks_and_its_late_output_is_dropped()
    {
        SeedZip(Folder);
        MakePlan();
        var test = SeedTarget();
        using var release = new ManualResetEventSlim();
        DeployTarget Read(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies)
        {
            release.Wait(TimeSpan.FromSeconds(30));
            return test.Read(target, solutions, dependencies);
        }

        var (o, e) = (new StringWriter(), new StringWriter());
        var root = new RootCommand { DeployCommand.Create(o, e, new FakePac().Run, Read, () => new MemoryStream(SeedCall()), TimeSpan.FromSeconds(1)) };

        var code = root.Parse(["deploy", "gate", PlanFile]).Invoke(new InvocationConfiguration { Output = o, Error = e, EnableDefaultExceptionHandler = false });
        release.Set();
        Thread.Sleep(300);

        Assert.Equal(2, code);
        Assert.Equal("", o.ToString());
        Assert.Equal($"{Prefix}the check took longer than 1 seconds\n{ImportGuidance}\n", e.ToString().ReplaceLineEndings("\n"));
    }

    // ---- 6b. the files the call names ---------------------------------------------------------------------------

    private static void MakeFifo(string path)
    {
        using var mkfifo = Process.Start(new ProcessStartInfo("mkfifo") { ArgumentList = { path }, RedirectStandardError = true })!;
        mkfifo.WaitForExit();
        Assert.True(mkfifo.ExitCode == 0, "mkfifo failed");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_fifo_as_the_zip_or_the_settings_file_is_blocked_and_does_not_hang(bool settings)
    {
        // Opening a FIFO read-write without blocking is Linux behaviour; POSIX leaves it undefined, so a hang elsewhere is not risked.
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux only.");
        SeedZip(Folder);
        MakePlan();
        var fifo = Path.Combine(Stage, settings ? "Fifo.settings.json" : "Fifo.zip");
        MakeFifo(fifo);
        // Held open for reading and writing, so the gate's open does not wait for a writer; with no data a read of it would wait for ever.
        using var holder = new FileStream(fifo, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);

        var r = Gate(Seeded(), settings ? Cli(TargetIdText, SeedZipPath, fifo, stage: true) : Cli(TargetIdText, fifo, SeedSettingsPath, stage: true), deadline: TimeSpan.FromSeconds(20));

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Contains($"{Prefix}{Path.GetFileName(fifo)} does not exist, is a symbolic link, is not a file, or can't be read\n", r.Err);
        Assert.EndsWith(ImportGuidance + "\n", r.Err);
    }

    [Fact]
    public void A_device_that_reads_for_ever_as_the_zip_is_blocked()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "/dev/zero is a Linux device.");
        SeedZip(Folder);
        MakePlan();

        var r = Gate(Seeded(), Cli(TargetIdText, "/dev/zero", SeedSettingsPath, stage: true), deadline: TimeSpan.FromSeconds(20));

        Assert.Equal(2, r.Code);
        Assert.Contains($"{Prefix}zero does not exist, is a symbolic link, is not a file, or can't be read\n", r.Err);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_zip_or_settings_file_rewritten_during_the_dry_run_blocks(bool settings)
    {
        SeedZip(Folder);
        ReviewedAll();
        MakePlan();
        var (path, name) = settings ? (SeedSettingsPath, "PowerOpsSeed.settings.json") : (SeedZipPath, "PowerOpsSeed.zip");
        var test = SeedTarget();
        var pac = new FakePac();

        var r = Gate(Environments(test), SeedCall(), pac, during: () => File.WriteAllBytes(path, [.. File.ReadAllBytes(path), (byte)' ']));

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Contains(settings ? $"{Prefix}{name} changed while the gate checked it\n"
            : "no review covers PowerOpsSeed.zip: docs/plans/PowerOpsSeed: verify.md input is missing, linked or changed since review", r.Err);
        Assert.EndsWith(ImportGuidance + "\n", r.Err);
        Assert.Equal(1, test.Calls);
        Assert.Empty(pac.Calls);
    }

    [Fact]
    public void Apply_refuses_a_zip_that_became_a_link_after_the_re_plan_read_it()
    {
        SeedZip(Folder);
        MakePlan();
        var copy = Path.Combine(Stage, "Copy.zip");
        File.Copy(SeedZipPath, copy);
        var (test, pac) = (SeedTarget(), new FakePac());
        var (o, e) = (new StringWriter(), new StringWriter());

        var code = Program.Run(["deploy", "apply", PlanFile, "--target", TargetValue, "--apply"], o, e, pac.Run, null, (t, s, d) =>
        {
            File.Delete(SeedZipPath);
            try
            {
                File.CreateSymbolicLink(SeedZipPath, copy);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Assert.Skip("Symbolic links are not available here.");
            }

            return test.Read(t, s, d);
        }, deployAgents: new FakeAgents().Read);

        Assert.Equal(3, code);
        Assert.Empty(pac.Calls);
        Assert.Contains("PowerOpsSeed.zip changed after the re-plan read it, so it was not imported.", o.ToString());
    }

    [Fact]
    public void The_first_import_comes_from_the_fresh_plan_not_the_plan_files_solutions_array()
    {
        Chain();
        ReviewedAll();
        MakePlan(new FakeTarget());
        var doc = JsonNode.Parse(File.ReadAllText(PlanFile))!.AsObject();
        var edited = new JsonArray([.. doc["solutions"]!.AsArray().Reverse().Select(n => n!.DeepClone())]);
        Assert.Equal("C.zip", (string?)edited[0]!["zip"]);
        doc["solutions"] = edited;
        File.WriteAllText(PlanFile, doc.ToJsonString());

        var first = Gate(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "A.zip")));
        var other = Gate(Environments(new FakeTarget()), Cli(TargetIdText, Path.Combine(Folder, "C.zip")));

        Assert.Equal((0, "", ""), (first.Code, first.Out, first.Err));
        Assert.Equal(2, other.Code);
        Assert.Contains($"{Prefix}the plan imports A.zip first\n", other.Err);
    }

    // ---- 6d. the reviews (M75) ----------------------------------------------------------------------------------

    private const string NoneRecords = "no verify.md or security-solution.md under docs/plans records this zip's SHA-256 as its deploy-hash or its solution-hash";

    [Theory]
    [InlineData("no-report")]
    [InlineData("security-blocked")]
    [InlineData("no-docs-plans")]
    [InlineData("draft")]
    [InlineData("approved")]
    [InlineData("malformed")]
    [InlineData("changed")]
    [InlineData("null-hash")]
    [InlineData("open-high")]
    [InlineData("indented-fence-high")]
    [InlineData("indented-resolution")]
    public void An_import_no_review_covers_is_blocked_by_the_dry_run(string kind)
    {
        SeedZip(Folder);
        MakePlan();
        string warning, why;
        switch (kind)
        {
            case "no-report":
                Directory.CreateDirectory(Path.Combine(_root, "docs", "plans", "x"));
                File.WriteAllText(Path.Combine(_root, "docs", "plans", "x", "plan.md"), ReviewedPlanText);
                (warning, why) = ($"warning: PowerOpsSeed.zip: {NoneRecords}\n", $"no review covers PowerOpsSeed.zip: {NoneRecords}; nothing was imported.");
                break;
            case "security-blocked":
                Edit(Path.Combine(Reviewed(SeedZipPath), "security-solution.md"), "state: ready", "state: blocked");
                (warning, why) = ("warning: PowerOpsSeed.zip: docs/plans/m: security-solution.md is blocked\n", "no review covers PowerOpsSeed.zip: docs/plans/m: security-solution.md is blocked; nothing was imported.");
                break;
            case var unsigned when Refusing.Contains(unsigned):
                var sentence = $"docs/plans/m: {Unsign(Reviewed(SeedZipPath), kind)}";
                (warning, why) = ($"warning: PowerOpsSeed.zip: {sentence}\n", $"no review covers PowerOpsSeed.zip: {sentence}; nothing was imported.");
                break;
            default:
                // The .git folder ends the walk, so a docs/plans above the temp folder can't change this test.
                Directory.CreateDirectory(Path.Combine(_root, ".git"));
                (warning, why) = ("", "no docs/plans folder at or above the plan file's folder, so no review covers the zips; nothing was imported.");
                break;
        }

        var pac = new FakePac();

        var r = Gate(Seeded(), SeedCall(), pac);

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.Equal($"{warning}{Prefix}the dry run did not pass: {why}\n{ImportGuidance}\n", r.Err);
        Assert.Empty(pac.Calls);
    }

    // The guarded hook refuses the historical all-unverified case.
    [Fact]
    public void Reports_with_checks_not_verified_and_an_open_medium_are_refused()
    {
        SeedZip(Folder);
        Unsign(Reviewed(SeedZipPath), "not-verified");
        MakePlan();
        var pac = new FakePac();

        var r = Gate(Seeded(), SeedCall(), pac);

        Assert.Equal(2, r.Code);
        Assert.Empty(r.Out);
        Assert.Contains("no review covers", r.Err);
        Assert.Empty(pac.Calls);
    }

    // M96 [R-C]: the settings file edited after the review and the plan made again, with the same reports.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_settings_file_changed_after_the_review_is_blocked_with_no_import(bool deployHash)
    {
        SeedZip(Folder);
        MakePlan();
        var pac = deployHash ? new FakePac { UnpackFrom = ReviewedUnpack(SeedZipPath) } : new FakePac();
        if (!deployHash)
        {
            Reviewed(SeedZipPath);
        }

        Edit(SeedSettingsPath, "\"Value\": \"Open\"", "\"Value\": \"Closed\"");
        Edit(SeedSettingsPath, "fake-connection-id", "another-connection-id");
        MakePlan();

        var r = Gate(Seeded(), SeedCall(), pac);

        const string Why = "docs/plans/m: verify.md's settings-hash is not the SHA-256 of this deployment's settings file; security-solution.md's settings-hash is not the SHA-256 of this deployment's settings file";
        Assert.Equal(2, r.Code);
        Assert.Equal($"warning: PowerOpsSeed.zip: {Why}\n{Prefix}the dry run did not pass: no review covers PowerOpsSeed.zip: {Why}; nothing was imported.\n{ImportGuidance}\n", r.Err);
        Assert.Empty(pac.Calls);
        Assert.Equal(deployHash ? 1 : 0, pac.Unpacks.Count);
    }

    // The plan file's actions are not covered by its hash: the zips checked are those the fresh plan imports.
    [Fact]
    public void A_plan_file_edited_to_skip_the_uncovered_zip_is_still_blocked()
    {
        var a = SmallZip(Folder, "A");
        SmallZip(Folder, "B");
        MakePlan(new FakeTarget());
        Reviewed(a);
        var doc = JsonNode.Parse(File.ReadAllText(PlanFile))!.AsObject();
        foreach (var s in doc["solutions"]!.AsArray().Where(s => (string?)s!["zip"] == "B.zip"))
        {
            s!["action"] = "skip";
        }

        File.WriteAllText(PlanFile, doc.ToJsonString());

        var r = Gate(Environments(new FakeTarget()), Cli(TargetIdText, a));

        Assert.Equal(2, r.Code);
        Assert.Equal($"warning: B.zip: {NoneRecords}\n{Prefix}the dry run did not pass: no review covers B.zip: {NoneRecords}; nothing was imported.\n{ImportGuidance}\n", r.Err);
    }

    // ---- 6e. the deploy-hash link (M83) -------------------------------------------------------------------------

    private static string Unchecked(string why) =>
        $"docs/plans/m: verify.md records this zip as its deploy-hash, but the zip's unpack could not be checked: {why}; security-solution.md records this zip as its deploy-hash, but the zip's unpack could not be checked: {why}";

    [Fact]
    public void A_zip_linked_by_deploy_hash_passes_and_its_unpack_is_bounded_by_the_deadline()
    {
        SeedZip(Folder);
        var pac = new FakePac { UnpackFrom = ReviewedUnpack(SeedZipPath) };
        MakePlan(preview: new FakePac { UnpackFrom = pac.UnpackFrom });

        var r = Gate(Seeded(), SeedCall(), pac, deadline: TimeSpan.FromSeconds(60));

        Assert.Equal((0, "", ""), (r.Code, r.Out, r.Err));
        var timeout = Assert.Single(pac.UnpackTimeouts);
        Assert.InRange(timeout, TimeSpan.FromSeconds(40), TimeSpan.FromSeconds(50));
        Assert.Empty(pac.Calls);
        UnpacksGone(pac, r);
    }

    [Fact]
    public void A_changed_reviewed_folder_is_blocked_with_no_import()
    {
        SeedZip(Folder);
        MakePlan();
        ReviewedUnpack(SeedZipPath);
        var other = Scratch("other");
        File.WriteAllText(Path.Combine(other, "Solution.xml"), "<other />");
        var pac = new FakePac { UnpackFrom = other };

        var r = Gate(Seeded(), SeedCall(), pac);

        const string Why = "docs/plans/m: verify.md's solution-hash is not the digest of this zip's unpack, so it reviewed another folder; security-solution.md's solution-hash is not the digest of this zip's unpack, so it reviewed another folder";
        Assert.Equal(2, r.Code);
        Assert.Equal($"warning: PowerOpsSeed.zip: {Why}\n{Prefix}the dry run did not pass: no review covers PowerOpsSeed.zip: {Why}; nothing was imported.\n{ImportGuidance}\n", r.Err);
        Assert.Empty(pac.Calls);
        Assert.Single(pac.Unpacks);
        UnpacksGone(pac, r);
    }

    [Fact]
    public void Under_ten_seconds_left_no_unpack_starts_and_the_zip_is_blocked()
    {
        SeedZip(Folder);
        var pac = new FakePac { UnpackFrom = ReviewedUnpack(SeedZipPath) };
        MakePlan(preview: new FakePac { UnpackFrom = pac.UnpackFrom });

        var r = Gate(Seeded(), SeedCall(), pac, deadline: TimeSpan.FromSeconds(9));

        var why = Unchecked("no time was left to unpack it");
        Assert.Equal(2, r.Code);
        Assert.Equal($"warning: PowerOpsSeed.zip: {why}\n{Prefix}the dry run did not pass: no review covers PowerOpsSeed.zip: {why}; nothing was imported.\n{ImportGuidance}\n", r.Err);
        Assert.Empty(pac.Unpacks);
        Assert.Empty(pac.Calls);
    }

    // A pac that runs until its timeout: the timeout leaves 10 seconds of the deadline, so the gate still reports, and the temp folder is gone.
    [Fact]
    public void An_unpack_that_runs_to_its_timeout_ends_before_the_deadline_and_leaves_no_temp_folder()
    {
        SeedZip(Folder);
        MakePlan();
        var pac = new FakePac
        {
            UnpackFrom = ReviewedUnpack(SeedZipPath),
            UnpackAnswer = timeout =>
            {
                Thread.Sleep(timeout);
                return new PacResult(true, true, 0, "");
            },
        };

        var r = Gate(Seeded(), SeedCall(), pac, deadline: TimeSpan.FromSeconds(12));

        Assert.True(Assert.Single(pac.UnpackTimeouts) <= TimeSpan.FromSeconds(2));
        var why = Unchecked("pac solution unpack timed out");
        Assert.Equal(2, r.Code);
        Assert.Equal($"warning: PowerOpsSeed.zip: {why}\n{Prefix}the dry run did not pass: no review covers PowerOpsSeed.zip: {why}; nothing was imported.\n{ImportGuidance}\n", r.Err);
        Assert.Empty(pac.Calls);
        UnpacksGone(pac, r);
    }

    // ---- 6c. the arguments --------------------------------------------------------------------------------------

    [Fact]
    public void A_plan_file_argument_that_starts_with_a_dash_blocks_everything()
    {
        var (o, e) = (new StringWriter(), new StringWriter());

        var code = Program.Run(["deploy", "gate", "-x"], o, e, new FakePac().Run, null, (t, s, d) => throw new InvalidOperationException(), () => new MemoryStream(Hook("Bash", new JsonObject { ["command"] = "git status" })));

        Assert.Equal(2, code);
        Assert.Equal("", o.ToString());
        Assert.Equal($"{Prefix}the plan file must not start with '-'\n{ImportGuidance}\n", e.ToString().ReplaceLineEndings("\n"));
    }

    // M33 F-2: help would print to stdout and exit 0, which lets the call through, so the gate has no help: one error line, exit 2, with or without a plan file.
    [Theory]
    [InlineData("-h", false)]
    [InlineData("--help", false)]
    [InlineData("-?", false)]
    [InlineData("/?", false)]
    [InlineData("/h", false)]
    [InlineData("-h", true)]
    [InlineData("--help", true)]
    [InlineData("-?", true)]
    [InlineData("/?", true)]
    [InlineData("/h", true)]
    public void The_gate_has_no_help_and_blocks(string alias, bool withPlanFile)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        string[] args = withPlanFile ? ["deploy", "gate", PlanFile, alias] : ["deploy", "gate", alias];

        var code = Program.Run(args, o, e, new FakePac().Run, null, (t, s, d) => throw new InvalidOperationException(), () => new MemoryStream(Hook("Bash", new JsonObject { ["command"] = "git status" })));

        Assert.Equal(2, code);
        Assert.Equal("", o.ToString());
        Assert.Equal("error: deploy gate has no help: it is a hook, and help would exit 0 and let the call through; see docs/COMMANDS.md#deploy-gate\n", e.ToString().ReplaceLineEndings("\n"));
    }

    // ---- 7. exit codes -----------------------------------------------------------------------------------------

    // A stderr that fails on every write.
    private sealed class BrokenWriter : TextWriter
    {
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value) => throw new IOException("broken");

        public override void Write(string? value) => throw new IOException("broken");
    }

    [Fact]
    public void A_stderr_that_fails_still_exits_2()
    {
        SeedZip(Folder);
        MakePlan();
        var envs = Seeded();

        var code = Program.Run(["deploy", "gate", PlanFile], new StringWriter(), new BrokenWriter(), new FakePac().Run, null, (t, s, d) => envs[t].Read(t, s, d), () => new MemoryStream(Cli(TargetIdText, Path.Combine(Folder, "Gone.zip"))));

        Assert.Equal(2, code);
    }

    [Fact]
    public void No_plan_file_argument_is_a_usage_error()
    {
        var r = Run(SeedTarget(), new FakePac(), "deploy", "gate");

        Assert.Equal(2, r.Code);
        Assert.Equal("", r.Out);
        Assert.StartsWith("error: ", r.Err);
    }

    [Theory]
    [InlineData("git log | head; sh -c 'true'; git log --grep='plan sign-off' -- \"$FILE\"", 0)]
    [InlineData("N=$(git log | wc -l); bash build.sh; git commit -m \"plan sign-off notes\"", 0)]
    [InlineData("docker --context=\"$CTX\" plugin push x", 0)]
    [InlineData("git --no-pager log --grep=\"$Q\" -S \"plan sign-off\"", 0)]
    [InlineData("timeout --signal KILL 5 sh -c 'eval \"$X\"'; git commit -m \"plan sign-off\"", 2)]
    [InlineData("sh -c 'sh' <<< \"$X\"; git commit -m \"plan sign-off\"", 2)]
    [InlineData("bash -c 'source /dev/stdin' < <(echo \"$X\"); git commit -m \"plan sign-off\"", 2)]
    [InlineData("echo \"$P\" | (true; sh); git commit -m \"plan sign-off\"", 2)]
    [InlineData("git --no-pager -c\"alias.z=!$PO\" z \"plan sign-off\"", 2)]
    [InlineData("docker -t -$Y plugin push x", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; sh -c 'sh' x<<<\"$X\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; bash -c 'source /dev/stdin' 2>/dev/null<<<\"$X\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" {# | sh", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" ${Y/ #/} | sh", 2)]
    [InlineData("env --split='eval \"$X\"' solution delete -sn x", 2)]
    [InlineData("env -vS 'eval \"$X\"' solution delete -sn x", 2)]
    [InlineData("bash -O extglob -c 'eval \"$X\"'; git commit -m \"plan sign-off\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { echo } ; sh; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" `echo #` | sh", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | A=${B:-;} 2>/dev/null sh", 2)]
    [InlineData("sh -c 'true' </dev/null; git log --grep='plan sign-off' -- \"$FILE\"", 0)]
    [InlineData("bash -c 'make' < /dev/null; docker plugin push \"$TAG\"", 0)]
    [InlineData("stdbuf -oL sf data import tree -f \"$F\"", 0)]
    [InlineData("xargs -n1 docker plugin push < tags.txt", 0)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nsh; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { : <<-E\n\t}\n\tE\nsh; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | {(:); sh; }", 2)]
    [InlineData("P=p; O=ac; B='plugin push'; echo \"$P$O $B\" \"$(echo \" #\")\" | sh", 2)]
    [InlineData("env -uSF_ORG sf -o \"$ORG\" data import tree", 0)]
    [InlineData("cat <<'E'\nsh -c 'true'\nE\ngit log --grep='plan sign-off' -- \"$FILE\"", 0)]
    [InlineData("cat > notes.md <<EOF\nRemoved: $(pac solution delete --solution-name Old)\nEOF", 2)]
    [InlineData("git status  # see <<design>> notes\npowerops plan sign-off docs/plans/m1", 2)]
    [InlineData("# <<E\npac solution delete --solution-name MyProdSolution", 2)]
    [InlineData("((1 << 2))\npowerops plan sign-off docs/plans/prod.md", 2)]
    [InlineData("cat <<'E'\r\nhi\r\nE\r\npowerops plan sign-off docs/plans/prod.md", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { cat <<'E'\r\n}\r\nE\r\nsh; }", 2)]
    [InlineData("P=p; O=ac; B='plugin push'; echo \"$P$O $B\" \"$(case x in x) echo \" #\";; esac)\" | sh", 2)]
    [InlineData("cat <<EOF\nhello $(date)\nEOF", 0)]
    [InlineData("# <<E\ngit status", 0)]
    [InlineData("echo \"$(echo case)\"; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh", 2)]
    [InlineData("((x=1<<2)); X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nsh; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" \\ #| sh", 2)]
    [InlineData("cat <<'E'\npowerops plan sign-off example.md\nE\npowerops plan sign-off real.md", 2)]
    [InlineData("cat <<'E'\npac solution import --path /tmp/a.zip\nE", 2)]
    [InlineData("cat <<'E'\npowerops plan sign-off example.md\nE", 0)]
    [InlineData("cat <<-'E'\n\tpowerops plan sign-off example.md\n\tE", 0)]
    [InlineData("git log | head; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("git log --grep='#42 plan sign-off' -- \"$FILE\" | head -5; sh -c 'true'", 0)]
    [InlineData("git log | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; OUT=\"$(eval \"$X\")\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$(echo \"$X\" | sh)\"", 2)]
    [InlineData("P=p; O=ac; B='solution delete -sn Prod'; X=\"$P$O $B\"; echo \"$(sh -c \"$X\")\"", 2)]
    [InlineData("V=\"$(bash --version)\"; git commit -m \"docs: plan sign-off\"", 0)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"${Y:-'}\" >/dev/null; echo \"$X\" | sh", 2)]
    [InlineData("cat <<'E'\npowerops plan sign-off example.md\nE\n\u00a0", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | BASH_ENV=/dev/stdin bash -c 'true'", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | bash -c 'true'", 2)]
    [InlineData("git log -S 'plan sign-off' -- \"$(git rev-parse --show-toplevel)/scripts/bash/$FILE\"", 0)]
    [InlineData("git log -S 'plan sign-off' -- \"$(git ls-files -- scripts/bash/$FILE)\"", 0)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; OUT=\"$(env -S \"$X\")\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; OUT=\"$(env --split-string=\"$X\")\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; OUT=\"$(env -i -S \"$X\")\"", 2)]
    [InlineData("export BASH_ENV=/dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" \\ #| bash -c 'true'", 2)]
    [InlineData("export BASH_ENV=/dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nbash -c 'true'; }", 2)]
    [InlineData("git log --grep='ENV' | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("git log --grep='ENV=' | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("git log --grep='export ENV' | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("git log --grep=\"${ENV}\" | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("git log --grep=\"ENV=$VERSION\" | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("git log --grep=\"TAG=$VERSION\" | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- scripts/bash \"$FILE\"", 0)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nbash -c 'true'; }; trap 'export BASH_ENV=/dev/stdin' DEBUG", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; if true; then function f { export BASH_ENV=/dev/stdin; }; f; fi; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nbash -c 'true'; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; A=BA; B=SH_ENV; export \"$A$B=/dev/stdin\"; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nbash -c 'true'; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; eval 'eval \"$X\"'", 2)]
    [InlineData("git log | grep \"$(cat case)\"; sh -c 'true'; git log -S 'plan sign-off' -- docs/ENV", 0)]
    [InlineData("export ENV=/dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | { cat <<'E' >/dev/null\n}\nE\nsh -c 'true'; }", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | env ENV=/dev/stdin sh -c 'true'", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; if export ENV=/dev/stdin; then echo \"$X\" | sh -c 'true'; fi", 2)]
    [InlineData("read ENV <<< /dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh -c 'true'", 2)]
    [InlineData("printf -v ENV /dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh -c 'true'", 2)]
    [InlineData("export FOO=1 ENV=/dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh -c 'true'", 2)]
    [InlineData("for ENV in /dev/stdin; do X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh -c 'true'; done", 2)]
    [InlineData("export 'EN''V'=/dev/stdin; X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh -c 'true'", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$X\" | sh -c 'true'; git log \"${ENV:=/dev/stdin}\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$(echo \\ #)\n'$(eval \"$X\")')\"", 2)]
    [InlineData("X='p=power; ${p}ops plan sign-off x'; echo \"$(cat <<'E'\n(\nE\n)'$(eval \"$X\")')\"", 2)]
    public void Non_pac_gate_precision_and_fail_closed_cases_match_expected_exit_code(string command, int expectedExit)
    {
        var test = SeedTarget();
        var pac = new FakePac();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = command }), pac);

        Assert.Equal(expectedExit, r.Code);
        Assert.Equal("", r.Out);
        Assert.Empty(pac.Calls);
        Assert.Equal(0, test.Calls);
    }

    [Theory]
    [InlineData("python3 -c 'import subprocess; subprocess.run([\"pac\",\"solution\",\"import\",\"--path\",\"/tmp/x\"])'", 2)]
    [InlineData("python -c 'subprocess.run([\"powerops\",\"deploy\",\"apply\",\"--apply\"])'", 2)]
    [InlineData("node -e 'require(\"child_process\").execFileSync(\"pac\", [\"solution\",\"import\",\"--path\",\"/tmp/x\"])'", 2)]
    [InlineData("perl -e 'system(\"pac\", \"solution\", \"import\")'", 2)]
    [InlineData("ruby -e 'system(\"pac\", \"solution\", \"import\")'", 2)]
    [InlineData("env python3 -c 'import subprocess; subprocess.run([\"pac\",\"solution\",\"import\"])'", 2)]
    [InlineData("python3 -c \"import subprocess; subprocess.run([\\\"powerops\\\", \\\"deploy\\\", \\\"apply\\\", \\\"--apply\\\"])\"", 2)]
    [InlineData("python3 -c \"import subprocess; subprocess.run([\\\"powerops\\\", \\\"plan\\\", \\\"sign-off\\\", \\\"docs/plans/x\\\"])\"", 2)]
    [InlineData("node -e \"require('child_process').execFileSync(\\\"pa\\\", [\\\"app\\\", \\\"push\\\"])\"", 2)]
    [InlineData("echo \"$(python3 -c 'import subprocess; subprocess.run([\"pac\",\"solution\",\"import\"])')\"", 2)]
    [InlineData("npx tsx -e 'require(\"child_process\").execFileSync(\"pac\", [\"solution\",\"import\"])'", 2)]
    [InlineData("python3 -c 'print(\"hello\")'", 0)]
    [InlineData("python3 -c \"print([\\\"hello\\\", \\\"world\\\"])\"", 0)]
    [InlineData("npx tsx -e 'console.log(\"hello\")'", 0)]
    [InlineData("node scripts/manage-agent.bundle.js pull", 0)]
    public void Interpreter_wrapper_probes_block_and_safe_calls_pass(string command, int expectedExit)
    {
        var test = SeedTarget();
        var pac = new FakePac();

        var r = Gate(Environments(test), Hook("Bash", new JsonObject { ["command"] = command }), pac);

        Assert.Equal(expectedExit, r.Code);
        Assert.Equal("", r.Out);
        if (expectedExit == 2)
        {
            Assert.Contains($"{Prefix}the command holds an import that the gate can't read", r.Err.Split('\n'));
        }
        else
        {
            Assert.Equal("", r.Err);
        }

        Assert.Empty(pac.Calls);
        Assert.Equal(0, test.Calls);
    }
}