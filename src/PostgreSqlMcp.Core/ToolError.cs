// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Net.Sockets;
using Npgsql;

namespace PostgreSqlMcp.Core;

/// <summary>
/// The <c>error</c> object of a failed call; the member order is the JSON order. Text from the provider is limited to the
/// fields that <see cref="StatementErrors"/> allows.
/// </summary>
public sealed record ToolError(string Code, string Message, string? SqlState = null, int? Position = null, string? ServerMessage = null,
    string? ServerHint = null, string? Constraint = null, AvailableColumns? AvailableColumns = null, SimilarRelations? SimilarRelations = null)
{
    /// <summary>Maps any failure of a call to a safe error. Cancellation is not a failure and must not be passed here. An unrestricted server advises a retry for a rejected write.</summary>
    public static ToolError From(Exception failure, bool unrestricted) => failure switch
    {
        ToolException ex => new(ex.Code, ex.Message),
        PostgresException ex => StatementErrors.Describe(ex, unrestricted),
        NpgsqlException { InnerException: TimeoutException } => new("timeout", "Connection or command timed out; no fallback was used."),
        // Npgsql 10.0.3 lets a raw SocketException escape when it applies a socket timeout to a connection the peer already
        // reset (observed on macOS while opening without TLS); it is the same transport failure, not a server bug.
        NpgsqlException or SocketException => new("connection_error", "Cannot connect to or communicate with the requested target. Check configured credentials, network and database. No fallback was used."),
        TimeoutException => new("timeout", "Operation timed out; no fallback was used."),
        _ => new("internal_error", "Unexpected server failure; no fallback was used.")
    };

    public static string Clip(string value, int max) => value.Length <= max ? value : value[..max] + "… [truncated]";
}
