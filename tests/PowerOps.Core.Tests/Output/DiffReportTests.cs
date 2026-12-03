using System.Text.RegularExpressions;

using PowerOps.Core.Diff;
using PowerOps.Core.Model;
using PowerOps.Core.Output;
using PowerOps.Core.Tests.Rules;

namespace PowerOps.Core.Tests.Output;

public class DiffReportTests
{
    private static DiffResult Many(int n) =>
        SolutionDiff.Compare(B.Empty(), B.Empty() with { ConnectionReferences = Enumerable.Range(0, n).Select(i => B.Ref($"demo_ref{i:D5}")).ToList() });

    private static string Markdown(DiffResult r, int? max = null)
    {
        var w = new StringWriter();
        if (max is { } m)
        {
            DiffReport.WriteMarkdown(r, w, m);
        }
        else
        {
            DiffReport.WriteMarkdown(r, w);
        }

        return w.ToString();
    }

    [Fact]
    public void Markdown_of_a_huge_diff_fits_in_a_pull_request_comment_and_says_how_many_changes_are_left_out()
    {
        var text = Markdown(Many(2000));

        Assert.True(text.Length <= DiffReport.MarkdownLimit, $"{text.Length} chars");
        var shown = Regex.Matches(text, @"^\| added ", RegexOptions.Multiline).Count;
        var omitted = int.Parse(Regex.Match(text, @"_(\d+) more changes not shown").Groups[1].Value);
        Assert.True(shown > 0 && omitted > 0);
        Assert.Equal(2000, shown + omitted);
        Assert.EndsWith("full list._\n", text);
    }

    [Fact]
    public void Markdown_of_a_multibyte_diff_fits_the_limit_in_utf8_bytes_too()
    {
        // Each key and not-compared line is mostly 3-byte characters, so a char count alone would let the bytes run to three times the limit.
        var wide = new string('→', 80);
        var r = SolutionDiff.Compare(B.Empty(), B.Empty() with { ConnectionReferences = Enumerable.Range(0, 2000).Select(i => B.Ref($"{wide}{i:D5}")).ToList() })
            with
        { NotCompared = [.. Enumerable.Range(0, 100).Select(i => $"agent '{wide}{i:D3}': instructions not compared")] };

        var text = Markdown(r);

        Assert.True(System.Text.Encoding.UTF8.GetByteCount(text) <= DiffReport.MarkdownLimit, $"{System.Text.Encoding.UTF8.GetByteCount(text)} bytes");
        Assert.True(text.Length <= DiffReport.MarkdownLimit);
        Assert.Contains("more changes not shown", text);
        Assert.Matches(@"- and \d+ more\. Use", text);
    }

    [Fact]
    public void Markdown_cuts_at_a_whole_row()
    {
        var text = Markdown(Many(50), max: 1500);

        Assert.True(text.Length <= 1500);
        Assert.All(text.Split('\n').Where(l => l.StartsWith("| added", StringComparison.Ordinal)), l => Assert.EndsWith(" |", l));
        Assert.Contains("more changes not shown", text);
    }

    [Fact]
    public void Markdown_lists_what_was_not_compared_escaped_and_before_the_table_even_when_rows_are_cut()
    {
        var text = Markdown(Many(50) with { NotCompared = ["agent 'a*b': instructions not compared", "agent 'c': 2 components"] }, max: 1500);

        Assert.Contains("\n**Not compared:**\n\n- agent 'a\\*b': instructions not compared\n- agent 'c': 2 components\n", text);
        Assert.True(text.IndexOf("**Not compared:**", StringComparison.Ordinal) < text.IndexOf("| Change |", StringComparison.Ordinal));
        Assert.Contains("more changes not shown", text);
        Assert.True(text.Length <= 1500);
    }

    [Fact]
    public void A_long_not_compared_list_is_cut_at_a_whole_line_and_counted()
    {
        var lines = Enumerable.Range(0, 100).Select(i => $"agent 'a{i:D3}': instructions not compared").ToList();

        var text = Markdown(Many(0) with { NotCompared = lines }, max: 2000);

        Assert.True(text.Length <= 2000);
        var listed = Regex.Matches(text, @"^- agent 'a\d{3}'", RegexOptions.Multiline).Count;
        Assert.True(listed > 0);
        Assert.Contains($"- and {100 - listed} more. Use `--format json` for the full list.\n", text);
    }

    [Fact]
    public void Json_carries_not_compared_after_changes_and_markdown_has_no_list_when_it_is_empty()
    {
        var w = new StringWriter();
        DiffReport.WriteJson(Many(0) with { NotCompared = ["agent 'a': x"] }, w);
        Assert.Contains("\"changes\": [],\n  \"notCompared\": [\n    \"agent 'a': x\"\n  ],\n  \"summary\"", w.ToString());

        Assert.DoesNotContain("Not compared", Markdown(Many(3)));
    }

    [Fact]
    public void Markdown_of_a_small_diff_has_no_truncation_note()
    {
        var text = Markdown(Many(3));

        Assert.DoesNotContain("not shown", text);
        Assert.Equal(3, Regex.Matches(text, @"^\| added ", RegexOptions.Multiline).Count);
    }

    [Fact]
    public void Markdown_escapes_values_from_the_solution()
    {
        var a = B.Empty();
        var b = B.Empty() with { ConnectionReferences = [B.Ref("x|<b>\n[l](u)")] };

        var text = Markdown(SolutionDiff.Compare(a, b));

        Assert.Contains(@"x\|\<b\> \[l\](u)", text);
    }

    [Fact]
    public void Text_without_changes_says_so_and_with_changes_lists_them()
    {
        var w = new StringWriter();
        DiffReport.WriteText(SolutionDiff.Compare(B.Empty(), B.Empty()), w);
        Assert.Equal("Demo 1.0.0.0 → Demo 1.0.0.0\nno changes\n", w.ToString());

        w = new StringWriter();
        DiffReport.WriteText(Many(1), w);
        Assert.Equal("Demo 1.0.0.0 → Demo 1.0.0.0\n  added connectionReference demo_ref00000 [risk: connection-reference, same-version]\n1 change (1 added, 0 removed, 0 changed)\n", w.ToString());
    }

    [Fact]
    public void Markdown_cells_are_cut_without_splitting_a_surrogate_pair()
    {
        var key = new string('a', 199) + "\U0001F600tail";

        var text = Markdown(SolutionDiff.Compare(B.Empty(), B.Empty() with { ConnectionReferences = [B.Ref(key)] }));

        Assert.Contains("| " + new string('a', 199) + "… |", text);
    }

    [Fact]
    public void Markdown_cells_stay_within_the_cap_after_escaping()
    {
        var key = new string('_', 300);

        var text = Markdown(SolutionDiff.Compare(B.Empty(), B.Empty() with { ConnectionReferences = [B.Ref(key)] }));

        var cell = text.Split('\n').Single(l => l.StartsWith("| added", StringComparison.Ordinal)).Split(" | ")[2];
        Assert.Equal(200 + 1, cell.Length); // 100 escaped underscores (200 chars) and the ellipsis
        Assert.DoesNotContain("\\…", cell);
    }

    [Fact]
    public void Summary_with_no_changes_and_notCompared_reports_incomplete_coverage_and_json_emits_v4_fields()
    {
        var incompleteNoChanges = Many(0) with
        {
            NotCompared = ["WebResources/: 1 file not compared by diff"],
            Uncompared = [new UncomparedEntry("folder", "WebResources/", "new", 1)],
        };

        var textOut = new StringWriter();
        DiffReport.WriteText(incompleteNoChanges, textOut);
        Assert.Equal("Demo 1.0.0.0 → Demo 1.0.0.0\nno changes in the parts compared; 1 not compared\n", textOut.ToString());
        Assert.Contains("no changes in the parts compared; 1 not compared", Markdown(incompleteNoChanges));

        var withStructural = SolutionDiff.Compare(
            B.Empty(),
            B.Empty() with
            {
                Roles = [new Role("00000000-0000-0000-0000-000000000001", "Reader", ["prvRead"], "R.xml") { PrivilegeLevels = [("prvRead", "Global")], SettingsDigest = "s", BodyDigest = "b" }],
                Unread = [new UnreadItem("table", "stx_Shell", "missing-entity-info")],
                Uncompared = [new UncomparedItem("folder", "WebResources/", 2)],
            });

        var jsonOut = new StringWriter();
        DiffReport.WriteJson(withStructural, jsonOut);
        var json = jsonOut.ToString();
        Assert.Contains("\"schemaVersion\": 8", json);
        Assert.Contains("\"canonicalizerVersion\": 5", json);
        Assert.Contains("\"complete\": false", json);
        Assert.Contains("\"mode\": \"canonical-structured\"", json);
        Assert.Contains("\"afterDigest\":", json);
        Assert.DoesNotContain("\"beforeDigest\":", json);
        Assert.Contains("\"unread\": [", json);
        Assert.Contains("\"uncompared\": [", json);
    }

    // 300 root components (no risk but same-version) after 300 connection references (a real risk) in key order: rootComponent sorts after connectionReference in Compare, so put the risky ones last.
    private static DiffResult Mixed(int notCompared = 0)
    {
        var r = SolutionDiff.Compare(B.Empty(), B.Empty() with
        {
            RootComponents = [.. Enumerable.Range(0, 300).Select(i => new RootComponent("1", $"demo_table{i:D4}", null))],
            ConnectionReferences = [.. Enumerable.Range(0, 300).Select(i => B.Ref($"demo_ref{i:D4}"))],
        });
        return r with
        {
            Changes = [.. r.Changes.OrderBy(c => c.Component == "connectionReference" ? 1 : 0)],
            NotCompared = [.. Enumerable.Range(0, notCompared).Select(i => $"agent 'a{i:D3}': instructions not compared")],
        };
    }

    [Theory]
    [InlineData(1500)]
    [InlineData(4000)]
    [InlineData(20000)]
    [InlineData(DiffReport.MarkdownLimit)]
    public void Markdown_never_passes_its_limit_and_ends_every_row_and_line_whole(int max)
    {
        foreach (var r in new[] { Mixed(), Mixed(notCompared: 100), Many(0) with { NotCompared = [.. Enumerable.Range(0, 3000).Select(i => $"agent 'a{i:D4}': x")] } })
        {
            var text = Markdown(r, max);

            Assert.True(text.Length <= max, $"{text.Length} > {max}");
            Assert.EndsWith("\n", text);
            Assert.All(text.Split('\n').Where(l => l.StartsWith("| ", StringComparison.Ordinal)), l => Assert.EndsWith(" |", l));
        }
    }

    [Fact]
    public void A_cut_table_shows_the_changes_with_a_real_risk_first()
    {
        var text = Markdown(Mixed(), 20000);

        var rows = text.Split('\n').Where(l => l.StartsWith("| added", StringComparison.Ordinal)).ToList();
        Assert.True(rows.Count is > 0 and < 600);
        Assert.All(rows.Take(Math.Min(rows.Count, 300)), l => Assert.Contains("| connectionReference |", l));
        Assert.Contains($"_{600 - rows.Count} more changes not shown", text);

        // Uncut, the order is the diff's own.
        Assert.StartsWith("| added | rootComponent |", Markdown(Mixed(), int.MaxValue).Split('\n').First(l => l.StartsWith("| added", StringComparison.Ordinal)));
    }

    [Fact]
    public void With_changes_to_show_a_cut_not_compared_list_keeps_at_most_20_lines()
    {
        var text = Markdown(Mixed(notCompared: 100), 20000);

        var listed = Regex.Matches(text, @"^- agent 'a\d{3}'", RegexOptions.Multiline).Count;
        Assert.Equal(20, listed);
        Assert.Contains("- and 80 more. Use `--format json` for the full list.\n", text);
        Assert.True(text.IndexOf("**Not compared:**", StringComparison.Ordinal) < text.IndexOf("| Change |", StringComparison.Ordinal));
        Assert.Contains("more changes not shown", text);
    }
}