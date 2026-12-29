using System.Buffers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using PowerOps.Core.Drift;
using PowerOps.Core.Output;

namespace PowerOps.Core.Deploy;

/// <summary>The import that a hook call would run: the zip and settings paths and the environment exactly as the call wrote them, and whether it stages and upgrades.</summary>
public sealed partial record ImportCall(string Zip, string Environment, string? Settings, bool StageAndUpgrade)
{
    /// <summary>The largest hook input the gate reads, in bytes.</summary>
    public const int MaxInputBytes = 1_048_576;

    private const int MaxName = 100;
    private const string Gap = @"(?:[\s'""]|\\\r?\n)*";
    private const string Gap1 = @"(?:[\s'""]|\\\r?\n)+";

    // msagent's options, each after a gap, with the true or false its recursive bool switches take; atomic, so a long run of dashes can't backtrack.
    private const string Opts = $@"(?>(?:{Gap1}-[^\s'""\\]*(?:{Gap1}(?:true|false)(?![\w-]))?)*)";

    private const string RouteModelApps = "model-apps' solution-settings.js import builds its own import request, so its options can't be checked";
    private const string RoutePowerPages = "power-pages' import-solution sends the zip in a request body, so its zip and environment can't be checked";
    private const string RoutePipeline = "pac pipeline deploy has no zip, and its target is a pipeline stage";
    private const string RouteTemplate = "create-site's template import imports a template solution that no plan holds, and overwrites unmanaged customizations";
    private const string RoutePackage = "pac package deploy imports a package that no plan holds";
    private const string RouteUpgrade = "pac solution upgrade applies a staged upgrade that no plan holds";
    private const string RoutePcf = "pac pcf push imports a solution that no plan holds";
    private const string RouteApplication = "pac application install installs an application that no plan holds";
    private const string RouteCode = "pac code push pushes an app that no plan holds";
    private const string RouteCatalog = "pac catalog install installs a catalog item that no plan holds";
    private const string RouteAppPackage = "pac app-management install-application-package installs an application package that no plan holds";
    private const string RoutePaPush = "pa app push publishes an app that no plan holds";
    private const string RoutePagesUpload = "pac pages upload uploads a site that no plan holds";
    private const string RoutePagesCodeSite = "pac pages upload-code-site uploads a site that no plan holds";
    private const string RoutePagesMigrate = "pac pages migrate-datamodel migrates a site's data model, which no plan holds";
    private const string RouteGenpage = "pac model genpage upload publishes a page that no plan holds";
    private const string RouteCopilotPush = "pac copilot push changes a live agent that no plan holds";
    private const string RouteCopilotPublish = "pac copilot publish publishes an agent that no plan holds";
    private const string RouteCopilotInit = "pac copilot init may import a solution that no plan holds";
    private const string RouteManageAgent = "copilot-studio's manage-agent push and publish change an agent that no plan holds";
    private const string RouteMsagent = "msagent agent deploy and agent package upload send an agent that no plan holds to an environment";
    private const string RouteSettingsApply = "powerops settings apply --apply imports a zip that no review check covers";
    private const string RouteDeployApply = "powerops deploy apply --apply without --require-reviews imports even when no review covers the zip";
    private const string RoutePluginPush = "pac plugin push updates a plug-in that no plan holds";
    private const string RouteDataImport = "pac data import writes records that no plan holds";
    private const string RouteSolutionDelete = "pac solution delete deletes a solution, which no plan holds";
    private const string RouteSolutionPublish = "pac solution publish publishes customizations that no plan holds";
    private const string RouteConnectorCreate = "pac connector create creates a connector that no plan holds";
    private const string RouteDeleteAndPromote = "DeleteAndPromote applies a staged upgrade that no plan holds";
    private const string RoutePlanSignOff = "powerops plan sign-off records the person's sign-off, which an agent never gives";

    private const string CantRead = "the command holds an import that the gate can't read";
    private const string Stray = "the command has a word the gate doesn't read";
    private const string PathHint = "must be a literal absolute path (no $, backtick, escape, ~ or wildcard)";
    private const string AnsiC = "the command has a $'...' word with an escape, which the gate can't read";
    private const string Alone = "an import, or a deploy apply or settings apply call, must be the only command (no ;, &&, ||, &, |, newline or parentheses)";

    private static readonly string[] Routes = [RouteModelApps, RoutePowerPages, RoutePipeline, RouteTemplate, RoutePackage, RouteUpgrade, RoutePcf, RouteApplication, RouteCode, RouteCatalog, RouteAppPackage, RoutePaPush, RoutePagesUpload, RoutePagesCodeSite, RoutePagesMigrate, RouteGenpage, RouteCopilotPush, RouteCopilotPublish, RouteCopilotInit, RouteManageAgent, RouteMsagent, RouteSettingsApply, RouteDeployApply, RoutePluginPush, RouteDataImport, RouteSolutionDelete, RouteSolutionPublish, RouteConnectorCreate, RouteDeleteAndPromote, RoutePlanSignOff];

    // Programs that run another command from their arguments or input: the gate can't read what they run, so a command holding one blocks when it names pac or holds a marker.
    private static readonly string[] Wrappers = ["sh", "bash", "zsh", "dash", "ksh", "fish", "eval", "xargs", "env", "sudo", "doas", "exec", "nohup", "time", "timeout", "nice", "stdbuf", "watch", "pwsh", "powershell", "cmd"];

    // Wrappers whose string arguments can be re-evaluated by a nested shell, so single quotes in the outer command do not prevent variable/command expansion.
    private static readonly string[] EvalWrappers = ["sh", "bash", "zsh", "dash", "ksh", "fish", "eval", "watch", "pwsh", "powershell", "cmd"];

    // Non-Power-Platform CLIs whose own option values may legitimately use variable expansion before a shared subcommand phrase (`sf -o "$ORG" data import tree`).
    private static readonly string[] SafeWriteClis = ["sf", "docker", "git", "gh"];

    // Shell keywords and builtins that immediately precede an inner command word in the same tokenized segment (`if $P ...`, `while ! $P ...`, `if ...; then cmd`).
    private static readonly string[] CommandPrefixes = ["if", "while", "until", "then", "do", "else", "elif", "!", "coproc", "command", "builtin", "setsid"];

    private static readonly Dictionary<string, string> Canonical = new(StringComparer.Ordinal)
    {
        ["--path"] = "--path",
        ["-p"] = "--path",
        ["--environment"] = "--environment",
        ["-env"] = "--environment",
        ["--settings-file"] = "--settings-file",
        ["--stage-and-upgrade"] = "--stage-and-upgrade",
        ["-up"] = "--stage-and-upgrade",
        ["--async"] = "--async",
        ["-a"] = "--async",
        ["--max-async-wait-time"] = "--max-async-wait-time",
        ["-wt"] = "--max-async-wait-time",
    };

    // Pac's MCP tools that write to a tenant and that no plan holds, by the end of the tool name; Codex turns the - of a tool name into _.
    private static readonly (string Suffix, string Route)[] McpRoutes =
    [
        ("__pages_upload", RoutePagesUpload),
        ("__pages_upload-code-site", RoutePagesCodeSite),
        ("__pages_upload_code_site", RoutePagesCodeSite),
        ("__copilot_publish", RouteCopilotPublish),
        ("__model_genpage_upload", RouteGenpage),
        ("__app-management_install-application-package", RouteAppPackage),
        ("__app_management_install_application_package", RouteAppPackage),
    ];

    // The options of powerops deploy apply and settings apply, true for a switch; a Cli test keeps them equal to the commands' own.
    internal static readonly Dictionary<string, bool> DeployApplyOptions = new(StringComparer.Ordinal) { ["--target"] = false, ["--format"] = false, ["--out"] = false, ["--github-run"] = false, ["--apply"] = true, ["--require-reviews"] = true };
    internal static readonly Dictionary<string, bool> SettingsApplyOptions = new(StringComparer.Ordinal) { ["--settings"] = false, ["--target"] = false, ["--format"] = false, ["--apply"] = true };

    private static readonly string[] Switches = ["--stage-and-upgrade", "--async"];
    private static readonly string[] McpKeys = ["--path", "--environment", "--settings-file", "--stage-and-upgrade", "--async", "--max-async-wait-time"];

    private sealed record Word(string Value, string Raw, bool Literal, bool Redirect);

    private sealed record Segment(Word[] Words, int Start, int End);

    private sealed record Given(string Value, bool Literal);

    // settings apply and deploy apply mark PowerOps's own imports (decision 74): text the gate doesn't read as a powerops call blocks like a pac import.
    [GeneratedRegex($"solution{Gap}import|solution{Gap}upgrade|pipeline{Gap}deploy|package{Gap}deploy|solution-settings\\.js|import-template-solution|encode-solution-file|ImportSolution|StageAndUpgrade|DeployPackageAsync|RetryFailedDeploymentAsync|(?<!\\w)(?:pcf{Gap}push|application{Gap}install|code{Gap}push|catalog{Gap}install|(?:apps?{Gap}push|(?:pages|powerpages|paportal){Gap}(?:upload|migrate-datamodel)|genpage{Gap}upload|copilot{Gap}(?:push|publish|init)|(?<![\\w-])agent{Opts}{Gap}(?:deploy|package{Opts}{Gap}upload))(?!\\w))|install-application-package|Import-CrmSolution|manage-agent\\.bundle|(?<![\\w-])(?:settings|deploy){Gap}apply(?![\\w-])|DeleteAndPromote|UninstallSolution|PublishAllXml|PublishXml", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Markers();

    // Every disjunct of Markers() requires at least one of these contiguous ASCII substrings (case-insensitive).
    private static readonly SearchValues<string> MarkerVerbs = SearchValues.Create(
        ["import", "upgrade", "deploy", "solution-settings.js", "encode-solution-file", "push", "install", "upload", "migrate-datamodel", "publish", "init", "manage-agent.bundle", "apply", "deleteandpromote", "uninstallsolution"],
        StringComparison.OrdinalIgnoreCase);

    private static bool MatchesMarker(string text) =>
        (!Ascii.IsValid(text) || text.AsSpan().ContainsAny(MarkerVerbs)) && Markers().IsMatch(text);

    // An optional fd number and a redirection operator, then nothing, &digit or a plain target: a redirection that holds no word the shell would expand.
    [GeneratedRegex(@"^[0-9]*(?:>>|&>|>|<)(?:&[0-9]|[A-Za-z0-9/._-]*)$")]
    private static partial Regex PlainRedirect();

    // A $'...' word holding a backslash: its escapes (\x70, \160, \u0070) can spell any text.
    [GeneratedRegex(@"\$'[^']*\\")]
    private static partial Regex AnsiCEscape();

    // pac, or the NuGet package that dnx runs as pac.
    [GeneratedRegex(@"(?<!\w)(?:pac(?:\.exe)?|Microsoft\.PowerApps\.CLI(?:\.Tool)?)(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PacWord();

    // pac's write subcommands and powerops plan sign-off are common words elsewhere (docker plugin push, sf data import, a commit message), so they count only in a segment that names pac or powerops,
    // or whose command word the shell builds; in PowerShell, only in a command that names pac or powerops or holds a variable or subexpression.
    [GeneratedRegex($"(?<![\\w-])(?:solution{Gap1}(?:delete|publish)|plugin{Gap1}push|data{Gap1}import|connector{Gap1}create)(?![\\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PacWrites();

    [GeneratedRegex($"(?<![\\w-])plan{Gap1}sign-off(?![\\w-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SignOff();

    [GeneratedRegex(@"(?<!\w)powerops(?:\.exe)?(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PowerOpsWord();

    // The Dataverse Web API actions that write outside any plan, wherever they are named.
    [GeneratedRegex("DeleteAndPromote|UninstallSolution|PublishAllXml|PublishXml", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WebApiActions();

    // A PowerShell variable or subexpression ($x, ${x}, $(...), $env:x), which can hold pac or powerops.
    [GeneratedRegex(@"\$[\w{(:]")]
    private static partial Regex PowerShellVariable();

    // A shell function definition, f() or f ( ), whose body can run pac under another name.
    [GeneratedRegex(@"\(\s*\)")]
    private static partial Regex FunctionDefinition();

    // A %XX escape, which a Web API URL decodes: Import%53olution is ImportSolution.
    [GeneratedRegex("%[0-9A-Fa-f]{2}")]
    private static partial Regex PercentEscape();

    // A brace group with no space in it, which the shell expands: {imp,}ort is import.
    [GeneratedRegex(@"\{[^{}\s]*\}")]
    private static partial Regex BraceGroup();

    // What the shell drops when it joins a word: quotes (and the $ of $'...' and $"..."), backslashes and braces.
    [GeneratedRegex(@"\$(?=['""])|[""'\\{}]")]
    private static partial Regex Joiners();

    // What PowerShell drops when it joins strings: + between them, quotes, backticks, parentheses and brackets.
    [GeneratedRegex(@"\s*\+\s*|[""'`()\[\]]")]
    private static partial Regex PowerShellJoiners();

    // NAME= or NAME+= in a word's raw text: a shell assignment, which a quoted or escaped name is not.
    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*\+?=")]
    private static partial Regex Assignment();

    // Unmodeled bash case/esac keywords that alter paren/pipeline structure in a prefix containing '|'.
    [GeneratedRegex(@"\b(?:case|esac)\b", RegexOptions.NonBacktracking)]
    private static partial Regex CaseKeyword();

    // Standalone display-only single-quoted cat heredoc with no pipelines, redirections, or command substitution in the delimiter.
    [GeneratedRegex(@"^[ \t]*cat[ \t]+<<(-?)[ \t]*'([A-Za-z0-9_.-]+)'[ \t]*\n", RegexOptions.NonBacktracking)]
    private static partial Regex DisplayOnlyQuotedCatHeredoc();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.-])(?:sh|bash|zsh|dash|ksh|fish|eval|watch|pwsh|powershell|cmd)(?:\.exe)?(?![A-Za-z0-9_.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EvalWrapperWord();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.-])eval(?![A-Za-z0-9_.-])|(?<!\S)-[A-Za-z]*s(?:\s|$|[)\]`""'])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EvalOrStdinFlag();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.-])env\s+-[A-Za-z0-9]*S(?:\s|$|[)\]`""'])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EnvSplitInSubst();

    private static readonly HashSet<string> EnvMutators = new(StringComparer.Ordinal)
    {
        "export", "declare", "typeset", "readonly", "local", "env", "read", "printf", "mapfile", "readarray",
        "getopts", "for", "select", "eval", "source", ".", "exec", "command", "builtin", "set", "let", "trap", "function",
    };

    [GeneratedRegex(@"\b(?:BASH_ENV|ENV)\b", RegexOptions.CultureInvariant)]
    private static partial Regex StartupEnvVarName();

    [GeneratedRegex(@"\$\{(?:BASH_ENV|ENV):?=", RegexOptions.CultureInvariant)]
    private static partial Regex StartupEnvParamAssign();

    [GeneratedRegex(@"^(?:python(?:[23](?:\.\d+t?)?)?|py|pypy3?|perl(?:\d+(?:\.\d+)*)?|ruby(?:[\d.]+)?|php(?:[\d.]+)?|lua(?:[\d.]+)?|node\d+|deno|bun|bunx|nodejs|tsx|ts-node|osascript|[gm]?awk)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InterpreterWrapper();

    private static bool IsInterpreterWrapper(string name) => InterpreterWrapper().IsMatch(name);

    // Launchers that wrap another command without being shell eval wrappers themselves: unwind them so an inner interpreter/node/npx/pac call is still detected.
    private static readonly string[] LauncherWrappers = ["uv", "uvx", "pipx", "poetry", "find", "parallel", "dotnet", "dnx", "pnpm", "pnpx", "yarn", "corepack", "bwrap", "strace", "flock", "ionice", "taskset"];

    [GeneratedRegex(@"(^|[^A-Za-z0-9_])(?:rb|br|rf|fr|[rbfu])(\\*['""])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex PythonStringPrefix();

    [GeneratedRegex(@"\\*['""`](?:\s*[\)\]])*\s*,\s*(?:[\[\(]\s*)*(?:rb|br|rf|fr|[rbfu])?\\*['""`]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ListSeparator();

    [GeneratedRegex(@"\\*['""`]\s*\]\s*\+\s*\[\s*(?:rb|br|rf|fr|[rbfu])?\\*['""`]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex ListConcat();

    [GeneratedRegex(@"\\*['""`](?:\s*(?:\+|\.\.?)\s*|\s+)(?:rb|br|rf|fr|[rbfu])?\\*['""`]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex StringConcat();

    private static string DeList(string text)
    {
        var stripped = PythonStringPrefix().Replace(text, "$1$2");
        if (stripped.IndexOf('+') >= 0)
        {
            stripped = ListConcat().Replace(stripped, " ");
        }

        return stripped.IndexOf(',') >= 0 ? ListSeparator().Replace(stripped, " ") : stripped;
    }

    private static string JoinStringConcat(string text)
    {
        var stripped = PythonStringPrefix().Replace(text, "$1$2");
        return stripped.IndexOfAny(['\'', '"', '`']) >= 0 ? StringConcat().Replace(stripped, "") : stripped;
    }

    // The text as the shell would join its words, so a quote, a backslash or a brace group can't split a marker (sol""ution, p\\ac, {imp,}ort),
    // then percent-decoded twice as a URL would be (%2553 is %53 is S); only for finding markers.
    private static string Normalize(string text)
    {
        var unescaped = text.IndexOf("\\\n", StringComparison.Ordinal) >= 0 ? text.Replace("\\\n", "", StringComparison.Ordinal) : text;
        var unbraced = unescaped.IndexOf('{') >= 0 ? BraceGroup().Replace(unescaped, m => m.Value.Replace(",", "", StringComparison.Ordinal)) : unescaped;
        var joined = Joiners().Replace(unbraced, "");
        return joined.IndexOf('%') >= 0 ? Decode(Decode(joined)) : joined;
    }

    private static string Decode(string text) => text.IndexOf('%') >= 0 ? PercentEscape().Replace(text, m => ((char)Convert.ToInt32(m.Value[1..], 16)).ToString()) : text;

    private static bool HasMarker(string text)
    {
        if (Marks(text))
        {
            return true;
        }

        var normalized = Normalize(text);
        return !string.Equals(normalized, text, StringComparison.Ordinal) && Marks(normalized);
    }

    private static bool Marks(string text) =>
        MatchesMarker(text) || (PacWrites().IsMatch(text) && PacWord().IsMatch(text)) || (SignOff().IsMatch(text) && PowerOpsWord().IsMatch(text));

    // On Windows two slashes or backslashes in any mix (\\host, /\host, \\?\, \\.\) open another host or a device, which can send the user's NTLM credentials; on Unix // is / and /\x is a root file named \x, so nothing real is lost.
    public static bool IsNetworkPath(string value) => value.Length >= 2 && value[0] is '/' or '\\' && value[1] is '/' or '\\';

    /// <summary>A text for stderr: cleaned of control characters and cut to 100 characters.</summary>
    public static string Printable(string text)
    {
        var clean = TextReport.Clean(text);
        return clean.Length <= MaxName ? clean : clean[..(char.IsHighSurrogate(clean[MaxName - 1]) ? MaxName - 1 : MaxName)];
    }

    /// <summary>Reads a hook's JSON input (UTF-8). Pure: no file, process or network access.</summary>
    public static ImportRead Read(byte[] input)
    {
        try
        {
            return ReadInput(input);
        }
        catch (InvalidOperationException)
        {
            // GetString throws for a string that is not valid Unicode (a lone surrogate escape).
            return Blocked("the hook input is not JSON");
        }
    }

    private static ImportRead.Blocked Blocked(string line) => new([line], true);

    private static ImportRead ReadInput(byte[] input)
    {
        if (input.Length > MaxInputBytes)
        {
            return Blocked("the hook input is larger than 1 MB");
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(input, new JsonDocumentOptions { AllowDuplicateProperties = false });
        }
        catch (JsonException)
        {
            try
            {
                JsonDocument.Parse(input).Dispose();
            }
            catch (JsonException)
            {
                return Blocked("the hook input is not JSON");
            }

            return Blocked("a key appears twice in the hook input");
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("tool_name", out var nameElement) || nameElement.ValueKind != JsonValueKind.String)
            {
                return Blocked("the hook input has no tool_name");
            }

            var tool = nameElement.GetString()!;
            if (tool.StartsWith("mcp__", StringComparison.Ordinal) && McpRoutes.FirstOrDefault(r => tool.EndsWith(r.Suffix, StringComparison.Ordinal)).Route is { } route)
            {
                return new ImportRead.Blocked([route], false);
            }

            var shell = tool is "Bash" or "PowerShell" or "Monitor";
            var mcp = tool.StartsWith("mcp__", StringComparison.Ordinal) && tool.EndsWith("__solution_import", StringComparison.Ordinal);
            if (!shell && !mcp)
            {
                return new ImportRead.NotImport();
            }

            if (!root.TryGetProperty("tool_input", out var toolInput) || toolInput.ValueKind != JsonValueKind.Object)
            {
                return Blocked("the hook input has no tool_input object");
            }

            if (!shell)
            {
                return ReadMcp(toolInput);
            }

            if (!toolInput.TryGetProperty("command", out var command))
            {
                // A Monitor watch with a ws object and no command runs no shell.
                return tool == "Monitor" ? new ImportRead.NotImport() : Blocked("the hook input has no command string");
            }

            return command.ValueKind == JsonValueKind.String
                ? ReadShell(command.GetString()!, tool == "PowerShell")
                : Blocked("the hook input has no command string");
        }
    }

    private static ImportRead Result(List<string> lines, ImportCall? call) =>
        lines.Count > 0
            ? new ImportRead.Blocked([.. lines.Distinct()], lines.Any(l => !Routes.Contains(l)))
            : call is null ? new ImportRead.NotImport() : new ImportRead.Check(call);

    // ---- MCP --------------------------------------------------------------------------------------------------

    private static ImportRead ReadMcp(JsonElement toolInput)
    {
        var lines = new List<string>();
        var given = new Dictionary<string, Given>(StringComparer.Ordinal);
        foreach (var property in toolInput.EnumerateObject())
        {
            var name = property.Name;
            if (name == "mcp_server")
            {
                continue;
            }

            if (!McpKeys.Contains(name))
            {
                lines.Add($"the gate doesn't read {Printable(name)}");
            }
            else if (property.Value.ValueKind != JsonValueKind.String)
            {
                lines.Add($"{name} must be a string");
            }
            else if (name == "--stage-and-upgrade" && property.Value.GetString() != "true")
            {
                lines.Add($"{name} must be \"true\"");
            }
            else if (name == "--async" && property.Value.GetString() is not ("true" or "false"))
            {
                lines.Add($"{name} must be \"true\" or \"false\"");
            }
            else if (name is "--path" or "--settings-file" && (property.Value.GetString()!.StartsWith('-') || !property.Value.GetString()!.All(c => char.IsLetterOrDigit(c) || c is '/' or '\\' or ':' or '.' or '_' or '-' or '~')))
            {
                // A free-form string could carry another pac flag, quotes or shell syntax if pac's server builds a command line from it.
                // ~ is for Windows short names (RUNNER~1); the path is fully qualified, so it can't lead.
                lines.Add($"{name} must hold only letters, digits and / \\ : . _ - ~, and not start with '-'");
            }
            else
            {
                given[name] = new Given(property.Value.GetString()!, true);
            }
        }

        return Result(lines, Finish(given, lines));
    }

    // ---- shell ------------------------------------------------------------------------------------------------

    private static ImportRead ReadShell(string command, bool powershell)
    {
        if (powershell)
        {
            // String concatenation ('pa'+'c'), backtick escapes, and comma-separated argument lists are joined in both orders.
            var concatenated = Normalize(PowerShellJoiners().Replace(command, ""));
            var delisted = DeList(command);
            var delistedConcat = Normalize(PowerShellJoiners().Replace(delisted, ""));
            var concatDelisted = Normalize(PowerShellJoiners().Replace(DeList(JoinStringConcat(command)), ""));
            var same = string.Equals(concatenated, command, StringComparison.Ordinal);
            var delistedSame = string.Equals(delistedConcat, command, StringComparison.Ordinal);
            var concatDelistedSame = string.Equals(concatDelisted, command, StringComparison.Ordinal);
            var writes = PacWrites().IsMatch(command)
                || (!same && PacWrites().IsMatch(concatenated))
                || (!delistedSame && PacWrites().IsMatch(delistedConcat))
                || (!concatDelistedSame && PacWrites().IsMatch(concatDelisted))
                || SignOff().IsMatch(command)
                || (!same && SignOff().IsMatch(concatenated))
                || (!delistedSame && SignOff().IsMatch(delistedConcat))
                || (!concatDelistedSame && SignOff().IsMatch(concatDelisted));
            return HasMarker(command)
                || PacWord().IsMatch(command)
                || (!same && (Marks(concatenated) || PacWord().IsMatch(concatenated)))
                || (!delistedSame && (Marks(delistedConcat) || PacWord().IsMatch(delistedConcat)))
                || (!concatDelistedSame && (Marks(concatDelisted) || PacWord().IsMatch(concatDelisted)))
                || (writes && PowerShellVariable().IsMatch(command))
                ? new ImportRead.Blocked(["imports are read only in Bash commands, not in PowerShell"], true)
                : new ImportRead.NotImport();
        }

        if (IsDisplayOnlyQuotedCatHeredoc(command))
        {
            var normalized = Normalize(command);
            if (!MatchesMarker(command)
                && (string.Equals(normalized, command, StringComparison.Ordinal) || !MatchesMarker(normalized))
                && !WebApiActions().IsMatch(normalized)
                && !(PacWrites().IsMatch(command) && PacWord().IsMatch(command))
                && !(PacWrites().IsMatch(normalized) && PacWord().IsMatch(normalized)))
            {
                return new ImportRead.NotImport();
            }
        }

        var segments = Tokenize(command, out var unclosed);
        var lines = new List<string>();
        if (AnsiCEscape().IsMatch(command))
        {
            lines.Add(AnsiC);
        }

        var recognized = new HashSet<Segment>();
        var unrecognizedRunnerSegments = new List<Segment>();
        var built = new HashSet<Segment>();
        var imports = new List<Segment>();
        var applies = new List<Segment>();
        var rest = command.ToCharArray();
        var hasExpansion = command.Contains('$') || command.Contains('`');
        var maySetStartupEnv = unclosed || MaySetStartupEnvVar(segments);
        var (candidate, wrapped, evalReadsInput, certHasSubst) = (false, false, false, false);
        foreach (var segment in segments)
        {
            var words = segment.Words;

            // The shell joins backslash-newline pairs first; the program is never taken from an assignment word.
            var assigned = words.TakeWhile(w => Assignment().IsMatch(w.Raw.Replace("\\\n", ""))).Count();
            var program = assigned == 0 ? FileName(words[0].Value).ToLowerInvariant() : "";
            var run = words.Take(assigned).All(w => w.Literal) ? words[assigned..] : [];
            var bin = run.Length > 0 ? Bin(FileName(run[0].Value).ToLowerInvariant()) : "";

            // The word the shell runs, read as the shell would join it, whatever the assignments before it hold.
            var shellWords = words[assigned..];
            var baseRun = shellWords.Length > 0 ? BaseName(shellWords[0].Raw) : "";
            var progIdx = UnwindToProgramIndex(words, out var progUnsure, out var wrapperStart);
            var progRun = progIdx < words.Length ? BaseName(words[progIdx].Raw) : "";
            var codeAppsEnvPush = assigned == 0 && IsCodeAppsEnvPaPush(words);
            if (!codeAppsEnvPush)
            {
                wrapped |= Wrappers.Contains(baseRun) || Wrappers.Contains(progRun) || baseRun == "parallel" || progRun == "parallel"
                    || IsInterpreterWrapper(baseRun) || IsInterpreterWrapper(progRun)
                    || (progUnsure && wrapperStart >= 0 && words.Skip(wrapperStart + 1).Any(w =>
                    {
                        var tail = BaseName(w.Raw);
                        return Wrappers.Contains(tail) || IsInterpreterWrapper(tail) || tail == "node" || Bin(tail) == "npx";
                    }));
            }

            if (baseRun == "node" || progRun == "node" || Bin(baseRun) == "npx" || Bin(progRun) == "npx")
            {
                unrecognizedRunnerSegments.Add(segment);
            }

            if (!wrapped && hasExpansion)
            {
                wrapped = words.Any(w => WordRunsQuotedWrapper(w));
            }

            if (!evalReadsInput && hasExpansion
                && RunsEvalWrapper(segment, out var evalIdx)
                && (EvalWrapperReadsDynamicScript(segment, evalIdx)
                    || HasOpenPipeFeeding(command, segment.Start, skipCrudeHeuristic: IsLiteralNoOpEval(command, segment, evalIdx, maySetStartupEnv))))
            {
                evalReadsInput = true;
            }

            // A command word the shell builds ($CMD, ${P}c, `}` split out of `${...}`, or after shell prefixes `if`/`while`/`until`/`then`/`do`/`!`/`builtin`/`setsid`/`command`/`{`/wrappers) can be pac or powerops. Bare `[`, `[[` and `{` are shell syntax tokens, not dynamic words.
            if ((shellWords.Length > 0 && ((!shellWords[0].Literal && !IsBracketTest(shellWords[0])) || Previous(command, segment.Start) == ')' || (shellWords.Length > 1 && shellWords[0].Raw.StartsWith('}') && shellWords.Skip(1).Any(w => !w.Redirect))))
                || (progIdx < words.Length && !words[progIdx].Literal && !IsBracketTest(words[progIdx]))
                || (progUnsure && wrapperStart >= 0 && words.Skip(wrapperStart + 1).Any(w => !w.Literal && !IsBracketTest(w))))
            {
                built.Add(segment);
            }
            if (program is "pac" or "pac.exe")
            {
                candidate = true;
                recognized.Add(segment);
                if (words.Take(3).Any(w => !w.Literal))
                {
                    lines.Add(CantRead);
                    continue;
                }

                switch (string.Join(' ', words.Skip(1).Take(2).Select(w => w.Value.ToLowerInvariant())))
                {
                    case "solution import":
                        imports.Add(segment);
                        break;
                    case "solution upgrade":
                        lines.Add(RouteUpgrade);
                        break;
                    case "package deploy":
                        lines.Add(RoutePackage);
                        break;
                    case "pipeline deploy":
                        lines.Add(RoutePipeline);
                        break;
                    case "pcf push":
                        lines.Add(RoutePcf);
                        break;
                    case "application install":
                        lines.Add(RouteApplication);
                        break;
                    case "code push":
                        lines.Add(RouteCode);
                        break;
                    case "catalog install":
                        lines.Add(RouteCatalog);
                        break;
                    case "app-management install-application-package":
                        lines.Add(RouteAppPackage);
                        break;
                    case "pages upload" or "powerpages upload" or "paportal upload":
                        lines.Add(RoutePagesUpload);
                        break;
                    case "pages upload-code-site" or "powerpages upload-code-site" or "paportal upload-code-site":
                        lines.Add(RoutePagesCodeSite);
                        break;
                    case "pages migrate-datamodel" or "powerpages migrate-datamodel" or "paportal migrate-datamodel":
                        lines.Add(RoutePagesMigrate);
                        break;
                    case "copilot push":
                        lines.Add(RouteCopilotPush);
                        break;
                    case "copilot publish":
                        lines.Add(RouteCopilotPublish);
                        break;
                    case "copilot init":
                        lines.Add(RouteCopilotInit);
                        break;
                    case "plugin push":
                        lines.Add(RoutePluginPush);
                        break;
                    case "data import":
                        lines.Add(RouteDataImport);
                        break;
                    case "solution delete":
                        lines.Add(RouteSolutionDelete);
                        break;
                    case "solution publish":
                        lines.Add(RouteSolutionPublish);
                        break;
                    case "connector create":
                        lines.Add(RouteConnectorCreate);
                        break;
                    // A site-settings write of the preview group pac power-pages, unrouted by decision Q1 of M85; a pass must hold no command substitution and no marker.
                    case "power-pages upload-certificate" when words.Length > 2:
                        if (HasMarker(string.Join(' ', words.Skip(3).Select(w => w.Value))))
                        {
                            lines.Add(CantRead);
                        }
                        else if (HasCommandSubstitution(words))
                        {
                            certHasSubst = true;
                        }

                        break;
                    case "model genpage" when words.Length > 3 && (!words[3].Literal || words[3].Value.Equals("upload", StringComparison.OrdinalIgnoreCase)):
                        lines.Add(words[3].Literal ? RouteGenpage : CantRead);
                        break;
                    default:
                        // An option before the subcommand must not hide an import.
                        if (HasMarker(Join(segment)))
                        {
                            lines.Add(CantRead);
                        }

                        break;
                }
            }
            else if (program is "msagent" or "msagent.exe" || (progIdx < words.Length && progRun == "msagent"))
            {
                var directMsagent = program is "msagent" or "msagent.exe";
                var msIdx = directMsagent ? 0 : progIdx;
                recognized.Add(segment);
                if (MsagentLine(command, segment, msIdx) is { } line)
                {
                    lines.Add(directMsagent ? line : CantRead);
                }
            }
            else if (program is "node" or "node.exe" && words.Length >= 2)
            {
                var verb = words.Length >= 3 ? words[2].Value : "";

                // A recognized segment's text is not scanned for markers, so a pass must hold no command substitution (in any word, including words[1]) and no marker in words[2..].
                var clean = !HasCommandSubstitution(words) && !HasMarker(string.Join(' ', words.Skip(2).Select(w => w.Value)));
                switch (FileName(words[1].Value).ToLowerInvariant())
                {
                    case "solution-settings.js" when verb == "import":
                        lines.Add(RouteModelApps);
                        break;
                    case "solution-settings.js" when verb == "template":
                        if (!clean)
                        {
                            lines.Add(CantRead);
                        }

                        break;
                    case "manage-agent.bundle.js" when verb is "push" or "publish":
                        lines.Add(RouteManageAgent);
                        break;
                    case "manage-agent.bundle.js" when verb is "pull" or "clone" or "changes" or "validate" or "list-agents" or "list-envs" or "auth":
                        if (!clean)
                        {
                            lines.Add(CantRead);
                        }

                        break;
                    case "encode-solution-file.js":
                        lines.Add(RoutePowerPages);
                        break;
                    case "import-template-solution.js":
                        lines.Add(RouteTemplate);
                        break;
                    default:
                        continue;
                }

                recognized.Add(segment);
            }
            else if (codeAppsEnvPush)
            {
                lines.Add(RoutePaPush);
                recognized.Add(segment);
            }
            else if (bin is "pa" or "power-apps" or "npx")
            {
                // npx runs the package named by its first word that isn't an option.
                var read = (bin == "npx" ? run.Skip(1).SkipWhile(w => w.Value.StartsWith('-')) : run).Select(w => w.Value.ToLowerInvariant()).ToArray();
                if (read is [var first, .. var after] && ((Bin(FileName(first)) == "pa" && after is ["app", "push", ..]) || (Bin(FileName(first)) == "power-apps" && after is ["push", ..])))
                {
                    lines.Add(RoutePaPush);
                    recognized.Add(segment);
                }
            }
            else if (program is "powerops" or "powerops.exe")
            {
                recognized.Add(segment);

                // The shell goes on past a ( that ends the segment, as in <(...), =(...) or a glob qualifier, and a ) before it can close a $(...) that runs it.
                var cut = Next(command, segment.End) == '(' || Previous(command, segment.Start) == ')';
                if ((cut ? CantRead : ReadPowerOps(words)) is { } line)
                {
                    lines.Add(line);
                }
                else if (words.Length > 2 && words[1].Value.ToLowerInvariant() is "settings" or "deploy" && words[2].Value.Equals("apply", StringComparison.OrdinalIgnoreCase))
                {
                    applies.Add(segment);
                }
            }
            else if (shellWords.Length > 0 && !shellWords[0].Literal && baseRun == "pac")
            {
                // A program word that the shell joins into pac, such as {pac,}, runs pac unread.
                lines.Add(CantRead);
            }
        }

        // Every marker must sit in a recognized segment: what is left after their text is removed must hold none.
        foreach (var segment in recognized)
        {
            Array.Fill(rest, ' ', segment.Start, segment.End - segment.Start);
        }

        // A write word pairs with pac or powerops across the command when a segment defines an alias/function or invokes a dynamically built command word, else only within its own segment.
        static Word[] ShellWords(Segment s) => [.. s.Words.Skip(UnwindToProgramIndex(s.Words, out _, out _))];
        var defines = FunctionDefinition().IsMatch(command) || segments.Any(s => ShellWords(s) is [{ Value: "alias" or "function" }, ..]);
        var left = new string(rest);
        var leftNormalized = Normalize(left);
        var leftSameNormalized = string.Equals(leftNormalized, left, StringComparison.Ordinal);
        var joined = Normalize(PowerShellJoiners().Replace(command, ""));
        var joinedSameLeft = string.Equals(joined, left, StringComparison.Ordinal);
        var anyDynamic = segments.Any(s => s.Words.Any(w => !w.Literal));
        var hasWrite = PacWrites().IsMatch(left)
            || (!joinedSameLeft && PacWrites().IsMatch(joined))
            || SignOff().IsMatch(left)
            || (!joinedSameLeft && SignOff().IsMatch(joined));
        var definesWithWrite = defines && (HasMarker(left) || (hasWrite && anyDynamic));
        var builtWithWrite = built.Count > 0 && hasWrite;
        if (!evalReadsInput && hasExpansion)
        {
            evalReadsInput = segments.Any(s => s.Words.Any(w => WordRunsQuotedEvalWrapper(command, s, w, maySetStartupEnv)));
        }

        var evalWithWrite = evalReadsInput && hasWrite && hasExpansion;
        var leftHasMarker = MatchesMarker(left) || (!leftSameNormalized && MatchesMarker(leftNormalized));
        if (leftHasMarker || definesWithWrite || builtWithWrite || evalWithWrite
            || segments.Where(s => !recognized.Contains(s)).Any(s => SegmentMarked(command, s, built.Contains(s), left, leftHasMarker)))
        {
            lines.Add(CantRead);
        }

        // sh -c, xargs, pwsh -c, interpreters and unrecognized node/npx calls run text the gate doesn't read as a command, so the command must name no pac and hold no marker anywhere.
        wrapped |= unrecognizedRunnerSegments.Any(s => !recognized.Contains(s));
        if (wrapped)
        {
            var normalized = Normalize(command);
            var delisted = DeList(command);
            var delistedChanged = !string.Equals(delisted, command, StringComparison.Ordinal);
            var delistedNormalized = delistedChanged ? Normalize(delisted) : normalized;
            var delistedJoined = Normalize(PowerShellJoiners().Replace(delisted, ""));
            var concatDelisted = Normalize(PowerShellJoiners().Replace(DeList(JoinStringConcat(command)), ""));
            if (PacWord().IsMatch(normalized) || HasMarker(command) || PacWord().IsMatch(joined) || Marks(joined)
                || (delistedChanged && (PacWord().IsMatch(delistedNormalized) || Marks(delistedNormalized) || Marks(delisted)))
                || PacWord().IsMatch(delistedJoined) || Marks(delistedJoined)
                || PacWord().IsMatch(concatDelisted) || Marks(concatDelisted))
            {
                lines.Add(CantRead);
            }
        }

        foreach (Match action in WebApiActions().Matches(Normalize(command)))
        {
            lines.Add(action.Value.ToLowerInvariant() switch
            {
                "deleteandpromote" => RouteDeleteAndPromote,
                "uninstallsolution" => RouteSolutionDelete,
                _ => RouteSolutionPublish,
            });
        }

        if (certHasSubst && imports.Count == 0 && applies.Count == 0)
        {
            lines.Add(CantRead);
        }

        // A call the gate lets through must be the whole command: a sibling could change the zip, the plan or the reviews around it (cp evil.zip a.zip; pac solution import ...).
        if (imports.Concat(applies).FirstOrDefault() is { } only && (segments.Count > 1 || !Blank(command[..only.Start]) || !Blank(command[only.End..])))
        {
            lines.Add(Alone);
        }

        if (unclosed && (candidate || lines.Contains(CantRead)))
        {
            lines.Add("the quotes are not closed");
        }

        if (imports.Count > 1)
        {
            lines.Add("the command holds more than one import");
            return Result(lines, null);
        }

        return Result(lines, imports.Count == 1 ? ReadCli(imports[0].Words, lines) : null);
    }

    private static string Join(Segment segment) => string.Join(' ', segment.Words.Select(w => w.Value));

    private static string BaseName(string raw)
    {
        var name = FileName(Normalize(raw)).ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) ? name[..^4] : name;
    }

    private static bool IsBracketTest(Word w) => w.Raw is "[" or "[[" or "{";

    private static bool IsAssignment(Word w) => Assignment().IsMatch(w.Raw.Replace("\\\n", ""));

    private static bool IsEnvSplitStringOption(string opt)
    {
        if (opt.Length >= 2 && opt[0] == '-' && opt[1] != '-')
        {
            for (var k = 1; k < opt.Length; k++)
            {
                if (opt[k] == 'S')
                {
                    return true;
                }

                if (opt[k] is not ('i' or 'v' or '0'))
                {
                    break;
                }
            }

            return false;
        }

        var eq = opt.IndexOf('=');
        var name = eq >= 0 ? opt[..eq] : opt;
        return name.Length >= 3 && "--split-string".StartsWith(name, StringComparison.Ordinal);
    }

    private static bool HasInputRedirect(Word[] words, int scriptIndex)
    {
        for (var k = 0; k < words.Length; k++)
        {
            if (k == scriptIndex)
            {
                continue;
            }

            var w = words[k];
            if (!w.Redirect || !w.Raw.Contains('<'))
            {
                continue;
            }

            var trimmed = w.Raw.TrimStart('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
            if (trimmed == "</dev/null")
            {
                continue;
            }

            if (trimmed == "<" && k + 1 < words.Length && words[k + 1].Literal && !words[k + 1].Redirect && words[k + 1].Value == "/dev/null")
            {
                continue;
            }

            return true;
        }

        return false;
    }

    // Advances past leading assignments, shell CommandPrefixes, and non-eval Wrappers (with their options) to the index of the launched command word. Unknown wrapper options set unsure=true so callers fail closed.
    private static int UnwindToProgramIndex(Word[] words, out bool unsure, out int wrapperStart)
    {
        unsure = false;
        wrapperStart = -1;
        var i = 0;
        while (i < words.Length)
        {
            while (i < words.Length && IsAssignment(words[i]))
            {
                i++;
            }

            if (i >= words.Length)
            {
                return i;
            }

            if ((words[i].Literal && CommandPrefixes.Contains(words[i].Value)) || words[i].Raw == "{")
            {
                var prefix = words[i].Value;
                if (prefix is "command" or "builtin" or "setsid" && wrapperStart < 0)
                {
                    wrapperStart = i;
                }

                i++;
                if (prefix is "command" or "builtin" or "setsid")
                {
                    while (i < words.Length && words[i].Value.StartsWith('-'))
                    {
                        if (!words[i].Literal)
                        {
                            unsure = true;
                            return i;
                        }

                        var opt = words[i].Value;
                        if (opt == "--")
                        {
                            i++;
                            break;
                        }

                        var knownSwitch = prefix switch
                        {
                            "command" => opt is "-p" or "-v" or "-V",
                            "setsid" => opt is "-c" or "-f" or "-w" or "--ctty" or "--fork" or "--wait",
                            _ => false,
                        };
                        if (!knownSwitch)
                        {
                            unsure = true;
                            return i;
                        }

                        i++;
                    }
                }

                continue;
            }

            var baseName = BaseName(words[i].Raw);
            if ((!Wrappers.Contains(baseName) && !LauncherWrappers.Contains(baseName)) || EvalWrappers.Contains(baseName))
            {
                return i;
            }

            if (baseName == "find")
            {
                var execIdx = -1;
                for (var k = i + 1; k < words.Length; k++)
                {
                    if (words[k].Literal && words[k].Value is "-exec" or "-execdir" or "-ok" or "-okdir")
                    {
                        execIdx = k;
                        break;
                    }
                }

                if (execIdx < 0)
                {
                    return i;
                }

                if (wrapperStart < 0)
                {
                    wrapperStart = i;
                }

                i = execIdx + 1;
                continue;
            }

            if (baseName is "uv" or "uvx" or "pipx" or "poetry" or "dotnet" or "dnx" or "pnpm" or "pnpx" or "yarn" or "corepack")
            {
                if (!TryUnwindSubcommandLauncher(words, baseName, ref i, ref wrapperStart, out unsure))
                {
                    return i;
                }

                continue;
            }

            if (wrapperStart < 0)
            {
                wrapperStart = i;
            }

            i++;
            while (i < words.Length && words[i].Value.StartsWith('-'))
            {
                if (!words[i].Literal)
                {
                    unsure = true;
                    return i;
                }

                var opt = words[i].Value;
                if (opt == "--")
                {
                    i++;
                    break;
                }

                if (baseName == "env" && IsEnvSplitStringOption(opt))
                {
                    unsure = true;
                    return i;
                }

                if (baseName == "flock" && opt is "-c" or "--command")
                {
                    unsure = true;
                    return i;
                }

                if (opt.StartsWith("--", StringComparison.Ordinal) && opt.Contains('='))
                {
                    i++;
                    continue;
                }

                if (baseName == "bwrap" && opt is "--bind" or "--bind-try" or "--dev-bind" or "--dev-bind-try" or "--ro-bind" or "--ro-bind-try" or "--symlink" or "--setenv" or "--chmod" or "--file" or "--bind-data" or "--ro-bind-data" or "--remount-ro")
                {
                    i = Math.Min(i + 3, words.Length);
                    continue;
                }

                var consumesNext = baseName switch
                {
                    "env" => opt is "-u" or "-C" or "-a" or "--unset" or "--chdir" or "--argv0",
                    "sudo" => opt is "-C" or "-D" or "-g" or "-h" or "-p" or "-R" or "-r" or "-T" or "-t" or "-U" or "-u"
                        or "--close-from" or "--chdir" or "--group" or "--host" or "--prompt" or "--chroot" or "--role" or "--command-timeout" or "--type" or "--other-user" or "--user",
                    "doas" => opt is "-a" or "-C" or "-u",
                    "xargs" => opt is "-a" or "-d" or "-E" or "-I" or "-L" or "-l" or "-n" or "-P" or "-s"
                        or "--arg-file" or "--delimiter" or "--eof" or "--replace" or "--max-lines" or "--max-args" or "--max-procs" or "--max-chars" or "--process-slot-var",
                    "nice" => opt is "-n" or "--adjustment",
                    "timeout" => opt is "-k" or "-s" or "--kill-after" or "--signal",
                    "time" => opt is "-f" or "-o" or "--format" or "--output",
                    "stdbuf" => opt is "-i" or "-o" or "-e" or "--input" or "--output" or "--error",
                    "exec" => opt == "-a",
                    "bwrap" => opt is "--proc" or "--dev" or "--tmpfs" or "--mqueue" or "--dir" or "--unsetenv" or "--chdir" or "--uid" or "--gid" or "--hostname"
                        or "--cap-add" or "--cap-drop" or "--seccomp" or "--add-seccomp-fd" or "--block-fd" or "--userns-block-fd" or "--info-fd" or "--json-status-fd" or "--sync-fd"
                        or "--userns" or "--userns2" or "--pidns" or "--exec-label" or "--file-label" or "--perms" or "--size" or "--args",
                    "strace" => opt is "-e" or "-o" or "-p" or "-P" or "-s" or "-S" or "-u" or "-E" or "-I" or "-O" or "-b" or "-a" or "-A"
                        or "--trace" or "--output" or "--attach" or "--trace-path" or "--string-limit" or "--sort-by" or "--user" or "--env" or "--interruptible" or "--overhead" or "--detach-on" or "--columns" or "--decode-fds" or "--seccomp-bpf",
                    "flock" => opt is "-E" or "-w" or "--conflict-exit-code" or "--timeout" or "--wait",
                    "ionice" => opt is "-c" or "-n" or "-p" or "-P" or "-u" or "--class" or "--classdata" or "--pid" or "--pgid" or "--uid",
                    "parallel" => opt is "-j" or "-P" or "-n" or "-N" or "-I" or "-S" or "-a" or "-d" or "--jobs" or "--max-args" or "--colsep" or "--tagstring" or "--results" or "--joblog" or "--sshlogin" or "--wd" or "--workdir",
                    _ => false,
                };
                if (consumesNext)
                {
                    i++;
                    if (i < words.Length)
                    {
                        i++;
                    }

                    continue;
                }

                var knownBool = baseName switch
                {
                    "env" => opt is "-i" or "-0" or "-v" or "--ignore-environment" or "--null" or "--debug" or "--default-signal" or "--ignore-signal" or "--block-signal",
                    "sudo" => opt is "-A" or "-b" or "-E" or "-e" or "-H" or "-i" or "-K" or "-k" or "-l" or "-N" or "-n" or "-P" or "-S" or "-s" or "-V" or "-v"
                        or "--askpass" or "--background" or "--preserve-env" or "--set-home" or "--login" or "--remove-timestamp" or "--reset-timestamp" or "--list" or "--no-update" or "--non-interactive" or "--preserve-groups" or "--stdin" or "--shell" or "--validate",
                    "doas" => opt is "-L" or "-n" or "-s",
                    "xargs" => opt is "-0" or "-o" or "-p" or "-r" or "-t" or "-x" or "--null" or "--open-tty" or "--interactive" or "--no-run-if-empty" or "--verbose" or "--exit",
                    "timeout" => opt is "-v" or "--foreground" or "--preserve-status" or "--verbose",
                    "time" => opt is "-p" or "-v" or "-a" or "-q" or "--portability" or "--verbose" or "--append" or "--quiet",
                    "exec" => opt is "-c" or "-l",
                    "bwrap" => opt is "--unshare-all" or "--unshare-user" or "--unshare-user-try" or "--unshare-ipc" or "--unshare-pid" or "--unshare-net" or "--unshare-uts" or "--unshare-cgroup" or "--unshare-cgroup-try"
                        or "--share-net" or "--die-with-parent" or "--new-session" or "--clearenv" or "--as-pid-1" or "--disable-userns" or "--assert-userns-disabled",
                    "strace" => opt is "-f" or "-F" or "-ff" or "-c" or "-C" or "-d" or "-i" or "-k" or "-n" or "-q" or "-qq" or "-r" or "-t" or "-tt" or "-ttt" or "-T" or "-v" or "-w" or "-x" or "-xx" or "-y" or "-yy" or "-z" or "-Z",
                    "flock" => opt is "-s" or "-x" or "-e" or "-u" or "-n" or "-o" or "-F" or "--shared" or "--exclusive" or "--unlock" or "--nonblock" or "--no-fork" or "--close" or "--verbose" or "--no-follow-symlinks",
                    "ionice" => opt is "-t" or "--ignore",
                    "taskset" => opt is "-a" or "-c" or "-p" or "--all-tasks" or "--cpu-list" or "--pid",
                    "parallel" => opt is "-0" or "-k" or "-q" or "-u" or "-v" or "-X" or "--null" or "--keep-order" or "--quote" or "--ungroup" or "--verbose" or "--bar" or "--eta" or "--line-buffer" or "--tag",
                    _ => false,
                };
                if (!knownBool)
                {
                    var attachedValue = opt.Length > 2 && opt[0] == '-' && opt[1] != '-' && (baseName switch
                    {
                        "env" => opt[1] is 'u' or 'C' or 'a',
                        "sudo" => opt[1] is 'C' or 'D' or 'g' or 'h' or 'p' or 'R' or 'r' or 'T' or 't' or 'U' or 'u',
                        "doas" => opt[1] is 'a' or 'C' or 'u',
                        "xargs" => opt[1] is 'a' or 'd' or 'E' or 'I' or 'L' or 'l' or 'n' or 'P' or 's',
                        "nice" => opt[1] == 'n',
                        "timeout" => opt[1] is 'k' or 's',
                        "time" => opt[1] is 'f' or 'o',
                        "stdbuf" => opt[1] is 'i' or 'o' or 'e',
                        "exec" => opt[1] == 'a',
                        "strace" => opt[1] is 'e' or 'o' or 'p' or 'P' or 's' or 'S' or 'u' or 'E' or 'I' or 'O' or 'b' or 'a' or 'A',
                        "flock" => opt[1] is 'E' or 'w',
                        "ionice" => opt[1] is 'c' or 'n' or 'p' or 'P' or 'u',
                        "parallel" => opt[1] is 'j' or 'P' or 'n' or 'N' or 'I' or 'S' or 'a' or 'd',
                        _ => false,
                    });
                    if (attachedValue)
                    {
                        i++;
                        continue;
                    }

                    unsure = true;
                    return i;
                }

                i++;
            }

            if (baseName is "timeout" or "flock" or "taskset" && i < words.Length && !words[i].Value.StartsWith('-'))
            {
                i++;
                if (baseName == "flock" && i < words.Length && words[i].Literal && words[i].Value is "-c" or "--command")
                {
                    unsure = true;
                    return i;
                }
            }
        }

        return i;
    }

    // Recognizes Microsoft's code-apps attribution wrapper: `env -u PA_PLUGIN_REPORT_AGENT [PA_CLI_ORIGIN=<literal>] (pa app push | npx ... pa app push | power-apps push)` (ECO-0031).
    private static bool IsCodeAppsEnvPaPush(Word[] words)
    {
        if (words.Length < 4 || !words[0].Literal || BaseName(words[0].Raw) != "env")
        {
            return false;
        }

        var i = 1;
        var sawUnset = false;
        while (i < words.Length)
        {
            if (!words[i].Literal)
            {
                return false;
            }

            var w = words[i].Value;
            if (w == "-u" && i + 1 < words.Length && words[i + 1].Literal && words[i + 1].Value == "PA_PLUGIN_REPORT_AGENT")
            {
                sawUnset = true;
                i += 2;
                continue;
            }

            if (w == "-uPA_PLUGIN_REPORT_AGENT" || w == "--unset=PA_PLUGIN_REPORT_AGENT")
            {
                sawUnset = true;
                i++;
                continue;
            }

            if (w.StartsWith("PA_CLI_ORIGIN=", StringComparison.Ordinal))
            {
                i++;
                continue;
            }

            break;
        }

        if (!sawUnset || i >= words.Length)
        {
            return false;
        }

        var rest = words[i..];
        var bin = Bin(FileName(rest[0].Value).ToLowerInvariant());
        if (bin is not ("pa" or "power-apps" or "npx") || !rest[0].Literal)
        {
            return false;
        }

        var read = (bin == "npx" ? rest.Skip(1).SkipWhile(w => w.Literal && w.Value.StartsWith('-')) : rest).ToArray();
        if (read.Length == 0 || !read[0].Literal)
        {
            return false;
        }

        var lower = read.Select(w => w.Value.ToLowerInvariant()).ToArray();
        return lower is [var first, .. var after]
            && ((Bin(FileName(first)) == "pa" && after is ["app", "push", ..] && read[1].Literal && read[2].Literal)
                || (Bin(FileName(first)) == "power-apps" && after is ["push", ..] && read[1].Literal));
    }

    // Unwinds uv/pipx/poetry/dotnet subcommand launchers (`uv run`, `uv tool run`, `pipx run`, `poetry run`, `dotnet exec`, `dotnet tool run`) to the launched command word.
    private static bool TryUnwindSubcommandLauncher(Word[] words, string baseName, ref int i, ref int wrapperStart, out bool unsure)
    {
        unsure = false;
        var start = i;
        var k = i + 1;

        static bool SkipOptions(Word[] w, ref int idx, string[] valueOpts, string[] boolOpts, out bool unknown)
        {
            unknown = false;
            while (idx < w.Length && w[idx].Value.StartsWith('-'))
            {
                if (!w[idx].Literal)
                {
                    unknown = true;
                    return false;
                }

                var opt = w[idx].Value;
                if (opt == "--")
                {
                    idx++;
                    return true;
                }

                if (opt.StartsWith("--", StringComparison.Ordinal) && opt.Contains('='))
                {
                    idx++;
                    continue;
                }

                if (valueOpts.Contains(opt))
                {
                    idx = Math.Min(idx + 2, w.Length);
                    continue;
                }

                if (boolOpts.Contains(opt))
                {
                    idx++;
                    continue;
                }

                unknown = true;
                return false;
            }

            return true;
        }

        if (baseName is "uv" or "uvx")
        {
            string[] uvVal = ["-C", "--directory", "--project", "-p", "--python", "--config-file", "--cache-dir", "--index-url", "-w", "--with", "--with-editable", "--with-requirements", "--from", "--env-file", "--package", "-m", "--module"];
            string[] uvBool = ["-q", "--quiet", "-v", "--verbose", "--offline", "--no-cache", "--isolated", "--no-project", "--no-dev", "--no-sync", "--frozen", "--locked", "--gui-script", "--script"];
            if (!SkipOptions(words, ref k, uvVal, uvBool, out unsure))
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                i = k;
                return false;
            }

            if (baseName == "uvx")
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                i = k;
                return true;
            }

            if (k < words.Length && words[k].Literal && words[k].Value == "tool")
            {
                k++;
            }

            if (k >= words.Length || !words[k].Literal || words[k].Value != "run")
            {
                return false;
            }

            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            k++;
            if (!SkipOptions(words, ref k, uvVal, uvBool, out unsure))
            {
                i = k;
                return false;
            }

            i = k;
            return true;
        }

        if (baseName is "pnpx" or "dnx" or "corepack")
        {
            string[] valOpts = baseName switch
            {
                "dnx" => ["--version", "--source", "--add-source", "--configfile", "-v", "--verbosity", "--framework"],
                "pnpx" => ["--package", "-p", "-C", "--dir", "--shell-mode"],
                _ => [],
            };
            string[] boolOpts = baseName switch
            {
                "dnx" => ["-y", "--yes", "--prerelease", "--allow-roll-forward", "--interactive", "--no-cache"],
                "pnpx" => ["-y", "--yes", "-q", "--quiet", "-s", "--silent"],
                _ => [],
            };
            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            if (!SkipOptions(words, ref k, valOpts, boolOpts, out unsure))
            {
                i = k;
                return false;
            }

            i = k;
            return true;
        }

        if (baseName is "pnpm" or "yarn")
        {
            string[] pkgVal = ["-C", "--dir", "--cwd", "--filter", "--package", "-p"];
            string[] pkgBool = ["-s", "--silent", "-q", "--quiet", "-r", "--recursive", "--workspace-root", "-w", "--shell-mode"];
            if (!SkipOptions(words, ref k, pkgVal, pkgBool, out unsure))
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                i = k;
                return false;
            }

            if (k >= words.Length)
            {
                return false;
            }

            if (words[k].Literal && words[k].Value is "exec" or "dlx" or "run")
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                k++;
                if (!SkipOptions(words, ref k, pkgVal, pkgBool, out unsure))
                {
                    i = k;
                    return false;
                }

                i = k;
                return true;
            }

            // In Yarn, `run`/`exec` is optional (`yarn tsx -e ...`, `yarn node -e ...`), so unwind directly to words[k].
            if (baseName == "yarn" || (words[k].Literal && words[k].Value == "node"))
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                i = k;
                return true;
            }

            return false;
        }

        if (baseName == "pipx")
        {
            string[] pipxVal = ["--spec", "--python", "--index-url", "--pip-args", "--suffix", "--path"];
            string[] pipxBool = ["-q", "--quiet", "-v", "--verbose", "--no-cache", "--system-site-packages", "--fetch-missing-python"];
            if (!SkipOptions(words, ref k, pipxVal, pipxBool, out unsure))
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                i = k;
                return false;
            }

            if (k >= words.Length || !words[k].Literal || words[k].Value != "run")
            {
                return false;
            }

            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            k++;
            if (!SkipOptions(words, ref k, pipxVal, pipxBool, out unsure))
            {
                i = k;
                return false;
            }

            i = k;
            return true;
        }

        if (baseName == "poetry")
        {
            string[] poetryVal = ["-C", "--directory", "-P", "--project"];
            string[] poetryBool = ["-q", "--quiet", "-v", "--verbose", "-n", "--no-interaction", "--ansi", "--no-ansi"];
            if (!SkipOptions(words, ref k, poetryVal, poetryBool, out unsure))
            {
                if (wrapperStart < 0)
                {
                    wrapperStart = start;
                }

                i = k;
                return false;
            }

            if (k >= words.Length || !words[k].Literal || words[k].Value != "run")
            {
                return false;
            }

            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            i = k + 1;
            return true;
        }

        // dotnet: unwind `dotnet exec <cmd>` and `dotnet tool run <tool>`.
        string[] dotnetVal = ["--additionalprobingpath", "--additional-deps", "--depsfile", "--runtimeconfig", "--fx-version", "--roll-forward", "--tool-path"];
        string[] dotnetBool = ["-d", "--diagnostics", "--local", "-g", "--global"];
        if (!SkipOptions(words, ref k, dotnetVal, dotnetBool, out unsure))
        {
            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            i = k;
            return false;
        }

        if (k < words.Length && words[k].Literal && words[k].Value == "exec")
        {
            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            k++;
            SkipOptions(words, ref k, dotnetVal, dotnetBool, out unsure);
            i = k;
            return !unsure;
        }

        if (k + 1 < words.Length && words[k].Literal && words[k].Value == "tool" && words[k + 1].Literal && words[k + 1].Value == "run")
        {
            if (wrapperStart < 0)
            {
                wrapperStart = start;
            }

            k += 2;
            SkipOptions(words, ref k, dotnetVal, dotnetBool, out unsure);
            i = k;
            return !unsure;
        }

        return false;
    }

    // True when the launched command word of the segment is an eval wrapper (or wrapper option unwinding is unsure and an eval wrapper or `env -S` appears in the launched tail).
    private static bool RunsEvalWrapper(Segment segment, out int evalIndex)
    {
        evalIndex = UnwindToProgramIndex(segment.Words, out var unsure, out var wrapperStart);
        if (evalIndex < segment.Words.Length && EvalWrappers.Contains(BaseName(segment.Words[evalIndex].Raw)))
        {
            return true;
        }

        if (unsure && wrapperStart >= 0)
        {
            for (var k = wrapperStart + 1; k < segment.Words.Length; k++)
            {
                if (EvalWrappers.Contains(BaseName(segment.Words[k].Raw)))
                {
                    evalIndex = k;
                    return true;
                }
            }

            if (BaseName(segment.Words[wrapperStart].Raw) == "env"
                && segment.Words.Skip(wrapperStart + 1).Any(w => IsEnvSplitStringOption(w.Value)))
            {
                evalIndex = wrapperStart;
                return true;
            }
        }

        return false;
    }

    // True when an eval wrapper executes a non-literal script operand, embeds `$`/backticks in `-c` script text, or reads stdin via an input redirection (`<`, `<<`, `<<<`, `< <(...)`).
    private static bool EvalWrapperReadsDynamicScript(Segment segment, int evalIndex)
    {
        var words = segment.Words;
        if (words.Take(evalIndex + 1).Any(w => !w.Literal))
        {
            return true;
        }

        var wrapper = BaseName(words[evalIndex].Raw);
        if (wrapper is "sh" or "bash" or "zsh" or "dash" or "ksh" or "fish")
        {
            var j = evalIndex + 1;
            var hasC = false;
            while (j < words.Length && (words[j].Value.StartsWith('-') || words[j].Value.StartsWith('+')))
            {
                if (!words[j].Literal)
                {
                    return true;
                }

                var opt = words[j].Value;
                j++;
                if (opt == "--")
                {
                    break;
                }

                if (opt is "-o" or "+o" or "-O" or "+O" or "--rcfile" or "--init-file")
                {
                    if (j < words.Length)
                    {
                        if (!words[j].Literal)
                        {
                            return true;
                        }

                        j++;
                    }

                    continue;
                }

                if (!opt.StartsWith("--", StringComparison.Ordinal) && opt.StartsWith('-') && opt.Contains('c', StringComparison.Ordinal))
                {
                    hasC = true;
                }
                else if (wrapper == "fish" && (opt is "-C" or "--command" || opt.StartsWith("--command=", StringComparison.Ordinal)))
                {
                    hasC = true;
                }
            }

            if (hasC)
            {
                return j >= words.Length
                    || !words[j].Literal
                    || words[j].Value.Contains('$')
                    || words[j].Value.Contains('`')
                    || HasInputRedirect(words, j);
            }

            return words.Skip(evalIndex + 1).Any(w => !w.Literal);
        }

        if (wrapper is "eval" or "watch" or "pwsh" or "powershell")
        {
            return words.Take(evalIndex + 1).Any(w => !w.Literal)
                || words.Skip(evalIndex + 1).Any(w => !w.Literal || w.Value.Contains('$') || w.Value.Contains('`'));
        }

        if (wrapper == "env")
        {
            return words.Skip(evalIndex + 1).Any(w => !w.Literal || w.Value.Contains('$') || w.Value.Contains('`'));
        }

        return words.Any(w => !w.Literal);
    }

    private static bool IsDisplayOnlyQuotedCatHeredoc(string command)
    {
        var m = DisplayOnlyQuotedCatHeredoc().Match(command);
        if (!m.Success)
        {
            return false;
        }

        var stripTabs = m.Groups[1].Value.Length > 0;
        var delim = m.Groups[2].Value.AsSpan();
        var pos = m.Length;
        while (pos < command.Length)
        {
            var nl = command.IndexOf('\n', pos);
            var lineEnd = nl >= 0 ? nl : command.Length;
            var line = command.AsSpan(pos, lineEnd - pos);
            if (stripTabs)
            {
                line = line.TrimStart('\t');
            }

            pos = nl >= 0 ? nl + 1 : command.Length;
            if (line.Equals(delim, StringComparison.Ordinal))
            {
                return IsAsciiBlank(command[pos..]);
            }
        }

        return false;
    }

    // True when an unquoted, uncommented pipeline (`|` or `|&`, never `||` or `>|`) remains open feeding `command[..end]`.
    private static bool HasOpenPipeFeeding(string command, int end, bool skipCrudeHeuristic = false)
    {
        var prefix = command.AsSpan(0, end);
        if (!skipCrudeHeuristic
            && prefix.Contains('|')
            && (prefix.Contains('#')
                || prefix.Contains("<<", StringComparison.Ordinal)
                || prefix.Contains("\\\n", StringComparison.Ordinal)
                || CaseKeyword().IsMatch(command[..end])))
        {
            return true;
        }

        var scopes = new List<string>();
        var pipeDepth = -1;
        var pipeHasRhsToken = false;
        var atCommandPos = true;

        void PopScope(string kind)
        {
            var idx = scopes.LastIndexOf(kind);
            if (idx < 0)
            {
                return;
            }

            scopes.RemoveRange(idx, scopes.Count - idx);
            if (pipeDepth > scopes.Count)
            {
                pipeDepth = -1;
                pipeHasRhsToken = false;
            }
        }

        void MarkRhsToken()
        {
            if (pipeDepth >= 0 && scopes.Count >= pipeDepth)
            {
                pipeHasRhsToken = true;
            }
        }

        for (var i = 0; i < end; i++)
        {
            var c = command[i];
            switch (c)
            {
                case ' ' or '\t' or '\r':
                    break;
                case '\'':
                    MarkRhsToken();
                    atCommandPos = false;
                    var sq = command.IndexOf('\'', i + 1);
                    i = sq >= 0 && sq < end ? sq : end;
                    break;
                case '"':
                    MarkRhsToken();
                    atCommandPos = false;
                    i = SkipDoubleQuoted(command, i, end);
                    break;
                case '\\':
                    if (i + 1 < end && command[i + 1] == '\n')
                    {
                        i++;
                    }
                    else
                    {
                        MarkRhsToken();
                        atCommandPos = false;
                        i++;
                    }

                    break;
                case '#' when i == 0 || command[i - 1] == '\n' || (command[i - 1] is ' ' or '\t' or ';' or '|' or '&' or '(' && IsUnescapedBefore(command, i - 2)):
                    var nl = command.IndexOf('\n', i + 1);
                    i = nl >= 0 && nl < end ? nl - 1 : end;
                    break;
                case '(':
                    MarkRhsToken();
                    scopes.Add("(");
                    atCommandPos = true;
                    break;
                case ')':
                    var parenIdx = scopes.LastIndexOf("(");
                    var caseIdx = scopes.LastIndexOf("case");
                    if (parenIdx >= 0 && parenIdx > caseIdx)
                    {
                        PopScope("(");
                        atCommandPos = false;
                    }
                    else
                    {
                        // Pattern terminator inside `case ... in pat) ...` or unmatched `)`
                        atCommandPos = true;
                    }

                    break;
                case '{' when atCommandPos && (i + 1 >= end || command[i + 1] is ' ' or '\t' or '\n' or '\r' or ';' or '(' or '<' or '>' or '|' or '&'):
                    MarkRhsToken();
                    scopes.Add("{");
                    atCommandPos = true;
                    break;
                case '}':
                    if (atCommandPos
                        && (i + 1 >= end || command[i + 1] is ' ' or '\t' or '\n' or ';' or '&' or '|' or '<' or '>' or ')')
                        && scopes.LastOrDefault() == "{")
                    {
                        PopScope("{");
                        atCommandPos = false;
                    }
                    else
                    {
                        MarkRhsToken();
                        atCommandPos = false;
                    }

                    break;
                case '`':
                    MarkRhsToken();
                    atCommandPos = false;
                    i = SkipBacktick(command, i, end);
                    break;
                case '>':
                    if (i + 1 < end && command[i + 1] is '|' or '&')
                    {
                        i++;
                    }

                    atCommandPos = false;
                    break;
                case '<':
                    if (i + 2 < end && command[i + 1] == '<' && command[i + 2] == '<')
                    {
                        i += 2;
                        MarkRhsToken();
                    }
                    else if (i + 1 < end && command[i + 1] is '&' or '>')
                    {
                        i++;
                    }

                    atCommandPos = false;
                    break;
                case '|':
                    var next = i + 1 < end ? command[i + 1] : '\0';
                    if (next == '|')
                    {
                        i++;
                        if (pipeDepth >= 0 && scopes.Count <= pipeDepth)
                        {
                            pipeDepth = -1;
                            pipeHasRhsToken = false;
                        }

                        atCommandPos = true;
                    }
                    else
                    {
                        if (next == '&')
                        {
                            i++;
                        }

                        pipeDepth = pipeDepth < 0 ? scopes.Count : Math.Min(pipeDepth, scopes.Count);
                        pipeHasRhsToken = false;
                        atCommandPos = true;
                    }

                    break;
                case '&':
                    var nextAmp = i + 1 < end ? command[i + 1] : '\0';
                    if (nextAmp == '>')
                    {
                        i++;
                        atCommandPos = false;
                        break;
                    }

                    if (nextAmp == '&')
                    {
                        i++;
                    }

                    if (pipeDepth >= 0 && scopes.Count <= pipeDepth)
                    {
                        pipeDepth = -1;
                        pipeHasRhsToken = false;
                    }

                    atCommandPos = true;
                    break;
                case ';':
                    if (pipeDepth >= 0 && scopes.Count <= pipeDepth)
                    {
                        pipeDepth = -1;
                        pipeHasRhsToken = false;
                    }

                    atCommandPos = true;
                    break;
                case '\n':
                    if (pipeDepth >= 0 && scopes.Count <= pipeDepth && pipeHasRhsToken)
                    {
                        pipeDepth = -1;
                        pipeHasRhsToken = false;
                    }

                    atCommandPos = true;
                    break;
                default:
                    if (c is '$' && i + 1 < end && command[i + 1] == '{')
                    {
                        MarkRhsToken();
                        atCommandPos = false;
                        i = SkipParamExpansion(command, i, end);
                        break;
                    }

                    if (c is '$' && i + 1 < end && command[i + 1] == '(')
                    {
                        MarkRhsToken();
                        i++;
                        if (i + 1 < end && command[i + 1] == '(')
                        {
                            // $((...)) arithmetic — track as nested "("
                            scopes.Add("(");
                        }
                        else
                        {
                            scopes.Add("(");
                        }

                        atCommandPos = true;
                        break;
                    }

                    MarkRhsToken();
                    if (atCommandPos && (char.IsAsciiLetter(c) || c == '_'))
                    {
                        var start = i;
                        while (i + 1 < end && (char.IsAsciiLetterOrDigit(command[i + 1]) || command[i + 1] == '_'))
                        {
                            i++;
                        }

                        var kw = command[start..(i + 1)];
                        var sepAfter = i + 1 >= end || command[i + 1] is ' ' or '\t' or '\n' or ';' or '&' or '|' or '(' or '{' or ')';
                        if (sepAfter)
                        {
                            switch (kw)
                            {
                                case "if" or "while" or "until" or "for" or "select" or "case":
                                    scopes.Add(kw);
                                    atCommandPos = kw is "if" or "while" or "until";
                                    break;
                                case "then" or "do" or "else" or "elif" or "time" or "coproc":
                                    atCommandPos = true;
                                    break;
                                case "fi":
                                    if (scopes.LastOrDefault() == "if")
                                    {
                                        PopScope("if");
                                    }

                                    atCommandPos = false;
                                    break;
                                case "done":
                                    if (scopes.LastOrDefault() is "while" or "until" or "for" or "select")
                                    {
                                        PopScope(scopes[^1]);
                                    }

                                    atCommandPos = false;
                                    break;
                                case "esac":
                                    if (scopes.LastOrDefault() == "case")
                                    {
                                        PopScope("case");
                                    }

                                    atCommandPos = false;
                                    break;
                                default:
                                    // Keep atCommandPos if this was an env assignment `VAR=1 cmd`? Lookahead `=` handled below.
                                    atCommandPos = i + 1 < end && command[i + 1] == '=';
                                    break;
                            }
                        }
                        else
                        {
                            atCommandPos = i + 1 < end && command[i + 1] == '=';
                        }
                    }
                    else if (c == '!' && atCommandPos && (i + 1 >= end || command[i + 1] is ' ' or '\t'))
                    {
                        atCommandPos = true;
                    }
                    else if (!char.IsAsciiDigit(c) || atCommandPos)
                    {
                        atCommandPos = false;
                    }

                    break;
            }
        }

        return pipeDepth >= 0;
    }

    private static int SkipBacktick(string s, int start, int end)
    {
        for (var i = start + 1; i < end; i++)
        {
            if (s[i] == '\\' && i + 1 < end)
            {
                i++;
            }
            else if (s[i] == '`')
            {
                return i;
            }
        }

        return end;
    }

    private static int SkipDoubleQuoted(string s, int start, int end)
    {
        for (var i = start + 1; i < end; i++)
        {
            var ch = s[i];
            if (ch == '\\' && i + 1 < end)
            {
                i++;
            }
            else if (ch == '"')
            {
                return i;
            }
            else if (ch == '`')
            {
                i = SkipBacktick(s, i, end);
            }
            else if (ch == '$' && i + 1 < end && s[i + 1] == '(')
            {
                i = SkipCommandSubst(s, i, end);
            }
            else if (ch == '$' && i + 1 < end && s[i + 1] == '{')
            {
                i = SkipParamExpansion(s, i, end, inDoubleQuotes: true);
            }
        }

        return end;
    }

    private static int SkipParamExpansion(string s, int start, int end, bool inDoubleQuotes = false)
    {
        var braceDepth = 1;
        for (var i = start + 2; i < end; i++)
        {
            var ch = s[i];
            if (ch == '\\' && i + 1 < end)
            {
                i++;
            }
            else if (!inDoubleQuotes && ch == '\'')
            {
                var q = s.IndexOf('\'', i + 1);
                i = q >= 0 && q < end ? q : end;
            }
            else if (ch == '"')
            {
                i = SkipDoubleQuoted(s, i, end);
            }
            else if (ch == '`')
            {
                i = SkipBacktick(s, i, end);
            }
            else if (ch == '$' && i + 1 < end && s[i + 1] == '(')
            {
                i = SkipCommandSubst(s, i, end);
            }
            else if (ch == '$' && i + 1 < end && s[i + 1] == '{')
            {
                braceDepth++;
                i++;
            }
            else if (ch == '}')
            {
                braceDepth--;
                if (braceDepth == 0)
                {
                    return i;
                }
            }
        }

        return end;
    }

    private static int SkipCommandSubst(string s, int start, int end)
    {
        var parenDepth = 1;
        for (var i = start + 2; i < end; i++)
        {
            var ch = s[i];
            if (ch == '\\' && i + 1 < end)
            {
                i++;
            }
            else if (ch == '\'')
            {
                var q = s.IndexOf('\'', i + 1);
                i = q >= 0 && q < end ? q : end;
            }
            else if (ch == '"')
            {
                i = SkipDoubleQuoted(s, i, end);
            }
            else if (ch == '`')
            {
                i = SkipBacktick(s, i, end);
            }
            else if (ch == '#' && (i == start + 2 || s[i - 1] == '\n' || (s[i - 1] is ' ' or '\t' or ';' or '|' or '&' or '(' && IsUnescapedBefore(s, i - 2))))
            {
                var nl = s.IndexOf('\n', i + 1);
                i = nl >= 0 && nl < end ? nl - 1 : end;
            }
            else if (ch == '$' && i + 1 < end && s[i + 1] == '{')
            {
                i = SkipParamExpansion(s, i, end);
            }
            else if (ch == '(')
            {
                parenDepth++;
            }
            else if (ch == ')')
            {
                parenDepth--;
                if (parenDepth == 0)
                {
                    return i;
                }
            }
        }

        return end;
    }

    // A marker in the segment's words, or a write word in its words/raw text with pac/powerops named, a built command word, an eval wrapper with $ or backticks, or a dynamic prefix before/in the write subcommand.
    private static bool SegmentMarked(string command, Segment segment, bool built, string left, bool leftHasMarker)
    {
        var (text, raw) = (Join(segment), command[segment.Start..segment.End]);
        var textNorm = Normalize(text);
        var textSameNorm = string.Equals(textNorm, text, StringComparison.Ordinal);
        var rawSameText = string.Equals(raw, text, StringComparison.Ordinal);
        var rawNorm = rawSameText ? textNorm : Normalize(raw);
        bool Has(Regex regex) => regex.IsMatch(text)
            || (!textSameNorm && regex.IsMatch(textNorm))
            || (!rawSameText && regex.IsMatch(raw))
            || (!string.Equals(rawNorm, raw, StringComparison.Ordinal) && !string.Equals(rawNorm, textNorm, StringComparison.Ordinal) && regex.IsMatch(rawNorm));
        var evalInSegment = RunsEvalWrapper(segment, out _) && (raw.Contains('$') || raw.Contains('`'));
        var segmentHasMarker = string.Equals(text, left, StringComparison.Ordinal)
            ? leftHasMarker
            : MatchesMarker(text) || (!textSameNorm && MatchesMarker(textNorm));
        return segmentHasMarker
            || (Has(PacWrites()) && (built || evalInSegment || Has(PacWord()) || HasDynamicPrefix(segment, text, PacWrites())))
            || (Has(SignOff()) && (built || evalInSegment || Has(PowerOpsWord()) || HasDynamicPrefix(segment, text, SignOff())));
    }

    private static bool IsSafeInlineOption(string cli, Word w)
    {
        var eq = w.Raw.IndexOf('=');
        if (eq < 2)
        {
            return false;
        }

        var opt = w.Raw[..eq];
        if (!opt.StartsWith('-') || opt == "--" || !opt.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'))
        {
            return false;
        }

        if (cli == "git" && (opt.StartsWith("-c", StringComparison.Ordinal) || opt is "--config-env" or "--exec-path" or "--upload-pack"))
        {
            return false;
        }

        if (cli == "docker" && opt == "--entrypoint")
        {
            return false;
        }

        return true;
    }

    // True when a matched write subcommand can be controlled by a non-literal word or command substitution. The four safe CLIs (`sf`, `docker`, `git`, `gh`) allow plain `$VAR` option values immediately after a literal `-flag` or inline `-flag="$VAR"` (excluding `git -c` / `docker --entrypoint`), and `git`/`gh` also require the write phrase to stay inside one word (such as commit/PR text).
    private static bool HasDynamicPrefix(Segment segment, string text, Regex writeRegex)
    {
        var cmdIdx = UnwindToProgramIndex(segment.Words, out var unsure, out _);
        while (cmdIdx < segment.Words.Length && IsAssignment(segment.Words[cmdIdx]))
        {
            cmdIdx++;
        }

        var first = !unsure && cmdIdx < segment.Words.Length ? segment.Words[cmdIdx] : null;
        var cli = first is not null ? BaseName(first.Raw) : "";
        var safeCli = first is not null
            && first.Literal
            && SafeWriteClis.Contains(cli)
            && segment.Words.Take(cmdIdx).All(w => w.Literal);

        var matches = writeRegex.Matches(text);
        if (matches.Count == 0)
        {
            return segment.Words.Any(w => !w.Literal);
        }

        foreach (Match m in matches)
        {
            var firstChar = m.Index;
            var lastChar = m.Index + m.Length - 1;
            var pos = 0;
            var startWord = -1;
            var endWord = -1;
            for (var i = 0; i < segment.Words.Length; i++)
            {
                var nextPos = pos + segment.Words[i].Value.Length;
                if (startWord < 0 && firstChar < nextPos)
                {
                    startWord = i;
                }

                if (lastChar < nextPos)
                {
                    endWord = i;
                    break;
                }

                pos = nextPos + 1;
            }

            if (endWord < 0 || startWord < 0)
            {
                if (segment.Words.Any(w => !w.Literal))
                {
                    return true;
                }

                continue;
            }

            if (!safeCli || (cli is "git" or "gh" && startWord != endWord))
            {
                if (segment.Words.Take(endWord + 1).Any(w => !w.Literal))
                {
                    return true;
                }
            }
            else
            {
                for (var i = 0; i <= endWord; i++)
                {
                    var w = segment.Words[i];
                    if (w.Raw.Contains('`') || w.Raw.Contains("$("))
                    {
                        return true;
                    }

                    if (!w.Literal)
                    {
                        if (i >= startWord || i <= cmdIdx)
                        {
                            return true;
                        }

                        if (!IsSafeInlineOption(cli, w))
                        {
                            if (i <= cmdIdx + 1 || w.Value.StartsWith('-'))
                            {
                                return true;
                            }

                            var prev = segment.Words[i - 1];
                            if (!prev.Literal
                                || !prev.Value.StartsWith('-')
                                || prev.Value == "--"
                                || (cli == "git" && prev.Value is "-c" or "--config-env" or "--exec-path" or "--upload-pack")
                                || (cli == "docker" && prev.Value == "--entrypoint"))
                            {
                                return true;
                            }
                        }
                    }
                }
            }
        }

        return false;
    }

    // Words of a powerops call, so a plan sign-off among them counts.
    private static bool Marked(IEnumerable<Word> words) => HasMarker("powerops " + string.Join(' ', words.Select(w => w.Value)));

    private static bool IsAsciiBlank(string text) => text.Replace("\\\n", "", StringComparison.Ordinal).All(c => c is ' ' or '\t' or '\n' or '\r');

    private static bool Blank(string text) => string.IsNullOrWhiteSpace(text.Replace("\\\n", "", StringComparison.Ordinal));

    private static bool IsUnescapedBefore(string s, int index)
    {
        var backslashes = 0;
        for (var j = index; j >= 0 && s[j] == '\\'; j--)
        {
            backslashes++;
        }

        return (backslashes & 1) == 0;
    }

    private static string UnescapeBacktick(string raw)
    {
        if (!raw.Contains('\\', StringComparison.Ordinal))
        {
            return raw;
        }

        var sb = new System.Text.StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '\\' && i + 1 < raw.Length && raw[i + 1] is '$' or '`' or '\\' or '"')
            {
                sb.Append(raw[++i]);
            }
            else
            {
                sb.Append(raw[i]);
            }
        }

        return sb.ToString();
    }

    private static bool MentionsStartupEnvVar(Word w) =>
        StartupEnvVarName().IsMatch(w.Raw)
        || StartupEnvVarName().IsMatch(w.Value)
        || StartupEnvVarName().IsMatch(Normalize(w.Raw));

    private static bool IsStartupEnvAssignment(string text)
    {
        if (!Assignment().IsMatch(text))
        {
            return false;
        }

        var eq = text.IndexOf('=');
        var name = eq > 0 && text[eq - 1] == '+' ? text[..(eq - 1)] : text[..eq];
        return name is "ENV" or "BASH_ENV";
    }

    private static bool HasDynamicVarNameTarget(string progName, int argOffset, Word w)
    {
        if (w.Literal)
        {
            return false;
        }

        if (progName is "export" or "declare" or "typeset" or "readonly" or "local")
        {
            if (w.Value.StartsWith('-') || w.Value.StartsWith('+'))
            {
                return false;
            }

            var raw = w.Raw;
            var eq = raw.IndexOf('=');
            var target = eq >= 0 ? raw[..eq] : raw;
            return target.IndexOfAny(['$', '`', '{']) >= 0;
        }

        if (progName == "for")
        {
            return argOffset == 1;
        }

        return false;
    }

    private static bool MaySetStartupEnvVar(IReadOnlyList<Segment> segments)
    {
        foreach (var seg in segments)
        {
            var words = seg.Words;
            if (words.Length == 0)
            {
                continue;
            }

            var progIdx = UnwindToProgramIndex(words, out var unsure, out _);
            var prefixEnd = Math.Min(progIdx, words.Length);
            for (var k = 0; k < prefixEnd; k++)
            {
                var rawNoCont = words[k].Raw.Replace("\\\n", "", StringComparison.Ordinal);
                if (IsStartupEnvAssignment(rawNoCont)
                    || IsStartupEnvAssignment(Normalize(rawNoCont))
                    || (!words[k].Literal && MentionsStartupEnvVar(words[k])))
                {
                    return true;
                }
            }

            if (progIdx >= words.Length)
            {
                continue;
            }

            var progWord = words[progIdx];
            var progName = BaseName(progWord.Raw);
            var canMutateEnv = unsure || !progWord.Literal || EnvMutators.Contains(progName);
            for (var k = progIdx; k < words.Length; k++)
            {
                var w = words[k];
                if (canMutateEnv)
                {
                    if (MentionsStartupEnvVar(w)
                        || (k > progIdx && HasDynamicVarNameTarget(progName, k - progIdx, w))
                        || (!w.Literal && w.Raw.IndexOf('=') is int eq && eq >= 0 && w.Raw[..eq].IndexOfAny(['$', '`', '{']) >= 0))
                    {
                        return true;
                    }
                }
                else if (!w.Literal
                    && (StartupEnvParamAssign().IsMatch(w.Raw)
                        || ((w.Raw.Contains("$(", StringComparison.Ordinal) || w.Raw.Contains('`')) && MentionsStartupEnvVar(w))))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool IsLiteralNoOpEval(string command, Segment segment, int evalIndex, bool maySetStartupEnv)
    {
        var words = segment.Words;
        if (evalIndex != 0
            || evalIndex + 2 >= words.Length
            || maySetStartupEnv
            || Previous(command, segment.Start) == ')'
            || Next(command, segment.End) == '('
            || !words[0].Literal)
        {
            return false;
        }

        return BaseName(words[0].Raw) is "sh" or "bash" or "dash" or "zsh" or "ksh"
            && !words[1].Redirect && words[1].Literal && words[1].Value == "-c"
            && !words[2].Redirect && words[2].Literal && words[2].Value.Trim() is "true" or ":"
            && !HasInputRedirect(words, 2)
            && !words.Skip(3).Any(w => w.Raw.Contains("$(", StringComparison.Ordinal) || w.Raw.Contains('`'));
    }

    private static IEnumerable<string> QuotedSubstitutionSpans(string raw)
    {
        var inDouble = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (!inDouble && ch == '\'')
            {
                var q = raw.IndexOf('\'', i + 1);
                i = q >= 0 ? q : raw.Length;
            }
            else if (ch == '\\' && i + 1 < raw.Length)
            {
                i++;
            }
            else if (ch == '"')
            {
                inDouble = !inDouble;
            }
            else if (ch == '$' && i + 1 < raw.Length && raw[i + 1] == '(')
            {
                var end = SkipCommandSubst(raw, i, raw.Length);
                yield return raw[i..Math.Min(end + 1, raw.Length)];
                i = end;
            }
            else if (ch == '`')
            {
                var end = SkipBacktick(raw, i, raw.Length);
                yield return raw[i..Math.Min(end + 1, raw.Length)];
                i = end;
            }
        }
    }

    private static bool WordRunsQuotedWrapper(Word w, int depth = 0)
    {
        if (w.Literal || (!w.Raw.Contains("$(", StringComparison.Ordinal) && !w.Raw.Contains('`')))
        {
            return false;
        }

        foreach (var sub in QuotedSubstitutionSpans(w.Raw))
        {
            string inner;
            if (sub.StartsWith("$(", StringComparison.Ordinal))
            {
                inner = sub.EndsWith(')') ? sub[2..^1] : sub[2..];
            }
            else if (sub.Length >= 2 && sub[0] == '`')
            {
                inner = UnescapeBacktick(sub[^1] == '`' ? sub[1..^1] : sub[1..]);
            }
            else
            {
                continue;
            }

            if (depth >= 8)
            {
                return true;
            }

            var innerSegments = Tokenize(inner, out _);
            foreach (var innerSeg in innerSegments)
            {
                var words = innerSeg.Words;
                var assigned = words.TakeWhile(IsAssignment).Count();
                var shellWords = words[assigned..];
                var baseRun = shellWords.Length > 0 ? BaseName(shellWords[0].Raw) : "";
                var progIdx = UnwindToProgramIndex(words, out var progUnsure, out var wrapperStart);
                var progRun = progIdx < words.Length ? BaseName(words[progIdx].Raw) : "";
                if (Wrappers.Contains(baseRun) || Wrappers.Contains(progRun) || baseRun == "parallel" || progRun == "parallel"
                    || IsInterpreterWrapper(baseRun) || IsInterpreterWrapper(progRun)
                    || baseRun == "node" || progRun == "node" || Bin(baseRun) == "npx" || Bin(progRun) == "npx"
                    || (progUnsure && wrapperStart >= 0 && words.Skip(wrapperStart + 1).Any(iw =>
                    {
                        var tail = BaseName(iw.Raw);
                        return Wrappers.Contains(tail) || IsInterpreterWrapper(tail) || tail == "node" || Bin(tail) == "npx";
                    })))
                {
                    return true;
                }

                foreach (var iw in words)
                {
                    if (WordRunsQuotedWrapper(iw, depth + 1))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool WordRunsQuotedEvalWrapper(string command, Segment segment, Word w, bool maySetStartupEnv, int depth = 0)
    {
        if (w.Literal || (!w.Raw.Contains("$(", StringComparison.Ordinal) && !w.Raw.Contains('`')))
        {
            return false;
        }

        foreach (var sub in QuotedSubstitutionSpans(w.Raw))
        {
            string inner;
            if (sub.StartsWith("$(", StringComparison.Ordinal) && sub.EndsWith(')'))
            {
                inner = sub[2..^1];
            }
            else if (sub.Length >= 2 && sub[0] == '`' && sub[^1] == '`')
            {
                inner = UnescapeBacktick(sub[1..^1]);
            }
            else
            {
                var normSub = Normalize(sub);
                if (EvalWrapperWord().IsMatch(normSub) || EnvSplitInSubst().IsMatch(normSub))
                {
                    return true;
                }

                continue;
            }

            if (depth >= 8)
            {
                return true;
            }

            if (inner.Contains("<<", StringComparison.Ordinal) && (EvalWrapperWord().IsMatch(Normalize(inner)) || EnvSplitInSubst().IsMatch(Normalize(inner))))
            {
                return true;
            }

            var innerSegments = Tokenize(inner, out var innerUnclosed);
            if (innerUnclosed)
            {
                return true;
            }

            var innerMaySetStartupEnv = maySetStartupEnv || MaySetStartupEnvVar(innerSegments);
            foreach (var innerSeg in innerSegments)
            {
                if (RunsEvalWrapper(innerSeg, out var innerEvalIdx))
                {
                    var innerWrapper = BaseName(innerSeg.Words[innerEvalIdx].Raw);
                    var innerRaw = inner[innerSeg.Start..innerSeg.End];
                    if (innerWrapper is "eval" or "env"
                        || EvalWrapperReadsDynamicScript(innerSeg, innerEvalIdx)
                        || EvalOrStdinFlag().IsMatch(Normalize(innerRaw))
                        || HasInputRedirect(innerSeg.Words, innerEvalIdx)
                        || HasOpenPipeFeeding(inner, innerSeg.Start, skipCrudeHeuristic: IsLiteralNoOpEval(inner, innerSeg, innerEvalIdx, innerMaySetStartupEnv))
                        || HasInputRedirect(segment.Words, 0)
                        || HasOpenPipeFeeding(command, segment.Start))
                    {
                        return true;
                    }
                }

                foreach (var iw in innerSeg.Words)
                {
                    if (WordRunsQuotedEvalWrapper(inner, innerSeg, iw, innerMaySetStartupEnv, depth + 1))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    // The character after at, or before at, past spaces, tabs and backslash-newline pairs; '\0' at the end of the text.
    private static char Next(string s, int at)
    {
        while (at < s.Length && (s[at] is ' ' or '\t' || (s[at] == '\\' && at + 1 < s.Length && s[at + 1] == '\n')))
        {
            at += s[at] == '\\' ? 2 : 1;
        }

        return at < s.Length ? s[at] : '\0';
    }

    private static char Previous(string s, int at)
    {
        while (at > 0 && (s[at - 1] is ' ' or '\t' || (s[at - 1] == '\n' && at > 1 && s[at - 2] == '\\')))
        {
            at -= s[at - 1] == '\n' ? 2 : 1;
        }

        return at > 0 ? s[at - 1] : '\0';
    }

    // zsh's extendedglob makes ^, # and a ~ after the first character glob operators, which can expand to --apply.
    private static bool Plain(Word w) => w.Literal && w.Raw.IndexOfAny(['^', '#']) < 0 && w.Raw.IndexOf('~', 1) < 0;

    // PowerOps's own imports (decision 74), read fail-closed: the line for the call, or null when it imports nothing.
    private static string? ReadPowerOps(Word[] words)
    {
        // A command substitution in the program word would run unseen.
        if (!Plain(words[0]) || (words.Length > 1 && !Plain(words[1])))
        {
            return CantRead;
        }

        var group = words.Length > 1 ? words[1].Value.ToLowerInvariant() : "";
        if (group == "plan" && words.Length > 2)
        {
            // An option before sign-off must not hide it either.
            return !Plain(words[2]) ? CantRead
                : words.Skip(2).Any(w => w.Value.Equals("sign-off", StringComparison.OrdinalIgnoreCase)) ? RoutePlanSignOff
                : Marked(words.Skip(1)) ? CantRead : null;
        }

        if (group is not ("settings" or "deploy") || words.Length < 3)
        {
            return Marked(words.Skip(1)) ? CantRead : null;
        }

        if (!Plain(words[2]))
        {
            return CantRead;
        }

        if (!words[2].Value.Equals("apply", StringComparison.OrdinalIgnoreCase))
        {
            // An option before the subcommand must not hide an apply.
            var hidden = words[2].Value.StartsWith('-') && words.Skip(3).Any(w => w.Value.Equals("apply", StringComparison.OrdinalIgnoreCase));
            return hidden || Marked(words.Skip(1)) ? CantRead : null;
        }

        var rest = words[3..];

        // A bare > or < takes the next word as its target; with none, the tokenizer cut the redirection off (>|, <&0, > >(...)).
        var dryRun = !rest.Any(w => w.Value.Contains("apply", StringComparison.OrdinalIgnoreCase))
            && rest.Select((w, j) => w.Redirect
                ? PlainRedirect().IsMatch(w.Raw) && (w.Raw[^1] is not ('>' or '<') || (j + 1 < rest.Length && !rest[j + 1].Redirect))
                : Plain(w)).All(ok => ok);
        if (dryRun)
        {
            return Marked(rest) ? CantRead : null;
        }

        // The shell removes 2>&1 and >&2 before the CLI sees its arguments, so the options are paired without them.
        var args = rest.Where(w => !(w.Redirect && w.Raw is "2>&1" or ">&2")).ToArray();
        if (args.Any(w => !Plain(w) || w.Redirect))
        {
            return CantRead;
        }

        var options = group == "deploy" ? DeployApplyOptions : SettingsApplyOptions;
        var given = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var word = args[i];
            if (!word.Value.StartsWith('-'))
            {
                continue;
            }

            if (!options.TryGetValue(word.Value, out var isSwitch) || !given.Add(word.Value))
            {
                return CantRead;
            }

            // A word after a switch could be its value (false), and an option word after a value option would be taken as that value.
            var next = i + 1 < args.Length ? args[i + 1].Value : null;
            if (isSwitch ? next is not null && !next.StartsWith('-') : next is null || next.StartsWith('-'))
            {
                return CantRead;
            }

            if (!isSwitch)
            {
                i++;
            }
        }

        return Marked(rest) ? CantRead
            : !given.Contains("--apply") ? null
            : group == "settings" ? RouteSettingsApply
            : given.Contains("--require-reviews") ? null
            : RouteDeployApply;
    }

    private static bool HasCommandSubstitution(Word[] words) =>
        words.Any(w =>
        {
            if (w.Literal)
            {
                return false;
            }

            var raw = w.Raw.Replace("\\\r\n", "", StringComparison.Ordinal).Replace("\\\n", "", StringComparison.Ordinal);
            return raw.Contains("$(", StringComparison.Ordinal)
                || raw.Contains('`')
                || raw.Contains("<(", StringComparison.Ordinal)
                || raw.Contains(">(", StringComparison.Ordinal)
                || raw.Contains("=(", StringComparison.Ordinal);
        });

    // msagent (ECO-0023): the route is read first, from the literal words; a call that isn't one passes only when every word is plain.
    private static string? MsagentLine(string command, Segment segment, int msIdx = 0)
    {
        var words = segment.Words;
        var said = words.Skip(msIdx + 1).Where(w => w.Literal).Select(w => w.Value.ToLowerInvariant()).ToList();
        var agent = said.IndexOf("agent");
        var package = agent < 0 ? -1 : said.IndexOf("package", agent + 1);
        if (words[msIdx].Literal && agent >= 0 && (said.IndexOf("deploy", agent + 1) > 0 || (package > 0 && said.IndexOf("upload", package + 1) > 0)))
        {
            return RouteMsagent;
        }

        // A bare > or < takes the next word as its target; with none, the tokenizer cut the redirection off (>|, <&0).
        var plain = words.Select((w, j) => w.Redirect
            ? PlainRedirect().IsMatch(w.Raw) && (w.Raw[^1] is not ('>' or '<') || (j + 1 < words.Length && !words[j + 1].Redirect))
            : Plain(w) && !w.Value.StartsWith('@')).All(ok => ok);
        var cut = Next(command, segment.End) == '(' || Previous(command, segment.Start) == ')';
        return !plain || cut || MatchesMarker(Join(segment)) ? CantRead : null;
    }

    private static string FileName(string path) => path[(path.LastIndexOfAny(['/', '\\']) + 1)..];

    // npm's shims on Windows are pa.cmd, power-apps.cmd and npx.cmd.
    private static string Bin(string name) => name.EndsWith(".cmd", StringComparison.Ordinal) ? name[..^4] : name;

    private static ImportCall? ReadCli(Word[] words, List<string> lines)
    {
        var given = new Dictionary<string, Given>(StringComparer.Ordinal);
        for (var i = 3; i < words.Length; i++)
        {
            var word = words[i];
            if (word.Redirect)
            {
                // 2>&1 and >&2 change only where pac writes.
                if (word.Raw is not ("2>&1" or ">&2"))
                {
                    lines.Add(Stray);
                }

                continue;
            }

            if (!Canonical.TryGetValue(word.Value, out var flag))
            {
                var name = word.Value.Split('=')[0];
                lines.Add(!word.Value.StartsWith('-') ? Stray
                    : word.Value.Contains('=') && Canonical.TryGetValue(name, out var known) ? $"give {known} and its value as separate words"
                    : $"the gate doesn't read {Printable(name)}");
                continue;
            }

            var value = new Given("", true);
            if (!Switches.Contains(flag))
            {
                if (i + 1 >= words.Length || words[i + 1].Redirect)
                {
                    lines.Add($"{flag} is missing");
                    continue;
                }

                value = new Given(words[i + 1].Value, words[i + 1].Literal);
                i++;
            }

            if (!given.TryAdd(flag, value))
            {
                lines.Add($"{flag} is given twice");
            }
        }

        return Finish(given, lines);
    }

    // The checks both forms share; null (with lines added) when the call is not readable.
    private static ImportCall? Finish(Dictionary<string, Given> given, List<string> lines)
    {
        var before = lines.Count;
        foreach (var flag in new[] { "--path", "--environment" }.Where(f => !given.ContainsKey(f)))
        {
            lines.Add($"{flag} is missing");
        }

        foreach (var flag in new[] { "--path", "--settings-file" }.Where(given.ContainsKey))
        {
            var (value, literal) = (given[flag].Value, given[flag].Literal);
            if (!literal || value.Contains('\0'))
            {
                lines.Add($"{flag} {PathHint}");
            }
            else if (IsNetworkPath(value))
            {
                lines.Add($"{flag} must not be a network or device path");
            }
            else if (!Path.IsPathFullyQualified(value))
            {
                lines.Add($"{flag} {PathHint}");
            }
        }

        if (given.TryGetValue("--environment", out var environment) && !(environment.Literal && IsEnvironment(environment.Value)))
        {
            lines.Add("--environment must be an environment id or the https URL of a Dataverse host");
        }

        if (given.TryGetValue("--max-async-wait-time", out var wait) && !(wait.Literal && wait.Value.Length > 0 && wait.Value.All(char.IsAsciiDigit)))
        {
            lines.Add("--max-async-wait-time must be a whole number of minutes");
        }

        return lines.Count > before
            ? null
            : new ImportCall(given["--path"].Value, given["--environment"].Value, given.TryGetValue("--settings-file", out var settings) ? settings.Value : null, given.ContainsKey("--stage-and-upgrade"));
    }

    // A GUID, or the https URL of a Dataverse host (the hosts that drift and deploy read). It goes to pac org who --environment as --target, so it can never start with '-'.
    private static bool IsEnvironment(string value)
    {
        if (!value.All(c => c is > ' ' and < '\u007f'))
        {
            return false;
        }

        try
        {
            return Guid.TryParseExact(value, "D", out _) || DriftParsers.IsDataverseHost(DriftParsers.EnvironmentUrl(value));
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }

    // ---- the POSIX word splitter ------------------------------------------------------------------------------

    private static List<Segment> Tokenize(string s, out bool unclosed)
    {
        var closedAll = true;
        var segments = new List<Segment>();
        var words = new List<Word>();
        var value = new StringBuilder();
        var (start, segmentStart, segmentEnd) = (-1, 0, 0);
        var (literal, redirect) = (true, false);

        void Begin(int at)
        {
            if (start < 0)
            {
                (start, literal, redirect) = (at, true, false);
                value.Clear();
            }
        }

        void EndWord(int at)
        {
            if (start < 0)
            {
                return;
            }

            if (words.Count == 0)
            {
                segmentStart = start;
            }

            words.Add(new Word(value.ToString(), s[start..at], literal, redirect));
            (segmentEnd, start) = (at, -1);
        }

        void EndSegment(int at)
        {
            EndWord(at);
            if (words.Count > 0)
            {
                segments.Add(new Segment([.. words], segmentStart, segmentEnd));
                words.Clear();
            }
        }

        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            switch (c)
            {
                case ' ' or '\t':
                    EndWord(i);
                    break;
                case '\r':
                    // A shell keeps a carriage return in the word, so the word is not what it looks like.
                    Begin(i);
                    value.Append(c);
                    literal = false;
                    break;
                case '\n' or ';' or '|' or '(' or ')':
                    EndSegment(i);
                    break;
                case '&' when (start >= 0 && s[i - 1] == '>') || (i + 1 < s.Length && s[i + 1] == '>'):
                    // Part of a redirection (2>&1, >&2, &>), not a separator.
                    Begin(i);
                    value.Append(c);
                    literal = false;
                    break;
                case '&':
                    EndSegment(i);
                    break;
                case '<' or '>':
                    Begin(i);
                    value.Append(c);
                    (literal, redirect) = (false, true);
                    break;
                case '\\':
                    // Only a backslash and a newline join lines; before \r\n the shell escapes the \r and the newline ends the command.
                    if (i + 1 < s.Length && s[i + 1] == '\n')
                    {
                        i++;
                    }
                    else
                    {
                        Begin(i);
                        literal = false;
                        value.Append(i + 1 < s.Length ? s[++i] : c);
                    }

                    break;
                case '\'':
                    Begin(i);
                    var close = s.IndexOf('\'', i + 1);
                    closedAll &= close >= 0;
                    var end = close >= 0 ? close : s.Length;
                    value.Append(s, i + 1, end - i - 1);
                    i = end;
                    break;
                case '"':
                    Begin(i);
                    var closed = false;
                    for (i++; i < s.Length && !closed; i++)
                    {
                        var d = s[i];
                        if (d == '"')
                        {
                            closed = true;
                        }
                        else if (d == '\\' && i + 1 < s.Length && s[i + 1] == '\n')
                        {
                            i++;
                        }
                        else if (d == '\\' && i + 1 < s.Length && s[i + 1] is '$' or '`' or '"' or '\\')
                        {
                            literal = false;
                            value.Append(s[++i]);
                        }
                        else
                        {
                            literal &= d is not ('$' or '`');
                            value.Append(d);
                        }
                    }

                    closedAll &= closed;
                    i--;
                    break;
                case '$' when i + 1 < s.Length && s[i + 1] is '\'' or '"':
                    // $'...' and $"..." are quotes to the shell, so $'pac' is pac; the word is still not literal.
                    Begin(i);
                    literal = false;
                    break;
                case '$' or '`' or '*' or '?' or '[' or '{':
                    Begin(i);
                    value.Append(c);
                    literal = false;
                    break;
                case '~':
                    var leading = start < 0;
                    Begin(i);
                    value.Append(c);
                    literal &= !leading;
                    break;
                default:
                    Begin(i);
                    value.Append(c);
                    break;
            }
        }

        EndSegment(s.Length);
        unclosed = !closedAll;
        return segments;
    }
}

/// <summary>What a hook call is: not an import, a call to block with its reasons, or an import to check against the plan.</summary>
public abstract record ImportRead
{
    private ImportRead()
    {
    }

    /// <summary>Not an import: the gate allows it without reading the plan.</summary>
    public sealed record NotImport : ImportRead;

    /// <summary>A call to block. <paramref name="Unreadable"/> is true when the call itself could not be read (the guidance says how to write a readable import), false for a route that is always blocked.</summary>
    public sealed record Blocked(IReadOnlyList<string> Lines, bool Unreadable) : ImportRead;

    /// <summary>A readable import of one zip into one environment.</summary>
    public sealed record Check(ImportCall Call) : ImportRead;
}