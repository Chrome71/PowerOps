using System.CommandLine;

using PowerOps.Core.Dlp;
using PowerOps.Core.Output;
using PowerOps.Core.Readers;

namespace PowerOps.Cli;

/// <summary><c>powerops dlp</c> (M128): offline evaluation of a dated DLP policy snapshot against discovered solutions.</summary>
public static class DlpCommand
{
    private const int UsageError = 2;
    private const int SnapshotOrLoadError = 3;

    public static Command Create(TextWriter output, TextWriter error)
    {
        var paths = new Argument<string[]>("path")
        {
            Description = "Solution folders or zips to evaluate; folders are searched recursively.",
            Arity = ArgumentArity.ZeroOrMore,
            DefaultValueFactory = _ => ["."],
        };
        var policies = new Option<string?>("--policies")
        {
            Description = "Closed-schema JSON snapshot file of data policies for the target environment.",
        };
        var environment = new Option<string?>("--environment")
        {
            Description = "Optional target environment id verified against the snapshot.",
        };
        var format = new Option<string>("--format")
        {
            Description = "Report format.",
            DefaultValueFactory = _ => "text",
        };
        format.AcceptOnlyFromAmong("text", "json");
        var outFile = new Option<string?>("--out") { Description = "Write the report to this file instead of stdout." };
        var failOn = new Option<string>("--fail-on")
        {
            Description = "Fail (exit 1) at or above this verdict: prohibited, or incomplete (default).",
            DefaultValueFactory = _ => "incomplete",
        };
        failOn.AcceptOnlyFromAmong("prohibited", "incomplete");

        var command = new Command("dlp", "Evaluate dated DLP policies offline against solution connectors and coverage limits (read-only).")
        {
            paths, policies, environment, format, outFile, failOn,
        };
        command.SetAction(parse => Execute(
            parse.GetValue(paths)!,
            parse.GetValue(policies),
            parse.GetValue(environment),
            parse.GetValue(format)!,
            parse.GetValue(outFile),
            parse.GetValue(failOn)!,
            output,
            new Redaction.Writer(error)));
        return command;
    }

    private static int Execute(string[] paths, string? policiesPath, string? envOption, string format, string? outFile, string failOn, TextWriter output, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(policiesPath))
        {
            error.WriteLine("error: --policies is required.");
            return UsageError;
        }

        if (Directory.Exists(policiesPath))
        {
            error.WriteLine($"error: --policies path is a folder: {TextReport.Clean(policiesPath)}");
            return UsageError;
        }

        if (!File.Exists(policiesPath))
        {
            error.WriteLine($"error: --policies file not found: {TextReport.Clean(policiesPath)}");
            return UsageError;
        }

        if (envOption is not null && string.IsNullOrWhiteSpace(envOption))
        {
            error.WriteLine("error: --environment cannot be empty.");
            return UsageError;
        }

        foreach (var p in paths)
        {
            if (!File.Exists(p) && !Directory.Exists(p))
            {
                error.WriteLine($"error: path not found: {TextReport.Clean(p)}");
                return UsageError;
            }
        }

        DlpSnapshot snapshot;
        try
        {
            snapshot = DlpSnapshot.Load(policiesPath);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            var safe = ex is InvalidDataException ? ex.Message : $"{policiesPath}: unreadable snapshot file.";
            error.WriteLine($"error: {TextReport.Clean(safe)}");
            return SnapshotOrLoadError;
        }

        if (envOption is not null && !string.Equals(envOption.Trim(), snapshot.Environment.Id.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error.WriteLine("error: --environment does not match the snapshot environment id.");
            return UsageError;
        }

        IReadOnlyList<LoadedSolution> loaded;
        LoadContext context;
        string[] inputs;
        try
        {
            var unreadable = new List<string>();
            var found = paths.SelectMany(p => SolutionDiscovery.Find(p, unreadable)).ToList();
            AnalyzeCommand.WriteUnreadable(unreadable, error);
            if (found.Count == 0)
            {
                error.WriteLine($"error: no solutions found under {TextReport.Clean(string.Join(", ", paths.Select(p => $"\"{p}\"")))}. To check a YAML layout, point at the folder that holds solutions/.");
                return UsageError;
            }

            // The snapshot, the zips named and the zips and solution.yml files found; refused before anything is loaded.
            inputs = [policiesPath, .. paths.Where(File.Exists), .. found.Where(File.Exists)];
            if (outFile is not null && SafeWrite.Refusal(outFile, inputs) is { } refusal)
            {
                error.WriteLine($"error: {refusal.Text}");
                return UsageError;
            }

            context = new LoadContext();
            loaded = AnalysisResult.LoadFound(found, Directory.GetCurrentDirectory(), context);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return AnalyzeCommand.Fail(ex, error);
        }

        var evaluation = DlpEvaluator.Evaluate(snapshot, loaded, context.SkippedLinks);
        DlpReport.WriteNotes(context.SkippedLinks, error);
        InventoryReport.WriteNotes(error, evaluation.Inventory);

        var report = new StringWriter();
        if (format == "json")
        {
            DlpReport.WriteJson(report, evaluation);
        }
        else
        {
            DlpReport.WriteText(report, evaluation);
        }

        if (outFile is null)
        {
            output.Write(report.ToString());
        }
        else
        {
            try
            {
                SafeWrite.WriteText(outFile, report.ToString(), inputs);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return AnalyzeCommand.Fail(ex, error);
            }
        }

        // The report keeps the verdict; --fail-on only decides whether incomplete fails the run.
        return evaluation.Result == "prohibited" || (evaluation.Result == "incomplete" && failOn == "incomplete") ? 1 : 0;
    }
}