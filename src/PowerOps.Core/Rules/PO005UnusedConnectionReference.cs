using PowerOps.Core.Model;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Rules;

public sealed class PO005UnusedConnectionReference : IRule, INotChecked
{
    public string Id => "PO005";

    public Severity Severity => Severity.Warning;

    public string Title => "Connection reference is not used by any flow or app";

    public string Fix => "Remove the connection reference from the solution, or use it in the flow or app that needs it.";

    public IEnumerable<string> NotChecked(Solution solution)
    {
        foreach (var gap in ComponentCoverage.Gaps(solution))
        {
            if (gap.Component == "canvasApp")
            {
                yield return $"PO005, PO014, PO018, PO024 to PO026, PO034 and PO036 not checked for canvas app '{gap.Key}': its manifest entry has no matching app metadata.";
            }
            else
            {
                var state = gap.Part == "definition" ? "" : ", PO011";
                yield return $"PO001, PO004, PO005, PO006, PO007{state}, PO012, PO015 to PO017, PO034, PO035, PO037 to PO040 and PO042 not checked for workflow '{gap.Key}': missing {gap.Part}.";
            }
        }
    }

    public IEnumerable<Finding> Evaluate(Solution solution)
    {
        // An omitted consumer might use any reference. Its absence cannot establish that a reference is unused.
        if (ComponentCoverage.Gaps(solution).Any())
        {
            yield break;
        }

        var used = RuleHelpers.CloudFlows(solution)
            .SelectMany(f => f.Flow.ConnectionReferences.Select(c => c.LogicalName))
            .Where(n => !string.IsNullOrEmpty(n))
            .Concat(solution.AgentConnectionReferences)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var c in solution.ConnectionReferences)
        {
            // shortcut: substring match on raw canvas app metadata, by logical name or by connector api id
            // (apps list connectors, not connection references); prefers a missed warning to a false one. Upgrade when canvas apps are parsed.
            var apiId = c.ConnectorId?[(c.ConnectorId.LastIndexOf('/') + 1)..];
            if (!used.Contains(c.LogicalName)
                && !solution.CanvasAppTexts.Any(t => t.Contains(c.LogicalName, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrEmpty(apiId) && t.Contains(apiId, StringComparison.OrdinalIgnoreCase))))
            {
                yield return new Finding(Id, Severity, $"Connection reference '{c.LogicalName}' is not used by any flow or app.", c.File, c.LogicalName);
            }
        }
    }
}