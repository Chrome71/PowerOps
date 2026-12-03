using PowerOps.Core.Flows;
using PowerOps.Core.Model;

namespace PowerOps.Core.Rules;

public sealed class PO037CatchTellsNoOne : IRule
{
    private static readonly HashSet<string> OutwardTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "OpenApiConnection", "OpenApiConnectionWebhook", "ApiConnection", "ApiConnectionWebhook", "Http", "HttpWebhook", "Workflow",
    };

    public string Id => "PO037";

    public Severity Severity => Severity.Warning;

    public string Title => "Flow catches a failure, tells no one and may end as succeeded";

    public string Fix => "End the failure path with a Terminate action set to Failed, or send the failure to someone, so a failed run is noticed.";

    public IEnumerable<Finding> Evaluate(Solution solution)
    {
        foreach (var (w, flow) in RuleHelpers.CloudFlows(solution))
        {
            foreach (var handler in SilentHandlers(flow))
            {
                yield return new Finding(Id, Severity, $"Flow '{w.Name}' has a failure handler '{handler.Name}' that tells no one, so the run may end as succeeded.", w.File, w.Name) { Line = handler.Line };
            }
        }
    }

    private static bool Has(FlowRunAfter r, string status) => r.Statuses.Contains(status, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every handler, in walk order, whose failure path tells no one: neither the handler, the actions that run after it on `Succeeded` (transitively, and after the container it ends in),
    /// nor any action inside them is outward or a Terminate with a failed or cancelled status. A Response anywhere in the flow leaves every handler alone: the flow answers a caller,
    /// and the rule doesn't judge what the caller is told.
    /// </summary>
    private static IEnumerable<FlowAction> SilentHandlers(FlowDefinition flow)
    {
        var actions = flow.Actions;
        var handlers = Enumerable.Range(0, actions.Count).Where(i => actions[i].RunAfter.Any(r => Has(r, "Failed") || Has(r, "TimedOut"))).ToList();
        if (handlers.Count == 0 || actions.Any(a => string.Equals(a.Type, "Response", StringComparison.OrdinalIgnoreCase)))
        {
            yield break;
        }

        // tells[k] counts the actions among the first k that tell someone, so a Descendants slice is checked in O(1).
        var tells = new int[actions.Count + 1];
        var parent = new int[actions.Count];
        var open = new Stack<int>(); // the containers around the current action
        for (var i = 0; i < actions.Count; i++)
        {
            while (open.Count > 0 && i > open.Peek() + actions[open.Peek()].Descendants)
            {
                open.Pop();
            }

            parent[i] = open.Count > 0 ? open.Peek() : -1;
            if (actions[i].Descendants > 0)
            {
                open.Push(i);
            }

            tells[i + 1] = tells[i] + (Tells(actions[i], flow) ? 1 : 0);
        }

        // runAfter names a sibling, so an edge is keyed on the container, the branch and the name: the same name in another container or branch is another action.
        var next = new Dictionary<(int Parent, string? Branch, string Name), List<int>>();
        for (var i = 0; i < actions.Count; i++)
        {
            foreach (var r in actions[i].RunAfter.Where(r => Has(r, "Succeeded")))
            {
                if (!next.TryGetValue((parent[i], actions[i].Branch, r.Action), out var list))
                {
                    next[(parent[i], actions[i].Branch, r.Action)] = list = [];
                }

                list.Add(i);
            }
        }

        // What runs next on Succeeded; an action with no successor in its container ends that container, so the path goes on after the container (and after its own, while each ends there).
        List<int> After(int i)
        {
            var after = next.GetValueOrDefault((parent[i], actions[i].Branch, actions[i].Name));
            for (; after is null && parent[i] >= 0; i = parent[i])
            {
                after = next.GetValueOrDefault((parent[parent[i]], actions[parent[i]].Branch, actions[parent[i]].Name));
            }

            return after ?? [];
        }

        // A handler that runs after another handler's path on Succeeded, such as a finally step that runs on every status, is part of that path and not walked on its own.
        var onPath = new HashSet<int>();
        var pending = new Queue<int>(handlers.SelectMany(After).Where(onPath.Add));
        while (pending.TryDequeue(out var i))
        {
            foreach (var a in After(i).Where(onPath.Add))
            {
                pending.Enqueue(a);
            }
        }

        // Every other handler is walked on its own, so one that tells someone never hides a silent one: O(handlers x actions) at worst.
        foreach (var h in handlers.Where(h => !onPath.Contains(h)))
        {
            var seen = new HashSet<int> { h };
            var queue = new Queue<int>([h]);
            var silent = true;
            while (silent && queue.TryDequeue(out var i))
            {
                silent = tells[i + 1 + actions[i].Descendants] == tells[i];
                foreach (var a in After(i).Where(seen.Add))
                {
                    queue.Enqueue(a);
                }
            }

            if (silent)
            {
                yield return actions[h];
            }
        }
    }

    /// <summary>An outward action, except a Notifications connector call (deprecated, its mobile notification no longer delivered: ECO-0027), or a Terminate that ends the run as failed or cancelled.</summary>
    private static bool Tells(FlowAction a, FlowDefinition flow) =>
        (a.Type is { } t && OutwardTypes.Contains(t) && !string.Equals(RuleHelpers.ActionConnector(a, flow), "shared_flowpush", StringComparison.OrdinalIgnoreCase))
        || (string.Equals(a.Type, "Terminate", StringComparison.OrdinalIgnoreCase)
            && (string.Equals(a.RunStatus, "Failed", StringComparison.OrdinalIgnoreCase) || string.Equals(a.RunStatus, "Cancelled", StringComparison.OrdinalIgnoreCase)));
}