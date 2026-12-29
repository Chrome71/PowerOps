using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

using PowerOps.Core.Rules;

namespace PowerOps.Core.Plans;

public sealed record SolutionContract(string? UniqueName = null, string? Version = null, bool? AllowExtraFlows = null, bool? AllowExtraRoles = null);
public sealed record ColumnContract(string LogicalName, bool? Secured = null, bool? Audited = null);
public sealed record TableContract(string LogicalName, ColumnContract[] Columns);
public sealed record PrivilegeContract(string? Table = null, string? Name = null, string[]? Rights = null, string? MaxDepth = null)
{
    internal IEnumerable<string> Names => Name is null ? Rights!.Select(right => $"prv{right.Replace(" ", "")}{Table}") : [Name];
}
public sealed record RoleContract(string Name, PrivilegeContract[] Privileges, bool? AllowExtraPrivileges = null);
public sealed record AppContract(string UniqueName, string[] AllowedRoles, bool? AllowExtraRoles = null);
public sealed record FlowContract(string Name, string? State = null, JsonElement TriggerScope = default, string[]? RequiredConnectionReferences = null, bool? AllowDirectConnections = null, JsonElement MaxTriggerScope = default);
public sealed record CanvasContract(string Name, string[]? AllowedHosts = null, string[]? ForbiddenHosts = null, bool? AllowUnknownPackageHosts = null);
public sealed record VariableContract(string SchemaName, bool? VaultOnly = null, bool? Required = null);
public sealed record TestContract(string Flow, string[]? RequiredCases = null, string? File = null);

public sealed partial record PlanContract(int SchemaVersion, SolutionContract? Solution = null, TableContract[]? Tables = null,
    RoleContract[]? Roles = null, AppContract[]? Apps = null, FlowContract[]? Flows = null, CanvasContract[]? CanvasApps = null,
    VariableContract[]? EnvironmentVariables = null, TestContract[]? FlowTests = null)
{
    internal const int MaxBytes = 128 * 1024;
    private static bool RelativeCase(string path) => !path.Contains('\\') && !path.Contains(':') && path.Split('/').All(part => part is not ("" or "." or ".."));

    internal const string Fence = "```powerops-contract";

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
    };

    internal static int? Scope(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Number when value.TryGetInt32(out var n) && n is >= 1 and <= 4 => n,
        JsonValueKind.String when SecurityRoles.Depth(value.GetString()) is { } depth => (int)depth + 1,
        _ => null,
    };

    public static PlanContract Parse(string json)
    {
        if (Encoding.UTF8.GetByteCount(json) > MaxBytes)
            throw new InvalidDataException("powerops-contract exceeds 128 KiB");
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowDuplicateProperties = false });
            ValidateValues(doc.RootElement);
            var c = doc.RootElement.Deserialize<PlanContract>(Options);
            if (c?.SchemaVersion != 1) throw new InvalidDataException("powerops-contract: schemaVersion must be 1");
            foreach (var r in c.Roles ?? [])
            {
                foreach (var p in r.Privileges)
                {
                    Require(p.Name != null ? p.Table == null && p.Rights == null :
                        p.Table != null && p.Rights is { Length: > 0 } && p.Rights.All(s => SecurityRoles.Verbs.Contains(s.Replace(" ", ""), StringComparer.OrdinalIgnoreCase)),
                        "privileges need an explicit name or a table and standard rights");
                    Require(p.MaxDepth == null || SecurityRoles.Depth(p.MaxDepth) != null, "invalid maxDepth");
                }
            }
            foreach (var f in c.Flows ?? [])
            {
                Require(f.State is null or "on" or "off", "state must be on or off");
                foreach (var scope in new[] { f.TriggerScope, f.MaxTriggerScope })
                    Require(scope.ValueKind == JsonValueKind.Undefined || Scope(scope) != null, "invalid trigger scope");
            }
            foreach (var app in c.CanvasApps ?? [])
            {
                Require((app.AllowedHosts ?? []).Concat(app.ForbiddenHosts ?? []).All(h => Uri.CheckHostName(h) != UriHostNameType.Unknown),
                    "host rules require bare host names");
            }
            foreach (var test in c.FlowTests ?? [])
            {
                Require(test.File == null || RelativeCase(test.File), "flow test file must be a relative path");
                Require((test.RequiredCases ?? []).All(RelativeCase), "required cases must be relative case names");
            }
            return c;
        }
        catch (InvalidOperationException ex)
        {
            throw new InvalidDataException("invalid powerops-contract JSON string", ex);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"invalid powerops-contract JSON at {ex.Path ?? "$"} (line {ex.LineNumber})", ex);
        }
    }

    private static void ValidateValues(JsonElement value)
    {
        Require(value.ValueKind != JsonValueKind.Null, "omit optional fields instead of using null");
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var p in value.EnumerateObject()) ValidateValues(p.Value);
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) ValidateValues(item);
        if (value.ValueKind == JsonValueKind.String)
            Require(!string.IsNullOrWhiteSpace(value.GetString()) && !value.GetString()!.Any(char.IsControl), "expected nonempty single-line text");
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException($"powerops-contract: {message}");
    }

    [GeneratedRegex(@"(?:```+|~~~+)[ \t]*powerops-contract(?:\s|$)", RegexOptions.NonBacktracking)]
    private static partial Regex ContractMarker();

    private static void CheckComments(ReadOnlySpan<char> line, ref bool inComment)
    {
        while (!line.IsEmpty)
        {
            if (!inComment)
            {
                var open = line.IndexOf("<!--", StringComparison.Ordinal);
                if (open < 0) return;
                line = line[(open + 4)..];
                inComment = true;
            }
            var close = line.IndexOf("-->", StringComparison.Ordinal);
            Require(!ContractMarker().IsMatch(close < 0 ? line : line[..close]), "contract fence inside an HTML comment");
            if (close < 0) return;
            line = line[(close + 3)..];
            inComment = false;
        }
    }

    // Only a top-level Markdown fence binds. Leave the contents of fenced examples alone.
    internal static (int Start, int End, string? Json) Block(PlanDocument doc)
    {
        int start = -1, end = -1, width = 0;
        char marker = default;
        bool inComment = false;
        for (var i = doc.Close + 1; i < doc.Lines.Count; i++)
        {
            var raw = doc.Lines[i].TrimEnd('\r', '\n', ' ', '\t');
            var line = raw.TrimStart(' ');
            var topLevel = raw.Length - line.Length <= 3;
            var n = topLevel && line.Length > 0 && line[0] is '`' or '~'
                ? line.Length - line.TrimStart(line[0]).Length : 0;
            if (width > 0)
            {
                if (n >= width && line[0] == marker && n == line.Length)
                {
                    if (start >= 0 && end < 0) end = i;
                    width = 0;
                }
            }
            else if (!inComment && n >= 3 && (line[0] != '`' || !line[n..].Contains('`')))
            {
                width = n;
                marker = line[0];
                var info = line[n..].TrimStart(' ', '\t');
                if (info != "powerops-contract")
                {
                    Require(!info.StartsWith("powerops-contract ") && !info.StartsWith("powerops-contract\t"), "unexpected text after contract fence");
                    continue;
                }
                Require(start < 0, "duplicate block");
                start = i;
            }
            else
            {
                if (topLevel && line.StartsWith('>'))
                {
                    var quoted = line.AsSpan().TrimStart("> \t");
                    var matches = ContractMarker().EnumerateMatches(quoted);
                    Require(!matches.MoveNext() || matches.Current.Index != 0, "blockquoted contract fence");
                }
                CheckComments(raw, ref inComment);
            }
        }
        Require(start < 0 || end > start, "unclosed block");
        return (start, end, start < 0 ? null : string.Concat(doc.Lines.Skip(start + 1).Take(end - start - 1)));
    }
}