using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;

using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public sealed class SupplyChainAndDriftTests
{
    private static (int ExitCode, string Stdout, string Stderr) RunScript(string scriptRel, params string[] args)
    {
        Tools.Require("bash", "jq");
        var start = new ProcessStartInfo(Tools.Bash)
        {
            WorkingDirectory = Golden.RepoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine([Golden.RepoRoot, .. scriptRel.Split('/')]));
        foreach (var arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using var process = Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }

    [Fact]
    public void Pac_doc_drift_checker_passes_for_denied_write_groups_and_readonly_preview_groups()
    {
        var dir = Directory.CreateTempSubdirectory("powerops-pacdoc-").FullName;
        try
        {
            var doc = Path.Combine(dir, "pac.doc.json");
            File.WriteAllText(doc, """
                {
                  "verbs": [
                    {
                      "name": "power-apps",
                      "isPreview": true,
                      "verbs": [
                        { "name": "list" },
                        { "name": "delete-app" },
                        { "name": "set-owner" }
                      ]
                    },
                    {
                      "name": "connectivity",
                      "isPreview": true,
                      "verbs": [
                        { "name": "list-connectors" },
                        { "name": "get-connector" }
                      ]
                    }
                  ]
                }
                """);

            var (exit, _, stderr) = RunScript(".github/scripts/check-pac-doc-drift.sh", doc, Path.Combine(Golden.RepoRoot, "docs", "HANDOFF.md"));

            Assert.Equal(0, exit);
            Assert.Equal("", stderr);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("connectivity", "delete-connector")]
    [InlineData("brand-new-preview", "apply-policy")]
    [InlineData("connectivity", "mutate-item")]
    public void Pac_doc_drift_checker_fails_closed_when_an_uncovered_preview_group_gains_a_write_or_unknown_verb(string group, string verb)
    {
        var dir = Directory.CreateTempSubdirectory("powerops-pacdoc-").FullName;
        try
        {
            var doc = Path.Combine(dir, "pac.doc.json");
            File.WriteAllText(doc, $$"""
                {
                  "verbs": [
                    {
                      "name": "{{group}}",
                      "isPreview": true,
                      "verbs": [
                        { "name": "list" },
                        { "name": "{{verb}}" }
                      ]
                    }
                  ]
                }
                """);

            var (exit, _, stderr) = RunScript(".github/scripts/check-pac-doc-drift.sh", doc, Path.Combine(Golden.RepoRoot, "docs", "HANDOFF.md"));

            Assert.Equal(1, exit);
            Assert.Contains($"{group} {verb}", stderr);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"verbs":[]}""")]
    public void Pac_doc_drift_checker_fails_closed_on_malformed_or_empty_input(string body)
    {
        var dir = Directory.CreateTempSubdirectory("powerops-pacdoc-").FullName;
        try
        {
            var doc = Path.Combine(dir, "pac.doc.json");
            File.WriteAllText(doc, body);

            var (exit, _, _) = RunScript(".github/scripts/check-pac-doc-drift.sh", doc, Path.Combine(Golden.RepoRoot, "docs", "HANDOFF.md"));

            Assert.Equal(1, exit);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Sbom_script_emits_deterministic_cyclonedx_from_committed_lock_files()
    {
        var dir = Directory.CreateTempSubdirectory("powerops-sbom-").FullName;
        try
        {
            var first = Path.Combine(dir, "first.cdx.json");
            var second = Path.Combine(dir, "second.cdx.json");

            var r1 = RunScript(".github/scripts/sbom.sh", first);
            var r2 = RunScript(".github/scripts/sbom.sh", second);

            Assert.Equal((0, ""), (r1.ExitCode, r1.Stderr));
            Assert.Equal((0, ""), (r2.ExitCode, r2.Stderr));
            var text1 = File.ReadAllText(first);
            Assert.Equal(text1, File.ReadAllText(second));

            using var doc = JsonDocument.Parse(text1);
            Assert.Equal("CycloneDX", doc.RootElement.GetProperty("bomFormat").GetString());
            Assert.Equal("1.5", doc.RootElement.GetProperty("specVersion").GetString());
            var components = doc.RootElement.GetProperty("components").EnumerateArray().ToList();
            Assert.Contains(components, c => c.GetProperty("name").GetString() == "YamlDotNet" && c.GetProperty("version").GetString() == "18.1.2");
            Assert.Contains(components, c => c.GetProperty("name").GetString() == "ModelContextProtocol.Core");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Scorecard_workflow_pins_all_actions_by_full_sha_and_uses_least_privilege()
    {
        var text = File.ReadAllText(Path.Combine(Golden.RepoRoot, ".github", "workflows", "scorecard.yml"));
        Assert.Contains("permissions: {}", text);
        Assert.Contains("persist-credentials: false", text);
        Assert.Contains("publish_results: false", text);
        var uses = Regex.Matches(text, @"uses:\s*([^\s#]+)").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, uses.Count);
        Assert.All(uses, u => Assert.Matches(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)?@[0-9a-f]{40}$", u));
    }
}