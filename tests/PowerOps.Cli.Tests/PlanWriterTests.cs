using System.Diagnostics;

using PowerOps.Core.Plans;

namespace PowerOps.Cli.Tests;

public class PlanWriterTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("plan writers ").FullName;
    public void Dispose() => Directory.Delete(root, recursive: true);

    private Process Start(string? runtime, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = root,
            ArgumentList = { typeof(Program).Assembly.Location, "plan" },
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        start.Environment.Remove("XDG_RUNTIME_DIR");
        start.Environment["HOME"] = "/dev/null";
        start.Environment["DOTNET_CLI_HOME"] = "/dev/null";
        if (runtime != null) start.Environment["XDG_RUNTIME_DIR"] = runtime;
        return Process.Start(start)!;
    }

    private static void Succeeded(Process child)
    {
        if (!child.WaitForExit(30000))
        {
            child.Kill(entireProcessTree: true);
            child.WaitForExit();
            Assert.Fail("The plan writer did not finish.");
        }
        Assert.True(child.ExitCode == 0, child.StandardError.ReadToEnd());
    }

    [Fact]
    public void A_private_offline_client_can_sign_without_a_profile_or_session_directory()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux runtime isolation");
        var file = Path.Combine(root, "plan.md");
        File.WriteAllText(file, "---\nstatus: approved\nreview: skipped\n---\n# Synthetic plan\n");
        using var writer = Start(null, "sign-off", file);
        Succeeded(writer);
        Assert.Contains("status: signed-off", File.ReadAllText(file));
        Assert.Equal([file], Directory.GetFileSystemEntries(root));
    }

    [Fact]
    public void A_second_runtime_waits_for_the_plan_writer_and_reads_the_updated_journal()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Linux runtime isolation");
        var folder = Path.Combine(root, "one");
        var file = Path.Combine(folder, "plan.md");
        var journal = Path.Combine(folder, "decisions.md");
        Assert.Equal(0, PlanAuthoring.Init(folder, null, null, "quick", null, false).ExitCode);
        Process? writer = null;
        bool ranBeforeRelease = false;
        try
        {
            var result = PlanAuthoring.Locked(file, () =>
            {
                writer = Start(root, "log", "one", "--question", "Second?", "--answer", "Two", "--by", "agent");
                ranBeforeRelease = writer.WaitForExit(2000);
                File.WriteAllText(journal, "# Decisions\n\n## Log\n- First entry\n");
                return new(0, [], []);
            });
            Assert.Equal(0, result.ExitCode);
            Assert.NotNull(writer);
            Succeeded(writer);
            Assert.False(ranBeforeRelease);
            var text = File.ReadAllText(journal);
            Assert.Contains("First entry", text);
            Assert.Contains("Second?", text);
            Assert.Equal([journal, file], Directory.GetFileSystemEntries(folder).Order());
        }
        finally
        {
            writer?.Dispose();
        }
    }

    [Fact]
    public void A_rejected_contract_does_not_create_the_output_directory()
    {
        var folder = Path.Combine(root, "invalid");
        var contract = Path.Combine(root, "invalid.json");
        File.WriteAllText(contract, "{");
        Assert.Equal(2, PlanAuthoring.Init(folder, null, null, "quick", contract, false).ExitCode);
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void A_failed_writer_does_not_keep_the_next_decision_locked()
    {
        Assert.Equal(0, PlanAuthoring.Init(root, null, null, "quick", null, false).ExitCode);
        Assert.Throws<IOException>(() => PlanAuthoring.Locked(Path.Combine(root, "plan.md"), () => throw new IOException("interrupted")));
        Assert.Equal(0, PlanAuthoring.Log(root, null, "Try again?", "Yes", "person", null, null).ExitCode);
        Assert.Contains("Try again?", File.ReadAllText(Path.Combine(root, "decisions.md")));
    }
}