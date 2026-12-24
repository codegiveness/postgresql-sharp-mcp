// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Protocol;
using PostgreSqlMcp.Core;
using PostgreSqlMcp.Tools;

namespace PostgreSqlMcp;

/// <summary>What runs between parsing the options and serving, including <c>--validate</c>. All output goes to <paramref name="error"/>.</summary>
internal sealed class StartupChecks(ServerOptions options, TextWriter error)
{
    /// <summary>The configured log level, or null after reporting that it is invalid.</summary>
    public async Task<LogLevel?> ReadLogLevelAsync()
    {
        if (Enum.TryParse(options.LogLevel, true, out LogLevel level) && Enum.IsDefined(level)) return level;
        await error.WriteLineAsync("[startup] Invalid log level.");
        return null;
    }

    /// <summary>Warnings never block startup: they name configurations whose real exposure exceeds what tools advertise.</summary>
    public async Task WarnTlsAsync()
    {
        foreach (string warning in SecurityWarnings.Tls(options)) await error.WriteLineAsync($"[warning] {warning}");
    }

    /// <summary><c>--validate</c>: checks every seed connection, the roles and the database lock. Returns the exit status.</summary>
    public async Task<int> ValidateAsync()
    {
        await using var registry = new DatabaseRegistry(options);
        using var executor = new SqlExecutor(options, registry);
        // The report itself carries the failure, so nothing is logged.
        var reply = new ToolReply(options, NullLogger<ToolReply>.Instance);
        bool ok = true;
        foreach (string target in registry.TargetNames)
        {
            CallToolResult result = await reply.Run("--validate", target, async () =>
            {
                // Validate through the database the server would actually open, never a bootstrap database outside the lock.
                // The report stays keyed by profile alias; its row names the database actually reached.
                string database = registry.GetDiscoveryDatabase(target);
                QueryPage page = await executor.QueryAsync(database, "SELECT current_database() AS database", limit: 1, target: target);
                return page with { Database = target };
            });
            await error.WriteLineAsync(result.StructuredContent?.GetRawText());
            ok &= result.IsError != true;
        }
        foreach (string warning in await SecurityWarnings.RolesAsync(registry, executor))
            await error.WriteLineAsync($"[warning] {warning}");
        ok &= await CheckDatabaseLockAsync(registry, executor);
        return ok ? 0 : 1;
    }

    /// <summary>The lock check before serving. False means startup must be refused.</summary>
    public async Task<bool> CheckDatabaseLockAsync()
    {
        // The serving registry stays lazy; the check uses its own short-lived pools.
        await using var registry = new DatabaseRegistry(options);
        using var executor = new SqlExecutor(options, registry);
        return await CheckDatabaseLockAsync(registry, executor);
    }

    private async Task<bool> CheckDatabaseLockAsync(DatabaseRegistry registry, SqlExecutor executor)
    {
        if (registry.AllowedDatabaseNames is null) return true;
        IReadOnlyList<string> findings = await DatabaseLockCheck.VerifyAsync(registry, executor);
        if (findings.Count == 0)
        {
            await error.WriteLineAsync("[startup] Database lock verified: PostgreSQL grants confine every configured login to POSTGRES_DATABASES.");
            return true;
        }
        string prefix = options.StrictDatabaseLock ? "[startup]   " : "[warning] database lock (advisory): ";
        if (options.StrictDatabaseLock)
            await error.WriteLineAsync("[startup] Refusing to start: the PostgreSQL check for the configured database lock (POSTGRES_DATABASES) failed and POSTGRES_DATABASE_LOCK_MODE is strict.");
        foreach (string finding in findings.Take(32)) await error.WriteLineAsync(prefix + finding);
        if (findings.Count > 32) await error.WriteLineAsync($"{prefix}... {findings.Count - 32} more findings.");
        if (!options.StrictDatabaseLock)
        {
            // In-process enforcement still rejects every database outside the list; only PostgreSQL-side confinement is missing.
            await error.WriteLineAsync("[warning] database lock (advisory): PostgreSQL does not confine the configured login to POSTGRES_DATABASES (or the check " +
                "could not confirm it), so SQL can still reach other databases. Tools still reject databases outside the list. To refuse startup " +
                "instead, set POSTGRES_DATABASE_LOCK_MODE=strict after hardening the role (SECURITY.md, Database lock hardening).");
            return true;
        }
        await error.WriteLineAsync("[startup] Harden the role as described in SECURITY.md (Database lock hardening), then retry.");
        return false;
    }
}
