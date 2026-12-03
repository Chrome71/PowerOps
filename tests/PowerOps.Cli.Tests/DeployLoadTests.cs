using PowerOps.Core.Deploy;
using PowerOps.Core.Diff;
using PowerOps.Core.Readers;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

/// <summary>deploy reads each zip once: the hash it records and the model it analyzes come from the same bytes.</summary>
public sealed class DeployLoadTests : IDisposable
{
    private static readonly string Seed = Path.Combine(Golden.RepoRoot, "tests", "fixtures", "powerops-seed");

    private readonly string _temp = Directory.CreateTempSubdirectory("powerops-deployload-").FullName;

    public void Dispose() => Directory.Delete(_temp, recursive: true);

    private string Zip(string version, string name)
    {
        var path = Path.Combine(_temp, name);
        SolutionZip.CreateExport(Path.Combine(Seed, version), path);
        return path;
    }

    [Fact]
    public void LoadZipBytes_analyzes_the_bytes_it_is_given_and_never_the_file_at_the_path()
    {
        var v1 = File.ReadAllBytes(Zip("v1", "v1.zip"));
        var path = Zip("v2", "solution.zip");

        // The path names v2 on disk; the model is v1's, so nothing was read from disk.
        var fromBytes = SolutionLoader.LoadZipBytes(v1, path, new LoadContext { IncludeStructure = true });
        var fromDisk = SolutionLoader.Load(Path.Combine(_temp, "v1.zip"), new LoadContext { IncludeStructure = true });

        Assert.True(fromBytes.StructureLoaded);
        Assert.Empty(SolutionDiff.Compare(fromDisk, fromBytes).Changes);
        Assert.NotEmpty(SolutionDiff.Compare(SolutionLoader.Load(path, new LoadContext { IncludeStructure = true }), fromBytes).Changes);

        // A path that does not exist is only a name for messages.
        var missing = Path.Combine(_temp, "missing.zip");
        Assert.Equal(fromDisk.UniqueName, SolutionLoader.LoadZipBytes(v1, missing).UniqueName);
        Assert.StartsWith(missing + ": ", Assert.Throws<InvalidDataException>(() => SolutionLoader.LoadZipBytes([1, 2, 3], missing)).Message);
    }

    [Fact]
    public void Deploy_load_binds_the_hash_and_the_model_to_one_read()
    {
        var path = Zip("v2", "solution.zip");
        var bytes = File.ReadAllBytes(path);

        var zip = DeployCommand.Load("solution.zip", path, _temp, new StringWriter());

        Assert.NotNull(zip);
        Assert.Equal(DeployPlan.Sha256Hex(bytes), zip.Sha256);
        Assert.True(zip.Solution.StructureLoaded);
        Assert.Empty(SolutionDiff.Compare(SolutionLoader.LoadZipBytes(bytes, path, new LoadContext { IncludeStructure = true }), zip.Solution).Changes);
    }
}