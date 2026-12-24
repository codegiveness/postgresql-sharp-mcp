# postgresql-sharp-mcp — PostgreSQL tools for your AI assistant

<img src="docs/assets/social-preview.png" width="640" alt="postgresql-sharp-mcp: an MCP server in C#/.NET that gives your AI assistant PostgreSQL tools to discover databases, inspect schemas, run SQL, read query plans, analyze indexes and check health; read-only SQL by default; installs with npx or as a .NET tool on Linux, macOS and Windows.">

[![CI](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/ci.yml) [![GitHub release](https://img.shields.io/github/v/release/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/releases) [![npm](https://img.shields.io/npm/v/@codegiveness/postgresql-sharp-mcp?logo=npm)](https://www.npmjs.com/package/@codegiveness/postgresql-sharp-mcp) [![NuGet](https://img.shields.io/nuget/v/codegiveness.postgresql-sharp-mcp?logo=nuget)](https://www.nuget.org/packages/codegiveness.postgresql-sharp-mcp) [![License](https://img.shields.io/github/license/codegiveness/postgresql-sharp-mcp)](LICENSE)

**Let your AI assistant connect to PostgreSQL, list the databases you can access, inspect tables and run SQL, with query plans, index analysis and database health checks built in.**

**Who it is for:** developers, DBAs and data engineers who have a PostgreSQL login and use an MCP-compatible AI assistant or coding agent that starts local (stdio) servers. This app is a [Model Context Protocol](https://modelcontextprotocol.io/) server written in C# with Npgsql. Your MCP client starts the app when needed; it does not create a PostgreSQL database for you.

SQL calls are read-only by default, but the server's default access mode permits explicitly requested writes. A least-privileged database login is recommended, but any login that can connect works for a first run, including a superuser such as `postgres`; `--validate` then prints advisory `[warning]` lines. Before you use real or shared data, follow [Hardening for advanced users](#hardening-for-advanced-users). Keep an existing explicit `restricted` setting; [access boundaries](#access-and-resource-boundaries) explain how to refuse writes entirely.

**Fastest start:** Node.js 22+ and npm are enough, because npm installs the .NET runtime with the server. This downloads and runs version 0.7.9:

```sh
npx -y --allow-scripts=@codegiveness/postgresql-sharp-mcp @codegiveness/postgresql-sharp-mcp@0.7.9 --version
```

It should print `postgresql-sharp-mcp 0.7.9.0`. On Linux, you also need the ICU library; see [system requirements](#system-requirements). Then register it with your MCP client and enter your connection string: the [quick start](#quick-start) has three steps. Prefer a .NET tool or a standalone archive for Linux, macOS or Windows? See [step 1](#1-install-or-run). To build and run a container image from the Dockerfile, see [CONTRIBUTING.md](CONTRIBUTING.md#self-contained-executable-and-container).

> **Upgrading from 0.6.0 or earlier?** Since 0.7.0, two 0.6.0 defaults are looser so that a plain connection string works (0.7.1 to 0.7.6 add no database-access behavior change; 0.7.7 only adds one retry when opening a connection fails for a passing reason; 0.7.8 only makes the packages smaller and faster to start; 0.7.9 gives clearer errors for wrong tool arguments and reads non-ASCII characters in SQL as PostgreSQL does): a connection string without `SSL Mode` now uses `Prefer` (TLS when the server offers it, certificate not verified) instead of `VerifyFull`, and the database lock is now advisory by default (the server's tools still enforce the list, but PostgreSQL grant findings are warnings) instead of refusing startup. To keep the 0.6.0 behavior, put `SSL Mode=VerifyFull` in the connection string and set `POSTGRES_DATABASE_LOCK_MODE=strict`; a string with `Root Certificate` and no `SSL Mode` keeps `VerifyFull` unchanged. Run `--validate` before reconnecting, and read [the upgrade note](#upgrading-an-existing-installation), which also covers upgrades from 0.5.0 or earlier.

**What you can ask once it is connected:**

| You ask your assistant | Tools it calls |
|---|---|
| "Which databases can I access on this server?" | `list_databases` |
| "Show the columns and indexes of `public.orders` in `app_db`." | `list_objects`, `get_object_details` |
| "How many orders were placed yesterday?" | `execute_sql`, read-only by default |
| "Why is this query slow? Would an index on `customer` help?" | `explain_query`, optionally with hypothetical [HypoPG](#plans-and-optional-extensions) indexes |
| "Are any indexes unused or duplicated? Is vacuum keeping up?" | `analyze_indexes`, `analyze_db_health` |
| "Which statements take the most total time?" | `get_top_queries`, with [`pg_stat_statements`](#plans-and-optional-extensions) |

Every result is a row- and byte-bounded page that the assistant can continue with `next_offset` ([result format](#bounded-results-and-pagination)). The [tool reference](#tools) lists all nine tools and their options.

## Strengths

- **Writes need an explicit request.** `execute_sql` runs in a PostgreSQL `READ ONLY` transaction that is always rolled back. Only a call with `read_only=false` can commit, and [restricted mode](#access-and-resource-boundaries) refuses those calls.
- **Access can be limited to named databases.** With a [database lock](#database-lock), tools reject every database outside your list before connecting. Advisory mode also warns when the login's PostgreSQL grants reach further; strict mode refuses to start.
- **One server covers many databases.** Databases are [discovered from the live catalog](#database-selection-and-live-discovery), so new databases and changed grants appear without a restart. Up to 32 connection profiles keep separate hosts and logins apart, and tool calls cannot supply credentials or change a profile's host.
- **Large results stay manageable.** A page holds at most 1,000 rows and 64 KiB by default. Both limits are [configurable](#bounded-results-and-pagination), and a truncated page states the reason.
- **Performance questions use PostgreSQL's own evidence.** Plans come from `EXPLAIN`, and index and health reports from the live catalog and statistics. Hypothetical indexes are compared by estimated cost without creating a real index.
- **The .NET runtime is included.** The npm packages, the .NET tool and the standalone archives all bundle it, so running the server needs no separate .NET installation.

## Quick start

**For one PostgreSQL server, you need one connection string—not a targets file or an entry for every database.** You also need access to an existing database and an installed MCP client. The walkthrough below uses **OMP**. It stores only the executable path and nonsensitive options in OMP's configuration; you enter credentials privately each session.

**Already installed and registered?** Skip to [step 2](#2-prepare-the-connection-environment). Switching from a targets file? Open **Advanced setup, troubleshooting and legacy profiles** below first. Keep your existing file.

### 1. Install or run

Choose **npx** for on-demand execution or a **.NET tool** for a persistent command. Starting with **0.3.3**, npm bundles the .NET runtime: npx requires only Node.js 22+ and npm, not an installed .NET runtime or SDK. The .NET tool, since **0.7.2**, is self-contained and RID-specific (Windows, Linux and macOS on x64, plus Linux and macOS on arm64): it does not need an installed .NET runtime, but installing it needs the [.NET SDK](https://dotnet.microsoft.com/download) 10 or newer (RID-specific tool support). Earlier .NET tool versions still require the .NET 10 runtime.

<a id="system-requirements"></a>**System requirements for the npm package, .NET tool and standalone archives:**

- **Linux: the ICU library (`libicu`).** Without it the server stops at startup with `Couldn't find a valid ICU package` and exit code 134. With the .NET tool and the standalone archives, `--version` still works, so it does not show that ICU is present. With the npm package from 0.7.8 on, installation itself fails with the same message. Minimal systems and containers often lack ICU. Install it with your package manager:

  | Distribution | Command |
  |---|---|
  | Ubuntu 24.04 | `sudo apt-get update && sudo apt-get install libicu74` |
  | Debian 12 | `sudo apt-get update && sudo apt-get install libicu72` |
  | Fedora | `sudo dnf install libicu` |

  The package name differs in other Debian and Ubuntu releases. The [container image](#other-installation-methods) already includes ICU.
- **Intel/AMD 64-bit: a CPU that supports `x86-64-v2`.** .NET 11 [does not run on older x64 CPUs](https://learn.microsoft.com/dotnet/core/compatibility/jit/11/minimum-hardware-requirements). `x86-64-v2` includes `SSE4.2` and `POPCNT`; according to Microsoft, the last older chips went out of support around 2013. This applies to Windows, Linux and macOS, and to the container image.

This guide targets **0.7.9**. Registry commands require the corresponding published version; if it is unavailable, [build and install the local npm artifact](CONTRIBUTING.md#build-and-install-package-artifacts). npm **0.3.2** still requires .NET; installing it globally does not remove that prerequisite.

**npx — run without a global install:**

```sh
npx -y --allow-scripts=@codegiveness/postgresql-sharp-mcp @codegiveness/postgresql-sharp-mcp@0.7.9 --version
```

The package-specific `--allow-scripts` approves installation on npm 12. Do not use `--ignore-scripts` for automatic setup. npm downloads only the platform package matching your OS/CPU (about 16–19 MB; the main package is under 1 MB). Its self-contained C# installer then installs the server and runtime. Starting with 0.5.0, npm no longer downloads all five platform runtimes. The installer downloads nothing itself. The installed server command is native; it needs neither Node.js nor `dotnet` to run.

**.NET tool — install once, then run by name:**

```sh
dotnet tool install --global codegiveness.postgresql-sharp-mcp --version 0.7.9
postgresql-sharp-mcp --version
```

If the command is not found, add the .NET tools directory to your PATH (`$HOME/.dotnet/tools` on Linux/macOS; `%USERPROFILE%\.dotnet\tools` on Windows), or use its absolute executable path. Do not reinstall to fix PATH.

The command should report **0.7.9** (or assembly version **0.7.9.0**). Continue with registration below, then prepare your connection environment in step 2. Package versions are immutable; a published release archive is an alternative if your registry is unavailable.

<details>
<summary>Standalone archives — no .NET, Node.js or npm installation needed</summary>

Download **one archive** and `SHA256SUMS` from [release 0.7.9](https://github.com/codegiveness/postgresql-sharp-mcp/releases/tag/v0.7.9). These archives include the .NET runtime: you do not need the .NET SDK, npm, Node.js or Docker for this installation.

| Your computer | Archive |
|---|---|
| Linux, Intel/AMD 64-bit | `postgresql-sharp-mcp-linux-x64.tar.gz` |
| Linux, ARM64 | `postgresql-sharp-mcp-linux-arm64.tar.gz` |
| Mac, Apple Silicon (M-series) | `postgresql-sharp-mcp-osx-arm64.tar.gz` |
| Mac, Intel | `postgresql-sharp-mcp-osx-x64.tar.gz` |
| Windows, Intel/AMD 64-bit | `postgresql-sharp-mcp-win-x64.zip` |

Extract into **`postgresql-mcp/app` inside your home folder**, keeping all the extracted files together. Open the instructions for your OS below to check the download, extract it and check the version. Commands assume you saved the archive in `Downloads`.

<details>
<summary>Linux: verify and extract</summary>

Compare the hash printed by the first command with your archive's entry in the downloaded `SHA256SUMS`. Stop if they differ; extract only after they match. For ARM64, replace both archive filenames with `postgresql-sharp-mcp-linux-arm64.tar.gz`.

```sh
sha256sum "$HOME/Downloads/postgresql-sharp-mcp-linux-x64.tar.gz"
```

```sh
mkdir -p "$HOME/postgresql-mcp/app"
tar -xzf "$HOME/Downloads/postgresql-sharp-mcp-linux-x64.tar.gz" -C "$HOME/postgresql-mcp/app"
"$HOME/postgresql-mcp/app/PostgreSqlMcp" --version
```

</details>

<details>
<summary>macOS: verify and extract</summary>

Compare the hash printed by the first command with your archive's entry in the downloaded `SHA256SUMS`. Stop if they differ; extract only after they match. For an Intel Mac, replace both archive filenames with `postgresql-sharp-mcp-osx-x64.tar.gz`.

```sh
shasum -a 256 "$HOME/Downloads/postgresql-sharp-mcp-osx-arm64.tar.gz"
```

```sh
mkdir -p "$HOME/postgresql-mcp/app"
tar -xzf "$HOME/Downloads/postgresql-sharp-mcp-osx-arm64.tar.gz" -C "$HOME/postgresql-mcp/app"
"$HOME/postgresql-mcp/app/PostgreSqlMcp" --version
```

</details>

<details>
<summary>Windows: verify and extract in PowerShell</summary>

Compare the hash printed by the first command with your archive's entry in the downloaded `SHA256SUMS` (case does not matter). Stop if they differ; extract only after they match.

```powershell
Get-FileHash "$HOME\Downloads\postgresql-sharp-mcp-win-x64.zip" -Algorithm SHA256
```

```powershell
New-Item -ItemType Directory -Force "$HOME\postgresql-mcp\app" | Out-Null
Expand-Archive -Path "$HOME\Downloads\postgresql-sharp-mcp-win-x64.zip" -DestinationPath "$HOME\postgresql-mcp\app"
& "$HOME\postgresql-mcp\app\PostgreSqlMcp.exe" --version
```

</details>

The executable should report **0.7.9**. If you already have an older installation, read [upgrade notes](#upgrading-an-existing-installation) before reusing its configuration.

</details>

**Register with OMP once.** Edit or create `~/.omp/agent/mcp.json` on Linux/macOS, or `%USERPROFILE%\.omp\agent\mcp.json` on Windows (for a named OMP profile, use that profile's MCP configuration). Installing this app does not register it automatically.

For **npx**, use this JSON for a new file. If the file already has other servers, add only the `"postgresql"` entry inside its existing `mcpServers` object; preserve every other entry and separate adjacent entries with a comma.

```json
{
  "mcpServers": {
    "postgresql": {
      "type": "stdio",
      "command": "npx",
      "args": ["-y", "--allow-scripts=@codegiveness/postgresql-sharp-mcp", "@codegiveness/postgresql-sharp-mcp@0.7.9"]
    }
  }
}
```

For a **.NET tool**, replace `command` with `"postgresql-sharp-mcp"` and remove `args`; the client must inherit the tools directory on PATH. Alternatively, use the absolute tool path (`/home/YOUR_USER/.dotnet/tools/postgresql-sharp-mcp` on Linux, `/Users/YOUR_USER/.dotnet/tools/postgresql-sharp-mcp` on macOS). Since 0.7.2 the .NET tool is self-contained, and on Windows the .NET SDK installs its command as `postgresql-sharp-mcp.cmd`, not an `.exe`. A client that starts commands without a shell (many Node.js-based clients) cannot launch a `.cmd` file, so on Windows prefer npx or the standalone archive's `PostgreSqlMcp.exe`. Use `"C:\\Users\\YOUR_USER\\.dotnet\\tools\\postgresql-sharp-mcp.cmd"` only with a client that launches through a shell.

For a **standalone archive**, remove `args` and use the **absolute executable path**, not the folder or archive:

- Linux: `/home/YOUR_USER/postgresql-mcp/app/PostgreSqlMcp`
- macOS: `/Users/YOUR_USER/postgresql-mcp/app/PostgreSqlMcp`
- Windows JSON: `"C:\\Users\\YOUR_USER\\postgresql-mcp\\app\\PostgreSqlMcp.exe"`

Replace `YOUR_USER` with your home-folder name, or adjust the whole home prefix if yours differs. `echo "$HOME"` on Linux/macOS or `$HOME` in PowerShell shows your home path. JSON does not expand `~`, `$HOME` or `%USERPROFILE%`. **Do not add credentials to this file.** Preserve any intentional `"POSTGRES_ACCESS_MODE": "restricted"` setting when updating an existing entry.

### 2. Prepare the connection environment

Enter one complete **.NET/Npgsql `key=value` connection string** at the hidden prompt below. Your provider's .NET/Npgsql string is accepted; a raw `postgres://` or `postgresql://` URL is not. Replace all `<...>` placeholders, including angle brackets, with your database details. This example is a format guide, **not a command**:

```text
Host=<YOUR_HOST>;Port=5432;Database=<YOUR_DATABASE>;Username=<YOUR_DATABASE_USER>;Password=<YOUR_PASSWORD>
```

`Database` is an accessible starting database, such as your existing database or `postgres`; the same login can discover other accessible databases on that server. For special characters or a provider-supplied URL, open [connection-string guidance](#connection-string-quoting-and-tls).

**Linux/macOS — paste into your current Bash or Zsh terminal.** No shell change or startup-file edit is needed. Then type or paste the connection string at the hidden prompt and press Enter:

```sh
unset POSTGRES_TARGETS POSTGRES_TARGETS_FILE POSTGRES_CONNECTION_STRING
printf 'PostgreSQL connection string (hidden): ' >&2
IFS= read -r -s POSTGRES_CONNECTION_STRING && export POSTGRES_CONNECTION_STRING
printf '\n' >&2
```

**Windows — use the built-in Windows PowerShell (5.1 or newer) in an interactive terminal:**

```powershell
Remove-Item Env:POSTGRES_TARGETS, Env:POSTGRES_TARGETS_FILE, Env:POSTGRES_CONNECTION_STRING -ErrorAction SilentlyContinue
$connection = Read-Host 'PostgreSQL connection string (hidden)' -AsSecureString
try {
    $env:POSTGRES_CONNECTION_STRING = [System.Net.NetworkCredential]::new('', $connection).Password
} finally {
    $connection.Dispose()
    Remove-Variable connection
}
```

Keep this terminal open. Enter the secret **at the prompt**, never in a command, MCP JSON, chat or shell startup file. Do not print the variable to check it. Hidden entry prevents display/history exposure; the exported environment is still plaintext process memory, inherited by child processes—not encrypted storage.

### 3. Validate, start OMP and ask for databases

**Fully quit any existing OMP process first.** In the same terminal from step 2, run the command for your OS. It checks connectivity and starts a **new** OMP process only if validation succeeds:

Use the command for your installation method. If you use a standalone archive, replace the command with its absolute executable path followed by `--validate`.

**npx, Linux/macOS:**

```sh
npx -y --allow-scripts=@codegiveness/postgresql-sharp-mcp @codegiveness/postgresql-sharp-mcp@0.7.9 --validate && omp
```

**.NET tool, Linux/macOS:**

```sh
postgresql-sharp-mcp --validate && omp
```

**Windows PowerShell (.NET tool):**

```powershell
postgresql-sharp-mcp --validate
if ($LASTEXITCODE -eq 0) {
    omp
} else {
    throw 'Connection validation failed; repeat step 2 or check your database details.'
}
```

For npx in PowerShell, replace the first line with `npx -y --allow-scripts=@codegiveness/postgresql-sharp-mcp @codegiveness/postgresql-sharp-mcp@0.7.9 --validate`; keep the `$LASTEXITCODE` check and launch block.

Validation is read-only and exits; its successful stderr output includes your database name, so keep it private. Empty input is rejected before OMP starts. Lines that start with `[warning]` (about TLS, a superuser login or the database lock) are advice: they do not stop validation or the server, and [Hardening for advanced users](#hardening-for-advanced-users) explains how to act on them. If it fails, fix your connection details and repeat step 2; [troubleshooting](#if-setup-does-not-work) covers common failures.

In OMP, ask: **“Use the PostgreSQL MCP server to list the databases I can access, then run `SELECT 1 AS connection_ok` in the starting database using alias `primary`.”** You are ready when it lists real database names and the query returns `1`.

The client must inherit this terminal's environment. A desktop/Start-menu launch, an already-running client, or `/mcp reload` cannot pick up a newly entered secret. For a later session or changed password, fully quit OMP, repeat step 2, and launch it again from that prepared terminal. You do **not** repeat registration or edit a file for new databases. Other MCP clients need their own configuration schema and a launcher that starts a new process with the inherited environment; GUI clients that cannot do this need the [advanced file alternative](#optional-protected-targets-file).

When finished, fully quit OMP/server and clear the terminal's secret with `unset POSTGRES_CONNECTION_STRING` (Bash/Zsh) or `Remove-Item Env:POSTGRES_CONNECTION_STRING -ErrorAction SilentlyContinue` (PowerShell). This does not erase copies in children that are still running.

**Optional help:** Click a section title below to open it.

<details>
<summary>Advanced setup, troubleshooting and legacy profiles</summary>

### Connection-string quoting and TLS

Use the database host and port supplied by your provider, an accessible bootstrap database, and a PostgreSQL login role with CONNECT to the intended databases and only the object privileges it needs. The database username is not necessarily your computer's username.

At the hidden prompt, quoting has **one layer: Npgsql**, not JSON or shell syntax. Quote a value containing a semicolon, for example the synthetic fragment `Password="sample;value"`. Inside a double-quoted value, double a literal double quote (`Password="sample""value"`). Backslashes are entered literally; do not add JSON's `\"` or double backslashes for JSON. Prefer a provider-generated .NET/Npgsql string over constructing one by hand.

If your provider supplies only a PostgreSQL URL, map its host, port, database, username and password to the example's fields, decode URL-escaped values, and preserve required TLS/authentication options. The URL itself cannot be entered unchanged; startup says so and names the expected `Host`, `Port`, `Database`, `Username` and `Password` keys.

**TLS is used when the server offers it, and is not verified by default.** If a connection string does not set `SSL Mode`, the server uses `SSL Mode=Prefer` for every host, loopback included: TLS when the server offers it, plaintext otherwise, and the server certificate is **never verified**. This works with a PostgreSQL server with or without TLS and needs no TLS setup. The trade-off: on a network you do not control, someone on the network path could force plaintext, read the traffic or impersonate the server and capture your credentials. That is acceptable on a trusted network or for local development. For a host that is not loopback or a Unix-domain socket, the server prints a `[warning]` at startup and in `--validate`. To verify the server, add `SSL Mode=VerifyFull` to the connection string, plus `Root Certificate=<absolute-path-to-provider-CA-file>` for a provider or private CA ([hardening](#hardening-for-advanced-users); see also Npgsql's [TLS requirements](https://www.npgsql.org/doc/security.html)). The host name you connect to must then appear in the certificate.

An explicit `SSL Mode` (any value) is your decision and is used unchanged. One exception to the `Prefer` default: a connection string with `Root Certificate=<CA file>` but no `SSL Mode` gets `SSL Mode=VerifyFull`, because a CA file is only useful for verification (Npgsql's `Prefer` would ignore it). With `VerifyCA` or `VerifyFull`, the certificate chain (and for `VerifyFull` the host name) is verified before any credential is sent and the connection never falls back to plaintext. A non-loopback profile whose mode is not `VerifyCA`/`VerifyFull` still works but prints the `[warning]`; it is advice, not an error. `--validate` also warns when the login is a superuser or holds server-file, signal or checkpoint roles ([details](SECURITY.md#credentials-and-diagnostics)), and these warnings never block startup.

### Upgrading an existing installation

**0.7.0 change: two stricter 0.6.0 defaults are now opt-ins.**

1. **TLS.** A connection string without `SSL Mode` now gets `SSL Mode=Prefer` for every host, loopback included: TLS when the server offers it, plaintext otherwise, certificate never verified. 0.6.0 used `VerifyFull` for non-loopback hosts and `Disable` for loopback and Unix-socket hosts. Security impact: on an untrusted network an on-path attacker can read the traffic or impersonate the server. **To restore verification,** put `SSL Mode=VerifyFull` in the connection string (in each targets profile), plus `Root Certificate=<CA file>` for a private CA. A profile that already has `Root Certificate` without `SSL Mode` (the 0.6.0 `tls_verification_failed` advice) still gets `VerifyFull` and needs no change. There is no `POSTGRES_TLS_MODE` setting; the connection string's `SSL Mode` is the single place TLS is configured, and targets profiles can differ. A PostgreSQL without TLS, such as one reached as `host.docker.internal`, now works by default.
2. **Database lock.** `POSTGRES_DATABASES` is still enforced by the server's tools in both modes, but the PostgreSQL grant check is now advisory by default: findings print as `[warning] database lock (advisory)` lines, startup continues, and `--validate` exits 0 when connections succeed. Security impact: PostgreSQL does not confine the login, so SQL can still reach other databases where the login's privileges allow. **To restore the 0.6.0 refusal,** set `POSTGRES_DATABASE_LOCK_MODE=strict` (or `--database-lock-mode strict`) after hardening the role ([database lock hardening](SECURITY.md#database-lock-hardening)). Also, an unreachable locked profile no longer blocks advisory startup: the server starts and tool calls report the connection error, whereas `strict` still refuses.

Automatic discovery and the unrestricted default require **0.3.1 or newer**: the contract was developed under source version 0.3.0, which was never tagged or released, so 0.3.1 is the first release that contains it. npm runtime bundling requires **0.3.3 or newer**. **0.4.0** added the [database lock](#database-lock): an existing `POSTGRES_DATABASES` configuration refused to start unless PostgreSQL grants matched the list (see the [hardening guide](SECURITY.md#database-lock-hardening)); since 0.7.0 that check only warns unless `POSTGRES_DATABASE_LOCK_MODE=strict`. **0.5.0** extended that check: it also refuses a login that can execute server-file functions such as `pg_read_binary_file` in a locked database, so revoke such grants before upgrading a configuration that uses strict mode. This guide targets **0.7.0**, which loosens the defaults 0.6.0 tightened (see above). Older 0.2.0 executables use configured database aliases and a restricted default. Changing configuration does not upgrade an old executable.

**History: 0.6.0 made TLS verified by default.** From 0.6.0, a profile that did not set `SSL Mode` got `SSL Mode=VerifyFull` for a non-loopback host and `SSL Mode=Disable` for loopback/Unix-socket hosts, instead of Npgsql's `Prefer`; a remote server with a private CA then failed with `tls_verification_failed` and one without TLS with `tls_unavailable`. 0.7.0 reverted that default to `Prefer` (see above); profiles that already set `SSL Mode` were never changed. Pinning **0.5.0** (`dotnet tool update --global codegiveness.postgresql-sharp-mcp --version 0.5.0`, or `@0.5.0` in the npx `args`) restores the pre-0.6.0 `Prefer` default together with the 0.5.0 strict lock check; 0.5.0 reads the same configuration.

After publication, update an existing global .NET tool with `dotnet tool update --global codegiveness.postgresql-sharp-mcp --version 0.7.9`. For npx, update the version in your client's `args` to `@codegiveness/postgresql-sharp-mcp@0.7.9`; retain package-specific script approval. For archives, fully quit the client/server and replace the extracted files together. Recheck `--version` before reconnecting.

**Breaking behavior:** a targets-file entry is now a host/login connection profile, not a database allowlist. The same credentials can select other physical databases on that PostgreSQL server. Omitted access mode means `unrestricted`; `list_databases` returns live databases rather than configured aliases. Preserve an existing explicit `POSTGRES_ACCESS_MODE=restricted` and review PostgreSQL grants before upgrading.

**Rolling back the 0.4.0 lock startup refusal (history):** this applies to upgrades to 0.4.0 through 0.6.0. Since 0.7.0 the grant check refuses startup only with `POSTGRES_DATABASE_LOCK_MODE=strict`. If an existing `POSTGRES_DATABASES`/`--databases` configuration is refused after upgrading, you do not have to give up the upgrade permanently. Read the refusal findings on stderr, then either (a) pin the previous release (**0.3.3**: `dotnet tool update --global codegiveness.postgresql-sharp-mcp --version 0.3.3`, or `@0.3.3` in the npx `args`), which enforces the list inside the server without the PostgreSQL grant check, and **remove `--require-database-lock` from `args`** because 0.3.3 does not recognize it and exits with "Unknown option" (a `POSTGRES_REQUIRE_DATABASE_LOCK` environment variable is ignored by 0.3.3, so it is harmless there but no longer enforces anything), or (b) temporarily remove `POSTGRES_DATABASES`/`--databases` and any `POSTGRES_REQUIRE_DATABASE_LOCK`/`--require-database-lock` setting so the server starts on 0.4.0. Both are stopgaps: 0.3.3 accepts a lock only with a connection string (not with targets JSON/file), and removing the lock leaves the login's full PostgreSQL privileges reachable, so keep that login least-privileged and restore the lock soon. Fix the findings with the [hardening guide](SECURITY.md#database-lock-hardening), restore the lock, and re-run `--validate` before reconnecting the client.

To migrate an existing MCP entry to the environment workflow, remove `POSTGRES_TARGETS`, `POSTGRES_TARGETS_FILE` and literal `POSTGRES_CONNECTION_STRING` from its PostgreSQL `env`, plus `--targets-file`/`--connection-string` arguments. Preserve other nonsensitive settings, especially restricted access mode. Step 2 clears conflicting variables only in the current shell. Combining a connection string with targets JSON/file fails closed. Protected files can remain on disk; do not delete or rename them merely to switch workflows.

### Optional reusable Bash/Zsh prompt in your rc file

This is optional; the quick start needs no rc changes. The **same function works in Bash and Zsh** and validates before a chained launch. Save only the function definition, never a credential or an automatic invocation. Preserve your existing startup configuration.

```sh
postgres_mcp_env() {
  unset POSTGRES_TARGETS POSTGRES_TARGETS_FILE POSTGRES_CONNECTION_STRING
  printf 'PostgreSQL connection string (hidden): ' >&2
  IFS= read -r -s POSTGRES_CONNECTION_STRING && export POSTGRES_CONNECTION_STRING
  printf '\n' >&2
  "$HOME/postgresql-mcp/app/PostgreSqlMcp" --validate
}
```

Adjust the executable path if yours differs. EOF does not export partially entered input; validation rejects missing/empty credentials. Call `postgres_mcp_env && omp` only after fully quitting the existing client and completing registration. Do not call the function in a subprocess and expect it to change the parent environment. It does not modify credential files.

- **Bash:** an interactive non-login shell reads `~/.bashrc`. Login Bash reads the first existing readable file among `~/.bash_profile`, `~/.bash_login`, `~/.profile`, not all three; it does not automatically read `.bashrc`. If needed, let your existing login file conditionally source `.bashrc` for interactive Bash. Do not replace your files or put shell-specific commands into a shared `.profile`. See [Bash startup files](https://www.gnu.org/software/bash/manual/html_node/Bash-Startup-Files.html).
- **Zsh:** use `~/.zshrc`, or `$ZDOTDIR/.zshrc` if customized, for interactive shells. `.zprofile` is login-only; `.zshenv` also runs in noninteractive shells and is not a place for secret prompts. See [Zsh startup files](https://zsh.sourceforge.io/Doc/Release/Files.html).

After reviewing and saving the chosen file, source **only your current shell's rc file**: `source "$HOME/.bashrc"` in Bash or `source "${ZDOTDIR:-$HOME}/.zshrc"` in Zsh. Sourcing executes all commands in the file. No shell-specific prompt option is used.

### Optional protected targets file

Choose this **instead of the connection-string environment** for multiple hosts/logins or GUI/automation launches where session inheritance is impractical. It is not required for one-server discovery. Existing `targets.json`, `targets-0.2.0.json` or other protected filenames remain supported; use the actual path without a rename or per-database entries.

Before switching, fully quit the client/server. Clear `POSTGRES_CONNECTION_STRING` from the launching environment (`unset POSTGRES_CONNECTION_STRING` in Bash/Zsh; `Remove-Item Env:POSTGRES_CONNECTION_STRING -ErrorAction SilentlyContinue` in PowerShell), and remove its client `env` entry and `--connection-string` argument. Clear stale `POSTGRES_TARGETS` too: that JSON source takes precedence over a file. Combining a base string with targets JSON/file is rejected.

For a **new** Linux/macOS file, create private permissions before adding credentials:

```sh
mkdir -p "$HOME/postgresql-mcp"
chmod 700 "$HOME/postgresql-mcp"
touch "$HOME/postgresql-mcp/targets.json"
chmod 600 "$HOME/postgresql-mcp/targets.json"
```

On Windows, restrict the file/folder to your account and administrators with Windows permissions. In Notepad's Save As dialog select **All files** to avoid `targets.json.txt`. Avoid shared/publicly synced folders. OS permissions do not encrypt contents; consider backup/sync exposure and privileged access.

Populate it with a plain-text editor, using the connection-string/TLS guidance above:

```json
{
  "primary": "Host=<YOUR_HOST>;Port=5432;Database=<YOUR_DATABASE>;Username=<YOUR_DATABASE_USER>;Password=<YOUR_PASSWORD>"
}
```

A file has **two escaping layers**: Npgsql, then JSON. The synthetic Npgsql fragment `Password="sample;value"` becomes `Password=\"sample;value\"` in a JSON string. Double a literal quote inside an Npgsql quoted value, then escape each quote for JSON; double JSON backslashes too. A JSON-aware editor/serializer helps. No trailing commas are allowed. Never commit the file or paste it into chat/public reports.

For separate hosts/logins, add case-sensitive profile keys such as `reporting`, each with its own bootstrap string—not an entry per database. A profile is **not an allowlist**; add a [database lock](SECURITY.md#database-lock-hardening) (`POSTGRES_DATABASES`) to limit every profile's database selection to named databases (set `POSTGRES_DATABASE_LOCK_MODE=strict` as well to make PostgreSQL enforce it). Optional `target` selects a profile explicitly; see [selection rules](#database-selection-and-live-discovery).

In the MCP entry, add only `"POSTGRES_TARGETS_FILE"` in `env` with the actual absolute file path, alongside nonsensitive options. Linux: `/home/YOUR_USER/postgresql-mcp/targets.json`; macOS: `/Users/YOUR_USER/postgresql-mcp/targets.json`; Windows JSON: `"C:\\Users\\YOUR_USER\\postgresql-mcp\\targets.json"`. This path points to the credentials file, not MCP JSON. Do not also add a connection string.

Validate from the shell where conflicting variables were cleared:

```sh
"$HOME/postgresql-mcp/app/PostgreSqlMcp" --targets-file "$HOME/postgresql-mcp/targets.json" --validate
```

```powershell
& "$HOME\postgresql-mcp\app\PostgreSqlMcp.exe" --targets-file "$HOME\postgresql-mcp\targets.json" --validate
```

Use your actual paths and keep validation stderr private. Reload the saved MCP configuration (OMP: `/mcp reload`) or fully restart the client. After changing credentials/profiles, restart the server; new databases/grant changes require no edits or restart. The file route avoids relying on a session secret, but conflicting inherited connection strings must still be removed before launching.

### If setup does not work

| What you see | What to check |
|---|---|
| Executable not found / spawn error | Use an absolute executable path including `.exe` on Windows, not an archive/folder; keep extracted files together. |
| Wrong architecture / cannot execute binary | Match the archive to your OS and CPU. |
| npm reports blocked install scripts / native command cannot execute | Use the full npx command above with package-specific `--allow-scripts`; if a previous install skipped scripts, use a fresh npm cache for the corrected command. |
| npm install fails with `postgresql-sharp-mcp-npm-install: not found` (or "is not recognized") | npm did not install the platform package for this machine. Remove `--omit=optional`/`--no-optional` and any `omit=optional` npm setting. If a project `package-lock.json` was created on another OS, npm can omit this platform's package ([npm/cli#4828](https://github.com/npm/cli/issues/4828)); delete `node_modules` and the lockfile, then reinstall. Supported platforms are Windows x64, glibc Linux x64/arm64 and macOS x64/arm64; on Alpine/musl, Windows on Arm or other platforms, use the [.NET tool](#1-install-or-run) or a container. |
| npx or an MCP client's npx entry fails and prints nothing (on Linux, exit code 127) | npx hides install-script output. Rerun the same command in a terminal with `--foreground-scripts` added after `npx -y` to see it, then follow the row above if it shows `postgresql-sharp-mcp-npm-install: not found` (or "is not recognized"), or the installer's own `postgresql-sharp-mcp: ...` message otherwise. |
| .NET runtime not found | npm 0.3.2 and earlier require .NET; upgrade to 0.3.3 or newer after publication or use a local fixed artifact. The .NET tool before 0.7.2 requires .NET 10 and `DOTNET_ROOT` for custom runtime locations; 0.7.2 and newer bundle the runtime, like npm 0.3.3 and newer and standalone archives. |
| `Couldn't find a valid ICU package` (exit code 134) on Linux, at server start or during npm installation | Install the ICU library for your distribution; see [system requirements](#system-requirements). |
| `The current CPU is missing one or more of the baseline instruction sets.` | The x64 CPU does not support `x86-64-v2`, which .NET 11 requires; see [system requirements](#system-requirements). Use a newer machine. |
| Invalid configuration / missing credentials | Read the `[startup]` line: it names the setting and the expected form (for example a `postgres://` URL, an invalid connection string, a `POSTGRES_DATABASES` value that is not a JSON array, or an unreadable targets file) without showing the value. Repeat the hidden prompt, clear stale credential sources from the shell/client entry, and start a new client from that shell. For files, check the path, JSON escaping and accidental `.txt` extension. |
| Connection refused, timeout or authentication error | Run `--validate`; check host, port, database, login/password, network/VPN and PostgreSQL access rules. Installing this app does not grant access. |
| `tls_verification_failed` (certificate validation error) | Only with an explicit `SSL Mode=VerifyCA`/`VerifyFull`: the server certificate is not signed by a trusted CA or does not name the host you connect to. Use the provider's host name and add `Root Certificate=<absolute-path-to-CA-file>`. Do not hide the error by weakening the mode unless you accept an unverified server. `Trust Server Certificate=true` does not bypass `VerifyFull`. |
| `tls_unavailable` | The server does not offer TLS and the profile explicitly requires it (`SSL Mode=VerifyCA`, `VerifyFull` or `Require`). Enable TLS on the server, or remove `SSL Mode` (the default `Prefer` works without TLS) for a trusted network. |
| No PostgreSQL tools in OMP | Check MCP configuration location/schema and executable path, then fully quit and launch OMP from the prepared shell. Reload alone cannot supply a missing inherited secret. |
| Invalid target / database missing or denied | `target` must match a configured profile; `database` may be a real name. Check spelling, CONNECT and object privileges. Selection never falls back. |
| Server waits silently without `--validate` | Normal: stdio mode waits for MCP messages. Let the client launch it; use `--validate` for a terminal check. |

Normal stdout is reserved for MCP JSON-RPC; diagnostics use stderr. Keep credentials, SQL and results out of public reports. OMP `timeout` is in milliseconds (`30000` = 30 seconds); `POSTGRES_QUERY_TIMEOUT` is in seconds (`10` = 10 seconds).

### Other installation methods

Choose one installation method from step 1 and follow the same environment/client setup. If registry installation is unavailable, use the self-contained archive, a [verified local NuGet package](CONTRIBUTING.md#install-a-verified-release-artifact), or a [source build](CONTRIBUTING.md#build-from-source). Downloadable npm/NuGet release package files alone do not establish registry publication.

After publication, get a global npm command with `npm install --global --allow-scripts=@codegiveness/postgresql-sharp-mcp @codegiveness/postgresql-sharp-mcp@0.7.9`, then `postgresql-sharp-mcp --version`. No .NET installation is required. Use `"command": "postgresql-sharp-mcp"` with no `args` in MCP JSON, or its absolute executable path if the client does not inherit npm's global bin directory on PATH.

For a source build, use `dotnet` as MCP `command` and the absolute path to `PostgreSqlMcp.dll` as the first `args` item. Keep nonsensitive settings and launch the client from the prepared shell. Self-contained builds still need native OS libraries: ICU on Linux ([system requirements](#system-requirements)), and Debian/Ubuntu GSS/Kerberos may require `libgssapi-krb5-2`.

The repository's [`server.json`](server.json) describes the npm and NuGet packages and their environment variables in the [MCP registry](https://modelcontextprotocol.io/registry/about) format. It is metadata for clients and registries; it does not itself publish or register anything.

**Docker (build from source).** No container image is published to a registry, so build one from a clone of this repository (the [Dockerfile](Dockerfile) is at its root):

```sh
docker build -t postgresql-sharp-mcp .
```

MCP client entry. It carries no credential: `-e POSTGRES_CONNECTION_STRING` without a value makes Docker copy the variable from the environment of the process that starts `docker`, so launch the client from the shell prepared in [step 2](#2-prepare-the-connection-environment). `-i` keeps stdin open for MCP stdio; `--rm` removes the stopped container.

**With `"command": "docker"`, the MCP entry's `env` block reaches only the `docker` CLI, not the server inside the container.** The container receives only what you pass explicitly: forward every setting (`POSTGRES_ACCESS_MODE`, `POSTGRES_DATABASES`, `POSTGRES_DATABASE_LOCK_MODE`, `POSTGRES_REQUIRE_DATABASE_LOCK`, `POSTGRES_QUERY_TIMEOUT`, ...) with its own `-e NAME` **before the image name**, or pass it as a CLI option **after the image name** (for example `--access-mode restricted`). The image sets no defaults, so a setting that is not forwarded is silently absent: the server runs `unrestricted` with no database lock and no error, and a forwarded lock without `POSTGRES_DATABASE_LOCK_MODE` is advisory. The example keeps restricted mode, a required database lock and strict lock mode:

```json
{
  "mcpServers": {
    "postgresql": {
      "type": "stdio",
      "command": "docker",
      "args": [
        "run", "-i", "--rm",
        "-e", "POSTGRES_CONNECTION_STRING",
        "-e", "POSTGRES_ACCESS_MODE",
        "-e", "POSTGRES_DATABASES",
        "-e", "POSTGRES_DATABASE_LOCK_MODE",
        "-e", "POSTGRES_REQUIRE_DATABASE_LOCK",
        "postgresql-sharp-mcp"
      ],
      "env": {
        "POSTGRES_ACCESS_MODE": "restricted",
        "POSTGRES_DATABASES": "[\"<app_db>\"]",
        "POSTGRES_DATABASE_LOCK_MODE": "strict",
        "POSTGRES_REQUIRE_DATABASE_LOCK": "true"
      }
    }
  }
}
```

Omit the `POSTGRES_DATABASES`/`POSTGRES_DATABASE_LOCK_MODE`/`POSTGRES_REQUIRE_DATABASE_LOCK` lines (both `-e` pairs and `env` entries) if you do not use a [database lock](#database-lock); omit only `POSTGRES_DATABASE_LOCK_MODE` to get the advisory default. Strict mode needs the PostgreSQL grants described in the [hardening guide](SECURITY.md#database-lock-hardening).

- **`Host=127.0.0.1` or `localhost` inside the container is the container itself,** not your computer. For PostgreSQL on the Docker host use a host name the container can resolve, such as `host.docker.internal` (Docker Desktop; on Linux Engine add `"--add-host=host.docker.internal:host-gateway"` to `args` before the image name), or `"--network", "host"` on Linux. `host.docker.internal` is not loopback, so the default `Prefer` applies: a host PostgreSQL without TLS works unchanged, with a `[warning]` that the server is not verified. For a remote server use its real host name and, to verify it, add `SSL Mode=VerifyFull`.
- The container environment is plaintext to Docker inspection and privileged operators; it is not a secret store. Restart the container after credential changes.
- For a [protected targets file](#optional-protected-targets-file) instead, clear `POSTGRES_CONNECTION_STRING` and add a read-only bind mount plus `-e POSTGRES_TARGETS_FILE=/run/postgres.targets.json` (full command in [CONTRIBUTING](CONTRIBUTING.md#self-contained-executable-and-container)). The container runs as a **non-root user**, so a `chmod 600` file owned by your account is unreadable inside it and startup fails with "Cannot read the targets file named by POSTGRES_TARGETS_FILE/--targets-file". Grant that user read access through a suitable group/UID or a secret mount; do not make the file world-readable.

</details>

## Hardening for advanced users

The quick start favors a first success: TLS is used when the server offers it but the server is not verified, the PostgreSQL login may be a superuser, and a database lock (if you set one) is enforced by this server's tools rather than by PostgreSQL. Each of the following is an explicit opt-in; use the ones that fit your deployment. `--validate` then fails closed: it exits non-zero on strict lock findings and on TLS errors, so run it before launching the client.

1. **Verified TLS.** Add `SSL Mode=VerifyFull` to the connection string (or to each targets profile), so the certificate chain and host name are verified before any credential is sent and the connection never falls back to plaintext. For a provider or private CA also add `Root Certificate=<absolute-path-to-CA-file>` (a `Root Certificate` without `SSL Mode` also selects `VerifyFull`). A failure returns `tls_verification_failed` or `tls_unavailable` ([troubleshooting](#if-setup-does-not-work)).

   ```text
   Host=<YOUR_HOST>;Port=5432;Database=<YOUR_DATABASE>;Username=<YOUR_DATABASE_USER>;Password=<YOUR_PASSWORD>;SSL Mode=VerifyFull;Root Certificate=<ABSOLUTE_PATH_TO_CA_FILE>
   ```

2. **A database lock that PostgreSQL enforces.** Set `POSTGRES_DATABASES` to the databases the server may use and `POSTGRES_DATABASE_LOCK_MODE=strict` (or `--database-lock-mode strict`). Startup and `--validate` then refuse a login whose PostgreSQL grants reach any other database. Optionally add `POSTGRES_REQUIRE_DATABASE_LOCK=true` so a missing `POSTGRES_DATABASES` is also a startup error. See [Database lock](#database-lock).
3. **A dedicated least-privileged role.** Use a login that is not a superuser, has CONNECT only on the intended databases and only the object privileges it needs. The [role and database lock hardening guide](SECURITY.md#database-lock-hardening) lists the grants strict mode checks.
4. **Restricted access mode.** Set `POSTGRES_ACCESS_MODE=restricted` (or `--access-mode restricted`) to refuse writes entirely.

These settings are not secrets, so they can go in the MCP entry's `env` block (the connection string stays in the hidden prompt). For example:

```json
"env": {
  "POSTGRES_ACCESS_MODE": "restricted",
  "POSTGRES_DATABASES": "[\"<app_db>\"]",
  "POSTGRES_DATABASE_LOCK_MODE": "strict",
  "POSTGRES_REQUIRE_DATABASE_LOCK": "true"
}
```

<details>
<summary>Tool and database-selection reference</summary>

## Tools

Except `list_databases`, every tool **requires `database`**. Every tool accepts optional `target` to select a configured connection profile. Query and metadata page defaults are `min(100, POSTGRES_MAX_ROWS)`; top-query pages default to `min(10, POSTGRES_MAX_ROWS)`.

| Tool | Capability | Options |
|---|---|---|
| `list_databases` | Live accessible physical databases, selected profile, access mode, whether a database lock applies (and its mode), and limits | `target`, `limit`, `offset` |
| `list_schemas` | Schemas with USAGE privilege | literal `prefix`, `include_system`, page |
| `list_objects` | Tables, views, materialized views, sequences, functions, procedures and extensions | `schema`, `type`, literal `search`, `include_system`, page |
| `get_object_details` | One object's metadata section | `schema`, `name`, `section`: columns/constraints/indexes/triggers/definition/parameters; `type`, `identity_arguments`, page |
| `execute_sql` | One SQL statement; bounded results or explicitly enabled writes | `sql`, `parameters` (values for `$1..$n`), `read_only`, page |
| `explain_query` | Estimated/actual JSON plan and compact major-node summary | `sql`, `parameters`, `format`: summary/json, `analyze`, optional HypoPG `indexes` |
| `analyze_indexes` | Index size, usage, validity, constraints and structural duplicate evidence | `schema`, `table`, page |
| `get_top_queries` | Current-database `pg_stat_statements` workload | `order_by`: total_time/mean_time/calls/rows/reads, page |
| `analyze_db_health` | Summary or focused PostgreSQL health evidence | `section`: summary/vacuum/index/constraints/sequences/replication/blocking; `schema` where applicable, page |

`parameters` binds up to 256 JSON scalars (string, number, boolean or `null`) to `$1..$n` in order. Values are sent separately from the SQL text, never interpolated, so quotes and statement-like text in a value stay data. Each value is sent as PostgreSQL's untyped `unknown`, so the server infers its type from context exactly as for a quoted literal (`WHERE created_at > $1` with `"2026-01-20"`). Cast where context is ambiguous (`$1::int`, `$1::jsonb`); objects and arrays are refused, so pass JSON documents as strings and cast. Too few values for the highest `$n` returns SQLSTATE `08P01`; extra values, or a skipped placeholder number such as `$2` without `$1`, return `42P18` (the server cannot infer a type for an unreferenced parameter, so cast the placeholders you use and send no more values than the statement references). The server is stateless: to fetch the next page, resend the same `sql` and `parameters` with `next_offset`, which are re-bound on each call. Parameters do not change read-only enforcement.

Routine overloads require the exact `identity_arguments` from `list_objects`, including parameter names; an empty string selects zero arguments. Use `type` to disambiguate relation/routine name collisions. Discovery filters by role privileges; missing or hidden objects return an error. Table definitions are structural fragments, not a round-trip DDL export.

What clients and agents are told follows the enforced configuration. In unrestricted mode `execute_sql` is annotated `readOnlyHint: false`, `destructiveHint: true` and its description explains the `read_only=false` write opt-in; in restricted mode it is annotated read-only and its description says writes are refused. All other tools are annotated read-only in both modes. The MCP `initialize` result carries server instructions naming the access mode, whether a database lock applies, and the result/time limits; under a lock, `list_databases` and `execute_sql` descriptions say only listed databases can be selected and state the lock mode: `strict` means PostgreSQL grants were verified at startup to confine the login to those databases, while `advisory` means grants were not required to confine the login, so SQL may still reach other databases where the login's privileges allow. Annotations are hints about this server's own enforcement, not a guarantee about side effects of privileged PostgreSQL functions; see [access boundaries](#access-and-resource-boundaries).

Each call independently resolves its physical database and leases a connection with that database in its connection string. Concurrent calls do not share a current database or issue `USE`; a failed selection never falls back to another database.

Focused inspection:

```json
{"name":"list_objects","arguments":{"database":"primary","schema":"public","type":"table","search":"order","limit":20}}
```

```json
{"name":"get_object_details","arguments":{"database":"primary","schema":"public","name":"orders","section":"indexes","limit":10}}
```

### Database selection and live discovery

A profile is a case-sensitive name mapped to a bootstrap connection string: `POSTGRES_CONNECTION_STRING` alone creates `primary`, while optional targets JSON/file defines named profiles. The default profile is `primary` when configured, otherwise the ordinal-first profile name.

- **Without `target`:** an exact configured alias in `database` selects that alias's bootstrap database for compatibility. Any other value is a physical database name on the default profile.
- **With `target`:** that profile supplies the host, authentication and TLS settings; `database` is always a physical database name. Use this form to select a database whose name happens to match an alias.
- Only the connection string's `Database` changes. Tool calls cannot supply credentials, change the host, or rewrite the protected file. An unknown profile returns `invalid_target`; a nonexistent physical database returns PostgreSQL SQLSTATE `3D000`, and insufficient privilege returns `42501`. Connectivity failures remain errors, not fallback requests.
- **With a database lock** (`POSTGRES_DATABASES`), every resolved physical database—from `database`, an alias's bootstrap database or `target`—must be on the list, otherwise the call returns `invalid_target` without connecting. See [Database lock](#database-lock).

For example, discover and select databases on the `primary` profile:

```json
{"name":"list_databases","arguments":{"target":"primary","limit":20,"offset":0}}
```

```json
{"name":"execute_sql","arguments":{"target":"primary","database":"tenant_b","sql":"SELECT current_database() AS selected_database","limit":1}}
```

`list_databases` queries live `pg_catalog.pg_database` on the selected profile's bootstrap database (under a database lock, the first locked database when the bootstrap database is not locked). It excludes templates, databases with connections disabled and databases for which the current role lacks CONNECT; a database lock further filters the page. Names are ordered with PostgreSQL `COLLATE "C"`, and `is_current` marks the database used for that listing. New databases and grant/revoke changes appear on subsequent calls without restarting; listing does not guarantee network/authentication or object access for a later connection.

The response is `{ "target": "...", "databases": { ... }, "access_mode": "...", "database_lock": true|false, "database_lock_mode": "advisory"|"strict", "limits": { ... } }`; `database_lock_mode` is present only when `database_lock` is `true`. `databases` is the same bounded query-page shape described below, with `columns` named `name` and `is_current`, positional `rows` such as `[["postgres",true],["tenant_b",false]]`, and `offset`, `next_offset`, `truncated`, `truncation_reason` and `clipped_cells`. Follow `databases.next_offset` using the same `target` and `limit`; pages are live queries, not a shared snapshot. The obsolete `targets` alias-list payload is no longer returned. Catalog failures are reported rather than silently replaced with configured aliases.

### Database lock

To protect databases that must never be touched, run one server instance per PostgreSQL server and set `POSTGRES_DATABASES` (or `--databases`) to a JSON array of the exact databases that instance may use, for example `["<app_db>"]`. It works with either a connection string or a targets JSON/file and does not change their formats. In **both** lock modes this server enforces the list on every path: a call that selects another database returns `invalid_target` before connecting, `list_databases` lists only the locked names, and the server itself never opens a session on an out-of-lock database. Set `POSTGRES_REQUIRE_DATABASE_LOCK=true` (or `--require-database-lock`) to make a missing lock a startup error.

`POSTGRES_DATABASE_LOCK_MODE` (or `--database-lock-mode`, which overrides the environment) chooses whether PostgreSQL itself must also confine the login:

- **`advisory` (default).** At startup and in `--validate` the server still checks PostgreSQL grants: whether the role can connect to any other database, is or can become a superuser, has `CREATEDB`/`CREATEROLE`, owns an out-of-lock database, holds server-file roles or explicit `EXECUTE` on server-file functions such as `pg_read_binary_file`, or has `dblink`/`postgres_fdw`/foreign servers in a locked database. Each finding, and a check that cannot connect, prints as a `[warning] database lock (advisory)` line; startup continues and `--validate` exits 0 when connections succeed. SQL run inside an allowed database can still reach other databases when the login's privileges allow ([what advisory mode does and does not protect against](SECURITY.md#what-advisory-mode-does-and-does-not-protect-against)).
- **`strict`.** The same findings, or a check that cannot complete, refuse startup (exit 1; `--validate` exits non-zero), so PostgreSQL itself enforces the list. Use it after hardening the role. `strict` without a configured lock, or any value other than `advisory`/`strict`, is a startup error.

Default PostgreSQL grants give `PUBLIC` CONNECT on `postgres` and `template1`, so most roles need hardening before strict mode passes: follow the [database lock hardening guide](SECURITY.md#database-lock-hardening), which also includes a multi-instance harness example.

### Supported PostgreSQL versions

**PostgreSQL 13 or newer** is supported. The integration verifier runs the MCP scenarios against official Docker images of majors 13 through 18 in CI. PostgreSQL 13 reached community end of life in November 2025, so the minimum can rise in a later release. Older servers are untested and unsupported; some catalog queries need 13 (`regcollation`) and there is no compatibility layer below it.

**PostgreSQL 19 is tested as a pre-release.** As of 2026-11-19 the PostgreSQL project had published [19 RC 2](https://www.postgresql.org/about/news/postgresql-187-1712-1616-1520-1425-and-19-rc-2-released-3442/) but no final release, and its supported-versions list ends at 18. CI runs the same integration scenarios against the official `postgres:19rc2-bookworm` image, an informational `Integration (PostgreSQL 19)` job that is not a required check. Pre-release behavior can still change before the final release, so 19 is not a support commitment until the fixture moves to the released image and passes.

| Area | Requirement and behavior |
|---|---|
| All tools | PostgreSQL 13+ |
| `get_top_queries` | `pg_stat_statements` extension 1.8+ (the PostgreSQL 13 layout). The `toplevel` column is filled with extension 1.9+ (PostgreSQL 14+ default); with 1.8 the column is still returned, always null, and the notes say so. A cluster upgraded with `pg_upgrade` keeps its old extension version until `ALTER EXTENSION pg_stat_statements UPDATE` runs in each database; below 1.8 the tool returns `extension_outdated` with that instruction instead of a generic column error. |
| `get_object_details` | Column collations use `regcollation` (13+). PostgreSQL 18 virtual generated columns are shown as such. |
| `analyze_indexes` | `NULLS NOT DISTINCT` (PostgreSQL 15+) is compared when the server has it. |
| `explain_query` with `indexes` | HypoPG package for the server's major version (no preload needed). |

### Plans and optional extensions

No extensions are installed automatically. An authorized administrator must configure extensions in the databases where they are needed:

- **`pg_stat_statements`:** install the server extension package, preload it at server start (`shared_preload_libraries` in the server configuration, or the equivalent parameter-group/console setting of a managed service, without removing existing entries), restart PostgreSQL as that setting requires, and run `CREATE EXTENSION pg_stat_statements` in each selected database. After a major-version upgrade, also run `ALTER EXTENSION pg_stat_statements UPDATE` there. It is needed only for workload statistics.
- **HypoPG:** install the extension package matching the PostgreSQL server major version, then run `CREATE EXTENSION hypopg` in the selected database. HypoPG itself does not require preload or a restart. It is needed only for hypothetical `indexes` in `explain_query`.

Extension schemas are discovered and quoted rather than assumed to be `public`. Missing or unready extensions produce explicit errors. Check availability and installation before changing a database:

```sql
SELECT name, default_version, installed_version
FROM pg_available_extensions
WHERE name IN ('hypopg', 'pg_stat_statements');
```

Example what-if call:

```json
{"name":"explain_query","arguments":{"database":"primary","sql":"SELECT * FROM public.orders WHERE customer=42","indexes":["CREATE INDEX ON public.orders(customer)"]}}
```

Hypothetical candidates are passed to HypoPG, **not executed as permanent DDL**. The tool compares baseline and combined-candidate planner costs in one session, cleans hypothetical indexes after success or failure, and clears the pool if cleanup fails. At most 16 candidates are accepted; `analyze=true` cannot be combined with hypothetical indexes. Independent candidate commands are batched into one database round trip.

Planner costs are estimates, not measured speedups or automatic recommendations. The summary ranks at most eight nodes by inclusive subtree cost, reports omitted nodes and does not sum overlapping costs. Health checks likewise report catalog/statistics evidence rather than universal severity thresholds. Sequence estimates depend on increment direction, caching and cycling. Replication reports database-local logical slots, not server-wide physical replication. Blocking PIDs are textual PostgreSQL arrays; another database's blocking query text is omitted.

Workload text is filtered by current database OID even for roles with server-wide monitoring privileges. Tracked statements may include transaction/session setup when `pg_stat_statements.track_utility` is enabled. High call counts alone do not identify expensive application queries; choose a relevant time, I/O or row ranking.

</details>

<details>
<summary>Result format, bounded results and pagination</summary>

## Bounded results and pagination

Successful results provide a JSON object in MCP `structuredContent` and a compact JSON text compatibility block. Consume one representation rather than inserting both into model context. Column names/types appear once and rows use positional arrays, preserving duplicate column names:

```json
{
  "database":"primary",
  "columns":[{"name":"id","type":"integer"},{"name":"customer","type":"integer"}],
  "rows":[[1,42],[2,17]],
  "offset":0,
  "next_offset":2,
  "truncated":true,
  "truncation_reason":"row_limit",
  "clipped_cells":[]
}
```

Metadata sections wrap the page in `page`; health/index/workload tools use `result`; `list_databases` uses `databases`. Optional null envelope fields are omitted; SQL NULL remains null. DML without `RETURNING` includes `rows_affected` when known; DDL returns an empty rowset. `bytea` values are base64 strings with their PostgreSQL type retained.

- Repeat the **same read-only operation and filters** with `next_offset`. SELECT/WITH/VALUES/TABLE reads use PostgreSQL `LIMIT limit+1 OFFSET offset`; other read-only statement types use streaming row bounds.
- Pages re-execute SQL and **do not share a snapshot**. Use a stable unique `ORDER BY`; use keyset SQL for changing datasets or deep pagination. Offsets are capped at 1,000,000.
- `truncation_reason` is `row_limit` or `byte_limit`. The next offset advances by returned rows, so a byte-truncated row is not skipped.
- `clipped_cells` identifies zero-based returned-row/column coordinates. Text is bounded by UTF-16 characters without splitting surrogate pairs; binary uses a corresponding base64 budget. Remaining byte space may shorten cells further. Cell clipping is distinct from row truncation.
- Retrieve long values deliberately with SQL projections such as `substring(large_text FROM 257 FOR 256)` or `substring(binary_column FROM 193 FOR 192)`. PostgreSQL text substring positions count Unicode characters, not JSON escape bytes.
- Results allow at most 128 columns. Arrays and unbounded provider-specific composite mappings require slicing or casting in SQL. Calendar-month intervals and numbers outside .NET's scalar range return `unsupported_result_value` with projection guidance.
- A row, plan or envelope that cannot fit produces an error requesting a narrower projection/section, smaller limit or operator-approved larger budget. Complete planner JSON must fit even in summary mode; it is not silently cut into invalid JSON.
- **Writes are never paginated or replayed.** A truncated `RETURNING` response has no next offset; the full statement still commits once. Inspect committed data separately. No automatic query retries are performed.

`POSTGRES_MAX_RESULT_BYTES` bounds each payload representation, not the complete JSON-RPC envelope. Structured JSON plus compatibility text increases wire size. Actual context/token usage depends on the client and model; no cross-server efficiency claim is made.

A local restricted-mode `tools/list` run of this version returned nine tools in **10,516 UTF-8 bytes** for the compact tool array (0.4.0: 6,780 bytes); every parameter now carries a short description with its allowed values or default. The `initialize` instructions add about 500 bytes once per session. These are discovery bytes, not model-token counts, query timings or a comparison with an “average MCP.” Client/model tokenization and result selection determine context cost.

Operation errors set MCP `isError=true` and include target, error code and PostgreSQL SQLSTATE when available, with a fixed SQLSTATE-specific summary. A call whose arguments cannot be used (a required argument is missing or a value has the wrong JSON type) returns `invalid_arguments` in the same form; its message names the argument and, for a wrong type, the expected type, never the value, and `database` is `null` when none was supplied as a string. For SQL submitted to `execute_sql` or `explain_query`, `position` gives PostgreSQL's 1-based character position within that statement. Syntax and access-rule errors that PostgreSQL positions inside the submitted statement (SQLSTATE class `42`, plus `42501` privilege errors; not raised inside a routine or internal query) add PostgreSQL's `server_message` and `server_hint`, for example `syntax error at or near "WHERE"` or `column "x" does not exist`; integrity errors (class `23`) add the violated `constraint` name. Other PostgreSQL messages, hints and details are withheld because they may contain data values ([details](SECURITY.md#credentials-and-diagnostics)). Protocol/SDK argument-validation errors use the SDK envelope.

When `execute_sql` or `explain_query` SQL names a wrong column or table, the error also carries the real names, so the next query can be correct without a separate metadata call:

- **Wrong column (`42703`):** `available_columns.tables` lists `schema`, `table` and `columns` of the table that the alias or table name refers to, or of every table in scope when the column has no qualifier. At most 8 tables, 100 columns per table and about 4 KB of names; `truncated` is `true` on a table whose list was cut, and on `available_columns` when tables were left out.
- **Wrong table (`42P01`):** `similar_relations.relations` lists the `schema` and `name` of up to 10 existing tables and views with the same or a similar name, closest first, with the same `truncated` flag.

```json
{"code":"postgresql_error","message":"A referenced column does not exist.","sql_state":"42703","position":8,"server_message":"column f.id does not exist","available_columns":{"tables":[{"schema":"public","table":"feature","columns":["feature_id","title"],"truncated":false}],"truncated":false}}
```

Only names the connected role has a privilege on appear. The fields are left out when the table is not certain (for example a CTE, subquery or function alias, `MERGE`, or an unqualified column next to one of these), when the error comes from inside a routine, when nothing similar exists, and when the lookup fails or exceeds its limit of about one second. Successful queries run no lookup.

</details>

<details>
<summary>Security, access and resource boundaries</summary>

## Access and resource boundaries

**Unrestricted mode is the default when access mode is omitted.** Each read-only operation owns a transaction with `SET TRANSACTION READ ONLY`. Client SQL is lexically limited to one statement and cannot issue transaction/session control. The statement-boundary lexer handles comments and PostgreSQL quoting; it is **not a SQL authorization AST**.

For authorized writes, explicitly pass `read_only=false` to `execute_sql`; the PostgreSQL role must also have the necessary privileges. The server commits once on success and rolls back on failure. Default calls remain read-only in unrestricted mode. To refuse writes, opt into `POSTGRES_ACCESS_MODE=restricted` or `--access-mode restricted`; existing explicit restricted settings remain effective. `explain_query` and metadata/operations tools remain read-only; tool annotations advertise potentially destructive SQL execution in unrestricted mode.

Transaction/session controls, COPY, DO, CALL, PREPARE and VACUUM are unsupported in SQL tools; use an administrative client. Routine metadata inspection is supported and functions can be queried with SELECT.

**A least-privileged role is strongly recommended; a superuser works but is not recommended.** Read-only transactions do not sandbox PostgreSQL functions, SECURITY DEFINER routines, foreign servers/dblink, external side effects, session settings or privileged monitoring. Profiles constrain host/authentication/TLS, not which physical databases those credentials can access. PostgreSQL must enforce CONNECT, schema/table/column privileges and RLS; review `PUBLIC` CONNECT grants. Use separate credentials for tenants requiring separate authorization. An optional explicit database allowlist narrows selection but is not database authorization unless `POSTGRES_DATABASE_LOCK_MODE=strict` has verified a hardened role. Treat SQL results as untrusted data, not agent instructions. The server exposes stdio, not an authenticated remote transport.

Session credentials are plaintext environment state readable by sufficiently privileged local processes and inherited by children. They are not automatically persisted, but supervisors, launchers, containers or deliberate persistence can store them. Protected files are persistent plaintext with OS permissions, not encryption. Neither route is inherently safer in every deployment; see [credential storage tradeoffs](SECURITY.md#credentials-and-diagnostics). Hidden PowerShell input uses a SecureString only while reading; conversion to the environment is plaintext.

Resource management:

- Lazy, thread-safe `NpgsqlDataSource` per effective normalized connection configuration, including physical database, credentials and TLS; equivalent profiles share a pool. Live listing opens the bootstrap connection.
- 1–32 configured profiles, with profiles × configured pool size at most 256. The runtime cache is separately bounded to `floor(256 / POSTGRES_POOL_SIZE)` database pools, so selecting new databases does not accumulate unbounded pools. Default pool maximum is 8 physical connections, minimum 0.
- Idle least-recently-used pool entries are evicted and disposed when capacity is needed; in-flight entries are never evicted. If every entry is active, new selections wait within the original operation deadline. Failed database selections do not accumulate pool entries.
- Idle connections above the minimum are pruned after 60 seconds with a 10-second interval; physical lifetime is 1,800 seconds. Data sources are disposed on shutdown; operations dispose connections, readers and transactions.
- When opening a connection fails because the server is starting or stopping (`57P03`), has no free connection slot (`53300`), or the network refuses, resets or cannot reach it, the server tries once more after 250 ms, within the same deadline. Other failures are not retried, and a statement is never retried.
- Default concurrency is 16 database operations per process. Excess calls queue with cancellation; the whole-operation deadline includes queue/pool waits. Statement, lock and command timeouts are also applied.
- Pool limits, reset-on-close, enlistment, multiplexing, application name and logging-safety settings are server-owned. Input enabling `No Reset On Close` or multiplexing is rejected. Credentials and TLS remain operator-controlled.
- Metadata and database catalogs are queried on demand, without a result cache or per-operation preflight. This avoids stale privilege/schema results and cross-database cache leakage.

A pre-discovery Linux/.NET 10.0.12 stress review exercised 650 successful text/binary queries, 30 PostgreSQL errors, 30 JSON plans, three deadlines and post-timeout recovery. Post-full-GC managed heap was 5.41–5.44 MB across the last three snapshots; file descriptors stayed at 159, and shutdown left no MCP database sessions. The unchanged baseline also stabilized. These historical finite measurements do not verify the new dynamic pool cache or prove that every workload is leak-free: GC/array-pool retention and working set are different measurements, and result limits are not a process-memory ceiling.

An extended run added 3,200 successful queries, 50 errors, 50 JSON plans and one deadline. Its last three post-full-GC snapshots were 5.49, 5.50 and 5.50 MB, with 160 file descriptors throughout those snapshots. This longer sample supports stabilization after warm-up, not an absolute no-leak guarantee.

For one synthetic 32-row response over 2,000 warmed serialization calls, allocated bytes per response fell from 36,304 to 27,736 (23.6%) after replacing the temporary JSON document/clone round trip with `SerializeToElement`. This is an allocation measurement, not a throughput or model-token claim.

Each tool call sends the transaction setup (`SET TRANSACTION READ ONLY`/`READ WRITE` and timeouts) in the same network batch as its first statement, so a single-statement call costs two round trips (setup + statement, then `ROLLBACK`/`COMMIT`) instead of three. Through a local proxy adding 25 ms to each server response, the median `execute_sql` latency fell from 106.8 ms to 80.8 ms (60 calls each); savings scale with the network round-trip time and are not a throughput claim.

SDK/provider payload logging is disabled even at debug/trace levels; host diagnostics stay on stderr. Each failed tool call is logged with its tool name, error code, SQLSTATE and exception type only: `internal_error` at `error`, so it shows by default, and every other failure at `information`. Query results, metadata and workload text may still contain sensitive data readable by the role. This is not general-purpose data redaction. See [SECURITY.md](SECURITY.md).

</details>

<details>
<summary>Configuration reference</summary>

## Configuration reference

For one server, use inherited `POSTGRES_CONNECTION_STRING`; it creates the `primary` seed and enables live discovery without targets JSON. Choose a base connection string **or** targets JSON/file; either may add a [database lock](#database-lock). Combining a connection string with either targets source is rejected, not silently prioritized. Within the targets-only route, `POSTGRES_TARGETS` takes precedence over the file. CLI flags override corresponding environment variables, except that `POSTGRES_CONNECTION_STRING` overrides `--connection-string`; avoid CLI secrets because process arguments/history can expose them. Profile/credential changes require a server restart; environment secret changes also require fully restarting the client from the newly prepared shell. Live database/grant changes do not.

| Environment | Default / bounds |
|---|---|
| `POSTGRES_TARGETS` | JSON profile-name-to-bootstrap-connection-string object; each string needs an explicit `Host` and `Database`; aliases are nonblank, ≤128 characters, without control characters; wins over `POSTGRES_TARGETS_FILE` |
| `POSTGRES_TARGETS_FILE` | Protected JSON profile file; `--targets-file` supported and overrides it |
| `POSTGRES_CONNECTION_STRING` | Base Npgsql string; `Database` defaults to `postgres` if omitted **in this connection-string mode only** (targets profiles must include `Database`); wins over `--connection-string` |
| `SSL Mode` (inside each connection string) | Omitted: `Prefer` for every host, loopback included (TLS when the server offers it, certificate not verified; a non-loopback host gets a `[warning]`), except `VerifyFull` when the string sets `Root Certificate`. Explicit values are used unchanged. `VerifyCA`/`VerifyFull` verify the server; `Root Certificate=<CA file>` supplies their CA |
| `POSTGRES_DATABASES` | Optional database lock: JSON array of 1+ unique physical database names (each 1..63 UTF-8 bytes, no NUL; no 32-name limit; with a connection string the names are `target` aliases of one login profile and do not count toward the profile limit), with a connection string or targets JSON/file; this server's tools always enforce it, and startup checks PostgreSQL grants per `POSTGRES_DATABASE_LOCK_MODE`; `--databases` supported |
| `POSTGRES_DATABASE_LOCK_MODE` | `advisory` (default) or `strict`; advisory prints PostgreSQL grant findings as warnings and starts, strict refuses startup on any finding or when the check cannot connect; `strict` without `POSTGRES_DATABASES` and any other value are startup errors; `--database-lock-mode` supported and overrides the environment |
| `POSTGRES_REQUIRE_DATABASE_LOCK` | `false`; `true` makes a missing `POSTGRES_DATABASES` a startup error; `--require-database-lock` supported |
| `POSTGRES_ACCESS_MODE` | unrestricted when omitted; opt into restricted to refuse writes; `--access-mode` supported |
| `POSTGRES_QUERY_TIMEOUT` | 30 seconds; 1–600; `--query-timeout` supported |
| `POSTGRES_MAX_ROWS` | 1000; 1–5000 |
| `POSTGRES_MAX_RESULT_BYTES` | 65536; 4096–1048576 |
| `POSTGRES_MAX_CELL_CHARS` | 4096; 1–16384 |
| `POSTGRES_POOL_SIZE` | 8; 1–32; connection profiles × size ≤256 (a connection string is one profile, whatever the lock size); runtime database-pool cache ≤`floor(256 / size)` |
| `POSTGRES_MAX_CONCURRENT_CALLS` | 16; 1–64 |
| `POSTGRES_LOG_LEVEL` | warning; trace/debug/information/warning/error/critical/none; `--log-level` supported |

A base connection string alone creates the `primary` profile and supports live discovery. With a `POSTGRES_DATABASES` database lock, each locked name becomes a seed alias and replaces any `Database` in the base string; with targets JSON/file, profiles keep their aliases and the lock applies to all of them. In both modes catalog results are filtered to the locked names and selection of any other physical database is rejected; in `strict` lock mode startup also refuses to run unless PostgreSQL grants enforce the same lock, while the default `advisory` mode only warns ([details](SECURITY.md#database-lock-hardening)). The lock must be maintained when databases are added. The [optional protected targets file](#optional-protected-targets-file) supports independent credentials/multiple profiles and launch environments where session propagation is impractical; neither method requires putting secrets in process arguments. Environment variables are plaintext inherited state, while files are persistent plaintext protected by OS permissions—choose according to the deployment's exposure and lock lifecycle, not a blanket safety claim.

Framework-dependent source builds require the .NET 11 runtime; npm 0.3.3 and newer, standalone archives and the .NET tool from 0.7.2 include it (the .NET tool needs a .NET SDK 10 or newer only to install). Self-contained executables still require native OS libraries. For example, Debian/Ubuntu GSS/Kerberos support uses `libgssapi-krb5-2`; install the platform's appropriate library if that authentication is needed. Password fallback does not verify Kerberos support. The container includes this dependency. See [Npgsql security and encryption](https://www.npgsql.org/doc/security.html).

</details>

## Project badges

The complete badge set, grouped by area. [Development and licensing](#development-and-licensing) explains what the badges do and do not certify.

| Area | Badges |
|---|---|
| **Build & tests** | [![CI](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/ci.yml) [![Coverage-guided SQL fuzzing](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/fuzzing.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/fuzzing.yml) [![Release](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/release.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/release.yml) [![integration: PostgreSQL 17](https://img.shields.io/badge/integration-PostgreSQL%2017-336791?logo=postgresql&logoColor=white)](CONTRIBUTING.md#verify-behavior) [![install tests: Linux · macOS · Windows](https://img.shields.io/badge/install%20tests-Linux%20%C2%B7%20macOS%20%C2%B7%20Windows-2ea44f)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/ci.yml) [![property tests: FsCheck](https://img.shields.io/badge/property%20tests-FsCheck-2ea44f)](tools/PostgreSqlMcp.Verify/FuzzChecks.cs) [![fuzzing: SharpFuzz + libFuzzer](https://img.shields.io/badge/fuzzing-SharpFuzz%20%2B%20libFuzzer-2ea44f)](tools/PostgreSqlMcp.Fuzz) [![warnings: as errors](https://img.shields.io/badge/warnings-as%20errors-2ea44f)](Directory.Build.props) |
| **Security** | [![CodeQL](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/codeql.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/codeql.yml) [![Secret scanning](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/secrets.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/secrets.yml) [![Container security](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/container-security.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/container-security.yml) [![Dependency audit](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/security.yml/badge.svg?branch=main)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/security.yml) [![OpenSSF Scorecard](https://api.scorecard.dev/projects/github.com/codegiveness/postgresql-sharp-mcp/badge)](https://scorecard.dev/viewer/?uri=github.com/codegiveness/postgresql-sharp-mcp) [![OpenSSF Best Practices](https://www.bestpractices.dev/projects/15155/badge.svg)](https://www.bestpractices.dev/en/projects/15155) [![CodeQL: security-extended](https://img.shields.io/badge/CodeQL-security--extended-2ea44f?logo=github&logoColor=white)](docs/security-posture.md) [![secrets: Gitleaks](https://img.shields.io/badge/secrets-Gitleaks-2ea44f)](.gitleaks.toml) [![container scan: Trivy](https://img.shields.io/badge/container%20scan-Trivy-2ea44f)](https://github.com/codegiveness/postgresql-sharp-mcp/actions/workflows/container-security.yml) [![Dependabot: enabled](https://img.shields.io/badge/Dependabot-enabled-025E8C?logo=dependabot&logoColor=white)](.github/dependabot.yml) [![security policy: SECURITY.md](https://img.shields.io/badge/security%20policy-SECURITY.md-blue)](SECURITY.md) [![vulnerability reporting: private](https://img.shields.io/badge/vulnerability%20reporting-private-blue)](SECURITY.md#reporting-a-vulnerability) |
| **Supply chain** | [![SBOM: CycloneDX](https://img.shields.io/badge/SBOM-CycloneDX-blue)](docs/security-posture.md#supply-chain-evidence) [![build attestations: Sigstore](https://img.shields.io/badge/build%20attestations-Sigstore-blue)](docs/security-posture.md#supply-chain-evidence) [![checksums: SHA-256](https://img.shields.io/badge/checksums-SHA--256-blue)](https://github.com/codegiveness/postgresql-sharp-mcp/releases/latest) [![NuGet restore: locked](https://img.shields.io/badge/NuGet%20restore-locked-blue?logo=nuget&logoColor=white)](Directory.Build.props) [![Actions: SHA-pinned](https://img.shields.io/badge/Actions-SHA--pinned-blue?logo=githubactions&logoColor=white)](.github/workflows) [![Docker base: digest-pinned](https://img.shields.io/badge/Docker%20base-digest--pinned-blue?logo=docker&logoColor=white)](Dockerfile) |
| **Distribution** | [![GitHub release](https://img.shields.io/github/v/release/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/releases) [![Release date](https://img.shields.io/github/release-date/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/releases) [![npm](https://img.shields.io/npm/v/@codegiveness/postgresql-sharp-mcp?logo=npm)](https://www.npmjs.com/package/@codegiveness/postgresql-sharp-mcp) [![npm downloads](https://img.shields.io/npm/dm/@codegiveness/postgresql-sharp-mcp?logo=npm)](https://www.npmjs.com/package/@codegiveness/postgresql-sharp-mcp) [![node](https://img.shields.io/node/v/@codegiveness/postgresql-sharp-mcp?logo=nodedotjs)](https://www.npmjs.com/package/@codegiveness/postgresql-sharp-mcp) [![NuGet](https://img.shields.io/nuget/v/codegiveness.postgresql-sharp-mcp?logo=nuget)](https://www.nuget.org/packages/codegiveness.postgresql-sharp-mcp) [![NuGet downloads](https://img.shields.io/nuget/dt/codegiveness.postgresql-sharp-mcp?logo=nuget)](https://www.nuget.org/packages/codegiveness.postgresql-sharp-mcp) [![archives: self-contained](https://img.shields.io/badge/archives-self--contained-blue)](https://github.com/codegiveness/postgresql-sharp-mcp/releases/latest) [![Docker: Dockerfile](https://img.shields.io/badge/Docker-Dockerfile-blue?logo=docker&logoColor=white)](Dockerfile) |
| **Platforms** | [![Linux: x64 · arm64](https://img.shields.io/badge/Linux-x64%20%C2%B7%20arm64-FCC624?logo=linux&logoColor=white)](https://github.com/codegiveness/postgresql-sharp-mcp/releases/latest) [![macOS: arm64 · x64](https://img.shields.io/badge/macOS-arm64%20%C2%B7%20x64-000000?logo=apple&logoColor=white)](https://github.com/codegiveness/postgresql-sharp-mcp/releases/latest) [![Windows: x64](https://img.shields.io/badge/Windows-x64-0078D6)](https://github.com/codegiveness/postgresql-sharp-mcp/releases/latest) |
| **Stack** | [![language: C#](https://img.shields.io/badge/language-C%23-512BD4?logo=dotnet&logoColor=white)](src) [![.NET SDK](https://img.shields.io/badge/dynamic/json?url=https%3A%2F%2Fraw.githubusercontent.com%2Fcodegiveness%2Fpostgresql-sharp-mcp%2Fmain%2Fglobal.json&query=%24.sdk.version&label=.NET+SDK&color=512BD4&logo=dotnet&logoColor=white)](global.json) [![Npgsql](https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fraw.githubusercontent.com%2Fcodegiveness%2Fpostgresql-sharp-mcp%2Fmain%2FDirectory.Packages.props&query=%2F%2FPackageVersion%5B%40Include%3D%27Npgsql%27%5D%2F%40Version&label=Npgsql&color=336791&logo=postgresql&logoColor=white)](https://www.npgsql.org/) [![MCP C# SDK](https://img.shields.io/badge/dynamic/xml?url=https%3A%2F%2Fraw.githubusercontent.com%2Fcodegiveness%2Fpostgresql-sharp-mcp%2Fmain%2FDirectory.Packages.props&query=%2F%2FPackageVersion%5B%40Include%3D%27ModelContextProtocol%27%5D%2F%40Version&label=MCP+C%23+SDK&color=000000)](https://github.com/modelcontextprotocol/csharp-sdk) [![MCP transport: stdio](https://img.shields.io/badge/MCP%20transport-stdio-000000)](#access-and-resource-boundaries) |
| **Features** | [![MCP tools: 9](https://img.shields.io/badge/MCP%20tools-9-6f42c1)](#tools) [![live database discovery: yes](https://img.shields.io/badge/live%20database%20discovery-yes-6f42c1)](#database-selection-and-live-discovery) [![multi-profile targets: 1–32](https://img.shields.io/badge/multi--profile%20targets-1%E2%80%9332-6f42c1)](#optional-protected-targets-file) [![database lock: advisory, strict opt-in](https://img.shields.io/badge/database%20lock-advisory%2C%20strict%20opt--in-6f42c1)](#database-lock) [![SQL: read-only by default](https://img.shields.io/badge/SQL-read--only%20by%20default-6f42c1)](#access-and-resource-boundaries) [![restricted mode: refuses writes](https://img.shields.io/badge/restricted%20mode-refuses%20writes-6f42c1)](#access-and-resource-boundaries) [![EXPLAIN: JSON + summary](https://img.shields.io/badge/EXPLAIN-JSON%20%2B%20summary-6f42c1)](#plans-and-optional-extensions) [![what-if indexes: HypoPG](https://img.shields.io/badge/what--if%20indexes-HypoPG-6f42c1)](#plans-and-optional-extensions) [![workload: pg_stat_statements](https://img.shields.io/badge/workload-pg__stat__statements-6f42c1)](#plans-and-optional-extensions) [![health checks: vacuum · index · blocking](https://img.shields.io/badge/health%20checks-vacuum%20%C2%B7%20index%20%C2%B7%20blocking-6f42c1)](#tools) [![index analysis: usage · duplicates](https://img.shields.io/badge/index%20analysis-usage%20%C2%B7%20duplicates-6f42c1)](#tools) [![results: bounded + paginated](https://img.shields.io/badge/results-bounded%20%2B%20paginated-6f42c1)](#bounded-results-and-pagination) [![connection pools: bounded LRU](https://img.shields.io/badge/connection%20pools-bounded%20LRU-6f42c1)](#access-and-resource-boundaries) [![TLS: Prefer (VerifyFull opt-in)](https://img.shields.io/badge/TLS-Prefer%20(VerifyFull%20opt--in)-6f42c1)](#connection-string-quoting-and-tls) [![CLI: --validate](https://img.shields.io/badge/CLI-----validate-6f42c1)](#3-validate-start-omp-and-ask-for-databases) [![PostgreSQL messages: withheld](https://img.shields.io/badge/PostgreSQL%20messages-withheld-6f42c1)](#bounded-results-and-pagination) |
| **Project** | [![License](https://img.shields.io/github/license/codegiveness/postgresql-sharp-mcp)](LICENSE) [![Last commit](https://img.shields.io/github/last-commit/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/commits/main) [![Commit activity](https://img.shields.io/github/commit-activity/m/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/pulse) [![Open issues](https://img.shields.io/github/issues/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/issues) [![Open PRs](https://img.shields.io/github/issues-pr/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/pulls) [![Top language](https://img.shields.io/github/languages/top/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp) [![Code size](https://img.shields.io/github/languages/code-size/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp) [![Stars](https://img.shields.io/github/stars/codegiveness/postgresql-sharp-mcp)](https://github.com/codegiveness/postgresql-sharp-mcp/stargazers) [![Indexed on TensorBlock MCP Index](https://mcp-index.tensorblock.co/v1/servers/github-codegiveness-postgresql-sharp-mcp-4e87ee5b/badge.svg)](https://www.tensorblock.co/mcp/servers/github-codegiveness-postgresql-sharp-mcp-4e87ee5b) |

## Development and licensing

See [CONTRIBUTING.md](CONTRIBUTING.md) for source builds, container usage, artifact installation, verification and contribution guidelines. The integration fixture defaults to PostgreSQL 17 and CI also runs 13–16, 18 and the 19 beta; this is a verification target, not a guarantee for every platform, hosting provider or MCP client.

The server, npm installer, packaging, verification and release automation are C#/.NET. Workflow badges and [Scorecard](https://scorecard.dev/viewer/?uri=github.com/codegiveness/postgresql-sharp-mcp) report checks and practices, not certifications. Feature, platform and practice badges link to the documentation or configuration behind them; they describe implemented capabilities, not guarantees. [Best Practices](https://www.bestpractices.dev/en/projects/15155) is the saved owner self-assessment and may be in progress. See [Security posture](docs/security-posture.md) for [supply-chain evidence](docs/security-posture.md#supply-chain-evidence), SBOMs and limits, and [SECURITY.md](SECURITY.md) for reporting.

Project documents: [GOVERNANCE.md](GOVERNANCE.md) (decisions, roles and what happens if the maintainer is unavailable), [roadmap](docs/roadmap.md), [architecture](docs/architecture.md), [security assurance case](docs/assurance-case.md), [code of conduct](CODE_OF_CONDUCT.md) and [accessibility statement](ACCESSIBILITY.md).

Technical references: [Npgsql data sources](https://www.npgsql.org/doc/basic-usage.html), [pool parameters](https://www.npgsql.org/doc/connection-string-parameters.html), [sequential access](https://www.npgsql.org/doc/performance.html), [C# MCP SDK](https://github.com/modelcontextprotocol/csharp-sdk), [PostgreSQL EXPLAIN](https://www.postgresql.org/docs/current/sql-explain.html), [read-only transactions](https://www.postgresql.org/docs/current/sql-set-transaction.html), [pg_stat_statements](https://www.postgresql.org/docs/current/pgstatstatements.html) and [HypoPG](https://hypopg.readthedocs.io/en/latest/usage.html).

Project source is MIT, copyright codegiveness. Dependency licenses remain separate: Npgsql uses the PostgreSQL license; the MCP SDK uses Apache-2.0. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and bundled `LICENSES/` for versions, attribution and exact dependency terms.
