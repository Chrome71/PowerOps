using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

using PowerOps.Core.Output;

namespace PowerOps.Core.Flows;

/// <summary>A connection reference entry of a cloud flow. <paramref name="LogicalName"/> is null for embedded/direct connections.</summary>
public sealed record FlowConnectionReference(string Key, string? LogicalName, string? ApiName);

/// <summary>A string value of the flow's definition. <paramref name="InParameters"/> is true under the definition's top-level <c>parameters</c> key; a path string per literal made a small deep file cost gigabytes.</summary>
public sealed record StringLiteral(bool InParameters, string Value);

/// <summary>A trigger of a cloud flow. <paramref name="Message"/> is the Dataverse subscription message (1 create, 2 delete, 3 update, ...), null when absent or not a number.</summary>
public sealed record FlowTrigger(string Name, string? OperationId, int? Message, string? Entity, string? FilteringAttributes)
{
    /// <summary>The trigger's <c>type</c>.</summary>
    public string? Type { get; init; }

    /// <summary><c>recurrence.frequency</c> when <see cref="Type"/> is <c>Recurrence</c> (ignoring case), else null.</summary>
    public string? Frequency { get; init; }

    /// <summary><c>recurrence.interval</c> when it is a number that fits an <c>int</c> or a string that reads as one, else null.</summary>
    public int? Interval { get; init; }

    /// <summary>The trigger's <c>kind</c> (for a Request trigger: <c>Http</c>, <c>Button</c>, <c>PowerApp</c> ...) when it is a string, else null.</summary>
    public string? Kind { get; init; }

    /// <summary><c>inputs.host.apiId</c> when it is a string, else null.</summary>
    public string? ApiId { get; init; }

    /// <summary><c>inputs.host.connectionName</c> (a key of the flow's <c>connectionReferences</c>) when it is a string, else the key a classic step names in <c>inputs.host.connection.name</c>, else null.</summary>
    public string? ConnectionName { get; init; }

    /// <summary>The 1-based line of the trigger's name in the flow's JSON.</summary>
    public int? Line { get; init; }
}

/// <summary>A loop (<c>Foreach</c> or <c>Until</c>) that runs inside another loop, by action name; <paramref name="Outer"/> is the nearest enclosing loop.</summary>
public sealed record NestedLoop(string Outer, string Inner)
{
    /// <summary>The 1-based line of the inner loop's name in the flow's JSON.</summary>
    public int? Line { get; init; }
}

/// <summary>
/// An action of the Microsoft Dataverse connector (M79). <paramref name="EntitySet"/> is <c>parameters.entityName</c> and <paramref name="Expand"/> is <c>parameters.$expand</c>, each only when it is a string with no <c>@</c> (an expression), else null.
/// <paramref name="Binds"/> are the <c>&lt;name&gt;</c> of each <c>item/&lt;name&gt;@odata.bind</c> parameter key, in key order.
/// </summary>
public sealed record DataverseAction(string Name, string? EntitySet, string? Expand, IReadOnlyList<string> Binds)
{
    /// <summary><c>inputs.host.operationId</c> when it is a string, else null.</summary>
    public string? OperationId { get; init; }

    /// <summary>The 1-based line of the action's name in the flow's JSON.</summary>
    public int? Line { get; init; }
}

/// <summary>One entry of an action's <c>runAfter</c> object, in key order; <paramref name="Statuses"/> are the strings of its array as written (empty when the value is not an array).</summary>
public sealed record FlowRunAfter(string Action, IReadOnlyList<string> Statuses);

/// <summary>
/// An action of a cloud flow, at any depth. <paramref name="ApiId"/> and <paramref name="OperationId"/> are <c>inputs.host</c>'s; <paramref name="RunStatus"/> is <c>inputs.runStatus</c> of a <c>Terminate</c> only;
/// <paramref name="StaticResult"/> is true when <c>runtimeConfiguration.staticResult.staticResultOptions</c> is <c>Enabled</c>; <paramref name="Timeout"/> is the string <c>limit.timeout</c>.
/// <paramref name="Depth"/> counts the containers around the action; the next <paramref name="Descendants"/> entries of <see cref="FlowDefinition.Actions"/> are the actions inside it.
/// A field is null, empty, false or 0 when its key is missing or of another JSON kind.
/// </summary>
public sealed record FlowAction(string Name, string? Type, string? ApiId, string? OperationId, IReadOnlyList<FlowRunAfter> RunAfter, string? RunStatus, bool StaticResult, string? Timeout, int Depth, int Descendants)
{
    /// <summary>True when <c>runtimeConfiguration.secureData.properties</c> is an array holding the string <c>inputs</c> (ignoring case; non-string items skipped).</summary>
    public bool SecureInputs { get; init; }

    /// <summary>True when <c>runtimeConfiguration.secureData.properties</c> is an array holding the string <c>outputs</c> (ignoring case; non-string items skipped).</summary>
    public bool SecureOutputs { get; init; }

    /// <summary>True when <c>inputs.authentication</c> is an object or a string (an expression), or the same holds for <c>inputs.subscribe.authentication</c> or <c>inputs.unsubscribe.authentication</c>. Whatever the action's type, and nothing of its value is kept.</summary>
    public bool Authentication { get; init; }

    /// <summary><c>inputs.parameters.actionName</c> when it is a string with no <c>@</c>, else null.</summary>
    public string? UnboundAction { get; init; }

    /// <summary>Only for an <c>Http</c> or <c>HttpWebhook</c> action (ignoring case): <c>literal</c> (a URL with no <c>@</c>), <c>variable</c> (only <c>parameters(...)</c> expressions) or <c>expression</c> (anything else, a missing URL included); else null. The URL itself is not kept.</summary>
    public string? Endpoint { get; init; }

    /// <summary>The lower-case host of a <c>literal</c> endpoint that is an absolute <c>http</c> or <c>https</c> URL, else null.</summary>
    public string? Host { get; init; }

    /// <summary><c>inputs.host.connectionName</c> (a key of the flow's <c>connectionReferences</c>) when it is a string, else the key a classic step names in <c>inputs.host.connection.name</c>, else null.</summary>
    public string? ConnectionName { get; init; }

    /// <summary>The 1-based line of the action's name in the flow's JSON.</summary>
    public int? Line { get; init; }

    /// <summary>The branch of its container the action sits in: null for <c>actions</c>, <c>else</c>, <c>default</c>, or <c>case:</c> and the case's name; <c>runAfter</c> names a sibling in the same branch.</summary>
    internal string? Branch { get; init; }

    /// <summary>Resolved lower-case connector id from <c>apiId</c> or matching flow <c>connectionReferences</c>, null when unresolved or non-connector step.</summary>
    internal string? ResolvedConnector { get; init; }
}

/// <summary>The string <c>defaultValue</c> of a flow parameter bound to the environment variable <paramref name="SchemaName"/>, as written in the flow.</summary>
public sealed record EnvironmentVariableDefault(string SchemaName, string Value)
{
    /// <summary>The 1-based line of the parameter's name in the flow's JSON.</summary>
    public int? Line { get; init; }
}

/// <summary>The parts of a cloud flow's clientdata JSON that the analyzer rules need. <c>ActionCount</c> counts every action under <c>definition.actions</c>, containers and the actions in all their branches included, not the trigger. <c>Depth</c> is the number of containers around the deepest action (0 for a top-level action).</summary>
public sealed partial record FlowDefinition(
    IReadOnlyList<FlowConnectionReference> ConnectionReferences,
    IReadOnlyList<string> EnvironmentVariables,
    IReadOnlyList<string> ChildFlowIds,
    IReadOnlyList<StringLiteral> StringLiterals,
    IReadOnlyList<FlowTrigger> Triggers,
    int ActionCount,
    int Depth,
    IReadOnlyList<NestedLoop> NestedLoops)
{
    /// <summary>Every action of the Microsoft Dataverse connector (its host resolves to <c>shared_commondataserviceforapps</c> by <c>apiId</c>, <c>connectionName</c> or a classic <c>connection.name</c>, as inventory reads it), at any depth, in walk order.</summary>
    public IReadOnlyList<DataverseAction> DataverseActions { get; init; } = [];

    /// <summary>Every action under <c>definition.actions</c>, at any depth, in walk order: an action, then its own <c>actions</c>, its <c>else</c>, its <c>default</c> and each of its <c>cases</c>.</summary>
    public IReadOnlyList<FlowAction> Actions { get; init; } = [];

    /// <summary>The string default of each parameter under <c>definition.parameters</c> bound to an environment variable, in key order.</summary>
    public IReadOnlyList<EnvironmentVariableDefault> EnvironmentVariableDefaults { get; init; } = [];

    /// <summary>Validation error when the category-5 JSON lacks a valid <c>properties.definition</c> envelope, <c>triggers</c>/<c>actions</c> map, or <c>connectionReferences</c> object.</summary>
    internal string? EnvelopeError { get; init; }

    private const string DataverseConnector = "shared_commondataserviceforapps";
    private const string EndpointLiteral = "literal";
    private const string EndpointVariable = "variable";
    private const string EndpointExpression = "expression";

    private static readonly string[] SkippedParameters = ["$connections", "$authentication"];

    [GeneratedRegex(@"\(([^()\s]+)\)\s*$")]
    private static partial Regex LabelSuffix();

    // The forms a flow parameter, and so an environment variable, takes in a string.
    [GeneratedRegex(@"@parameters\('[^']*'\)|@\{parameters\('[^']*'\)\}", RegexOptions.NonBacktracking)]
    private static partial Regex ParameterReference();

    [GeneratedRegex(@"^item/(.+)@odata\.bind$")]
    private static partial Regex BindKey();

    // A classic ApiConnection's connection: @parameters('$connections')['<key>']['connectionId'], also inside @{...}.
    [GeneratedRegex(@"^@\{?\s*parameters\(\s*'\$connections'\s*\)\s*\[\s*'([^']+)'\s*\]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ConnectionsKey();

    // inputs.host.connectionName, else the key a classic ApiConnection names in inputs.host.connection.name (a literal one as is); null when neither is readable.
    private static string? ConnectionName(JsonElement? host) =>
        Str(Get(host, "connectionName"))
        ?? (Str(Get(Get(host, "connection"), "name")) is not { } name ? null
            : !name.StartsWith('@') ? name
            : ConnectionsKey().Match(name) is { Success: true } m ? m.Groups[1].Value
            : null);

    /// <summary>The environment variable schema name a flow parameter stands for: <c>metadata.schemaName</c>, else the <c>(schema)</c> suffix of its label. Null for <c>$connections</c>, <c>$authentication</c> and parameters that are no environment variable.</summary>
    internal static string? EnvironmentVariableSchema(string parameterName, string? metadataSchemaName)
    {
        if (SkippedParameters.Contains(parameterName))
        {
            return null;
        }

        var schema = metadataSchemaName;
        if (string.IsNullOrEmpty(schema) && LabelSuffix().Match(parameterName) is { Success: true } m)
        {
            schema = m.Groups[1].Value;
        }

        return string.IsNullOrEmpty(schema) ? null : schema;
    }

    /// <exception cref="InvalidDataException">The text is not a JSON object.</exception>
    public static FlowDefinition Parse(string clientDataJson)
    {
        try
        {
            // Parse takes raw strings, so a BOM that a stream reader would have removed can still be present.
            var json = clientDataJson.TrimStart('\uFEFF');
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 256, AllowDuplicateProperties = false });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("Flow definition JSON is not an object.");
            }

            var lines = PropertyLines(json);
            int? LineOf(ulong path) => lines.TryGetValue(path, out var line) ? line : null;

            var connections = new List<FlowConnectionReference>();
            var envVars = new List<string>();
            var children = new List<string>();
            var literals = new List<StringLiteral>();
            var triggers = new List<FlowTrigger>();
            var actionCount = 0;
            var maxDepth = 0;
            var nestedLoops = new List<NestedLoop>();
            var dataverse = new List<DataverseAction>();
            var envDefaults = new List<EnvironmentVariableDefault>();
            var all = new List<FlowAction>();

            if (Get(doc.RootElement, "properties") is not { ValueKind: JsonValueKind.Object } props)
            {
                return new FlowDefinition(connections, envVars, children, literals, [], 0, 0, [])
                {
                    EnvelopeError = "Flow definition JSON has no 'properties' object.",
                };
            }

            string? envelopeError = null;
            if (props.TryGetProperty("connectionReferences", out var refsEl))
            {
                if (refsEl.ValueKind == JsonValueKind.Object)
                {
                    foreach (var r in refsEl.EnumerateObject())
                    {
                        connections.Add(new FlowConnectionReference(
                            r.Name,
                            Str(Get(Get(r.Value, "connection"), "connectionReferenceLogicalName")),
                            Str(Get(Get(r.Value, "api"), "name"))));
                    }
                }
                else
                {
                    envelopeError ??= "Flow definition JSON has 'connectionReferences' that is not an object.";
                }
            }

            if (props.TryGetProperty("definition", out var defEl) && defEl.ValueKind == JsonValueKind.Object)
            {
                if (Get(defEl, "parameters") is { ValueKind: JsonValueKind.Object } parameters)
                {
                    foreach (var p in parameters.EnumerateObject())
                    {
                        if (EnvironmentVariableSchema(p.Name, Str(Get(Get(p.Value, "metadata"), "schemaName"))) is { } schema)
                        {
                            envVars.Add(schema);
                            if (Str(Get(p.Value, "defaultValue")) is { } value)
                            {
                                envDefaults.Add(new EnvironmentVariableDefault(schema, value) { Line = LineOf(Key(DefinitionKey, "parameters", p.Name)) });
                            }
                        }
                    }
                }

                if (defEl.TryGetProperty("triggers", out var trEl))
                {
                    if (trEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var t in trEl.EnumerateObject())
                        {
                            if (t.Value.ValueKind != JsonValueKind.Object)
                            {
                                envelopeError ??= $"Flow trigger '{t.Name}' is not an object.";
                                continue;
                            }

                            var inputs = Get(t.Value, "inputs");
                            var triggerParams = Get(inputs, "parameters");
                            var type = Str(Get(t.Value, "type"));
                            if (string.IsNullOrWhiteSpace(type))
                            {
                                envelopeError ??= $"Flow trigger '{t.Name}' has no 'type' string.";
                            }

                            var recurrence = Get(t.Value, "recurrence");
                            triggers.Add(new FlowTrigger(
                                t.Name,
                                Str(Get(Get(inputs, "host"), "operationId")),
                                Int(Get(triggerParams, "subscriptionRequest/message")),
                                Str(Get(triggerParams, "subscriptionRequest/entityname")),
                                Str(Get(triggerParams, "subscriptionRequest/filteringattributes")))
                            {
                                Type = type,
                                Frequency = string.Equals(type, "Recurrence", StringComparison.OrdinalIgnoreCase) ? Str(Get(recurrence, "frequency")) : null,
                                Interval = Int(Get(recurrence, "interval")),
                                Kind = Str(Get(t.Value, "kind")),
                                ApiId = Str(Get(Get(inputs, "host"), "apiId")),
                                ConnectionName = ConnectionName(Get(inputs, "host")),
                                Line = LineOf(Key(DefinitionKey, "triggers", t.Name)),
                            });
                        }
                    }
                    else
                    {
                        envelopeError ??= "Flow definition JSON has 'definition.triggers' that is not an object.";
                    }
                }

                if (defEl.TryGetProperty("actions", out var acEl))
                {
                    if (acEl.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var a in acEl.EnumerateObject())
                        {
                            if (a.Value.ValueKind != JsonValueKind.Object)
                            {
                                envelopeError ??= $"Flow action '{a.Name}' is not an object.";
                            }
                        }
                    }
                    else
                    {
                        envelopeError ??= "Flow definition JSON has 'definition.actions' that is not an object.";
                    }
                }

                WalkActions(defEl, DefinitionKey, null, lines, 0, null, connections, ref actionCount, ref maxDepth, nestedLoops, dataverse, children, all, ref envelopeError);
                WalkDefinitionLiterals(defEl, literals);
            }
            else
            {
                envelopeError ??= "Flow definition JSON has no 'properties.definition' object.";
            }

            return new FlowDefinition(connections, envVars, children.Distinct(StringComparer.OrdinalIgnoreCase).ToList(), literals, triggers, actionCount, maxDepth, nestedLoops)
            {
                DataverseActions = dataverse,
                EnvironmentVariableDefaults = envDefaults,
                Actions = all,
                EnvelopeError = envelopeError,
            };
        }
        // InvalidOperationException: GetString on a string with a lone surrogate.
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new InvalidDataException("Flow definition is not valid JSON: " + ex.Message, ex);
        }
    }

    internal static string NormalizeChildId(string id)
    {
        var trimmed = id.Trim();
        if (Guid.TryParse(trimmed, out var guid))
        {
            return guid.ToString("D");
        }

        if (trimmed.Length >= 2)
        {
            if (trimmed[0] == '{' && trimmed[^1] == '}')
            {
                var inner = trimmed[1..^1].Trim();
                if (Guid.TryParseExact(inner, "N", out guid) || Guid.TryParseExact(inner, "D", out guid))
                {
                    return guid.ToString("D");
                }

                return inner.IndexOfAny(['{', '}', '(', ')']) < 0
                    ? inner.ToLowerInvariant()
                    : trimmed.ToLowerInvariant();
            }

            if (trimmed[0] == '(' && trimmed[^1] == ')')
            {
                var inner = trimmed[1..^1].Trim();
                if (Guid.TryParseExact(inner, "N", out guid) || Guid.TryParseExact(inner, "D", out guid))
                {
                    return guid.ToString("D");
                }
            }
        }

        return trimmed.ToLowerInvariant();
    }

    internal static string? WorkflowKey(string? id, string? schemaName)
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            var normalized = NormalizeChildId(id);
            return normalized.Length > 0 ? normalized : null;
        }

        if (!string.IsNullOrWhiteSpace(schemaName))
        {
            var normalized = NormalizeChildId(schemaName);
            return normalized.Length > 0 ? normalized : null;
        }

        return null;
    }

    /// <summary>Counts and records the actions under <paramref name="holder"/>'s <c>actions</c> object, at <paramref name="depth"/>, and everything nested in them. Non-object <c>actions</c>, action entries, <c>else</c>, <c>default</c>, <c>cases</c>, or case entries record <paramref name="envelopeError"/> while keeping traversal non-throwing.</summary>
    private static void WalkActions(JsonElement? holder, ulong holderKey, string? branch, Dictionary<ulong, int> lines, int depth, string? enclosingLoop, IReadOnlyList<FlowConnectionReference> connections, ref int count, ref int maxDepth, List<NestedLoop> nested, List<DataverseAction> dataverse, List<string> children, List<FlowAction> all, ref string? envelopeError)
    {
        if (holder is not { ValueKind: JsonValueKind.Object } h || !h.TryGetProperty("actions", out var actionsEl))
        {
            return;
        }

        if (actionsEl.ValueKind != JsonValueKind.Object)
        {
            envelopeError ??= "Flow container has 'actions' that is not an object.";
            return;
        }

        foreach (var a in actionsEl.EnumerateObject())
        {
            count++;
            var path = Key(holderKey, "actions", a.Name);
            maxDepth = Math.Max(maxDepth, depth);
            if (a.Value.ValueKind != JsonValueKind.Object)
            {
                envelopeError ??= $"Flow action '{a.Name}' is not an object.";
            }

            var actionType = Str(Get(a.Value, "type"));
            if (a.Value.ValueKind == JsonValueKind.Object)
            {
                if (string.IsNullOrWhiteSpace(actionType))
                {
                    envelopeError ??= $"Flow action '{a.Name}' has no 'type' string.";
                }
                else if ((actionType.Equals("Scope", StringComparison.OrdinalIgnoreCase)
                        || actionType.Equals("Foreach", StringComparison.OrdinalIgnoreCase)
                        || actionType.Equals("Until", StringComparison.OrdinalIgnoreCase)
                        || actionType.Equals("If", StringComparison.OrdinalIgnoreCase))
                    && !a.Value.TryGetProperty("actions", out _))
                {
                    envelopeError ??= $"Flow {actionType} action '{a.Name}' has no 'actions' object.";
                }
                else if (actionType.Equals("Switch", StringComparison.OrdinalIgnoreCase) && !a.Value.TryGetProperty("cases", out _))
                {
                    envelopeError ??= $"Flow Switch action '{a.Name}' has no 'cases' object.";
                }
            }
            var isLoop = actionType is { } type
                && (type.Equals("Foreach", StringComparison.OrdinalIgnoreCase) || type.Equals("Until", StringComparison.OrdinalIgnoreCase));
            if (isLoop && enclosingLoop is not null)
            {
                nested.Add(new NestedLoop(enclosingLoop, a.Name) { Line = lines.TryGetValue(path, out var loopLine) ? loopLine : null });
            }

            var inputs = Get(a.Value, "inputs");
            var host = Get(inputs, "host");
            var apiId = Str(Get(host, "apiId"));
            var connectionName = ConnectionName(host);
            if ((actionType is null || actionType.Equals("Workflow", StringComparison.OrdinalIgnoreCase))
                && Str(Get(host, "workflowReferenceName")) is { } childRef
                && !string.IsNullOrWhiteSpace(childRef))
            {
                children.Add(NormalizeChildId(childRef));
            }
            var resolved = InventoryReport.ResolveHostConnector(actionType, apiId, connectionName, connections, out _);
            var secure = Get(Get(Get(a.Value, "runtimeConfiguration"), "secureData"), "properties");
            var index = all.Count;
            var endpoint = EndpointKind(actionType, inputs, out var endpointHost);
            all.Add(new FlowAction(
                a.Name,
                actionType,
                apiId,
                Str(Get(host, "operationId")),
                RunAfter(Get(a.Value, "runAfter")),
                string.Equals(actionType, "Terminate", StringComparison.OrdinalIgnoreCase) ? Str(Get(inputs, "runStatus")) : null,
                Str(Get(Get(Get(a.Value, "runtimeConfiguration"), "staticResult"), "staticResultOptions")) == "Enabled",
                Str(Get(Get(a.Value, "limit"), "timeout")),
                depth,
                0)
            {
                SecureInputs = Secures(secure, "inputs"),
                SecureOutputs = Secures(secure, "outputs"),
                Authentication = HasAuthentication(inputs) || HasAuthentication(Get(inputs, "subscribe")) || HasAuthentication(Get(inputs, "unsubscribe")),
                UnboundAction = Literal(Get(Get(inputs, "parameters"), "actionName")),
                Endpoint = endpoint,
                Host = endpointHost,
                ConnectionName = connectionName,
                Line = lines.TryGetValue(path, out var line) ? line : null,
                Branch = branch,
                ResolvedConnector = resolved,
            });

            var added = all[index];
            if (resolved == DataverseConnector)
            {
                var parameters = Get(inputs, "parameters");
                dataverse.Add(new DataverseAction(
                    a.Name,
                    Literal(Get(parameters, "entityName")),
                    Literal(Get(parameters, "$expand")),
                    parameters is { ValueKind: JsonValueKind.Object } p
                        ? [.. p.EnumerateObject().Select(x => BindKey().Match(x.Name)).Where(m => m.Success).Select(m => m.Groups[1].Value)]
                        : [])
                { Line = added.Line, OperationId = added.OperationId });
            }

            // Whatever the action's type, these hold the next level: its own actions, a Condition's else, a Switch's default and cases.
            var loop = isLoop ? a.Name : enclosingLoop;
            WalkActions(a.Value, path, null, lines, depth + 1, loop, connections, ref count, ref maxDepth, nested, dataverse, children, all, ref envelopeError);

            if (a.Value.ValueKind == JsonValueKind.Object)
            {
                if (a.Value.TryGetProperty("else", out var elseEl))
                {
                    if (elseEl.ValueKind != JsonValueKind.Object)
                    {
                        envelopeError ??= $"Flow action '{a.Name}' has 'else' that is not an object.";
                    }
                    else if (!elseEl.TryGetProperty("actions", out _))
                    {
                        envelopeError ??= $"Flow action '{a.Name}' has 'else' with no 'actions' object.";
                    }
                    else
                    {
                        WalkActions(elseEl, Key(path, "else"), "else", lines, depth + 1, loop, connections, ref count, ref maxDepth, nested, dataverse, children, all, ref envelopeError);
                    }
                }

                if (a.Value.TryGetProperty("default", out var defaultEl))
                {
                    if (defaultEl.ValueKind != JsonValueKind.Object)
                    {
                        envelopeError ??= $"Flow action '{a.Name}' has 'default' that is not an object.";
                    }
                    else if (!defaultEl.TryGetProperty("actions", out _))
                    {
                        envelopeError ??= $"Flow action '{a.Name}' has 'default' with no 'actions' object.";
                    }
                    else
                    {
                        WalkActions(defaultEl, Key(path, "default"), "default", lines, depth + 1, loop, connections, ref count, ref maxDepth, nested, dataverse, children, all, ref envelopeError);
                    }
                }

                if (a.Value.TryGetProperty("cases", out var casesEl))
                {
                    if (casesEl.ValueKind != JsonValueKind.Object)
                    {
                        envelopeError ??= $"Flow action '{a.Name}' has 'cases' that is not an object.";
                    }
                    else
                    {
                        string? bestCaseName = null;
                        string? bestCaseError = null;
                        foreach (var c in casesEl.EnumerateObject())
                        {
                            string? caseErr = null;
                            if (c.Value.ValueKind != JsonValueKind.Object)
                            {
                                caseErr = $"Flow action '{a.Name}' has case '{c.Name}' that is not an object.";
                            }
                            else if (!c.Value.TryGetProperty("actions", out _))
                            {
                                caseErr = $"Flow action '{a.Name}' has case '{c.Name}' with no 'actions' object.";
                            }
                            else
                            {
                                WalkActions(c.Value, Key(path, "cases", c.Name), "case:" + c.Name, lines, depth + 1, loop, connections, ref count, ref maxDepth, nested, dataverse, children, all, ref caseErr);
                            }

                            if (caseErr is not null && (bestCaseName is null || string.CompareOrdinal(c.Name, bestCaseName) < 0))
                            {
                                bestCaseName = c.Name;
                                bestCaseError = caseErr;
                            }
                        }

                        envelopeError ??= bestCaseError;
                    }
                }
            }

            if (all.Count - index - 1 is > 0 and var descendants)
            {
                all[index] = all[index] with { Descendants = descendants };
            }
        }
    }

    /// <summary>The endpoint kind of an <c>Http</c> or <c>HttpWebhook</c> action, and the host of a literal http(s) URL; null for any other type.</summary>
    private static string? EndpointKind(string? type, JsonElement? inputs, out string? host)
    {
        host = null;
        var webhook = string.Equals(type, "HttpWebhook", StringComparison.OrdinalIgnoreCase);
        if (!webhook && !string.Equals(type, "Http", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (Str(Get(webhook ? Get(inputs, "subscribe") : inputs, "uri")) is not { } uri)
        {
            return EndpointExpression;
        }

        if (!uri.Contains('@'))
        {
            // A relative URL parses as a file URI on Linux, so the scheme is checked.
            host = Uri.TryCreate(uri, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps) ? u.Host.ToLowerInvariant() : null;
            return EndpointLiteral;
        }

        return ParameterReference().Replace(uri, "").Contains('@') ? EndpointExpression : EndpointVariable;
    }

    private static void WalkDefinitionLiterals(JsonElement defEl, List<StringLiteral> literals)
    {
        foreach (var p in defEl.EnumerateObject())
        {
            if (p.Name == "$schema")
            {
                continue;
            }

            if (p.Name == "parameters" && p.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var param in p.Value.EnumerateObject())
                {
                    if (param.Value.ValueKind == JsonValueKind.Object)
                    {
                        foreach (var prop in param.Value.EnumerateObject())
                        {
                            if (prop.Name is "metadata" or "operationMetadataId")
                            {
                                continue;
                            }

                            WalkRawLiterals(prop.Value, inParameters: true, literals);
                        }
                    }
                    else
                    {
                        WalkRawLiterals(param.Value, inParameters: true, literals);
                    }
                }
            }
            else if (p.Name == "triggers" && p.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var t in p.Value.EnumerateObject())
                {
                    WalkActionOrTriggerLiterals(t.Value, isAction: false, literals);
                }
            }
            else if (p.Name == "actions")
            {
                WalkActionBlockLiterals(p.Value, literals);
            }
            else
            {
                WalkRawLiterals(p.Value, inParameters: false, literals);
            }
        }
    }

    private static void WalkActionBlockLiterals(JsonElement actionsEl, List<StringLiteral> literals)
    {
        if (actionsEl.ValueKind != JsonValueKind.Object)
        {
            WalkRawLiterals(actionsEl, inParameters: false, literals);
            return;
        }

        foreach (var a in actionsEl.EnumerateObject())
        {
            WalkActionOrTriggerLiterals(a.Value, isAction: true, literals);
        }
    }

    private static void WalkActionOrTriggerLiterals(JsonElement obj, bool isAction, List<StringLiteral> literals)
    {
        if (obj.ValueKind != JsonValueKind.Object)
        {
            WalkRawLiterals(obj, inParameters: false, literals);
            return;
        }

        foreach (var p in obj.EnumerateObject())
        {
            if (p.Name is "metadata" or "operationMetadataId")
            {
                continue;
            }

            if (isAction && p.Name == "actions")
            {
                WalkActionBlockLiterals(p.Value, literals);
            }
            else if (isAction && p.Name is "else" or "default" && p.Value.ValueKind == JsonValueKind.Object)
            {
                WalkBranchHolderLiterals(p.Value, literals);
            }
            else if (isAction && p.Name == "cases" && p.Value.ValueKind == JsonValueKind.Object)
            {
                foreach (var c in p.Value.EnumerateObject())
                {
                    if (c.Value.ValueKind == JsonValueKind.Object)
                    {
                        WalkBranchHolderLiterals(c.Value, literals);
                    }
                    else
                    {
                        WalkRawLiterals(c.Value, inParameters: false, literals);
                    }
                }
            }
            else
            {
                WalkRawLiterals(p.Value, inParameters: false, literals);
            }
        }
    }

    private static void WalkBranchHolderLiterals(JsonElement holder, List<StringLiteral> literals)
    {
        foreach (var p in holder.EnumerateObject())
        {
            if (p.Name == "actions")
            {
                WalkActionBlockLiterals(p.Value, literals);
            }
            else
            {
                WalkRawLiterals(p.Value, inParameters: false, literals);
            }
        }
    }

    private static void WalkRawLiterals(JsonElement e, bool inParameters, List<StringLiteral> literals)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    WalkRawLiterals(p.Value, inParameters, literals);
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    WalkRawLiterals(item, inParameters, literals);
                }

                break;
            case JsonValueKind.String:
                literals.Add(new StringLiteral(inParameters, e.GetString()!));
                break;
        }
    }

    private const ulong RootKey = 14695981039346656037; // the FNV-1a offset basis
    private const ulong Prime = 1099511628211;

    private static readonly ulong DefinitionKey = Key(RootKey, "properties", "definition");

    // The key of a property path: FNV-1a over each name's characters, each name ended by a value no UTF-16 character takes, chained from the parent's key.
    // shortcut: a 64-bit hash, not the path, so a large flow builds no path strings; two paths that collide only swap a line number. Keep the path if a line ever decides anything.
    private static ulong Key(ulong parent, params string[] names)
    {
        foreach (var name in names)
        {
            foreach (var c in name)
            {
                parent = (parent ^ c) * Prime;
            }

            parent = (parent ^ 0x10000) * Prime;
        }

        return parent;
    }

    /// <summary>
    /// The 1-based line of each property name whose object is the value of an <c>actions</c>, <c>triggers</c> or <c>parameters</c> property, by the key of its path:
    /// the UTF-8 offset of each name token, mapped through the sorted offsets of the newlines. Only those names, so a large flow keeps few entries.
    /// </summary>
    private static Dictionary<ulong, int> PropertyLines(string json)
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var newlines = new List<int>();
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n')
            {
                newlines.Add(i);
            }
        }

        var lines = new Dictionary<ulong, int>();
        var stack = new List<Container>();
        string? name = null;
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 256 });
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName:
                    name = reader.GetString()!;
                    if (stack.Count > 0 && stack[^1] is { Index: < 0, Holds: true } holder)
                    {
                        lines[Key(holder.Key, name)] = Line(newlines, reader.TokenStartIndex);
                    }

                    break;
                case JsonTokenType.StartObject or JsonTokenType.StartArray:
                    var index = reader.TokenType == JsonTokenType.StartArray ? 0 : -1;
                    if (stack.Count == 0)
                    {
                        stack.Add(new Container(RootKey, false, index));
                    }
                    else if (stack[^1].Index < 0)
                    {
                        stack.Add(new Container(Key(stack[^1].Key, name!), name is "actions" or "triggers" or "parameters", index));
                    }
                    else
                    {
                        stack.Add(new Container(Key(stack[^1].Key, NextIndex(stack).ToString(System.Globalization.CultureInfo.InvariantCulture)), false, index));
                    }

                    break;
                case JsonTokenType.EndObject or JsonTokenType.EndArray:
                    stack.RemoveAt(stack.Count - 1);
                    break;
                default:
                    if (stack.Count > 0 && stack[^1].Index >= 0)
                    {
                        NextIndex(stack);
                    }

                    break;
            }
        }

        return lines;
    }

    // An open object (Index -1) or array (Index: its next item) whose path has the key Key; Holds when it is the value of an actions, triggers or parameters property.
    private sealed record Container(ulong Key, bool Holds, int Index);

    // The index of the array item just read, which then moves on.
    private static int NextIndex(List<Container> stack)
    {
        var top = stack[^1];
        stack[^1] = top with { Index = top.Index + 1 };
        return top.Index;
    }

    // The 1-based line of a UTF-8 offset: one more than the count of newlines before it.
    private static int Line(List<int> newlines, long offset)
    {
        var i = newlines.BinarySearch((int)offset);
        return (i < 0 ? ~i : i) + 1;
    }

    private static JsonElement? Get(JsonElement? e, string name) =>
        e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) ? v : null;

    private static int? Int(JsonElement? e) => e switch
    {
        { ValueKind: JsonValueKind.Number } n when n.TryGetInt32(out var i) => i,
        { ValueKind: JsonValueKind.String } s when int.TryParse(s.GetString(), out var i) => i,
        _ => null,
    };

    private static IReadOnlyList<FlowRunAfter> RunAfter(JsonElement? e) =>
        e is { ValueKind: JsonValueKind.Object } o
            ? [.. o.EnumerateObject().Select(p => new FlowRunAfter(
                p.Name,
                p.Value.ValueKind == JsonValueKind.Array ? [.. p.Value.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!)] : []))]
            : [];

    private static bool Secures(JsonElement? properties, string name) =>
        properties is { ValueKind: JsonValueKind.Array } a && a.EnumerateArray().Any(x => x.ValueKind == JsonValueKind.String && string.Equals(x.GetString(), name, StringComparison.OrdinalIgnoreCase));

    private static bool HasAuthentication(JsonElement? e) => Get(e, "authentication") is { ValueKind: JsonValueKind.Object or JsonValueKind.String };

    private static string? Str(JsonElement? e) => e is { ValueKind: JsonValueKind.String } s ? s.GetString() : null;

    // An `@` starts an expression or an interpolation, whose value isn't known offline.
    private static string? Literal(JsonElement? e) => Str(e) is { } v && !v.Contains('@') ? v : null;
}