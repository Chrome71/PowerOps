using PowerOps.Core.Plans;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Plans;

public class PlanStatusReportTests
{
    private static string Plan(string status, string review, string body, string extra = "") =>
        $"---\nstatus: {status}\nreview: {review}\nsigned-off: null\nsigned-off-hash: null\nenvironment: null\n{extra}---\n{body}";

    [Fact]
    public void Json_matches_golden()
    {
        using var t = new TempFolder();
        t.Write("docs/plans/clean/plan.md", Plan("draft", "pending", "# Plan\n\n## Open questions\n- one\n"));
        t.Write("docs/plans/clean/writes.md", "| # | Cleanup |\n|---|---|\n| 1 | open: a draft app module |\n| 2 | none |\n");
        t.Write("docs/plans/clean-v2/plan.md", Plan("draft", "pending", "# Plan\n", "depth: deep\nsupersedes: clean\n"));
        t.Write("docs/plans/trouble/plan.md", Plan("approved", "done", "# Plan\n\nsee https://contoso.example/x\n"));
        t.Write("docs/plans/trouble/review.md", $"plan-hash: {new string('a', 64)}\n");
        t.Write("solutions/demo/Other/Solution.xml", "<ImportExportXml />\n");
        var digest = Manifest.Read(Path.Combine(t.Path, "solutions", "demo")).Digest;
        t.Write("docs/plans/trouble/verify.md", $"state: ready\ninput: solutions/demo\nsolution-hash: {digest}\n");

        var plans = PlanChecker.Discover(t.Path).Select(f => PlanChecker.Check(f, t.Path)).ToList();
        var w = new StringWriter();
        PlanStatusReport.WriteJson(plans, w);

        Assert.Equal(1, plans.Sum(p => p.Violations.Count));
        Assert.Single(plans[2].Warnings);
        Golden.Verify(w.ToString(), "plan-status.json");
    }

    [Fact]
    public void Text_prints_one_line_per_report_under_its_plan_with_null_shown_plainly_and_values_cleaned()
    {
        using var t = new TempFolder();
        t.Write("docs/plans/demo/plan.md", Plan("draft", "pending", "# Plan\n"));
        t.Write("docs/plans/demo/review.md", "findings\n");
        t.Write("docs/plans/demo/verify.md", $"state: ready\nplan-hash: {PlanChecker.Check(Path.Combine(t.Path, "docs", "plans", "demo", "plan.md"), t.Path).BodyHash}\ninput: a/b\n");
        t.Write("docs/plans/demo/security-solution.md", "state: ok\u2028::error::forged\u001b[31m\n");

        var w = new StringWriter();
        PlanStatusReport.WriteText([PlanChecker.Check(Path.Combine(t.Path, "docs", "plans", "demo", "plan.md"), t.Path)], w);

        Assert.Equal(
            "docs/plans/demo: draft, review pending, 0 open questions, 0 admin questions\n"
            + "  next approve: Obtain plan approval.\n"
            + "  report review.md: stale (plan) null\n"
            + "  report security-solution.md: state 'ok ::error::forged', stale (plan) null, input null, solution-hash unknown, stale (solution) unknown\n"
            + "  report verify.md: state 'ready', stale (plan) false, input 'a/b', solution-hash unknown, stale (solution) unknown\n"
            + "  warning: review.md has no plan-hash line\n"
            + "  warning: security-solution.md has an unknown state 'ok ::error::forged' (expected ready, blocked, failed or dropped)\n"
            + "1 plan, 0 violations, 2 warnings\n",
            w.ToString().Replace("\r\n", "\n"));
    }

    [Fact]
    public void Only_review_md_leaves_out_a_missing_state()
    {
        using var t = new TempFolder();
        t.Write("docs/plans/a/plan.md", Plan("draft", "pending", "# Plan\n"));
        t.Write("docs/plans/a/review.md", "state: ready\n");
        t.Write("docs/plans/a/verify.md", "findings\n");

        var w = new StringWriter();
        PlanStatusReport.WriteText([PlanChecker.Check(Path.Combine(t.Path, "docs", "plans", "a", "plan.md"), t.Path)], w);

        var text = w.ToString().Replace("\r\n", "\n");
        Assert.Contains("  report review.md: state 'ready', stale (plan) null\n", text);
        Assert.Contains("  report verify.md: state null, stale (plan) null, input null,", text);
    }

    [Fact]
    public void Text_lists_the_journal_after_the_reports_and_says_when_it_was_not_read()
    {
        using var t = new TempFolder();
        t.Write("docs/plans/a/plan.md", Plan("draft", "pending", "# Plan\n"));
        t.Write("docs/plans/a/review.md", "findings\n");
        t.Write("docs/plans/a/writes.md", "| # | Cleanup |\n|---|---|\n| 1 | open: a draft\u2028::error::x |\n");
        t.Write("docs/plans/b/plan.md", Plan("draft", "pending", "# Plan\n"));
        t.Write("docs/plans/b/writes.md", "\0");
        t.Write("docs/plans/c/plan.md", Plan("draft", "pending", "# Plan\n"));
        t.Write("docs/plans/c/writes.md", "| # | Cleanup |\n|---|---|\n| 1 | none |\n| 2 | done: the person |\n");

        var w = new StringWriter();
        PlanStatusReport.WriteText([.. PlanChecker.Discover(t.Path).Select(f => PlanChecker.Check(f, t.Path))], w);

        Assert.Equal(
            "docs/plans/a: draft, review pending, 0 open questions, 0 admin questions\n"
            + "  next approve: Obtain plan approval.\n"
            + "  report review.md: stale (plan) null\n"
            + "  writes writes.md: 1 entry, 1 open cleanup\n"
            + "  warning: review.md has no plan-hash line\n"
            + "docs/plans/b: draft, review pending, 0 open questions, 0 admin questions\n"
            + "  next approve: Obtain plan approval.\n"
            + "  writes writes.md: not read\n"
            + "  warning: docs/plans/b/writes.md: a binary file, not read\n"
            + "docs/plans/c: draft, review pending, 0 open questions, 0 admin questions\n"
            + "  next approve: Obtain plan approval.\n"
            + "  writes writes.md: 2 entries, 0 open cleanups\n"
            + "3 plans, 0 violations, 2 warnings\n",
            w.ToString().Replace("\r\n", "\n"));
    }

    [Fact]
    public void Text_and_json_mark_invalid_sign_off_and_leave_valid_or_unread_plain()
    {
        using var t = new TempFolder();
        var body = "# Plan\n";
        t.Write("docs/plans/a-draft/plan.md", Plan("draft", "pending", body));
        t.Write("docs/plans/b-changed/plan.md", $"---\nstatus: signed-off\nreview: skipped\nsigned-off: 2026-10-19\nsigned-off-hash: {new string('a', 64)}\nenvironment: null\n---\n# Plan\nedited\n");
        t.Write("docs/plans/c-without-tool/plan.md", Plan("implementing", "skipped", body));
        t.Write("docs/plans/d-done-changed/plan.md", $"---\nstatus: done\nreview: skipped\nsigned-off: 2026-10-19\nsigned-off-hash: {new string('a', 64)}\nenvironment: null\n---\n# Plan\nedited\n");
        t.Write("docs/plans/e-bad/plan.md", "---\nstatus: draft\n# Plan\n");

        var plans = PlanChecker.Discover(t.Path).Select(f => PlanChecker.Check(f, t.Path)).ToList();
        var textOut = new StringWriter();
        PlanStatusReport.WriteText(plans, textOut);
        var text = textOut.ToString().Replace("\r\n", "\n");

        Assert.Contains("docs/plans/a-draft: draft, review pending,", text);
        Assert.Contains("docs/plans/b-changed: signed-off (not valid: changed since sign-off), review skipped,", text);
        Assert.Contains("docs/plans/c-without-tool: implementing (not valid: signed without the tool), review skipped,", text);
        Assert.Contains("docs/plans/d-done-changed: done (not valid: changed since sign-off), review skipped,", text);
        Assert.Contains("docs/plans/e-bad: malformed header\n", text);

        var jsonOut = new StringWriter();
        PlanStatusReport.WriteJson(plans, jsonOut);
        var json = jsonOut.ToString();
        Assert.Contains("\"signedOff\": \"2026-10-19\",\n      \"signOff\": \"changed\"", json.Replace("\r\n", "\n"));
        Assert.Contains("\"signOff\": \"without-tool\"", json);
        Assert.Contains("\"signOff\": \"unread\"", json);
    }

    [Fact]
    public void Json_reports_openHigh_counts_and_null_for_unread_reports()
    {
        using var t = new TempFolder();
        t.Write("docs/plans/open-high/plan.md", Plan("draft", "pending", "# Plan\n"));
        t.Write("docs/plans/open-high/review.md", "## Findings\n\n### High\n\n#### R1. Clean\n- Resolution: fixed\n");
        t.Write(
            "docs/plans/open-high/verify.md",
            "state: ready\n\n## Findings\n\n### High\n\n#### V1. Open one\n- Resolution: open\n\n#### V2. Closed\n- Resolution: resolved\n\n#### V3. No line\n");
        t.Write("docs/plans/open-high/security-solution.md", "\0");

        var plans = PlanChecker.Discover(t.Path).Select(f => PlanChecker.Check(f, t.Path)).ToList();
        var w = new StringWriter();
        PlanStatusReport.WriteJson(plans, w);
        using var doc = System.Text.Json.JsonDocument.Parse(w.ToString());
        var reports = doc.RootElement.GetProperty("plans")[0].GetProperty("reports");

        Assert.Equal(0, reports[0].GetProperty("openHigh").GetInt32());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, reports[1].GetProperty("openHigh").ValueKind);
        Assert.Equal(2, reports[2].GetProperty("openHigh").GetInt32());
    }
}