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

        var command = new Command("dlp", "Evaluate dated DLP policies offline against solution connectors and coverage limits (read-only).")
        {
            paths, policies, environment, format,
        };
        command.SetAction(parse => Execute(
            parse.GetValue(paths)!,
            parse.GetValue(policies),
            parse.GetValue(environment),
            parse.GetValue(format)!,
            output,
            new Redaction.Writer(error)));
        return command;
    }

    private static int Execute(string[] paths, string? policiesPath, string? envOption, string format, TextWriter output, TextWriter error)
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
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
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
        try
        {
            var found = paths.SelectMany(SolutionDiscovery.Find).ToList();
            if (found.Count == 0)
            {
                error.WriteLine($"error: no solutions found under {TextReport.Clean(string.Join(", ", paths.Select(p => $"\"{p}\"")))}. To check a YAML layout, point at the folder that holds solutions/.");
                return UsageError;
            }

            context = new LoadContext();
            loaded = AnalysisResult.LoadFound(found, Directory.GetCurrentDirectory(), context);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            return AnalyzeCommand.Fail(ex, error);
        }

        var evaluation = DlpEvaluator.Evaluate(snapshot, loaded, context.SkippedLinks);
        DlpReport.WriteNotes(context.SkippedLinks, error);
        InventoryReport.WriteNotes(error, InventoryReport.Build(loaded, showValues: false));

        if (format == "json")
        {
            DlpReport.WriteJson(output, evaluation);
        }
        else
        {
            DlpReport.WriteText(output, evaluation);
        }

        return evaluation.Result == "permitted" ? 0 : 1;
    }
}