using System.Text.Json;

using PowerOps.Core.Model;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Rules;

/// <summary>What PO019 to PO023 share. Only active components count; the reader has already checked the kinds of the keys read here.</summary>
internal static class PowerPages
{
    public const int SiteSetting = 9;
    public const int WebRole = 11;
    public const int TablePermission = 18;

    /// <summary>The Web API settings of one table on one site, by key (`enabled`, `fields`, `usefieldsfromview`, lower case).</summary>
    public sealed record WebApiTable(string Table, IReadOnlyDictionary<string, PowerPageComponent> Settings)
    {
        /// <summary>The keys the rules read (`enabled`, `fields`, `usefieldsfromview`), in ordinal order, that two active settings of this table on this site give different values (trimmed, ignoring case).</summary>
        public IReadOnlyList<string> Conflicts { get; init; } = [];

        /// <summary>True when a conflict leaves PO019 and PO020 unable to tell what the site does: the `enabled` value conflicts, or it is on and another key conflicts.</summary>
        public bool Unsure => Conflicts.Contains("enabled") || (Conflicts.Count > 0 && Enabled is not null);

        /// <summary>The note PO019 and PO020 share for an <see cref="Unsure"/> table, so the two give one line.</summary>
        public string ConflictNote =>
            $"PO019 and PO020 not checked for table '{Table}': two or more active site settings give {string.Join(", ", Conflicts.Select(k => $"'{k}'"))} different values.";

        public PowerPageComponent? Enabled => On(Settings, "enabled");

        public bool UseFieldsFromView => On(Settings, "usefieldsfromview") is not null;

        /// <summary>The `fields` setting when its value is not empty.</summary>
        public PowerPageComponent? Fields => Settings.TryGetValue("fields", out var f) && !string.IsNullOrWhiteSpace(Str(f, "value")) ? f : null;

        private static PowerPageComponent? On(IReadOnlyDictionary<string, PowerPageComponent> settings, string key) =>
            settings.TryGetValue(key, out var s) && string.Equals(Str(s, "value")?.Trim(), "true", StringComparison.OrdinalIgnoreCase) ? s : null;
    }

    public static IEnumerable<WebApiTable> WebApiTables(Solution s) =>
        s.PowerPageComponents
            .Where(c => c is { Type: SiteSetting, Active: true })
            .Select(c => (Component: c, Parts: c.Name.Split('/')))
            .Where(x => x.Parts.Length == 3 && x.Parts[1].Length > 0 && x.Parts[0].Equals("Webapi", StringComparison.OrdinalIgnoreCase))
            .GroupBy(x => (x.Component.SiteId, Table: x.Parts[1].ToLowerInvariant()))
            .Select(g =>
            {
                var byKey = g.GroupBy(x => x.Parts[2].ToLowerInvariant()).ToList();
                return new WebApiTable(g.First().Parts[1], byKey.ToDictionary(k => k.Key, k => k.First().Component))
                {
                    // Identical duplicates collapse into the first; different values can't be told apart offline.
                    Conflicts = [.. byKey.Where(k => k.Key is "enabled" or "fields" or "usefieldsfromview" && k.Select(x => Str(x.Component, "value")?.Trim().ToLowerInvariant()).Distinct().Count() > 1).Select(k => k.Key).Order(StringComparer.Ordinal)],
                };
            });

    public static IEnumerable<PowerPageComponent> Permissions(Solution s) =>
        s.PowerPageComponents.Where(c => c is { Type: TablePermission, Active: true });

    /// <summary>A string key of `Content`, or null when it is absent or JSON null.</summary>
    public static string? Str(PowerPageComponent c, string key) =>
        c.Content.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>A boolean key of `Content`; false when it is absent or JSON null.</summary>
    public static bool Flag(PowerPageComponent c, string key) =>
        c.Content.TryGetProperty(key, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>The permission's own web role ids, normalized.</summary>
    public static IReadOnlyList<string> OwnRoles(PowerPageComponent permission) =>
        permission.Content.TryGetProperty("adx_entitypermission_webrole", out var v) && v.ValueKind == JsonValueKind.Array
            ? [.. v.EnumerateArray().Select(x => SolutionParser.NormalizeId(x.GetString())).OfType<string>()]
            : [];

    /// <summary>XML can't hold U+0000, so no component id is this.</summary>
    private const string NotAnId = "\0";

    /// <summary>The parent permission's id, normalized. A value of another JSON kind gives <see cref="NotAnId"/>, which matches no id: the permission has a parent that is not found.</summary>
    public static string? ParentId(PowerPageComponent permission) =>
        !permission.Content.TryGetProperty("parententitypermission", out var v) || v.ValueKind == JsonValueKind.Null
            ? null
            : v.ValueKind == JsonValueKind.String ? SolutionParser.NormalizeId(v.GetString()) : NotAnId;

    public static string Table(PowerPageComponent permission) => Str(permission, "entitylogicalname") ?? "";

    public static Dictionary<string, PowerPageComponent> ById(Solution s, int type) =>
        s.PowerPageComponents.Where(c => c.Type == type).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First());

    /// <summary>
    /// What a permission's chain of parents gives it. <c>Roles</c>: its own, or, when it has none, its parent's, up the chain. <c>Resolved</c> is false when the chain ends at a parent that is not in the solution,
    /// or loops back on itself (<see cref="Loops"/>), before any role is found. <c>Off</c> is true when some ancestor is inactive.
    /// </summary>
    public sealed record Effect(IReadOnlySet<string> Roles, bool Resolved, bool Off)
    {
        /// <summary>True when the chain reaches a cycle of parents with no role on it before any role is found.</summary>
        public bool Loops { get; init; }

        /// <summary>Why a permission with this effect is not checked, for a note: its chain loops or ends outside the solution.</summary>
        public string Unresolved => Loops ? "its chain of parents loops back on itself with no web role on it" : "its parent, or a permission above it, is not found in the solution";
    }

    /// <summary>The <see cref="Effect"/> of each permission, computed once: an iterative walk up the parents with a memo, so a chain of n permissions costs O(n) in all.</summary>
    public sealed class Chains(IReadOnlyDictionary<string, PowerPageComponent> permissions)
    {
        private static readonly IReadOnlySet<string> None = new HashSet<string>();
        private readonly Dictionary<string, Effect> _memo = [];

        public Effect Of(PowerPageComponent permission)
        {
            var path = new List<PowerPageComponent>();
            var onPath = new HashSet<string>();
            var start = permissions.GetValueOrDefault(permission.Id) ?? permission;
            PowerPageComponent? current = start;
            while (current is not null && !_memo.ContainsKey(current.Id) && onPath.Add(current.Id))
            {
                path.Add(current);
                current = ParentId(current) is { } parentId ? permissions.GetValueOrDefault(parentId) : null;
            }

            var end = path.Count;
            if (current is not null && !_memo.ContainsKey(current.Id))
            {
                // The walk came back to a permission on its path: path[cycleStart..] is a cycle, resolved as a unit so the result doesn't depend on where the walk started.
                var cycleStart = path.FindIndex(p => p.Id == current.Id);
                Cycle(path[cycleStart..]);
                end = cycleStart;
            }

            for (var i = end - 1; i >= 0; i--)
            {
                var node = path[i];
                var own = OwnRoles(node);
                var parent = ParentId(node) is { } id ? permissions.GetValueOrDefault(id) : null;
                var above = parent is null ? null : _memo[parent.Id];
                _memo[node.Id] = new Effect(
                    own.Count > 0 ? new HashSet<string>(own) : above?.Roles ?? None,
                    own.Count > 0 || ParentId(node) is null || (above?.Resolved ?? false),
                    parent is not null && (!parent.Active || above!.Off))
                {
                    Loops = own.Count == 0 && above is { Loops: true },
                };
            }

            return _memo[start.Id];
        }

        /// <summary>
        /// The fixed point of a cycle, where cycle[i]'s parent is cycle[i + 1] and the last one's is cycle[0]. Every member has every member above it, so all are off when one is inactive.
        /// A member with no roles of its own takes those of the next member up that has some: the first backward pass finds them up to the end, the second carries them around the wrap.
        /// With no roles anywhere on the cycle, nothing gives the members roles: they are unresolved and <see cref="Effect.Loops"/>.
        /// </summary>
        private void Cycle(List<PowerPageComponent> cycle)
        {
            var off = cycle.Any(p => !p.Active);
            var roles = new IReadOnlySet<string>?[cycle.Count];
            for (var pass = 0; pass < 2; pass++)
            {
                for (var i = cycle.Count - 1; i >= 0; i--)
                {
                    var own = OwnRoles(cycle[i]);
                    roles[i] = own.Count > 0 ? new HashSet<string>(own) : roles[(i + 1) % cycle.Count];
                }
            }

            for (var i = 0; i < cycle.Count; i++)
            {
                _memo[cycle[i].Id] = new Effect(roles[i] ?? None, roles[i] is not null, off) { Loops = roles[i] is null };
            }
        }
    }

    /// <summary>The name of the role's component, or its id when the solution doesn't hold it.</summary>
    public static string RoleName(string id, IReadOnlyDictionary<string, PowerPageComponent> roles) =>
        roles.TryGetValue(id, out var r) && r.Name.Length > 0 ? r.Name : id;
}