using System.Text.Json;
using System.Text.Json.Nodes;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Plans;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

// The fakes and the folder helpers of the `deploy apply` and `deploy gate` tests: a fake target read, a fake pac, and plans made with `deploy plan --save`.
// The types are public because the test classes that derive from it are.
public abstract class DeployTestBase : IDisposable
{
    protected const string TargetValue = "https://secret-host-7f3a.crm.dynamics.com/";
    protected const string TargetIdText = "aaaaaaaa-0000-0000-0000-000000000001";
    protected static readonly Guid TargetId = Guid.Parse(TargetIdText);

    protected static readonly string Seed = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed", "v1");
    protected static readonly string ValidSettings = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "settings", "powerops-seed-v1.valid.json");
    protected static readonly string TestSnapshot = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "drift", "seed-test.json");

    protected readonly string _root = Directory.CreateTempSubdirectory("powerops-apply-").FullName;

    public void Dispose()
    {
        Directory.Delete(_root, recursive: true);
        GC.SuppressFinalize(this);
    }

    protected string Folder => Dir("folder");

    protected string Stage => Dir("stage");

    protected string Out => Dir("out");

    protected string PlanFile => Path.Combine(Folder, "powerops-plan.json");

    protected string Scratch(string prefix) => Dir($"{prefix}-{Guid.NewGuid():N}");

    protected string Dir(string name) => Directory.CreateDirectory(Path.Combine(_root, name)).FullName;

    // ---- fakes -------------------------------------------------------------------------------------------------

    protected sealed class FakeTarget
    {
        public Dictionary<string, Snapshot> Snaps { get; init; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>What the second and later reads return; null for the same as the first.</summary>
        public Dictionary<string, Snapshot>? After { get; init; }

        public Dictionary<string, string?> Deps { get; init; } = [];

        public Exception? Fail { get; init; }

        public Exception? FailAfter { get; init; }

        public string Name { get; init; } = "Contoso Test";

        public Guid Id { get; init; } = TargetId;

        public Func<DeployTarget, DeployTarget> Tables { get; init; } = DeployFixtures.SeedTables;

        public int Calls { get; private set; }

        public List<string[]> Solutions { get; } = [];

        public DeployTarget Read(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies)
        {
            Calls++;
            Solutions.Add([target, .. solutions]);
            if (Fail is not null || (Calls > 1 && FailAfter is not null))
            {
                throw (Calls > 1 ? FailAfter : null) ?? Fail!;
            }

            var snaps = Calls > 1 && After is not null ? After : Snaps;
            return Tables(new DeployTarget(
                Name, Id,
                [.. solutions.Select(s => snaps.TryGetValue(s, out var snap) ? snap : new Snapshot(Name, s, false, null, null, true, [], [], [], []))],
                dependencies.ToDictionary(d => d, d => Deps.GetValueOrDefault(d))));
        }
    }

    protected sealed class FakePac
    {
        /// <summary>The imports only; a <c>solution unpack</c> goes to <see cref="Unpacks"/>, so it never shifts an import's number.</summary>
        public List<string[]> Calls { get; } = [];

        public List<TimeSpan> Timeouts { get; } = [];

        public List<string[]> Unpacks { get; } = [];

        public List<TimeSpan> UnpackTimeouts { get; } = [];

        /// <summary>The folder a <c>solution unpack</c> copies into its <c>--folder</c>; null writes no file.</summary>
        public string? UnpackFrom { get; init; }

        public Action<string>? AfterUnpack { get; init; }

        /// <summary>Answers an unpack, given its timeout, instead of the copy; null means the copy and exit 0.</summary>
        public Func<TimeSpan, PacResult?>? UnpackAnswer { get; init; }

        /// <summary>Stdout and stderr of every unpack answer, which must never be printed.</summary>
        public const string UnpackOutput = "PAC-UNPACK-OUTPUT";

        /// <summary>The temp folders the unpacks were given (the parent of each <c>--folder</c>).</summary>
        public IEnumerable<string> UnpackTemps => Unpacks.Select(a => Path.GetDirectoryName(a[Array.IndexOf(a, "--folder") + 1])!);

        /// <summary>Answers import number n (from 0); null means success.</summary>
        public Func<int, PacResult?>? Answer { get; init; }

        /// <summary>Runs while import number n is in flight, before pac answers.</summary>
        public Action<int>? During { get; init; }

        public PacResult Run(IReadOnlyList<string> args, TimeSpan timeout)
        {
            if (args.Take(2).SequenceEqual(["solution", "unpack"]))
            {
                Unpacks.Add([.. args]);
                UnpackTimeouts.Add(timeout);
                var folder = args[args.ToList().IndexOf("--folder") + 1];
                if (UnpackAnswer?.Invoke(timeout) is { } answer)
                {
                    return answer;
                }

                foreach (var file in UnpackFrom is null ? [] : Directory.EnumerateFiles(UnpackFrom, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(folder, Path.GetRelativePath(UnpackFrom!, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(file, to);
                }

                AfterUnpack?.Invoke(folder);
                return new PacResult(true, false, 0, $"{UnpackOutput} {folder}\n", UnpackOutput);
            }

            Assert.Equal(["solution", "import"], args.Take(2));
            Calls.Add([.. args]);
            Timeouts.Add(timeout);
            var n = Calls.Count - 1;
            During?.Invoke(n);
            return Answer?.Invoke(n) ?? new PacResult(true, false, 0, "imported\n");
        }
    }

    /// <summary>The agent read-back: records each call and answers what <see cref="Answer"/> gives (no rows by default). Every run passes one, so no test reaches the real reader.</summary>
    protected sealed class FakeAgents
    {
        public List<(string Target, Guid EnvironmentId, string[] Names)> Calls { get; } = [];

        public Func<IReadOnlyList<string>, IReadOnlyList<(string SchemaName, bool PublishedOn)>> Answer { get; init; } = _ => [];

        public IReadOnlyList<(string SchemaName, bool PublishedOn)> Read(string target, Guid environmentId, IReadOnlyList<string> names)
        {
            Calls.Add((target, environmentId, [.. names]));
            return Answer(names);
        }
    }

    /// <summary>The agent read-back through a real <see cref="DriftLiveReader"/> over its own fake pac (it answers only <c>org who</c>, with <see cref="TargetIdText"/>), az and web. <see cref="Web"/> answers each bot read; no row by default.</summary>
    internal sealed class LiveAgents
    {
        public List<Uri> WebCalls { get; } = [];

        public Func<Uri, WebResult> Web { get; init; } = _ => new WebResult(200, """{"value":[]}""", false);

        public IReadOnlyList<(string SchemaName, bool PublishedOn)> Read(string target, Guid environmentId, IReadOnlyList<string> names) =>
            new DriftLiveReader(
                (args, _) =>
                {
                    Assert.Equal(["org", "who"], args.Take(2));
                    return new PacResult(true, false, 0, File.ReadAllText(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "pac", "org-who.txt")).Replace("00000000-0000-0000-0000-00000000000c", TargetIdText));
                },
                (_, _) => new PacResult(true, false, 0, "fake-token\n"),
                (url, _, _) =>
                {
                    WebCalls.Add(url);
                    return Web(url);
                }).ReadAgents(target, environmentId, names);
    }

    protected sealed record Outcome(int Code, string Out, string Err);

    protected static Outcome Run(FakeTarget fake, FakePac pac, params string[] args) => RunWith(fake, pac, new FakeAgents().Read, args);

    protected static Outcome RunWith(FakeTarget fake, FakePac pac, Func<string, Guid, IReadOnlyList<string>, IReadOnlyList<(string SchemaName, bool PublishedOn)>> agents, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var code = Program.Run(args, o, e, pac.Run, null, fake.Read, deployAgents: agents);
        return new Outcome(code, o.ToString().ReplaceLineEndings("\n"), e.ToString().ReplaceLineEndings("\n"));
    }

    // Writes the plan file with `deploy plan --save`, as the action does, beside the zips.
    protected string MakePlan(FakeTarget? fake = null, FakePac? preview = null)
    {
        var r = Run(fake ?? SeedTarget(), preview ?? new FakePac(), "deploy", "plan", Folder, "--target", TargetValue, "--save", PlanFile);
        Assert.True(r.Code is 0 or 1, r.Err);
        return PlanFile;
    }

    // ---- inputs ------------------------------------------------------------------------------------------------

    protected static string Manifest(string name, string version, bool managed, params string[] requires) =>
        $"""
        <ImportExportXml><SolutionManifest>
          <UniqueName>{name}</UniqueName><Version>{version}</Version><Managed>{(managed ? 1 : 0)}</Managed>
          <Publisher><UniqueName>pub</UniqueName><CustomizationPrefix>pub</CustomizationPrefix></Publisher>
          <MissingDependencies>{string.Concat(requires.Select(r => $"<MissingDependency><Required type=\"1\" schemaName=\"x\" solution=\"{r}\" /><Dependent type=\"29\" id=\"{{AA}}\" /></MissingDependency>"))}</MissingDependencies>
        </SolutionManifest></ImportExportXml>
        """;

    protected string SmallZip(string folder, string name, string version = "1.0.0.0", bool managed = true, string[]? requires = null, string? unique = null, params (string Path, string Text)[] files)
    {
        var dir = Scratch("small");
        Directory.CreateDirectory(Path.Combine(dir, "Other"));
        File.WriteAllText(Path.Combine(dir, "Other", "Solution.xml"), Manifest(unique ?? name, version, managed, requires ?? []));
        foreach (var (path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(dir, path))!);
            File.WriteAllText(Path.Combine(dir, path), text);
        }

        var zip = Path.Combine(folder, name + ".zip");
        SolutionZip.Create(dir, zip);
        return zip;
    }

    protected void SeedZip(string folder, bool settings = true, string? settingsText = null)
    {
        var dir = Path.Combine(Scratch("seed"), "v1");
        foreach (var f in Directory.EnumerateFiles(Seed, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dir, Path.GetRelativePath(Seed, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(f, to);
        }

        var xml = Path.Combine(dir, "Other", "Solution.xml");
        File.WriteAllText(xml, File.ReadAllText(xml).Replace("<Managed>0</Managed>", "<Managed>1</Managed>").Replace("<Version>1.0.0.0</Version>", "<Version>1.0.0.1</Version>"));
        AddCanvasSource(dir);
        SolutionZip.Create(dir, Path.Combine(folder, "PowerOpsSeed.zip"));
        if (settings)
        {
            File.WriteAllText(Path.Combine(folder, "PowerOpsSeed.settings.json"), settingsText ?? File.ReadAllText(ValidSettings));
        }
    }

    // The made agent fixture (solution PowerOpsAgentTools, agent demo_Helper) and the settings file its plan needs.
    protected static void AgentZip(string folder)
    {
        SolutionZip.Create(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools"), Path.Combine(folder, "PowerOpsAgentTools.zip"));
        File.WriteAllText(
            Path.Combine(folder, "PowerOpsAgentTools.settings.json"),
            """{"ConnectionReferences":[{"LogicalName":"demo_Helper.shared_commondataserviceforapps.shared-commondataser-0000001","ConnectionId":"fake-connection-id","ConnectorId":"/providers/Microsoft.PowerApps/apis/shared_commondataserviceforapps"}]}""");
    }

    protected static FakeTarget SeedTarget() => new() { Snaps = { ["PowerOpsSeed"] = SnapshotFile.Load(TestSnapshot) } };

    // ---- review reports ----------------------------------------------------------------------------------------

    // A valid sign-off (M114): the signed-off-hash is the body hash of the same text, so plan status passes it too.
    // Keep the copied GPT instructions attached when a presentation test changes the bot's schema name.
    internal static void AgentInstructions(string root, string name)
    {
        var source = Path.Combine(root, "botcomponents", "demo_Helper.gpt.default");
        var dest = Directory.CreateDirectory(Path.Combine(root, "botcomponents", name + ".gpt.default")).FullName;
        File.Copy(Path.Combine(source, "data"), Path.Combine(dest, "data"));
        var component = File.ReadAllText(Path.Combine(source, "botcomponent.xml"));
        File.WriteAllText(Path.Combine(dest, "botcomponent.xml"), component.Replace("demo_Helper", name));
    }

    internal static void AddCanvasSource(string dir) =>
        SolutionZip.Msapp(Path.Combine(dir, "CanvasApps", "pops_workitems_2af60_DocumentUri.msapp"), ("Src/App.pa.yaml", "App:\n  Properties:\n    OnStart: =true\n"));

    internal const string Checks = """
        - analyze: done
        - test: done
        - diff: done
        - manifest: done
        - settings validate: done
        - comparison with the plan: done
        - live checks: done
        """;

    internal const string Findings = "## Findings\n\n### High\n\nNo findings.\n\n### Medium\n\nNo findings.\n\n### Low\n\nNo findings.\n";

    private static readonly string[] Security =
    [
        "SE:01 security baseline", "SE:02 secure development lifecycle and threat modeling", "SE:03 data classification",
        "SE:04 segmentation and perimeters", "SE:05 identity and access management", "SE:06 encryption",
        "SE:07 application secrets", "SE:08 monitoring and threat detection", "SE:09 security testing", "SE:10 incident response",
        "data policies", "security roles", "app users", "sharing", "connection references", "secrets in environment variables",
        "column security", "Power Pages table permissions and web roles"
    ];

    internal static string Signed(string body) => $"---\nstatus: signed-off\nreview: done\nsigned-off: 2026-01-01\nsigned-off-hash: {PlanDocument.Parse("---\n---\n" + body).BodyHash}\nenvironment: null\n---\n{body}";
    internal static readonly string ReviewedPlanText = Signed("# Plan\n\n## Release checks\n\n" + Checks.Replace(": done", ": required") + "\n");

    protected string Reviewed(string input, string? repo = null, string plan = "m", string? deployZip = null) =>
        WriteReviews(repo ?? _root, input, plan, deployZip);

    internal static string WriteReviews(string repo, string input, string plan, string? deployZip = null)
    {
        var folder = Directory.CreateDirectory(Path.Combine(repo, "docs", "plans", plan)).FullName;
        File.WriteAllText(Path.Combine(folder, "plan.md"), ReviewedPlanText);
        var reviewed = $"plan-hash: {PlanDocument.Parse(ReviewedPlanText).BodyHash}\nmodel: test\nfresh-context: yes\n";
        File.WriteAllText(Path.Combine(folder, "review.md"), reviewed + "\n" + Findings);
        var deploy = deployZip is null ? "unknown" : Core.Readers.Manifest.Read(deployZip).Digest;
        var head = reviewed + $"state: ready\ninput: {Path.GetRelativePath(repo, input).Replace('\\', '/')}\nsolution-hash: {Core.Readers.Manifest.Read(input).Digest}\ndeploy-hash: {deploy}\n{SettingsLine(deployZip ?? input)}\n";
        File.WriteAllText(Path.Combine(folder, "verify.md"), head + "## Checks\n\n" + Checks + "\n\n" + Findings);
        var coverage = string.Join("\n", Security.Select(key => $"- {key}: evidence policy recorded in the fixture plan"));
        File.WriteAllText(Path.Combine(folder, "security-solution.md"), head + "## Coverage\n\n" + coverage + "\n\n" + Findings);
        return folder;
    }

    internal static string SettingsLine(string zip)
    {
        var settings = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip) + ".settings.json");
        return File.Exists(settings) ? $"settings-hash: {DeployPlan.Sha256Hex(File.ReadAllBytes(settings))}\n" : "settings-hash: none\n";
    }

    /// <summary>The cases M114 refuses on a folder <see cref="Reviewed"/> wrote: five plans with no valid sign-off and a ready verify.md that lists an open High.</summary>
    internal static readonly string[] Refusing = ["draft", "approved", "malformed", "changed", "null-hash", "open-high", "indented-fence-high", "indented-resolution"];

    /// <summary>
    /// Makes one of the <see cref="Refusing"/> cases on <paramref name="folder"/> and returns the sentence that follows <c>docs/plans/&lt;plan&gt;: </c>,
    /// or, for <c>not-verified</c>, gives both reports every check <c>not verified</c>, <c>No findings.</c> under <c>### High</c> and an open Medium, which still cover, and returns null.
    /// </summary>
    internal static string? Unsign(string folder, string kind)
    {
        var plan = Path.Combine(folder, "plan.md");
        var hash = PlanDocument.Parse(ReviewedPlanText).BodyHash!;
        switch (kind)
        {
            case "draft":
                Edit(plan, "status: signed-off", "status: draft");
                return "plan.md has no valid sign-off (status draft)";
            case "approved":
                Edit(plan, "status: signed-off", "status: approved");
                return "plan.md has no valid sign-off (status approved)";
            case "malformed":
                Edit(plan, "status: signed-off", "status: nonsense");
                return "plan.md has no valid sign-off (malformed header)";
            case "changed":
                Edit(plan, hash, new string('a', 64));
                return "plan.md has no valid sign-off (changed since sign-off)";
            case "null-hash":
                Edit(plan, hash, "null");
                return "plan.md has no valid sign-off (signed without the tool)";
            case "open-high":
                File.AppendAllText(Path.Combine(folder, "verify.md"), "\n## Findings\n\n### High\n\n#### V1. A High\n- Area: analyze\n- Finding: what is wrong\n- Suggested fix: what to change\n- Resolution: open\n\n### Medium\n\nNo findings.\n\n### Low\n\nNo findings.\n");
                return "verify.md is ready but lists 1 open High finding";
            case "indented-fence-high":
                // CommonMark §4.5: a ``` indented 4 spaces is indented code, so it opens no fence that could hide the High below it.
                File.AppendAllText(Path.Combine(folder, "verify.md"), "\n## Findings\n\nSome text.\n\n    ```\n\n### High\n\n#### V1. A High\n- Area: analyze\n- Resolution: open\n\n### Medium\n\nNo findings.\n");
                return "verify.md is ready but lists 1 open High finding";
            case "indented-resolution":
                // A Resolution line indented 4 spaces is indented code, so it closes nothing.
                File.AppendAllText(Path.Combine(folder, "verify.md"), "\n## Findings\n\n### High\n\n#### V1. A High\n- Area: analyze\n\n    - Resolution: fixed\n\n### Medium\n\nNo findings.\n");
                return "verify.md is ready but lists 1 open High finding";
            default:
                Assert.Equal("not-verified", kind);
                foreach (var report in new[] { "verify.md", "security-solution.md" })
                {
                    var file = Path.Combine(folder, report);
                    var id = report == "verify.md" ? "V1" : "S1";
                    var changed = File.ReadAllText(file).Replace(": done", ": not verified (no time)")
                        .Replace("evidence policy recorded in the fixture plan", "not verified (no time)")
                        .Replace("### Medium\n\nNo findings.", $"### Medium\n\n#### {id}. A Medium\n- Area: diff\n- Finding: what is wrong\n- Suggested fix: what to change\n- Resolution: open");
                    File.WriteAllText(file, changed);
                }

                return null;
        }
    }

    /// <summary>Edits the body of the plan <see cref="Reviewed"/> wrote, so both reports are stale, and with <paramref name="resign"/> writes the new body hash as its signed-off-hash.</summary>
    protected static void EditBody(string folder, bool resign)
    {
        var plan = Path.Combine(folder, "plan.md");
        Edit(plan, "# Plan", "# Plan, edited");
        if (resign)
        {
            Edit(plan, PlanDocument.Parse(ReviewedPlanText).BodyHash!, PlanDocument.Parse(File.ReadAllText(plan)).BodyHash!);
        }
    }

    /// <summary>
    /// The zip's files at <c>review/&lt;zip name&gt;</c> under <paramref name="repo"/>, as a pac unpack of it leaves them, and both reports of that folder
    /// with the zip's SHA-256 as their deploy-hash (M83). Returns the folder, which a <see cref="FakePac"/> with it as <see cref="FakePac.UnpackFrom"/> unpacks again.
    /// </summary>
    protected string ReviewedUnpack(string zip, string? repo = null, string plan = "m")
    {
        repo ??= _root;
        var review = Path.Combine(repo, "review", Path.GetFileNameWithoutExtension(zip));
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, review);
        Reviewed(review, repo, plan, zip);
        return review;
    }

    /// <summary>Every unpack's temp folder is gone, and no line of the run names it or holds pac's output.</summary>
    protected static void UnpacksGone(FakePac pac, Outcome r)
    {
        Assert.All(pac.UnpackTemps, t =>
        {
            Assert.StartsWith("powerops-unpack-", Path.GetFileName(t));
            Assert.False(Directory.Exists(t), t);
            Assert.DoesNotContain(t, r.Out + r.Err);
        });
        Assert.DoesNotContain(FakePac.UnpackOutput, r.Out + r.Err);
    }

    /// <summary>Replaces <paramref name="from"/> with <paramref name="to"/> in a file the test wrote.</summary>
    protected static void Edit(string file, string from, string to) => File.WriteAllText(file, File.ReadAllText(file).Replace(from, to, StringComparison.Ordinal));

    // A chain A <- B <- C of managed zips (imported in that order), no settings files.
    protected void Chain()
    {
        SmallZip(Folder, "A");
        SmallZip(Folder, "B", requires: ["A (1.0)"]);
        SmallZip(Folder, "C", requires: ["B (1.0)"]);
    }
}

// Synthetic supplement for the seed only. These labels are independent of the ZIP under test.
// Testing the real saved snapshot by itself still has to block where a name map is required.
internal static class DeployFixtures
{
    internal static readonly Guid SeedTable = Guid.Parse("00000000-0000-0000-0000-0000000000d1");
    internal static readonly Guid SolutionId = Guid.Parse("00000000-0000-0000-0000-0000000000f1");

    internal static DeployTarget SeedTables(DeployTarget target)
    {
        var snap = target.Solutions.SingleOrDefault(s => s.Solution == "PowerOpsSeed" && s.Managed == true);
        if (snap is null || !snap.Components.Any(c => c.Type == 1 && c.Id == SeedTable))
        {
            return target;
        }

        var membership = LiveFakes.Ok(JsonSerializer.Serialize(new
        {
            value = new[] { new {
            componenttype = 1, solutionid = SolutionId, objectid = SeedTable,
            solutioncomponentid = "00000000-0000-0000-0000-0000000000c1", rootsolutioncomponentid = (string?)null, rootcomponentbehavior = 0
        } }
        }));
        var metadata = LiveFakes.Ok(JsonSerializer.Serialize(new
        {
            value = new[] {
            new { MetadataId = SeedTable, SchemaName = "pops_WorkItem", LogicalName = "pops_workitem" }
        }
        }));
        var map = DriftLiveReader.ProjectTables(target.Id, SolutionId, snap, membership, metadata);
        return map is null ? target : target with { TableMaps = [map] };
    }
}