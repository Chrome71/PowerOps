using System.CommandLine;

using PowerOps.Core.Output;
using PowerOps.Core.Plans;

namespace PowerOps.Cli;

public static class PlanCommand
{
    private const int UsageError = 2;
    private const int InternalError = 3;

    public static Command Create(TextWriter output, TextWriter error, Func<IReadOnlyList<string>, TimeSpan, PacResult> pac)
    {
        var command = new Command("plan", "Check and sign off planning documents in docs/plans/ (offline; only `plan facts` reads an environment, through pac).");
        command.Subcommands.Add(Init(output, error));
        command.Subcommands.Add(Log(output, error));
        command.Subcommands.Add(Status(output, error));
        command.Subcommands.Add(SignOff(output, error));
        command.Subcommands.Add(Facts(output, error, pac));
        return command;
    }

    private static int Print(SignOffResult result, TextWriter output, TextWriter error)
    {
        foreach (var line in result.Out) output.WriteLine(TextReport.Clean(line));
        foreach (var line in result.Err) error.WriteLine(TextReport.Clean(line));
        return result.ExitCode;
    }

    private static Command Init(TextWriter output, TextWriter error)
    {
        var path = new Argument<string>("path") { Description = "Folder for the new plan.md and decisions.md." };
        var title = new Option<string?>("--title") { Description = "Heading for the new draft. Defaults to Plan." };
        var environment = new Option<string?>("--environment") { Description = "Environment label to record in the draft. Does not connect." };
        var depth = new Option<string>("--depth") { Description = "Planning depth for the new draft.", DefaultValueFactory = _ => "standard" };
        depth.AcceptOnlyFromAmong("quick", "standard", "deep");
        var contract = new Option<string?>("--contract") { Description = "JSON file with the initial plan contract." };
        var force = new Option<bool>("--force") { Description = "Replace an unsigned plan. Keep the existing decision journal." };
        var command = new Command("init", "Create a draft plan and decision journal.") { path, title, environment, depth, contract, force };
        command.SetAction(p => Guard(error, () => Print(PlanAuthoring.Init(p.GetValue(path)!, p.GetValue(title), p.GetValue(environment),
            p.GetValue(depth)!, p.GetValue(contract), p.GetValue(force)), output, error)));
        return command;
    }

    private static Command Log(TextWriter output, TextWriter error)
    {
        var plan = new Argument<string>("plan") { Description = "Plan folder or plan.md to update." };
        var round = new Option<string?>("--round") { Description = "Optional round label for a decision." };
        var question = new Option<string?>("--question") { Description = "Required for a decision. Use a single line." };
        var answer = new Option<string?>("--answer") { Description = "Required for a decision. Record the answer on one line." };
        var by = new Option<string>("--by") { Description = "Required for a decision. Identify who answered." };
        by.AcceptOnlyFromAmong("person", "agent");
        var note = new Option<string?>("--note") { Description = "Optional single-line note for a decision." };
        var contract = new Option<string?>("--contract") { Description = "Replace the unsigned plan contract from a JSON file. Use without decision options." };
        var command = new Command("log", "Record a decision or update the plan contract.") { plan, round, question, answer, by, note, contract };
        command.SetAction(p => Guard(error, () => Print(PlanAuthoring.Log(p.GetValue(plan)!, p.GetValue(round), p.GetValue(question),
            p.GetValue(answer), p.GetValue(by), p.GetValue(note), p.GetValue(contract)), output, error)));
        return command;
    }

    private static Command Status(TextWriter output, TextWriter error)
    {
        var path = new Argument<string>("path") { Description = "A repo folder, a plan folder or a plan.md.", DefaultValueFactory = _ => "." };
        var json = new Option<bool>("--json") { Description = "Print the result as JSON." };
        var format = new Option<string>("--format") { Description = "Report format (--json is the older spelling of --format json).", DefaultValueFactory = _ => "text" };
        format.AcceptOnlyFromAmong("text", "json");
        var command = new Command("status", "Check every docs/plans/*/plan.md: header, sign-off hash, review and tenant data.") { path, json, format };
        command.SetAction(parse => Guard(error, () =>
        {
            var root = parse.GetValue(path)!;
            if (!File.Exists(root) && !Directory.Exists(root))
            {
                error.WriteLine($"error: path not found: {TextReport.Clean(root)}");
                return UsageError;
            }

            if (NotPlanFile(root))
            {
                error.WriteLine($"error: not a plan file: {TextReport.Clean(root)}");
                return UsageError;
            }

            var baseDir = Directory.GetCurrentDirectory();
            var skipped = new List<string>();
            var plans = PlanChecker.Discover(root, skipped).Select(f => PlanChecker.Check(f, baseDir)).ToList();
            skipped.ForEach(f => error.WriteLine($"warning: {TextReport.Clean(PlanChecker.Display(f, baseDir))}: a symbolic link, not read"));
            var asJson = parse.GetValue(json) || parse.GetValue(format) == "json";
            if (asJson) PlanStatusReport.WriteJson(plans, output);
            if (plans.Count == 0)
            {
                if (PlanChecker.IsPlanFolder(root))
                {
                    error.WriteLine($"error: no plan.md in the requested plan folder: {TextReport.Clean(root)}");
                    return 1;
                }

                if (asJson) error.WriteLine("warning: no plan.md found. Supply a plan file, plan folder or repository with docs/plans/*/plan.md.");
                else output.WriteLine($"no plans found under {TextReport.Clean(root)}");
            }
            else if (!asJson)
            {
                PlanStatusReport.WriteText(plans, output);
            }

            return plans.Any(p => p.Malformed) ? UsageError : plans.Any(p => p.Violations.Count > 0) ? 1 : 0;
        }));
        return command;
    }

    private static Command SignOff(TextWriter output, TextWriter error)
    {
        var plan = new Argument<string>("plan") { Description = "The plan folder or its plan.md." };
        var preview = new Option<bool>("--preview") { Description = "Show readiness and the body covered by sign-off without writing." };
        var command = new Command("sign-off", "Record status, date and body hash in the plan header. Refuses unless status is approved and the review is done or skipped.") { plan, preview };
        command.SetAction(parse => Guard(error, () =>
        {
            if (NotPlanFile(parse.GetValue(plan)!))
            {
                error.WriteLine($"error: not a plan file: {TextReport.Clean(parse.GetValue(plan))}");
                return UsageError;
            }

            var result = PlanSignOff.Run(parse.GetValue(plan)!, Directory.GetCurrentDirectory(), DateOnly.FromDateTime(DateTime.Now), parse.GetValue(preview));
            return Print(result, output, error);
        }));
        return command;
    }

    private static Command Facts(TextWriter output, TextWriter error, Func<IReadOnlyList<string>, TimeSpan, PacResult> pac)
    {
        var command = new Command("facts", "Print the environment name and solution names from pac as JSON (read-only; needs pac signed in).");
        command.SetAction(_ => Guard(error, () =>
        {
            output.Write(PlanFacts.Run(a => pac(a, TimeSpan.FromSeconds(30))));
            return 0;
        }));
        return command;
    }

    // A file argument must be a plan.md, otherwise its folder would be scanned as a plan folder.
    private static bool NotPlanFile(string path) => File.Exists(path) && Path.GetFileName(path) != "plan.md";

    internal static int Guard(TextWriter error, Func<int> run)
    {
        try
        {
            return run();
        }
        catch (Exception ex)
        {
            error.WriteLine(Environment.GetEnvironmentVariable("POWEROPS_DEBUG") == "1" ? ex.ToString() : $"error: {TextReport.Clean(ex.Message)}");
            return InternalError;
        }
    }
}