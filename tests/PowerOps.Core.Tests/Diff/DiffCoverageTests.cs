using System.Xml.Linq;

using PowerOps.Core.Diff;
using PowerOps.Core.Model;
using PowerOps.Core.Readers;
using PowerOps.Core.Tests.Readers;
using PowerOps.Core.Tests.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Diff;

/// <summary>What diff compares and what it holds back: package flavours, unreadable scopes, segmented tables, layouts that don't read a kind, and the keys it matches on.</summary>
public class DiffCoverageTests
{
    private const string G1 = "00000000-0000-0000-0000-0000000000a1";
    private const string G2 = "00000000-0000-0000-0000-0000000000a2";

    private static Solution Load(string path) => SolutionLoader.Load(path, new LoadContext { IncludeStructure = true });

    private static string[] Lines(DiffResult d) =>
        [.. d.Changes.Select(c => $"{c.Kind} {c.Component} {c.Key}" + (c.Detail is null ? "" : $": {c.Detail}"))];

    private static string Form(string id, string label) => $"<forms><systemform><formid>{{{id}}}</formid><form><tab name=\"{label}\" /></form></systemform></forms>";

    // ---- A1: canonicalizer 2 ----

    [Fact]
    public void App_module_component_order_and_an_empty_or_site_map_only_component_list_do_not_change_its_digest()
    {
        static string Digest(string components) =>
            CanonicalXml.AppModuleDigests(XElement.Parse($"<AppModule><UniqueName>A</UniqueName>{components}<NavigationType>0</NavigationType></AppModule>"), [], [], []).SettingsDigest;

        var ordered = Digest("""<AppModuleComponents><AppModuleComponent type="1" schemaName="a" /><AppModuleComponent type="1" schemaName="b" /><AppModuleComponent type="60" id="{AA}" /></AppModuleComponents>""");
        var shuffled = Digest("""<AppModuleComponents><AppModuleComponent type="60" id="{AA}" /><AppModuleComponent schemaName="b" type="1" /><AppModuleComponent type="1" schemaName="a" /></AppModuleComponents>""");
        Assert.Equal(ordered, shuffled);

        var none = Digest("");
        Assert.Equal(none, Digest("<AppModuleComponents />"));
        Assert.Equal(none, Digest("""<AppModuleComponents><AppModuleComponent type="62" schemaName="map" /></AppModuleComponents>"""));

        // A component listed twice is not the same set as once, and a different component is a change.
        Assert.NotEqual(ordered, Digest("""<AppModuleComponents><AppModuleComponent type="1" schemaName="a" /><AppModuleComponent type="1" schemaName="a" /><AppModuleComponent type="1" schemaName="b" /><AppModuleComponent type="60" id="{AA}" /></AppModuleComponents>"""));
        Assert.NotEqual(ordered, Digest("""<AppModuleComponents><AppModuleComponent type="1" schemaName="a" /><AppModuleComponent type="1" schemaName="c" /><AppModuleComponent type="60" id="{AA}" /></AppModuleComponents>"""));
        Assert.Equal(6, CanonicalXml.CanonicalizerVersion);
    }

    // ---- A3: Both packages ----

    private static TempFolder Flavoured(string managed, string formLabel, string level, string? managedFormLabel = null, string? managedLevel = null)
    {
        var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest(managed: managed))
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", Form(G1, formLabel))
            .Write("Roles/R.xml", $"<Role id=\"{{00000000-0000-0000-0000-000000000005}}\" name=\"R\"><RolePrivileges><RolePrivilege name=\"prvRead\" level=\"{level}\" /></RolePrivileges></Role>");
        if (managedFormLabel is not null)
        {
            t.Write($"Entities/stx_Item/FormXml/main/{{{G1}}}_managed.xml", Form(G1, managedFormLabel))
                .Write("Roles/R_managed.xml", $"<Role id=\"{{00000000-0000-0000-0000-000000000005}}\" name=\"R\"><RolePrivileges><RolePrivilege name=\"prvRead\" level=\"{managedLevel}\" /></RolePrivileges></Role>");
        }

        return t;
    }

    [Fact]
    public void A_both_folder_is_compared_in_its_counterparts_flavour_and_differs_from_neither_in_the_managed_flag()
    {
        using var both = Flavoured("2", "unmanaged", "Basic", managedFormLabel: "managed", managedLevel: "Global");
        using var managed = Flavoured("1", "managed", "Global");
        using var unmanaged = Flavoured("0", "unmanaged", "Basic");

        var b = Load(both.Path);
        Assert.True(b.Both);
        Assert.False(b.Managed);
        Assert.NotNull(b.ManagedVariant);

        Assert.Empty(SolutionDiff.Compare(b, Load(managed.Path)).Changes);
        Assert.Empty(SolutionDiff.Compare(Load(managed.Path), b).Changes);
        Assert.Empty(SolutionDiff.Compare(b, Load(unmanaged.Path)).Changes);
        Assert.Empty(SolutionDiff.Compare(b, b).Changes);

        // Neither side Both: the flag and the flavours differ, as before.
        Assert.Equal(
            [
                "Changed solution managed: unmanaged → managed",
                $"Changed rolePrivilege 00000000-0000-0000-0000-000000000005/prvRead: level: Basic → Global",
                $"Changed form {G1}: definition changed",
            ],
            Lines(SolutionDiff.Compare(Load(unmanaged.Path), Load(managed.Path))).Select(l => l.Replace(" (same-version)", "")).ToArray());
    }

    [Fact]
    public void A_folder_without_managed_siblings_has_no_managed_flavour_and_a_zip_never_has_one()
    {
        using var plain = Flavoured("0", "x", "Basic");
        Assert.Null(Load(plain.Path).ManagedVariant);
        Assert.Null(Load(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "zips", "ColumnLevelSecuritySampleSolution.zip")).ManagedVariant);
    }

    // ---- A4: unreadable forms and views without an id to match ----

    [Fact]
    public void An_unreadable_form_file_with_a_plain_stem_holds_back_the_counterpart_of_that_stem_and_siblings_are_still_compared()
    {
        using var old = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write("Entities/stx_Item/FormXml/main/Information.xml", "<forms><broken")
            .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", Form(G1, "one"));
        using var @new = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write("Entities/stx_Item/FormXml/main/Information.xml", Form(G2, "info"))
            .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", Form(G1, "two"));

        var diff = SolutionDiff.Compare(Load(old.Path), Load(@new.Path));

        Assert.Equal([$"Changed form {G1}: definition changed"], Lines(diff).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Contains(new UnreadEntry("form", "stx_Item/information", "old", "unreadable-xml"), diff.Unread);
        Assert.False(diff.Complete);
    }

    [Fact]
    public void An_inline_form_without_an_id_holds_back_only_the_counterparts_its_side_does_not_hold()
    {
        using var old = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", Form(G1, "one"))
            .Write($"Entities/stx_Item/FormXml/main/{{{G2}}}.xml", Form(G2, "two"));
        using var source = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", Form(G1, "one changed"))
            .Write("Entities/stx_Item/FormXml/main/noid.xml", "<forms><systemform><form /></systemform></forms>");
        using var zips = new TempFolder();
        var zip = Path.Combine(zips.Path, "new.zip");
        SolutionZip.CreateExport(source.Path, zip);

        var diff = SolutionDiff.Compare(Load(old.Path), Load(zip));

        // G2 may be the form whose id the new version lost, so it is neither removed nor a deletion risk; G1 is in both and compared.
        Assert.Equal([$"Changed form {G1}: definition changed"], Lines(diff).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Contains(new UnreadEntry("form", "stx_Item/main", "new", "unreadable-xml"), diff.Unread);
    }

    [Fact]
    public void An_unreadable_view_file_holds_back_the_counterpart_of_its_stem()
    {
        static string View(string id) => $"<savedqueries><savedquery><savedqueryid>{{{id}}}</savedqueryid><name>v</name></savedquery></savedqueries>";
        var item = SolutionXml.Entity("stx_Item", "stx_items");
        using var old = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Entities/stx_Item/Entity.xml", item).Write("Entities/stx_Item/SavedQueries/Active.xml", "<savedqueries><broken");
        using var @new = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Entities/stx_Item/Entity.xml", item).Write("Entities/stx_Item/SavedQueries/Active.xml", View(G2));

        var diff = SolutionDiff.Compare(Load(old.Path), Load(@new.Path));

        Assert.Empty(diff.Changes);
        Assert.Contains(new UnreadEntry("view", "stx_Item/active", "old", "unreadable-xml"), diff.Unread);
    }

    // ---- A5: segmented tables and duplicate roles ----

    [Fact]
    public void A_segmented_table_has_its_forms_compared_and_its_missing_metadata_reported_while_a_bare_shell_hides_its_counterparts_forms()
    {
        const string Segment = "<Entity><Name>Contact</Name></Entity>";
        using var old = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Entities/Contact/Entity.xml", Segment).Write($"Entities/Contact/FormXml/main/{{{G1}}}.xml", Form(G1, "one"));
        using var @new = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Entities/Contact/Entity.xml", Segment).Write($"Entities/Contact/FormXml/main/{{{G1}}}.xml", Form(G1, "two"));

        var o = Load(old.Path);
        Assert.True(Assert.Single(o.Tables).Partial);
        var diff = SolutionDiff.Compare(o, Load(@new.Path));

        Assert.Equal([$"Changed form {G1}: definition changed"], Lines(diff).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Contains(new UnreadEntry("table", "Contact", "both", "missing-entity-info"), diff.Unread);

        // Against the full table: no column or settings claim from the side that has none.
        using var full = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/Contact/Entity.xml", "<Entity><Name>Contact</Name><EntityInfo><entity Name=\"Contact\"><attributes><attribute PhysicalName=\"x\"><LogicalName>x</LogicalName></attribute></attributes></entity></EntityInfo></Entity>")
            .Write($"Entities/Contact/FormXml/main/{{{G1}}}.xml", Form(G1, "one"));
        Assert.Empty(SolutionDiff.Compare(o, Load(full.Path)).Changes);

        // A shell (no metadata, no children) still hides the counterpart's forms, which it can't show are gone.
        using var shell = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Entities/Contact/Entity.xml", Segment);
        Assert.Empty(Load(shell.Path).Tables);
        Assert.Empty(SolutionDiff.Compare(o, Load(shell.Path)).Changes);
    }

    [Fact]
    public void Two_role_files_with_one_id_are_a_duplicate_and_neither_is_compared()
    {
        const string Role = "<Role id=\"{00000000-0000-0000-0000-000000000005}\" name=\"{0}\"><RolePrivileges /></Role>";
        using var dup = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Roles/A.xml", Role.Replace("{0}", "A"))
            .Write("Roles/B.xml", Role.Replace("{0}", "B"));
        using var one = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("Roles/A.xml", Role.Replace("{0}", "Renamed"));

        var d = Load(dup.Path);
        Assert.Single(d.Roles);
        Assert.Contains(new UnreadItem("role", "00000000-0000-0000-0000-000000000005", "duplicate-key"), d.Unread);

        var diff = SolutionDiff.Compare(Load(one.Path), d);
        Assert.Empty(diff.Changes);
        Assert.Contains(new UnreadEntry("role", "00000000-0000-0000-0000-000000000005", "new", "duplicate-key"), diff.Unread);
    }

    // ---- A6: kinds a layout doesn't read, canvas source, keys and merging ----

    [Fact]
    public void A_kind_one_layout_does_not_read_is_claimed_neither_added_nor_removed_and_is_reported_as_not_compared()
    {
        var role = new Role("00000000-0000-0000-0000-000000000005", "R", [], "Roles/R.xml");
        var yaml = B.Empty() with { UnreadFamilies = YamlReader.UnreadFamilies };
        var xml = B.Empty() with { Roles = [role], AppModules = [new AppModule("A", [], [], "AppModules/A/AppModule.xml")] };

        var diff = SolutionDiff.Compare(yaml, xml);

        Assert.Empty(diff.Changes);
        Assert.Equal([new UncomparedEntry("componentFamily", "appModule", "new", 1), new UncomparedEntry("componentFamily", "role", "new", 1)], diff.Uncompared);
        Assert.Contains("role: 1 in the new version not compared by diff: the other version's layout does not read them", diff.NotCompared);
        Assert.Equal(diff.Unread.Count + diff.Uncompared.Count, diff.NotCompared.Count);
        Assert.False(diff.Complete);

        // Neither side reads it: nothing to report.
        Assert.Empty(SolutionDiff.Compare(yaml, yaml).Uncompared);
        Assert.Equal(["agent", "appModule", "role"], Load(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml")).UnreadFamilies);
    }

    [Fact]
    public void A_formula_edit_inside_an_msapp_is_a_change_even_with_the_same_app_version()
    {
        const string Meta = "<CanvasApp><Name>demo_app</Name><AppVersion>2026-01-01T00:00:00Z</AppVersion><DocumentUri>/CanvasApps/demo_app_DocumentUri.msapp</DocumentUri></CanvasApp>";
        static TempFolder App(string fill)
        {
            var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest()).Write("CanvasApps/demo_app.meta.xml", Meta);
            SolutionZip.Msapp(Path.Combine(t.Path, "CanvasApps", "demo_app_DocumentUri.msapp"), ("Src/Screen1.pa.yaml", $"Screens:\n  Screen1:\n    Properties:\n      Fill: ={fill}\n"), ("Src/_EditorState.pa.yaml", $"EditorState: {fill}\n"));
            return t;
        }

        using var red = App("Color.Red");
        using var blue = App("Color.Blue");
        using var redAgain = App("Color.Red");

        Assert.Equal(["Changed canvasApp demo_app: definition changed"], Lines(SolutionDiff.Compare(Load(red.Path), Load(blue.Path))).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Empty(SolutionDiff.Compare(Load(red.Path), Load(redAgain.Path)).Changes);
        Assert.Single(Load(red.Path).CanvasSourceDigests);
        // The package's other files are not read, so it stays not compared.
        Assert.Contains(new UncomparedItem("folder", "CanvasApps/", 1), Load(red.Path).Uncompared);
    }

    [Fact]
    public void The_hex_suffix_of_a_canvas_package_name_is_not_a_difference()
    {
        static Solution With(string uri) => B.Empty() with { CanvasAppTexts = [$"<CanvasApp><Name>demo_app</Name><DocumentUri>{uri}</DocumentUri></CanvasApp>"] };

        Assert.Empty(SolutionDiff.Compare(With("/CanvasApps/demo_app_c7ec5_DocumentUri.msapp"), With("/CanvasApps/demo_app_9a1b2_DocumentUri.msapp")).Changes);
        Assert.Single(SolutionDiff.Compare(With("/CanvasApps/demo_app_c7ec5_DocumentUri.msapp"), With("/CanvasApps/other_c7ec5_DocumentUri.msapp")).Changes);
    }

    [Fact]
    public void Missing_dependencies_on_two_tables_columns_of_one_name_are_two_keys()
    {
        static MissingDependency On(string table) =>
            new(new DependencyNode("2", "demo_code", null, null, null) { Parent = table }, new DependencyNode("60", "demo_form", null, null, null));
        var both = B.Empty() with { MissingDependencies = [On("account"), On("contact")] };
        var one = B.Empty() with { MissingDependencies = [On("account")] };

        Assert.Equal(["Added missingDependency 2:contact.demo_code required by 60:demo_form"], Lines(SolutionDiff.Compare(one, both)).Select(l => l.Replace(" (same-version)", "")).ToArray());

        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest(inner: """
            <MissingDependencies><MissingDependency><Required type="2" schemaName="demo_code" parentSchemaName="account" /><Dependent type="60" schemaName="demo_form" /></MissingDependency></MissingDependencies>
            """));
        Assert.Equal("account", Assert.Single(Load(t.Path).MissingDependencies).Required.Parent);
    }

    [Fact]
    public void A_root_component_behavior_change_is_reported()
    {
        var a = B.Empty() with { RootComponents = [new RootComponent("1", "account", null, 0)] };
        var b = B.Empty() with { RootComponents = [new RootComponent("1", "account", null, 2)] };

        Assert.Equal(["Changed rootComponent 1:account: behavior: 0 → 2"], Lines(SolutionDiff.Compare(a, b)).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Empty(SolutionDiff.Compare(a, a).Changes);
    }

    [Fact]
    public void Site_map_and_web_resource_files_count_as_the_element_a_zip_holds_them_in()
    {
        var items = new List<UncomparedItem>();
        StructuralReader.AddFolderAndFileUncompared(
            ["AppModuleSiteMaps/m1/AppModuleSiteMap.xml", "AppModuleSiteMaps/m1/AppModuleSiteMap_managed.xml", "AppModuleSiteMaps/m2/AppModuleSiteMap.xml", "WebResources/a.js", "WebResources/a.js.data.xml", "WebResources/b.png", "x.txt"],
            items);

        Assert.Equal(
            [
                new UncomparedItem("customizationsElement", "AppModuleSiteMaps", 2),
                new UncomparedItem("customizationsElement", "WebResources", 1),
                new UncomparedItem("folder", "WebResources/", 1),
                new UncomparedItem("file", "x.txt", 1),
            ],
            items);

        // A zip's web resource content belongs to its element, which the folder's .data.xml files match.
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("WebResources/demo_a.js", "x")
            .Write("WebResources/demo_a.js.data.xml", "<WebResource><Name>demo_a.js</Name></WebResource>");
        using var zips = new TempFolder()
            .Write("solution.xml", SolutionXml.Manifest())
            .Write("customizations.xml", SolutionXml.Customizations("<WebResources><WebResource><Name>demo_a.js</Name><FileName>/WebResources/demo_a.js</FileName></WebResource></WebResources>"))
            .Write("WebResources/demo_a.js", "x");
        using var output = new TempFolder();
        var zip = Path.Combine(output.Path, "export.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(zips.Path, zip);

        var diff = SolutionDiff.Compare(Load(t.Path), Load(zip));

        Assert.Equal([new UncomparedEntry("customizationsElement", "WebResources", "both", 1)], diff.Uncompared);
    }

    [Fact]
    public void Unread_and_uncompared_items_match_on_their_whole_key_before_it_is_cut_for_display()
    {
        var prefix = new string('k', 120);
        var a = B.Empty() with { Unread = [new UnreadItem("table", prefix + "A", "unreadable-xml")], Uncompared = [new UncomparedItem("file", prefix + "A", 1)] };
        var b = B.Empty() with { Unread = [new UnreadItem("table", prefix + "B", "unreadable-xml")], Uncompared = [new UncomparedItem("file", prefix + "B", 1)] };

        var diff = SolutionDiff.Compare(a, b);

        Assert.Equal(["old", "new"], diff.Unread.Select(u => u.Side).Order(StringComparer.Ordinal).Reverse());
        Assert.All(diff.Unread, u => Assert.Equal(101, u.Key.Length));
        Assert.Equal(2, diff.Uncompared.Count);
        Assert.Equal(diff.Unread.Count + diff.Uncompared.Count, diff.NotCompared.Count);
    }

    // ---- Wave D ----

    private static Solution Canvas(string version, string? source, string uri = "/CanvasApps/demo_app_DocumentUri.msapp") => B.Empty() with
    {
        CanvasAppTexts = [$"<CanvasApp><Name>demo_app</Name><AppVersion>{version}</AppVersion><DocumentUri>{uri}</DocumentUri></CanvasApp>"],
        CanvasSourceDigests = source is null ? new Dictionary<string, string>() : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["demo_app"] = source },
    };

    [Fact]
    public void Canvas_source_held_by_one_version_only_is_reported_as_not_compared_not_as_a_definition_change()
    {
        var diff = SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", null), Canvas("2026-02-01T00:00:00Z", "src1"));

        Assert.Equal(["Changed canvasApp demo_app: republished (AppVersion 2026-01-01T00:00:00Z → 2026-02-01T00:00:00Z)"], Lines(diff).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Equal([new UncomparedEntry("file", "CanvasApps/demo_app (source)", "old", 1)], diff.Uncompared);
        Assert.Equal(["canvas app 'demo_app' source: only the new version holds readable .pa.yaml source, so its formulas are not compared"], diff.NotCompared);
        Assert.Equal(diff.Unread.Count + diff.Uncompared.Count, diff.NotCompared.Count);
        Assert.False(diff.Complete);

        // The other way round names the new version; with no republish there is no change at all.
        var back = SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", "src1"), Canvas("2026-01-01T00:00:00Z", null));
        Assert.Empty(back.Changes);
        Assert.Equal([new UncomparedEntry("file", "CanvasApps/demo_app (source)", "new", 1)], back.Uncompared);

        // Both with source: a source edit is a change, and the meta XML still counts on its own.
        Assert.Equal(["Changed canvasApp demo_app: definition changed"], Lines(SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", "src1"), Canvas("2026-01-01T00:00:00Z", "src2"))).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Equal(["Changed canvasApp demo_app: definition changed"], Lines(SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", null), Canvas("2026-01-01T00:00:00Z", "src1", "/CanvasApps/other_DocumentUri.msapp"))).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.True(SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", "src1"), Canvas("2026-01-01T00:00:00Z", "src1")).Complete);
    }

    [Fact]
    public void A_matched_canvas_app_digests_its_source_only_when_both_versions_hold_it_and_an_added_one_digests_what_it_holds()
    {
        var oneSided = Assert.Single(SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", "src1"), Canvas("2026-02-01T00:00:00Z", null)).Changes, c => c.Component == "canvasApp");
        var neither = Assert.Single(SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", null), Canvas("2026-02-01T00:00:00Z", null)).Changes, c => c.Component == "canvasApp");
        Assert.Equal(neither.BeforeDigest, oneSided.BeforeDigest);
        Assert.Equal(neither.AfterDigest, oneSided.AfterDigest);

        var both = Assert.Single(SolutionDiff.Compare(Canvas("2026-01-01T00:00:00Z", "src1"), Canvas("2026-02-01T00:00:00Z", "src1")).Changes, c => c.Component == "canvasApp");
        Assert.NotEqual(neither.BeforeDigest, both.BeforeDigest);

        var added = Assert.Single(SolutionDiff.Compare(B.Empty(), Canvas("2026-01-01T00:00:00Z", "src1")).Changes, c => c.Component == "canvasApp");
        var addedBare = Assert.Single(SolutionDiff.Compare(B.Empty(), Canvas("2026-01-01T00:00:00Z", null)).Changes, c => c.Component == "canvasApp");
        Assert.Equal(both.BeforeDigest, added.AfterDigest);
        Assert.NotEqual(addedBare.AfterDigest, added.AfterDigest);
    }

    [Theory]
    [InlineData("2026-01-01T00:00:00Z", "2026-01-01T00:00:00.0000000Z")]
    [InlineData("2026-01-01T00:00:00Z", "2026-01-01T01:00:00+01:00")]
    [InlineData("2026-01-01T00:00:00", "2026-01-01T00:00:00Z")]
    public void Two_spellings_of_one_app_version_instant_are_not_a_republish(string before, string after)
    {
        Assert.Empty(SolutionDiff.Compare(Canvas(before, "s"), Canvas(after, "s")).Changes);
        Assert.Single(SolutionDiff.Compare(Canvas(before, "s"), Canvas("2026-01-01T00:00:01Z", "s")).Changes, c => c.Component == "canvasApp");
        Assert.Single(SolutionDiff.Compare(Canvas("not a date", "s"), Canvas("Not a date", "s")).Changes, c => c.Component == "canvasApp");
    }

    [Theory]
    [InlineData("1", false)]
    [InlineData("2", false)]
    [InlineData("1", true)]
    public void A_declared_segmented_table_reports_every_form_and_view_it_gains_or_loses(string behavior, bool zip)
    {
        var manifest = SolutionXml.Manifest(inner: $"<RootComponents><RootComponent type=\"1\" schemaName=\"contact\" behavior=\"{behavior}\" /></RootComponents>");
        const string View = "<savedqueries><savedquery><savedqueryid>{00000000-0000-0000-0000-0000000000b1}</savedqueryid></savedquery></savedqueries>";
        using var bare = new TempFolder().Write("Other/Solution.xml", manifest).Write("Entities/Contact/Entity.xml", "<Entity><Name>Contact</Name></Entity>");
        using var full = new TempFolder().Write("Other/Solution.xml", manifest).Write("Entities/Contact/Entity.xml", "<Entity><Name>Contact</Name></Entity>")
            .Write($"Entities/Contact/FormXml/main/{{{G1}}}.xml", Form(G1, "one"))
            .Write("Entities/Contact/SavedQueries/{00000000-0000-0000-0000-0000000000b1}.xml", View);
        using var zips = new TempFolder();
        Solution Read(TempFolder t, string name)
        {
            if (!zip)
            {
                return Load(t.Path);
            }

            var path = Path.Combine(zips.Path, name);
            SolutionZip.CreateExport(t.Path, path);
            return Load(path);
        }

        var (b, f) = (Read(bare, "bare.zip"), Read(full, "full.zip"));
        Assert.True(Assert.Single(b.Tables).Partial);
        Assert.DoesNotContain(b.Unread, u => u.Reason == "missing-entity-info");

        Assert.Equal([$"Added form {G1}", "Added view 00000000-0000-0000-0000-0000000000b1"], Lines(SolutionDiff.Compare(b, f)).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Equal([$"Removed form {G1}", "Removed view 00000000-0000-0000-0000-0000000000b1"], Lines(SolutionDiff.Compare(f, b)).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.True(SolutionDiff.Compare(b, f).Complete);
    }

    [Fact]
    public void A_shell_declared_with_behavior_0_is_still_a_bare_shell()
    {
        using var shell = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest(inner: "<RootComponents><RootComponent type=\"1\" schemaName=\"contact\" behavior=\"0\" /></RootComponents>"))
            .Write("Entities/Contact/Entity.xml", "<Entity><Name>Contact</Name></Entity>");

        var s = Load(shell.Path);

        Assert.Empty(s.Tables);
        Assert.Contains(new UnreadItem("table", "Contact", "missing-entity-info"), s.Unread);
    }

    [Fact]
    public void Two_both_folders_are_compared_in_the_managed_flavour_too()
    {
        using var a = Flavoured("2", "same", "Basic", managedFormLabel: "managed one", managedLevel: "Global");
        using var b = Flavoured("2", "same", "Basic", managedFormLabel: "managed two", managedLevel: "Local");
        using var c = Flavoured("2", "changed", "Basic", managedFormLabel: "changed", managedLevel: "Global");
        using var d = Flavoured("2", "same", "Basic", managedFormLabel: "same", managedLevel: "Global");

        Assert.Equal(
            [
                "Changed rolePrivilege 00000000-0000-0000-0000-000000000005/prvRead: level: Global → Local (managed variant)",
                $"Changed form {G1}: definition changed (managed variant)",
            ],
            Lines(SolutionDiff.Compare(Load(a.Path), Load(b.Path))).Select(l => l.Replace(" (same-version)", "")).ToArray());

        // A change both flavours hold alike (same digests) is one change; the managed one's differs here, so it is listed too.
        Assert.Equal([$"Changed form {G1}: definition changed"], Lines(SolutionDiff.Compare(Load(d.Path), Load(c.Path))).Select(l => l.Replace(" (same-version)", "")).ToArray());
        Assert.Equal(
            [$"Changed form {G1}: definition changed", $"Changed form {G1}: definition changed (managed variant)"],
            Lines(SolutionDiff.Compare(Load(a.Path), Load(c.Path))).Select(l => l.Replace(" (same-version)", "")).ToArray());
    }

    [Fact]
    public void An_unreadable_managed_file_of_two_both_folders_is_reported_and_the_diff_is_not_complete()
    {
        using var a = Flavoured("2", "same", "Basic", managedFormLabel: "same", managedLevel: "Global");
        using var b = Flavoured("2", "same", "Basic", managedFormLabel: "same", managedLevel: "Global");
        b.Write($"Entities/stx_Item/FormXml/main/{{{G1}}}_managed.xml", "<forms><systemform>");

        var clean = SolutionDiff.Compare(Load(a.Path), Load(a.Path));
        Assert.True(clean.Complete);
        Assert.Empty(clean.Unread);

        var d = SolutionDiff.Compare(Load(a.Path), Load(b.Path));

        Assert.False(d.Complete);
        var unread = Assert.Single(d.Unread);
        Assert.Equal(("form", "new"), (unread.Kind, unread.Side));
        Assert.NotEmpty(d.NotCompared);

        // Both sides unreadable alike: one entry, on both sides, not two.
        Assert.Equal("both", Assert.Single(SolutionDiff.Compare(Load(b.Path), Load(b.Path)).Unread).Side);
    }

    [Fact]
    public void A_relationship_whose_table_names_differ_only_in_case_is_not_changed()
    {
        static Solution With(string referencing) => B.Empty() with { Relationships = [new SolutionRelationship("r", "OneToMany", referencing, "Account", "s", "d", "f")] };

        Assert.Empty(SolutionDiff.Compare(With("demo_Expense"), With("demo_expense")).Changes);
        Assert.Equal(["Changed relationship r: referencing: demo_Expense → demo_Other"], Lines(SolutionDiff.Compare(With("demo_Expense"), With("demo_Other"))).Select(l => l.Replace(" (same-version)", "")).ToArray());
    }

    [Fact]
    public void Unreadable_stems_of_two_tables_stay_two_entries_shown_with_their_table()
    {
        static UnreadItem Stem(string table) => new("form", "main-form", "unreadable-xml") { Scope = new(table, "main", "main-form") };

        var diff = SolutionDiff.Compare(B.Empty() with { Unread = [Stem("account")] }, B.Empty() with { Unread = [Stem("contact")] });

        Assert.Equal([new UnreadEntry("form", "account/main-form", "old", "unreadable-xml"), new UnreadEntry("form", "contact/main-form", "new", "unreadable-xml")], diff.Unread);
        Assert.Equal(["form 'account/main-form': not read in the old version: unreadable XML", "form 'contact/main-form': not read in the new version: unreadable XML"], diff.NotCompared);

        // The same stem and table in both versions is one entry; an id is never qualified.
        Assert.Equal([new UnreadEntry("form", "account/main-form", "both", "unreadable-xml")], SolutionDiff.Compare(B.Empty() with { Unread = [Stem("account")] }, B.Empty() with { Unread = [Stem("account")] }).Unread);
        var id = new UnreadItem("form", G1, "unreadable-xml") { Scope = new("account", "main", G1) };
        Assert.Equal(G1, Assert.Single(SolutionDiff.Compare(B.Empty() with { Unread = [id] }, B.Empty()).Unread).Key);
    }

    [Fact]
    public void Keys_cut_alike_on_one_side_get_numbered_suffixes_within_101_chars()
    {
        var prefix = new string('k', 120);
        var a = B.Empty() with { Unread = [new UnreadItem("table", prefix + "B", "unreadable-xml"), new UnreadItem("table", prefix + "A", "unreadable-xml"), new UnreadItem("table", prefix + "C", "unreadable-xml")] };

        var diff = SolutionDiff.Compare(a, B.Empty());

        Assert.Equal([prefix[..100] + "…", prefix[..96] + "… (2)", prefix[..96] + "… (3)"], diff.Unread.Select(u => u.Key));
        Assert.All(diff.Unread, u => Assert.Equal(101, u.Key.Length));
        Assert.Equal(diff.Unread.Count, diff.NotCompared.Count);

        // Deterministic: the same items in another order give the same keys.
        var reversed = SolutionDiff.Compare(B.Empty() with { Unread = [.. a.Unread.Reverse()] }, B.Empty());
        Assert.Equal(diff.Unread, reversed.Unread);
    }

    [Fact]
    public void Dashboards_option_sets_connectors_and_controls_count_as_the_element_a_zip_holds_them_in()
    {
        var items = new List<UncomparedItem>();
        StructuralReader.AddFolderAndFileUncompared(
            [
                $"Dashboards/{{{G1}}}.xml", $"Dashboards/{{{G1}}}_managed.xml", $"Dashboards/{{{G2}}}.xml",
                "OptionSets/demo_colour.xml",
                "Connectors/demo_api.xml", "Connectors/demo_api_openapidefinition.json", "Connectors/demo_api_iconblob.Png",
                "Controls/demo_Gauge/ControlManifest.xml", "Controls/demo_Gauge/ControlManifest.xml.data.xml", "Controls/demo_Gauge/bundle.js",
            ],
            items);

        Assert.Equal(
            [
                new UncomparedItem("customizationsElement", "Dashboards", 2),
                new UncomparedItem("customizationsElement", "optionsets", 1),
                new UncomparedItem("customizationsElement", "Connectors", 1),
                new UncomparedItem("customizationsElement", "CustomControls", 1),
            ],
            items);

        // A folder and its zip report a connector alike: the zip's `Connector/` definition belongs to the element it counted.
        using var folder = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Connectors/demo_api.xml", "<Connector><name>demo_api</name></Connector>")
            .Write("Connectors/demo_api_openapidefinition.json", "{}");
        using var zipped = new TempFolder()
            .Write("solution.xml", SolutionXml.Manifest())
            .Write("customizations.xml", SolutionXml.Customizations("<Connectors><Connector><name>demo_api</name><openapidefinition>/Connector/demo_api_openapidefinition.json</openapidefinition></Connector></Connectors>"))
            .Write("Connector/demo_api_openapidefinition.json", "{}");
        using var output = new TempFolder();
        var zip = Path.Combine(output.Path, "export.zip");
        System.IO.Compression.ZipFile.CreateFromDirectory(zipped.Path, zip);

        Assert.Equal([new UncomparedEntry("customizationsElement", "Connectors", "both", 1)], SolutionDiff.Compare(Load(folder.Path), Load(zip)).Uncompared);
    }

    [Fact]
    public void Topics_and_other_agent_components_are_not_compared_so_the_diff_is_not_complete()
    {
        var agent = new Agent("demo_agent", "bots/demo_agent/bot.xml", 1, null, "Hi", "x", [])
        {
            UncomparedComponents = [new AgentComponent("AdaptiveDialog", "botcomponents/t/data"), new AgentComponent("componenttype 16", "botcomponents/k/data")],
        };
        var s = B.Empty() with { Agents = [agent] };

        var diff = SolutionDiff.Compare(s, s);

        Assert.Empty(diff.Changes);
        Assert.Equal([new UncomparedEntry("agentComponents", "demo_agent", "both", 2)], diff.Uncompared);
        Assert.Equal(["agent 'demo_agent': 2 components not read as tools, so a change to them is not compared: 1 'AdaptiveDialog', 1 'componenttype 16'"], diff.NotCompared);
        Assert.False(diff.Complete);
    }

    // ---- Wave I ----

    private static string[] Plain(DiffResult d) => [.. Lines(d).Select(l => l.Replace(" (same-version)", ""))];

    [Fact]
    public void A_both_folder_without_managed_overrides_is_compared_in_the_managed_flavour_against_one_with_them_either_way()
    {
        using var plain = Flavoured("2", "same", "Basic");
        using var overridden = Flavoured("2", "same", "Basic", managedFormLabel: "managed", managedLevel: "Global");
        var (p, o) = (Load(plain.Path), Load(overridden.Path));
        Assert.Null(p.ManagedVariant);

        Assert.Equal(
            ["Changed rolePrivilege 00000000-0000-0000-0000-000000000005/prvRead: level: Basic → Global (managed variant)", $"Changed form {G1}: definition changed (managed variant)"],
            Plain(SolutionDiff.Compare(p, o)));
        Assert.Equal(
            ["Changed rolePrivilege 00000000-0000-0000-0000-000000000005/prvRead: level: Global → Basic (managed variant)", $"Changed form {G1}: definition changed (managed variant)"],
            Plain(SolutionDiff.Compare(o, p)));
        Assert.Empty(SolutionDiff.Compare(p, p).Changes);
    }

    [Fact]
    public void An_added_table_whose_managed_form_differs_gets_a_managed_variant_row_and_one_alike_does_not()
    {
        static TempFolder Table(string? managedLabel)
        {
            var t = new TempFolder()
                .Write("Other/Solution.xml", SolutionXml.Manifest(managed: "2"))
                .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
                .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", Form(G1, "unmanaged"));
            return managedLabel is null ? t : t.Write($"Entities/stx_Item/FormXml/main/{{{G1}}}_managed.xml", Form(G1, managedLabel));
        }

        using var empty = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest(managed: "2"));
        using var differs = Table("managed");
        using var alike = Table("unmanaged");

        var added = SolutionDiff.Compare(Load(empty.Path), Load(differs.Path));
        Assert.Equal(["Added table stx_Item", "Added table stx_Item: (managed variant)"], Plain(added));
        var rows = added.Changes.Where(c => c.Component == "table").ToList();
        Assert.NotEqual(rows[0].AfterDigest, rows[1].AfterDigest);

        Assert.Equal(["Added table stx_Item"], Plain(SolutionDiff.Compare(Load(empty.Path), Load(alike.Path))));
        Assert.Equal(["Removed table stx_Item", "Removed table stx_Item: (managed variant)"], Plain(SolutionDiff.Compare(Load(differs.Path), Load(empty.Path))));
    }

    [Fact]
    public void A_canvas_app_whose_package_a_version_does_not_hold_is_reported_with_the_side_that_lacks_it()
    {
        static Solution Missing(Solution s) => s with { CanvasAppsWithoutPackageKeys = ["demo_app"] };
        var (bare, missing) = (Canvas("2026-01-01T00:00:00Z", null), Missing(Canvas("2026-01-01T00:00:00Z", null)));
        const string Note = "canvas app 'demo_app' source: neither version holds readable .msapp source, so its formulas are not compared";

        var both = SolutionDiff.Compare(missing, missing);
        Assert.Equal([new UncomparedEntry("file", "CanvasApps/demo_app (source)", "both", 1)], both.Uncompared);
        Assert.Equal([Note], both.NotCompared);
        Assert.False(both.Complete);
        Assert.Equal("old", Assert.Single(SolutionDiff.Compare(missing, bare).Uncompared).Side);
        Assert.Equal("new", Assert.Single(SolutionDiff.Compare(bare, missing).Uncompared).Side);

        // No package named and missing: as before, nothing to report.
        Assert.True(SolutionDiff.Compare(bare, bare).Complete);

        // The reader keys the app by its metadata Name, as diff does.
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("CanvasApps/demo_app.meta.xml", "<CanvasApp><Name> demo_app </Name><DisplayName>Demo</DisplayName><DocumentUri>/CanvasApps/demo_app_DocumentUri.msapp</DocumentUri></CanvasApp>");
        var loaded = Load(t.Path);
        Assert.Equal(["demo_app"], loaded.CanvasAppsWithoutPackageKeys);
        Assert.Equal([("Demo", "CanvasApps/demo_app_DocumentUri.msapp")], loaded.CanvasAppsWithoutPackage);
        Assert.Equal([Note], SolutionDiff.Compare(loaded, loaded).NotCompared);
    }

    [Theory]
    [InlineData(true, "new", ChangeKind.Added)]
    [InlineData(false, "old", ChangeKind.Removed)]
    public void An_unmatched_app_with_a_missing_package_reports_the_app_and_its_missing_source(bool adding, string side, ChangeKind kind)
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest());
        var empty = Load(t.Path);
        t.Write("CanvasApps/a.meta.xml", "<CanvasApp><Name> demo_App </Name><DisplayName>Demo</DisplayName><DocumentUri>/CanvasApps/a.msapp</DocumentUri></CanvasApp>");
        var missing = Load(t.Path);

        var result = adding ? SolutionDiff.Compare(empty, missing) : SolutionDiff.Compare(missing, empty);

        Assert.False(result.Complete);
        var change = Assert.Single(result.Changes);
        Assert.Equal((kind, "canvasApp", "demo_App"), (change.Kind, change.Component, change.Key));
        Assert.Equal([new UncomparedEntry("file", "CanvasApps/demo_App (source)", side, 1)], result.Uncompared);
        Assert.Contains("demo_App", Assert.Single(result.NotCompared));
        Assert.Contains(side, Assert.Single(result.NotCompared));
        Assert.True(SolutionDiff.Compare(empty, Canvas("1", "source")).Complete);
    }

    [Theory]
    [InlineData("pointer")]
    [InlineData("header")]
    [InlineData("editor")]
    public void A_package_with_no_app_source_names_its_app_as_well_as_the_uncompared_binary(string kind)
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("CanvasApps/demo.meta.xml", "<CanvasApp><Name> demo_app </Name><DisplayName>Demo</DisplayName><DocumentUri>/CanvasApps/a.msapp</DocumentUri></CanvasApp>");
        if (kind == "pointer")
        {
            t.Write("CanvasApps/a.msapp", "version https://git-lfs.github.com/spec/v1");
        }
        else
        {
            SolutionZip.Msapp(Path.Combine(t.Path, "CanvasApps", "a.msapp"),
                kind == "header" ? ("Header.json", "{}") : ("Src/_EditorState.pa.yaml", "EditorState: 1"));
        }

        var app = Load(t.Path);
        var result = SolutionDiff.Compare(app, app);

        Assert.False(result.Complete);
        Assert.Empty(result.Changes);
        Assert.Contains(new UncomparedEntry("file", "CanvasApps/demo_app (source)", "both", 1), result.Uncompared);
        Assert.Contains(result.Uncompared, e => e.Source == "CanvasApps/");
        Assert.Equal(["CanvasApps/a.msapp"], app.CanvasAppsWithoutSource);
    }

    [Fact]
    public void A_damaged_package_member_keeps_formula_findings_but_no_partial_digest()
    {
        using var t = new TempFolder().Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("CanvasApps/demo.meta.xml", "<CanvasApp><Name>app</Name><DocumentUri>/CanvasApps/a.msapp</DocumentUri></CanvasApp>");
        SolutionZip.Msapp(Path.Combine(t.Path, "CanvasApps", "a.msapp"),
            ("Src/App.pa.yaml", "App:\n  Properties:\n    OnStart: =ForAll(items, Patch(items, ThisRecord))\n"),
            ("Src/Broken.pa.yaml", "Screens: invalid"));

        var app = Load(t.Path);
        Assert.Contains(PowerOps.Core.Rules.Analyzer.Run(app), f => f.RuleId == "PO018");
        Assert.Contains(PowerOps.Core.Rules.Analyzer.NotChecked(app), n => n.Contains("Src/Broken.pa.yaml"));
        Assert.Empty(app.CanvasSourceDigests);
        Assert.Contains(new UncomparedEntry("file", "CanvasApps/app (source)", "both", 1), SolutionDiff.Compare(app, app).Uncompared);
    }

    private static string LabelForm(params string[] descriptions) =>
        $"<forms><systemform><formid>{{{G1}}}</formid><form><tabs><tab>{string.Concat(descriptions.Select(d => $"<labels><label description=\"{d}\" languagecode=\"1033\" /></labels>"))}</tab></tabs></form></systemform></forms>";

    private static Solution Labelled(string managed, params string[] descriptions)
    {
        using var t = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest(managed: managed))
            .Write("Entities/stx_Item/Entity.xml", SolutionXml.Entity("stx_Item", "stx_items"))
            .Write($"Entities/stx_Item/FormXml/main/{{{G1}}}.xml", LabelForm(descriptions));
        return Load(t.Path);
    }

    [Fact]
    public void A_label_description_a_managed_export_empties_is_no_change_but_a_changed_text_or_a_same_flavour_emptying_is()
    {
        var unmanaged = Labelled("0", "General", "Service Request Date Time");
        var form = Assert.Single(unmanaged.Forms);
        Assert.Equal(["General", "Service Request Date Time"], form.LabelDescriptions);
        Assert.Equal(form.StructureDigest, Assert.Single(Labelled("1", "General", "").Forms).StructureDigest);

        // Across flavours: emptied is not a change, either way round; a changed text or a lost label is.
        Assert.Equal(["Changed solution managed: unmanaged → managed"], Plain(SolutionDiff.Compare(unmanaged, Labelled("1", "General", ""))));
        Assert.Equal(["Changed solution managed: managed → unmanaged"], Plain(SolutionDiff.Compare(Labelled("1", "", ""), unmanaged)));
        Assert.Contains($"Changed form {G1}: definition changed", Plain(SolutionDiff.Compare(Labelled("0", "Old"), Labelled("1", "New"))));
        Assert.Contains($"Changed form {G1}: definition changed", Plain(SolutionDiff.Compare(unmanaged, Labelled("1", "General"))));

        // Same flavour: emptying a label is an edit.
        Assert.Equal([$"Changed form {G1}: definition changed"], Plain(SolutionDiff.Compare(Labelled("0", "Label"), Labelled("0", ""))));
        Assert.Equal([$"Changed form {G1}: definition changed"], Plain(SolutionDiff.Compare(Labelled("1", ""), Labelled("1", "Label"))));
    }

    private static TempFolder WebFolder(string content) => new TempFolder()
        .Write("Other/Solution.xml", SolutionXml.Manifest())
        .Write("WebResources/demo_a.js", content)
        .Write("WebResources/demo_a.js.data.xml", "<WebResource><Name>demo_a.js</Name><FileName>/WebResources/demo_a.js</FileName></WebResource>")
        .Write("Notes/readme.txt", "notes");

    private static string WebZip(TempFolder output, string name, string content)
    {
        using var t = new TempFolder()
            .Write("solution.xml", SolutionXml.Manifest())
            .Write("customizations.xml", SolutionXml.Customizations("<WebResources><WebResource><Name>demo_a.js</Name><FileName>/WebResources/demo_a.js</FileName></WebResource></WebResources>"))
            .Write("WebResources/demo_a.js", content);
        var zip = Path.Combine(output.Path, name);
        System.IO.Compression.ZipFile.CreateFromDirectory(t.Path, zip);
        return zip;
    }

    [Fact]
    public void Uncompared_web_resources_say_their_content_differs_only_when_it_does_in_a_folder_and_in_a_zip()
    {
        using var a = WebFolder("x");
        using var b = WebFolder("x");
        using var c = WebFolder("y");
        var same = SolutionDiff.Compare(Load(a.Path), Load(b.Path));
        Assert.Contains("WebResources: 1 element not compared by diff", same.NotCompared);
        Assert.DoesNotContain(same.NotCompared, n => n.Contains("content differs", StringComparison.Ordinal));
        Assert.All(same.Uncompared, u => Assert.False(u.ContentDiffers));

        var edited = SolutionDiff.Compare(Load(a.Path), Load(c.Path));
        Assert.Contains("WebResources: 1 element not compared by diff (content differs)", edited.NotCompared);
        Assert.Contains("Notes/: 1 file not compared by diff", edited.NotCompared);
        Assert.True(Assert.Single(edited.Uncompared, u => u.Source == "WebResources").ContentDiffers);

        using var zips = new TempFolder();
        var (z1, z2, z3) = (WebZip(zips, "1.zip", "x"), WebZip(zips, "2.zip", "x"), WebZip(zips, "3.zip", "y"));
        Assert.Equal(["WebResources: 1 element not compared by diff"], SolutionDiff.Compare(Load(z1), Load(z2)).NotCompared);
        Assert.Equal(["WebResources: 1 element not compared by diff (content differs)"], SolutionDiff.Compare(Load(z1), Load(z3)).NotCompared);

        // A folder and a zip digest differently, so they never claim a difference; the flag is not serialized.
        Assert.DoesNotContain(SolutionDiff.Compare(Load(a.Path), Load(z3)).NotCompared, n => n.Contains("content differs", StringComparison.Ordinal));
        var json = new StringWriter();
        PowerOps.Core.Output.DiffReport.WriteJson(edited, json);
        Assert.DoesNotContain("contentDiffers", json.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("contentDigest", json.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_content_digest_over_the_diff_budget_is_skipped_and_claims_nothing()
    {
        var budget = new ReadBudget(maxTotalBytes: 2);
        Assert.Null(StructuralReader.HashStream(new MemoryStream([1, 2, 3]), budget));
        Assert.False(budget.Exceeded);
        Assert.NotNull(StructuralReader.HashStream(new MemoryStream([1]), new ReadBudget()));

        var items = new List<UncomparedItem>();
        StructuralReader.AddFolderAndFileUncompared(["WebResources/a.js", "WebResources/a.js.data.xml", "x.txt"], items, p => p == "x.txt" ? "h" : null);
        Assert.Null(Assert.Single(items, i => i.Source == "WebResources").ContentDigest);
        Assert.StartsWith("files:", Assert.Single(items, i => i.Source == "x.txt").ContentDigest);

        // A digest is not part of an item's equality.
        Assert.Equal(new UncomparedItem("file", "x.txt", 1), items.Single(i => i.Source == "x.txt"));
    }

    // ---- Wave I fixtures ----

    private static string Fixture(params string[] parts) => Path.Combine([Golden.RepoRoot, "tests", "fixtures", .. parts]);

    [Fact]
    public void The_both_pair_fixture_reports_its_managed_overrides_as_managed_variant_changes()
    {
        var (v1, v2) = (Load(Fixture("both-pair", "v1")), Load(Fixture("both-pair", "v2")));
        Assert.True(v1.Both && v2.Both);
        Assert.Null(v1.ManagedVariant);
        Assert.NotNull(v2.ManagedVariant);

        var diff = SolutionDiff.Compare(v1, v2);
        Assert.Equal(
            [
                "Changed solution version: 1.0.0.0 → 1.0.0.1",
                "Changed rolePrivilege 00000000-0000-0000-0000-0000000000c6/prvReadcnt_asset: level: Basic → Global (managed variant)",
                "Changed form 00000000-0000-0000-0000-0000000000c1: definition changed (managed variant)",
            ],
            Lines(diff));
        Assert.Equal(["WebResources: 1 element not compared by diff"], diff.NotCompared);
        Assert.Empty(SolutionDiff.Compare(v2, v2).Changes);
    }

    [Fact]
    public void The_flavour_pair_fixture_differs_only_in_the_managed_flag()
    {
        var (unmanaged, managed) = (Load(Fixture("flavour-pair", "unmanaged")), Load(Fixture("flavour-pair", "managed")));
        Assert.NotEqual(Assert.Single(unmanaged.Forms).Digest, Assert.Single(managed.Forms).Digest);

        var diff = SolutionDiff.Compare(unmanaged, managed);
        Assert.Equal(["Changed solution managed: unmanaged → managed"], Lines(diff));
        Assert.Equal(["WebResources: 1 element not compared by diff"], diff.NotCompared);
        Assert.Equal(["Changed solution managed: managed → unmanaged"], Lines(SolutionDiff.Compare(managed, unmanaged)));
    }

    private sealed class TrackingStream(byte[] data, bool canSeek) : Stream
    {
        private int _pos;

        public long BytesRead { get; private set; }

        public override bool CanRead => true;

        public override bool CanSeek => canSeek;

        public override bool CanWrite => false;

        public override long Length => canSeek ? data.Length : throw new NotSupportedException();

        public override long Position
        {
            get => canSeek ? _pos : throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(count, data.Length - _pos);
            if (n <= 0)
            {
                return 0;
            }

            Array.Copy(data, _pos, buffer, offset, n);
            _pos += n;
            BytesRead += n;
            return n;
        }

        public override void Flush() => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void HashStream_respects_budget_without_overreading_and_normalizes_text_crlf()
    {
        // Seekable stream over budget returns null reading zero bytes; non-seekable stops strictly within shared budget across multiple streams.
        var payload = "0123456789A"u8.ToArray();
        var seekable = new TrackingStream(payload, canSeek: true);
        Assert.Null(StructuralReader.HashStream(seekable, new ReadBudget(maxTotalBytes: 4)));
        Assert.Equal(0, seekable.BytesRead);

        var s1 = new TrackingStream(payload, canSeek: false);
        var s2 = new TrackingStream(payload, canSeek: false);
        var s3 = new TrackingStream(payload, canSeek: false);
        var shared = new ReadBudget(maxTotalBytes: 4);
        Assert.Null(StructuralReader.HashStream(s1, shared));
        Assert.Null(StructuralReader.HashStream(s2, shared));
        Assert.Null(StructuralReader.HashStream(s3, shared));
        Assert.Equal(4, s1.BytesRead + s2.BytesRead + s3.BytesRead);
        Assert.Equal(0, s2.BytesRead + s3.BytesRead);
        Assert.False(shared.Exceeded);

        // Exact fit succeeds on seekable stream at 4-byte budget and on non-seekable stream when 1 byte remains for EOF detection.
        Assert.NotNull(StructuralReader.HashStream(new TrackingStream("abcd"u8.ToArray(), canSeek: true), new ReadBudget(maxTotalBytes: 4)));
        Assert.NotNull(StructuralReader.HashStream(new TrackingStream("abcd"u8.ToArray(), canSeek: false), new ReadBudget(maxTotalBytes: 5)));

        // CRLF text (including a CRLF pair split at the 81920-byte chunk boundary) hashes equal to LF, while binary holding NUL preserves raw bytes.
        var prefix = new string('x', 81919);
        var crlfBoundary = System.Text.Encoding.UTF8.GetBytes(prefix + "\r\ntail\r\n");
        var lfBoundary = System.Text.Encoding.UTF8.GetBytes(prefix + "\ntail\n");
        Assert.Equal(
            StructuralReader.HashStream(new MemoryStream(lfBoundary), new ReadBudget()),
            StructuralReader.HashStream(new MemoryStream(crlfBoundary), new ReadBudget()));

        Assert.NotEqual(
            StructuralReader.HashStream(new MemoryStream([0, (byte)'\r', (byte)'\n']), new ReadBudget()),
            StructuralReader.HashStream(new MemoryStream([0, (byte)'\n']), new ReadBudget()));
    }

    [Fact]
    public void Both_against_managed_reports_cleared_form_label_and_cross_flavour_only_ignores_managed_side_blanks()
    {
        static string LabeledForm(string? desc) =>
            $"<forms><systemform><formid>{{{G1}}}</formid><form><tabs><tab name=\"t\"><labels><label description=\"{desc ?? ""}\" languagecode=\"1033\" /></labels></tab></tabs></form></systemform></forms>";

        using var bothFolder = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest("S", "1.0.0.0", "2", "pub", "p"))
            .Write("Other/Customizations.xml", "<ImportExportXml><Entities /><Roles /></ImportExportXml>")
            .Write("Entities/p_Item/Entity.xml", """<Entity><Name LocalizedName="Item" OriginalName="Item">p_Item</Name><EntityInfo><entity Name="p_Item"><attributes /></entity></EntityInfo><FormXml /><SavedQueries /><RibbonDiffXml /></Entity>""")
            .Write($"Entities/p_Item/FormXml/main/{{{G1}}}.xml", LabeledForm("Main title"))
            .Write($"Entities/p_Item/FormXml/main/{{{G1}}}_managed.xml", LabeledForm("Main title"));

        using var managedCleared = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest("S", "1.0.0.0", "1", "pub", "p"))
            .Write("Other/Customizations.xml", "<ImportExportXml><Entities /><Roles /></ImportExportXml>")
            .Write("Entities/p_Item/Entity.xml", """<Entity><Name LocalizedName="Item" OriginalName="Item">p_Item</Name><EntityInfo><entity Name="p_Item"><attributes /></entity></EntityInfo><FormXml /><SavedQueries /><RibbonDiffXml /></Entity>""")
            .Write($"Entities/p_Item/FormXml/main/{{{G1}}}.xml", LabeledForm(""));

        // Both vs managed is comparing managed-vs-managed, so clearing a label description MUST be reported.
        var bothDiff = SolutionDiff.Compare(Load(bothFolder.Path), Load(managedCleared.Path));
        Assert.Equal([$"Changed form {G1}: definition changed"], Lines(bothDiff));

        // Real unmanaged-vs-managed: unmanaged has text and managed clears it -> suppressed; reverse (unmanaged blank, managed has text) -> reported.
        using var unmanagedWithDesc = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest("S", "1.0.0.0", "0", "pub", "p"))
            .Write("Other/Customizations.xml", "<ImportExportXml><Entities /><Roles /></ImportExportXml>")
            .Write("Entities/p_Item/Entity.xml", """<Entity><Name LocalizedName="Item" OriginalName="Item">p_Item</Name><EntityInfo><entity Name="p_Item"><attributes /></entity></EntityInfo><FormXml /><SavedQueries /><RibbonDiffXml /></Entity>""")
            .Write($"Entities/p_Item/FormXml/main/{{{G1}}}.xml", LabeledForm("Main title"));
        using var unmanagedBlank = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest("S", "1.0.0.0", "0", "pub", "p"))
            .Write("Other/Customizations.xml", "<ImportExportXml><Entities /><Roles /></ImportExportXml>")
            .Write("Entities/p_Item/Entity.xml", """<Entity><Name LocalizedName="Item" OriginalName="Item">p_Item</Name><EntityInfo><entity Name="p_Item"><attributes /></entity></EntityInfo><FormXml /><SavedQueries /><RibbonDiffXml /></Entity>""")
            .Write($"Entities/p_Item/FormXml/main/{{{G1}}}.xml", LabeledForm(""));
        using var managedWithDesc = new TempFolder()
            .Write("Other/Solution.xml", SolutionXml.Manifest("S", "1.0.0.0", "1", "pub", "p"))
            .Write("Other/Customizations.xml", "<ImportExportXml><Entities /><Roles /></ImportExportXml>")
            .Write("Entities/p_Item/Entity.xml", """<Entity><Name LocalizedName="Item" OriginalName="Item">p_Item</Name><EntityInfo><entity Name="p_Item"><attributes /></entity></EntityInfo><FormXml /><SavedQueries /><RibbonDiffXml /></Entity>""")
            .Write($"Entities/p_Item/FormXml/main/{{{G1}}}.xml", LabeledForm("Main title"));

        Assert.Equal(["Changed solution managed: unmanaged → managed"], Lines(SolutionDiff.Compare(Load(unmanagedWithDesc.Path), Load(managedCleared.Path))));
        Assert.Equal(
            ["Changed solution managed: unmanaged → managed", $"Changed form {G1}: definition changed"],
            Lines(SolutionDiff.Compare(Load(unmanagedBlank.Path), Load(managedWithDesc.Path))));
    }
}