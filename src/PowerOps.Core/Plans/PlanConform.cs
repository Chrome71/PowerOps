using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;

using PowerOps.Core.Flows;
using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Core.Rules;
using PowerOps.Core.Settings;

namespace PowerOps.Core.Plans;

public sealed record ConformFinding(string Id, string Severity, string Category, string Subject, string Expected, string Observed, string Locator, string Message);
public sealed record UncheckedContract(string Subject, string Locator, string Reason);
public sealed record ConformResult(int SchemaVersion, bool PlanTampered, string Status, ConformFinding[] Findings, UncheckedContract[] NotChecked);

public sealed partial class PlanConform
{
    private readonly List<ConformFinding> findings = [];
    private readonly List<UncheckedContract> uncheckedItems = [];
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    // An existing report target can be one of the implicitly named inputs, including
    // through a linked parent directory. SafeWrite performs the actual identity check.
    public static IEnumerable<string> OutputCandidates(string destination, string solution, string? flowTests)
    {
        if (!File.Exists(destination)) yield break;
        var name = Path.GetFileName(destination);
        var root = Directory.Exists(solution) ? solution : YamlReader.IsSolutionYml(solution) ? YamlReader.RootFolder(solution) : null;
        if (root != null)
        {
            foreach (var file in new ReadBudget().LimitFiles(SolutionDiscovery.EnumerateFiles(root), root))
                if (Names.Equals(name, Path.GetFileName(file))) yield return file;
        }
        if (name.EndsWith(".flowtest.json", StringComparison.OrdinalIgnoreCase) && Directory.Exists(flowTests))
            foreach (var file in FlowTestFiles.Find(flowTests))
                if (Names.Equals(name, Path.GetFileName(file))) yield return file;
    }

    public static ConformResult Evaluate(PlanDocument doc, Solution solution, string? settingsJson = null, string? flowTests = null, bool requireSignedOff = false) =>
        Evaluate(doc, () => solution, () => settingsJson, flowTests, requireSignedOff);

    // Loading is deferred so no solution or settings read can mask a tampered plan.
    public static ConformResult Evaluate(PlanDocument doc, Func<Solution> load, Func<string?> settings, string? flowTests, bool requireSignedOff, IReadOnlyList<string>? skippedLinks = null)
    {
        var check = new PlanConform();
        var tampered = doc.Tampered;
        if (tampered)
            check.Add("C001", "plan-tamper", "plan.md", doc.Header?.SignedOffHash ?? "recorded signature", doc.BodyHash!, "plan.md");
        if (requireSignedOff && (doc.ContractError != null || doc.Header is not { Status: "signed-off" or "implementing" or "done", Review: "done" or "skipped" } h || PlanChecker.SignOffFault(h, doc.BodyHash) != null))
            check.Add("C002", "not-signed-off", "plan.md", "valid signed-off body", "no valid sign-off", "plan.md");
        if (doc.Header == null || doc.ContractError != null)
            check.Add("C003", "invalid-plan", "plan.md", "valid plan and contract", doc.Error ?? doc.ContractError!, "plan.md");

        if (!tampered && doc.Header != null && doc.ContractError == null)
        {
            var solution = load();
            var json = settings();
            var variables = json == null ? null : Settings(solution, json);
            if (flowTests != null && !Directory.Exists(flowTests)) throw new DirectoryNotFoundException($"flow test directory not found: {flowTests}");
            if (doc.Contract == null) check.Unknown("plan.md", "plan.md", "No powerops-contract block.");
            else
            {
                if (!HasRequirements(doc.Contract))
                    check.Unknown("plan.md", "plan.md", "The contract has no requirements to compare with the solution.");
                else
                    check.Components(doc.Contract, solution, variables, flowTests);
                foreach (var link in skippedLinks ?? []) check.Unknown("solution", link, "The reader skipped a symbolic link.");
            }
        }
        return new(Output.JsonOutput.SchemaVersion, tampered, check.findings.Count > 0 ? "non-conforming" : check.uncheckedItems.Count > 0 ? "incomplete" : "conforms",
            [.. check.findings.Distinct().OrderBy(f => f.Id, StringComparer.Ordinal).ThenBy(f => f.Subject, StringComparer.Ordinal).ThenBy(f => f.Locator, StringComparer.Ordinal)
                .ThenBy(f => f.Expected, StringComparer.Ordinal).ThenBy(f => f.Observed, StringComparer.Ordinal)],
            [.. check.uncheckedItems.Distinct().OrderBy(n => n.Subject, StringComparer.Ordinal).ThenBy(n => n.Locator, StringComparer.Ordinal).ThenBy(n => n.Reason, StringComparer.Ordinal)]);
    }

    private void Unknown(string subject, string locator, string reason) => uncheckedItems.Add(new(subject, locator, reason));

    private void Add(string id, string category, string subject, string expected, string observed, string locator, string severity = "High") =>
        findings.Add(new(id, severity, category, subject, expected, observed, locator, $"{subject}: expected {expected}, observed {observed}."));

    // A draft starts with only a schema version. An empty list is meaningful if
    // the plan forbids extras. Optional variables without a vault rule impose no check.
    private static bool HasRequirements(PlanContract c) =>
        c.Solution is { UniqueName: not null } or { Version: not null } or { AllowExtraFlows: false } or { AllowExtraRoles: false }
        || c.Tables is { Length: > 0 } || c.Roles is { Length: > 0 } || c.Apps is { Length: > 0 }
        || c.Flows is { Length: > 0 } || c.CanvasApps is { Length: > 0 } || c.FlowTests is { Length: > 0 }
        || c.EnvironmentVariables?.Any(v => v.Required != false || v.VaultOnly == true) == true;

    private void Components(PlanContract c, Solution s, Dictionary<string, JsonElement>? settings, string? flowTests)
    {
        foreach (var (expected, actual, category) in new[] { (c.Solution?.UniqueName, s.UniqueName, "solution-name"), (c.Solution?.Version, s.Version, "solution-version") })
        {
            if (expected == null) continue;
            if (string.IsNullOrEmpty(actual)) Unknown(category, s.ManifestFile, "Manifest field unavailable.");
            else if (!Names.Equals(expected, actual)) Add("C010", category, category, expected, actual, s.ManifestFile);
        }
        foreach (var table in c.Tables ?? []) Table(table, s);
        if (c.Roles is { Length: > 0 } || c.Apps is { Length: > 0 } || c.Solution?.AllowExtraRoles == false)
        {
            var roles = new RoleIndex(s);
            foreach (var role in c.Roles ?? []) Role(role, s, roles);
            if (c.Solution?.AllowExtraRoles == false)
            {
                var names = new HashSet<string>((c.Roles ?? []).Select(r => r.Name), Names);
                foreach (var extra in s.Roles.Where(r => !names.Contains(r.Name)))
                {
                    if (roles.AmbiguousId(RoleId(extra.Id))) Unknown(extra.Name, extra.File, "Missing or ambiguous role ID.");
                    else Add("C023", "extra-role", extra.Name, "only contracted roles", extra.Name, extra.File);
                }
            }

            foreach (var app in c.Apps ?? []) App(app, s, roles);
        }

        var flows = s.Workflows.Where(f => f.Category == 5).ToList();
        foreach (var flow in c.Flows ?? [])
        {
            var matches = flows.Where(f => Names.Equals(f.Name, flow.Name)).ToList();
            if (matches.Count == 0) Add("C040", "missing-flow", flow.Name, "present", "missing", s.ManifestFile);
            foreach (var match in matches) Flow(flow, match, s);
        }
        if (c.Solution?.AllowExtraFlows == false)
        {
            foreach (var gap in ComponentCoverage.Gaps(s).Where(g => g.Component == "workflow" && g.Part is "metadata" or "category"))
                Unknown(gap.Key, gap.Source, $"Workflow {gap.Part} unavailable; cannot confirm no extra cloud flows.");
            foreach (var extra in flows.Where(f => !(c.Flows ?? []).Any(e => Names.Equals(e.Name, f.Name))))
                Add("C041", "extra-flow", extra.Name, "only contracted flows", extra.Name, extra.File);
        }
        if (c.CanvasApps is { Length: > 0 })
        {
            var packageNames = CanvasPackageNames(s);
            foreach (var canvas in c.CanvasApps) Canvas(canvas, s, packageNames);
        }
        foreach (var variable in c.EnvironmentVariables ?? []) Variable(variable, s, settings);
        if (c.FlowTests is { Length: > 0 }) Tests(c.FlowTests, flowTests, flows);
    }

    private void Table(TableContract spec, Solution solution)
    {
        var tables = solution.TableDetails.Where(t => Names.Equals(t.Name, spec.LogicalName)).ToList();
        if (tables.Count == 0) Add("C011", "missing-table", spec.LogicalName, "present", "missing", solution.ManifestFile);
        foreach (var t in tables)
        {
            if (spec.Columns.Any(c => c.Audited == true))
            {
                if (t.IsAuditEnabled == null) Unknown(t.Name, t.File, "Table auditing flag unavailable.");
                else if (t.IsAuditEnabled == false)
                    Add("C013", "table-audited", t.Name, "table auditing enabled", "table auditing is off, so column auditing has no effect", t.File);
            }
            foreach (var expected in spec.Columns)
            {
                var key = $"{t.Name}.{expected.LogicalName}";
                if (t.Columns == null) { Unknown(key, t.File, "Column metadata unavailable."); continue; }
                var columns = t.Columns.Where(c => Names.Equals(c.Name, expected.LogicalName)).ToList();
                if (columns.Count == 0) Add("C012", "missing-column", key, "present", "missing", t.File);
                foreach (var actual in columns)
                    foreach (var (category, want, has) in new[] { ("column-secured", expected.Secured, actual.IsSecured), ("column-audited", expected.Audited, actual.IsAuditEnabled) })
                    {
                        if (!want.HasValue) continue;
                        if (has == null) Unknown(key, t.File, $"{category} flag unavailable.");
                        else if (want != has) Add("C013", category, key, want.Value.ToString(), has.Value.ToString(), t.File);
                    }
            }
        }
    }

    private static string RoleId(string id) =>
        Guid.TryParse(id, out var guid) ? guid.ToString("D") : id.Trim().Trim('{', '}');

    private sealed class RoleIndex
    {
        internal ILookup<string, Role> ByName { get; }
        internal ILookup<string, Role> ById { get; }
        private readonly ILookup<string, string> aliases;

        internal RoleIndex(Solution solution)
        {
            var definitions = solution.Roles.Concat(solution.DuplicateRoles);
            ByName = definitions.ToLookup(r => r.Name, Names);
            ById = definitions.ToLookup(r => RoleId(r.Id), Names);

            // An app can also map a role template ID with no exported definition.
            var ids = ById.Select(g => g.Key).Concat(solution.AppModules.SelectMany(a => a.Roles).Select(RoleId)).Distinct(Names);
            aliases = ids.SelectMany(id => new[] { (Key: id, Id: id), (Key: PlanAuthoring.GuidToken(id), Id: id) })
                .ToLookup(pair => pair.Key, pair => pair.Id, Names);
        }

        internal bool AmbiguousId(string id) => string.IsNullOrWhiteSpace(id) || ById[id].Skip(1).Any();

        internal IEnumerable<string> ExplicitIds(string selector) => aliases[RoleId(selector)];

        internal static bool LooksLikeId(string selector) =>
            Guid.TryParse(selector, out _) || (selector.Length == 67 && selector.StartsWith("id-", StringComparison.OrdinalIgnoreCase)
                && selector.Skip(3).All(c => "0123456789abcdefABCDEF".Contains(c)));
    }

    private void Role(RoleContract spec, Solution s, RoleIndex roles)
    {
        var selected = roles.ByName[spec.Name].Take(2).ToList();
        if (selected.Count == 0)
        {
            Add("C020", "missing-role", spec.Name, "present", "missing", s.ManifestFile);
            return;
        }

        var role = selected[0];
        if (selected.Count != 1 || roles.AmbiguousId(RoleId(role.Id)))
        {
            Unknown(spec.Name, s.ManifestFile, "Role name or ID does not identify one role.");
            return;
        }

        if (role.PrivilegeDetails == null)
        {
            Unknown(role.Name, role.File, "Privilege details unavailable.");
            return;
        }

        var allowed = new HashSet<string>(Names);
        foreach (var p in spec.Privileges)
            foreach (var name in p.Names)
            {
                allowed.Add(name);
                var matches = role.PrivilegeDetails.Where(a => Names.Equals(a.Name, name)).ToList();
                var subject = $"{role.Name}/{name}";
                if (matches.Count == 0) Add("C021", "missing-privilege", subject, name, "missing", role.File);
                foreach (var a in matches)
                {
                    if (p.MaxDepth == null) continue;
                    var depth = SecurityRoles.Depth(a.Level);
                    if (depth == null) Unknown(subject, role.File, "Privilege depth unavailable.");
                    else if (depth > SecurityRoles.Depth(p.MaxDepth)) Add("C022", "privilege-depth", subject, $"at most {p.MaxDepth}", a.Level!, role.File);
                }
            }
        if (spec.AllowExtraPrivileges != true)
            foreach (var extra in role.PrivilegeDetails.Where(p => !allowed.Contains(p.Name)))
                Add("C024", "extra-privilege", role.Name, "only contracted privileges", extra.Name, role.File);
    }

    private void App(AppContract spec, Solution s, RoleIndex roles)
    {
        var apps = s.AppModules.Where(a => Names.Equals(a.UniqueName, spec.UniqueName)).ToList();
        if (apps.Count == 0 && s.ManifestFile.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)) Unknown(spec.UniqueName, s.ManifestFile, "App module maps unavailable in YAML layout.");
        else if (apps.Count == 0) Add("C030", "missing-app", spec.UniqueName, "present", "missing", s.ManifestFile);
        foreach (var app in apps)
        {
            var mapped = app.Roles.Select(RoleId).ToHashSet(Names);
            var missingId = mapped.Remove("") || app.MissingRoleId;
            if (missingId || mapped.Any(roles.AmbiguousId))
                Unknown(app.UniqueName, app.File, "Missing or ambiguous ID in the app role map.");

            // Only a unique resolution proves a required grant. Keep all candidates out of
            // the extra-grant findings so that unrelated, provably extra grants stay visible.
            var possible = new HashSet<string>(Names);
            var unmappedNames = mapped.Any(id => !roles.ById.Contains(id));
            var usesNames = false;
            foreach (var selector in spec.AllowedRoles.Distinct(Names))
            {
                var named = roles.ByName[selector];
                var explicitIds = roles.ExplicitIds(selector).ToList();
                var byName = explicitIds.Count == 0 && !RoleIndex.LooksLikeId(selector.Trim('{', '}'));
                usesNames |= byName;
                var ids = named.Select(role => RoleId(role.Id)).Concat(explicitIds).ToHashSet(Names);
                possible.UnionWith(ids);
                if (ids.Count > 1 || ids.Any(roles.AmbiguousId) || (!byName && explicitIds.Count == 0 && ids.Count > 0))
                {
                    Unknown(app.UniqueName, app.File, $"Ambiguous role name or ID for {selector}.");
                    continue;
                }

                if (ids.Overlaps(mapped) || missingId) continue;
                if (byName && unmappedNames) Unknown(app.UniqueName, app.File, $"Cannot resolve all role IDs to check {selector}.");
                else Add("C031", "missing-app-role", app.UniqueName, selector, "missing", app.File);
            }

            if (spec.AllowExtraRoles == true) continue;
            foreach (var id in mapped.Where(id => !possible.Contains(id) && !roles.AmbiguousId(id)))
            {
                var role = roles.ById[id].SingleOrDefault();
                if (role == null && usesNames) Unknown(app.UniqueName, app.File, "Role name unavailable for a mapped ID.");
                else Add("C032", "extra-app-role", app.UniqueName, "only contracted roles", role?.Name ?? id, app.File);
            }
        }
    }

    private void Flow(FlowContract spec, Workflow f, Solution s)
    {
        if (spec.State != null)
        {
            if (f.StateCode == null) Unknown(f.Name, f.File, "Flow state unavailable.");
            else if (f.StateCode != (spec.State == "on" ? 1 : 0)) Add("C042", "flow-state", f.Name, spec.State, f.StateCode.ToString()!, f.File);
        }
        foreach (var (scope, maximum) in new[] { (PlanContract.Scope(spec.TriggerScope), false), (PlanContract.Scope(spec.MaxTriggerScope), true) })
        {
            if (scope == null) continue;
            if (f.Triggers.Count == 0) Unknown(f.Name, f.File, "Trigger metadata unavailable.");
            foreach (var trigger in f.Triggers)
            {
                var subject = $"{f.Name}/{trigger.Name}";
                if (trigger.Scope is not (>= 1 and <= 4)) Unknown(subject, f.File, "Trigger scope unavailable.");
                else if (maximum ? trigger.Scope > scope : trigger.Scope != scope)
                    Add("C043", "trigger-scope", subject, maximum ? $"at most {scope}" : scope.ToString()!, trigger.Scope.ToString()!, f.File);
            }
        }
        if (spec.AllowDirectConnections == true && spec.RequiredConnectionReferences is not { Length: > 0 }) return;
        if (f.ConnectionBindings.Count == 0 && !HasEmptyBindings(f.ClientData))
        {
            Unknown(f.Name, f.File, "Connection bindings unavailable.");
            return;
        }
        foreach (var name in spec.RequiredConnectionReferences ?? [])
        {
            if (!f.ConnectionBindings.Any(b => Names.Equals(b.ConnectionReferenceLogicalName, name)) || !s.ConnectionReferences.Any(r => Names.Equals(r.LogicalName, name)))
                Add("C044", "missing-connection-reference", f.Name, name, "missing binding or solution reference", f.File);
        }
        if (spec.AllowDirectConnections == true) return;
        foreach (var b in f.ConnectionBindings)
        {
            if (b.DirectConnectionName != null) Add("C045", "direct-connection", f.Name, "solution connection reference", $"direct binding {b.Key}", f.File);
            else if (b.ConnectionReferenceLogicalName == null) Unknown(f.Name, f.File, $"Binding {b.Key} has no readable connection.");
        }
    }

    private static bool HasEmptyBindings(string? json)
    {
        if (json == null) return false;
        try
        {
            using var d = JsonDocument.Parse(json.TrimStart('\uFEFF'), new JsonDocumentOptions { MaxDepth = 256, AllowDuplicateProperties = false });
            return d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("properties", out var p) &&
                p.ValueKind == JsonValueKind.Object && p.TryGetProperty("connectionReferences", out var refs) && refs.ValueKind == JsonValueKind.Object && !refs.EnumerateObject().Any();
        }
        catch (JsonException) { return false; }
    }

    // XML packages can have arbitrary filenames. Their DocumentUri identifies the
    // logical name even when two apps have the same display name.
    private static Dictionary<string, string> CanvasPackageNames(Solution s)
    {
        var names = new Dictionary<string, string>(Names);
        foreach (var text in s.CanvasAppTexts)
        {
            try
            {
                var app = SolutionParser.ParseXml(text, "Canvas app metadata", new ReadBudget()).Root;
                if (app != null && SolutionParser.Text(app, "DocumentUri") is { } uri && SolutionParser.Text(app, "Name") is { } name)
                    names.TryAdd(uri.Replace('\\', '/').TrimStart('/'), name);
            }
            catch (XmlException) { /* The XML reader also falls back to the package filename. */ }
        }
        return names;
    }

    // A comment or quoted identifier can contain an apparent URL string.
    [GeneratedRegex("""
        //[^\r\n]*|/\*(?:[^*]|\*+[^*/])*\*+/|'(?:''|[^'])*'|"(?:""|[^"])*"
        """, RegexOptions.NonBacktracking)]
    private static partial Regex FormulaTokens();

    [GeneratedRegex("""\bhttps?://[^\s"'<>]+""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex FormulaUrls();

    private void Canvas(CanvasContract spec, Solution s, Dictionary<string, string> packageNames)
    {
        var folder = $"canvasapps/{spec.Name}/{spec.Name}_DocumentUri";
        bool Matches(string app, string file)
        {
            if (Names.Equals(app, spec.Name)) return true;
            if (packageNames.TryGetValue(file, out var logicalName)) return Names.Equals(logicalName, spec.Name);
            return Names.Equals(file, folder) || file.StartsWith(folder + "/Src/", StringComparison.OrdinalIgnoreCase)
                || Names.Equals(Path.GetFileNameWithoutExtension(file), spec.Name + "_DocumentUri");
        }

        void CheckHost(string host, string locator)
        {
            if (spec.ForbiddenHosts?.Any(h => SameHost(h, host)) == true || spec.AllowedHosts != null && !spec.AllowedHosts.Any(h => SameHost(h, host)))
                Add("C051", "canvas-host", spec.Name, "permitted host", host, locator);
        }

        var hosts = s.CanvasPackageHosts.Where(h => Matches(h.App, h.PackageFile)).ToList();
        var formulas = s.CanvasFormulas.Where(f => Matches(f.App, f.File)).ToList();
        if (hosts.Count == 0)
        {
            var present = s.CanvasApps.Any(a => Names.Equals(a.Name, spec.Name))
                || s.YamlCanvasAppNames.Any(n => Names.Equals(n, spec.Name))
                || formulas.Count > 0;
            if (!present && !s.ManifestFile.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
                Add("C050", "missing-canvas-app", spec.Name, "present", "missing", s.ManifestFile);
            else if (!present || spec.AllowUnknownPackageHosts != true)
                Unknown(spec.Name, s.ManifestFile, "No readable package host evidence.");
        }
        foreach (var host in hosts)
            CheckHost(host.Host, $"{host.PackageFile}!{host.Entry}/{host.Property}");
        if (spec.AllowedHosts == null && spec.ForbiddenHosts == null) return;
        foreach (var gap in s.CanvasSourceGaps.Where(g => Matches(g.Name, g.File ?? "") || (g.Key is not null && Names.Equals(g.Key, spec.Name))))
            Unknown(spec.Name, gap.File ?? s.ManifestFile, "Formula source unavailable for canvas app.");
        foreach (var f in formulas)
            foreach (Match token in FormulaTokens().Matches(f.Formula))
                if (token.ValueSpan[0] == '"')
                    foreach (Match url in FormulaUrls().Matches(token.Value))
                        if (CanvasSource.HostOf(url.Value, bare: false) is { } host)
                            CheckHost(host, $"{f.File}!{f.Control}.{f.Property}");
    }

    private static bool SameHost(string left, string right) => Names.Equals(left.TrimEnd('.'), right.TrimEnd('.'));

    private static Dictionary<string, JsonElement> Settings(Solution s, string json)
    {
        var problems = DeploymentSettings.Validate(s, json);
        if (problems.Any(p => p.ComponentType == DeploymentSettings.EnvironmentVariable && p.Kind == "duplicate"))
            throw new InvalidDataException("duplicate environment variable in settings");
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return doc.RootElement.TryGetProperty("EnvironmentVariables", out var vars)
            ? vars.EnumerateArray().ToDictionary(e => e.GetProperty("SchemaName").GetString()!, e => e.Clone(), Names) : new(Names);
    }

    [GeneratedRegex(@"^(?:/subscriptions/[a-zA-Z0-9-]+/resourceGroups/[^/\s]+/providers/Microsoft\.KeyVault/vaults/[a-zA-Z0-9-]+|https://[a-zA-Z0-9-]+\.vault\.(?:azure\.net|usgovcloudapi\.net|azure\.cn|microsoftazure\.de))/secrets/[a-zA-Z0-9-]+(?:/[a-zA-Z0-9-]+)?\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VaultReference();

    private void Variable(VariableContract spec, Solution s, Dictionary<string, JsonElement>? settings)
    {
        var name = spec.SchemaName;
        var definitions = s.EnvironmentVariables.Where(v => Names.Equals(v.SchemaName, name)).ToList();
        if (definitions.Count == 0 && (spec.Required != false || spec.VaultOnly == true))
            Add("C060", "missing-variable", name, "solution definition", "missing", s.ManifestFile);
        if (spec.VaultOnly == true)
        {
            foreach (var definition in definitions)
            {
                if (definition.Type is not (null or "100000005"))
                    Add("C062", "vault-only", name, "Dataverse Secret type", "non-secret type", definition.File);
                if (!string.IsNullOrEmpty(definition.DefaultValue) && !VaultReference().IsMatch(definition.DefaultValue))
                    Add("C062", "vault-only", name, "Key Vault secret reference", "non-vault default value (redacted)", definition.File);
                if (!string.IsNullOrEmpty(definition.CurrentValue) && !VaultReference().IsMatch(definition.CurrentValue))
                    Add("C062", "vault-only", name, "Key Vault secret reference", "non-vault current value (redacted)", definition.ValuesFile ?? definition.File);
            }
        }
        if (spec.VaultOnly != true && spec.Required != true) return;
        if (settings == null) { Unknown(name, "settings", "Supply --settings to check this variable."); return; }
        if (!settings.TryGetValue(name, out var entry) || !entry.TryGetProperty("Value", out var v) || v.ValueKind == JsonValueKind.Null ||
            v.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(v.GetString()))
        {
            if (spec.Required != false) Add("C061", "missing-setting", name, "configured value", "missing", "settings");
        }
        else if (spec.VaultOnly == true && (v.ValueKind != JsonValueKind.String || !VaultReference().IsMatch(v.GetString()!)))
            Add("C062", "vault-only", name, "Key Vault secret reference", "non-vault value (redacted)", "settings");
    }

    private void Tests(TestContract[] contracts, string? folder, IReadOnlyList<Workflow> flows)
    {
        if (folder == null)
        {
            foreach (var t in contracts) Unknown(t.Flow, "flowtests", "Supply --flowtests to check coverage.");
            return;
        }
        var files = FlowTestFiles.Find(folder).Select(f => (Path: Path.GetRelativePath(folder, f).Replace('\\', '/'), Flow: FlowTestFile.Load(f).Flow)).ToList();
        foreach (var t in contracts)
        {
            static bool MatchesContract(Workflow flow, string selector) => Names.Equals(flow.Name, selector)
                || (Guid.TryParse(flow.Id, out var own) && ((Guid.TryParse(selector, out var id) && own == id)
                    || Names.Equals(PlanAuthoring.GuidToken(own.ToString("D")), selector)));
            static bool MatchesRunner(Workflow flow, string reference) => flow.Name == reference
                || (Guid.TryParse(flow.Id, out var own) && Guid.TryParse(reference, out var id) && own == id);
            var selected = flows.Where(f => MatchesContract(f, t.Flow)).ToList();
            if (selected.Count != 1)
            {
                Add("C070", "flow-test-target", t.Flow, "one cloud flow", $"{selected.Count} matching flows", "flowtests");
                continue;
            }
            var matches = files.Where(f => MatchesRunner(selected[0], f.Flow) && (t.File == null || Names.Equals(t.File, f.Path))).ToList();
            if (matches.Count == 0) Add("C070", "missing-flow-test", t.Flow, t.File ?? "flow test", "missing", "flowtests", "Medium");
            foreach (var name in t.RequiredCases ?? [])
                if (!matches.Any(f => Names.Equals(f.Path, name) || Names.Equals(f.Path[..^".flowtest.json".Length], name)))
                    Add("C071", "missing-test-case", t.Flow, name, "missing", "flowtests", "Medium");
        }
    }
}