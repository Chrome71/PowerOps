using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using PowerOps.Core.Flows;
using PowerOps.Tests.Shared;

namespace PowerOps.Core.Tests;

public class FlowSimulatorTests
{
    private const string Manual = """{"manual":{"type":"Request","kind":"Button"}}""";

    private static JsonNode J(string json) => JsonNode.Parse(json)!;

    private static string Def(string actions, string triggers = Manual, string parameters = "{}") =>
        "{\"triggers\":" + triggers + ",\"actions\":" + actions + ",\"parameters\":" + parameters + "}";

    private static FlowMock Ok(string? outputs = null) => new("Succeeded", outputs is null ? null : J(outputs), null);

    private static FlowMock Fail(string? error = null) => new("Failed", null, error is null ? null : J(error));

    private static FlowMock TimedOut(string? error = null) => new("TimedOut", null, error is null ? null : J(error));

    private static Dictionary<string, IReadOnlyList<FlowMock>> Mocks(params (string Name, FlowMock[] List)[] items) =>
        items.ToDictionary(i => i.Name, i => (IReadOnlyList<FlowMock>)i.List);

    private static FlowRunInputs In(
        string? trigger = null,
        Dictionary<string, IReadOnlyList<FlowMock>>? mocks = null,
        Dictionary<string, JsonNode?>? parameters = null,
        string? utcNow = null,
        string? guid = null,
        string? workflow = null) =>
        new(trigger is null ? null : J(trigger), mocks ?? [], parameters ?? [], utcNow, guid, workflow is null ? null : J(workflow));

    private static FlowRun Run(string actions, FlowRunInputs? inputs = null, string triggers = Manual, string parameters = "{}") =>
        FlowSimulator.Run((JsonObject)J(Def(actions, triggers, parameters)), inputs ?? In());

    private static string St(FlowRun run, string action, int call = 0) => run.Calls[action][call].Status;

    private static void Same(string expected, JsonNode? actual) =>
        Assert.True(JsonNode.DeepEquals(J(expected), actual), actual?.ToJsonString() ?? "null");

    private static string Compose(string value, string runAfter = "{}") => """{"type":"Compose","inputs":""" + value + ""","runAfter":""" + runAfter + "}";

    private static string Var(string name, string type, string? value = null, string runAfter = "{}") =>
        "{\"type\":\"InitializeVariable\",\"inputs\":{\"variables\":[{\"name\":\"" + name + "\",\"type\":\"" + type + "\"" + (value is null ? "" : ",\"value\":" + value) + "}]},\"runAfter\":" + runAfter + "}";

    private static string After(string action, string status = "Succeeded") => "{\"" + action + "\":[\"" + status + "\"]}";

    // Compose and variables

    [Fact]
    public void Compose_returns_its_evaluated_inputs()
    {
        var run = Run("""{"C":""" + Compose("""{"a":"@concat('x','y')","b":[1,"@{1}"]}""") + "}");

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", run.Status);
        Assert.Equal("Succeeded", St(run, "C"));
        Same("""{"a":"xy","b":[1,"1"]}""", run.Calls["C"][0].Inputs);
        Same("""{"a":"xy","b":[1,"1"]}""", run.Calls["C"][0].Outputs);
    }

    [Fact]
    public void Variables_are_set_and_appended_by_type()
    {
        var run = Run("{" + string.Join(",",
            "\"Init\":" + Var("s", "String", "\"a\""),
            "\"Add\":{\"type\":\"AppendToStringVariable\",\"inputs\":{\"name\":\"s\",\"value\":\"b\"},\"runAfter\":" + After("Init") + "}",
            "\"Arr\":" + Var("arr", "array", "[1]", After("Add")),
            "\"AddArr\":{\"type\":\"AppendToArrayVariable\",\"inputs\":{\"name\":\"arr\",\"value\":{\"k\":\"@variables('s')\"}},\"runAfter\":" + After("Arr") + "}",
            "\"N\":" + Var("n", "integer", "3", After("AddArr")),
            "\"SetN\":{\"type\":\"SetVariable\",\"inputs\":{\"name\":\"n\",\"value\":4},\"runAfter\":" + After("N") + "}",
            "\"F\":" + Var("f", "Float", "1.5", After("SetN")),
            "\"B\":" + Var("b", "boolean", "true", After("F")),
            "\"O\":" + Var("o", "OBJECT", null, After("B"))) + "}");

        Assert.Equal("Succeeded", run.Status);
        Assert.Equal("ab", (string?)run.Variables["s"]);
        Same("""[1,{"k":"ab"}]""", run.Variables["arr"]);
        Assert.Equal(4, (int?)run.Variables["n"]);
        Assert.Equal(1.5, (double?)run.Variables["f"]);
        Assert.True((bool?)run.Variables["b"]);
        Assert.Null(run.Variables["o"]);
        Assert.True(run.Variables.ContainsKey("o"));
    }

    [Theory]
    [InlineData("integer", "\"x\"")]
    [InlineData("string", "1")]
    [InlineData("boolean", "\"true\"")]
    [InlineData("array", "{}")]
    [InlineData("object", "[]")]
    [InlineData("float", "true")]
    public void A_variable_value_of_another_type_is_unsupported(string type, string value)
    {
        var run = Run("{\"V\":" + Var("v", type, value) + "}");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'V'", run.Message);
    }

    // https://learn.microsoft.com/en-us/power-automate/create-variable-store-values: one InitializeVariable action declares one variable.
    [Fact]
    public void Two_variables_in_one_action_are_unsupported()
    {
        var run = Run("""{"V":{"type":"InitializeVariable","inputs":{"variables":[{"name":"a","type":"integer","value":1},{"name":"b","type":"String"}]},"runAfter":{}}}""");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'V'", run.Message);
        Assert.Contains("InitializeVariable accepts only one variable per action in Power Automate; use separate InitializeVariable actions.", run.Message);
    }

    [Fact]
    public void Two_consecutive_actions_of_one_variable_each_initialize_both()
    {
        var run = Run("""
            {"A":{"type":"InitializeVariable","inputs":{"variables":[{"name":"a","type":"integer","value":1}]},"runAfter":{}},
             "B":{"type":"InitializeVariable","inputs":{"variables":[{"name":"b","type":"String"}]},"runAfter":{"A":["Succeeded"]}},
             "C":{"type":"InitializeVariable","inputs":{"variables":[{"name":"c","type":"array","value":["@{add(variables('a'), 1)}"]}]},"runAfter":{"B":["Succeeded"]}}}
            """);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", run.Status);
        Assert.Equal(1, (int?)run.Variables["a"]);
        Assert.Equal("", (string?)run.Variables["b"]);
        Same("""["2"]""", run.Variables["c"]);
    }

    [Theory]
    [InlineData("""[]""", "no variable to initialize")]
    [InlineData("""[2]""", "not an object")]
    [InlineData("""[{"type":"integer"}]""", "no name")]
    [InlineData("""[{"name":"b","type":"date"}]""", "'date' is not supported")]
    [InlineData("""[{"name":"b","type":"integer","value":"x"}]""", "not a integer")]
    public void A_bad_variable_makes_the_action_unsupported(string variables, string message)
    {
        var run = Run("""{"V":{"type":"InitializeVariable","inputs":{"variables":""" + variables + """},"runAfter":{}}}""");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'V'", run.Message);
        Assert.Contains(message, run.Message);
    }

    [Fact]
    public void Appending_a_non_string_to_a_string_variable_is_unsupported()
    {
        var run = Run("{\"V\":" + Var("v", "string", "\"a\"") + ",\"A\":{\"type\":\"AppendToStringVariable\",\"inputs\":{\"name\":\"v\",\"value\":1},\"runAfter\":" + After("V") + "}}");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'A'", run.Message);
    }

    [Fact]
    public void Setting_a_variable_that_was_never_initialized_fails_the_action_and_names_are_case_sensitive()
    {
        var run = Run("{\"V\":" + Var("s", "string", "\"a\"") + ",\"Set\":{\"type\":\"SetVariable\",\"inputs\":{\"name\":\"S\",\"value\":\"b\"},\"runAfter\":" + After("V") + "}}");

        Assert.Equal("Failed", St(run, "Set"));
        Assert.Equal("InvalidTemplate", (string?)run.Calls["Set"][0].Error!["code"]);
        Assert.Equal("Failed", run.Status);
        Assert.Equal("a", (string?)run.Variables["s"]);
    }

    // IncrementVariable: https://learn.microsoft.com/azure/logic-apps/logic-apps-create-variables-store-values#increment-variable

    private static string Increment(string name, string? value, string runAfter) =>
        "{\"type\":\"IncrementVariable\",\"inputs\":{\"name\":\"" + name + "\"" + (value is null ? "" : ",\"value\":" + value) + "},\"runAfter\":" + runAfter + "}";

    [Theory]
    [InlineData("integer", "0", null, "1")] // Learn: the default value is 1
    [InlineData("integer", "5", "2", "7")]
    [InlineData("integer", "5", "-3", "2")]
    [InlineData("float", "1.5", null, "2.5")]
    [InlineData("float", "1.5", "0.25", "1.75")]
    [InlineData("float", "1", "2", "3")]
    public void IncrementVariable_adds_the_value_or_one(string type, string start, string? by, string expected)
    {
        var run = Run("{\"V\":" + Var("v", type, start) + ",\"I\":" + Increment("v", by, After("V")) + "}");

        Assert.Equal("Succeeded", St(run, "I"));
        Same(expected, run.Variables["v"]);
    }

    [Theory]
    [InlineData("string", "\"a\"", "1")] // Learn: only integer and float variables
    [InlineData("array", "[1]", "1")]
    [InlineData("integer", "1", "1.5")] // the result would not be an integer
    [InlineData("integer", "1", "\"x\"")]
    [InlineData("float", "1.5", "\"x\"")]
    [InlineData("integer", "9223372036854775807", "1")]
    public void IncrementVariable_of_what_Learn_does_not_settle_is_unsupported(string type, string start, string by)
    {
        var run = Run("{\"V\":" + Var("v", type, start) + ",\"I\":" + Increment("v", by, After("V")) + "}");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'I'", run.Message);
    }

    [Fact]
    public void IncrementVariable_of_a_variable_never_initialized_fails_the_action()
    {
        var run = Run("{\"I\":" + Increment("v", "1", "{}") + "}");

        Assert.Equal("Failed", St(run, "I"));
        Assert.Equal("InvalidTemplate", (string?)run.Calls["I"][0].Error!["code"]);
    }

    // Skipped actions carry an error code, as in the capture run

    [Fact]
    public void An_action_in_an_untaken_branch_is_skipped_with_the_branching_code()
    {
        var run = Run(IfFlow.Replace("VALUE", "1"));

        var error = run.Calls["Other"][0].Error!;
        Assert.Equal("ActionBranchingConditionNotSatisfied", (string?)error["code"]);
        Assert.Equal("The execution of template action 'Other' skipped: the branching condition for this action is not satisfied.", (string?)error["message"]);
        Assert.Equal("ActionBranchingConditionNotSatisfied", (string?)run.Calls["Inner"][0].Error!["code"]);
    }

    [Fact]
    public void A_switch_case_not_taken_is_skipped_with_the_branching_code()
    {
        var run = Run("""
            {"S":{"type":"Switch","expression":"b","cases":{"A":{"case":"a","actions":{"InA":{"type":"Compose","inputs":1,"runAfter":{}}}}},
              "default":{"actions":{"Def":{"type":"Compose","inputs":2,"runAfter":{}}}},"runAfter":{}}}
            """);

        Assert.Equal("Skipped", St(run, "InA"));
        Assert.Equal("ActionBranchingConditionNotSatisfied", (string?)run.Calls["InA"][0].Error!["code"]);
        Assert.Null(run.Calls["Def"][0].Error);
    }

    [Fact]
    public void An_action_whose_runAfter_is_not_met_is_skipped_with_the_condition_code_and_names_the_predecessor()
    {
        var run = Run("""
            {"Bad":{"type":"Compose","inputs":"@int('x')","runAfter":{}},
             "Next":{"type":"Compose","inputs":1,"runAfter":{"Bad":["Succeeded"]}}}
            """);

        var error = run.Calls["Next"][0].Error!;
        Assert.Equal("ActionConditionFailed", (string?)error["code"]);
        Assert.Equal("The execution of template action 'Next' is skipped: the 'runAfter' condition for action 'Bad' is not satisfied. Expected status values 'Succeeded' and actual value 'Failed'.", (string?)error["message"]);
    }

    [Fact]
    public void An_action_that_runs_after_TimedOut_is_skipped_when_its_predecessor_succeeds()
    {
        var run = Run("""
            {"A":{"type":"Compose","inputs":1,"runAfter":{}},
             "B":{"type":"Compose","inputs":2,"runAfter":{"A":["TimedOut"]}}}
            """);

        Assert.Equal("Skipped", St(run, "B"));
        Assert.Equal("ActionConditionFailed", (string?)run.Calls["B"][0].Error!["code"]);
        Assert.Contains("Expected status values 'TimedOut' and actual value 'Succeeded'", (string?)run.Calls["B"][0].Error!["message"]);
    }

    [Fact]
    public void A_foreach_with_no_items_records_the_actions_in_it_as_skipped_for_want_of_items()
    {
        var run = Run("""
            {"Each":{"type":"Foreach","foreach":[],"actions":{
               "Inner":{"type":"Compose","inputs":1,"runAfter":{}},
               "Later":{"type":"Compose","inputs":2,"runAfter":{"Inner":["Succeeded"]}}},"runAfter":{}}}
            """);

        Assert.Equal("Succeeded", St(run, "Each"));
        foreach (var name in new[] { "Inner", "Later" })
        {
            Assert.Equal("Skipped", St(run, name));
            Assert.Equal("ActionConditionFailed", (string?)run.Calls[name][0].Error!["code"]);
            Assert.Equal($"The execution of template action '{name}' is skipped: there are no items to repeat.", (string?)run.Calls[name][0].Error!["message"]);
        }
    }

    [Fact]
    public void A_scope_that_fails_because_of_its_actions_gets_the_ActionFailed_code()
    {
        var run = Run("""
            {"Try":{"type":"Scope","actions":{"Bad":{"type":"Compose","inputs":"@int('x')","runAfter":{}}},"runAfter":{}},
             "Handled":{"type":"Scope","actions":{"Bad2":{"type":"Compose","inputs":"@int('x')","runAfter":{}},
                "Catch":{"type":"Compose","inputs":1,"runAfter":{"Bad2":["Failed"]}}},"runAfter":{"Try":["Failed"]}}}
            """);

        var error = run.Calls["Try"][0].Error!;
        Assert.Equal("Failed", St(run, "Try"));
        Assert.Equal("ActionFailed", (string?)error["code"]);
        Assert.Equal("An action failed. No dependent actions succeeded.", (string?)error["message"]);
        Assert.Equal("Succeeded", St(run, "Handled"));
        Assert.Null(run.Calls["Handled"][0].Error);
    }

    // If, Switch, Scope

    private const string IfFlow = """
        {"N":{"type":"InitializeVariable","inputs":{"variables":[{"name":"n","type":"integer","value":VALUE}]},"runAfter":{}},
         "Check":{"type":"If","expression":{"and":[{"equals":["@variables('n')",1]},{"not":{"equals":[1,2]}}]},
           "actions":{"Yes":{"type":"Compose","inputs":"yes","runAfter":{}}},
           "else":{"actions":{"Other":{"type":"Scope","actions":{"Inner":{"type":"Compose","inputs":"inner","runAfter":{}}},"runAfter":{}}}},
           "runAfter":{"N":["Succeeded"]}}}
        """;

    [Fact]
    public void If_runs_the_true_branch_and_skips_the_else_branch_with_everything_in_it()
    {
        var run = Run(IfFlow.Replace("VALUE", "1"));

        Assert.Equal("Succeeded", St(run, "Check"));
        Assert.Equal("Succeeded", St(run, "Yes"));
        Assert.Equal("Skipped", St(run, "Other"));
        Assert.Equal("Skipped", St(run, "Inner"));
        Assert.Single(run.Calls["Inner"]);
        Assert.Null(run.Calls["Inner"][0].Inputs);
        Assert.Null(run.Calls["Inner"][0].Outputs);
    }

    [Fact]
    public void If_runs_the_else_branch_and_skips_the_true_branch()
    {
        var run = Run(IfFlow.Replace("VALUE", "2"));

        Assert.Equal("Skipped", St(run, "Yes"));
        Assert.Equal("Succeeded", St(run, "Other"));
        Assert.Equal("Succeeded", St(run, "Inner"));
    }

    [Fact]
    public void If_with_a_non_boolean_condition_fails_the_action()
    {
        var run = Run("""
            {"N":{"type":"InitializeVariable","inputs":{"variables":[{"name":"n","type":"integer","value":1}]},"runAfter":{}},
             "Check":{"type":"If","expression":"@variables('n')","actions":{},"runAfter":{"N":["Succeeded"]}}}
            """);

        Assert.Equal("Failed", St(run, "Check"));
        Assert.Equal("Failed", run.Status);
    }

    private const string SwitchFlow = """
        {"N":{"type":"InitializeVariable","inputs":{"variables":[{"name":"n","type":"integer","value":VALUE}]},"runAfter":{}},
         "Sw":{"type":"Switch","expression":"@variables('n')",
           "cases":{"One":{"case":1,"actions":{"A1":{"type":"Compose","inputs":1,"runAfter":{}}}},
                    "Two":{"case":2,"actions":{"A2":{"type":"Compose","inputs":2,"runAfter":{}}}}},
           "default":{"actions":{"D":{"type":"Compose","inputs":0,"runAfter":{}}}},
           "runAfter":{"N":["Succeeded"]}}}
        """;

    [Theory]
    [InlineData("1", "A1", "A2", "D")]
    [InlineData("2", "A2", "A1", "D")]
    [InlineData("9", "D", "A1", "A2")]
    public void Switch_runs_the_first_matching_case_or_the_default_and_skips_the_rest(string value, string ran, string skipped1, string skipped2)
    {
        var run = Run(SwitchFlow.Replace("VALUE", value));

        Assert.Equal("Succeeded", St(run, "Sw"));
        Assert.Equal("Succeeded", St(run, ran));
        Assert.Equal("Skipped", St(run, skipped1));
        Assert.Equal("Skipped", St(run, skipped2));
    }

    [Fact]
    public void Scope_takes_the_status_of_its_block_and_an_unhandled_failure_skips_the_rest()
    {
        var run = Run("""
            {"Try":{"type":"Scope","actions":{"Boom":{"type":"Compose","inputs":"@variables('nope')","runAfter":{}}},"runAfter":{}},
             "Next":{"type":"Compose","inputs":1,"runAfter":{"Try":["Succeeded"]}},
             "S":{"type":"Scope","actions":{"Inner":{"type":"Compose","inputs":1,"runAfter":{}},
                "Branch":{"type":"If","expression":"@true","actions":{"Deep":{"type":"Compose","inputs":1,"runAfter":{}}},"runAfter":{}}},
                "runAfter":{"Try":["Succeeded"]}}}
            """);

        Assert.Equal("Failed", St(run, "Try"));
        Assert.Equal("Failed", St(run, "Boom"));
        Assert.Equal("Skipped", St(run, "Next"));
        Assert.Equal("Skipped", St(run, "S"));
        foreach (var nested in new[] { "Inner", "Branch", "Deep" })
        {
            Assert.Single(run.Calls[nested]);
            Assert.Equal("Skipped", St(run, nested));
        }

        Assert.Equal("Failed", run.Status);
    }

    // Foreach

    [Fact]
    public void Foreach_over_an_empty_array_records_the_inner_actions_as_skipped()
    {
        var run = Run("{\"Arr\":" + Var("arr", "array", "[]") + """
            ,"Loop":{"type":"Foreach","foreach":"@variables('arr')","actions":{"Inner":{"type":"Compose","inputs":1,"runAfter":{}}},"runAfter":{"Arr":["Succeeded"]}}}
            """);

        Assert.Equal("Succeeded", St(run, "Loop"));
        Assert.Equal("Skipped", St(run, "Inner"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void Foreach_runs_one_item_at_a_time_and_is_failed_when_an_iteration_fails()
    {
        var run = Run("""
            {"Loop":{"type":"Foreach","foreach":"@triggerBody()['list']","actions":{
               "Inner":{"type":"Compose","inputs":"@substring('abc', item(), 1)","runAfter":{}}},"runAfter":{}}}
            """, In("""{"body":{"list":[0,5,1]}}"""));

        Assert.Equal(["Succeeded", "Failed", "Succeeded"], run.Calls["Inner"].Select(c => c.Status));
        Assert.Equal("a", (string?)run.Calls["Inner"][0].Outputs);
        Assert.Equal("Failed", St(run, "Loop"));
        Assert.Equal("Failed", run.Status);
    }

    [Fact]
    public void Foreach_over_something_that_is_not_an_array_fails_the_action()
    {
        var run = Run("""{"Loop":{"type":"Foreach","foreach":"not an array","actions":{"Inner":{"type":"Compose","inputs":1,"runAfter":{}}},"runAfter":{}}}""");

        Assert.Equal("Failed", St(run, "Loop"));
        Assert.False(run.Calls.ContainsKey("Inner"));
    }

    [Fact]
    public void Nested_foreach_reads_the_outer_item_with_items()
    {
        var run = Run("""
            {"Outer":{"type":"Foreach","foreach":"@triggerBody()['groups']","actions":{
               "Inner":{"type":"Foreach","foreach":"@items('Outer')","actions":{
                 "C":{"type":"Compose","inputs":"@concat(string(length(items('Outer'))),':',string(item()))","runAfter":{}}},"runAfter":{}}},"runAfter":{}}}
            """, In("""{"body":{"groups":[[1,2],[3]]}}"""));

        Assert.Equal(["2:1", "2:2", "1:3"], run.Calls["C"].Select(c => (string?)c.Outputs));
        Assert.Equal(2, run.Calls["Inner"].Count);
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void Foreach_over_a_mocked_array_uses_a_list_mock_one_entry_per_call_and_records_each_calls_inputs()
    {
        var mocks = Mocks(("Call", [Ok("""{"statusCode":200,"body":{"n":1}}"""), Fail("""{"code":"BadRequest","message":"no"}""")]));
        var run = Run("""
            {"Loop":{"type":"Foreach","foreach":"@triggerBody()['items']","actions":{
               "Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/@{items('Loop')['id']}"},"runAfter":{}}},"runAfter":{}}}
            """, In("""{"body":{"items":[{"id":"a"},{"id":"b"}]}}""", mocks));

        Assert.Equal(["Succeeded", "Failed"], run.Calls["Call"].Select(c => c.Status));
        Same("""{"method":"GET","uri":"https://contoso.example/a"}""", run.Calls["Call"][0].Inputs);
        Same("""{"method":"GET","uri":"https://contoso.example/b"}""", run.Calls["Call"][1].Inputs);
        Same("""{"statusCode":200,"body":{"n":1}}""", run.Calls["Call"][0].Outputs);
        Same("""{"code":"BadRequest","message":"no"}""", run.Calls["Call"][1].Error);
        Assert.Null(run.Calls["Call"][0].Error);
        Assert.Equal("Failed", St(run, "Loop"));
        Assert.Equal("Failed", run.Status);
    }

    // Order and runAfter

    [Fact]
    public void Parallel_branches_run_one_after_the_other_and_the_first_ready_action_in_definition_order_goes_first()
    {
        static string Append(string name, string after, string text) =>
            "\"" + name + "\":{\"type\":\"AppendToStringVariable\",\"inputs\":{\"name\":\"s\",\"value\":\"" + text + "\"},\"runAfter\":" + after + "}";

        var run = Run("{\"S\":" + Var("s", "string", "\"\"") + "," + string.Join(",",
            Append("B", After("A"), "b"),
            Append("A", After("S"), "a"),
            Append("C", After("S"), "c")) + "}");

        // B is first in definition order but not ready until A is done; C is ready earlier but is rescanned after B.
        Assert.Equal("abc", (string?)run.Variables["s"]);
    }

    [Fact]
    public void A_block_of_40000_independent_actions_runs_within_10_seconds()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = Run("{" + string.Join(",", Enumerable.Range(0, 40_000).Select(i => "\"C" + i + "\":" + Compose("1"))) + "}");

        // Loose on purpose: finding the next ready action by rescanning every name took 11.8 s here; this only catches that again.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal(40_000, run.Calls.Count);
    }

    [Theory]
    [InlineData("""{"Outside":{"type":"Compose","inputs":1,"runAfter":{}},"S":{"type":"Scope","actions":{"X":{"type":"Compose","inputs":1,"runAfter":{"Outside":["Succeeded"]}}},"runAfter":{}}}""", "Outside")]
    [InlineData("""{"A":{"type":"Compose","inputs":1,"runAfter":{}},"B":{"type":"Compose","inputs":1,"runAfter":{"A":["Done"]}}}""", "Done")]
    [InlineData("""{"A":{"type":"Compose","inputs":1,"runAfter":{"B":["Succeeded"]}},"B":{"type":"Compose","inputs":1,"runAfter":{"A":["Succeeded"]}}}""", "cycle")]
    [InlineData("""{"A":{"type":"Compose","inputs":1,"runAfter":{"Missing":["Succeeded"]}}}""", "Missing")]
    public void A_runAfter_that_cannot_be_resolved_is_unsupported(string actions, string mentions)
    {
        var run = Run(actions);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains(mentions, run.Message);
    }

    [Fact]
    public void RunAfter_on_Failed_makes_a_try_catch_and_result_lists_the_scopes_records()
    {
        var run = Run("""
            {"Try":{"type":"Scope","actions":{"Boom":{"type":"Compose","inputs":"@variables('nope')","runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Scope","actions":{
               "Failures":{"type":"Query","inputs":{"from":"@result('Try')","where":"@equals(item()['status'],'Failed')"},"runAfter":{}},
               "Msg":{"type":"Compose","inputs":"@first(body('Failures'))['name']","runAfter":{"Failures":["Succeeded"]}}},
               "runAfter":{"Try":["Failed"]}}}
            """);

        Assert.Equal("Succeeded", run.Status);
        Assert.Equal("Failed", St(run, "Try"));
        Assert.Equal("Succeeded", St(run, "Catch"));
        Assert.Equal("Boom", (string?)run.Calls["Msg"][0].Outputs);
        var failures = run.Calls["Failures"][0].Outputs!["body"]!.AsArray();
        Assert.Single(failures);
        Assert.Equal("InvalidTemplate", (string?)failures[0]!["error"]!["code"]);
        Assert.Null(failures[0]!["inputs"]);
    }

    [Fact]
    public void RunAfter_on_Skipped_runs_after_a_skipped_action()
    {
        var run = Run("""
            {"A":{"type":"Compose","inputs":1,"runAfter":{}},
             "B":{"type":"Compose","inputs":1,"runAfter":{"A":["Failed"]}},
             "C":{"type":"Compose","inputs":1,"runAfter":{"B":["Skipped"]}},
             "D":{"type":"Compose","inputs":1,"runAfter":{"B":["Succeeded"]}}}
            """);

        Assert.Equal("Skipped", St(run, "B"));
        Assert.Equal("Succeeded", St(run, "C"));
        Assert.Equal("Skipped", St(run, "D"));
        Assert.Equal("Succeeded", run.Status);
    }

    private const string BodyOfA = """{"A":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}},"P":""";

    private static FlowRun RunBodyOfA(string expression, FlowMock? mock, string status = "Succeeded") =>
        Run(BodyOfA + Compose("\"" + expression + "\"", After("A", status)) + "}", In(mocks: mock is null ? null : Mocks(("A", [mock]))));

    [Fact]
    public void Body_of_a_skipped_action_gives_null_for_coalesce()
    {
        var run = Run("""
            {"X":{"type":"Compose","inputs":1,"runAfter":{}},
             "A":{"type":"Compose","inputs":1,"runAfter":{"X":["Failed"]}},
             "P":{"type":"Compose","inputs":"@coalesce(body('A')?['x'], 'd')","runAfter":{"A":["Skipped"]}}}
            """);

        Assert.Equal("Skipped", St(run, "A"));
        Assert.Equal("Succeeded", St(run, "P"));
        Same("\"d\"", run.Calls["P"][0].Outputs);
    }

    [Fact]
    public void Body_of_a_timed_out_mock_without_outputs_is_null()
    {
        var run = RunBodyOfA("@body('A')", TimedOut(), "TimedOut");

        Assert.Equal("Succeeded", St(run, "P"));
        Assert.Null(run.Calls["P"][0].Outputs);
    }

    [Fact]
    public void Body_of_a_failed_mock_with_outputs_is_its_body()
    {
        var run = RunBodyOfA("@body('A')", new FlowMock("Failed", J("""{"body":{"code":1}}"""), null), "Failed");

        Same("""{"code":1}""", run.Calls["P"][0].Outputs);
    }

    [Fact]
    public void Body_of_outputs_without_a_body_property_still_fails_the_action()
    {
        var run = RunBodyOfA("@body('A')", Ok("""{"statusCode":204}"""));

        Assert.Equal("Failed", St(run, "P"));
        Assert.Contains("The property 'body' does not exist.", (string?)run.Calls["P"][0].Error!["message"]);
    }

    [Fact]
    public void Body_of_an_action_that_has_not_run_still_fails_the_action()
    {
        var run = Run("""
            {"A":{"type":"Compose","inputs":1,"runAfter":{}},
             "P":{"type":"Compose","inputs":"@body('B')","runAfter":{"A":["Succeeded"]}},
             "B":{"type":"Compose","inputs":1,"runAfter":{"P":["Succeeded"]}}}
            """);

        Assert.Equal("Failed", St(run, "P"));
        Assert.Contains("has not run", (string?)run.Calls["P"][0].Error!["message"]);
    }

    [Fact]
    public void Body_of_a_succeeded_mock_without_outputs_is_null()
    {
        var run = RunBodyOfA("@body('A')", Ok());

        Assert.Equal("Succeeded", St(run, "P"));
        Assert.Null(run.Calls["P"][0].Outputs);
    }

    [Fact]
    public void A_failure_is_handled_only_by_a_handler_that_ran()
    {
        var run = Run("""
            {"A":{"type":"Compose","inputs":"@variables('nope')","runAfter":{}},
             "B":{"type":"Compose","inputs":1,"runAfter":{}},
             "H":{"type":"Compose","inputs":1,"runAfter":{"A":["Failed"],"B":["Failed"]}}}
            """);

        Assert.Equal("Failed", St(run, "A"));
        Assert.Equal("Succeeded", St(run, "B"));
        Assert.Equal("Skipped", St(run, "H"));
        Assert.Equal("Failed", run.Status);
    }

    // Until

    private static string UntilFlow(string expression, string limit) =>
        "{\"S\":" + Var("s", "string", "\"\"") + """
        ,"Loop":{"type":"Until","expression":EXPRESSION,"limit":LIMIT,"actions":{"Add":{"type":"AppendToStringVariable","inputs":{"name":"s","value":"x"},"runAfter":{}}},"runAfter":{"S":["Succeeded"]}}}
        """.Replace("EXPRESSION", expression).Replace("LIMIT", limit);

    [Fact]
    public void Until_runs_the_body_then_checks_the_condition_and_stops_when_it_holds()
    {
        var run = Run(UntilFlow("\"@equals(length(variables('s')), 3)\"", """{"count":10,"timeout":"PT1H"}"""));

        Assert.Equal(3, run.Calls["Add"].Count);
        Assert.Equal("xxx", (string?)run.Variables["s"]);
        Assert.Equal("Succeeded", St(run, "Loop"));
    }

    [Fact]
    public void Until_stops_at_its_count_limit_and_is_then_succeeded()
    {
        var run = Run(UntilFlow("\"@equals(1, 2)\"", """{"count":4}"""));

        Assert.Equal(4, run.Calls["Add"].Count);
        Assert.Equal("Succeeded", St(run, "Loop"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void Until_without_a_limit_stops_after_60_iterations()
    {
        var run = Run(UntilFlow("\"@equals(1, 2)\"", "{}"));

        Assert.Equal(60, run.Calls["Add"].Count);
    }

    private const string HttpUntil = """
        {"Loop":{"type":"Until","expression":"@equals(outputs('Http')?['statusCode'], 200)","limit":{"count":LIMIT},"actions":{
           "Http":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}}}
        """;

    [Fact]
    public void An_Until_goes_on_after_a_failed_iteration_and_takes_its_last_iterations_status()
    {
        var run = Run(HttpUntil.Replace("LIMIT", "3"), In(mocks: Mocks(("Http", [Fail(), Ok("""{"statusCode":200}""")]))));

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal(2, run.Calls["Http"].Count);
        Assert.Equal("Succeeded", St(run, "Loop"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void An_Until_whose_last_iteration_fails_is_failed()
    {
        var run = Run(HttpUntil.Replace("LIMIT", "2"), In(mocks: Mocks(("Http", [Fail(), Fail()]))));

        Assert.Equal(2, run.Calls["Http"].Count);
        Assert.Equal("Failed", St(run, "Loop"));
        Assert.Equal("Failed", run.Status);
    }

    [Theory]
    [InlineData("{\"count\":\"2\"}", "limit.count")]
    [InlineData("{\"count\":\"@variables('n')\"}", "limit.count")]
    [InlineData("{\"count\":2.5}", "limit.count")]
    [InlineData("{\"count\":null}", "limit.count")]
    [InlineData("\"3\"", "'limit'")]
    public void An_Until_limit_that_is_not_an_integer_count_is_unsupported(string limit, string field)
    {
        var run = Run(UntilFlow("\"@equals(1, 2)\"", limit));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains(field, run.Message);
    }

    [Fact]
    public void An_Until_with_an_empty_body_and_a_huge_count_stops_at_the_call_cap()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = Run("""{"Loop":{"type":"Until","expression":"@equals(1, 2)","limit":{"count":3000000000},"actions":{},"runAfter":{}}}""");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("100000", run.Message);
        // Loose on purpose: shared CI runners took 1.4-1.9 s; this only catches a cap that stops far too late.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
    }

    [Fact]
    public void A_Foreach_with_an_empty_body_counts_every_item_toward_the_call_cap()
    {
        var items = "[" + string.Join(",", Enumerable.Repeat("0", 100_001)) + "]";

        var run = Run("""{"Loop":{"type":"Foreach","foreach":"@triggerBody()","actions":{},"runAfter":{}}}""", In("{\"body\":" + items + "}"));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("100000", run.Message);
    }

    [Fact]
    public void A_value_nested_deeper_than_64_levels_is_unsupported()
    {
        var run = Run("{\"V\":" + Var("v", "array", "[]") + """
            ,"Loop":{"type":"Until","expression":"@equals(1, 2)","limit":{"count":100},"actions":{
               "Nest":{"type":"SetVariable","inputs":{"name":"v","value":"@createArray(variables('v'))"},"runAfter":{}}},"runAfter":{"V":["Succeeded"]}}}
            """);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("a value nested deeper than 64 levels", run.Message);
    }

    [Fact]
    public void A_value_nested_exactly_64_levels_deep_is_fine()
    {
        var run = Run("{\"V\":" + Var("v", "array", "[]") + """
            ,"Loop":{"type":"Until","expression":"@equals(1, 2)","limit":{"count":60},"actions":{
               "Nest":{"type":"SetVariable","inputs":{"name":"v","value":"@createArray(variables('v'))"},"runAfter":{}}},"runAfter":{"V":["Succeeded"]}}}
            """);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", run.Status);
    }

    // Memory

    [Fact]
    public void A_run_that_records_more_than_256_MB_of_values_is_unsupported_without_building_them()
    {
        var big = new string('a', 100_000);
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = Run(
            """{"Loop":{"type":"Until","expression":"@equals(1, 2)","limit":{"count":2000},"actions":{"C":{"type":"Compose","inputs":"@triggerBody()","runAfter":{}}},"runAfter":{}}}""",
            In("{\"body\":[\"" + big + "\",\"" + big + "\",\"" + big + "\"]}"));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("256 MB", run.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    // C-2. The probe shapes of the plan: a Foreach over N trigger items that reads triggerBody() each time (35 s at 40,000 items, over 100 s at 200,000),
    // and 20,000 appends of 1,000 characters (25 s and 1.1 GB).
    [Fact]
    public void A_Foreach_over_200000_trigger_items_that_reads_the_trigger_each_time_stops_at_the_call_limit_within_10_seconds()
    {
        var items = string.Join(',', Enumerable.Repeat("1", 200_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = Run(
            """{"Loop":{"type":"Foreach","foreach":"@triggerBody()?['items']","actions":{"C":{"type":"Compose","inputs":"@length(triggerBody()?['items'])","runAfter":{}}},"runAfter":{}}}""",
            In("{\"body\":{\"items\":[" + items + "]}}"));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("more than 100000 action calls", run.Message);
    }

    // The copies made inside expressions count against the same budget: the probes ran 57 s (string) and over 90 s (json of string) before.
    // No time limit: the macOS arm64 runner took up to 33 s under the full suite's load (5 s locally). The message is the check: without
    // the copy budget the loop runs on to the 100,000-action-call limit instead.
    [Theory]
    [InlineData("@length(string(triggerBody()))")]
    [InlineData("@length(json(string(triggerBody())))")]
    [InlineData("@length(replace(string(triggerBody()), '1', '22'))")]
    [InlineData("@length(split(string(triggerBody()), ','))")]
    public void A_Foreach_over_200000_trigger_items_that_copies_the_trigger_in_an_expression_hits_the_copy_budget(string expression)
    {
        var items = string.Join(',', Enumerable.Repeat("1", 200_000));

        var run = Run(
            "{\"Loop\":{\"type\":\"Foreach\",\"foreach\":\"@triggerBody()?['items']\",\"actions\":{\"C\":{\"type\":\"Compose\",\"inputs\":\"" + expression + "\",\"runAfter\":{}}},\"runAfter\":{}}}",
            In("{\"body\":{\"items\":[" + items + "]}}"));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("pass 256 MB", run.Message);
    }

    [Fact]
    public void A_Foreach_that_reads_result_of_a_Scope_each_time_hits_the_copy_budget()
    {
        var items = string.Join(',', Enumerable.Repeat("1", 3_000));

        var run = Run(
            "{\"S\":{\"type\":\"Scope\",\"actions\":{\"C\":" + Compose("\"@triggerBody()?['items']\"") + "},\"runAfter\":{}},"
            + "\"Loop\":{\"type\":\"Foreach\",\"foreach\":\"@triggerBody()?['items']\",\"runAfter\":" + After("S")
            + ",\"actions\":{\"R\":" + Compose("\"@length(result('S'))\"") + "}}}",
            In("{\"body\":{\"items\":[" + items + "]}}"));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("pass 256 MB", run.Message);
    }

    [Fact]
    public void Twenty_thousand_appends_of_1000_characters_hit_the_copy_budget_within_10_seconds()
    {
        var items = string.Join(',', Enumerable.Repeat("1", 20_000));
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = Run(
            "{\"Init\":" + Var("s", "string", "\"\"") + ",\"Loop\":{\"type\":\"Foreach\",\"foreach\":\"@triggerBody()?['items']\",\"runAfter\":" + After("Init")
            + ",\"actions\":{\"Add\":{\"type\":\"AppendToStringVariable\",\"inputs\":{\"name\":\"s\",\"value\":\"" + new string('x', 1000) + "\"},\"runAfter\":{}}}}}",
            In("{\"body\":{\"items\":[" + items + "]}}"));

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), watch.Elapsed.ToString());
        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.StartsWith("Action 'Add': the run's recorded and copied values pass 256 MB", run.Message);
    }

    [Fact]
    public void Appends_that_copy_less_than_the_budget_still_finish()
    {
        var run = Run(
            "{\"Init\":" + Var("s", "string", "\"\"") + ",\"Loop\":{\"type\":\"Foreach\",\"foreach\":\"@triggerBody()?['items']\",\"runAfter\":" + After("Init")
            + ",\"actions\":{\"Add\":{\"type\":\"AppendToStringVariable\",\"inputs\":{\"name\":\"s\",\"value\":\"" + new string('x', 100) + "\"},\"runAfter\":{}}}}}",
            In("{\"body\":{\"items\":[" + string.Join(',', Enumerable.Repeat("1", 500)) + "]}}"));

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal(50_000, ((string?)run.Variables["s"])!.Length);
    }

    [Fact]
    public void Reading_the_trigger_the_workflow_and_a_parameter_without_a_clone_leaves_the_inputs_alone_and_unshared()
    {
        var trigger = J("""{"body":{"k":[1,2]},"headers":{}}""");
        var workflow = J("""{"name":"w"}""");
        var given = J("""{"g":[1]}""");
        var inputs = new FlowRunInputs(trigger, new Dictionary<string, IReadOnlyList<FlowMock>>(), new Dictionary<string, JsonNode?> { ["p"] = given, ["q"] = null }, null, null, workflow);

        var run = Run(
            "{\"A\":" + Compose("\"@triggerOutputs()\"") + ",\"B\":" + Compose("\"@triggerBody()\"", After("A")) + ",\"C\":" + Compose("\"@workflow()\"", After("B"))
            + ",\"D\":" + Compose("\"@parameters('p')\"", After("C")) + ",\"E\":" + Compose("\"@parameters('d')\"", After("D"))
            + ",\"F\":" + Compose("\"@createArray(triggerBody(), if(true, workflow(), 1))\"", After("E")) + "}",
            inputs,
            parameters: """{"p":{"type":"Object"},"q":{"type":"Object"},"d":{"type":"Object","defaultValue":{"x":1}}}""");

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        foreach (var name in new[] { "A", "B", "C", "D", "E", "F" })
        {
            var call = run.Calls[name][0];
            Assert.Equal("Succeeded", call.Status);
            Assert.NotSame(trigger, call.Inputs);
            Assert.NotSame(call.Inputs, call.Outputs);
            Assert.Null(call.Inputs?.Parent);
            (call.Inputs as JsonObject)?.Add("added", 1);
            (call.Outputs as JsonObject)?.Add("added", 1);
        }

        Same("""{"body":{"k":[1,2]},"headers":{}}""", trigger);
        Same("""{"name":"w"}""", workflow);
        Same("""{"g":[1]}""", given);
        Assert.Null(trigger.Parent);
        Assert.Null(workflow.Parent);
        Assert.Null(given.Parent);
    }

    [Fact]
    public void A_replace_that_would_give_a_string_over_the_concat_limit_is_unsupported_without_building_it()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();

        var run = Run(
            """{"C":{"type":"Compose","inputs":"@replace(triggerBody(), 'a', triggerBody())","runAfter":{}}}""",
            In("{\"body\":\"" + new string('a', 30_000) + "\"}"));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("104857600", run.Message);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
    }

    // Malformed definitions

    [Theory]
    [InlineData("[]", Manual, "'actions'")]
    [InlineData("""{"S":{"type":"Scope","actions":[],"runAfter":{}}}""", Manual, "'actions'")]
    [InlineData("""{"I":{"type":"If","expression":true,"actions":{},"else":{"actions":[]},"runAfter":{}}}""", Manual, "'actions'")]
    [InlineData("""{"A":{"type":"Compose","inputs":1,"runAfter":{}},"B":{"type":"Compose","inputs":1,"runAfter":{"A":"Succeeded"}}}""", Manual, "'runAfter'")]
    [InlineData("""{"A":{"type":"Compose","inputs":1,"runAfter":[]}}""", Manual, "'runAfter'")]
    [InlineData("""{"A":{"type":"Compose","inputs":1,"runAfter":{}}}""", """{"manual":{"type":"Request","conditions":"@equals(1, 2)"}}""", "'conditions'")]
    public void A_field_of_the_wrong_json_type_is_unsupported_and_named(string actions, string triggers, string field)
    {
        var run = Run(actions, triggers: triggers);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains(field, run.Message);
    }

    [Theory]
    [InlineData("""{}""", "'type'")]
    [InlineData("""{"type":null}""", "'type'")]
    [InlineData("""{"type":false}""", "'type'")]
    [InlineData("""{"type":"  "}""", "'type'")]
    [InlineData("""{"type":"Compose","runAfter":[]}""", "'runAfter'")]
    [InlineData("""{"type":"Compose","runAfter":{"Choose":["Succeeded"]}}""", "same block")]
    [InlineData("""{"type":"Compose","runAfter":{"Source":["Done"]}}""", "Done")]
    [InlineData("""{"type":"Compose","runAfter":{"Bad":["Succeeded"]}}""", "cycle")]
    [InlineData("""{"type":"Compose","runAfter":{"Source":[]}}""", "'runAfter'")]
    [InlineData("""{"type":"If","actions":{}}""", "'expression'")]
    [InlineData("""{"type":"If","expression":null,"actions":{}}""", "'expression'")]
    [InlineData("""{"type":"Until","actions":{},"limit":{"count":0}}""", "'expression'")]
    [InlineData("""{"type":"Until","actions":{},"expression":true,"limit":{"count":-1}}""", "limit.count")]
    [InlineData("""{"type":"Until","actions":{},"expression":true,"limit":{"count":"bad"}}""", "limit.count")]
    [InlineData("""{"type":"Until","actions":{},"expression":true,"limit":[]}""", "'limit'")]
    [InlineData("""{"type":"Foreach","actions":{}}""", "'foreach'")]
    [InlineData("""{"type":"Foreach","foreach":null,"actions":{}}""", "'foreach'")]
    public void A_skipped_branch_cannot_hide_an_invalid_action_or_dependency(string action, string diagnostic)
    {
        var run = Run("""
            {"Choose":{"type":"If","expression":"@false","actions":{"Source":{"type":"Compose","inputs":0},"Bad":
            """ + action + "}}}");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("Bad", run.Message);
        Assert.Contains(diagnostic, run.Message);
        Assert.Empty(run.Calls);
    }

    [Theory]
    [InlineData("""{"Loop":{"type":"Foreach","foreach":[],"actions":{"Bad":{"type":"Compose","runAfter":{"Bad":["Succeeded"]}}}}}""")]
    [InlineData("""{"Stop":{"type":"Terminate","inputs":{"runStatus":"Succeeded"}},"Bad":{"type":"Compose","runAfter":{"Next":["Succeeded"]}},"Next":{"type":"Compose","runAfter":{"Bad":["Succeeded"]}}}""")]
    [InlineData("""{"Choose":{"type":"Switch","expression":1,"cases":{"One":{"case":1,"actions":{}}},"default":{"actions":{"Bad":{"type":"Compose","runAfter":{"Bad":["Succeeded"]}}}}}}""")]
    public void Even_a_cycle_that_would_never_run_is_unsupported_before_any_action(string actions)
    {
        var run = Run(actions);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("cycle", run.Message);
        Assert.Contains("Bad", run.Message);
        Assert.Empty(run.Calls);
    }

    [Fact]
    public void A_false_trigger_condition_does_not_hide_an_invalid_dependency()
    {
        var run = Run("""{"Bad":{"type":"Compose","runAfter":{"Missing":["Succeeded"]}}}""",
            triggers: """{"manual":{"type":"Request","conditions":[{"expression":"@equals(1, 2)"}]}}""");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("Missing", run.Message);
        Assert.Empty(run.Calls);
    }

    [Fact]
    public void A_static_mock_cannot_supply_a_missing_type()
    {
        var run = Run("""{"Bad":{"runtimeConfiguration":{"staticResult":{"staticResultOptions":"Enabled"}}}}""",
            In(mocks: Mocks(("Bad", [Ok()]))));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'type'", run.Message);
        Assert.Empty(run.Calls);
    }

    [Fact]
    public void A_flow_must_supply_an_action_block_even_if_it_is_empty()
    {
        var missing = FlowSimulator.Run((JsonObject)J("""{"triggers":{}}"""), In());

        Assert.Equal(FlowRunOutcome.Unsupported, missing.Outcome);
        Assert.Contains("'actions'", missing.Message);
        Assert.Equal(FlowRunOutcome.Finished, Run("{}").Outcome);
    }

    [Fact]
    public void A_blank_action_name_is_not_a_valid_identifier()
    {
        var run = Run("""{" ":{"type":"Compose","inputs":1}}""");

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("name", run.Message);
        Assert.Empty(run.Calls);
    }

    // Terminate

    [Fact]
    public void Terminate_with_Succeeded_ends_the_run_and_skips_every_unstarted_action_at_any_depth()
    {
        var run = Run("""
            {"A":{"type":"Compose","inputs":1,"runAfter":{}},
             "T":{"type":"Terminate","inputs":{"runStatus":"Succeeded"},"runAfter":{"A":["Succeeded"]}},
             "B":{"type":"Compose","inputs":1,"runAfter":{"T":["Succeeded"]}},
             "S":{"type":"Scope","actions":{"Inner":{"type":"Compose","inputs":1,"runAfter":{}}},"runAfter":{"T":["Succeeded"]}}}
            """);

        Assert.Equal("Succeeded", run.Status);
        Assert.Equal("Succeeded", St(run, "T"));
        Assert.Equal("Skipped", St(run, "B"));
        Assert.Equal("Skipped", St(run, "S"));
        Assert.Equal("Skipped", St(run, "Inner"));
        Assert.Single(run.Calls["Inner"]);
    }

    [Fact]
    public void Terminate_with_Failed_and_a_runError_fails_the_run_even_from_inside_a_scope()
    {
        var run = Run("""
            {"S":{"type":"Scope","actions":{
               "T":{"type":"Terminate","inputs":{"runStatus":"Failed","runError":{"code":"Nope","message":"stop"}},"runAfter":{}},
               "Later":{"type":"Compose","inputs":1,"runAfter":{"T":["Succeeded"]}}},"runAfter":{}},
             "After":{"type":"Compose","inputs":1,"runAfter":{"S":["Succeeded"]}}}
            """);

        Assert.Equal("Failed", run.Status);
        Assert.Equal("Succeeded", St(run, "T"));
        Same("""{"runStatus":"Failed","runError":{"code":"Nope","message":"stop"}}""", run.Calls["T"][0].Inputs);
        Assert.Equal("Skipped", St(run, "Later"));
        Assert.Equal("Skipped", St(run, "After"));
    }

    [Fact]
    public void Terminate_with_Cancelled_ends_the_run_as_cancelled()
    {
        var run = Run("""{"T":{"type":"Terminate","inputs":{"runStatus":"Cancelled"},"runAfter":{}}}""");

        Assert.Equal("Cancelled", run.Status);
    }

    // Response, ParseJson, Query, Wait

    [Fact]
    public void Response_outputs_status_headers_and_body_and_the_first_one_that_ran_is_the_run_response()
    {
        var run = Run("""
            {"R1":{"type":"Response","kind":"Http","inputs":{"statusCode":200,"headers":{"h":"v"},"body":{"ok":"@{1}"},"schema":{"x":"@bad("}},"runAfter":{}},
             "R2":{"type":"Response","kind":"Http","inputs":{"statusCode":500},"runAfter":{"R1":["Succeeded"]}}}
            """);

        Same("""{"statusCode":200,"headers":{"h":"v"},"body":{"ok":"1"}}""", run.Response);
        Same("""{"statusCode":200,"headers":{"h":"v"},"body":{"ok":"1"}}""", run.Calls["R1"][0].Outputs);
        Assert.Equal("Succeeded", St(run, "R2"));
    }

    [Theory]
    [InlineData("\"{\\\"a\\\":[1]}\"", """{"body":{"a":[1]}}""", "Succeeded")]
    [InlineData("""{"a":2}""", """{"body":{"a":2}}""", "Succeeded")]
    [InlineData("\"not json\"", null, "Failed")]
    public void ParseJson_outputs_the_parsed_content_as_body(string content, string? body, string status)
    {
        var run = Run("""{"P":{"type":"ParseJson","inputs":{"content":""" + content + ""","schema":{"type":"object"}},"runAfter":{}}}""");

        Assert.Equal(status, St(run, "P"));
        if (body is null)
        {
            Assert.Null(run.Calls["P"][0].Outputs);
            Assert.NotNull(run.Calls["P"][0].Error);
        }
        else
        {
            Same(body, run.Calls["P"][0].Outputs);
        }
    }

    [Fact]
    public void Query_keeps_the_items_where_the_condition_holds()
    {
        var run = Run("""
            {"Q":{"type":"Query","inputs":{"from":"@triggerBody()['list']","where":"@greater(item(), 2)"},"runAfter":{}},
             "Bad":{"type":"Query","inputs":{"from":"text","where":"@true"},"runAfter":{}}}
            """, In("""{"body":{"list":[1,2,3,4]}}"""));

        Same("""{"body":[3,4]}""", run.Calls["Q"][0].Outputs);
        Assert.Equal("Failed", St(run, "Bad"));
    }

    [Fact]
    public void Wait_succeeds_at_once_without_outputs()
    {
        var run = Run("""{"W":{"type":"Wait","inputs":{"interval":{"count":1,"unit":"Second"}},"runAfter":{}}}""");

        Assert.Equal("Succeeded", St(run, "W"));
        Assert.Null(run.Calls["W"][0].Outputs);
    }

    // Mocks, unmocked, unsupported, invalid

    [Theory]
    [InlineData("OpenApiConnection")]
    [InlineData("OpenApiConnectionWebhook")]
    [InlineData("Http")]
    [InlineData("Workflow")]
    public void A_connector_action_without_a_mock_stops_the_run_as_unmocked_naming_it(string type)
    {
        var run = Run("""{"Get_row":{"type":"%TYPE%","inputs":{"x":1},"runAfter":{}}}""".Replace("%TYPE%", type));

        Assert.Equal(FlowRunOutcome.Unmocked, run.Outcome);
        Assert.Contains("'Get_row'", run.Message);
        Assert.Null(run.Status);
    }

    [Fact]
    public void A_list_mock_that_runs_out_is_unmocked_on_the_first_call_it_lacks()
    {
        var run = Run("""
            {"Loop":{"type":"Foreach","foreach":"@triggerBody()['list']","actions":{
               "Call":{"type":"Http","inputs":{"uri":"u"},"runAfter":{}}},"runAfter":{}}}
            """, In("""{"body":{"list":[1,2]}}""", Mocks(("Call", [Ok()]))));

        Assert.Equal(FlowRunOutcome.Unmocked, run.Outcome);
        Assert.Contains("'Call'", run.Message);
        Assert.Single(run.Calls["Call"]);
    }

    [Fact]
    public void An_action_with_its_static_result_on_needs_a_mock_and_the_mock_replaces_its_work()
    {
        const string actions = """{"C":{"type":"Compose","inputs":"@concat('a','b')","runAfter":{},"runtimeConfiguration":{"staticResult":{"staticResultOptions":"Enabled","name":"C0"}}}}""";

        var without = Run(actions);
        Assert.Equal(FlowRunOutcome.Unmocked, without.Outcome);
        Assert.Contains("static result", without.Message);

        var with = Run(actions, In(mocks: Mocks(("C", [Ok("""{"body":"mocked"}""")]))));
        Assert.Equal("Succeeded", St(with, "C"));
        Same("""{"body":"mocked"}""", with.Calls["C"][0].Outputs);
        Assert.Equal("ab", (string?)with.Calls["C"][0].Inputs);
    }

    [Fact]
    public void A_static_result_that_is_not_enabled_does_not_need_a_mock()
    {
        var run = Run("""{"C":{"type":"Compose","inputs":1,"runAfter":{},"runtimeConfiguration":{"staticResult":{"staticResultOptions":"Disabled","name":"C0"}}}}""");

        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void An_unknown_action_type_and_operationOptions_are_unsupported_only_when_reached()
    {
        var select = Run("""{"Pick":{"type":"Select","inputs":{"from":[1],"select":"@item()"},"runAfter":{}}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, select.Outcome);
        Assert.Contains("'Pick'", select.Message);
        Assert.Contains("Select", select.Message);

        var options = Run("""{"Call":{"type":"Http","inputs":{},"operationOptions":"DisableAsyncPattern","runAfter":{}}}""", In(mocks: Mocks(("Call", [Ok()]))));
        Assert.Equal(FlowRunOutcome.Unsupported, options.Outcome);
        Assert.Contains("operationOptions", options.Message);

        var untaken = Run("""{"If":{"type":"If","expression":"@false","actions":{"Pick":{"type":"Select","inputs":{},"runAfter":{}}},"runAfter":{}}}""");
        Assert.Equal(FlowRunOutcome.Finished, untaken.Outcome);
        Assert.Equal("Skipped", St(untaken, "Pick"));
    }

    [Fact]
    public void Every_listed_action_type_reaches_its_case_in_the_dispatch()
    {
        foreach (var type in FlowSimulator.ActionTypes)
        {
            // a listed type with no case would throw out of Run; a bare definition may still fail or be unsupported for its missing parts
            var run = Run("{\"A\":{\"type\":\"" + type + "\",\"runAfter\":{}}}");

            Assert.DoesNotContain("action type", run.Message ?? "");
        }

        Assert.Empty(FlowSimulator.ActionTypes.Intersect(FlowSimulator.MockedTypes));
    }

    [Fact]
    public void Flow_tests_doc_lists_exactly_the_supported_action_types()
    {
        var lines = File.ReadAllLines(Path.Combine(Golden.RepoRoot, "docs", "FLOW-TESTS.md"))
            .SkipWhile(line => line != "## Supported action types")
            .Skip(1)
            .TakeWhile(line => !line.StartsWith("## ", StringComparison.Ordinal))
            .ToArray();

        static IEnumerable<string> Listed(string[] lines, string prefix) =>
            Regex.Matches(lines.Single(line => line.StartsWith(prefix, StringComparison.Ordinal)), "`([^`]+)`").Select(m => m.Groups[1].Value).Order(StringComparer.Ordinal);

        Assert.Equal(FlowSimulator.ActionTypes.Order(StringComparer.Ordinal), Listed(lines, "- Run by the simulator: "));
        Assert.Equal(FlowSimulator.MockedTypes.Order(StringComparer.Ordinal), Listed(lines, "- Answered by a mock: "));
    }

    [Fact]
    public void A_mock_does_not_get_past_an_unsupported_function_in_the_actions_inputs()
    {
        var run = Run("""{"Call":{"type":"Http","inputs":{"uri":"@dayOfYear('2026-01-01T00:00:00Z')"},"runAfter":{}}}""", In(mocks: Mocks(("Call", [Ok()]))));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("dayOfYear", run.Message);
    }

    [Theory]
    [InlineData("C", "Succeeded", "C")]
    [InlineData("Scope", "Succeeded", "Scope")]
    [InlineData("Nope", "Succeeded", "Nope")]
    [InlineData("Call", "Skipped", "Call")]
    public void A_mock_that_cannot_apply_is_invalid_and_names_the_mock(string name, string status, string mentions)
    {
        var run = Run("""
            {"C":{"type":"Compose","inputs":1,"runAfter":{}},
             "Scope":{"type":"Scope","actions":{},"runAfter":{}},
             "Call":{"type":"Http","inputs":{},"runAfter":{}}}
            """, In(mocks: new Dictionary<string, IReadOnlyList<FlowMock>> { [name] = [new FlowMock(status, null, null)] }));

        Assert.Equal(FlowRunOutcome.Invalid, run.Outcome);
        Assert.Contains("'" + mentions + "'", run.Message);
        Assert.Empty(run.Calls);
    }

    // TimedOut

    private static string Http(string runAfter = "{}") =>
        "{\"type\":\"Http\",\"inputs\":{\"method\":\"GET\",\"uri\":\"https://contoso.example/x\"},\"runAfter\":" + runAfter + "}";

    private static string RunAfterOn(string action, params string[] statuses) =>
        "{\"" + action + "\":[" + string.Join(",", statuses.Select(s => "\"" + s + "\"")) + "]}";

    private static string Box(string kind, string actions) => kind switch
    {
        "Scope" => "{\"type\":\"Scope\",\"actions\":" + actions + ",\"runAfter\":{}}",
        "If" => "{\"type\":\"If\",\"expression\":\"@true\",\"actions\":" + actions + ",\"runAfter\":{}}",
        "Switch" => "{\"type\":\"Switch\",\"expression\":\"a\",\"cases\":{\"A\":{\"case\":\"a\",\"actions\":" + actions + "}},\"runAfter\":{}}",
        "Until" => "{\"type\":\"Until\",\"expression\":\"@true\",\"limit\":{\"count\":1},\"actions\":" + actions + ",\"runAfter\":{}}",
        "Foreach" => "{\"type\":\"Foreach\",\"foreach\":[1],\"actions\":" + actions + ",\"runAfter\":{}}",
        "Nested" => Box("Scope", "{\"Inner\":" + Box("Scope", actions) + "}"),
        _ => throw new ArgumentException(kind),
    };

    // A container named Box that holds one timed-out Http action, and a Catch after it on the given statuses.
    private static string TimeoutFlow(string kind, params string[] catchOn) =>
        "{\"Box\":" + Box(kind, "{\"Call\":" + Http() + "}") + ",\"Catch\":" + Compose("1", RunAfterOn("Box", catchOn)) + "}";

    private static readonly FlowRunInputs CallTimesOut = In(mocks: Mocks(("Call", [TimedOut()])));

    public static TheoryData<string> Containers() => ["Scope", "If", "Switch", "Until", "Foreach", "Nested"];

    public static TheoryData<string, string> ContainersAndOneStatus()
    {
        var data = new TheoryData<string, string>();
        foreach (var kind in new[] { "Scope", "If", "Switch", "Until", "Foreach", "Nested" })
        {
            data.Add(kind, "Failed");
            data.Add(kind, "TimedOut");
        }

        return data;
    }

    [Fact]
    public void A_TimedOut_mock_runs_the_TimedOut_successor_and_skips_the_Succeeded_and_Failed_ones()
    {
        var run = Run("{\"Call\":" + Http() + ",\"OnOk\":" + Compose("1", After("Call")) + ",\"OnFail\":" + Compose("2", After("Call", "Failed"))
            + ",\"OnTimeout\":" + Compose("3", After("Call", "TimedOut")) + "}", CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("TimedOut", St(run, "Call"));
        Assert.Equal("Succeeded", St(run, "OnTimeout"));
        Assert.Equal("Skipped", St(run, "OnOk"));
        Assert.Equal("Skipped", St(run, "OnFail"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void A_TimedOut_mock_keeps_its_error_and_outputs()
    {
        var run = Run("{\"Call\":" + Http() + "}", In(mocks: Mocks(("Call", [new FlowMock("TimedOut", J("""{"statusCode":408}"""), J("""{"code":"RequestTimeout","message":"slow"}"""))]))));

        Assert.Equal("RequestTimeout", (string?)run.Calls["Call"][0].Error!["code"]);
        Same("""{"statusCode":408}""", run.Calls["Call"][0].Outputs);
    }

    [Fact]
    public void An_unhandled_timeout_fails_the_run()
    {
        var run = Run("{\"Call\":" + Http() + "}", CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("TimedOut", St(run, "Call"));
        Assert.Equal("Failed", run.Status);
    }

    [Theory]
    [InlineData("TimedOut", "Failed")]
    [InlineData("Failed", "TimedOut")]
    public void A_handler_that_lists_the_other_status_does_not_handle_it(string actual, string listed)
    {
        var mock = actual == "TimedOut" ? TimedOut() : Fail();
        var run = Run("{\"Call\":" + Http() + ",\"H\":" + Compose("1", After("Call", listed)) + "}", In(mocks: Mocks(("Call", [mock]))));

        Assert.Equal("Skipped", St(run, "H"));
        Assert.Equal("Failed", run.Status);
    }

    [Fact]
    public void A_handler_that_is_itself_skipped_does_not_handle_a_timeout()
    {
        var run = Run("{\"Call\":" + Http() + ",\"Other\":" + Compose("0") + ",\"H\":" + Compose("1", "{\"Call\":[\"TimedOut\"],\"Other\":[\"Skipped\"]}") + "}", CallTimesOut);

        Assert.Equal("Skipped", St(run, "H"));
        Assert.Equal("Failed", run.Status);
    }

    [Fact]
    public void A_catch_inside_a_scope_handles_a_timeout_and_the_scope_succeeds()
    {
        var run = Run("{\"Try\":" + Box("Scope", "{\"Call\":" + Http() + ",\"Catch\":" + Compose("1", After("Call", "TimedOut")) + "}") + "}", CallTimesOut);

        Assert.Equal("Succeeded", St(run, "Try"));
        Assert.Equal("Succeeded", St(run, "Catch"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void A_timeout_in_a_scope_fails_it_with_ActionFailed_and_a_catch_on_both_statuses_reads_the_child_as_TimedOut()
    {
        var run = Run("""
            {"Try":{"type":"Scope","actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Scope","actions":{
               "Slow":{"type":"Query","inputs":{"from":"@result('Try')","where":"@equals(item()['status'],'TimedOut')"},"runAfter":{}}},
               "runAfter":{"Try":["Failed","TimedOut"]}}}
            """, CallTimesOut);

        Assert.Equal("Failed", St(run, "Try"));
        Assert.Equal("ActionFailed", (string?)run.Calls["Try"][0].Error!["code"]);
        Assert.Equal("Succeeded", St(run, "Catch"));
        Assert.Equal("Succeeded", run.Status);
        Assert.Equal("Call", (string?)run.Calls["Slow"][0].Outputs!["body"]![0]!["name"]);
    }

    [Fact]
    public void A_catch_on_both_statuses_that_ends_in_a_Terminate_Failed_fails_the_run()
    {
        var run = Run("""
            {"Try":{"type":"Scope","actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Scope","actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}},
               "runAfter":{"Try":["Failed","TimedOut"]}}}
            """, CallTimesOut);

        Assert.Equal("Failed", run.Status);
        Assert.Equal("Succeeded", St(run, "Catch"));
    }

    [Theory]
    [MemberData(nameof(Containers))]
    public void A_container_that_failed_only_through_a_timeout_is_Failed_and_a_handler_on_both_statuses_runs(string kind)
    {
        var run = Run(TimeoutFlow(kind, "Failed", "TimedOut"), CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Failed", St(run, "Box"));
        Assert.Equal("Succeeded", St(run, "Catch"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Theory]
    [MemberData(nameof(Containers))]
    public void An_unhandled_timeout_in_a_container_fails_the_run_and_never_reports_TimedOut(string kind)
    {
        var run = Run("{\"Box\":" + Box(kind, "{\"Call\":" + Http() + "}") + "}", CallTimesOut);

        Assert.Equal("Failed", St(run, "Box"));
        Assert.Equal("Failed", run.Status);
    }

    [Theory]
    [MemberData(nameof(ContainersAndOneStatus))]
    public void A_handler_listing_one_of_Failed_and_TimedOut_after_such_a_container_is_unsupported_and_names_both_actions(string kind, string status)
    {
        var run = Run(TimeoutFlow(kind, status), CallTimesOut);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'Catch'", run.Message);
        Assert.Contains("'Box'", run.Message);
        Assert.Contains($"on {status} only", run.Message);
        Assert.Contains("List both", run.Message);
    }

    [Fact]
    public void A_handler_on_Succeeded_only_after_such_a_container_is_not_unsupported()
    {
        var run = Run(TimeoutFlow("Scope", "Succeeded"), CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Skipped", St(run, "Catch"));
        Assert.Equal("Failed", run.Status);
    }

    [Fact]
    public void A_scope_that_failed_for_a_real_failure_is_handled_by_a_catch_on_Failed_alone()
    {
        var run = Run("""
            {"Box":{"type":"Scope","actions":{"Bad":{"type":"Compose","inputs":"@int('x')","runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Compose","inputs":1,"runAfter":{"Box":["Failed"]}}}
            """);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", St(run, "Catch"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void An_action_after_the_handler_of_a_timeout_only_container_is_not_timeout_only_itself()
    {
        var run = Run("""
            {"Box":{"type":"Scope","actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Compose","inputs":1,"runAfter":{"Box":["Failed","TimedOut"]}},
             "After":{"type":"Compose","inputs":2,"runAfter":{"Catch":["Failed"]}}}
            """, CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Skipped", St(run, "After"));
        Assert.Equal("Succeeded", run.Status);
    }

    [Fact]
    public void A_scope_with_a_timeout_and_a_real_failure_is_not_timeout_only()
    {
        var run = Run("""
            {"Box":{"type":"Scope","actions":{
               "Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}},
               "Bad":{"type":"Compose","inputs":"@int('x')","runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Compose","inputs":1,"runAfter":{"Box":["Failed"]}}}
            """, CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", St(run, "Catch"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_foreach_with_a_failed_and_a_timed_out_iteration_is_not_timeout_only(bool failFirst)
    {
        var mocks = failFirst ? new[] { Fail(), TimedOut() } : [TimedOut(), Fail()];
        var run = Run("""
            {"Loop":{"type":"Foreach","foreach":[1,2],"actions":{"Box":{"type":"Scope","actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Compose","inputs":1,"runAfter":{"Loop":["Failed"]}}}
            """, In(mocks: Mocks(("Call", mocks))));

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Failed", St(run, "Loop"));
        Assert.Equal("Succeeded", St(run, "Catch"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_foreach_with_a_timed_out_and_a_succeeded_iteration_is_timeout_only(bool timeoutFirst)
    {
        var mocks = timeoutFirst ? new[] { TimedOut(), Ok("""{"statusCode":200}""") } : [Ok("""{"statusCode":200}"""), TimedOut()];
        var run = Run("""
            {"Loop":{"type":"Foreach","foreach":[1,2],"actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Compose","inputs":1,"runAfter":{"Loop":["Failed"]}}}
            """, In(mocks: Mocks(("Call", mocks))));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("'Loop'", run.Message);
    }

    [Fact]
    public void An_Until_whose_body_times_out_and_whose_condition_then_fails_is_not_timeout_only()
    {
        var run = Run("""
            {"Loop":{"type":"Until","expression":"@int('x')","limit":{"count":1},"actions":{
               "Box":{"type":"Scope","actions":{"Call":{"type":"Http","inputs":{"method":"GET","uri":"https://contoso.example/x"},"runAfter":{}}},"runAfter":{}}},"runAfter":{}},
             "Catch":{"type":"Compose","inputs":1,"runAfter":{"Loop":["Failed"]}}}
            """, CallTimesOut);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Failed", St(run, "Loop"));
        Assert.Equal("Succeeded", St(run, "Catch"));
    }

    [Fact]
    public void A_Skipped_mock_is_refused_and_the_message_names_the_three_statuses()
    {
        var skipped = Run("{\"Call\":" + Http() + "}", In(mocks: Mocks(("Call", [new FlowMock("Skipped", null, null)]))));

        Assert.Equal(FlowRunOutcome.Invalid, skipped.Outcome);
        Assert.Contains("use Succeeded, Failed or TimedOut", skipped.Message);
    }

    // Triggers

    [Fact]
    public void More_than_one_trigger_or_a_splitOn_is_unsupported()
    {
        var two = Run("{}", triggers: """{"a":{"type":"Request"},"b":{"type":"Request"}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, two.Outcome);

        var split = Run("{}", triggers: """{"a":{"type":"Request","splitOn":"@triggerBody()?['value']"}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, split.Outcome);
        Assert.Contains("splitOn", split.Message);
    }

    [Theory]
    [InlineData("false", "Skipped", false)]
    [InlineData("true", "Succeeded", true)]
    public void A_trigger_condition_that_is_false_skips_the_run_without_running_anything(string go, string status, bool ran)
    {
        var run = Run(
            """{"C":{"type":"Compose","inputs":1,"runAfter":{}}}""",
            In("""{"body":{"go":""" + go + "}}"),
            """{"t":{"type":"Request","conditions":[{"expression":"@equals(triggerBody()?['go'], true)"}]}}""");

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal(status, run.Status);
        Assert.Equal(ran, run.Calls.ContainsKey("C"));
    }

    [Theory]
    [InlineData("@triggerOutputs()", "trigger")]
    [InlineData("@utcNow()", "utcNow")]
    [InlineData("@guid()", "guid")]
    [InlineData("@workflow()", "workflow")]
    public void A_value_only_the_test_can_give_stops_the_run_as_unmocked_naming_the_property(string expression, string property)
    {
        var run = Run("""{"C":{"type":"Compose","inputs":"%E%","runAfter":{}}}""".Replace("%E%", expression));

        Assert.Equal(FlowRunOutcome.Unmocked, run.Outcome);
        Assert.Contains("'" + property + "'", run.Message);
        Assert.Contains("'C'", run.Message);
    }

    [Fact]
    public void The_values_the_test_gives_are_returned_by_their_functions()
    {
        var run = Run(
            """{"C":{"type":"Compose","inputs":["@utcNow()","@guid()","@workflow()['name']","@triggerBody()['x']"],"runAfter":{}}}""",
            In("""{"body":{"x":1}}""", utcNow: "2018-04-15T13:00:00Z", guid: "00000000-0000-0000-0000-000000000001", workflow: """{"name":"flow1"}"""));

        Same("""["2018-04-15T13:00:00.0000000Z","00000000-0000-0000-0000-000000000001","flow1",1]""", run.Calls["C"][0].Outputs);
    }

    // Parameters

    [Fact]
    public void A_parameter_comes_from_the_inputs_then_its_default_value_and_otherwise_stops_the_run()
    {
        const string parameters = """{"p1":{"type":"String","defaultValue":"fallback"},"p2":{"type":"String"}}""";
        var read1 = """{"C":{"type":"Compose","inputs":"@parameters('p1')","runAfter":{}}}""";

        var given = Run(read1, In(parameters: new() { ["p1"] = JsonValue.Create("given") }), parameters: parameters);
        Assert.Equal("given", (string?)given.Calls["C"][0].Outputs);

        var fallback = Run(read1, parameters: parameters);
        Assert.Equal("fallback", (string?)fallback.Calls["C"][0].Outputs);

        var missing = Run("""{"C":{"type":"Compose","inputs":"@parameters('p2')","runAfter":{}}}""", parameters: parameters);
        Assert.Equal(FlowRunOutcome.Unmocked, missing.Outcome);
        Assert.Contains("p2", missing.Message);

        var unknown = Run("""{"C":{"type":"Compose","inputs":"@parameters('zzz')","runAfter":{}}}""", parameters: parameters);
        Assert.Equal("Failed", St(unknown, "C"));
    }

    [Fact]
    public void A_string_variable_with_no_value_reads_as_an_empty_string_and_another_type_as_null()
    {
        var run = Run("{\"S\":" + Var("s", "string") + ",\"N\":" + Var("n", "integer", runAfter: After("S")) + ",\"C\":" + Compose("[\"@variables('s')\", \"@variables('n')\"]", After("N")) + "}");

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Same("""["",null]""", run.Calls["C"][0].Outputs);
    }

    // outputs()

    [Fact]
    public void Outputs_of_an_action_that_was_skipped_is_null_and_of_one_that_has_not_run_fails_the_reader()
    {
        var run = Run("""
            {"Z":{"type":"Compose","inputs":1,"runAfter":{}},
             "A":{"type":"Compose","inputs":1,"runAfter":{"Z":["Failed"]}},
             "R":{"type":"Compose","inputs":"@outputs('A')","runAfter":{"A":["Skipped"]}},
             "E":{"type":"Compose","inputs":"@outputs('Later')","runAfter":{"Z":["Succeeded"]}},
             "Later":{"type":"Compose","inputs":1,"runAfter":{"E":["Failed"]}}}
            """);

        Assert.Equal("Succeeded", St(run, "R")); // the capture run M19: null, not an error
        Assert.Null(run.Calls["R"][0].Outputs);
        Assert.Equal("Failed", St(run, "E"));
        Assert.Equal("InvalidTemplate", (string?)run.Calls["E"][0].Error!["code"]);
    }

    [Fact]
    public void Outputs_of_an_action_inside_a_loop_can_be_read_inside_it_but_not_from_outside()
    {
        const string loop = """
            "Loop":{"type":"Foreach","foreach":"@triggerBody()['list']","actions":{
               "In":{"type":"Compose","inputs":"@item()","runAfter":{}},
               "Peek":{"type":"Compose","inputs":"@outputs('In')","runAfter":{"In":["Succeeded"]}}},"runAfter":{}}
            """;

        var inside = Run("{" + loop + "}", In("""{"body":{"list":[1,2]}}"""));
        Assert.Equal([1, 2], inside.Calls["Peek"].Select(c => (int?)c.Outputs));

        var outside = Run("{" + loop + ",\"Out\":" + Compose("\"@outputs('In')\"", After("Loop")) + "}", In("""{"body":{"list":[1,2]}}"""));
        Assert.Equal(FlowRunOutcome.Unsupported, outside.Outcome);
        Assert.Contains("'In'", outside.Message);
        Assert.Contains("'Out'", outside.Message);
    }

    [Fact]
    public void Result_of_a_loop_is_unsupported_and_of_a_non_scope_fails_the_reader()
    {
        var loop = Run("""
            {"Loop":{"type":"Foreach","foreach":[1],"actions":{},"runAfter":{}},
             "C":{"type":"Compose","inputs":"@result('Loop')","runAfter":{"Loop":["Succeeded"]}}}
            """);
        Assert.Equal(FlowRunOutcome.Unsupported, loop.Outcome);

        var notScope = Run("""
            {"A":{"type":"Compose","inputs":1,"runAfter":{}},
             "C":{"type":"Compose","inputs":"@result('A')","runAfter":{"A":["Succeeded"]}}}
            """);
        Assert.Equal("Failed", St(notScope, "C"));
    }

    // Limits and purity

    [Fact]
    public void A_run_of_more_than_100000_action_calls_is_unsupported()
    {
        var items = string.Join(",", Enumerable.Range(0, 200));
        var run = Run("""
            {"Loop":{"type":"Foreach","foreach":[%ITEMS%],"actions":{
               "Until":{"type":"Until","expression":"@equals(1, 2)","limit":{"count":1000},"actions":{
                 "C":{"type":"Compose","inputs":1,"runAfter":{}}},"runAfter":{}}},"runAfter":{}}}
            """.Replace("%ITEMS%", items));

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("100000", run.Message);
    }

    [Theory]
    [InlineData("""{"C":{"type":"Compose","inputs":"@json('\"\\ud800\"')","runAfter":{}}}""", "C", "json() cannot read its argument")]
    [InlineData("""{"C":{"type":"ParseJson","inputs":{"content":"{\"a\":\"\\ud800\"}"},"runAfter":{}}}""", "C", "The content is not valid JSON")]
    // A real lone surrogate made at run time (the escaped text above never makes one): JsonNode.Parse(string) throws ArgumentException on it.
    [InlineData("""{"C":{"type":"Compose","inputs":"@json(concat('\"',substring('😀',0,1),'\"'))","runAfter":{}}}""", "C", "json() cannot read its argument")]
    [InlineData("""{"C":{"type":"ParseJson","inputs":{"content":"@concat('\"',substring('😀',0,1),'\"')"},"runAfter":{}}}""", "C", "The content is not valid JSON")]
    public void A_lone_surrogate_in_json_text_fails_the_action_without_throwing(string actions, string action, string message)
    {
        var run = Run(actions);

        Assert.Equal("Failed", run.Status);
        Assert.Contains(message, run.Calls[action][0].Error!["message"]!.GetValue<string>());
    }

    [Fact]
    public void A_run_changes_neither_the_definition_nor_the_inputs()
    {
        var definition = (JsonObject)J(Def("""
            {"V":{"type":"InitializeVariable","inputs":{"variables":[{"name":"arr","type":"array","value":"@triggerBody()['list']"}]},"runAfter":{}},
             "Add":{"type":"AppendToArrayVariable","inputs":{"name":"arr","value":"@triggerBody()"},"runAfter":{"V":["Succeeded"]}},
             "Loop":{"type":"Foreach","foreach":"@variables('arr')","actions":{
               "Call":{"type":"Http","inputs":{"uri":"@concat('u', string(item()))"},"runAfter":{}}},"runAfter":{"Add":["Succeeded"]}},
             "R":{"type":"Response","kind":"Http","inputs":{"statusCode":200,"body":"@triggerBody()"},"runAfter":{"Loop":["Succeeded"]}}}
            """));
        var mocks = Mocks(("Call", [Ok("""{"body":{"a":1}}"""), Ok("""{"body":{"a":2}}"""), Ok("""{"body":{"a":3}}""")]));
        var inputs = In("""{"body":{"list":[1,2]}}""", mocks, new() { ["p"] = J("""{"k":[1]}""") }, "2018-04-15T13:00:00Z", "g", """{"name":"w"}""");
        string Snapshot() => string.Join("|", definition.ToJsonString(), inputs.TriggerOutputs!.ToJsonString(), string.Join(",", mocks["Call"].Select(m => m.Outputs!.ToJsonString())), inputs.Parameters["p"]!.ToJsonString(), inputs.Workflow!.ToJsonString());
        var before = Snapshot();

        var run = FlowSimulator.Run(definition, inputs);
        Assert.Equal("Succeeded", run.Status);
        run.Response!["body"]!["list"] = "changed";
        run.Variables["arr"]!.AsArray().Clear();

        var after = Snapshot();
        Assert.Equal(before, after);
    }

    [Theory]
    [InlineData("""{"S":{"type":"Scope","actions":{"V":{"type":"InitializeVariable","inputs":{"variables":[{"name":"x","type":"integer","value":1}]},"runAfter":{}}},"runAfter":{}}}""")]
    [InlineData("""{"C":{"type":"If","expression":{"equals":[1,1]},"actions":{"V":{"type":"InitializeVariable","inputs":{"variables":[{"name":"x","type":"integer","value":1}]},"runAfter":{}}},"runAfter":{}}}""")]
    [InlineData("""{"L":{"type":"Foreach","foreach":"@createArray(1)","actions":{"V":{"type":"InitializeVariable","inputs":{"variables":[{"name":"x","type":"integer","value":1}]},"runAfter":{}}},"runAfter":{}}}""")]
    [InlineData("""{"U":{"type":"Until","expression":{"equals":[1,1]},"limit":{"count":1,"timeout":"PT1H"},"actions":{"V":{"type":"InitializeVariable","inputs":{"variables":[{"name":"x","type":"integer","value":1}]},"runAfter":{}}},"runAfter":{}}}""")]
    public void InitializeVariable_nested_inside_a_container_is_unsupported(string actions)
    {
        var run = Run(actions);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains("top level", run.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("""{"C":{"type":"If","expression":{"equals":[1,2]},"actions":{},"else":[],"runAfter":{}}}""", "'else'")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":[],"default":{"actions":{"Ok":{"type":"Compose","inputs":1}}},"runAfter":{}}}""", "'cases'")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"a":{"case":2,"actions":{}}},"default":[],"runAfter":{}}}""", "'default'")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":[]},"default":{"actions":{}},"runAfter":{}}}""", "case 'c1'")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":1,"actions":{}},"c2":{"case":1,"actions":{"Fail":{"type":"Compose","inputs":"@variables('missing')"}}}},"default":{"actions":{}},"runAfter":{}}}""", "duplicate Switch case value")]
    [InlineData("""{"S":{"type":"Switch","expression":"a","cases":{"c1":{"case":"a","actions":{}},"c2":{"case":"a","actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "duplicate Switch case value")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "no 'case' value")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"Dyn":{"case":"@add(0,1)","actions":{"Fail":{"type":"Compose","inputs":"@variables('missing')"}}}},"default":{"actions":{"Ok":{"type":"Compose","inputs":1}}},"runAfter":{}}}""", "dynamic Switch case value")]
    [InlineData("""{"S":{"type":"Switch","expression":"x","cases":{"Dyn":{"case":"@{variables('missing')}","actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "dynamic Switch case value")]
    [InlineData("""{"S":{"type":"Switch","expression":"p-1","cases":{"Dyn":{"case":"p-@{1}","actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "dynamic Switch case value")]
    [InlineData("""{"Sc":{"type":"Scope","runAfter":{}}}""", "no 'actions' object")]
    [InlineData("""{"L":{"type":"Foreach","foreach":"@createArray(1)","runAfter":{}}}""", "no 'actions' object")]
    [InlineData("""{"U":{"type":"Until","expression":"@equals(1,1)","limit":{"count":1,"timeout":"PT1H"},"runAfter":{}}}""", "no 'actions' object")]
    [InlineData("""{"C":{"type":"If","expression":true,"runAfter":{}}}""", "no 'actions' object")]
    [InlineData("""{"C":{"type":"If","expression":false,"actions":{},"else":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}},"runAfter":{}}}""", "no 'actions' object")]
    [InlineData("""{"S":{"type":"Switch","expression":"@literal","cases":{"c1":{"case":"@@a","actions":{}},"c2":{"case":"@@a","actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "duplicate Switch case value")]
    [InlineData("""{"S":{"type":"Switch","cases":{"c1":{"case":1,"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}}},"default":{"actions":{}},"runAfter":{}}}""", "no 'expression'")]
    [InlineData("""{"S":{"type":"Switch","expression":null,"cases":{"c1":{"case":1,"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":false,"cases":{"c1":{"case":1,"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":[],"cases":{"c1":{"case":1,"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":{},"cases":{"c1":{"case":1,"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1.5,"cases":{"c1":{"case":1,"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":null,"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":false,"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":[],"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":{},"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":1.5,"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":2.0,"actions":{}}},"default":{"actions":{}},"runAfter":{}}}""", "not a string or integer")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"default":{"actions":{"T":{"type":"Terminate","inputs":{"runStatus":"Failed"},"runAfter":{}}}},"runAfter":{}}}""", "no 'cases' object")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":1}},"default":{"actions":{}},"runAfter":{}}}""", "no 'actions' object")]
    [InlineData("""{"S":{"type":"Switch","expression":1,"cases":{"c1":{"case":2,"actions":{}}},"default":{},"runAfter":{}}}""", "no 'actions' object")]
    public void Malformed_branch_containers_are_unsupported(string actions, string expectedToken)
    {
        var run = Run(actions);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
        Assert.Contains(expectedToken, run.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@@literal", true)]
    [InlineData("@{concat('@', 'literal')}", true)]
    [InlineData("other", false)]
    public void Switch_case_with_escaped_leading_double_at_matches_unescaped_at_literal(string expression, bool hitsEscapedCase)
    {
        var run = Run("""
            {"S":{"type":"Switch","expression":"%EXPR%","cases":{"Esc":{"case":"@@literal","actions":{"Ok":{"type":"Compose","inputs":1}}}},"default":{"actions":{"Def":{"type":"Compose","inputs":2}}},"runAfter":{}}}
            """.Replace("%EXPR%", expression, StringComparison.Ordinal));

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", run.Status);
        if (hitsEscapedCase)
        {
            Assert.Equal("Succeeded", St(run, "Ok"));
            Assert.Equal("Skipped", St(run, "Def"));
        }
        else
        {
            Assert.Equal("Skipped", St(run, "Ok"));
            Assert.Equal("Succeeded", St(run, "Def"));
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("""{"T":{}}""")]
    [InlineData("""{"T":{"type":null}}""")]
    [InlineData("""{"T":{"type":"  "}}""")]
    public void Trigger_without_valid_type_string_is_unsupported(string triggersJson)
    {
        var run = Run("""{"A":{"type":"Compose","inputs":1,"runAfter":{}}}""", triggers: triggersJson);

        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
    }

    [Fact]
    public void Switch_case_with_escaped_at_brace_literal_matches_unescaped_expression()
    {
        var run = Run("""
            {"S":{"type":"Switch","expression":"@@{literal}","cases":{"Esc":{"case":"@@{literal}","actions":{"Ok":{"type":"Compose","inputs":1}}}},"default":{"actions":{"Def":{"type":"Compose","inputs":2}}},"runAfter":{}}}
            """);

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Succeeded", St(run, "Ok"));
        Assert.Equal("Skipped", St(run, "Def"));

        var dyn = Run("""
            {"S":{"type":"Switch","expression":"x","cases":{"Dyn":{"case":"@@{literal}@{1}","actions":{}}},"default":{"actions":{}},"runAfter":{}}}
            """);
        Assert.Equal(FlowRunOutcome.Unsupported, dyn.Outcome);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("false")]
    [InlineData("[1]")]
    [InlineData("""{"k":1}""")]
    [InlineData("1.5")]
    public void Switch_with_non_scalar_runtime_subject_fails_with_invalid_template(string choiceJson)
    {
        var run = Run("""
            {"S":{"type":"Switch","expression":"@triggerBody()?['choice']","cases":{"Int":{"case":2,"actions":{"CInt":{"type":"Compose","inputs":"two"}}},"Str":{"case":"2","actions":{"CStr":{"type":"Compose","inputs":"s-two"}}}},"default":{"actions":{"Def":{"type":"Compose","inputs":"def"}}},"runAfter":{}}}
            """, In(trigger: "{\"body\":{\"choice\":" + choiceJson + "}}"));

        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal("Failed", run.Status);
        Assert.Equal("Failed", St(run, "S"));
        var err = Assert.IsType<JsonObject>(run.Calls["S"][0].Error);
        Assert.Equal("InvalidTemplate", (string?)err["code"]);
        Assert.Contains("Switch must give a string or an integer", (string?)err["message"], StringComparison.Ordinal);
        Assert.DoesNotContain("CInt", run.Calls.Keys);
        Assert.DoesNotContain("CStr", run.Calls.Keys);
        Assert.DoesNotContain("Def", run.Calls.Keys);
    }

    [Fact]
    public void Switch_with_whole_number_trigger_subject_and_matching_integer_case_runs_normally()
    {
        const string actions = """
            {"S":{"type":"Switch","expression":"@triggerBody()","cases":{"Two":{"case":2,"actions":{"C":{"type":"Compose","inputs":"matched"}}}},"default":{"actions":{"Def":{"type":"Compose","inputs":"default"}}},"runAfter":{}}}
            """;

        var intRun = Run(actions, In(trigger: """{"body":2}"""));
        Assert.Equal(FlowRunOutcome.Finished, intRun.Outcome);
        Assert.Equal("Succeeded", St(intRun, "C"));
        Assert.Equal("Skipped", St(intRun, "Def"));

        var strRun = Run(actions, In(trigger: """{"body":"2"}"""));
        Assert.Equal(FlowRunOutcome.Finished, strRun.Outcome);
        Assert.Equal("Skipped", St(strRun, "C"));
        Assert.Equal("Succeeded", St(strRun, "Def"));
    }

    [Theory]
    [InlineData("@2.0", "{}", false)]
    [InlineData("@coalesce(2.0, 3)", "{}", false)]
    [InlineData("@float('2')", "{}", false)]
    [InlineData("@triggerBody()", """{"body":2.0}""", false)]
    [InlineData("@2.5", "{}", false)]
    [InlineData("@2", "{}", true)]
    [InlineData("@int('2')", "{}", true)]
    public void Switch_rejects_whole_valued_float_representations_while_accepting_integers(string exprJson, string triggerJson, bool shouldPass)
    {
        var actions = """
            {"S":{"type":"Switch","expression":"%EXPR%","cases":{"Two":{"case":2,"actions":{"C":{"type":"Compose","inputs":"ok"}}}},"default":{"actions":{}},"runAfter":{}}}
            """.Replace("%EXPR%", exprJson, StringComparison.Ordinal);

        var run = Run(actions, In(trigger: triggerJson));
        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        if (shouldPass)
        {
            Assert.Equal("Succeeded", run.Status);
            Assert.Equal("Succeeded", St(run, "C"));
        }
        else
        {
            Assert.Equal("Failed", run.Status);
            Assert.Equal("Failed", St(run, "S"));
            var err = Assert.IsType<JsonObject>(run.Calls["S"][0].Error);
            Assert.Equal("InvalidTemplate", (string?)err["code"]);
        }
    }

    [Theory]
    [InlineData("2", "\"2\"", true)]
    [InlineData("2.0", "\"2.0\"", true)]
    [InlineData("2.00", "\"2.0\"", true)]
    [InlineData("2.00", "\"2.00\"", false)]
    [InlineData("[2.0]", "\"[2.0]\"", true)]
    [InlineData("[2.00]", "\"[2.0]\"", true)]
    [InlineData("{\"n\":2.0}", "\"{\\\"n\\\":2.0}\"", true)]
    [InlineData("{\"n\":2.00}", "\"{\\\"n\\\":2.0}\"", true)]
    [InlineData("{\"a\":1e2}", "\"{\\\"a\\\":100.0}\"", true)]
    [InlineData("{\"a\":100.0}", "\"{\\\"a\\\":100.0}\"", true)]
    [InlineData("{\"a\":1,\"b\":2}", "\"{\\\"a\\\":1,\\\"b\\\":2}\"", true)]
    [InlineData("{\"b\":2,\"a\":1}", "\"{\\\"a\\\":1,\\\"b\\\":2}\"", true)]
    [InlineData("\"@1.00000000000000000001\"", "\"1.00000000000000000001\"", true)]
    [InlineData("\"@json('1.00000000000000000001')\"", "\"1.00000000000000000001\"", true)]
    [InlineData("0e99999999999999999999", "\"0.0\"", true)]
    [InlineData("0.0", "\"0.0\"", true)]
    public void Switch_on_string_of_numeric_compose_uses_canonical_float_representation(string composeInput, string caseLiteral, bool shouldHitCase)
    {
        var actions = """
            {"C":{"type":"Compose","inputs":__IN__,"runAfter":{}},"S":{"type":"Switch","expression":"@string(outputs('C'))","cases":{"Hit":{"case":__CASE__,"actions":{"Ok":{"type":"Compose","inputs":"ok"}}}},"default":{"actions":{}},"runAfter":{"C":["Succeeded"]}}}
            """.Replace("__IN__", composeInput, StringComparison.Ordinal).Replace("__CASE__", caseLiteral, StringComparison.Ordinal);

        var run = Run(actions);
        Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
        Assert.Equal(shouldHitCase ? "Succeeded" : "Skipped", St(run, "Ok"));
    }

    [Fact]
    public void Float_literal_expression_fails_integer_variable_type_check()
    {
        var run = Run("""{"Init":{"type":"InitializeVariable","inputs":{"variables":[{"name":"n","type":"integer","value":"@2.0"}]},"runAfter":{}}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, run.Outcome);
    }

    [Fact]
    public void Unmet_runAfter_predecessor_skip_message_is_deterministic_across_key_order()
    {
        static string RunMessage(string runAfter)
        {
            var run = Run("""
                {
                  "Try":{"type":"Scope","actions":{
                    "A":{"type":"Compose","inputs":1,"runAfter":{}},
                    "B":{"type":"Compose","inputs":2,"runAfter":{}},
                    "Join":{"type":"Compose","inputs":3,"runAfter":__RUNAFTER__}
                  },"runAfter":{}},
                  "Out":{"type":"Compose","inputs":"@result('Try')[2]['error']['message']","runAfter":{"Try":["Succeeded","Failed"]}}
                }
                """.Replace("__RUNAFTER__", runAfter, StringComparison.Ordinal));
            Assert.Equal(FlowRunOutcome.Finished, run.Outcome);
            return run.Calls["Out"].Single().Outputs!.GetValue<string>();
        }

        var ab = RunMessage("""{"A":["Failed"],"B":["Failed"]}""");
        var ba = RunMessage("""{"B":["Failed"],"A":["Failed"]}""");
        Assert.Equal(ab, ba);
        Assert.Contains("'A'", ab, StringComparison.Ordinal);
    }

    [Fact]
    public void Reordering_compose_input_keys_evaluates_in_canonical_order_and_produces_same_caught_error()
    {
        const string template = """
            {
              "Try":{"type":"Scope","actions":{
                "C":{"type":"Compose","inputs":__INPUTS__,"runAfter":{}}
              },"runAfter":{}},
              "Out":{"type":"Compose","inputs":"@result('Try')[0]['error']['message']","runAfter":{"Try":["Succeeded","Failed"]}}
            }
            """;
        var abActions = template.Replace("__INPUTS__", """{"a":"@int('bad')","b":"@substring('x',3,1)"}""", StringComparison.Ordinal);
        var baActions = template.Replace("__INPUTS__", """{"b":"@substring('x',3,1)","a":"@int('bad')"}""", StringComparison.Ordinal);

        var runAb = Run(abActions);
        var runBa = Run(baActions);
        Assert.Equal(FlowRunOutcome.Finished, runAb.Outcome);
        Assert.Equal(FlowRunOutcome.Finished, runBa.Outcome);
        var msgAb = runAb.Calls["Out"].Single().Outputs!.GetValue<string>();
        var msgBa = runBa.Calls["Out"].Single().Outputs!.GetValue<string>();
        Assert.Equal(msgAb, msgBa);
        Assert.Contains("int", msgAb, StringComparison.OrdinalIgnoreCase);

        static string Wrap(string actions) => "{\"properties\":{\"definition\":{\"triggers\":{},\"actions\":" + actions + "}}}";
        var left = new PowerOps.Core.Model.Solution("Demo", "1.0.0.0", false, new PowerOps.Core.Model.Publisher("pub", "demo"), [], [], [], [],
            [new PowerOps.Core.Model.Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json", Wrap(abActions))], []);
        var right = left with
        {
            Workflows = [new PowerOps.Core.Model.Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json", Wrap(baActions))],
        };
        var diff = PowerOps.Core.Diff.SolutionDiff.Compare(left, right);
        Assert.True(diff.Complete);
        Assert.Empty(diff.Changes);
    }

    [Fact]
    public void Reordering_if_condition_literal_object_keys_evaluates_in_canonical_order()
    {
        const string template = """
            {
              "Try":{"type":"Scope","actions":{
                "IfCond":{"type":"If","expression":{"equals":[__OBJ__,1]},"actions":{"Ok":{"type":"Compose","inputs":true,"runAfter":{}}},"runAfter":{}}
              },"runAfter":{}},
              "Out":{"type":"Compose","inputs":"@result('Try')[0]['error']['message']","runAfter":{"Try":["Succeeded","Failed"]}}
            }
            """;
        var abActions = template.Replace("__OBJ__", """{"a":"@int('bad')","b":"@substring('x',3,1)"}""", StringComparison.Ordinal);
        var baActions = template.Replace("__OBJ__", """{"b":"@substring('x',3,1)","a":"@int('bad')"}""", StringComparison.Ordinal);

        var runAb = Run(abActions);
        var runBa = Run(baActions);
        Assert.Equal(FlowRunOutcome.Finished, runAb.Outcome);
        Assert.Equal(FlowRunOutcome.Finished, runBa.Outcome);
        var msgAb = runAb.Calls["Out"].Single().Outputs!.GetValue<string>();
        var msgBa = runBa.Calls["Out"].Single().Outputs!.GetValue<string>();
        Assert.Equal(msgAb, msgBa);
        Assert.Contains("int", msgAb, StringComparison.OrdinalIgnoreCase);

        static string Wrap(string actions) => "{\"properties\":{\"definition\":{\"triggers\":{},\"actions\":" + actions + "}}}";
        var left = new PowerOps.Core.Model.Solution("Demo", "1.0.0.0", false, new PowerOps.Core.Model.Publisher("pub", "demo"), [], [], [], [],
            [new PowerOps.Core.Model.Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json", Wrap(abActions))], []);
        var right = left with
        {
            Workflows = [new PowerOps.Core.Model.Workflow("11111111-1111-1111-1111-111111111111", "F", 5, 1, "Workflows/F.json", Wrap(baActions))],
        };
        var diff = PowerOps.Core.Diff.SolutionDiff.Compare(left, right);
        Assert.True(diff.Complete);
        Assert.Empty(diff.Changes);
    }

    [Fact]
    public void Invalid_or_duplicate_switch_cases_report_in_ordinal_order()
    {
        var runZa = Run("""{"Sw":{"type":"Switch","expression":"1","cases":{"Z":1,"A":2},"runAfter":{}}}""");
        var runAz = Run("""{"Sw":{"type":"Switch","expression":"1","cases":{"A":2,"Z":1},"runAfter":{}}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, runZa.Outcome);
        Assert.Equal(FlowRunOutcome.Unsupported, runAz.Outcome);
        Assert.Equal(runAz.Message, runZa.Message);
        Assert.Contains("'A'", runAz.Message, StringComparison.Ordinal);

        var dupBa = Run("""{"Sw":{"type":"Switch","expression":"1","cases":{"B":{"case":1,"actions":{}},"A":{"case":1,"actions":{}}},"runAfter":{}}}""");
        var dupAb = Run("""{"Sw":{"type":"Switch","expression":"1","cases":{"A":{"case":1,"actions":{}},"B":{"case":1,"actions":{}}},"runAfter":{}}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, dupBa.Outcome);
        Assert.Equal(FlowRunOutcome.Unsupported, dupAb.Outcome);
        Assert.Equal(dupAb.Message, dupBa.Message);
        Assert.Contains("'B'", dupAb.Message, StringComparison.Ordinal);

        var nestZa = Run("""{"Sw":{"type":"Switch","expression":"1","cases":{"Z":{"case":2,"actions":{"InitZ":{"type":"InitializeVariable","inputs":{"variables":[{"name":"z","type":"integer","value":1}]},"runAfter":{}}}},"A":{"case":1,"actions":{"InitA":{"type":"InitializeVariable","inputs":{"variables":[{"name":"a","type":"integer","value":1}]},"runAfter":{}}}}},"runAfter":{}}}""");
        var nestAz = Run("""{"Sw":{"type":"Switch","expression":"1","cases":{"A":{"case":1,"actions":{"InitA":{"type":"InitializeVariable","inputs":{"variables":[{"name":"a","type":"integer","value":1}]},"runAfter":{}}}},"Z":{"case":2,"actions":{"InitZ":{"type":"InitializeVariable","inputs":{"variables":[{"name":"z","type":"integer","value":1}]},"runAfter":{}}}}},"runAfter":{}}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, nestZa.Outcome);
        Assert.Equal(FlowRunOutcome.Unsupported, nestAz.Outcome);
        Assert.Equal(nestAz.Message, nestZa.Message);
        Assert.Contains("'InitA'", nestAz.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_runAfter_predecessors_report_in_ordinal_order()
    {
        var runXy = Run("""{"C":{"type":"Compose","inputs":1,"runAfter":{"X":["Succeeded"],"Y":["Succeeded"]}}}""");
        var runYx = Run("""{"C":{"type":"Compose","inputs":1,"runAfter":{"Y":["Succeeded"],"X":["Succeeded"]}}}""");
        Assert.Equal(FlowRunOutcome.Unsupported, runXy.Outcome);
        Assert.Equal(FlowRunOutcome.Unsupported, runYx.Outcome);
        Assert.Equal(runXy.Message, runYx.Message);
        Assert.Contains("'X'", runXy.Message, StringComparison.Ordinal);
    }
}