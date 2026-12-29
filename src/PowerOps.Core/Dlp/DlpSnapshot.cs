using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using PowerOps.Core.Flows;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Dlp;

/// <summary>Target environment metadata recorded inside a DLP policy snapshot.</summary>
public sealed record DlpEnvironment(string Id, string Name);

/// <summary>An unsupported policy restriction entry recorded on a classic DLP policy.</summary>
public sealed record DlpUnsupported(string Kind, string? Connector);

/// <summary>One classic Power Platform data policy entry within a dated snapshot.</summary>
public sealed record DlpPolicy(
    string Name,
    string Scope,
    IReadOnlyList<string> Environments,
    string? DefaultGroup,
    IReadOnlyList<string> Business,
    IReadOnlyList<string> NonBusiness,
    IReadOnlyList<string> Blocked,
    IReadOnlyList<DlpUnsupported> Unsupported);

/// <summary>An environment group recorded inside a schemaVersion 2 DLP policy snapshot.</summary>
public sealed record DlpEnvironmentGroup(string Id, string Name);

/// <summary>One allowed connector entry within a ConnectorManagement v1.0 Advanced Connector Policy.</summary>
public sealed record DlpAcpConnectorRule(
    string Connector,
    string AllowedActionsMode,
    IReadOnlyList<string> AllowedActions,
    bool McpServerBlocked);

/// <summary>One ConnectorManagement v1.0 Advanced Connector Policy entry within a schemaVersion 2 snapshot.</summary>
public sealed record DlpAcpPolicy(
    string Name,
    string? Version,
    string AssignmentScope,
    IReadOnlyList<string> Environments,
    IReadOnlyList<string> EnvironmentGroups,
    IReadOnlyList<DlpAcpConnectorRule> AllowedConnectors,
    IReadOnlyList<DlpUnsupported> Unsupported);

/// <summary>Closed-schema offline snapshot of all data policies covering one target environment.</summary>
public sealed partial record DlpSnapshot(
    int SchemaVersion,
    string CapturedAt,
    string Source,
    DlpEnvironment Environment,
    string Enumeration,
    string AdvancedConnectorPolicies,
    IReadOnlyList<DlpPolicy> Policies)
{
    public const long MaxBytes = 4L * 1024 * 1024;

    /// <summary>Environment groups assigned to the target environment (schemaVersion 2 only; null when omitted/unresolved).</summary>
    public IReadOnlyList<DlpEnvironmentGroup>? EnvironmentGroups { get; init; }

    /// <summary>ACP enforcement mode for schemaVersion 2: <c>none</c>, <c>mixed</c>, <c>acp-only</c>, or <c>unknown</c>.</summary>
    public string? AcpEnforcementMode { get; init; }

    /// <summary>ACP enumeration completeness for schemaVersion 2: <c>complete</c>, <c>partial</c>, or <c>unknown</c>.</summary>
    public string? AcpEnumeration { get; init; }

    /// <summary>ConnectorManagement v1.0 Advanced Connector Policies captured in a schemaVersion 2 snapshot.</summary>
    public IReadOnlyList<DlpAcpPolicy> AcpPolicies { get; init; } = [];

    /// <summary>True when a schemaVersion 2 snapshot explicitly included an <c>acpPolicies</c> array.</summary>
    public bool AcpPoliciesProvided { get; init; }

    private static readonly HashSet<string> RootKeysV1 = new(StringComparer.Ordinal)
    {
        "$schema", "schemaVersion", "capturedAt", "source", "environment", "enumeration", "advancedConnectorPolicies", "policies",
    };

    private static readonly HashSet<string> RootKeysV2 = new(StringComparer.Ordinal)
    {
        "$schema", "schemaVersion", "capturedAt", "source", "environment", "enumeration", "advancedConnectorPolicies", "policies",
        "environmentGroups", "acpEnforcementMode", "acpEnumeration", "acpPolicies",
    };

    private static readonly HashSet<string> EnvironmentKeys = new(StringComparer.Ordinal) { "id", "name" };

    private static readonly HashSet<string> PolicyKeys = new(StringComparer.Ordinal)
    {
        "name", "scope", "environments", "defaultGroup", "business", "nonBusiness", "blocked", "unsupported",
    };

    private static readonly HashSet<string> AcpPolicyKeys = new(StringComparer.Ordinal)
    {
        "name", "version", "assignmentScope", "environments", "environmentGroups", "allowedConnectors", "unsupported",
    };

    private static readonly HashSet<string> AcpConnectorKeys = new(StringComparer.Ordinal)
    {
        "connector", "allowedActionsMode", "allowedActions", "mcpServerBlocked",
    };

    private static readonly HashSet<string> UnsupportedKeys = new(StringComparer.Ordinal) { "kind", "connector" };

    private static readonly HashSet<string> Enumerations = new(StringComparer.Ordinal) { "complete", "partial", "unknown" };
    private static readonly HashSet<string> AcpStates = new(StringComparer.Ordinal) { "none", "present", "unknown" };
    private static readonly HashSet<string> AcpModes = new(StringComparer.Ordinal) { "none", "mixed", "acp-only", "unknown" };
    private static readonly HashSet<string> AcpScopes = new(StringComparer.Ordinal) { "environment", "environment-group", "unknown" };
    private static readonly HashSet<string> AcpActionModes = new(StringComparer.Ordinal) { "all", "only", "none", "unknown" };
    private static readonly HashSet<string> Scopes = new(StringComparer.Ordinal) { "all-environments", "all-except", "only", "unknown" };
    private static readonly HashSet<string> DefaultGroups = new(StringComparer.Ordinal) { "business", "non-business", "blocked" };

    [GeneratedRegex(@"\A[0-9]{4}-(0[1-9]|1[0-2])-(0[1-9]|[12][0-9]|3[01])T([01][0-9]|2[0-3]):[0-5][0-9]:[0-5][0-9](?:\.[0-9]{1,7})?Z\z", RegexOptions.CultureInvariant)]
    private static partial Regex UtcTimestampPattern();

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9_.-]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex ConnectorIdPattern();

    /// <summary>Reads and validates a closed-schema DLP policy snapshot file (4 MB cap).</summary>
    /// <exception cref="InvalidDataException">Thrown on I/O cap violation, invalid JSON, or any schema violation; carries no inner exception or raw values.</exception>
    public static DlpSnapshot Load(string path) => Parse(BoundedRead.ReadAllText(path, MaxBytes), path);

    /// <summary>Parses and validates a closed-schema DLP policy snapshot string.</summary>
    public static DlpSnapshot Parse(string text, string path)
    {
        JsonNode? parsed;
        try
        {
            using var strict = JsonDocument.Parse(text, new JsonDocumentOptions { AllowDuplicateProperties = false });
            parsed = ExpressionFunctions.ParseJson(text);
        }
        catch (JsonException jex)
        {
            throw Fail(path, jex.LineNumber is { } ln ? $"invalid JSON at line {ln + 1}." : "invalid JSON.");
        }

        if (parsed is not JsonObject root)
        {
            throw Fail(path, "snapshot root must be a JSON object.");
        }

        var schemaVersion = ReadSchemaVersion(root, path);
        CheckClosedKeys(root, schemaVersion == 1 ? RootKeysV1 : RootKeysV2, "root", path);
        if (root.TryGetPropertyValue("$schema", out var dollarSchema) && !IsNonEmptyText(dollarSchema, allowControlChars: false))
        {
            throw Fail(path, "optional '$schema' must be a non-empty string with no control characters.");
        }

        var capturedAt = ReadCapturedAt(root, path);
        var source = ReadBoundedText(root, "source", maxLength: 200, requireNoControlChars: true, "root", path);
        var environment = ReadEnvironment(RequireObject(root, "environment", "root", path), path);
        var enumeration = ReadEnum(root, "enumeration", Enumerations, "root", path);
        var acp = ReadEnum(root, "advancedConnectorPolicies", AcpStates, "root", path);
        var policies = ReadPolicies(RequireArray(root, "policies", "root", path), path);

        if (schemaVersion == 1)
        {
            return new DlpSnapshot(schemaVersion, capturedAt, source, environment, enumeration, acp, policies);
        }

        var envGroups = ReadOptionalEnvironmentGroups(root, path);
        var acpMode = root.TryGetPropertyValue("acpEnforcementMode", out _) ? ReadEnum(root, "acpEnforcementMode", AcpModes, "root", path) : null;
        var acpEnum = root.TryGetPropertyValue("acpEnumeration", out _) ? ReadEnum(root, "acpEnumeration", Enumerations, "root", path) : null;
        var acpPoliciesPresent = root.TryGetPropertyValue("acpPolicies", out _);
        var acpPolicies = acpPoliciesPresent ? ReadAcpPolicies(RequireArray(root, "acpPolicies", "root", path), path) : [];

        return new DlpSnapshot(schemaVersion, capturedAt, source, environment, enumeration, acp, policies)
        {
            EnvironmentGroups = envGroups,
            AcpEnforcementMode = acpMode,
            AcpEnumeration = acpEnum,
            AcpPolicies = acpPolicies,
            AcpPoliciesProvided = acpPoliciesPresent,
        };
    }

    private static int ReadSchemaVersion(JsonObject root, string path)
    {
        if (!root.TryGetPropertyValue("schemaVersion", out var node) || node is null)
        {
            throw Fail(path, "root is missing required property 'schemaVersion'.");
        }

        if (node is not JsonValue val || !val.TryGetValue<JsonElement>(out var el) || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var version) || version is not (1 or 2))
        {
            throw Fail(path, "'schemaVersion' must be integer 1 or 2.");
        }

        return version;
    }

    private static IReadOnlyList<DlpEnvironmentGroup>? ReadOptionalEnvironmentGroups(JsonObject root, string path)
    {
        if (!root.TryGetPropertyValue("environmentGroups", out var node))
        {
            return null;
        }

        if (node is not JsonArray arr)
        {
            throw Fail(path, "root.environmentGroups must be a JSON array.");
        }

        var groups = new List<DlpEnvironmentGroup>(arr.Count);
        for (var i = 0; i < arr.Count; i++)
        {
            var section = $"environmentGroups[{i}]";
            if (arr[i] is not JsonObject obj)
            {
                throw Fail(path, $"{section} must be a JSON object.");
            }

            CheckClosedKeys(obj, EnvironmentKeys, section, path);
            groups.Add(new DlpEnvironmentGroup(ReadCleanText(obj, "id", section, path), ReadCleanText(obj, "name", section, path)));
        }

        return groups;
    }

    private static List<DlpAcpPolicy> ReadAcpPolicies(JsonArray array, string path)
    {
        var policies = new List<DlpAcpPolicy>(array.Count);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < array.Count; i++)
        {
            var section = $"acpPolicies[{i}]";
            if (array[i] is not JsonObject obj)
            {
                throw Fail(path, $"{section} must be a JSON object.");
            }

            CheckClosedKeys(obj, AcpPolicyKeys, section, path);
            var name = ReadCleanText(obj, "name", section, path);
            if (!seenNames.Add(name.Trim()))
            {
                throw Fail(path, $"{section} duplicates an ACP policy name.");
            }

            string? version = null;
            if (obj.TryGetPropertyValue("version", out var verNode) && verNode is not null)
            {
                version = ReadCleanText(obj, "version", section, path);
            }

            var scope = ReadEnum(obj, "assignmentScope", AcpScopes, section, path);
            var envArray = RequireArray(obj, "environments", section, path);
            var envs = new List<string>(envArray.Count);
            for (var j = 0; j < envArray.Count; j++)
            {
                envs.Add(ReadCleanItemText(envArray[j], $"{section}.environments[{j}]", path));
            }

            var grpArray = RequireArray(obj, "environmentGroups", section, path);
            var groups = new List<string>(grpArray.Count);
            for (var j = 0; j < grpArray.Count; j++)
            {
                groups.Add(ReadCleanItemText(grpArray[j], $"{section}.environmentGroups[{j}]", path));
            }

            if (scope == "environment" && (envs.Count == 0 || groups.Count > 0))
            {
                throw Fail(path, $"{section} with assignmentScope 'environment' needs non-empty environments and empty environmentGroups.");
            }

            if (scope == "environment-group" && (groups.Count == 0 || envs.Count > 0))
            {
                throw Fail(path, $"{section} with assignmentScope 'environment-group' needs non-empty environmentGroups and empty environments.");
            }

            if (scope == "unknown" && (envs.Count > 0 || groups.Count > 0))
            {
                throw Fail(path, $"{section} with assignmentScope 'unknown' needs empty environments and environmentGroups.");
            }

            var allowedArr = RequireArray(obj, "allowedConnectors", section, path);
            var allowed = new List<DlpAcpConnectorRule>(allowedArr.Count);
            var seenConnectors = new HashSet<string>(StringComparer.Ordinal);
            for (var j = 0; j < allowedArr.Count; j++)
            {
                var cSection = $"{section}.allowedConnectors[{j}]";
                if (allowedArr[j] is not JsonObject cObj)
                {
                    throw Fail(path, $"{cSection} must be a JSON object.");
                }

                CheckClosedKeys(cObj, AcpConnectorKeys, cSection, path);
                var connector = RequireString(cObj, "connector", cSection, path);
                if (!ConnectorIdPattern().IsMatch(connector))
                {
                    throw Fail(path, $"{cSection}.connector must be a lowercase connector id.");
                }

                if (!seenConnectors.Add(connector))
                {
                    throw Fail(path, $"{section} lists a duplicate connector id.");
                }

                var actionMode = cObj.TryGetPropertyValue("allowedActionsMode", out _)
                    ? ReadEnum(cObj, "allowedActionsMode", AcpActionModes, cSection, path)
                    : "all";
                var actions = new List<string>();
                if (cObj.TryGetPropertyValue("allowedActions", out var actNode))
                {
                    if (actNode is not JsonArray actArr)
                    {
                        throw Fail(path, $"{cSection}.allowedActions must be a JSON array.");
                    }

                    for (var k = 0; k < actArr.Count; k++)
                    {
                        actions.Add(ReadCleanItemText(actArr[k], $"{cSection}.allowedActions[{k}]", path));
                    }
                }

                var mcpBlocked = false;
                if (cObj.TryGetPropertyValue("mcpServerBlocked", out var mcpNode))
                {
                    if (mcpNode is not JsonValue mv || !mv.TryGetValue<JsonElement>(out var me) || me.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    {
                        throw Fail(path, $"{cSection}.mcpServerBlocked must be a boolean.");
                    }

                    mcpBlocked = me.GetBoolean();
                }

                allowed.Add(new DlpAcpConnectorRule(connector, actionMode, actions, mcpBlocked));
            }

            var unsupported = ReadUnsupportedArray(RequireArray(obj, "unsupported", section, path), section, path);
            policies.Add(new DlpAcpPolicy(name, version, scope, envs, groups, allowed, unsupported));
        }

        return policies;
    }

    private static string ReadCapturedAt(JsonObject root, string path)
    {
        var value = RequireString(root, "capturedAt", "root", path);
        if (!UtcTimestampPattern().IsMatch(value)
            || !DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out _))
        {
            throw Fail(path, "'capturedAt' must be a valid UTC ISO-8601 timestamp ending in Z with up to 7 fractional digits.");
        }

        return value;
    }

    private static DlpEnvironment ReadEnvironment(JsonObject env, string path)
    {
        CheckClosedKeys(env, EnvironmentKeys, "environment", path);
        var id = ReadCleanText(env, "id", "environment", path);
        var name = ReadCleanText(env, "name", "environment", path);
        return new DlpEnvironment(id, name);
    }

    private static List<DlpPolicy> ReadPolicies(JsonArray array, string path)
    {
        var policies = new List<DlpPolicy>(array.Count);
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < array.Count; i++)
        {
            if (array[i] is not JsonObject obj)
            {
                throw Fail(path, $"policy[{i}] must be a JSON object.");
            }

            var section = $"policy[{i}]";
            CheckClosedKeys(obj, PolicyKeys, section, path);

            var name = ReadCleanText(obj, "name", section, path);
            if (!seenNames.Add(name.Trim()))
            {
                throw Fail(path, $"{section} duplicates a policy name.");
            }

            var scope = ReadEnum(obj, "scope", Scopes, section, path);
            var envArray = RequireArray(obj, "environments", section, path);
            var environments = new List<string>(envArray.Count);
            for (var j = 0; j < envArray.Count; j++)
            {
                environments.Add(ReadCleanItemText(envArray[j], $"{section}.environments[{j}]", path));
            }

            if (scope is "only" or "all-except" && environments.Count == 0)
            {
                throw Fail(path, $"{section}.environments must contain at least one environment id when scope is '{scope}'.");
            }

            if (scope is "all-environments" or "unknown" && environments.Count > 0)
            {
                throw Fail(path, $"{section}.environments must be empty when scope is '{scope}'.");
            }

            var defaultGroup = ReadNullableEnum(obj, "defaultGroup", DefaultGroups, section, path);
            var seenConnectors = new HashSet<string>(StringComparer.Ordinal);
            var business = ReadConnectorArray(obj, "business", section, seenConnectors, path);
            var nonBusiness = ReadConnectorArray(obj, "nonBusiness", section, seenConnectors, path);
            var blocked = ReadConnectorArray(obj, "blocked", section, seenConnectors, path);
            var unsupported = ReadUnsupportedArray(RequireArray(obj, "unsupported", section, path), section, path);

            policies.Add(new DlpPolicy(name, scope, environments, defaultGroup, business, nonBusiness, blocked, unsupported));
        }

        return policies;
    }

    private static List<string> ReadConnectorArray(JsonObject obj, string key, string section, HashSet<string> seenConnectors, string path)
    {
        var arr = RequireArray(obj, key, section, path);
        var list = new List<string>(arr.Count);
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonValue v || !v.TryGetValue<string>(out var id) || !ConnectorIdPattern().IsMatch(id))
            {
                throw Fail(path, $"{section}.{key}[{i}] must be a lowercase connector id.");
            }

            if (!seenConnectors.Add(id))
            {
                throw Fail(path, $"{section} lists a duplicate connector id.");
            }

            list.Add(id);
        }

        return list;
    }

    private static List<DlpUnsupported> ReadUnsupportedArray(JsonArray arr, string policySection, string path)
    {
        var list = new List<DlpUnsupported>(arr.Count);
        for (var i = 0; i < arr.Count; i++)
        {
            var section = $"{policySection}.unsupported[{i}]";
            if (arr[i] is not JsonObject obj)
            {
                throw Fail(path, $"{section} must be a JSON object.");
            }

            CheckClosedKeys(obj, UnsupportedKeys, section, path);
            var kind = ReadBoundedText(obj, "kind", maxLength: 100, requireNoControlChars: true, section, path);
            if (!obj.TryGetPropertyValue("connector", out var connNode))
            {
                throw Fail(path, $"{section} is missing required property 'connector'.");
            }

            string? connector = null;
            if (connNode is not null)
            {
                if (connNode is not JsonValue cv || !cv.TryGetValue<string>(out var cid) || !ConnectorIdPattern().IsMatch(cid))
                {
                    throw Fail(path, $"{section}.connector must be null or a lowercase connector id.");
                }

                connector = cid;
            }

            list.Add(new DlpUnsupported(kind, connector));
        }

        return list;
    }

    private static void CheckClosedKeys(JsonObject obj, HashSet<string> allowed, string section, string path)
    {
        foreach (var kv in obj)
        {
            if (!allowed.Contains(kv.Key))
            {
                throw Fail(path, $"{section} contains an unsupported property.");
            }
        }
    }

    private static JsonObject RequireObject(JsonObject obj, string key, string section, string path) =>
        obj.TryGetPropertyValue(key, out var node)
            ? node as JsonObject ?? throw Fail(path, $"{section}.{key} must be a JSON object.")
            : throw Fail(path, $"{section} is missing required property '{key}'.");

    private static JsonArray RequireArray(JsonObject obj, string key, string section, string path) =>
        obj.TryGetPropertyValue(key, out var node)
            ? node as JsonArray ?? throw Fail(path, $"{section}.{key} must be a JSON array.")
            : throw Fail(path, $"{section} is missing required property '{key}'.");

    private static string RequireString(JsonObject obj, string key, string section, string path) =>
        obj.TryGetPropertyValue(key, out var node)
            ? node is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw Fail(path, $"{section}.{key} must be a string.")
            : throw Fail(path, $"{section} is missing required property '{key}'.");

    private static string ReadCleanText(JsonObject obj, string key, string section, string path)
    {
        var s = RequireString(obj, key, section, path);
        if (!IsNonEmptyCleanString(s, requireNoControlChars: true))
        {
            throw Fail(path, $"{section}.{key} must be a non-empty string without control characters.");
        }

        return s;
    }

    private static string ReadCleanItemText(JsonNode? node, string label, string path)
    {
        if (node is not JsonValue v || !v.TryGetValue<string>(out var s) || !IsNonEmptyCleanString(s, requireNoControlChars: true))
        {
            throw Fail(path, $"{label} must be a non-empty string without control characters.");
        }

        return s;
    }

    private static string ReadBoundedText(JsonObject obj, string key, int maxLength, bool requireNoControlChars, string section, string path)
    {
        var s = RequireString(obj, key, section, path);
        if (s.Length > maxLength || !IsNonEmptyCleanString(s, requireNoControlChars))
        {
            throw Fail(path, $"{section}.{key} must be 1..{maxLength} characters with non-whitespace text.");
        }

        return s;
    }

    private static string ReadEnum(JsonObject obj, string key, HashSet<string> allowed, string section, string path)
    {
        var s = RequireString(obj, key, section, path);
        return allowed.Contains(s) ? s : throw Fail(path, $"{section}.{key} has an unsupported value.");
    }

    private static string? ReadNullableEnum(JsonObject obj, string key, HashSet<string> allowed, string section, string path)
    {
        if (!obj.TryGetPropertyValue(key, out var node))
        {
            throw Fail(path, $"{section} is missing required property '{key}'.");
        }

        if (node is null)
        {
            return null;
        }

        if (node is not JsonValue v || !v.TryGetValue<string>(out var s) || !allowed.Contains(s))
        {
            throw Fail(path, $"{section}.{key} has an unsupported value.");
        }

        return s;
    }

    private static bool IsNonEmptyText(JsonNode? node, bool allowControlChars) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && IsNonEmptyCleanString(s, !allowControlChars);

    private static bool IsNonEmptyCleanString(string s, bool requireNoControlChars)
    {
        var hasNonWhitespace = false;
        for (var i = 0; i < s.Length; i++)
        {
            if (requireNoControlChars && IsForbidden(s, i))
            {
                return false;
            }

            if (!char.IsWhiteSpace(s[i]))
            {
                hasNonWhitespace = true;
            }
        }

        return s.Length > 0 && hasNonWhitespace;
    }

    /// <summary>
    /// A control character (C0, DEL, C1), a line or paragraph separator, a lone surrogate, or a bidi or invisible format control
    /// (U+202A..U+202E, U+2066..U+2069, U+200E, U+200F, U+061C, U+FEFF); the joiners U+200C and U+200D stay allowed.
    /// </summary>
    internal static bool IsForbidden(string s, int i)
    {
        var ch = s[i];
        return char.IsControl(ch)
            || char.GetUnicodeCategory(ch) is UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
            || (char.IsHighSurrogate(ch) && (i + 1 >= s.Length || !char.IsLowSurrogate(s[i + 1])))
            || (char.IsLowSurrogate(ch) && (i == 0 || !char.IsHighSurrogate(s[i - 1])))
            || ch is (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069') or '\u200E' or '\u200F' or '\u061C' or '\uFEFF';
    }

    private static InvalidDataException Fail(string path, string message) => new($"{path}: {message}");
}