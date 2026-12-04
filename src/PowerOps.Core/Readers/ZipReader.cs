using System.IO.Compression;

using PowerOps.Core.Model;

namespace PowerOps.Core.Readers;

/// <summary>Reads an exported solution zip (root `solution.xml`) by streaming entries; nothing is extracted to disk.</summary>
public static class ZipReader
{
    public static Solution Read(string zipPath) => Read(zipPath, new ReadBudget());

    internal static Solution Read(string zipPath, ReadBudget budget, bool includeStructure = false, ReadBudget? diffBudget = null)
    {
        ZipGuard.Check(zipPath, budget);
        using var zip = ZipFile.OpenRead(zipPath);
        return Read(zip, zipPath, budget, includeStructure, diffBudget);
    }

    /// <summary>Reads a zip held in memory, so a caller that hashed these bytes analyzes the same bytes; <paramref name="displayPath"/> starts every message.</summary>
    internal static Solution Read(byte[] bytes, string displayPath, ReadBudget budget, bool includeStructure = false, ReadBudget? diffBudget = null)
    {
        using var memory = new MemoryStream(bytes, writable: false);
        ZipGuard.Check(memory, displayPath, budget);
        using var zip = new ZipArchive(memory, ZipArchiveMode.Read);
        return Read(zip, displayPath, budget, includeStructure, diffBudget);
    }

    private static Solution Read(ZipArchive zip, string zipPath, ReadBudget budget, bool includeStructure, ReadBudget? diffBudget)
    {
        var entries = Entries(zip.Entries, zipPath, budget);
        var db = includeStructure ? diffBudget ?? new ReadBudget() : null;
        // An exported zip has a root solution.xml; a zipped `pac solution unpack` folder has only Other/Solution.xml.
        var unpacked = !entries.Keys.Any(IsRootManifest) && entries.Keys.Any(k => k.Equals("Other/Solution.xml", StringComparison.OrdinalIgnoreCase));

        return SolutionParser.Parse(new SolutionFiles(
            entries.Keys,
            p => SolutionParser.ReadCapped(OpenEntry(entries[p], p, budget.MaxFileBytes, budget), p, budget),
            unpacked ? "Other/Solution.xml" : "solution.xml",
            unpacked ? "Other/Customizations.xml" : "customizations.xml",
            budget,
            // An .msapp is a zip, so it may be as long as one.
            p => OpenEntry(entries[p], p, budget.MaxZipBytes, budget),
            includeStructure,
            db,
            db is null ? null : p => SolutionParser.ReadCapped(OpenEntry(entries[p], p, db.MaxFileBytes, db), p, db)));
    }

    internal static bool IsRootManifest(string name) => name.Equals("solution.xml", StringComparison.OrdinalIgnoreCase);

    /// <summary>The file entries of a zip that <paramref name="keep"/> accepts (all when null), by their <see cref="NormalizeName"/> form.</summary>
    /// <exception cref="InvalidDataException">More entries than the budget allows, an unsafe name (with <paramref name="keep"/>, only one it may keep), or two names that are equal without case once normalized; the message starts with <paramref name="zipPath"/>.</exception>
    internal static Dictionary<string, ZipArchiveEntry> Entries(IReadOnlyCollection<ZipArchiveEntry> all, string zipPath, ReadBudget budget, Func<string, bool>? keep = null)
    {
        // Second line of defence: ZipGuard counts from the zip's tail before .NET opens it, and this catches any count it misreads.
        if (all.Count > budget.MaxEntries)
        {
            throw new InvalidDataException($"{zipPath}: more than {budget.MaxEntries} entries.");
        }

        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in all)
        {
            string? name;
            try
            {
                name = NormalizeName(entry.FullName, zipPath);
            }
            catch (InvalidDataException) when (keep is not null && !keep(Lenient(entry.FullName)))
            {
                continue; // an unsafe name the caller would skip anyway (an .msapp asset) is never read, so it cannot slip out
            }

            if (name is null || keep?.Invoke(name) == false)
            {
                continue; // directories, and names the caller skips, are never read
            }

            // Two entries with one name (`a/b` and `./a//b` too), or names that differ only in case, may be read differently by the import than here.
            if (!seen.Add(name))
            {
                throw new InvalidDataException($"{zipPath}: {name} is listed more than once (names are compared without case).");
            }

            entries.Add(name, entry);
        }

        return entries;
    }

    /// <summary>
    /// An archive entry name as a relative forward-slash path: `\` read as `/`, `.` segments and empty segments dropped; null for a directory entry (ending in a separator).
    /// A rooted name (`/x`, `\x`, `C:x`) or a `..` segment is a zip-slip attempt and is refused, as is a file name that normalizes to nothing.
    /// </summary>
    /// <exception cref="InvalidDataException">The name is unsafe or empty; the message starts with <paramref name="zipPath"/>.</exception>
    internal static string? NormalizeName(string raw, string zipPath)
    {
        var name = raw.Replace('\\', '/');
        if (name.StartsWith('/') || (name.Length > 1 && name[1] == ':' && char.IsAsciiLetter(name[0])))
        {
            throw new InvalidDataException($"{zipPath}: entry '{raw}' has a rooted path.");
        }

        var segments = name.Split('/');
        if (segments.Contains(".."))
        {
            throw new InvalidDataException($"{zipPath}: entry '{raw}' has a '..' segment.");
        }

        if (name.EndsWith('/'))
        {
            return null;
        }

        var normalized = string.Join('/', segments.Where(s => s.Length > 0 && s != "."));
        return normalized.Length > 0 ? normalized : throw new InvalidDataException($"{zipPath}: entry '{raw}' has an empty name.");
    }

    // An unsafe name without its root (`/`, `C:`) and its `.`, `..` and empty segments: if the caller would keep that, the name is refused, not skipped.
    private static string Lenient(string raw)
    {
        var name = raw.Replace('\\', '/');
        name = name.Length > 1 && name[1] == ':' && char.IsAsciiLetter(name[0]) ? name[2..] : name;
        return string.Join('/', name.Split('/').Where(s => s is not ("" or "." or "..")));
    }

    private static Stream OpenEntry(ZipArchiveEntry entry, string name, long cap, ReadBudget budget)
    {
        if (entry.Length > cap)
        {
            budget.MarkExceeded();
            throw new InvalidDataException($"{name}: larger than {cap / (1024 * 1024)} MB.");
        }

        return entry.Open();
    }
}