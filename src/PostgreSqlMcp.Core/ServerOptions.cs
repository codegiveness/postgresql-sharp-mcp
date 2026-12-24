// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp.Core;

public sealed class ServerOptions
{
    public required IReadOnlyDictionary<string, string> Targets { get; init; }
    /// <summary>Database lock: the only physical databases this server may connect to, in configured order.</summary>
    public IReadOnlyList<string>? AllowedDatabases { get; init; }
    /// <summary>
    /// True: startup refuses when PostgreSQL grants do not confine every login to the lock. False (advisory, the default):
    /// findings are warnings. The lock itself is enforced in-process in both modes.
    /// </summary>
    public bool StrictDatabaseLock { get; init; }
    public bool Unrestricted { get; init; } = true;
    public int QueryTimeout { get; init; } = 30;
    public int MaxRows { get; init; } = 1000;
    public int MaxResultBytes { get; init; } = 65536;
    public int MaxCellChars { get; init; } = 4096;
    public int PoolSize { get; init; } = 8;
    public int MaxConcurrentCalls { get; init; } = 16;
    public string LogLevel { get; init; } = "warning";
    public bool Validate { get; init; }

    /// <summary>Parses the command line and the <c>POSTGRES_*</c> variables that <paramref name="environment"/> returns.</summary>
    public static ServerOptions Parse(string[] args, Func<string, string?> environment) => new ServerOptionsParser(args, environment).Parse();
}

public sealed class ToolException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}
