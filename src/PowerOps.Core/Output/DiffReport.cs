using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

using PowerOps.Core.Diff;
using PowerOps.Core.Model;

namespace PowerOps.Core.Output;

public static class DiffReport
{
    /// <summary>GitHub rejects PR comments over 65,536 characters; stay well below.</summary>
    public const int MarkdownLimit = 60_000;

    private const int MaxCell = 200;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static void WriteText(DiffResult result, TextWriter writer)
    {
        writer.Write(Header(result, TextReport.Clean) + "\n");
        foreach (var c in result.Changes)
        {
            var risk = c.Risks.Count == 0 ? "" : $" [risk: {string.Join(", ", c.Risks)}]";
            writer.Write($"  {Verb(c.Kind)} {c.Component} {TextReport.Clean(Label(c))}{(c.Detail is null ? "" : ": " + TextReport.Clean(c.Detail))}{risk}\n");
        }

        writer.Write(Summary(result) + "\n");
    }

    /// <summary>Writes the JSON report (stable property order, "\n" line endings, trailing newline).</summary>
    public static void WriteJson(DiffResult result, TextWriter writer)
    {
        var doc = new Doc(
            JsonOutput.DiffSchemaVersion,
            Readers.CanonicalXml.CanonicalizerVersion,
            new Sol(result.Old.UniqueName, result.Old.Version),
            new Sol(result.New.UniqueName, result.New.Version),
            result.Changes.Select(c => new Item(c.Kind, c.Component, c.Key, c.Name, c.Detail, c.Risks, c.Mode, c.BeforeDigest, c.AfterDigest)).ToList(),
            result.NotCompared,
            new Counts(Count(result, ChangeKind.Added), Count(result, ChangeKind.Removed), Count(result, ChangeKind.Changed)),
            result.Complete,
            result.Unread,
            result.Uncompared);
        writer.Write(JsonSerializer.Serialize(doc, Options) + "\n");
    }

    /// <summary>
    /// Writes a GitHub-flavoured Markdown report with "\n" line endings, at most <paramref name="maxChars"/> long, in chars and in UTF-8 bytes, once the fixed parts (header, summary, risk legend, table head) fit.
    /// When everything doesn't fit, the not-compared list takes at most 20 lines and a quarter of the room left (all of it when there are no changes), the rows with a risk
    /// other than `same-version` come first, and each cut list ends at a whole line with a note saying how many it left out.
    /// </summary>
    public static void WriteMarkdown(DiffResult result, TextWriter writer, int maxChars = MarkdownLimit)
    {
        var head = $"## PowerOps diff\n\n**{Escape(Header(result, s => s))}**\n\n{Escape(Summary(result))}\n";
        var table = result.Changes.Count == 0
            ? ""
            : string.Concat(result.Changes.SelectMany(c => c.Risks).Distinct().Order(StringComparer.Ordinal).Select(id => $"\n- `{id}`: {Risk.Describe(id)}"))
                + "\n\n| Change | Component | Name | Detail | Risk |\n|---|---|---|---|---|\n";
        const string ListHead = "\n**Not compared:**\n\n";
        static string ListMore(int n) => $"- and {n} more. Use `--format json` for the full list.\n";
        static string RowsMore(int n) => $"\n_{n} more changes not shown, to fit in a pull request comment. Use `--format json` for the full list._\n";

        var lines = result.NotCompared.Select(l => $"- {MarkdownReport.Escape(l)}\n").ToList();
        var rows = result.Changes.Select(c => (Change: c, Text: $"| {Verb(c.Kind)} | {c.Component} | {Escape(Label(c))} | {Escape(c.Detail)} | {string.Join(" ", c.Risks.Select(r => $"`{r}`"))} |\n")).ToList();
        var room = maxChars - Size(head) - Size(table);
        var listFull = lines.Count == 0 ? 0 : ListHead.Length + lines.Sum(Size);
        var rowsFull = rows.Sum(r => Size(r.Text));

        // Before the table, so a cut table never drops it.
        var list = new StringBuilder();
        var listSize = 0;
        if (lines.Count > 0)
        {
            var rowsFit = listFull + rowsFull <= room;
            var cap = rows.Count == 0 || rowsFit ? room - Math.Min(rowsFull, room) : Math.Max(room / 4, room - rowsFull - RowsMore(rows.Count).Length);
            var maxLines = rows.Count == 0 || rowsFit ? lines.Count : Math.Min(20, lines.Count);
            list.Append(ListHead);
            if (maxLines == lines.Count && listFull <= cap)
            {
                lines.ForEach(l => list.Append(l));
                listSize = listFull;
            }
            else
            {
                var listed = 0;
                var reserve = ListMore(lines.Count).Length;
                listSize = ListHead.Length;
                while (listed < maxLines && listSize + Size(lines[listed]) + reserve <= cap)
                {
                    listSize += Size(lines[listed]);
                    list.Append(lines[listed++]);
                }

                list.Append(ListMore(lines.Count - listed));
                listSize += ListMore(lines.Count - listed).Length;
            }
        }

        var text = new StringBuilder(head).Append(list).Append(table);
        room -= listSize;
        if (rowsFull <= room)
        {
            rows.ForEach(r => text.Append(r.Text));
        }
        else
        {
            // Stable: the changes that carry a real risk first, each group in its usual order.
            var reserve = RowsMore(rows.Count).Length;
            var shown = 0;
            foreach (var row in rows.OrderBy(r => r.Change.Risks.Any(id => id != Risk.SameVersion) ? 0 : 1))
            {
                var size = Size(row.Text);
                if (size + reserve > room)
                {
                    break;
                }

                text.Append(row.Text);
                room -= size;
                shown++;
            }

            text.Append(RowsMore(rows.Count - shown));
        }

        writer.Write(text.ToString());
    }

    // UTF-8 bytes, never fewer than UTF-16 chars, so a size within the limit keeps both within it.
    private static int Size(string s) => Encoding.UTF8.GetByteCount(s);

    private static string Header(DiffResult r, Func<string, string> clean) =>
        $"{clean(r.Old.UniqueName)} {clean(r.Old.Version)} → {clean(r.New.UniqueName)} {clean(r.New.Version)}";

    private static string Summary(DiffResult r) =>
        r.Changes.Count == 0
            ? r.NotCompared.Count == 0
                ? "no changes"
                : $"no changes in the parts compared; {r.NotCompared.Count} not compared"
            : $"{r.Changes.Count} change{(r.Changes.Count == 1 ? "" : "s")} ({Count(r, ChangeKind.Added)} added, {Count(r, ChangeKind.Removed)} removed, {Count(r, ChangeKind.Changed)} changed)";

    private static int Count(DiffResult r, ChangeKind kind) => r.Changes.Count(c => c.Kind == kind);

    private static string Verb(ChangeKind kind) => kind.ToString().ToLowerInvariant();

    private static string Label(Change c) => c.Name is null ? c.Key : $"{c.Name} ({c.Key})";

    // Escapes first, then caps the escaped length; a surrogate pair or a backslash escape is never split.
    internal static string Escape(string? text)
    {
        var escaped = MarkdownReport.Escape(text);
        if (escaped.Length <= MaxCell)
        {
            return escaped;
        }

        var cut = 0;
        while (cut < escaped.Length)
        {
            var pair = cut + 1 < escaped.Length && (char.IsHighSurrogate(escaped[cut]) || (escaped[cut] == '\\' && MarkdownReport.Specials.Contains(escaped[cut + 1])));
            var size = pair ? 2 : 1;
            if (cut + size > MaxCell)
            {
                break;
            }

            cut += size;
        }

        return escaped[..cut] + "…";
    }

    private sealed record Doc(
        int SchemaVersion,
        int CanonicalizerVersion,
        Sol Old,
        Sol New,
        IReadOnlyList<Item> Changes,
        IReadOnlyList<string> NotCompared,
        Counts Summary,
        bool Complete,
        IReadOnlyList<UnreadEntry> Unread,
        IReadOnlyList<UncomparedEntry> Uncompared);

    private sealed record Sol(string UniqueName, string Version);

    private sealed record Item(
        ChangeKind Kind,
        string Component,
        string Key,
        string? Name,
        string? Detail,
        IReadOnlyList<string> Risks,
        string Mode,
        string? BeforeDigest,
        string? AfterDigest);

    private sealed record Counts(int Added, int Removed, int Changed);
}