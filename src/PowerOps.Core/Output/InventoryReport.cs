using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using PowerOps.Core.Flows;
using PowerOps.Core.Model;
using PowerOps.Core.Rules;

namespace PowerOps.Core.Output;

/// <summary>What <c>powerops inventory</c> reports, per solution in the order given. <paramref name="ShowValues"/> is true when names were not redacted and literal hosts are kept.</summary>
public sealed record Inventory(IReadOnlyList<InventorySolution> Solutions, bool ShowValues);

/// <summary>One solution's inventory; every list is present, empty when none.</summary>
public sealed record InventorySolution(
    string Path,
    string UniqueName,
    IReadOnlyList<InventoryDriver> LicenceDrivers,
    IReadOnlyList<InventoryNotClassified> NotClassified,
    IReadOnlyList<InventoryConnector> Connectors,
    IReadOnlyList<InventoryCustomConnector> CustomConnectors,
    IReadOnlyList<InventoryHttpAction> HttpActions,
    IReadOnlyList<InventoryRequestTrigger> RequestTriggers,
    IReadOnlyList<InventoryChildFlow> ChildFlows,
    IReadOnlyList<string> NotRead);

/// <summary>A licence driver of the closed set: what it needs, its Learn sources, the date they were checked and what fires it.</summary>
public sealed record InventoryDriver(string Id, string Need, IReadOnlyList<string> Sources, string Verified, IReadOnlyList<string> Where);

public sealed record InventoryNotClassified(string Id, string Note);

public sealed record InventoryConnector(string Id, IReadOnlyList<string> References, IReadOnlyList<InventoryUser> Users);

/// <summary><paramref name="Kind"/> is <c>flow</c>, <c>canvasApp</c>, <c>customPage</c>, <c>codeApp</c> or <c>agentTool</c>.</summary>
public sealed record InventoryUser(string Kind, string Name);

public sealed record InventoryCustomConnector(string Name, bool InSolution);

public sealed record InventoryHttpAction(string Flow, string Action, string Type, string Endpoint, string? Host);

public sealed record InventoryRequestTrigger(string Flow, string Trigger, string? Kind);

/// <summary><paramref name="Child"/> is the called flow's name, null when the solution doesn't hold it.</summary>
public sealed record InventoryChildFlow(string Flow, string? Child);

/// <summary>The sections of <c>powerops inventory</c> (M107) and its text, JSON and Markdown, with "\n" line endings on every OS.</summary>
public static partial class InventoryReport
{
    public const string NotClassifiedNote = "tier not classified: check the connector's reference page";

    public const string Footer = "Drivers come from a closed set with sources; a solution with no driver listed may still need a premium licence.";

    public const string YamlNotRead = "canvas apps, model-driven apps and agents are not read in the YAML layout, so dataverse-in-canvas-app, model-driven-app and their users are not reported";

    /// <summary>The longest Markdown report, as <see cref="DiffReport.MarkdownLimit"/>: a PR comment holds at most 65,536 characters.</summary>
    public const int MarkdownLimit = 60_000;

    private const string Verified = "2026-11-12";
    private const string VerifiedM123 = "2026-11-22";
    private const string VerifiedWaveC = "2026-12-02";
    private const string Designation = "https://learn.microsoft.com/power-apps/maker/canvas-apps/license-designation";
    private const string Types = "https://learn.microsoft.com/power-platform/admin/power-automate-licensing/types";
    private const string AppsFaq = "https://learn.microsoft.com/power-platform/admin/powerapps-licensing-faq";
    private const string DesktopFlow = "shared_uiflow";
    private const string Dataverse = "shared_commondataserviceforapps";

    /// <summary>The closed set of licence drivers, in report order; <c>Where</c> is empty here. A driver outside it needs a new milestone (plan M107, Data row 4).</summary>
    public static IReadOnlyList<InventoryDriver> Drivers { get; } =
    [
        new("http-action", "A flow with a premium connector, such as HTTP, needs Power Automate Premium for its users or a Process licence for the flow.",
            [Designation, "https://learn.microsoft.com/training/modules/http-connectors/2-webhook", Types], Verified, []),
        new("custom-connector", "Custom connectors are premium: an app's users need Power Apps Premium or per app, and a flow needs Power Automate Premium or a Process licence.",
            [Designation, Types], Verified, []),
        new("dataverse-in-canvas-app", "A canvas app that uses Dataverse needs Power Apps Premium or per app for its users.", [AppsFaq], Verified, []),
        new("model-driven-app", "A model-driven app is premium: its users need Power Apps Premium or per app.", [AppsFaq], Verified, []),
        new("code-app", "A code app's users sign in with Microsoft Entra ID and each needs a qualifying licence: Power Apps Premium, pay-as-you-go, an App Pass, or a Dynamics licence with Power Apps use rights (auto-claim can assign an available Premium licence).",
            ["https://learn.microsoft.com/power-apps/developer/code-apps/overview"], VerifiedWaveC, []),
        new("desktop-flow-call", "Running a desktop flow from a cloud flow needs Power Automate Premium for the connection's user; an unattended run also needs a Process licence or the unattended RPA add-on.",
            ["https://learn.microsoft.com/connectors/uiflow/", "https://learn.microsoft.com/troubleshoot/power-platform/power-automate/desktop-flows/desktop-flow-run-time-license-check", Types], Verified, []),
        new("agent-flow", "An agent flow is billed in Copilot Credits for each action and its trigger, needs no Power Automate licence, and starts no new run when the environment has no credits available.",
            ["https://learn.microsoft.com/microsoft-copilot-studio/flows-overview", "https://learn.microsoft.com/microsoft-copilot-studio/requirements-messages-management", "https://learn.microsoft.com/microsoft-copilot-studio/flows-faqs"],
            VerifiedM123, []),
        new("ai-builder-action", "An AI Builder action uses the environment's AI Builder credits, then Copilot Credits, and is blocked when neither is available (in an agent flow, Copilot Credits only); no new seeded or add-on AI Builder credits come from 2026-11-01, existing ones last to the end of their contract, and Learn's pages disagree on whether the flow also needs Power Automate Premium.",
            ["https://learn.microsoft.com/ai-builder/endofaibcredits", "https://learn.microsoft.com/ai-builder/credit-management", "https://learn.microsoft.com/ai-builder/administer-licensing"],
            VerifiedM123, []),
    ];

    // NonBacktracking, as Redaction's URL pattern: linear time on a long name.
    [GeneratedRegex(@"[a-z0-9._%+-]+@[a-z0-9-]+(?:\.[a-z0-9-]+)+", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Address();

    [GeneratedRegex(@"\{?[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}\}?|[0-9a-f]{32,}", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex Id();

    /// <summary>Builds the sections of each solution, in the order given; names are redacted (Data row 3) unless <paramref name="showValues"/>, which also keeps literal hosts. The flows are parsed through <see cref="RuleHelpers.CloudFlows"/>.</summary>
    public static Inventory Build(IEnumerable<LoadedSolution> solutions, bool showValues = false) =>
        new([.. solutions.Select(s => One(s, showValues))], showValues);

    /// <summary>URLs, GUIDs (hyphenated, with or without braces), runs of 32 or more hex digits and email addresses replaced.</summary>
    internal static string Redact(string text) => Id().Replace(Address().Replace(Redaction.Text(text), "[redacted address]"), "[id]");

    private static InventorySolution One(LoadedSolution loaded, bool show)
    {
        var s = loaded.Solution;
        string N(string text) => show ? TextReport.Clean(text) : Redact(TextReport.Clean(text));
        IReadOnlyList<string> Names(IEnumerable<string> raw) =>
            [.. raw.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(N)];

        var flows = RuleHelpers.ValidatedCloudFlows(s, loaded.Path);
        var notRead = new List<string>();
        if (loaded.FromYaml)
        {
            notRead.Add(YamlNotRead);
        }

        var apps = new List<CanvasAppMeta>();
        foreach (var app in s.CanvasApps)
        {
            if (app.Connections is null || app.Tables is null)
            {
                notRead.Add($"canvas app '{N(app.Name)}': its connections or tables can't be read, so its connectors and drivers are not reported");
            }
            else
            {
                apps.Add(app);
            }
        }

        // Custom connectors: distinct ignoring case (the first spelling kept), in the solution when any source says so.
        var custom = s.RootComponents.Where(c => c.Type == "372").Select(c => (Name: c.SchemaName, InSolution: true))
            .Concat(s.MissingDependencies.Where(d => d.Required.Type == "372").Select(d => (Name: d.Required.SchemaName, InSolution: false)))
            .Concat(apps.SelectMany(a => a.Connectors ?? []).Select(n => (Name: (string?)n, InSolution: false)))
            .Select(c => (Name: string.IsNullOrEmpty(c.Name) ? "(no schema name)" : c.Name, c.InSolution, Known: !string.IsNullOrEmpty(c.Name)))
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Name: g.First().Name, InSolution: g.Any(c => c.InSolution), g.First().Known))
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var customIds = custom.Where(c => c.Known).Select(c => c.Name.ToLowerInvariant()).ToList();

        // Data row 2a: the name itself, or the observed `shared_<name with - for _>-5f<suffix>` form; the longest name wins.
        string? ConnectorId(string? raw)
        {
            var id = Segment(raw);
            if (id is null)
            {
                return null;
            }

            string? best = null;
            foreach (var name in customIds)
            {
                if (MatchesDeclaredCustom(id, name) && (best is null || name.Length > best.Length))
                {
                    best = name;
                }
            }

            return best ?? id;
        }

        var uses = new List<(string Id, string? Reference, InventoryUser? User)>();
        foreach (var r in s.ConnectionReferences)
        {
            if (ConnectorId(r.ConnectorId) is { } id)
            {
                uses.Add((id, NullIfEmpty(r.LogicalName), null));
            }
        }

        foreach (var (w, f) in flows)
        {
            foreach (var r in f.ConnectionReferences)
            {
                if (ConnectorId(r.ApiName) is { } id)
                {
                    uses.Add((id, NullIfEmpty(r.LogicalName), new InventoryUser("flow", w.Name)));
                }
            }

            // A connector only an action's or trigger's host names still counts (C1).
            foreach (var (step, type, kind, apiId, connectionName) in f.Actions.Select(a => (a.Name, a.Type, (string?)null, a.ApiId, a.ConnectionName)).Concat(f.Triggers.Select(t => (t.Name, t.Type, t.Kind, t.ApiId, t.ConnectionName))))
            {
                if (ConnectorId(HostConnector(type, apiId, connectionName, f, out var unresolved, kind)) is { } id)
                {
                    uses.Add((id, null, new InventoryUser("flow", w.Name)));
                }
                else if (unresolved)
                {
                    notRead.Add($"flow '{N(w.Name)}' step '{N(step)}' has no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it, so that connector is not reported");
                }
            }
        }

        foreach (var app in apps)
        {
            var kind = app.Type switch { 2 => "customPage", 4 => "codeApp", _ => "canvasApp" };
            foreach (var value in app.Connections!.Values)
            {
                if (ConnectorId(value) is { } id)
                {
                    uses.Add((id, null, new InventoryUser(kind, app.Name)));
                }
            }
        }

        foreach (var tool in s.Agents.SelectMany(a => a.Tools).Where(t => t.Kind == "McpTool" && t.ConnectionReference is not null))
        {
            var reference = s.ConnectionReferences.FirstOrDefault(r => string.Equals(r.LogicalName, tool.ConnectionReference, StringComparison.OrdinalIgnoreCase));
            if (ConnectorId(reference?.ConnectorId) is { } id)
            {
                uses.Add((id, null, new InventoryUser("agentTool", tool.SchemaName)));
            }
        }

        var byId = uses.GroupBy(u => u.Id, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();

        // Display ids first, in raw order, so no id repeats after redaction.
        var display = byId.Select(g => g.Key).Zip(Disambiguate(byId.Select(g => N(g.Key)))).ToDictionary(p => p.First, p => p.Second, StringComparer.Ordinal);

        // Users are sorted by kind, so each kind's names are disambiguated as one contiguous group.
        var connectors = byId.Select(g => new InventoryConnector(
            display[g.Key],
            Disambiguate(Names(g.Select(u => u.Reference).OfType<string>())),
            [.. g.Select(u => u.User).OfType<InventoryUser>().Distinct()
                .OrderBy(u => u.Kind, StringComparer.Ordinal).ThenBy(u => u.Name, StringComparer.OrdinalIgnoreCase).ThenBy(u => u.Name, StringComparer.Ordinal)
                .GroupBy(u => u.Kind, StringComparer.Ordinal)
                .SelectMany(k => k.Zip(Disambiguate(k.Select(u => N(u.Name))), (u, shown) => u with { Name = shown }))])).ToList();
        var undeclaredCustom = byId.Where(g => !customIds.Any(c => MatchesDeclaredCustom(g.Key, c)) && LooksLikeCustomConnector(g.Key, customIds))
            .Select(g => display[g.Key] + " (inferred from connector id)").ToList();

        var http = new List<InventoryHttpAction>();
        var httpDriver = new List<string>();
        var desktop = new List<string>();
        var agentFlows = new List<string>();
        var aiBuilder = new List<string>();
        var triggers = new List<InventoryRequestTrigger>();
        var children = new List<InventoryChildFlow>();
        var desktopUnclassified = false;
        foreach (var w in s.Workflows.Where(w => w.Category is null))
        {
            var label = N(string.IsNullOrEmpty(w.Name) ? (string.IsNullOrEmpty(w.Id) ? w.File : w.Id) : w.Name);
            notRead.Add($"workflow '{label}': its Category is absent, so its connectors and drivers are not reported");
        }

        foreach (var w in s.Workflows.Where(w => w.Category == 5 && w.ClientData is null))
        {
            var label = N(string.IsNullOrEmpty(w.Name) ? w.File : w.Name);
            notRead.Add($"cloud flow '{label}': its definition is not present, so its connectors and body-derived drivers are not reported");
            if (w.ModernFlowType == 1)
            {
                agentFlows.Add($"flow '{N(w.Name)}'");
            }
            else if (w.ModernFlowType is not (null or 0))
            {
                notRead.Add($"flow '{N(w.Name)}' has modern flow type {w.ModernFlowType}, which is neither a cloud flow nor a Copilot Studio agent flow and whose licensing no source states, so its drivers are not reported");
            }
        }

        var parsedWorkflowIds = s.Workflows
            .Select(w => FlowDefinition.NormalizeChildId(w.Id))
            .Where(id => !string.IsNullOrEmpty(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var x in s.RootComponents
            .Where(c => c.Type == "29" && (string.IsNullOrEmpty(c.Id) || !parsedWorkflowIds.Contains(FlowDefinition.NormalizeChildId(c.Id))))
            .Select(c => (Root: c, CanonicalId: string.IsNullOrEmpty(c.Id) ? "" : FlowDefinition.NormalizeChildId(c.Id)))
            .DistinctBy(x => $"{x.CanonicalId}\0{x.Root.SchemaName ?? ""}", StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x.CanonicalId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Root.SchemaName ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var label = !string.IsNullOrEmpty(x.CanonicalId) ? N(x.CanonicalId) : (!string.IsNullOrEmpty(x.Root.SchemaName) ? N(x.Root.SchemaName) : "(no id)");
            notRead.Add($"workflow '{label}' declared in the solution manifest has no workflow metadata in the solution, so its connectors and drivers are not reported");
        }

        var cloudFlowsById = RuleHelpers.LocalCloudFlowsById(s);
        foreach (var (w, f) in flows)
        {
            // Data row 3: 0 or null is a Power Automate flow, 1 an agent flow (no Power Automate licence, no desktop flow); any other value fires nothing.
            var powerAutomate = w.ModernFlowType is null or 0;
            var known = powerAutomate || w.ModernFlowType == 1;
            if (w.ModernFlowType == 1)
            {
                agentFlows.Add($"flow '{N(w.Name)}'");
            }
            else if (!known)
            {
                notRead.Add($"flow '{N(w.Name)}' has modern flow type {w.ModernFlowType}, which is neither a cloud flow nor a Copilot Studio agent flow and whose licensing no source states, so its drivers are not reported");
            }

            foreach (var a in f.Actions)
            {
                if (a.Endpoint is { } endpoint)
                {
                    http.Add(new InventoryHttpAction(N(w.Name), N(a.Name), TextReport.Clean(a.Type), endpoint, show ? a.Host : null));
                    if (powerAutomate)
                    {
                        httpDriver.Add($"flow '{N(w.Name)}' action '{N(a.Name)}'");
                    }
                }

                if (known && !IsNonConnectorBuiltIn(a.Type) && a.OperationId?.StartsWith("aibuilderpredict_", StringComparison.OrdinalIgnoreCase) == true)
                {
                    aiBuilder.Add($"flow '{N(w.Name)}' action '{N(a.Name)}'");
                }

                var callsDesktop = string.Equals(HostConnector(a.Type, a.ApiId, a.ConnectionName, f, out _), DesktopFlow, StringComparison.OrdinalIgnoreCase);
                if (powerAutomate && callsDesktop
                    && (string.Equals(a.OperationId, "RunUIFlow_V2", StringComparison.OrdinalIgnoreCase) || string.Equals(a.OperationId, "ExecuteDesktopUIFlow", StringComparison.OrdinalIgnoreCase)))
                {
                    desktop.Add($"flow '{N(w.Name)}' action '{N(a.Name)}'");
                }
                else if (!powerAutomate && callsDesktop)
                {
                    // No source states how a desktop flow call outside a cloud flow is licensed: list the connector as not classified instead of firing desktop-flow-call.
                    desktopUnclassified = true;
                    var which = w.ModernFlowType == 1 ? $"agent flow '{N(w.Name)}'" : $"flow '{N(w.Name)}' (modern flow type {w.ModernFlowType})";
                    notRead.Add($"desktop flow action in {which} action '{N(a.Name)}': no source states how it is licensed there, so desktop-flow-call is not reported and {DesktopFlow} is listed as not classified");
                }
            }

            foreach (var t in f.Triggers.Where(t => string.Equals(t.Type, "Request", StringComparison.OrdinalIgnoreCase)))
            {
                triggers.Add(new InventoryRequestTrigger(N(w.Name), N(t.Name), t.Kind is null ? null : N(t.Kind)));
                if (powerAutomate && string.Equals(t.Kind, "Http", StringComparison.OrdinalIgnoreCase))
                {
                    httpDriver.Add($"flow '{N(w.Name)}' trigger '{N(t.Name)}'");
                }
            }

            foreach (var child in f.ChildFlowIds)
            {
                var id = FlowDefinition.NormalizeChildId(child);
                var called = cloudFlowsById.TryGetValue(id, out var target) ? target : null;
                children.Add(new InventoryChildFlow(N(w.Name), called is null ? null : N(called.Name)));
            }
        }

        var notClassified = byId.Where(g => !LooksLikeCustomConnector(g.Key, customIds) && (g.Key != DesktopFlow || desktopUnclassified))
            .Select(g => new InventoryNotClassified(display[g.Key], NotClassifiedNote)).ToList();

        IReadOnlyList<string>[] where =
        [
            httpDriver,
            [.. custom.Select(c => N(c.Name)), .. undeclaredCustom],
            Names(apps.Where(a => a.Type is not (2 or 4) && (a.Tables!.Count > 0 || a.Connections!.Values.Any(v => Segment(v) == Dataverse))).Select(a => a.Name)),
            Names(s.AppModules.Select(m => m.UniqueName)),
            Names(s.CanvasApps.Where(a => a.Type == 4).Select(a => a.Name)),
            desktop,
            agentFlows,
            aiBuilder,
        ];

        return new InventorySolution(
            loaded.Path,
            N(s.UniqueName),
            [.. Drivers.Select((d, i) => d with { Where = where[i] }).Where(d => d.Where.Count > 0)],
            notClassified,
            connectors,
            [.. custom.Select(c => new InventoryCustomConnector(N(c.Name), c.InSolution))],
            http,
            triggers,
            children,
            notRead);
    }

    /// <summary>The last <c>/</c>-segment of a connector id or api name, in lower case; null when there is none.</summary>
    internal static string? Segment(string? raw) =>
        string.IsNullOrEmpty(raw) ? null : NullIfEmpty(raw[(raw.LastIndexOf('/') + 1)..].ToLowerInvariant());

    private static readonly HashSet<string> ConnectorStepTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "OpenApiConnection", "OpenApiConnectionWebhook", "ApiConnection", "ApiConnectionWebhook", "OpenApiConnectionNotification",
    };

    private static readonly HashSet<string> NonConnectorBuiltInTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Compose", "InitializeVariable", "SetVariable", "IncrementVariable", "DecrementVariable",
        "AppendToArrayVariable", "AppendToStringVariable", "ParseJson", "Select", "Query", "Join",
        "Table", "Response", "Terminate",
    };

    /// <summary>True when <paramref name="type"/> is a built-in data/control action whose inputs payload cannot name a real connector host.</summary>
    internal static bool IsNonConnectorBuiltIn(string? type) => type is not null && NonConnectorBuiltInTypes.Contains(type);

    /// <summary>
    /// The connector an action's or trigger's <c>inputs.host</c> names: the lower-case last segment of an <paramref name="apiId"/> under <c>/apis/</c>.
    /// Another path, such as the built-in operation group <c>providers/Microsoft.ProcessSimple/operationGroups/aibuilder</c>, an <c>/apis/</c> path with an empty last segment,
    /// and a connector step of <paramref name="type"/> with no apiId, name it by <paramref name="connectionName"/>, a key of the flow's connection references (they name the connector):
    /// the connector of the matching reference, else null with <paramref name="unresolved"/> true, rather than reading the path's last segment as a custom connector.
    /// Null, and not unresolved, for data-only built-in action types (<see cref="NonConnectorBuiltInTypes"/>) even if their payload holds <c>host.apiId</c>, and for any other step with no apiId (Recurrence, Scope ...),
    /// while unlisted step types carrying <c>host.apiId</c> still fail safe.
    /// </summary>
    internal static string? HostConnector(string? type, string? apiId, string? connectionName, FlowDefinition flow, out bool unresolved, string? kind = null) =>
        ResolveHostConnector(type, apiId, connectionName, flow.ConnectionReferences, out unresolved, kind);

    /// <summary><see cref="HostConnector"/> against the flow's <paramref name="connections"/>, so the flow parser resolves each step before the <see cref="FlowDefinition"/> exists.</summary>
    internal static string? ResolveHostConnector(string? type, string? apiId, string? connectionName, IReadOnlyList<FlowConnectionReference> connections, out bool unresolved, string? kind = null)
    {
        unresolved = false;
        if (IsNonConnectorBuiltIn(type))
        {
            return null;
        }

        if (!string.IsNullOrEmpty(apiId) && apiId.Contains("/apis/", StringComparison.OrdinalIgnoreCase) && Segment(apiId) is { } direct)
        {
            return direct;
        }

        var isRequestApi = string.Equals(type, "Request", StringComparison.OrdinalIgnoreCase) && string.Equals(kind, "ApiConnection", StringComparison.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(apiId) && !isRequestApi && (type is null || !ConnectorStepTypes.Contains(type)))
        {
            return null;
        }

        if (string.IsNullOrEmpty(connectionName))
        {
            unresolved = true;
            return null;
        }

        // Prefer an exact ordinal key match; fall back to case-insensitive only when unique (ambiguous keys stay unresolved), else ApiName last-segment fallback.
        string? api;
        if (connections.FirstOrDefault(r => string.Equals(r.Key, connectionName, StringComparison.Ordinal)) is { } exact)
        {
            api = Segment(exact.ApiName);
        }
        else
        {
            var ciMatches = connections.Where(r => string.Equals(r.Key, connectionName, StringComparison.OrdinalIgnoreCase)).ToList();
            api = ciMatches.Count == 1
                ? Segment(ciMatches[0].ApiName)
                : ciMatches.Count > 1
                    ? null
                    : Segment(connectionName) is { } target
                        ? connections.Select(r => Segment(r.ApiName)).FirstOrDefault(a => a == target)
                        : null;
        }

        unresolved = api is null;
        return api;
    }

    /// <summary>
    /// True for a connector id (lower case) of a custom connector, the same test for inventory and dlp: one of the <paramref name="declared"/> names (type 372 or a canvas app's connectors) or its observed <c>shared_&lt;name&gt;-5f</c> form,
    /// an id that does not start with <c>shared_</c>, or one holding <c>-5f</c> or <c>_5f</c>, the encoded <c>_</c> of a custom connector's name.
    /// </summary>
    internal static bool LooksLikeCustomConnector(string id, IEnumerable<string> declared) =>
        declared.Any(name => MatchesDeclaredCustom(id, name))
        || !id.StartsWith("shared_", StringComparison.Ordinal)
        || id.Contains("-5f", StringComparison.Ordinal)
        || id.Contains("_5f", StringComparison.Ordinal);

    /// <summary>
    /// True when the connector id is the declared custom connector <paramref name="name"/> or its observed <c>shared_&lt;name with - for _&gt;-5f&lt;suffix&gt;</c> form,
    /// with or without the name's publisher prefix (the part before its first <c>_</c>).
    /// </summary>
    internal static bool MatchesDeclaredCustom(string id, string name)
    {
        var lower = name.ToLowerInvariant();
        var u = lower.IndexOf('_');
        return id == lower
            || id.StartsWith("shared_" + lower.Replace('_', '-') + "-5f", StringComparison.Ordinal)
            || (u > 0 && id.StartsWith("shared_" + lower[(u + 1)..].Replace('_', '-') + "-5f", StringComparison.Ordinal));
    }

    /// <summary>The names in the order given, the second and later of those that print alike suffixed " (2)", " (3)" ..., so no name repeats.</summary>
    private static List<string> Disambiguate(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var name in names)
        {
            var shown = name;
            for (var n = 2; !seen.Add(shown); n++)
            {
                shown = $"{name} ({n})";
            }

            result.Add(shown);
        }

        return result;
    }

    private static string? NullIfEmpty(string? text) => string.IsNullOrEmpty(text) ? null : text;

    private sealed record Doc(int SchemaVersion, IReadOnlyList<InventorySolution> Solutions);

    public static void WriteJson(TextWriter writer, Inventory inventory) =>
        writer.Write(JsonSerializer.Serialize(new Doc(JsonOutput.InventorySchemaVersion, inventory.Solutions), ManifestReport.Options) + "\n");

    public static void WriteText(TextWriter writer, Inventory inventory)
    {
        var sb = new StringBuilder();
        foreach (var s in inventory.Solutions)
        {
            sb.Append($"{TextReport.Clean(s.Path)} ({s.UniqueName})\n");
            Section(sb, "licenceDrivers", s.LicenceDrivers, d => $"{d.Id}: {d.Need} where: {string.Join("; ", d.Where)} sources: {string.Join(' ', d.Sources)}");
            Section(sb, "notClassified", s.NotClassified, n => $"{n.Id}: {n.Note}");
            Section(sb, "connectors", s.Connectors, c => $"{c.Id}: references {List(c.References)}; users {List(c.Users.Select(User))}");
            Section(sb, "customConnectors", s.CustomConnectors, c => $"{c.Name} ({(c.InSolution ? "in solution" : "not in solution")})");
            Section(sb, "httpActions", s.HttpActions, h => $"flow '{h.Flow}' action '{h.Action}' {h.Type} {h.Endpoint}" + Host(h, inventory.ShowValues) switch
            {
                null => "",
                "not shown" => " host not shown (--show-values)",
                var host => " host " + host,
            });
            Section(sb, "requestTriggers", s.RequestTriggers, t => $"flow '{t.Flow}' trigger '{t.Trigger}' kind {t.Kind ?? "none"}");
            Section(sb, "childFlows", s.ChildFlows, c => $"flow '{c.Flow}' calls " + (c.Child is null ? "a flow not in this solution" : $"'{c.Child}'"));
            Section(sb, "notRead", s.NotRead, n => n);
        }

        writer.Write(sb.Append(Footer).Append('\n').ToString());

        static void Section<T>(StringBuilder sb, string name, IReadOnlyList<T> items, Func<T, string> line)
        {
            sb.Append($"  {name} ({items.Count}):\n");
            foreach (var text in items.Count == 0 ? ["none"] : items.Select(line))
            {
                sb.Append($"    {text}\n");
            }
        }

        static string List(IEnumerable<string> items) => string.Join(", ", items.DefaultIfEmpty("none"));
    }

    /// <summary>Writes the Markdown report, at most <paramref name="maxChars"/> long: a longer one stops at a whole line and ends with the totals of every section and a truncation notice before the footer.</summary>
    public static void WriteMarkdown(TextWriter writer, Inventory inventory, int maxChars = MarkdownLimit)
    {
        var sb = new StringBuilder();
        foreach (var s in inventory.Solutions)
        {
            if (sb.Length > 0)
            {
                sb.Append('\n');
            }

            sb.Append($"## {Escape(s.Path)} ({Escape(s.UniqueName)})\n");
            Table(sb, "licenceDrivers", ["Driver", "Needs", "Where", "Sources"], s.LicenceDrivers, d => [d.Id, Escape(d.Need), Escape(string.Join("; ", d.Where)), string.Join(" ", d.Sources)]);
            Table(sb, "notClassified", ["Connector", "Note"], s.NotClassified, n => [Escape(n.Id), Escape(n.Note)]);
            Table(sb, "connectors", ["Connector", "References", "Users"], s.Connectors, c =>
                [Escape(c.Id), Escape(string.Join(", ", c.References.DefaultIfEmpty("none"))), Escape(string.Join(", ", c.Users.Select(User).DefaultIfEmpty("none")))]);
            Table(sb, "customConnectors", ["Name", "In solution"], s.CustomConnectors, c => [Escape(c.Name), c.InSolution ? "yes" : "no"]);
            Table(sb, "httpActions", ["Flow", "Action", "Type", "Endpoint", "Host"], s.HttpActions, h =>
                [Escape(h.Flow), Escape(h.Action), Escape(h.Type), h.Endpoint, Escape(Host(h, inventory.ShowValues))]);
            Table(sb, "requestTriggers", ["Flow", "Trigger", "Kind"], s.RequestTriggers, t => [Escape(t.Flow), Escape(t.Trigger), Escape(t.Kind)]);
            Table(sb, "childFlows", ["Flow", "Calls"], s.ChildFlows, c => [Escape(c.Flow), c.Child is null ? "a flow not in this solution" : Escape(c.Child)]);
            Table(sb, "notRead", ["Not read"], s.NotRead, n => [Escape(n)]);
        }

        var tail = "\n" + Footer + "\n";
        if (sb.Length + tail.Length > maxChars)
        {
            var ss = inventory.Solutions;
            var notice = $"\n_Report truncated at {maxChars} characters. In total: {ss.Count} solutions, {ss.Sum(s => s.LicenceDrivers.Count)} licence drivers, "
                + $"{ss.Sum(s => s.NotClassified.Count)} not classified, {ss.Sum(s => s.Connectors.Count)} connectors, {ss.Sum(s => s.CustomConnectors.Count)} custom connectors, "
                + $"{ss.Sum(s => s.HttpActions.Count)} HTTP actions, {ss.Sum(s => s.RequestTriggers.Count)} request triggers, {ss.Sum(s => s.ChildFlows.Count)} child flows, "
                + $"{ss.Sum(s => s.NotRead.Count)} not read. Run with --format json for the full report._\n";
            var room = Math.Max(0, maxChars - tail.Length - notice.Length);
            var cut = room == 0 ? 0 : sb.ToString(0, Math.Min(room, sb.Length)).LastIndexOf('\n') + 1;
            sb.Length = cut;
            sb.Append(notice);
        }

        writer.Write(sb.Append(tail).ToString());

        static void Table<T>(StringBuilder sb, string name, string[] header, IReadOnlyList<T> items, Func<T, string[]> cells)
        {
            sb.Append($"\n### {name}\n\n");
            if (items.Count == 0)
            {
                sb.Append("None.\n");
                return;
            }

            sb.Append($"| {string.Join(" | ", header)} |\n|{string.Concat(header.Select(_ => "---|"))}\n");
            foreach (var item in items)
            {
                sb.Append($"| {string.Join(" | ", cells(item))} |\n");
            }
        }

        static string Escape(string? text) => MarkdownReport.Escape(text);
    }

    /// <summary>One <c>note:</c> line on stderr per <c>notRead</c> sentence.</summary>
    public static void WriteNotes(TextWriter error, Inventory inventory)
    {
        foreach (var s in inventory.Solutions)
        {
            foreach (var line in s.NotRead)
            {
                error.WriteLine($"note: {TextReport.Clean(s.Path)}: {line}");
            }
        }
    }

    private static string User(InventoryUser u) => $"{u.Kind} '{u.Name}'";

    /// <summary>The host, "not shown" for a literal endpoint whose host is held back, else null.</summary>
    private static string? Host(InventoryHttpAction h, bool show) => h.Host ?? (!show && h.Endpoint == "literal" ? "not shown" : null);
}