using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using PowerOps.Core.Output;
using PowerOps.Core.Readers;

namespace PowerOps.Core.Plans;

public static class PlanAuthoring
{
    internal static string GuidToken(string guid) => "id-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(guid.ToLowerInvariant())));

    private static string ContractBlock(string? path)
    {
        var json = path == null ? """{"schemaVersion":1}""" : BoundedRead.ReadAllText(path, PlanContract.MaxBytes);
        PlanContract.Parse(json);
        var node = JsonNode.Parse(json)!;
        Scrub(node);
        var clean = node.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        PlanContract.Parse(clean);
        return $"{PlanContract.Fence}\n{clean}\n```\n";
    }

    private static void Scrub(JsonNode node)
    {
        if (node is JsonValue v && v.TryGetValue<string>(out var s)) v.ReplaceWith(PlanChecker.Redact(s));
        else if (node is JsonObject obj)
            foreach (var child in obj.ToList()) Scrub(child.Value!);
        else if (node is JsonArray array)
            foreach (var child in array.ToList()) Scrub(child!);
    }

    internal static SignOffResult Locked(string file, Func<SignOffResult> run)
    {
        var path = Path.GetFullPath(file);
        if (OperatingSystem.IsLinux()) return WithDirectoryLock(Path.GetDirectoryName(path)!, run);
        if (OperatingSystem.IsWindows()) path = path.ToUpperInvariant();
        var prefix = OperatingSystem.IsWindows() ? @"Local\PowerOpsPlan-" : "PowerOpsPlan-";
        using var gate = new Mutex(false, prefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(path))));
        try { gate.WaitOne(); }
        catch (AbandonedMutexException) { /* The previous writer exited. Re-read the files under the lock. */ }
        try { return run(); }
        finally { gate.ReleaseMutex(); }
    }

    // Separate Linux profiles need not share a named mutex. Lock the directory
    // that survives SafeWrite replacing plan.md or decisions.md. No lock file
    // is written, and closing the directory releases the lock even on failure.
    private static SignOffResult WithDirectoryLock(string folder, Func<SignOffResult> run)
    {
        const int LockExclusive = 2; // LOCK_EX
        const int Eintr = 4;
        var directory = OpenDirectory(folder);
        if (directory == IntPtr.Zero) return Refuse("cannot open the plan directory for locking");
        try
        {
            var fd = Descriptor(directory);
            int status;
            do
            {
                status = Lock(fd, LockExclusive);
            }
            while (status != 0 && Marshal.GetLastPInvokeError() == Eintr);
            if (status != 0)
                return Refuse("cannot lock the plan directory for writing");
            return run();
        }
        finally { CloseDirectory(directory); }
    }

    [DllImport("libc", EntryPoint = "opendir")]
    private static extern IntPtr OpenDirectory([MarshalAs(UnmanagedType.LPUTF8Str)] string folder);
    [DllImport("libc", EntryPoint = "dirfd")]
    private static extern int Descriptor(IntPtr directory);
    [DllImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static extern int Lock(int file, int operation);
    [DllImport("libc", EntryPoint = "closedir")]
    private static extern int CloseDirectory(IntPtr directory);

    private static SignOffResult Refuse(string message) => new(2, [], [$"error: {TextReport.Clean(message)}"]);
    private static bool SingleLine(string? value) => value == null || !string.IsNullOrWhiteSpace(value) && !value.Any(char.IsControl);

    public static SignOffResult Init(string folder, string? title, string? environment, string depth, string? contract, bool force)
    {
        var plan = Path.Combine(folder, "plan.md");
        var journal = Path.Combine(folder, "decisions.md");
        string[] inputs = contract == null ? [] : [contract];
        SignOffResult? DestinationProblem()
        {
            if (PlanChecker.IsLink(Path.TrimEndingDirectorySeparator(folder))) return Refuse("the plan folder is a symbolic link");
            foreach (var target in new[] { plan, journal })
                if (SafeWrite.Refusal(target, inputs) is { } refusal) return Refuse(refusal.Text);
            if (!force && File.Exists(plan)) return Refuse("plan.md already exists; use --force to replace it");
            return null;
        }

        // Validate before creating an output folder. Another writer can win
        // while we prepare the draft, so decide again under the destination lock.
        if (DestinationProblem() is { } problem) return problem;
        if (depth is not ("quick" or "standard" or "deep")) return Refuse("depth must be quick, standard or deep");
        if (!SingleLine(title) || !SingleLine(environment)) return Refuse("title and environment must be single-line text");
        string block;
        try { block = ContractBlock(contract); }
        catch (InvalidDataException e) { return Refuse(e.Message); }
        var environmentLine = PlanChecker.Redact($"environment: {environment ?? "null"}");
        var text = $"---\nstatus: draft\nreview: none\n{environmentLine}\ndepth: {depth}\n---\n\n# {PlanChecker.Redact(title ?? "Plan")}\n";
        foreach (var heading in new[] { "Goal", "Users", "Data", "Automation", "Screens", "Environments and route", "Solution and publisher", "Constraints", "Assumptions", "Open questions", "Questions for your admin", "Steps" })
            text += $"\n## {heading}\n";
        text += $"\n## Contract\n\n{block}";
        if (Encoding.UTF8.GetByteCount(text) > PlanChecker.MaxFileBytes) return Refuse("plan would exceed the size limit");
        Directory.CreateDirectory(folder);
        return Locked(plan, () =>
        {
            if (DestinationProblem() is { } changed) return changed;
            if (File.Exists(plan))
            {
                var existing = PlanDocument.Parse(PlanChecker.ReadPlan(plan));
                if (existing.IsPostSignOff || existing.Header?.SignedOffHash != null)
                    return Refuse("reopen the signed plan to draft and remove signed-off-hash before replacing it");
            }
            if (!File.Exists(journal)) SafeWrite.WriteText(journal, "# Decisions\n\n## Log\n", inputs);
            SafeWrite.WriteText(plan, text, inputs);
            return new(0, [plan], []);
        });
    }

    public static SignOffResult Log(string path, string? round, string? question, string? answer, string? by, string? note, string? contract)
    {
        var plan = Directory.Exists(path) ? Path.Combine(path, "plan.md") : path;
        if (Path.GetFileName(plan) != "plan.md") return Refuse("expected a plan folder or plan.md");
        var folder = Path.GetDirectoryName(Path.GetFullPath(plan))!;
        if (PlanChecker.IsLink(folder)) return Refuse("the plan folder is a symbolic link");
        if (!Directory.Exists(folder)) return Refuse("plan.md is missing");
        var journal = Path.Combine(folder, "decisions.md");
        return Locked(plan, () =>
        {
            var target = contract == null ? journal : plan;
            string[] inputs = contract == null ? [plan] : [contract, journal];
            if (SafeWrite.Refusal(target, inputs) is { } refusal) return Refuse(refusal.Text);
            if (!File.Exists(plan)) return Refuse("plan.md is missing");
            var text = PlanChecker.ReadPlan(plan);
            var doc = PlanDocument.Parse(text);
            if (doc.Header == null) return Refuse($"malformed header: {doc.Error}");
            if (contract != null)
            {
                if (new[] { round, question, answer, by, note }.Any(s => s != null)) return Refuse("choose a contract update or a decision entry");
                if (doc.IsPostSignOff || doc.Header.SignedOffHash != null)
                    return Refuse("reopen the signed plan to draft and remove signed-off-hash before editing its contract");
                try
                {
                    var block = ContractBlock(contract);
                    var (start, end, _) = PlanContract.Block(doc);
                    text = start < 0 ? text.TrimEnd('\r', '\n') + "\n\n" + block :
                        string.Concat(doc.Lines.Take(start)) + block + string.Concat(doc.Lines.Skip(end + 1));
                    if (PlanDocument.Parse(text).Contract == null) return Refuse("close the surrounding Markdown fence before inserting the contract");
                }
                catch (InvalidDataException e) { return Refuse(e.Message); }
            }
            else
            {
                if (question == null || answer == null || by is not ("person" or "agent") || !new[] { round, question, answer, note }.All(SingleLine))
                    return Refuse("a decision needs a single-line question, answer and --by person|agent");
                text = File.Exists(journal) ? PlanChecker.ReadPlan(journal) : "# Decisions\n";
                var lines = text.Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
                var log = lines.FindLastIndex(s => s.Trim().Equals("## Log", StringComparison.OrdinalIgnoreCase));
                if (log < 0)
                {
                    lines.Add("");
                    lines.Add("## Log");
                    log = lines.Count - 1;
                }
                var end = lines.FindIndex(log + 1, s => s.StartsWith("## ", StringComparison.Ordinal));
                var prefix = round == null ? "" : $"Round {PlanChecker.Redact(round)}: ";
                var detail = note == null ? "" : $" ({PlanChecker.Redact(note)})";
                var entry = $"- {prefix}{PlanChecker.Redact(question)} — {PlanChecker.Redact(answer)}{detail} (answered by: {by})";
                lines.Insert(end < 0 ? lines.Count : end, entry);
                text = string.Join('\n', lines) + "\n";
            }
            if (Encoding.UTF8.GetByteCount(text) > PlanChecker.MaxFileBytes) return Refuse("updated file would exceed the plan size limit");
            SafeWrite.WriteText(target, text, inputs);
            return new(0, [target], []);
        });
    }
}