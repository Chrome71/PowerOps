using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

/// <summary>Every command that searches folders for solutions notes a folder it could not list, as analyze and diff do; settings notes a link it did not follow.</summary>
public sealed class DiscoveryNotesTests : IDisposable
{
    private static readonly string Fixtures = Path.Combine(Golden.RepoRoot, "tests", "fixtures");

    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-notes-").FullName;

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows())
        {
            foreach (var d in Directory.EnumerateDirectories(_temp, "*", SearchOption.AllDirectories))
            {
                File.SetUnixFileMode(d, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        Directory.Delete(_temp, recursive: true);
    }

    private static (int Code, string Out, string Err) Run(params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        return (Program.Run(args, o, e), o.ToString(), e.ToString().Replace("\r\n", "\n"));
    }

    [Theory]
    [InlineData("inventory")]
    [InlineData("test")]
    [InlineData("dlp")]
    [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
    public void A_folder_that_cannot_be_listed_is_noted_on_stderr(string command)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Unix modes.");
        var root = Path.Combine(_temp, "scan");
        CopyFolder(Path.Combine(Fixtures, "powerops-seed", "v1"), Path.Combine(root, "ok"));
        var locked = Path.Combine(root, "locked");
        Directory.CreateDirectory(Path.Combine(locked, "inner"));
        File.SetUnixFileMode(locked, UnixFileMode.None);
        Assert.SkipWhen(CanList(locked), "Running as a user that reads any folder.");

        string[] args = command switch
        {
            "test" => ["test", root, "--tests", Path.Combine(Fixtures, "flowtests", "seed")],
            "dlp" => ["dlp", root, "--policies", Path.Combine(Fixtures, "dlp", "complete-permitted.json")],
            _ => [command, root],
        };

        var (_, _, err) = Run(args);

        Assert.Contains($"note: {locked}: a folder that could not be read, so no solution in it was found\n", err);
    }

    [Theory]
    [InlineData("generate")]
    [InlineData("validate")]
    public void Settings_notes_a_link_inside_the_solution_that_it_did_not_follow(string sub)
    {
        var sol = Path.Combine(_temp, "sol");
        CopyFolder(Path.Combine(Fixtures, "powerops-seed", "v1"), sol);
        var link = Path.Combine(sol, "Link.txt");
        try
        {
            File.CreateSymbolicLink(link, Path.Combine(sol, "Other", "Solution.xml"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Assert.Skip("Symbolic links are not available here.");
        }

        var settings = Path.Combine(_temp, "settings.json");
        File.WriteAllText(settings, "{}");
        var (_, _, err) = sub == "generate" ? Run("settings", "generate", sol) : Run("settings", "validate", sol, "--settings", settings);

        Assert.Contains($"note: {link.Replace('\\', '/')}: a link inside the solution, not followed and not read\n", err);
    }

    private static void CopyFolder(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static bool CanList(string dir)
    {
        try
        {
            _ = Directory.EnumerateFileSystemEntries(dir).Any();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}