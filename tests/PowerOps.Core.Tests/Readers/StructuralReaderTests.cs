using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;
using PowerOps.Core.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Readers;

public class StructuralReaderTests
{
    private static TempFolder UnpackedFull(
        string? entityName = "stx_Item",
        string? viewLocalizedNames = null,
        string? extraFormXml = null)
    {
        var t = new TempFolder();
        t.Write("Other/Solution.xml", SolutionXml.Manifest("StructSample", "1.0.0.0", "0", "sample", "stx"))
            .Write("Other/Customizations.xml", "<ImportExportXml><Entities /><Roles /><Workflows /><EntityRelationships /><AppModules /><Languages><Language>1033</Language></Languages></ImportExportXml>")
            .Write("Other/FieldSecurityProfiles.xml", """
                <FieldSecurityProfiles>
                  <FieldSecurityProfile fieldsecurityprofileid="{00000000-0000-0000-0000-000000000010}" name="SampleProfile" />
                </FieldSecurityProfiles>
                """)
            .Write("Entities/" + entityName + "/Entity.xml", $"""
                <Entity>
                  <Name LocalizedName="Item" OriginalName="Item">{entityName}</Name>
                  <EntityInfo>
                    <entity Name="{entityName}">
                      <attributes>
                        <attribute PhysicalName="{entityName}_name">
                          <Type>nvarchar</Type>
                          <Name>{entityName}_name</Name>
                          <LogicalName>{entityName}_name</LogicalName>
                          <RequiredLevel>required</RequiredLevel>
                          <MaxLength>100</MaxLength>
                        </attribute>
                      </attributes>
                    </entity>
                  </EntityInfo>
                  <FormXml />
                  <SavedQueries />
                  <RibbonDiffXml />
                </Entity>
                """)
            .Write($"Entities/{entityName}/RibbonDiff.xml", """
                <RibbonDiffXml>
                  <CustomActions />
                  <Templates><RibbonTemplates Id="Mscrm.Templates" /></Templates>
                  <CommandDefinitions />
                  <RuleDefinitions />
                  <LocLabels />
                </RibbonDiffXml>
                """)
            .Write($"Entities/{entityName}/FormXml/main/{{00000000-0000-0000-0000-000000000001}}.xml", extraFormXml ?? """
                <forms>
                  <systemform>
                    <formid>{00000000-0000-0000-0000-000000000001}</formid>
                    <form><tabs><tab name="general" /></tabs></form>
                  </systemform>
                </forms>
                """)
            .Write($"Entities/{entityName}/FormXml/quick/{{00000000-0000-0000-0000-000000000002}}.xml", """
                <forms>
                  <systemform>
                    <formid>{00000000-0000-0000-0000-000000000002}</formid>
                    <form><tabs><tab name="quick" /></tabs></form>
                  </systemform>
                </forms>
                """)
            .Write($"Entities/{entityName}/FormXml/card/{{00000000-0000-0000-0000-000000000003}}.xml", """
                <forms>
                  <systemform>
                    <formid>{00000000-0000-0000-0000-000000000003}</formid>
                    <form><tabs><tab name="card" /></tabs></form>
                  </systemform>
                </forms>
                """)
            .Write($"Entities/{entityName}/SavedQueries/{{00000000-0000-0000-0000-000000000004}}.xml", $$"""
                <savedqueries>
                  <savedquery>
                    <savedqueryid>{00000000-0000-0000-0000-000000000004}</savedqueryid>
                    <querytype>0</querytype>
                    <fetchxml><fetch><entity name="{{entityName}}" /></fetch></fetchxml>
                    {{(viewLocalizedNames ?? "<LocalizedNames><LocalizedName description=\"Active Items\" languagecode=\"1033\" /></LocalizedNames>")}}
                  </savedquery>
                </savedqueries>
                """)
            .Write("Other/Relationships/Rel1.xml", $"""
                <EntityRelationships>
                  <EntityRelationship Name="stx_rel1">
                    <EntityRelationshipType>OneToMany</EntityRelationshipType>
                    <ReferencingEntityName>{entityName}</ReferencingEntityName>
                    <ReferencedEntityName>account</ReferencedEntityName>
                    <CascadeDelete>Restrict</CascadeDelete>
                  </EntityRelationship>
                </EntityRelationships>
                """)
            .Write("Roles/Reader.xml", """
                <Role id="{00000000-0000-0000-0000-000000000005}" name="Sample Reader">
                  <IsCustomizable>1</IsCustomizable>
                  <RolePrivileges>
                    <RolePrivilege name="prvReadstx_item" level="Global" />
                    <RolePrivilege name="prvWritestx_item" />
                    <RolePrivilege name="prvReadstx_item" level="Global" />
                  </RolePrivileges>
                </Role>
                """)
            .Write("AppModules/stx_App/AppModule.xml", """
                <AppModule>
                  <UniqueName>stx_App</UniqueName>
                  <IntroducedVersion>1.0.0.0</IntroducedVersion>
                  <AppModuleComponents>
                    <AppModuleComponent type="62" schemaName="stx_Map" />
                  </AppModuleComponents>
                  <appelements>
                    <appelement><canvasappid><name>stx_page</name></canvasappid></appelement>
                  </appelements>
                  <AppModuleRoleMaps>
                    <Role id="{00000000-0000-0000-0000-000000000005}" />
                  </AppModuleRoleMaps>
                </AppModule>
                """);
        return t;
    }

    [Fact]
    public void Default_load_sets_StructureLoaded_false_skips_diff_only_reads_and_keeps_analyze_unchanged()
    {
        using var t = UnpackedFull();
        var s = SolutionLoader.Load(t.Path);

        Assert.False(s.StructureLoaded);
        Assert.Empty(s.Tables);
        Assert.Empty(s.Forms);
        Assert.Empty(s.Views);
        Assert.Empty(s.CanvasSourceDigests);
        Assert.Empty(s.Unread);
        Assert.Empty(s.Uncompared);

        // Ordinary-read metadata still populates at zero extra file I/O, preserving duplicate privileges for later diff checks.
        var rel = Assert.Single(s.Relationships);
        Assert.Equal("stx_rel1", rel.Name);
        var role = Assert.Single(s.Roles);
        Assert.Equal(3, role.PrivilegeLevels.Count);
        Assert.Equal(("prvWritestx_item", "(none)"), role.PrivilegeLevels[1]);
        Assert.NotEmpty(role.SettingsDigest);
        Assert.NotEmpty(role.BodyDigest);
        var app = Assert.Single(s.AppModules);
        Assert.NotEmpty(app.SettingsDigest);
        Assert.NotEmpty(app.Digest);

        var yaml = SolutionLoader.Load(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"));
        Assert.False(yaml.StructureLoaded);
        Assert.Empty(yaml.Tables);
        Assert.Empty(yaml.Forms);
        Assert.Empty(yaml.Views);
        Assert.Empty(yaml.CanvasSourceDigests);
        Assert.Empty(yaml.Unread);
        Assert.Empty(yaml.Uncompared);
        Assert.NotEmpty(yaml.Relationships);
    }

    [Fact]
    public void IncludeStructure_true_reads_real_export_zip_and_clean_seed_and_agent_fixtures()
    {
        var ctx = new LoadContext { IncludeStructure = true };

        var cls = SolutionLoader.Load(Path.Combine(Golden.RepoRoot, "tests", "fixtures", "zips", "ColumnLevelSecuritySampleSolution.zip"), ctx);
        Assert.True(cls.StructureLoaded);
        var table = Assert.Single(cls.Tables);
        Assert.Equal("sample_Example", table.Name);
        Assert.Equal(22, table.Columns.Count);
        Assert.NotNull(table.RibbonDigest);
        Assert.Equal(3, cls.Forms.Count);
        Assert.Equal(["card", "main", "quick"], cls.Forms.Select(f => f.Kind).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(7, cls.Views.Count);
        Assert.Single(cls.Roles);
        Assert.Equal(6, cls.Relationships.Count);
        Assert.Empty(cls.Unread);
        Assert.Equal(
            [("customizationsElement", "FieldSecurityProfiles", 1), ("folder", "maskingrules/", 6)],
            cls.Uncompared.OrderBy(u => u.Kind).Select(u => (u.Kind, u.Source, u.Count)).ToArray());

        foreach (var cleanPath in new[]
        {
            Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "new-ui", "v1.zip"),
            Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "new-ui", "v2.zip"),
            Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "new-ui", "v1-no-learn-tool.zip"),
            Path.Combine(Golden.RepoRoot, "tests", "fixtures", "agents", "dataverse-tools"),
            Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed", "v1"),
            Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"),
        })
        {
            var sol = SolutionLoader.Load(cleanPath, new LoadContext { IncludeStructure = true });
            Assert.True(sol.StructureLoaded);
            Assert.Empty(sol.Unread);
            Assert.Empty(sol.Uncompared);
        }
    }

    [Fact]
    public void Unpacked_and_export_shaped_zip_unmanaged_and_managed_produce_equal_digests()
    {
        using var t = UnpackedFull();
        using var zips = new TempFolder();
        var unmanagedZip = Path.Combine(zips.Path, "unmanaged.zip");
        var managedZip = Path.Combine(zips.Path, "managed.zip");
        SolutionZip.CreateExport(t.Path, unmanagedZip, managed: false);
        SolutionZip.CreateExport(t.Path, managedZip, managed: true);

        var ctx = new LoadContext { IncludeStructure = true };
        var unpacked = SolutionLoader.Load(t.Path, ctx);
        var uZip = SolutionLoader.Load(unmanagedZip, ctx);
        var mZip = SolutionLoader.Load(managedZip, ctx);

        foreach (var zip in new[] { uZip, mZip })
        {
            Assert.Equal(unpacked.Tables[0].SettingsDigest, zip.Tables[0].SettingsDigest);
            Assert.Equal(unpacked.Tables[0].RibbonDigest, zip.Tables[0].RibbonDigest);
            Assert.Equal(unpacked.Tables[0].Columns, zip.Tables[0].Columns);
            Assert.Equal(unpacked.Forms.Select(f => (f.Id, f.Kind, f.Digest)), zip.Forms.Select(f => (f.Id, f.Kind, f.Digest)));
            Assert.Equal(unpacked.Views.Select(v => (v.Id, v.Name, v.Digest)), zip.Views.Select(v => (v.Id, v.Name, v.Digest)));
            Assert.Equal(unpacked.Roles[0].SettingsDigest, zip.Roles[0].SettingsDigest);
            Assert.Equal(unpacked.Roles[0].BodyDigest, zip.Roles[0].BodyDigest);
            Assert.Equal(unpacked.Roles[0].PrivilegeLevels, zip.Roles[0].PrivilegeLevels);
            Assert.Equal(
                (unpacked.Relationships[0].SettingsDigest, unpacked.Relationships[0].Digest),
                (zip.Relationships[0].SettingsDigest, zip.Relationships[0].Digest));
            Assert.Equal(
                (unpacked.AppModules[0].SettingsDigest, unpacked.AppModules[0].Digest),
                (zip.AppModules[0].SettingsDigest, zip.AppModules[0].Digest));
            Assert.Equal(unpacked.Uncompared, zip.Uncompared);
        }
    }

    [Fact]
    public void CanvasSourceDigests_is_keyed_by_Name_and_excludes_EditorState_in_yaml()
    {
        using var t = new TempFolder();
        t.Write("solutions/Demo/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Demo\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("publishers/p/publisher.yml", "Publisher:\n  UniqueName: p\n  CustomizationPrefix: p\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /canvasapps/app_folder\n")
            .Write("solutions/OtherSol/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Other\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("other_unreferenced/extra.txt", "ignored because sibling solution\n")
            .Write("canvasapps/app_folder/canvasapp.yml", "CanvasApp:\n  Name: actual_app_name\n  DisplayName: Friendly App Title\n  AppVersion: 2026-01-01T00:00:00Z\n")
            .Write("canvasapps/app_folder/app_folder_DocumentUri/Src/Screen1.pa.yaml", "Screens:\n  Screen1:\n    Children: []\n")
            .Write("canvasapps/app_folder/app_folder_DocumentUri/Src/_EditorState.pa.yaml", "EditorState:\n  Zoom: 100\n");

        var yml = Path.Combine(t.Path, "solutions", "Demo", "solution.yml");
        var first = SolutionLoader.Load(yml, new LoadContext { IncludeStructure = true });

        Assert.True(first.CanvasSourceDigests.ContainsKey("actual_app_name"));
        Assert.False(first.CanvasSourceDigests.ContainsKey("Friendly App Title"));
        Assert.Empty(first.Uncompared);

        // Editing _EditorState.pa.yaml leaves CanvasSourceDigests equal and Uncompared empty.
        t.Write("canvasapps/app_folder/app_folder_DocumentUri/Src/_EditorState.pa.yaml", "EditorState:\n  Zoom: 150\n");
        var editorEdited = SolutionLoader.Load(yml, new LoadContext { IncludeStructure = true });
        Assert.Equal(first.CanvasSourceDigests["actual_app_name"], editorEdited.CanvasSourceDigests["actual_app_name"]);
        Assert.Empty(editorEdited.Uncompared);

        // Editing Screen1.pa.yaml changes CanvasSourceDigests.
        t.Write("canvasapps/app_folder/app_folder_DocumentUri/Src/Screen1.pa.yaml", "Screens:\n  Screen1:\n    Children:\n    - Label1:\n        Text: '=1'\n");
        var sourceEdited = SolutionLoader.Load(yml, new LoadContext { IncludeStructure = true });
        Assert.NotEqual(first.CanvasSourceDigests["actual_app_name"], sourceEdited.CanvasSourceDigests["actual_app_name"]);
    }

    [Fact]
    public void View_localized_name_picks_1033_else_lowest_integer_languagecode_identically_across_layouts()
    {
        const string Localized = """
            <LocalizedNames>
              <LocalizedName description="French" languagecode="1036" />
              <LocalizedName description="Base7" languagecode="7" />
              <LocalizedName description="German" languagecode="1031" />
            </LocalizedNames>
            """;
        using var t = UnpackedFull("stx_Item", Localized);
        using var zips = new TempFolder();
        var zipPath = Path.Combine(zips.Path, "exp.zip");
        SolutionZip.CreateExport(t.Path, zipPath);

        using var y = new TempFolder();
        y.Write("solutions/Demo/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Demo\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("publishers/p/publisher.yml", "Publisher:\n  UniqueName: p\n  CustomizationPrefix: stx\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /entities/stx_item\n")
            .Write("entities/stx_item/entity.yml", "Entity:\n  Name:\n    '#text': stx_Item\n  EntityInfo:\n    entity:\n      '@Name': stx_Item\n")
            .Write("entities/stx_item/savedqueries/00000000-0000-0000-0000-000000000004/savedquery.yml", """
                savedquery:
                  savedqueryid: '{00000000-0000-0000-0000-000000000004}'
                  LocalizedNames:
                    LocalizedName:
                    - '@description': French
                      '@languagecode': 1036
                    - '@description': Base7
                      '@languagecode': 7
                    - '@description': German
                      '@languagecode': 1031
                """);

        var ctx = new LoadContext { IncludeStructure = true };
        Assert.Equal("stx_Item: Base7", Assert.Single(SolutionLoader.Load(t.Path, ctx).Views).Name);
        Assert.Equal("stx_Item: Base7", Assert.Single(SolutionLoader.Load(zipPath, ctx).Views).Name);
        Assert.Equal("stx_Item: Base7", Assert.Single(SolutionLoader.Load(Path.Combine(y.Path, "solutions", "Demo", "solution.yml"), ctx).Views).Name);
    }

    [Fact]
    public void Malformed_or_deep_diff_only_files_and_shell_entities_record_keyed_unread_entries()
    {
        using var t = UnpackedFull();
        t.Write("Entities/stx_Item/FormXml/main/{00000000-0000-0000-0000-000000000001}.xml", "<forms><unclosed")
            .Write("Entities/stx_Item/RibbonDiff.xml", "<RibbonDiffXml><bad")
            .Write("Entities/stx_Shell/Entity.xml", "<Entity><Name>stx_Shell</Name></Entity>")
            .Write("Entities/stx_Partial/Entity.xml", "<Entity><Name>stx_Partial</Name><EntityInfo><entity Name=\"stx_Partial\"></entity></EntityInfo></Entity>");

        var sol = SolutionLoader.Load(t.Path, new LoadContext { IncludeStructure = true });
        Assert.Contains(new UnreadItem("form", "00000000-0000-0000-0000-000000000001", "unreadable-xml") { Scope = new("stx_Item", "main", "00000000-0000-0000-0000-000000000001") }, sol.Unread);
        Assert.Contains(new UnreadItem("ribbon", "stx_Item", "unreadable-xml"), sol.Unread);
        Assert.Contains(new UnreadItem("table", "stx_Shell", "missing-entity-info"), sol.Unread);
        var partial = Assert.Single(sol.Tables, x => x.Name == "stx_Partial");
        Assert.Empty(partial.Columns);
        Assert.All(sol.Unread, u => Assert.DoesNotContain("/", u.Key));

        // Malformed diff-only YAML files (with no relationship trigger on entity.yml).
        using var y = new TempFolder();
        y.Write("solutions/Demo/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Demo\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("publishers/p/publisher.yml", "Publisher:\n  UniqueName: p\n  CustomizationPrefix: stx\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /entities/stx_bad\n")
            .Write("entities/stx_bad/entity.yml", ": [broken yaml")
            .Write("entities/stx_bad/attributes/stx_col.yml", ": [broken")
            .Write("entities/stx_bad/formxml/main/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/systemform.yml", ": [broken")
            .Write("entities/stx_bad/savedqueries/11111111-2222-3333-4444-555555555555/savedquery.yml", ": [broken")
            .Write("entities/stx_bad/ribbondiffs/ribbondiff.yml", ": [broken");

        var ySol = SolutionLoader.Load(Path.Combine(y.Path, "solutions", "Demo", "solution.yml"), new LoadContext { IncludeStructure = true });
        Assert.Contains(new UnreadItem("table", "stx_bad", "unreadable-xml"), ySol.Unread);
        Assert.Contains(new UnreadItem("column", "stx_bad.stx_col", "unreadable-xml"), ySol.Unread);
        Assert.Contains(new UnreadItem("form", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee", "unreadable-xml") { Scope = new("stx_bad", "main", "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee") }, ySol.Unread);
        Assert.Contains(new UnreadItem("view", "11111111-2222-3333-4444-555555555555", "unreadable-xml") { Scope = new("stx_bad", null, "11111111-2222-3333-4444-555555555555") }, ySol.Unread);
        Assert.Contains(new UnreadItem("ribbon", "stx_bad", "unreadable-xml"), ySol.Unread);
    }

    [Fact]
    public void Ordinary_read_triggers_and_C1_files_still_throw_InvalidDataException()
    {
        // Malformed Entity.xml triggered by agent Dataverse tool still throws.
        using var tAgent = new TempFolder();
        tAgent.Write("Other/Solution.xml", SolutionXml.Manifest())
            .Write("Entities/demo_Ticket/Entity.xml", "<Entity><broken")
            .Write("bots/b/bot.xml", "<bot schemaname=\"demo_Bot\" />")
            .Write("botcomponents/c/botcomponent.xml", "<botcomponent schemaname=\"c\"><componenttype>9</componenttype><parentbotid><schemaname>demo_Bot</schemaname></parentbotid></botcomponent>")
            .Write("botcomponents/c/data", """
                kind: TaskDialog
                inputs:
                  - propertyName: entityName
                    kind: ManualTaskInput
                    value: demo_tickets
                action:
                  kind: InvokeFlowTaskAction
                """);
        Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(tAgent.Path, new LoadContext { IncludeStructure = true }));

        // Malformed entity.yml triggered by relationship role still throws.
        using var yRel = new TempFolder();
        yRel.Write("solutions/Demo/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Demo\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("publishers/p/publisher.yml", "Publisher:\n  UniqueName: p\n  CustomizationPrefix: stx\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /entities/stx_a\n  - '@path': /entityrelationships/r1\n")
            .Write("entities/stx_a/entity.yml", ": [broken")
            .Write("entityrelationships/r1/entityrelationship.yml", """
                EntityRelationship:
                  '@Name': r1
                  EntityRelationshipType: OneToMany
                  ReferencingEntityName: stx_a
                  EntityRelationshipRoles:
                    EntityRelationshipRole:
                      RelationshipRoleType: 1
                      NavigationPropertyName: nav1
                """);
        Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(Path.Combine(yRel.Path, "solutions", "Demo", "solution.yml"), new LoadContext { IncludeStructure = true }));
    }

    [Fact]
    public void DiffBudget_overrun_discards_partial_structure_keeps_canvas_sources_and_isolates_ordinary_budget()
    {
        using var t = UnpackedFull();
        using var zips = new TempFolder();
        var zipPath = Path.Combine(zips.Path, "small.zip");
        SolutionZip.CreateExport(t.Path, zipPath);

        // Node budget overrun on unpacked XML.
        var nodeCtx = new LoadContext(() => new ReadBudget(), () => new ReadBudget(maxNodes: 2)) { IncludeStructure = true };
        var nodeSol = SolutionLoader.Load(t.Path, nodeCtx);
        Assert.Contains(new UnreadItem("structure", "readBudget", "read-budget"), nodeSol.Unread);
        Assert.Single(nodeSol.Unread);
        Assert.Empty(nodeSol.Tables);
        Assert.Empty(nodeSol.Forms);
        Assert.Empty(nodeSol.Views);

        // ZipReader.OpenEntry MaxFileBytes overrun on diff-only zip entry.
        var unpackedZipPath = Path.Combine(zips.Path, "unpacked-in-zip.zip");
        SolutionZip.Create(t.Path, unpackedZipPath);
        var fileCtx = new LoadContext(() => new ReadBudget(), () => new ReadBudget(maxFileBytes: 10)) { IncludeStructure = true };
        var fileSol = SolutionLoader.Load(unpackedZipPath, fileCtx);
        Assert.Contains(new UnreadItem("structure", "readBudget", "read-budget"), fileSol.Unread);
        Assert.Empty(fileSol.Tables);

        // YAML DiffBudget overrun keeps ordinary-read CanvasSourceDigests and leaves sibling YamlRoot.Budget intact.
        using var y = new TempFolder();
        y.Write("solutions/S1/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: S1\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("solutions/S2/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: S2\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("publishers/p/publisher.yml", "Publisher:\n  UniqueName: p\n  CustomizationPrefix: stx\n")
            .Write("solutions/S1/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /entities/stx_item\n  - '@path': /canvasapps/app1\n")
            .Write("solutions/S2/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /canvasapps/app1\n")
            .Write("entities/stx_item/entity.yml", "Entity:\n  Name:\n    '#text': stx_item\n  EntityInfo:\n    entity:\n      '@Name': stx_item\n")
            .Write("canvasapps/app1/canvasapp.yml", "CanvasApp:\n  Name: app1\n")
            .Write("canvasapps/app1/app1_DocumentUri/Src/Screen1.pa.yaml", "Screens:\n  Screen1:\n    Children: []\n");

        var sharedCtx = new LoadContext(() => new ReadBudget(), () => new ReadBudget(maxNodes: 2)) { IncludeStructure = true };
        var s1 = SolutionLoader.Load(Path.Combine(y.Path, "solutions", "S1", "solution.yml"), sharedCtx);
        Assert.Contains(new UnreadItem("structure", "readBudget", "read-budget"), s1.Unread);
        Assert.True(s1.CanvasSourceDigests.ContainsKey("app1"));
        Assert.Empty(s1.Tables);

        // Sibling S2 still loads with ordinary budget untouched.
        var s2 = SolutionLoader.Load(Path.Combine(y.Path, "solutions", "S2", "solution.yml"), sharedCtx);
        Assert.Empty(s2.Unread);
        Assert.True(s2.CanvasSourceDigests.ContainsKey("app1"));

        // MaxTotalBytes diff-budget overrun also skips uninspected Other/<Name>.xml (emitting file uncompared).
        var bytesCtx = new LoadContext(() => new ReadBudget(), () => new ReadBudget(maxTotalBytes: 100)) { IncludeStructure = true };
        var bytesSol = SolutionLoader.Load(t.Path, bytesCtx);
        Assert.Contains(new UnreadItem("structure", "readBudget", "read-budget"), bytesSol.Unread);
        Assert.Contains(new UncomparedItem("file", "Other/FieldSecurityProfiles.xml", 1), bytesSol.Uncompared);

        // Ordinary ReadBudget overrun still throws InvalidDataException.
        var ordinaryOverrunCtx = new LoadContext(() => new ReadBudget(maxNodes: 2), () => new ReadBudget()) { IncludeStructure = true };
        Assert.Throws<InvalidDataException>(() => SolutionLoader.Load(t.Path, ordinaryOverrunCtx));

        // Over-MaxXmlDepth diff-only form records unreadable-xml rather than throwing.
        using var deep = UnpackedFull();
        var openTags = string.Concat(Enumerable.Repeat("<a>", SolutionParser.MaxXmlDepth + 5));
        var closeTags = string.Concat(Enumerable.Repeat("</a>", SolutionParser.MaxXmlDepth + 5));
        deep.Write("Entities/stx_Item/FormXml/main/{00000000-0000-0000-0000-000000000001}.xml", $"<forms>{openTags}{closeTags}</forms>");
        var deepSol = SolutionLoader.Load(deep.Path, new LoadContext { IncludeStructure = true });
        Assert.Contains(deepSol.Unread, u => u is { Kind: "form", Key: "00000000-0000-0000-0000-000000000001", Reason: "unreadable-xml" });
    }

    [Fact]
    public void Orphan_entity_child_files_and_empty_form_or_view_containers_fall_through_to_uncompared()
    {
        // Unpacked XML with orphaned RibbonDiff, FormXml, and SavedQueries and no Entities/stx_Orphan/Entity.xml.
        using var xmlOrphan = new TempFolder();
        xmlOrphan.Write("Other/Solution.xml", SolutionXml.Manifest("OrphanSample", "1.0.0.0", "0", "sample", "stx"))
            .Write("Entities/stx_Orphan/RibbonDiff.xml", "<RibbonDiffXml><CustomActions /></RibbonDiffXml>")
            .Write("Entities/stx_Orphan/FormXml/main/{00000000-0000-0000-0000-000000000010}.xml", "<forms><systemform><formid>{00000000-0000-0000-0000-000000000010}</formid></systemform></forms>")
            .Write("Entities/stx_Orphan/SavedQueries/{00000000-0000-0000-0000-000000000011}.xml", "<savedqueries><savedquery><savedqueryid>{00000000-0000-0000-0000-000000000011}</savedqueryid></savedquery></savedqueries>");

        var xmlSol = SolutionLoader.Load(xmlOrphan.Path, new LoadContext { IncludeStructure = true });
        Assert.Empty(xmlSol.Tables);
        Assert.Empty(xmlSol.Forms);
        Assert.Empty(xmlSol.Views);
        Assert.Empty(xmlSol.Unread);
        Assert.Contains(new UncomparedItem("folder", "Entities/", 3), xmlSol.Uncompared);

        // Unpacked XML with valid Entity.xml plus empty <forms /> and <savedqueries /> container files.
        using var emptyContainers = new TempFolder();
        emptyContainers.Write("Other/Solution.xml", SolutionXml.Manifest("EmptyContainers", "1.0.0.0", "0", "sample", "stx"))
            .Write("Entities/stx_Item/Entity.xml", "<Entity><Name>stx_Item</Name><EntityInfo><entity Name=\"stx_Item\"><attributes /></entity></EntityInfo></Entity>")
            .Write("Entities/stx_Item/FormXml/main/{00000000-0000-0000-0000-000000000012}.xml", "<forms />")
            .Write("Entities/stx_Item/SavedQueries/{00000000-0000-0000-0000-000000000013}.xml", "<savedqueries />");

        var emptySol = SolutionLoader.Load(emptyContainers.Path, new LoadContext { IncludeStructure = true });
        Assert.Empty(emptySol.Forms);
        Assert.Empty(emptySol.Views);
        Assert.Contains(new UncomparedItem("folder", "Entities/", 2), emptySol.Uncompared);

        // YAML with orphaned child files and no entities/stx_orphan/entity.yml.
        using var yamlOrphan = new TempFolder();
        yamlOrphan.Write("solutions/Demo/solution.yml", "ImportExportXml:\n  SolutionManifest:\n    UniqueName: Demo\n    Version: 1.0.0.0\n    Managed: 0\n    Publisher:\n      UniqueName: p\n")
            .Write("publishers/p/publisher.yml", "Publisher:\n  UniqueName: p\n  CustomizationPrefix: stx\n")
            .Write("solutions/Demo/solutioncomponents.yml", "SolutionComponents:\n  Component:\n  - '@path': /entities/stx_orphan\n")
            .Write("entities/stx_orphan/attributes/stx_col.yml", "attribute:\n  '@PhysicalName': stx_col\n  Type: nvarchar\n")
            .Write("entities/stx_orphan/ribbondiffs/ribbondiff.yml", "RibbonDiffXml:\n  CustomActions: []\n")
            .Write("entities/stx_orphan/formxml/main/00000000-0000-0000-0000-000000000010/systemform.yml", "systemform:\n  formid: '{00000000-0000-0000-0000-000000000010}'\n")
            .Write("entities/stx_orphan/savedqueries/00000000-0000-0000-0000-000000000011/savedquery.yml", "savedquery:\n  savedqueryid: '{00000000-0000-0000-0000-000000000011}'\n");

        var yamlSol = SolutionLoader.Load(Path.Combine(yamlOrphan.Path, "solutions", "Demo", "solution.yml"), new LoadContext { IncludeStructure = true });
        Assert.Empty(yamlSol.Tables);
        Assert.Empty(yamlSol.Forms);
        Assert.Empty(yamlSol.Views);
        Assert.Empty(yamlSol.Unread);
        Assert.Contains(new UncomparedItem("folder", "entities/", 4), yamlSol.Uncompared);
    }

    [Fact]
    public void Mixed_layout_DiffBudget_overrun_skips_inline_Customizations_entities()
    {
        using var t = new TempFolder();
        t.Write("Other/Solution.xml", SolutionXml.Manifest("MixedSample", "1.0.0.0", "0", "sample", "stx"))
            .Write("Entities/stx_Unpacked/Entity.xml", """
                <Entity>
                  <Name>stx_Unpacked</Name>
                  <EntityInfo>
                    <entity Name="stx_Unpacked">
                      <attributes>
                        <attribute PhysicalName="stx_a"><Type>nvarchar</Type></attribute>
                      </attributes>
                    </entity>
                  </EntityInfo>
                </Entity>
                """)
            .Write("Other/Customizations.xml", """
                <ImportExportXml>
                  <Entities>
                    <Entity>
                      <Name>stx_Inline</Name>
                      <EntityInfo>
                        <entity Name="stx_Inline">
                          <attributes />
                        </entity>
                      </EntityInfo>
                      <FormXml>
                        <forms type="main">
                          <systemform><formid>{00000000-0000-0000-0000-000000000021}</formid></systemform>
                        </forms>
                      </FormXml>
                      <SavedQueries>
                        <savedqueries>
                          <savedquery><savedqueryid>{00000000-0000-0000-0000-000000000022}</savedqueryid></savedquery>
                        </savedqueries>
                      </SavedQueries>
                    </Entity>
                  </Entities>
                </ImportExportXml>
                """);

        var ctx = new LoadContext(() => new ReadBudget(), () => new ReadBudget(maxNodes: 2)) { IncludeStructure = true };
        var sol = SolutionLoader.Load(t.Path, ctx);
        Assert.Empty(sol.Tables);
        Assert.Empty(sol.Forms);
        Assert.Empty(sol.Views);
        Assert.Equal(new UnreadItem("structure", "readBudget", "read-budget"), Assert.Single(sol.Unread));
    }
}