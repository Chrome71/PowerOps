using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace PowerOps.Core.Flows;

/// <summary>A mocked action result in the static-result shape: status Succeeded, Failed or TimedOut, optional outputs and error.</summary>
public sealed record FlowMock(string Status, JsonNode? Outputs, JsonNode? Error);

/// <summary>What a run gets from the test. A null value means the test gave none: reading it makes the run unmocked.</summary>
public sealed record FlowRunInputs(
    JsonNode? TriggerOutputs,
    IReadOnlyDictionary<string, IReadOnlyList<FlowMock>> Mocks,
    IReadOnlyDictionary<string, JsonNode?> Parameters,
    string? UtcNow,
    string? Guid,
    JsonNode? Workflow);

public enum FlowRunOutcome { Finished, Unmocked, Unsupported, Invalid }

/// <summary>One call of an action: its status, its evaluated inputs, outputs and error (null when absent).</summary>
public sealed record ActionCall(string Status, JsonNode? Inputs, JsonNode? Outputs, JsonNode? Error);

/// <summary>The result of a run. Status is the run's status when Outcome is Finished; Message says why otherwise.</summary>
public sealed record FlowRun(
    FlowRunOutcome Outcome,
    string? Message,
    string? Status,
    IReadOnlyDictionary<string, IReadOnlyList<ActionCall>> Calls,
    IReadOnlyDictionary<string, JsonNode?> Variables,
    JsonNode? Response);

/// <summary>Runs a cloud flow definition offline, from Microsoft Learn's Workflow Definition Language pages: connector actions never run, the test's mocks answer for them.</summary>
public static class FlowSimulator
{
    /// <summary>Never throws for a flow or a test the simulator can't run: Outcome says why. Neither the definition nor the inputs are changed.</summary>
    public static FlowRun Run(JsonObject definition, FlowRunInputs inputs) => new Simulation(definition, inputs).Execute();

    /// <summary>The action types the simulator runs itself; the dispatch in <c>Perform</c> takes no other.</summary>
    public static IReadOnlyList<string> ActionTypes { get; } =
    [
        "Compose", "InitializeVariable", "SetVariable", "IncrementVariable", "AppendToStringVariable", "AppendToArrayVariable",
        "If", "Switch", "Scope", "Foreach", "Until", "Terminate", "Response", "ParseJson", "Query", "Wait",
    ];

    /// <summary>The action types a mock answers; an action of any type with its static result enabled takes one too.</summary>
    public static IReadOnlyList<string> MockedTypes { get; } = ["OpenApiConnection", "OpenApiConnectionWebhook", "Http", "Workflow"];

    private sealed class RunStop(FlowRunOutcome outcome, string message) : Exception(message)
    {
        public FlowRunOutcome Outcome { get; } = outcome;
    }

    private sealed record ActionInfo(string Name, string Type, JsonObject Definition, IReadOnlyList<string> Loops, long UntilCount);

    /// <summary>One level of the running loops: a Foreach (with its item), an Until, or a Query's current item (Loop is null).</summary>
    private sealed record Frame(string? Loop, JsonNode? Item, bool HasItem);

    private sealed class Var(string type)
    {
        public string Type { get; } = type;

        public JsonNode? Value { get; set; }
    }

    private sealed class Simulation(JsonObject definition, FlowRunInputs inputs) : IExpressionContext
    {
        private const int MaxCalls = 100_000;
        private const int MaxDepth = 64;
        private static readonly string[] Statuses = ["Succeeded", "Failed", "Skipped", "TimedOut"];
        private static readonly string[] VariableTypes = ["string", "integer", "float", "boolean", "array", "object"];

        // Only these properties of the inputs are evaluated; the rest (a Response's schema) is not.
        private static readonly Dictionary<string, string[]> EvaluatedInputs = new()
        {
            ["Response"] = ["statusCode", "headers", "body"],
            ["ParseJson"] = ["content"],
        };

        private sealed record BlockOrder(Dictionary<string, Dictionary<string, string[]>> After, List<string> Names);

        private readonly Dictionary<JsonObject, BlockOrder> _blocks = [];
        private readonly Dictionary<string, ActionInfo> _actions = [];
        private readonly Dictionary<string, List<ActionCall>> _calls = [];
        private readonly List<string> _order = [];
        private readonly Dictionary<string, int> _mockCalls = [];
        private readonly Dictionary<string, Var> _vars = [];
        private readonly List<Frame> _frames = [];
        private int _count;
        private long _bytes;
        private bool _ended;
        private bool _timeoutOnly; // the action just run is a container that failed only through unhandled timeouts
        private string? _runStatus;
        private JsonNode? _response;

        public FlowRun Execute()
        {
            try
            {
                var actions = Field<JsonObject>(definition, "actions", "The flow")
                    ?? throw new RunStop(FlowRunOutcome.Unsupported, "The flow has no 'actions' object.");
                Index(actions, []);
                CheckMocks();
                if (TriggerSkipsRun())
                {
                    return Finish("Skipped");
                }

                var status = RunBlock(actions);
                return Finish(_runStatus ?? (status == "TimedOut" ? "Failed" : status));
            }
            catch (RunStop stop)
            {
                return Finish(null, stop.Outcome, stop.Message);
            }
        }

        // IExpressionContext

        public JsonNode? Outputs(string action)
        {
            var info = Find(action);
            CheckLoops(info, $"outputs('{action}')");
            // the capture run M19: the outputs of a skipped action are null
            return _calls.TryGetValue(action, out var calls)
                ? calls[^1].Status == "Skipped" ? null : calls[^1].Outputs
                : throw new ExpressionException($"Action '{action}' has not run, so it has no outputs.");
        }

        public JsonNode? Result(string scope)
        {
            var info = Find(scope);
            if (info.Type is "Foreach" or "Until")
            {
                throw new UnsupportedException($"result('{scope}') of a {info.Type} is not supported.");
            }

            if (info.Type != "Scope")
            {
                throw new ExpressionException($"result() needs a Scope, but '{scope}' is a {info.Type}.");
            }

            CheckLoops(info, $"result('{scope}')");
            var children = (info.Definition["actions"] as JsonObject)?.Select(p => p.Key).ToHashSet() ?? [];
            var result = new JsonArray();
            foreach (var name in _order.AsEnumerable().Reverse().Where(children.Contains).Distinct().Reverse())
            {
                var call = _calls[name][^1];
                var entry = new JsonObject { ["name"] = name, ["inputs"] = call.Inputs?.DeepClone(), ["outputs"] = call.Outputs?.DeepClone(), ["status"] = call.Status };
                if (call.Error is not null)
                {
                    entry["error"] = call.Error.DeepClone();
                }

                result.Add(entry);
            }

            Charge(result); // the copies above count against the run's budget, as every other copy does
            return result;
        }

        public JsonNode? Items(string loop) =>
            (_frames.LastOrDefault(f => f.Loop == loop && f.HasItem) ?? throw new ExpressionException($"'{loop}' is not a Foreach that contains this action.")).Item;

        public JsonNode? Item() =>
            (_frames.LastOrDefault(f => f.HasItem) ?? throw new ExpressionException("item() is used outside a Foreach or a Query.")).Item;

        // The reads below hand out the shared node: Expression clones whatever it returns, and no function changes an argument.
        public JsonNode? TriggerOutputs() => inputs.TriggerOutputs ?? throw new UnmockedException("triggerOutputs() needs a value: set 'trigger' in the test.");

        public string UtcNow() => inputs.UtcNow ?? throw new UnmockedException("utcNow() needs a value: set 'utcNow' in the test.");

        public string Guid() => inputs.Guid ?? throw new UnmockedException("guid() needs a value: set 'guid' in the test.");

        public JsonNode? Workflow() => inputs.Workflow ?? throw new UnmockedException("workflow() needs a value: set 'workflow' in the test.");

        public JsonNode? Variable(string name) =>
            _vars.TryGetValue(name, out var v) ? v.Value : throw new ExpressionException($"Variable '{name}' is not initialized.");

        public JsonNode? Parameter(string name)
        {
            var parameter = (definition["parameters"] as JsonObject)?[name] as JsonObject ?? throw new ExpressionException($"The flow has no parameter '{name}'.");
            if (inputs.Parameters.TryGetValue(name, out var given))
            {
                return given;
            }

            return parameter.TryGetPropertyValue("defaultValue", out var fallback)
                ? fallback
                : throw new UnmockedException($"parameter '{name}' has no value: set it in the test or give the parameter a defaultValue.");
        }

        // Setup

        private static string? Str(JsonNode? node) => node is JsonValue v && v.TryGetValue(out string? s) ? s : null;

        private static bool? AsBool(JsonNode? node) => node is JsonValue v && v.TryGetValue(out bool b) ? b : null;

        private static JsonObject Error(string message) => new() { ["code"] = "InvalidTemplate", ["message"] = message };

        /// <summary>Every block of actions inside an action: <c>actions</c>, <c>else.actions</c>, <c>cases.*.actions</c> and <c>default.actions</c>.</summary>
        private static IEnumerable<JsonObject> Blocks(JsonObject action, string owner = "An action")
        {
            var holders = new List<JsonObject> { action };
            if (Field<JsonObject>(action, "else", owner) is { } @else)
            {
                if (!@else.ContainsKey("actions"))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"{owner} has 'else' with no 'actions' object.");
                }

                holders.Add(@else);
            }

            if (Field<JsonObject>(action, "default", owner) is { } @default)
            {
                holders.Add(@default);
            }

            if (Field<JsonObject>(action, "cases", owner) is { } cases)
            {
                foreach (var (caseName, caseNode) in cases.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (caseNode is not JsonObject caseObj)
                    {
                        throw new RunStop(FlowRunOutcome.Unsupported, $"{owner} has case '{caseName}' that is not an object.");
                    }

                    holders.Add(caseObj);
                }
            }

            return holders.Select(h => Field<JsonObject>(h, "actions", owner)).OfType<JsonObject>();
        }

        /// <summary>A property that may be absent but, when there, must be a <typeparamref name="T"/> (an object or an array): a malformed definition must not pass by running nothing.</summary>
        private static T? Field<T>(JsonObject holder, string key, string owner)
            where T : JsonNode =>
            holder.TryGetPropertyValue(key, out var node)
                ? node as T ?? throw new RunStop(FlowRunOutcome.Unsupported, $"{owner} has '{key}' that is not {(typeof(T) == typeof(JsonObject) ? "an object" : "an array")}.")
                : null;

        private static bool StaticResultOn(JsonObject action) =>
            action["runtimeConfiguration"] is JsonObject rc && rc["staticResult"] is JsonObject sr && Str(sr["staticResultOptions"]) == "Enabled";

        private static bool IsDynamicCaseValue(JsonNode? node)
        {
            if (node is not JsonValue v || !v.TryGetValue(out string? s))
            {
                return false;
            }

            // Matches Expression.Evaluate: a leading `@@` escapes the first `@`; only unescaped `@` or `@{` after it is dynamic.
            var start = s.StartsWith("@@", StringComparison.Ordinal) ? 2 : 0;
            return (start == 0 && s.StartsWith('@'))
                || s.IndexOf("@{", start, StringComparison.Ordinal) >= 0;
        }

        private static bool IsSwitchScalar(JsonNode? node) =>
            node is JsonValue v
            && (v.GetValueKind() == JsonValueKind.String
                || (!ExpressionFunctions.IsFloat(v) && ExpressionFunctions.TryLong(v, out _)));

        private static JsonNode? NormalizeStaticCase(JsonNode? node) =>
            node is JsonValue v && v.TryGetValue(out string? s) && s.StartsWith("@@", StringComparison.Ordinal)
                ? JsonValue.Create(s[1..])
                : node;

        private static bool TakesMock(ActionInfo action) => MockedTypes.Contains(action.Type) || StaticResultOn(action.Definition);

        private void Index(JsonObject block, IReadOnlyList<string> loops, int depth = 0)
        {
            foreach (var (name, node) in block)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, "An action has a blank name.");
                }

                if (node is not JsonObject action)
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' is not an object.");
                }

                var type = Str(action["type"]);
                if (string.IsNullOrWhiteSpace(type))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has no valid 'type' string.");
                }

                if (string.Equals(type, "InitializeVariable", StringComparison.OrdinalIgnoreCase) && depth > 0)
                {
                    // https://learn.microsoft.com/en-us/power-automate/create-variable-store-values: global/top level only.
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}': InitializeVariable is only allowed at the top level of a flow.");
                }

                if ((string.Equals(type, "Scope", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(type, "Foreach", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(type, "Until", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(type, "If", StringComparison.OrdinalIgnoreCase))
                    && !action.ContainsKey("actions"))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' ({type}) has no 'actions' object.");
                }

                if (type is "If" or "Until" && action["expression"] is null)
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' ({type}) has no 'expression'.");
                }

                if (type == "Foreach" && action["foreach"] is null)
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' (Foreach) has no 'foreach' input.");
                }

                var untilCount = type == "Until" ? ReadUntilCount(action, name) : 0;
                if (!_actions.TryAdd(name, new ActionInfo(name, type, action, loops, untilCount)))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"The flow has two actions named '{name}'.");
                }

                if (string.Equals(type, "Switch", StringComparison.OrdinalIgnoreCase))
                {
                    if (!action.ContainsKey("expression"))
                    {
                        throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' (Switch) has no 'expression'.");
                    }

                    if (!IsSwitchScalar(action["expression"]))
                    {
                        throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' (Switch) has 'expression' that is not a string or integer.");
                    }

                    if (!action.ContainsKey("cases"))
                    {
                        throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' (Switch) has no 'cases' object.");
                    }

                    var cases = Field<JsonObject>(action, "cases", $"Action '{name}'")!;
                    var seenCaseValues = new List<JsonNode?>();
                    foreach (var (caseName, caseNode) in cases.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        if (caseNode is not JsonObject caseObj)
                        {
                            throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has case '{caseName}' that is not an object.");
                        }

                        if (!caseObj.TryGetPropertyValue("case", out var caseValue))
                        {
                            throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has case '{caseName}' with no 'case' value.");
                        }

                        if (IsDynamicCaseValue(caseValue))
                        {
                            throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has dynamic Switch case value on '{caseName}'; Switch cases must be static constants.");
                        }

                        if (!IsSwitchScalar(caseValue))
                        {
                            throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has case '{caseName}' with a 'case' value that is not a string or integer.");
                        }

                        if (!caseObj.ContainsKey("actions"))
                        {
                            throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has case '{caseName}' with no 'actions' object.");
                        }

                        var normalizedCase = NormalizeStaticCase(caseValue);
                        if (seenCaseValues.Any(prev => JsonNode.DeepEquals(prev, normalizedCase)))
                        {
                            throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has duplicate Switch case value on '{caseName}'.");
                        }

                        seenCaseValues.Add(normalizedCase);
                    }

                    if (Field<JsonObject>(action, "default", $"Action '{name}'") is { } defaultObj && !defaultObj.ContainsKey("actions"))
                    {
                        throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' (Switch) has 'default' with no 'actions' object.");
                    }
                }

                foreach (var inner in Blocks(action, $"Action '{name}'"))
                {
                    Index(inner, type is "Foreach" or "Until" ? [.. loops, name] : loops, depth + 1);
                }
            }

            // Resolve dependencies even for blocks a trigger, mock, branch or Terminate will skip.
            _blocks.Add(block, OrderBlock(block));
        }

        private void CheckMocks()
        {
            foreach (var (name, list) in inputs.Mocks)
            {
                if (!_actions.TryGetValue(name, out var action))
                {
                    throw new RunStop(FlowRunOutcome.Invalid, $"Mock '{name}' names no action in the flow.");
                }

                if (!TakesMock(action))
                {
                    throw new RunStop(FlowRunOutcome.Invalid, $"Mock '{name}' is on a {action.Type} action; only OpenApiConnection, OpenApiConnectionWebhook, Http and Workflow actions, and actions with a static result enabled, take a mock.");
                }

                if (list.FirstOrDefault(m => m.Status is not ("Succeeded" or "Failed" or "TimedOut")) is { } bad)
                {
                    throw new RunStop(FlowRunOutcome.Invalid, $"Mock '{name}' has status '{bad.Status}'; use Succeeded, Failed or TimedOut.");
                }
            }
        }

        private bool TriggerSkipsRun()
        {
            if (!definition.TryGetPropertyValue("triggers", out var triggersNode))
            {
                return false;
            }

            if (triggersNode is not JsonObject triggers)
            {
                throw new RunStop(FlowRunOutcome.Unsupported, "Flow definition has 'triggers' that is not an object.");
            }

            if (triggers.Count == 0)
            {
                return false;
            }

            if (triggers.Count > 1)
            {
                throw new RunStop(FlowRunOutcome.Unsupported, "The flow has more than one trigger.");
            }

            var (triggerName, triggerNode) = triggers.Single();
            if (triggerNode is not JsonObject trigger)
            {
                throw new RunStop(FlowRunOutcome.Unsupported, $"Flow trigger '{triggerName}' is not an object.");
            }

            if (string.IsNullOrWhiteSpace(Str(trigger["type"])))
            {
                throw new RunStop(FlowRunOutcome.Unsupported, $"Flow trigger '{triggerName}' has no 'type' string.");
            }

            if (trigger.ContainsKey("splitOn"))
            {
                throw new RunStop(FlowRunOutcome.Unsupported, "The trigger has splitOn, which is not supported.");
            }

            foreach (var condition in Field<JsonArray>(trigger, "conditions", "The trigger") ?? [])
            {
                try
                {
                    var holds = AsBool(Expression.EvaluateCondition((condition as JsonObject)?["expression"], this))
                        ?? throw new ExpressionException("it does not give a boolean");
                    if (!holds)
                    {
                        return true;
                    }
                }
                catch (ExpressionException e)
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"A trigger condition could not be evaluated: {e.Message}");
                }
                catch (UnmockedException e)
                {
                    throw new RunStop(FlowRunOutcome.Unmocked, $"A trigger condition: {e.Message}");
                }
                catch (UnsupportedException e)
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"A trigger condition: {e.Message}");
                }
            }

            return false;
        }

        private FlowRun Finish(string? status, FlowRunOutcome outcome = FlowRunOutcome.Finished, string? message = null) => new(
            outcome,
            message,
            status,
            _calls.ToDictionary(p => p.Key, p => (IReadOnlyList<ActionCall>)p.Value),
            _vars.ToDictionary(p => p.Key, p => p.Value.Value?.DeepClone()),
            _response?.DeepClone());

        // Running

        // Every call, loop iteration and item counts, so a loop with an empty body still ends.
        private void Tick()
        {
            if (++_count > MaxCalls)
            {
                throw new RunStop(FlowRunOutcome.Unsupported, $"The run made more than {MaxCalls} action calls; the simulator stops there.");
            }
        }

        private static bool TooDeep(JsonNode? node, int level = 1) => node switch
        {
            JsonObject o => level > MaxDepth || o.Any(p => TooDeep(p.Value, level + 1)),
            JsonArray a => level > MaxDepth || a.Any(i => TooDeep(i, level + 1)),
            _ => false,
        };

        private static void CheckDepth(JsonNode? value)
        {
            if (TooDeep(value))
            {
                throw new UnsupportedException($"a value nested deeper than {MaxDepth} levels is not supported.");
            }
        }

        /// <summary>Adds bytes copied by an operation (2 a character) to the run's total, so a loop of appends or of string functions can't copy without limit.</summary>
        public void ChargeCopy(long characters)
        {
            _bytes += 2 * characters;
            CheckBudget();
        }

        private void CheckBudget()
        {
            if (_bytes > ExpressionFunctions.MaxRunBytes)
            {
                throw new UnsupportedException("the run's recorded and copied values pass 256 MB.");
            }
        }

        /// <summary>Adds the size of a recorded value to the run's total: 2 bytes a character plus a constant a node, counted node by node and stopped as soon as the budget is passed.</summary>
        private void Charge(JsonNode? value)
        {
            var pending = new Stack<JsonNode?>();
            pending.Push(value);
            while (pending.TryPop(out var node))
            {
                _bytes += ExpressionFunctions.NodeBytes;
                switch (node)
                {
                    case JsonObject o:
                        foreach (var (key, item) in o)
                        {
                            _bytes += 2L * key.Length;
                            pending.Push(item);
                        }

                        break;
                    case JsonArray a:
                        foreach (var item in a)
                        {
                            pending.Push(item);
                        }

                        break;
                    case JsonValue v when v.TryGetValue(out string? text):
                        _bytes += 2L * text.Length;
                        break;
                }

                CheckBudget();
            }
        }

        private void Record(string name, ActionCall call)
        {
            Tick();
            try
            {
                CheckDepth(call.Inputs);
                CheckDepth(call.Outputs);
                CheckDepth(call.Error);
                Charge(call.Inputs);
                Charge(call.Outputs);
                Charge(call.Error);
            }
            catch (UnsupportedException e)
            {
                throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}': {e.Message}");
            }

            if (!_calls.TryGetValue(name, out var list))
            {
                _calls[name] = list = [];
            }

            list.Add(call);
            _order.Add(name);
        }

        /// <summary>Why an action is skipped: the error code and wording of the capture run (Try_next, Never_compose, Empty_inner); null records no error.</summary>
        private sealed record Skip(string Code, Func<string, string> Message);

        private static readonly Skip NotTaken = new("ActionBranchingConditionNotSatisfied", n => $"The execution of template action '{n}' skipped: the branching condition for this action is not satisfied.");

        private static readonly Skip NoItems = new("ActionConditionFailed", n => $"The execution of template action '{n}' is skipped: there are no items to repeat.");

        private static Skip RunAfterNotMet(string predecessor, string[] expected, string actual) =>
            new("ActionConditionFailed", n => $"The execution of template action '{n}' is skipped: the 'runAfter' condition for action '{predecessor}' is not satisfied. Expected status values {string.Join(", ", expected.Select(e => $"'{e}'"))} and actual value '{actual}'.");

        private void SkipAction(string name, JsonObject action, Skip? why)
        {
            var error = why is null ? null : new JsonObject { ["code"] = why.Code, ["message"] = why.Message(name) };
            Record(name, new ActionCall("Skipped", null, null, error));
            SkipChildren(action, why is null ? null : NotTaken);
        }

        private void SkipBlock(JsonObject block, Skip? why)
        {
            foreach (var (name, action) in block)
            {
                SkipAction(name, (JsonObject)action!, why);
            }
        }

        // Nothing in the capture shows the actions inside a skipped action; they get the branching code, as the actions in an untaken branch do.
        private void SkipChildren(JsonObject action, Skip? why)
        {
            foreach (var block in Blocks(action))
            {
                SkipBlock(block, why);
            }
        }

        private static BlockOrder OrderBlock(JsonObject block)
        {
            var after = block.ToDictionary(p => p.Key, p => ReadRunAfter(block, p.Key, (JsonObject)p.Value!));
            var order = new List<string>(block.Count);

            // Kahn's algorithm: the ready set is ordered by definition index, so the first ready action in definition order still goes first.
            var names = block.Select(p => p.Key).ToList();
            var index = names.Select((n, i) => (n, i)).ToDictionary(p => p.n, p => p.i);
            var unmetCount = names.Select(n => after[n].Count).ToArray();
            var dependents = names.Select(_ => new List<int>()).ToArray();
            for (var i = 0; i < names.Count; i++)
            {
                foreach (var predecessor in after[names[i]].Keys)
                {
                    dependents[index[predecessor]].Add(i);
                }
            }

            var ready = new SortedSet<int>(Enumerable.Range(0, names.Count).Where(i => unmetCount[i] == 0));
            while (ready.Count > 0)
            {
                var next = ready.Min;
                ready.Remove(next);
                order.Add(names[next]);
                foreach (var dependent in dependents[next])
                {
                    if (--unmetCount[dependent] == 0)
                    {
                        ready.Add(dependent);
                    }
                }
            }

            if (order.Count != names.Count)
            {
                var pending = names.Where((_, i) => unmetCount[i] > 0);
                throw new RunStop(FlowRunOutcome.Unsupported, $"The runAfter of {string.Join(", ", pending.Select(n => $"'{n}'"))} forms a cycle.");
            }

            return new BlockOrder(after, order);
        }

        /// <summary>Runs a block of actions and returns its status.</summary>
        private string RunBlock(JsonObject? block)
        {
            if (block is null)
            {
                return "Succeeded";
            }

            var (after, order) = _blocks[block];
            var done = new Dictionary<string, string>();
            var timeoutOnly = new HashSet<string>();
            foreach (var next in order)
            {
                if (_ended)
                {
                    break;
                }

                // Learn doesn't say whether a container that failed only through a timeout is Failed or TimedOut, so a handler must list both.
                if (after[next].OrderBy(p => p.Key, StringComparer.Ordinal).FirstOrDefault(p => timeoutOnly.Contains(p.Key) && p.Value.Contains("Failed") != p.Value.Contains("TimedOut")) is { Key: { } container, Value: { } statuses })
                {
                    var listed = statuses.Contains("Failed") ? "Failed" : "TimedOut";
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{next}' runs after '{container}' on {listed} only, and '{container}' failed because an action in it timed out: Learn doesn't say whether '{container}' is then Failed or TimedOut. List both in its runAfter.");
                }

                if (after[next].All(p => p.Value.Contains(done[p.Key])))
                {
                    done[next] = RunAction(_actions[next]);
                    if (_timeoutOnly)
                    {
                        timeoutOnly.Add(next);
                    }
                }
                else
                {
                    var unmet = after[next].Where(p => !p.Value.Contains(done[p.Key])).OrderBy(p => p.Key, StringComparer.Ordinal).First();
                    SkipAction(next, (JsonObject)block[next]!, RunAfterNotMet(unmet.Key, unmet.Value, done[unmet.Key]));
                    done[next] = "Skipped";
                }
            }

            if (_ended)
            {
                foreach (var (name, action) in block.Where(p => !done.ContainsKey(p.Key)))
                {
                    SkipAction(name, (JsonObject)action!, null);
                }
            }

            // An action that ended Failed or TimedOut is handled when an action of the block that ran (not Skipped) lists that same status for it.
            // The block is Failed when one is unhandled, and TimedOut when every unhandled one timed out or is a container that failed only that way.
            bool Handled(string name, string status) => after.Any(h => h.Value.TryGetValue(name, out var on) && on.Contains(status) && done.TryGetValue(h.Key, out var ran) && ran != "Skipped");
            var unhandled = done.Where(p => p.Value is "Failed" or "TimedOut" && !Handled(p.Key, p.Value)).ToList();
            return unhandled.Count == 0 ? "Succeeded" : unhandled.All(p => p.Value == "TimedOut" || timeoutOnly.Contains(p.Key)) ? "TimedOut" : "Failed";
        }

        private static Dictionary<string, string[]> ReadRunAfter(JsonObject block, string name, JsonObject action)
        {
            var result = new Dictionary<string, string[]>();
            foreach (var (predecessor, statuses) in (Field<JsonObject>(action, "runAfter", $"Action '{name}'") ?? []).OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (!block.ContainsKey(predecessor))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' runs after '{predecessor}', which is not in the same block.");
                }

                var list = (statuses as JsonArray ?? throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has 'runAfter' for '{predecessor}' that is not an array of statuses.")).Select(Str).ToArray();
                if (list.Length == 0)
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' lists no 'runAfter' status for '{predecessor}'.");
                }

                foreach (var status in list.Where(s => s is null || !Statuses.Contains(s)))
                {
                    throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has the runAfter status '{status}' for '{predecessor}'; use Succeeded, Failed, Skipped or TimedOut.");
                }

                result[predecessor] = list!;
            }

            return result;
        }

        private string RunAction(ActionInfo action)
        {
            ActionCall call;
            _timeoutOnly = false;
            try
            {
                call = Perform(action);
            }
            catch (ExpressionException e)
            {
                _timeoutOnly = false;
                call = new ActionCall("Failed", null, null, Error(e.Message));
            }
            catch (UnmockedException e)
            {
                throw new RunStop(FlowRunOutcome.Unmocked, $"Action '{action.Name}': {e.Message}");
            }
            catch (UnsupportedException e)
            {
                throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{action.Name}': {e.Message}");
            }

            Record(action.Name, call);
            return call.Status;
        }

        private ActionCall Perform(ActionInfo action)
        {
            var def = action.Definition;
            if (def.ContainsKey("operationOptions"))
            {
                throw new UnsupportedException("operationOptions is not supported.");
            }

            if (TakesMock(action))
            {
                return Mocked(action);
            }

            if (!ActionTypes.Contains(action.Type))
            {
                throw new UnsupportedException($"the action type '{action.Type}' is not supported.");
            }

            switch (action.Type)
            {
                case "Compose":
                    var value = EvaluateInputs(action);
                    return new("Succeeded", value, value?.DeepClone(), null);
                case "InitializeVariable":
                    return InitializeVariable(action);
                case "SetVariable":
                case "IncrementVariable":
                case "AppendToStringVariable":
                case "AppendToArrayVariable":
                    return ChangeVariable(action);
                case "If":
                    var holds = AsBool(Expression.EvaluateCondition(def["expression"], this)) ?? throw new ExpressionException("The condition of If must give a boolean.");
                    return Branch(def, holds ? def["actions"] : (def["else"] as JsonObject)?["actions"]);
                case "Switch":
                    var subject = Expression.EvaluateValue(def["expression"], this);
                    if (!IsSwitchScalar(subject))
                    {
                        throw new ExpressionException("The expression of Switch must give a string or an integer.");
                    }

                    var chosen = (def["cases"] as JsonObject)?.Select(c => c.Value).OfType<JsonObject>().FirstOrDefault(c => JsonNode.DeepEquals(NormalizeStaticCase(c["case"]), subject)) ?? def["default"] as JsonObject;
                    return Branch(def, chosen?["actions"]);
                case "Scope":
                    // the capture run (Try): a Scope that fails because of its actions
                    return Contained(RunBlock(def["actions"] as JsonObject)) is "Failed"
                        ? new("Failed", null, null, new JsonObject { ["code"] = "ActionFailed", ["message"] = "An action failed. No dependent actions succeeded." })
                        : Status("Succeeded");
                case "Foreach":
                    return Foreach(action);
                case "Until":
                    return Until(action);
                case "Terminate":
                    var terminate = EvaluateInputs(action);
                    _runStatus = Str((terminate as JsonObject)?["runStatus"]);
                    if (_runStatus is not ("Succeeded" or "Failed" or "Cancelled"))
                    {
                        throw new UnsupportedException($"Terminate with runStatus '{_runStatus}' is not supported.");
                    }

                    _ended = true;
                    return new("Succeeded", terminate, null, null);
                case "Response":
                    var response = EvaluateInputs(action);
                    _response ??= response?.DeepClone();
                    return new("Succeeded", response, response?.DeepClone(), null);
                case "ParseJson":
                    return ParseJson(action);
                case "Query":
                    return Query(action);
                case "Wait":
                    return new("Succeeded", EvaluateInputs(action), null, null);
                default:
                    throw new UnreachableException($"'{action.Type}' is in ActionTypes but has no case here.");
            }
        }

        private static ActionCall Status(string status) => new(status, null, null, null);

        // Every container ends through here: a block that timed out is recorded Failed, and _timeoutOnly says it did so only through timeouts.
        private string Contained(string status)
        {
            _timeoutOnly = status == "TimedOut";
            return _timeoutOnly ? "Failed" : status;
        }

        private ActionCall Branch(JsonObject action, JsonNode? taken)
        {
            foreach (var block in Blocks(action).Where(b => !ReferenceEquals(b, taken)))
            {
                SkipBlock(block, NotTaken);
            }

            return Status(Contained(taken is JsonObject block2 ? RunBlock(block2) : "Succeeded"));
        }

        private JsonNode? EvaluateInputs(ActionInfo action)
        {
            var node = action.Definition["inputs"];
            if (node is JsonObject obj && EvaluatedInputs.TryGetValue(action.Type, out var keys))
            {
                node = new JsonObject(obj.Where(p => keys.Contains(p.Key)).Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone())));
            }

            return Expression.EvaluateValue(node, this);
        }

        private ActionCall Mocked(ActionInfo action)
        {
            var evaluated = EvaluateInputs(action);
            var calls = _mockCalls.GetValueOrDefault(action.Name);
            if (!inputs.Mocks.TryGetValue(action.Name, out var list))
            {
                throw new UnmockedException(StaticResultOn(action.Definition)
                    ? "its static result is on, so the test needs a mock for it."
                    : "it never runs in a test, so the test needs a mock for it.");
            }

            if (calls >= list.Count)
            {
                throw new UnmockedException($"call {calls + 1} has no mock; the test gives {list.Count}.");
            }

            _mockCalls[action.Name] = calls + 1;
            SkipChildren(action.Definition, NotTaken);
            var mock = list[calls];
            return new(mock.Status, evaluated, mock.Outputs?.DeepClone(), mock.Error?.DeepClone());
        }

        private static bool Matches(string type, JsonNode? value) => value is null || type switch
        {
            "string" => value is JsonValue s && s.GetValueKind() == JsonValueKind.String,
            "integer" => ExpressionFunctions.TryLong(value, out _),
            "float" => value is JsonValue n && n.GetValueKind() == JsonValueKind.Number,
            "boolean" => value is JsonValue b && b.GetValueKind() is JsonValueKind.True or JsonValueKind.False,
            "array" => value is JsonArray,
            _ => value is JsonObject,
        };

        private static void CheckType(string name, string type, JsonNode? value)
        {
            if (!Matches(type, value))
            {
                throw new UnsupportedException($"the value of variable '{name}' is not a {type}, which the variable is declared as.");
            }
        }

        private ActionCall InitializeVariable(ActionInfo action)
        {
            var evaluated = EvaluateInputs(action);
            if (evaluated is JsonObject { } many && many["variables"] is JsonArray { Count: > 1 })
            {
                // https://learn.microsoft.com/en-us/power-automate/create-variable-store-values: one variable per action.
                throw new UnsupportedException("InitializeVariable accepts only one variable per action in Power Automate; use separate InitializeVariable actions.");
            }

            if (evaluated is not JsonObject { } io || io["variables"] is not JsonArray { Count: 1 } list)
            {
                throw new UnsupportedException("it has no variable to initialize.");
            }

            foreach (var item in list)
            {
                if (item is not JsonObject variable)
                {
                    throw new UnsupportedException("one of its variables is not an object.");
                }

                var name = Str(variable["name"]) ?? throw new UnsupportedException("its variable has no name.");
                var type = Str(variable["type"])?.ToLowerInvariant();
                if (type is null || !VariableTypes.Contains(type))
                {
                    throw new UnsupportedException($"variable type '{Str(variable["type"])}' is not supported.");
                }

                CheckType(name, type, variable["value"]);
                CheckDepth(variable["value"]);
                Charge(variable["value"]);

                // the capture run M17: a string variable initialized without a value reads as ""
                _vars[name] = new Var(type) { Value = type == "string" && !variable.ContainsKey("value") ? JsonValue.Create("") : variable["value"]?.DeepClone() };
            }

            return new("Succeeded", evaluated, null, null);
        }

        private ActionCall ChangeVariable(ActionInfo action)
        {
            var evaluated = EvaluateInputs(action);
            var name = Str((evaluated as JsonObject)?["name"]) ?? throw new UnsupportedException("it has no variable name.");
            var value = (evaluated as JsonObject)?["value"];
            var variable = _vars.GetValueOrDefault(name) ?? throw new ExpressionException($"Variable '{name}' is not initialized.");
            switch (action.Type)
            {
                case "SetVariable":
                    CheckType(name, variable.Type, value);
                    CheckDepth(value);
                    Charge(value);
                    variable.Value = value?.DeepClone();
                    break;
                case "IncrementVariable":
                    variable.Value = Increment(name, variable, value);
                    break;
                case "AppendToStringVariable":
                    if (variable.Type != "string" || Str(value) is not { } text)
                    {
                        throw new UnsupportedException($"appending to '{name}' needs a string variable and a string value.");
                    }

                    var length = (long)(Str(variable.Value)?.Length ?? 0) + text.Length;
                    ExpressionFunctions.CheckLength(length);
                    Charge(value);
                    ChargeCopy(length);
                    variable.Value = Str(variable.Value) + text;
                    break;
                default:
                    if (variable.Type != "array")
                    {
                        throw new UnsupportedException($"appending to '{name}' needs an array variable.");
                    }

                    CheckDepth(value);
                    Charge(value);
                    var array = variable.Value as JsonArray ?? new JsonArray();
                    array.Add(value?.DeepClone());
                    variable.Value = array;
                    break;
            }

            return new("Succeeded", evaluated, null, null);
        }

        // Learn, "Increment variable": only an integer or float variable; value is optional and defaults to 1
        // https://learn.microsoft.com/azure/logic-apps/logic-apps-create-variables-store-values#increment-variable
        private static JsonNode Increment(string name, Var variable, JsonNode? by)
        {
            if (variable.Type is not ("integer" or "float"))
            {
                throw new UnsupportedException($"incrementing '{name}' needs an integer or float variable.");
            }

            by ??= JsonValue.Create(1);
            if (variable.Type == "integer")
            {
                // not on Learn: an integer variable takes an integer value, and a result past 64 bits is not supported
                if (!ExpressionFunctions.TryLong(by, out var step) || !ExpressionFunctions.TryLong(variable.Value, out var current))
                {
                    throw new UnsupportedException($"incrementing the integer variable '{name}' needs an integer value.");
                }

                try
                {
                    return JsonValue.Create(checked(current + step));
                }
                catch (OverflowException)
                {
                    throw new UnsupportedException($"incrementing '{name}' gives a number past 64 bits.");
                }
            }

            if (by is not JsonValue v || v.GetValueKind() != JsonValueKind.Number || variable.Value is not JsonValue c || c.GetValueKind() != JsonValueKind.Number)
            {
                throw new UnsupportedException($"incrementing the float variable '{name}' needs a number.");
            }

            var sum = double.Parse(c.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture) + double.Parse(v.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(sum) ? JsonValue.Create(sum) : throw new UnsupportedException($"incrementing '{name}' gives a number too large for JSON.");
        }

        private ActionCall Foreach(ActionInfo action)
        {
            var items = Expression.EvaluateValue(action.Definition["foreach"], this) as JsonArray ?? throw new ExpressionException("The foreach input must be an array.");
            Charge(items); // the array is evaluated again, so copied again, each time the loop runs
            var failed = false;
            var timedOut = false;
            if (items.Count == 0 && action.Definition["actions"] is JsonObject unused)
            {
                // the capture run (Empty_inner): the actions in a Foreach with no items are recorded as skipped
                SkipBlock(unused, NoItems);
            }

            foreach (var item in items)
            {
                if (_ended)
                {
                    break;
                }

                Tick();
                _frames.Add(new Frame(action.Name, item?.DeepClone(), true));
                try
                {
                    var result = RunBlock(action.Definition["actions"] as JsonObject);
                    failed |= result == "Failed";
                    timedOut |= result == "TimedOut";
                }
                finally
                {
                    _frames.RemoveAt(_frames.Count - 1);
                }
            }

            return Status(Contained(failed ? "Failed" : timedOut ? "TimedOut" : "Succeeded"));
        }

        private static long ReadUntilCount(JsonObject action, string name)
        {
            if (Field<JsonObject>(action, "limit", $"Action '{name}'") is not { } limit || !limit.ContainsKey("count"))
            {
                return 60;
            }

            return ExpressionFunctions.TryLong(limit["count"], out var count) && count >= 0
                ? count
                : throw new RunStop(FlowRunOutcome.Unsupported, $"Action '{name}' has 'limit.count' that is not a non-negative integer.");
        }

        private ActionCall Until(ActionInfo action)
        {
            var status = "Succeeded";
            for (long i = 0; i < action.UntilCount && !_ended; i++)
            {
                Tick();
                _frames.Add(new Frame(action.Name, null, false));
                try
                {
                    status = RunBlock(action.Definition["actions"] as JsonObject);

                    // Learn: a failed iteration does not stop the loop; the Until is Failed only if its last iteration failed.
                    if (_ended || (AsBool(Expression.EvaluateCondition(action.Definition["expression"], this)) ?? throw new ExpressionException("The condition of Until must give a boolean.")))
                    {
                        break;
                    }
                }
                finally
                {
                    _frames.RemoveAt(_frames.Count - 1);
                }
            }

            return Status(Contained(status));
        }

        private ActionCall ParseJson(ActionInfo action)
        {
            var evaluated = EvaluateInputs(action);
            var content = (evaluated as JsonObject)?["content"];
            JsonNode? body;
            if (content is JsonValue v && v.TryGetValue(out string? text))
            {
                try
                {
                    body = ExpressionFunctions.ParseJson(text);
                }
                catch (JsonException e)
                {
                    return new ActionCall("Failed", evaluated, null, Error($"The content is not valid JSON: {e.Message}"));
                }
            }
            else
            {
                body = content?.DeepClone();
            }

            return new("Succeeded", evaluated, new JsonObject { ["body"] = body }, null);
        }

        private ActionCall Query(ActionInfo action)
        {
            var parameters = action.Definition["inputs"] as JsonObject;
            var source = Expression.EvaluateValue(parameters?["from"], this) as JsonArray ?? throw new ExpressionException("The from input of Query must be an array.");
            var where = parameters?["where"];
            var kept = new JsonArray();
            foreach (var item in source)
            {
                _frames.Add(new Frame(null, item?.DeepClone(), true));
                try
                {
                    if (AsBool(Expression.EvaluateCondition(where, this)) ?? throw new ExpressionException("The where input of Query must give a boolean."))
                    {
                        kept.Add(item?.DeepClone());
                    }
                }
                finally
                {
                    _frames.RemoveAt(_frames.Count - 1);
                }
            }

            return new("Succeeded", new JsonObject { ["from"] = source, ["where"] = where?.DeepClone() }, new JsonObject { ["body"] = kept }, null);
        }

        private ActionInfo Find(string name) =>
            _actions.TryGetValue(name, out var info) ? info : throw new ExpressionException($"The flow has no action '{name}'.");

        private void CheckLoops(ActionInfo target, string call)
        {
            if (target.Loops.Any(loop => !_frames.Any(f => f.Loop == loop)))
            {
                throw new UnsupportedException($"{call} reads the action '{target.Name}', which is inside a loop that the reading action is not in; the simulator does not support that.");
            }
        }
    }
}