using PowerOps.Core.Readers;
using PowerOps.Core.Rules;

namespace PowerOps.Core.Tests.Readers;

public class PowerPagesSiteReaderTests : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-ppsite-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private void Write(string relative, string content)
    {
        var full = Path.Combine(_temp, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    [Fact]
    public void Reads_dot_powerpages_site_yaml_files_and_feeds_PO019_PO021_and_PO023()
    {
        Write("Other/Solution.xml", """
            <ImportExportXml>
              <SolutionManifest>
                <UniqueName>SiteDemo</UniqueName>
                <Version>1.0.0.0</Version>
                <Managed>0</Managed>
                <Publisher><UniqueName>demo</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
                <RootComponents />
                <MissingDependencies />
              </SolutionManifest>
            </ImportExportXml>
            """);
        Write(".powerpages-site/website.yml", "adx_websiteid: 11111111-1111-1111-1111-111111111111\nadx_name: Contoso Portal\n");
        Write(".powerpages-site/site-settings/webapi-enabled.sitesetting.yml", "adx_sitesettingid: 22222222-2222-2222-2222-222222222222\nadx_name: Webapi/demo_case/enabled\nadx_value: true\n");
        Write(".powerpages-site/site-settings/webapi-fields.sitesetting.yml", "adx_sitesettingid: 33333333-3333-3333-3333-333333333333\nadx_name: Webapi/demo_case/fields\nadx_value: '*'\n");
        Write(".powerpages-site/web-roles/anon.webrole.yml", "adx_webroleid: 44444444-4444-4444-4444-444444444444\nadx_name: Anonymous Users\nadx_anonymoususersrole: true\n");
        Write(".powerpages-site/table-permissions/orphan.tablepermission.yml", "adx_entitypermissionid: 55555555-5555-5555-5555-555555555555\nadx_entityname: Orphan Perm\nadx_entitylogicalname: demo_case\nadx_scope: 756150000\nadx_read: true\n");
        Write(".powerpages-site/table-permissions/anon-write.tablepermission.yml", """
            adx_entitypermissionid: 66666666-6666-6666-6666-666666666666
            adx_entityname: Anon Write
            adx_entitylogicalname: demo_case
            adx_scope: 756150000
            adx_write: true
            adx_entitypermission_webrole:
              - 44444444-4444-4444-4444-444444444444
            """);

        var solution = SolutionLoader.Load(_temp);

        Assert.Equal(5, solution.PowerPageComponents.Count);
        var findings = Analyzer.Run(solution);
        Assert.Contains(findings, f => f.RuleId == "PO019");
        Assert.Contains(findings, f => f.RuleId == "PO021" && f.Component == "Orphan Perm");
        Assert.Contains(findings, f => f.RuleId == "PO023" && f.Component == "Anon Write");
    }

    [Fact]
    public void Yaml_null_identities_stay_null_and_separate_partial_sites_do_not_collide()
    {
        Write("Other/Solution.xml", """
            <ImportExportXml>
              <SolutionManifest>
                <UniqueName>PartialSites</UniqueName>
                <Version>1.0.0.0</Version>
                <Managed>0</Managed>
                <Publisher><UniqueName>demo</UniqueName><CustomizationPrefix>demo</CustomizationPrefix></Publisher>
                <RootComponents />
                <MissingDependencies />
              </SolutionManifest>
            </ImportExportXml>
            """);
        // Null YAML parent and web role must NOT become literal "null" IDs suppressing PO021.
        Write("siteA/.powerpages-site/table-permissions/orphan.tablepermission.yml", """
            adx_entitypermissionid: 55555555-5555-5555-5555-555555555555
            adx_entityname: Null Orphan
            adx_entitylogicalname: demo_case
            adx_scope: 756150000
            adx_read: true
            adx_parententitypermission: null
            adx_entitypermission_webrole: null
            """);
        // Two partial sites without website.yml: one enables Web API, the other defines fields='*'. Must NOT merge into PO019.
        Write("siteA/.powerpages-site/site-settings/webapi-enabled.sitesetting.yml", "adx_sitesettingid: 22222222-2222-2222-2222-222222222222\nadx_name: Webapi/demo_case/enabled\nadx_value: true\n");
        Write("siteB/.powerpages-site/site-settings/webapi-fields.sitesetting.yml", "adx_sitesettingid: 33333333-3333-3333-3333-333333333333\nadx_name: Webapi/demo_case/fields\nadx_value: '*'\n");

        var solution = SolutionLoader.Load(_temp);
        var findings = Analyzer.Run(solution);

        Assert.Contains(findings, f => f.RuleId == "PO021" && f.Component == "Null Orphan");
        Assert.DoesNotContain(findings, f => f.RuleId == "PO019");
        var siteIds = solution.PowerPageComponents.Select(c => c.SiteId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Assert.Equal(2, siteIds.Count);
        Assert.All(siteIds, id => Assert.False(string.IsNullOrWhiteSpace(id)));
    }
}