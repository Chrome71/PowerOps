using System.CommandLine;
using System.Reflection;

using PowerOps.Core.Output;
using PowerOps.Core.Readers;

namespace PowerOps.Cli;

public static class AnalyzeCommand
{
    private const int UsageError = 2;
    private const int InternalError = 3;

    public static Command Create(TextWriter output, TextWriter error)
    {
        var paths = new Argument<string[]>("path")
        {
            Description = "Solution folders or zips to analyze; folders are searched recursively.",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => ["."],
        };
        var format = new Option<string>("--format") { Description = "Report format.", DefaultValueFactory = _ => "text" };
        format.AcceptOnlyFromAmong("text", "json", "sarif", "markdown");
        var outFile = new Option<string?>("--out") { Description = "Write the report to this file instead of stdout." };
        var failOn = new Option<string>("--fail-on") { Description = "Lowest severity that makes the exit code 1.", DefaultValueFactory = _ => "error" };
        failOn.AcceptOnlyFromAmong("error", "warning", "none");
        var baseline = new Option<string?>("--baseline") { Description = "Ignore findings listed in this baseline file (see 'powerops baseline')." };

        var showValues = new Option<bool>("--show-values") { Description = "Print the URLs in findings, notes and stderr; by default each is replaced with a placeholder." };
        // Declared, never read: redaction is the default, so only --show-values changes the output.
        var redact = new Option<bool>("--redact") { Description = "The default: replace URLs with a placeholder. Kept so scripts that pass it keep working." };

        var command = new Command("analyze", "Check unpacked or exported solutions for common problems (offline, read-only).")
        {
            paths, format, outFile, failOn, baseline, showValues, redact,
        };
        command.SetAction(parse => Execute(
            parse.GetValue(paths)!, parse.GetValue(format)!, parse.GetValue(outFile), parse.GetValue(failOn)!, parse.GetValue(baseline), !parse.GetValue(showValues), output, error));
        return command;
    }

    // Same value `--version` prints.
    internal static string ToolVersion() =>
        Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    private static int Execute(string[] paths, string format, string? outFile, string failOn, string? baselineFile, bool redact, TextWriter output, TextWriter error) =>
        Run(paths, baselineFile, outFile, redact ? new Redaction.Writer(error) : error, (found, inputs) =>
        {
            var result = redact ? Redaction.Apply(found) : found;
            if (result.UnmatchedBaseline > 0)
            {
                // A stale baseline must not look like a clean run.
                error.WriteLine($"note: {result.UnmatchedBaseline} baseline {(result.UnmatchedBaseline == 1 ? "entry" : "entries")} matched no finding (message wording or rule output may have changed)");
            }

            var report = new StringWriter();
            if (format == "json")
            {
                JsonReport.Write(result, report);
            }
            else if (format == "sarif")
            {
                SarifReport.Write(result, report, ToolVersion());
            }
            else if (format == "markdown")
            {
                // Capped for a comment or job summary; a file the user asked for keeps the whole report.
                MarkdownReport.Write(result, report, outFile is null ? MarkdownReport.Limit : int.MaxValue);
            }
            else
            {
                TextReport.Write(result, report);
            }

            if (outFile is null)
            {
                output.Write(report.ToString());
            }
            else
            {
                SafeWrite.WriteText(outFile, report.ToString(), inputs);
            }

            var failed = failOn switch
            {
                "error" => result.Errors > 0,
                "warning" => result.Errors + result.Warnings > 0,
                _ => false,
            };
            return failed ? 1 : 0;
        });

    // The files the user named (a zip among the paths, the baseline) and the files the scan found: zips and solution.yml files. A folder is not an input, so a report may be written into it.
    private static List<string> Inputs(string[] paths, string? baselineFile, IEnumerable<string> found) =>
        [.. paths.Where(File.Exists), .. baselineFile is null ? Array.Empty<string>() : [baselineFile], .. found.Where(File.Exists)];

    /// <summary>Shared by analyze and baseline: checks the paths, the baseline file and the output file (<paramref name="outFile"/>, null for stdout), analyzes, drops baselined findings, then hands the result to <paramref name="emit"/> (which returns the exit code). Maps failures to exit codes 2 and 3. <paramref name="emit"/> also gets the files a write must not replace: those named and those the scan found.</summary>
    internal static int Run(string[] paths, string? baselineFile, string? outFile, TextWriter error, Func<AnalysisResult, IReadOnlyList<string>, int> emit)
    {
        foreach (var p in paths)
        {
            if (!File.Exists(p) && !Directory.Exists(p))
            {
                error.WriteLine($"error: path not found: {TextReport.Clean(p)}");
                return UsageError;
            }
        }

        if (baselineFile is not null && !File.Exists(baselineFile))
        {
            error.WriteLine($"error: baseline file not found: {TextReport.Clean(baselineFile)}");
            return UsageError;
        }

        // Listed before the refusal, which must come before the work; the analysis below reuses the list.
        IReadOnlyList<string> found;
        var unreadable = new List<string>();
        try
        {
            found = [.. paths.SelectMany(p => SolutionDiscovery.Find(p, unreadable))];
        }
        catch (Exception ex)
        {
            return Fail(ex, error);
        }

        WriteUnreadable(unreadable, error);

        var inputs = Inputs(paths, baselineFile, found);
        if (outFile is not null && SafeWrite.Refusal(outFile, inputs) is { } refusal)
        {
            error.WriteLine($"error: {refusal.Text}");
            return UsageError;
        }

        Baseline? baseline = null;
        if (baselineFile is not null)
        {
            try
            {
                baseline = Baseline.Load(baselineFile);
            }
            catch (InvalidDataException ex)
            {
                error.WriteLine($"error: {TextReport.Clean(ex.Message)}");
                return UsageError;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error.WriteLine($"error: cannot read baseline {TextReport.Clean(baselineFile)}: {TextReport.Clean(ex.Message)}");
                return UsageError;
            }
        }

        try
        {
            var context = new LoadContext();
            var result = AnalysisResult.RunFound(found, Directory.GetCurrentDirectory(), context);
            if (result.Solutions.Count == 0)
            {
                error.WriteLine($"error: no solutions found under {string.Join(", ", paths.Select(p => $"\"{TextReport.Clean(p)}\""))}. To analyze a YAML layout, point at the folder that holds solutions/.");
                return UsageError;
            }

            TextReport.WriteNotes(context.SkippedLinks, error);
            TextReport.WriteNotChecked(result, error);
            return emit(baseline?.Apply(result) ?? result, inputs);
        }
        catch (Exception ex)
        {
            return Fail(ex, error);
        }
    }

    /// <summary>One note per folder the search could not list, so a solution in it is not silently missing.</summary>
    internal static void WriteUnreadable(IEnumerable<string> folders, TextWriter error)
    {
        foreach (var folder in folders)
        {
            error.WriteLine($"note: {TextReport.Clean(folder)}: a folder that could not be read, so no solution in it was found");
        }
    }

    internal static int Fail(Exception ex, TextWriter error)
    {
        error.WriteLine(Environment.GetEnvironmentVariable("POWEROPS_DEBUG") == "1" ? ex.ToString() : $"error: {TextReport.Clean(ex.Message)}");
        return InternalError;
    }
}