using System.Xml.Linq;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>
/// The files of one Dataverse Git-integration YAML root (the folder holding `solutions/`). Several solutions can share it,
/// so each file is listed and read once against one <see cref="ReadBudget"/>.
/// </summary>
internal sealed class YamlRoot
{
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, XElement> _parsed = new(StringComparer.Ordinal);
    private readonly List<string> _links;
    private readonly HashSet<string> _reported = new(StringComparer.Ordinal);

    public YamlRoot(string folder, ReadBudget? budget = null)
    {
        Folder = Path.GetFullPath(folder);
        Budget = budget ?? new ReadBudget();
        if (!Directory.Exists(Folder))
        {
            throw new InvalidDataException($"{folder}: folder not found.");
        }

        // Symlinks are never followed, and .git, node_modules, bin and obj are neither listed nor counted.
        var links = new List<string>();
        foreach (var p in SolutionDiscovery.ListFiles(Folder, folder, Budget, links).Order(StringComparer.Ordinal))
        {
            if (!Paths.TryAdd(p, p))
            {
                throw new InvalidDataException($"{folder}: {p} is listed more than once (names are compared without case).");
            }
        }

        _links = links;
    }

    public ReadBudget Budget { get; }

    /// <summary>The facts of each cloud flow definition, by path, read once for every solution of the root (see <see cref="SolutionFiles.Flows"/>).</summary>
    public Dictionary<string, FlowFacts> Flows { get; } = new(StringComparer.Ordinal);

    private readonly Dictionary<(string File, string App), IReadOnlyList<CanvasPackageHost>> _hosts = [];

    /// <summary>
    /// The hosts of one unpacked package entry (`Properties.json` or `References/DataSources.json` below <paramref name="package"/>), parsed and charged to the budget once
    /// however many solutions of the root list the app; callers must not change the list.
    /// </summary>
    /// <exception cref="InvalidDataException">The message starts with <paramref name="file"/>.</exception>
    public IReadOnlyList<CanvasPackageHost> PackageHosts(string file, string app, string package)
    {
        if (!_hosts.TryGetValue((file, app), out var hosts))
        {
            _hosts[(file, app)] = hosts = CanvasSource.Hosts(ReadText(file), app, package, file[(package.Length + 1)..], file, Budget).AsReadOnly();
        }

        return hosts;
    }

    /// <summary>Adds the full path (forward slashes) of each link found under the root that <paramref name="belongs"/> accepts (given as a root-relative path) to <paramref name="sink"/>, once per link even when several solutions of the root claim it.</summary>
    public void ReportLinks(Func<string, bool> belongs, ICollection<string> sink)
    {
        foreach (var link in _links.Where(belongs).Where(_reported.Add))
        {
            sink.Add(SolutionDiscovery.ForwardSlashes(System.IO.Path.Combine(Folder, link)));
        }
    }

    public string Folder { get; }

    /// <summary>
    /// True when the folder of the listed <paramref name="file"/> holds a folder named <paramref name="name"/> (no wildcards; matched without case, as <see cref="Paths"/> is)
    /// that is a real folder, not a link, and has no link below it. The file's own folder is real, as files are listed without following links.
    /// </summary>
    public bool HasFolderNextTo(string file, string name)
    {
        var slash = file.LastIndexOf('/');
        if (!Paths.ContainsKey(file) || name.Length == 0 || name.IndexOfAny(['*', '?', '/', '\\']) >= 0 || SolutionDiscovery.Skipped.Contains(name))
        {
            return false;
        }

        // The discovery options skip links (reparse points) and match without case.
        var parent = slash < 0 ? Folder : System.IO.Path.Combine(Folder, file[..slash]);
        foreach (var dir in Directory.EnumerateDirectories(parent, name, SolutionDiscovery.Options))
        {
            var spelled = System.IO.Path.GetFileName(dir);
            var below = (slash < 0 ? "" : file[..(slash + 1)]) + spelled + "/";
            if (spelled.Equals(name, StringComparison.OrdinalIgnoreCase) && !_links.Any(l => l.StartsWith(below, StringComparison.Ordinal)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>All files as relative forward-slash paths, keyed case-insensitively, in ordinal order.</summary>
    public Dictionary<string, string> Paths { get; } = new(StringComparer.OrdinalIgnoreCase);

    public string ReadText(string path) =>
        _cache.TryGetValue(path, out var text)
            ? text
            : _cache[path] = SolutionParser.ReadCapped(File.OpenRead(System.IO.Path.Combine(Folder, path)), path, Budget);

    /// <exception cref="InvalidDataException">The message starts with <paramref name="path"/>.</exception>
    /// <remarks>Parsed once per path and shared by every solution of the root, so callers must not change it.</remarks>
    public XElement LoadYaml(string path)
    {
        if (_parsed.TryGetValue(path, out var parsed))
        {
            return parsed;
        }

        var text = ReadText(path);
        try
        {
            return _parsed[path] = YamlXml.Convert(text, n => Budget.CountNode(path, n));
        }
        // The node budget's message already starts with the path.
        catch (InvalidDataException e) when (!e.Message.StartsWith(path + ": ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }

    /// <summary>
    /// Reads and parses a diff-only YAML file against <paramref name="diffBudget"/> without mutating the shared <see cref="Budget"/> caches.
    /// Reuses <c>_parsed</c> at zero extra charge when an ordinary read has already parsed <paramref name="path"/>.
    /// </summary>
    public XElement LoadDiffYaml(string path, ReadBudget diffBudget)
    {
        if (_parsed.TryGetValue(path, out var parsed))
        {
            return parsed;
        }

        var text = SolutionParser.ReadCapped(File.OpenRead(System.IO.Path.Combine(Folder, path)), path, diffBudget);
        try
        {
            return YamlXml.Convert(text, n => diffBudget.CountNode(path, n));
        }
        catch (InvalidDataException e) when (!e.Message.StartsWith(path + ": ", StringComparison.Ordinal))
        {
            throw new InvalidDataException($"{path}: {e.Message}", e);
        }
    }
}