using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

using PowerOps.Core.Flows;
using PowerOps.Core.Model;
using PowerOps.Core.Output;

namespace PowerOps.Core.Rules;

internal static partial class RuleHelpers
{
    /// <summary>The Fix sentence shared by PO006 and PO014.</summary>
    public const string HardCodedUrlFix = "Remove the URL where the platform can use the current environment, otherwise read it from an environment variable whose value is set per environment at deployment.";

    // Complete Dataverse and SharePoint host patterns anchored end-to-end; authority extraction is structural in FindEnvironmentUrls.
    [GeneratedRegex(@"^[a-z0-9-]+\.(?:api\.)?crm\d*\.(?:dynamics\.com|microsoftdynamics\.us|appsplatform\.us|dynamics\.cn)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex DataverseHost();

    [GeneratedRegex(@"^[a-z0-9-]+\.sharepoint\.(?:com|us|cn)$", RegexOptions.IgnoreCase | RegexOptions.NonBacktracking)]
    private static partial Regex SharePointHost();

    /// <summary>Finds Dataverse environment URLs and SharePoint site/team URLs in <paramref name="text"/> using RFC 3986 + WDL-aware authority boundaries.</summary>
    internal static IEnumerable<string> FindEnvironmentUrls(string text)
    {
        var searchFrom = 0;
        while (searchFrom < text.Length)
        {
            var sep = text.IndexOf("://", searchFrom, StringComparison.Ordinal);
            if (sep < 0)
            {
                yield break;
            }

            var schemeLen = sep >= 5 && text.AsSpan(sep - 5, 5).Equals("https", StringComparison.OrdinalIgnoreCase)
                ? 5
                : sep >= 4 && text.AsSpan(sep - 4, 4).Equals("http", StringComparison.OrdinalIgnoreCase)
                    ? 4
                    : 0;
            searchFrom = sep + 3;
            if (schemeLen == 0)
            {
                continue;
            }

            var schemeStart = sep - schemeLen;
            if (schemeStart > 0)
            {
                var prev = text[schemeStart - 1];
                if (char.IsLetterOrDigit(prev) || prev is '+' or '-' or '.')
                {
                    continue;
                }
            }

            var scheme = text.Substring(schemeStart, schemeLen);
            var authStart = sep + 3;
            var authEnd = authStart;
            var parenDepth = 0;
            while (authEnd < text.Length)
            {
                var c = text[authEnd];
                if (c == '(')
                {
                    parenDepth++;
                }
                else if (c == ')')
                {
                    if (parenDepth == 0)
                    {
                        break;
                    }

                    parenDepth--;
                }
                else if (char.IsWhiteSpace(c)
                    || c is '/' or '?' or '#' or '"' or '\'' or '<' or '>' or '[' or ']' or '{' or '}' or '\\' or '`' or '&' or '='
                    || (c == '@' && authEnd + 1 < text.Length && text[authEnd + 1] == '{')
                    || (c == ':' && authEnd + 2 < text.Length && text[authEnd + 1] == '/' && text[authEnd + 2] == '/'))
                {
                    break;
                }

                authEnd++;
            }

            if (authEnd == authStart)
            {
                continue;
            }

            var rawAuth = text.AsSpan(authStart, authEnd - authStart);
            var atIdx = rawAuth.IndexOf('@');
            var hostStartInRaw = atIdx >= 0 ? atIdx + 1 : 0;
            var hostPortSpan = rawAuth[hostStartInRaw..];
            var delimIdx = hostPortSpan.IndexOfAny(',', ';');
            if (delimIdx >= 0)
            {
                authEnd = authStart + hostStartInRaw + delimIdx;
                hostPortSpan = hostPortSpan[..delimIdx];
            }

            searchFrom = Math.Max(searchFrom, authEnd);
            var hasUrlContinuation = authEnd < text.Length && text[authEnd] is '/' or '?' or '#';
            if (!hasUrlContinuation)
            {
                var end = hostPortSpan.Length;
                while (end > 0 && hostPortSpan[end - 1] is '.' or '!')
                {
                    end--;
                }

                hostPortSpan = hostPortSpan[..end];
            }

            if (hostPortSpan.IsEmpty)
            {
                continue;
            }

            var hostPort = hostPortSpan.ToString();
            string host;
            string? port = null;
            var colonIdx = hostPort.IndexOf(':');
            if (colonIdx >= 0)
            {
                host = hostPort[..colonIdx];
                var portSpan = hostPort.AsSpan(colonIdx + 1);
                if (portSpan.IsEmpty)
                {
                    continue;
                }

                var digits = true;
                foreach (var ch in portSpan)
                {
                    if (!char.IsAsciiDigit(ch))
                    {
                        digits = false;
                        break;
                    }
                }

                if (!digits || !int.TryParse(portSpan, NumberStyles.None, CultureInfo.InvariantCulture, out var portNum) || portNum is < 1 or > 65535)
                {
                    continue;
                }

                port = hostPort[(colonIdx + 1)..];
            }
            else
            {
                host = hostPort;
            }

            if (host.EndsWith('.'))
            {
                host = host[..^1];
            }

            var cleanAuthority = port is null ? host : $"{host}:{port}";
            if (!host.StartsWith("globaldisco.", StringComparison.OrdinalIgnoreCase) && DataverseHost().IsMatch(host))
            {
                yield return $"{scheme}://{cleanAuthority}";
                continue;
            }

            if (SharePointHost().IsMatch(host) && authEnd < text.Length && text[authEnd] == '/')
            {
                var rest = text.AsSpan(authEnd);
                const int prefixLen = 7; // "/sites/" or "/teams/"
                if (rest.StartsWith("/sites/", StringComparison.OrdinalIgnoreCase) || rest.StartsWith("/teams/", StringComparison.OrdinalIgnoreCase))
                {
                    var siteEnd = authEnd + prefixLen;
                    var siteParenDepth = 0;
                    while (siteEnd < text.Length)
                    {
                        var c = text[siteEnd];
                        if (c == '(')
                        {
                            siteParenDepth++;
                        }
                        else if (c == ')')
                        {
                            if (siteParenDepth == 0)
                            {
                                break;
                            }

                            siteParenDepth--;
                        }
                        else if (char.IsWhiteSpace(c)
                            || c is '/' or '"' or '\'' or '?' or '#' or '<' or '>' or ',' or ';' or '&' or ']' or '{' or '}' or '\\' or '`'
                            || (c == '@' && siteEnd + 1 < text.Length && text[siteEnd + 1] == '{')
                            || (c == ':' && siteEnd + 2 < text.Length && text[siteEnd + 1] == '/' && text[siteEnd + 2] == '/'))
                        {
                            break;
                        }

                        siteEnd++;
                    }

                    searchFrom = Math.Max(searchFrom, siteEnd);
                    var hasSiteContinuation = siteEnd < text.Length && text[siteEnd] is '/' or '?' or '#';
                    var trimmedSiteEnd = siteEnd;
                    if (!hasSiteContinuation)
                    {
                        while (trimmedSiteEnd > authEnd + prefixLen && text[trimmedSiteEnd - 1] is '.' or '!')
                        {
                            trimmedSiteEnd--;
                        }
                    }

                    if (trimmedSiteEnd > authEnd + prefixLen)
                    {
                        yield return $"{scheme}://{cleanAuthority}{text[authEnd..trimmedSiteEnd]}";
                    }
                }
            }
        }
    }

    private static readonly ConditionalWeakTable<Solution, List<(Workflow Workflow, FlowDefinition Flow)>> Parsed = new();

    /// <summary>Modern cloud flows (category 5) with clientdata, parsed once per solution and kept while the solution lives, so the rules that call it share one parse. Invalid JSON throws InvalidDataException naming the flow file, and nothing is kept.</summary>
    public static IEnumerable<(Workflow Workflow, FlowDefinition Flow)> CloudFlows(Solution s) =>
        Parsed.GetValue(s, static s => s.Workflows
            .Where(w => w.Category == 5 && w.ClientData is not null)
            .Select(w =>
            {
                try
                {
                    return (w, FlowDefinition.Parse(w.ClientData!));
                }
                catch (InvalidDataException e) when (!e.Message.StartsWith($"{w.File}:", StringComparison.Ordinal))
                {
                    throw new InvalidDataException($"{w.File}: {e.Message}", e);
                }
            })
            .ToList());

    /// <summary>Parses cloud flows via <see cref="CloudFlows"/> and rejects any flow with a malformed <see cref="FlowDefinition.EnvelopeError"/>.</summary>
    public static List<(Workflow Workflow, FlowDefinition Flow)> ValidatedCloudFlows(Solution s, string? solutionPath = null)
    {
        List<(Workflow Workflow, FlowDefinition Flow)> flows;
        try
        {
            flows = CloudFlows(s).ToList();
        }
        catch (InvalidDataException e) when (!string.IsNullOrEmpty(solutionPath) && !e.Message.StartsWith($"{solutionPath}:", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{solutionPath}: {e.Message}", e);
        }

        foreach (var (w, f) in flows)
        {
            if (f.EnvelopeError is { } envelopeError)
            {
                var msg = $"{w.File}: {envelopeError}";
                throw new InvalidDataException(string.IsNullOrEmpty(solutionPath) ? msg : $"{solutionPath}: {msg}");
            }
        }

        return flows;
    }

    /// <summary>Indexes local modern cloud flows (category 5) by normalized workflow id so PO004 and Inventory share child-flow eligibility.</summary>
    internal static Dictionary<string, Workflow> LocalCloudFlowsById(Solution s)
    {
        var map = new Dictionary<string, Workflow>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in s.Workflows)
        {
            if (w.Category == 5 && !string.IsNullOrWhiteSpace(w.Id))
            {
                map.TryAdd(FlowDefinition.NormalizeChildId(w.Id), w);
            }
        }

        return map;
    }

    /// <summary>True when a MissingDependency names this schema name or id as required: another solution provides it.</summary>
    public static bool IsDeclared(Solution s, string value)
    {
        var normalized = FlowDefinition.NormalizeChildId(value);
        return s.MissingDependencies.Any(d =>
            string.Equals(d.Required.SchemaName, value, StringComparison.OrdinalIgnoreCase)
            || (d.Required.Id is { } id && (string.Equals(id, value, StringComparison.OrdinalIgnoreCase) || string.Equals(FlowDefinition.NormalizeChildId(id), normalized, StringComparison.OrdinalIgnoreCase))));
    }

    /// <summary>True when a MissingDependency of workflow type (<c>29</c>) declares <paramref name="childId"/>; when <c>Required.Id</c> is present, it is authoritative over <c>SchemaName</c>.</summary>
    public static bool IsDeclaredWorkflow(Solution s, string childId)
    {
        var normalized = FlowDefinition.NormalizeChildId(childId);
        return s.MissingDependencies.Any(d =>
            string.Equals(d.Required.Type, "29", StringComparison.Ordinal)
            && string.Equals(FlowDefinition.WorkflowKey(d.Required.Id, d.Required.SchemaName), normalized, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Every schema name and id that a MissingDependency names as required, built once so a rule can test many values without a scan each.</summary>
    public static HashSet<string> DeclaredNames(Solution s)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in s.MissingDependencies)
        {
            if (d.Required.SchemaName is { } schema)
            {
                names.Add(schema);
            }

            if (d.Required.Id is { } id)
            {
                names.Add(id);
            }
        }

        return names;
    }

    /// <summary>Resolved lower-case connector id for <paramref name="a"/>, falling back from parser-time resolution to <see cref="InventoryReport.HostConnector"/> or a leading-slash segment.</summary>
    internal static string? ActionConnector(FlowAction a, FlowDefinition flow) =>
        InventoryReport.IsNonConnectorBuiltIn(a.Type)
            ? null
            : a.ResolvedConnector
                ?? InventoryReport.HostConnector(a.Type, a.ApiId, a.ConnectionName, flow, out _)
                ?? (a.ApiId is { } id && id.StartsWith('/') ? InventoryReport.Segment(id) : null);
}