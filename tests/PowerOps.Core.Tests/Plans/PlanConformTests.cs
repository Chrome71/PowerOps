using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Plans;
using PowerOps.Core.Tests.Readers;
using PowerOps.Core.Tests.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Plans;

public class PlanConformTests
{
    private const string Contract = """
        {
          "schemaVersion":1, "solution":{"uniqueName":"Demo","version":"1.0.0.0","allowExtraFlows":false,"allowExtraRoles":false},
          "tables":[{"logicalName":"Ticket","columns":[{"logicalName":"Sensitive","secured":true,"audited":false}]}],
          "roles":[{"name":"Team","privileges":[{"name":"prvCustom","maxDepth":"Local"},{"table":"ticket","rights":["Append To"],"maxDepth":"Deep"}]}],
          "apps":[{"uniqueName":"Desk","allowedRoles":["Team"]}],
          "flows":[{"name":"Notify","state":"on","triggerScope":2,"maxTriggerScope":"Deep","requiredConnectionReferences":["mail"]}],
          "canvasApps":[{"name":"Queue","allowedHosts":["service.example"],"forbiddenHosts":["dev.example"]}],
          "environmentVariables":[{"schemaName":"token","required":true,"vaultOnly":true}]
        }
        """;
    private const string Settings = """{"EnvironmentVariables":[{"SchemaName":"token","Value":"https://work.vault.azure.net/secrets/token"}]}""";

    private static Solution Clean()
    {
        return B.Empty() with
        {
            TableDetails = [new("ticket", null, null, [new("sensitive", true, false)], "table.xml")],
            Roles = [new Role("a", "Team", ["prvCustom", "prvAppendToticket"], "role.xml") { PrivilegeDetails = [new("prvCustom", "Basic"), new("prvAppendToticket", "Deep")] }],
            AppModules = [new AppModule("Desk", [], [], "app.xml") { Roles = ["a"] }],
            Workflows = [new Workflow("1", "Notify", 5, 1, "flow.json", null) { Triggers = [new("changed", null, null, null, "ticket", 1, 2)], ConnectionBindings = [new("mailKey", null, "mail", null, null)] }],
            ConnectionReferences = [new("mail", null, "mail.xml")],
            CanvasPackageHosts = [new("Queue", "queue.msapp", "Properties.json", "service.example", "Server")],
            EnvironmentVariables = [new("token", "100000005", true, null, null, "env.xml")],
        };
    }

    private static ConformResult Run(Solution s, string? settings = Settings, string contract = Contract) =>
        PlanConform.Evaluate(PlanDocument.Parse(PlanContractTests.Plan(contract)), s, settings);

    [Theory]
    [InlineData(PlanContractTests.Minimal)]
    [InlineData("""{"schemaVersion":1,"solution":{}}""")]
    [InlineData("""{"schemaVersion":1,"solution":{"allowExtraRoles":true,"allowExtraFlows":true}}""")]
    [InlineData("""{"schemaVersion":1,"tables":[],"roles":[],"apps":[],"flows":[],"canvasApps":[],"environmentVariables":[],"flowTests":[]}""")]
    [InlineData("""{"schemaVersion":1,"environmentVariables":[{"schemaName":"ignored","required":false,"vaultOnly":false}]}""")]
    public void A_contract_without_comparisons_cannot_establish_conformance(string json)
    {
        foreach (var input in new[] { B.Empty(), Clean() })
        {
            var result = Run(input, contract: json);
            Assert.Equal("incomplete", result.Status);
            Assert.Empty(result.Findings);
            Assert.Contains("no requirements", Assert.Single(result.NotChecked).Reason);
        }
    }

    [Theory]
    [InlineData("""{"schemaVersion":1,"solution":{"allowExtraRoles":false}}""", "extra-role")]
    [InlineData("""{"schemaVersion":1,"solution":{"allowExtraFlows":false}}""", "extra-flow")]
    public void An_explicit_empty_allowlist_checks_that_nothing_extra_exists(string json, string category)
    {
        Assert.Equal("conforms", Run(B.Empty(), contract: json).Status);
        var extras = Run(Clean(), contract: json);
        Assert.Equal("non-conforming", extras.Status);
        Assert.Contains(extras.Findings, f => f.Category == category);
        Assert.Empty(extras.NotChecked);
    }

    [Theory]
    [InlineData("""{"tables":[{"logicalName":"Ticket","columns":[]}]}""")]
    [InlineData("""{"flows":[{"name":"Notify"}]}""")]
    [InlineData("""{"canvasApps":[{"name":"Queue"}]}""")]
    [InlineData("""{"environmentVariables":[{"schemaName":"token"}]}""")]
    [InlineData("""{"environmentVariables":[{"schemaName":"token","required":false,"vaultOnly":true}]}""")]
    public void A_single_component_requirement_is_enough_to_compare(string fragment)
    {
        var json = """{"schemaVersion":1,""" + fragment[1..];
        Assert.Equal("conforms", Run(Clean(), contract: json).Status);
        Assert.Equal("non-conforming", Run(B.Empty(), contract: json).Status);
    }

    [Fact]
    public void Every_synthetic_obligation_has_positive_evidence()
    {
        var result = Run(Clean());
        Assert.Equal("conforms", result.Status);
        Assert.Empty(result.Findings);
        Assert.Empty(result.NotChecked);
    }

    [Fact]
    public void Checks_absence_excess_depth_state_scope_and_bindings_independently()
    {
        var s = Clean();
        var f = s.Workflows[0];
        var role = s.Roles[0];
        var changed = s with
        {
            UniqueName = "Other",
            Version = "2",
            Roles = [role with { PrivilegeDetails = [new("prvCustom", "Global"), new("prvDeleteTicket", "Local")] }, role with { Name = "Other", Id = "b" }],
            TableDetails = [s.TableDetails[0] with { Columns = [new("Sensitive", false, true)] }],
            Workflows = [f with { StateCode = 0, Triggers = [f.Triggers[0] with { Scope = 4 }], ConnectionBindings = [new("maker", null, null, "private", null)] }, f with { Name = "Extra" }],
            AppModules = [s.AppModules[0] with { Roles = ["b"] }],
            CanvasPackageHosts = [s.CanvasPackageHosts[0] with { Host = "dev.example" }],
        };
        var r = Run(changed, Settings.Replace("https://work.vault.azure.net/secrets/token", "private-literal"));
        Assert.Empty(r.NotChecked);
        Assert.Equal(new[] { "solution-name", "solution-version", "extra-role", "missing-privilege", "privilege-depth", "extra-privilege",
            "column-secured", "column-audited", "extra-flow", "flow-state", "trigger-scope", "direct-connection", "missing-connection-reference",
            "missing-app-role", "extra-app-role", "canvas-host", "vault-only" }.Order(), r.Findings.Select(finding => finding.Category).Distinct().Order());
        Assert.DoesNotContain("private-literal", string.Join(' ', r.Findings.AsEnumerable()));
        var missing = Run(B.Empty(), "{}");
        foreach (var category in new[] { "missing-table", "missing-role", "missing-app", "missing-flow", "missing-canvas-app", "missing-variable", "missing-setting" })
            Assert.Contains(missing.Findings, finding => finding.Category == category);
        Assert.Contains(Run(s with { TableDetails = [s.TableDetails[0] with { Columns = [] }] }).Findings, finding => finding.Category == "missing-column");
    }

    [Fact]
    public void Partial_exports_do_not_pass()
    {
        var s = Clean();
        var r = Run(s with
        {
            TableDetails = [s.TableDetails[0] with { Columns = null }],
            Roles = [s.Roles[0] with { PrivilegeDetails = null }],
            Workflows = [s.Workflows[0] with { StateCode = null, Triggers = [], ConnectionBindings = [], ClientData = "broken" }],
            CanvasApps = [new("Queue", 0, null, "meta.xml", null, null, null)],
            CanvasPackageHosts = [],
        }, null);
        Assert.Equal("incomplete", r.Status);
        Assert.Empty(r.Findings);
        foreach (var word in new[] { "Column", "Privilege", "state", "Trigger", "bindings", "package", "--settings" })
            Assert.Contains(r.NotChecked, n => n.Reason.Contains(word));
    }

    [Fact]
    public void Test_coverage_checks_both_flow_and_relative_case_name()
    {
        const string contract = """{"schemaVersion":1,"flowTests":[{"flow":"Notify","requiredCases":["cases/quiet"],"file":"cases/quiet.flowtest.json"}]}""";
        var doc = PlanDocument.Parse(PlanContractTests.Plan(contract));
        using var t = new TempFolder();
        Assert.Single(PlanConform.Evaluate(doc, Clean()).NotChecked);
        t.Write("cases/quiet.flowtest.json", """{"flow":"Other","assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""");
        Assert.Contains(PlanConform.Evaluate(doc, Clean(), null, t.Path).Findings, f => f.Category == "missing-test-case");
        t.Write("cases/quiet.flowtest.json", """{"flow":"Notify","assertions":[{"kind":"runStatus","equals":"Succeeded"}]}""");
        Assert.Equal("conforms", PlanConform.Evaluate(doc, Clean(), null, t.Path).Status);
    }

    [Theory]
    [InlineData("100000005", "private-default", null, "default", "env.xml")]
    [InlineData("100000005", null, "private-current", "current", "values.json")]
    [InlineData("100000000", null, null, "non-secret type", "env.xml")]
    [InlineData("100000005", "https://work.vault.azure.cn.example/secrets/token", null, "default", "env.xml")]
    public void Vault_only_checks_solution_fields_even_without_settings(string type, string? initial, string? current, string evidence, string file)
    {
        var s = Clean() with { EnvironmentVariables = [new("TOKEN", type, true, initial, current, "env.xml", "values.json")] };
        var result = Run(s, null);
        var finding = Assert.Single(result.Findings);
        Assert.Equal(("C062", "High", "vault-only", file), (finding.Id, finding.Severity, finding.Category, finding.Locator));
        Assert.Contains(evidence, finding.Observed);
        if ((initial ?? current) is { } value)
        {
            Assert.Contains("(redacted)", finding.Observed);
            Assert.DoesNotContain(value, finding.ToString());
        }
        Assert.Contains("--settings", Assert.Single(result.NotChecked).Reason);
    }

    [Theory]
    [InlineData("https://work.vault.azure.net/secrets/token")]
    [InlineData("https://work.vault.usgovcloudapi.net/secrets/token/version")]
    [InlineData("https://work.vault.azure.cn/secrets/token")]
    [InlineData("https://work.vault.microsoftazure.de/secrets/token")]
    [InlineData("/subscriptions/sub/resourceGroups/rg/providers/Microsoft.KeyVault/vaults/work/secrets/token")]
    public void Vault_references_are_accepted_in_both_solution_values_and_settings(string reference)
    {
        var s = Clean() with { EnvironmentVariables = [new("token", "100000005", true, reference, reference, "env.xml")] };
        Assert.Equal("conforms", Run(s, Settings.Replace("https://work.vault.azure.net/secrets/token", reference)).Status);
    }

    [Fact]
    public void Vault_only_requires_the_definition_even_if_a_setting_is_optional()
    {
        var c = Contract.Replace(@"""required"":true", @"""required"":false");
        Assert.Equal("missing-variable", Assert.Single(Run(Clean() with { EnvironmentVariables = [] }, "{}", c).Findings).Category);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    [InlineData(true)]
    public void Column_auditing_depends_on_the_table_audit_flag(bool? enabled)
    {
        var s = Clean() with { TableDetails = [new("Ticket", null, enabled, [new("Sensitive", true, true)], "Entity.xml")] };
        var result = Run(s, Settings, Contract.Replace(@"""audited"":false", @"""audited"":true"));
        if (enabled == false)
        {
            var finding = Assert.Single(result.Findings);
            Assert.Equal("table-audited", finding.Category);
            Assert.Contains("column auditing has no effect", finding.Message);
        }
        else if (enabled == null)
        {
            Assert.Equal("incomplete", result.Status);
            Assert.Contains("Table auditing", Assert.Single(result.NotChecked).Reason);
        }
        else Assert.Equal("conforms", result.Status);
    }

    [Theory]
    [InlineData("allowedHosts", "approved.example")]
    [InlineData("forbiddenHosts", "x.evil")]
    public void Formula_host_rules_use_logical_and_display_names_across_layouts(string rule, string host)
    {
        const string source = """
            App:
              Properties:
                OnStart: =Launch("https://x.evil/path")
            """;
        using var xml = C1Layouts.Xml().Write("CanvasApps/queue.meta.xml",
            "<CanvasApp><Name>queue</Name><DisplayName>Work Queue</DisplayName><DocumentUri>/CanvasApps/custom.msapp</DocumentUri></CanvasApp>");
        SolutionZip.Msapp(Path.Combine(xml.Path, "CanvasApps", "custom.msapp"), ("Src/App.pa.yaml", source));
        const string yamlFile = "canvasapps/queue/queue_DocumentUri/Src/App.pa.yaml";
        using var yaml = C1Layouts.Yaml("/canvasapps/queue").Write("canvasapps/queue/canvasapp.yml", "CanvasApp:\n  Name: queue\n  DisplayName: Work Queue\n")
            .Write(yamlFile, source);
        foreach (var (s, file) in new[] { (C1Layouts.ReadFolder(xml), "CanvasApps/custom.msapp"), (C1Layouts.ReadZip(xml), "CanvasApps/custom.msapp"), (C1Layouts.ReadYaml(yaml), yamlFile) })
            foreach (var name in new[] { "queue", "Work Queue" })
            {
                var c = $$"""{"schemaVersion":1,"canvasApps":[{"name":"{{name}}","{{rule}}":["{{host}}"],"allowUnknownPackageHosts":true}]}""";
                var other = s.CanvasFormulas[0] with { App = "Other", File = "CanvasApps/other.msapp", Formula = """=Launch("https://other.example")""" };
                var comments = s.CanvasFormulas[0] with { Formula = """=true /* Launch("https://comment.example") */ // "https://comment.example" """ };
                var result = Run(s with { CanvasFormulas = [.. s.CanvasFormulas, other, comments] }, null, c);
                var finding = Assert.Single(result.Findings);
                Assert.Equal(("C051", "High", "x.evil", $"{file}!App.OnStart"), (finding.Id, finding.Severity, finding.Observed, finding.Locator));
                Assert.Empty(result.NotChecked);
            }
    }

    [Theory]
    [InlineData("json")]
    [InlineData("markdown")]
    [InlineData("text")]
    public void Reports_in_the_plan_folder_pass_the_tenant_data_scan(string format)
    {
        const string id = "01234567-89ab-cdef-0123-456789abcdef";
        var s = Clean() with { AppModules = [new AppModule("Desk", [], [], "role@example.org") { Roles = [id] }] };
        var r = Run(s, null, """{"schemaVersion":1,"apps":[{"uniqueName":"Desk","allowedRoles":[]}],"flowTests":[{"flow":"https://tenant.example"},{"flow":"Ada's Environment"}]}""");
        Assert.Equal("C032", Assert.Single(r.Findings).Id);
        var report = ConformReport.Format(r, format);
        foreach (var raw in new[] { id, "role@example.org", "https://tenant.example", "Ada's Environment" }) Assert.DoesNotContain(raw, report);
        using var folder = new TempFolder().Write($"conform.{format}", report);
        Assert.Empty(PlanChecker.ScanTenantData(folder.Path, folder.Path, []));
    }

    [Fact]
    public void Reads_xml_zip_and_yaml_and_marks_missing_yaml_app_evidence()
    {
        using var xml = C1Layouts.Xml();
        using var yaml = C1Layouts.Yaml();
        const string c = """{"schemaVersion":1,"solution":{"uniqueName":"Demo"},"apps":[{"uniqueName":"Desk","allowedRoles":[]}],"canvasApps":[{"name":"Queue"}]}""";
        foreach (var s in new[] { C1Layouts.ReadFolder(xml), C1Layouts.ReadZip(xml) })
            Assert.Equal(["missing-app", "missing-canvas-app"], Run(s, null, c).Findings.Select(f => f.Category));
        var y = Run(C1Layouts.ReadYaml(yaml), null, c);
        Assert.Equal("incomplete", y.Status);
        Assert.Equal(2, y.NotChecked.Length);
    }
}