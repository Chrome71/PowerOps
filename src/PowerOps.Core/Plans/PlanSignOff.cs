using System.Globalization;
using System.Text;

using PowerOps.Core.Output;

namespace PowerOps.Core.Plans;

/// <summary>Exit code plus what to print: <see cref="Out"/> to stdout, <see cref="Err"/> to stderr.</summary>
public sealed record SignOffResult(int ExitCode, IReadOnlyList<string> Out, IReadOnlyList<string> Err);

public static class PlanSignOff
{
    /// <summary>Writes status, date and body hash into the plan header, or refuses and writes nothing.</summary>
    public static SignOffResult Run(string planPath, string baseDir, DateOnly today, bool preview = false)
    {
        var target = Directory.Exists(planPath) ? Path.Combine(planPath, "plan.md") : planPath;
        if (!preview && SafeWrite.Refusal(target, []) is { } refusal) return Fail(2, refusal.Text);
        if (PlanChecker.ResolvePlanFile(planPath) is not { } file)
        {
            return Fail(2, $"plan not found: {planPath}");
        }

        return preview ? CheckAndSign(file, baseDir, today, true) : PlanAuthoring.Locked(file, () => CheckAndSign(file, baseDir, today, false));
    }

    private static SignOffResult CheckAndSign(string file, string baseDir, DateOnly today, bool preview)
    {
        var text = PlanChecker.ReadPlan(file);
        var doc = PlanDocument.Parse(text);
        if (doc.Header is not { } h)
        {
            return Fail(2, $"malformed header: {doc.Error}");
        }

        var folder = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var errors = new List<string>();
        if (doc.ContractError != null) errors.Add(doc.ContractError);
        if (h.Status != "approved")
        {
            errors.Add($"status is {h.Status}; sign-off needs status: approved");
        }

        errors.AddRange(PlanChecker.ReviewProblems(h.Review, Path.Combine(folder, "review.md")));
        var warnings = new List<string>();
        var tenant = PlanChecker.ScanTenantData(folder, baseDir, warnings).ToList();
        if (tenant.Count > 0)
        {
            errors.AddRange(tenant);
            errors.Add("remove tenant data before signing off");
        }

        // The warnings plan status gives for the reports (a stale review, an unknown state) are true of the folder now, so the person sees them before the body is signed.
        var reports = PlanChecker.ReadReports(folder, baseDir, doc.BodyHash, warnings);

        // A warning, not a refusal (M114 Q6): only a person accepts a High finding.
        if (reports.Find(r => r.File == "review.md") is { OpenHigh: > 0 and var open })
        {
            warnings.Add($"review.md lists {open} open High finding{(open == 1 ? "" : "s")}: only a person accepts one");
        }

        // A file that fails its checks blocks only an approved sketch; a person's skip stands without one.
        var prototype = PlanChecker.PrototypeProblems(folder, doc, PlanChecker.ReadDecisions(folder, baseDir, warnings));
        errors.AddRange(prototype.Line);
        if (prototype.Approved)
        {
            errors.AddRange(prototype.File);
        }

        if (prototype.Warnings.Contains(PlanChecker.SelfJudgedWarning))
        {
            warnings.Add(PlanChecker.SelfJudgedWarning);
        }

        if (preview)
        {
            var lines = new List<string> { $"Plan: {PlanChecker.Display(file, baseDir)}", $"Status: {h.Status}", $"Body SHA-256: {doc.BodyHash}",
                $"Readiness: {(errors.Count == 0 ? "ready" : "blocked")}", "Contract:" };
            lines.AddRange((doc.ContractJson ?? (doc.ContractError ?? "No contract.")).Trim().Split('\n').Select(PlanChecker.Redact));
            bool steps = false, settings = false;
            foreach (var raw in doc.Lines.Skip(doc.Close + 1))
            {
                var line = raw.TrimEnd();
                if (line.StartsWith("# ") || line.StartsWith("## "))
                {
                    steps = line.Equals("## Steps", StringComparison.OrdinalIgnoreCase);
                    settings = line.Equals("## Settings", StringComparison.OrdinalIgnoreCase);
                }
                if (line.StartsWith("### ")) settings = line.Equals("### Settings", StringComparison.OrdinalIgnoreCase);
                if ((steps || settings) && line.Length > 0) lines.Add(PlanChecker.Redact(line));
            }
            var writes = PlanChecker.ReadWrites(folder, baseDir, warnings);
            lines.Add(writes == null ? "writes.md: absent" : $"writes.md: entries {writes.Entries?.ToString() ?? "unknown"}, open cleanup {writes.OpenCleanup?.ToString() ?? "unknown"}");
            return new(doc.ContractError != null ? 2 : errors.Count == 0 ? 0 : 1, lines, [.. errors.Select(e => $"error: {TextReport.Clean(e)}"),
                .. warnings.Select(w => $"warning: {TextReport.Clean(w)}")]);
        }
        if (errors.Count > 0)
        {
            return new SignOffResult(1, [], errors.Select(e => $"error: {TextReport.Clean(e)}").ToList());
        }

        var hash = doc.BodyHash!;
        var fence = doc.Lines[doc.Close];
        var eol = fence[fence.TrimEnd('\r', '\n').Length..] is { Length: > 0 } ending ? ending : "\n";
        var set = new Dictionary<string, string>
        {
            ["status"] = "signed-off",
            ["signed-off"] = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["signed-off-hash"] = hash,
        };

        var sb = new StringBuilder(doc.Lines[0]);
        for (var i = 1; i < doc.Close; i++)
        {
            var line = doc.Lines[i];
            var key = PlanDocument.SplitLine(line).Key;
            if (key is not null && set.Remove(key, out var value))
            {
                sb.Append($"{key}: {value}{line[line.TrimEnd('\r', '\n').Length..]}");
            }
            else
            {
                sb.Append(line);
            }
        }

        foreach (var (key, value) in set)
        {
            sb.Append($"{key}: {value}{eol}");
        }

        for (var i = doc.Close; i < doc.Lines.Count; i++)
        {
            sb.Append(doc.Lines[i]);
        }

        SafeWrite.WriteText(file, sb.ToString(), []);
        return new SignOffResult(0, [$"signed off {PlanChecker.Display(folder, baseDir)} (sha256 {hash[..12]}…)"], warnings.Select(w => $"warning: {w}").ToList());
    }

    private static SignOffResult Fail(int code, string message) => new(code, [], [$"error: {TextReport.Clean(message)}"]);
}