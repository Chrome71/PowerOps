using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

using PowerOps.Core.Rules;

namespace PowerOps.Core.Output;

public static partial class TextReport
{
    /// <summary>Writes the human-readable report with "\n" line endings on every OS.</summary>
    public static void Write(AnalysisResult result, TextWriter writer)
    {
        foreach (var s in result.Solutions)
        {
            var sol = s.Solution;
            writer.Write($"{Clean(s.Path)}: {Clean(sol.UniqueName)} {Clean(sol.Version)} (publisher {Clean(sol.Publisher.UniqueName)}, prefix {Clean(sol.Publisher.Prefix)})\n");
            foreach (var required in s.Requires)
            {
                writer.Write($"  requires {Clean(required)}\n");
            }

            foreach (var f in s.Findings)
            {
                var severity = f.Severity == Severity.Error ? "error" : "warning";
                writer.Write($"  {severity} {f.RuleId} {Clean(f.File)}: {Clean(f.Message)}\n");
            }

            if (s.Findings.Count == 0)
            {
                writer.Write("  no findings\n");
            }
        }

        writer.Write(Summary(result) + "\n");
    }

    private const int MaxNotes = 20;

    /// <summary>One "note:" line on <paramref name="error"/> for each link a load skipped, so a check does not pass with less read than the user thinks. At most 20; a last line counts the rest.</summary>
    public static void WriteNotes(IEnumerable<string> skippedLinks, TextWriter error)
    {
        var links = skippedLinks.ToList();
        foreach (var link in links.Take(MaxNotes))
        {
            error.WriteLine($"note: {Clean(link)}: a link inside the solution, not followed and not read");
        }

        if (links.Count > MaxNotes)
        {
            error.WriteLine($"note: and {links.Count - MaxNotes} more links, not followed and not read");
        }
    }

    /// <summary>One "note:" line per check a rule did not do because the export lacks its input. At most 20 across all solutions; a last line counts the rest.</summary>
    public static void WriteNotChecked(AnalysisResult result, TextWriter error)
    {
        var notes = result.Solutions.SelectMany(s => s.NotChecked.Select(line => (s.Path, Line: line))).ToList();
        foreach (var (path, line) in notes.Take(MaxNotes))
        {
            error.WriteLine($"note: {Clean(path)}: {Clean(line)}");
        }

        if (notes.Count > MaxNotes)
        {
            var rules = notes.Skip(MaxNotes).Select(n => n.Line.Split(' ')[0]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
            error.WriteLine($"note: and {notes.Count - MaxNotes} more checks not done ({Clean(string.Join(", ", rules))})");
        }
    }

    /// <summary>One "note:" line per item a command did not compare (M50). At most 20; a last line counts the rest, which the JSON lists.</summary>
    public static void WriteNotCompared(IReadOnlyList<string> lines, TextWriter error)
    {
        foreach (var line in lines.Take(MaxNotes))
        {
            error.WriteLine($"note: {Clean(line)}");
        }

        if (lines.Count > MaxNotes)
        {
            error.WriteLine($"note: and {lines.Count - MaxNotes} more not compared (--format json lists them all)");
        }
    }

    internal static string Summary(AnalysisResult result) =>
        $"{Count(result.Solutions.Count, "solution")}, {Count(result.Errors, "error")}, {Count(result.Warnings, "warning")}{(result.Baselined > 0 ? $", {result.Baselined} baselined" : "")}";

    // A hostile solution must not forge lines (or "::error::" workflow commands) or reorder the text (bidi controls) in the report.
    // Walks code points, so characters outside the BMP (the tag characters U+E0000..) are judged whole. Control characters and the line and
    // paragraph separators become spaces; format characters (category Cf) are dropped, except the joiners U+200C and U+200D, which emoji sequences and Persian words need.
    // Whole ANSI CSI (ESC [ or C1 CSI, ECMA-48 parameter bytes 0x30-0x3F) and OSC (ESC ], ended by BEL, ESC \ or the C1 ST) sequences go first, so no "[31m" or a hyperlink's target is left behind.
    public static string Clean(string? text)
    {
        var result = new StringBuilder();
        foreach (var rune in Escape().Replace(text ?? "", "").EnumerateRunes())
        {
            switch (Rune.GetUnicodeCategory(rune))
            {
                case UnicodeCategory.Control or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator:
                    result.Append(' ');
                    break;
                case UnicodeCategory.Format when rune.Value is not (0x200C or 0x200D):
                    break;
                default:
                    result.Append(rune.ToString());
                    break;
            }
        }

        return result.ToString();
    }

    /// <summary><see cref="Clean"/>, then the name redaction of <c>inventory</c>: URLs, GUIDs, long hex runs and email addresses replaced. For a name read from pac's output.</summary>
    public static string CleanRedacted(string? text) => InventoryReport.Redact(Clean(text));

    [GeneratedRegex(@"\x1b\[[0-?]*[ -/]*[@-~]|\u009b[0-?]*[ -/]*[@-~]|\x1b\].*?(?:\x07|\x1b\\|\u009c)", RegexOptions.NonBacktracking)]
    private static partial Regex Escape();

    private static string Count(int n, string noun) => $"{n} {noun}{(n == 1 ? "" : "s")}";
}