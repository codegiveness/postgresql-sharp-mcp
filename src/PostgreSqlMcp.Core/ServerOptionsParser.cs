// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using Npgsql;

namespace PostgreSqlMcp.Core;

/// <summary>
/// Turns command-line arguments and an environment lookup into <see cref="ServerOptions"/>. The order of the steps decides
/// which error is reported when several settings are wrong.
/// </summary>
internal sealed class ServerOptionsParser
{
    private const string ValidateFlag = "--validate";
    private const string RequireLockFlag = "--require-database-lock";

    // Names the password key without a key=value literal, so the message never resembles a credential.
    private const string ExampleConnectionString = "Host=<host>;Port=5432;Database=<database>;Username=<user> plus a Password key";

    /// <summary>Options that take no value.</summary>
    internal static readonly string[] Flags = [ValidateFlag, RequireLockFlag];

    /// <summary>Options that take a value, as <c>--name value</c> or <c>--name=value</c>.</summary>
    internal static readonly string[] ValueOptions =
        ["--targets-file", "--connection-string", "--databases", "--database-lock-mode", "--access-mode", "--query-timeout", "--log-level"];

    private readonly HashSet<string> flags = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> cli = new(StringComparer.Ordinal);
    private readonly Func<string, string?> environment;

    internal ServerOptionsParser(string[] args, Func<string, string?> environment)
    {
        this.environment = environment;
        for (int i = 0; i < args.Length; i++)
        {
            if (Flags.Contains(args[i], StringComparer.Ordinal)) { flags.Add(args[i]); continue; }
            int equals = args[i].IndexOf('=', StringComparison.Ordinal);
            string key = equals < 0 ? args[i] : args[i][..equals];
            if (!ValueOptions.Contains(key, StringComparer.Ordinal)) throw Invalid("Unknown option. Use --help for supported options.");
            string value = equals < 0
                ? ++i < args.Length ? args[i] : throw Invalid($"Missing value for {key}.")
                : args[i][(equals + 1)..];
            if (!cli.TryAdd(key, value)) throw Invalid($"Duplicate option: {key}.");
        }
    }

    internal ServerOptions Parse()
    {
        bool requireLock = ReadRequireLock();
        Profiles profiles = ReadProfiles();
        bool strictLock = ReadStrictLock(requireLock, hasLock: profiles.AllowedDatabases is not null);
        bool unrestricted = ReadUnrestricted();
        int poolSize = Number("POOL_SIZE", 8, 1, 32);
        if (poolSize * profiles.LoginCount > 256) throw Invalid("Connection profiles × POSTGRES_POOL_SIZE must not exceed 256.");
        return new ServerOptions
        {
            Targets = new ReadOnlyDictionary<string, string>(profiles.Targets),
            AllowedDatabases = profiles.AllowedDatabases,
            StrictDatabaseLock = strictLock,
            Unrestricted = unrestricted,
            QueryTimeout = Number("QUERY_TIMEOUT", 30, 1, 600, "--query-timeout"),
            MaxRows = Number("MAX_ROWS", 1000, 1, 5000),
            MaxResultBytes = Number("MAX_RESULT_BYTES", 65536, 4096, 1048576),
            MaxCellChars = Number("MAX_CELL_CHARS", 4096, 1, 16384),
            PoolSize = poolSize,
            MaxConcurrentCalls = Number("MAX_CONCURRENT_CALLS", 16, 1, 64),
            LogLevel = Value("--log-level", "LOG_LEVEL") ?? "warning",
            Validate = flags.Contains(ValidateFlag)
        };
    }

    private static ToolException Invalid(string message) => new("configuration", message);

    private string? Env(string name) => environment("POSTGRES_" + name);

    private string? Value(string key, string env) => cli.GetValueOrDefault(key) ?? Env(env);

    private int Number(string env, int fallback, int min, int max, string? key = null)
    {
        string? text = key is null ? Env(env) : Value(key, env);
        if (text is null) return fallback;
        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < min || n > max)
            throw Invalid($"{(key is not null && cli.ContainsKey(key) ? key : "POSTGRES_" + env)} must be {min}..{max}.");
        return n;
    }

    private bool ReadRequireLock()
    {
        if (flags.Contains(RequireLockFlag)) return true;
        string? text = Env("REQUIRE_DATABASE_LOCK");
        if (text is null) return false;
        return bool.TryParse(text, out bool required) ? required : throw Invalid("POSTGRES_REQUIRE_DATABASE_LOCK must be true or false.");
    }

    private bool ReadStrictLock(bool requireLock, bool hasLock)
    {
        if (requireLock && !hasLock)
            throw Invalid("POSTGRES_REQUIRE_DATABASE_LOCK/--require-database-lock is set, but no POSTGRES_DATABASES/--databases database lock is configured.");
        string mode = Value("--database-lock-mode", "DATABASE_LOCK_MODE") ?? "advisory";
        if (mode is not ("advisory" or "strict"))
            throw Invalid("POSTGRES_DATABASE_LOCK_MODE/--database-lock-mode must be advisory or strict.");
        if (mode == "strict" && !hasLock)
            throw Invalid("POSTGRES_DATABASE_LOCK_MODE/--database-lock-mode is strict, but no POSTGRES_DATABASES/--databases database lock is configured.");
        return mode == "strict";
    }

    private bool ReadUnrestricted()
    {
        string mode = Value("--access-mode", "ACCESS_MODE") ?? "unrestricted";
        return mode is "restricted" or "unrestricted" ? mode == "unrestricted" : throw Invalid("Access mode must be restricted or unrestricted.");
    }

    private Profiles ReadProfiles()
    {
        try
        {
            string? json = Env("TARGETS");
            string? file = Value("--targets-file", "TARGETS_FILE");
            string? baseString = Env("CONNECTION_STRING") ?? cli.GetValueOrDefault("--connection-string");
            string? names = Value("--databases", "DATABASES");
            if ((json is not null || file is not null) && baseString is not null)
                throw Invalid("Use targets JSON/file OR a connection string, not both.");
            List<string>? allowedDatabases = names is null ? null : ParseDatabaseNames(names);
            if (json is null && file is not null) json = ReadTargetsFile(file);
            Dictionary<string, string> targets = json is not null ? ParseTargets(json)
                : baseString is not null ? ExpandConnectionString(baseString, allowedDatabases)
                : throw Invalid("Set POSTGRES_CONNECTION_STRING, POSTGRES_TARGETS, or POSTGRES_TARGETS_FILE.");
            // Lock-derived aliases of one connection string share a single login profile; only targets JSON/file defines several.
            int loginCount = json is null ? 1 : targets.Count;
            if (loginCount is < 1 or > 32) throw Invalid("Configure 1..32 connection profiles in targets JSON/file.");
            foreach ((string alias, string connectionString) in targets.ToArray())
                targets[alias] = NormalizeTarget(alias, connectionString);
            return new Profiles(targets, allowedDatabases, loginCount);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            // Provider/parser messages can contain secrets; never echo connection-string input.
            throw Invalid("Invalid targets configuration. Check JSON, file access and Npgsql connection-string syntax.");
        }
    }

    private static List<string> ParseDatabaseNames(string json)
    {
        List<string> names = [];
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                string db = item.GetString() ?? "";
                if (!DatabaseRegistry.IsDatabaseName(db))
                    throw Invalid("POSTGRES_DATABASES entries must be database names of 1..63 UTF-8 bytes without NUL.");
                if (names.Contains(db)) throw Invalid("Duplicate database name in POSTGRES_DATABASES.");
                names.Add(db);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw Invalid("POSTGRES_DATABASES/--databases must be a JSON array of database names, for example [\"app_db\"].");
        }
        return names.Count > 0 ? names : throw Invalid("POSTGRES_DATABASES must list at least one database.");
    }

    private static string ReadTargetsFile(string path)
    {
        try { return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // The path can identify the operator; name the setting only.
            throw Invalid("Cannot read the targets file named by POSTGRES_TARGETS_FILE/--targets-file: check that it exists and " +
                "that this process can read it (a container's non-root user cannot read a chmod 600 file owned by another account).");
        }
    }

    private static Dictionary<string, string> ParseTargets(string json)
    {
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw Invalid("Targets must be a JSON object of alias: connection-string pairs.");
        foreach (JsonProperty item in doc.RootElement.EnumerateObject())
            if (!targets.TryAdd(item.Name, item.Value.GetString() ?? ""))
                throw Invalid("Duplicate target alias.");
        return targets;
    }

    /// <summary>One alias per locked database, or the single profile "primary" without a lock.</summary>
    private static Dictionary<string, string> ExpandConnectionString(string connectionString, List<string>? allowedDatabases)
    {
        if (IsUrl(connectionString))
            throw Invalid("POSTGRES_CONNECTION_STRING/--connection-string is a postgres:// URL, which is not supported. Use the Npgsql " +
                "key=value form, " + ExampleConnectionString + ", decoding %-escaped characters from the URL.");
        NpgsqlConnectionStringBuilder builder;
        try { builder = new NpgsqlConnectionStringBuilder(connectionString); }
        catch (ArgumentException)
        {
            // Provider messages can contain secrets; never echo connection-string input.
            throw Invalid("POSTGRES_CONNECTION_STRING/--connection-string is not a valid Npgsql key=value connection string " +
                "(its value is not shown). Use " + ExampleConnectionString + ", and wrap a value containing ';' in double quotes.");
        }
        var targets = new Dictionary<string, string>(StringComparer.Ordinal);
        if (allowedDatabases is null)
        {
            if (string.IsNullOrWhiteSpace(builder.Database)) builder.Database = "postgres";
            targets.Add("primary", builder.ConnectionString);
            return targets;
        }
        foreach (string db in allowedDatabases)
        {
            builder.Database = db;
            targets.Add(db, builder.ConnectionString);
        }
        return targets;
    }

    private static string NormalizeTarget(string alias, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(alias) || alias.Length > 128 || alias.Any(char.IsControl))
            throw Invalid("Target aliases must be nonblank, <=128 characters, without control characters.");
        if (IsUrl(connectionString))
            throw Invalid("Targets profile values must be Npgsql key=value connection strings, not postgres:// URLs: use " + ExampleConnectionString + ".");
        var builder = new NpgsqlConnectionStringBuilder(connectionString);
        if (string.IsNullOrWhiteSpace(builder.Database) || string.IsNullOrWhiteSpace(builder.Host))
            throw Invalid("Each target requires an explicit Host and Database.");
        if (builder.NoResetOnClose) throw Invalid("No Reset On Close is not supported.");
        // Targets hold the effective TLS mode, so warnings and pools see what the connection will really do.
        TlsPolicy.ApplyDefault(builder);
        return builder.ConnectionString;
    }

    private static bool IsUrl(string value)
    {
        string text = value.TrimStart();
        return text.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase);
    }

    private sealed record Profiles(Dictionary<string, string> Targets, List<string>? AllowedDatabases, int LoginCount);
}
