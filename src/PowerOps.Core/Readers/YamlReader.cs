using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>Reads one `solutions/&lt;name&gt;/solution.yml` of a Dataverse Git-integration YAML root.</summary>
public static partial class YamlReader
{
    internal static bool IsSolutionYml(string path) =>
        Path.GetFileName(path).Equals("solution.yml", StringComparison.OrdinalIgnoreCase) && File.Exists(path);

    /// <summary>The folder that holds `solutions/` for a `solutions/&lt;name&gt;/solution.yml` path.</summary>
    internal static string RootFolder(string solutionYml)
    {
        var solutions = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(solutionYml)));
        return solutions is not null && Path.GetFileName(solutions).Equals("solutions", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(solutions) ?? solutions
            : throw new InvalidDataException($"{solutionYml}: not in a solutions/<name> folder.");
    }

    /// <param name="skippedLinks">Receives the links that lie in this solution's own files (its folder or a folder its components cover); the rest of the root is not this solution's.</param>
    internal static Solution Read(
        string solutionYml,
        YamlRoot root,
        ICollection<string>? skippedLinks = null,
        bool includeStructure = false,
        ReadBudget? diffBudget = null)
    {
        var manifestFile = Path.GetRelativePath(root.Folder, Path.GetFullPath(solutionYml)).Replace('\\', '/');
        if (!SolutionYmlPath().IsMatch(manifestFile))
        {
            throw new InvalidDataException($"{solutionYml}: not in a solutions/<name> folder.");
        }

        var dir = manifestFile[..manifestFile.LastIndexOf('/')];
        var manifestDoc = root.LoadYaml(manifestFile);
        if (manifestDoc.Elements("ImportExportXml").Skip(1).Any())
        {
            throw new InvalidDataException($"{manifestFile}: solution has multiple ImportExportXml elements.");
        }

        var exportXml = manifestDoc.Element("ImportExportXml");
        if (exportXml?.Elements("SolutionManifest").Skip(1).Any() == true)
        {
            throw new InvalidDataException($"{manifestFile}: solution has multiple SolutionManifest elements.");
        }

        var manifest = exportXml?.Element("SolutionManifest")
            ?? throw new InvalidDataException($"{manifestFile}: missing SolutionManifest element.");
        foreach (var child in new[] { "RootComponents", "MissingDependencies", "Publisher", "UniqueName", "Version", "Managed" })
        {
            if (manifest.Elements(child).Skip(1).Any())
            {
                throw new InvalidDataException($"{manifestFile}: SolutionManifest has multiple {child} elements.");
            }
        }

        var uniqueName = SolutionParser.ScalarText(manifest, "UniqueName", manifestFile, "SolutionManifest", required: true)!;
        var version = SolutionParser.ScalarText(manifest, "Version", manifestFile, "SolutionManifest") ?? "";
        var managed = SolutionParser.ScalarText(manifest, "Managed", manifestFile, "SolutionManifest");

        var manifestPub = manifest.Element("Publisher");
        var publisherName = manifestPub is null ? "" : SolutionParser.ScalarText(manifestPub, "UniqueName", manifestFile, "Publisher") ?? "";

        var componentsFile = Find(root, dir + "/solutioncomponents.yml")
            ?? throw new InvalidDataException($"{solutionYml}: {dir}/solutioncomponents.yml not found.");
        var entries = ReadEntries(Required(root, componentsFile, "SolutionComponents"), componentsFile);
        var solutionFiles = root.Paths.Values.Where(p => Under(entries, p)).Order(StringComparer.Ordinal).ToList();
        var missingComponentPaths = entries
            .Where(entry => !solutionFiles.Any(p => Under([entry], p)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.Ordinal)
            .ToList();
        var ownFiles = solutionFiles.ToDictionary(p => p, StringComparer.OrdinalIgnoreCase);
        if (skippedLinks is not null)
        {
            root.ReportLinks(link => Under(entries, link) || link.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase), skippedLinks);
        }

        var publisherFile = Find(root, $"publishers/{publisherName}/publisher.yml")
            ?? throw new InvalidDataException($"{solutionYml}: publishers/{publisherName}/publisher.yml not found.");
        var publisher = Required(root, publisherFile, "Publisher");
        var pubUniqueName = SolutionParser.ScalarText(publisher, "UniqueName", publisherFile, "Publisher") ?? "";
        var pubPrefix = SolutionParser.ScalarText(publisher, "CustomizationPrefix", publisherFile, "Publisher") ?? "";

        var comparedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var connectionReferences = new List<ConnectionReference>();
        var seenConnRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Matching(solutionFiles, ConnectionReferencePath()))
        {
            comparedPaths.Add(p);
            var cr = SolutionParser.ReadConnectionReference(Required(root, p, "connectionreference"), p);
            if (!seenConnRefs.Add(cr.LogicalName))
            {
                throw new InvalidDataException($"{p}: duplicate connectionreference '{cr.LogicalName}'.");
            }

            connectionReferences.Add(cr);
        }

        var environmentVariables = new List<EnvironmentVariable>();
        var seenEnvVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Matching(solutionFiles, EnvVarDefinitionPath()))
        {
            comparedPaths.Add(p);
            var env = ReadEnvironmentVariable(root, p);
            if (!seenEnvVars.Add(env.SchemaName))
            {
                throw new InvalidDataException($"{p}: duplicate environmentvariabledefinition '{env.SchemaName}'.");
            }

            if (env.ValuesFile is not null)
            {
                comparedPaths.Add(env.ValuesFile);
            }

            environmentVariables.Add(env);
        }

        var files = new SolutionFiles(root.Paths.Values.ToList(), root.ReadText, manifestFile, "", root.Budget, Flows: root.Flows);
        // The solution's files by folder, built once, for the attribute files of each table and the package of each canvas app (M2).
        var folders = new FolderIndex(solutionFiles);
        var workflows = new List<Workflow>();
        var seenWorkflowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Matching(solutionFiles, WorkflowPath()))
        {
            comparedPaths.Add(p);
            var wf = SolutionParser.ReadWorkflow(files, ownFiles, Required(root, p, "Workflow"), p);
            var wfKey = wf.Id.Length > 0 ? wf.Id : wf.Name;
            if (!seenWorkflowIds.Add(wfKey))
            {
                throw new InvalidDataException($"{p}: duplicate WorkflowId '{wfKey}'.");
            }

            if (ownFiles.TryGetValue(wf.File, out var actualJson))
            {
                comparedPaths.Add(actualJson);
            }

            workflows.Add(wf);
        }

        // Eagerly compute CanvasFormulas, CanvasPackageHosts and CanvasSourceDigests before returning.
        var canvasAppTexts = new List<string>();
        var canvasAppNames = new List<string>();
        var canvasFormulas = new List<CanvasFormula>();
        var canvasPackageHosts = new List<CanvasPackageHost>();
        var canvasSourceDigests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var missingSources = new List<(string? Key, string Name, string? File)>();
        foreach (var canvasApp in Matching(solutionFiles, CanvasAppPath()))
        {
            comparedPaths.Add(canvasApp);
            var app = Required(root, canvasApp, "CanvasApp");
            canvasAppTexts.Add(app.ToString(SaveOptions.DisableFormatting));

            var folder = canvasApp[..canvasApp.LastIndexOf('/')];
            var folderName = folder[(folder.LastIndexOf('/') + 1)..];
            var formulaAppName = SolutionParser.Text(app, "DisplayName") ?? SolutionParser.Text(app, "Name") ?? folderName;
            var digestKey = app.Element("Name")?.Value.Trim() is { Length: > 0 } n ? n : "(unnamed)";

            canvasAppNames.Add(digestKey);
            canvasPackageHosts.AddRange(ReadPackageHosts(root, folders, canvasApp, formulaAppName));

            var src = $"{folder}/{folderName}_DocumentUri/Src";
            var appSources = new List<string>();
            var hasSource = false;
            var initialGaps = missingSources.Count;
            foreach (var file in folders.Below(src).Where(p => p.EndsWith(".pa.yaml", StringComparison.OrdinalIgnoreCase)))
            {
                comparedPaths.Add(file);
                var doc = root.LoadYaml(file);
                var kind = CanvasSource.Classify(file, doc);
                if (kind == CanvasSource.SourceKind.EditorState)
                {
                    continue;
                }

                hasSource = true;
                canvasFormulas.AddRange(CanvasSource.Formulas(doc, formulaAppName, file));
                if (kind == CanvasSource.SourceKind.Unrecognized)
                {
                    missingSources.Add((digestKey, formulaAppName, file));
                }
                else if (includeStructure)
                {
                    appSources.Add(CanonicalXml.CanonicalText(doc));
                }
            }

            if (!hasSource && SolutionParser.Text(app, "DocumentUri") is not null)
            {
                missingSources.Add((digestKey, formulaAppName, src + "/*.pa.yaml"));
            }

            if (includeStructure && appSources.Count > 0 && missingSources.Count == initialGaps)
            {
                canvasSourceDigests.TryAdd(digestKey, CanonicalXml.Sha256(string.Join("\n", appSources)));
            }
        }

        List<TableInfo> tableDetails;
        Func<string, string?> entitySet;
        if (includeStructure)
        {
            // Preserve lazy entity reads so diff-only malformed entity.yml files remain recorded as UnreadItem in ReadStructureAndUncompared.
            tableDetails = [];
            entitySet = SolutionParser.EntitySetOfTable(new(() => SolutionParser.EntitySets(
                Matching(solutionFiles, EntityPath()).Select(p => root.LoadYaml(p).Element("Entity")).OfType<XElement>())));
        }
        else
        {
            // Each table file is parsed once (the root caches it), for the table details and the entity sets of relationship roles; a file without its key is skipped, as an `Entity.xml` without `EntityInfo` is.
            var tableElements = Matching(solutionFiles, EntityPath())
                .Select(p => (Element: root.LoadYaml(p).Element("Entity"), File: p))
                .Where(t => t.Element is not null)
                .ToList();
            tableDetails = tableElements.SelectMany(t => SolutionParser.ReadTables(t.Element!, t.File, ColumnFiles(root, folders, entries, t.File))).ToList();
            entitySet = SolutionParser.EntitySetOfTable(new(() => SolutionParser.EntitySets(tableElements.Select(t => t.Element!))));
        }
        var relationships = new List<SolutionRelationship>();
        var navigationProperties = new List<NavigationProperty>();
        foreach (var p in Matching(solutionFiles, RelationshipPath()))
        {
            comparedPaths.Add(p);
            if (root.LoadYaml(p).Element("EntityRelationship") is { } rel)
            {
                relationships.Add(StructuralReader.ReadRelationship(rel, p));
                navigationProperties.AddRange(SolutionParser.NavigationProperties(rel, entitySet));
            }
        }

        var tables = new List<SolutionTable>();
        var forms = new List<SolutionForm>();
        var views = new List<SolutionView>();
        var unread = new List<UnreadItem>();
        var uncompared = new List<UncomparedItem>();
        var rootComponents = SolutionParser.ReadRootComponents(Optional(root, dir + "/rootcomponents.yml", "RootComponents"));
        if (includeStructure)
        {
            foreach (var missing in missingComponentPaths)
            {
                unread.Add(new UnreadItem("component", missing, "missing-path"));
            }

            ReadStructureAndUncompared(
                root,
                dir,
                StructuralReader.SegmentedTables(rootComponents),
                manifestFile,
                componentsFile,
                publisherFile,
                solutionFiles,
                comparedPaths,
                diffBudget ?? new ReadBudget(),
                tables,
                forms,
                views,
                unread,
                uncompared);
        }
        var (roles, duplicateRoles) = SolutionParser.SelectRoles(includeStructure
            ? []
            : Matching(solutionFiles, RolePath()).Select(p => SolutionParser.ReadRole(Required(root, p, "Role"), p)));
        return new Solution(
            UniqueName: uniqueName,
            Version: version,
            Managed: managed == "1",
            Publisher: new Publisher(
                pubUniqueName,
                pubPrefix),
            RootComponents: rootComponents,
            MissingDependencies: SolutionParser.ReadMissingDependencies(Optional(root, dir + "/missingdependencies.yml", "MissingDependencies")),
            ConnectionReferences: connectionReferences,
            EnvironmentVariables: environmentVariables,
            Workflows: workflows,
            // The CanvasApp element as XML, the same form the XML layout gives (SolutionDiff reads the name and AppVersion from it).
            CanvasAppTexts: canvasAppTexts,
            ManifestFile: manifestFile,
            CanvasFormulas: canvasFormulas,
            // From the matched files, not the entries: a one-segment entry such as `/entities` still yields `entities/<name>`.
            SourceFolders: solutionFiles
                .Select(p => string.Join('/', p.Split('/').Take(2)))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.Ordinal)
                .ToList())
        {
            NavigationProperties = navigationProperties,
            Roles = roles,
            DuplicateRoles = duplicateRoles,
            StructureLoaded = includeStructure,
            Tables = tables,
            Relationships = relationships,
            Forms = forms,
            Views = views,
            CanvasSourceDigests = canvasSourceDigests,
            CanvasSourceGaps = missingSources,
            MissingComponentPaths = missingComponentPaths,
            YamlCanvasAppNames = canvasAppNames,
            Unread = unread,
            Uncompared = uncompared,
            Both = managed == "2",
            UnreadFamilies = UnreadFamilies,
            TableDetails = tableDetails,
            // A file without either key is skipped, as a table file without its key is; a list of profiles under the one key gives each of them.
            FieldSecurityProfiles = includeStructure
                ? []
                : Matching(solutionFiles, FieldSecurityProfilePath())
                    .SelectMany(p => root.LoadYaml(p).Elements()
                        .Where(e => e.Name.LocalName is "FieldSecurityProfile" or "FieldSecurityProfiles")
                        .SelectMany(e => SolutionParser.ProfileElements(e, p))
                        .Select(e => SolutionParser.ReadFieldSecurityProfile(e, p)))
                    .DistinctBy(f => f.Id)
                    .ToList(),
            CanvasPackageHosts = CanvasSource.Sorted(canvasPackageHosts),
        };
    }

    /// <summary>The diffed component kinds this reader does not read, so a diff against another layout claims none of them added or removed.</summary>
    internal static readonly IReadOnlyList<string> UnreadFamilies = ["agent", "appModule", "role"];

    /// <summary>
    /// The `attribute` elements of the `attributes/*.yml` files next to <paramref name="entityFile"/>, in ordinal path order; a file without the key is skipped.
    /// Empty for an `attributes/` folder of the solution with no file in it (a real folder, not a link, with no link below it); null when there is no such folder,
    /// so a table whose export omits its columns keeps them unknown.
    /// </summary>
    private static List<XElement>? ColumnFiles(YamlRoot root, FolderIndex folders, HashSet<string> entries, string entityFile)
    {
        var folder = entityFile[..(entityFile.LastIndexOf('/') + 1)] + "attributes";
        return folders.Exists(folder)
            ? folders.Files(folder)
                .Where(p => p.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                .Select(p => root.LoadYaml(p).Element("attribute"))
                .OfType<XElement>()
                .ToList()
            // M1: the file index holds files only, so an empty folder is looked for on disk.
            : Under(entries, folder) && root.HasFolderNextTo(entityFile, "attributes") ? [] : null;
    }

    /// <summary>One solution's files by folder (ignoring case), so each lookup reads only that folder's files instead of scanning them all.</summary>
    private sealed class FolderIndex
    {
        private readonly Dictionary<string, List<string>> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<string>> _folders = new(StringComparer.OrdinalIgnoreCase);

        /// <param name="sorted">The files in ordinal order, which each folder's list keeps.</param>
        public FolderIndex(IEnumerable<string> sorted)
        {
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in sorted)
            {
                var slash = file.LastIndexOf('/');
                if (slash < 0)
                {
                    continue;
                }

                var folder = file[..slash];
                Add(_files, folder, file);
                // Each folder is linked to its parent once; the walk up stops at the first folder already known.
                while (known.Add(folder) && folder.LastIndexOf('/') is var up and >= 0)
                {
                    Add(_folders, folder[..up], folder);
                    folder = folder[..up];
                }
            }

            static void Add(Dictionary<string, List<string>> index, string key, string value)
            {
                if (!index.TryGetValue(key, out var list))
                {
                    index[key] = list = [];
                }

                list.Add(value);
            }
        }

        /// <summary>True when some file lies below <paramref name="folder"/>, at any depth.</summary>
        public bool Exists(string folder) => _files.ContainsKey(folder) || _folders.ContainsKey(folder);

        /// <summary>The files directly in <paramref name="folder"/>, in ordinal order.</summary>
        public IReadOnlyList<string> Files(string folder) => _files.TryGetValue(folder, out var files) ? files : [];

        /// <summary>The files below <paramref name="folder"/> at any depth, in ordinal order.</summary>
        public List<string> Below(string folder)
        {
            var found = new List<string>();
            var pending = new Stack<string>([folder]);
            while (pending.TryPop(out var next))
            {
                found.AddRange(Files(next));
                foreach (var child in _folders.GetValueOrDefault(next) ?? [])
                {
                    pending.Push(child);
                }
            }

            found.Sort(StringComparer.Ordinal);
            return found;
        }
    }

    /// <summary>
    /// The hosts of the unpacked package `&lt;name&gt;_DocumentUri/` next to <paramref name="canvasApp"/>: its `Properties.json` and `References/DataSources.json` only, each read under the root's budget.
    /// The package is that folder; the entry is the file's path below it, as spelled on disk. The root parses each entry once for all its solutions.
    /// </summary>
    private static IEnumerable<CanvasPackageHost> ReadPackageHosts(YamlRoot root, FolderIndex folders, string canvasApp, string appName)
    {
        var folder = canvasApp[..canvasApp.LastIndexOf('/')];
        var package = $"{folder}/{folder[(folder.LastIndexOf('/') + 1)..]}_DocumentUri";
        var files = CanvasSource.HostEntries
            .SelectMany(entry => folders.Files(entry.Contains('/') ? $"{package}/{entry[..entry.LastIndexOf('/')]}" : package)
                .Where(p => p[(package.Length + 1)..].Equals(entry, StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var host in root.PackageHosts(file, appName, file[..package.Length]))
            {
                yield return host;
            }
        }
    }

    private static string? Find(YamlRoot root, string path) => root.Paths.TryGetValue(path, out var actual) ? actual : null;

    private static IEnumerable<string> Matching(List<string> files, Regex pattern) => files.Where(p => pattern.IsMatch(p));

    private static XElement Required(YamlRoot root, string path, string key)
    {
        var doc = root.LoadYaml(path);
        if (doc.Elements(key).Skip(1).Any())
        {
            throw new InvalidDataException($"{path}: multiple {key} elements.");
        }

        return doc.Element(key) ?? throw new InvalidDataException($"{path}: missing {key} element.");
    }

    private static XElement? Optional(YamlRoot root, string path, string key)
    {
        if (Find(root, path) is not { } actual)
        {
            return null;
        }

        var doc = root.LoadYaml(actual);
        if (doc.Elements(key).Skip(1).Any())
        {
            throw new InvalidDataException($"{actual}: multiple {key} elements.");
        }

        return doc.Element(key);
    }

    /// <summary>The `'@path'` entries, without leading slash; entries that could point outside the root are dropped.</summary>
    private static HashSet<string> ReadEntries(XElement solutionComponents, string file)
    {
        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in solutionComponents.Elements("Component"))
        {
            var rawPath = (string?)c.Attribute("path");
            if (string.IsNullOrWhiteSpace(rawPath) || c.HasElements)
            {
                throw new InvalidDataException($"{file}: SolutionComponents Component is missing required '@path' attribute.");
            }

            var entry = rawPath.Replace('\\', '/').Trim('/');
            if (entry.Length > 0 && !Path.IsPathRooted(entry) && !entry.Split('/').Contains(".."))
            {
                entries.Add(entry);
            }
        }

        return entries;
    }

    /// <summary>True when <paramref name="path"/> or one of its parent folders is a listed entry.</summary>
    private static bool Under(HashSet<string> entries, string path)
    {
        for (var end = path.Length; end > 0; end = path.LastIndexOf('/', end - 1))
        {
            if (entries.Contains(path[..end]))
            {
                return true;
            }
        }

        return false;
    }

    private static EnvironmentVariable ReadEnvironmentVariable(YamlRoot root, string path)
    {
        var valuesPath = Find(root, path[..path.LastIndexOf('/')] + "/environmentvariablevalues/environmentvariablevalue.yml");
        var current = valuesPath is null
            ? null
            : SolutionParser.ScalarText(Required(root, valuesPath, "environmentvariablevalue"), "value", valuesPath, "environmentvariablevalue");
        return SolutionParser.ReadEnvironmentVariable(Required(root, path, "environmentvariabledefinition"), current, path, valuesPath);
    }

    [GeneratedRegex(@"^solutions/[^/]+/solution\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex SolutionYmlPath();

    [GeneratedRegex(@"^modernflows/[^/]+/workflow\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex WorkflowPath();

    [GeneratedRegex(@"^connectionreferences/[^/]+/connectionreference\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex ConnectionReferencePath();

    [GeneratedRegex(@"^environmentvariabledefinitions/[^/]+/environmentvariabledefinition\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex EnvVarDefinitionPath();

    [GeneratedRegex(@"^canvasapps/[^/]+/canvasapp\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex CanvasAppPath();

    [GeneratedRegex(@"^entityrelationships/[^/]+/entityrelationship\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex RelationshipPath();

    [GeneratedRegex(@"^entities/[^/]+/entity\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex EntityPath();

    [GeneratedRegex(@"^entities/([^/]+)/attributes/([^/]+)\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex ColumnYmlPath();

    [GeneratedRegex(@"^entities/([^/]+)/ribbondiffs/ribbondiff\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex RibbonYmlPath();

    [GeneratedRegex(@"^entities/([^/]+)/formxml/([^/]+)/([^/]+)/systemform\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex FormYmlPath();

    [GeneratedRegex(@"^entities/([^/]+)/savedqueries/([^/]+)/savedquery\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex ViewYmlPath();

    [GeneratedRegex(@"^publishers/[^/]+/publisher\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex PublisherYmlPath();

    private static void ReadStructureAndUncompared(
        YamlRoot root,
        string dir,
        HashSet<string> segmented,
        string manifestFile,
        string componentsFile,
        string publisherFile,
        List<string> solutionFiles,
        HashSet<string> comparedPaths,
        ReadBudget diffBudget,
        List<SolutionTable> tables,
        List<SolutionForm> forms,
        List<SolutionView> views,
        List<UnreadItem> unread,
        List<UncomparedItem> uncompared)
    {
        bool DiscardIfBudgetExceeded()
        {
            if (!diffBudget.Exceeded)
            {
                return false;
            }

            tables.Clear();
            forms.Clear();
            views.Clear();
            unread.Clear();
            unread.Add(new UnreadItem("structure", "readBudget", "read-budget"));
            return true;
        }

        // Mark structural YAML paths upfront only for tables whose entity.yml is present;
        // orphaned child files without entity.yml stay out of comparedPaths so uncompared reports them.
        var tableFolders = new SortedSet<string>(
            solutionFiles.Where(p => EntityPath().IsMatch(p)).Select(p => p.Split('/')[1]),
            StringComparer.OrdinalIgnoreCase);
        foreach (var p in solutionFiles)
        {
            if (EntityPath().IsMatch(p)
                || (ColumnYmlPath().Match(p) is { Success: true } cm && tableFolders.Contains(cm.Groups[1].Value))
                || (RibbonYmlPath().Match(p) is { Success: true } rm && tableFolders.Contains(rm.Groups[1].Value))
                || (FormYmlPath().Match(p) is { Success: true } fm && tableFolders.Contains(fm.Groups[1].Value))
                || (ViewYmlPath().Match(p) is { Success: true } vm && tableFolders.Contains(vm.Groups[1].Value)))
            {
                comparedPaths.Add(p);
            }
        }

        var tableNamesByFolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var shells = new List<SolutionTable>();

        // One pass over the files, not one per table.
        var byPath = solutionFiles.ToDictionary(p => p, StringComparer.OrdinalIgnoreCase);
        var columnsByTable = solutionFiles
            .Select(p => (Path: p, Match: ColumnYmlPath().Match(p)))
            .Where(x => x.Match.Success)
            .ToLookup(x => x.Match.Groups[1].Value, StringComparer.OrdinalIgnoreCase);

        foreach (var folderT in tableFolders)
        {
            if (DiscardIfBudgetExceeded())
            {
                break;
            }

            var entityPath = byPath.GetValueOrDefault($"entities/{folderT}/entity.yml");
            XElement? entityEl = null;
            if (entityPath is not null)
            {
                try
                {
                    entityEl = root.LoadDiffYaml(entityPath, diffBudget).Element("Entity");
                    if (entityEl is null)
                    {
                        unread.Add(new UnreadItem("table", folderT, "unreadable-xml"));
                    }
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unread.Add(new UnreadItem("table", folderT, "unreadable-xml"));
                }
            }

            var tableName = entityEl is null
                ? folderT
                : SolutionParser.Opt((string?)entityEl.Element("EntityInfo")?.Element("entity")?.Attribute("Name"))
                    ?? SolutionParser.Opt(entityEl.Element("Name")?.Value)
                    ?? folderT;
            tableNamesByFolder[folderT] = tableName;

            var columns = new List<SolutionColumn>();
            foreach (var (colPath, colMatch) in columnsByTable[folderT].OrderBy(x => x.Path, StringComparer.Ordinal))
            {
                if (DiscardIfBudgetExceeded())
                {
                    break;
                }

                var colStem = colMatch.Groups[2].Value;
                try
                {
                    var attr = root.LoadDiffYaml(colPath, diffBudget).Element("attribute");
                    if (attr is null)
                    {
                        unread.Add(new UnreadItem("column", $"{folderT}.{colStem}", "unreadable-xml"));
                        continue;
                    }

                    columns.Add(StructuralReader.ReadColumn(attr));
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unread.Add(new UnreadItem("column", $"{folderT}.{colStem}", "unreadable-xml"));
                }
            }

            if (DiscardIfBudgetExceeded())
            {
                break;
            }

            string? ribbonDigest = null;
            var ribPath = byPath.GetValueOrDefault($"entities/{folderT}/ribbondiffs/ribbondiff.yml");
            if (ribPath is not null)
            {
                try
                {
                    var ribEl = root.LoadDiffYaml(ribPath, diffBudget).Element("RibbonDiffXml");
                    if (ribEl is null)
                    {
                        unread.Add(new UnreadItem("ribbon", tableName, "unreadable-xml"));
                    }
                    else
                    {
                        ribbonDigest = CanonicalXml.Sha256(CanonicalXml.CanonicalText(ribEl));
                    }
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unread.Add(new UnreadItem("ribbon", tableName, "unreadable-xml"));
                }
            }

            if (entityEl is null)
            {
                continue;
            }

            if (entityEl.Element("EntityInfo")?.Element("entity") is null)
            {
                // A table declared segmented has no metadata by design, so its absence is not a read failure.
                if (!segmented.Contains(tableName))
                {
                    unread.Add(new UnreadItem("table", tableName, "missing-entity-info"));
                }

                shells.Add(new SolutionTable(tableName, entityPath!, CanonicalXml.TableSettingsDigest(entityEl), ribbonDigest, []) { Partial = true });
                continue;
            }

            tables.Add(new SolutionTable(tableName, entityPath!, CanonicalXml.TableSettingsDigest(entityEl), ribbonDigest, columns));
        }

        if (!diffBudget.Exceeded)
        {
            foreach (var formPath in solutionFiles.Where(p => FormYmlPath().Match(p) is { Success: true } fm && tableFolders.Contains(fm.Groups[1].Value)).Order(StringComparer.Ordinal))
            {
                if (DiscardIfBudgetExceeded())
                {
                    break;
                }

                var m = FormYmlPath().Match(formPath);
                var folderT = m.Groups[1].Value;
                var kind = m.Groups[2].Value;
                var stem = StructuralReader.IdOrStem(null, m.Groups[3].Value);
                var tableName = tableNamesByFolder.GetValueOrDefault(folderT, folderT);
                var unreadForm = new UnreadItem("form", stem, "unreadable-xml") { Scope = new(tableName, kind, stem) };
                try
                {
                    var sf = root.LoadDiffYaml(formPath, diffBudget).Element("systemform");
                    if (sf is null)
                    {
                        unread.Add(unreadForm);
                        continue;
                    }

                    var id = StructuralReader.IdOrStem(SolutionParser.Text(sf, "formid"), stem);
                    forms.Add(StructuralReader.ReadForm(id, tableName, kind, sf, formPath) with { Stem = stem });
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unread.Add(unreadForm);
                }
            }
        }

        if (!diffBudget.Exceeded)
        {
            foreach (var viewPath in solutionFiles.Where(p => ViewYmlPath().Match(p) is { Success: true } vm && tableFolders.Contains(vm.Groups[1].Value)).Order(StringComparer.Ordinal))
            {
                if (DiscardIfBudgetExceeded())
                {
                    break;
                }

                var m = ViewYmlPath().Match(viewPath);
                var folderT = m.Groups[1].Value;
                var stem = StructuralReader.IdOrStem(null, m.Groups[2].Value);
                var tableName = tableNamesByFolder.GetValueOrDefault(folderT, folderT);
                var unreadView = new UnreadItem("view", stem, "unreadable-xml") { Scope = new(tableName, null, stem) };
                try
                {
                    var sq = root.LoadDiffYaml(viewPath, diffBudget).Element("savedquery");
                    if (sq is null)
                    {
                        unread.Add(unreadView);
                        continue;
                    }

                    var id = StructuralReader.IdOrStem(SolutionParser.Text(sq, "savedqueryid"), stem);
                    views.Add(new SolutionView(id, tableName, StructuralReader.ViewName(sq, tableName), CanonicalXml.Sha256(CanonicalXml.CanonicalText(sq)), viewPath) { Stem = stem });
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unread.Add(unreadView);
                }
            }
        }

        if (!diffBudget.Exceeded)
        {
            tables.AddRange(StructuralReader.PartialTables(shells, forms, views, segmented));
        }

        // Uncompared files strictly within solutionFiles (excluding ignored container and editor-state files).
        var handled = new HashSet<string>(comparedPaths, StringComparer.OrdinalIgnoreCase)
        {
            manifestFile,
            componentsFile,
            publisherFile,
        };
        if (Find(root, dir + "/rootcomponents.yml") is { } rcFile)
        {
            handled.Add(rcFile);
        }

        if (Find(root, dir + "/missingdependencies.yml") is { } mdFile)
        {
            handled.Add(mdFile);
        }

        foreach (var p in solutionFiles.Where(p => PublisherYmlPath().IsMatch(p)))
        {
            handled.Add(p);
        }

        // Content digests are charged to what the diff budget has left without marking it exceeded.
        string? HashFile(string p)
        {
            if (diffBudget.Exceeded || diffBudget.Remaining <= 0)
            {
                return null;
            }

            try
            {
                return StructuralReader.HashStream(File.OpenRead(Path.Combine(root.Folder, p)), diffBudget);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        StructuralReader.AddFolderAndFileUncompared(solutionFiles.Where(p => !handled.Contains(p)), uncompared, HashFile);
    }

    [GeneratedRegex(@"^roles/[^/]+/role\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex RolePath();

    // `fieldsecurityprofiles/<name>.yml` or `fieldsecurityprofiles/<name>/<file>.yml`.
    [GeneratedRegex(@"^fieldsecurityprofiles/(?:[^/]+/)?[^/]+\.yml$", RegexOptions.IgnoreCase)]
    private static partial Regex FieldSecurityProfilePath();
}