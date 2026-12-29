using PowerOps.Core.Flows;
using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>Missing input for a declared component. A missing body does not erase facts known from metadata.</summary>
internal sealed record ComponentGap(string Component, string Key, string Part)
{
    public string Source => $"{(Component == "workflow" ? "Workflows" : "CanvasApps")}/{Key} ({Part})";
}

internal static class ComponentCoverage
{
    public static IEnumerable<string> MissingWorkflows(Solution solution)
    {
        var present = solution.Workflows.Select(w => FlowDefinition.NormalizeChildId(w.Id))
            .Where(id => id.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return solution.RootComponents.Where(c => c.Type == "29")
            .Select(c => (Id: FlowDefinition.NormalizeChildId(c.Id ?? ""), c.SchemaName))
            .Where(c => !present.Contains(c.Id))
            .OrderBy(c => c.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.SchemaName, StringComparer.OrdinalIgnoreCase)
            .Select(c => c.Id.Length > 0 ? c.Id : c.SchemaName ?? "(no id)")
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static IEnumerable<string> MissingCanvasApps(Solution solution)
    {
        var present = solution.CanvasApps.Select(a => a.Name).Concat(solution.YamlCanvasAppNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return solution.RootComponents.Where(c => c.Type == "300")
            .Select(c => c.SchemaName ?? c.Id ?? "(unnamed)")
            .Where(name => !present.Contains(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
    }

    public static IEnumerable<ComponentGap> Gaps(Solution solution)
    {
        foreach (var key in MissingWorkflows(solution))
        {
            yield return new ComponentGap("workflow", key, "metadata");
        }

        foreach (var key in MissingCanvasApps(solution))
        {
            yield return new ComponentGap("canvasApp", key, "metadata");
        }

        foreach (var w in solution.Workflows)
        {
            if (w.Category is null || (w.Category == 5 && w.ClientData is null))
            {
                var key = w.Id.Length == 0 ? w.Name : FlowDefinition.NormalizeChildId(w.Id);
                yield return new ComponentGap("workflow", key, w.Category is null ? "category" : "definition");
            }
        }
    }
}