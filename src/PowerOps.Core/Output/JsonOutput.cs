namespace PowerOps.Core.Output;

/// <summary>The version every JSON output but <c>diff</c>, <c>deploy plan</c>, <c>drift</c> and <c>inventory</c> carries as <c>schemaVersion</c>; see docs/schemas/README.md for when it changes.</summary>
public static class JsonOutput
{
    public const int SchemaVersion = 1;

    /// <summary><c>diff</c> is at 9: canonicalizer 6 (workflow action-map member order preserved to match simulator tie-breaking); 8 added canonicalizer 5 (case-colliding JSON key order, all-zero mantissa and leading-zero exponent normalization; workflow digests cover StateCode, ModernFlowType and ClientData); 7 added canonicalizer 4; 6 added canonicalizer 3; 5 added canonicalizer 2 and <c>componentFamily</c>; 4 gained structural components, canonicalizer version, <c>complete</c>, closed-enum <c>unread</c>/<c>uncompared</c>, <c>mode</c>, and digests.</summary>
    public const int DiffSchemaVersion = 9;

    /// <summary><c>deploy plan</c> is at 4: inputs bind table identity and coverage, incomplete layer reads block, and the <c>kind</c> enum previously gained <c>agent</c> (M73, 2) and <c>stays</c> (M106, 3), and <c>deploy apply</c> reads only plan files of this version.</summary>
    public const int DeployPlanSchemaVersion = 5;

    /// <summary><c>drift</c> is at 2: its <c>kind</c> enum gained <c>agent-missing</c> and <c>agent-published</c> (M76).</summary>
    public const int DriftSchemaVersion = 2;

    /// <summary><c>inventory</c> is at 3: its <c>licenceDrivers[].id</c> enum gained <c>code-app</c> (Wave C); 2 gained <c>agent-flow</c> and <c>ai-builder-action</c> (M123).</summary>
    public const int InventorySchemaVersion = 3;
}