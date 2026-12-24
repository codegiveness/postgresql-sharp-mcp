// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using PostgreSqlMcp.Core;

namespace PostgreSqlMcp.Tools;

[McpServerToolType]
public sealed class SqlTools(SqlExecutor executor, ToolReply reply)
{
    // Annotations and the access-mode part of the description are set by ToolRegistration from the enforced configuration.
    [McpServerTool(Name = "execute_sql", Title = "Execute SQL", OpenWorld = false)]
    [Description("Run one SQL statement on a physical database or configured profile alias. Optional target selects a connection profile. Returns bounded column/row arrays; for read-only SQL, next_offset re-executes the statement for the next page, so use a stable ORDER BY and resend the same sql and parameters. Pass values as parameters ($1..$n) instead of inlining literals.")]
    public Task<CallToolResult> ExecuteSql(
        [Description(ParameterText.Database)] string database,
        [Description(ParameterText.Sql)] string sql,
        [Description(ParameterText.Limit)] int? limit = null,
        [Description(ParameterText.Offset + " Read-only statements only.")] int offset = 0,
        [Description("true (default): READ ONLY transaction, always rolled back. false: commit a write; refused in restricted access mode.")] bool read_only = true,
        [Description(ParameterText.Target)] string? target = null,
        [Description(ParameterText.Values)] JsonElement[]? parameters = null,
        CancellationToken ct = default) =>
        reply.Run("execute_sql", database, async () => await executor.QueryAsync(database, sql, limit: limit, offset: offset, readOnly: read_only, ct: ct, target: target,
            callerStatement: true, positional: SqlParameters.Normalize(parameters)).ConfigureAwait(false));
}
