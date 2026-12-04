using System.IO.Compression;
using System.Text;
using System.Xml.Linq;

namespace PowerOps.Tests.Shared;

public static class SolutionZip
{
    // One stamp for every entry, so the same content always gives the same bytes and SHA-256 (the fixture zips use this date too).
    private static readonly DateTimeOffset Stamp = new(2026, 11, 4, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Zips an unpacked solution folder the way an export looks: Other/Solution.xml and Other/Customizations.xml move to the zip root, every other file keeps its relative path.</summary>
    public static void Create(string unpackedDir, string zipPath)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var file in Directory.EnumerateFiles(unpackedDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(unpackedDir, file).Replace('\\', '/');
            var entry = rel switch
            {
                "Other/Solution.xml" => "solution.xml",
                "Other/Customizations.xml" => "customizations.xml",
                _ => rel,
            };
            var zipEntry = zip.CreateEntry(entry);
            zipEntry.LastWriteTime = Stamp;
            using var target = zipEntry.Open();
            using var source = File.OpenRead(file);
            source.CopyTo(target);
        }
    }

    /// <summary>
    /// Builds an export-shaped solution zip from an unpacked folder: moves entities (with their forms, views, and ribbon),
    /// roles, relationships, app modules, and other root XML metadata inline into <c>customizations.xml</c>.
    /// </summary>
    public static void CreateExport(string unpackedDir, string zipPath, bool? managed = null)
    {
        var files = Directory.EnumerateFiles(unpackedDir, "*", SearchOption.AllDirectories)
            .Select(f => (Full: f, Rel: Path.GetRelativePath(unpackedDir, f).Replace('\\', '/')))
            .OrderBy(x => x.Rel, StringComparer.Ordinal)
            .ToList();

        var manifestPath = files.First(x => x.Rel.Equals("Other/Solution.xml", StringComparison.OrdinalIgnoreCase)).Full;
        var manifestDoc = XDocument.Load(manifestPath);
        if (managed is { } m && manifestDoc.Root?.Element("SolutionManifest") is { } sm)
        {
            var mEl = sm.Element("Managed");
            if (mEl is null)
            {
                sm.Add(new XElement("Managed", m ? "1" : "0"));
            }
            else
            {
                mEl.Value = m ? "1" : "0";
            }
        }

        var custEntry = files.FirstOrDefault(x => x.Rel.Equals("Other/Customizations.xml", StringComparison.OrdinalIgnoreCase));
        var customizations = custEntry.Full is not null ? XDocument.Load(custEntry.Full) : new XDocument(new XElement("ImportExportXml"));
        var root = customizations.Root!;

        XElement EnsureSection(string name)
        {
            var el = root.Element(name);
            if (el is null)
            {
                el = new XElement(name);
                root.Add(el);
            }

            return el;
        }

        var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Other/Solution.xml",
            "Other/Customizations.xml",
            "Other/Relationships.xml",
        };

        var entitiesSection = EnsureSection("Entities");
        foreach (var entityEntry in files.Where(x => x.Rel.StartsWith("Entities/", StringComparison.OrdinalIgnoreCase)
            && x.Rel.EndsWith("/Entity.xml", StringComparison.OrdinalIgnoreCase)))
        {
            moved.Add(entityEntry.Rel);
            var folder = entityEntry.Rel[..entityEntry.Rel.LastIndexOf('/')];
            var entityEl = XDocument.Load(entityEntry.Full).Root!;

            // Inline RibbonDiff.xml
            var ribbonRel = $"{folder}/RibbonDiff.xml";
            var ribbonFile = files.FirstOrDefault(x => x.Rel.Equals(ribbonRel, StringComparison.OrdinalIgnoreCase));
            if (ribbonFile.Full is not null)
            {
                moved.Add(ribbonFile.Rel);
                entityEl.Elements("RibbonDiffXml").Remove();
                entityEl.Add(XDocument.Load(ribbonFile.Full).Root!);
            }

            // Inline FormXml/<kind>/*.xml (unmanaged before _managed)
            var formGroups = files.Where(x => x.Rel.StartsWith($"{folder}/FormXml/", StringComparison.OrdinalIgnoreCase)
                    && x.Rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .GroupBy(x =>
                {
                    var rem = x.Rel[($"{folder}/FormXml/".Length)..];
                    var slash = rem.IndexOf('/');
                    var kind = slash >= 0 ? rem[..slash] : "main";
                    var stem = Path.GetFileNameWithoutExtension(rem);
                    var isManaged = stem.EndsWith("_managed", StringComparison.OrdinalIgnoreCase);
                    var keyStem = isManaged ? stem[..^"_managed".Length] : stem;
                    return (Kind: kind, Key: $"{kind}/{keyStem}", IsManaged: isManaged);
                });
            foreach (var f in formGroups.Select(g => { moved.UnionWith(g.Select(x => x.Rel)); return g.OrderBy(x => x.Rel.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase)).First(); })
                .GroupBy(x => x.Rel.Split('/')[3], StringComparer.OrdinalIgnoreCase))
            {
                var formXmlEl = entityEl.Element("FormXml") ?? new XElement("FormXml");
                if (formXmlEl.Parent is null)
                {
                    entityEl.Add(formXmlEl);
                }

                var formsEl = new XElement("forms", new XAttribute("type", f.Key));
                foreach (var item in f)
                {
                    formsEl.Add(XDocument.Load(item.Full).Root!.Elements("systemform").Select(e => new XElement(e)));
                }

                formXmlEl.Add(formsEl);
            }

            // Inline SavedQueries/*.xml (unmanaged before _managed)
            var viewFiles = files.Where(x => x.Rel.StartsWith($"{folder}/SavedQueries/", StringComparison.OrdinalIgnoreCase)
                    && x.Rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (viewFiles.Count > 0)
            {
                moved.UnionWith(viewFiles.Select(x => x.Rel));
                var deduped = viewFiles.GroupBy(x =>
                {
                    var stem = Path.GetFileNameWithoutExtension(x.Rel);
                    return stem.EndsWith("_managed", StringComparison.OrdinalIgnoreCase) ? stem[..^"_managed".Length] : stem;
                }, StringComparer.OrdinalIgnoreCase).Select(g => g.OrderBy(x => x.Rel.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase)).First());
                var sqXml = entityEl.Element("SavedQueries") ?? new XElement("SavedQueries");
                if (sqXml.Parent is null)
                {
                    entityEl.Add(sqXml);
                }

                var queriesEl = sqXml.Element("savedqueries") ?? new XElement("savedqueries");
                if (queriesEl.Parent is null)
                {
                    sqXml.Add(queriesEl);
                }

                foreach (var item in deduped)
                {
                    queriesEl.Add(XDocument.Load(item.Full).Root!.Elements("savedquery").Select(e => new XElement(e)));
                }
            }

            entitiesSection.Add(entityEl);
        }

        // Inline Roles/*.xml
        var rolesSection = EnsureSection("Roles");
        var seenRoleIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var roleFile in files.Where(x => x.Rel.StartsWith("Roles/", StringComparison.OrdinalIgnoreCase)
            && x.Rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && x.Rel.Count(c => c == '/') == 1))
        {
            moved.Add(roleFile.Rel);
            var roleEl = XDocument.Load(roleFile.Full).Root!;
            var id = ((string?)roleEl.Attribute("id"))?.Trim().Trim('{', '}').ToLowerInvariant() ?? roleFile.Rel;
            if (seenRoleIds.Add(id))
            {
                rolesSection.Add(roleEl);
            }
        }

        // Inline Other/Relationships/*.xml
        var relsSection = EnsureSection("EntityRelationships");
        foreach (var relFile in files.Where(x => x.Rel.StartsWith("Other/Relationships/", StringComparison.OrdinalIgnoreCase)
            && x.Rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            moved.Add(relFile.Rel);
            relsSection.Add(XDocument.Load(relFile.Full).Root!.Elements("EntityRelationship").Select(e => new XElement(e)));
        }

        // Inline AppModules/<n>/AppModule(_managed)?.xml
        var appsSection = EnsureSection("AppModules");
        foreach (var appGroup in files.Where(x => x.Rel.StartsWith("AppModules/", StringComparison.OrdinalIgnoreCase)
                && (x.Rel.EndsWith("/AppModule.xml", StringComparison.OrdinalIgnoreCase) || x.Rel.EndsWith("/AppModule_managed.xml", StringComparison.OrdinalIgnoreCase)))
            .GroupBy(x => x.Rel.Split('/')[1], StringComparer.OrdinalIgnoreCase))
        {
            moved.UnionWith(appGroup.Select(x => x.Rel));
            var picked = appGroup.OrderBy(x => x.Rel.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase)).First();
            appsSection.Add(XDocument.Load(picked.Full).Root!);
        }

        // Move remaining Other/<Name>.xml into customizations.xml root
        foreach (var otherXml in files.Where(x => x.Rel.StartsWith("Other/", StringComparison.OrdinalIgnoreCase)
            && x.Rel.Count(c => c == '/') == 1
            && x.Rel.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
            && !moved.Contains(x.Rel)))
        {
            moved.Add(otherXml.Rel);
            var docRoot = XDocument.Load(otherXml.Full).Root!;
            var section = EnsureSection(docRoot.Name.LocalName);
            section.Add(docRoot.Elements().Select(e => new XElement(e)));
        }

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        WriteXml("solution.xml", manifestDoc);
        WriteXml("customizations.xml", customizations);
        foreach (var f in files.Where(x => !moved.Contains(x.Rel)))
        {
            var zipEntry = zip.CreateEntry(f.Rel);
            zipEntry.LastWriteTime = Stamp;
            using var target = zipEntry.Open();
            using var source = File.OpenRead(f.Full);
            source.CopyTo(target);
        }

        void WriteXml(string entryName, XDocument doc)
        {
            var entry = zip.CreateEntry(entryName);
            entry.LastWriteTime = Stamp;
            using var s = entry.Open();
            doc.Save(s);
        }
    }

    /// <summary>Writes a canvas app package (an `.msapp` is a zip) with exactly these entry names, so a test can use the backslashes `pac` writes.</summary>
    public static void Msapp(string path, params (string Name, string Text)[] entries)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, text) in entries)
        {
            var entry = zip.CreateEntry(name);
            entry.LastWriteTime = Stamp;
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(text);
        }
    }
}