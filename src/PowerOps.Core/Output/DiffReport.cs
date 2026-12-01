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

    /// <summary>Writes a GitHub-flavoured Markdown report with "\n" line endings. Stops at a whole row before <paramref name="maxChars"/> and says how many changes were left out.</summary>
    public static void WriteMarkdown(DiffResult result, TextWriter writer, int maxChars = MarkdownLimit)
    {
        var text = new StringBuilder($"## PowerOps diff\n\n**{Escape(Header(result, s => s))}**\n\n{Escape(Summary(result))}\n");
        // Reserve room for the note that is appended when rows are left out.
        const int Reserve = 300;

        // Before the table, so a cut table never drops it.
        if (result.NotCompared.Count > 0)
        {
            text.Append("\n**Not compared:**\n\n");
            var listed = 0;
            foreach (var line in result.NotCompared.Select(l => $"- {MarkdownReport.Escape(l)}\n"))
            {
                if (text.Length + line.Length + Reserve > maxChars)
                {
                    break;
                }

                text.Append(line);
                listed++;
            }

            if (listed < result.NotCompared.Count)
            {
                text.Append($"- and {result.NotCompared.Count - listed} more. Use `--format json` for the full list.\n");
            }
        }

        if (result.Changes.Count > 0)
        {
            foreach (var id in result.Changes.SelectMany(c => c.Risks).Distinct().Order(StringComparer.Ordinal))
            {
                text.Append($"\n- `{id}`: {Risk.Describe(id)}");
            }

            text.Append("\n\n| Change | Component | Name | Detail | Risk |\n|---|---|---|---|---|\n");
        }

        var shown = 0;
        foreach (var c in result.Changes)
        {
            var row = $"| {Verb(c.Kind)} | {c.Component} | {Escape(Label(c))} | {Escape(c.Detail)} | {string.Join(" ", c.Risks.Select(r => $"`{r}`"))} |\n";
            if (text.Length + row.Length + Reserve > maxChars)
            {
                break;
            }

            text.Append(row);
            shown++;
        }

        if (shown < result.Changes.Count)
        {
            text.Append($"\n_{result.Changes.Count - shown} more changes not shown, to fit in a pull request comment. Use `--format json` for the full list._\n");
        }

        writer.Write(text.ToString());
    }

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
    private static string Escape(string? text)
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