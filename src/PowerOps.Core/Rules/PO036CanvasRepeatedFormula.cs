using PowerOps.Core.Model;

namespace PowerOps.Core.Rules;

public sealed class PO036CanvasRepeatedFormula : IRule
{
    public string Id => "PO036";

    public Severity Severity => Severity.Warning;

    public string Title => "Canvas app repeats the same formula in three or more places";

    public string Fix => "Define the formula once as a named formula or user-defined function in App.Formulas, or in a component, and use that name in each place.";

    // PowerOps's own thresholds, not Microsoft's: they keep short repeats such as Parent.Width or ThisItem.Title quiet.
    private const int MinLength = 80;
    private const int MinPlaces = 3;

    public IEnumerable<Finding> Evaluate(Solution solution) =>
        solution.CanvasFormulas
            .Select(f => (Formula: f, Text: Normalise(f.Formula)))
            .Where(x => x.Text.Length >= MinLength)
            // Keyed on the app's folder (canvasapps/<name>) as PO014 is, because display names need not be unique.
            .GroupBy(x => (App: string.Join('/', x.Formula.File.Split('/').Take(2)), x.Text))
            .Select(g => Places(g.Select(x => x.Formula)))
            .Where(places => places.Count >= MinPlaces)
            // The formula's text stays out of the message: it can hold tenant values.
            .Select(places => new Finding(Id, Severity, $"Canvas app '{places[0].Formula.App}' has the same formula in {places.Count} places ({string.Join(", ", places.Take(3).Select(p => p.Name))}{(places.Count > 3 ? $", and {places.Count - 3} more" : "")}); a change must be made in each.", places[0].Formula.File, places[0].Name));

    /// <summary>
    /// Each distinct location once, in ordinal name order, named `Control.Property`, or `Container.Control.Property` when that name is held in more than one container.
    /// Names that still clash take the control's path (`Screen1.Gallery1.Label1.Property`), then the `.msapp` member it was read from, so no location is dropped.
    /// </summary>
    private static List<(CanvasFormula Formula, string Name)> Places(IEnumerable<CanvasFormula> formulas)
    {
        var distinct = formulas.DistinctBy(f => (f.File, f.Member, f.ControlPath ?? f.Container, f.Control, f.Property)).ToList();
        var shared = distinct.GroupBy(Place, StringComparer.Ordinal)
            .Where(g => g.Select(f => f.Container).Distinct(StringComparer.Ordinal).Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        var named = distinct.Select(f => (Formula: f, Name: shared.Contains(Place(f)) && f.Container is not null ? $"{f.Container}.{Place(f)}" : Place(f))).ToList();
        foreach (var longer in new Func<CanvasFormula, string>[] { Path, f => f.Member is null ? Path(f) : $"{Path(f)} ({f.Member})" })
        {
            var clash = named.GroupBy(p => p.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            named = [.. named.Select(p => clash.Contains(p.Name) ? (p.Formula, longer(p.Formula)) : p)];
        }

        return [.. named.OrderBy(p => p.Name, StringComparer.Ordinal)];
    }

    private static string Place(CanvasFormula f) => $"{f.Control}.{f.Property}";

    private static string Path(CanvasFormula f) =>
        $"{f.ControlPath?.Replace('/', '.') ?? (f.Container is null ? f.Control : $"{f.Container}.{f.Control}")}.{f.Property}";

    /// <summary>The formula without its leading `=`, each run of whitespace outside a string or quoted name as one space, trimmed; case and the text inside quotes are kept.</summary>
    internal static string Normalise(string formula)
    {
        var text = formula.StartsWith('=') ? formula[1..] : formula;
        var sb = new System.Text.StringBuilder(text.Length);
        var space = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                space = sb.Length > 0;
                continue;
            }

            if (space)
            {
                sb.Append(' ');
                space = false;
            }

            if (c is '"' or '\'')
            {
                // A doubled quote inside is a quote; an unclosed one runs to the end.
                var end = i + 1;
                while (end < text.Length)
                {
                    if (text[end] != c)
                    {
                        end++;
                    }
                    else if (end + 1 < text.Length && text[end + 1] == c)
                    {
                        end += 2;
                    }
                    else
                    {
                        end++;
                        break;
                    }
                }

                sb.Append(text, i, end - i);
                i = end - 1;
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString();
    }
}