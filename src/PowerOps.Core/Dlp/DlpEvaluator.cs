using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Rules;

namespace PowerOps.Core.Dlp;

/// <summary>One evaluated solution recorded in a DLP report.</summary>
public sealed record DlpEvaluatedSolution(string Path, string UniqueName);

/// <summary>Outcome of one applicable policy on one solution resource.</summary>
public sealed record DlpPolicyVerdict(string Name, string Result);

/// <summary>DLP evaluation result for one flow, app, agent tool, or unused connection reference.</summary>
public sealed record DlpResourceResult(
    string Solution,
    string Kind,
    string Name,
    IReadOnlyList<string> Connectors,
    string Result,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<DlpPolicyVerdict> Policies);

/// <summary>Complete offline DLP evaluation across one or more loaded solutions.</summary>
public sealed record DlpEvaluation(
    DlpEnvironment Environment,
    string CapturedAt,
    string Result,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<DlpEvaluatedSolution> Solutions,
    IReadOnlyList<DlpResourceResult> Resources,
    IReadOnlyList<string> OverallNotes)
{
    /// <summary>The redacted inventory built once for the evaluation, so a caller prints its <c>notRead</c> notes without building it again.</summary>
    public Inventory Inventory { get; init; } = new([], false);
}

/// <summary>Evaluates classic Power Platform data policies offline against discovered solutions.</summary>
public static class DlpEvaluator
{
    private const int MaxSkippedLinkNotes = 20;
    private const string DataverseConnector = "shared_commondataserviceforapps";

    /// <summary>
    /// The 25 connectors that a data policy can't block, by the ids their Learn connector pages name (Learn, <c>power-platform/admin/dlp-connector-classification</c>, verified: 2026-12-02;
    /// Microsoft Copilot Studio links to <c>connectors/powervirtualagents</c>): under <c>defaultGroup: "blocked"</c> an unlisted one is Non-Business.
    /// An explicit <c>blocked</c> entry of the policy is still checked before this set.
    /// </summary>
    private static readonly HashSet<string> Unblockable = new(StringComparer.Ordinal)
    {
        "shared_approvals", "shared_cloudappsecurity", "shared_commondataservice", "shared_commondataserviceforapps", "shared_excelonlinebusiness", "shared_flowpush",
        "shared_kaizala", "shared_microsoftformspro", "shared_office365", "shared_office365groups", "shared_office365groupsmail",
        "shared_office365users", "shared_onedriveforbusiness", "shared_onenote", "shared_planner", "shared_powerappsnotification", "shared_powerappsnotificationv2",
        "shared_powerbi", "shared_powervirtualagents", "shared_sharepointonline", "shared_shifts", "shared_skypeforbiz", "shared_teams", "shared_todo", "shared_yammer",
    };

    private sealed record ResourceCandidate(
        int SolutionIndex,
        string SolutionDisplay,
        string Kind,
        string RawIdentity,
        string DisplayName,
        List<string> RawConnectors,
        List<string> CoverageReasons,
        bool HasHttp,
        IReadOnlyList<string>? RequestKinds, // null when the flow has no Request trigger
        bool IsAgentTool,
        Func<string, bool> IsCustomConnector,
        IReadOnlyDictionary<string, HashSet<string>>? ConnectorOperations = null,
        HashSet<string>? ConnectorsWithUnknownActions = null);

    /// <summary>Evaluates <paramref name="snapshot"/> against <paramref name="solutions"/> and <paramref name="skippedLinks"/>.</summary>
    public static DlpEvaluation Evaluate(
        DlpSnapshot snapshot,
        IReadOnlyList<LoadedSolution> solutions,
        IReadOnlyList<string>? skippedLinks = null)
    {
        var environment = new DlpEnvironment(TextReport.Clean(snapshot.Environment.Id), TextReport.Clean(snapshot.Environment.Name));
        var targetId = snapshot.Environment.Id.Trim();
        var acpMode = EffectiveAcpMode(snapshot);
        var evaluateClassic = acpMode != "acp-only";
        var evaluateAcp = snapshot.SchemaVersion >= 2 && acpMode is "mixed" or "acp-only";
        var applicable = evaluateClassic ? snapshot.Policies.Where(p => AppliesToEnvironment(p, targetId)).ToList() : [];
        var overallNotes = new List<string>();
        var applicableAcp = evaluateAcp ? ApplicableAcpPolicies(snapshot, targetId, overallNotes) : [];

        AddSnapshotAndLinkNotes(snapshot, acpMode, applicableAcp, skippedLinks ?? [], overallNotes);

        var evaluatedSolutions = new List<DlpEvaluatedSolution>(solutions.Count);
        var candidates = new List<ResourceCandidate>();

        var inventories = new List<InventorySolution>(solutions.Count);
        for (var idx = 0; idx < solutions.Count; idx++)
        {
            inventories.Add(CollectSolution(idx, solutions[idx], evaluatedSolutions, candidates, overallNotes));
        }

        candidates.Sort(CompareCandidates);

        var resources = new List<DlpResourceResult>(candidates.Count);
        var resourceSummaries = new List<string>();
        foreach (var candidate in candidates)
        {
            var res = EvaluateResource(candidate, applicable, applicableAcp);
            resources.Add(res);
            if (res.Result != "permitted")
            {
                resourceSummaries.Add($"{res.Solution} {res.Kind} '{res.Name}': {res.Result} ({string.Join("; ", res.Reasons)})");
            }
        }

        var distinctOverall = overallNotes.Distinct(StringComparer.Ordinal).ToList();
        var overallReasons = distinctOverall.Concat(resourceSummaries).Distinct(StringComparer.Ordinal).ToList();
        var overallResult = DetermineOverallResult(resources, distinctOverall);

        return new DlpEvaluation(environment, snapshot.CapturedAt, overallResult, overallReasons, evaluatedSolutions, resources, distinctOverall)
        {
            Inventory = new Inventory(inventories, false),
        };
    }

    private static string EffectiveAcpMode(DlpSnapshot snapshot) =>
        snapshot.SchemaVersion >= 2
            ? snapshot.AcpEnforcementMode ?? (snapshot.AdvancedConnectorPolicies == "none" ? "none" : "unknown")
            : snapshot.AdvancedConnectorPolicies == "none" ? "none" : "v1-present";

    private static List<DlpAcpPolicy> ApplicableAcpPolicies(DlpSnapshot snapshot, string targetId, List<string> overallNotes)
    {
        var groupIds = snapshot.EnvironmentGroups?.Select(g => g.Id.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var result = new List<DlpAcpPolicy>();
        foreach (var policy in snapshot.AcpPolicies)
        {
            switch (policy.AssignmentScope)
            {
                case "environment":
                    if (policy.Environments.Any(e => string.Equals(e.Trim(), targetId, StringComparison.OrdinalIgnoreCase)))
                    {
                        result.Add(policy);
                    }

                    break;
                case "environment-group":
                    if (groupIds is null)
                    {
                        overallNotes.Add($"ACP policy '{TextReport.Clean(policy.Name)}': environmentGroups not provided to resolve environment-group assignment");
                    }
                    else if (policy.EnvironmentGroups.Any(g => groupIds.Contains(g.Trim())))
                    {
                        result.Add(policy);
                    }

                    break;
                case "unknown":
                    result.Add(policy);
                    break;
            }
        }

        return result;
    }

    private static void AddSnapshotAndLinkNotes(DlpSnapshot snapshot, string acpMode, IReadOnlyList<DlpAcpPolicy> applicableAcp, IReadOnlyList<string> skippedLinks, List<string> notes)
    {
        if (acpMode != "acp-only" && snapshot.Enumeration != "complete")
        {
            notes.Add($"snapshot enumeration is '{TextReport.Clean(snapshot.Enumeration)}'");
        }

        if (snapshot.SchemaVersion == 1)
        {
            if (snapshot.AdvancedConnectorPolicies != "none")
            {
                notes.Add($"advancedConnectorPolicies is '{TextReport.Clean(snapshot.AdvancedConnectorPolicies)}'");
            }
        }
        else
        {
            if (acpMode == "unknown")
            {
                notes.Add($"advancedConnectorPolicies is '{TextReport.Clean(snapshot.AdvancedConnectorPolicies)}' and acpEnforcementMode is unknown");
            }
            else if (acpMode is "mixed" or "acp-only")
            {
                if (snapshot.AcpEnumeration != "complete")
                {
                    notes.Add($"acpEnumeration is '{TextReport.Clean(snapshot.AcpEnumeration ?? "unknown")}'");
                }

                if (!snapshot.AcpPoliciesProvided)
                {
                    notes.Add($"acpEnforcementMode is '{acpMode}' without acpPolicies");
                }
                else if (applicableAcp.Count == 0 && (acpMode == "acp-only" || snapshot.AdvancedConnectorPolicies == "present") && snapshot.AcpPolicies.All(p => p.AssignmentScope != "environment-group" || snapshot.EnvironmentGroups is not null))
                {
                    notes.Add($"acpEnforcementMode is '{acpMode}' with no applicable ACP policy");
                }
            }
        }

        foreach (var link in skippedLinks.Take(MaxSkippedLinkNotes))
        {
            notes.Add($"{DisplayRedact(link)}: a link inside the solution, not followed and not read");
        }

        if (skippedLinks.Count > MaxSkippedLinkNotes)
        {
            notes.Add($"and {skippedLinks.Count - MaxSkippedLinkNotes} more links, not followed and not read");
        }
    }

    private static InventorySolution CollectSolution(
        int idx,
        LoadedSolution loaded,
        List<DlpEvaluatedSolution> evaluatedSolutions,
        List<ResourceCandidate> candidates,
        List<string> overallNotes)
    {
        var s = loaded.Solution;
        var solDisplay = DisplayRedact(s.UniqueName);
        evaluatedSolutions.Add(new DlpEvaluatedSolution(TextReport.Clean(loaded.Path), solDisplay));

        var inv = InventoryReport.Build([loaded], showValues: false).Solutions[0];
        var readableApps = s.CanvasApps.Where(a => a.Connections is not null && a.Tables is not null).ToList();
        var declaredCustom = CollectDeclaredCustomConnectors(s, readableApps);
        var declaredKnownNames = declaredCustom.Where(c => c.Known).Select(c => c.Name).ToList();

        bool IsCustom(string rawId) => InventoryReport.LooksLikeCustomConnector(rawId, declaredKnownNames);

        var solutionUsed = new HashSet<string>(StringComparer.Ordinal);
        var solCandidates = new List<ResourceCandidate>();

        CollectFlows(idx, loaded.Path, solDisplay, s, IsCustom, solCandidates, solutionUsed);
        CollectApps(idx, solDisplay, readableApps, IsCustom, solCandidates, solutionUsed);
        CollectAgentTools(idx, loaded.Path, solDisplay, s, IsCustom, solCandidates, solutionUsed);
        CollectConnectionReferences(idx, solDisplay, s, IsCustom, solCandidates, solutionUsed);

        candidates.AddRange(solCandidates);
        AddSolutionNotes(solDisplay, s, inv, declaredCustom, solutionUsed, overallNotes);
        return inv;
    }

    private static List<(string Name, bool Known)> CollectDeclaredCustomConnectors(Solution s, IReadOnlyList<CanvasAppMeta> readableApps) =>
        s.RootComponents.Where(c => c.Type == "372").Select(c => c.SchemaName)
            .Concat(s.MissingDependencies.Where(d => d.Required.Type == "372").Select(d => d.Required.SchemaName))
            .Concat(readableApps.SelectMany(a => a.Connectors ?? []))
            .Select(n => string.IsNullOrEmpty(n) ? (Name: "(no schema name)", Known: false) : (Name: n, Known: true))
            .GroupBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static void CollectFlows(
        int idx,
        string loadedPath,
        string solDisplay,
        Solution s,
        Func<string, bool> isCustom,
        List<ResourceCandidate> candidates,
        HashSet<string> solutionUsed)
    {
        var cloudFlows = RuleHelpers.ValidatedCloudFlows(s, loadedPath);

        foreach (var (w, f) in cloudFlows)
        {

            var rawSet = new HashSet<string>(StringComparer.Ordinal);
            var unreadable = new List<string>();

            foreach (var r in f.ConnectionReferences)
            {
                if (InventoryReport.Segment(r.ApiName) is { } apiSeg)
                {
                    rawSet.Add(apiSeg);
                }
                else
                {
                    unreadable.Add("flow connection reference has no readable connector id");
                }

                if (!string.IsNullOrEmpty(r.LogicalName)
                    && FindSolutionRef(s.ConnectionReferences, r.LogicalName, loadedPath) is { } solRef
                    && InventoryReport.Segment(solRef.ConnectorId) is { } solSeg)
                {
                    rawSet.Add(solSeg);
                }
            }

            var operations = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            var unknownActions = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (type, kind, apiId, connectionName, opId) in f.Actions.Select(a => (a.Type, (string?)null, a.ApiId, a.ConnectionName, a.OperationId)).Concat(f.Triggers.Select(t => (t.Type, t.Kind, t.ApiId, t.ConnectionName, t.OperationId))))
            {
                if (InventoryReport.HostConnector(type, apiId, connectionName, f, out var unresolved, kind) is { } hostSeg)
                {
                    rawSet.Add(hostSeg);
                    if (!string.IsNullOrWhiteSpace(opId))
                    {
                        if (!operations.TryGetValue(hostSeg, out var ops))
                        {
                            operations[hostSeg] = ops = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        }

                        ops.Add(opId);
                    }
                    else
                    {
                        unknownActions.Add(hostSeg);
                    }
                }
                else if (unresolved)
                {
                    unreadable.Add("flow action or trigger has no readable connector id: its host names no readable /apis/ connector id and no connection reference backs it");
                }
            }

            var hasHttp = f.Actions.Any(a => a.Endpoint is not null)
                || f.Triggers.Any(t => string.Equals(t.Type, "Http", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(t.Type, "HttpWebhook", StringComparison.OrdinalIgnoreCase));
            var requests = f.Triggers.Where(t => string.Equals(t.Type, "Request", StringComparison.OrdinalIgnoreCase)).ToList();
            // A Request trigger of kind ApiConnection whose connector resolves is judged by that connector, already in rawSet; an unresolved one stays a gap.
            requests.RemoveAll(t => string.Equals(t.Kind, "ApiConnection", StringComparison.OrdinalIgnoreCase)
                && InventoryReport.HostConnector(t.Type, t.ApiId, t.ConnectionName, f, out _, t.Kind) is not null);
            IReadOnlyList<string>? requestKinds = requests.Count == 0 ? null
                : [.. requests.Where(t => !string.IsNullOrEmpty(t.Kind)).Select(t => DisplayRedact(t.Kind)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

            if (rawSet.Count == 0 && unreadable.Count == 0 && !hasHttp && requestKinds is null)
            {
                continue;
            }

            AddCandidate(idx, solDisplay, "flow", !string.IsNullOrEmpty(w.Id) ? w.Id : w.File, DisplayRedact(w.Name),
                rawSet, unreadable, hasHttp, requestKinds, isAgentTool: false, isCustom, candidates, solutionUsed, operations, unknownActions);
        }
    }

    private static void CollectApps(
        int idx,
        string solDisplay,
        IReadOnlyList<CanvasAppMeta> readableApps,
        Func<string, bool> isCustom,
        List<ResourceCandidate> candidates,
        HashSet<string> solutionUsed)
    {
        foreach (var app in readableApps)
        {
            var kind = app.Type switch { 2 => "customPage", 4 => "codeApp", _ => "canvasApp" };
            var rawSet = new HashSet<string>(StringComparer.Ordinal);
            var unreadable = new List<string>();

            foreach (var kv in app.Connections!.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (InventoryReport.Segment(kv.Value) is { } seg)
                {
                    rawSet.Add(seg);
                }
                else
                {
                    unreadable.Add($"app connection entry '{DisplayRedact(kv.Key)}' has no readable connector id");
                }
            }

            if (app.Tables!.Count > 0)
            {
                rawSet.Add(DataverseConnector);
            }

            if (rawSet.Count == 0 && unreadable.Count == 0)
            {
                continue;
            }

            var rawId = !string.IsNullOrEmpty(app.File) ? app.File : $"{kind}:{app.Name}";
            AddCandidate(idx, solDisplay, kind, rawId, DisplayRedact(app.Name),
                rawSet, unreadable, hasHttp: false, requestKinds: null, isAgentTool: false, isCustom, candidates, solutionUsed);
        }
    }

    private static void CollectAgentTools(
        int idx,
        string loadedPath,
        string solDisplay,
        Solution s,
        Func<string, bool> isCustom,
        List<ResourceCandidate> candidates,
        HashSet<string> solutionUsed)
    {
        foreach (var agent in s.Agents)
        {
            foreach (var tool in agent.Tools.Where(t => t.Kind == "McpTool" && t.ConnectionReference is not null))
            {
                var rawSet = new HashSet<string>(StringComparer.Ordinal);
                var unreadable = new List<string>();
                if (FindSolutionRef(s.ConnectionReferences, tool.ConnectionReference!, loadedPath) is { } solRef
                    && InventoryReport.Segment(solRef.ConnectorId) is { } seg)
                {
                    rawSet.Add(seg);
                }
                else
                {
                    unreadable.Add($"agent tool connection reference '{DisplayRedact(tool.ConnectionReference)}' has no readable connector id");
                }

                var rawId = $"{agent.File}::{tool.File}::{tool.SchemaName}";
                AddCandidate(idx, solDisplay, "agentTool", rawId, DisplayRedact(tool.SchemaName),
                    rawSet, unreadable, hasHttp: false, requestKinds: null, isAgentTool: true, isCustom, candidates, solutionUsed);
            }
        }
    }

    private static void CollectConnectionReferences(
        int idx,
        string solDisplay,
        Solution s,
        Func<string, bool> isCustom,
        List<ResourceCandidate> candidates,
        HashSet<string> solutionUsed)
    {
        var usedByResources = new HashSet<string>(solutionUsed, StringComparer.Ordinal);
        foreach (var cr in s.ConnectionReferences)
        {
            var seg = InventoryReport.Segment(cr.ConnectorId);
            if (seg is not null && usedByResources.Contains(seg))
            {
                continue;
            }

            var displayName = !string.IsNullOrEmpty(cr.LogicalName)
                ? DisplayRedact(cr.LogicalName)
                : seg is not null ? DisplayRedact(seg) : "(unnamed)";
            var rawSet = new HashSet<string>(StringComparer.Ordinal);
            var unreadable = new List<string>();
            if (seg is not null)
            {
                rawSet.Add(seg);
            }
            else
            {
                unreadable.Add($"solution connection reference '{displayName}' has no readable connector id");
            }

            var rawId = $"{cr.File}::{cr.LogicalName}::{cr.ConnectorId}";
            AddCandidate(idx, solDisplay, "connectionReference", rawId, displayName,
                rawSet, unreadable, hasHttp: false, requestKinds: null, isAgentTool: false, isCustom, candidates, solutionUsed);
        }
    }

    private static void AddCandidate(
        int idx,
        string solDisplay,
        string kind,
        string rawId,
        string displayName,
        HashSet<string> rawSet,
        List<string> unreadable,
        bool hasHttp,
        IReadOnlyList<string>? requestKinds,
        bool isAgentTool,
        Func<string, bool> isCustom,
        List<ResourceCandidate> candidates,
        HashSet<string> solutionUsed,
        IReadOnlyDictionary<string, HashSet<string>>? connectorOperations = null,
        HashSet<string>? connectorsWithUnknownActions = null)
    {
        var sorted = rawSet.OrderBy(c => c, StringComparer.Ordinal).ToList();
        foreach (var c in sorted)
        {
            solutionUsed.Add(c);
        }

        candidates.Add(new ResourceCandidate(idx, solDisplay, kind, rawId, displayName, sorted, unreadable, hasHttp, requestKinds, isAgentTool, isCustom, connectorOperations, connectorsWithUnknownActions));
    }

    private static void AddSolutionNotes(
        string solDisplay,
        Solution s,
        InventorySolution inv,
        IReadOnlyList<(string Name, bool Known)> declaredCustom,
        HashSet<string> solutionUsed,
        List<string> overallNotes)
    {
        foreach (var line in inv.NotRead)
        {
            overallNotes.Add($"{solDisplay}: {line}");
        }

        foreach (var w in s.Workflows.Where(w => w.Category is { } cat and not (0 or 1 or 2 or 3 or 4) && (cat != 5 || w.ClientData is null)))
        {
            overallNotes.Add($"{solDisplay}: workflow '{DisplayRedact(w.Name)}' (category {w.Category}) has no readable cloud-flow definition, so its connectors are not evaluated offline");
        }

        if (s.Agents.Count > 0)
        {
            overallNotes.Add($"{solDisplay}: solution holds Copilot Studio agents whose non-MCP actions, topic HTTP nodes, virtual connectors and admin channel/auth settings are not evaluated offline");
        }

        foreach (var (name, known) in declaredCustom)
        {
            if (!known || !solutionUsed.Any(c => InventoryReport.MatchesDeclaredCustom(c, name)))
            {
                var shown = known ? DisplayRedact(name) : "(no schema name)";
                overallNotes.Add($"{solDisplay}: custom connector '{shown}' has no evaluated resource binding in solution; host-URL patterns are not evaluated offline");
            }
        }
    }

    private static DlpResourceResult EvaluateResource(ResourceCandidate c, IReadOnlyList<DlpPolicy> applicable, IReadOnlyList<DlpAcpPolicy> applicableAcp)
    {
        var displayConnectors = DisplaySorted(c.RawConnectors);
        var coverageReasons = BuildCoverageReasons(c);
        var policyVerdicts = new List<DlpPolicyVerdict>(applicable.Count + applicableAcp.Count);
        var policyReasons = new List<string>();
        var prohibitedPolicies = new List<string>();
        var permittedPolicies = new List<string>();

        foreach (var policy in applicable)
        {
            var cleanPolicyName = TextReport.Clean(policy.Name);
            var verdict = EvaluatePolicyOnResource(policy, cleanPolicyName, c, policyReasons);
            policyVerdicts.Add(new DlpPolicyVerdict(cleanPolicyName, verdict));
            if (verdict == "prohibited")
            {
                prohibitedPolicies.Add(cleanPolicyName);
            }
            else if (verdict == "permitted")
            {
                permittedPolicies.Add(cleanPolicyName);
            }
        }

        foreach (var acp in applicableAcp)
        {
            var cleanPolicyName = TextReport.Clean(acp.Name);
            var verdict = EvaluateAcpPolicyOnResource(acp, cleanPolicyName, c, policyReasons);
            policyVerdicts.Add(new DlpPolicyVerdict(cleanPolicyName, verdict));
            if (verdict == "prohibited")
            {
                prohibitedPolicies.Add(cleanPolicyName);
            }
            else if (verdict == "permitted")
            {
                permittedPolicies.Add(cleanPolicyName);
            }
        }

        var reasons = new List<string>();
        reasons.AddRange(coverageReasons);
        reasons.AddRange(policyReasons);
        if (prohibitedPolicies.Count > 0 && permittedPolicies.Count > 0)
        {
            reasons.Add($"conflicting policies: prohibited by {string.Join(", ", prohibitedPolicies)}, permitted by {string.Join(", ", permittedPolicies)}");
        }

        var distinctReasons = reasons.Distinct(StringComparer.Ordinal).ToList();
        var result = prohibitedPolicies.Count > 0 ? "prohibited"
            : coverageReasons.Count > 0 || policyVerdicts.Any(p => p.Result == "incomplete") ? "incomplete"
            : "permitted";

        return new DlpResourceResult(c.SolutionDisplay, c.Kind, c.DisplayName, displayConnectors, result, distinctReasons, policyVerdicts);
    }

    private static string EvaluateAcpPolicyOnResource(DlpAcpPolicy policy, string cleanPolicyName, ResourceCandidate c, List<string> policyReasons)
    {
        if (policy.AssignmentScope == "unknown")
        {
            policyReasons.Add($"ACP policy '{cleanPolicyName}': assignmentScope unknown");
            return "incomplete";
        }

        var rulesByConnector = policy.AllowedConnectors.ToDictionary(r => r.Connector, StringComparer.Ordinal);
        var hasProhibited = false;
        var hasIncomplete = false;

        foreach (var rawId in c.RawConnectors)
        {
            // Custom connectors are evaluated by classic data policies rather than ACP allow-lists (ECO-0026).
            if (c.IsCustomConnector(rawId))
            {
                hasIncomplete = true;
                policyReasons.Add($"ACP policy '{cleanPolicyName}': custom connector '{DisplayRedact(rawId)}' is not governed by ACP allow-lists");
                continue;
            }

            if (!rulesByConnector.TryGetValue(rawId, out var rule))
            {
                hasProhibited = true;
                policyReasons.Add($"ACP policy '{cleanPolicyName}': connector '{DisplayRedact(rawId)}' is not in allowedConnectors");
                continue;
            }

            if (c.IsAgentTool && rule.McpServerBlocked)
            {
                hasProhibited = true;
                policyReasons.Add($"ACP policy '{cleanPolicyName}': MCP server connector '{DisplayRedact(rawId)}' is blocked at server level");
                continue;
            }

            switch (rule.AllowedActionsMode)
            {
                case "none":
                    hasProhibited = true;
                    policyReasons.Add($"ACP policy '{cleanPolicyName}': all actions on connector '{DisplayRedact(rawId)}' are blocked");
                    break;
                case "unknown":
                    hasIncomplete = true;
                    policyReasons.Add($"ACP policy '{cleanPolicyName}': allowedActionsMode is unknown for '{DisplayRedact(rawId)}'");
                    break;
                case "only":
                    var allowedSet = rule.AllowedActions.ToHashSet(StringComparer.OrdinalIgnoreCase);
                    if (c.Kind == "flow" && c.ConnectorOperations is not null && c.ConnectorOperations.TryGetValue(rawId, out var usedOps) && usedOps.Count > 0)
                    {
                        var disallowed = usedOps.Where(op => !allowedSet.Contains(op)).Order(StringComparer.OrdinalIgnoreCase).ToList();
                        if (disallowed.Count > 0)
                        {
                            hasProhibited = true;
                            policyReasons.Add($"ACP policy '{cleanPolicyName}': connector '{DisplayRedact(rawId)}' invokes action(s) not in allowedActions ({string.Join(", ", disallowed.Select(TextReport.Clean))})");
                        }

                        if (c.ConnectorsWithUnknownActions?.Contains(rawId) == true)
                        {
                            hasIncomplete = true;
                            policyReasons.Add($"ACP policy '{cleanPolicyName}': connector '{DisplayRedact(rawId)}' has actions without readable operationId to verify against allowedActions");
                        }
                    }
                    else
                    {
                        hasIncomplete = true;
                        policyReasons.Add($"ACP policy '{cleanPolicyName}': action-level allowlist for '{DisplayRedact(rawId)}' cannot be verified offline for {c.Kind}");
                    }

                    break;
            }
        }

        var usedSet = new HashSet<string>(c.RawConnectors, StringComparer.Ordinal);
        foreach (var u in policy.Unsupported)
        {
            if (u.Connector is null)
            {
                hasIncomplete = true;
                policyReasons.Add($"ACP policy '{cleanPolicyName}': unsupported restriction '{TextReport.Clean(u.Kind)}'");
            }
            else if (usedSet.Contains(u.Connector))
            {
                hasIncomplete = true;
                policyReasons.Add($"ACP policy '{cleanPolicyName}': unsupported restriction '{TextReport.Clean(u.Kind)}' on '{DisplayRedact(u.Connector)}'");
            }
        }

        return hasProhibited ? "prohibited" : hasIncomplete ? "incomplete" : "permitted";
    }

    private static List<string> BuildCoverageReasons(ResourceCandidate c)
    {
        var reasons = new List<string>();
        reasons.AddRange(c.CoverageReasons);

        if (c.IsAgentTool)
        {
            reasons.Add("agent tool: Copilot Studio agent tools, virtual connectors and admin channel/auth settings are not evaluated offline");
        }

        if (c.HasHttp)
        {
            reasons.Add("flow uses HTTP or HTTP webhook actions or triggers whose classic data-policy connector id and endpoint rules are not evaluated offline");
        }

        if (c.RequestKinds is { } kinds)
        {
            reasons.Add(kinds.Count > 0
                ? $"flow uses a Request trigger (kind: {string.Join(", ", kinds)}) whose classic data-policy classification is not evaluated offline"
                : "flow uses a Request trigger whose classic data-policy classification is not evaluated offline");
        }

        foreach (var conn in c.RawConnectors)
        {
            if (c.IsCustomConnector(conn))
            {
                reasons.Add($"uses custom connector '{DisplayRedact(conn)}': tenant host-URL patterns and custom code are not evaluated offline");
            }
        }

        return reasons;
    }

    private static string EvaluatePolicyOnResource(DlpPolicy policy, string cleanPolicyName, ResourceCandidate c, List<string> policyReasons)
    {
        if (policy.Scope == "unknown")
        {
            policyReasons.Add($"policy '{cleanPolicyName}': scope unknown");
            return "incomplete";
        }

        var business = new List<string>();
        var nonBusiness = new List<string>();
        var blocked = new List<string>();
        var noGroup = new List<string>();
        var unlistedCustom = new List<string>();

        foreach (var rawId in c.RawConnectors)
        {
            ClassifyConnector(policy, rawId, c.IsCustomConnector(rawId), business, nonBusiness, blocked, noGroup, unlistedCustom);
        }

        var hasProhibited = false;
        var hasIncomplete = false;

        foreach (var rawId in blocked)
        {
            hasProhibited = true;
            policyReasons.Add($"policy '{cleanPolicyName}': connector '{DisplayRedact(rawId)}' is blocked");
        }

        if (business.Count > 0 && nonBusiness.Count > 0)
        {
            hasProhibited = true;
            policyReasons.Add($"policy '{cleanPolicyName}': combines business ({string.Join(", ", DisplaySorted(business))}) and non-business ({string.Join(", ", DisplaySorted(nonBusiness))}) connectors");
        }

        foreach (var rawId in noGroup)
        {
            hasIncomplete = true;
            policyReasons.Add($"policy '{cleanPolicyName}': connector '{DisplayRedact(rawId)}' is in no group and defaultGroup is null");
        }

        foreach (var rawId in unlistedCustom)
        {
            hasIncomplete = true;
            policyReasons.Add($"policy '{cleanPolicyName}': custom connector '{DisplayRedact(rawId)}' is in no group, and defaultGroup is not applied to custom connectors offline");
        }

        var usedSet = new HashSet<string>(c.RawConnectors, StringComparer.Ordinal);
        foreach (var u in policy.Unsupported)
        {
            if (u.Connector is null)
            {
                hasIncomplete = true;
                policyReasons.Add($"policy '{cleanPolicyName}': unsupported restriction '{TextReport.Clean(u.Kind)}'");
            }
            else if (usedSet.Contains(u.Connector))
            {
                hasIncomplete = true;
                policyReasons.Add($"policy '{cleanPolicyName}': unsupported restriction '{TextReport.Clean(u.Kind)}' on '{DisplayRedact(u.Connector)}'");
            }
        }

        return hasProhibited ? "prohibited" : hasIncomplete ? "incomplete" : "permitted";
    }

    private static void ClassifyConnector(
        DlpPolicy policy,
        string rawId,
        bool isCustom,
        List<string> business,
        List<string> nonBusiness,
        List<string> blocked,
        List<string> noGroup,
        List<string> unlistedCustom)
    {
        if (policy.Blocked.Contains(rawId, StringComparer.Ordinal))
        {
            blocked.Add(rawId);
        }
        else if (policy.Business.Contains(rawId, StringComparer.Ordinal))
        {
            business.Add(rawId);
        }
        else if (policy.NonBusiness.Contains(rawId, StringComparer.Ordinal))
        {
            nonBusiness.Add(rawId);
        }
        else if (isCustom)
        {
            // Custom connectors skip policy.defaultGroup offline because snapshots lack tenant vs environment level, so this policy's verdict is incomplete.
            unlistedCustom.Add(rawId);
        }
        else
        {
            switch (policy.DefaultGroup)
            {
                case "blocked" when Unblockable.Contains(rawId):
                    nonBusiness.Add(rawId);
                    break;
                case "blocked":
                    blocked.Add(rawId);
                    break;
                case "business":
                    business.Add(rawId);
                    break;
                case "non-business":
                    nonBusiness.Add(rawId);
                    break;
                default:
                    noGroup.Add(rawId);
                    break;
            }
        }
    }

    private static bool AppliesToEnvironment(DlpPolicy policy, string targetId) =>
        policy.Scope switch
        {
            "all-environments" or "unknown" => true,
            "all-except" => !policy.Environments.Any(e => string.Equals(e.Trim(), targetId, StringComparison.OrdinalIgnoreCase)),
            "only" => policy.Environments.Any(e => string.Equals(e.Trim(), targetId, StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };

    private static ConnectionReference? FindSolutionRef(IReadOnlyList<ConnectionReference> refs, string logicalName, string loadedPath)
    {
        var matches = refs.Where(r => string.Equals(r.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count <= 1)
        {
            return matches.FirstOrDefault();
        }

        var distinctConnectors = matches
            .Select(m => InventoryReport.Segment(m.ConnectorId) ?? m.ConnectorId?.Trim() ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();
        if (distinctConnectors > 1)
        {
            throw new InvalidDataException(string.IsNullOrEmpty(loadedPath)
                ? $"duplicate connectionreference '{logicalName}' with conflicting connector IDs."
                : $"{loadedPath}: duplicate connectionreference '{logicalName}' with conflicting connector IDs.");
        }

        return matches[0];
    }

    private static int CompareCandidates(ResourceCandidate a, ResourceCandidate b)
    {
        var cmp = a.SolutionIndex.CompareTo(b.SolutionIndex);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = string.CompareOrdinal(a.Kind, b.Kind);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = string.Compare(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = string.CompareOrdinal(a.DisplayName, b.DisplayName);
        if (cmp != 0)
        {
            return cmp;
        }

        var connA = string.Join(",", DisplaySorted(a.RawConnectors));
        var connB = string.Join(",", DisplaySorted(b.RawConnectors));
        cmp = string.CompareOrdinal(connA, connB);
        return cmp != 0 ? cmp : string.CompareOrdinal(a.RawIdentity, b.RawIdentity);
    }

    private static List<string> DisplaySorted(IEnumerable<string> rawConnectors) =>
        rawConnectors.Select(DisplayRedact).Distinct(StringComparer.Ordinal).OrderBy(x => x, StringComparer.Ordinal).ToList();

    private static string DetermineOverallResult(IReadOnlyList<DlpResourceResult> resources, IReadOnlyList<string> overallNotes) =>
        resources.Any(r => r.Result == "prohibited") ? "prohibited"
        : overallNotes.Count > 0 || resources.Any(r => r.Result == "incomplete") ? "incomplete"
        : "permitted";

    private static string DisplayRedact(string? value) => InventoryReport.Redact(TextReport.Clean(value));
}