// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

using System.Globalization;

namespace PostgreSqlMcp.Verify;

internal sealed class PostgresFixture : IAsyncDisposable
{
    private readonly string name = "postgresql-sharp-mcp-verify-" + Guid.NewGuid().ToString("N");
    private bool started;
    private bool attempted;
    public int Port { get; private set; }
    public const string PunctuationDatabase = "tenant ' ; \" = punctuation";
    public const int DefaultMajor = 17;

    // Manifest-list digests of the official postgres bookworm tags, read from the Docker Hub registry API on 2026-11-19. The tag is
    // <major>-bookworm for released majors. PostgreSQL 19 is still a pre-release, so its tag names the release candidate explicitly;
    // move it to 19-bookworm once the final release is published. Dependabot does not track them: refresh deliberately (see
    // CONTRIBUTING.md) and review the resulting image change.
    private static readonly Dictionary<int, (string Tag, string Digest)> Images = new()
    {
        [13] = ("13-bookworm", "sha256:f0cffcc050a9f1f3c78a9968e221badc1cdd02e2ae15b1de9b12bee1ba5ea2db"),
        [14] = ("14-bookworm", "sha256:a54c8b1e143b22f16b0fd3e249e9297a6f08828a143ee7108b1b5ca51f352765"),
        [15] = ("15-bookworm", "sha256:8180c3e1b9b603d2988f937dfbe51008bad5c4b07c77f35119695c027a7315ab"),
        [16] = ("16-bookworm", "sha256:ce3efec6bc404f6b15ebf5d9bed6b45a9d4655aea238d7dacc3467ccb05a1175"),
        [17] = ("17-bookworm", "sha256:837bed18782820fe967067cb5328b02b0d9992c1be9a37ee0c9c492cfc03af3b"),
        [18] = ("18-bookworm", "sha256:1757c628698dd1ca67ff7a5fc386bfd91040afc62a45484c346c788b0cbe5402"),
        [19] = ("19rc2-bookworm", "sha256:7b1e213e9680e7838da5ea2a929427901b866e69d08735186b72bddfe73c0453")
    };

    // Exact pgdg bookworm package version, the same for majors 13-19 on amd64 when it was read on 2026-11-19 (19 comes from the
    // pgdg "19" pre-release component the image already enables). The pgdg index keeps only recent versions, so fixture start fails
    // loudly once this one is withdrawn (the previous pin, 1.4.3-1.pgdg12+2, was); bump it with the image digests.
    private const string HypoPgVersion = "1.4.5-1.pgdg12+2";

    // Resolved per use (not in a static initializer) so an invalid value is reported as a verification failure.
    public static int Major
    {
        get
        {
            string? value = Environment.GetEnvironmentVariable("POSTGRES_FIXTURE_MAJOR");
            if (string.IsNullOrEmpty(value)) return DefaultMajor;
            Check.That(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int major) && Images.ContainsKey(major),
                $"POSTGRES_FIXTURE_MAJOR must be one of {string.Join(", ", Images.Keys.Order())} (default {DefaultMajor}).");
            return major;
        }
    }

    /// <summary>The digest-pinned official image for <see cref="Major"/>.</summary>
    public static string Image => $"postgres:{Images[Major].Tag}@{Images[Major].Digest}";

    public async Task StartAsync()
    {
        // This verifier never attaches to an existing container or operator database.
        attempted = true;
        await Processes.RunAsync(new("docker", "run", "-d", "--name", name, "-e", "POSTGRES_PASSWORD=mcp-disposable-only",
            "-p", "127.0.0.1::5432", Image, "-c", "shared_preload_libraries=pg_stat_statements"), timeout: 180);
        started = true;
        bool ready = false;
        for (int attempt = 0; attempt < 60; attempt++)
        {
            ProcessResult result = await Processes.RunAsync(new("docker", "exec", name, "pg_isready", "-h", "127.0.0.1", "-U", "postgres"), expected: null);
            if (result.ExitCode == 0) { ready = true; break; }
            await Task.Delay(TimeSpan.FromSeconds(1));
        }
        Check.That(ready, "Disposable PostgreSQL fixture did not become ready.");
        // A mislabeled tag/digest pair would otherwise silently verify another major.
        string versionNumber = (await Processes.RunAsync(new("docker", "exec", name, "psql", "-X", "-At", "-U", "postgres", "-c", "SHOW server_version_num"))).Output.Trim();
        Check.That(int.TryParse(versionNumber, NumberStyles.None, CultureInfo.InvariantCulture, out int serverVersion) && serverVersion / 10000 == Major,
            $"Fixture image for PostgreSQL {Major} reports server_version_num {versionNumber}.");
        await Processes.RunAsync(new("docker", "exec", name, "apt-get", "update", "-qq"), timeout: 180);
        await Processes.RunAsync(new("docker", "exec", name, "apt-get", "install", "-y", "-qq", $"postgresql-{Major}-hypopg={HypoPgVersion}"), timeout: 180);
        string endpoint = (await Processes.RunAsync(new("docker", "port", name, "5432/tcp"))).Output.Trim();
        Port = int.Parse(endpoint[(endpoint.AsSpan().LastIndexOf(':') + 1)..], CultureInfo.InvariantCulture);
        await SeedAsync();
    }

    public Task<ProcessResult> SqlAsync(string database, string sql) => Processes.RunAsync(
        new("docker", "exec", "-i", "-e", "PGDATABASE=" + database, name, "psql", "-X", "-v", "ON_ERROR_STOP=1", "-U", "postgres"), input: sql);

    public async Task CreateDatabaseAsync(string database)
    {
        await SqlAsync("postgres", $"CREATE DATABASE {Identifier(database)};");
        await SqlAsync(database, "CREATE TABLE marker(value text NOT NULL); INSERT INTO marker VALUES ('DYNAMIC_ONLY'); GRANT SELECT ON marker TO mcp_reader,mcp_writer;");
    }

    public async Task<int> RuntimeBackendCountAsync(bool activeOnly = false)
    {
        ProcessResult result = await SqlAsync("postgres", "SELECT count(*) FROM pg_stat_activity WHERE application_name='postgresql-sharp-mcp'"
            + (activeOnly ? " AND state='active'" : "") + ";");
        string value = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Trim())
            .Single(static line => int.TryParse(line, NumberStyles.None, CultureInfo.InvariantCulture, out _));
        return int.Parse(value, CultureInfo.InvariantCulture);
    }

    public static string Identifier(string value) => "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    private async Task SeedAsync()
    {
        await SqlAsync("postgres", """
            CREATE ROLE mcp_reader LOGIN PASSWORD 'reader-disposable';
            CREATE ROLE mcp_writer LOGIN PASSWORD 'writer-disposable';
            GRANT pg_read_all_stats TO mcp_reader;
            CREATE DATABASE tenant_a;
            CREATE DATABASE tenant_b;
            CREATE DATABASE tenant_denied;
            REVOKE CONNECT ON DATABASE tenant_denied FROM PUBLIC;
            GRANT CONNECT ON DATABASE tenant_a, tenant_b TO mcp_reader, mcp_writer;
            """);
        foreach ((string database, string marker) in new[] { ("tenant_a", "A_ONLY"), ("tenant_b", "B_ONLY") })
            await SqlAsync(database, $$"""
                CREATE TABLE marker(value text NOT NULL);
                INSERT INTO marker VALUES ('{{marker}}');
                CREATE TABLE orders(id integer PRIMARY KEY, customer integer NOT NULL, note text DEFAULT 'sample');
                INSERT INTO orders SELECT g,g%1000,'row-'||g FROM generate_series(1,20000) g;
                CREATE INDEX orders_customer_duplicate_1 ON orders(customer);
                CREATE INDEX orders_customer_duplicate_2 ON orders(customer);
                CREATE TABLE tuning(id integer NOT NULL, customer integer NOT NULL);
                INSERT INTO tuning SELECT g,g%1000 FROM generate_series(1,50000) g;
                ANALYZE orders; ANALYZE tuning;
                CREATE TABLE secret(value text);
                INSERT INTO secret VALUES ('not-granted');
                CREATE SCHEMA app;
                CREATE VIEW app.marker_view AS SELECT value FROM public.marker;
                CREATE FUNCTION app.lookup(n integer) RETURNS integer LANGUAGE sql AS $fn$SELECT n$fn$;
                CREATE FUNCTION app.lookup(n text) RETURNS text LANGUAGE sql AS $fn$SELECT n$fn$;
                CREATE PROCEDURE app.noop(n integer) LANGUAGE sql AS $fn$SELECT n$fn$;
                CREATE SEQUENCE app.counter;
                CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS $fn$BEGIN RETURN NEW; END$fn$;
                CREATE TRIGGER orders_touch BEFORE INSERT ON orders FOR EACH ROW EXECUTE FUNCTION app.touch();
                GRANT USAGE ON SCHEMA public,app TO mcp_reader,mcp_writer;
                GRANT SELECT ON marker,orders,tuning,app.marker_view TO mcp_reader,mcp_writer;
                GRANT USAGE,SELECT ON SEQUENCE app.counter TO mcp_reader,mcp_writer;
                GRANT INSERT,UPDATE,DELETE ON marker TO mcp_writer;
                CREATE TABLE scoped_rows(id integer, owner_name text NOT NULL);
                INSERT INTO scoped_rows VALUES (1,'mcp_reader'),(2,'mcp_writer');
                ALTER TABLE scoped_rows ENABLE ROW LEVEL SECURITY;
                CREATE POLICY own_rows ON scoped_rows USING (owner_name=current_user);
                GRANT SELECT ON scoped_rows TO mcp_reader,mcp_writer;
                CREATE FUNCTION app.fail_with_sensitive_diagnostic() RETURNS integer LANGUAGE plpgsql AS $fn$
                BEGIN RAISE EXCEPTION 'sensitive-error-marker' USING HINT='sensitive-hint-marker'; END$fn$;
                CREATE FUNCTION app.fail_with_sensitive_access_error() RETURNS integer LANGUAGE plpgsql AS $fn$
                BEGIN RAISE EXCEPTION USING ERRCODE='42501', MESSAGE='sensitive-error-marker', HINT='sensitive-hint-marker'; END$fn$;
                GRANT CREATE ON SCHEMA public TO mcp_writer;
                """);
        await SqlAsync("tenant_a", """
            CREATE SCHEMA extensions;
            CREATE EXTENSION pg_stat_statements WITH SCHEMA extensions;
            CREATE EXTENSION hypopg WITH SCHEMA extensions;
            GRANT USAGE ON SCHEMA extensions TO mcp_reader;
            SELECT value AS a_workload_marker FROM marker;
            """);
        await SqlAsync("tenant_b", "SELECT value AS b_workload_marker FROM marker;");
    }

    public async ValueTask DisposeAsync()
    {
        if (attempted)
            await Processes.RunAsync(new("docker", "rm", "-f", "-v", name), expected: started ? 0 : null);
    }
}
