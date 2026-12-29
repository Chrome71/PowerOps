using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>
/// Reads Power Pages Enhanced Data Model files under <c>.powerpages-site/</c> (YAML site settings, web roles, and table permissions)
/// into <see cref="PowerPageComponent"/> records so PO019 to PO023 evaluate them alongside <c>powerpagecomponents/</c>.
/// </summary>
internal static partial class PowerPagesReader
{
    private const int SiteSettingType = 9;
    private const int WebRoleType = 11;
    private const int TablePermissionType = 18;

    [GeneratedRegex(@"(?:^|/)\.powerpages-site/website\.yml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebsitePath();

    [GeneratedRegex(@"(?:^|/)\.powerpages-site/site-settings/[^/]+\.sitesetting\.yml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SiteSettingPath();

    [GeneratedRegex(@"(?:^|/)\.powerpages-site/web-roles/[^/]+\.webrole\.yml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebRolePath();

    [GeneratedRegex(@"(?:^|/)\.powerpages-site/table-permissions/[^/]+\.tablepermission\.yml$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TablePermissionPath();

    internal static List<PowerPageComponent> ReadSiteFolder(SolutionFiles files, IEnumerable<string> paths)
    {
        var ordered = paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
        var siteIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var p in ordered.Where(p => WebsitePath().IsMatch(p)))
        {
            var doc = LoadYaml(files, p);
            var id = NormalizeYamlId(Text(doc, "adx_websiteid") ?? Text(doc, "id"));
            if (id is not null)
            {
                siteIds[SitePrefix(p)] = id;
            }
        }

        string ResolveSiteId(string path)
        {
            var prefix = SitePrefix(path);
            return siteIds.TryGetValue(prefix, out var id) ? id : $"site:{prefix.ToLowerInvariant()}";
        }

        var result = new List<PowerPageComponent>();

        foreach (var p in ordered.Where(p => SiteSettingPath().IsMatch(p)))
        {
            var doc = LoadYaml(files, p);
            var name = Text(doc, "adx_name") ?? Path.GetFileNameWithoutExtension(p);
            var id = NormalizeYamlId(Text(doc, "adx_sitesettingid") ?? Text(doc, "id")) ?? p;
            var siteId = ResolveSiteId(p);
            var active = IsActive(doc);
            var props = new Dictionary<string, object?> { ["value"] = Text(doc, "adx_value") ?? Text(doc, "value") };
            result.Add(new PowerPageComponent(id, SiteSettingType, name, siteId, active, ToElement(props), p));
        }

        foreach (var p in ordered.Where(p => WebRolePath().IsMatch(p)))
        {
            var doc = LoadYaml(files, p);
            var name = Text(doc, "adx_name") ?? Path.GetFileNameWithoutExtension(p);
            var id = NormalizeYamlId(Text(doc, "adx_webroleid") ?? Text(doc, "id")) ?? p;
            var siteId = ResolveSiteId(p);
            var active = IsActive(doc);
            var props = new Dictionary<string, object?>
            {
                ["anonymoususersrole"] = Bool(doc, "adx_anonymoususersrole") ?? Bool(doc, "anonymoususersrole") ?? false,
                ["authenticatedusersrole"] = Bool(doc, "adx_authenticatedusersrole") ?? Bool(doc, "authenticatedusersrole") ?? false,
            };
            result.Add(new PowerPageComponent(id, WebRoleType, name, siteId, active, ToElement(props), p));
        }

        foreach (var p in ordered.Where(p => TablePermissionPath().IsMatch(p)))
        {
            var doc = LoadYaml(files, p);
            var name = Text(doc, "adx_entityname") ?? Text(doc, "adx_name") ?? Path.GetFileNameWithoutExtension(p);
            var id = NormalizeYamlId(Text(doc, "adx_entitypermissionid") ?? Text(doc, "id")) ?? p;
            var siteId = ResolveSiteId(p);
            var active = IsActive(doc);
            var roles = ReadRoleIds(doc);
            var props = new Dictionary<string, object?>
            {
                ["entitylogicalname"] = Text(doc, "adx_entitylogicalname") ?? Text(doc, "entitylogicalname") ?? "",
                ["scope"] = Int(doc, "adx_scope") ?? Int(doc, "scope"),
                ["read"] = Bool(doc, "adx_read") ?? Bool(doc, "read") ?? false,
                ["write"] = Bool(doc, "adx_write") ?? Bool(doc, "write") ?? false,
                ["create"] = Bool(doc, "adx_create") ?? Bool(doc, "create") ?? false,
                ["delete"] = Bool(doc, "adx_delete") ?? Bool(doc, "delete") ?? false,
                ["append"] = Bool(doc, "adx_append") ?? Bool(doc, "append") ?? false,
                ["appendto"] = Bool(doc, "adx_appendto") ?? Bool(doc, "appendto") ?? false,
                ["parententitypermission"] = NormalizeYamlId(Text(doc, "adx_parententitypermission") ?? Text(doc, "parententitypermission")),
                ["adx_entitypermission_webrole"] = roles,
            };
            result.Add(new PowerPageComponent(id, TablePermissionType, name, siteId, active, ToElement(props), p));
        }

        return result;
    }

    private static string SitePrefix(string path)
    {
        var idx = path.IndexOf(".powerpages-site/", StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? path[..(idx + ".powerpages-site/".Length)] : "";
    }

    private static XElement LoadYaml(SolutionFiles files, string path) =>
        YamlXml.Convert(files.ReadText(path), n => files.Budget.CountNode(path, n));

    private static string? Text(XElement doc, string name) =>
        doc.Elements().FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase)) is { HasElements: false } el
            ? el.Value.Trim() is { Length: > 0 } v ? v : null
            : null;

    private static bool? Bool(XElement doc, string name) =>
        Text(doc, name) is { } s && bool.TryParse(s, out var b) ? b : null;

    private static int? Int(XElement doc, string name) =>
        Text(doc, name) is { } s && int.TryParse(s, out var i) ? i : null;

    private static bool IsActive(XElement doc) =>
        Int(doc, "statecode") is not 1;

    private static string? NormalizeYamlId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Equals("null", StringComparison.OrdinalIgnoreCase) || trimmed == "~")
        {
            return null;
        }

        return SolutionParser.NormalizeId(trimmed);
    }

    private static List<string> ReadRoleIds(XElement doc)
    {
        var list = new List<string>();
        foreach (var container in doc.Elements().Where(e => e.Name.LocalName.Equals("adx_entitypermission_webrole", StringComparison.OrdinalIgnoreCase)))
        {
            if (!container.HasElements)
            {
                if (NormalizeYamlId(container.Value) is { } id)
                {
                    list.Add(id);
                }
            }
            else
            {
                foreach (var child in container.Elements())
                {
                    if (NormalizeYamlId(child.Value) is { } id)
                    {
                        list.Add(id);
                    }
                }
            }
        }

        return list;
    }

    private static JsonElement ToElement(Dictionary<string, object?> props)
    {
        var json = JsonSerializer.Serialize(props);
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}