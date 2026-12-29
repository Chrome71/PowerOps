using System.CommandLine;

using PowerOps.Core.Output;
using PowerOps.Core.Plans;
using PowerOps.Core.Readers;

namespace PowerOps.Cli;

public static class ConformCommand
{
    public static Command Create(TextWriter output, TextWriter error)
    {
        var plan = new Argument<string>("plan") { Description = "Plan folder or plan.md containing the contract." };
        var solution = new Argument<string>("solution") { Description = "One exported ZIP, unpacked XML folder, YAML root or solution.yml file." };
        var settings = new Option<string?>("--settings") { Description = "Deployment settings file for contract checks." };
        var tests = new Option<string?>("--flowtests") { Description = "Folder of flow tests to check for declared cases." };
        var format = new Option<string>("--format") { Description = "Report format.", DefaultValueFactory = _ => "text" };
        format.AcceptOnlyFromAmong("text", "json", "markdown");
        var destination = new Option<string?>("--out") { Description = "Write the report to this file instead of stdout." };
        var signed = new Option<bool>("--require-signed-off") { Description = "Require a valid sign-off, including the plan status, review status, date and body hash." };
        var command = new Command("conform", "Compare one offline solution with its plan contract.") { plan, solution, settings, tests, format, destination, signed };
        command.SetAction(p => PlanCommand.Guard(error, () =>
        {
            var path = p.GetValue(plan)!;
            var file = Directory.Exists(path) ? Path.Combine(path, "plan.md") : path;
            var source = p.GetValue(solution)!;
            var config = p.GetValue(settings);
            var cases = p.GetValue(tests);
            var target = p.GetValue(destination);
            var inputs = new List<string> { file, source };
            if (config != null) inputs.Add(config);
            if (cases != null) inputs.Add(cases);
            if (target != null)
            {
                var refusal = SafeWrite.Refusal(target, inputs);
                if (refusal == null)
                {
                    inputs.AddRange(PlanConform.OutputCandidates(target, source, cases));
                    refusal = SafeWrite.Refusal(target, inputs);
                }
                if (refusal != null)
                {
                    error.WriteLine($"error: {TextReport.Clean(refusal.Text)}");
                    return 2;
                }
            }
            if (PlanChecker.ResolvePlanFile(path) == null) throw new FileNotFoundException($"plan not found: {path}");
            if (Path.GetFileName(file) != "plan.md")
            {
                error.WriteLine("error: expected a plan folder or plan.md");
                return 2;
            }
            var doc = PlanDocument.Parse(PlanChecker.ReadPlan(file));
            var context = new LoadContext();
            var result = PlanConform.Evaluate(doc, () =>
            {
                var solutions = Directory.Exists(source) ? SolutionDiscovery.Find(source) : [source];
                if (solutions.Count != 1) throw new InvalidDataException("expected exactly one solution at the supplied path");
                return SolutionLoader.Load(solutions[0], context);
            }, () => config == null ? null : BoundedRead.ReadAllText(config, 1024 * 1024), cases, p.GetValue(signed), context.SkippedLinks);
            var report = ConformReport.Format(result, p.GetValue(format)!);
            if (target == null) output.Write(report);
            else SafeWrite.WriteText(target, report, inputs);
            return result.Status == "conforms" ? 0 : 1;
        }));
        return command;
    }
}