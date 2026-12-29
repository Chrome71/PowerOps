using System.Text;
using System.Text.Json;

using PowerOps.Core.Plans;

namespace PowerOps.Core.Output;

public static class ConformReport
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, NewLine = "\n" };

    public static string Format(ConformResult result, string format)
    {
        static string Redact(string value) => PlanChecker.RedactedEnvironment(value) ?? InventoryReport.Redact(value);
        result = result with
        {
            // C001 contains only fixed labels and validated or computed SHA-256 digests.
            Findings = [.. result.Findings.Select(f => f.Id == "C001" ? f : f with
            {
                Subject = Redact(f.Subject), Expected = Redact(f.Expected), Observed = Redact(f.Observed),
                Locator = Redact(f.Locator), Message = Redact(f.Message),
            })],
            NotChecked = [.. result.NotChecked.Select(n => n with
            {
                Subject = Redact(n.Subject), Locator = Redact(n.Locator), Reason = Redact(n.Reason),
            })],
        };
        if (format == "json") return JsonSerializer.Serialize(result, Options) + "\n";
        var markdown = format == "markdown";
        string Safe(string value) => markdown ? MarkdownReport.Escape(value) : TextReport.Clean(value);
        var b = new StringBuilder(markdown ? "## Conformance" : "Conformance");
        b.Append(": ").Append(result.Status).Append('\n');
        foreach (var f in result.Findings)
            b.Append("- ").Append(f.Severity).Append(' ').Append(f.Id).Append(" (").Append(f.Category).Append(") ")
                .Append(Safe(f.Message)).Append(" [").Append(Safe(f.Locator)).Append("]\n");
        foreach (var n in result.NotChecked)
            b.Append("- Not checked: ").Append(Safe(n.Subject)).Append(" [").Append(Safe(n.Locator)).Append("] ").Append(Safe(n.Reason)).Append('\n');
        return b.ToString();
    }
}