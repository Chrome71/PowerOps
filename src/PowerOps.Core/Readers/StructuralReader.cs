using System.Globalization;
using System.Security.Cryptography;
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

    // The customizations.xml element and the folders `pac solution unpack` splits it into: one component per `.xml` (or YAML) file directly in the folder
    // or per subfolder; another file directly in it (a connector's definition) is an asset of a component. An export holds a connector's assets in `Connector/`.
    private static readonly (string Element, string[] Folders, Func<string, string?> Unit)[] SplitFolders =
    [
        ("Dashboards", ["Dashboards/"], Component),
        ("optionsets", ["OptionSets/"], Component),
        ("Connectors", ["Connectors/", "Connector/"], p => p.StartsWith("Connectors/", StringComparison.OrdinalIgnoreCase) ? Component(p) : null),
        ("CustomControls", ["Controls/"], Component),
    ];

    // The component a file of a split folder belongs to (its stem without `_managed`, or its subfolder); null for an asset file.
    private static string? Component(string path)
    {
        var parts = path.Split('/');
        if (parts.Length > 2)
        {
            return parts[1];
        }

        if (new[] { ".xml", ".yml", ".yaml" }.FirstOrDefault(e => parts[^1].EndsWith(e, StringComparison.OrdinalIgnoreCase)) is not { } ext)
        {
            return null;
        }

        var stem = parts[^1][..^ext.Length];
        return stem.EndsWith("_managed", StringComparison.OrdinalIgnoreCase) ? stem[..^"_managed".Length] : stem;
    }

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

    public static SolutionForm ReadForm(string id, string table, string kind, XElement systemForm, string file)
    {
        var (digest, structure, labels) = CanonicalXml.FormLabelCanonical(systemForm);
        return new SolutionForm(id, table, kind, digest, file) { StructureDigest = structure, LabelDescriptions = labels };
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

    /// <summary>The SHA-256 of a stream's bytes (with CRLF normalized to LF for text streams holding no zero byte), charged to <paramref name="budget"/> without ever marking it exceeded; null past its per-file cap or what it has left.</summary>
    public static string? HashStream(Stream source, ReadBudget budget)
    {
        using var stream = source;
        if (stream.CanSeek)
        {
            var length = stream.Length - stream.Position;
            if (length > budget.MaxFileBytes || length > budget.Remaining)
            {
                return null;
            }
        }

        using var rawHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        using var textHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var chunk = new byte[81920];
        var norm = new byte[chunk.Length + 1];
        long total = 0;
        var hasZero = false;
        var pendingCr = false;

        while (true)
        {
            var allowed = Math.Min(budget.MaxFileBytes - total, budget.Remaining);
            if (allowed <= 0)
            {
                if (stream.CanSeek && stream.Position >= stream.Length)
                {
                    break;
                }

                // Non-seekable streams only reveal EOF with a 1-byte probe without overreading into an oversized payload.
                if (stream.Read(chunk, 0, 1) > 0)
                {
                    return null;
                }

                break;
            }

            var take = (int)Math.Min(chunk.Length, allowed);
            var n = stream.Read(chunk, 0, take);
            if (n == 0)
            {
                break;
            }

            total += n;
            if (!budget.TryConsume(n))
            {
                return null;
            }

            rawHash.AppendData(chunk, 0, n);
            if (!hasZero)
            {
                if (Array.IndexOf(chunk, (byte)0, 0, n) >= 0)
                {
                    hasZero = true;
                }
                else
                {
                    var normLen = NormalizeTextChunk(chunk, n, norm, ref pendingCr);
                    if (normLen > 0)
                    {
                        textHash.AppendData(norm, 0, normLen);
                    }
                }
            }
        }

        if (!hasZero && pendingCr)
        {
            textHash.AppendData([(byte)'\r']);
        }

        return Convert.ToHexStringLower((hasZero ? rawHash : textHash).GetHashAndReset());
    }

    private static int NormalizeTextChunk(byte[] chunk, int n, byte[] norm, ref bool pendingCr)
    {
        var outIdx = 0;
        for (var i = 0; i < n; i++)
        {
            var b = chunk[i];
            if (pendingCr)
            {
                if (b != (byte)'\n')
                {
                    norm[outIdx++] = (byte)'\r';
                }

                pendingCr = false;
            }

            if (b == (byte)'\r')
            {
                pendingCr = true;
            }
            else
            {
                norm[outIdx++] = b;
            }
        }

        return outIdx;
    }

    /// <summary>`files:` and a digest of each file's path and content hash in ordinal path order; null without <paramref name="hashFile"/> or when a file can't be hashed.</summary>
    private static string? FilesDigest(IEnumerable<string> files, Func<string, string?>? hashFile)
    {
        if (hashFile is null)
        {
            return null;
        }

        var lines = new List<string>();
        foreach (var f in files.Order(StringComparer.Ordinal))
        {
            if (hashFile(f) is not { } h)
            {
                return null;
            }

            lines.Add($"{f.ToLowerInvariant()}={h}");
        }

        return "files:" + CanonicalXml.Sha256(string.Join("\n", lines));
    }

    /// <param name="digest">Gives an element's content digest (null when it can't); without it no digest is set.</param>
    public static void AddCustomizationsUncompared(XElement? customizations, List<UncomparedItem> uncompared, Func<XElement, string?>? digest = null)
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
                uncompared.Add(new UncomparedItem("customizationsElement", elem.Name.LocalName, count) { ContentDigest = digest?.Invoke(elem) });
            }
        }
    }

    /// <summary>The tables the manifest declares with behavior 1 (no subcomponents) or 2 (no metadata): segmented on purpose, so their `Entity` lacks EntityInfo by design.</summary>
    public static HashSet<string> SegmentedTables(IEnumerable<RootComponent> roots) =>
        roots.Where(r => r is { Type: "1", SchemaName: not null, Behavior: 1 or 2 }).Select(r => r.SchemaName!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The tables without EntityInfo that are declared segmented or have a ribbon, a form or a view: segmented tables whose children diff still compares, even when they have none.
    /// An undeclared bare shell stays out.
    /// </summary>
    public static IEnumerable<SolutionTable> PartialTables(List<SolutionTable> shells, List<SolutionForm> forms, List<SolutionView> views, HashSet<string> segmented)
    {
        var withChildren = forms.Select(f => f.Table).Concat(views.Select(v => v.Table)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return shells.Where(s => segmented.Contains(s.Name) || s.RibbonDigest is not null || withChildren.Contains(s.Name)).ToList();
    }

    /// <summary>
    /// Folders, then root files, that no reader compared. An unpacked folder's `AppModuleSiteMaps/&lt;name&gt;/` and `WebResources/**.data.xml` (with the content file beside each),
    /// `Dashboards/*.xml`, `OptionSets/*.xml` (or YAML), `Connectors/*.xml` (with their asset files) and `Controls/&lt;name&gt;/` are counted as the `customizationsElement`
    /// an exported zip holds them in, one per component, so a folder and its zip report them alike.
    /// </summary>
    /// <param name="hashFile">Gives a file's content hash (null when over the budget or unreadable), so each item carries a digest of its files; without it none is set.</param>
    public static void AddFolderAndFileUncompared(IEnumerable<string> remainingPaths, List<UncomparedItem> uncompared, Func<string, string?>? hashFile = null)
    {
        var remaining = remainingPaths.ToList();
        var siteMaps = remaining
            .Where(p => p.StartsWith("AppModuleSiteMaps/", StringComparison.OrdinalIgnoreCase) && p.Count(c => c == '/') >= 2)
            .ToList();
        var webResources = remaining
            .Where(p => p.StartsWith("WebResources/", StringComparison.OrdinalIgnoreCase) && p.EndsWith(".data.xml", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var absorbed = new HashSet<string>(siteMaps.Concat(webResources), StringComparer.OrdinalIgnoreCase);
        var contentNames = webResources.Select(p => p[..^".data.xml".Length]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var webContent = remaining.Where(contentNames.Contains).ToList();
        absorbed.UnionWith(webContent);
        if (siteMaps.Count > 0)
        {
            uncompared.Add(new UncomparedItem("customizationsElement", "AppModuleSiteMaps", siteMaps.Select(p => p.Split('/')[1]).Distinct(StringComparer.OrdinalIgnoreCase).Count())
            {
                ContentDigest = FilesDigest(siteMaps, hashFile),
            });
        }

        if (webResources.Count > 0)
        {
            uncompared.Add(new UncomparedItem("customizationsElement", "WebResources", webResources.Count) { ContentDigest = FilesDigest(webResources.Concat(webContent), hashFile) });
        }

        // The other split folders: one component per file (per folder for a control), counted as the element an exported zip holds them in. A zip's own files
        // of an element customizations.xml already counted (a connector's definition in `Connector/`, a control's bundle) belong to that element.
        foreach (var (element, splitInto, unit) in SplitFolders)
        {
            var files = remaining.Where(p => splitInto.Any(f => p.StartsWith(f, StringComparison.OrdinalIgnoreCase))).ToList();
            var units = files.Select(unit).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var counted = uncompared.FindIndex(u => u.Kind == "customizationsElement" && u.Source.Equals(element, StringComparison.OrdinalIgnoreCase));
            if (units > 0 && counted < 0)
            {
                uncompared.Add(new UncomparedItem("customizationsElement", element, units) { ContentDigest = FilesDigest(files, hashFile) });
            }
            else if (counted >= 0 && files.Count > 0)
            {
                // The element's own files of a zip (a connector's definition) are part of its content.
                var e = uncompared[counted];
                uncompared[counted] = e with
                {
                    ContentDigest = e.ContentDigest is { } d && FilesDigest(files, hashFile) is { } f ? d.Split(':')[0] + ":" + CanonicalXml.Sha256($"{d}\n{f}") : null,
                };
            }

            if (units > 0 || counted >= 0)
            {
                absorbed.UnionWith(files);
            }
        }

        var folders = new Dictionary<string, (string Source, List<string> Files)>(StringComparer.OrdinalIgnoreCase);
        var rootFiles = new List<string>();
        foreach (var p in remaining.Where(p => !absorbed.Contains(p)).Order(StringComparer.Ordinal))
        {
            var slash = p.IndexOf('/');
            if (slash < 0)
            {
                rootFiles.Add(p);
                continue;
            }

            var folder = p[..(slash + 1)];
            if (!folders.TryGetValue(folder, out var existing))
            {
                folders[folder] = existing = (folder, []);
            }

            existing.Files.Add(p);
        }

        foreach (var entry in folders.Values.OrderBy(x => x.Source, StringComparer.OrdinalIgnoreCase))
        {
            uncompared.Add(new UncomparedItem("folder", entry.Source, entry.Files.Count) { ContentDigest = FilesDigest(entry.Files, hashFile) });
        }

        foreach (var file in rootFiles.Order(StringComparer.OrdinalIgnoreCase))
        {
            uncompared.Add(new UncomparedItem("file", file, 1) { ContentDigest = FilesDigest([file], hashFile) });
        }
    }
}