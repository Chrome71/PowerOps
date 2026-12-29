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
    public void Pac_doc_drift_checker_passes_for_real_top_level_array_shape_and_nested_verbs()
    {
        var dir = Directory.CreateTempSubdirectory("powerops-pacdoc-").FullName;
        try
        {
            var doc = Path.Combine(dir, "pac.doc.json");
            File.WriteAllText(doc, """
                [
                  {
                    "name": "power-apps",
                    "help": "(Preview) Manage Power Apps.",
                    "verbs": [
                      { "name": "get-admin-app", "help": "(Preview) Get app" },
                      { "name": "delete-app", "help": "(Preview) Delete app" }
                    ]
                  },
                  {
                    "name": "app-management",
                    "help": "(Preview) Discover and install application packages.",
                    "verbs": [
                      { "name": "get-environment-application-package", "help": "(Preview) Lists packages" },
                      { "name": "install-application-package", "help": "(Preview) Installs package" }
                    ]
                  },
                  {
                    "name": "connectivity",
                    "help": "(Preview) Manage connectors.",
                    "verbs": [
                      { "name": "list-connectors", "help": "(Preview) List" },
                      { "name": "get-connector-by-id", "help": "(Preview) Get" }
                    ]
                  },
                  {
                    "name": "resource-query",
                    "help": "(Preview) Query resources.",
                    "verbs": [
                      { "name": "query-resources", "help": "(Preview) Query" }
                    ]
                  }
                ]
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

    [Fact]
    public void Pac_doc_drift_checker_ignores_prose_mentions_outside_fenced_json_deny_blocks()
    {
        var dir = Directory.CreateTempSubdirectory("powerops-pacdoc-").FullName;
        try
        {
            var doc = Path.Combine(dir, "pac.doc.json");
            File.WriteAllText(doc, """
                [
                  {
                    "name": "fake-preview",
                    "help": "(Preview) Fake preview group.",
                    "verbs": [{ "name": "delete-thing", "help": "(Preview) Delete" }]
                  }
                ]
                """);
            var handoff = Path.Combine(dir, "HANDOFF.md");
            // Mention in prose only, NOT in a fenced ```json permissions.deny block.
            File.WriteAllText(handoff, "Do not rely on prose mentioning `mcp__pac-cli__fake-preview_*`.\n");

            var (exit, _, stderr) = RunScript(".github/scripts/check-pac-doc-drift.sh", doc, handoff);

            Assert.Equal(1, exit);
            Assert.Contains("fake-preview delete-thing", stderr);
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
                [
                  {
                    "name": "{{group}}",
                    "help": "(Preview) Test group.",
                    "verbs": [
                      { "name": "list", "help": "(Preview) List" },
                      { "name": "{{verb}}", "help": "(Preview) Write" }
                    ]
                  }
                ]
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
    [InlineData("")]
    [InlineData("   \n\t  ")]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("""{"verbs":[]}""")]
    public void Pac_doc_drift_checker_fails_closed_on_empty_malformed_or_whitespace_input(string body)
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
    public void Sbom_script_emits_deterministic_cyclonedx_preserving_required_and_direct_scope()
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
            var yaml = Assert.Single(components, c => c.GetProperty("name").GetString() == "YamlDotNet");
            Assert.Equal("18.1.2", yaml.GetProperty("version").GetString());
            Assert.Equal("required", yaml.GetProperty("scope").GetString());
            Assert.Contains(yaml.GetProperty("properties").EnumerateArray(),
                p => p.GetProperty("name").GetString() == "nuget:dependencyType" && p.GetProperty("value").GetString() == "Direct");
            Assert.Contains(components, c => c.GetProperty("name").GetString() == "ModelContextProtocol.Core");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Scorecard_workflow_pins_all_actions_by_full_verified_sha_and_uses_least_privilege()
    {
        var text = File.ReadAllText(Path.Combine(Golden.RepoRoot, ".github", "workflows", "scorecard.yml"));
        Assert.Contains("permissions: {}", text);
        Assert.Contains("persist-credentials: false", text);
        Assert.Contains("publish_results: false", text);
        Assert.Contains("github/codeql-action/upload-sarif@6bb031afdd8eb862ea3fc1848194185e076637e5", text);
        Assert.Contains("ossf/scorecard-action@f49aabe0b5af0936a0987cfb85d86b75731b0186", text);
        var uses = Regex.Matches(text, @"uses:\s*([^\s#]+)").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(3, uses.Count);
        Assert.All(uses, u => Assert.Matches(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+(?:/[A-Za-z0-9_.-]+)?@[0-9a-f]{40}$", u));
    }
}