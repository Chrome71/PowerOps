using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

using PowerOps.Core.Deploy;
using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Diff;

public enum ChangeKind { Added, Removed, Changed }

/// <summary>One difference. <paramref name="Key"/> is the identity used to match components (never a file path); <paramref name="Name"/> is a display name when the key is an id.</summary>
public sealed record Change(ChangeKind Kind, string Component, string Key, string? Name, string? Detail, IReadOnlyList<string> Risks)
{
    public string Mode { get; init; } = "semantic";

    public string? BeforeDigest { get; init; }

    public string? AfterDigest { get; init; }
}

public sealed record UnreadEntry(string Kind, string Key, string Side, string Reason);

public sealed record UncomparedEntry(string Kind, string Source, string Side, int Count)
{
    /// <summary>True when both versions hold the item and their content digests differ; never serialized.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal bool ContentDiffers { get; init; }
}

public sealed record DiffResult(Solution Old, Solution New, IReadOnlyList<Change> Changes)
{
    /// <summary>What the two solutions hold that the diff means to compare but couldn't read, one sentence each; empty when it read all of it.</summary>
    public IReadOnlyList<string> NotCompared { get; init; } = [];

    public IReadOnlyList<UnreadEntry> Unread { get; init; } = [];

    public IReadOnlyList<UncomparedEntry> Uncompared { get; init; } = [];

    public bool Complete => NotCompared.Count == 0;
}

/// <summary>Stable ids of the risk labels on a <see cref="Change"/>.</summary>
public static class Risk
{
    public const string RemovedComponent = "removed-component";
    public const string FlowState = "flow-state";
    public const string ConnectionReference = "connection-reference";
    public const string EnvironmentVariable = "environment-variable";
    public const string AgentTool = "agent-tool";
    public const string AgentInstructions = "agent-instructions";
    public const string SameVersion = "same-version";

    public static string Describe(string id) => id switch
    {
        RemovedComponent => "A managed upgrade deletes components that are no longer in the new version.",
        FlowState => "A flow was turned on or off.",
        ConnectionReference => "A connection reference was added or removed.",
        EnvironmentVariable => "An environment variable was added or removed.",
        AgentTool => "An agent tool was added or removed, or its mode (whose credentials it uses) changed.",
        AgentInstructions => "An agent's instructions changed.",
        SameVersion => "The two solutions differ but carry the same version number, so importing the new one is not an upgrade: deploy plan skips it; raise the version.",
        _ => id,
    };
}

/// <summary>Compares two <see cref="Solution"/> models. Every component kind is one block in <see cref="Compare"/>; to diff a new kind, add a block there.</summary>
public static partial class SolutionDiff
{
    [GeneratedRegex(@"_[0-9a-f]+(?=_DocumentUri\.msapp$)", RegexOptions.IgnoreCase)]
    private static partial Regex PackageSuffix();

    private const string Arrow = " → ";

    private static readonly JsonWriterOptions CanonicalWriterOptions = new()
    {
        Indented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly Dictionary<string, int> UnreadKindOrder = new(StringComparer.Ordinal)
    {
        ["agent"] = 0,
        ["table"] = 1,
        ["column"] = 2,
        ["relationship"] = 3,
        ["role"] = 4,
        ["rolePrivilege"] = 5,
        ["form"] = 6,
        ["view"] = 7,
        ["appModule"] = 8,
        ["ribbon"] = 9,
        ["structure"] = 10,
    };

    private static readonly Dictionary<string, int> UnreadReasonOrder = new(StringComparer.Ordinal)
    {
        ["unreadable-xml"] = 0,
        ["missing-entity-info"] = 1,
        ["read-budget"] = 2,
        ["duplicate-key"] = 3,
        ["missing-instructions"] = 4,
        ["conflicting-instructions"] = 5,
    };

    private static readonly Dictionary<string, int> UncomparedKindOrder = new(StringComparer.Ordinal)
    {
        ["agentComponents"] = 0,
        ["customizationsElement"] = 1,
        ["folder"] = 2,
        ["file"] = 3,
        ["componentFamily"] = 4,
    };

    // The structural blocks in the order CompareStructure adds them (its last blocks), and those whose managed flavour can differ:
    // a table's own settings are one flavour, but an added or removed table's composite digest covers its forms and views.
    private static readonly string[] StructureKinds = ["table", "column", "relationship", "role", "rolePrivilege", "form", "view", "appModule"];
    private static readonly string[] FlavourKinds = ["table", "role", "rolePrivilege", "form", "view", "appModule"];

    /// <summary>`MetaBody` is the meta XML without AppVersion; `SourceDigest` the digest of the app's `.pa.yaml` source, null when the solution holds none it could read.</summary>
    private readonly record struct UnreadId(string Kind, string Reason, string Key, string? Table, string? FormKind, string? Stem);

    private sealed record CanvasParsed(string Name, string? Version, string MetaBody, string? SourceDigest, bool RawFallback);

    private sealed record ColumnItem(string Table, SolutionColumn Column)
    {
        public string Key => $"{Table}.{Column.LogicalName}";
    }

    private sealed record PrivilegeItem(string RoleId, string RoleName, string Name, string Level)
    {
        public string Key => $"{RoleId}/{Name}";
    }

    /// <summary>With <paramref name="redact"/> (M61) an environment variable's default value is reported as added, removed or changed, and URLs in keys, names, details and not-compared lines are replaced.</summary>
    public static DiffResult Compare(Solution old, Solution @new, bool redact = false)
    {
        if (!old.StructureLoaded || !@new.StructureLoaded)
        {
            throw new InvalidOperationException("SolutionDiff.Compare requires both solutions to be loaded with IncludeStructure = true.");
        }

        // Two Both folders are compared in both flavours (the managed one only for the kinds that have one), also when only one holds `_managed` overrides:
        // the other's managed flavour is its unmanaged files.
        (Solution Old, Solution New)? variants = null;
        if (old.Both && @new.Both && (old.ManagedVariant is not null || @new.ManagedVariant is not null) && !OverBudget(old) && !OverBudget(@new))
        {
            var (managedOld, managedNew) = (Flavour(old, true), Flavour(@new, true));
            Families(ref managedOld, ref managedNew);
            variants = (managedOld, managedNew);
        }

        // A Both folder is compared in the flavour of its counterpart: its `_managed` files against a managed solution.
        (old, @new) = (Flavour(old, @new.Managed), Flavour(@new, old.Managed));
        var familyUncompared = Families(ref old, ref @new);

        var changes = new List<Change>();

        changes.AddRange(Fields("solution", "uniqueName", old.UniqueName, @new.UniqueName));
        changes.AddRange(Fields("solution", "version", old.Version, @new.Version));
        if (!old.Both && !@new.Both)
        {
            // A Both folder is either flavour, so it differs from neither.
            changes.AddRange(Fields("solution", "managed", old.Managed ? "managed" : "unmanaged", @new.Managed ? "managed" : "unmanaged"));
        }

        changes.AddRange(Fields("solution", "publisher", Pub(old.Publisher), Pub(@new.Publisher)));

        changes.AddRange(Keyed("rootComponent", old.RootComponents, @new.RootComponents,
            r => r.Type == "29" ? $"29:{Flows.FlowDefinition.WorkflowKey(r.Id, r.SchemaName)}" : $"{r.Type}:{r.SchemaName ?? r.Id}", _ => null, null,
            (a, b) => Differences(("behavior", a.Behavior?.ToString(CultureInfo.InvariantCulture), b.Behavior?.ToString(CultureInfo.InvariantCulture)))));

        changes.AddRange(Keyed("missingDependency", old.MissingDependencies, @new.MissingDependencies,
            d => $"{Node(d.Required)} required by {Node(d.Dependent)}", _ => null, null, (_, _) => null,
            removedDeletes: false)); // a missing dependency going away is an improvement, not a deletion

        changes.AddRange(Keyed("connectionReference", old.ConnectionReferences, @new.ConnectionReferences,
            c => c.LogicalName, _ => null, Risk.ConnectionReference,
            (a, b) => Differences(("connectorId", a.ConnectorId, b.ConnectorId))));

        changes.AddRange(Keyed("environmentVariable", old.EnvironmentVariables, @new.EnvironmentVariables,
            v => v.SchemaName, _ => null, Risk.EnvironmentVariable,
            (a, b) => Join(
                Differences(
                    ("type", a.Type, b.Type),
                    ("required", a.IsRequired.ToString().ToLowerInvariant(), b.IsRequired.ToString().ToLowerInvariant()),
                    ("defaultValue", redact ? null : a.DefaultValue, redact ? null : b.DefaultValue)),
                redact ? Presence("defaultValue", a.DefaultValue, b.DefaultValue) : null,
                // Current values are environment-specific and may be sensitive, so they are never printed.
                Presence("currentValue", a.CurrentValue, b.CurrentValue))));

        // Keep a declaration whose metadata is missing out of the additions/removals on both sides.
        var beforeGaps = ComponentCoverage.Gaps(old).ToList();
        var afterGaps = ComponentCoverage.Gaps(@new).ToList();
        var missingWorkflows = MissingMetadata("workflow");
        var missingApps = MissingMetadata("canvasApp");
        HashSet<string> MissingMetadata(string component) => beforeGaps.Concat(afterGaps)
            .Where(g => g.Component == component && g.Part == "metadata").Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool HasMetadata(Workflow w) => !missingWorkflows.Contains(Flows.FlowDefinition.NormalizeChildId(w.Id));
        static string? Definition(Workflow a, Workflow b)
        {
            if (a is { ClientData: null, Category: null or 5 } && b.ClientData is not null)
            {
                return "definition missing in the old version";
            }

            if (b is { ClientData: null, Category: null or 5 } && a.ClientData is not null)
            {
                return "definition missing in the new version";
            }

            return SameJson(a.ClientData, b.ClientData) ? null : "definition changed";
        }

        changes.AddRange(KeyedWithDigests("workflow", old.Workflows.Where(HasMetadata), @new.Workflows.Where(HasMetadata),
            w => w.Id.Length > 0 ? w.Id : w.Name, w => w.Name, null,
            (a, b) => Join(
                Differences(("name", a.Name, b.Name), ("category", a.Category?.ToString() ?? "(none)", b.Category?.ToString() ?? "(none)"), ("modernFlowType", a.ModernFlowType?.ToString() ?? "(none)", b.ModernFlowType?.ToString() ?? "(none)"), ("state", State(a.StateCode), State(b.StateCode))),
                Definition(a, b)),
            WorkflowDigests,
            (a, b) => a.StateCode != b.StateCode && (a.Category == 5 || b.Category == 5) ? Risk.FlowState : null));

        // Canvas apps have no model field for a name, so the name is read from the meta XML. An edit changes the .msapp and
        // AppVersion but not necessarily anything else in the meta, so AppVersion is reported (as a republish), not ignored.
        // The source is compared only when both versions hold it; one without it is reported as not compared below.
        var (oldCanvas, newCanvas) = (old.CanvasAppTexts.Select(t => CanvasApp(t, old)).ToList(), @new.CanvasAppTexts.Select(t => CanvasApp(t, @new)).ToList());
        changes.AddRange(KeyedWithDigests("canvasApp", oldCanvas.Where(a => !missingApps.Contains(a.Name)), newCanvas.Where(a => !missingApps.Contains(a.Name)),
            a => a.Name, _ => null, null,
            (a, b) => Join(
                a.MetaBody != b.MetaBody || (a.SourceDigest is not null && b.SourceDigest is not null && a.SourceDigest != b.SourceDigest) ? "definition changed" : null,
                SameInstant(a.Version, b.Version) ? null : $"republished (AppVersion {Show(a.Version)}{Arrow}{Show(b.Version)})"),
            CanvasDigests));

        // Instructions can run to 8,000 characters, so a change says so and never shows the text. Work IQ workloads are compared inside the change and carry no risk label (M51 decisions Q5).
        changes.AddRange(Keyed("agent", old.Agents, @new.Agents,
            a => a.SchemaName, _ => null, null,
            (a, b) => Join(a.Instructions == b.Instructions ? null : "instructions changed", Workloads(a, b)),
            (a, b) => a.Instructions == b.Instructions ? null : Risk.AgentInstructions));

        changes.AddRange(Keyed("agentTool", old.Agents.SelectMany(a => a.Tools), @new.Agents.SelectMany(a => a.Tools),
            t => t.SchemaName, _ => null, Risk.AgentTool,
            (a, b) => Differences(("action", a.Action, b.Action), ("mcp", a.Mcp.ToString().ToLowerInvariant(), b.Mcp.ToString().ToLowerInvariant()), ("mode", a.Mode, b.Mode), ("connectionReference", a.ConnectionReference, b.ConnectionReference), ("operationId", a.OperationId, b.OperationId)),
            (a, b) => a.Mode != b.Mode ? Risk.AgentTool : null)); // a mode change can switch the tool to the maker's credentials (PO030)

        var oldStructUnread = old.Unread.Where(u => u.Kind != "agent").ToList();
        var newStructUnread = @new.Unread.Where(u => u.Kind != "agent").ToList();
        CompareStructure(old, @new, oldStructUnread, newStructUnread, changes);
        if (variants is var (vOld, vNew))
        {
            var managed = new List<Change>();
            List<UnreadItem> vOldUnread = [.. vOld.Unread.Where(u => u.Kind != "agent")], vNewUnread = [.. vNew.Unread.Where(u => u.Kind != "agent")];
            CompareStructure(vOld, vNew, vOldUnread, vNewUnread, managed);
            changes = WithManagedVariant(changes, managed);

            // What the managed flavour couldn't read is reported too; MergeUnread drops what both flavours share.
            oldStructUnread.AddRange(vOldUnread);
            newStructUnread.AddRange(vNewUnread);
        }

        // deploy plan skips a zip whose version equals the installed one and matches it by unique name, so the same test decides here (M53).
        if (changes.Count > 0 && string.Equals(old.UniqueName, @new.UniqueName, StringComparison.OrdinalIgnoreCase) && DeployPlan.EqualVersions(old.Version, @new.Version))
        {
            changes = [.. changes.Select(c => c with { Risks = [.. c.Risks, Risk.SameVersion] })];
        }

        var (agentNotes, agentUnread, agentUncompared) = AgentNotCompared(old, @new);
        var (canvasNotes, canvasUncompared) = CanvasSourceNotCompared(oldCanvas, newCanvas, old, @new);
        var structuralUnread = MergeUnread(oldStructUnread, newStructUnread);
        static IEnumerable<UncomparedItem> MissingFiles(List<ComponentGap> gaps) => gaps.Select(g => new UncomparedItem("file", g.Source, 1));
        var structuralUncompared = MergeUncompared([.. old.Uncompared, .. MissingFiles(beforeGaps)], [.. @new.Uncompared, .. MissingFiles(afterGaps)])
            .Concat(familyUncompared).ToList();

        var unread = agentUnread.Concat(structuralUnread)
            .OrderBy(u => UnreadKindOrder.GetValueOrDefault(u.Kind, int.MaxValue))
            .ThenBy(u => u.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => UnreadReasonOrder.GetValueOrDefault(u.Reason, int.MaxValue))
            .ToList();
        var uncompared = agentUncompared.Concat(canvasUncompared).Concat(structuralUncompared)
            .OrderBy(u => UncomparedKindOrder.GetValueOrDefault(u.Kind, int.MaxValue))
            .ThenBy(u => u.Source, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => u.Side, StringComparer.Ordinal)
            .ToList();

        var notCompared = agentNotes
            .Concat(canvasNotes)
            .Concat(structuralUnread.Select(FormatUnreadSentence))
            .Concat(structuralUncompared.Select(FormatUncomparedSentence))
            .ToList();

        if (redact)
        {
            changes = [.. changes.Select(c => c with { Key = Redaction.Text(c.Key), Name = c.Name is null ? null : Redaction.Text(c.Name), Detail = c.Detail is null ? null : Redaction.Text(c.Detail) })];
            unread = [.. unread.Select(u => u with { Key = Redaction.Text(u.Key) })];
            uncompared = [.. uncompared.Select(u => u with { Source = Redaction.Text(u.Source) })];
            notCompared = [.. notCompared.Select(Redaction.Text)];
        }

        return new DiffResult(old, @new, changes)
        {
            NotCompared = notCompared,
            Unread = unread,
            Uncompared = uncompared,
        };
    }

    private static bool OverBudget(Solution s) => s.Unread.Any(u => u.Reason == "read-budget");

    private static Solution Flavour(Solution s, bool managed) =>
        s.ManagedVariant is { } v && managed
            ? s with
            {
                Managed = true,
                Forms = v.Forms,
                Views = v.Views,
                AppModules = v.AppModules,
                SiteMaps = v.SiteMaps,
                Roles = v.Roles,
                Unread = [.. s.Unread.Where(u => u.Kind is not ("form" or "view")), .. v.Unread],
            }
            : s.Both && managed ? s with { Managed = true } : s;

    /// <summary>
    /// The changes plus each change of the managed flavour that the unmanaged one doesn't hold alike, marked `(managed variant)`, placed after the unmanaged change of its key.
    /// The flavour kinds are the last blocks of <paramref name="changes"/>, each in key order, so a stable sort by (block, key) keeps their order.
    /// </summary>
    private static List<Change> WithManagedVariant(List<Change> changes, List<Change> managed)
    {
        static (ChangeKind, string, string, string?, string?, string?) Id(Change c) => (c.Kind, c.Component, c.Key.ToLowerInvariant(), c.Detail, c.BeforeDigest, c.AfterDigest);
        var held = changes.Select(Id).ToHashSet();
        var extra = managed
            .Where(m => FlavourKinds.Contains(m.Component) && !held.Contains(Id(m)))
            .Select(m => m with { Detail = m.Detail is null ? "(managed variant)" : $"{m.Detail} (managed variant)" })
            .ToList();
        if (extra.Count == 0)
        {
            return changes;
        }

        var rank = (Change c) => Array.IndexOf(StructureKinds, c.Component);
        return
        [
            .. changes.Where(c => rank(c) < 0),
            .. changes.Where(c => rank(c) >= 0).Concat(extra).OrderBy(rank).ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>
    /// Empties, on both sides, each component kind that one side's layout does not read, so no item of it is claimed added or removed,
    /// and returns one `componentFamily` entry for the items the other side holds.
    /// </summary>
    private static List<UncomparedEntry> Families(ref Solution old, ref Solution @new)
    {
        var entries = new List<UncomparedEntry>();
        foreach (var family in old.UnreadFamilies.Union(@new.UnreadFamilies, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var (inOld, inNew) = (!old.UnreadFamilies.Contains(family), !@new.UnreadFamilies.Contains(family));
            var count = inOld ? Count(old, family) : inNew ? Count(@new, family) : 0;
            if (count > 0)
            {
                entries.Add(new UncomparedEntry("componentFamily", family, inOld ? "old" : "new", count));
            }

            (old, @new) = (Without(old, family), Without(@new, family));
        }

        return entries;

        static int Count(Solution s, string family) => family switch
        {
            "agent" => s.Agents.Count,
            "appModule" => s.AppModules.Count,
            "role" => s.Roles.Count,
            _ => 0,
        };

        static Solution Without(Solution s, string family) => family switch
        {
            "agent" => s with { Agents = [], Unread = [.. s.Unread.Where(u => u.Kind != "agent")] },
            "appModule" => s with { AppModules = [], Unread = [.. s.Unread.Where(u => u.Kind != "appModule")] },
            "role" => s with { Roles = [], Unread = [.. s.Unread.Where(u => u.Kind is not ("role" or "rolePrivilege"))] },
            _ => s,
        };
    }

    private static void CompareStructure(
        Solution old,
        Solution @new,
        List<UnreadItem> oldUnread,
        List<UnreadItem> newUnread,
        List<Change> changes)
    {
        var budgetExceeded = oldUnread.Any(u => u.Kind == "structure" && u.Reason == "read-budget")
            || newUnread.Any(u => u.Kind == "structure" && u.Reason == "read-budget");

        var oldTablesRaw = budgetExceeded ? [] : RejectDuplicates(old.Tables, "table", t => t.Name, oldUnread);
        var newTablesRaw = budgetExceeded ? [] : RejectDuplicates(@new.Tables, "table", t => t.Name, newUnread);

        var oldRelsRaw = RejectDuplicates(old.Relationships, "relationship", r => r.Name, oldUnread);
        var newRelsRaw = RejectDuplicates(@new.Relationships, "relationship", r => r.Name, newUnread);

        var oldRolesRaw = RejectDuplicates(old.Roles, "role", r => r.Id, oldUnread);
        var newRolesRaw = RejectDuplicates(@new.Roles, "role", r => r.Id, newUnread);

        var oldAppsRaw = RejectDuplicates(old.AppModules, "appModule", a => a.UniqueName, oldUnread);
        var newAppsRaw = RejectDuplicates(@new.AppModules, "appModule", a => a.UniqueName, newUnread);

        var oldFormsRaw = budgetExceeded ? [] : RejectDuplicates(old.Forms, "form", f => f.Id, oldUnread);
        var newFormsRaw = budgetExceeded ? [] : RejectDuplicates(@new.Forms, "form", f => f.Id, newUnread);

        var oldViewsRaw = budgetExceeded ? [] : RejectDuplicates(old.Views, "view", v => v.Id, oldUnread);
        var newViewsRaw = budgetExceeded ? [] : RejectDuplicates(@new.Views, "view", v => v.Id, newUnread);

        // A partial (segmented) table has no settings or columns to compare, but its forms, views and ribbon are compared; a bare shell hides its children.
        var oldPartial = oldTablesRaw.Where(t => t.Partial).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newPartial = newTablesRaw.Where(t => t.Partial).Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var partial = oldPartial.Union(newPartial, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);
        HashSet<string> SuppressedTables() =>
            oldUnread.Where(u => !(u.Reason == "missing-entity-info" && oldPartial.Contains(u.Key)))
                .Concat(newUnread.Where(u => !(u.Reason == "missing-entity-info" && newPartial.Contains(u.Key))))
                .Where(u => u.Kind == "table" && Suppressing(u))
                .Select(u => u.Key)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Counterpart suppression sets for parent tables and roles (first pass, before child duplicate checks).
        var suppressedTables = SuppressedTables();
        var suppressedRoles = SuppressedKeys(oldUnread, newUnread, "role");

        var oldColsRaw = budgetExceeded
            ? []
            : RejectDuplicates(
                oldTablesRaw.Where(t => !suppressedTables.Contains(t.Name) && !partial.Contains(t.Name)).SelectMany(t => t.Columns.Select(c => new ColumnItem(t.Name, c))),
                "column",
                c => c.Key,
                oldUnread);
        var newColsRaw = budgetExceeded
            ? []
            : RejectDuplicates(
                newTablesRaw.Where(t => !suppressedTables.Contains(t.Name) && !partial.Contains(t.Name)).SelectMany(t => t.Columns.Select(c => new ColumnItem(t.Name, c))),
                "column",
                c => c.Key,
                newUnread);

        var oldPrivsRaw = RejectDuplicates(
            oldRolesRaw.Where(r => !suppressedRoles.Contains(r.Id)).SelectMany(r => r.PrivilegeLevels.Select(p => new PrivilegeItem(r.Id, r.Name, p.Name, p.Level))),
            "rolePrivilege",
            p => p.Key,
            oldUnread);
        var newPrivsRaw = RejectDuplicates(
            newRolesRaw.Where(r => !suppressedRoles.Contains(r.Id)).SelectMany(r => r.PrivilegeLevels.Select(p => new PrivilegeItem(r.Id, r.Name, p.Name, p.Level))),
            "rolePrivilege",
            p => p.Key,
            newUnread);

        // Refresh suppression sets after all duplicate checks ran.
        suppressedTables = SuppressedTables();
        suppressedRoles = SuppressedKeys(oldUnread, newUnread, "role");
        var suppressedColumns = SuppressedKeys(oldUnread, newUnread, "column");
        var suppressedForms = SuppressedKeys(oldUnread, newUnread, "form");
        var suppressedViews = SuppressedKeys(oldUnread, newUnread, "view");
        var suppressedRelationships = SuppressedKeys(oldUnread, newUnread, "relationship");
        var suppressedRolePrivs = SuppressedKeys(oldUnread, newUnread, "rolePrivilege");
        var suppressedAppModules = SuppressedKeys(oldUnread, newUnread, "appModule");
        var suppressedRibbons = SuppressedKeys(oldUnread, newUnread, "ribbon");

        var oldTables = oldTablesRaw.Where(t => !suppressedTables.Contains(t.Name)).ToList();
        var newTables = newTablesRaw.Where(t => !suppressedTables.Contains(t.Name)).ToList();
        var oldTableNames = oldTables.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var newTableNames = newTables.Select(t => t.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var bothTableNames = oldTableNames.Intersect(newTableNames, StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!budgetExceeded)
        {
            foreach (var f in oldFormsRaw.Where(f => !oldTableNames.Contains(f.Table) && !suppressedTables.Contains(f.Table)))
            {
                oldUnread.Add(new UnreadItem("form", f.Id, "unreadable-xml"));
            }

            foreach (var f in newFormsRaw.Where(f => !newTableNames.Contains(f.Table) && !suppressedTables.Contains(f.Table)))
            {
                newUnread.Add(new UnreadItem("form", f.Id, "unreadable-xml"));
            }

            foreach (var v in oldViewsRaw.Where(v => !oldTableNames.Contains(v.Table) && !suppressedTables.Contains(v.Table)))
            {
                oldUnread.Add(new UnreadItem("view", v.Id, "unreadable-xml"));
            }

            foreach (var v in newViewsRaw.Where(v => !newTableNames.Contains(v.Table) && !suppressedTables.Contains(v.Table)))
            {
                newUnread.Add(new UnreadItem("view", v.Id, "unreadable-xml"));
            }

            suppressedForms = SuppressedKeys(oldUnread, newUnread, "form");
            suppressedViews = SuppressedKeys(oldUnread, newUnread, "view");
        }

        var oldCols = oldColsRaw.Where(c => !suppressedColumns.Contains(c.Key) && bothTableNames.Contains(c.Table)).ToList();
        var newCols = newColsRaw.Where(c => !suppressedColumns.Contains(c.Key) && bothTableNames.Contains(c.Table)).ToList();

        // An unreadable form or view on one side may be any counterpart in its scope that the side doesn't hold, so those are held back too.
        var (oldFormIds, newFormIds) = (Ids(oldFormsRaw, f => f.Id), Ids(newFormsRaw, f => f.Id));
        var (oldViewIds, newViewIds) = (Ids(oldViewsRaw, v => v.Id), Ids(newViewsRaw, v => v.Id));
        var oldForms = oldFormsRaw.Where(f => !suppressedTables.Contains(f.Table) && !suppressedForms.Contains(f.Id) && !InScope(newUnread, "form", f.Table, f.Kind, f.Stem, f.Id, newFormIds)).ToList();
        var newForms = newFormsRaw.Where(f => !suppressedTables.Contains(f.Table) && !suppressedForms.Contains(f.Id) && !InScope(oldUnread, "form", f.Table, f.Kind, f.Stem, f.Id, oldFormIds)).ToList();

        var oldViews = oldViewsRaw.Where(v => !suppressedTables.Contains(v.Table) && !suppressedViews.Contains(v.Id) && !InScope(newUnread, "view", v.Table, null, v.Stem, v.Id, newViewIds)).ToList();
        var newViews = newViewsRaw.Where(v => !suppressedTables.Contains(v.Table) && !suppressedViews.Contains(v.Id) && !InScope(oldUnread, "view", v.Table, null, v.Stem, v.Id, oldViewIds)).ToList();

        string? EffectiveRibbon(SolutionTable t) => suppressedRibbons.Contains(t.Name) ? null : t.RibbonDigest;

        string TableChangedDigest(SolutionTable t) =>
            CanonicalXml.Sha256($"{t.SettingsDigest}\n{EffectiveRibbon(t) ?? ""}");

        string TableCompositeDigest(SolutionTable t, IReadOnlyList<ColumnItem> sideCols, IReadOnlyList<SolutionForm> sideForms, IReadOnlyList<SolutionView> sideViews)
        {
            var colsText = string.Join("\n", sideCols
                .Where(c => string.Equals(c.Table, t.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
                .Select(c => $"{c.Key}={c.Column.Digest}"));
            var formsText = string.Join("\n", sideForms
                .Where(f => string.Equals(f.Table, t.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.Id, StringComparer.OrdinalIgnoreCase)
                .Select(f => $"{f.Id}={f.Digest}"));
            var viewsText = string.Join("\n", sideViews
                .Where(v => string.Equals(v.Table, t.Name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(v => v.Id, StringComparer.OrdinalIgnoreCase)
                .Select(v => $"{v.Id}={v.Digest}"));
            return CanonicalXml.Sha256($"{t.SettingsDigest}\n{EffectiveRibbon(t) ?? ""}\ncolumns:\n{colsText}\nforms:\n{formsText}\nviews:\n{viewsText}");
        }

        if (!budgetExceeded)
        {
            changes.AddRange(KeyedWithDigests("table", oldTables, newTables,
                t => t.Name, _ => null, null,
                (a, b) => (a.Partial || b.Partial ? EffectiveRibbon(a) == EffectiveRibbon(b) : TableChangedDigest(a) == TableChangedDigest(b)) ? null : "definition changed",
                (a, b) => ("canonical-structured",
                    a is null ? null : b is null ? TableCompositeDigest(a, oldColsRaw, oldForms, oldViews) : TableChangedDigest(a),
                    b is null ? null : a is null ? TableCompositeDigest(b, newColsRaw, newForms, newViews) : TableChangedDigest(b))));

            changes.AddRange(KeyedWithDigests("column", oldCols, newCols,
                c => c.Key, _ => null, null,
                (a, b) => Join(
                    Differences(("type", a.Column.Type, b.Column.Type), ("required", a.Column.RequiredLevel, b.Column.RequiredLevel)),
                    a.Column.SettingsDigest == b.Column.SettingsDigest ? null : "definition changed"),
                (a, b) => ("canonical-structured", a?.Column.Digest, b?.Column.Digest)));
        }

        var oldRels = oldRelsRaw.Where(r => !suppressedRelationships.Contains(r.Name)).ToList();
        var newRels = newRelsRaw.Where(r => !suppressedRelationships.Contains(r.Name)).ToList();
        changes.AddRange(KeyedWithDigests("relationship", oldRels, newRels,
            r => r.Name, _ => null, null,
            (a, b) => Join(
                Differences(("type", a.Type, b.Type), IgnoringCase("referencing", a.Referencing, b.Referencing), IgnoringCase("referenced", a.Referenced, b.Referenced)),
                a.SettingsDigest == b.SettingsDigest ? null : "definition changed"),
            (a, b) => ("canonical-structured", a?.Digest, b?.Digest)));

        var oldRoles = oldRolesRaw.Where(r => !suppressedRoles.Contains(r.Id)).ToList();
        var newRoles = newRolesRaw.Where(r => !suppressedRoles.Contains(r.Id)).ToList();
        var bothRoleIds = oldRoles.Select(r => r.Id).Intersect(newRoles.Select(r => r.Id), StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase);

        static string RoleCompositeDigest(Role r)
        {
            var privsText = string.Join("\n", r.PrivilegeLevels
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Level, StringComparer.Ordinal)
                .Select(p => $"{p.Name}={p.Level}"));
            return CanonicalXml.Sha256($"{r.BodyDigest}\nprivileges:\n{privsText}");
        }

        changes.AddRange(KeyedWithDigests("role", oldRoles, newRoles,
            r => r.Id, r => r.Name, null,
            (a, b) => Join(
                Differences(("name", a.Name, b.Name)),
                a.SettingsDigest == b.SettingsDigest ? null : "definition changed"),
            (a, b) => ("canonical-structured",
                a is null ? null : b is null ? RoleCompositeDigest(a) : a.BodyDigest,
                b is null ? null : a is null ? RoleCompositeDigest(b) : b.BodyDigest)));

        var oldPrivs = oldPrivsRaw.Where(p => !suppressedRolePrivs.Contains(p.Key) && bothRoleIds.Contains(p.RoleId)).ToList();
        var newPrivs = newPrivsRaw.Where(p => !suppressedRolePrivs.Contains(p.Key) && bothRoleIds.Contains(p.RoleId)).ToList();
        changes.AddRange(Keyed("rolePrivilege", oldPrivs, newPrivs,
            p => p.Key, p => p.RoleName, null,
            (a, b) => Differences(("level", a.Level, b.Level)),
            removedDeletes: false));

        if (!budgetExceeded)
        {
            changes.AddRange(KeyedWithDigests("form",
                oldForms.Where(f => bothTableNames.Contains(f.Table)),
                newForms.Where(f => bothTableNames.Contains(f.Table)),
                f => f.Id, f => $"{f.Table} {f.Kind}", null,
                (a, b) => SameForm(a, b, old.Managed, @new.Managed) ? null : "definition changed",
                (a, b) => ("canonical-structured", a?.Digest, b?.Digest)));

            changes.AddRange(KeyedWithDigests("view",
                oldViews.Where(v => bothTableNames.Contains(v.Table)),
                newViews.Where(v => bothTableNames.Contains(v.Table)),
                v => v.Id, v => v.Name, null,
                (a, b) => a.Digest == b.Digest ? null : "definition changed",
                (a, b) => ("canonical-structured", a?.Digest, b?.Digest)));
        }

        var oldApps = oldAppsRaw.Where(a => !suppressedAppModules.Contains(a.UniqueName)).ToList();
        var newApps = newAppsRaw.Where(a => !suppressedAppModules.Contains(a.UniqueName)).ToList();
        changes.AddRange(KeyedWithDigests("appModule", oldApps, newApps,
            a => a.UniqueName, _ => null, null,
            AppModuleDetail,
            (a, b) => ("canonical-structured", a?.Digest, b?.Digest)));
    }

    /// <summary>
    /// Two forms are alike when their digests are; across flavours also when they differ only in `label` descriptions that the managed export leaves empty
    /// (observed in an unmanaged and managed export of one version). A text that changed or a label description added only on the managed side is still a change.
    /// </summary>
    private static bool SameForm(SolutionForm a, SolutionForm b, bool aManaged, bool bManaged)
    {
        if (a.Digest == b.Digest)
        {
            return true;
        }

        if (aManaged == bManaged || a.StructureDigest is null || a.StructureDigest != b.StructureDigest
            || a.LabelDescriptions is not { } x || b.LabelDescriptions is not { } y || x.Count != y.Count)
        {
            return false;
        }

        return x.Zip(y).All(p => p.First == p.Second
            || (bManaged && string.IsNullOrEmpty(p.Second))
            || (aManaged && string.IsNullOrEmpty(p.First)));
    }

    private static string? AppModuleDetail(AppModule a, AppModule b)
    {
        var detail = Join(
            SetDiff("siteMaps", a.SiteMaps, b.SiteMaps),
            SetDiff("pages", a.Pages, b.Pages),
            SetDiff("roles", a.Roles, b.Roles),
            a.SettingsDigest == b.SettingsDigest ? null : "definition changed");
        return detail is null ? null : Truncate(detail, 100);
    }

    private static string? SetDiff(string label, IReadOnlyList<string> oldValues, IReadOnlyList<string> newValues)
    {
        var oldSet = new HashSet<string>(oldValues.Where(v => !string.IsNullOrWhiteSpace(v)), StringComparer.OrdinalIgnoreCase);
        var newSet = new HashSet<string>(newValues.Where(v => !string.IsNullOrWhiteSpace(v)), StringComparer.OrdinalIgnoreCase);
        var added = newSet.Except(oldSet, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(v => $"+{v}");
        var removed = oldSet.Except(newSet, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).Select(v => $"-{v}");
        var parts = added.Concat(removed).ToList();
        return parts.Count == 0 ? null : $"{label}: {string.Join(", ", parts)}";
    }

    private static bool Suppressing(UnreadItem u) => u.Reason is "unreadable-xml" or "missing-entity-info" or "duplicate-key" or "read-budget";

    private static HashSet<string> SuppressedKeys(IEnumerable<UnreadItem> oldUnread, IEnumerable<UnreadItem> newUnread, string kind) =>
        oldUnread.Concat(newUnread)
            .Where(u => u.Kind == kind && Suppressing(u))
            .Select(u => u.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static HashSet<string> Ids<T>(IEnumerable<T> items, Func<T, string> id) => items.Select(id).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True when an unreadable form or view of <paramref name="otherUnread"/> may be this one: same table, same form kind (any, for a view or an inline form with no kind),
    /// and the same file stem when both have one; with no stem to match, any item the other side doesn't hold by id.
    /// </summary>
    private static bool InScope(List<UnreadItem> otherUnread, string kind, string table, string? formKind, string? stem, string id, HashSet<string> otherIds) =>
        otherUnread.Any(u => u.Kind == kind && u.Scope is { } s
            && string.Equals(s.Table, table, StringComparison.OrdinalIgnoreCase)
            && (s.Kind is null || string.Equals(s.Kind, formKind, StringComparison.OrdinalIgnoreCase))
            && (s.FileStem is not null && stem is not null ? string.Equals(s.FileStem, stem, StringComparison.OrdinalIgnoreCase) : !otherIds.Contains(id)));

    private static List<T> RejectDuplicates<T>(IEnumerable<T> items, string kind, Func<T, string> key, List<UnreadItem> unread)
    {
        var clean = new List<T>();
        foreach (var g in items.GroupBy(key, StringComparer.OrdinalIgnoreCase))
        {
            var list = g.ToList();
            if (list.Count > 1)
            {
                unread.Add(new UnreadItem(kind, g.Key, "duplicate-key"));
            }
            else
            {
                clean.Add(list[0]);
            }
        }

        return clean;
    }

    private static (string Mode, string? Before, string? After) WorkflowDigests(Workflow? a, Workflow? b)
    {
        var evalA = a is null ? default : EvaluateWorkflow(a);
        var evalB = b is null ? default : EvaluateWorkflow(b);
        var useRaw = (a is not null && !evalA.Ok) || (b is not null && !evalB.Ok);
        return useRaw
            ? ("raw-text", a is null ? null : evalA.RawDigest, b is null ? null : evalB.RawDigest)
            : ("canonical-structured", a is null ? null : evalA.CanonicalDigest, b is null ? null : evalB.CanonicalDigest);
    }

    private static (bool Ok, string CanonicalDigest, string RawDigest) EvaluateWorkflow(Workflow w)
    {
        var state = State(w.StateCode);
        var modern = w.ModernFlowType?.ToString() ?? "(none)";
        if (w.ClientData is null)
        {
            var d = CanonicalXml.Sha256($"{state}\n{modern}\n");
            return (true, d, d);
        }

        var rawDigest = CanonicalXml.Sha256($"{state}\n{modern}\n{w.ClientData}");
        try
        {
            var (clean, orderedActionMaps) = CleanWorkflowJson(JsonNode.Parse(w.ClientData));
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, CanonicalWriterOptions))
            {
                WriteCanonicalJson(writer, clean, orderedActionMaps);
            }

            var json = System.Text.Encoding.UTF8.GetString(ms.ToArray());
            return (true, CanonicalXml.Sha256($"{state}\n{modern}\n{json}"), rawDigest);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return (false, rawDigest, rawDigest);
        }
    }

    private static void WriteCanonicalJson(Utf8JsonWriter writer, JsonNode? node, HashSet<JsonObject> orderedActionMaps)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject obj:
                writer.WriteStartObject();
                var properties = orderedActionMaps.Contains(obj) ? obj : Flows.Expression.CanonicalProperties(obj);
                foreach (var prop in properties)
                {
                    writer.WritePropertyName(prop.Key);
                    WriteCanonicalJson(writer, prop.Value, orderedActionMaps);
                }

                writer.WriteEndObject();
                break;
            case JsonArray arr:
                writer.WriteStartArray();
                foreach (var item in arr)
                {
                    WriteCanonicalJson(writer, item, orderedActionMaps);
                }

                writer.WriteEndArray();
                break;
            case JsonValue num when num.GetValueKind() == JsonValueKind.Number:
                writer.WriteRawValue(Flows.ExpressionFunctions.CanonicalNumber(num));
                break;
            default:
                node.WriteTo(writer);
                break;
        }
    }

    private static (string Mode, string? Before, string? After) CanvasDigests(CanvasParsed? a, CanvasParsed? b)
    {
        var raw = a?.RawFallback == true || b?.RawFallback == true;
        // A matched pair digests the source only when both hold it, as the comparison does; an added or removed app digests what it holds.
        var withSource = a is null || b is null || (a.SourceDigest is not null && b.SourceDigest is not null);
        string? Digest(CanvasParsed? x) => x is null ? null : CanonicalXml.Sha256(withSource && x.SourceDigest is not null ? $"{x.MetaBody}\n{x.SourceDigest}" : x.MetaBody);
        return (raw ? "raw-text" : "canonical-structured", Digest(a), Digest(b));
    }

    /// <summary>
    /// Name the app and affected side when source is missing or incomplete, including added and removed apps.
    /// </summary>
    private static (List<string> Notes, List<UncomparedEntry> Uncompared) CanvasSourceNotCompared(
        List<CanvasParsed> old, List<CanvasParsed> @new, Solution oldSolution, Solution newSolution)
    {
        var notes = new List<string>();
        var uncompared = new List<UncomparedEntry>();
        var comparer = StringComparer.OrdinalIgnoreCase;
        var before = old.DistinctBy(x => x.Name, comparer).ToDictionary(x => x.Name, comparer);
        var after = @new.DistinctBy(x => x.Name, comparer).ToDictionary(x => x.Name, comparer);
        static HashSet<string> SourceGaps(Solution s) => s.CanvasSourceGaps.Select(g => g.Key).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);

        var oldGaps = SourceGaps(oldSolution);
        var newGaps = SourceGaps(newSolution);
        var oldMissingPackages = oldSolution.CanvasAppsWithoutPackageKeys.ToHashSet(comparer);
        var newMissingPackages = newSolution.CanvasAppsWithoutPackageKeys.ToHashSet(comparer);
        foreach (var name in before.Keys.Union(after.Keys, comparer).Order(comparer))
        {
            var a = before.GetValueOrDefault(name);
            var b = after.GetValueOrDefault(name);
            var oldMissing = oldGaps.Contains(name) || oldMissingPackages.Contains(name);
            var newMissing = newGaps.Contains(name) || newMissingPackages.Contains(name);
            var shown = Truncate(name, 100);
            if (a is null || b is null)
            {
                // An addition or removal still compares the metadata. Only the side with the app can lack its source.
                if (a is null ? newMissing : oldMissing)
                {
                    var side = a is null ? "new" : "old";
                    uncompared.Add(new UncomparedEntry("file", $"CanvasApps/{shown} (source)", side, 1));
                    notes.Add($"canvas app '{shown}' source: the {side} version lacks readable source, so its formulas are not compared");
                }

                continue;
            }

            if (a.SourceDigest is null && b.SourceDigest is null)
            {
                if (oldMissing || newMissing)
                {
                    uncompared.Add(new UncomparedEntry("file", $"CanvasApps/{shown} (source)", oldMissing == newMissing ? "both" : oldMissing ? "old" : "new", 1));
                    var source = oldGaps.Contains(name) || newGaps.Contains(name) ? "complete .pa.yaml" : "readable .msapp";
                    notes.Add($"canvas app '{shown}' source: neither version holds {source} source, so its formulas are not compared");
                }

                continue;
            }

            if (a.SourceDigest is not null && b.SourceDigest is not null)
            {
                continue;
            }

            var (missing, holder) = a.SourceDigest is null ? ("old", "new") : ("new", "old");
            uncompared.Add(new UncomparedEntry("file", $"CanvasApps/{shown} (source)", missing, 1));
            notes.Add($"canvas app '{shown}' source: only the {holder} version holds readable .pa.yaml source, so its formulas are not compared");
        }

        return (notes, uncompared);
    }

    // AppVersion is a timestamp: two spellings of one instant are not a republish.
    private static bool SameInstant(string? a, string? b)
    {
        const DateTimeStyles Styles = DateTimeStyles.RoundtripKind | DateTimeStyles.AssumeUniversal;
        return a == b
            || (DateTimeOffset.TryParse(a, CultureInfo.InvariantCulture, Styles, out var x)
                && DateTimeOffset.TryParse(b, CultureInfo.InvariantCulture, Styles, out var y)
                && x == y);
    }

    private static List<UnreadEntry> MergeUnread(List<UnreadItem> oldItems, List<UnreadItem> newItems)
    {
        // Matched by the whole key and the scope (an unreadable `main-form` stem of two tables is two entries); only the shown key is cut.
        static UnreadId Id(UnreadItem u) =>
            new(u.Kind, u.Reason, u.Key.ToLowerInvariant(), u.Scope?.Table?.ToLowerInvariant(), u.Scope?.Kind?.ToLowerInvariant(), u.Scope?.FileStem?.ToLowerInvariant());

        // A file stem means little without its table, so it is shown with it.
        static string Shown(UnreadItem u) =>
            u.Scope?.Table is { } t && !Guid.TryParse(u.Key, out _) && !u.Key.Equals(t, StringComparison.OrdinalIgnoreCase) && !u.Key.StartsWith(t + "/", StringComparison.OrdinalIgnoreCase)
                ? $"{t}/{u.Key}"
                : u.Key;

        var oldSet = new Dictionary<UnreadId, UnreadItem>();
        oldItems.ForEach(u => oldSet.TryAdd(Id(u), u));
        var newSet = new Dictionary<UnreadId, UnreadItem>();
        newItems.ForEach(u => newSet.TryAdd(Id(u), u));

        var merged = oldSet.Keys.Union(newSet.Keys)
            .Select(k => (Id: k, Full: Shown(oldSet.GetValueOrDefault(k) ?? newSet[k]), Side: oldSet.ContainsKey(k) ? newSet.ContainsKey(k) ? "both" : "old" : "new"))
            .ToList();

        // Components whose shown keys are alike (cut at 100 chars, or equal) get " (2)", " (3)"... in order of their whole key; the reasons of one component share its key.
        var shownKey = new Dictionary<UnreadId, string>();
        foreach (var group in merged.GroupBy(m => (m.Id.Kind, Truncate(m.Full, 100).ToLowerInvariant())))
        {
            var components = group.Select(m => (m.Full, Component: m.Id with { Reason = "" }))
                .DistinctBy(c => c.Component)
                .OrderBy(c => c.Full, StringComparer.Ordinal)
                .ThenBy(c => c.Component.Table, StringComparer.Ordinal)
                .ThenBy(c => c.Component.FormKind, StringComparer.Ordinal)
                .ThenBy(c => c.Component.Stem, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < components.Count; i++)
            {
                var suffix = $" ({i + 1})";
                shownKey[components[i].Component] = i == 0 ? Truncate(components[i].Full, 100) : Truncate(components[i].Full, 100 - suffix.Length) + suffix;
            }
        }

        var result = merged.Select(m => new UnreadEntry(m.Id.Kind, shownKey[m.Id with { Reason = "" }], m.Side, m.Id.Reason));
        return result
            .OrderBy(u => UnreadKindOrder.GetValueOrDefault(u.Kind, int.MaxValue))
            .ThenBy(u => u.Key, StringComparer.OrdinalIgnoreCase)
            .ThenBy(u => UnreadReasonOrder.GetValueOrDefault(u.Reason, int.MaxValue))
            .ToList();
    }

    private static List<UncomparedEntry> MergeUncompared(IReadOnlyList<UncomparedItem> oldItems, IReadOnlyList<UncomparedItem> newItems)
    {
        var oldMap = Sum(oldItems);
        var newMap = Sum(newItems);

        var result = new List<UncomparedEntry>();
        foreach (var k in oldMap.Keys.Union(newMap.Keys))
        {
            var inOld = oldMap.TryGetValue(k, out var a);
            var inNew = newMap.TryGetValue(k, out var b);
            var (side, source, count) = (inOld, inNew) switch
            {
                (true, true) => ("both", a.Source, Math.Max(a.Count, b.Count)),
                (true, false) => ("old", a.Source, a.Count),
                _ => ("new", b.Source, b.Count),
            };
            result.Add(new UncomparedEntry(k.Kind, Truncate(source, 100), side, count) { ContentDiffers = side == "both" && Differs(a.Digests, b.Digests) });
        }

        return result
            .OrderBy(u => UncomparedKindOrder.GetValueOrDefault(u.Kind, int.MaxValue))
            .ThenBy(u => u.Source, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Matched by the whole source; only the shown source is cut.
        static Dictionary<(string Kind, string Key), (string Source, int Count, List<string?> Digests)> Sum(IReadOnlyList<UncomparedItem> items)
        {
            var map = new Dictionary<(string Kind, string Key), (string Source, int Count, List<string?> Digests)>();
            foreach (var item in items)
            {
                var k = (item.Kind, item.Source.ToLowerInvariant());
                map[k] = map.TryGetValue(k, out var prev) ? (prev.Source, prev.Count + item.Count, [.. prev.Digests, item.ContentDigest]) : (item.Source, item.Count, [item.ContentDigest]);
            }

            return map;
        }

        // Content differs only when every part of both sides was digested the same way (the scheme before the `:`) and the combined digests differ.
        static bool Differs(List<string?> a, List<string?> b)
        {
            if (a.Any(d => d is null) || b.Any(d => d is null))
            {
                return false;
            }

            static (string Schemes, string Digest) Combine(List<string?> parts)
            {
                var sorted = parts.Order(StringComparer.Ordinal).ToList();
                return (string.Join("+", sorted.Select(d => d!.Split(':')[0])), CanonicalXml.Sha256(string.Join("\n", sorted)));
            }

            var (x, y) = (Combine(a), Combine(b));
            return x.Schemes == y.Schemes && x.Digest != y.Digest;
        }
    }

    private static string FormatUnreadSentence(UnreadEntry u)
    {
        var version = u.Side == "both" ? "both versions" : $"the {u.Side} version";
        return u.Reason switch
        {
            "missing-entity-info" => $"table '{u.Key}': metadata not read in {version}: missing EntityInfo",
            "read-budget" => "structure: not read: the solution exceeds the read budget",
            "duplicate-key" => $"{u.Kind} '{u.Key}': not read in {version}: duplicate key",
            _ => $"{u.Kind} '{u.Key}': not read in {version}: unreadable XML",
        };
    }

    private static string FormatUncomparedSentence(UncomparedEntry u) => u.Kind switch
    {
        "customizationsElement" => $"{u.Source}: {(u.Count == 1 ? "1 element" : $"{u.Count} elements")} not compared by diff",
        "folder" => $"{u.Source}: {(u.Count == 1 ? "1 file" : $"{u.Count} files")} not compared by diff",
        "componentFamily" => $"{u.Source}: {u.Count} in the {u.Side} version not compared by diff: the other version's layout does not read them",
        _ => $"{u.Source}: 1 file not compared by diff",
    } + (u.Side == "both" && u.ContentDiffers ? " (content differs)" : "");

    /// <summary>"field added", "field removed" or "field changed" for a value that is never printed; null when it is the same.</summary>
    private static string? Presence(string field, string? old, string? @new) =>
        old == @new ? null : old is null ? $"{field} added" : @new is null ? $"{field} removed" : $"{field} changed";

    // One part per Work IQ workload that differs, matched by schema name like every keyed match here; a side that is missing (or that the reader couldn't read) shows as "(none)".
    private static string? Workloads(Agent a, Agent b)
    {
        static Dictionary<string, AgentCapability> Index(Agent x) =>
            x.Capabilities.GroupBy(c => c.SchemaName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        static string Side(AgentCapability? c) => Show(c is null ? null : $"{c.Capability} {c.Access}");

        var (x, y) = (Index(a), Index(b));
        var parts = x.Keys.Union(y.Keys, StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)
            .Select(k => (Name: x.TryGetValue(k, out var before) ? before.SchemaName : y[k].SchemaName, Before: before, After: y.GetValueOrDefault(k)))
            .Where(w => w.Before is null || w.After is null || w.Before.Capability != w.After.Capability || w.Before.Access != w.After.Access)
            .Select(w => $"IQCapability {Truncate(w.Name, 100)}: {Side(w.Before)}{Arrow}{Side(w.After)}");
        return Join([.. parts]);
    }

    // The agents whose instructions or possible tools the reader didn't read, so a change to them can't show above (M50 decisions Q1, Q11).
    // Agents are matched like the `agent` block (ignoring case, the first of a duplicate name); a file in both versions counts once, with the old version's kind.
    private static (List<string> Notes, List<UnreadEntry> Unread, List<UncomparedEntry> Uncompared) AgentNotCompared(Solution old, Solution @new)
    {
        var notes = new List<string>();
        var unread = new List<UnreadEntry>();
        var uncompared = new List<UncomparedEntry>();
        foreach (var name in old.Agents.Concat(@new.Agents).Select(a => a.SchemaName).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var (a, b) = (Find(old, name), Find(@new, name));
            var shown = Truncate(name, 100);
            if (a is not null && b is not null && (a.Instructions is null || b.Instructions is null))
            {
                var side = a.Instructions is null && b.Instructions is null ? "both" : a.Instructions is null ? "old" : "new";
                var which = side == "both" ? "neither version has" : $"the {side} version has no";
                unread.Add(new UnreadEntry("agent", shown, side, "missing-instructions"));
                notes.Add($"agent '{shown}': instructions not compared: {which} instructions PowerOps can read (the text of a single Custom GPT component, or of configuration.json's segments when the agent has no Custom GPT component)");
            }

            if (a is not null && b is not null && (a.InstructionsConflict || b.InstructionsConflict))
            {
                var side = a.InstructionsConflict && b.InstructionsConflict ? "both" : a.InstructionsConflict ? "old" : "new";
                var where = side == "both" ? "both versions" : $"the {side} version";
                unread.Add(new UnreadEntry("agent", shown, side, "conflicting-instructions"));
                notes.Add($"agent '{shown}': configuration.json instructions not compared: in {where} they differ from the Custom GPT component's or can't be read, and only the component's are compared");
            }

            // Topics, child agents and knowledge are not compared either, so a change to them must not read as complete.
            var inOld = a is not null && (a.OtherComponents.Count > 0 || a.UnreadFiles.Count > 0 || a.UncomparedComponents.Count > 0);
            var inNew = b is not null && (b.OtherComponents.Count > 0 || b.UnreadFiles.Count > 0 || b.UncomparedComponents.Count > 0);
            var kinds = new[] { a, b }.OfType<Agent>()
                .SelectMany(x => x.OtherComponents.Concat(x.UncomparedComponents).Select(c => (c.File, Kind: c.Kind is null ? "with no kind" : $"'{Truncate(c.Kind, 100)}'"))
                    .Concat(x.UnreadFiles.Select(f => (File: f, Kind: "'TaskDialog' with keys PowerOps can't map"))))
                .DistinctBy(c => c.File, StringComparer.OrdinalIgnoreCase)
                .GroupBy(c => c.Kind)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => (g.Key, Count: g.Count()))
                .ToList();
            if (kinds.Count > 0)
            {
                var n = kinds.Sum(k => k.Count);
                var side = inOld && inNew ? "both" : inOld ? "old" : "new";
                uncompared.Add(new UncomparedEntry("agentComponents", shown, side, n));
                notes.Add($"agent '{shown}': {n} component{(n == 1 ? "" : "s")} not read as tools, so a change to {(n == 1 ? "it" : "them")} is not compared: {string.Join(", ", kinds.Select(k => $"{k.Count} {k.Key}"))}");
            }
        }

        return (notes, unread, uncompared);

        static Agent? Find(Solution s, string name) => s.Agents.FirstOrDefault(a => string.Equals(a.SchemaName, name, StringComparison.OrdinalIgnoreCase));
    }

    private static string Pub(Publisher p) => $"{p.UniqueName} ({p.Prefix})";

    // A subcomponent carries its parent, so two tables' columns of one name are two keys. For workflows (type 29), explicit Id takes precedence over SchemaName.
    private static string Node(DependencyNode n)
    {
        var name = n.Type == "29" ? Flows.FlowDefinition.WorkflowKey(n.Id, n.SchemaName) : (n.SchemaName ?? n.Id);
        return n.Parent is null ? $"{n.Type}:{name}" : $"{n.Type}:{n.Parent}.{name}";
    }

    private static string State(int? code) => code switch { 1 => "on", 0 => "off", null => "unknown", _ => code.ToString()! };

    private static IEnumerable<Change> Fields(string component, string key, string? old, string? @new) =>
        old == @new ? [] : [new Change(ChangeKind.Changed, component, key, null, Show(old) + Arrow + Show(@new), [])];

    /// <summary>"field: old → new" for each field that differs, joined with "; "; null when none differ.</summary>
    private static string? Differences(params (string Field, string? Old, string? New)[] fields)
    {
        var parts = fields.Where(f => f.Old != f.New).Select(f => $"{f.Field}: {Show(f.Old)}{Arrow}{Show(f.New)}").ToList();
        return parts.Count == 0 ? null : string.Join("; ", parts);
    }

    // Table logical names match without case, as Dataverse matches them.
    private static (string Field, string? Old, string? New) IgnoringCase(string field, string? old, string? @new) =>
        string.Equals(old, @new, StringComparison.OrdinalIgnoreCase) ? (field, null, null) : (field, old, @new);

    private static string Show(string? value) =>
        value is null ? "(none)" : Truncate(value, 100);

    /// <summary>Cuts to <paramref name="max"/> chars plus "…" without splitting a surrogate pair.</summary>
    internal static string Truncate(string value, int max)
    {
        if (value.Length <= max)
        {
            return value;
        }

        return value[..(char.IsHighSurrogate(value[max - 1]) ? max - 1 : max)] + "…";
    }

    private static IEnumerable<Change> Keyed<T>(
        string component,
        IEnumerable<T> before,
        IEnumerable<T> after,
        Func<T, string> key,
        Func<T, string?> name,
        string? addRemoveRisk,
        Func<T, T, string?> compare,
        Func<T, T, string?>? changeRisk = null,
        bool removedDeletes = true) =>
        KeyedWithDigests(component, before, after, key, name, addRemoveRisk, compare, null, changeRisk, removedDeletes);

    private static IEnumerable<Change> KeyedWithDigests<T>(
        string component,
        IEnumerable<T> before,
        IEnumerable<T> after,
        Func<T, string> key,
        Func<T, string?> name,
        string? addRemoveRisk,
        Func<T, T, string?> compare,
        Func<T?, T?, (string Mode, string? Before, string? After)>? digests,
        Func<T, T, string?>? changeRisk = null,
        bool removedDeletes = true)
    {
        // Identity is the key only. Duplicates keep the first (new structural kinds reject duplicates before calling here); keys match case-insensitively.
        var a = before.GroupBy(key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var b = after.GroupBy(key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var addRemove = addRemoveRisk is null ? [] : new[] { addRemoveRisk };

        foreach (var k in a.Keys.Union(b.Keys, StringComparer.OrdinalIgnoreCase).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            var inOld = a.TryGetValue(k, out var x);
            var inNew = b.TryGetValue(k, out var y);
            if (!inNew)
            {
                var d = digests?.Invoke(x, default) ?? ("semantic", null, null);
                yield return new Change(ChangeKind.Removed, component, key(x!), name(x!), null, removedDeletes ? [Risk.RemovedComponent, .. addRemove] : addRemove)
                {
                    Mode = d.Mode,
                    BeforeDigest = d.Before,
                    AfterDigest = d.After,
                };
            }
            else if (!inOld)
            {
                var d = digests?.Invoke(default, y) ?? ("semantic", null, null);
                yield return new Change(ChangeKind.Added, component, key(y!), name(y!), null, addRemove)
                {
                    Mode = d.Mode,
                    BeforeDigest = d.Before,
                    AfterDigest = d.After,
                };
            }
            else if (compare(x!, y!) is { } detail)
            {
                var d = digests?.Invoke(x, y) ?? ("semantic", null, null);
                yield return new Change(ChangeKind.Changed, component, key(y!), name(y!), detail, changeRisk?.Invoke(x!, y!) is { } risk ? [risk] : [])
                {
                    Mode = d.Mode,
                    BeforeDigest = d.Before,
                    AfterDigest = d.After,
                };
            }
        }
    }

    private static string? Join(params string?[] parts) => parts.Where(p => p is not null).ToList() is { Count: > 0 } l ? string.Join("; ", l) : null;

    private static bool SameJson(string? a, string? b)
    {
        if (a == b)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        try
        {
            // Order- and whitespace-insensitive structural equality (preserving int vs float numeric token kind and workflow action-map member order as FlowSimulator does).
            // operationMetadataId is a designer-generated GUID that can change on a re-save without a real edit, so it is dropped first.
            var (leftRoot, leftOrdered) = CleanWorkflowJson(JsonNode.Parse(a));
            var (rightRoot, rightOrdered) = CleanWorkflowJson(JsonNode.Parse(b));
            return JsonNodesEqual(leftRoot, rightRoot, leftOrdered, rightOrdered);
        }
        catch (Exception e) when (e is JsonException or ArgumentException or InvalidOperationException)
        {
            return false; // not JSON (or duplicate keys, or a key with a lone surrogate): the raw text differs
        }
    }

    private static bool JsonNodesEqual(JsonNode? left, JsonNode? right, HashSet<JsonObject> leftOrdered, HashSet<JsonObject> rightOrdered)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return (left, right) switch
        {
            (JsonObject lo, JsonObject ro) => lo.Count == ro.Count
                && (leftOrdered.Contains(lo) ? lo : Flows.Expression.CanonicalProperties(lo))
                    .Zip(rightOrdered.Contains(ro) ? ro : Flows.Expression.CanonicalProperties(ro), (l, r) => string.Equals(l.Key, r.Key, StringComparison.Ordinal) && JsonNodesEqual(l.Value, r.Value, leftOrdered, rightOrdered))
                    .All(eq => eq),
            (JsonArray la, JsonArray ra) => la.Count == ra.Count
                && la.Zip(ra, (l, r) => JsonNodesEqual(l, r, leftOrdered, rightOrdered)).All(eq => eq),
            (JsonValue lv, JsonValue rv) => lv.GetValueKind() == JsonValueKind.Number && rv.GetValueKind() == JsonValueKind.Number
                ? string.Equals(Flows.ExpressionFunctions.CanonicalNumber(lv), Flows.ExpressionFunctions.CanonicalNumber(rv), StringComparison.Ordinal)
                : JsonNode.DeepEquals(lv, rv),
            _ => false,
        };
    }

    // Only properties.definition's triggers and actions are cleaned; the same holders FlowDefinition.WalkActions and FlowSimulator.Blocks walk, to any depth.
    private static (JsonNode? Root, HashSet<JsonObject> OrderedActionMaps) CleanWorkflowJson(JsonNode? root)
    {
        var orderedActionMaps = new HashSet<JsonObject>(ReferenceEqualityComparer.Instance);
        if (root is JsonObject r && r["properties"] is JsonObject p && p["definition"] is JsonObject definition)
        {
            if (definition["triggers"] is JsonObject triggers)
            {
                foreach (var t in triggers.Select(x => x.Value).OfType<JsonObject>().ToList())
                {
                    (t["metadata"] as JsonObject)?.Remove("operationMetadataId");
                }
            }

            StripActions(definition, orderedActionMaps);
        }

        return (root, orderedActionMaps);
    }

    private static void StripActions(JsonNode? holder, HashSet<JsonObject> orderedActionMaps)
    {
        if (holder is not JsonObject h || h["actions"] is not JsonObject actions)
        {
            return;
        }

        // Kahn tie-breaking in FlowSimulator executes ready sibling actions in definition order, so action-map key order is semantically significant.
        orderedActionMaps.Add(actions);
        foreach (var a in actions.Select(x => x.Value).OfType<JsonObject>().ToList())
        {
            (a["metadata"] as JsonObject)?.Remove("operationMetadataId");
            StripActions(a, orderedActionMaps);
            StripActions(a["else"], orderedActionMaps);
            StripActions(a["default"], orderedActionMaps);
            if (a["cases"] is JsonObject cases)
            {
                foreach (var c in cases.Select(x => x.Value).ToList())
                {
                    StripActions(c, orderedActionMaps);
                }
            }
        }
    }

    /// <summary>The app name, the AppVersion timestamp, and the meta XML without it (parsed, so insignificant whitespace does not count).</summary>
    private static CanvasParsed CanvasApp(string text, Solution sol)
    {
        try
        {
            // The loader already refused deep or huge metadata with its path; this check is for a Solution built by hand.
            var root = SolutionParser.ParseXml(text, "Canvas app metadata", new ReadBudget(), ignoreWhitespace: true).Root!;
            var rawName = root.Element("Name")?.Value.Trim() ?? "";
            var name = rawName.Length > 0 ? rawName : "(unnamed)";
            var version = root.Element("AppVersion")?.Value.Trim();
            root.Element("AppVersion")?.Remove();
            // The hex suffix of the package name (`/CanvasApps/x_c7ec5_DocumentUri.msapp`) changes between exports of one app; the package's source is compared by digest.
            if (root.Element("DocumentUri") is { } uri)
            {
                uri.Value = PackageSuffix().Replace(uri.Value.Trim(), "");
            }

            // Where xmlns:xsi is declared differs between a meta file and customizations.xml; the prefixes are regenerated the same way on both sides.
            root.DescendantsAndSelf().Attributes().Where(a => a.IsNamespaceDeclaration).Remove();
            return new CanvasParsed(name, version, root.ToString(SaveOptions.DisableFormatting), sol.CanvasSourceDigests.GetValueOrDefault(name), false);
        }
        catch (XmlException)
        {
            return new CanvasParsed("(unnamed)", null, text, sol.CanvasSourceDigests.GetValueOrDefault("(unnamed)"), true);
        }
    }
}