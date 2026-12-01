using System.Globalization;
using System.Xml.Linq;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>Shared extraction and uncompared-grouping helpers for XML and YAML solution readers.</summary>
internal static class StructuralReader
{
    private static readonly HashSet<string> IgnoredCustomizationsElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "Languages",
        "Entities",
        "Roles",
        "AppModules",
        "EntityRelationships",
        "connectionreferences",
        "environmentvariabledefinitions",
        "CanvasApps",
        "Workflows",
    };

    public static SolutionColumn ReadColumn(XElement attribute)
    {
        var logical = SolutionParser.Text(attribute, "LogicalName")
            ?? SolutionParser.Opt((string?)attribute.Attribute("PhysicalName"))
            ?? SolutionParser.Text(attribute, "Name")
            ?? "";
        var (settingsDigest, digest) = CanonicalXml.ColumnDigests(attribute);
        return new SolutionColumn(
            logical,
            SolutionParser.Text(attribute, "Type"),
            SolutionParser.Text(attribute, "RequiredLevel"),
            settingsDigest,
            digest);
    }

    public static SolutionRelationship ReadRelationship(XElement relationship, string file)
    {
        var (settingsDigest, digest) = CanonicalXml.RelationshipDigests(relationship);
        return new SolutionRelationship(
            SolutionParser.Opt((string?)relationship.Attribute("Name")) ?? "",
            SolutionParser.Text(relationship, "EntityRelationshipType"),
            SolutionParser.Text(relationship, "ReferencingEntityName"),
            SolutionParser.Text(relationship, "ReferencedEntityName"),
            settingsDigest,
            digest,
            file);
    }

    public static IReadOnlyList<(string Name, string Level)> ReadRolePrivilegeLevels(XElement role)
    {
        var list = new List<(string Name, string Level)>();
        foreach (var priv in role.Element("RolePrivileges")?.Elements("RolePrivilege") ?? [])
        {
            var name = ((string?)priv.Attribute("name"))?.Trim();
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var level = SolutionParser.Opt(((string?)priv.Attribute("level"))?.Trim()) ?? "(none)";
            list.Add((name, level));
        }

        return list;
    }

    public static string ViewName(XElement savedQuery, string table)
    {
        var candidates = (savedQuery.Element("LocalizedNames")?.Elements("LocalizedName") ?? [])
            .Select(e => (
                LangRaw: SolutionParser.Opt((string?)e.Attribute("languagecode")),
                Desc: ((string?)e.Attribute("description"))?.Trim()))
            .Where(x => !string.IsNullOrEmpty(x.Desc))
            .ToList();

        if (candidates.Count == 0)
        {
            return table;
        }

        var english = candidates.FirstOrDefault(x =>
            int.TryParse(x.LangRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code) && code == 1033);
        if (!string.IsNullOrEmpty(english.Desc))
        {
            return $"{table}: {english.Desc}";
        }

        var numeric = candidates
            .Select((x, idx) => (
                Ok: int.TryParse(x.LangRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code),
                Code: code,
                Idx: idx,
                x.Desc))
            .Where(x => x.Ok)
            .OrderBy(x => x.Code)
            .ThenBy(x => x.Idx)
            .ToList();

        var chosen = numeric.Count > 0 ? numeric[0].Desc! : candidates[0].Desc!;
        return $"{table}: {chosen}";
    }

    public static string IdOrStem(string? rawId, string? fileNameStem)
    {
        if (SolutionParser.NormalizeId(rawId) is { } id)
        {
            return id;
        }

        var stem = fileNameStem ?? "unknown";
        if (stem.EndsWith("_managed", StringComparison.OrdinalIgnoreCase))
        {
            stem = stem[..^"_managed".Length];
        }

        return SolutionParser.NormalizeId(stem) ?? stem;
    }

    public static void AddCustomizationsUncompared(XElement? customizations, List<UncomparedItem> uncompared)
    {
        foreach (var elem in customizations?.Elements() ?? [])
        {
            if (IgnoredCustomizationsElements.Contains(elem.Name.LocalName))
            {
                continue;
            }

            var count = elem.Elements().Count();
            if (count >= 1)
            {
                uncompared.Add(new UncomparedItem("customizationsElement", elem.Name.LocalName, count));
            }
        }
    }

    public static void AddFolderAndFileUncompared(IEnumerable<string> remainingPaths, List<UncomparedItem> uncompared)
    {
        var folders = new Dictionary<string, (string Source, int Count)>(StringComparer.OrdinalIgnoreCase);
        var rootFiles = new List<string>();
        foreach (var p in remainingPaths.Order(StringComparer.Ordinal))
        {
            var slash = p.IndexOf('/');
            if (slash < 0)
            {
                rootFiles.Add(p);
                continue;
            }

            var folder = p[..(slash + 1)];
            folders[folder] = folders.TryGetValue(folder, out var existing)
                ? (existing.Source, existing.Count + 1)
                : (folder, 1);
        }

        foreach (var entry in folders.Values.OrderBy(x => x.Source, StringComparer.OrdinalIgnoreCase))
        {
            uncompared.Add(new UncomparedItem("folder", entry.Source, entry.Count));
        }

        foreach (var file in rootFiles.Order(StringComparer.OrdinalIgnoreCase))
        {
            uncompared.Add(new UncomparedItem("file", file, 1));
        }
    }
}