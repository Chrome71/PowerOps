using PowerOps.Core.Diff;
using PowerOps.Core.Model;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Rules;

public sealed class PO034RoleWritesUnusedTable : IRule, INotChecked
{
    // Platform tables that hold a user's own runtime state, which a role copied from Basic User or App Opener grants: background jobs, process sessions, saved views and forms, settings, imports.
    // UserEntityUISettings: Learn lists Create, Read and Write on it among the minimum privileges. Business tables (Account, Contact, SharePointData, msdyn_*) stay checked.
    private static readonly string[] PlatformTables =
    [
        "UserEntityUISettings", "AsyncOperation", "WorkflowSession", "TranslationProcess", "NewProcess", "ExpiredProcess", "UserForm", "UserQuery", "UserQueryVisualizations",
        "UserApplicationMetadata", "UserEntityInstanceData", "UserSettings", "TraceLog", "MailboxTrackingFolder", "CallbackRegistration", "ExchangeSyncIdMapping", "Import", "ImportFile", "ImportMap",
        "ProcessSession", "ActionCard", "ActionCardUserSettings", "EmailSignature", "PersonalDocumentTemplate", "SyncError", "ExpanderEvent",
    ];

    public string Id => "PO034";

    public Severity Severity => Severity.Warning;

    public string Title => "Security role can create or write a table that no component PowerOps reads in the solution uses";

    public string Fix => "Check whether the role's users need to create or write that table, and remove those privileges from the role if they don't.";

    public IEnumerable<Finding> Evaluate(Solution solution)
    {
        var reason = Unreadable(solution);
        return reason is not null ? [] : Left(solution).Select(x => new Finding(Id, Severity, Message(x.Role, x.Tables), x.Role.File, x.Role.Name));
    }

    // One finding per role: a role with many unused tables gave one finding per table, which buried the rest of the report.
    private static string Message(Role role, List<(string Table, string Verbs)> tables)
    {
        if (tables.Count == 1)
        {
            var t = tables[0];
            return $"Role '{role.Name}' has {t.Verbs} on '{t.Table}', which no component PowerOps reads in the solution uses, so it may grant more than the solution needs.";
        }

        var list = string.Join(", ", tables.Take(5).Select(t => $"{t.Table} ({t.Verbs})")) + (tables.Count > 5 ? $", and {tables.Count - 5} more" : "");
        return $"Role '{role.Name}' can create or write {tables.Count} tables that no component PowerOps reads in the solution uses ({list}), so it may grant more than the solution needs.";
    }

    // Plugin code, classic workflows, agent parts it can't place and the YAML layout's canvas apps and agents (not read for their tables) can write any table, so a finding there could be wrong. A business rule counts for its primary table and a Dataverse tool for the table it names (M74).
    public IEnumerable<string> NotChecked(Solution solution) =>
        Unreadable(solution) is { } reason
            ? Left(solution).Select(x => $"PO034 not checked for role '{x.Role.Name}': {x.Tables.Count} of the tables it can create or write are used by no component PowerOps reads, and the solution holds {reason}, whose table use isn't read.")
            : [];

    private static string? Unreadable(Solution s) =>
        s.RootComponents.Any(c => c.Type == "91") ? "a plugin assembly"
        : s.CanvasApps.Any(c => c.Tables is null) ? "a canvas app with no readable CdsDependencies"
        : YamlCanvasApps(s) ? "a canvas app of the YAML layout"
        : s.Workflows.Any(w => w.ClientData is null && !IsBusinessRule(w)) ? "a workflow with no readable definition"
        : ComponentCoverage.Gaps(s).Any() ? "a manifest component without readable metadata"
        : DynamicTable(s) ?? (YamlAgentFolder(s) is { } agent ? $"the YAML agent folder '{Cut(agent)}'" : AgentBlocker(s));

    // The YAML layout (the only one with SourceFolders) lists each canvasapp.yml in CanvasAppTexts but doesn't read its CdsDependencies into CanvasApps, so the tables such an app uses are not known.
    // An app is there too, with no canvasapp.yml, when the solution names a canvas app root component (type 300) or a `canvasapps/` folder, or holds formulas or package hosts, and CanvasApps is empty (M3).
    private static bool YamlCanvasApps(Solution s) =>
        s.SourceFolders is { } folders
        && (s.CanvasAppTexts.Count > s.CanvasApps.Count
            || s.CanvasApps.Count == 0
                && (s.RootComponents.Any(c => c.Type == "300")
                    || s.CanvasFormulas.Count > 0
                    || s.CanvasPackageHosts.Count > 0
                    || folders.Any(f => f.StartsWith("canvasapps/", StringComparison.OrdinalIgnoreCase))));

    // The YAML layout doesn't read agents into Agents either: any `bots/` or `botcomponents/` folder of the solution may hold one that uses a table. The first in ordinal order.
    private static string? YamlAgentFolder(Solution s) =>
        s.SourceFolders?.FirstOrDefault(f => f.StartsWith("bots/", StringComparison.OrdinalIgnoreCase) || f.StartsWith("botcomponents/", StringComparison.OrdinalIgnoreCase));

    private static bool IsBusinessRule(Workflow w) => w is { Category: 2, PrimaryEntity: not null };

    // The Dataverse connector operations that act on the table their entityName parameter names.
    private static readonly HashSet<string> TableOperations = new(StringComparer.OrdinalIgnoreCase)
    {
        "ListRecords", "GetItem", "CreateRecord", "UpdateRecord", "UpdateOnlyRecord", "DeleteRecord", "AssociateEntities", "DisassociateEntities", "PerformBoundAction",
    };

    // The first cloud flow action, in flow then walk order, whose table is an expression, so the table it writes isn't known.
    private static string? DynamicTable(Solution s)
    {
        foreach (var (w, flow) in RuleHelpers.CloudFlows(s))
        {
            foreach (var dataverse in flow.DataverseActions)
            {
                if (dataverse.EntitySet is null && dataverse.OperationId is { } op && TableOperations.Contains(op))
                {
                    return $"flow '{Cut(w.Name)}' action '{Cut(dataverse.Name)}' (a Dataverse action whose entityName is an expression)";
                }
            }
        }

        return null;
    }

    // The first agent, in order of its bot.xml, that has a part whose table use isn't read: an unread file, another component, a topic with an action node, then a tool.
    private static string? AgentBlocker(Solution s)
    {
        foreach (var a in s.Agents.OrderBy(a => a.File, StringComparer.Ordinal))
        {
            var at = $"agent '{a.SchemaName}'";
            if (a.UnreadFiles.FirstOrDefault() is { } unread)
            {
                return $"{at} file '{unread}' (YAML keys PowerOps can't map)";
            }

            if (a.OtherComponents.FirstOrDefault() is { } other)
            {
                return $"{at} file '{other.File}' ({(other.Kind is null ? "a component with no kind" : $"a component of kind '{Cut(other.Kind)}'")})";
            }

            if (a.ActionDialogs.FirstOrDefault() is { } dialog)
            {
                return $"{at} file '{dialog.File}' (a topic or child agent with a '{Cut(dialog.Kind!)}' node)";
            }

            foreach (var t in a.Tools.OrderBy(t => t.File, StringComparer.Ordinal))
            {
                if (ToolBlocker(s, t) is { } why)
                {
                    return $"{at} tool '{t.SchemaName}' ({why})";
                }
            }
        }

        return null;
    }

    private static string? ToolBlocker(Solution s, AgentTool t) =>
        t.Kind == "McpTool" || t.Mcp ? "an MCP tool"
        : t.Action == "InvokeConnectorTaskAction" ? t.Table switch
        {
            null => "it names no table",
            { EntitySet: null } => "its entityName is not a literal entity set name",
            { Name: null } => $"its entity set '{Cut(t.Table.EntitySet!)}' names no table in the solution",
            _ => null,
        }
        : t.Action == "InvokeFlowTaskAction" ? (t.FlowId is not null && s.Workflows.Any(w => w.Id == t.FlowId) ? null : "its flow is not in the solution")
        : t.Action is null ? "it has no action kind"
        : $"its action is '{Cut(t.Action)}'";

    private static string Cut(string value) => SolutionDiff.Truncate(value, 100);

    // Per custom role with known privileges: the tables it can Create or Write that nothing in the solution uses, sorted ordinal ignoring case, with the verbs named.
    private static IEnumerable<(Role Role, List<(string Table, string Verbs)> Tables)> Left(Solution s)
    {
        var used = new HashSet<string>(PlatformTables, StringComparer.OrdinalIgnoreCase);
        used.UnionWith(s.RootComponents.Where(c => c.Type == "1" && c.SchemaName is not null).Select(c => c.SchemaName!));
        used.UnionWith(s.AppModules.SelectMany(a => a.Tables));
        used.UnionWith(s.SiteMaps.SelectMany(m => m.Tables));
        used.UnionWith(s.MissingDependencies.Where(d => d.Required.Type == "1" && d.Required.SchemaName is not null).Select(d => d.Required.SchemaName!));
        used.UnionWith(s.CanvasApps.SelectMany(c => c.Tables ?? []));
        used.UnionWith(s.Workflows.Where(IsBusinessRule).Select(w => w.PrimaryEntity!));
        used.UnionWith(s.Agents.SelectMany(a => a.Tools).Select(t => t.Table?.Name).OfType<string>()); // a guard for a table file whose root component is missing; in an export that table is already used

        // The tables cloud flows act on: each Dataverse action's literal entity set and each trigger's table, and the table a solution table's EntitySetName maps such a set to.
        // Text elsewhere in a flow, such as a Compose or an email body, doesn't count.
        var flowNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, flow) in RuleHelpers.CloudFlows(s))
        {
            flowNames.UnionWith(flow.DataverseActions.Select(a => a.EntitySet).OfType<string>());
            flowNames.UnionWith(flow.Triggers.Select(t => t.Entity).OfType<string>());
        }

        flowNames.UnionWith([.. flowNames.Select(n => s.EntitySets.GetValueOrDefault(n)).OfType<string>()]);

        // A set not in the solution's tables still matches a table by the regular plurals: s, es, and ies for a consonant and y.
        bool InFlow(string table) =>
            flowNames.Contains(table) || flowNames.Contains(table + "s") || flowNames.Contains(table + "es")
            || (table.Length > 1 && table[^1] is 'y' or 'Y' && !"aeiouAEIOU".Contains(table[^2]) && flowNames.Contains(table[..^1] + "ies"));

        foreach (var role in SecurityRoles.Custom(s).Where(r => r.Privileges is not null))
        {
            var tables = new Dictionary<string, (string Table, bool Create, bool Write)>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in role.Privileges!)
            {
                var create = SecurityRoles.Table(p, "Create");
                if ((create ?? SecurityRoles.Table(p, "Write")) is not { } table || used.Contains(table))
                {
                    continue;
                }

                var (first, c, w) = tables.GetValueOrDefault(table, (table, false, false));
                tables[table] = (first, c || create is not null, w || create is null);
            }

            var left = tables.Values.Where(t => !InFlow(t.Table))
                .OrderBy(t => t.Table, StringComparer.OrdinalIgnoreCase)
                .Select(t => (t.Table, t.Create && t.Write ? "Create and Write" : t.Create ? "Create" : "Write"))
                .ToList();
            if (left.Count > 0)
            {
                yield return (role, left);
            }
        }
    }
}