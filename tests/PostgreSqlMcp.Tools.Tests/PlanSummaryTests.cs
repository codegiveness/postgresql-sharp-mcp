// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.Json;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools.Tests;

public sealed class PlanSummaryTests
{
    private static PlanSummary Summarize(string json) => PlanSummary.From(JsonElement.Parse(json));

    private static string Node(int cost) => $$"""{"Node Type":"Seq Scan","Total Cost":{{cost}}}""";

    [Fact]
    public void Totals_come_from_the_root_and_nodes_are_ranked_by_cost()
    {
        PlanSummary summary = Summarize("""
            [{"Plan":{"Node Type":"Hash Join","Startup Cost":1.5,"Total Cost":90.25,"Plan Rows":10,"Plan Width":8,"Plans":[
                {"Node Type":"Index Scan","Schema":"app","Relation Name":"orders","Index Name":"orders_pkey","Total Cost":20,"Actual Rows":3},
                {"Node Type":"Sort","Total Cost":60,"Sort Method":"quicksort","Sort Space Type":"Memory"}]},
              "Planning Time":0.5,"Execution Time":7.25}]
            """);

        Assert.Equal((90.25, 1.5, 10, 8), (summary.TotalCost, summary.StartupCost, summary.EstimatedRows, summary.PlanWidth));
        Assert.Equal((0.5, 7.25), (summary.PlanningTimeMs, summary.ExecutionTimeMs));
        Assert.Equal((3, 0), (summary.NodeCount, summary.OmittedNodes));
        Assert.Equal(["Hash Join", "Sort", "Index Scan"], summary.MajorNodes.Select(static node => node.NodeType));
        // Ordinals follow the plan's own order, depth first.
        Assert.Equal([1, 3, 2], summary.MajorNodes.Select(static node => node.Ordinal));
        PlanNode scan = summary.MajorNodes[2];
        Assert.Equal(("app", "orders", "orders_pkey", 3), (scan.Schema, scan.Relation, scan.Index, scan.ActualRows));
        Assert.Null(scan.SortMethod);
    }

    [Fact]
    public void Only_the_eight_most_expensive_nodes_are_kept_and_the_rest_are_counted()
    {
        string children = string.Join(',', Enumerable.Range(1, 10).Select(Node));

        PlanSummary summary = Summarize($$$"""[{"Plan":{"Node Type":"Append","Total Cost":100,"Plans":[{{{children}}}]}}]""");

        Assert.Equal((11, 3), (summary.NodeCount, summary.OmittedNodes));
        Assert.Equal([100, 10, 9, 8, 7, 6, 5, 4], summary.MajorNodes.Select(static node => node.TotalCost!.Value));
    }

    [Fact]
    public void Nodes_of_equal_cost_keep_the_first_ones_in_plan_order()
    {
        string children = string.Join(',', Enumerable.Repeat(Node(5), 9));

        PlanSummary summary = Summarize($$$"""[{"Plan":{"Node Type":"Append","Total Cost":5,"Plans":[{{{children}}}]}}]""");

        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8], summary.MajorNodes.Select(static node => node.Ordinal));
        Assert.Equal(2, summary.OmittedNodes);
    }

    [Fact]
    public void Missing_costs_and_times_are_not_invented()
    {
        PlanSummary summary = Summarize("""[{"Plan":{"Node Type":"Result"}}]""");

        Assert.Equal(0, summary.TotalCost);
        Assert.Null(summary.StartupCost);
        Assert.Null(summary.ExecutionTimeMs);
        Assert.Null(Assert.Single(summary.MajorNodes).TotalCost);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("""[{"Query Text":"x"}]""")]
    [InlineData("""[{"Plan":{}},{"Plan":{}}]""")]
    public void A_document_without_exactly_one_plan_is_refused(string json) =>
        Assert.Equal("invalid_plan", Assert.Throws<ToolException>(() => Summarize(json)).Code);
}
