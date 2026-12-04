namespace PowerOps.Core.Rules;

public enum Severity { Warning, Error }

public sealed record Finding(string RuleId, Severity Severity, string Message, string File, string? Component)
{
    /// <summary>The 1-based line in <see cref="File"/> when the rule knows it; SARIF gives no region without it.</summary>
    public int? Line { get; init; }
}