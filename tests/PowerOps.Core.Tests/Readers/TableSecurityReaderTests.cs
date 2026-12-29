using PowerOps.Core.Model;
using PowerOps.Core.Readers;

using static PowerOps.Core.Tests.Readers.C1Layouts;

namespace PowerOps.Core.Tests.Readers;

/// <summary>C1: tables with their columns' `IsSecured` and `IsAuditEnabled`, and field security profiles, from the XML folder, the zip and the YAML layout.</summary>
public class TableSecurityReaderTests
{
    // One of each value form: 1, 0, true, FALSE, missing, empty and another word; names from LogicalName, Name and PhysicalName.
    private const string ThingXml = """
        <Entity>
          <Name LocalizedName="Thing">demo_Thing</Name>
          <EntityInfo>
            <entity Name="demo_Thing">
              <attributes>
                <attribute PhysicalName="demo_Secret">
                  <Name>demo_secret</Name>
                  <LogicalName>demo_secret</LogicalName>
                  <IsAuditEnabled>1</IsAuditEnabled>
                  <IsSecured>1</IsSecured>
                </attribute>
                <attribute PhysicalName="demo_Plain">
                  <LogicalName> demo_plain </LogicalName>
                  <IsAuditEnabled>0</IsAuditEnabled>
                  <IsSecured>0</IsSecured>
                </attribute>
                <attribute PhysicalName="demo_Words">
                  <Name>demo_words</Name>
                  <IsAuditEnabled>FALSE</IsAuditEnabled>
                  <IsSecured>true</IsSecured>
                </attribute>
                <attribute PhysicalName="demo_Missing" />
                <attribute>
                  <LogicalName>demo_other</LogicalName>
                  <IsAuditEnabled></IsAuditEnabled>
                  <IsSecured>yes</IsSecured>
                </attribute>
                <attribute><IsSecured>1</IsSecured></attribute>
              </attributes>
              <EntitySetName>demo_things</EntitySetName>
              <IsAuditEnabled>1</IsAuditEnabled>
            </entity>
          </EntityInfo>
        </Entity>
        """;

    private static readonly ColumnInfo[] ThingColumns =
    [
        new("demo_secret", true, true) { PhysicalName = "demo_Secret" },
        new("demo_plain", false, false) { PhysicalName = "demo_Plain" },
        new("demo_words", true, false) { PhysicalName = "demo_Words" },
        new("demo_missing", null, null) { PhysicalName = "demo_Missing" }, // the physical name lowercased, as a logical name is
        new("demo_other", null, null),
    ];

    private const string ProfileXml = """
        <FieldSecurityProfile name=" Secret readers " fieldsecurityprofileid="{AB000000-0000-0000-0000-000000000001}">
          <FieldPermissions>
            <FieldPermission>
              <EntityName>demo_thing</EntityName>
              <AttributeName>demo_secret</AttributeName>
              <CanRead>4</CanRead>
              <CanUpdate>0</CanUpdate>
              <CanCreate>Allowed</CanCreate>
            </FieldPermission>
            <FieldPermission>
              <EntityName>demo_thing</EntityName>
              <AttributeName>demo_words</AttributeName>
              <CanRead>NotAllowed</CanRead>
              <CanCreate>maybe</CanCreate>
            </FieldPermission>
          </FieldPermissions>
        </FieldSecurityProfile>
        """;

    private static readonly FieldPermission[] ProfilePermissions =
    [
        new("demo_thing", "demo_secret", 4, 4, 0),
        new("demo_thing", "demo_words", 0, null, null),
    ];

    private static string Describe(Solution s) => string.Join(
        "\n",
        s.TableDetails.Select(t => $"table|{t.Name}|{t.EntitySetName}|{t.IsAuditEnabled}|{(t.Columns is null ? "null" : string.Join(",", t.Columns.Select(c => $"{c.Name}:{c.PhysicalName}:{c.IsSecured}:{c.IsAuditEnabled}")))}")
            .Concat(s.FieldSecurityProfiles.Select(f => $"profile|{f.Id}|{f.Name}|{string.Join(",", f.Permissions)}")));

    [Fact]
    public void A_table_file_gives_its_columns_in_file_order_with_true_false_and_unknown_kept_apart()
    {
        using var t = Xml().Write("Entities/demo_Thing/Entity.xml", ThingXml);

        var table = Assert.Single(ReadFolder(t).TableDetails);

        Assert.Equal(("demo_Thing", "demo_things", (bool?)true, "Entities/demo_Thing/Entity.xml"), (table.Name, table.EntitySetName, table.IsAuditEnabled, table.File));
        Assert.Equal(ThingColumns, table.Columns);
    }

    [Fact]
    public void A_table_without_IsAuditEnabled_EntitySetName_or_attributes_has_null_for_them()
    {
        using var t = Xml().Write("Entities/demo_Bare/Entity.xml", """<Entity><EntityInfo><entity Name="demo_Bare" /></EntityInfo></Entity>""");

        var table = Assert.Single(ReadFolder(t).TableDetails);

        Assert.Equal(new TableInfo("demo_Bare", null, null, null, "Entities/demo_Bare/Entity.xml"), table);
    }

    // M1: a partial export omits `attributes` (unknown columns, null); `<attributes />` is a table with no columns ([]).
    private const string OmittedXml = """<Entity><EntityInfo><entity Name="demo_Omitted"><EntitySetName>demo_omitteds</EntitySetName></entity></EntityInfo></Entity>""";

    private const string EmptyXml = """<Entity><EntityInfo><entity Name="demo_Empty"><attributes /></entity></EntityInfo></Entity>""";

    private const string PopulatedXml = """<Entity><EntityInfo><entity Name="demo_Full"><attributes><attribute PhysicalName="demo_One"><LogicalName>demo_one</LogicalName></attribute></attributes></entity></EntityInfo></Entity>""";

    private static void AssertOmittedEmptyAndPopulated(Solution s)
    {
        var tables = s.TableDetails.ToDictionary(x => x.Name);
        Assert.Null(tables["demo_Omitted"].Columns);
        Assert.NotNull(tables["demo_Empty"].Columns);
        Assert.Empty(tables["demo_Empty"].Columns!);
        Assert.Equal([new ColumnInfo("demo_one", null, null) { PhysicalName = "demo_One" }], tables["demo_Full"].Columns!);
    }

    [Fact]
    public void Omitted_attributes_give_null_columns_an_empty_attributes_element_gives_none_in_the_folder_and_the_zip()
    {
        using var t = Xml()
            .Write("Entities/demo_Omitted/Entity.xml", OmittedXml)
            .Write("Entities/demo_Empty/Entity.xml", EmptyXml)
            .Write("Entities/demo_Full/Entity.xml", PopulatedXml);

        AssertOmittedEmptyAndPopulated(ReadFolder(t));
        AssertOmittedEmptyAndPopulated(ReadZip(t));
    }

    [Fact]
    public void An_exported_zip_whose_customizations_holds_the_tables_keeps_omitted_columns_null()
    {
        using var t = Xml().Write("Other/Customizations.xml", SolutionXml.Customizations($"<Entities>{OmittedXml}{EmptyXml}{PopulatedXml}</Entities>"));

        AssertOmittedEmptyAndPopulated(ReadZip(t));
    }

    [Fact]
    public void Yaml_columns_are_null_without_an_attributes_key_or_folder_empty_for_attributes_list_or_folder_and_read_otherwise()
    {
        static string Entity(string name, string inner = "") => $"Entity:\n  EntityInfo:\n    entity:\n      '@Name': {name}\n      EntitySetName: {name.ToLowerInvariant()}s\n{inner}";
        using var t = Yaml("/entities/omitted", "/entities/emptylist", "/entities/emptymap", "/entities/folder", "/entities/full")
            .Write("entities/omitted/entity.yml", Entity("demo_Omitted"))
            .Write("entities/emptylist/entity.yml", Entity("demo_Empty", "      attributes: []\n"))
            .Write("entities/emptymap/entity.yml", Entity("demo_EmptyMap", "      attributes:\n        attribute: []\n"))
            .Write("entities/folder/entity.yml", Entity("demo_Folder"))
            .Write("entities/full/entity.yml", Entity("demo_Full"))
            .Write("entities/full/attributes/demo_one.yml", "attribute:\n  '@PhysicalName': demo_One\n  LogicalName: demo_one\n");
        var empty = Directory.CreateDirectory(Path.Combine(t.Path, "entities", "folder", "attributes")); // a truly empty folder: no file in it (M1)

        var s = ReadYaml(t);

        Assert.Empty(empty.EnumerateFileSystemInfos());
        AssertOmittedEmptyAndPopulated(s);
        var tables = s.TableDetails.ToDictionary(x => x.Name);
        Assert.Empty(tables["demo_EmptyMap"].Columns!);
        Assert.NotNull(tables["demo_Folder"].Columns);
        Assert.Empty(tables["demo_Folder"].Columns!);
    }

    [Fact]
    public void Yaml_attributes_folder_that_is_a_link_or_outside_the_solution_or_holds_only_a_link_keeps_columns_null()
    {
        static string Entity(string name) => $"Entity:\n  EntityInfo:\n    entity:\n      '@Name': {name}\n";
        using var outside = new TempFolder();
        Directory.CreateDirectory(Path.Combine(outside.Path, "attributes"));
        File.WriteAllText(Path.Combine(outside.Path, "a.yml"), "attribute:\n  LogicalName: demo_leak\n");
        using var t = Yaml("/entities/linked", "/entities/holdslink", "/entities/notlisted/entity.yml")
            .Write("entities/linked/entity.yml", Entity("demo_Linked"))
            .Write("entities/holdslink/entity.yml", Entity("demo_HoldsLink"))
            .Write("entities/notlisted/entity.yml", Entity("demo_NotListed"));
        Directory.CreateSymbolicLink(Path.Combine(t.Path, "entities", "linked", "attributes"), Path.Combine(outside.Path, "attributes"));
        Directory.CreateDirectory(Path.Combine(t.Path, "entities", "holdslink", "attributes"));
        File.CreateSymbolicLink(Path.Combine(t.Path, "entities", "holdslink", "attributes", "a.yml"), Path.Combine(outside.Path, "a.yml"));
        Directory.CreateDirectory(Path.Combine(t.Path, "entities", "notlisted", "attributes"));

        var tables = ReadYaml(t).TableDetails.ToDictionary(x => x.Name);

        Assert.Null(tables["demo_Linked"].Columns);
        Assert.Null(tables["demo_HoldsLink"].Columns);
        Assert.Null(tables["demo_NotListed"].Columns);
    }

    [Fact]
    public void Fixture_dataverse_tools_keeps_the_omitted_columns_of_demo_Queue_null()
    {
        var s = SolutionLoader.Load(Fixture("fixtures", "agents", "dataverse-tools"));

        Assert.Null(Assert.Single(s.TableDetails, x => x.Name == "demo_Queue").Columns);
        Assert.NotEmpty(Assert.Single(s.TableDetails, x => x.Name == "demo_Ticket").Columns!);
    }

    [Fact]
    public void A_column_named_only_by_its_physical_name_takes_it_lowercased()
    {
        using var t = Xml().Write("Entities/demo_X/Entity.xml", """<Entity><EntityInfo><entity Name="demo_X"><attributes><attribute PhysicalName=" demo_MixedCase " /></attributes></entity></EntityInfo></Entity>""");

        Assert.Equal(new ColumnInfo("demo_mixedcase", null, null) { PhysicalName = "demo_MixedCase" }, Assert.Single(Assert.Single(ReadFolder(t).TableDetails).Columns!));
    }

    [Fact]
    public void Yaml_sibling_FieldSecurityProfile_roots_in_one_file_are_all_read()
    {
        using var t = Yaml("/fieldsecurityprofiles/both.yml").Write("fieldsecurityprofiles/both.yml", """
            FieldSecurityProfile:
            - '@fieldsecurityprofileid': '{AB000000-0000-0000-0000-000000000001}'
              '@name': First
            - '@fieldsecurityprofileid': '{AB000000-0000-0000-0000-000000000002}'
              '@name': Second
              FieldPermissions:
                FieldPermission:
                  EntityName: demo_thing
                  AttributeName: demo_secret
                  CanRead: 4
            """);

        var profiles = ReadYaml(t).FieldSecurityProfiles;

        Assert.Equal(["First", "Second"], profiles.Select(p => p.Name));
        Assert.All(profiles, p => Assert.Equal("fieldsecurityprofiles/both.yml", p.File));
        Assert.Equal(new FieldPermission("demo_thing", "demo_secret", 4, null, null), Assert.Single(profiles[1].Permissions));
    }

    [Fact]
    public void An_entity_without_EntityInfo_gives_no_table_and_the_name_falls_back_to_the_Name_element()
    {
        using var t = Xml()
            .Write("Entities/account/Entity.xml", "<Entity><Name>account</Name></Entity>")
            .Write("Entities/demo_Named/Entity.xml", "<Entity><Name>demo_Named</Name><EntityInfo><entity><EntitySetName>demo_nameds</EntitySetName></entity></EntityInfo></Entity>");

        var table = Assert.Single(ReadFolder(t).TableDetails);

        Assert.Equal(("demo_Named", "demo_nameds"), (table.Name, table.EntitySetName));
    }

    [Fact]
    public void Tables_come_in_path_order_and_then_from_the_customizations_file()
    {
        using var t = Xml()
            .Write("Entities/demo_B/Entity.xml", SolutionXml.Entity("demo_B", "demo_bs"))
            .Write("Entities/demo_A/Entity.xml", SolutionXml.Entity("demo_A", "demo_as"))
            .Write("Other/Customizations.xml", SolutionXml.Customizations($"<Entities>{SolutionXml.Entity("demo_C", "demo_cs")}</Entities>"));

        Assert.Equal(
            [("demo_A", "Entities/demo_A/Entity.xml"), ("demo_B", "Entities/demo_B/Entity.xml"), ("demo_C", "Other/Customizations.xml")],
            ReadFolder(t).TableDetails.Select(x => (x.Name, x.File)));
    }

    [Fact]
    public void A_profile_reads_numbers_and_option_names_and_keeps_an_unknown_value_null()
    {
        using var t = Xml().Write("FieldSecurityProfiles/Secret readers.xml", ProfileXml);

        var profile = Assert.Single(ReadFolder(t).FieldSecurityProfiles);

        Assert.Equal(("ab000000-0000-0000-0000-000000000001", "Secret readers", "FieldSecurityProfiles/Secret readers.xml"), (profile.Id, profile.Name, profile.File));
        Assert.Equal(ProfilePermissions, profile.Permissions);
        Assert.All(profile.Permissions, p => Assert.Null(p.CanReadUnmasked));
    }

    [Fact]
    public void A_profile_of_Permission_attributes_is_read_as_the_element_form_is()
    {
        using var t = Xml().Write("FieldSecurityProfiles/x.xml", """
            <FieldSecurityProfile fieldsecurityprofileid="{00000000-0000-0000-0000-000000000b21}" name="Readers">
              <Permissions>
                <Permission entityname="demo_thing" attributelogicalname="demo_secret" canread="4" cancreate="0" canupdate="4" canreadunmasked="0" />
              </Permissions>
            </FieldSecurityProfile>
            """);

        var permission = Assert.Single(Assert.Single(ReadFolder(t).FieldSecurityProfiles).Permissions);

        Assert.Equal(new FieldPermission("demo_thing", "demo_secret", 4, 0, 4) { CanReadUnmasked = 0 }, permission);
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(0, false)]
    [InlineData(1, null)]
    [InlineData(null, null)]
    public void Allowed_reads_4_as_allowed_and_0_as_not_allowed(int? value, bool? allowed) =>
        Assert.Equal(allowed, FieldPermission.Allowed(value));

    [Fact]
    public void A_profile_list_file_and_the_customizations_file_give_each_profile_once_from_the_first_file()
    {
        const string Other = """<FieldSecurityProfile name="Other" fieldsecurityprofileid="{AB000000-0000-0000-0000-000000000002}" />""";
        using var t = Xml()
            .Write("Other/FieldSecurityProfiles.xml", $"<FieldSecurityProfiles>{ProfileXml}{Other}</FieldSecurityProfiles>")
            .Write("Other/Customizations.xml", SolutionXml.Customizations($"<FieldSecurityProfiles>{ProfileXml}</FieldSecurityProfiles>"));

        var profiles = ReadFolder(t).FieldSecurityProfiles;

        Assert.Equal([("Secret readers", "Other/FieldSecurityProfiles.xml"), ("Other", "Other/FieldSecurityProfiles.xml")], profiles.Select(p => (p.Name, p.File)));
        Assert.Empty(profiles[1].Permissions);
    }

    [Theory]
    [InlineData("FieldSecurityProfiles/x.xml", "<Role />", "the root element is 'Role', not 'FieldSecurityProfile'")]
    [InlineData("FieldSecurityProfiles/x.xml", """<FieldSecurityProfile name="x" />""", "missing fieldsecurityprofileid attribute")]
    [InlineData("FieldSecurityProfiles/x.xml", """<FieldSecurityProfile fieldsecurityprofileid="{00000000-0000-0000-0000-000000000001}" name=" " />""", "missing name attribute")]
    [InlineData("Other/FieldSecurityProfiles.xml", "<FieldSecurityProfiles><FieldSecurityProfile>", "")]
    public void A_profile_file_of_an_unknown_shape_or_malformed_is_refused_with_its_path(string path, string xml, string message)
    {
        using var t = Xml().Write(path, xml);

        var e = Assert.Throws<InvalidDataException>(() => ReadFolder(t));

        Assert.StartsWith($"{path}: {message}", e.Message);
    }

    [Theory]
    [InlineData("<Entity><Name>")]
    [InlineData("<Entity><EntityInfo><entity Name=\"x\"><attributes><attribute></attributes></entity></EntityInfo></Entity>")]
    public void A_malformed_table_file_is_refused_with_its_path(string xml)
    {
        using var t = Xml().Write("Entities/demo_X/Entity.xml", xml);

        Assert.StartsWith("Entities/demo_X/Entity.xml: ", Assert.Throws<InvalidDataException>(() => ReadFolder(t)).Message);
    }

    [Fact]
    public void A_table_file_counts_against_the_node_budget_and_is_refused_with_its_path()
    {
        var attributes = string.Concat(Enumerable.Range(0, 2000).Select(i => $"<attribute><LogicalName>c{i}</LogicalName></attribute>"));
        using var t = Xml().Write("Entities/demo_Big/Entity.xml", $"<Entity><EntityInfo><entity Name=\"demo_Big\"><attributes>{attributes}</attributes></entity></EntityInfo></Entity>");

        Assert.Equal(2000, Assert.Single(ReadFolder(t).TableDetails).Columns!.Count);
        var e = Assert.Throws<InvalidDataException>(() => ReadFolder(t, new ReadBudget(maxNodes: 1000)));

        Assert.StartsWith("Entities/demo_Big/Entity.xml: ", e.Message);
        Assert.Contains("XML nodes", e.Message);
    }

    [Fact]
    public void A_zip_whose_customizations_holds_the_tables_and_profiles_gives_the_same_records()
    {
        using var folder = Xml().Write("Entities/demo_Thing/Entity.xml", ThingXml).Write("FieldSecurityProfiles/Secret readers.xml", ProfileXml);
        using var exported = Xml().Write("Other/Customizations.xml", SolutionXml.Customizations($"<Entities>{ThingXml}</Entities><FieldSecurityProfiles>{ProfileXml}</FieldSecurityProfiles>"));

        var fromZip = ReadZip(exported);

        Assert.Equal(Describe(ReadFolder(folder)), Describe(fromZip));
        Assert.Equal("customizations.xml", Assert.Single(fromZip.TableDetails).File);
        Assert.Equal("customizations.xml", Assert.Single(fromZip.FieldSecurityProfiles).File);
    }

    [Fact]
    public void The_same_folder_zipped_gives_the_same_records()
    {
        using var t = Xml().Write("Entities/demo_Thing/Entity.xml", ThingXml).Write("FieldSecurityProfiles/Secret readers.xml", ProfileXml);

        Assert.Equal(Describe(ReadFolder(t)), Describe(ReadZip(t)));
    }

    [Fact]
    public void A_yaml_table_reads_its_inline_columns_then_its_attribute_files_in_path_order()
    {
        using var t = Yaml("/entities/demo_thing", "/fieldsecurityprofiles/secret")
            .Write("entities/demo_thing/entity.yml", """
                Entity:
                  Name: demo_Thing
                  EntityInfo:
                    entity:
                      '@Name': demo_Thing
                      attributes:
                        attribute:
                        - '@PhysicalName': demo_Secret
                          LogicalName: demo_secret
                          IsAuditEnabled: 1
                          IsSecured: 1
                      EntitySetName: demo_things
                      IsAuditEnabled: 0
                """)
            .Write("entities/demo_thing/attributes/b.yml", "attribute:\n  '@PhysicalName': demo_B\n  LogicalName: demo_b\n  IsSecured: 0\n")
            .Write("entities/demo_thing/attributes/a.yml", "attribute:\n  '@PhysicalName': demo_A\n  LogicalName: demo_a\n  IsAuditEnabled: 1\n")
            .Write("entities/demo_thing/attributes/notes.yml", "other: 1\n")
            .Write("entities/demo_thing/attributes/deeper/c.yml", "attribute:\n  LogicalName: demo_c\n")
            .Write("fieldsecurityprofiles/secret/fieldsecurityprofile.yml", """
                FieldSecurityProfile:
                  '@fieldsecurityprofileid': '{AB000000-0000-0000-0000-000000000001}'
                  '@name': Secret readers
                  FieldPermissions:
                    FieldPermission:
                    - EntityName: demo_thing
                      AttributeName: demo_secret
                      CanRead: 4
                      CanCreate: Allowed
                      CanUpdate: 0
                    - EntityName: demo_thing
                      AttributeName: demo_words
                      CanRead: NotAllowed
                      CanCreate: maybe
                """)
            .Write("fieldsecurityprofiles/secret/readme.yml", "notes: 1\n");

        var s = ReadYaml(t);

        var table = Assert.Single(s.TableDetails);
        Assert.Equal(("demo_Thing", "demo_things", (bool?)false, "entities/demo_thing/entity.yml"), (table.Name, table.EntitySetName, table.IsAuditEnabled, table.File));
        Assert.Equal(
            [new("demo_secret", true, true) { PhysicalName = "demo_Secret" }, new("demo_a", null, true) { PhysicalName = "demo_A" }, new ColumnInfo("demo_b", false, null) { PhysicalName = "demo_B" }],
            table.Columns);
        var profile = Assert.Single(s.FieldSecurityProfiles);
        Assert.Equal(("ab000000-0000-0000-0000-000000000001", "Secret readers", "fieldsecurityprofiles/secret/fieldsecurityprofile.yml"), (profile.Id, profile.Name, profile.File));
        Assert.Equal(ProfilePermissions, profile.Permissions);
    }

    [Fact]
    public void Yaml_tables_and_profiles_outside_the_solutions_components_are_not_read()
    {
        using var t = Yaml()
            .Write("entities/demo_thing/entity.yml", "Entity:\n  EntityInfo:\n    entity:\n      '@Name': demo_Thing\n")
            .Write("fieldsecurityprofiles/secret.yml", "FieldSecurityProfile:\n  '@fieldsecurityprofileid': '{AB000000-0000-0000-0000-000000000001}'\n  '@name': x\n");

        var s = ReadYaml(t);

        Assert.Empty(s.TableDetails);
        Assert.Empty(s.FieldSecurityProfiles);
    }

    [Fact]
    public void A_malformed_yaml_profile_is_refused_with_its_path()
    {
        using var t = Yaml("/fieldsecurityprofiles/secret.yml").Write("fieldsecurityprofiles/secret.yml", "a: [b\n");

        var e = Assert.Throws<InvalidDataException>(() => ReadYaml(t));

        Assert.Contains("fieldsecurityprofiles/secret.yml: ", e.Message);
    }

    [Fact]
    public void Fixture_column_level_security_zip_reads_its_secured_columns_and_profile()
    {
        var s = SolutionLoader.Load(Fixture("fixtures", "zips", "ColumnLevelSecuritySampleSolution.zip"));

        var table = Assert.Single(s.TableDetails, t => t.Name == "sample_Example");
        Assert.Equal("customizations.xml", table.File);
        var columns = table.Columns!.ToDictionary(c => c.Name);
        Assert.Equal(new ColumnInfo("sample_email", true, true) { PhysicalName = "sample_Email" }, columns["sample_email"]);
        Assert.Equal(new ColumnInfo("sample_dateofbirth", true, true) { PhysicalName = "sample_DateOfBirth" }, columns["sample_dateofbirth"]);
        Assert.Equal(new ColumnInfo("createdby", false, false) { PhysicalName = "CreatedBy" }, columns["createdby"]);
        Assert.True(columns["sample_governmentid"].IsSecured);

        var profile = Assert.Single(s.FieldSecurityProfiles);
        Assert.Equal(("9fd67f9b-a669-f011-bec2-00224823101f", "Example Field Security Profile", "customizations.xml"), (profile.Id, profile.Name, profile.File));
        Assert.Equal(
            [
                new FieldPermission("sample_example", "sample_telephonenumber", 4, 4, 4),
                new FieldPermission("sample_example", "sample_email", 4, 4, 4),
                new FieldPermission("sample_example", "sample_governmentid", 4, 4, 0),
                new FieldPermission("sample_example", "sample_dateofbirth", 4, 4, 0),
            ],
            profile.Permissions);
        Assert.All(profile.Permissions, p => Assert.True(columns[p.AttributeName].IsSecured));
    }

    [Fact]
    public void Fixture_solution_05_reads_the_audited_table_its_unsecured_notes_column_and_the_profile_that_names_it()
    {
        var s = XmlUnpackReader.Read(Fixture("eval", "roles", "cases", "solution-05", "solution", "current"));

        var table = Assert.Single(s.TableDetails);
        Assert.Equal(("pops_WorkItem", "pops_workitems", (bool?)true), (table.Name, table.EntitySetName, table.IsAuditEnabled));
        Assert.Equal(new ColumnInfo("pops_notes", false, false) { PhysicalName = "pops_notes" }, table.Columns![^1]);
        Assert.Equal(new ColumnInfo("pops_name", false, true) { PhysicalName = "pops_Name" }, table.Columns.Single(c => c.Name == "pops_name"));

        var profile = Assert.Single(s.FieldSecurityProfiles);
        Assert.Equal(("00000000-0000-0000-0000-000000000b21", "Work Item Note Readers", "FieldSecurityProfiles/WorkItemNoteReaders.xml"), (profile.Id, profile.Name, profile.File));
        Assert.Equal(new FieldPermission("pops_workitem", "pops_notes", 4, 0, 4) { CanReadUnmasked = 0 }, Assert.Single(profile.Permissions));
    }

    [Fact]
    public void Fixture_alm_makers_reads_its_profile_list_file()
    {
        var s = XmlUnpackReader.Read(Fixture("fixtures", "alm-makers"));

        var profile = Assert.Single(s.FieldSecurityProfiles);
        Assert.Equal(("FieldSecurityForPassword", "Other/FieldSecurityProfiles.xml"), (profile.Name, profile.File));
        Assert.Equal(new FieldPermission("cat_deploymentstage", "cat_password", 4, 4, 4), Assert.Single(profile.Permissions));
    }

    [Fact]
    public void Fixture_equipment_checkout_has_no_tables_and_no_profiles()
    {
        var s = SolutionLoader.Load(Fixture("fixtures", "equipment-checkout"));

        Assert.Empty(s.TableDetails);
        Assert.Empty(s.FieldSecurityProfiles);
    }

    [Fact]
    public void Fixture_seed_yaml_reads_the_table_columns_from_its_attribute_files()
    {
        var s = SolutionLoader.Load(Fixture("fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"));

        var table = Assert.Single(s.TableDetails);
        Assert.Equal(("pops_WorkItem", "pops_workitems", (bool?)false, "entities/pops_workitem/entity.yml"), (table.Name, table.EntitySetName, table.IsAuditEnabled, table.File));
        Assert.Equal(18, table.Columns!.Count);
        Assert.Equal(table.Columns.Select(c => c.Name).Order(StringComparer.Ordinal), table.Columns.Select(c => c.Name));
        Assert.Equal(new ColumnInfo("pops_name", false, true) { PhysicalName = "pops_Name" }, table.Columns.Single(c => c.Name == "pops_name"));
    }

    [Fact]
    public void The_seed_folder_and_its_yaml_twin_give_the_same_table_facts()
    {
        var xml = XmlUnpackReader.Read(Fixture("fixtures", "powerops-seed", "v1"));
        var yaml = SolutionLoader.Load(Fixture("fixtures", "powerops-seed-yaml", "v1", "solutions", "PowerOpsSeed", "solution.yml"));

        static string Facts(TableInfo t) => string.Join(",", t.Columns!.OrderBy(c => c.Name, StringComparer.Ordinal).Select(c => $"{c.Name}:{c.IsSecured}:{c.IsAuditEnabled}"));

        Assert.Equal(Facts(Assert.Single(xml.TableDetails)), Facts(Assert.Single(yaml.TableDetails)));
    }
}