using System.Text.Json.Nodes;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;
using PowerOps.Core.Plans;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

// These tests only send fake targets and a recording, in-memory pac to the command.
public class DeployReleaseTests : DeployTestBase
{
    private string Review => Path.Combine(_root, "docs", "plans", "m");
    private JsonNode Preview => JsonNode.Parse(File.ReadAllText(PlanFile))!;
    private string? Digest => (string?)Preview["inputs"]!["zips"]![0]!["reviewSha256"];

    private Outcome Guard(FakePac pac, FakeTarget? target = null, bool apply = true) =>
        Run(target ?? new FakeTarget(), pac, ["deploy", "apply", PlanFile, "--target", TargetValue, "--require-reviews", "--format", "json", .. apply ? new[] { "--apply" } : []]);

    private void Denied(string reason, FakeTarget? target = null)
    {
        var pac = new FakePac();
        var r = Guard(pac, target);
        Assert.Empty(pac.Calls);
        Assert.True(r.Code == 1, r.Out + r.Err);
        var report = JsonNode.Parse(r.Out)!;
        Assert.Equal("refused", (string?)report["status"]);
        Assert.Null(report["appliedAt"]);
        Assert.Null(report["approval"]);
        Assert.Contains(reason, (string)report["message"]!);
        Assert.DoesNotContain(_root, r.Out + r.Err);
        Assert.DoesNotContain("SENTINEL", r.Out + r.Err);
    }

    private void Replace(string name, string from, string to)
    {
        var file = Path.Combine(Review, name);
        Assert.Contains(from, File.ReadAllText(file));
        Edit(file, from, to);
    }

    private void Policy(string from, string to)
    {
        var current = PlanDocument.Parse(ReviewedPlanText);
        var body = string.Concat(current.Lines.Skip(current.Close + 1));
        Assert.Contains(from, body);
        var plan = Signed(body.Replace(from, to));
        File.WriteAllText(Path.Combine(Review, "plan.md"), plan);
        foreach (var name in new[] { "review.md", "verify.md", "security-solution.md" })
        {
            Replace(name, current.BodyHash!, PlanDocument.Parse(plan).BodyHash!);
        }
    }

    [Theory]
    [InlineData("plan.md", "review: done", "review: skipped", "review: done")]
    [InlineData("review.md", "fresh-context: yes", "fresh-context: no", "fresh-context")]
    [InlineData("review.md", "plan-hash: ", "plan-hash: SENTINEL", "signed plan")]
    [InlineData("review.md", "model: test", "model: ", "model")]
    [InlineData("review.md", "### High", "### HIGH", "High")]
    [InlineData("review.md", "### High", "### High\nno result\n ### hIgH", "High")]
    [InlineData("review.md", "No findings.", "- Resolution: open", "malformed finding")]
    [InlineData("review.md", "## Findings", "## Findings\n## Findings", "Findings")]
    [InlineData("review.md", "### High", "### High\n#### R1. SENTINEL\n- Resolution: open", "open High")]
    [InlineData("verify.md", "## Checks", "## Checks\n## cHeCkS", "Checks")]
    [InlineData("verify.md", "## Checks", "## Checks\n- analyze: failed", "test")]
    [InlineData("verify.md", "- analyze: done", "~~~\n- analyze: done\n~~~", "analyze")]
    [InlineData("verify.md", "- analyze: done", "- analyze: done\n- analyze: not verified", "test")]
    [InlineData("verify.md", "## Checks", "  - TeSt: failed\n## Checks", "duplicate")]
    [InlineData("verify.md", "## Findings", "<!--\n## Findings", "hidden markup")]
    [InlineData("verify.md", "### High", "### High\n#### V1. Broken", "open High")]
    [InlineData("verify.md", "fresh-context: yes", "fresh-context: no", "fresh-context")]
    [InlineData("verify.md", "## Checks", " STATE: failed\n## Checks", "header")]
    [InlineData("verify.md", "settings-hash: none", "", "settings-hash")]
    [InlineData("verify.md", "settings-hash: none", "settings-hash: unknown", "settings-hash")]
    [InlineData("verify.md", "state: ready", "state: SENTINEL", "unknown state")]
    [InlineData("verify.md", "input: folder/Solo.zip", "input: ../SENTINEL", "input")]
    [InlineData("verify.md", "input: folder/Solo.zip", "input: folder/other.zip", "input")]
    [InlineData("verify.md", "deploy-hash: unknown", "deploy-hash: SENTINEL", "proven unpack")]
    [InlineData("security-solution.md", "fresh-context: yes", "fresh-context: no", "fresh-context")]
    [InlineData("verify.md", "## Checks", "**STATE**: blocked\n## Checks", "header")]
    [InlineData("verify.md", "## Findings", "## Notes\n- Test : failed\n## Findings", "Findings")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "evidence yes", "security evidence")]
    [InlineData("security-solution.md", "## Coverage", "## Cover", "Coverage")]
    [InlineData("security-solution.md", "## Coverage", "## Coverage\n#\n## Coverage", "Coverage")]
    [InlineData("security-solution.md", "SE:06 encryption:", "SE:05 identity and access management:", "SE:06")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "not verified (hidden)", "security evidence")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "evidence", "security evidence")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "evidence unknown", "security evidence")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "finding S2", "security evidence")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "not applicable ()", "security evidence")]
    [InlineData("security-solution.md", "evidence policy recorded in the fixture plan", "evidence read but not verified", "security evidence")]
    [InlineData("security-solution.md", "### High", "### High\n#### S1. SENTINEL\n- Resolution: open", "open High")]
    public void An_invalid_report_or_review_cannot_earn_a_digest_or_dispatch(string name, string from, string to, string problem)
    {
        Reviewed(SmallZip(Folder, "Solo"));
        Replace(name, from, to);
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Denied(problem);
    }

    [Theory]
    [InlineData("analyze")]
    [InlineData("test")]
    [InlineData("diff")]
    [InlineData("manifest")]
    [InlineData("settings validate")]
    [InlineData("comparison with the plan")]
    [InlineData("live checks")]
    public void Each_signed_requirement_must_pass(string name)
    {
        Reviewed(SmallZip(Folder, "Solo"));
        foreach (var outcome in new[] { "not verified (SENTINEL)", "failed (SENTINEL)", "not applicable (SENTINEL)", "done but failed", "" })
        {
            Replace("verify.md", name + ": done", name + ": " + outcome);
            MakePlan(new FakeTarget());
            Assert.Null(Digest);
            Denied(name);
            Replace("verify.md", name + ": " + outcome, name + ": done");
        }
    }

    [Theory]
    [InlineData("## Release checks", "## Removed checks")]
    [InlineData("## Release checks", "## Release checks\n## Release checks")]
    [InlineData("## Release checks", "~~~\n## Release checks\n~~~")]
    [InlineData("analyze: required", "analyze: operator (later)")]
    [InlineData("manifest: required", "manifest: not applicable (later)")]
    [InlineData("comparison with the plan: required", "comparison with the plan: optional")]
    [InlineData("test: required", "test: not applicable ()")]
    [InlineData("live checks: required", "live checks: operator ()")]
    [InlineData("live checks: required", "live checks: not applicable (no access)")]
    public void An_invalid_signed_policy_is_not_authority(string from, string to)
    {
        Reviewed(SmallZip(Folder, "Solo"));
        Policy(from, to);
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Denied("plan.md");
    }

    [Theory]
    [InlineData("test", "no cloud flows")]
    [InlineData("diff", "first installation")]
    [InlineData("settings validate", "no settings file")]
    [InlineData("live checks", "operator owns live checks")]
    public void A_documented_exception_only_works_when_true_of_the_current_import(string check, string reason)
    {
        var live = check == "live checks";
        var policy = live ? "operator" : "not applicable";
        var outcome = live ? "not verified" : "not applicable";
        Reviewed(SmallZip(Folder, "Solo"));
        Policy(check + ": required", $"{check}: {policy} ({reason})");
        Replace("verify.md", check + ": done", $"{check}: {outcome} ({reason})");
        MakePlan(new FakeTarget());
        Assert.NotNull(Digest);
        var pac = new FakePac();
        var dry = Guard(pac, apply: false);
        Assert.True(dry.Code == 0, dry.Out + dry.Err);
        Assert.Empty(pac.Calls);
    }

    [Theory]
    [InlineData("test")]
    [InlineData("diff")]
    [InlineData("settings validate")]
    public void The_seed_upgrade_has_a_flow_a_previous_version_and_settings(string check)
    {
        SeedZip(Folder);
        Reviewed(Path.Combine(Folder, "PowerOpsSeed.zip"));
        Policy(check + ": required", check + ": not applicable (SENTINEL)");
        MakePlan();
        Assert.Null(Digest);
        Denied("invalid release requirement for " + check, SeedTarget());
    }

    [Theory]
    [InlineData("review.md")]
    [InlineData("verify.md")]
    [InlineData("security-solution.md")]
    public void Even_an_equivalent_edit_needs_a_new_preview(string name)
    {
        Reviewed(SmallZip(Folder, "Solo"));
        MakePlan(new FakeTarget());
        var before = Digest;
        var hash = (string)Preview["hash"]!;
        Assert.NotNull(before);
        File.AppendAllText(Path.Combine(Review, name), "\n");
        Denied("review evidence");
        MakePlan(new FakeTarget());
        Assert.NotNull(Digest);
        Assert.NotEqual(before, Digest);
        Assert.NotEqual(hash, (string)Preview["hash"]!);
        Assert.Equal(0, Guard(new FakePac(), apply: false).Code);
    }

    [Fact]
    public void A_preview_saved_before_reviews_and_a_different_plan_folder_never_authorize_dispatch()
    {
        var zip = SmallZip(Folder, "Solo");
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Reviewed(zip);
        Denied("review evidence");
        MakePlan(new FakeTarget());
        Directory.Move(Review, Path.Combine(_root, "docs", "plans", "other"));
        Denied("review evidence");
    }

    [Theory]
    [InlineData("skip")]
    [InlineData("order")]
    [InlineData("settings")]
    [InlineData("review")]
    public void A_fabricated_saved_step_or_digest_is_never_trusted(string field)
    {
        Reviewed(SmallZip(Folder, "Solo"));
        MakePlan(new FakeTarget());
        var preview = Preview;
        var step = preview["solutions"]![0]!;
        switch (field)
        {
            case "skip": step["action"] = "skip"; break;
            case "order": step["order"] = 2; break;
            case "settings": step["settings"] = "SENTINEL"; break;
            case "review": preview["inputs"]!["zips"]![0]!["reviewSha256"] = new string('0', 64); break;
        }

        File.WriteAllText(PlanFile, preview.ToJsonString());
        Denied(field == "review" ? "hash" : "recorded import actions");
    }

    [Fact]
    public void A_security_reference_needs_a_real_resolved_finding_and_an_open_medium_is_still_reportable()
    {
        Reviewed(SmallZip(Folder, "Solo"));
        const string finding = "#### S1. Fixture\n- Area: encryption\n- Finding: fixture\n- Suggested fix: fix\n- Resolution: ";
        Replace("security-solution.md", "SE:06 encryption: evidence policy recorded in the fixture plan", "SE:06 encryption: finding S1");
        Replace("security-solution.md", "### Medium\n\nNo findings.", "### Medium\n\n" + finding + "open");
        MakePlan(new FakeTarget());
        Denied("security evidence");
        Replace("security-solution.md", "- Resolution: open", "- Resolution: resolved");
        Replace("verify.md", "### Medium\n\nNo findings.", "### Medium\n\n" + finding.Replace("S1.", "V1.") + "open");
        MakePlan(new FakeTarget());
        Assert.NotNull(Digest);
        Assert.Equal(0, Guard(new FakePac(), apply: false).Code);
    }

    [Fact]
    public void A_claimed_action_cannot_omit_the_guard_or_collect_a_receipt()
    {
        SmallZip(Folder, "Solo");
        MakePlan(new FakeTarget());
        var pac = new FakePac();
        var run = Run(new FakeTarget(), pac, "deploy", "apply", PlanFile, "--target", TargetValue, "--apply", "--github-run", "run 2 attempt 1", "--format", "json");
        Assert.Equal(1, run.Code);
        Assert.Null(JsonNode.Parse(run.Out)!["approval"]);
        Assert.Empty(pac.Calls);
    }

    [Fact]
    public void The_first_failing_review_stops_the_chain_and_each_eligible_import_runs_once_in_order()
    {
        Chain();
        foreach (var id in new[] { "A", "B", "C" })
        {
            Reviewed(Path.Combine(Folder, id + ".zip"), plan: id);
        }

        var last = Path.Combine(_root, "docs", "plans", "C", "verify.md");
        var text = File.ReadAllText(last);
        Edit(last, "test: done", "test: failed");
        MakePlan(new FakeTarget());
        Denied("C.zip");
        File.WriteAllText(last, text);
        MakePlan(new FakeTarget());
        var pac = new FakePac();
        var target = new FakeTarget { After = new[] { "A", "B", "C" }.ToDictionary(n => n, n => new Snapshot("Contoso Test", n, true, "1.0.0.0", true, true, [], [], [], [])) };
        var result = Guard(pac, target);
        Assert.True(result.Code == 0, result.Out + result.Err);
        Assert.Equal(["A.zip", "B.zip", "C.zip"], pac.Calls.Select(args => Path.GetFileName(args[5])));
    }

    [Fact]
    public void A_report_replaced_during_import_stops_later_dispatch_without_retry()
    {
        Chain();
        foreach (var id in new[] { "A", "B", "C" })
        {
            Reviewed(Path.Combine(Folder, id + ".zip"), plan: id);
        }

        MakePlan(new FakeTarget());
        var pac = new FakePac { During = _ => File.AppendAllText(Path.Combine(_root, "docs", "plans", "B", "review.md"), "\n") };
        var result = Guard(pac);
        Assert.Equal(3, result.Code);
        Assert.Equal("A.zip", Path.GetFileName(Assert.Single(pac.Calls)[5]));
        Assert.Contains("review evidence for B.zip changed", result.Out);
    }

    [Fact]
    public void An_incomplete_canvas_analysis_overrules_an_all_done_report()
    {
        var zip = Path.Combine(Folder, "PowerOpsSeed.zip");
        SolutionZip.Create(Seed, zip);
        File.Copy(ValidSettings, Path.ChangeExtension(zip, ".settings.json"));
        Reviewed(zip);
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Denied("analyze could not check all parts");
    }

    [Theory]
    [InlineData("plan.md")]
    [InlineData("review.md")]
    [InlineData("verify.md")]
    [InlineData("security-solution.md")]
    public void Neither_a_preview_nor_an_apply_report_can_replace_release_evidence(string name)
    {
        Reviewed(SmallZip(Folder, "Solo"));
        var file = Path.Combine(Review, name);
        var original = File.ReadAllBytes(file);
        MakePlan(new FakeTarget());
        var pac = new FakePac();
        var target = new FakeTarget();
        foreach (var option in new[] { "--save", "--out" })
        {
            var attempt = Run(target, pac, "deploy", "plan", Folder, "--target", TargetValue, option, file);
            Assert.Equal(2, attempt.Code);
            Assert.Contains("is an input", attempt.Err);
        }

        var run = Run(target, pac, "deploy", "apply", PlanFile, "--target", TargetValue, "--require-reviews", "--apply", "--out", file);
        Assert.Equal(2, run.Code);
        Assert.Contains("is an input", run.Err);
        Assert.Equal(0, target.Calls);
        Assert.Empty(pac.Calls);
        Assert.Equal(original, File.ReadAllBytes(file));
    }

    private string CopySeed(string scratch, string? omit = null)
    {
        var folder = Scratch(scratch);
        foreach (var source in Directory.EnumerateFiles(Seed, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Seed, source);
            if (omit is not null && relative.StartsWith(omit + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            var dest = Path.Combine(folder, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(source, dest);
        }

        return folder;
    }

    [Theory]
    [InlineData("Workflows")]
    [InlineData("CanvasApps")]
    public void An_omitted_component_with_a_manifest_entry_blocks_guarded_promotion(string omit)
    {
        var folder = CopySeed("omission", omit);
        if (omit != "CanvasApps")
        {
            AddCanvasSource(folder);
        }

        var zip = Path.Combine(Folder, "PowerOpsSeed.zip");
        SolutionZip.Create(folder, zip);
        File.Copy(ValidSettings, Path.ChangeExtension(zip, ".settings.json"));
        Reviewed(zip);
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Denied("analyze could not check all parts");
    }

    [Theory]
    [InlineData("Src/_EditorState.pa.yaml", "EditorState: 1")]
    [InlineData("Src/Broken.pa.yaml", "Screens: invalid")]
    public void A_present_package_without_readable_source_stops_guarded_promotion(string member, string content)
    {
        var folder = CopySeed("unreadable");
        SolutionZip.Msapp(Path.Combine(folder, "CanvasApps", "pops_workitems_2af60_DocumentUri.msapp"), (member, content));
        var zip = Path.Combine(Folder, "PowerOpsSeed.zip");
        SolutionZip.Create(folder, zip);
        File.Copy(ValidSettings, Path.ChangeExtension(zip, ".settings.json"));
        Reviewed(zip);
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Denied("analyze could not check all parts");
    }

    [Fact]
    public void An_analysis_error_in_the_actual_zip_cannot_be_waived_by_a_done_row()
    {
        var folder = CopySeed("candidate");
        AddCanvasSource(folder);
        var flow = Assert.Single(Directory.EnumerateFiles(Path.Combine(folder, "Workflows"), "*.json"));
        Edit(flow, "pops_SeedDataverse", "pops_Missing");
        var zip = Path.Combine(Folder, "PowerOpsSeed.zip");
        SolutionZip.Create(folder, zip);
        File.Copy(ValidSettings, Path.ChangeExtension(zip, ".settings.json"));
        Reviewed(zip);
        MakePlan(new FakeTarget());
        Assert.Null(Digest);
        Denied("analyze found errors");
    }

    [Fact]
    public void A_nonsensical_or_oversized_review_never_supplies_a_digest()
    {
        Reviewed(SmallZip(Folder, "Solo"));
        var file = Path.Combine(Review, "review.md");
        foreach (var bytes in new byte[][] { [0xff, 0xfe, 0xff], new byte[PlanChecker.MaxFileBytes + 1] })
        {
            File.WriteAllBytes(file, bytes);
            MakePlan(new FakeTarget());
            Assert.Null(Digest);
            Denied("review.md");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_link_omitted_from_a_manifest_invalidates_the_reviewed_or_fresh_unpack(bool fresh)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Creating symbolic links needs a privilege on Windows.");
        var zip = SmallZip(Folder, "Solo");
        var reviewed = ReviewedUnpack(zip);
        var clean = Scratch("clean");
        System.IO.Compression.ZipFile.ExtractToDirectory(zip, clean);
        MakePlan(new FakeTarget(), new FakePac { UnpackFrom = clean });
        Assert.NotNull(Digest);
        void Link(string root) => File.CreateSymbolicLink(Path.Combine(root, "omitted.xml"), Path.Combine(Review, "plan.md"));
        if (!fresh)
        {
            Link(reviewed);
        }

        var pac = new FakePac { UnpackFrom = clean, AfterUnpack = fresh ? Link : null };
        var run = Guard(pac, apply: false);
        Assert.Empty(pac.Calls);
        Assert.Equal(1, run.Code);
        Assert.Contains("refused", run.Out);
        Assert.DoesNotContain(_root, run.Err + run.Out);
        UnpacksGone(pac, run);
    }
}