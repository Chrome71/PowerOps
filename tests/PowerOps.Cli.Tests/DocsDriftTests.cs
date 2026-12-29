using System.CommandLine;
using System.Text.Json;
using System.Text.RegularExpressions;

using PowerOps.Core.Rules;
using PowerOps.Tests.Shared;

namespace PowerOps.Cli.Tests;

// Fails when the docs or the skills name something the code does not have. Each check takes text, so the last
// tests can feed it planted wrong text and expect a failure.
public partial class DocsDriftTests
{
    [GeneratedRegex(@"`([^`\n]+)`")]
    private static partial Regex Span();

    // A fenced block with its info string (sh, text, ...) and body.
    [GeneratedRegex(@"^[ \t]*```(\w*)\n(.*?)^[ \t]*```", RegexOptions.Multiline | RegexOptions.Singleline)]
    private static partial Regex Fence();

    [GeneratedRegex(@"\s#\s.*$")]
    private static partial Regex TrailingComment();

    [GeneratedRegex(@"(?<![\w-])--[a-z][a-z-]*")]
    private static partial Regex Flag();

    // The words after a `powerops` that starts a code unit. Inside a message (error: powerops exited ...) it is text.
    [GeneratedRegex(@"^powerops((?: [a-z][a-z-]*)+)")]
    private static partial Regex CommandWords();

    [GeneratedRegex(@"^\| \[(PO\d{3})\]\([^)]*\) \| (\w+) \|", RegexOptions.Multiline)]
    private static partial Regex RuleRow();

    [GeneratedRegex(@"^\s*([a-z][a-z-]*):")]
    private static partial Regex Key();

    [GeneratedRegex(@"^[a-z]+(?:_[a-z]+)+$")]
    private static partial Regex SnakeCase();

    // A PowerOps pin: the action's ref or the commit of the README's clone, as 40 hex characters or as anything else after the @.
    [GeneratedRegex(@"Chrome71/PowerOps@(\S+)|git -C \S*PowerOps\S* checkout (\S+)")]
    private static partial Regex PowerOpsPin();

    [GeneratedRegex(@"mcp__(?:plugin_powerops_)?powerops__([a-z_]*)")]
    private static partial Regex McpName();

    // PowerOps' own action tag (PowerOps@v1) or release (PowerOps v0.4.0); other tools' versions are not ours to check.
    [GeneratedRegex(@"powerops(?:@| )v\d+(?:\.\d+)*", RegexOptions.IgnoreCase)]
    private static partial Regex Version();

    private static readonly RootCommand Tree = Program.Root(TextWriter.Null, TextWriter.Null, (_, _) => throw new InvalidOperationException("no pac call"));

    // Every option of every command, the flags of pac that docs/COMMANDS.md describes (`--source` is the lowercase start of `--sourceLoc`), and those of doctor's az licence read.
    private static readonly HashSet<string> KnownFlags = [.. Every(Tree).SelectMany(c => c.Options).SelectMany(o => o.Aliases.Append(o.Name)),
        "--help", "--version", "--path", "--settings-file", "--stage-and-upgrade", "--skip-lower-version", "--environment", "--async", "--max-async-wait-time",
        "--zipfile", "--folder", "--packagetype", "--localize", "--map", "--source", "--method", "--url", "--query"];

    private static IEnumerable<Command> Every(Command command) => command.Subcommands.SelectMany(Every).Prepend(command);

    private static string Repo(params string[] parts) => Path.Combine([Golden.RepoRoot, .. parts]);

    // README, AGENTS.md, CONTRIBUTING.md, SECURITY.md, the skills, the docs pages and example workflows, except the plans and BUILD-PLAN.
    private static IEnumerable<(string Name, string Text)> Pages() =>
        new[] { "README.md", "AGENTS.md", "CONTRIBUTING.md", "SECURITY.md" }.Select(f => Repo(f))
            .Concat(Directory.GetFiles(Repo("skills"), "SKILL.md", SearchOption.AllDirectories))
            .Concat(Directory.GetFiles(Repo("docs"), "*.md", SearchOption.AllDirectories))
            .Concat(Directory.GetFiles(Repo("docs", "examples"), "*.yml"))
            .Select(f => (Name: Path.GetRelativePath(Golden.RepoRoot, f).Replace('\\', '/'), File: f))
            .Where(p => !p.Name.StartsWith("docs/plans/", StringComparison.Ordinal) && !p.Name.StartsWith("docs/research/", StringComparison.Ordinal) && p.Name != "docs/BUILD-PLAN.md" && !p.Name.Contains("node_modules", StringComparison.Ordinal))
            .Select(p => (p.Name, File.ReadAllText(p.File).Replace("\r\n", "\n")));

    // Inline code spans outside fences, and the logical lines of sh, bash and shell fences (a trailing \ joins the next
    // line, and a trailing "# comment" is cut). Other fences hold output or other languages, and are skipped.
    private static IEnumerable<string> CodeUnits(string text) =>
        Span().Matches(Fence().Replace(text, "")).Select(m => m.Groups[1].Value)
            .Concat(Fence().Matches(text).Where(f => f.Groups[1].Value is "sh" or "bash" or "shell")
                .SelectMany(f => f.Groups[2].Value.Replace("\\\n", " ").Split('\n')).Select(l => TrailingComment().Replace(l, "")));

    private static IEnumerable<string> Invocations(string text) =>
        CodeUnits(text).Select(u => u.TrimStart()).Where(u => u.StartsWith("powerops ", StringComparison.Ordinal));

    // The words up to and including the first one that is not a subcommand of the command reached, or null. A group named alone is fine.
    private static string? Unknown(string[] words)
    {
        Command command = Tree;
        for (var i = 0; i < words.Length && command.Subcommands.Count > 0; i++)
        {
            if (command.Subcommands.FirstOrDefault(s => s.Name == words[i]) is not { } next)
            {
                return string.Join(' ', words[..(i + 1)]);
            }

            command = next;
        }

        return null;
    }

    internal static List<string> UnknownCommands(string text) =>
        [.. Invocations(text).Select(u => CommandWords().Match(u)).Where(m => m.Success).Select(m => Unknown(m.Groups[1].Value.Trim().Split(' '))).OfType<string>().Distinct()];

    // Flags are not tied to the command they follow: all of a text, or those of each `powerops ...` unit up to its first | or &&.
    internal static List<string> UnknownFlags(string text, bool whole = false) =>
        [.. (whole ? [text] : Invocations(text).Select(u => u.Split('|', '&', ';')[0])).SelectMany(s => Flag().Matches(s)).Select(m => m.Value).Where(f => !KnownFlags.Contains(f)).Distinct()];

    // The rows of a rule table (| [PO001](PO001.md) | error | ...) against Analyzer.Rules: ids in order, and severities.
    internal static List<string> RuleTableProblems(string text)
    {
        var rows = RuleRow().Matches(text).Select(m => (Id: m.Groups[1].Value, Severity: m.Groups[2].Value)).ToList();
        var rules = Analyzer.Rules.Select(r => (r.Id, Severity: r.Severity.ToString().ToLowerInvariant())).ToList();
        return rows.Count == 0 ? [] : [.. rows.Except(rules).Select(r => $"{r.Id} {r.Severity}"), .. rules.Except(rows).Select(r => $"{r.Id} {r.Severity} is missing or differs")];
    }

    private static IEnumerable<string> ActionInputs() =>
        File.ReadAllLines(Repo("action.yml")).SkipWhile(l => l != "inputs:").Skip(1).TakeWhile(l => l.StartsWith(' ') || l.Length == 0)
            .Select(l => Regex.Match(l, @"^  ([a-z][a-z-]*):\s*$")).Where(m => m.Success).Select(m => m.Groups[1].Value);

    private static int Indent(string line) => line.Length - line.TrimStart().Length;

    // The keys under `with:` of every step that has `uses: Chrome71/PowerOps@...`. A step is the lines after it that are blank or
    // indented at least to the column of `uses:`; the keys are the lines under `with:` that are indented deeper than it.
    private static IEnumerable<string> WithKeys(string text)
    {
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var column = lines[i].IndexOf("uses: Chrome71/PowerOps@", StringComparison.Ordinal);
            if (column < 0)
            {
                continue;
            }

            var step = lines.Skip(i + 1).TakeWhile(l => l.Trim().Length == 0 || Indent(l) >= column).SkipWhile(l => l.Trim() != "with:").ToList();
            foreach (var line in step.Skip(1).TakeWhile(l => l.Trim().Length == 0 || Indent(l) > Indent(step[0])))
            {
                if (Key().Match(line) is { Success: true } key)
                {
                    yield return key.Groups[1].Value;
                }
            }
        }
    }

    internal static List<string> UnknownInputs(string text, IEnumerable<string> inputs) => [.. WithKeys(text).Except(inputs).Distinct()];

    internal static List<string> UndocumentedInputs(string text, IEnumerable<string> inputs) => [.. inputs.Except(WithKeys(text).Concat(CodeUnits(text)))];

    // Snake-case code spans that start with a command name (deploy_apply) and mcp__powerops__<tool> names must be tools.
    internal static List<string> UnknownTools(string text, IReadOnlyCollection<string> tools)
    {
        var commands = Tree.Subcommands.Select(c => c.Name).ToHashSet();
        var spans = CodeUnits(text).Where(u => SnakeCase().IsMatch(u) && commands.Contains(u[..u.IndexOf('_')]));
        var prefixed = CodeUnits(text).SelectMany(u => McpName().Matches(u).Select(m => m.Groups[1].Value)).Where(n => n.Length > 0);
        return [.. spans.Concat(prefixed).Except(tools).Distinct()];
    }

    // PowerOps-v1.0.0 is released, so PowerOps v1.0.0 and PowerOps@v1.0.0 are allowed; other release or action tags fail.
    internal static List<string> VersionProblems(string text) =>
        [.. Version().Matches(text).Select(m => m.Value).Where(v => !v.Equals("PowerOps v1.0.0", StringComparison.OrdinalIgnoreCase) && !v.Equals("PowerOps@v1.0.0", StringComparison.OrdinalIgnoreCase))];

    private static string[] ToolNames() => [.. JsonDocument.Parse(File.ReadAllText(Repo("tests", "golden", "mcp-tools.txt"))).RootElement.EnumerateArray().Select(t => t.GetProperty("name").GetString()!)];

    private static string Page(string name) => Pages().Single(p => p.Name == name).Text;

    private static void NoProblems(Func<string, IEnumerable<string>> check) => Assert.Empty(Pages().SelectMany(p => check(p.Text).Select(x => $"{p.Name}: {x}")));

    [Fact]
    public void Every_command_the_docs_name_exists() => NoProblems(UnknownCommands);

    [Fact]
    public void Every_flag_the_docs_name_exists()
    {
        NoProblems(t => UnknownFlags(t));
        Assert.Empty(UnknownFlags(Page("docs/COMMANDS.md"), whole: true));
    }

    // The reverse: each long option of each command, hidden ones aside, is named somewhere in the text.
    internal static List<string> UndocumentedOptions(string text)
    {
        var named = Flag().Matches(text).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
        return [.. Every(Tree).SelectMany(c => c.Options).Where(o => !o.Hidden && o.Name.StartsWith("--", StringComparison.Ordinal))
            .Select(o => o.Name).Where(n => !named.Contains(n)).Distinct().Order(StringComparer.Ordinal)];
    }

    // Stricter: each top-level command's long options are named in its own `## <command>` sections (a heading such as `## analyze and baseline` or `## deploy plan` names the command first or after "and").
    internal static List<string> UndocumentedSectionOptions(string text)
    {
        var sections = text.Split("\n## ").Skip(1).Select(s => (Heading: s[..(s.IndexOf('\n') is var n and >= 0 ? n : s.Length)].Trim(), Body: s)).ToList();
        var problems = new List<string>();
        foreach (var command in Tree.Subcommands)
        {
            var own = sections.Where(s => s.Heading == command.Name || s.Heading.StartsWith(command.Name + " ", StringComparison.Ordinal) || s.Heading.Contains(" and " + command.Name, StringComparison.Ordinal)).ToList();
            if (own.Count == 0)
            {
                problems.Add($"{command.Name}: no section");
                continue;
            }

            var named = own.SelectMany(s => Flag().Matches(s.Body)).Select(m => m.Value).ToHashSet(StringComparer.Ordinal);
            problems.AddRange(Every(command).SelectMany(c => c.Options).Where(o => !o.Hidden && o.Name.StartsWith("--", StringComparison.Ordinal) && !named.Contains(o.Name))
                .Select(o => $"{command.Name} {o.Name}").Distinct().Order(StringComparer.Ordinal));
        }

        return problems;
    }

    [Fact]
    public void Every_option_of_every_command_is_in_the_command_reference()
    {
        Assert.Empty(UndocumentedOptions(Page("docs/COMMANDS.md")));
        Assert.Contains("--policies", UndocumentedOptions(Page("docs/COMMANDS.md").Replace("--policies", "--policy", StringComparison.Ordinal)));
    }

    [Fact]
    public void Every_option_of_every_command_is_in_that_commands_own_section()
    {
        var page = Page("docs/COMMANDS.md");
        Assert.Empty(UndocumentedSectionOptions(page));

        // An option named only in another command's section is still missing from its own.
        var dlp = page.IndexOf("\n## dlp\n", StringComparison.Ordinal);
        var next = page.IndexOf("\n## ", dlp + 1, StringComparison.Ordinal);
        var withoutOut = page[..dlp] + page[dlp..next].Replace("--out", "--outfile", StringComparison.Ordinal) + page[next..];
        Assert.Contains("dlp --out", UndocumentedSectionOptions(withoutOut));
        Assert.Empty(UndocumentedOptions(withoutOut));
        Assert.Contains("mcp: no section", UndocumentedSectionOptions(page.Replace("\n## mcp\n", "\n## mcpx\n", StringComparison.Ordinal)));
    }

    [Fact]
    public void The_rule_table_matches_the_analyzer()
    {
        NoProblems(RuleTableProblems);
        Assert.Contains(Pages(), p => RuleRow().IsMatch(p.Text));
    }

    [Fact]
    public void The_action_inputs_match_the_docs()
    {
        Assert.Contains("category", ActionInputs());
        NoProblems(t => UnknownInputs(t, ActionInputs()));
        Assert.Empty(UndocumentedInputs(Page("docs/GITHUB-ACTION.md"), ActionInputs()));
    }

    [Fact]
    public void The_mcp_tool_names_match_the_golden_list()
    {
        NoProblems(t => UnknownTools(t, ToolNames()));
        Assert.Empty(ToolNames().Except(CodeUnits(Page("docs/USE-WITH-AGENTS.md"))));
    }

    [Fact]
    public void No_page_names_a_powerops_release_or_an_action_tag() => NoProblems(VersionProblems);

    // A with: block with a comment that holds a colon, then a sibling key: neither is an input.
    private const string Step = "- uses: Chrome71/PowerOps@b4abce4cb00421c7017076de7b53e53a7ce063c7\n  with:\n    path: x\n    # note: keep off for forks\n  env:\n    token: y\n";

    [Fact]
    public void The_checks_accept_correct_text()
    {
        Assert.Empty(UnknownCommands("`powerops settings --help`, `powerops deploy`, `powerops deploy apply p.json`, `error: powerops exited with code N`\n```text\npowerops found 2 findings --nope\n```"));
        Assert.Empty(UnknownFlags("`powerops settings apply z.zip --apply | jq --raw-output .`, `powerops analyze a && git commit --amend`"));
        Assert.Empty(UnknownFlags("`--fail-on error|warning|none` and `--path`", whole: true));
        Assert.Empty(UnknownInputs(Step, ActionInputs()));
        Assert.Empty(VersionProblems("`pac v2.13.1`, uses: actions/checkout@v4, `rust-v0.163.0`, PowerOps v1.0.0, uses: Chrome71/PowerOps@v1.0.0"));
        Assert.Empty(UnknownTools("`deploy_apply`, `mcp__powerops__deploy_apply`, `tool_timeout_sec`", ToolNames()));
    }

    [Fact]
    public void Wrong_text_fails()
    {
        var table = Page("docs/rules/README.md");

        Assert.Equal(["analyse", "deploy aply"], UnknownCommands("`powerops analyse`\n```sh\npowerops deploy aply x\n```"));
        Assert.Equal(["--nope", "--zzz"], UnknownFlags("`powerops analyze --nope`\n```sh\npowerops analyze x \\\n  --zzz  # a comment\n```"));
        Assert.Equal(["--fail-onn"], UnknownFlags("`--fail-onn error|warning|none`", whole: true));
        Assert.NotEmpty(RuleTableProblems(table.Replace("| [PO001](PO001.md) | error |", "| [PO001](PO001.md) | warning |")));
        Assert.NotEmpty(RuleTableProblems(table.Replace("| [PO014](PO014.md) | warning | Canvas app formula contains a hard-coded environment or SharePoint URL |\n", "")));
        Assert.Equal(["nope"], UnknownInputs(Step.Replace("path: x", "nope: 1"), ActionInputs()));
        Assert.Equal(["nope"], UnknownInputs("- name: x\n  uses: Chrome71/PowerOps@b4abce4cb00421c7017076de7b53e53a7ce063c7\n  with:\n    nope: 1\n", ActionInputs()));
        Assert.Contains("category", UndocumentedInputs(Step, ActionInputs()));
        Assert.DoesNotContain("category", UndocumentedInputs(Step + "The `category` input.", ActionInputs()));
        Assert.Equal(["deploy_aply", "plan_check"], UnknownTools("`deploy_aply` and `mcp__plugin_powerops_powerops__plan_check`", ToolNames()));
        Assert.Equal(["PowerOps@v1", "PowerOps v0.4.0"], VersionProblems("- uses: Chrome71/PowerOps@v1, shipped in PowerOps v0.4.0"));
    }

    // README, GITHUB-ACTION and the example workflows: the files a reader copies a pin from.
    private static IEnumerable<(string Name, string Text)> PinPages() =>
        Pages().Where(p => p.Name is "README.md" or "docs/GITHUB-ACTION.md" || (p.Name.StartsWith("docs/examples/", StringComparison.Ordinal) && p.Name.EndsWith(".yml", StringComparison.Ordinal)));

    // Placeholders, pins that are not a full commit SHA, and pins that name different commits.
    internal static List<string> PinProblems(IEnumerable<(string Name, string Text)> pages)
    {
        var all = pages.ToList();
        var pins = all.SelectMany(p => PowerOpsPin().Matches(p.Text).Select(m => (p.Name, Pin: m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value))).ToList();
        var problems = pins.Where(p => !Regex.IsMatch(p.Pin, "^[0-9a-f]{40}$") || p.Pin.All(c => c == '0')).Select(p => $"{p.Name}: {p.Pin} is not a full commit SHA").ToList();
        problems.AddRange(all.Where(p => p.Text.Contains("<full commit SHA>", StringComparison.Ordinal)).Select(p => $"{p.Name}: placeholder <full commit SHA>"));
        if (pins.Select(p => p.Pin).Distinct().Count() > 1)
        {
            problems.Add("the PowerOps pins name different commits: " + string.Join(", ", pins.Select(p => $"{p.Name}@{p.Pin[..Math.Min(7, p.Pin.Length)]}")));
        }

        return problems;
    }

    // The first sh fence of the README that clones PowerOps: one temp folder variable for the clone, the pack and the install, and a path for analyze.
    internal static List<string> QuickStartProblems(string readme)
    {
        var body = Fence().Matches(readme).Select(f => f.Groups[2].Value).FirstOrDefault(b => b.Contains("git clone", StringComparison.Ordinal));
        if (body is null)
        {
            return ["no snippet clones PowerOps"];
        }

        var lines = body.Split('\n').Select(l => TrailingComment().Replace(l, "").Trim()).ToList();
        string Line(string start) => lines.FirstOrDefault(l => l.StartsWith(start, StringComparison.Ordinal)) ?? "";
        var problems = new List<string>();
        if (!lines.Contains("po=\"$(mktemp -d)\""))
        {
            problems.Add("the folder is not made with po=\"$(mktemp -d)\"");
        }

        if (!Line("git clone").EndsWith(" \"$po/PowerOps\"", StringComparison.Ordinal))
        {
            problems.Add("the clone does not go into \"$po/PowerOps\"");
        }

        if (!Line("dotnet pack").Contains("\"$po/PowerOps/src/PowerOps.Cli\"", StringComparison.Ordinal) || !Line("dotnet pack").Contains("-o \"$po/PowerOps/artifacts\"", StringComparison.Ordinal))
        {
            problems.Add("the pack does not read and write under $po");
        }

        if (!Line("dotnet tool install").Contains("--source \"$po/PowerOps/artifacts\"", StringComparison.Ordinal))
        {
            problems.Add("the install does not use --source \"$po/PowerOps/artifacts\"");
        }

        if (!Regex.IsMatch(Line("powerops analyze"), @"^powerops analyze [^-\s]"))
        {
            problems.Add("analyze has no path");
        }

        return problems;
    }

    [Fact]
    public void Every_powerops_pin_is_one_full_commit_and_no_snippet_has_a_placeholder_sha()
    {
        var pages = PinPages().ToList();

        Assert.Contains(pages, p => p.Name.StartsWith("docs/examples/", StringComparison.Ordinal));
        Assert.Empty(PinProblems(pages));
        Assert.DoesNotContain(pages, p => Regex.IsMatch(p.Text, @"\buses: \S+@<|0{40}"));
    }

    [Fact]
    public void The_pin_check_catches_a_placeholder_a_short_pin_and_a_half_updated_set()
    {
        const string Sha = "df04828b945dbd2b8d3ee10361668a100ed72d90";
        var ok = ("a.md", $"git -C PowerOps checkout {Sha} # x\n- uses: Chrome71/PowerOps@{Sha}");

        Assert.Empty(PinProblems([ok]));
        Assert.NotEmpty(PinProblems([("a.yml", $"uses: Chrome71/PowerOps@{new string('0', 40)}")]));
        Assert.NotEmpty(PinProblems([("a.yml", "uses: Chrome71/PowerOps@df04828")]));
        Assert.NotEmpty(PinProblems([("a.md", "uses: azure/login@<full commit SHA>")]));
        Assert.NotEmpty(PinProblems([ok, ("b.yml", $"uses: Chrome71/PowerOps@{new string('a', 40)}")]));
        Assert.NotEmpty(PinProblems([("a.md", $"git -C PowerOps checkout {new string('b', 40)}"), ("b.yml", $"uses: Chrome71/PowerOps@{Sha}")]));
    }

    [Fact]
    public void The_readme_quick_start_clones_outside_the_checkout_and_gives_analyze_a_path()
    {
        var readme = Page("README.md");

        Assert.Empty(QuickStartProblems(readme));
        Assert.NotEmpty(QuickStartProblems(readme.Replace("git clone https://github.com/Chrome71/PowerOps.git \"$po/PowerOps\"", "git clone https://github.com/Chrome71/PowerOps.git")));
        Assert.NotEmpty(QuickStartProblems(readme.Replace("--source \"$po/PowerOps/artifacts\"", "--source PowerOps/artifacts")));
        Assert.NotEmpty(QuickStartProblems(readme.Replace("powerops analyze solutions --format", "powerops analyze --format")));
    }

    // Each page and the link it must hold; HANDOFF's is on its step 8 line, where a reader meets an apply that stops.
    private static readonly (string Page, string Link, string Line)[] Links =
    [
        ("docs/HANDOFF.md", "](RECOVERY.md", "8. **Import.**"), ("docs/examples/README.md", "](../RECOVERY.md", ""), ("docs/USE-WITH-AGENTS.md", "](HARNESS.md", ""),
        ("docs/HARNESS.md", "](RECOVERY.md", ""), ("README.md", "](docs/RECOVERY.md", ""), ("README.md", "](docs/HARNESS.md", ""),
    ];

    internal static List<string> LinkProblems(Func<string, string> page) =>
        [.. Links.Where(l => !page(l.Page).Split('\n').Any(x => x.StartsWith(l.Line, StringComparison.Ordinal) && x.Contains(l.Link, StringComparison.Ordinal))).Select(l => $"{l.Page} does not link {l.Link[2..]}")];

    // The backticked numbers of the "Exit codes:" sentence in the deploy apply section of COMMANDS.md.
    internal static List<string> ApplyExitCodes(string commands)
    {
        var section = commands.Split("\n## ").FirstOrDefault(s => s.StartsWith("deploy apply\n", StringComparison.Ordinal)) ?? "";
        var start = section.IndexOf("Exit codes:", StringComparison.Ordinal);
        return start < 0 ? [] : [.. Regex.Matches(section[start..].Split('\n')[0], @"`(\d+)`").Select(m => m.Groups[1].Value)];
    }

    // The runbook needs a table row (| `3` | ...) for each exit code of deploy apply and each row status of its schema, and names each
    // report status in an exit code's row. It checks that the rows exist, not what they say.
    internal static List<string> RecoveryProblems(string runbook, string commands, string schema)
    {
        var properties = JsonDocument.Parse(schema).RootElement.GetProperty("properties");
        static IEnumerable<string> Values(JsonElement e) => e.GetProperty("enum").EnumerateArray().Select(v => v.GetString()!);
        var codes = ApplyExitCodes(commands);
        var rows = codes.Concat(Values(properties.GetProperty("solutions").GetProperty("items").GetProperty("properties").GetProperty("import")));
        var lines = runbook.Split('\n');
        var exitRows = string.Join('\n', lines.Where(l => codes.Any(c => l.StartsWith($"| `{c}` |", StringComparison.Ordinal))));
        return [.. codes.Count == 0 ? ["no exit codes in the deploy apply section of COMMANDS.md"] : (string[])[],
            .. rows.Where(v => !lines.Any(l => l.StartsWith($"| `{v}` |", StringComparison.Ordinal))).Select(v => $"no row for `{v}`"),
            .. Values(properties.GetProperty("status")).Where(v => !exitRows.Contains($"`{v}`", StringComparison.Ordinal)).Select(v => $"`{v}` is in no exit code's row")];
    }

    private static string ApplySchema() => File.ReadAllText(Repo("docs", "schemas", "deploy-apply.schema.json"));

    [Fact]
    public void The_recovery_and_harness_pages_are_linked_and_the_runbook_covers_every_apply_outcome()
    {
        Assert.Contains(Pages(), p => p.Name == "docs/HARNESS.md");
        Assert.Empty(LinkProblems(Page));
        Assert.Contains("3", ApplyExitCodes(Page("docs/COMMANDS.md")));
        Assert.Empty(RecoveryProblems(Page("docs/RECOVERY.md"), Page("docs/COMMANDS.md"), ApplySchema()));
    }

    [Fact]
    public void The_recovery_checks_catch_a_missing_link_row_or_status()
    {
        var runbook = Page("docs/RECOVERY.md");
        var commands = Page("docs/COMMANDS.md");

        Assert.Equal(["docs/HANDOFF.md does not link RECOVERY.md"], LinkProblems(n => n == "docs/HANDOFF.md" ? Page(n).Replace("](RECOVERY.md", "](OTHER.md") + "\nSee [the runbook](RECOVERY.md).\n" : Page(n)));
        Assert.Equal(["docs/USE-WITH-AGENTS.md does not link HARNESS.md"], LinkProblems(n => n == "docs/USE-WITH-AGENTS.md" ? Page(n).Replace("](HARNESS.md", "](OTHER.md") : Page(n)));
        Assert.Equal(["no row for `unknown`"], RecoveryProblems(runbook.Replace("| `unknown` |", "| unknown |"), commands, ApplySchema()));
        Assert.Equal(["no row for `3`", "`failed` is in no exit code's row"], RecoveryProblems(runbook.Replace("| `3` |", "| 3 |"), commands, ApplySchema()));
        Assert.Equal(["no row for `4`"], RecoveryProblems(runbook, commands.Replace("Exit codes: `0`", "Exit codes: `4` a new outcome, `0`"), ApplySchema()));
        Assert.Equal(["`refused` is in no exit code's row"], RecoveryProblems(runbook.Replace("`refused`", "refused"), commands, ApplySchema()));
        Assert.Equal(["`planned` is in no exit code's row"], RecoveryProblems(runbook.Replace("| `0` | `planned` or `imported` |", "| `0` | `imported` |"), commands, ApplySchema()));
        Assert.Equal(["README.md does not link docs/HARNESS.md"], LinkProblems(n => n == "README.md" ? Page(n).Replace("](docs/HARNESS.md", "](docs/OTHER.md") : Page(n)));
        Assert.Contains("no exit codes in the deploy apply section of COMMANDS.md", RecoveryProblems(runbook, "", ApplySchema()));
    }

    // M95: with canvas packages out of Git, the canvas checks run on the deploy folder, and the ephemeral recipe is the exception.
    [Fact]
    public void The_action_page_runs_the_canvas_checks_on_the_deploy_folder_and_the_examples_name_the_exception()
    {
        var examples = Page("docs/examples/README.md");

        Assert.Contains("in a second use of the action with `path` on the deploy folder and its own `category`", Page("docs/GITHUB-ACTION.md"));
        Assert.Contains("This recipe is the exception to the default of [Hand-off step 3]", examples);
        Assert.DoesNotContain("`--packagetype Both`", examples);
    }

    // A reader, or an agent whose file reader cuts long lines, must reach the end of each line of the command reference.
    internal static List<string> LongLines(string text) =>
        [.. text.Split('\n').Select((l, i) => (l, i)).Where(x => x.l.Length > 1500).Select(x => $"line {x.i + 1} has {x.l.Length} characters")];

    [Fact]
    public void No_line_of_the_command_reference_is_longer_than_1500_characters()
    {
        Assert.Empty(LongLines(Page("docs/COMMANDS.md")));
        Assert.Equal(["line 2 has 1501 characters"], LongLines("short\n" + new string('x', 1501) + "\n" + new string('y', 1500)));
    }

    // What the verify role stated when it was evaluated (kept under its blob pin until a later role milestone).
    [Fact]
    public void The_verify_skill_names_what_diff_did_not_compare_when_the_role_was_evaluated()
    {
        var step = File.ReadAllLines(Repo("skills", "powerops-verify", "SKILL.md")).Single(l => l.StartsWith("3. `diff` compares", StringComparison.Ordinal));

        Assert.Contains("security roles, tables, columns, forms, views or app modules and their role maps", step, StringComparison.Ordinal);
    }

    private static IEnumerable<string> Leaves(Command command, string prefix) =>
        command.Subcommands.Count == 0 ? [prefix] : command.Subcommands.SelectMany(c => Leaves(c, prefix.Length == 0 ? c.Name : $"{prefix} {c.Name}"));

    // The README's command tables: one row per leaf command of the tree, so a new command can't miss the front door.
    internal static List<string> CommandRowProblems(string readme, IEnumerable<string> leaves)
    {
        var start = readme.IndexOf("\n## Commands\n", StringComparison.Ordinal);
        if (start < 0)
        {
            return ["no Commands section"];
        }

        var end = readme.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var rows = Regex.Matches(readme[start..(end < 0 ? readme.Length : end)], @"^\| \[`([a-z -]+)`\]", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        var problems = leaves.Where(l => !rows.Contains(l)).Select(l => $"no row for {l}").ToList();
        problems.AddRange(rows.GroupBy(r => r).Where(g => g.Count() > 1).Select(g => $"two rows for {g.Key}"));
        return problems;
    }

    [Fact]
    public void Every_command_has_one_row_in_the_readme_tables()
    {
        var leaves = Leaves(Tree, "").ToList();
        var readme = Page("README.md");

        Assert.Equal(24, leaves.Count);
        Assert.Empty(CommandRowProblems(readme, leaves));
        Assert.Equal(["no row for doctor"], CommandRowProblems(readme.Replace("| [`doctor`]", "| [`dr`]"), leaves));
        Assert.Equal(["two rows for rules"], CommandRowProblems(readme.Replace("| [`diff`]", "| [`rules`]"), leaves.Where(l => l != "diff")));
    }

    // The sample's result lines, as the release's sample README states them (WorkflowTests binds those to a real run).
    [Fact]
    public void The_readme_quotes_the_sample_result_lines_of_the_sample_readme()
    {
        var sample = File.ReadAllText(Repo(".github", "scripts", "sample-README.md")).Replace("\r\n", "\n");
        var lines = Regex.Matches(sample, @"last line is `([^`]+)`").Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Contains($"`{l}`", Page("README.md"), StringComparison.Ordinal));
    }
}