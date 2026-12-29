using System.Globalization;
using System.Text.RegularExpressions;

using PowerOps.Core.Readers;

namespace PowerOps.Core.Plans;

/// <summary>The result of checking one plan. Header fields are null when the header is malformed (or the value is null).</summary>
public sealed record PlanReport(
    string Path,
    string? Status,
    string? Review,
    string? SignedOff,
    string SignOff,
    string? Environment,
    string? Depth,
    string? Supersedes,
    int OpenQuestions,
    int AdminQuestions,
    string? BodyHash,
    bool Malformed,
    IReadOnlyList<string> Violations,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<PlanReportFile> Reports,
    PlanWrites? Writes)
{
    public PlanNext Next { get; init; } = new("repair-plan", null, "Read or repair plan.md.", Violations);
}

public sealed record PlanNext(string Action, string? Command, string Reason, IReadOnlyList<string> BlockedBy);

/// <summary>One agent report in a plan folder. OpenHigh counts the findings under its `### High` heading that no closing word resolves; null when the report could not be read. State and Stale are null when the report does not say, or could not be read. Input (a relative path) and SolutionHash (64 lowercase hex characters, else "unknown") are null for review.md; for the two solution reports Input is null when there is no valid input: line. SolutionStale is null for review.md and when nothing was compared (no valid input and hash, or a solution that could not be read); else true when the digest of the solution Input names differs from SolutionHash. DeployHash (the deployed zip's SHA-256, 64 lowercase hex characters, else "unknown") is null for review.md; plan status doesn't print it. SettingsHash (the reviewed settings file's SHA-256, "none", else "unknown") is null for review.md and for a report with no settings-hash: line; plan status doesn't print it.</summary>
public sealed record PlanReportFile(string File, string? State, bool? Stale, string? Input = null, string? SolutionHash = null, bool? SolutionStale = null, string? DeployHash = null, int? OpenHigh = null, string? SettingsHash = null);

/// <summary>The two solution reports of one plan folder under docs/plans: Plan is the folder's name; a report is null when the folder has none. NoSignOff is why the folder's plan.md has no valid sign-off (could not be read, malformed header, status draft, status approved, signed without the tool, changed since sign-off), or null when it has one.</summary>
public sealed record PlanReviews(string Plan, PlanReportFile? Verify, PlanReportFile? Security, string? NoSignOff);

/// <summary>The write journal (writes.md) of a plan folder: its table rows and those whose cleanup is still open. Both are null when the file could not be read.</summary>
public sealed record PlanWrites(int? Entries, int? OpenCleanup);

/// <summary>What the prototype gate found: Line problems (no valid prototype: line, while Screens names something), File problems (mockups/prototype.html, its map or judge file, or an option fails a check, or an approval has fewer than three options), the Warnings (an approval without the person mark, a self-judged sketch), and whether the deciding line is a valid approved one.</summary>
internal sealed record PrototypeCheck(IReadOnlyList<string> Line, IReadOnlyList<string> File, IReadOnlyList<string> Warnings, bool Approved);

public static partial class PlanChecker
{
    private const string AllowMarker = "<!-- plan-status: allow -->";

    // A plan, a review and each scanned file are text of a page or two; a larger or binary file (a mockup image) is skipped with a warning.
    internal const long MaxFileBytes = 1024 * 1024;

    // Links are never followed: a link can point at a device or at a file outside the plan folder.
    private static readonly EnumerationOptions NoLinks = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = true,
        RecurseSubdirectories = true,
    };

    /// <summary>The plan.md for a plan file or a folder holding one; null if there is none.</summary>
    /// <exception cref="InvalidDataException">The path is a link; the message starts with the path.</exception>
    public static string? ResolvePlanFile(string path)
    {
        RefuseLink(path);
        if (File.Exists(path))
        {
            return path;
        }

        var file = System.IO.Path.Combine(path, "plan.md");
        return Directory.Exists(path) && File.Exists(file) ? file : null;
    }

    /// <summary>The plan files under <paramref name="path"/>: the path itself when it is a file, the plan.md of a folder directly inside a docs/plans folder, or else every docs/plans/*/plan.md (ordinal order), so a plan.md at a repository root does not hide them. A plan folder that is a link is left out and added to <paramref name="skippedLinks"/>.</summary>
    /// <exception cref="InvalidDataException"><paramref name="path"/>, its docs folder or its docs/plans folder is a link; the message starts with that path.</exception>
    public static IReadOnlyList<string> Discover(string path, ICollection<string>? skippedLinks = null)
    {
        var file = ResolvePlanFile(path);
        if (IsPlanFolder(path)) return file is null ? [] : [file];
        if (file != null && (File.Exists(path) || !Directory.Exists(System.IO.Path.Combine(path, "docs", "plans")))) return [file];
        return PlansUnder(path, skippedLinks);
    }

    /// <summary>Whether the requested path targets one named plan under docs/plans.</summary>
    public static bool IsPlanFolder(string path) =>
        RepoRoot(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(path))) != null;

    // The repository root of a plan folder (a full path) directly inside docs/plans; null for any other folder.
    private static string? RepoRoot(string folder) =>
        System.IO.Path.GetDirectoryName(folder) is { } plans
        && System.IO.Path.GetDirectoryName(plans) is { } docs
        && System.IO.Path.GetFileName(plans).Equals("plans", StringComparison.OrdinalIgnoreCase)
        && System.IO.Path.GetFileName(docs).Equals("docs", StringComparison.OrdinalIgnoreCase)
            ? System.IO.Path.GetDirectoryName(docs)
            : null;

    // Every docs/plans/*/plan.md under a repository root, whether or not the root holds a plan.md itself.
    private static IReadOnlyList<string> PlansUnder(string root, ICollection<string>? skippedLinks)
    {
        var docs = System.IO.Path.Combine(root, "docs");
        RefuseLink(docs);
        var plans = System.IO.Path.Combine(docs, "plans");
        RefuseLink(plans);
        if (!Directory.Exists(plans))
        {
            return [];
        }

        var found = new List<string>();
        foreach (var folder in Directory.EnumerateDirectories(plans, "*", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            var plan = System.IO.Path.Combine(folder, "plan.md");
            if (!File.Exists(plan))
            {
                continue;
            }

            if (new DirectoryInfo(folder).LinkTarget is not null)
            {
                skippedLinks?.Add(folder);
            }
            else
            {
                found.Add(plan);
            }
        }

        return [.. found.Order(StringComparer.Ordinal)];
    }

    // Links are never followed: a link can point at a device or at a folder outside the repo, and its files' names and line numbers would be printed.
    internal static bool IsLink(string path) => new FileInfo(path).LinkTarget is not null;

    private static void RefuseLink(string path)
    {
        if (IsLink(path))
        {
            throw new InvalidDataException($"{path}: is a symbolic link; symbolic links are not read.");
        }
    }

    public static PlanReport Check(string planFile, string baseDir)
    {
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(planFile))!;
        PlanDocument doc;
        try
        {
            doc = PlanDocument.Parse(ReadPlan(planFile));
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            // One unreadable plan.md is that plan's violation; the other plans are still checked. The runtime's own messages hold the full path, so they are not printed.
            var problem = ex is InvalidDataException ? ex.Message.Replace(planFile, Display(planFile, baseDir), StringComparison.Ordinal) : $"{Display(planFile, baseDir)}: could not be read";
            return new PlanReport(Display(folder, baseDir), null, null, null, "unread", null, null, null, 0, 0, null, false, [problem], [], [], null);
        }

        var violations = new List<string>();
        var warnings = new List<string>();
        var reviewFile = System.IO.Path.Combine(folder, "review.md");

        if (doc.Header is not { } h)
        {
            violations.Add($"malformed header: {doc.Error}");
        }
        else if (h.Status is "signed-off" or "implementing" or "done")
        {
            if (SignOffFault(h, doc.BodyHash) is { } fault)
            {
                violations.Add(fault == SignedWithoutTool
                    ? "signed off without the tool: run `powerops plan sign-off`"
                    : "changed since sign-off (or signed by hand): set status to approved and run `powerops plan sign-off` again, or revert the edits");
            }

            violations.AddRange(ReviewProblems(h.Review, reviewFile));
        }

        if (doc.ContractError is { } contractError) violations.Add(contractError);
        if (doc.Tampered && doc.Header?.Status is "draft" or "approved")
            violations.Add("changed since sign-off: the recorded hash differs from the body");

        if (doc.Header?.Supersedes is { } old)
        {
            violations.AddRange(SupersedesProblems(old, folder, baseDir));
        }

        violations.AddRange(ScanTenantData(folder, baseDir, warnings));

        // The two solution reports usually name the same input; each distinct input is read once.
        var compared = new Dictionary<string, Comparison>(StringComparer.Ordinal);
        var reports = ReadReports(folder, baseDir, doc.BodyHash, warnings)
            .Select(r => r.SolutionHash is null ? r : r with { SolutionStale = SolutionStale(r, folder, compared, warnings) })
            .ToList();
        var writes = ReadWrites(folder, baseDir, warnings);
        warnings.AddRange(AgentAnswers(folder, baseDir, warnings));
        var prototypeBlocks = new List<string>();
        if (doc.Header is { Status: "draft" or "approved" })
        {
            var prototype = PrototypeProblems(folder, doc, ReadDecisions(folder, baseDir, warnings));
            prototypeBlocks.AddRange(prototype.Line);
            if (prototype.Approved) prototypeBlocks.AddRange(prototype.File);
            warnings.AddRange(prototype.Line);
            warnings.AddRange(prototype.File);
            warnings.AddRange(prototype.Warnings);
        }

        var signOff = doc.Header is not { } header ? "unread"
            : header.Status is "draft" or "approved" ? "none"
            : SignOffFault(header, doc.BodyHash) switch
            {
                null => "valid",
                SignedWithoutTool => "without-tool",
                _ => "changed",
            };

        return new PlanReport(
            Display(folder, baseDir),
            doc.Header?.Status,
            doc.Header?.Review,
            doc.Header?.SignedOff?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            signOff,
            doc.Header?.Environment,
            doc.Header?.Depth,
            doc.Header?.Supersedes,
            doc.OpenQuestions,
            doc.AdminQuestions,
            doc.BodyHash,
            doc.Header is null,
            violations,
            warnings,
            reports,
            writes)
        { Next = NextStep(doc, violations, prototypeBlocks, reports, writes, reviewFile) };
    }

    private static PlanNext NextStep(PlanDocument doc, List<string> violations, List<string> prototype,
        List<PlanReportFile> reports, PlanWrites? writes, string reviewFile)
    {
        if (doc.Header is not { } h) return new("repair-header", null, "Correct the malformed header.", violations);
        if (doc.Tampered) return new("restore-plan", null, "Restore the signed body or reopen as a draft without the old sign-off date and hash.", violations);

        var review = reports.Find(r => r.File == "review.md");
        var needsReview = h.Review != "skipped" && (h.Review != "done" || review?.Stale != false);
        if (doc.IsPostSignOff && (needsReview || doc.OpenQuestions + doc.AdminQuestions > 0))
            return new("reopen", null, "Reopen as a draft, remove the sign-off date and hash, and request approval before a fresh review.",
                needsReview ? ["review.md"] : ["unanswered questions"]);

        if (violations.Count + prototype.Count > 0) return new("resolve-violations", null, "Resolve the plan checks.", [.. violations, .. prototype]);
        if (doc.OpenQuestions + doc.AdminQuestions > 0) return new("answer-questions", null, "Record answers before approval.", [
            .. doc.OpenQuestions > 0 ? new[] { "open questions" } : Array.Empty<string>(),
            .. doc.AdminQuestions > 0 ? new[] { "admin questions" } : Array.Empty<string>()]);
        if (h.Status == "draft") return new("approve", null, "Obtain plan approval.", []);
        var inRepo = IsPlanFolder(System.IO.Path.GetDirectoryName(reviewFile)!);
        if (needsReview)
        {
            var problems = ReviewProblems(h.Review, reviewFile).ToList();
            if (problems.Count == 0) problems.Add(review?.Stale == true ? "stale review.md" : "review.md has no verified plan hash");
            return new("review-plan", inRepo ? "powerops-review-plan" : null,
                inRepo ? "Complete or refresh the plan review." : "Review the approved body and record its hash in review.md.", problems);
        }

        if (h.Review == "done" && review?.OpenHigh > 0)
            return new("resolve-high", null, "Resolve the High findings in review.md or record the person's decision.", ["review.md"]);
        if (h.Status == "approved") return new("sign-off", "powerops plan sign-off <plan>", "Ready for the person's sign-off.", []);
        if (writes is { OpenCleanup: not 0 }) return new("cleanup", null, "Review open or unread cleanup obligations.", ["writes.md"]);
        if (h.Status == "signed-off") return new("build", null, "Implement the signed plan.", []);

        string? verifiedDigest = null;
        foreach (var (file, command) in new[] { ("verify.md", "powerops-verify"), ("security-solution.md", "powerops-review-security") })
        {
            var report = reports.Find(r => r.File == file);
            if (report == null && file == "verify.md" && doc.Contract is { } contract)
            {
                var check = "powerops conform <plan> <solution> --require-signed-off";
                if (contract.EnvironmentVariables?.Any(v => v.Required == true || v.VaultOnly == true) == true) check += " --settings <file>";
                if (contract.FlowTests is { Length: > 0 }) check += " --flowtests <dir>";
                return new("conform", check, "Check the build against the contract, then run powerops-verify.", []);
            }

            if (report is not { State: "ready", Stale: false, SolutionStale: false, OpenHigh: 0 }
                || (verifiedDigest != null && report.SolutionHash != verifiedDigest))
                return new(file[..^3], inRepo ? command : null, inRepo
                    ? $"Produce a ready {file} for the current plan and the same build, with no open High findings."
                    : $"Use docs/plans/<name> so the solution referenced by {file} can be checked.", [file]);
            verifiedDigest = report.SolutionHash;
        }
        return new("complete", null, "The build reports are ready.", []);
    }

    private const string SignedWithoutTool = "signed without the tool";

    /// <summary>Why the sign-off of a plan whose status is signed-off, implementing or done is not valid, or null when it is: no date or hash, or a hash that is not the body's.</summary>
    internal static string? SignOffFault(PlanHeader h, string? bodyHash) =>
        h.SignedOff is null || h.SignedOffHash is null ? SignedWithoutTool
        : h.SignedOffHash != bodyHash ? "changed since sign-off"
        : null;

    // Why a plan has no valid sign-off, in fixed words (no header text is echoed), or null when it has one.
    internal static string? NoSignOff(PlanDocument? doc) =>
        doc is null ? "could not be read"
        : doc.Header is not { } h ? "malformed header"
        : h.Status is "draft" or "approved" ? $"status {h.Status}"
        : SignOffFault(h, doc.BodyHash);

    // The digest of an input, or why there is none: Problem is null for a path that is not there (no warning).
    private sealed record Comparison(string? Digest, string? Problem);

    // The roles write input relative to the repository root, the folder that holds docs/plans. Warnings name the report and the input, never a full path.
    private static bool? SolutionStale(PlanReportFile report, string folder, Dictionary<string, Comparison> compared, ICollection<string> warnings)
    {
        if (report.Input is null || report.SolutionHash == UnknownHash)
        {
            return null;
        }

        if (RepoRoot(folder) is not { } root)
        {
            warnings.Add($"{report.File}: the plan folder is not in docs/plans, so the solution was not compared");
            return null;
        }

        if (!compared.TryGetValue(report.Input, out var outcome))
        {
            compared[report.Input] = outcome = Compare(root, report.Input);
        }

        if (outcome.Digest is null)
        {
            if (outcome.Problem is not null)
            {
                warnings.Add($"{report.File}: input '{report.Input}' {outcome.Problem}, so the solution was not compared");
            }

            return null;
        }

        var stale = outcome.Digest != report.SolutionHash;
        if (stale)
        {
            warnings.Add($"{report.File} was written for a different version of the solution in '{report.Input}' (stale solution)");
        }

        return stale;
    }

    private static Comparison Compare(string root, string input)
    {
        var (path, problem) = Walk(root, input);
        if (path is null)
        {
            return new Comparison(null, problem);
        }

        try
        {
            var links = new List<string>();
            var digest = Manifest.Read(path, links).Digest;
            return links.Count == 0
                ? new Comparison(digest, null)
                : new Comparison(null, "contains a symbolic link");
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return new Comparison(null, "could not be read");
        }
    }

    /// <summary>The full path of a report's <c>input:</c> (a relative path with / between names) under <paramref name="root"/>, or null when it is not such a path, a name is a reserved Windows name, a segment is a symbolic link, the walk fails or nothing is there.</summary>
    public static string? InputPath(string root, string input) => IsLocator(input) ? Walk(root, input).Path : null;

    // The input's path under root, or why there is none: both are null for a path that is not there.
    private static (string? Path, string? Problem) Walk(string root, string input)
    {
        var names = input.Split('/');
        // Reserved names open devices on Windows; refuse them before any file is touched.
        if (OperatingSystem.IsWindows() && names.Any(WindowsReservedName))
        {
            return (null, "could not be read");
        }

        // The walk is inside the try too: a name the file system rejects is a report problem, not an internal error.
        try
        {
            var path = root;
            foreach (var name in names)
            {
                path = System.IO.Path.Combine(path, name);
                if (new FileInfo(path).LinkTarget is not null)
                {
                    return (null, "passes through a symbolic link");
                }
            }

            return File.Exists(path) || Directory.Exists(path) ? (path, null) : (null, null);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return (null, "could not be read");
        }
    }

    /// <summary>A name Windows treats as a device (CON, PRN, AUX, NUL, COM1-9, LPT1-9, alone or before a dot, any case) or trims (ending in a dot or a space).</summary>
    internal static bool WindowsReservedName(string name) =>
        name.EndsWith('.') || name.EndsWith(' ') || ReservedNameRegex().IsMatch(name.Split('.')[0]);

    [GeneratedRegex("^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$", RegexOptions.IgnoreCase)]
    private static partial Regex ReservedNameRegex();

    /// <summary>The verify.md and security-solution.md of each plan folder under <paramref name="root"/> (docs/plans/*/, ordinal order) that holds at least one of them, or null when there is no docs/plans folder. Only the reports' headers and plan.md are read; a report's Stale is against the plan's current hash (null when plan.md can't be read or parsed), and SolutionStale is not filled in.</summary>
    /// <exception cref="InvalidDataException">docs or docs/plans is a link, as <see cref="Discover"/> throws; the message starts with the path. A plan.md in <paramref name="root"/> itself does not hide them.</exception>
    public static IReadOnlyList<PlanReviews>? Reviews(string root)
    {
        if (!Directory.Exists(System.IO.Path.Combine(root, "docs", "plans")))
        {
            return null;
        }

        var reviews = new List<PlanReviews>();
        foreach (var planFile in PlansUnder(root, null))
        {
            PlanDocument? doc;
            try
            {
                doc = PlanDocument.Parse(ReadPlan(planFile));
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
            {
                doc = null;
            }

            var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(planFile))!;
            var reports = ReadReports(folder, root, doc?.BodyHash, new List<string>());
            var verify = reports.Find(r => r.File == "verify.md");
            var security = reports.Find(r => r.File == "security-solution.md");
            if (verify is not null || security is not null)
            {
                reviews.Add(new PlanReviews(System.IO.Path.GetFileName(folder), verify, security, NoSignOff(doc)));
            }
        }

        return reviews;
    }

    // A row is a table line that is neither a header (the line before a separator) nor a separator. Its cleanup, the last
    // cell without backticks or a final dot, is open unless it is `none` or starts with `done`, so an empty one is open.
    internal static PlanWrites? ReadWrites(string folder, string baseDir, ICollection<string> warnings)
    {
        var file = System.IO.Path.Combine(folder, "writes.md");
        if (!File.Exists(file))
        {
            return null;
        }

        if (ReadScannable(file, baseDir, warnings) is not { } text)
        {
            return new PlanWrites(null, null);
        }

        var lines = Lines(text).Select(l => l.Trim()).ToList();
        var rows = lines
            .Where((l, i) => l.StartsWith('|') && !TableSeparatorRegex().IsMatch(l) && !(i + 1 < lines.Count && TableSeparatorRegex().IsMatch(lines[i + 1])))
            .ToList();
        var open = rows.Count(r =>
        {
            // Split on the row's leading `|`, so cells[0] is empty; the last cell is empty when the row ends in a `|`.
            var cells = CellRegex().Split(r);
            var cleanup = (cells[^1].Length == 0 ? cells[^2] : cells[^1]).Trim(' ', '`', '.');
            return !cleanup.Equals("none", StringComparison.OrdinalIgnoreCase) && !cleanup.StartsWith("done", StringComparison.OrdinalIgnoreCase);
        });

        // Only a table whose header has an Authority cell is checked, so older journals and other tables read as before.
        var where = Display(file, baseDir);
        var authority = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var cells = CellRegex().Split(lines[i]);
            if (!lines[i].StartsWith('|'))
            {
                authority = -1;
            }
            else if (i + 1 < lines.Count && TableSeparatorRegex().IsMatch(lines[i + 1]))
            {
                authority = Array.FindIndex(cells, c => c.Trim().Equals("Authority", StringComparison.OrdinalIgnoreCase));
            }
            else if (authority > 0 && !TableSeparatorRegex().IsMatch(lines[i]) && (authority >= cells.Length || cells[authority].Trim(' ', '`').Length == 0))
            {
                warnings.Add($"write '{cells[1].Trim()}' has no Authority ({where}:{i + 1})");
            }
        }

        return new PlanWrites(rows.Count, open);
    }

    // The skills log every sign-off and acceptance as a line under `## Log`; the reasons of a product answer may mention
    // either, so only Log lines are read. The marker is the agent's own claim: this catches honest marking, nothing more.
    private static List<string> AgentAnswers(string folder, string baseDir, ICollection<string> warnings)
    {
        var found = new List<string>();
        if (ReadDecisions(folder, baseDir, warnings) is not { } text)
        {
            return found;
        }

        var where = Display(System.IO.Path.Combine(folder, "decisions.md"), baseDir);
        foreach (var (start, item) in LogItems(text).Where(i => AgentAnswerRegex().IsMatch(i.Item)))
        {
            if (SignOffRegex().IsMatch(item))
            {
                found.Add($"sign-off answered by an agent ({where}:{start}): only a person signs off a plan");
            }
            else if (AcceptanceRegex().IsMatch(item))
            {
                found.Add($"acceptance answered by an agent ({where}:{start}): only a person accepts a High finding or a security gap");
            }
        }

        return found;
    }

    /// <summary>The text of decisions.md, or null when there is none or it is a link, binary or over 1 MB (with a warning).</summary>
    internal static string? ReadDecisions(string folder, string baseDir, ICollection<string> warnings)
    {
        var file = System.IO.Path.Combine(folder, "decisions.md");
        return File.Exists(file) ? ReadScannable(file, baseDir, warnings) : null;
    }

    // The Log runs from `## Log` to the next `## ` heading. An item is a `- ` line and the non-blank lines that continue it;
    // Line is the number of its first line (1-based).
    private static IEnumerable<(int Line, string Item)> LogItems(string text)
    {
        var inLog = false;
        var (start, item) = (0, "");
        var lines = Lines(text).ToList();
        for (var i = 0; i <= lines.Count; i++)
        {
            var line = i < lines.Count ? lines[i] : "";
            var heading = line.StartsWith("## ", StringComparison.Ordinal);
            if (heading || line.TrimStart().StartsWith("- ", StringComparison.Ordinal) || line.Trim().Length == 0)
            {
                if (item.Length > 0)
                {
                    yield return (start, item);
                }

                (start, item) = inLog && !heading && line.Trim().Length > 0 ? (i + 1, line) : (0, "");
                inLog = heading ? line.Trim().Equals("## Log", StringComparison.OrdinalIgnoreCase) : inLog;
            }
            else if (item.Length > 0)
            {
                item += " " + line.Trim();
            }
        }
    }

    private static readonly string[] ReportFiles = ["review.md", "security-solution.md", "verify.md"];

    private static readonly string[] ReportStates = ["ready", "blocked", "failed", "dropped"];

    // State, plan-hash, input and solution-hash come from a report's first six lines (review.md's plan-hash, as before, from the first such line anywhere); deploy-hash from the first seven; settings-hash from the first eight.
    // In plan status a stale or unknown-state report only warns and changes no plan's status: the report is data. The deploy routes read the two solution reports through Reviews.
    internal static List<PlanReportFile> ReadReports(string folder, string baseDir, string? bodyHash, ICollection<string> warnings)
    {
        var reports = new List<PlanReportFile>();
        foreach (var name in ReportFiles)
        {
            var file = System.IO.Path.Combine(folder, name);
            if (!File.Exists(file))
            {
                continue;
            }

            if (ReadScannable(file, baseDir, warnings) is not { } text)
            {
                reports.Add(name == "review.md" ? new PlanReportFile(name, null, null) : new PlanReportFile(name, null, null, null, UnknownHash, DeployHash: UnknownHash, SettingsHash: UnknownHash));
                continue;
            }

            var eight = Lines(text).Take(8).Select(l => l.Trim()).ToList();
            var seven = eight.Take(7).ToList();
            var head = seven.Take(6).ToList();
            var state = HeadValue(head, "state:");
            bool? stale = null;
            if (bodyHash is not null && name == "review.md")
            {
                var line = Lines(text).FirstOrDefault(l => l.StartsWith("plan-hash:", StringComparison.Ordinal));
                if (line is null)
                {
                    warnings.Add("review.md has no plan-hash line");
                }
                else
                {
                    stale = line["plan-hash:".Length..].Trim() != bodyHash;
                    if (stale == true)
                    {
                        warnings.Add("review.md was written for a different version of the plan (stale review)");
                    }
                }
            }
            else if (bodyHash is not null && HeadValue(head, "plan-hash:") is { } hash)
            {
                stale = hash != bodyHash;
                if (stale == true)
                {
                    warnings.Add($"{name} was written for a different version of the plan (stale report)");
                }
            }

            if (state is not null && !ReportStates.Contains(state))
            {
                warnings.Add($"{name} has an unknown state '{state}' (expected {string.Join(", ", ReportStates[..^1])} or {ReportStates[^1]})");
            }

            string? input = null;
            string? solutionHash = null;
            string? deployHash = null;
            string? settingsHash = null;
            if (name != "review.md")
            {
                solutionHash = Sha256Value(HeadValue(head, "solution-hash:"));
                deployHash = Sha256Value(HeadValue(seven, "deploy-hash:"));
                settingsHash = HeadValue(eight, "settings-hash:") switch { null => null, "none" => "none", var hex => Sha256Value(hex) };
                if (HeadValue(head, "input:") is { } value)
                {
                    input = IsLocator(value) ? value.TrimEnd('/') : null;
                    if (input is null)
                    {
                        warnings.Add($"{name} has an input: line that is not a relative path");
                    }
                }
            }

            reports.Add(new PlanReportFile(name, state, stale, input, solutionHash, DeployHash: deployHash, OpenHigh: OpenHighs(text), SettingsHash: settingsHash));
        }

        return reports;
    }

    // The first words of the `- Resolution:` lines under docs/plans that close a finding (M114 Q4); any other wording leaves it open.
    internal static readonly string[] ClosingWords = ["fixed", "resolved", "answered", "accepted", "closed", "withdrawn", "kept", "done"];

    // The findings (#### headings) under a `### High` heading, outside fenced blocks, whose first `- Resolution:` line doesn't start with a closing word.
    internal static int OpenHighs(string text)
    {
        var (open, high, finding) = (0, false, false);
        (char Char, int Length)? fence = null;
        bool? closed = null; // what the current finding's first Resolution line says; null until one is read
        foreach (var raw in Lines(text))
        {
            // CommonMark §2.2 and §4.4: a tab advances to the next multiple of 4 columns; 4 or more columns of indent is
            // indented code (or content inside a fence), never a fence, heading or Resolution line.
            var (cols, idx) = (0, 0);
            for (; idx < raw.Length && raw[idx] is ' ' or '\t'; idx++)
            {
                cols += raw[idx] == '\t' ? 4 - (cols % 4) : 1;
            }

            if (cols >= 4)
            {
                continue;
            }

            var line = raw[idx..].TrimEnd();

            // CommonMark fences: a run of 3 or more ` or ~ opens one (a ` run only with no ` after it, else it's a code span);
            // only a run of the same character, at least as long, with nothing after it, closes it.
            var c = line.Length > 0 ? line[0] : '\0';
            var run = line.Length - line.TrimStart(c).Length;
            if (fence is { } f)
            {
                fence = c == f.Char && run >= f.Length && run == line.Length ? null : fence;
            }
            else if (c is '`' or '~' && run >= 3 && (c == '~' || !line[run..].Contains('`')))
            {
                fence = (c, run);
            }
            else if (HeadingRegex().Match(line) is { Success: true } heading)
            {
                open += finding && closed != true ? 1 : 0;
                var level = heading.Groups[1].Length;
                var entry = level == 4;
                high = entry ? high : level == 3 && heading.Groups[2].Value.Equals("High", StringComparison.OrdinalIgnoreCase);
                (finding, closed) = (high && entry, null);
            }
            else if (finding && closed is null && line.StartsWith("- Resolution:", StringComparison.Ordinal))
            {
                var word = line["- Resolution:".Length..].Trim().Split(' ')[0].ToLowerInvariant().TrimEnd('.', ',', ':', ';', ')');
                closed = ClosingWords.Contains(word);
            }
        }

        return open + (finding && closed != true ? 1 : 0);
    }

    private const string UnknownHash = "unknown";

    private static string Sha256Value(string? value) =>
        value is { Length: 64 } h && h.All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')) ? h : UnknownHash;

    // A relative path with / between names, as the roles write it: no drive, no backslash, no leading /, no empty, . or .. segment.
    private static bool IsLocator(string value)
    {
        var path = value.EndsWith('/') ? value[..^1] : value;
        return path.Length is >= 1 and <= 260
            && !path.StartsWith('/')
            && !path.Any(c => char.IsControl(c) || c is ':' or '\\')
            && path.Split('/').All(s => s.Length > 0 && s is not ("." or ".."));
    }

    private static string? HeadValue(List<string> head, string key) =>
        head.FirstOrDefault(l => l.StartsWith(key, StringComparison.Ordinal))?[key.Length..].Trim();

    // The name is echoed (and put in a path) only when it is a plain word.
    private static IEnumerable<string> SupersedesProblems(string name, string folder, string baseDir)
    {
        var previous = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(folder)!, name);
        if (string.Equals(System.IO.Path.GetFullPath(previous), folder, OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
        {
            yield return "supersedes names the plan itself";
        }
        else if (!File.Exists(System.IO.Path.Combine(previous, "plan.md")))
        {
            // The header parser only accepts plain folder names, so echoing it is safe.
            yield return $"supersedes '{name}' but {Display(System.IO.Path.Combine(previous, "plan.md"), baseDir)} does not exist";
        }
    }

    /// <summary>The review-state problems that block a sign-off (and fail the check once signed off).</summary>
    internal static IEnumerable<string> ReviewProblems(string review, string reviewFile)
    {
        if (review is "pending" or "none")
        {
            yield return $"review is {review}: run powerops-review-plan, or set review: skipped before signing off";
        }
        else if (review == "done" && !File.Exists(reviewFile))
        {
            yield return "review: done but review.md is missing";
        }
    }

    /// <summary>The text of a plan.md (also read by sign-off). A link is refused: it can point outside the folder, or at a device.</summary>
    /// <exception cref="InvalidDataException">The file is a link or over 1 MB; the message starts with the path.</exception>
    public static string ReadPlan(string planFile)
    {
        RefuseLink(planFile);
        return BoundedRead.ReadAllText(planFile, MaxFileBytes);
    }

    /// <summary>The text of a file in a plan folder, or null with a warning when it is a link, binary or over 1 MB.</summary>
    private static string? ReadScannable(string file, string baseDir, ICollection<string> warnings)
    {
        string? skipped = null;
        string? text = null;
        if (new FileInfo(file).LinkTarget is not null)
        {
            skipped = "a symbolic link";
        }
        else
        {
            try
            {
                // Decoded by byte order mark first (UTF-16 text is full of NULs); a NUL left in the text means a binary file.
                text = BoundedRead.ReadAllText(file, MaxFileBytes);
                if (text.AsSpan(0, Math.Min(text.Length, 8192)).Contains('\0'))
                {
                    skipped = "a binary file";
                }
            }
            catch (InvalidDataException)
            {
                skipped = "larger than 1 MB";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skipped = "could not be read";
            }
        }

        if (skipped is not null)
        {
            var warning = $"{Display(file, baseDir)}: {skipped}, not read";
            if (!warnings.Contains(warning))
            {
                warnings.Add(warning);
            }

            return null;
        }

        return text;
    }

    private static IEnumerable<string> Lines(string text)
    {
        using var reader = new StringReader(text);
        while (reader.ReadLine() is { } line)
        {
            yield return line;
        }
    }

    /// <summary>One violation per line per kind; the matched text is never included. Links are not followed; a binary file or one over 1 MB adds a warning to <paramref name="warnings"/> and is not scanned.</summary>
    internal static IEnumerable<string> ScanTenantData(string folder, string baseDir, ICollection<string> warnings)
    {
        var files = Directory.EnumerateFiles(folder, "*", NoLinks).Order(StringComparer.Ordinal);
        foreach (var file in files)
        {
            if (ReadScannable(file, baseDir, warnings) is not { } text)
            {
                continue;
            }

            var lines = Lines(text).ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].Contains(AllowMarker, StringComparison.Ordinal))
                {
                    continue;
                }

                foreach (var (kind, regex) in new[] { ("URL", UrlRegex()), ("GUID", GuidRegex()), ("email", EmailRegex()), ("personal environment name", PersonalEnvironmentRegex()) })
                {
                    if (regex.IsMatch(lines[i]))
                    {
                        yield return $"{Display(file, baseDir)}:{i + 1}: looks like a {kind}; remove it, or add {AllowMarker} to the line";
                    }
                }
            }
        }
    }

    internal static string? RedactedEnvironment(string value) => !PersonalEnvironmentRegex().IsMatch(value) ? null :
        value.StartsWith("environment:", StringComparison.Ordinal) ? "environment: [redacted environment]" : "[redacted environment]";

    internal static string Redact(string value) => RedactedEnvironment(value) ??
        EmailRegex().Replace(GuidRegex().Replace(Output.Redaction.Text(value), m => PlanAuthoring.GuidToken(m.Value)), "[redacted email]");

    private const string PrototypePath = "mockups/prototype.html";
    private const string MapPath = "mockups/prototype.map.md";
    private const string JudgePath = "mockups/prototype.judge.md";

    // 160 KB (owner decision 5): a sketch is a real screen with inline SVG icons and charts; the passed samples take 62 to 118 KB.
    internal const int MaxPrototypeBytes = 163_840;

    // 60 KB: an option is one lead frame (row 14), not the whole file.
    internal const int MaxOptionBytes = 61_440;

    // Three, so the person compares design directions and doesn't approve the only one shown.
    internal const int MinOptions = 3;

    /// <summary>The warning a self-judged sketch gives in plan status and at sign-off.</summary>
    internal const string SelfJudgedWarning = $"{JudgePath}: self-judged (the author judged its own sketch): only a person may approve it";

    private static readonly string[] BannedTags = ["script", "link", "meta", "base", "iframe", "frame", "object", "embed", "img", "picture", "form", "video", "audio", "source"];

    // Decisions Q4: what could load, link or rewrite another element from inside an svg.
    private static readonly string[] SvgBannedTags = ["script", "foreignObject", "image", "a", "style", "animate", "set", "animateMotion", "animateTransform"];
    private static readonly string[] VoidTags = ["area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr"];
    private static readonly string[] FrameSizes = ["desktop", "phone", "browser", "report"];
    private static readonly string[] BannedCss = ["url(", "@import", "@font-face", "image-set(", "expression("];
    private static readonly string[] PrototypeStates = ["empty", "loading", "error", "failed-save"];

    /// <summary>The prototype gate (M70, Goal lines 1 and 2; M97 row 13). Nothing is checked when the plan's Screens names nothing. <paramref name="decisions"/> is the text of decisions.md, or null. The file checks are text checks after comments are removed: they catch the honest mistake, and the file is never rendered. A problem names its rule and line, never the matched text.</summary>
    internal static PrototypeCheck PrototypeProblems(string folder, PlanDocument plan, string? decisions)
    {
        if (ScreensText(plan) is not { } screens)
        {
            return new PrototypeCheck([], [], [], false);
        }

        // The last prototype: item under ## Log decides.
        var items = LogItems(decisions ?? "").Where(i => PrototypeItemRegex().IsMatch(i.Item)).ToList();
        var warnings = new List<string>();
        var (valid, approved, marked, below) = (false, false, false, false);
        string? at = null;
        var picked = "";
        if (items.Count > 0)
        {
            var (line, item) = items[^1];
            at = $":{line}";
            var rest = PrototypeItemRegex().Match(item).Groups[1].Value.Trim();
            marked = PersonMarkRegex().IsMatch(rest);
            if (ApprovedRegex().IsMatch(rest))
            {
                valid = approved = true;
                below = BelowBaselineRegex().IsMatch(rest);
                picked = PickedRegex().Match(rest).Groups[1].Value;
                if (!marked)
                {
                    warnings.Add($"prototype approval is not marked (answered by: person) (decisions.md:{line}): an agent picks the sketch only when the person's brief lets it choose");
                }
            }
            else
            {
                valid = marked && SkippedRegex().Match(rest) is { Success: true } skip && skip.Groups[1].Value.Trim().Length > 0;
            }
        }

        string[] lineProblems = valid ? [] : [$"decisions.md{at}: no valid prototype line under ## Log although Screens names something: log `prototype: approved {PrototypePath} (<why>) (answered by: person)`, `prototype: approved {PrototypePath} (option <letter>: <why>)`, or `prototype: skipped (<reason>) (answered by: person)`"];
        var file = PrototypeFileProblems(folder, screens, approved, marked && below, marked, $"decisions.md{at}", picked, warnings);
        return new PrototypeCheck(lineProblems, file, warnings, approved);
    }

    // The text of the Screens section, or null when it names nothing: no heading, an empty body, or a first non-blank line starting with "None".
    private static string? ScreensText(PlanDocument plan)
    {
        var body = new List<string>();
        var inside = false;
        foreach (var raw in plan.Lines.Skip(plan.Close + 1))
        {
            var line = raw.TrimEnd('\r', '\n');
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inside = line.Trim().Equals("## Screens", StringComparison.OrdinalIgnoreCase);
            }
            else if (inside)
            {
                body.Add(line);
            }
        }

        var first = body.Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
        return first is null || first.StartsWith("None", StringComparison.OrdinalIgnoreCase) ? null : string.Join('\n', body);
    }

    private static List<string> PrototypeFileProblems(string folder, string screens, bool approved, bool passedBelow, bool marked, string logLine, string picked, List<string> warnings)
    {
        var problems = new List<string>();
        var mockups = System.IO.Path.Combine(folder, "mockups");
        if (!Directory.Exists(mockups))
        {
            if (approved)
            {
                problems.Add($"{PrototypePath}: not found although the log says approved");
            }

            return problems;
        }

        if (new DirectoryInfo(mockups).LinkTarget is not null)
        {
            problems.Add($"{PrototypePath}: the mockups folder is a symbolic link, not read");
            return problems;
        }

        if (File.Exists(System.IO.Path.Combine(mockups, "prototype.html")))
        {
            if (SketchProblems(folder, PrototypePath, screens, problems, option: false) is { } text)
            {
                JudgeProblems(folder, text, approved, passedBelow, marked, problems, warnings);
            }
        }
        else if (approved)
        {
            problems.Add($"{PrototypePath}: not found although the log says approved");
        }

        // The options the sketch was picked from (BUILD-PLAN decision 52): each is checked like the sketch, and an approval needs three that pass and differ.
        // M124 row 3: a person's pass needs no options; one it names must pass, as the record of the pick.
        var passing = new HashSet<string>(StringComparer.Ordinal);
        var pickedPasses = false;
        foreach (var option in Directory.EnumerateFiles(mockups, "option-*.html").Select(System.IO.Path.GetFileName).Order(StringComparer.Ordinal))
        {
            var before = problems.Count;
            if (SketchProblems(folder, $"mockups/{option}", screens, problems, option: true) is { } text && problems.Count == before)
            {
                passing.Add(text);
                pickedPasses |= picked.Length > 0 && string.Equals(option, $"option-{picked}.html", StringComparison.OrdinalIgnoreCase);
            }
        }

        if (approved && !marked && passing.Count < MinOptions)
        {
            problems.Add($"mockups/: {passing.Count} option files (option-*.html) pass the checks and differ; an approved sketch is picked from at least {MinOptions}");
        }
        else if (approved && (!marked || picked.Length > 0) && !pickedPasses)
        {
            // The record of the pick: which option, so the ones not chosen can be told apart later.
            problems.Add($"{logLine}: the approved line names no option that passes the checks: write `prototype: approved {PrototypePath} (option <letter>: <why>)`");
        }

        return problems;
    }

    // Row 13 (i), decisions Q7 and Q11: the judge file's last judge:, sketch-hash: and verdict: lines. The hash binds the verdict to the file; it proves nothing about how the judge reached it.
    private static void JudgeProblems(string folder, string sketch, bool approved, bool passedBelow, bool marked, List<string> problems, List<string> warnings)
    {
        var file = System.IO.Path.Combine(folder, "mockups", "prototype.judge.md");
        var exists = File.Exists(file);
        var lines = exists && ReadScannable(file, folder, new List<string>()) is { } judge ? Lines(judge).Select(l => l.Trim()).ToList() : [];
        string? Last(string key) => lines.LastOrDefault(l => l.StartsWith(key, StringComparison.Ordinal))?[key.Length..].Trim();
        var (who, hash, verdict) = (Last("judge:"), Last("sketch-hash:"), Last("verdict:"));
        const string NotAtBaseline = $"{JudgePath}: the verdict is not at baseline: only a person passes it, logged with (below baseline: <why>) and (answered by: person) on the prototype line";
        if (who is not ("fresh context" or "self-judged") || verdict is not ("at baseline" or "not at baseline") || !string.Equals(hash, SketchHash(sketch), StringComparison.OrdinalIgnoreCase))
        {
            // M124 row 3: a person's pass needs no verdict, but a not-at-baseline one stands, stale or not, until a new round says at baseline; with no line yet or a skip, only a judge file that exists asks for one.
            if (approved && marked)
            {
                if (verdict == "not at baseline" && !passedBelow)
                {
                    problems.Add(NotAtBaseline);
                }
            }
            else if (approved || exists)
            {
                problems.Add($"{JudgePath}: no current judge verdict: have powerops-review-sketch judge {PrototypePath} again (its verdict counts for the sketch-hash it names)");
            }

            return;
        }

        if (verdict == "not at baseline" && !(approved && passedBelow))
        {
            problems.Add(NotAtBaseline);
        }

        if (who == "self-judged")
        {
            warnings.Add(SelfJudgedWarning);
            if (approved && !marked)
            {
                problems.Add($"{JudgePath}: self-judged, so the approval must end (answered by: person)");
            }
        }
    }

    /// <summary>The SHA-256 (lowercase hex) of a sketch's text with CRLF made LF, as the plan body hash is, so a Windows checkout keeps it.</summary>
    internal static string SketchHash(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal))));

    // One element of a sketch: Parent is the index of the element it sits in, or -1.
    private sealed record Element(string Name, int Line, int Parent, string[] Classes, bool Lead, string? Screen, string? State, string? For);

    // The checks of one sketch file, added to problems; the file's text, or null when it could not be read. An option is one lead frame (row 14); the prototype has its states, map and judge.
    private static string? SketchProblems(string folder, string path, string screens, List<string> problems, bool option)
    {
        var file = System.IO.Path.Combine(folder, path);

        // A link, a binary file or one over 1 MB is a problem, not a pass.
        var skipped = new List<string>();
        if (ReadScannable(file, folder, skipped) is not { } text)
        {
            problems.Add(skipped[0]);
            return null;
        }

        void Add(int line, string rule)
        {
            var problem = $"{path}:{line}: {rule}";
            if (!problems.Contains(problem))
            {
                problems.Add(problem);
            }
        }

        var max = option ? MaxOptionBytes : MaxPrototypeBytes;
        if (new FileInfo(file).Length > max)
        {
            Add(1, $"larger than {max} bytes");
        }

        if (CommentRegex().Match(text) is not { Success: true } first || !RouteRegex().IsMatch(first.Value))
        {
            Add(1, "no route: line in the first comment");
        }

        // Comments become blanks of the same shape, so line numbers hold; so does the text of each style element for the tag scan (decisions Q3).
        static string Blank(string s) => BlankRegex().Replace(s, " ");
        var html = CommentRegex().Replace(text, m => Blank(m.Value));
        var markup = StyleRegex().Replace(html, m =>
        {
            var css = m.Groups[1];
            var at = css.Index - m.Index;
            return m.Value[..at] + Blank(css.Value) + m.Value[(at + css.Length)..];
        });
        int LineAt(int index) => 1 + html.AsSpan(0, index).Count('\n');

        void CheckCss(string css, int line)
        {
            foreach (var banned in BannedCss.Where(b => css.Contains(b, StringComparison.OrdinalIgnoreCase)))
            {
                Add(line, $"CSS {banned} is not allowed");
            }
        }

        const string Token = "hex colour outside :root; use a token (var(--name))";
        foreach (Match m in StyleRegex().Matches(html))
        {
            CheckCss(m.Groups[1].Value, LineAt(m.Groups[1].Index));
            foreach (var index in HexOutsideRoot(m.Groups[1].Value))
            {
                Add(LineAt(m.Groups[1].Index + index), Token);
            }
        }

        // Decisions Q3: a light tag stack. Void elements and `/>` open nothing; an end tag closes back to its match, and one with no match is ignored.
        var elements = new List<Element>();
        var open = new List<int>();
        foreach (Match tag in TagRegex().Matches(markup))
        {
            var name = tag.Groups["tag"].Value.ToLowerInvariant();
            if (tag.Groups["end"].Success)
            {
                var match = open.FindLastIndex(i => elements[i].Name == name);
                if (match >= 0)
                {
                    open.RemoveRange(match, open.Count - match);
                }

                continue;
            }

            var attrs = tag.Groups["attrs"];
            var tagLine = LineAt(tag.Index);
            if (BannedTags.Contains(name) && !(name == "meta" && IsViewportMeta(attrs.Value)))
            {
                Add(tagLine, $"tag <{name}> is not allowed");
            }
            else if (open.Exists(i => elements[i].Name == "svg") && Array.Find(SvgBannedTags, b => b.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } svgBanned)
            {
                Add(tagLine, $"tag <{svgBanned}> is not allowed inside svg");
            }

            var (classes, lead, screen, state, forName) = (Array.Empty<string>(), false, (string?)null, (string?)null, (string?)null);
            foreach (Match a in AttributeRegex().Matches(attrs.Value))
            {
                var (key, value, line) = (a.Groups["name"].Value.ToLowerInvariant(), System.Net.WebUtility.HtmlDecode(a.Groups["value"].Value).Trim(), LineAt(attrs.Index + a.Index));
                if (key != "style" && value.Contains("url(", StringComparison.OrdinalIgnoreCase))
                {
                    Add(line, "attribute value url( is not allowed");
                }

                if (key is "src" or "srcset" or "action")
                {
                    Add(line, $"attribute {key} is not allowed");
                }
                else if (key.Length > 2 && key.StartsWith("on", StringComparison.Ordinal))
                {
                    Add(line, "event-handler attribute (on...) is not allowed");
                }
                else if (key is "href" or "xlink:href" && !value.StartsWith('#'))
                {
                    Add(line, $"{key} must start with #");
                }
                else if (key == "style")
                {
                    CheckCss(value, line);
                    if (HexRegex().IsMatch(value))
                    {
                        Add(line, Token);
                    }
                }
                else if (key == "class")
                {
                    classes = value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                }
                else if (key == "data-lead")
                {
                    lead = true;
                }
                else if (key == "data-screen")
                {
                    screen = value;
                }
                else if (key == "data-state")
                {
                    state = value.ToLowerInvariant();
                }
                else if (key == "data-for")
                {
                    forName = value;
                }
            }

            elements.Add(new Element(name, tagLine, open.Count > 0 ? open[^1] : -1, classes, lead, screen, state, forName));
            if (!VoidTags.Contains(name) && !attrs.Value.TrimEnd().EndsWith('/'))
            {
                open.Add(elements.Count - 1);
            }
        }

        // "Sketch" must show in the body text: outside comments (already blank), <style> and tags.
        if (!SketchRegex().IsMatch(TagRegex().Replace(StyleRegex().Replace(html, " "), " ")))
        {
            Add(1, "the word \"Sketch\" is missing from the body text");
        }

        var screenElements = elements.Select((e, i) => (Element: e, Index: i)).Where(x => x.Element.Screen is not null).ToList();
        var names = screenElements.Select(x => x.Element).DistinctBy(e => e.Screen, StringComparer.OrdinalIgnoreCase).ToList();
        if (option && screenElements.Count != 1)
        {
            Add(1, $"{screenElements.Count} data-screen attributes; an option holds exactly 1");
        }
        else if (!option && names.Count is < 1 or > 8)
        {
            Add(1, $"{names.Count} distinct data-screen names; need 1 to 8");
        }

        foreach (var (e, _) in screenElements.Where(x => !IsPhrase(x.Element.Screen!, screens)))
        {
            Add(e.Line, "data-screen value is not a phrase of the Screens text");
        }

        // Row 13 (d), decisions Q12: the frame is the data-screen element when its class holds frame, else its parent.
        bool Inside(int i, int frame)
        {
            for (var p = elements[i].Parent; p >= 0; p = elements[p].Parent)
            {
                if (p == frame)
                {
                    return true;
                }
            }

            return false;
        }

        var frames = new SortedSet<int>();
        foreach (var (e, i) in screenElements)
        {
            var frame = e.Classes.Contains("frame") ? i : e.Parent;
            if (frame >= 0 && elements[frame].Classes.Contains("frame") && elements[frame].Classes.Intersect(FrameSizes).Any())
            {
                frames.Add(frame);
            }
            else
            {
                Add(e.Line, "data-screen has no frame: give it, or its parent element, the class frame and one of desktop, phone, browser or report");
            }
        }

        foreach (var frame in frames)
        {
            var leads = Enumerable.Range(0, elements.Count).Count(i => elements[i].Lead && Inside(i, frame));
            if (leads != 1)
            {
                Add(elements[frame].Line, $"the frame holds {leads} elements with data-lead; it needs exactly 1");
            }

            // Row 13 (k): the kit's filled button is class btn with primary.
            foreach (var extra in Enumerable.Range(0, elements.Count).Where(i => elements[i].Classes.Contains("btn") && elements[i].Classes.Contains("primary") && Inside(i, frame)).Skip(1))
            {
                Add(elements[extra].Line, "more than one filled primary button (class btn primary) in the frame");
            }
        }

        // Row 13 (f): each state names its screen by data-for; each screen name of the prototype has the four.
        var stateElements = elements.Where(e => e.State is not null).ToList();
        foreach (var e in stateElements)
        {
            if (option)
            {
                Add(e.Line, "data-state is not allowed in an option");
            }
            else if (!names.Exists(n => string.Equals(n.Screen, e.For, StringComparison.OrdinalIgnoreCase)))
            {
                Add(e.Line, "data-state has no data-for naming a data-screen of the file");
            }
        }

        if (!option)
        {
            foreach (var n in names)
            {
                var have = stateElements.Where(e => string.Equals(e.For, n.Screen, StringComparison.OrdinalIgnoreCase)).Select(e => e.State!);
                if (PrototypeStates.Except(have).ToList() is { Count: > 0 } missing)
                {
                    Add(n.Line, $"data-screen has no data-state {string.Join(", ", missing)} with data-for naming it");
                }
            }

            MapProblems(folder, names, problems, Add);
        }

        return text;
    }

    // Row 13 (h): the map beside the prototype names every screen as a phrase; nothing else in it is read.
    private static void MapProblems(string folder, List<Element> names, List<string> problems, Action<int, string> add)
    {
        var file = System.IO.Path.Combine(folder, "mockups", "prototype.map.md");
        var skipped = new List<string>();
        if (!File.Exists(file))
        {
            problems.Add($"{MapPath}: not found; it names each screen's parts beside the sketch");
        }
        else if (ReadScannable(file, folder, skipped) is not { } map)
        {
            problems.Add(skipped[0]);
        }
        else if (map.Trim().Length == 0)
        {
            problems.Add($"{MapPath}: is empty");
        }
        else
        {
            // An empty name already fails the Screens rule.
            foreach (var n in names.Where(n => n.Screen!.Length > 0 && !IsPhrase(n.Screen, map)))
            {
                add(n.Line, $"data-screen value is not a phrase of {MapPath}");
            }
        }
    }

    // The name as whole words of the text, in any case, with any whitespace between them.
    private static bool IsPhrase(string name, string text)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
        var phrase = $@"(?<![\p{{L}}\p{{N}}]){string.Join(@"\s+", words)}(?![\p{{L}}\p{{N}}])";
        return name.Length > 0 && Regex.IsMatch(text, phrase, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    // Row 13 (j), decisions Q5: the index of each hex colour in a declaration of a rule that is not :root (nor inside one); selectors, at-rule preludes and comments never count.
    private static IEnumerable<int> HexOutsideRoot(string css)
    {
        var text = CssCommentRegex().Replace(css, m => BlankRegex().Replace(m.Value, " "));
        var declaration = new bool[text.Length];
        var preludes = new List<string>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '{')
            {
                preludes.Add(text[start..i].Trim());
                start = i + 1;
            }
            else if (text[i] is '}' or ';')
            {
                if (text[i] == '}' && preludes.Count > 0)
                {
                    preludes.RemoveAt(preludes.Count - 1);
                }

                start = i + 1;
            }

            declaration[i] = preludes.Count > 0 && !preludes[^1].StartsWith('@') && !preludes.Exists(p => p.Equals(":root", StringComparison.OrdinalIgnoreCase));
        }

        return HexRegex().Matches(text).Where(m => declaration[m.Index]).Select(m => m.Index);
    }

    // Decision 60: the one allowed meta is exactly name="viewport" (decoded, any case) and one content, with only HTML whitespace or / left over.
    private static bool IsViewportMeta(string attrs)
    {
        var found = AttributeRegex().Matches(attrs);
        var keys = found.Select(a => a.Groups["name"].Value.ToLowerInvariant()).ToList();
        if (keys.Count != 2 || !keys.Contains("name") || !keys.Contains("content"))
        {
            return false;
        }

        var (nameValue, contentValue) = (found[keys.IndexOf("name")].Groups["value"], found[keys.IndexOf("content")].Groups["value"]);
        return nameValue.Success && contentValue.Success
            && string.Equals(System.Net.WebUtility.HtmlDecode(nameValue.Value), "viewport", StringComparison.OrdinalIgnoreCase)
            && AttributeRegex().Replace(attrs, "").All(c => c is ' ' or '\t' or '\n' or '\f' or '\r' or '/');
    }

    // Everything between <!-- and --> (an unclosed comment runs to the end, as in a browser).
    [GeneratedRegex(@"<!--.*?(?:-->|\z)", RegexOptions.Singleline)]
    private static partial Regex CommentRegex();

    [GeneratedRegex(@"[^\n]")]
    private static partial Regex BlankRegex();

    // A Markdown ATX heading of level 2 to 4 (the line is trimmed): spaces or tabs after the #s, an optional closing run of #s; group 2 is its text.
    [GeneratedRegex(@"^(#{2,4})(?:[ \t]+(.*?))??(?:[ \t]+#+)?[ \t]*$")]
    private static partial Regex HeadingRegex();

    [GeneratedRegex(@"(?:^|<!--)[ \t]*route:", RegexOptions.Multiline)]
    private static partial Regex RouteRegex();

    // A start or end tag, whitespace allowed after the < and the /, quoted values may hold a >.
    [GeneratedRegex(@"<\s*(?<end>/\s*)?(?<tag>[A-Za-z][A-Za-z0-9-]*)(?<attrs>(?:[^>""']|""[^""]*""|'[^']*')*)>?")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"(?<name>[^\s""'<>/=]+)(?:\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)'|(?<value>[^\s""'>]+)))?")]
    private static partial Regex AttributeRegex();

    [GeneratedRegex(@"<\s*style\b[^>]*>(.*?)(?:<\s*/\s*style\s*>|\z)", RegexOptions.Singleline | RegexOptions.IgnoreCase)]
    private static partial Regex StyleRegex();

    [GeneratedRegex(@"/\*.*?(?:\*/|\z)", RegexOptions.Singleline)]
    private static partial Regex CssCommentRegex();

    // A CSS hex colour: 3, 4, 6 or 8 hex digits after a #, not part of a longer name.
    [GeneratedRegex(@"(?<![\w#-])#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3,4})(?![\w-])")]
    private static partial Regex HexRegex();

    [GeneratedRegex(@"\(below baseline:\s*[^)\s][^)]*\)", RegexOptions.IgnoreCase)]
    private static partial Regex BelowBaselineRegex();

    [GeneratedRegex(@"\bsketch\b", RegexOptions.IgnoreCase)]
    private static partial Regex SketchRegex();

    [GeneratedRegex(@"^\s*-\s*prototype:(.*)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex PrototypeItemRegex();

    // "(option b: fewest steps)" names mockups/option-b.html.
    [GeneratedRegex(@"\(option\s+([A-Za-z0-9]+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex PickedRegex();

    [GeneratedRegex(@"^approved\s+mockups/prototype\.html(?:\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ApprovedRegex();

    // The reason is the first parenthesised text; a quote of the answer may sit between it and the mark.
    [GeneratedRegex(@"^skipped\s*\((.*?)\).*\(answered by:\s*person\)\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex SkippedRegex();

    [GeneratedRegex(@"\(answered by:\s*person\)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PersonMarkRegex();

    /// <summary>Relative to <paramref name="baseDir"/> when underneath it, otherwise the full path; forward slashes.</summary>
    public static string Display(string path, string baseDir)
    {
        var rel = System.IO.Path.GetRelativePath(baseDir, path);
        var under = !System.IO.Path.IsPathRooted(rel) && rel != ".." && !rel.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);
        return (under ? rel : path).Replace('\\', '/');
    }

    [GeneratedRegex(@"^\|[\s|:-]*-[\s|:-]*$")]
    private static partial Regex TableSeparatorRegex();

    // A cell boundary is a `|` that no backslash escapes.
    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex CellRegex();

    [GeneratedRegex(@"answered by:\s*agent\b", RegexOptions.IgnoreCase)]
    private static partial Regex AgentAnswerRegex();

    [GeneratedRegex(@"\bsign(?:ed|s|ing)?[- ]?off\b", RegexOptions.IgnoreCase)]
    private static partial Regex SignOffRegex();

    [GeneratedRegex(@"\baccept(?:s|ed|ing|ance)?\b", RegexOptions.IgnoreCase)]
    private static partial Regex AcceptanceRegex();

    [GeneratedRegex("https?://")]
    private static partial Regex UrlRegex();

    // The default name of a Developer environment is its owner's name plus 's Environment (Learn shows both casings, and a second one as 's (1) environment). Case-sensitive, so prose such as "the user's environment" stays quiet unless it is on an environment: line.
    // In prose, a lower-case word before 's is read as ordinary prose, so a name whose last word is lower case is caught only on an environment: line; a capitalised word before a UI label (Dev's Environment variables) still matches, and the allow marker is the way out.
    [GeneratedRegex(@"(?<!\b\p{Ll}[\p{L}\p{M}.-]*)['’]s(?: \(\d+\))? Environment\b|^\s*environment:.*['’]s(?: \(\d+\))? [Ee]nvironment\b")]
    private static partial Regex PersonalEnvironmentRegex();

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\b")]
    private static partial Regex GuidRegex();

    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex EmailRegex();
}