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

    private static readonly HashSet<string> RootKeys = new(StringComparer.Ordinal)
    {
        "$schema", "schemaVersion", "capturedAt", "source", "environment", "enumeration", "advancedConnectorPolicies", "policies",
    };

    private static readonly HashSet<string> EnvironmentKeys = new(StringComparer.Ordinal) { "id", "name" };

    private static readonly HashSet<string> PolicyKeys = new(StringComparer.Ordinal)
    {
        "name", "scope", "environments", "defaultGroup", "business", "nonBusiness", "blocked", "unsupported",
    };

    private static readonly HashSet<string> UnsupportedKeys = new(StringComparer.Ordinal) { "kind", "connector" };

    private static readonly HashSet<string> Enumerations = new(StringComparer.Ordinal) { "complete", "partial", "unknown" };
    private static readonly HashSet<string> AcpStates = new(StringComparer.Ordinal) { "none", "present", "unknown" };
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

        CheckClosedKeys(root, RootKeys, "root", path);
        if (root.TryGetPropertyValue("$schema", out var dollarSchema) && !IsNonEmptyText(dollarSchema, allowControlChars: false))
        {
            throw Fail(path, "optional '$schema' must be a non-empty string with no control characters.");
        }

        var schemaVersion = ReadSchemaVersion(root, path);
        var capturedAt = ReadCapturedAt(root, path);
        var source = ReadBoundedText(root, "source", maxLength: 200, requireNoControlChars: true, "root", path);
        var environment = ReadEnvironment(RequireObject(root, "environment", "root", path), path);
        var enumeration = ReadEnum(root, "enumeration", Enumerations, "root", path);
        var acp = ReadEnum(root, "advancedConnectorPolicies", AcpStates, "root", path);
        var policies = ReadPolicies(RequireArray(root, "policies", "root", path), path);

        return new DlpSnapshot(schemaVersion, capturedAt, source, environment, enumeration, acp, policies);
    }

    private static int ReadSchemaVersion(JsonObject root, string path)
    {
        if (!root.TryGetPropertyValue("schemaVersion", out var node) || node is null)
        {
            throw Fail(path, "root is missing required property 'schemaVersion'.");
        }

        if (node is not JsonValue val || !val.TryGetValue<JsonElement>(out var el) || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out var version) || version != 1)
        {
            throw Fail(path, "'schemaVersion' must be integer 1.");
        }

        return version;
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