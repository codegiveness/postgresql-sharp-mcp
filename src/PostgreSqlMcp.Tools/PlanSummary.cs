// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text.Json;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools;

internal readonly record struct PlanNode(int Ordinal, string? NodeType, string? Schema, string? Relation,
    string? Index, double? StartupCost, double? TotalCost, double? EstimatedRows, double? ActualRows,
    double? ActualLoops, double? ActualTotalTimeMs, double? RowsRemovedByFilter,
    double? SharedHitBlocks, double? SharedReadBlocks, double? TempWrittenBlocks,
    string? SortMethod, string? SortSpaceType);

/// <summary>The compact form of a planner JSON document: its totals and the most expensive nodes.</summary>
internal sealed record PlanSummary(double TotalCost, double? StartupCost, double? EstimatedRows,
    double? PlanWidth, double? PlanningTimeMs, double? ExecutionTimeMs, int NodeCount,
    int OmittedNodes, List<PlanNode> MajorNodes, string Notes)
{
    public static PlanSummary From(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Array || json.GetArrayLength() != 1 ||
            !json[0].TryGetProperty("Plan", out JsonElement root))
            throw new ToolException("invalid_plan", "PostgreSQL JSON did not contain one statement plan.");
        var top = new List<PlanNode>(8);
        var pending = new Stack<JsonElement>();
        pending.Push(root);
        int count = 0;
        while (pending.TryPop(out JsonElement node))
        {
            var detail = new PlanNode(++count, Text(node, "Node Type"), Text(node, "Schema"),
                Text(node, "Relation Name"), Text(node, "Index Name"), Number(node, "Startup Cost"),
                Number(node, "Total Cost"), Number(node, "Plan Rows"), Number(node, "Actual Rows"),
                Number(node, "Actual Loops"), Number(node, "Actual Total Time"),
                Number(node, "Rows Removed by Filter"), Number(node, "Shared Hit Blocks"),
                Number(node, "Shared Read Blocks"), Number(node, "Temp Written Blocks"),
                Text(node, "Sort Method"), Text(node, "Sort Space Type"));
            if (top.Count < 8)
                top.Add(detail);
            else
            {
                int smallest = 0;
                for (int i = 1; i < top.Count; i++)
                    if ((top[i].TotalCost ?? 0) < (top[smallest].TotalCost ?? 0)) smallest = i;
                if ((detail.TotalCost ?? 0) > (top[smallest].TotalCost ?? 0)) top[smallest] = detail;
            }
            if (node.TryGetProperty("Plans", out JsonElement children))
                for (int i = children.GetArrayLength() - 1; i >= 0; i--) pending.Push(children[i]);
        }
        top.Sort(static (a, b) =>
        {
            int cost = (b.TotalCost ?? 0).CompareTo(a.TotalCost ?? 0);
            return cost == 0 ? a.Ordinal.CompareTo(b.Ordinal) : cost;
        });
        return new(Number(root, "Total Cost") ?? 0, Number(root, "Startup Cost"), Number(root, "Plan Rows"),
            Number(root, "Plan Width"), Number(json[0], "Planning Time"), Number(json[0], "Execution Time"),
            count, count - top.Count, top,
            "Major nodes ranked by inclusive subtree cost; costs overlap and must not be summed. Actual timings/rows are per loop. Omitted nodes remain available in format=json.");
    }

    private static double? Number(JsonElement value, string key) =>
        value.TryGetProperty(key, out JsonElement item) && item.TryGetDouble(out double number) ? number : null;

    private static string? Text(JsonElement value, string key) =>
        value.TryGetProperty(key, out JsonElement item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
}
