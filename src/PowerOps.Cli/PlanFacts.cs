using System.Text.Encodings.Web;
using System.Text.Json;

using PowerOps.Core.Output;

namespace PowerOps.Cli;

// Environment facts for the planning skills: names only, from two read-only pac commands.
public static class PlanFacts
{
    private static readonly string[] OrgWho = ["org", "who"];
    private static readonly string[] SolutionList = ["solution", "list"];

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed record Solution(string UniqueName, string Version, bool Managed);

    public static string Run(Func<IReadOnlyList<string>, PacResult> pac)
    {
        var who = pac(OrgWho);
        if (Failure(who, "pac org who") is { } whoFailure)
        {
            return whoFailure;
        }

        if (SettingsCommand.Field(who.Stdout, "Friendly Name:") is not { } name)
        {
            return Unavailable("`pac org who` printed no environment name", SignInFix);
        }

        // What pac prints reaches an agent (MCP plan_facts): escapes, controls and bidi characters go, and URLs, GUIDs and addresses are replaced.
        var environment = TextReport.CleanRedacted(name);

        var list = pac(SolutionList);
        if (Failure(list, "pac solution list") is { } listFailure)
        {
            return listFailure;
        }

        var lines = list.Stdout.Split('\n').Select(l => l.Trim()).ToList();
        var header = lines.FindIndex(l => l.StartsWith("Unique Name", StringComparison.Ordinal));
        if (header < 0)
        {
            return Unavailable("`pac solution list` printed no solution table", SignInFix);
        }

        var rows = lines.Skip(header + 1).Where(l => l.Length > 0).ToList();
        var solutions = new List<Solution>();
        foreach (var tokens in rows.Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
        {
            // Friendly names contain spaces, so read from both ends instead of by column.
            if (tokens.Length >= 3 && bool.TryParse(tokens[^1], out var managed))
            {
                solutions.Add(new Solution(TextReport.CleanRedacted(tokens[0]), TextReport.CleanRedacted(tokens[^2]), managed));
            }
        }

        // Rows of which none parse are a changed table, not an empty environment.
        if (rows.Count > 0 && solutions.Count == 0)
        {
            return Unavailable("`pac solution list` rows could not be read", SignInFix);
        }

        return Serialize(new { schemaVersion = JsonOutput.SchemaVersion, available = true, environment, solutions });
    }

    internal const string SignInFix = "Sign in with pac auth create, then pick the environment with pac org select.";

    private static string? Failure(PacResult result, string command) =>
        !result.Started
            ? Unavailable("pac was not found on PATH", "Install pac (dotnet tool install --global Microsoft.PowerApps.CLI.Tool) and add the dotnet tools folder to PATH.")
            : result.TimedOut
                ? Unavailable($"`{command}` timed out after 30 s", "Check that pac is signed in (pac auth list) and the network is reachable, then try again.")
                : result.ExitCode != 0
                    ? Unavailable($"`{command}` failed (exit code {result.ExitCode})", SignInFix)
                    : null;

    private static string Unavailable(string reason, string fix) => Serialize(new { schemaVersion = JsonOutput.SchemaVersion, available = false, reason, fix });

    private static string Serialize(object value) => JsonSerializer.Serialize(value, Options) + "\n";
}