using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Readers;

/// <summary>C1: small XML, zip and YAML layouts shared by the reader tests of role depth, tables, field security, flow facts and package hosts.</summary>
internal static class C1Layouts
{
    /// <summary>An unpacked XML solution with a manifest and an empty customizations file.</summary>
    public static TempFolder Xml() => new TempFolder()
        .Write("Other/Solution.xml", SolutionXml.Manifest())
        .Write("Other/Customizations.xml", SolutionXml.Customizations(""));

    /// <summary>The XML layout read from its folder.</summary>
    public static Solution ReadFolder(TempFolder t, ReadBudget? budget = null) => XmlUnpackReader.Read(t.Path, budget ?? new ReadBudget());

    /// <summary>The XML layout zipped the way an export looks, then read as a zip.</summary>
    public static Solution ReadZip(TempFolder t, ReadBudget? budget = null)
    {
        using var dir = new TempFolder();
        var zip = Path.Combine(dir.Path, "solution.zip");
        SolutionZip.Create(t.Path, zip);
        return ZipReader.Read(zip, budget ?? new ReadBudget());
    }

    /// <summary>A YAML root with one solution `Demo` whose components are <paramref name="components"/> (root-relative, leading slash) and the publisher.</summary>
    public static TempFolder Yaml(params string[] components)
    {
        var listed = string.Concat(new[] { "/publishers/demopub" }.Concat(components).Select(c => $"  - '@path': {c}\n"));
        return new TempFolder()
            .Write("solutions/Demo/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Demo\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: demopub\n")
            .Write("publishers/demopub/publisher.yml", "Publisher:\n  UniqueName: demopub\n  CustomizationPrefix: demo\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n" + listed);
    }

    public static string SolutionYml(TempFolder t) => Path.Combine(t.Path, "solutions", "Demo", "solution.yml");

    public static Solution ReadYaml(TempFolder t) => SolutionLoader.Load(SolutionYml(t));

    public static Solution ReadYaml(TempFolder t, ReadBudget budget) => YamlReader.Read(SolutionYml(t), new YamlRoot(t.Path, budget));

    public static string Fixture(params string[] parts) => Path.Combine([Golden.RepoRoot, "tests", .. parts]);
}