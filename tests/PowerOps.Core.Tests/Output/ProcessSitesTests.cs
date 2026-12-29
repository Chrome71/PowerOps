using System.Text.RegularExpressions;

using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests.Output;

// Every external process in src/ runs through PacRunner with ArgumentList (never a shell string), except the one Windows cmd.exe az.cmd wrapper in DriftLiveReader.
public class ProcessSitesTests
{
    private static readonly Regex ProcessCalls = new(
        @"\bProcess\.Start\b|\bProcessStartInfo\b|\bUseShellExecute\b|\.(?:StartInfo\.)?Arguments\s*=",
        RegexOptions.CultureInvariant);

    private static readonly Dictionary<string, int> Allowed = new()
    {
        ["src/PowerOps.Cli/PacRunner.cs: ProcessStartInfo"] = 1,
        ["src/PowerOps.Cli/PacRunner.cs: UseShellExecute"] = 1,
        ["src/PowerOps.Cli/PacRunner.cs: Process.Start"] = 1,
    };

    private static string Key(string relativePath, Match match) => $"{relativePath}: {Regex.Replace(match.Value, @"\s+", " ")}";

    [Fact]
    public void No_file_in_src_starts_a_subprocess_or_sets_shell_Arguments_except_PacRunner()
    {
        var src = Path.Combine(Golden.RepoRoot, "src");
        var found = Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin"))
            .Select(f => (Relative: Path.GetRelativePath(Golden.RepoRoot, f).Replace('\\', '/'), Full: f))
            .SelectMany(f => ProcessCalls.Matches(File.ReadAllText(f.Full)).Select(m => Key(f.Relative, m)))
            .GroupBy(k => k)
            .Select(g => $"{g.Key} x{g.Count()}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(string.Join('\n', Allowed.Select(a => $"{a.Key} x{a.Value}").Order(StringComparer.Ordinal)), string.Join('\n', found));
    }

    [Fact]
    public void The_scan_catches_subprocess_and_shell_argument_forms_and_ignores_argument_list()
    {
        string[] flagged =
        [
            "Process.Start(\"pac\", \"org who\");",
            "var info = new ProcessStartInfo(\"pac\");",
            "info.UseShellExecute = true;",
            "info.Arguments = \"org who\";",
            "process.StartInfo.Arguments = \"org who\";",
        ];
        string[] safe =
        [
            "info.ArgumentList.Add(\"org\");",
            "var args = request.Arguments;",
        ];

        Assert.All(flagged, text => Assert.True(ProcessCalls.IsMatch(text), text));
        Assert.All(safe, text => Assert.False(ProcessCalls.IsMatch(text), text));
    }
}