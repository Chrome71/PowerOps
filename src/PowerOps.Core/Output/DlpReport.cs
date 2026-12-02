using System.Text.Json;

using PowerOps.Core.Dlp;

namespace PowerOps.Core.Output;

/// <summary>Text and JSON output formatters for <c>powerops dlp</c>.</summary>
public static class DlpReport
{
    private sealed record Doc(
        int SchemaVersion,
        DlpEnvironment Environment,
        string CapturedAt,
        string Result,
        IReadOnlyList<string> Reasons,
        IReadOnlyList<DlpEvaluatedSolution> Solutions,
        IReadOnlyList<DlpResourceResult> Resources);

    /// <summary>Writes the structured <c>dlp</c> JSON report ending with "\n".</summary>
    public static void WriteJson(TextWriter writer, DlpEvaluation evaluation) =>
        writer.Write(JsonSerializer.Serialize(
            new Doc(
                JsonOutput.SchemaVersion,
                evaluation.Environment,
                evaluation.CapturedAt,
                evaluation.Result,
                evaluation.Reasons,
                evaluation.Solutions,
                evaluation.Resources),
            ManifestReport.Options) + "\n");

    /// <summary>Writes the human-readable <c>dlp</c> report ending with "\n".</summary>
    public static void WriteText(TextWriter writer, DlpEvaluation evaluation)
    {
        foreach (var sol in evaluation.Solutions)
        {
            writer.Write($"solution: {sol.Path} ({sol.UniqueName})\n");
        }

        foreach (var r in evaluation.Resources)
        {
            var connectors = r.Connectors.Count == 0 ? "none" : string.Join(", ", r.Connectors);
            var detail = r.Reasons.Count == 0 ? "" : $" ({string.Join("; ", r.Reasons)})";
            writer.Write($"{r.Solution} {r.Kind} '{r.Name}' [{connectors}]: {r.Result}{detail}\n");
        }

        foreach (var note in evaluation.OverallNotes)
        {
            writer.Write($"note: {note}\n");
        }

        writer.Write($"dlp: {evaluation.Result} for {evaluation.Environment.Name} (policies captured {evaluation.CapturedAt})\n");
    }

    /// <summary>Forwards skipped symbolic links on stderr with identical <c>InventoryReport.Redact(TextReport.Clean(...))</c> order as stdout.</summary>
    public static void WriteNotes(IEnumerable<string> skippedLinks, TextWriter error) =>
        TextReport.WriteNotes(skippedLinks.Select(link => InventoryReport.Redact(TextReport.Clean(link))), error);
}