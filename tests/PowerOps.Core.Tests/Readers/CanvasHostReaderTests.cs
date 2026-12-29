using System.Text;

using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

using static PowerOps.Core.Tests.Readers.C1Layouts;

namespace PowerOps.Core.Tests.Readers;

/// <summary>C1: the hosts named by each canvas app package's `Properties.json` and `References/DataSources.json`, read in memory under the zip guard and the read budget. Every `.msapp` is built here.</summary>
public class CanvasHostReaderTests
{
    private const string Msapp = "CanvasApps/x_DocumentUri.msapp";

    private const string AppYaml = "App:\n  Properties:\n    OnStart: =Set(a, 1)\n";

    // As Studio writes it: two keys hold JSON as text; the icon and the schema URLs are not hosts of the app.
    private const string PropertiesJson = """
        {
          "$schema": "https://json-schema.org/draft-07/schema",
          "Name": "Work Items",
          "LocalConnectionReferences": "{\"a\":{\"connectionInstanceId\":\"/providers/microsoft.powerapps/apis/shared_sharepointonline/connections/1\",\"connectionRef\":{\"iconUri\":\"https://connectoricons-prod.azureedge.net/x/icon.png\"}}}",
          "LocalDatabaseReferences": "{\"default.cds\":{\"state\":\"Configured\",\"instanceUrl\":\"https://Dev.Contoso.Example/\",\"dataSources\":{}}}",
          "DocumentUri": "https://user:secret@Files.Contoso.Example:8443/apps/x?sig=abc#top"
        }
        """;

    private const string DataSourcesJson = """
        {"DataSources": [
          {"Name": "Work Items", "Type": "NativeCDSDataSourceInfo", "DatasetName": "default.cds", "InstanceUrl": "https://dev.contoso.example/", "ApiId": "/providers/microsoft.powerapps/apis/shared_commondataserviceforapps"},
          {"Name": "Issues", "Type": "ConnectedDataSourceInfo", "DatasetName": "https://contoso.sharepoint.com/sites/ops", "Url": "https://schemas.microsoft.com/x", "WadlXml": "<application base=\"https://apim.example.net/x\" />"},
          {"Name": "Api", "Host": "API.Example.org", "ServiceUri": "ftp://files.example.org/", "EnvironmentUrl": "not a url"}
        ]}
        """;

    private static CanvasPackageHost[] Expected(string app = "Work Items", string package = Msapp, string dataSources = "References/DataSources.json") =>
    [
        new(app, package, "Properties.json", "dev.contoso.example", "LocalDatabaseReferences/default.cds/instanceUrl"),
        new(app, package, "Properties.json", "files.contoso.example", "DocumentUri"),
        new(app, package, dataSources, "api.example.org", "DataSources/2/Host"),
        new(app, package, dataSources, "contoso.sharepoint.com", "DataSources/1/DatasetName"),
        new(app, package, dataSources, "dev.contoso.example", "DataSources/0/InstanceUrl"),
    ];

    private static string Meta(string display = "Work Items") =>
        $"<CanvasApp><Name>x</Name><DisplayName>{display}</DisplayName><DocumentUri>/CanvasApps/x_DocumentUri.msapp</DocumentUri></CanvasApp>";

    private static string MsappPath(TempFolder t, string name = "x_DocumentUri.msapp") => Path.Combine(t.Path, "CanvasApps", name);

    private static TempFolder Folder(params (string Name, string Text)[] entries)
    {
        var t = Xml().Write("CanvasApps/x.meta.xml", Meta());
        SolutionZip.Msapp(MsappPath(t), entries);
        return t;
    }

    private static TempFolder Full() => Folder(("Src/App.pa.yaml", AppYaml), ("Properties.json", PropertiesJson), ("References\\DataSources.json", DataSourcesJson));

    [Fact]
    public void The_two_entries_give_their_hosts_lowercased_without_port_path_or_credentials_sorted()
    {
        using var t = Full();

        var s = ReadFolder(t);

        Assert.Equal(Expected(), s.CanvasPackageHosts);
        Assert.Empty(s.CanvasAppsWithoutSource);
        Assert.NotEmpty(s.CanvasFormulas);
    }

    [Fact]
    public void The_same_folder_zipped_gives_the_same_hosts()
    {
        using var t = Full();

        Assert.Equal(Expected(), ReadZip(t).CanvasPackageHosts);
    }

    [Fact]
    public void Static_schema_and_icon_hosts_and_non_http_values_are_not_hosts()
    {
        using var t = Full();

        var hosts = ReadFolder(t).CanvasPackageHosts.Select(h => h.Host).ToList();

        Assert.DoesNotContain("json-schema.org", hosts);
        Assert.DoesNotContain("schemas.microsoft.com", hosts);
        Assert.DoesNotContain("connectoricons-prod.azureedge.net", hosts);
        Assert.DoesNotContain("apim.example.net", hosts);
        Assert.DoesNotContain("files.example.org", hosts);
        Assert.DoesNotContain("default.cds", hosts);
    }

    [Fact]
    public void A_package_with_hosts_but_no_source_is_still_listed_without_source()
    {
        using var t = Folder(("Properties.json", PropertiesJson), ("References/DataSources.json", DataSourcesJson), ("Header.json", "{}"));

        foreach (var s in new[] { ReadFolder(t), ReadZip(t) })
        {
            Assert.Equal(Msapp, Assert.Single(s.CanvasAppsWithoutSource));
            Assert.Empty(s.CanvasFormulas);
            Assert.Equal(Expected(), s.CanvasPackageHosts);
        }
    }

    [Fact]
    public void The_same_host_at_the_same_property_is_listed_once_and_hosts_sort_ordinal_by_app_then_package()
    {
        using var t = Folder(("Properties.json", """{"DocumentUri": "https://a.example/x", "DocumentUri": "https://A.EXAMPLE/y"}"""));
        SolutionZip.Msapp(MsappPath(t, "b.msapp"), ("Properties.json", """{"DocumentUri": "https://a.example/"}"""));
        SolutionZip.Msapp(MsappPath(t, "a.msapp"), ("Properties.json", """{"DocumentUri": "https://a.example/"}"""));

        Assert.Equal(
            [
                new CanvasPackageHost("Work Items", Msapp, "Properties.json", "a.example", "DocumentUri"), // ordinal: upper case before lower
                new CanvasPackageHost("a", "CanvasApps/a.msapp", "Properties.json", "a.example", "DocumentUri"),
                new CanvasPackageHost("b", "CanvasApps/b.msapp", "Properties.json", "a.example", "DocumentUri"),
            ],
            ReadFolder(t).CanvasPackageHosts);
    }

    [Fact]
    public void A_key_holding_a_slash_is_escaped_in_the_property_path()
    {
        using var t = Folder(("Properties.json", """{"a/b~c": {"Host": "h.example"}}"""));

        Assert.Equal("a~1b~0c/Host", Assert.Single(ReadFolder(t).CanvasPackageHosts).Property);
    }

    [Theory]
    [InlineData("Src/Properties.json")]
    [InlineData("Other/References/DataSources.json")]
    [InlineData("References/Properties.json")]
    [InlineData("Resources/PublishInfo.json")]
    public void Other_entries_are_never_read_for_hosts(string entry)
    {
        using var t = Folder((entry, """{"DocumentUri": "https://leak.example/"}"""));

        var s = ReadFolder(t);

        Assert.Empty(s.CanvasPackageHosts);
        Assert.Equal(Msapp, Assert.Single(s.CanvasAppsWithoutSource));
    }

    [Theory]
    [InlineData("../Properties.json")]
    [InlineData("/Properties.json")]
    [InlineData("C:/Properties.json")]
    public void Unsafe_host_entry_names_are_refused(string entry)
    {
        using var t = Folder((entry, """{"DocumentUri": "https://leak.example/"}"""));

        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t)).Message;

        Assert.StartsWith($"{Msapp}: ", message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("placeholder")]
    [InlineData("version https://git-lfs.github.com/spec/v1\noid sha256:0000000000000000000000000000000000000000000000000000000000000000\nsize 123\n")]
    public void A_file_without_the_zip_signature_gives_no_hosts_and_is_listed_without_source(string content)
    {
        using var t = Xml();
        Directory.CreateDirectory(Path.GetDirectoryName(MsappPath(t))!);
        File.WriteAllText(MsappPath(t), content);

        foreach (var s in new[] { ReadFolder(t), ReadZip(t) })
        {
            Assert.Empty(s.CanvasPackageHosts);
            Assert.Equal(Msapp, Assert.Single(s.CanvasAppsWithoutSource));
        }
    }

    [Fact]
    public void A_host_entry_declared_over_the_file_cap_is_refused_without_reading_it()
    {
        using var t = Folder(("Properties.json", $$"""{"Name": "{{new string('a', 5000)}}"}"""));

        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxFileBytes: 2000))).Message;

        Assert.StartsWith($"{Msapp}: Properties.json: larger than", message);
    }

    [Fact]
    public void The_bytes_of_a_host_entry_count_against_the_solution_total()
    {
        const string Json = """{"DocumentUri": "https://a.example/"}""";
        using var t = Folder(("Properties.json", Json));
        var before = Encoding.UTF8.GetByteCount(SolutionXml.Manifest()) + Encoding.UTF8.GetByteCount(SolutionXml.Customizations("")) + Encoding.UTF8.GetByteCount(Meta());
        var package = (int)new FileInfo(MsappPath(t)).Length;
        var entry = Encoding.UTF8.GetByteCount(Json);

        Assert.Single(ReadFolder(t, new ReadBudget(maxTotalBytes: before + package + entry)).CanvasPackageHosts);
        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxTotalBytes: before + package + entry - 1))).Message;

        Assert.StartsWith($"{Msapp}: Properties.json: solution is larger than", message);
    }

    [Fact]
    public void Many_json_values_are_refused_by_the_node_budget_naming_the_entry()
    {
        var many = "[" + string.Join(',', Enumerable.Range(0, 500)) + "]";
        using var t = Folder(("References/DataSources.json", $$"""{"DataSources": {{many}}}"""));

        Assert.Empty(ReadFolder(t).CanvasPackageHosts);
        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxNodes: 300))).Message;

        Assert.StartsWith($"{Msapp}: References/DataSources.json: ", message);
        Assert.Contains("XML nodes", message);
    }

    [Theory]
    [InlineData("{\"DocumentUri\": ")]
    [InlineData("not json")]
    [InlineData("{\"a\": 1} {\"b\": 2}")]
    public void A_host_entry_that_is_not_json_is_refused_with_the_package_and_entry(string json)
    {
        using var t = Folder(("Src/App.pa.yaml", AppYaml), ("Properties.json", json));

        Assert.StartsWith($"{Msapp}: Properties.json: ", Assert.Throws<InvalidDataException>(() => ReadFolder(t)).Message);
    }

    [Fact]
    public void Two_host_entry_names_equal_without_case_are_refused()
    {
        using var t = Folder(("Properties.json", "{}"), ("properties.JSON", "{}"));

        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t)).Message;

        Assert.StartsWith($"{Msapp}: ", message);
        Assert.Contains("listed more than once", message);
    }

    [Fact]
    public void Json_held_as_text_is_read_four_levels_deep_and_no_deeper()
    {
        // The object at level k holds the text of level k - 1 under "N"; level 1 names the host. The entry's own value is level 0.
        static string Level(int k, string host) => k == 1 ? $$"""{"Host": "{{host}}"}""" : $$"""{"N": {{Text(Level(k - 1, host))}}}""";
        static string Text(string json) => System.Text.Json.JsonSerializer.Serialize(json);
        using var t = Folder(("Properties.json", $$"""{"A": {{Text(Level(4, "four.example"))}}, "B": {{Text(Level(5, "five.example"))}}}"""));

        Assert.Equal(["four.example"], ReadFolder(t).CanvasPackageHosts.Select(h => h.Host));
    }

    // H2: a long key shared by many hosts; each kept host's path repeats it.
    private static string SharedPrefix(int hosts, int keyLength) =>
        $$"""{"{{new string('k', keyLength)}}": [{{string.Join(',', Enumerable.Range(0, hosts).Select(i => $$"""{"Url": "https://h{{i}}.example/"}"""))}}]}""";

    [Fact]
    public void A_long_key_shared_by_many_hosts_gives_each_its_full_path_within_the_budget()
    {
        using var t = Folder(("Properties.json", SharedPrefix(3, 50)));

        var hosts = ReadFolder(t).CanvasPackageHosts;

        Assert.Equal([$"{new string('k', 50)}/0/Url", $"{new string('k', 50)}/1/Url", $"{new string('k', 50)}/2/Url"], hosts.Select(h => h.Property));
    }

    [Fact]
    public void Host_paths_longer_in_total_than_the_budget_are_refused_naming_the_package_and_entry()
    {
        using var t = Folder(("Src/App.pa.yaml", AppYaml), ("Properties.json", SharedPrefix(200, 1000)));

        Assert.Equal(200, ReadFolder(t).CanvasPackageHosts.Count);
        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxHostChars: 50_000))).Message;

        Assert.StartsWith($"{Msapp}: Properties.json: ", message);
        Assert.Contains("50000 characters", message);
    }

    [Fact]
    public void The_host_path_budget_is_shared_by_every_entry_and_package_of_the_solution()
    {
        // Each entry alone fits; together they don't.
        using var t = Folder(("Properties.json", SharedPrefix(20, 1000)), ("References/DataSources.json", SharedPrefix(20, 1000)));

        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxHostChars: 30_000))).Message;

        Assert.StartsWith($"{Msapp}: References/DataSources.json: ", message);
    }

    [Fact]
    public void A_host_path_longer_than_the_allowance_left_is_refused_naming_the_package_and_entry()
    {
        // One host: 10 characters of host ("h0.example") and 2002 of path ("<key>/0/Url"), 2012 in all; refused, before its path is built, with one character less.
        using var t = Folder(("Properties.json", SharedPrefix(1, 1996)));

        Assert.Single(ReadFolder(t, new ReadBudget(maxHostChars: 2012)).CanvasPackageHosts);
        var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxHostChars: 2011))).Message;

        Assert.StartsWith($"{Msapp}: Properties.json: ", message);
        Assert.Contains("2011 characters", message);
    }

    public static TheoryData<string?[]> PathSegments => new()
    {
        Array.Empty<string?>(),
        new[] { "Url" },
        new string?[] { "DataSources", null, "InstanceUrl" },
        new[] { "a/b~c", "~~", "//", "" },
        new string?[] { null, null, null, null, null, null, null, null, null, null, null, null }, // indexes 0 to 11: one and two digits
        new[] { "", "Url" },
        new[] { "", "", "Url" },
        new[] { "" },
    };

    [Theory]
    [MemberData(nameof(PathSegments))]
    public void The_charged_length_of_a_property_path_is_the_length_of_the_path_built(string?[] keys)
    {
        var segments = keys.Select((k, i) => (k, i)).ToList();

        Assert.Equal(CanvasSource.PropertyPath(segments).Length, CanvasSource.PropertyPathLength(segments));
    }

    [Fact]
    public void A_leading_empty_key_keeps_its_separator_so_its_path_differs_from_the_key_alone()
    {
        List<(string? Key, int Index)> segments = [("", 0), ("Url", 0)];
        Assert.Equal("/Url", CanvasSource.PropertyPath(segments));
        Assert.Equal(4, CanvasSource.PropertyPathLength(segments));

        using var t = Folder(("Properties.json", """{"": {"Url": "https://env.contoso.example"}, "Url": "https://env.contoso.example"}"""));

        Assert.Equal(
            [
                new CanvasPackageHost("Work Items", Msapp, "Properties.json", "env.contoso.example", "/Url"),
                new CanvasPackageHost("Work Items", Msapp, "Properties.json", "env.contoso.example", "Url"),
            ],
            ReadFolder(t).CanvasPackageHosts);
    }

    [Fact]
    public void Values_below_icon_and_schema_keys_count_against_the_node_budget_naming_the_entry()
    {
        var many = "[" + string.Join(',', Enumerable.Range(0, 500)) + "]";
        using var schema = Folder(("Properties.json", $$$"""{"$schema": {"definitions": {{{many}}}}}"""));
        using var icon = Folder(("References/DataSources.json", $$$"""{"DataSources": [{"icon": {"sizes": {{{many}}}}}]}"""));

        foreach (var (t, entry) in new[] { (schema, "Properties.json"), (icon, "References/DataSources.json") })
        {
            Assert.Empty(ReadFolder(t).CanvasPackageHosts);
            var message = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxNodes: 300))).Message;

            Assert.StartsWith($"{Msapp}: {entry}: ", message);
            Assert.Contains("XML nodes", message);
        }
    }

    [Theory]
    [InlineData("""{"\uD800": {"Url": "https://a.example/"}}""")]
    [InlineData("""{"A": "{\"\\uDC00\": 1}"}""")]
    public void A_key_that_is_not_valid_utf16_text_is_refused_naming_the_package_and_entry(string json)
    {
        using var t = Folder(("Src/App.pa.yaml", AppYaml), ("Properties.json", json));

        var e = Assert.Throws<InvalidDataException>(() => ReadFolder(t));

        Assert.StartsWith($"{Msapp}: Properties.json: ", e.Message);
        Assert.Contains("not valid UTF-16", e.Message);
    }

    [Fact]
    public void A_yaml_package_key_that_is_not_valid_utf16_text_is_refused_with_its_path()
    {
        using var t = Yaml("/canvasapps/x").Write("canvasapps/x/canvasapp.yml", CanvasYml).Write($"{Package}/Properties.json", """{"\uD800": 1}""");

        var e = Assert.Throws<InvalidDataException>(() => ReadYaml(t));

        Assert.Contains($"{Package}/Properties.json: a JSON key is not valid UTF-16 text", e.Message);
    }

    [Fact]
    public void Icon_and_schema_subtrees_are_not_read_for_hosts_whatever_key_they_hold()
    {
        using var t = Folder(("Properties.json", """
            {
              "icon": {"url": "https://cdn.example.invalid/icon.png"},
              "$schema": {"url": "https://schema.example.invalid/x"},
              "Icons": [{"Url": "https://icons.example.invalid/a.png"}],
              "iconUri": "{\"Url\": \"https://embedded.example.invalid/\"}",
              "Connection": {"Url": "https://real.example/", "IconUrl": {"Url": "https://cdn2.example.invalid/"}}
            }
            """));

        Assert.Equal([new CanvasPackageHost("Work Items", Msapp, "Properties.json", "real.example", "Connection/Url")], ReadFolder(t).CanvasPackageHosts);
    }

    [Fact]
    public void Flipping_the_low_bit_of_each_byte_of_an_msapp_with_host_entries_loads_it_or_refuses_it_with_its_path()
    {
        using var t = Folder(("Properties.json", """{"DocumentUri": "https://a.example/"}"""), ("References\\DataSources.json", """{"DataSources": [{"InstanceUrl": "https://b.example/"}]}"""));
        var path = MsappPath(t);
        var original = File.ReadAllBytes(path);
        Assert.InRange(original.Length, 200, 3000);

        for (var i = 0; i < original.Length; i++)
        {
            var mutant = (byte[])original.Clone();
            mutant[i] ^= 1;
            File.WriteAllBytes(path, mutant);
            try
            {
                ReadFolder(t);
            }
            catch (InvalidDataException e) when (e.Message.StartsWith($"{Msapp}: ", StringComparison.Ordinal))
            {
            }
            catch (Exception e)
            {
                Assert.Fail($"byte {i}: {e}");
            }
        }
    }

    [Theory]
    [InlineData("https://Org.CRM.Dynamics.com/", false, "org.crm.dynamics.com")]
    [InlineData("http://user:pw@host.example:8080/a?b=c#d", false, "host.example")]
    [InlineData("https://xn--bcher-kva.example/", false, "xn--bcher-kva.example")]
    [InlineData("https://bücher.example/", false, "xn--bcher-kva.example")]
    [InlineData("https://host.example./", false, "host.example")]
    [InlineData("ftp://host.example/", false, null)]
    [InlineData("/providers/microsoft.powerapps/apis/shared_x", false, null)]
    [InlineData("default.cds", false, null)]
    [InlineData("Host.Example", true, "host.example")]
    [InlineData("host.example", false, null)]
    [InlineData("not a host", true, null)]
    [InlineData("  ", true, null)]
    public void HostOf_reads_http_urls_and_bare_names_only_where_allowed(string value, bool bare, string? host) =>
        Assert.Equal(host, CanvasSource.HostOf(value, bare));

    // YAML layout: the unpacked package folder next to canvasapp.yml.

    private const string CanvasYml = "CanvasApp:\n  Name: x\n  DisplayName: Work Items\n";

    private const string Package = "canvasapps/x/x_DocumentUri";

    [Fact]
    public void A_yaml_package_folder_gives_the_same_hosts_with_the_folder_as_the_package()
    {
        using var t = Yaml("/canvasapps/x")
            .Write("canvasapps/x/canvasapp.yml", CanvasYml)
            .Write($"{Package}/Src/App.pa.yaml", AppYaml)
            .Write($"{Package}/Properties.json", PropertiesJson)
            .Write($"{Package}/References/DataSources.json", DataSourcesJson)
            .Write($"{Package}/References/Themes.json", """{"Url": "https://themes.example/"}""")
            .Write($"{Package}/Other/Properties.json", """{"Url": "https://other.example/"}""");

        var s = ReadYaml(t);

        Assert.Equal(Expected(package: Package), s.CanvasPackageHosts);
        Assert.NotEmpty(s.CanvasFormulas);
    }

    [Fact]
    public void A_yaml_package_outside_the_solutions_components_is_not_read()
    {
        using var t = Yaml()
            .Write("canvasapps/x/canvasapp.yml", CanvasYml)
            .Write($"{Package}/Properties.json", PropertiesJson);

        Assert.Empty(ReadYaml(t).CanvasPackageHosts);
    }

    [Fact]
    public void A_malformed_yaml_package_entry_is_refused_with_its_path()
    {
        using var t = Yaml("/canvasapps/x").Write("canvasapps/x/canvasapp.yml", CanvasYml).Write($"{Package}/Properties.json", "{ not json");

        var e = Assert.Throws<InvalidDataException>(() => ReadYaml(t));

        Assert.StartsWith(SolutionYml(t), e.Message);
        Assert.Contains($"{Package}/Properties.json: ", e.Message);
    }

    [Fact]
    public void A_yaml_package_entry_counts_against_the_node_budget()
    {
        var many = "[" + string.Join(',', Enumerable.Range(0, 500)) + "]";
        using var t = Yaml("/canvasapps/x").Write("canvasapps/x/canvasapp.yml", CanvasYml).Write($"{Package}/References/DataSources.json", $$"""{"DataSources": {{many}}}""");

        var e = Assert.Throws<InvalidDataException>(() => ReadYaml(t, new ReadBudget(maxNodes: 300)));

        Assert.StartsWith($"{Package}/References/DataSources.json: ", e.Message);
        Assert.Contains("XML nodes", e.Message);
    }

    [Fact]
    public void Two_yaml_solutions_listing_one_package_share_its_parse_and_charge_its_nodes_once()
    {
        const int Values = 5000;
        var many = "[" + string.Join(',', Enumerable.Repeat(0, Values)) + "]";
        using var t = Yaml("/canvasapps/x", "/entities/demo_thing")
            .Write("canvasapps/x/canvasapp.yml", CanvasYml)
            .Write($"{Package}/Properties.json", $$"""{"DocumentUri": "https://files.contoso.example/", "Padding": {{many}}}""")
            .Write($"{Package}/References/DataSources.json", DataSourcesJson)
            .Write("entities/demo_thing/entity.yml", "Entity:\n  EntityInfo:\n    entity:\n      '@Name': demo_Thing\n")
            .Write("entities/demo_thing/Attributes/a.yml", "attribute:\n  LogicalName: demo_a\n") // the folder is found ignoring case
            .Write("solutions/Other/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Other\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: demopub\n")
            .Write("solutions/Other/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /publishers/demopub\n  - '@path': /canvasapps/x\n");
        var budget = new ReadBudget();
        var root = new YamlRoot(t.Path, budget);

        var first = YamlReader.Read(SolutionYml(t), root);
        var afterFirst = budget.NodesUsed;
        var second = YamlReader.Read(Path.Combine(t.Path, "solutions", "Other", "solution.yml"), root);

        Assert.True(afterFirst > Values, $"the package's values are charged ({afterFirst})");
        Assert.True(budget.NodesUsed - afterFirst < Values, $"once, not per solution ({afterFirst} then {budget.NodesUsed})");
        Assert.Equal(first.CanvasPackageHosts, second.CanvasPackageHosts);
        Assert.All(first.CanvasPackageHosts.Zip(second.CanvasPackageHosts), p => Assert.Same(p.First, p.Second));
        Assert.Contains(first.CanvasPackageHosts, h => h is { Host: "files.contoso.example", Entry: "Properties.json" });
        Assert.Contains(first.CanvasPackageHosts, h => h is { Host: "api.example.org", Entry: "References/DataSources.json" });
        Assert.Equal(["demo_a"], Assert.Single(first.TableDetails).Columns!.Select(c => c.Name));
    }

    // Fixtures.

    [Fact]
    public void Fixture_solution_09_reads_the_environment_host_of_its_package()
    {
        var s = XmlUnpackReader.Read(Fixture("eval", "roles", "cases", "solution-09", "solution", "current"));

        const string Package09 = "CanvasApps/pops_workitems_2af60_DocumentUri.msapp";
        Assert.Equal(
            [
                new CanvasPackageHost("Work Items", Package09, "Properties.json", "dev.contoso.example", "LocalDatabaseReferences/default.cds/instanceUrl"),
                new CanvasPackageHost("Work Items", Package09, "References/DataSources.json", "dev.contoso.example", "DataSources/0/InstanceUrl"),
            ],
            s.CanvasPackageHosts);
        Assert.Empty(s.CanvasAppsWithoutSource);
    }

    [Fact]
    public void Fixture_alm_sample_reads_its_sharepoint_site_and_no_icon_host_and_stays_without_source()
    {
        var s = XmlUnpackReader.Read(Fixture("fixtures", "alm-sample"));

        Assert.NotEmpty(s.CanvasPackageHosts);
        Assert.All(s.CanvasPackageHosts, h => Assert.Equal(("References/DataSources.json", "pplatform.sharepoint.com"), (h.Entry, h.Host)));
        Assert.Contains(s.CanvasPackageHosts, h => h.Property == "DataSources/6/DatasetName");
        Assert.Contains("CanvasApps/cat_devopskitsamplecanvasapp_c7ec5_DocumentUri.msapp", s.CanvasAppsWithoutSource);
    }
}