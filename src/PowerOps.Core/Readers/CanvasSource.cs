using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>
/// The formulas of a canvas app's `Src/*.pa.yaml` files, from a `Src` folder (YAML layout) or from inside an `.msapp` (XML layouts),
/// and the hosts its `Properties.json` and `References/DataSources.json` name (C1).
/// </summary>
internal static class CanvasSource
{
    internal enum SourceKind { EditorState, Readable, Unrecognized }

    // YAML scalars and unknown layouts can parse without yielding any controls. A screen without formulas is valid.
    internal static SourceKind Classify(string path, XElement doc)
    {
        static bool IsMapping(XElement e) => e.HasElements || string.IsNullOrWhiteSpace(e.Value);

        var roots = doc.Elements().Where(e => e.Name.LocalName is "App" or "Screens" or "ComponentDefinitions").ToList();
        if (path.EndsWith("_EditorState.pa.yaml", StringComparison.OrdinalIgnoreCase))
        {
            // A source-bearing file in an excluded location cannot contribute to a complete digest.
            return roots.Count == 0 ? SourceKind.EditorState : SourceKind.Unrecognized;
        }

        var recognized = roots.Count > 0 && roots.DistinctBy(e => e.Name).Count() == roots.Count
            && roots.All(e => e.Name.LocalName == "App" ? IsMapping(e) : e.HasElements && e.Elements().All(IsMapping));
        return recognized ? SourceKind.Readable : SourceKind.Unrecognized;
    }

    /// <summary>
    /// The formulas of one `.pa.yaml` file converted by <see cref="YamlXml"/>: the property values starting with `=` of the app, each screen, each component and their nested controls,
    /// each with the path of controls down to it and the <paramref name="member"/> of an `.msapp` it came from.
    /// </summary>
    public static IEnumerable<CanvasFormula> Formulas(XElement top, string app, string file, string? member = null)
    {
        var holders = new[] { top.Element("App") }
            .Concat(top.Element("Screens")?.Elements() ?? [])
            .Concat(top.Element("ComponentDefinitions")?.Elements() ?? []);
        foreach (var root in holders.OfType<XElement>())
        {
            var container = XmlConvert.DecodeName(root.Name.LocalName);
            foreach (var (holder, path) in Controls(root, PathName(root)))
            {
                foreach (var property in holder.Element("Properties")?.Elements() ?? [])
                {
                    if (!property.HasElements && property.Value.StartsWith('='))
                    {
                        yield return new CanvasFormula(app, XmlConvert.DecodeName(holder.Name.LocalName), XmlConvert.DecodeName(property.Name.LocalName), property.Value.TrimEnd(), file, container)
                        {
                            Member = member,
                            ControlPath = path,
                        };
                    }
                }
            }
        }
    }

    /// <summary>The element itself, then its nested controls (each `Children` item holds one control element), in document order, each with its path from the root.</summary>
    private static IEnumerable<(XElement Control, string Path)> Controls(XElement control, string path) =>
        control.Elements("Children").SelectMany(c => c.Elements()).SelectMany(c => Controls(c, path + "/" + PathName(c))).Prepend((control, path));

    // The decoded name, escaped so that a `/` in it can't make two paths read the same.
    private static string PathName(XElement e) => XmlConvert.DecodeName(e.Name.LocalName).Replace("%", "%25", StringComparison.Ordinal).Replace("/", "%2F", StringComparison.Ordinal);

    /// <summary>What one `.msapp` gives: `Formulas` is null when it holds no `Src/*.pa.yaml` (or is not a zip), whatever its JSON entries hold.</summary>
    public sealed record MsappContent(List<CanvasFormula>? Formulas, List<CanvasPackageHost> Hosts);

    /// <summary>The two package entries read for hosts (C1); every other entry outside `Src/*.pa.yaml` is never opened.</summary>
    public static readonly IReadOnlyList<string> HostEntries = ["Properties.json", "References/DataSources.json"];

    private static bool IsSource(string name) => name.StartsWith("Src/", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".pa.yaml", StringComparison.OrdinalIgnoreCase);

    private static bool IsHostEntry(string name) => HostEntries.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The formulas of the `Src/*.pa.yaml` entries of an `.msapp` held in memory (null when it has none or is not a zip: no `PK` signature, as an empty file or a Git LFS pointer), and the hosts
    /// its `Properties.json` and `References/DataSources.json` name. Only those entries are opened, in memory, sources first, each kind in ordinal name order;
    /// `Controls/` and the other JSON are never read. Each formula's file and each host's package is <paramref name="path"/>.
    /// </summary>
    /// <exception cref="InvalidDataException">The package is not a zip, is over a cap, or an entry is malformed; the message starts with <paramref name="path"/> (and the entry name, for one entry).</exception>
    /// <param name="unread">Names of source members whose YAML has no supported app, screen or component structure.</param>
    /// <param name="source">When set, receives each source entry's name and converted document, in the same order, so a caller can digest the source (diff).</param>
    public static MsappContent ReadMsapp(byte[] bytes, string path, string app, ReadBudget budget, List<string> unread, Action<string, XElement>? source = null)
    {
        if (bytes.Length < 2 || bytes[0] != (byte)'P' || bytes[1] != (byte)'K')
        {
            return new MsappContent(null, []);
        }

        try
        {
            using var memory = new MemoryStream(bytes);
            ZipGuard.Check(memory, path, budget);
            using var zip = new ZipArchive(memory, ZipArchiveMode.Read);

            // Everything but the source files and the two host entries is never read.
            var kept = ZipReader.Entries(zip.Entries, path, budget, name => IsSource(name) || IsHostEntry(name));
            var formulas = new List<CanvasFormula>();
            var hasSource = false;
            foreach (var (name, entry) in kept.Where(e => IsSource(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                var doc = ReadEntry<XElement>(entry, $"{path}: {name}", budget, text => [YamlXml.Convert(text, n => budget.CountNode($"{path}: {name}", n))])[0];
                var kind = Classify(name, doc);
                if (kind == SourceKind.EditorState)
                {
                    continue;
                }

                hasSource = true;
                if (kind == SourceKind.Unrecognized)
                {
                    unread.Add(name);
                }
                else
                {
                    source?.Invoke(name, doc);
                }

                formulas.AddRange(Formulas(doc, app, path, name));
            }

            var hosts = new List<CanvasPackageHost>();
            foreach (var (name, entry) in kept.Where(e => IsHostEntry(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal))
            {
                hosts.AddRange(ReadEntry(entry, $"{path}: {name}", budget, text => Hosts(text, app, path, name, $"{path}: {name}", budget)));
            }

            return new MsappContent(hasSource ? formulas : null, hosts);
        }
        // The library's own errors for a package that is not a zip, is truncated or uses a method it cannot read.
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException && !e.Message.StartsWith(path + ": ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    // One entry, under the per-file cap (declared and actual) and the solution's byte budget.
    private static List<T> ReadEntry<T>(ZipArchiveEntry entry, string name, ReadBudget budget, Func<string, List<T>> parse)
    {
        try
        {
            if (entry.Length > budget.MaxFileBytes)
            {
                throw new InvalidDataException($"{name}: larger than {budget.MaxFileBytes / (1024 * 1024)} MB.");
            }

            return parse(SolutionParser.ReadCapped(entry.Open(), name, budget));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException && !e.Message.StartsWith(name + ": ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{name}: {e.Message}", e);
        }
    }

    /// <summary>The hosts distinct and in ordinal order of app, package, entry, host and property.</summary>
    public static List<CanvasPackageHost> Sorted(IEnumerable<CanvasPackageHost> hosts) =>
        [.. hosts.Distinct()
            .OrderBy(h => h.App, StringComparer.Ordinal)
            .ThenBy(h => h.PackageFile, StringComparer.Ordinal)
            .ThenBy(h => h.Entry, StringComparer.Ordinal)
            .ThenBy(h => h.Host, StringComparer.Ordinal)
            .ThenBy(h => h.Property, StringComparer.Ordinal)];

    // The keys whose text value is read as an http(s) URL: environment, data-source and service addresses as `Properties.json` and `References/DataSources.json` write them.
    // `iconUri`, schema ids and the WADL text of a connector are not among them, so the static hosts they name are never read.
    private static readonly HashSet<string> UrlKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "InstanceUrl", "EnvironmentUrl", "OrganizationUrl", "ServiceUrl", "ServiceUri", "SiteUrl", "SiteUri", "Url", "Uri", "BaseUrl", "BaseUri",
        "Endpoint", "EndpointUrl", "WebUrl", "DocumentUri", "DatasetName", "Dataset", "ApiId", "RuntimeUrl", "Host", "HostName", "Server",
    };

    // The keys whose value may also be a bare host name, with no scheme.
    private static readonly HashSet<string> BareHostKeys = new(StringComparer.OrdinalIgnoreCase) { "Host", "HostName", "Server" };

    // Hosts of documents and schemas, never of an environment or data source; a known key holding one is skipped.
    private static readonly HashSet<string> StaticHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "schemas.microsoft.com", "schemas.xmlsoap.org", "www.w3.org", "w3.org", "json-schema.org", "schema.org", "json.schemastore.org", "wadl.dev.java.net", "connectoricons-prod.azureedge.net",
    };

    // Keys whose whole value (text, object or array) describes an icon or a schema, never an environment or data source: it is not walked, so a generic `Url` inside it is not a host.
    private static readonly HashSet<string> MetadataKeys = new(StringComparer.OrdinalIgnoreCase) { "$schema", "iconUri", "iconUrl", "icon", "icons" };

    // How many levels of JSON held as text (as `LocalDatabaseReferences` is) are read; each level is a part of the entry, so the work stays a small multiple of its size.
    private const int MaxEmbeddedJson = 4;

    /// <summary>
    /// The hosts that the JSON text of a package entry names under a known key (see <see cref="UrlKeys"/>), at any depth, and inside text values that hold JSON themselves;
    /// the value of an icon or schema key (see <see cref="MetadataKeys"/>) is not read for hosts. Each JSON value of the document, below such a key too, counts as one node against <paramref name="budget"/>,
    /// and each host kept counts its host name and property path against the budget's <see cref="ReadBudget.MaxHostChars"/>; the path is built only for a host kept, after its length is charged.
    /// </summary>
    /// <exception cref="InvalidDataException">The text is not valid JSON, a key is not valid UTF-16 text, or a budget is spent; the message starts with <paramref name="errorName"/>.</exception>
    internal static List<CanvasPackageHost> Hosts(string json, string app, string packageFile, string entry, string errorName, ReadBudget budget)
    {
        var found = new List<CanvasPackageHost>();
        // The keys and array indexes from the entry's root to the value being read; a path string is made only for a host kept (H2).
        var segments = new List<(string? Key, int Index)>();
        try
        {
            using var doc = JsonDocument.Parse(json.TrimStart('﻿'));
            Walk(doc.RootElement, null, 0);
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{errorName}: {e.Message}", e);
        }

        return found;

        void Walk(JsonElement e, string? key, int embedded)
        {
            budget.CountNode(errorName);
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                    {
                        var name = Name(p, errorName);
                        if (MetadataKeys.Contains(name))
                        {
                            // Not read for hosts, but the document already holds its values, so each is charged as any other.
                            CountAll(p.Value);
                            continue;
                        }

                        segments.Add((name, 0));
                        Walk(p.Value, name, embedded);
                        segments.RemoveAt(segments.Count - 1);
                    }

                    break;
                case JsonValueKind.Array:
                    var i = 0;
                    foreach (var item in e.EnumerateArray())
                    {
                        segments.Add((null, i++));
                        Walk(item, key, embedded);
                        segments.RemoveAt(segments.Count - 1);
                    }

                    break;
                case JsonValueKind.String:
                    if (Text(e) is not { } text)
                    {
                        break;
                    }

                    if (key is not null && UrlKeys.Contains(key))
                    {
                        if (HostOf(text, BareHostKeys.Contains(key)) is { } host && !StaticHosts.Contains(host))
                        {
                            // Charged from the segments' lengths, so a path over the budget is refused before it is built.
                            budget.CountHostChars(errorName, host.Length + PropertyPathLength(segments));
                            found.Add(new CanvasPackageHost(app, packageFile, entry, host, PropertyPath(segments)));
                        }
                    }
                    else if (embedded < MaxEmbeddedJson && text.TrimStart() is ['{', ..] or ['[', ..])
                    {
                        JsonDocument inner;
                        try
                        {
                            inner = JsonDocument.Parse(text);
                        }
                        catch (JsonException)
                        {
                            break; // text that only starts like JSON
                        }

                        using (inner)
                        {
                            Walk(inner.RootElement, key, embedded + 1);
                        }
                    }

                    break;
            }
        }

        // Each value below a metadata key, charged to the node budget and not read otherwise (its text is not parsed as JSON). The document's depth limit bounds the recursion.
        void CountAll(JsonElement e)
        {
            budget.CountNode(errorName);
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var p in e.EnumerateObject())
                    {
                        CountAll(p.Value);
                    }

                    break;
                case JsonValueKind.Array:
                    foreach (var item in e.EnumerateArray())
                    {
                        CountAll(item);
                    }

                    break;
            }
        }

        // A key that is not valid UTF-16 text (a lone surrogate escape) throws InvalidOperationException from Name; the entry is refused with its name, as malformed JSON is.
        static string Name(JsonProperty p, string errorName)
        {
            try
            {
                return p.Name;
            }
            catch (InvalidOperationException e)
            {
                throw new InvalidDataException($"{errorName}: a JSON key is not valid UTF-16 text.", e);
            }
        }

        // A string that is not valid UTF-16 text throws InvalidOperationException from GetString.
        static string? Text(JsonElement e)
        {
            try
            {
                return e.GetString();
            }
            catch (InvalidOperationException)
            {
                return null;
            }
        }
    }

    /// <summary>The length of <see cref="PropertyPath"/> for <paramref name="segments"/>, found without building it: each escaped key or index, and a separator between each two.</summary>
    internal static long PropertyPathLength(List<(string? Key, int Index)> segments)
    {
        long length = Math.Max(segments.Count - 1, 0);
        foreach (var (key, index) in segments)
        {
            if (key is null)
            {
                var digits = 1;
                for (var rest = index; rest >= 10; rest /= 10)
                {
                    digits++;
                }

                length += digits;
            }
            else
            {
                length += key.Length;
                foreach (var c in key)
                {
                    if (c is '~' or '/')
                    {
                        length++; // `~0` or `~1`
                    }
                }
            }
        }

        return length;
    }

    /// <summary>The keys and indexes joined by `/`, with RFC 6901 escapes, so a key holding `/` (or `~`) can't pass for two keys.</summary>
    internal static string PropertyPath(List<(string? Key, int Index)> segments)
    {
        var path = new StringBuilder();
        for (var i = 0; i < segments.Count; i++)
        {
            // By position, not by `path.Length`: a leading empty key still needs its separator, or `{"": {"Url": …}}` passes for `{"Url": …}`.
            if (i > 0)
            {
                path.Append('/');
            }

            var (key, index) = segments[i];
            if (key is null)
            {
                path.Append(index.ToString(CultureInfo.InvariantCulture));
            }
            else
            {
                path.Append(key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal));
            }
        }

        return path.ToString();
    }

    /// <summary>The lowercased host of an absolute http or https URL (no port, path, query or credentials), or of a bare host name when <paramref name="bare"/>; null for anything else.</summary>
    internal static string? HostOf(string value, bool bare)
    {
        var v = value.Trim();
        if (v.Length == 0)
        {
            return null;
        }

        if (Uri.TryCreate(v, UriKind.Absolute, out var uri))
        {
            return (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp) && Normal(uri.IdnHost) is { } host ? host : null;
        }

        return bare && Uri.CheckHostName(v) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6 ? Normal(v) : null;

        static string? Normal(string host) => host.TrimEnd('.').ToLowerInvariant() is { Length: > 0 } h ? h : null;
    }
}