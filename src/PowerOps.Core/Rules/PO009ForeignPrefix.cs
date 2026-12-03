using PowerOps.Core.Model;

namespace PowerOps.Core.Rules;

public sealed class PO009ForeignPrefix : IRule
{
    public string Id => "PO009";

    public Severity Severity => Severity.Warning;

    public string Title => "Component name does not use the publisher prefix";

    public string Fix => "Check which publisher owns the component first: if another solution owns it, keep it there and add that solution as a dependency, and recreate it under the solution's publisher only if this solution should own it.";

    // Checks only env vars, connection references and entity root components (type 1); other types are not always named by the publisher.
    // A table declared as a missing dependency, or added with behavior 1 or 2 (without its subcomponents, or its metadata only), extends a table another publisher owns.
    public IEnumerable<Finding> Evaluate(Solution solution)
    {
        var names = solution.EnvironmentVariables.Select(v => (Name: v.SchemaName, v.File))
            .Concat(solution.ConnectionReferences.Select(c => (Name: c.LogicalName, c.File)))
            .Concat(solution.RootComponents
                .Where(r => r is { Type: "1", SchemaName: not null, Behavior: not (1 or 2) } && !RuleHelpers.IsDeclared(solution, r.SchemaName))
                .Select(r => (Name: r.SchemaName!, File: solution.ManifestFile)));

        foreach (var (name, file) in names)
        {
            var i = name.IndexOf('_');
            if (i > 0 && !string.Equals(name[..i], solution.Publisher.Prefix, StringComparison.OrdinalIgnoreCase))
            {
                yield return new Finding(Id, Severity, $"Component '{name}' does not use the publisher prefix '{solution.Publisher.Prefix}'.", file, name);
            }
        }
    }
}