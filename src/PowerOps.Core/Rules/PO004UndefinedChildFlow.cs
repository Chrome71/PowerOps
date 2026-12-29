using PowerOps.Core.Flows;
using PowerOps.Core.Model;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Rules;

public sealed class PO004UndefinedChildFlow : IRule
{
    public string Id => "PO004";

    public Severity Severity => Severity.Error;

    public string Title => "Flow calls a child flow that is not defined";

    public string Fix => "Add the child flow to the solution, or add the solution that contains it as a dependency.";

    public IEnumerable<Finding> Evaluate(Solution solution)
    {
        var cloudFlows = RuleHelpers.LocalCloudFlowsById(solution);
        var unknown = ComponentCoverage.Gaps(solution)
            .Where(g => g.Component == "workflow" && g.Part != "definition").Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (w, flow) in RuleHelpers.CloudFlows(solution))
        {
            foreach (var child in flow.ChildFlowIds)
            {
                var id = FlowDefinition.NormalizeChildId(child);
                if (!cloudFlows.ContainsKey(id) && !unknown.Contains(id) && !RuleHelpers.IsDeclaredWorkflow(solution, id))
                {
                    yield return new Finding(Id, Severity, $"Child flow '{id}' is not in the solution or its dependencies.", w.File, id);
                }
            }
        }
    }
}