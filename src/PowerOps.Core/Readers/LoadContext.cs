namespace PowerOps.Core.Readers;

/// <summary>
/// State shared by the loads of one run: one <see cref="YamlRoot"/> per YAML root folder, so a file used by several
/// solutions of the root is read once and counted against one read budget once.
/// </summary>
public sealed class LoadContext
{
    private readonly Func<ReadBudget> _newBudget;
    private readonly Func<ReadBudget> _newDiffBudget;
    private readonly List<string> _skippedLinks = [];
    private readonly Dictionary<string, YamlRoot> _roots = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public LoadContext()
        : this(() => new ReadBudget())
    {
    }

    internal LoadContext(Func<ReadBudget> newBudget, Func<ReadBudget>? newDiffBudget = null)
    {
        _newBudget = newBudget;
        _newDiffBudget = newDiffBudget ?? (() => new ReadBudget());
    }

    /// <summary>When true, readers perform opt-in structural loading and uncompared inventory for <c>diff</c>; default false leaves them empty for zero extra read cost.</summary>
    public bool IncludeStructure { get; init; }

    /// <summary>The links found inside the folders loaded so far (as forward-slash paths). They are never followed, so what they point to was not read; the commands print one note for each.</summary>
    public IReadOnlyList<string> SkippedLinks => _skippedLinks;

    internal ICollection<string> SkippedLinkSink => _skippedLinks;

    internal ReadBudget NewBudget() => _newBudget();

    internal ReadBudget NewDiffBudget() => _newDiffBudget();

    internal YamlRoot RootFor(string folder)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        if (!_roots.TryGetValue(full, out var root))
        {
            _roots[full] = root = new YamlRoot(full, _newBudget());
        }

        return root;
    }
}