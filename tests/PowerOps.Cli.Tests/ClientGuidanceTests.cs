using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class ClientGuidanceTests
{
    [Theory]
    [InlineData("plan")]
    [InlineData("apply")]
    public void Deployment_help_marks_the_required_target_before_an_operator_attempts_a_read(string verb)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int Run(string value) => Program.Run(["deploy", verb, value], output, error,
            (_, _) => throw new InvalidOperationException("no pac call"),
            deployTarget: (_, _, _) => throw new InvalidOperationException("no target read"));

        Assert.Equal(0, Run("--help"));
        Assert.Empty(error.ToString());
        var line = Assert.Single(output.ToString().Split('\n'), row => row.TrimStart().StartsWith("--target ", StringComparison.Ordinal));
        Assert.Contains("required", line, StringComparison.OrdinalIgnoreCase);

        output.GetStringBuilder().Clear();
        Assert.Equal(2, Run(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))));
        Assert.Contains("--target is required", error.ToString());
        Assert.Empty(output.ToString());
    }

    [Fact]
    public void The_client_table_names_the_offline_boundary_and_the_pipeline_refusal_is_documented()
    {
        var docs = Path.Combine(Golden.RepoRoot, "docs");
        var table = File.ReadAllLines(Path.Combine(docs, "HARNESS.md"));
        var row = Assert.Single(table, line => line.StartsWith("| PowerOps Harness ", StringComparison.Ordinal));
        var cells = row.Trim('|').Split('|');
        Assert.Equal(6, cells.Length);
        Assert.Contains("offline", cells[0]);
        Assert.Contains("ask_user", cells[1]);
        Assert.Contains("declined", cells[2]);
        Assert.Contains("policy", cells[3]);
        Assert.Contains("inherit", cells[4]);
        Assert.Contains("60 minutes", cells[5]);
        foreach (var page in new[] { "COMMANDS.md", "HANDOFF.md" })
        {
            Assert.Contains("`pac pipeline deploy`", File.ReadAllText(Path.Combine(docs, page)));
        }
    }
}