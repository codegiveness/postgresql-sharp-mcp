// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT

namespace PostgreSqlMcp;

/// <summary>The text of <c>--help</c>. A unit test keeps its options and variables in step with the parser.</summary>
internal static class HelpText
{
    public const string HelpOption = "--help", ShortHelpOption = "-h", VersionOption = "--version";

    public const string Text = """
        postgresql-sharp-mcp — database-agnostic PostgreSQL MCP over stdio; the MCP client launches it.
        Prefer environment variables to CLI values: arguments can expose secrets. A CLI value overrides its
        environment variable except where noted.

        Connection source (set exactly one; a connection string cannot be combined with targets JSON/file):
          POSTGRES_CONNECTION_STRING   Npgsql key=value string. Without a database lock it creates profile "primary"
                                       (Database defaults to postgres); with --databases each locked name is a target
                                       alias of this one login profile, with Database set to that name.
          --connection-string STR      Same, but POSTGRES_CONNECTION_STRING wins when both are set.
          POSTGRES_TARGETS             JSON object: profile -> Npgsql string. Each needs Host and Database; names are
                                       1..128 characters without control characters. Wins over a targets file.
          POSTGRES_TARGETS_FILE        Path to a targets JSON file with the same format.
          --targets-file PATH          Same; overrides POSTGRES_TARGETS_FILE.

        TLS (SSL Mode inside each connection string):
          Omitted                      SSL Mode=Prefer for every host: TLS when the server offers it, plaintext otherwise;
                                       the server certificate is not verified. A non-loopback host gets a [warning] on
                                       stderr with hardening advice; startup continues. Exception: a string with Root
                                       Certificate=<CA file> but no SSL Mode gets SSL Mode=VerifyFull.
          Explicit (any value)         Used unchanged. To verify the server, set SSL Mode=VerifyFull (certificate chain
                                       and host name checked before any credential is sent; add Root Certificate=<CA
                                       file> for a private CA).
          Failures                     tls_verification_failed (VerifyCA/VerifyFull: untrusted CA or host name mismatch)
                                       and tls_unavailable (VerifyCA/VerifyFull/Require: server offers no TLS) name the
                                       profile and the fix; no plaintext fallback.

        Options:
          --databases JSON             POSTGRES_DATABASES. Database lock: JSON array of 1+ unique physical names
                                       (1..63 UTF-8 bytes, no NUL), with a connection string or targets. Tools reject
                                       every other database before connecting. Startup also checks whether PostgreSQL
                                       grants confine the login to the list (see --database-lock-mode).
          --database-lock-mode MODE    POSTGRES_DATABASE_LOCK_MODE: advisory (default) or strict. advisory prints grant
                                       findings as warnings and starts; strict refuses to start on any finding and
                                       requires a database lock.
          --require-database-lock      POSTGRES_REQUIRE_DATABASE_LOCK=true (default false) also works. Refuse to
                                       start unless a database lock is configured.
          --access-mode MODE           POSTGRES_ACCESS_MODE: unrestricted (default) or restricted.
          --query-timeout SECONDS      POSTGRES_QUERY_TIMEOUT: 1..600 (default 30).
          --log-level LEVEL            POSTGRES_LOG_LEVEL: trace|debug|information|warning|error|critical|none
                                       (default warning).
          --validate                   Check each seed connection (and the database lock) and exit; diagnostics and
                                       privilege/TLS/lock warnings on stderr. Exit status 1 only for a failed connection
                                       or, with --database-lock-mode strict, a lock finding.
          --version                    Print executable version.
          -h, --help                   Print this help.

        Environment only (default; bounds):
          POSTGRES_MAX_ROWS 1000; 1..5000          POSTGRES_MAX_RESULT_BYTES 65536; 4096..1048576
          POSTGRES_MAX_CELL_CHARS 4096; 1..16384   POSTGRES_MAX_CONCURRENT_CALLS 16; 1..64
          POSTGRES_POOL_SIZE 8; 1..32 (targets profiles x pool size must not exceed 256; a connection string is one)

        Discover accessible databases with list_databases; select a physical name per call with the tool's
        database argument. Optional tool target selects a profile; the default is the profile named primary if it
        exists, otherwise the first profile name in ordinal order.
        """;
}
