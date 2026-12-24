// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools;

/// <summary>Turns the outcome of a call into the MCP result envelope and logs each failure without any of the call's data.</summary>
public sealed partial class ToolReply(ServerOptions options, ILogger<ToolReply> logger)
{
    /// <summary>Runs a call and converts every outcome except cancellation into a result. The tool name is only logged.</summary>
    public async Task<CallToolResult> Run(string tool, string database, Func<Task<object>> action)
    {
        try { return Success(tool, await action(), database); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return Error(tool, database, ToolError.From(ex, options.Unrestricted), ex); }
    }

    public CallToolResult Success(string tool, object value, string database = "")
    {
        JsonElement element = ResultJson.ToElement(value);
        string text = element.GetRawText();
        return Encoding.UTF8.GetByteCount(text) > options.MaxResultBytes
            ? Error(tool, database, new("result_too_large", "Result exceeds the configured byte budget. Request a smaller limit, focused section or shorter SQL projection."))
            : Result(element, false, text);
    }

    public CallToolResult Error(string tool, string? database, ToolError error, Exception? failure = null)
    {
        string exception = failure?.GetType().Name ?? "none";
        // Only fixed identifiers and the exception's type name: its message can hold SQL, values, hosts and names.
        LogFailure(error.Code == "internal_error" ? LogLevel.Error : LogLevel.Information, tool, error.Code, error.SqlState ?? "none", exception);
        JsonElement value = ResultJson.ToElement(new ErrorReply(database is null ? null : ToolError.Clip(database, 128),
            error with { Message = ToolError.Clip(error.Message, 768) }));
        return Result(value, true, value.GetRawText());
    }

    private static CallToolResult Result(JsonElement value, bool error, string text) => new()
    {
        IsError = error,
        StructuredContent = value,
        Content = [new TextContentBlock { Text = text }]
    };

    [LoggerMessage(EventId = 1, EventName = "ToolCallFailed", Message = "Tool call failed: tool {Tool}, code {Code}, SQLSTATE {SqlState}, exception {ExceptionType}")]
    private partial void LogFailure(LogLevel level, string tool, string code, string sqlState, string exceptionType);

    // The database is null only when the caller supplied none; the member stays, so every error has the same two members.
    private sealed record ErrorReply([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Database, ToolError Error);
}
