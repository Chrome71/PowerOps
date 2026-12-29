using System.Diagnostics.CodeAnalysis;
using System.Text;

using PowerOps.Core.Plans;
using PowerOps.Core.Readers;
using PowerOps.Core.Rules;
using PowerOps.Core.Settings;

namespace PowerOps.Core.Deploy;

/// <summary>The digest of the signed release checks and the three reports for one import, or a fixed refusal.</summary>
public sealed record ReleaseCheck(string? Sha256, string? Problem);

/// <summary>Stronger than advisory coverage. Only the planner and guarded routes make this decision.</summary>
public static class DeployRelease
{
    private static readonly string[] Checks = ["analyze", "test", "diff", "manifest", "settings validate", "comparison with the plan", "live checks"];
    private static readonly string[] Coverage =
    [
        "SE:01 security baseline", "SE:02 secure development lifecycle and threat modeling", "SE:03 data classification",
        "SE:04 segmentation and perimeters", "SE:05 identity and access management", "SE:06 encryption",
        "SE:07 application secrets", "SE:08 monitoring and threat detection", "SE:09 security testing", "SE:10 incident response",
        "data policies", "security roles", "app users", "sharing", "connection references", "secrets in environment variables",
        "column security", "Power Pages table permissions and web roles"
    ];

    private static readonly string[] Headers = ["plan-hash", "model", "fresh-context", "state", "input", "solution-hash", "deploy-hash", "settings-hash"];
    private static readonly string[] UnverifiedWords = ["not verified", "unverified", "unknown", "not checked", "failed", "pending", "not reviewed"];
    private static readonly string[] Locations = [" in ", " at ", " from ", " under ", ": ", " — ", " - ", " (", "`"];
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    /// <summary>Read the selected folder again. Never rely on a stale header, a saved result, or a report-supplied command.</summary>
    public static ReleaseCheck Check(string root, string plan, DeployZip zip, ZipUnpack? unpack, string action)
    {
        var file = "plan.md";
        try
        {
            var digest = new StringBuilder("powerops release checks 1\n")
                .AppendLineOfProof(Sha(plan)).AppendLineOfProof(zip.Sha256)
                .AppendLineOfProof(zip.SettingsSha256 ?? "none").AppendLineOfProof(action);

            string Read(string name)
            {
                file = name;
                var path = PlanChecker.InputPath(root, $"docs/plans/{plan}/{name}");
                Require(path is not null, "is missing or linked");
                var bytes = BoundedRead.ReadAllBytes(path, PlanChecker.MaxFileBytes);
                digest.AppendLineOfProof(DeployPlan.Sha256Hex(bytes));
                var text = StrictUtf8.GetString(bytes).TrimStart('\uFEFF').Replace("\r\n", "\n");
                Require(!text.Any(c => char.IsControl(c) && c is not ('\n' or '\t')), "has invalid control characters");
                return text;
            }

            var doc = PlanDocument.Parse(Read("plan.md"));
            Require(PlanChecker.NoSignOff(doc) is null && doc.Header?.Review == "done", "needs a valid sign-off and review: done");
            var body = string.Concat(doc.Lines.Skip(doc.Close + 1));
            var policy = Rows(Visible(body), "Release checks", Checks);
            foreach (var (key, value) in policy)
            {
                var optional = key switch
                {
                    "test" => FlowState.CloudFlows(zip.Solution).Count == 0,
                    "diff" => action == PlanAction.Install,
                    "settings validate" => zip.SettingsSha256 is null,
                    _ => false
                };
                Require(value == "required" || (optional && Explained(value, "not applicable"))
                    || (key == "live checks" && Explained(value, "operator")), $"invalid release requirement for {key}");
            }

            Report(Read("review.md"), 'R');
            Report(Read("verify.md"), 'V');
            Report(Read("security-solution.md"), 'S');

            // The loader read this model from the same bytes used for the ZIP digest. No baseline or report switches.
            file = "analyze";
            Require(!Analyzer.Run(zip.Solution).Any(f => f.Severity == Severity.Error), "found errors in the deployment ZIP");
            Require(Analyzer.NotChecked(zip.Solution).Count == 0, "could not check all parts of the deployment ZIP");
            return new ReleaseCheck(Sha(digest.ToString()), null);

            void Report(string text, char role)
            {
                var lines = Visible(text);
                var count = role == 'R' ? 3 : Headers.Length;
                var fields = new string[count];
                var raw = text.Split('\n');
                for (var i = 0; i < count; i++)
                {
                    var prefix = Headers[i] + ": ";
                    Require(i < raw.Length && raw[i].StartsWith(prefix, StringComparison.Ordinal)
                        && !string.IsNullOrWhiteSpace(raw[i][prefix.Length..]), $"needs a single {Headers[i]} header in order");
                    fields[i] = raw[i][prefix.Length..].TrimEnd();
                }

                foreach (var row in lines.Skip(count))
                {
                    var key = row.TrimStart(' ', '\t', '>', '-', '*', '+', '_', '`').Split(':', 2)[0].Trim().TrimEnd('*', '_', '`');
                    Require(!Headers.Contains(key, StringComparer.OrdinalIgnoreCase), "contains a duplicate or misplaced header");
                }

                Require(fields[0] == doc.BodyHash, "was not written for the signed plan");
                Require(fields[2] == "yes", "needs fresh-context: yes");
                var section = role == 'R' ? "## Findings" : role == 'V' ? "## Checks" : "## Coverage";
                var firstSection = Heading(lines, section);
                Require(!lines.Skip(count).Take(firstSection - count).Any(l => l.TrimStart().StartsWith('#')), "has a malformed report section");
                var closed = Findings(lines, role, text);
                if (role == 'R')
                {
                    return;
                }

                Require(fields[3] == "ready", "is not ready");
                var input = PlanChecker.InputPath(root, fields[4]);
                var skipped = new List<string>();
                Require(input is not null && Manifest.Read(input, skipped).Digest == fields[5] && skipped.Count == 0,
                    "input is missing, linked or changed since review");
                Require(fields[5] == zip.Sha256 ? fields[6] is "unknown" || fields[6] == zip.Sha256
                    : fields[6] == zip.Sha256 && fields[5] == unpack?.Digest, "does not match the ZIP or its proven unpack");
                Require(fields[7] == (zip.SettingsSha256 ?? "none"), "needs the exact settings-hash or explicit none");

                if (role == 'V')
                {
                    foreach (var (key, value) in Rows(lines, "Checks", Checks))
                    {
                        var expected = policy[key];
                        Require(value == "done" || (expected != "required" &&
                            Explained(value, key == "live checks" ? "not verified" : "not applicable")), $"needs a verified result for {key}");
                    }
                }
                else
                {
                    foreach (var (key, value) in Rows(lines, "Coverage", Coverage))
                    {
                        var evidence = Detail(value, "evidence");
                        var reason = Detail(value, "not applicable");
                        var located = evidence is not null && Locations.Any(marker => evidence.Contains(marker, StringComparison.OrdinalIgnoreCase));
                        Require(!Unverified(value) && (located || reason is not null
                            || (Detail(value, "finding") is { } id && closed.Contains(id))), $"needs security evidence for {key}");
                    }
                }
            }
        }
        catch (Refusal ex)
        {
            return new ReleaseCheck(null, $"{file} {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException)
        {
            return new ReleaseCheck(null, $"{file} or its input could not be read safely");
        }
    }

    private static string Sha(string text) => DeployPlan.Sha256Hex(Encoding.UTF8.GetBytes(text));

    // All variable text is hashed first. Only fixed action names, digests and the absence marker are appended.
    private static StringBuilder AppendLineOfProof(this StringBuilder value, string item) => value.Append(item).Append('\n');

    private static bool Explained(string value, string outcome) => value.StartsWith(outcome + " (", StringComparison.Ordinal)
        && value.EndsWith(')') && value[(outcome.Length + 2)..^1].Any(char.IsLetterOrDigit) && !Unverified(value[(outcome.Length + 2)..^1]);

    private static bool Unverified(string value) => UnverifiedWords
        .Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static string? Detail(string value, string outcome)
    {
        if (!value.StartsWith(outcome + " ", StringComparison.Ordinal) && !value.StartsWith(outcome + ": ", StringComparison.Ordinal))
        {
            return null;
        }

        var detail = value[outcome.Length..].TrimStart(':', ' ').Trim('(', ')', ' ');
        return detail.Any(char.IsLetterOrDigit) && detail.ToLowerInvariant() is not ("none" or "n/a" or "na" or "todo" or "tbd" or "yes" or "ok") ? detail : null;
    }

    // A report is a small, prescribed plain-text format. Fenced examples supply no headings, rows or resolutions.
    private static List<string> Visible(string text)
    {
        List<string> result = [];
        (char C, int Count)? fence = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd();
            var left = line.TrimStart(' ');
            var c = left.Length == 0 ? '\0' : left[0];
            var run = left.Length - left.TrimStart(c).Length;
            var fenceLine = line.Length - left.Length <= 3 && c is '`' or '~' && run >= 3;
            if (fence is { } f)
            {
                if (fenceLine && c == f.C && run >= f.Count && run == left.Length)
                {
                    fence = null;
                }
            }
            else if (fenceLine && (c != '`' || !left[run..].Contains('`')))
            {
                fence = (c, run);
            }
            else if (line.Length > 0)
            {
                Require(!line.Contains("<!--", StringComparison.Ordinal) && !line.Contains("-->", StringComparison.Ordinal), "contains hidden markup");
                result.Add(line);
            }
        }

        Require(fence is null, "has an unterminated code fence");
        return result;
    }

    private static int Heading(List<string> lines, string heading)
    {
        var matches = lines.Select((line, index) => (line, index))
            .Where(x => x.line.TrimStart(' ', '\t', '>').TrimEnd('#', ' ').Equals(heading, StringComparison.OrdinalIgnoreCase)).ToList();
        Require(matches.Count == 1 && matches[0].line == heading, $"needs exactly one plain {heading} section");
        return matches[0].index;
    }

    private static Dictionary<string, string> Rows(List<string> lines, string section, string[] keys)
    {
        var start = Heading(lines, "## " + section) + 1;
        var rows = lines.Skip(start).TakeWhile(l => !l.StartsWith("## ", StringComparison.Ordinal)).ToList();
        if (section != "Release checks")
        {
            Require(start + rows.Count == Heading(lines, "## Findings"), $"needs Findings directly after {section}");
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            var prefix = "- " + key + ": ";
            Require(i < rows.Count && rows[i].StartsWith(prefix, StringComparison.Ordinal), $"needs one ordered {key} row under {section}");
            result.Add(key, rows[i][prefix.Length..]);
        }

        Require(rows.Count == keys.Length, $"has extra rows under {section}");
        foreach (var line in lines.Take(start).Concat(lines.Skip(start + rows.Count)))
        {
            var row = line.TrimStart(' ', '\t', '>', '-', '*', '+', '_', '`');
            Require(!keys.Any(key => row.StartsWith(key, StringComparison.OrdinalIgnoreCase)
                && row[key.Length..].TrimStart(' ', '\t', '*', '_', '`').StartsWith(':')), $"has a misplaced or duplicate row for {section}");
        }

        return result;
    }

    private static HashSet<string> Findings(List<string> lines, char role, string text)
    {
        Require(PlanChecker.OpenHighs(text) == 0, "lists an open High finding");
        var start = Heading(lines, "## Findings");
        var high = Heading(lines, "### High");
        var medium = Heading(lines, "### Medium");
        var low = Heading(lines, "### Low");
        Require(high == start + 1 && high < medium && medium < low, "has malformed finding sections");
        HashSet<string> ids = new(StringComparer.Ordinal);
        HashSet<string> closed = new(StringComparer.Ordinal);
        foreach (var (first, end) in new[] { (high, medium), (medium, low), (low, lines.Count) })
        {
            if (first + 2 == end && lines[first + 1] == "No findings.")
            {
                continue;
            }

            Require(first + 1 < end, "has a missing findings result");
            for (int i = first + 1; i < end; i += 5)
            {
                var heading = lines[i];
                var dot = heading.IndexOf(". ", StringComparison.Ordinal);
                Require(i + 4 < end && heading.StartsWith($"#### {role}", StringComparison.Ordinal) && dot > 6
                    && heading[6..dot].All(char.IsAsciiDigit) && heading.Length > dot + 2, "has a malformed finding");
                var id = heading[5..dot];
                Require(ids.Add(id), "has duplicate finding IDs");
                var j = i;
                foreach (var name in new[] { "Area", "Finding", "Suggested fix", "Resolution" })
                {
                    var field = lines[++j];
                    var label = $"- {name}: ";
                    Require(field.StartsWith(label, StringComparison.Ordinal) && field.Length > label.Length, "has an incomplete finding");
                }

                var resolution = lines[i + 4]["- Resolution: ".Length..].Split(' ')[0].TrimEnd('.', ',', ':', ';', ')').ToLowerInvariant();
                if (PlanChecker.ClosingWords.Contains(resolution))
                {
                    closed.Add(id);
                }
                else
                {
                    Require(first != high && resolution == "open", "has an open High or ambiguous resolution");
                }
            }
        }

        return closed;
    }

    private sealed class Refusal(string message) : Exception(message);

    private static void Require([DoesNotReturnIf(false)] bool valid, string why)
    {
        if (!valid)
        {
            throw new Refusal(why);
        }
    }
}