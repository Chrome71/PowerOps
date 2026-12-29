using System.Text.Json;

namespace PowerOps.Core.Model;

/// <summary>A solution (unpacked folder or exported zip) reduced to what the rules need. Paths in `File` are relative to the solution root, forward slashes.</summary>
public sealed record Solution(
    string UniqueName,
    string Version,
    bool Managed,
    Publisher Publisher,
    IReadOnlyList<RootComponent> RootComponents,
    IReadOnlyList<MissingDependency> MissingDependencies,
    IReadOnlyList<ConnectionReference> ConnectionReferences,
    IReadOnlyList<EnvironmentVariable> EnvironmentVariables,
    IReadOnlyList<Workflow> Workflows,
    IReadOnlyList<string> CanvasAppTexts,
    string ManifestFile = "Other/Solution.xml",
    IReadOnlyList<string>? SourceFolders = null,
    IReadOnlyList<CanvasFormula>? CanvasFormulas = null,
    IReadOnlyList<string>? AgentConnectionReferences = null,
    IReadOnlyList<PowerPageComponent>? PowerPageComponents = null,
    IReadOnlyList<string>? CanvasAppsWithoutSource = null,
    IReadOnlyList<AppModule>? AppModules = null,
    IReadOnlyList<SiteMap>? SiteMaps = null,
    IReadOnlyList<CanvasAppMeta>? CanvasApps = null,
    IReadOnlyList<Agent>? Agents = null,
    IReadOnlyList<Role>? Roles = null)
{
    /// <summary>The formulas of the canvas apps' `.pa.yaml` source: the YAML layout's `Src` folders, and the `Src/*.pa.yaml` inside each `.msapp` of the XML layouts.</summary>
    public IReadOnlyList<CanvasFormula> CanvasFormulas { get; init; } = CanvasFormulas ?? [];

    /// <summary>The connection references that an agent component maps in `Assets/botcomponent_connectionreferenceset.xml`; empty when the solution has none.</summary>
    public IReadOnlyList<string> AgentConnectionReferences { get; init; } = AgentConnectionReferences ?? [];

    /// <summary>The Power Pages components (enhanced data model) of `powerpagecomponents/`; empty when the solution has none.</summary>
    public IReadOnlyList<PowerPageComponent> PowerPageComponents { get; init; } = PowerPageComponents ?? [];

    /// <summary>The paths of the `.msapp` files of the XML layouts that hold no `Src/*.pa.yaml`; empty when every `.msapp` has source.</summary>
    public IReadOnlyList<string> CanvasAppsWithoutSource { get; init; } = CanvasAppsWithoutSource ?? [];

    /// <summary>The canvas apps (name, then the package path) whose metadata names a `CanvasApps/&lt;file&gt;.msapp` the solution doesn't hold, in the layouts that open packages; empty otherwise (M96).</summary>
    public IReadOnlyList<(string Name, string Path)> CanvasAppsWithoutPackage { get; init; } = [];

    /// <summary>The metadata names of apps with missing packages, as keyed by diff.</summary>
    internal IReadOnlyList<string> CanvasAppsWithoutPackageKeys { get; init; } = [];

    /// <summary>Names read from YAML metadata. That layout does not populate the full XML CanvasApps inventory.</summary>
    internal IReadOnlyList<string> YamlCanvasAppNames { get; init; } = [];

    /// <summary>Other missing or unrecognized canvas source. A null file means the package is already in CanvasAppsWithoutSource.</summary>
    internal IReadOnlyList<(string? Key, string Name, string? File)> CanvasSourceGaps { get; init; } = [];

    /// <summary>Declared paths in YAML <c>solutioncomponents.yml</c> that match zero files on disk (which <c>pac solution pack</c> silently drops).</summary>
    public IReadOnlyList<string> MissingComponentPaths { get; init; } = [];

    /// <summary>The model-driven app modules of `AppModules/` or the `customizations.xml` `AppModules` element; empty when the solution has none.</summary>
    public IReadOnlyList<AppModule> AppModules { get; init; } = AppModules ?? [];

    /// <summary>The site maps of `AppModuleSiteMaps/` or the `customizations.xml` `AppModuleSiteMaps` element; empty when the solution has none.</summary>
    public IReadOnlyList<SiteMap> SiteMaps { get; init; } = SiteMaps ?? [];

    /// <summary>The canvas apps whose metadata names them (`CanvasApps/*.meta.xml` or the `customizations.xml` `CanvasApp` elements); empty when the solution has none.</summary>
    public IReadOnlyList<CanvasAppMeta> CanvasApps { get; init; } = CanvasApps ?? [];

    /// <summary>The Copilot Studio agents of `bots/&lt;folder&gt;/bot.xml`, in path order; empty when the solution has none.</summary>
    public IReadOnlyList<Agent> Agents { get; init; } = Agents ?? [];

    /// <summary>The security roles of `Roles/*.xml` or the `customizations.xml` `Roles` element; empty when the solution has none.</summary>
    public IReadOnlyList<Role> Roles { get; init; } = Roles ?? [];

    // Keep conflicting source definitions for conformance. Existing readers expose one role per ID.
    internal IReadOnlyList<Role> DuplicateRoles { get; init; } = [];

    /// <summary>The navigation properties of the exported one-to-many relationships, in read order; empty when the solution has none (M79).</summary>
    public IReadOnlyList<NavigationProperty> NavigationProperties { get; init; } = [];

    /// <summary>Each table's `EntitySetName` mapped to its table `Name`, ignoring case; read only for a solution that holds a security role (PO034), else empty.</summary>
    public IReadOnlyDictionary<string, string> EntitySets { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>True when loaded with <c>LoadContext.IncludeStructure = true</c> (or constructed directly in tests); false when diff-only structural loading was skipped.</summary>
    public bool StructureLoaded { get; init; } = true;

    /// <summary>Tables read for structural diff when <see cref="StructureLoaded"/> is true; empty otherwise.</summary>
    public IReadOnlyList<SolutionTable> Tables { get; init; } = [];

    /// <summary>Relationships of `Other/Relationships/*.xml`, `customizations.xml`, or YAML `entityrelationships/`.</summary>
    public IReadOnlyList<SolutionRelationship> Relationships { get; init; } = [];

    /// <summary>Model-driven forms read for structural diff when <see cref="StructureLoaded"/> is true; empty otherwise.</summary>
    public IReadOnlyList<SolutionForm> Forms { get; init; } = [];

    /// <summary>Saved views read for structural diff when <see cref="StructureLoaded"/> is true; empty otherwise.</summary>
    public IReadOnlyList<SolutionView> Views { get; init; } = [];

    /// <summary>Canonical SHA-256 digests of YAML `&lt;name&gt;_DocumentUri/Src/*.pa.yaml` canvas source trees (excluding `*_EditorState.pa.yaml`), keyed ignoring case by `&lt;CanvasApp&gt;/&lt;Name&gt;`.</summary>
    public IReadOnlyDictionary<string, string> CanvasSourceDigests { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Per-solution structural read failures recorded during opt-in diff loading; empty when <see cref="StructureLoaded"/> is false.</summary>
    public IReadOnlyList<UnreadItem> Unread { get; init; } = [];

    /// <summary>Per-solution uncompared elements, folders, or files recorded during opt-in diff loading; empty when <see cref="StructureLoaded"/> is false.</summary>
    public IReadOnlyList<UncomparedItem> Uncompared { get; init; } = [];

    /// <summary>True when the manifest's `Managed` is `2`: a folder unpacked with `--packagetype Both`, holding the unmanaged files and their `_managed` siblings. <see cref="Managed"/> is false then.</summary>
    public bool Both { get; init; }

    /// <summary>The structural sets read from the `_managed` files (the unmanaged file where a component has none), for a diff against a managed solution; null unless the folder holds `_managed` siblings and structure was loaded.</summary>
    public ManagedVariant? ManagedVariant { get; init; }

    /// <summary>The diffed component kinds this solution's layout does not read (`role`, `appModule` and `agent` for the YAML layout), so an empty list of them means "not read", not "none".</summary>
    public IReadOnlyList<string> UnreadFamilies { get; init; } = [];

    /// <summary>
    /// The tables of `Entities/*/Entity.xml` (ordinal path order) then the customizations file's `Entities/Entity`, or of the YAML layout's `entities/*/entity.yml`;
    /// an `Entity` without an `EntityInfo/entity` element gives none. Empty when the solution has none (C1).
    /// </summary>
    public IReadOnlyList<TableInfo> TableDetails { get; init; } = [];

    /// <summary>
    /// The field (column) security profiles of `FieldSecurityProfiles/*.xml`, `Other/FieldSecurityProfiles.xml` and the customizations file's `FieldSecurityProfiles` element,
    /// or of the YAML layout's `fieldsecurityprofiles/`, read once per normalized id from the first file that holds it; empty when the solution has none (C1).
    /// </summary>
    public IReadOnlyList<FieldSecurityProfile> FieldSecurityProfiles { get; init; } = [];

    /// <summary>
    /// The hosts named by the `Properties.json` and `References/DataSources.json` of each canvas app package (an `.msapp`, or the YAML layout's unpacked `&lt;name&gt;_DocumentUri/` folder),
    /// distinct and sorted ordinal by app, package, entry, host and property; empty when no package names one (C1).
    /// </summary>
    public IReadOnlyList<CanvasPackageHost> CanvasPackageHosts { get; init; } = [];
}

/// <summary>The managed flavour of a Both folder's structural sets; `Unread` replaces the form and view items of <see cref="Solution.Unread"/> when it is used.</summary>
public sealed record ManagedVariant(
    IReadOnlyList<SolutionForm> Forms,
    IReadOnlyList<SolutionView> Views,
    IReadOnlyList<AppModule> AppModules,
    IReadOnlyList<SiteMap> SiteMaps,
    IReadOnlyList<Role> Roles,
    IReadOnlyList<UnreadItem> Unread);

/// <summary>
/// One privilege of a security role: `Name` is the trimmed `name` of its `RolePrivilege` element, `Level` the trimmed `level` (`Basic`, `Local`, `Deep` or `Global` in exports),
/// null when the attribute is missing or empty. The level is kept as written; <c>SecurityRoles.Depth</c> reads it.
/// </summary>
public sealed record RolePrivilege(string Name, string? Level);

/// <summary>
/// A column of a table: `Name` is its `LogicalName` (else its `Name` element, else the lowercased `PhysicalName` attribute), as field security profiles name it.
/// `IsSecured` and `IsAuditEnabled` are true for `1` or `true`, false for `0` or `false` (ignoring case), and null when the element is missing or holds anything else.
/// </summary>
public sealed record ColumnInfo(string Name, bool? IsSecured, bool? IsAuditEnabled)
{
    /// <summary>The `PhysicalName` attribute of its `attribute` element (the schema name), null when missing or empty.</summary>
    public string? PhysicalName { get; init; }
}

/// <summary>
/// A table: `Name` is the `Name` attribute of its `EntityInfo/entity` element (else the `Entity/Name` text), `EntitySetName` its `EntitySetName`, null when missing.
/// `IsAuditEnabled` is the table's own `IsAuditEnabled` (read as <see cref="ColumnInfo"/> reads it). `Columns` are its `attributes/attribute` elements in file order
/// (then, in the YAML layout, its `attributes/*.yml` files in ordinal path order); an attribute with no name is skipped. `Columns` is null when the export omits them
/// (no `attributes` element, and in the YAML layout no `attributes: []` key and no `attributes/` folder either), so a partial export is not read as a table with no columns;
/// it is empty when an `attributes` element (or `attributes: []`, or the folder) is there but names no column. `File` is the file that holds the table.
/// </summary>
public sealed record TableInfo(string Name, string? EntitySetName, bool? IsAuditEnabled, IReadOnlyList<ColumnInfo>? Columns, string File);

/// <summary>
/// One column permission of a field security profile, from a `FieldPermission` (child elements, as exports write it) or a `Permission` (attributes) element.
/// `EntityName` and `AttributeName` are trimmed ("" when missing). `CanRead`, `CanCreate` and `CanUpdate` are the platform's values: 4 allowed, 0 not allowed
/// (`Allowed` and `NotAllowed` are read as 4 and 0), another integer as written, and null when missing or not an integer.
/// </summary>
public sealed record FieldPermission(string EntityName, string AttributeName, int? CanRead, int? CanCreate, int? CanUpdate)
{
    /// <summary>The `CanReadUnmasked` value, read as <see cref="CanRead"/> is; null when missing.</summary>
    public int? CanReadUnmasked { get; init; }

    /// <summary>True when the value is 4 (allowed), false when 0 (not allowed), null otherwise.</summary>
    public static bool? Allowed(int? value) => value switch { 4 => true, 0 => false, _ => null };
}

/// <summary>A field security profile: `Id` is its normalized `fieldsecurityprofileid`, `Name` its trimmed `name`, `Permissions` its column permissions in file order.</summary>
public sealed record FieldSecurityProfile(string Id, string Name, IReadOnlyList<FieldPermission> Permissions, string File);

/// <summary>
/// One trigger of a cloud flow's `properties.definition.triggers`: `Name` is its key; `Type` and `Kind` its `type` and `kind`; `OperationId` its `inputs.host.operationId`.
/// `EntityName`, `Message` and `Scope` are the Dataverse `inputs.parameters` `subscriptionRequest/entityname`, `subscriptionRequest/message` and `subscriptionRequest/scope`
/// (an integer or a string holding one; scope 1 User, 2 Business Unit, 3 Parent: Child Business Unit, 4 Organization). Each is null when absent or of another type.
/// </summary>
public sealed record FlowTriggerInfo(string Name, string? Type, string? Kind, string? OperationId, string? EntityName, int? Message, int? Scope);

/// <summary>
/// One entry of a cloud flow's `properties.connectionReferences`: `Key` is its key, `ApiName` its `api.name`, `ConnectionReferenceLogicalName` its `connection.connectionReferenceLogicalName`
/// (a solution-aware connection reference). `DirectConnectionName` is the connection it names directly, which is bound to its maker: `connection.connectionName`, else `connection.name`,
/// else a top-level `connectionName`, and null when the entry names a connection reference. `RuntimeSource` is its `runtimeSource`. Each is null when absent or not text.
/// </summary>
public sealed record FlowConnectionBinding(string Key, string? ApiName, string? ConnectionReferenceLogicalName, string? DirectConnectionName, string? RuntimeSource);

/// <summary>
/// A host named in a canvas app package: `App` is the app's name (as <see cref="CanvasFormula.App"/>), `PackageFile` the `.msapp` path (or the YAML layout's `_DocumentUri` folder),
/// `Entry` the entry that names it (`Properties.json` or `References/DataSources.json`, as the package spells it), `Host` the lowercased host name (no scheme, port, path, query or credentials)
/// and `Property` the JSON path of the value, its keys and array indexes joined by `/` (a key that holds JSON text continues into it).
/// </summary>
public sealed record CanvasPackageHost(string App, string PackageFile, string Entry, string Host, string Property);

/// <summary>
/// One navigation property of one exported one-to-many relationship (a relationship read twice gives its rows twice). `Table` is the table it belongs to, as the relationship names it;
/// `EntitySet` is that table's `EntitySetName` from the solution's tables (ignoring case), null when the solution doesn't hold the table.
/// </summary>
public sealed record NavigationProperty(string Name, string Table, string? EntitySet);

public sealed record Publisher(string UniqueName, string Prefix);

/// <summary>`Behavior` is the integer in `@behavior` (0 include subcomponents, 1 do not, 2 metadata only), null when absent or not an integer.</summary>
public sealed record RootComponent(string Type, string? SchemaName, string? Id, int? Behavior = null);

public sealed record DependencyNode(string Type, string? SchemaName, string? Id, string? DisplayName, string? Solution)
{
    /// <summary>The `parentSchemaName` of a subcomponent (such as a column's table), null when absent.</summary>
    public string? Parent { get; init; }
}

public sealed record MissingDependency(DependencyNode Required, DependencyNode Dependent);

public sealed record ConnectionReference(string LogicalName, string? ConnectorId, string File);

public sealed record EnvironmentVariable(
    string SchemaName,
    string? Type,
    bool IsRequired,
    string? DefaultValue,
    string? CurrentValue,
    string File,
    string? ValuesFile = null);

/// <summary>One Power Fx formula (a property value starting with `=`) of a canvas app; `Control` is the app, screen, component or control that holds it, and `Container` the App, screen or component definition it sits in (null when not known).</summary>
public sealed record CanvasFormula(string App, string Control, string Property, string Formula, string File, string? Container = null)
{
    /// <summary>The `Src/*.pa.yaml` entry of an `.msapp` the formula was read from; null for a formula read from a file of its own.</summary>
    internal string? Member { get; init; }

    /// <summary>The `/`-separated names from <see cref="Container"/> down to <see cref="Control"/> (a `/` or `%` in a name escaped as `%2F` or `%25`); null when not known.</summary>
    internal string? ControlPath { get; init; }
}

/// <summary>
/// `PrimaryEntity` is the `PrimaryEntity` text, null when missing, empty or `none` (cloud flows export `none`); a business rule (category 2) acts on that table (M74).
/// `ModernFlowType` is the `ModernFlowType` integer (0 a Power Automate flow, 1 a Copilot Studio agent flow, 2 a Microsoft 365 Copilot agent flow), null when absent; non-integer values throw InvalidDataException.
/// </summary>
public sealed record Workflow(string Id, string Name, int? Category, int? StateCode, string File, string? ClientData, string? PrimaryEntity = null, int? ModernFlowType = null)
{
    /// <summary>The triggers of a cloud flow (category 5) whose `ClientData` is a JSON object, in definition order; empty otherwise, or when the JSON is malformed (C1).</summary>
    public IReadOnlyList<FlowTriggerInfo> Triggers { get; init; } = [];

    /// <summary>
    /// The `properties.connectionReferences` entries of a cloud flow (category 5) whose `ClientData` is a JSON object, in definition order; empty otherwise, or when the JSON is malformed (C1).
    /// The workflows that name one definition file hold the same read-only lists, read once.
    /// </summary>
    public IReadOnlyList<FlowConnectionBinding> ConnectionBindings { get; init; } = [];
}

/// <summary>One Power Pages component: `Id` is normalized, `Active` is true unless `statecode` is other than 0, and `Content` is the component's `content` JSON object (empty when it has none).</summary>
public sealed record PowerPageComponent(string Id, int Type, string Name, string? SiteId, bool Active, JsonElement Content, string File);

/// <summary>A model-driven app: `SiteMaps` are the `schemaName`s of its type-62 components, `Pages` the names of its `appelements` custom pages.</summary>
public sealed record AppModule(string UniqueName, IReadOnlyList<string> SiteMaps, IReadOnlyList<string> Pages, string File)
{
    /// <summary>The normalized ids of the roles in its `AppModuleRoleMaps` (role template ids or role ids), empty ones skipped; empty when it has no role map.</summary>
    public IReadOnlyList<string> Roles { get; init; } = [];

    internal bool MissingRoleId { get; init; }

    /// <summary>The `schemaName`s of its type-1 (table) components, empty ones skipped; read by PO034, not compared by diff (its digests cover them).</summary>
    public IReadOnlyList<string> Tables { get; init; } = [];

    /// <summary>Canonical SHA-256 digest of app-module settings excluding `SiteMaps`, `Pages`, and `Roles`.</summary>
    public string SettingsDigest { get; init; } = "";

    /// <summary>Canonical SHA-256 digest covering sorted `SiteMaps`, `Pages`, `Roles`, and <see cref="SettingsDigest"/>.</summary>
    public string Digest { get; init; } = "";
}

/// <summary>A security role: `Id` is normalized, `Name` trimmed, `Privileges` the trimmed names of its `RolePrivilege` elements in file order, null when the role has no `RolePrivileges` element. `File` is its `Roles/&lt;name&gt;.xml` or the `customizations.xml`.</summary>
public sealed record Role(string Id, string Name, IReadOnlyList<string>? Privileges, string File)
{
    /// <summary>The same `RolePrivilege` elements as <see cref="Privileges"/>, in the same order, each with its depth `level`; null exactly when <see cref="Privileges"/> is (C1).</summary>
    public IReadOnlyList<RolePrivilege>? PrivilegeDetails { get; init; }

    /// <summary>Ordered `(Name, Level)` pairs of `RolePrivilege` elements (preserving duplicates for diff key rejection; absent levels map to `"(none)"`).</summary>
    public IReadOnlyList<(string Name, string Level)> PrivilegeLevels { get; init; } = [];

    /// <summary>Canonical SHA-256 digest of role settings excluding `RolePrivileges` and `@name`.</summary>
    public string SettingsDigest { get; init; } = "";

    /// <summary>Canonical SHA-256 digest of role settings excluding `RolePrivileges` (retaining `@name`).</summary>
    public string BodyDigest { get; init; } = "";
}

public sealed record SolutionTable(string Name, string File, string SettingsDigest, string? RibbonDigest, IReadOnlyList<SolutionColumn> Columns)
{
    /// <summary>True for a segmented table: its `Entity` has no `EntityInfo` (so no settings or columns) but readable forms, views or ribbon, which diff still compares.</summary>
    public bool Partial { get; init; }
}

public sealed record SolutionColumn(string LogicalName, string? Type, string? RequiredLevel, string SettingsDigest, string Digest);

public sealed record SolutionRelationship(string Name, string? Type, string? Referencing, string? Referenced, string SettingsDigest, string Digest, string File);

public sealed record SolutionForm(string Id, string Table, string Kind, string Digest, string File)
{
    /// <summary>The file stem (or YAML folder) the form was read from, without `_managed`; null for a form inline in `customizations.xml`.</summary>
    internal string? Stem { get; init; }

    /// <summary>The digest of the form with every `label` element's `description` removed; null when not computed.</summary>
    internal string? StructureDigest { get; init; }

    /// <summary>Each `label` element's `description` ("" when absent), in document order; null when not computed.</summary>
    internal IReadOnlyList<string>? LabelDescriptions { get; init; }
}

public sealed record SolutionView(string Id, string Table, string? Name, string Digest, string File)
{
    /// <summary>The file stem (or YAML folder) the view was read from, without `_managed`; null for a view inline in `customizations.xml`.</summary>
    internal string? Stem { get; init; }
}

public sealed record UnreadItem(string Kind, string Key, string Reason)
{
    /// <summary>Where an unreadable form or view sat, so diff can hold back the counterpart it may be; never serialized.</summary>
    internal UnreadScope? Scope { get; init; }
}

/// <summary>The table, form kind (null for a view) and file stem (null when inline) of an unreadable form or view.</summary>
internal sealed record UnreadScope(string? Table, string? Kind, string? FileStem);

public sealed record UncomparedItem(string Kind, string Source, int Count)
{
    /// <summary>A digest of the item's content, prefixed with how it was computed, so diff can tell two versions apart; null when not computed (over the read budget or unreadable). Not part of equality.</summary>
    internal string? ContentDigest { get; init; }

    public bool Equals(UncomparedItem? other) => other is not null && (Kind, Source, Count) == (other.Kind, other.Source, other.Count);

    public override int GetHashCode() => HashCode.Combine(Kind, Source, Count);
}

/// <summary>A site map: `Pages` are the `Page` targets of its `SubArea`s, `GenPageIds` the normalized `GenPageId` targets (generative pages).</summary>
public sealed record SiteMap(string UniqueName, IReadOnlyList<string> Pages, IReadOnlyList<string> GenPageIds, string File)
{
    /// <summary>The `Entity` targets of its `SubArea`s, empty ones skipped; read by PO034.</summary>
    public IReadOnlyList<string> Tables { get; init; } = [];
}

/// <summary>
/// A canvas app named by its metadata (`File` is that metadata's path): `Type` is `CanvasAppType` (null when absent or not an integer; 2 is a custom page, 4 a code app),
/// `Connections` maps each `ConnectionReferences` key to its connector id ("" when it has none) and is null when that text is not a JSON object.
/// `Tables` and `Connectors` are the logical names that the type-1 and type-372 entries of `CdsDependencies` name, distinct ignoring case; `OtherTypes` are the distinct component types of its other entries (not 1, 372 or 29), in the order read. All three are null when that text is missing or not in the shape the reader knows.
/// </summary>
public sealed record CanvasAppMeta(string Name, int? Type, IReadOnlyDictionary<string, string>? Connections, string File, IReadOnlyList<string>? Tables, IReadOnlyList<string>? Connectors, IReadOnlyList<int>? OtherTypes);

/// <summary>
/// A Copilot Studio agent. `File` is its `bot.xml`. `AuthenticationMode` is the integer in `authenticationmode` (1 is None), null when missing or not an integer.
/// `Configuration` is null when `configuration.json` is missing or not a JSON object. `Instructions` is the text of the `instructions` key of the agent's one Custom GPT component ("" when the key is missing),
/// null when the agent has several of them or the value is not text; `InstructionsFile` is that component's `data`. An agent with no Custom GPT component takes the text of `configuration.json`'s `agentSettings.instructions.segments` instead (M51), with `InstructionsFile` that file and `InstructionsFromConfiguration` true.
/// `Tools` are its `TaskDialog` and `McpTool` components, in path order.
/// `UnreadFiles` are the `data` paths of its type-9 components that may be tools but whose YAML keys can't be mapped, in ordinal order.
/// `OtherComponents` are its type-9 components of a kind the reader doesn't read, in ordinal order of their file.
/// </summary>
public sealed record Agent(string SchemaName, string File, int? AuthenticationMode, AgentConfiguration? Configuration, string? Instructions, string? InstructionsFile, IReadOnlyList<AgentTool> Tools, IReadOnlyList<string>? UnreadFiles = null)
{
    /// <summary>The `data` paths of type-9 components that mention `TaskDialog` but whose YAML keys can't be mapped, in ordinal order, so the tool they may hold isn't read.</summary>
    public IReadOnlyList<string> UnreadFiles { get; init; } = UnreadFiles ?? [];

    /// <summary>The type-9 components whose top-level kind is not `TaskDialog`, `AdaptiveDialog` (a topic) or `AgentDialog` (a child agent), such as the new authoring UI's `McpTool`, in ordinal order of their file, so a tool they may hold isn't read (M50).</summary>
    public IReadOnlyList<AgentComponent> OtherComponents { get; init; } = [];

    /// <summary>The type-9 topics (`AdaptiveDialog`) and child agents (`AgentDialog`) with a line `kind: Invoke…` or `kind: HttpRequestAction`, in ordinal order of their file; `Kind` is the first such node kind. Such a node can reach a table, and the reader doesn't parse topics (M74).</summary>
    public IReadOnlyList<AgentComponent> ActionDialogs { get; init; } = [];

    /// <summary>The Work IQ workloads (type-9 `IQCapability` components) in ordinal order of their file (M51).</summary>
    public IReadOnlyList<AgentCapability> Capabilities { get; init; } = [];

    /// <summary>True when `Instructions` come from `configuration.json`; only the rules read it, because they read a Custom GPT component's instructions (M51).</summary>
    public bool InstructionsFromConfiguration { get; init; }

    /// <summary>True when the instructions come from a Custom GPT component and `configuration.json` has instructions that can't be read or that differ from them, ignoring `\r\n` and trailing line breaks (M51).</summary>
    public bool InstructionsConflict { get; init; }

    /// <summary>The components diff does not compare: type-9 topics and child agents (`Kind` is their kind) and components of another type such as knowledge (`Kind` is `componenttype &lt;n&gt;`), in ordinal order of their file.</summary>
    public IReadOnlyList<AgentComponent> UncomparedComponents { get; init; } = [];
}

/// <summary>A Work IQ workload: a type-9 `IQCapability` component with its `capability` and `access` (M51). `File` is its `data`.</summary>
public sealed record AgentCapability(string SchemaName, string Capability, string Access, string File);

/// <summary>A type-9 agent component the reader doesn't read: `Kind` is its top-level `kind` (null when it has none), `File` its `data`.</summary>
public sealed record AgentComponent(string? Kind, string File);

/// <summary>
/// What an agent's `configuration.json` says: the `$kind` of its `recognizer` (null when there is no `recognizer`, "" when it names no string kind), and `settings.GenerativeActionsEnabled` (null when absent or not a boolean).
/// `Instructions` is the joined `value`s of `agentSettings.instructions.segments` when all are `StaticSegment` items with text; `InstructionsUnread` is true when `agentSettings` has an `instructions` key in any other shape (M51).
/// </summary>
public sealed record AgentConfiguration(string? Recognizer, bool? GenerativeOrchestration, string? Instructions = null, bool InstructionsUnread = false);

/// <summary>
/// An agent tool (a type-9 component whose `data` has `kind: TaskDialog` or `kind: McpTool`; `File` is that `data`): `Action` is `action.kind`, `Mcp` is true for `ModelContextProtocolMetadata` operation details, and `Mode` is `action.connectionProperties.mode`.
/// An `McpTool` (`Kind`) has no `action`: `Mcp` is true, `Mode` is its `authMode`, and `ConnectionReference` and `OperationId` are its top-level keys of those names (M51); a `TaskDialog` leaves them null.
/// `Table` and `FlowId` are set for a `TaskDialog` only (M74). `Table` is null when no item of the tool's top-level `inputs` has `propertyName: entityName`.
/// `FlowId` is the normalized `action.flowId`, null when missing.
/// </summary>
public sealed record AgentTool(string SchemaName, string? Action, bool Mcp, string? Mode, string File, string? ConnectionReference = null, string? OperationId = null, string Kind = "TaskDialog", ToolTable? Table = null, string? FlowId = null);

/// <summary>The table a Dataverse tool names: `EntitySet` is the literal `entityName` of a `ManualTaskInput` (null for a formula, a mapping, an `AutomaticTaskInput` or no value); `Name` is the `Name` of the solution's table whose `EntitySetName` equals it ignoring case, null when none does.</summary>
public sealed record ToolTable(string? EntitySet, string? Name);