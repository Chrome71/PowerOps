using System.Text;

using PowerOps.Core.Drift;
using PowerOps.Core.Model;

namespace PowerOps.Core.Deploy;

/// <summary>A type-1 membership and the metadata row joined to its object id. A parent or nonzero behavior is not proof of a full table.</summary>
public sealed record DeployTable(Guid ObjectId, Guid ComponentId, Guid? ParentId, int Behavior, string LogicalName, string SchemaName);

/// <summary>Evidence produced by the target reader for this environment and exact installed snapshot. Never taken from a plan file or a drift component's agent fields.</summary>
public sealed record DeployTableMap(Guid EnvironmentId, string Solution, string SnapshotSha256, IReadOnlyList<DeployTable> Tables);

// Compute the findings and their input together. A missing read cannot turn into a successful empty comparison.
internal sealed record DeployTables(string Coverage, string? Digest, string? Problem, string[] Missing, int Held)
{
    public const string NotRequired = "not-required";
    public const string Complete = "complete";
    public const string Unknown = "unknown";
    private static readonly DeployTables None = new(NotRequired, null, null, [], 0);

    internal static DeployTables Compare(DeployTarget target, Snapshot snap, string snapshotHash, Solution solution, string action)
    {
        if (action != PlanAction.Upgrade || !solution.Managed || snap.Managed != true)
        {
            return None;
        }

        var held = snap.Components.Where(c => c.Type == 1).Select(c => c.Id).ToList();
        var roots = solution.RootComponents.Where(c => c.Type == "1").ToList();
        if (held.Count == 0 && roots.Count == 0)
        {
            return None;
        }

        DeployTables Incomplete(string why) => new(Unknown, null, why, [], held.Count);

        var incoming = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            if (root.Behavior != 0 || !Valid(root.SchemaName) || !incoming.Add(root.SchemaName!))
            {
                return Incomplete("The zip has a segmented, ambiguous or unnamed table root.");
            }
        }

        var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var input = new StringBuilder("powerops deploy tables 1\n")
            .Append($"target {target.Id:D}\nsolution {solution.UniqueName.ToLowerInvariant()}\nsnapshot {snapshotHash}\n");
        if (held.Count > 0)
        {
            var maps = target.TableMaps.Where(m => string.Equals(m.Solution, snap.Solution, StringComparison.OrdinalIgnoreCase)).ToList();
            if (maps.Count != 1 || target.Id == Guid.Empty || maps[0].EnvironmentId != target.Id || maps[0].SnapshotSha256 != snapshotHash)
            {
                return Incomplete("A unique, verified table name map for this target and snapshot is unavailable.");
            }

            var remaining = held.ToHashSet();
            var components = new HashSet<Guid>();
            if (remaining.Count != held.Count || remaining.Contains(Guid.Empty) || maps[0].Tables.Count != held.Count)
            {
                return Incomplete("The table membership is incomplete or ambiguous.");
            }

            // IDs and validated ASCII identifiers have one unambiguous line encoding. The zip hash already binds the incoming roots.
            foreach (var table in maps[0].Tables.OrderBy(t => t.ObjectId))
            {
                if (!remaining.Remove(table.ObjectId) || table.ComponentId == Guid.Empty || !components.Add(table.ComponentId)
                    || table.ParentId is not null || table.Behavior != 0 || !Valid(table.SchemaName)
                    || !Valid(table.LogicalName) || !string.Equals(table.SchemaName, table.LogicalName, StringComparison.OrdinalIgnoreCase)
                    || !installed.Add(table.SchemaName))
                {
                    return Incomplete("A target table has an unresolved, segmented or duplicate identity.");
                }

                input.Append($"root {table.ObjectId:D} {table.ComponentId:D} {table.SchemaName.ToLowerInvariant()}\n");
            }
        }

        var missing = installed.Except(incoming, StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).ToArray();
        return new(Complete, DeployPlan.Sha256Hex(Encoding.UTF8.GetBytes(input.ToString())), null, missing, held.Count);
    }

    private static bool Valid(string? name) => name is { Length: > 0 and <= 255 } && DriftQueries.IsValidName(name);
}