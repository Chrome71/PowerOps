using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using PowerOps.Core.Flows;
using PowerOps.Core.Model;
using PowerOps.Core.Output;

namespace PowerOps.Core.Rules;

internal static partial class RuleHelpers
{
    /// <summary>The Fix sentence shared by PO006 and PO014.</summary>
    public const string HardCodedUrlFix = "Remove the URL where the platform can use the current environment, otherwise read it from an environment variable whose value is set per environment at deployment.";

    // An org's Dataverse host (its Web API host `.api.` included) in the public cloud (`.dynamics.com`) and the sovereign ones (`.microsoftdynamics.us`, `.appsplatform.us`, `.dynamics.cn`),
    // or a SharePoint site (`.sharepoint.com`, `.us`, `.cn`); the SharePoint alternative keeps the site, so two sites on one tenant are two findings.
    [GeneratedRegex(@"https?://(?!globaldisco\.)[a-z0-9-]+\.(?:api\.)?crm\d*\.(?:dynamics\.com|microsoftdynamics\.us|appsplatform\.us|dynamics\.cn)(?::\d+)?(?![a-z0-9_:@-]|\.[a-z0-9-])|https?://[a-z0-9-]+\.sharepoint\.(?:com|us|cn)(?::\d+)?/(?:sites|teams)/[^/""'\s?#]+", RegexOptions.IgnoreCase)]
    public static partial Regex EnvironmentUrl();

    private static readonly ConditionalWeakTable<Solution, List<(Workflow Workflow, FlowDefinition Flow)>> Parsed = new();

    /// <summary>Modern cloud flows (category 5) with clientdata, parsed once per solution and kept while the solution lives, so the rules that call it share one parse. Invalid JSON throws InvalidDataException naming the flow file, and nothing is kept.</summary>
    public static IEnumerable<(Workflow Workflow, FlowDefinition Flow)> CloudFlows(Solution s) =>
        Parsed.GetValue(s, static s => s.Workflows
            .Where(w => w.Category == 5 && w.ClientData is not null)
            .Select(w =>
            {
                try
                {
                    return (w, FlowDefinition.Parse(w.ClientData!));
                }
                catch (InvalidDataException e) when (!e.Message.StartsWith($"{w.File}:", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"{w.File}: {e.Message}", e);
                }
            })
            .ToList());

    /// <summary>Parses cloud flows via <see cref="CloudFlows"/> and rejects any flow with a malformed <see cref="FlowDefinition.EnvelopeError"/>.</summary>
    public static List<(Workflow Workflow, FlowDefinition Flow)> ValidatedCloudFlows(Solution s, string? solutionPath = null)
    {
        List<(Workflow Workflow, FlowDefinition Flow)> flows;
        try
        {
            flows = CloudFlows(s).ToList();
        }
        catch (InvalidDataException e) when (!string.IsNullOrEmpty(solutionPath) && !e.Message.StartsWith($"{solutionPath}:", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{solutionPath}: {e.Message}", e);
        }

        foreach (var (w, f) in flows)
        {
            if (f.EnvelopeError is { } envelopeError)
            {
                var msg = $"{w.File}: {envelopeError}";
                throw new InvalidDataException(string.IsNullOrEmpty(solutionPath) ? msg : $"{solutionPath}: {msg}");
            }
        }

        return flows;
    }

    /// <summary>Indexes local modern cloud flows (category 5) by normalized workflow id so PO004 and Inventory share child-flow eligibility.</summary>
    internal static Dictionary<string, Workflow> LocalCloudFlowsById(Solution s)
    {
        var map = new Dictionary<string, Workflow>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in s.Workflows)
        {
            if (w.Category == 5 && !string.IsNullOrWhiteSpace(w.Id))
            {
                map.TryAdd(FlowDefinition.NormalizeChildId(w.Id), w);
            }
        }

        return map;
    }

    /// <summary>True when a MissingDependency names this schema name or id as required: another solution provides it.</summary>
    public static bool IsDeclared(Solution s, string value) => IsDeclaredMatch(s, null, value);

    /// <summary>True when a MissingDependency of <paramref name="requiredType"/> names this schema name or id as required.</summary>
    public static bool IsDeclaredOfType(Solution s, string requiredType, string value) => IsDeclaredMatch(s, requiredType, value);

    private static bool IsDeclaredMatch(Solution s, string? requiredType, string value)
    {
        var normalized = FlowDefinition.NormalizeChildId(value);
        return s.MissingDependencies.Any(d =>
            (requiredType is null || string.Equals(d.Required.Type, requiredType, StringComparison.Ordinal))
            && (string.Equals(d.Required.SchemaName, value, StringComparison.OrdinalIgnoreCase)
                || (d.Required.Id is { } id && (string.Equals(id, value, StringComparison.OrdinalIgnoreCase) || string.Equals(FlowDefinition.NormalizeChildId(id), normalized, StringComparison.OrdinalIgnoreCase)))));
    }

    /// <summary>Every schema name and id that a MissingDependency names as required, built once so a rule can test many values without a scan each.</summary>
    public static HashSet<string> DeclaredNames(Solution s)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in s.MissingDependencies)
        {
            if (d.Required.SchemaName is { } schema)
            {
                names.Add(schema);
            }

            if (d.Required.Id is { } id)
            {
                names.Add(id);
            }
        }

        return names;
    }

    /// <summary>Resolved lower-case connector id for <paramref name="a"/>, falling back from parser-time resolution to <see cref="InventoryReport.HostConnector"/> or a leading-slash segment.</summary>
    internal static string? ActionConnector(FlowAction a, FlowDefinition flow) =>
        InventoryReport.IsNonConnectorBuiltIn(a.Type)
            ? null
            : a.ResolvedConnector
                ?? InventoryReport.HostConnector(a.Type, a.ApiId, a.ConnectionName, flow, out _)
                ?? (a.ApiId is { } id && id.StartsWith('/') ? InventoryReport.Segment(id) : null);
}