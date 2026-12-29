using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>
/// The file-access seam: relative forward-slash paths plus a way to read one as text, and, for the layouts that hold `.msapp` files, a way to open one as raw bytes.
/// <paramref name="Flows"/> holds the facts read from each cloud flow definition, by path, so workflows naming one file share one parse (a YAML root shares it between its solutions).
/// </summary>
internal sealed record SolutionFiles(
    IReadOnlyCollection<string> Paths,
    Func<string, string> ReadText,
    string ManifestFile,
    string CustomizationsFile,
    ReadBudget Budget,
    Func<string, Stream>? OpenRead = null,
    bool IncludeStructure = false,
    ReadBudget? DiffBudget = null,
    Func<string, string>? ReadDiffText = null,
    Dictionary<string, FlowFacts>? Flows = null);

/// <summary>The triggers and connection bindings of one cloud flow definition, read once and shared by every workflow that names the file; neither list can be changed.</summary>
internal sealed record FlowFacts(IReadOnlyList<FlowTriggerInfo> Triggers, IReadOnlyList<FlowConnectionBinding> ConnectionBindings)
{
    public static readonly FlowFacts None = new(Array.AsReadOnly(Array.Empty<FlowTriggerInfo>()), Array.AsReadOnly(Array.Empty<FlowConnectionBinding>()));
}

/// <summary>Parses the files of an unpacked or exported solution; folder and zip differ only in <see cref="SolutionFiles"/>.</summary>
internal static partial class SolutionParser
{
    /// <summary>Reads a stream as text, enforcing the per-file cap on the bytes actually read (declared sizes can lie) and the per-solution budget.</summary>
    public static string ReadCapped(Stream source, string name, ReadBudget budget)
    {
        using var reader = new StreamReader(new MemoryStream(ReadCappedBytes(source, name, budget)), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return reader.ReadToEnd();
    }

    /// <summary>The bytes of a stream under the same caps as <see cref="ReadCapped"/>; <paramref name="cap"/> replaces the per-file cap (an <c>.msapp</c> is a zip, so it gets the zip cap).</summary>
    public static byte[] ReadCappedBytes(Stream source, string name, ReadBudget budget, long? cap = null)
    {
        var limit = cap ?? budget.MaxFileBytes;
        using var stream = source;
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int n;
        while ((n = stream.Read(chunk, 0, chunk.Length)) > 0)
        {
            if (buffer.Length + n > limit)
            {
                budget.MarkExceeded();
                throw new InvalidDataException($"{name}: larger than {limit / (1024 * 1024)} MB.");
            }

            budget.Consume(n, name);
            buffer.Write(chunk, 0, n);
        }

        return buffer.ToArray();
    }

    public static Solution Parse(SolutionFiles files)
    {
        // Many references can point at one entry (zip-bomb amplification), so each file is read once.
        var cache = new Dictionary<string, string>(StringComparer.Ordinal);
        var read = files.ReadText;
        files = files with { ReadText = p => cache.TryGetValue(p, out var text) ? text : cache[p] = read(p), Flows = files.Flows ?? new(StringComparer.Ordinal) };

        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in files.Paths.OrderBy(p => p, StringComparer.Ordinal))
        {
            if (!paths.TryAdd(p, p))
            {
                // The file system may keep both names (Linux), but the import treats them as one.
                throw new InvalidDataException($"{paths[p]}: {p} is listed more than once (names are compared without case).");
            }
        }

        if (!paths.TryGetValue(files.ManifestFile, out var manifestPath))
        {
            throw new InvalidDataException($"{files.ManifestFile} not found.");
        }

        var comparedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var manifestDoc = LoadXml(files, manifestPath);
        if (manifestDoc.Elements("SolutionManifest").Skip(1).Any())
        {
            throw new InvalidDataException($"{manifestPath}: solution has multiple SolutionManifest elements.");
        }

        var manifest = manifestDoc.Element("SolutionManifest")
            ?? throw new InvalidDataException($"{manifestPath}: missing SolutionManifest element.");
        foreach (var child in new[] { "RootComponents", "MissingDependencies", "Publisher", "UniqueName", "Version", "Managed" })
        {
            if (manifest.Elements(child).Skip(1).Any())
            {
                throw new InvalidDataException($"{manifestPath}: SolutionManifest has multiple {child} elements.");
            }
        }

        var publisher = manifest.Element("Publisher");

        var customizations = paths.TryGetValue(files.CustomizationsFile, out var customizationsPath)
            ? LoadXml(files, customizationsPath)
            : null;
        if (customizations is not null)
        {
            foreach (var container in new[] { "Workflows", "CanvasApps", "AppModules", "AppModuleSiteMaps", "Roles", "EntityRelationships", "connectionreferences", "Entities", "WebResources" })
            {
                if (customizations.Elements(container).Skip(1).Any())
                {
                    throw new InvalidDataException($"{customizationsPath}: solution has multiple {container} elements.");
                }
            }
        }

        var workflows = new List<Workflow>();
        var seenWorkflowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths.Values.Where(p => p.StartsWith("Workflows/", StringComparison.OrdinalIgnoreCase)
            && p.EndsWith(".data.xml", StringComparison.OrdinalIgnoreCase)))
        {
            comparedPaths.Add(p);
            var wf = ReadWorkflow(files, paths, LoadXml(files, p), p);
            var wfKey = wf.Id.Length > 0 ? wf.Id : wf.Name;
            if (!seenWorkflowIds.Add(wfKey))
            {
                throw new InvalidDataException($"{p}: duplicate WorkflowId '{wfKey}'.");
            }

            if (paths.TryGetValue(wf.File, out var actualJson))
            {
                comparedPaths.Add(actualJson);
            }

            workflows.Add(wf);
        }

        foreach (var w in customizations?.Element("Workflows")?.Elements("Workflow") ?? [])
        {
            var wf = ReadWorkflow(files, paths, w, customizationsPath!);
            var wfKey = wf.Id.Length > 0 ? wf.Id : wf.Name;
            if (!seenWorkflowIds.Add(wfKey))
            {
                throw new InvalidDataException($"{customizationsPath}: duplicate WorkflowId '{wfKey}'.");
            }

            if (paths.TryGetValue(wf.File, out var actualJson))
            {
                comparedPaths.Add(actualJson);
            }

            workflows.Add(wf);
        }

        var canvasMeta = paths.Values
            .Where(p => CanvasMetaPath().IsMatch(p))
            .Select(p => { comparedPaths.Add(p); return CheckedMeta(files, p); })
            .Concat((customizations?.Element("CanvasApps")?.Elements("CanvasApp") ?? []).Select(e => (Text: e.ToString(SaveOptions.DisableFormatting), Element: (XElement?)e, File: customizationsPath!)))
            .ToList();
        var canvasSourceDigests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var (canvasFormulas, canvasWithoutSource, canvasWithoutPackage, canvasSourceGaps, canvasHosts) = ReadMsapps(
            files, paths, canvasMeta.Select(m => m.Element), files.IncludeStructure ? canvasSourceDigests : null);

        var agentConnectionReferences = paths.TryGetValue("Assets/botcomponent_connectionreferenceset.xml", out var agentPath)
            ? LoadXml(files, agentPath).Elements("botcomponent_connectionreference")
                .Select(e => Opt((string?)e.Attribute("connectionreferenceid.connectionreferencelogicalname")))
                .OfType<string>()
                .ToList()
            : [];
        if (agentPath is not null)
        {
            comparedPaths.Add(agentPath);
        }

        var canvasApps = canvasMeta
            .Where(m => m.Element is { Name.LocalName: "CanvasApp" })
            .Select(m => ReadCanvasApp(m.Element!, m.File))
            .OfType<CanvasAppMeta>()
            .ToList();

        foreach (var p in paths.Values.Where(p => AppModulePath().IsMatch(p)))
        {
            comparedPaths.Add(p);
        }

        List<AppModule> AppModules(bool preferManaged) => FolderFiles(paths.Values, AppModulePath(), preferManaged)
            .Select(p => ReadAppModule(LoadRoot(files, p, "AppModule"), p))
            .Concat((customizations?.Element("AppModules")?.Elements("AppModule") ?? []).Select(e => ReadAppModule(e, customizationsPath!)))
            .ToList();
        List<SiteMap> SiteMaps(bool preferManaged) => FolderFiles(paths.Values, SiteMapPath(), preferManaged)
            .Select(p => ReadSiteMap(LoadRoot(files, p, "AppModuleSiteMap"), p))
            .Concat((customizations?.Element("AppModuleSiteMaps")?.Elements("AppModuleSiteMap") ?? []).Select(e => ReadSiteMap(e, customizationsPath!)))
            .ToList();

        var appModules = AppModules(false);
        var allRoles = paths.Values
            .Where(p => RolePath().IsMatch(p))
            .Order(StringComparer.Ordinal)
            .Select(p => { comparedPaths.Add(p); return ReadRole(LoadRoot(files, p, "Role"), p); })
            .Concat((customizations?.Element("Roles")?.Elements("Role") ?? []).Select(e => ReadRole(e, customizationsPath!)))
            .ToList();
        var (roles, duplicateRoles) = SelectRoles(allRoles);
        var siteMaps = SiteMaps(false);

        var powerPageComponents = paths.Values
            .Where(p => PowerPageComponentPath().IsMatch(p))
            .Select(p => ReadPowerPageComponent(LoadXml(files, p), p))
            .Concat(PowerPagesReader.ReadSiteFolder(files, paths.Values))
            .ToList();

        var entityXmlCache = new Dictionary<string, XElement>(StringComparer.OrdinalIgnoreCase);
        List<TableInfo> tableDetails;
        List<FieldSecurityProfile> fieldSecurityProfiles;
        Lazy<Dictionary<string, string>> entitySets;
        if (files.IncludeStructure)
        {
            // Preserve lazy entity reads so diff-budget isolation tests keep charging diff-only Entity.xml reads to DiffBudget.
            tableDetails = [];
            fieldSecurityProfiles = [];
            entitySets = new Lazy<Dictionary<string, string>>(() => ReadEntitySets(files, paths, customizations, entityXmlCache));
        }
        else
        {
            // Each table file is parsed once, here (C1): the table details, the entity sets of agent tools (M74) and of relationship roles (M79) all come from that one parse.
            var tableElements = paths.Values.Where(p => EntityPath().IsMatch(p)).Order(StringComparer.Ordinal).Select(p => (Element: LoadXml(files, p), File: p))
                .Concat((customizations?.Element("Entities")?.Elements("Entity") ?? []).Select(e => (Element: e, File: customizationsPath!)))
                .ToList();
            tableDetails = tableElements.SelectMany(t => ReadTables(t.Element, t.File)).ToList();
            fieldSecurityProfiles = paths.Values
                .Where(p => FieldSecurityProfilePath().IsMatch(p))
                .Order(StringComparer.Ordinal)
                .SelectMany(p => ProfileElements(LoadXml(files, p), p).Select(e => (Element: e, File: p)))
                .Concat((customizations?.Element("FieldSecurityProfiles")?.Elements("FieldSecurityProfile") ?? []).Select(e => (Element: e, File: customizationsPath!)))
                .Select(x => ReadFieldSecurityProfile(x.Element, x.File))
                .DistinctBy(f => f.Id) // a profile once, from the first file that holds it, as for roles
                .ToList();
            entitySets = new Lazy<Dictionary<string, string>>(() => EntitySets(tableElements.Select(t => t.Element)));
        }
        var entitySet = EntitySetOfTable(entitySets);
        var relationships = new List<SolutionRelationship>();
        var navigationProperties = new List<NavigationProperty>();
        foreach (var p in paths.Values.Where(p => RelationshipPath().IsMatch(p)).Order(StringComparer.Ordinal))
        {
            comparedPaths.Add(p);
            foreach (var r in LoadXml(files, p).Elements("EntityRelationship"))
            {
                relationships.Add(StructuralReader.ReadRelationship(r, p));
                navigationProperties.AddRange(NavigationProperties(r, entitySet));
            }
        }

        foreach (var r in customizations?.Element("EntityRelationships")?.Elements("EntityRelationship") ?? [])
        {
            relationships.Add(StructuralReader.ReadRelationship(r, customizationsPath!));
            navigationProperties.AddRange(NavigationProperties(r, entitySet));
        }

        var environmentVariables = new List<EnvironmentVariable>();
        var seenEnvVars = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths.Values.Where(p => EnvVarDefinitionPath().IsMatch(p)))
        {
            comparedPaths.Add(p);
            var env = ReadEnvironmentVariable(files, paths, p);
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

        var agents = ReadAgents(files, paths, entitySets, comparedPaths);

        var tables = new List<SolutionTable>();
        var forms = new List<SolutionForm>();
        var views = new List<SolutionView>();
        var unread = new List<UnreadItem>();
        var uncompared = new List<UncomparedItem>();
        ManagedVariant? managedVariant = null;
        if (files.IncludeStructure)
        {
            // Two role files (not an `X.xml` and `X_managed.xml` pair) or two inline roles with one id: the import keeps one, so the diff compares neither.
            foreach (var id in allRoles
                .Select((r, i) => (r.Id, Source: r.File == customizationsPath ? $"#{i}" : WithoutManaged(r.File)))
                .GroupBy(x => x.Id)
                .Where(g => g.Select(x => x.Source).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .Select(g => g.Key))
            {
                unread.Add(new UnreadItem("role", id, "duplicate-key"));
            }

            var managedSiblings = paths.Values.Any(p => p.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase));
            var managedForms = managedSiblings ? new List<SolutionForm>() : null;
            var managedViews = managedSiblings ? new List<SolutionView>() : null;
            var managedUnread = managedSiblings ? new List<UnreadItem>() : null;
            ReadStructureAndUncompared(
                files,
                StructuralReader.SegmentedTables(ReadRootComponents(manifest.Element("RootComponents"))),
                paths,
                customizations,
                customizationsPath,
                entityXmlCache,
                comparedPaths,
                tables,
                forms,
                views,
                unread,
                uncompared,
                managedForms,
                managedViews,
                managedUnread);
            if (managedSiblings && !unread.Any(u => u.Reason == "read-budget"))
            {
                managedVariant = new ManagedVariant(
                    managedForms!,
                    managedViews!,
                    AppModules(true),
                    SiteMaps(true),
                    [.. allRoles.OrderBy(r => r.File.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase) ? 0 : 1).DistinctBy(r => r.Id)],
                    managedUnread!);
            }
        }

        var connectionReferences = new List<ConnectionReference>();
        var seenConnRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in customizations?.Element("connectionreferences")?.Elements("connectionreference") ?? [])
        {
            var cr = ReadConnectionReference(e, customizationsPath!);
            if (!seenConnRefs.Add(cr.LogicalName))
            {
                throw new InvalidDataException($"{cr.File}: duplicate connectionreference '{cr.LogicalName}'.");
            }

            connectionReferences.Add(cr);
        }

        var managedText = ScalarText(manifest, "Managed", manifestPath, "SolutionManifest");
        return new Solution(
            UniqueName: ScalarText(manifest, "UniqueName", manifestPath, "SolutionManifest", required: true)!,
            Version: ScalarText(manifest, "Version", manifestPath, "SolutionManifest") ?? "",
            Managed: managedText == "1",
            Publisher: new Publisher(
                publisher is null ? "" : ScalarText(publisher, "UniqueName", manifestPath, "Publisher") ?? "",
                publisher is null ? "" : ScalarText(publisher, "CustomizationPrefix", manifestPath, "Publisher") ?? ""),
            RootComponents: ReadRootComponents(manifest.Element("RootComponents")),
            MissingDependencies: ReadMissingDependencies(manifest.Element("MissingDependencies")),
            ConnectionReferences: connectionReferences,
            EnvironmentVariables: environmentVariables,
            Workflows: workflows,
            CanvasAppTexts: canvasMeta.Select(m => m.Text).ToList(),
            ManifestFile: manifestPath,
            AgentConnectionReferences: agentConnectionReferences)
        {
            PowerPageComponents = powerPageComponents,
            CanvasFormulas = canvasFormulas,
            CanvasAppsWithoutSource = canvasWithoutSource,
            CanvasAppsWithoutPackage = [.. canvasWithoutPackage.Select(a => (a.Name, a.Path))],
            CanvasAppsWithoutPackageKeys = [.. canvasWithoutPackage.Select(a => a.Key)],
            CanvasSourceGaps = canvasSourceGaps,
            AppModules = appModules,
            SiteMaps = siteMaps,
            CanvasApps = canvasApps,
            Agents = agents,
            Roles = roles,
            DuplicateRoles = duplicateRoles,
            NavigationProperties = navigationProperties,
            EntitySets = roles.Count > 0 ? entitySets.Value : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            StructureLoaded = files.IncludeStructure,
            Tables = tables,
            Relationships = relationships,
            Forms = forms,
            Views = views,
            Unread = unread,
            Uncompared = uncompared,
            CanvasSourceDigests = canvasSourceDigests,
            Both = managedText == "2",
            ManagedVariant = managedVariant,
            TableDetails = tableDetails,
            FieldSecurityProfiles = fieldSecurityProfiles,
            CanvasPackageHosts = CanvasSource.Sorted(canvasHosts),
        };
    }

    // Keep the first source per ID as before. Only a matching managed sibling is an alternate
    // version. Two inline entries from the same customizations file are distinct definitions.
    internal static (List<Role> Selected, List<Role> Duplicates) SelectRoles(IEnumerable<Role> source)
    {
        var first = new Dictionary<string, string>();
        var selected = new List<Role>();
        var duplicates = new List<Role>();
        foreach (var role in source)
        {
            if (first.TryAdd(role.Id, role.File))
            {
                selected.Add(role);
                continue;
            }

            var original = first[role.Id];
            if (original.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase) == role.File.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase)
                || !WithoutManaged(original).Equals(WithoutManaged(role.File), StringComparison.OrdinalIgnoreCase))
            {
                duplicates.Add(role);
            }
        }

        return (selected, duplicates);
    }

    private static string WithoutManaged(string path) =>
        path.EndsWith("_managed.xml", StringComparison.OrdinalIgnoreCase) ? path[..^"_managed.xml".Length] + ".xml" : path;

    // `pac solution unpack` writes AppModule.xml, or only AppModule_managed.xml for a managed zip; a folder holding both (unpacked as Both) is read once, from the unmanaged file
    // (or from the managed one, for the managed flavour of a Both folder).
    private static IEnumerable<string> FolderFiles(IEnumerable<string> paths, Regex pattern, bool preferManaged = false) =>
        paths.Select(p => (Path: p, Match: pattern.Match(p)))
            .Where(x => x.Match.Success)
            .GroupBy(x => x.Match.Groups[1].Value, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Match.Groups[2].Success != preferManaged).ThenBy(x => x.Path, StringComparer.Ordinal).First().Path)
            .Order(StringComparer.Ordinal);

    private sealed class AgentParts(string name, string file, int? mode, AgentConfiguration? configuration, string? configurationFile)
    {
        public string? ConfigurationFile { get; } = configurationFile;

        public string Name { get; } = name;

        public string File { get; } = file;

        public int? Mode { get; } = mode;

        public AgentConfiguration? Configuration { get; } = configuration;

        public List<AgentTool> Tools { get; } = [];

        public List<(XElement? Yaml, string File)> Gpts { get; } = [];

        public List<string> Unread { get; } = [];

        public List<AgentComponent> Other { get; } = [];

        public List<AgentComponent> Dialogs { get; } = [];

        public List<AgentComponent> Uncompared { get; } = [];

        public List<AgentCapability> Capabilities { get; } = [];
    }

    /// <summary>Topics and child agents are type-9 components that are not tools; `TaskDialog` is a tool.</summary>
    private static bool KnownKind(string? kind) => kind is "TaskDialog" or "AdaptiveDialog" or "AgentDialog";

    /// <summary>
    /// Reads each `bots/&lt;folder&gt;/bot.xml` and the `botcomponents/` that name it as their `parentbotid` (M48 plan, Data row 2). Malformed XML, JSON or YAML is refused with the path; a shape the reader doesn't know gives null fields.
    /// Only a type-15 (Custom GPT) and a type-9 (Topic (V2)) component of a read agent has its `data` read, and a type-9 `data` only when its text holds `TaskDialog` or its first column-0 `kind:` line is `McpTool` or `IQCapability`, so topics add no refusals.
    /// An agent with no Custom GPT component takes its instructions from `configuration.json` (M51 plan, Data rows 1 to 4).
    /// </summary>
    private static List<Agent> ReadAgents(SolutionFiles files, Dictionary<string, string> paths, Lazy<Dictionary<string, string>> tables, HashSet<string>? comparedPaths = null)
    {
        var agents = new List<AgentParts>();
        var byName = new Dictionary<string, AgentParts>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Values.Where(p => BotPath().IsMatch(p)).Order(StringComparer.Ordinal))
        {
            comparedPaths?.Add(path);
            var folder = BotPath().Match(path).Groups[1].Value;
            var bot = LoadRoot(files, path, "bot");
            var agent = new AgentParts(
                Opt((string?)bot.Attribute("schemaname")) ?? folder,
                path,
                int.TryParse(Text(bot, "authenticationmode"), out var mode) ? mode : null,
                paths.TryGetValue($"bots/{folder}/configuration.json", out var config) ? ReadAgentConfiguration(files.ReadText(config), config) : null,
                config);
            if (config is not null)
            {
                comparedPaths?.Add(config);
            }

            agents.Add(agent);
            byName.TryAdd(agent.Name, agent);
        }

        foreach (var path in paths.Values.Where(p => BotComponentPath().IsMatch(p)).Order(StringComparer.Ordinal))
        {
            var folder = BotComponentPath().Match(path).Groups[1].Value;
            var component = LoadRoot(files, path, "botcomponent");
            if (component.Element("parentbotid") is { } parentEl && Text(parentEl, "schemaname") is { } owner && byName.ContainsKey(owner))
            {
                comparedPaths?.Add(path);
                if (paths.TryGetValue($"botcomponents/{folder}/data", out var ownedData))
                {
                    comparedPaths?.Add(ownedData);
                }
            }

            if (!int.TryParse(Text(component, "componenttype"), out var type)
                || component.Element("parentbotid") is not { } parentElement || Text(parentElement, "schemaname") is not { } parent || !byName.TryGetValue(parent, out var agent))
            {
                continue;
            }

            var data = paths.GetValueOrDefault($"botcomponents/{folder}/data");
            if (type is not (9 or 15))
            {
                // Knowledge, triggers, settings and the like: no reader compares them.
                agent.Uncompared.Add(new AgentComponent($"componenttype {type}", data ?? path));
                continue;
            }

            if (data is null)
            {
                continue;
            }

            var text = files.ReadText(data);
            // Read from its first `kind:` line, not parsed, so topics add no refusals (M50 decisions Q3).
            var lineKind = type == 9 && TopKind().Match(text) is { Success: true } m ? Opt(m.Groups[1].Value.Trim().Trim('"', '\'').Trim()) : null;
            var newKind = lineKind is "McpTool" or "IQCapability";
            if (lineKind is "AdaptiveDialog" or "AgentDialog" && ActionNode().Match(text) is { Success: true } node)
            {
                agent.Dialogs.Add(new AgentComponent(node.Groups[1].Value, data));
            }

            if (type == 9 && !text.Contains("TaskDialog", StringComparison.Ordinal) && !newKind)
            {
                (KnownKind(lineKind) ? agent.Uncompared : agent.Other).Add(new AgentComponent(lineKind, data));
                continue;
            }

            var yaml = ReadAgentYaml(files, data, text);
            if (type == 15)
            {
                agent.Gpts.Add((yaml, data));
            }
            else if (yaml is null)
            {
                if (newKind)
                {
                    agent.Other.Add(new AgentComponent(lineKind, data));
                }
                else
                {
                    agent.Unread.Add(data); // may be a tool, but its keys can't be mapped
                }
            }
            else
            {
                var kind = YamlText(yaml, "kind");
                var schema = Opt((string?)component.Attribute("schemaname")) ?? folder;
                if (kind == "TaskDialog")
                {
                    agent.Tools.Add(new AgentTool(
                        schema,
                        YamlText(yaml, "action", "kind"),
                        YamlText(yaml, "action", "operationDetails", "kind") == "ModelContextProtocolMetadata",
                        YamlText(yaml, "action", "connectionProperties", "mode"),
                        data,
                        Table: ReadToolTable(yaml, tables),
                        FlowId: NormalizeId(YamlText(yaml, "action", "flowId"))));
                }
                else if (kind == "McpTool")
                {
                    agent.Tools.Add(new AgentTool(schema, null, true, YamlText(yaml, "authMode"), data, YamlText(yaml, "connectionReference"), YamlText(yaml, "operationId"), "McpTool"));
                }
                else if (kind == "IQCapability" && YamlText(yaml, "capability") is { } capability && YamlText(yaml, "access") is { } access)
                {
                    agent.Capabilities.Add(new AgentCapability(schema, capability, access, data));
                }
                else
                {
                    (KnownKind(kind) ? agent.Uncompared : agent.Other).Add(new AgentComponent(kind, data));
                }
            }
        }

        return agents.Select(a =>
        {
            var gpt = a.Gpts.Count == 1 ? a.Gpts[0] : default;
            var instructions = gpt.Yaml?.Elements("instructions").ToList();
            var text = instructions is null ? null : instructions.Count == 0 ? "" : instructions is [{ HasElements: false } only] ? only.Value : null;
            var configured = a.Gpts.Count == 0 ? a.Configuration?.Instructions : null;
            return new Agent(
                a.Name,
                a.File,
                a.Mode,
                a.Configuration,
                text ?? configured,
                a.Gpts.Count == 0 ? (configured is null ? null : a.ConfigurationFile) : gpt.File,
                a.Tools,
                [.. a.Unread.Order(StringComparer.Ordinal)])
            {
                OtherComponents = [.. a.Other.OrderBy(c => c.File, StringComparer.Ordinal)],
                ActionDialogs = [.. a.Dialogs.OrderBy(c => c.File, StringComparer.Ordinal)],
                Capabilities = [.. a.Capabilities.OrderBy(c => c.File, StringComparer.Ordinal)],
                UncomparedComponents = [.. a.Uncompared.OrderBy(c => c.File, StringComparer.Ordinal)],
                InstructionsFromConfiguration = configured is not null,
                InstructionsConflict = text is not null && a.Configuration is { } c && (c.InstructionsUnread || c.Instructions is not null && Normalize(c.Instructions) != Normalize(text)),
            };
        }).ToList();

        // A YAML block scalar keeps a line break the maker didn't type, and JSON may write line breaks differently.
        static string Normalize(string value) => value.Replace("\r\n", "\n").TrimEnd('\n');
    }

    // The item of the top-level `inputs` list named `entityName`; null when there is none.
    private static ToolTable? ReadToolTable(XElement yaml, Lazy<Dictionary<string, string>> tables)
    {
        var item = yaml.Elements("inputs").FirstOrDefault(i => YamlText(i, "propertyName") == "entityName");
        if (item is null)
        {
            return null;
        }

        var set = YamlText(item, "kind") == "ManualTaskInput" && YamlText(item, "value") is { } value && !value.StartsWith('=') ? value : null;
        return new ToolTable(set, set is not null && tables.Value.TryGetValue(set, out var name) ? name : null);
    }

    // Each `Entities/<table>/Entity.xml` in ordinal path order, then the customizations file's `Entities/Entity`.
    private static Dictionary<string, string> ReadEntitySets(
        SolutionFiles files,
        Dictionary<string, string> paths,
        XElement? customizations,
        Dictionary<string, XElement>? cache = null) =>
        EntitySets(paths.Values.Where(p => EntityPath().IsMatch(p)).Order(StringComparer.Ordinal)
                .Select(p =>
                {
                    var doc = LoadXml(files, p);
                    cache?.TryAdd(p, doc);
                    return doc;
                })
            .Concat(customizations?.Element("Entities")?.Elements("Entity") ?? []));

    /// <summary>Entity set name to table name, ignoring case, from <c>Entity</c> elements; the first table to claim a set wins.</summary>
    internal static Dictionary<string, string> EntitySets(IEnumerable<XElement> tables)
    {
        var sets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entity in tables.SelectMany(t => t.Element("EntityInfo")?.Elements("entity") ?? []))
        {
            if (Text(entity, "EntitySetName") is { } set && Opt((string?)entity.Attribute("Name")) is { } name)
            {
                sets.TryAdd(set, name);
            }
        }

        return sets;
    }

    /// <summary>A table's entity set from <paramref name="sets"/>, ignoring case; the first entity set for a table wins. The inverse map is built on the first call.</summary>
    internal static Func<string, string?> EntitySetOfTable(Lazy<Dictionary<string, string>> sets)
    {
        var byTable = new Lazy<Dictionary<string, string>>(() =>
        {
            var tables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (set, table) in sets.Value)
            {
                tables.TryAdd(table, set);
            }

            return tables;
        });
        return table => byTable.Value.GetValueOrDefault(table);
    }

    /// <summary>
    /// The navigation properties of a one-to-many <c>EntityRelationship</c>: each <c>EntityRelationshipRole</c> with a <c>NavigationPropertyName</c> gives one, on <c>ReferencingEntityName</c> for role type 1
    /// and <c>ReferencedEntityName</c> for type 0 (observed in exports, M79). Another role type, a role with no name or table, and a relationship of another type give none.
    /// <paramref name="entitySet"/> is called only for a row found.
    /// </summary>
    internal static IEnumerable<NavigationProperty> NavigationProperties(XElement relationship, Func<string, string?> entitySet)
    {
        if (Text(relationship, "EntityRelationshipType") != "OneToMany")
        {
            yield break;
        }

        foreach (var role in relationship.Element("EntityRelationshipRoles")?.Elements("EntityRelationshipRole") ?? [])
        {
            var table = Text(role, "RelationshipRoleType") switch
            {
                "1" => Text(relationship, "ReferencingEntityName"),
                "0" => Text(relationship, "ReferencedEntityName"),
                _ => null,
            };
            if (table is not null && Text(role, "NavigationPropertyName") is { } name)
            {
                yield return new NavigationProperty(name, table, entitySet(table));
            }
        }
    }

    private static XElement? ReadAgentYaml(SolutionFiles files, string path, string text)
    {
        try
        {
            return YamlXml.Read(text, n => files.Budget.CountNode(path, n), attributes: false);
        }
        // Valid YAML the converter can't map is an unknown shape, not a refusal (M48 decisions Q6).
        catch (YamlShapeException)
        {
            return null;
        }
        // The node budget's message already starts with the path.
        catch (InvalidDataException e) when (!e.Message.StartsWith(path + ": ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    // The text of a scalar below the top level; null when a key on the way is missing or the value is a mapping.
    private static string? YamlText(XElement yaml, params string[] keys)
    {
        XElement? e = yaml;
        foreach (var key in keys)
        {
            e = e?.Element(key);
        }

        return e is { HasElements: false } ? Opt(e.Value.Trim()) : null;
    }

    private static AgentConfiguration? ReadAgentConfiguration(string text, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            // A recognizer that is there but names no readable kind is "": not GenerativeAIRecognizer, so the agent isn't placed in the standard harness.
            var recognizer = !root.TryGetProperty("recognizer", out var r) ? null
                : r.ValueKind == JsonValueKind.Object && r.TryGetProperty("$kind", out var kind) ? JsonString(kind) ?? ""
                : "";
            bool? generative = root.TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("GenerativeActionsEnabled", out var on)
                && on.ValueKind is JsonValueKind.True or JsonValueKind.False
                ? on.ValueKind == JsonValueKind.True
                : null;
            var (instructions, unread) = ReadSegments(root);
            return new AgentConfiguration(recognizer, generative, instructions, unread);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    // `agentSettings.instructions.segments` of the new authoring UI: only StaticSegment items with text are read, so a reference can't pass as the prompt's text (M51 decisions Q2).
    private static (string? Text, bool Unread) ReadSegments(JsonElement root)
    {
        if (!root.TryGetProperty("agentSettings", out var settings) || settings.ValueKind != JsonValueKind.Object || !settings.TryGetProperty("instructions", out var node))
        {
            return (null, false);
        }

        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty("segments", out var segments) || segments.ValueKind != JsonValueKind.Array)
        {
            return (null, true);
        }

        var values = new List<string>();
        foreach (var item in segments.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("$kind", out var kind) || JsonString(kind) != "StaticSegment"
                || !item.TryGetProperty("value", out var value) || JsonString(value) is not { } text)
            {
                return (null, true);
            }

            values.Add(text);
        }

        return (string.Concat(values), false);
    }

    // A string that is not valid UTF-16 text throws InvalidOperationException from GetString.
    private static string? JsonString(JsonElement e)
    {
        try
        {
            return e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static XElement LoadRoot(SolutionFiles files, string path, string name)
    {
        var root = LoadXml(files, path);
        return root.Name.LocalName == name
            ? root
            : throw new InvalidDataException($"{path}: the root element is '{root.Name.LocalName}', not '{name}'.");
    }

    private static List<string> Trimmed(IEnumerable<string?>? values) =>
        (values ?? []).Select(v => v?.Trim()).Where(v => !string.IsNullOrEmpty(v)).ToList()!;

    private static AppModule ReadAppModule(XElement e, string file)
    {
        var siteMaps = Trimmed(e.Element("AppModuleComponents")?.Elements("AppModuleComponent")
            .Where(c => ((string?)c.Attribute("type"))?.Trim() == "62")
            .Select(c => (string?)c.Attribute("schemaName")));
        var tables = Trimmed(e.Element("AppModuleComponents")?.Elements("AppModuleComponent")
            .Where(c => ((string?)c.Attribute("type"))?.Trim() == "1")
            .Select(c => (string?)c.Attribute("schemaName")));
        var pages = Trimmed(e.Element("appelements")?.Elements("appelement").Select(a => a.Element("canvasappid")?.Element("name")?.Value));
        var roleIds = e.Elements("AppModuleRoleMaps").Elements("Role").Select(r => NormalizeId((string?)r.Attribute("id"))).ToList();
        var roles = roleIds.OfType<string>().ToList();
        var (settingsDigest, digest) = CanonicalXml.AppModuleDigests(e, siteMaps, pages, roles);
        return new(
            Text(e, "UniqueName") ?? throw new InvalidDataException($"{file}: missing UniqueName element."),
            siteMaps,
            pages,
            file)
        {
            Roles = roles,
            MissingRoleId = roleIds.Count != roles.Count,
            Tables = tables,
            SettingsDigest = settingsDigest,
            Digest = digest,
        };
    }

    /// <summary>A `Role` element of any layout: <see cref="Role.Privileges"/> and <see cref="Role.PrivilegeDetails"/> come from one pass, so they hold the same names in the same order.</summary>
    internal static Role ReadRole(XElement e, string file)
    {
        var (settingsDigest, bodyDigest) = CanonicalXml.RoleDigests(e);
        var id = NormalizeId((string?)e.Attribute("id")) ?? throw new InvalidDataException($"{file}: missing id attribute.");
        var name = Opt(((string?)e.Attribute("name"))?.Trim()) ?? throw new InvalidDataException($"{file}: missing name attribute.");
        // `RolePrivileges: []` in the YAML layout is an empty list, as `<RolePrivileges />` is; no key at all is unknown.
        var items = e.Element("RolePrivileges") is { } privileges ? privileges.Elements("RolePrivilege")
            : YamlXml.HasEmptyList(e, "RolePrivileges") ? []
            : null;
        var details = items?
            .Select(p => (Name: ((string?)p.Attribute("name"))?.Trim(), Level: Opt(((string?)p.Attribute("level"))?.Trim())))
            .Where(p => !string.IsNullOrEmpty(p.Name))
            .Select(p => new RolePrivilege(p.Name!, p.Level))
            .ToList();
        return new Role(id, name, details?.Select(d => d.Name).ToList(), file)
        {
            PrivilegeLevels = StructuralReader.ReadRolePrivilegeLevels(e),
            PrivilegeDetails = details,
            SettingsDigest = settingsDigest,
            BodyDigest = bodyDigest,
        };
    }

    /// <summary>
    /// The tables of `Entity` elements (each `EntityInfo/entity` gives one; none gives none), with the columns of their `attributes/attribute` elements and then <paramref name="moreColumns"/>
    /// (the YAML layout's `attributes/*.yml`; null when it has no `attributes/` folder). An entity with no name is skipped.
    /// The columns are null when there is no `attributes` element (nor `attributes: []`) and no <paramref name="moreColumns"/>: a partial export omits them, which is not a table without columns.
    /// </summary>
    internal static IEnumerable<TableInfo> ReadTables(XElement entity, string file, IReadOnlyList<XElement>? moreColumns = null)
    {
        var infos = entity.Element("EntityInfo")?.Elements("entity").ToList() ?? [];
        foreach (var info in infos)
        {
            if ((Opt(((string?)info.Attribute("Name"))?.Trim()) ?? Text(entity, "Name")) is not { } name)
            {
                continue;
            }

            var own = info.Element("attributes");
            var more = infos.Count == 1 ? moreColumns : null;
            var listed = own is not null || more is not null || YamlXml.HasEmptyList(info, "attributes");
            var columns = listed
                ? (own?.Elements("attribute") ?? []).Concat(more ?? []).Select(ReadColumn).OfType<ColumnInfo>().ToList()
                : null;
            yield return new TableInfo(name, Text(info, "EntitySetName"), Flag(Text(info, "IsAuditEnabled")), columns, file);
        }
    }

    private static ColumnInfo? ReadColumn(XElement attribute)
    {
        var physical = Opt(((string?)attribute.Attribute("PhysicalName"))?.Trim());
        // Field security profiles name a column by its logical name, which is the schema name lowercased.
        return (Text(attribute, "LogicalName") ?? Text(attribute, "Name") ?? physical?.ToLowerInvariant()) is { } name
            ? new ColumnInfo(name, Flag(Text(attribute, "IsSecured")), Flag(Text(attribute, "IsAuditEnabled"))) { PhysicalName = physical }
            : null;
    }

    /// <summary>`1` or `true` is true, `0` or `false` is false (ignoring case); anything else, or no value, is unknown.</summary>
    internal static bool? Flag(string? value) =>
        value is "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ? true
        : value is "0" || string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ? false
        : null;

    /// <summary>The `FieldSecurityProfile` elements of a profile file: its root when that is one profile, or the children of a `FieldSecurityProfiles` root.</summary>
    /// <exception cref="InvalidDataException">The root is neither; the message starts with <paramref name="file"/>.</exception>
    internal static IEnumerable<XElement> ProfileElements(XElement root, string file) => root.Name.LocalName switch
    {
        "FieldSecurityProfile" => [root],
        "FieldSecurityProfiles" => root.Elements("FieldSecurityProfile"),
        _ => throw new InvalidDataException($"{file}: the root element is '{root.Name.LocalName}', not 'FieldSecurityProfile'."),
    };

    /// <summary>A `FieldSecurityProfile` element: its permissions are the `FieldPermissions/FieldPermission` (child elements) and `Permissions/Permission` (attributes) items, in file order.</summary>
    internal static FieldSecurityProfile ReadFieldSecurityProfile(XElement e, string file)
    {
        var id = NormalizeId((string?)e.Attribute("fieldsecurityprofileid")) ?? throw new InvalidDataException($"{file}: missing fieldsecurityprofileid attribute.");
        var name = Opt(((string?)e.Attribute("name"))?.Trim()) ?? throw new InvalidDataException($"{file}: missing name attribute.");
        var permissions = e.Elements()
            .Where(l => l.Name.LocalName is "FieldPermissions" or "Permissions")
            .SelectMany(l => l.Elements().Where(p => p.Name.LocalName is "FieldPermission" or "Permission"))
            .Select(p => new FieldPermission(
                Value(p, "EntityName") ?? "",
                Value(p, "AttributeName", "AttributeLogicalName") ?? "",
                Permission(Value(p, "CanRead")),
                Permission(Value(p, "CanCreate")),
                Permission(Value(p, "CanUpdate")))
            {
                CanReadUnmasked = Permission(Value(p, "CanReadUnmasked")),
            })
            .ToList();
        return new FieldSecurityProfile(id, name, permissions, file);

        // A child element first (exports), then an attribute (ignoring case for both).
        static string? Value(XElement p, params string[] names)
        {
            foreach (var n in names)
            {
                var value = p.Elements().FirstOrDefault(c => c.Name.LocalName.Equals(n, StringComparison.OrdinalIgnoreCase))?.Value
                    ?? p.Attributes().FirstOrDefault(a => a.Name.LocalName.Equals(n, StringComparison.OrdinalIgnoreCase))?.Value;
                if (Opt(value?.Trim()) is { } v)
                {
                    return v;
                }
            }

            return null;
        }
    }

    // 4 is allowed and 0 not allowed; exports write the number, and some tools the option's name.
    private static int? Permission(string? value) =>
        int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) ? n
        : string.Equals(value, "Allowed", StringComparison.OrdinalIgnoreCase) ? 4
        : string.Equals(value, "NotAllowed", StringComparison.OrdinalIgnoreCase) ? 0
        : null;

    // The platform types a SubArea as GenPageId, then Entity, then Page (decisions Q4); names are exact, as XML is case-sensitive.
    private static SiteMap ReadSiteMap(XElement e, string file)
    {
        var pages = new List<string>();
        var genPageIds = new List<string>();
        var tables = new List<string>();
        foreach (var area in e.Element("SiteMap")?.Descendants("SubArea") ?? [])
        {
            if (Opt((string?)area.Attribute("GenPageId")) is { } gen)
            {
                if (NormalizeId(gen) is { } id)
                {
                    genPageIds.Add(id);
                }
            }
            else if (Opt((string?)area.Attribute("Entity")) is { } entity)
            {
                if (Opt(entity.Trim()) is { } table)
                {
                    tables.Add(table);
                }
            }
            else if (Opt(((string?)area.Attribute("Page"))?.Trim()) is { } page)
            {
                pages.Add(page);
            }
        }

        return new SiteMap(Text(e, "SiteMapUniqueName") ?? throw new InvalidDataException($"{file}: missing SiteMapUniqueName element."), pages, genPageIds, file) { Tables = tables };
    }

    private static CanvasAppMeta? ReadCanvasApp(XElement app, string file)
    {
        if (ScalarText(app, "Name", file, "CanvasApp") is not { } name)
        {
            return null;
        }

        var canvasType = ScalarText(app, "CanvasAppType", file, "CanvasApp");
        var connRefs = ScalarText(app, "ConnectionReferences", file, "CanvasApp");
        var cdsDeps = ScalarText(app, "CdsDependencies", file, "CanvasApp");
        var (tables, connectors, otherTypes) = ReadDependencies(cdsDeps);
        return new CanvasAppMeta(name, int.TryParse(canvasType, out var type) ? type : null, ReadConnections(connRefs), file, tables, connectors, otherTypes);
    }

    // All three lists are null when the text is not in the observed shape (M47 plan, Data row 2): a check that sees part of an app says nothing. Nothing is refused, as for ReadConnections.
    // DatabaseReferences is not read: a real export lists an entity set there that no solution can hold.
    private static (IReadOnlyList<string>? Tables, IReadOnlyList<string>? Connectors, IReadOnlyList<int>? OtherTypes) ReadDependencies(string? text)
    {
        if (text is null)
        {
            return (null, null, null);
        }

        var tables = new List<string>();
        var connectors = new List<string>();
        var otherTypes = new List<int>();
        try
        {
            if (!ReadCdsDependencies(text, tables, connectors, otherTypes))
            {
                return (null, null, null);
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // A name that is not valid UTF-16 text throws InvalidOperationException from GetString.
            return (null, null, null);
        }

        return (tables.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), connectors.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), otherTypes.Distinct().ToList());
    }

    // Type 1 is a table, 372 a connector and 29 a workflow, which is skipped; any other type is listed in otherTypes and its entry not read further.
    private static bool ReadCdsDependencies(string text, List<string> tables, List<string> connectors, List<int> otherTypes)
    {
        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("cdsdependencies", out var entries)
            || entries.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var entry in entries.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object
                || !entry.TryGetProperty("componenttype", out var t)
                || t.ValueKind != JsonValueKind.Number
                || !t.TryGetInt32(out var type))
            {
                return false;
            }

            if (type is not (1 or 372 or 29))
            {
                otherTypes.Add(type);
            }
            else if (type != 29)
            {
                if (entry.TryGetProperty("logicalname", out var n) && n.ValueKind == JsonValueKind.String && Opt(n.GetString()!.Trim()) is { } name)
                {
                    (type == 1 ? tables : connectors).Add(name);
                }
                else
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Null when the text is not a JSON object: before M46 nothing parsed it, so every command that loads a solution must still load it (decisions Q9).
    private static Dictionary<string, string>? ReadConnections(string? text)
    {
        var connections = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (text is null)
        {
            return connections;
        }

        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var exactKeys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in doc.RootElement.EnumerateObject())
            {
                var key = entry.Name.Trim();
                if (key.Length > 0)
                {
                    if (!exactKeys.Add(key))
                    {
                        return null;
                    }

                    var id = entry.Value.ValueKind == JsonValueKind.Object && entry.Value.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
                    connections.TryAdd(key, id);
                }
            }

            return connections;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // An id that is not valid UTF-16 text throws InvalidOperationException from GetString.
            return null;
        }
    }

    private static PowerPageComponent ReadPowerPageComponent(XElement e, string path)
    {
        if (e.Name.LocalName != "powerpagecomponent")
        {
            throw new InvalidDataException($"{path}: the root element is '{e.Name.LocalName}', not 'powerpagecomponent'.");
        }

        var id = NormalizeId((string?)e.Attribute("powerpagecomponentid"))
            ?? throw new InvalidDataException($"{path}: missing powerpagecomponentid attribute.");
        if (!int.TryParse(Text(e, "powerpagecomponenttype"), out var type))
        {
            throw new InvalidDataException($"{path}: powerpagecomponenttype is missing or not an integer.");
        }

        var name = Text(e, "name") ?? "";
        // Only the three types the rules read have their content parsed; any other type's content may be anything.
        var content = EmptyContent;
        if (type is 9 or 11 or 18)
        {
            content = ReadContent(e.Element("content")?.Value, path);
            CheckContentKinds(content, type, name, path);
        }

        return new PowerPageComponent(
            id,
            type,
            name,
            NormalizeId(e.Element("powerpagesiteid")?.Element("powerpagesiteid")?.Value),
            Text(e, "statecode") is null or "0",
            content,
            path);
    }

    private static readonly JsonElement EmptyContent = JsonDocument.Parse("{}").RootElement.Clone();

    private static JsonElement ReadContent(string? text, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.Clone()
                : throw new InvalidDataException($"{path}: content is not a JSON object.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: content is not valid JSON: {e.Message}", e);
        }
    }

    // The rules read these keys without checks of their own, so a kind they can't use is refused here, where the path is known.
    private static void CheckContentKinds(JsonElement content, int type, string name, string path)
    {
        switch (type)
        {
            case 9 when name.StartsWith("Webapi/", StringComparison.OrdinalIgnoreCase):
                Expect(content, "value", JsonValueKind.String, "a string", path);
                break;
            case 11:
                Expect(content, "anonymoususersrole", JsonValueKind.True, "a boolean", path);
                break;
            case 18:
                Expect(content, "adx_entitypermission_webrole", JsonValueKind.Array, "an array of strings", path);
                Expect(content, "create", JsonValueKind.True, "a boolean", path);
                Expect(content, "write", JsonValueKind.True, "a boolean", path);
                Expect(content, "delete", JsonValueKind.True, "a boolean", path);
                break;
        }
    }

    private static void Expect(JsonElement content, string key, JsonValueKind kind, string described, string path)
    {
        if (!content.TryGetProperty(key, out var v) || v.ValueKind == JsonValueKind.Null)
        {
            return;
        }

        var ok = kind switch
        {
            JsonValueKind.True => v.ValueKind is JsonValueKind.True or JsonValueKind.False,
            JsonValueKind.Array => v.ValueKind == JsonValueKind.Array && v.EnumerateArray().All(x => x.ValueKind == JsonValueKind.String),
            _ => v.ValueKind == kind,
        };
        if (!ok)
        {
            throw new InvalidDataException($"{path}: content key '{key}' is not {described}.");
        }
    }

    internal static List<RootComponent> ReadRootComponents(XElement? rootComponents) =>
        (rootComponents?.Elements("RootComponent") ?? [])
            .Select(e =>
            {
                var type = (string?)e.Attribute("type") ?? "";
                return new RootComponent(
                    type,
                    Opt((string?)e.Attribute("schemaName")),
                    NormalizeComponentId(type, (string?)e.Attribute("id")),
                    int.TryParse((string?)e.Attribute("behavior"), out var behavior) ? behavior : null);
            })
            .ToList();

    internal static List<MissingDependency> ReadMissingDependencies(XElement? missingDependencies) =>
        (missingDependencies?.Elements("MissingDependency") ?? [])
            .Select(e => new MissingDependency(
                ReadNode(e.Element("Required") ?? new XElement("Required")),
                ReadNode(e.Element("Dependent") ?? new XElement("Dependent"))))
            .ToList();

    internal static ConnectionReference ReadConnectionReference(XElement e, string file)
    {
        var logicalName = ((string?)e.Attribute("connectionreferencelogicalname") ?? "").Trim();
        return new(logicalName, ScalarText(e, "connectorid", file, $"connectionreference '{logicalName}'"), file);
    }

    internal static Workflow ReadWorkflow(SolutionFiles files, Dictionary<string, string> paths, XElement e, string definedIn)
    {
        var workflowLabel = (string?)e.Attribute("Name");
        foreach (var field in new[] { "Category", "ModernFlowType", "JsonFileName", "StateCode", "PrimaryEntity" })
        {
            var matches = e.Elements(field).Take(2).ToList();
            if (matches.Count > 1)
            {
                throw new InvalidDataException($"{definedIn}: workflow '{workflowLabel}' has multiple {field} elements.");
            }

            if (matches.Count == 1 && matches[0].HasElements)
            {
                throw new InvalidDataException($"{definedIn}: workflow '{workflowLabel}' {field} must be a scalar value.");
            }
        }

        var jsonName = Opt(Text(e, "JsonFileName")?.Replace('\\', '/').TrimStart('/'));
        var jsonPath = jsonName is not null && paths.TryGetValue(jsonName, out var actual) ? actual : null;
        var categoryElement = e.Element("Category");
        int? category;
        if (categoryElement is null)
        {
            if (jsonName is not null)
            {
                throw new InvalidDataException($"{definedIn}: workflow '{workflowLabel}' declares JsonFileName '{jsonName}' without a Category.");
            }

            category = null;
        }
        else
        {
            var categoryText = categoryElement.Value.Trim();
            if (categoryText.Length == 0)
            {
                throw new InvalidDataException(jsonName is not null
                    ? $"{definedIn}: workflow '{workflowLabel}' declares JsonFileName '{jsonName}' without a Category."
                    : $"{definedIn}: workflow '{workflowLabel}' has non-integer Category '{categoryText}'.");
            }

            if (!int.TryParse(categoryText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCategory))
            {
                throw new InvalidDataException($"{definedIn}: workflow '{workflowLabel}' has non-integer Category '{categoryText}'.");
            }

            category = parsedCategory;
        }

        var modernElement = e.Element("ModernFlowType");
        int? modern = null;
        if (modernElement is not null)
        {
            var modernText = modernElement.Value.Trim();
            if (modernText.Length == 0 || !int.TryParse(modernText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedModern))
            {
                throw new InvalidDataException($"{definedIn}: workflow '{workflowLabel}' has non-integer ModernFlowType '{modernText}'.");
            }

            modern = parsedModern;
        }

        if (category == 5 && jsonName is not null && jsonPath is null)
        {
            throw new InvalidDataException($"{definedIn}: cloud flow '{workflowLabel}' declares {jsonName}, which is missing.");
        }

        var clientData = jsonPath is null ? null : files.ReadText(jsonPath);
        var facts = category == 5 && clientData is not null ? CachedFlowFacts(files, jsonPath!, clientData) : FlowFacts.None;
        return new Workflow(
            Opt((string?)e.Attribute("WorkflowId")) is { } rawWorkflowId ? Flows.FlowDefinition.NormalizeChildId(rawWorkflowId) : "",
            workflowLabel ?? "",
            category,
            int.TryParse(Text(e, "StateCode"), out var state) ? state : null,
            jsonPath ?? jsonName ?? definedIn,
            clientData,
            Text(e, "PrimaryEntity") is { } entity && !entity.Equals("none", StringComparison.OrdinalIgnoreCase) ? entity : null,
            modern)
        {
            Triggers = facts.Triggers,
            ConnectionBindings = facts.ConnectionBindings,
        };
    }

    // One parse per definition file, however many workflows name it (H1): the facts are immutable, so every such workflow holds the same lists.
    private static FlowFacts CachedFlowFacts(SolutionFiles files, string path, string clientData)
    {
        if (files.Flows is not { } cache)
        {
            return ReadFlowFacts(clientData, path, files.Budget);
        }

        if (!cache.TryGetValue(path, out var facts))
        {
            cache[path] = facts = ReadFlowFacts(clientData, path, files.Budget);
        }

        return facts;
    }

    private const int MaxFlowJsonDepth = 256;

    /// <summary>
    /// The triggers and connection bindings of a cloud flow's `ClientData`. The text stays on the workflow for the rules, which judge it themselves,
    /// so text that is not a JSON object, not valid JSON, or holding a key that is not valid UTF-16 text gives two empty lists and no refusal; a key of another shape gives nulls.
    /// Each JSON value counts as one node against <paramref name="budget"/>, in a forward-only pass before the document is built.
    /// </summary>
    /// <exception cref="InvalidDataException">The node budget is spent; the message starts with <paramref name="path"/>.</exception>
    internal static FlowFacts ReadFlowFacts(string clientData, string path, ReadBudget budget)
    {
        // Parse takes raw strings, so a BOM that a stream reader would have removed can still be present.
        var utf8 = Encoding.UTF8.GetBytes(clientData.TrimStart('﻿'));
        if (!ScanJson(utf8, path, budget))
        {
            return FlowFacts.None;
        }

        var triggers = new List<FlowTriggerInfo>();
        var bindings = new List<FlowConnectionBinding>();
        try
        {
            using var doc = JsonDocument.Parse(utf8, new JsonDocumentOptions { MaxDepth = MaxFlowJsonDepth });
            var properties = Prop(doc.RootElement, "properties");
            if (Prop(properties, "connectionReferences") is { ValueKind: JsonValueKind.Object } references)
            {
                foreach (var r in references.EnumerateObject())
                {
                    var connection = Prop(r.Value, "connection");
                    var reference = Str(Prop(connection, "connectionReferenceLogicalName"));
                    bindings.Add(new FlowConnectionBinding(
                        r.Name, // a key that is not valid UTF-16 text throws InvalidOperationException
                        Str(Prop(Prop(r.Value, "api"), "name")),
                        reference,
                        // An entry that names a connection reference is bound through it, whatever connection name it also carries.
                        reference is not null ? null : Str(Prop(connection, "connectionName")) ?? Str(Prop(connection, "name")) ?? Str(Prop(r.Value, "connectionName")),
                        Str(Prop(r.Value, "runtimeSource"))));
                }
            }

            if (Prop(Prop(properties, "definition"), "triggers") is { ValueKind: JsonValueKind.Object } definitions)
            {
                foreach (var t in definitions.EnumerateObject())
                {
                    var inputs = Prop(t.Value, "inputs");
                    var parameters = Prop(inputs, "parameters");
                    triggers.Add(new FlowTriggerInfo(
                        t.Name,
                        Str(Prop(t.Value, "type")),
                        Str(Prop(t.Value, "kind")),
                        Str(Prop(Prop(inputs, "host"), "operationId")),
                        Str(Prop(parameters, "subscriptionRequest/entityname")),
                        Int(Prop(parameters, "subscriptionRequest/message")),
                        Int(Prop(parameters, "subscriptionRequest/scope"))));
                }
            }
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return FlowFacts.None;
        }

        return new FlowFacts(triggers.AsReadOnly(), bindings.AsReadOnly());

        static JsonElement? Prop(JsonElement? e, string name) => e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

        static string? Str(JsonElement? e) => e is { } v ? Opt(JsonString(v)?.Trim()) : null;

        static int? Int(JsonElement? e) => e switch
        {
            { ValueKind: JsonValueKind.Number } n when n.TryGetInt32(out var i) => i,
            { ValueKind: JsonValueKind.String } s when int.TryParse(JsonString(s)?.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) => i,
            _ => null,
        };
    }

    // As ScanXml: a cheap forward-only pass charges each JSON value to the budget before JsonDocument holds them all. False when the text is not valid JSON
    // or holds a key, anywhere, that is not valid UTF-16 text (M4); a spent budget is not caught.
    private static bool ScanJson(byte[] utf8, string path, ReadBudget budget)
    {
        var reader = new Utf8JsonReader(utf8, new JsonReaderOptions { MaxDepth = MaxFlowJsonDepth });
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    // The reader has checked an unescaped key's UTF-8 already; only an escape can make a lone surrogate, which GetString refuses.
                    if (reader.ValueIsEscaped)
                    {
                        reader.GetString();
                    }
                }
                else if (reader.TokenType is not (JsonTokenType.EndObject or JsonTokenType.EndArray))
                {
                    budget.CountNode(path);
                }
            }

            return true;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private static EnvironmentVariable ReadEnvironmentVariable(SolutionFiles files, Dictionary<string, string> paths, string path)
    {
        var def = LoadXml(files, path);
        var valuesName = path[..path.LastIndexOf('/')] + "/environmentvariablevalues.json";
        string? current = null;
        if (paths.TryGetValue(valuesName, out var valuesPath))
        {
            current = ReadCurrentValue(files.ReadText(valuesPath), valuesPath);
        }

        return ReadEnvironmentVariable(def, current, path, valuesPath);
    }

    internal static EnvironmentVariable ReadEnvironmentVariable(XElement def, string? current, string path, string? valuesPath)
    {
        return new EnvironmentVariable(
            (string?)def.Attribute("schemaname") ?? "",
            ScalarText(def, "type", path, "environmentvariabledefinition"),
            ScalarText(def, "isrequired", path, "environmentvariabledefinition") is "1" or "true",
            ScalarText(def, "defaultvalue", path, "environmentvariabledefinition"),
            current,
            path,
            valuesPath);
    }

    private static string? ReadCurrentValue(string json, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("environmentvariablevalues", out var values)
                && values.ValueKind == JsonValueKind.Object
                && values.TryGetProperty("environmentvariablevalue", out var value))
            {
                if (value.ValueKind == JsonValueKind.Array)
                {
                    using var items = value.EnumerateArray();
                    if (!items.MoveNext())
                    {
                        return null;
                    }

                    var first = items.Current;
                    if (items.MoveNext())
                    {
                        throw new InvalidDataException($"{path}: environmentvariablevalue array has multiple entries.");
                    }

                    value = first;
                }

                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("value", out var v)
                    && v.ValueKind == JsonValueKind.String)
                {
                    return v.GetString();
                }
            }

            return null;
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    private static DependencyNode ReadNode(XElement e)
    {
        var type = (string?)e.Attribute("type") ?? "";
        return new(
            type,
            // Some nodes are keyed by `id.schemaname` / `id.connectionreferencelogicalname` instead of schemaName.
            Opt((string?)e.Attribute("schemaName"))
                ?? Opt(e.Attributes().FirstOrDefault(a => a.Name.LocalName.StartsWith("id.", StringComparison.Ordinal))?.Value),
            NormalizeComponentId(type, (string?)e.Attribute("id")),
            Opt((string?)e.Attribute("displayName")),
            Opt((string?)e.Attribute("solution")))
        {
            Parent = Opt((string?)e.Attribute("parentSchemaName")),
        };
    }

    internal const int MaxXmlDepth = 200;

    private static XElement LoadXml(SolutionFiles files, string path)
    {
        try
        {
            return ParseXml(files.ReadText(path), path, files.Budget).Root!;
        }
        catch (XmlException e)
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    /// <summary>
    /// Canvas metadata stays text, and malformed XML in it is tolerated (SolutionDiff reads it later; the element is then null); too deep or too large is refused here,
    /// where the file's path is known. One parse gives both, so the file's nodes count against the budget once.
    /// </summary>
    private static (string Text, XElement? Element, string File) CheckedMeta(SolutionFiles files, string path)
    {
        var text = files.ReadText(path);
        try
        {
            return (text, ParseXml(text, path, files.Budget).Root, path);
        }
        catch (XmlException)
        {
            return (text, null, path);
        }
    }

    /// <summary>
    /// Reads each `CanvasApps/&lt;name&gt;.msapp` (a zip) in ordinal order. The app's name comes from the metadata whose <c>DocumentUri</c> names the file, else from the file name.
    /// An app whose package holds no source is listed instead of read. A <c>DocumentUri</c> that names a <c>CanvasApps/&lt;file&gt;.msapp</c> the solution doesn't list is not read; in a layout that opens packages
    /// it is listed with the app's name (M96, amending M44 Q3).
    /// </summary>
    /// <param name="digests">
    /// With structure, receives each app's canonical source digest keyed by its metadata `Name`, computed as the YAML layout computes it (the non-`_EditorState` `Src/*.pa.yaml` in ordinal order).
    /// The package itself stays uncompared: its other files (data sources, hosts, properties) are not read.
    /// </param>
    private static (List<CanvasFormula> Formulas, List<string> WithoutSource, List<(string Name, string Path, string Key)> WithoutPackage,
        List<(string? Key, string Name, string? File)> Gaps, List<CanvasPackageHost> Hosts) ReadMsapps(
        SolutionFiles files, Dictionary<string, string> paths, IEnumerable<XElement?> metadata, Dictionary<string, string>? digests = null)
    {
        var apps = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keys = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var app in metadata.OfType<XElement>().Where(e => e.Name.LocalName == "CanvasApp"))
        {
            if (Text(app, "DocumentUri")?.Replace('\\', '/').TrimStart('/') is not { } uri)
            {
                continue;
            }

            apps.TryAdd(uri, Text(app, "DisplayName") ?? Text(app, "Name") ?? FileName(uri));
            keys.TryAdd(uri, Text(app, "Name") ?? "(unnamed)");
        }

        var formulas = new List<CanvasFormula>();
        var withoutSource = new List<string>();
        var withoutPackage = new List<(string Name, string Path, string Key)>();
        var gaps = new List<(string? Key, string Name, string? File)>();
        var hosts = new List<CanvasPackageHost>();
        if (files.OpenRead is { } open)
        {
            withoutPackage.AddRange(apps.Where(a => MsappPath().IsMatch(a.Key) && !paths.ContainsKey(a.Key)).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => (a.Value, a.Key, keys[a.Key])));
            foreach (var msapp in paths.Values.Where(p => MsappPath().IsMatch(p)).Order(StringComparer.Ordinal))
            {
                var name = apps.GetValueOrDefault(msapp) ?? FileName(msapp);
                var key = keys.GetValueOrDefault(msapp);
                var unread = new List<string>();
                var sources = new List<string>();
                Action<string, XElement>? collect = digests is null ? null : (_, doc) => sources.Add(CanonicalXml.CanonicalText(doc));
                var read = CanvasSource.ReadMsapp(ReadCappedBytes(open(msapp), msapp, files.Budget, files.Budget.MaxZipBytes), msapp, name, files.Budget, unread, collect);
                hosts.AddRange(read.Hosts);
                // Without source is about `Src/*.pa.yaml` only: the JSON entries read for hosts don't change it.
                if (read.Formulas is { } found)
                {
                    formulas.AddRange(found);
                    gaps.AddRange(unread.Select(member => (key, name, (string?)$"{msapp}: {member}")));
                    if (sources.Count > 0 && unread.Count == 0 && key is not null)
                    {
                        digests!.TryAdd(key, CanonicalXml.Sha256(string.Join("\n", sources)));
                    }
                }
                else
                {
                    withoutSource.Add(msapp);
                    gaps.Add((key, name, null));
                }
            }
        }

        return (formulas, withoutSource, withoutPackage, gaps, hosts);

        // The app's name from its package's file name, for an app whose metadata gives none.
        static string FileName(string path)
        {
            var file = path[(path.LastIndexOf('/') + 1)..];
            return file.EndsWith("_DocumentUri.msapp", StringComparison.OrdinalIgnoreCase) ? file[..^"_DocumentUri.msapp".Length]
                : file.EndsWith(".msapp", StringComparison.OrdinalIgnoreCase) ? file[..^".msapp".Length] : file;
        }
    }

    /// <summary>
    /// The one place XML text becomes an XDocument: DTDs are prohibited (solutions are untrusted), and nesting deeper than <see cref="MaxXmlDepth"/>
    /// or more nodes than the budget has left are refused first.
    /// </summary>
    /// <exception cref="XmlException">The text is not well-formed XML.</exception>
    /// <exception cref="InvalidDataException">The text is too deep or has too many nodes; the message starts with <paramref name="path"/>.</exception>
    internal static XDocument ParseXml(string text, string path, ReadBudget budget, bool ignoreWhitespace = false)
    {
        ScanXml(text, path, budget);
        using var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, IgnoreWhitespace = ignoreWhitespace });
        return XDocument.Load(reader);
    }

    // XDocument.Load is quadratic in nesting depth and costs memory per node, so a cheap forward-only pass refuses hostile input first.
    private static void ScanXml(string text, string path, ReadBudget budget)
    {
        using var scan = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        while (scan.Read())
        {
            if (scan.Depth > MaxXmlDepth)
            {
                throw new InvalidDataException($"{path}: XML is nested deeper than {MaxXmlDepth} levels.");
            }

            // Attributes are not nodes to Read(), but XDocument.Load keeps each one.
            budget.CountNode(path, 1 + scan.AttributeCount);
        }
    }

    internal static string? Text(XElement e, string child) => Opt(e.Element(child)?.Value.Trim());

    internal static string? ScalarText(XElement parent, string child, string file, string owner, bool required = false)
    {
        var matches = parent.Elements(child).Take(2).ToList();
        if (matches.Count > 1)
        {
            throw new InvalidDataException($"{file}: {owner} has multiple {child} elements.");
        }

        if (matches.Count == 0)
        {
            return required
                ? throw new InvalidDataException($"{file}: {owner} is missing {child}.")
                : null;
        }

        if (matches[0].HasElements)
        {
            throw new InvalidDataException($"{file}: {owner} {child} must be a scalar value.");
        }

        var text = Opt(matches[0].Value.Trim());
        return required && text is null
            ? throw new InvalidDataException($"{file}: {owner} has an empty {child}.")
            : text;
    }

    internal static string? Opt(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;

    internal static string? NormalizeId(string? id) => Opt(id?.Trim().Trim('{', '}').ToLowerInvariant());

    internal static string? NormalizeComponentId(string type, string? id) =>
        type == "29"
            ? Opt(id) is { } raw ? Opt(Flows.FlowDefinition.NormalizeChildId(raw)) : null
            : NormalizeId(id);

    // A `#` after white space starts a YAML comment, which is not part of the kind.
    [GeneratedRegex(@"^kind:(.*?)(?:\s#.*)?\r?$", RegexOptions.Multiline)]
    private static partial Regex TopKind();

    // A topic or child agent node that can reach a table: an `Invoke…` node (a flow, connector, skill or AI model) or an HTTP request, in block or flow style; a match inside a message can only add a note.
    [GeneratedRegex("""(?<![\w.])kind:[ \t]*["']?(Invoke[A-Za-z]*|HttpRequestAction)\b""")]
    private static partial Regex ActionNode();

    [GeneratedRegex(@"^Entities/[^/]+/Entity\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex EntityPath();

    [GeneratedRegex(@"^Other/Relationships/[^/]+\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex RelationshipPath();

    [GeneratedRegex(@"^CanvasApps/[^/]+\.meta\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex CanvasMetaPath();

    [GeneratedRegex(@"^CanvasApps/[^/]+\.msapp$", RegexOptions.IgnoreCase)]
    private static partial Regex MsappPath();

    [GeneratedRegex(@"^AppModules/([^/]+)/AppModule(_managed)?\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex AppModulePath();

    [GeneratedRegex(@"^Roles/[^/]+\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex RolePath();

    // One profile per file (`FieldSecurityProfiles/<name>.xml`), or all of them in `Other/FieldSecurityProfiles.xml` (pac unpack).
    [GeneratedRegex(@"^(FieldSecurityProfiles/[^/]+|Other/FieldSecurityProfiles)\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex FieldSecurityProfilePath();

    [GeneratedRegex(@"^AppModuleSiteMaps/([^/]+)/AppModuleSiteMap(_managed)?\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex SiteMapPath();

    [GeneratedRegex(@"^environmentvariabledefinitions/[^/]+/environmentvariabledefinition\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex EnvVarDefinitionPath();

    [GeneratedRegex(@"^powerpagecomponents/[^/]+/powerpagecomponent\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex PowerPageComponentPath();

    [GeneratedRegex(@"^bots/([^/]+)/bot\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex BotPath();

    [GeneratedRegex(@"^botcomponents/([^/]+)/botcomponent\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex BotComponentPath();

    [GeneratedRegex(@"^Entities/([^/]+)/RibbonDiff\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex RibbonPath();

    [GeneratedRegex(@"^Entities/([^/]+)/FormXml/([^/]+)/([^/]+?)(_managed)?\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex FormXmlPath();

    [GeneratedRegex(@"^Entities/([^/]+)/SavedQueries/([^/]+?)(_managed)?\.xml$", RegexOptions.IgnoreCase)]
    private static partial Regex SavedQueryPath();

    [GeneratedRegex(@"^Other/([^/]+\.xml)$", RegexOptions.IgnoreCase)]
    private static partial Regex OtherXmlPath();

    private static void ReadStructureAndUncompared(
        SolutionFiles files,
        HashSet<string> segmented,
        Dictionary<string, string> paths,
        XElement? customizations,
        string? customizationsPath,
        Dictionary<string, XElement> entityXmlCache,
        HashSet<string> comparedPaths,
        List<SolutionTable> tables,
        List<SolutionForm> forms,
        List<SolutionView> views,
        List<UnreadItem> unread,
        List<UncomparedItem> uncompared,
        List<SolutionForm>? managedForms = null,
        List<SolutionView>? managedViews = null,
        List<UnreadItem>? managedUnread = null)
    {
        var diffBudget = files.DiffBudget ?? new ReadBudget();
        var readDiff = files.ReadDiffText ?? files.ReadText;
        var tableNamesByFolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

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

        XElement LoadDiffRoot(string path, string? expectedRoot = null)
        {
            try
            {
                var doc = ParseXml(readDiff(path), path, diffBudget, ignoreWhitespace: true);
                var root = doc.Root ?? throw new InvalidDataException($"{path}: missing root element.");
                if (expectedRoot is not null && root.Name.LocalName != expectedRoot)
                {
                    throw new InvalidDataException($"{path}: the root element is '{root.Name.LocalName}', not '{expectedRoot}'.");
                }

                return root;
            }
            catch (XmlException e)
            {
                throw new InvalidDataException($"{path}: {e.Message}", e);
            }
        }

        var knownEntityFolders = paths.Values
            .Where(p => EntityPath().IsMatch(p))
            .Select(p => p.Split('/')[1])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Mark structural files in comparedPaths upfront only for tables whose Entity.xml is present;
        // orphaned child files without Entity.xml stay out of comparedPaths so uncompared reports them.
        foreach (var p in paths.Values)
        {
            if (EntityPath().IsMatch(p)
                || (RibbonPath().Match(p) is { Success: true } rm && knownEntityFolders.Contains(rm.Groups[1].Value))
                || (FormXmlPath().Match(p) is { Success: true } fm && knownEntityFolders.Contains(fm.Groups[1].Value))
                || (SavedQueryPath().Match(p) is { Success: true } sm && knownEntityFolders.Contains(sm.Groups[1].Value)))
            {
                comparedPaths.Add(p);
            }
        }

        // Tables without EntityInfo: those declared segmented or with readable forms, views or ribbon become partial (segmented) tables below, whose children diff compares.
        var shells = new List<SolutionTable>();

        // A table declared segmented has no metadata by design, so its absence is not a read failure.
        void MissingEntityInfo(string table)
        {
            if (!segmented.Contains(table))
            {
                unread.Add(new UnreadItem("table", table, "missing-entity-info"));
            }
        }

        // Unpacked Entity.xml + paired RibbonDiff.xml
        foreach (var p in paths.Values.Where(p => EntityPath().IsMatch(p)).Order(StringComparer.Ordinal))
        {
            if (DiscardIfBudgetExceeded())
            {
                break;
            }

            var folderT = p.Split('/')[1];
            XElement? entityEl = null;
            if (!entityXmlCache.TryGetValue(p, out entityEl))
            {
                try
                {
                    entityEl = LoadDiffRoot(p, "Entity");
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
            else if (entityEl.Name.LocalName != "Entity")
            {
                unread.Add(new UnreadItem("table", folderT, "unreadable-xml"));
                entityEl = null;
            }

            var tableName = entityEl is null
                ? folderT
                : Opt((string?)entityEl.Element("EntityInfo")?.Element("entity")?.Attribute("Name"))
                    ?? Opt(entityEl.Element("Name")?.Value)
                    ?? folderT;
            tableNamesByFolder[folderT] = tableName;

            string? ribbonDigest = null;
            if (!diffBudget.Exceeded && paths.TryGetValue($"Entities/{folderT}/RibbonDiff.xml", out var ribbonPath))
            {
                try
                {
                    var ribRoot = LoadDiffRoot(ribbonPath, "RibbonDiffXml");
                    ribbonDigest = CanonicalXml.Sha256(CanonicalXml.CanonicalText(ribRoot));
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

            var infoEntity = entityEl.Element("EntityInfo")?.Element("entity");
            if (infoEntity is null)
            {
                MissingEntityInfo(tableName);
                shells.Add(new SolutionTable(tableName, p, CanonicalXml.TableSettingsDigest(entityEl), ribbonDigest, []) { Partial = true });
                continue;
            }

            var columns = (infoEntity.Element("attributes")?.Elements("attribute") ?? [])
                .Select(StructuralReader.ReadColumn)
                .ToList();
            tables.Add(new SolutionTable(tableName, p, CanonicalXml.TableSettingsDigest(entityEl), ribbonDigest, columns));
        }

        // Inline Entities/Entity (export zip)
        if (!diffBudget.Exceeded)
        {
            foreach (var entityEl in customizations?.Element("Entities")?.Elements("Entity") ?? [])
            {
                var infoEntity = entityEl.Element("EntityInfo")?.Element("entity");
                var tableName = Opt((string?)infoEntity?.Attribute("Name")) ?? Opt(entityEl.Element("Name")?.Value) ?? "unknown";
                var ribbonDigest = entityEl.Element("RibbonDiffXml") is { HasElements: true } rib
                    ? CanonicalXml.Sha256(CanonicalXml.CanonicalText(rib))
                    : null;
                if (infoEntity is null)
                {
                    MissingEntityInfo(tableName);
                    shells.Add(new SolutionTable(tableName, customizationsPath!, CanonicalXml.TableSettingsDigest(entityEl), ribbonDigest, []) { Partial = true });
                }
                else
                {
                    var columns = (infoEntity.Element("attributes")?.Elements("attribute") ?? [])
                        .Select(StructuralReader.ReadColumn)
                        .ToList();
                    tables.Add(new SolutionTable(tableName, customizationsPath!, CanonicalXml.TableSettingsDigest(entityEl), ribbonDigest, columns));
                }

                foreach (var formsEl in entityEl.Element("FormXml")?.Elements("forms") ?? [])
                {
                    var kind = Opt((string?)formsEl.Attribute("type")) ?? "unknown";
                    foreach (var sf in formsEl.Elements("systemform"))
                    {
                        if (NormalizeId(Text(sf, "formid")) is not { } id)
                        {
                            unread.Add(new UnreadItem("form", $"{tableName}/{kind}", "unreadable-xml") { Scope = new(tableName, kind, null) });
                        }
                        else
                        {
                            forms.Add(StructuralReader.ReadForm(id, tableName, kind, sf, customizationsPath!));
                        }
                    }
                }

                foreach (var sq in entityEl.Element("SavedQueries")?.Elements("savedqueries").SelectMany(s => s.Elements("savedquery")) ?? [])
                {
                    if (NormalizeId(Text(sq, "savedqueryid")) is not { } id)
                    {
                        unread.Add(new UnreadItem("view", tableName, "unreadable-xml") { Scope = new(tableName, null, null) });
                    }
                    else
                    {
                        views.Add(new SolutionView(id, tableName, StructuralReader.ViewName(sq, tableName), CanonicalXml.Sha256(CanonicalXml.CanonicalText(sq)), customizationsPath!));
                    }
                }
            }
        }

        // Unpacked FormXml: one file per (table, kind, stem), the unmanaged one unless `preferManaged`; folders without Entity.xml are skipped.
        void ReadFormFiles(bool preferManaged, List<SolutionForm> into, List<UnreadItem> unreadInto, bool track)
        {
            var formFiles = paths.Values
                .Select(p => (Path: p, Match: FormXmlPath().Match(p)))
                .Where(x => x.Match.Success && knownEntityFolders.Contains(x.Match.Groups[1].Value))
                .GroupBy(x => $"{x.Match.Groups[1].Value}/{x.Match.Groups[2].Value}/{x.Match.Groups[3].Value}", StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Chosen: g.OrderBy(x => x.Match.Groups[4].Success != preferManaged).ThenBy(x => x.Path, StringComparer.Ordinal).First(),
                    AllPaths: g.Select(x => x.Path).ToList()))
                .OrderBy(x => x.Chosen.Path, StringComparer.Ordinal);
            foreach (var item in formFiles)
            {
                if (DiscardIfBudgetExceeded())
                {
                    break;
                }

                var chosen = item.Chosen;
                var folderT = chosen.Match.Groups[1].Value;
                var kind = chosen.Match.Groups[2].Value;
                var stem = StructuralReader.IdOrStem(null, chosen.Match.Groups[3].Value);
                var tableName = tableNamesByFolder.GetValueOrDefault(folderT, folderT);
                try
                {
                    var root = LoadDiffRoot(chosen.Path, "forms");
                    var systemForms = root.Elements("systemform").ToList();
                    if (systemForms.Count == 0)
                    {
                        if (track)
                        {
                            item.AllPaths.ForEach(gp => comparedPaths.Remove(gp));
                        }

                        continue;
                    }

                    foreach (var sf in systemForms)
                    {
                        var id = StructuralReader.IdOrStem(Text(sf, "formid"), stem);
                        into.Add(StructuralReader.ReadForm(id, tableName, kind, sf, chosen.Path) with { Stem = stem });
                    }
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unreadInto.Add(new UnreadItem("form", stem, "unreadable-xml") { Scope = new(tableName, kind, stem) });
                }
            }
        }

        // Unpacked SavedQueries: one file per (table, stem), as for forms.
        void ReadViewFiles(bool preferManaged, List<SolutionView> into, List<UnreadItem> unreadInto, bool track)
        {
            var viewFiles = paths.Values
                .Select(p => (Path: p, Match: SavedQueryPath().Match(p)))
                .Where(x => x.Match.Success && knownEntityFolders.Contains(x.Match.Groups[1].Value))
                .GroupBy(x => $"{x.Match.Groups[1].Value}/{x.Match.Groups[2].Value}", StringComparer.OrdinalIgnoreCase)
                .Select(g => (
                    Chosen: g.OrderBy(x => x.Match.Groups[3].Success != preferManaged).ThenBy(x => x.Path, StringComparer.Ordinal).First(),
                    AllPaths: g.Select(x => x.Path).ToList()))
                .OrderBy(x => x.Chosen.Path, StringComparer.Ordinal);
            foreach (var item in viewFiles)
            {
                if (DiscardIfBudgetExceeded())
                {
                    break;
                }

                var chosen = item.Chosen;
                var folderT = chosen.Match.Groups[1].Value;
                var stem = StructuralReader.IdOrStem(null, chosen.Match.Groups[2].Value);
                var tableName = tableNamesByFolder.GetValueOrDefault(folderT, folderT);
                try
                {
                    var root = LoadDiffRoot(chosen.Path, "savedqueries");
                    var savedQueries = root.Elements("savedquery").ToList();
                    if (savedQueries.Count == 0)
                    {
                        if (track)
                        {
                            item.AllPaths.ForEach(gp => comparedPaths.Remove(gp));
                        }

                        continue;
                    }

                    foreach (var sq in savedQueries)
                    {
                        var id = StructuralReader.IdOrStem(Text(sq, "savedqueryid"), stem);
                        into.Add(new SolutionView(id, tableName, StructuralReader.ViewName(sq, tableName), CanonicalXml.Sha256(CanonicalXml.CanonicalText(sq)), chosen.Path) { Stem = stem });
                    }
                }
                catch (InvalidDataException)
                {
                    if (DiscardIfBudgetExceeded())
                    {
                        break;
                    }

                    unreadInto.Add(new UnreadItem("view", stem, "unreadable-xml") { Scope = new(tableName, null, stem) });
                }
            }
        }

        if (!diffBudget.Exceeded)
        {
            ReadFormFiles(false, forms, unread, track: true);
        }

        if (!diffBudget.Exceeded)
        {
            ReadViewFiles(false, views, unread, track: true);
        }

        if (managedForms is not null && !diffBudget.Exceeded)
        {
            ReadFormFiles(true, managedForms, managedUnread!, track: false);
            ReadViewFiles(true, managedViews!, managedUnread!, track: false);
        }

        if (!diffBudget.Exceeded)
        {
            tables.AddRange(StructuralReader.PartialTables(shells, forms, views, segmented));
        }

        // Unpacked Other/<Name>.xml normalization, uncompared customizations elements, then remaining folders/files. Content digests come last,
        // charged to what the diff budget has left without ever marking it exceeded, so they change nothing that was read.
        var handled = new HashSet<string>(comparedPaths, StringComparer.OrdinalIgnoreCase)
        {
            "solution.xml",
            "Other/Solution.xml",
            "customizations.xml",
            "Other/Customizations.xml",
            "[Content_Types].xml",
            "Other/Relationships.xml",
        };

        // An exported zip's web resource content files belong to the `WebResources` element counted above.
        foreach (var file in (customizations?.Element("WebResources")?.Elements("WebResource") ?? []).Select(w => Text(w, "FileName")))
        {
            if (file?.Replace('\\', '/').TrimStart('/') is { } name && paths.TryGetValue(name, out var actual))
            {
                handled.Add(actual);
            }
        }

        var otherRoots = new List<(int Index, XElement Root)>();
        foreach (var p in paths.Values.Where(p => OtherXmlPath().IsMatch(p) && !handled.Contains(p)).Order(StringComparer.Ordinal))
        {
            handled.Add(p);
            if (diffBudget.Exceeded)
            {
                uncompared.Add(new UncomparedItem("file", p, 1));
                continue;
            }

            try
            {
                var docRoot = LoadDiffRoot(p);
                var count = docRoot.Elements().Count();
                if (count >= 1)
                {
                    otherRoots.Add((uncompared.Count, docRoot));
                    uncompared.Add(new UncomparedItem("customizationsElement", docRoot.Name.LocalName, count));
                }
            }
            catch (InvalidDataException)
            {
                _ = DiscardIfBudgetExceeded();
                uncompared.Add(new UncomparedItem("file", p, 1));
            }
        }

        string? HashFile(string path)
        {
            if (diffBudget.Exceeded || diffBudget.Remaining <= 0 || files.OpenRead is not { } open || !paths.TryGetValue(path, out var actual))
            {
                return null;
            }

            try
            {
                return StructuralReader.HashStream(open(actual), diffBudget);
            }
            catch (Exception e) when (e is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // `element:` and the canonical element; a zip's web resources also cover the content file each names.
        string? ElementDigest(XElement elem)
        {
            if (diffBudget.Exceeded)
            {
                return null;
            }

            var lines = new List<string> { CanonicalXml.CanonicalText(elem) };
            if (elem.Name.LocalName.Equals("WebResources", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var name in elem.Elements("WebResource").Select(w => Text(w, "FileName")?.Replace('\\', '/').TrimStart('/')).OfType<string>()
                    .Where(paths.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
                {
                    if (HashFile(name) is not { } h)
                    {
                        return null;
                    }

                    lines.Add($"{name.ToLowerInvariant()}={h}");
                }
            }

            return "element:" + CanonicalXml.Sha256(string.Join("\n", lines));
        }

        foreach (var (index, root) in otherRoots)
        {
            uncompared[index] = uncompared[index] with { ContentDigest = ElementDigest(root) };
        }

        StructuralReader.AddCustomizationsUncompared(customizations, uncompared, ElementDigest);
        StructuralReader.AddFolderAndFileUncompared(paths.Values.Where(p => !handled.Contains(p)), uncompared, HashFile);
    }
}