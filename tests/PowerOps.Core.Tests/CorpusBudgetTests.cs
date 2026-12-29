using PowerOps.Core.Dlp;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests;

/// <summary>
/// A regression budget over the whole fixture corpus: the exact findings per rule and the DLP verdicts under a permissive and a strict policy.
/// A rule, reader or fixture change that moves a count fails here first; update the pinned numbers only when the change is meant.
/// </summary>
public class CorpusBudgetTests
{
    private static readonly string Fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");

    private static string Summary(IEnumerable<(string Key, int Count)> counts) =>
        string.Join("\n", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Count}"));

    [Fact]
    public void Analyze_finds_the_pinned_number_of_findings_per_rule_across_the_fixtures()
    {
        var result = AnalysisResult.Run([Fixtures], Golden.RepoRoot);
        var perRule = result.Solutions.SelectMany(s => s.Findings).GroupBy(f => $"{f.RuleId} {f.Severity}").Select(g => (g.Key, g.Count()));

        Assert.Equal(PinnedFindings, Summary(perRule));
        Assert.Equal((PinnedSolutions, PinnedErrors, PinnedWarnings), (result.Solutions.Count, result.Errors, result.Warnings));
    }

    [Theory]
    [InlineData("complete-permitted.json")]
    [InlineData("split-groups.json")]
    public void Dlp_gives_the_pinned_verdicts_across_the_fixtures(string policy)
    {
        var solutions = AnalysisResult.LoadFound(SolutionDiscovery.Find(Fixtures), Golden.RepoRoot);
        var evaluation = DlpEvaluator.Evaluate(DlpSnapshot.Load(Path.Combine(Fixtures, "dlp", policy)), solutions);
        var perResult = evaluation.Resources.GroupBy(r => $"{r.Kind} {r.Result}").Select(g => (g.Key, g.Count()));

        Assert.Equal(PinnedDlp[policy], $"overall={evaluation.Result}\n{Summary(perResult)}");
    }

    private const int PinnedSolutions = 32;
    private const int PinnedErrors = 1;
    private const int PinnedWarnings = 79;

    private const string PinnedFindings =
        "PO005 Warning=6\n" +
        "PO006 Warning=2\n" +
        "PO007 Warning=6\n" +
        "PO008 Warning=10\n" +
        "PO009 Warning=10\n" +
        "PO010 Warning=1\n" +
        "PO011 Warning=6\n" +
        "PO012 Warning=2\n" +
        "PO014 Warning=1\n" +
        "PO016 Warning=7\n" +
        "PO017 Warning=1\n" +
        "PO027 Error=1\n" +
        "PO030 Warning=2\n" +
        "PO032 Warning=2\n" +
        "PO033 Warning=3\n" +
        "PO034 Warning=5\n" +
        "PO035 Warning=2\n" +
        "PO037 Warning=7\n" +
        "PO038 Warning=1\n" +
        "PO039 Warning=1\n" +
        "PO040 Warning=1\n" +
        "PO041 Warning=1\n" +
        "PO042 Warning=2";

    // complete-permitted.json allows Dataverse and Approvals together (permissive); split-groups.json blocks Dataverse tenant-wide (strict).
    private static readonly Dictionary<string, string> PinnedDlp = new()
    {
        ["complete-permitted.json"] =
            "overall=prohibited\n" +
            "agentTool incomplete=6\n" +
            "canvasApp permitted=2\n" +
            "canvasApp prohibited=1\n" +
            "connectionReference permitted=4\n" +
            "flow incomplete=23\n" +
            "flow permitted=7\n" +
            "flow prohibited=8",
        ["split-groups.json"] =
            "overall=prohibited\n" +
            "agentTool incomplete=6\n" +
            "canvasApp prohibited=3\n" +
            "connectionReference permitted=3\n" +
            "connectionReference prohibited=1\n" +
            "flow incomplete=14\n" +
            "flow prohibited=24",
    };
}