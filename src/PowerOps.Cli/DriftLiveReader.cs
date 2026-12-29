using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using PowerOps.Core.Deploy;
using PowerOps.Core.Drift;

namespace PowerOps.Cli;

/// <summary>Reads one solution in one live environment: <c>pac org who</c> for the name and URL, <c>az</c> for a token, then the Web API for reads 2 to 11 (reads 8 to 11 only for <c>drift</c>, not for a deploy target), and for the <c>bot</c> read of <c>deploy apply</c>. Nothing here formats a <see cref="PacResult"/> or puts the token, the URL or the <c>--env</c> value in a message.</summary>
internal sealed class DriftLiveReader(
    Func<IReadOnlyList<string>, TimeSpan, PacResult> pac,
    Func<IReadOnlyList<string>, TimeSpan, PacResult> az,
    Func<Uri, string, TimeSpan, WebResult> web)
{
    private const int MaxLayerReads = 50;
    private const int OtherSolutionsBatch = 50;
    private const int BotBatch = 50;
    private const long MaxBody = 16 * 1024 * 1024;
    private const string SignInHint = "Sign in with az login, and check that the account can read that environment.";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    internal static string AzExecutable(bool windows) => windows ? "az.cmd" : "az";

    public Snapshot Read(string solution, string env)
    {
        var (name, url, _) = Who(env);
        return ReadSolution(name, url, Token(url), solution, drift: true).Snapshot;
    }

    internal static void CheckTargetId(string target, Guid id)
    {
        if (id == Guid.Empty || (Guid.TryParse(target, out var requested) && id != requested))
        {
            throw new DriftReadException("the target environment id is empty or differs from the requested id.");
        }
    }

    /// <summary>Reads a deploy target: one <c>pac org who</c> and one token, then every solution in full, A03 managed table identity maps, and each dependency by its <c>solution</c> row only (version, or null when not installed).</summary>
    public DeployTarget ReadTarget(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies) =>
        ReadTarget(target, solutions, dependencies, enableTableMapping: false);

    // Production mapping stays disabled until independently labelled full and segmented captures
    // qualify the live join (maintainers/plans/a03-managed-table-deletions/plan.md).
    internal DeployTarget ReadTarget(string target, IReadOnlyList<string> solutions, IReadOnlyList<string> dependencies, bool enableTableMapping)
    {
        var (name, url, idText) = Who(target);
        if (!Guid.TryParse(idText, out var id))
        {
            throw new DriftReadException("`pac org who` printed no environment id powerops can read.");
        }

        CheckTargetId(target, id);
        var token = Token(url);
        var readSolutions = solutions.Select(s => ReadSolution(name, url, token, s, drift: false)).ToList();
        var snapshots = readSolutions.Select(r => r.Snapshot).ToList();
        var versions = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var d in dependencies)
        {
            versions[d] = Read(url, token, "solution", "solutions", DriftQueries.Solution(d), DriftParsers.Solution)?.Version;
        }

        var tableMaps = new List<DeployTableMap>();
        if (enableTableMapping)
        {
            foreach (var (snap, solId) in readSolutions)
            {
                if (solId is not { } sid || snap.Managed != true || !snap.Installed)
                {
                    continue;
                }

                var tableIds = snap.Components.Where(c => c.Type == 1).Select(c => c.Id).Distinct().ToList();
                if (tableIds.Count == 0)
                {
                    continue;
                }

                var membership = web(new Uri($"{url}/api/data/v9.2/solutioncomponents?fetchXml={Uri.EscapeDataString(DriftQueries.TableMemberships(sid))}"), token, Timeout);
                var metadataBatches = new List<WebResult>();
                foreach (var batch in tableIds.Chunk(25))
                {
                    var filter = string.Join(" or ", batch.Select(tid => $"MetadataId eq {tid:D}"));
                    metadataBatches.Add(web(new Uri($"{url}/api/data/v9.2/EntityDefinitions?$select=MetadataId,LogicalName,SchemaName&$filter={Uri.EscapeDataString(filter)}"), token, Timeout));
                }

                if (ProjectTables(id, sid, snap, membership, metadataBatches) is { } map)
                {
                    tableMaps.Add(map);
                }
            }
        }

        return new DeployTarget(name, id, snapshots, versions) { TableMaps = tableMaps };
    }

    // Project bounded responses from the same target read. The join is exercised with
    // labelled offline responses only until full and segmented membership captures qualify it.
    // Never retry, follow a continuation, or copy service messages into a deployment plan.
    internal static DeployTableMap? ProjectTables(Guid target, Guid solutionId, Snapshot snap, WebResult membership, WebResult metadata) =>
        ProjectTables(target, solutionId, snap, membership, [metadata]);

    internal static DeployTableMap? ProjectTables(Guid target, Guid solutionId, Snapshot snap, WebResult membership, IReadOnlyList<WebResult> metadataBatches)
    {
        static JsonElement.ArrayEnumerator Rows(WebResult read)
        {
            if (read.Status != 200 || read.TimedOut || read.Failure is not null || Encoding.UTF8.GetByteCount(read.Body) > MaxBody)
            {
                throw new InvalidDataException();
            }

            using var doc = JsonDocument.Parse(read.Body, new JsonDocumentOptions { AllowDuplicateProperties = false });
            var root = doc.RootElement;
            if (root.TryGetProperty("@odata.nextLink", out _) || root.TryGetProperty("error", out _)
                || (root.TryGetProperty("@Microsoft.Dynamics.CRM.morerecords", out var more) && more.ValueKind != JsonValueKind.False))
            {
                throw new InvalidDataException();
            }

            return root.GetProperty("value").Clone().EnumerateArray();
        }

        static Guid ReadSolutionId(JsonElement row)
        {
            // Dataverse Web API returns _solutionid_value for lookup columns; reject contradictory pairs.
            var hasLookup = row.TryGetProperty("_solutionid_value", out var lookup);
            var hasAlias = row.TryGetProperty("solutionid", out var alias);
            if (hasLookup && hasAlias)
            {
                var a = lookup.GetGuid();
                var b = alias.GetGuid();
                return a == b ? a : throw new InvalidDataException();
            }

            return hasLookup ? lookup.GetGuid() : row.GetProperty("solutionid").GetGuid();
        }

        try
        {
            if (target == Guid.Empty || solutionId == Guid.Empty || snap.Managed != true || !snap.Installed || metadataBatches.Count == 0)
            {
                return null;
            }

            var ids = snap.Components.Where(c => c.Type == 1).Select(c => c.Id).ToHashSet();
            var names = new Dictionary<Guid, (string Logical, string Schema)>();
            foreach (var metadata in metadataBatches)
            {
                foreach (var row in Rows(metadata))
                {
                    var id = row.GetProperty("MetadataId").GetGuid();
                    var logical = row.GetProperty("LogicalName").GetString();
                    var schema = row.GetProperty("SchemaName").GetString();
                    if (ids.Contains(id))
                    {
                        if (string.IsNullOrWhiteSpace(logical) || string.IsNullOrWhiteSpace(schema) || !names.TryAdd(id, (logical, schema)))
                        {
                            return null;
                        }
                    }
                }
            }

            var tables = new List<DeployTable>();
            foreach (var row in Rows(membership))
            {
                if (ReadSolutionId(row) != solutionId || row.GetProperty("componenttype").GetInt32() != 1)
                {
                    return null;
                }

                var id = row.GetProperty("objectid").GetGuid();
                if (!ids.Remove(id) || !names.TryGetValue(id, out var name))
                {
                    return null;
                }

                // FetchXML omits null-valued properties; treat both omitted and explicit JSON null as root (no parent).
                Guid? parentId = null;
                if (row.TryGetProperty("rootsolutioncomponentid", out var parent) && parent.ValueKind != JsonValueKind.Null)
                {
                    parentId = parent.GetGuid();
                }

                tables.Add(new DeployTable(id, row.GetProperty("solutioncomponentid").GetGuid(),
                    parentId, row.GetProperty("rootcomponentbehavior").GetInt32(),
                    name.Logical, name.Schema));
            }

            return ids.Count == 0
                ? new DeployTableMap(target, snap.Solution, DeployPlan.Sha256Hex(Encoding.UTF8.GetBytes(SnapshotFile.Write(snap))), tables)
                : null;
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or JsonException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    /// <summary>Reads the given agents (<c>bot</c> rows) of the environment a deploy imported into: one <c>pac org who</c>, which must name <paramref name="environmentId"/>, one token, and one read per 50 distinct names. A name that is not a valid read name is never sent; with no valid name nothing is called.</summary>
    /// <exception cref="DriftReadException">The environment is another one, or a call or a read failed.</exception>
    public IReadOnlyList<(string SchemaName, bool PublishedOn)> ReadAgents(string target, Guid environmentId, IReadOnlyList<string> names)
    {
        var valid = names.Where(DriftQueries.IsValidAgentName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (valid.Count == 0)
        {
            return [];
        }

        var (_, url, idText) = Who(target);
        if (!Guid.TryParse(idText, out var id) || id != environmentId)
        {
            throw new DriftReadException("`pac org who` named another environment than the one imported into.");
        }

        var token = Token(url);
        return [.. valid.Chunk(BotBatch).SelectMany(batch => Read(url, token, "bot", "bots", DriftQueries.Bots(batch), DriftParsers.Bots))];
    }

    private (Snapshot Snapshot, Guid? SolutionId) ReadSolution(string name, string url, string token, string solution, bool drift)
    {
        var found = Read(url, token, "solution", "solutions", DriftQueries.Solution(solution), DriftParsers.Solution);
        if (found is not { } sol)
        {
            return (new Snapshot(name, solution, false, null, null, true, [], [], [], []), null);
        }

        var components = Read(url, token, "solutioncomponent", "solutioncomponents", DriftQueries.Components(sol.Id), DriftParsers.Components);
        var flows = Read(url, token, "workflow", "workflows", DriftQueries.Flows(sol.Id), DriftParsers.Flows);
        var variables = Read(url, token, "environmentvariabledefinition", "environmentvariabledefinitions", DriftQueries.Variables(sol.Id), DriftParsers.Variables);
        var references = Read(url, token, "connectionreference", "connectionreferences", DriftQueries.References(sol.Id), DriftParsers.References);

        // Read 8 costs one read per 50 distinct component ids, and none for no components; read 3's one page of at most 5,000 rows holds it to 100.
        // It matches on id alone, so a row of another type is a different component and is dropped.
        var alsoIn = drift
            ? [.. components.Select(c => c.Id).Distinct().Chunk(OtherSolutionsBatch).SelectMany(ids =>
                Read(url, token, "solutioncomponent (other solutions)", "solutioncomponents", DriftQueries.OtherSolutions(sol.Id, ids), DriftParsers.OtherSolutions))
                .Where(a => components.Contains((a.Type, a.Id)))]
            : (IReadOnlyList<SnapshotAlsoIn>?)null;

        // Types of 10000 and above are per environment: read 9 names them, unless every such component is a connection reference (named by read 6).
        // Read 10 and 11 run only when a component is named bot or botcomponent; a name read from the tenant is only compared, never put into a query.
        var referenceIds = references.Select(r => r.Id).ToHashSet();
        var definitions = drift && components.Any(c => c.Type >= 10000 && !referenceIds.Contains(c.Id))
            ? Read(url, token, "solutioncomponentdefinition", "solutioncomponentdefinitions", DriftQueries.Definitions(), DriftParsers.Definitions)
            : new Dictionary<int, string>();
        string? NameOf(int type) => type >= 10000 ? definitions.GetValueOrDefault(type) : null;
        bool Named(string kind) => components.Any(c => string.Equals(NameOf(c.Type), kind, StringComparison.OrdinalIgnoreCase));
        var bots = Named("bot") ? Read(url, token, "bot", "bots", DriftQueries.SolutionBots(sol.Id), DriftParsers.SolutionBots) : [];
        var botComponents = Named("botcomponent") ? Read(url, token, "botcomponent", "botcomponents", DriftQueries.BotComponents(sol.Id), DriftParsers.BotComponents) : [];
        string? SchemaOf(int type, Guid id) => NameOf(type)?.ToLowerInvariant() switch
        {
            "bot" => bots.Where(b => b.Id == id).Select(b => b.SchemaName).FirstOrDefault(),
            "botcomponent" => botComponents.Where(b => b.Id == id).Select(b => b.SchemaName).FirstOrDefault(),
            _ => null,
        };

        // The layer table takes one component per query, so a managed solution costs one read per mapped component.
        var named = components.Select(c => (c.Type, c.Id, Name: referenceIds.Contains(c.Id) ? DriftQueries.ReferenceLayerName : DriftQueries.LayerName(c.Type))).ToList();
        var layersRead = !sol.Managed || named.Count(c => c.Name is not null) <= MaxLayerReads;
        return (SnapshotFile.Sort(new Snapshot(name, solution, true, sol.Version, sol.Managed, layersRead,
            [.. named.Select(c => new SnapshotComponent(c.Type, c.Id,
                sol.Managed && layersRead && c.Name is not null
                    ? Read(url, token, "msdyn_componentlayer", "msdyn_componentlayers", DriftQueries.Layers(c.Id, c.Name), DriftParsers.Layers)
                    : null, NameOf(c.Type), SchemaOf(c.Type, c.Id)))],
            variables, references, flows, alsoIn, drift ? [.. bots.Select(b => new SnapshotAgent(b.SchemaName, b.PublishedOn))] : null)), sol.Id);
    }

    private (string Name, string Url, string? EnvironmentId) Who(string env)
    {
        var who = pac(["org", "who", "--environment", env], Timeout);
        if (!who.Started)
        {
            throw new DriftReadException("pac was not found on PATH. Install pac (dotnet tool install --global Microsoft.PowerApps.CLI.Tool) and add the dotnet tools folder to PATH.");
        }

        if (who.TimedOut)
        {
            throw new DriftReadException("`pac org who` timed out after 30 s.");
        }

        if (who.ExitCode != 0)
        {
            throw new DriftReadException(
                $"`pac org who` failed (exit code {who.ExitCode}). Sign in with pac auth create, and check that the account can read that environment.", who.Stdout + who.Stderr);
        }

        const string Unreadable = "`pac org who` printed no environment name, or an environment URL powerops does not accept.";
        var name = SettingsCommand.Field(who.Stdout, "Friendly Name:") ?? throw new DriftReadException(Unreadable);
        try
        {
            var uri = DriftParsers.EnvironmentUrl(SettingsCommand.Field(who.Stdout, "Org URL:"));
            return DriftParsers.IsDataverseHost(uri)
                ? (name, uri.GetLeftPart(UriPartial.Authority), SettingsCommand.Field(who.Stdout, "Environment ID:"))
                : throw new DriftReadException(
                    "`pac org who` named an environment URL that is not on a documented Dataverse host (*.dynamics.com, *.crm.microsoftdynamics.us, *.crm.appsplatform.us, *.crm.dynamics.cn); no token was requested.", exitCode: 2);
        }
        catch (InvalidDataException)
        {
            throw new DriftReadException(Unreadable);
        }
    }

    // The token is taken out of az's stdout at once; on failure only stderr is kept on the exception. Never print it.
    // On Windows az.cmd runs through cmd.exe, where .NET's quoting is no escape, so the URL is checked again here, next to the call.
    internal string Token(string url)
    {
        try
        {
            DriftParsers.EnvironmentUrl(url);
        }
        catch (InvalidDataException)
        {
            throw new DriftReadException("the environment URL is not an https URL of a host name; no token was requested.", exitCode: 2);
        }

        var result = az(["account", "get-access-token", "--resource", url, "--query", "accessToken", "-o", "tsv"], Timeout);
        if (!result.Started)
        {
            throw new DriftReadException("az was not found on PATH. Install the Azure CLI and sign in with az login.");
        }

        if (result.TimedOut)
        {
            throw new DriftReadException("`az account get-access-token` timed out after 30 s.");
        }

        if (result.ExitCode != 0)
        {
            throw new DriftReadException($"`az account get-access-token` failed (exit code {result.ExitCode}). {SignInHint}", result.Stderr);
        }

        var token = result.Stdout.Trim();
        return token.Length > 0 ? token : throw new DriftReadException("`az account get-access-token` printed no token.");
    }

    // One Web API read, parsed; every other outcome than a readable 200 is a failed read.
    private T Read<T>(string url, string token, string table, string entitySet, string xml, Func<string, T> parser)
    {
        var r = web(new Uri($"{url}/api/data/v9.2/{entitySet}?fetchXml={Uri.EscapeDataString(xml)}"), token, Timeout);
        var read = $"the Web API read of `{table}`";
        if (r.TimedOut)
        {
            throw new DriftReadException($"{read} timed out after 30 s.");
        }

        if (r.Failure is not null)
        {
            throw new DriftReadException($"{read} failed ({r.Failure}).");
        }

        if (r.Status != 200)
        {
            throw new DriftReadException($"{read} failed (HTTP {r.Status}).{(r.Status is 401 or 403 ? " " + SignInHint : "")}", DriftParsers.ErrorMessage(r.Body));
        }

        try
        {
            return parser(r.Body);
        }
        catch (InvalidDataException ex)
        {
            throw new DriftReadException($"{read} returned output powerops cannot read: {ex.Message}");
        }
    }

    /// <summary>The production handler: it never follows a redirect, so the token cannot travel to another host.</summary>
    internal static SocketsHttpHandler Handler() => new() { AllowAutoRedirect = false };

    /// <summary>The web function over one <see cref="HttpClient"/> that uses <paramref name="handler"/>. The token travels only in each request's Authorization header.</summary>
    internal static Func<Uri, string, TimeSpan, WebResult> Web(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
        return (url, token, timeout) =>
        {
            using var cts = new CancellationTokenSource(timeout);
            try
            {
                return Fetch(client, url, token, cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested)
            {
                return new WebResult(0, "", true);
            }
            catch (Exception)
            {
                // Whatever went wrong, the text stays fixed: an exception's own message can name the host.
                return new WebResult(0, "", false, "transport error");
            }
        };
    }

    private static async Task<WebResult> Fetch(HttpClient client, Uri url, string token, CancellationToken cancel)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Add("OData-MaxVersion", "4.0");
        request.Headers.Add("OData-Version", "4.0");
        request.Headers.Add("Prefer", "odata.include-annotations=\"Microsoft.Dynamics.CRM.morerecords\"");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        await using var stream = await response.Content.ReadAsStreamAsync(cancel);
        using var body = new MemoryStream();
        var buffer = new byte[81920];
        int n;
        while ((n = await stream.ReadAsync(buffer, cancel)) > 0)
        {
            if (body.Length + n > MaxBody)
            {
                return new WebResult((int)response.StatusCode, "", false, "unreadable response");
            }

            body.Write(buffer, 0, n);
        }

        return new WebResult((int)response.StatusCode, Encoding.UTF8.GetString(body.GetBuffer(), 0, (int)body.Length), false);
    }
}