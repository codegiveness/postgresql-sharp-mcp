// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Reflection;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace PostgreSqlMcp.Tools;

/// <summary>
/// Checks the arguments of a call before the tool is invoked. The SDK answers arguments it cannot bind with a bare text that names
/// neither the parameter nor the problem. No exception of the tool or its services is looked at, so a server bug is never reported
/// as the caller's mistake.
/// </summary>
internal static class ToolArguments
{
    private const string Database = "database";

    /// <summary>A call-tool filter that answers unbindable arguments with <c>invalid_arguments</c>.</summary>
    public static McpRequestHandler<CallToolRequestParams, CallToolResult> Check(McpRequestHandler<CallToolRequestParams, CallToolResult> next, ToolReply reply) =>
        (request, ct) =>
        {
            if (request.MatchedPrimitive is not McpServerTool tool || FindProblem(tool, request.Params?.Arguments) is not { } problem)
                return next(request, ct);
            // A tool without a database argument reports the empty name in all its errors.
            string? database = tool.ProtocolTool.InputSchema.GetProperty("properties").TryGetProperty(Database, out _)
                ? DatabaseOf(request.Params?.Arguments) : "";
            return ValueTask.FromResult(reply.Error(tool.ProtocolTool.Name, database, new("invalid_arguments", problem)));
        };

    private static string? DatabaseOf(IDictionary<string, JsonElement>? arguments) =>
        arguments is not null && arguments.TryGetValue(Database, out JsonElement value) && CanBind(value, typeof(string)) ? value.GetString() : null;

    /// <summary>Describes the first argument that cannot be bound, without its value; null when all can.</summary>
    private static string? FindProblem(McpServerTool tool, IDictionary<string, JsonElement>? arguments)
    {
        JsonElement schema = tool.ProtocolTool.InputSchema;
        // The SDK lists the method first in the metadata of every tool made from one.
        if (tool.Metadata.OfType<MethodInfo>().FirstOrDefault() is not { } method || !schema.TryGetProperty("properties", out JsonElement properties))
            return null;
        foreach (ParameterInfo parameter in method.GetParameters())
        {
            // Parameters the SDK supplies itself, such as the cancellation token, are not in the schema.
            if (!properties.TryGetProperty(parameter.Name!, out JsonElement property)) continue;
            if (arguments is null || !arguments.TryGetValue(parameter.Name!, out JsonElement value))
            {
                if (!parameter.HasDefaultValue) return $"Missing required argument '{parameter.Name}'.";
            }
            else if (!CanBind(value, parameter.ParameterType) || (value.ValueKind == JsonValueKind.Null && RejectsNull(tool.ProtocolTool.Name, parameter.Name!)))
                return $"Argument '{parameter.Name}' has a wrong type or value; expected {TypeName(property)}.";
        }
        return null;
    }

    // The SDK binds null to any string parameter, and most tools answer that with their own error code. These cannot: every reply
    // names the database, and the three options are read without a null check.
    private static bool RejectsNull(string tool, string parameter) =>
        parameter == Database || (tool, parameter) is ("explain_query", "format") or ("analyze_db_health", "section") or ("get_top_queries", "order_by");

    /// <summary>Uses the conversion of the SDK's own binder, so that whatever it accepts, such as a quoted number, is accepted here.</summary>
    private static bool CanBind(JsonElement value, Type type)
    {
        // Any array binds to raw elements; converting it only to look at it would copy every element.
        if (type == typeof(JsonElement[])) return value.ValueKind is JsonValueKind.Array or JsonValueKind.Null;
        try
        {
            _ = value.Deserialize(McpJsonUtilities.DefaultOptions.GetTypeInfo(type));
            return true;
        }
        catch (JsonException) { return false; }
    }

    private static string TypeName(JsonElement schema)
    {
        if (!schema.TryGetProperty("type", out JsonElement type)) return "any value";
        return type.ValueKind == JsonValueKind.Array
            ? string.Join(" or ", type.EnumerateArray().Select(item => Name(item.GetString()!, schema)))
            : Name(type.GetString()!, schema);

        static string Name(string type, JsonElement schema) =>
            type == "array" && schema.TryGetProperty("items", out JsonElement items) && items.TryGetProperty("type", out _)
                ? $"array of ({TypeName(items)})" : type;
    }
}
