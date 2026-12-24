// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Core.Tests;

/// <summary>Size limits and similarity order of the names added to wrong-name errors.</summary>
public sealed class NameSuggestionsTests
{
    private static SimilarRelation Public(string name) => new("public", name);

    [Fact]
    public void Columns_beyond_the_maximum_are_cut_and_reported()
    {
        AvailableColumns exact = NameSuggestions.Bound([("s", "t", Columns(NameSuggestions.MaxColumnsPerTable))], false)!;
        AvailableColumns over = NameSuggestions.Bound([("s", "t", Columns(NameSuggestions.MaxColumnsPerTable + 1))], true)!;

        Assert.False(exact.Tables[0].Truncated);
        Assert.False(exact.Truncated);
        Assert.Equal(NameSuggestions.MaxColumnsPerTable, over.Tables[0].Columns.Count);
        Assert.True(over.Tables[0].Truncated);
        Assert.True(over.Truncated);

        static List<string> Columns(int count) => [.. Enumerable.Range(0, count).Select(static i => $"c{i}")];
    }

    [Fact]
    public void Long_names_are_bounded_by_bytes_and_every_table_keeps_a_share()
    {
        // Each character is escaped to six bytes in the reply.
        List<string> wide = [.. Enumerable.Range(0, 100).Select(static _ => new string('"', 63))];

        AvailableColumns bounded = NameSuggestions.Bound([("s", "wide", wide), ("s", "small", ["id"])], false)!;

        Assert.True(bounded.Tables[0].Truncated);
        Assert.InRange(bounded.Tables[0].Columns.Count, 1, 6);
        Assert.Equal(["id"], bounded.Tables[1].Columns);
        Assert.False(bounded.Tables[1].Truncated);
    }

    [Fact]
    public void Similar_relations_are_ordered_by_closeness()
    {
        SimilarRelations found = NameSuggestions.Rank(new(null, "featur"),
            [Public("invoice"), Public("project_featur"), Public("features"), Public("feature"), new("app", "Featur")], false)!;

        Assert.Equal(["app.Featur", "public.feature", "public.features", "public.project_featur"], found.Relations.Select(static item => $"{item.Schema}.{item.Name}"));
        Assert.False(found.Truncated);
    }

    [Theory]
    [InlineData("featur", "invoice")]
    [InlineData("a", "b")]
    [InlineData("ab", "table_ab")]
    public void An_unrelated_relation_is_not_similar(string wrong, string candidate) =>
        Assert.Null(NameSuggestions.Rank(new(null, wrong), [Public(candidate)], true));

    [Fact]
    public void Similar_relations_beyond_the_maximum_are_cut_and_reported()
    {
        SimilarRelations found = NameSuggestions.Rank(new(null, "item"), Enumerable.Range(0, 11).Select(static i => Public($"item_{i}")), false)!;

        Assert.Equal(NameSuggestions.MaxRelations, found.Relations.Count);
        Assert.True(found.Truncated);
    }
}
