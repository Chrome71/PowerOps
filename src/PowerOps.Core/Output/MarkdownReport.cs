using System.Text;

using PowerOps.Core.Rules;

namespace PowerOps.Core.Output;

public static class MarkdownReport
{
    /// <summary>GitHub rejects PR comments over 65,536 characters; stay well below, as <see cref="DiffReport.MarkdownLimit"/> does.</summary>
    public const int Limit = 60_000;

    /// <summary>
    /// Writes a GitHub-flavoured Markdown report (for job summaries and PR comments) with "\n" line endings. A report longer than <paramref name="maxChars"/> becomes an excerpt:
    /// the summary, then one table of whole rows, errors first, and a note on how many findings it left out.
    /// </summary>
    public static void Write(AnalysisResult result, TextWriter writer) => Write(result, writer, Limit);

    /// <inheritdoc cref="Write(AnalysisResult, TextWriter)"/>
    public static void Write(AnalysisResult result, TextWriter writer, int maxChars)
    {
        var full = new StringWriter();
        WriteFull(result, full);
        writer.Write(full.GetStringBuilder().Length <= maxChars ? full.ToString() : Excerpt(result, maxChars));
    }

    private static string Excerpt(AnalysisResult result, int maxChars)
    {
        var findings = result.Solutions
            .SelectMany(s => s.Findings.Select(f => (Solution: s.Solution.UniqueName, Finding: f)))
            .OrderBy(x => x.Finding.Severity == Severity.Error ? 0 : 1)
            .ToList();
        string More(int shown) =>
            $"\n_Showing {shown} of {findings.Count} findings, errors first, and no not-checked notes, to fit in a pull request comment. Use `--format json` or `--out` for the full report._\n";

        var text = new StringBuilder($"## PowerOps analyze\n\n**{TextReport.Summary(result)}**\n\n| Severity | Rule | Solution | File | Message | Fix |\n|---|---|---|---|---|---|\n");
        var reserve = More(findings.Count).Length;
        var shown = 0;
        foreach (var (solution, f) in findings)
        {
            var row = $"| {(f.Severity == Severity.Error ? "error" : "warning")} | [{f.RuleId}]({Analyzer.HelpUri(f.RuleId)}) | {DiffReport.Escape(solution)} | {DiffReport.Escape(f.File)} | {DiffReport.Escape(f.Message)} | {DiffReport.Escape(Analyzer.Find(f.RuleId)?.Fix)} |\n";
            if (text.Length + row.Length + reserve > maxChars)
            {
                break;
            }

            text.Append(row);
            shown++;
        }

        return text.Append(More(shown)).ToString();
    }

    private static void WriteFull(AnalysisResult result, TextWriter writer)
    {
        writer.Write($"## PowerOps analyze\n\n**{TextReport.Summary(result)}**\n");
        foreach (var s in result.Solutions)
        {
            var sol = s.Solution;
            writer.Write($"\n### {Escape(s.Path)}: {Escape(sol.UniqueName)} {Escape(sol.Version)}\n\n");
            if (s.Findings.Count == 0)
            {
                writer.Write("No findings.\n");
            }
            else
            {
                writer.Write("| Severity | Rule | File | Message | Fix |\n|---|---|---|---|---|\n");
                foreach (var f in s.Findings)
                {
                    var severity = f.Severity == Severity.Error ? "error" : "warning";
                    writer.Write($"| {severity} | [{f.RuleId}]({Analyzer.HelpUri(f.RuleId)}) | {Escape(f.File)} | {Escape(f.Message)} | {Escape(Analyzer.Find(f.RuleId)?.Fix)} |\n");
                }
            }

            if (s.NotChecked.Count > 0)
            {
                writer.Write("\nNot checked:\n\n");
                foreach (var line in s.NotChecked)
                {
                    writer.Write($"- {Escape(line)}\n");
                }
            }
        }
    }

    internal const string Specials = "\\|*_[]<>`&";

    // Everything from the solution is untrusted: TextReport.Clean turns control characters into spaces and drops bidi and other format characters, Markdown/HTML syntax is backslash-escaped, and a zero-width
    // space after '@' and '#' and inside '://' and after 'www' before '.' stops a mention, an issue reference or an autolink; '&' is escaped so an entity such as &commat; cannot decode into '@'. Clean runs first and never over this output: it strips that space.
    internal static string Escape(string? text)
    {
        text = TextReport.Clean(text);
        var result = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (Specials.Contains(c))
            {
                result.Append('\\').Append(c);
            }
            else if (c is '@' or '#')
            {
                result.Append(c).Append('\u200B');
            }
            else if (c == ':' && string.CompareOrdinal(text, i + 1, "//", 0, 2) == 0)
            {
                result.Append(":/\u200B");
                i++;
            }
            else if (c == '.' && i >= 3 && string.Compare(text, i - 3, "www", 0, 3, StringComparison.OrdinalIgnoreCase) == 0)
            {
                result.Append('\u200B').Append(c);
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }
}