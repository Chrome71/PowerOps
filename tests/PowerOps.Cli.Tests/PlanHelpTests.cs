using System.CommandLine;

using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

public class PlanHelpTests
{
    [Theory]
    [InlineData("plan init")]
    [InlineData("plan log")]
    [InlineData("conform")]
    public void Offline_authoring_help_describes_every_input_and_usage_names_the_command(string name)
    {
        Command entry = Program.Root(TextWriter.Null, TextWriter.Null, (_, _) => throw new InvalidOperationException("no pac call"));
        foreach (var part in name.Split(' '))
        {
            entry = Assert.Single(entry.Subcommands, command => command.Name == part);
        }
        Assert.NotEmpty(entry.Arguments);
        Assert.NotEmpty(entry.Options);
        Assert.All(entry.Arguments, a => Assert.False(string.IsNullOrWhiteSpace(a.Description), a.Name));
        Assert.All(entry.Options, o => Assert.False(string.IsNullOrWhiteSpace(o.Description), o.Name));
        var page = File.ReadAllText(Path.Combine(Golden.RepoRoot, "docs", "COMMANDS.md")).Replace("\r\n", "\n");
        var usage = page.Split("\n## Usage\n")[1].Split("\n## ")[0];
        Assert.Contains("\npowerops " + name + " ", usage, StringComparison.Ordinal);
    }
}