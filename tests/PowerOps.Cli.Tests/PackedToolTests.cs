using System.Diagnostics;
using System.Text;
using System.Text.Json;

using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class PackedToolTests
{
#if DEBUG
    private const string Configuration = "Debug";
#else
    private const string Configuration = "Release";
#endif

    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(5);

    // Packs, installs and runs the real tool, which proves the Core assembly ships in the package.
    [Fact]
    public void Packed_tool_analyzes_fixtures()
    {
        Assert.SkipWhen(Environment.GetEnvironmentVariable("POWEROPS_SKIP_E2E") == "1", "POWEROPS_SKIP_E2E=1");

        var temp = Directory.CreateTempSubdirectory("powerops-e2e-").FullName;
        try
        {
            var pkg = Path.Combine(temp, "pkg");
            var tool = Path.Combine(temp, "tool");
            var project = Path.Combine(Golden.RepoRoot, "src", "PowerOps.Cli");
            var fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");

            // The release build turns the commit off, so the package prints its plain version; pack the way the release does.
            var pack = Run("dotnet", ["pack", project, "-c", Configuration, "-o", pkg, "-p:IncludeSourceRevisionInInformationalVersion=false"]);
            Assert.True(pack.Code == 0, pack.Out + pack.Err);

            // The version comes from Directory.Build.props (release-please bumps it), so read it off the package name.
            var nupkg = Path.GetFileNameWithoutExtension(Directory.GetFiles(pkg, "PowerOps.*.nupkg").Single());
            var version = nupkg["PowerOps.".Length..];
            string[] installArgs = ["tool", "install", "--tool-path", tool, "--source", pkg, "PowerOps", "--version", version];
            Assert.Contains("--source", installArgs); // PowerOps is not on nuget.org, so a bare install could fetch someone else's package
            var install = Run("dotnet", installArgs);
            Assert.True(install.Code == 0, install.Out + install.Err);

            var exe = Path.Combine(tool, OperatingSystem.IsWindows() ? "powerops.exe" : "powerops");

            Assert.Equal(version, Run(exe, ["--version"]).Out.Trim());

            var analyze = Run(exe, ["analyze", fixtures, "--format", "json", "--fail-on", "warning"]);
            Assert.True(analyze.Code == 1, analyze.Out + analyze.Err);
            using var doc = JsonDocument.Parse(analyze.Out);
            Assert.Equal(SolutionDiscovery.Find(fixtures).Count, doc.RootElement.GetProperty("solutions").GetArrayLength());

            Assert.Equal(2, Run(exe, ["analyze", Path.Combine(temp, "missing")]).Code);

            // The skills are embedded in the package.
            var repo = Directory.CreateDirectory(Path.Combine(temp, "repo")).FullName;
            var skills = Run(exe, ["skills", "install", repo]);
            Assert.True(skills.Code == 0, skills.Out + skills.Err);
            Assert.True(File.Exists(Path.Combine(repo, ".agents", "skills", "powerops-plan", "SKILL.md")));

            var plan = Path.Combine(temp, "plan");
            Assert.Equal(0, Run(exe, ["plan", "init", plan]).Code);
            var solution = Path.Combine(fixtures, "powerops-seed", "v1");
            var placeholder = Run(exe, ["conform", plan, solution, "--format", "json"]);
            Assert.Equal(1, placeholder.Code);
            using var report = JsonDocument.Parse(placeholder.Out);
            Assert.Equal("incomplete", report.RootElement.GetProperty("status").GetString());
            Assert.Single(report.RootElement.GetProperty("notChecked").EnumerateArray());

            var contract = Path.Combine(temp, "contract.json");
            File.WriteAllText(contract, """{"schemaVersion":1,"solution":{"uniqueName":"PowerOpsSeed"}}""");
            Assert.Equal(0, Run(exe, ["plan", "log", plan, "--contract", contract]).Code);
            Assert.Equal(0, Run(exe, ["conform", plan, solution]).Code);
            Mcp(exe, version);
        }
        finally
        {
            try
            {
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort: cleanup must not mask the real test failure.
            }
        }
    }

    // `powerops mcp` over real stdio: one request at a time, each response read before the next write, because the server drops
    // responses to requests still in flight when stdin closes.
    private static void Mcp(string exe, string version)
    {
        var info = new ProcessStartInfo(exe, "mcp")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            Environment = { ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" },
        };
        using var process = Process.Start(info)!;
        var stderr = process.StandardError.ReadToEndAsync();
        var lines = new List<string>();
        try
        {
            string Exchange(string request)
            {
                process.StandardInput.WriteLine(request);
                process.StandardInput.Flush();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                var line = process.StandardOutput.ReadLineAsync(cts.Token).AsTask().GetAwaiter().GetResult() ?? throw new InvalidOperationException("the server closed stdout");
                lines.Add(line);
                return line;
            }

            var initialize = Exchange("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"powerops-tests","version":"1"}}}""");
            process.StandardInput.WriteLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}""");
            var tools = Exchange("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
            var rules = Exchange("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"rules","arguments":{}}}""");
            var parseError = Exchange("not json");
            process.StandardInput.Close();
            if (!process.WaitForExit(TimeSpan.FromSeconds(60)))
            {
                throw new TimeoutException("powerops mcp did not exit after stdin closed");
            }

            Assert.Equal(0, process.ExitCode);
            lines.AddRange(process.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries));
            using var init = JsonDocument.Parse(initialize);
            Assert.Equal(version, init.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("version").GetString());
            using var list = JsonDocument.Parse(tools);
            Assert.Equal(16, list.RootElement.GetProperty("result").GetProperty("tools").GetArrayLength());
            using var parse = JsonDocument.Parse(parseError);
            Assert.Equal(-32700, parse.RootElement.GetProperty("error").GetProperty("code").GetInt32());
            Assert.Equal(JsonValueKind.Null, parse.RootElement.GetProperty("id").ValueKind);
            using var call = JsonDocument.Parse(rules);
            Assert.Equal(Run(exe, ["rules", "--json"]).Out, call.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString());
            Assert.Equal("", stderr.GetAwaiter().GetResult());
            Assert.All(lines, l =>
            {
                using var doc = JsonDocument.Parse(l);
                Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
            });
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    private static (int Code, string Out, string Err) Run(string file, string[] args)
    {
        var info = new ProcessStartInfo(file)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            Environment = { ["DOTNET_NOLOGO"] = "1", ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1" },
        };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(Timeout))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"{file} {string.Join(' ', args)} timed out");
        }

        process.WaitForExit(); // flush the async readers
        return (process.ExitCode, stdout.Result, stderr.Result);
    }
}