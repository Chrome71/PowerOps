using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace PowerOps.Core.Readers;

/// <summary>Deterministic canonical XML normalization and SHA-256 digests for structural diffing (canonicalizerVersion 6: app-module components are order-invariant, workflow digests encode StateCode/ModernFlowType/ClientData with workflow action-map member order preserved, JSON floats and leading-zero/huge zero exponents use canonical decimals, and case-colliding JSON key order is preserved).</summary>
internal static class CanonicalXml
{
    public const int CanonicalizerVersion = 6;

    public static string Sha256(string text) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    /// <summary>Returns canonical compact XML: comments/PIs/insignificant whitespace and namespace declarations dropped, attributes sorted per element, child order preserved.</summary>
    public static string CanonicalText(XElement element) =>
        Normalize(element).ToString(SaveOptions.DisableFormatting);

    public static string TableSettingsDigest(XElement entity)
    {
        var clone = new XElement(entity);
        clone.Elements("FormXml").Remove();
        clone.Elements("SavedQueries").Remove();
        clone.Elements("RibbonDiffXml").Remove();
        foreach (var e in clone.Element("EntityInfo")?.Elements("entity") ?? [])
        {
            e.Elements("attributes").Remove();
        }

        return Sha256(CanonicalText(clone));
    }

    /// <summary>
    /// A form's digest, the digest with every `label`'s `description` removed, and those descriptions ("" when absent) in document order:
    /// a managed export can empty a label's description, which diff then tells from a real edit.
    /// </summary>
    public static (string Digest, string StructureDigest, IReadOnlyList<string> LabelDescriptions) FormLabelCanonical(XElement form)
    {
        var clone = new XElement(form);
        var labels = clone.Descendants().Where(e => e.Name.LocalName.Equals("label", StringComparison.OrdinalIgnoreCase)).ToList();
        var descriptions = labels.Select(l => (string?)l.Attribute("description") ?? "").ToList();
        labels.ForEach(l => l.Attribute("description")?.Remove());
        return (Sha256(CanonicalText(form)), Sha256(CanonicalText(clone)), descriptions);
    }

    public static (string SettingsDigest, string Digest) ColumnDigests(XElement attribute)
    {
        var digest = Sha256(CanonicalText(attribute));
        var clone = new XElement(attribute);
        clone.Elements("Type").Remove();
        clone.Elements("RequiredLevel").Remove();
        return (Sha256(CanonicalText(clone)), digest);
    }

    public static (string SettingsDigest, string Digest) RelationshipDigests(XElement relationship)
    {
        var digest = Sha256(CanonicalText(relationship));
        var clone = new XElement(relationship);
        clone.Elements("EntityRelationshipType").Remove();
        clone.Elements("ReferencingEntityName").Remove();
        clone.Elements("ReferencedEntityName").Remove();
        return (Sha256(CanonicalText(clone)), digest);
    }

    public static (string SettingsDigest, string BodyDigest) RoleDigests(XElement role)
    {
        var bodyClone = new XElement(role);
        bodyClone.Elements("RolePrivileges").Remove();
        var bodyDigest = Sha256(CanonicalText(bodyClone));

        var settingsClone = new XElement(bodyClone);
        settingsClone.Attribute("name")?.Remove();
        return (Sha256(CanonicalText(settingsClone)), bodyDigest);
    }

    public static (string SettingsDigest, string Digest) AppModuleDigests(
        XElement appModule,
        IEnumerable<string> siteMaps,
        IEnumerable<string> pages,
        IEnumerable<string> roles)
    {
        var clone = new XElement(appModule);
        clone.Elements("AppModuleRoleMaps").Remove();
        clone.Elements("appelements").Remove();
        foreach (var comps in clone.Elements("AppModuleComponents").ToList())
        {
            comps.Elements("AppModuleComponent")
                .Where(c => ((string?)c.Attribute("type"))?.Trim() == "62")
                .Remove();
            if (!comps.HasElements && !comps.HasAttributes)
            {
                comps.Remove();
                continue;
            }

            // The component set is a set: sort it in place (duplicates kept), so other children keep their positions.
            var slots = comps.Elements("AppModuleComponent").ToList();
            var sorted = slots
                .Select(c => (Element: new XElement(c), Text: CanonicalText(c)))
                .OrderBy(c => ((string?)c.Element.Attribute("type"))?.Trim(), StringComparer.Ordinal)
                .ThenBy(c => SolutionParser.NormalizeId((string?)c.Element.Attribute("id")), StringComparer.Ordinal)
                .ThenBy(c => ((string?)c.Element.Attribute("schemaName"))?.Trim(), StringComparer.Ordinal)
                .ThenBy(c => c.Text, StringComparer.Ordinal)
                .ToList();
            for (var i = 0; i < slots.Count; i++)
            {
                slots[i].ReplaceWith(sorted[i].Element);
            }
        }

        var settingsDigest = Sha256(CanonicalText(clone));
        var digest = Sha256(
            $"{SetLine("siteMaps", siteMaps)}\n{SetLine("pages", pages)}\n{SetLine("roles", roles)}\n{settingsDigest}");
        return (settingsDigest, digest);

        static string SetLine(string label, IEnumerable<string> values) =>
            $"{label}:{string.Join(",", values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim().ToLowerInvariant()).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))}";
    }

    private static XElement Normalize(XElement source)
    {
        var attrs = source.Attributes()
            .Where(a => !a.IsNamespaceDeclaration)
            .OrderBy(a => a.Name.LocalName, StringComparer.Ordinal)
            .ThenBy(a => a.Name.NamespaceName, StringComparer.Ordinal)
            .Select(a => new XAttribute(a));

        var childElements = source.Elements().ToList();
        if (childElements.Count > 0)
        {
            var children = new List<object>();
            foreach (var node in source.Nodes())
            {
                switch (node)
                {
                    case XElement child:
                        children.Add(Normalize(child));
                        break;
                    case XText text when !string.IsNullOrWhiteSpace(text.Value):
                        children.Add(new XText(text.Value));
                        break;
                }
            }

            return new XElement(source.Name, attrs, children);
        }

        var textValue = string.Concat(source.Nodes().OfType<XText>().Select(t => t.Value));
        return string.IsNullOrWhiteSpace(textValue)
            ? new XElement(source.Name, attrs)
            : new XElement(source.Name, attrs, textValue);
    }
}