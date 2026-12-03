using System.Text.RegularExpressions;

using PowerOps.Core.Model;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Rules;

public sealed partial class PO007EnvironmentSpecificDefaultValue : IRule
{
    public string Id => "PO007";

    public Severity Severity => Severity.Warning;

    public string Title => "Environment variable default value looks environment-specific";

    public string Fix => "Leave the default empty and set the value per environment at deployment time, or use a default that is valid everywhere.";

    // The whole value, so an HTML body that holds a link is not a URL default.
    [GeneratedRegex(@"^https?://[^\s]+$", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    [GeneratedRegex(@"^\{?[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\}?$", RegexOptions.IgnoreCase)]
    private static partial Regex Guid();

    [GeneratedRegex(@"[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex GuidAnywhere();

    // Microsoft hosts that are the same in every tenant and environment; a sovereign-cloud or tenant host stays flagged.
    private static readonly HashSet<string> PublicMicrosoftHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "graph.microsoft.com", "login.microsoftonline.com", "login.windows.net", "manage.office.com", "make.powerapps.com", "make.powerautomate.com",
        "flow.microsoft.com", "us.flow.microsoft.com", "powerusers.microsoft.com",
    };

    private static readonly HashSet<string> LoginHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "login.microsoftonline.com", "login.windows.net",
    };

    private static readonly HashSet<string> MultiTenantLoginSegments = new(StringComparer.OrdinalIgnoreCase)
    {
        "common", "organizations", "consumers",
    };

    // Matches @<host> tokens anywhere in URLs/queries so UPNs and `@contoso.com` filters are caught; exemption below applies only in `$select`/`$expand` query values using single-identifier Graph/OData annotation syntax.
    [GeneratedRegex(@"@([a-z0-9-]+(?:\.[a-z0-9-]+)+)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex EmbeddedAtDomain();

    // Matches documented OData v4 annotations (`@odata.count`, `@odata.id`, etc.) and Graph property annotations (`@microsoft.graph.downloadUrl`) while excluding email/domain names (`@odata.org`, `@microsoft.graph.com`).
    [GeneratedRegex(@"^(?:[a-z0-9_]+)?@(?:odata\.(?:count|id|type|etag|context|nextLink|deltaLink|bind|media[a-z0-9_]*|associationLink|navigationLink|readLink|editLink|removed)|microsoft\.graph\.[a-z0-9_]+)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex GraphAnnotationToken();

    // Matches Graph findTenantInformationByDomainName(domainName='<domain>') function calls naming a specific tenant domain.
    [GeneratedRegex(@"findTenantInformationByDomainName\(\s*domainName\s*=\s*'[^'\s]+'\s*\)", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex GraphTenantByDomainPath();

    // Strips nested `$select=` / `select=` / `$expand=` / `expand=` prefixes inside Graph `$expand` projections so field order does not matter.
    [GeneratedRegex(@"^\$?(?:select|expand)=", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex NestedGraphProjectionPrefix();

    private static readonly HashSet<string> CommonDomainSuffixes = new(StringComparer.OrdinalIgnoreCase)
    {
        "com", "org", "net", "gov", "edu", "io", "co", "uk", "de", "us", "example",
    };

    private static bool IsGraphAnnotation(string token)
    {
        if (!GraphAnnotationToken().IsMatch(token))
        {
            return false;
        }

        var lastDot = token.LastIndexOf('.');
        return !token.Contains("@microsoft.graph.", StringComparison.OrdinalIgnoreCase)
            || lastDot < 0
            || !CommonDomainSuffixes.Contains(token[(lastDot + 1)..]);
    }

    // Matches tenant-specific SharePoint or Dataverse hosts embedded in a Graph/portal path or query (e.g. /sites/contoso.sharepoint.com:).
    [GeneratedRegex(@"\b[a-z0-9-]+\.(?:sharepoint\.(?:com|us|cn)|(?:api\.)?crm\d*\.(?:dynamics\.com|microsoftdynamics\.us|appsplatform\.us|dynamics\.cn))\b", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex EmbeddedTenantHost();

    // Matches Graph /domains/<domain> paths naming a specific domain while leaving the /domains collection endpoint quiet.
    [GeneratedRegex(@"(?:^|/)domains/[^/?#]+\.[^/?#]+", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex GraphDomainPath();

    // NonBacktracking: the backtracking engine took quadratic time on a long value of dots (R-3).
    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.NonBacktracking)]
    private static partial Regex Email();

    // The trimmed value is classified; null for an empty value or one that matches no pattern.
    private static string? Classify(string? value)
    {
        value = value?.Trim();
        return string.IsNullOrEmpty(value) ? null
            : Url().IsMatch(value) ? (IsPublicMicrosoftEndpoint(value) ? null : "a URL")
            : Guid().IsMatch(value) ? "a GUID"
            : Email().IsMatch(value) ? "an email address"
            : null;
    }

    /// <summary>
    /// True for an http(s) URL with no user info on a <see cref="PublicMicrosoftHosts"/> host that names no GUID, no embedded UPN or tenant host,
    /// no environment (a non-empty segment after <c>/environments/</c>), and on Entra login hosts uses only root, <c>/error</c>, or <c>common</c>/<c>organizations</c>/<c>consumers</c>.
    /// </summary>
    internal static bool IsPublicMicrosoftEndpoint(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)
            || u.UserInfo.Length > 0 || !PublicMicrosoftHosts.Contains(u.Host) || GuidAnywhere().IsMatch(u.AbsoluteUri))
        {
            return false;
        }

        var unescapedPath = Uri.UnescapeDataString(u.AbsolutePath);
        var unescapedFragment = Uri.UnescapeDataString(u.Fragment);
        if (EmbeddedAtDomain().IsMatch(unescapedPath) || EmbeddedAtDomain().IsMatch(unescapedFragment))
        {
            return false;
        }

        var isGraph = string.Equals(u.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(u.Query))
        {
            foreach (var part in u.Query[1..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                var key = Uri.UnescapeDataString(eq < 0 ? part : part[..eq]);
                var val = eq < 0 ? "" : Uri.UnescapeDataString(part[(eq + 1)..]);
                if (EmbeddedAtDomain().IsMatch(key))
                {
                    return false;
                }

                if (isGraph && (key.Equals("$select", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("select", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("$expand", StringComparison.OrdinalIgnoreCase)
                    || key.Equals("expand", StringComparison.OrdinalIgnoreCase)))
                {
                    foreach (var rawToken in val.Split([',', '(', ')', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var token = NestedGraphProjectionPrefix().Replace(rawToken, "");
                        if (EmbeddedAtDomain().IsMatch(token) && !IsGraphAnnotation(token))
                        {
                            return false;
                        }
                    }
                }
                else if (EmbeddedAtDomain().IsMatch(val))
                {
                    return false;
                }
            }
        }

        if (EmbeddedTenantHost().IsMatch(u.AbsolutePath + u.Query))
        {
            return false;
        }

        if (isGraph && (GraphDomainPath().IsMatch(unescapedPath) || GraphTenantByDomainPath().IsMatch(unescapedPath)))
        {
            return false;
        }

        if (LoginHosts.Contains(u.Host))
        {
            var segments = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length > 0
                && !MultiTenantLoginSegments.Contains(segments[0])
                && !(segments.Length == 1 && string.Equals(segments[0], "error", StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        var at = u.AbsolutePath.IndexOf("/environments/", StringComparison.OrdinalIgnoreCase);
        return at < 0 || u.AbsolutePath.Length == at + "/environments/".Length;
    }

    public IEnumerable<Finding> Evaluate(Solution solution)
    {
        foreach (var v in solution.EnvironmentVariables)
        {
            if (Classify(v.DefaultValue) is { } kind)
            {
                yield return new Finding(Id, Severity, $"Environment variable '{v.SchemaName}' has a default value that looks like {kind}.", v.File, v.SchemaName);
            }
        }

        // A default held in a flow is left to the definition's finding when it is the definition's own. Flows that repeat one default give one finding, on the first of them. The finding never holds the value.
        var definitions = solution.EnvironmentVariables.GroupBy(v => v.SchemaName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Select(v => v.DefaultValue).ToList(), StringComparer.OrdinalIgnoreCase);
        var held = RuleHelpers.CloudFlows(solution)
            .SelectMany(x => x.Flow.EnvironmentVariableDefaults.Select(d => (x.Workflow, d.SchemaName, Kind: Classify(d.Value), d.Value, d.Line)))
            .Where(x => x.Kind is not null
                && !(definitions.TryGetValue(x.SchemaName, out var defaults)
                    && defaults.Any(def => def is not null && Key(x.Kind, def) == Key(x.Kind, x.Value))))
            .GroupBy(x => (Schema: x.SchemaName.ToUpperInvariant(), Key: Key(x.Kind!, x.Value)));
        foreach (var g in held)
        {
            var (w, schema, kind, _, line) = g.First();
            var others = g.Select(x => x.Workflow.File).Distinct(StringComparer.Ordinal).Count() - 1;
            var who = others == 0 ? $"Flow '{w.Name}' holds" : $"Flow '{w.Name}' and {others} other {(others == 1 ? "flow" : "flows")} hold";
            yield return new Finding(Id, Severity, $"{who} a default for environment variable '{schema}' that looks like {kind}.", w.File, schema) { Line = line };
        }
    }

    /// <summary>
    /// The trimmed value as compared for its kind: a URL's scheme and host ignore case and its user info, path, query and fragment don't, a GUID is normalized,
    /// and anything else, an email address included, compares as written.
    /// </summary>
    private static string Key(string kind, string value)
    {
        value = value.Trim();
        return kind switch
        {
            "a URL" when Url().IsMatch(value) => LowerSchemeAndHost(value),
            "a GUID" => SolutionParser.NormalizeId(value) ?? value,
            _ => value,
        };
    }

    /// <summary>The URL with its scheme and host (with any port) in lower case: the authority ends at the first <c>/</c>, <c>?</c> or <c>#</c>, and user info before its last <c>@</c> is kept as written.</summary>
    internal static string LowerSchemeAndHost(string url)
    {
        var start = url.IndexOf("://", StringComparison.Ordinal) + 3;
        var end = url.IndexOfAny(['/', '?', '#'], start);
        end = end < 0 ? url.Length : end;
        var host = url.LastIndexOf('@', end - 1, end - start) + 1;
        host = host == 0 ? start : host;
        return url[..start].ToLowerInvariant() + url[start..host] + url[host..end].ToLowerInvariant() + url[end..];
    }
}