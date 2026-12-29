using PowerOps.Core.Plans;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Readers;

namespace PowerOps.Core.Tests.Plans;

public class PlanContractTests
{
    internal const string Minimal = """{"schemaVersion":1}""";
    internal static string Body(string json) => $"# Plan\n\n```powerops-contract\n{json}\n```\n";
    internal static string Plan(string json) => $"---\nstatus: approved\nreview: skipped\n---\n{Body(json)}";

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"schemaVersion":2}""")]
    [InlineData("""{"schemaVersion":1,"flowz":[]}""")]
    [InlineData("""{"schemaVersion":1,"flows":[{"name":"x","sate":"on"}]}""")]
    [InlineData("""{"schemaVersion":1,"roles":[{"name":"x","privileges":[{"table":"account","rights":["Typo"]}]}]}""")]
    [InlineData("""{"schemaVersion":1,"schemaVersion":1}""")]
    [InlineData("""{"schemaVersion":1,"flows":[{"name":"a","name":"b"}]}""")]
    [InlineData("""{"schemaVersion":1,"tables":[{"logicalName":"t","columns":[{}]}]}""")]
    [InlineData("""{"schemaVersion":1,"roles":[null]}""")]
    [InlineData("""{"schemaVersion":1,"flows":[{"name":"a","triggerScope":0}]}""")]
    [InlineData("""{"schemaVersion":1,"flows":[{"name":"a","state":"active"}]}""")]
    [InlineData("""{"schemaVersion":1,"solution":null}""")]
    [InlineData("""{"schemaVersion":1,"canvasApps":[{"name":"a","forbiddenHosts":["https://example.org"]}]}""")]
    [InlineData("""{"schemaVersion":1,"flowTests":[{"flow":"a","file":"../other.flowtest.json"}]}""")]
    [InlineData("""{"schemaVersion":1,"solution":{"version":"\uD800"}}""")]
    [InlineData("{")]
    public void Invalid_contract_blocks_status_and_sign_off(string json)
    {
        using var temp = new TempFolder().Write("plan.md", Plan(json));
        var file = Path.Combine(temp.Path, "plan.md");
        Assert.NotEmpty(PlanChecker.Check(file, temp.Path).Violations);
        Assert.Equal(1, PlanSignOff.Run(file, temp.Path, default).ExitCode);
        Assert.Equal(2, PlanSignOff.Run(file, temp.Path, default, preview: true).ExitCode);
        Assert.Equal(Plan(json), File.ReadAllText(file));
    }

    [Fact]
    public void A_single_fence_in_the_body_is_required_for_a_contract()
    {
        Assert.Null(PlanDocument.Parse(Plan(Minimal)).ContractError);
        Assert.NotNull(PlanDocument.Parse(Plan(Minimal) + Body(Minimal)).ContractError);
        Assert.NotNull(PlanDocument.Parse(Plan(Minimal)[..^4]).ContractError);
        Assert.NotNull(PlanDocument.Parse(Plan(Minimal + new string(' ', 128 * 1024))).ContractError);
        Assert.Null(PlanDocument.Parse("---\nstatus: draft\nreview: none\n---\n````markdown\n" + Body(Minimal) + "````\n").Contract);
    }

    [Fact]
    public void One_changed_contract_byte_invalidates_the_signed_body_and_stops_loading()
    {
        using var t = new TempFolder().Write("plan.md", Plan("""{"schemaVersion":1,"solution":{"version":"1"}}"""));
        var file = Path.Combine(t.Path, "plan.md");
        Assert.Equal(0, PlanSignOff.Run(file, t.Path, new DateOnly(2026, 1, 1)).ExitCode);
        var signed = PlanDocument.Parse(File.ReadAllText(file));
        Assert.Equal(signed.Header!.SignedOffHash, signed.BodyHash);
        File.WriteAllText(file, File.ReadAllText(file).Replace("\"version\":\"1\"", "\"version\":\"2\""));
        var edited = PlanDocument.Parse(File.ReadAllText(file));
        Assert.NotEqual(signed.BodyHash, edited.BodyHash);
        Assert.Equal("restore-plan", PlanChecker.Check(file, t.Path).Next.Action);
        var result = PlanConform.Evaluate(edited, () => throw new Exception("solution read"), () => throw new Exception("settings read"), null, true);
        Assert.True(result.PlanTampered);
        Assert.Equal(["C001", "C002"], result.Findings.Select(f => f.Id));
    }

    [Theory]
    [InlineData("<!--\n```powerops-contract\n{}\n```\n-->")]
    [InlineData("<!-- ```powerops-contract -->")]
    [InlineData("text <!-- first --> <!--\n```powerops-contract\n{}\n```\n-->")]
    [InlineData("> ```powerops-contract\n> {}\n> ```")]
    [InlineData("```powerops-contract other\n{}\n```")]
    [InlineData("  > > ~~~~ powerops-contract\n> > {}\n> > ~~~~")]
    public void Hidden_or_quoted_contract_invalidates_even_a_visible_contract(string decoy)
    {
        var doc = PlanDocument.Parse(Plan(Minimal) + decoy);
        Assert.Throws<InvalidDataException>(() => PlanContract.Block(doc));
        Assert.Null(doc.Contract);
        Assert.NotNull(doc.ContractError);
    }

    [Fact]
    public void Only_top_level_fences_bind_and_ordinary_fenced_examples_are_literal()
    {
        const string examples = "    ```powerops-contract\n    {}\n    ```\n````markdown\n<!--\n> ```powerops-contract\n```powerops-contract\n````\n";
        var plan = Plan(Minimal).Replace(Body(Minimal), examples);
        Assert.Null(PlanContract.Block(PlanDocument.Parse(plan)).Json);
        var real = PlanDocument.Parse(plan + $"   ~~~powerops-contract\n{Minimal}\n   ~~~\n");
        Assert.Null(real.ContractError);
        Assert.NotNull(real.Contract);
    }

    [Theory]
    [InlineData("implementing")]
    [InlineData("done")]
    public void Post_sign_off_requires_an_intact_hash_even_without_the_sign_off_option(string status)
    {
        foreach (var review in new[] { "skipped", "invalid" })
            foreach (var hash in new[] { "", "signed-off-hash: broken\n", $"signed-off-hash: {new string('0', 64)}\n" })
            {
                var doc = PlanDocument.Parse($"---\nstatus: {status}\nreview: {review}\n{hash}---\n{Body(Minimal)}");
                var result = PlanConform.Evaluate(doc, () => throw new Exception("solution read"), () => throw new Exception("settings read"), null, false);
                Assert.True(result.PlanTampered);
                Assert.Contains(result.Findings, f => f.Id == "C001" && f.Severity == "High");
            }
    }

    [Fact]
    public void Malformed_recorded_hash_still_reports_tamper()
    {
        var doc = PlanDocument.Parse("---\nstatus: signed-off\nreview: skipped\nsigned-off-hash: broken\n---\nbody");
        var report = PlanConform.Evaluate(doc, () => throw new Exception("solution read"), () => null, null, true);
        Assert.True(report.PlanTampered);
        Assert.Contains(report.Findings, f => f.Id == "C001" && f.Severity == "High");
    }

    [Fact]
    public async Task Concurrent_decisions_are_preserved_and_invalid_contract_replacement_is_atomic()
    {
        using var t = new TempFolder();
        var folder = Path.Combine(t.Path, "work");
        Assert.Equal(0, PlanAuthoring.Init(folder, null, null, "quick", null, false).ExitCode);
        var updates = Enumerable.Range(1, 8).Select(i => Task.Run(() =>
            PlanAuthoring.Log(folder, i.ToString(), $"Question {i}", "Proceed", "person", null, null), TestContext.Current.CancellationToken));
        Assert.All(await Task.WhenAll(updates), r => Assert.Equal(0, r.ExitCode));
        var journal = File.ReadAllText(Path.Combine(folder, "decisions.md"));
        for (var i = 1; i <= 8; i++) Assert.Contains($"Round {i}: Question {i}", journal);
        var plan = Path.Combine(folder, "plan.md");
        var before = File.ReadAllBytes(plan);
        t.Write("bad.json", "{");
        Assert.Equal(2, PlanAuthoring.Log(folder, null, null, null, null, null, Path.Combine(t.Path, "bad.json")).ExitCode);
        Assert.Equal(before, File.ReadAllBytes(plan));
    }

    [Theory]
    [InlineData("None", 0)]
    [InlineData("- nOnE", 0)]
    [InlineData("- None\n- Actual question", 2)]
    public void Sole_none_clears_either_heading(string items, int count)
    {
        var d = PlanDocument.Parse(Plan(Minimal) + $"## Open questions\n{items}\n## Admin questions\n{items}\n");
        Assert.Equal((count, count), (d.OpenQuestions, d.AdminQuestions));
    }

    [Fact]
    public void An_approved_plan_needs_a_current_review_and_a_signed_one_cannot_request_the_review_role()
    {
        using var t = new TempFolder();
        const string path = "docs/plans/demo/plan.md";
        var file = Path.Combine(t.Path, path);
        PlanNext Next() => PlanChecker.Check(file, t.Path).Next;
        t.Write(path, "---\nstatus: approved\nreview: done\n---\n# Plan\n");
        t.Write("docs/plans/demo/review.md", "No hash\n");
        Assert.Equal("review-plan", Next().Action);
        var hash = PlanChecker.Check(file, t.Path).BodyHash;
        t.Write("docs/plans/demo/review.md", $"plan-hash: {hash}\n");
        Assert.Equal("sign-off", Next().Action);
        Assert.Equal(0, PlanSignOff.Run(file, t.Path, new DateOnly(2026, 1, 1)).ExitCode);
        t.Write("docs/plans/demo/review.md", $"plan-hash: {new string('a', 64)}\n");
        Assert.Equal("reopen", Next().Action);
        Assert.Null(Next().Command);
        File.Delete(Path.Combine(t.Path, "docs/plans/demo/review.md"));
        Assert.Equal("reopen", Next().Action);
    }

    [Fact]
    public void A_current_review_with_an_open_High_calls_for_a_person_before_sign_off()
    {
        using var t = new TempFolder();
        t.Write("plan.md", Plan(Minimal).Replace("review: skipped", "review: done"));
        var file = Path.Combine(t.Path, "plan.md");
        var hash = PlanChecker.Check(file, t.Path).BodyHash;
        t.Write("review.md", $"plan-hash: {hash}\n### High\n#### Missing evidence\n- Resolution: pending\n");

        var next = PlanChecker.Check(file, t.Path).Next;
        Assert.Equal("resolve-high", next.Action);
        Assert.Null(next.Command);
        Assert.Equal(0, PlanSignOff.Run(file, t.Path, new DateOnly(2026, 1, 1), preview: true).ExitCode);
    }

    [Fact]
    public void An_explicit_review_skip_is_distinct_from_a_completed_review_that_has_no_hash()
    {
        using var t = new TempFolder();
        t.Write("plan.md", Plan(Minimal)).Write("review.md", $"plan-hash: {new string('a', 64)}\n");
        var report = PlanChecker.Check(Path.Combine(t.Path, "plan.md"), t.Path);
        Assert.Equal("sign-off", report.Next.Action);
        Assert.True(Assert.Single(report.Reports).Stale);
    }

    [Fact]
    public void Conform_guidance_includes_the_inputs_required_by_the_contract()
    {
        using var t = new TempFolder();
        const string contract = """
            {"schemaVersion":1,"environmentVariables":[{"schemaName":"x","vaultOnly":true}],"flowTests":[{"flow":"Notify"}]}
            """;
        t.Write("plan.md", Plan(contract));
        var file = Path.Combine(t.Path, "plan.md");
        Assert.Equal(0, PlanSignOff.Run(file, t.Path, new DateOnly(2026, 1, 1)).ExitCode);
        File.WriteAllText(file, File.ReadAllText(file).Replace("status: signed-off", "status: implementing"));
        var next = PlanChecker.Check(file, t.Path).Next;

        Assert.Equal("conform", next.Action);
        Assert.Contains("--settings <file>", next.Command);
        Assert.Contains("--flowtests <dir>", next.Command);
        Assert.Contains("--require-signed-off", next.Command);
    }

    [Theory]
    [InlineData("state: ready\n")]
    [InlineData("state: ready\ninput: build\nsolution-hash: unknown\n")]
    [InlineData("state: ready\ninput: build\nsolution-hash: HASH\n\n### High\n#### Still open\n- Resolution: pending\n")]
    [InlineData("state: ready\ninput: different\nsolution-hash: OTHER\n")]
    public void A_ready_label_does_not_establish_complete_reports(string security)
    {
        using var t = new TempFolder();
        t.Write("docs/plans/demo/plan.md", Plan(Minimal)).Write("build/data", "first").Write("different/data", "second");
        var file = Path.Combine(t.Path, "docs/plans/demo/plan.md");
        Assert.Equal(0, PlanSignOff.Run(file, t.Path, new DateOnly(2026, 1, 1)).ExitCode);
        File.WriteAllText(file, File.ReadAllText(file).Replace("status: signed-off", "status: done"));
        var hash = PlanChecker.Check(file, t.Path).BodyHash;
        var digest = Manifest.Read(Path.Combine(t.Path, "build")).Digest;
        var other = Manifest.Read(Path.Combine(t.Path, "different")).Digest;
        t.Write("docs/plans/demo/verify.md", $"plan-hash: {hash}\nstate: ready\ninput: build\nsolution-hash: {digest}\n");
        t.Write("docs/plans/demo/security-solution.md", $"plan-hash: {hash}\n" + security.Replace("HASH", digest).Replace("OTHER", other));
        Assert.Equal("security-solution", PlanChecker.Check(file, t.Path).Next.Action);
    }

    [Fact]
    public void Next_tracks_questions_approval_reviews_build_and_cleanup()
    {
        using var t = new TempFolder();
        const string folder = "docs/plans/demo/";
        var file = Path.Combine(t.Path, folder + "plan.md");
        t.Write("build/data", "current");
        var digest = Manifest.Read(Path.Combine(t.Path, "build")).Digest;
        string Next() => PlanChecker.Check(file, t.Path).Next.Action;
        void Write(string status, string review, string body = "") => t.Write(folder + "plan.md", $"---\nstatus: {status}\nreview: {review}\n---\n{body}");
        Write("bad", "none"); Assert.Equal("repair-header", Next());
        Write("draft", "none", "## Admin questions\n- Owner?\n"); Assert.Equal("answer-questions", Next());
        Write("draft", "none"); Assert.Equal("approve", Next());
        Write("approved", "none"); Assert.Equal("review-plan", Next());
        Write("draft", "skipped"); Assert.Equal("approve", Next());
        Write("approved", "skipped", "## Screens\nApproval screen\n"); Assert.Equal("resolve-violations", Next());
        Write("approved", "skipped", "see https://dev.example/"); Assert.Equal("resolve-violations", Next());
        Write("approved", "done", Body(Minimal));
        t.Write(folder + "review.md", $"plan-hash: {new string('a', 64)}\n");
        Assert.Equal("review-plan", Next());
        var hash = PlanDocument.Parse(File.ReadAllText(file)).BodyHash;
        t.Write(folder + "review.md", $"plan-hash: {hash}\n");
        Assert.Equal("sign-off", Next());
        Assert.Equal(0, PlanSignOff.Run(file, t.Path, new DateOnly(2026, 1, 1)).ExitCode);
        Assert.Equal("build", Next());
        File.WriteAllText(file, File.ReadAllText(file).Replace("status: signed-off", "status: implementing"));
        Assert.Equal("conform", Next());
        t.Write(folder + "verify.md", $"state: ready\nplan-hash: {new string('b', 64)}\n");
        Assert.Equal("verify", Next());
        t.Write(folder + "verify.md", $"state: ready\nplan-hash: {hash}\ninput: build\nsolution-hash: {digest}\n");
        Assert.Equal("security-solution", Next());
        t.Write(folder + "security-solution.md", $"state: ready\nplan-hash: {hash}\ninput: build\nsolution-hash: {digest}\n");
        Assert.Equal("complete", Next());
        t.Write(folder + "writes.md", "| Item | Cleanup |\n|---|---|\n| app | remove |");
        Assert.Equal("cleanup", Next());
    }
}