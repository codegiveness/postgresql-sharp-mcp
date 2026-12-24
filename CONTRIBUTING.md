# Contributing

Useful contributions fix reproducible problems, improve a real workflow, clarify a contract or help another contributor make a sound decision. There is no activity quota, badge requirement or mandatory issue for a small correction.

## Build from source

Prerequisites:

- .NET 11 SDK **11.0.100 or newer stable 11.0 feature band** and Git, matching `global.json`. SDK-default C# 15 is used; no preview or floating `LangVersion=latest` override. All maintained build, installation, test and release tooling is C#/.NET; Python and Bash are not development prerequisites.
- Docker with access to a running daemon for the disposable PostgreSQL integration fixture and container checks.
- Node.js 22 or newer and npm only for npm installation/publication checks. They are not server runtime dependencies.
- Network access for SDK/package restore, container images and PostgreSQL extension packages.

```bash
git clone https://github.com/codegiveness/postgresql-sharp-mcp.git
cd postgresql-sharp-mcp
dotnet build postgresql-sharp-mcp.slnx -c Release
dotnet src/PostgreSqlMcp/bin/Release/net11.0/PostgreSqlMcp.dll --help
```

Prepare `POSTGRES_CONNECTION_STRING` using the README's [hidden Bash/Zsh or Windows PowerShell prompt](README.md#2-prepare-the-connection-environment), then run the source entrypoint from that same shell; no targets file is required for one server:

```bash
dotnet src/PostgreSqlMcp/bin/Release/net11.0/PostgreSqlMcp.dll --validate
```

Omit `--validate` to start the stdio server. Access mode defaults to unrestricted, but SQL calls remain read-only unless `execute_sql` explicitly sets `read_only=false`. Add `--access-mode restricted` or `POSTGRES_ACCESS_MODE=restricted` to refuse writes. Never commit populated targets files, credentials, customer SQL or database results.

The source layout is `src/PostgreSqlMcp.Core` (configuration, SQL and database behavior), `src/PostgreSqlMcp.Tools` (MCP tools), and `src/PostgreSqlMcp` (stdio host and CLI). Preserve dependency direction `Core <- Tools <- App`. MCP stdout is reserved for JSON-RPC; diagnostics belong on stderr.

The C# tool projects under `tools/` share `tools/Shared/ProcessRunner.cs` (spawn, stdout/stderr drain, one deadline, process-tree kill and an explicit per-call output policy: `Inherit`, `Capture`, `Suppress` or `Redact`) and `tools/Shared/RepositoryRoot.cs`, linked with `<Compile Include=... Link=...>`; they are not a package. Change process handling there, not in a tool. The npm installer links the runner too, so `tools/PostgreSqlMcp.Build` stages `tools/Shared` with the installer sources. `Redact` removes only the values it is given, so choose `Capture` or `Suppress` for output that may hold other secrets.

An inherited base connection string alone creates the `primary` bootstrap profile and supports live discovery. Optional targets-file entries remain connection profiles for independent credentials, not per-database registration or implicit allowlists. Preserve exact alias selection for bootstrap compatibility, optional `target` for explicit profile selection, and physical database selection without rewriting configuration. Keep combining a base connection string with targets JSON/file fail-closed; do not silently prefer one credential source. Catalog discovery must be live and CONNECT-filtered; PostgreSQL enforces object privileges and RLS. Calls must not share a current database, fall back after selection errors, or grow unbounded pools. The optional database lock (`POSTGRES_DATABASES`) applies in both connection modes and must constrain listing, selection, aliases, `target`, `--validate` and every data-source creation; no path may open a connection to a database outside it, and its startup PostgreSQL grant check must fail closed. See [selection and discovery](README.md#database-selection-and-live-discovery), [database lock hardening](SECURITY.md#database-lock-hardening) and [resource boundaries](README.md#access-and-resource-boundaries).

Dependencies use current compatible stable releases verified against [official .NET release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json) and NuGet package indexes, not preview feeds. Central transitive pins keep the portable/five-RID graphs aligned; restore each RID with explicit `-p:RuntimeIdentifier=<rid> -p:RuntimeIdentifiers=<rid>` so its lockfile stays separate. The .NET tool's five-RID graph is restored only by `dotnet pack` and has its own `src/PostgreSqlMcp/packages.tool.lock.json`; regenerate it with `dotnet restore src/PostgreSqlMcp/PostgreSqlMcp.csproj -p:_IsPacking=true`. The five-RID, tool and portable `src` graphs also lock the trimmer, `Microsoft.NET.ILLink.Tasks`, at the version pinned in `Directory.Build.targets`; change the pin and those lock files together. Recheck compatibility and regenerate every affected lock on upgrades; do not infer that today's pins remain the latest indefinitely. The repo-root `nuget.config` clears inherited package sources and maps every package ID to nuget.org (v3), so a restore cannot silently pull a package from another feed; copied source trees (container builds and package staging) carry the same file.

## Verify behavior

### Pre-push checklist

Run the rows your change touches before pushing, and put each command and its result in the pull request. The first four rows apply to every code change.

| Command | Expected result |
| --- | --- |
| `dotnet build postgresql-sharp-mcp.slnx -c Release` | 0 warnings, 0 errors |
| `dotnet test --solution postgresql-sharp-mcp.slnx -c Release` | All unit tests pass; no Docker needed |
| `dotnet format postgresql-sharp-mcp.slnx --verify-no-changes --no-restore` | Exit 0; the full format check, not the style-only subset |
| Roslyn LSP diagnostics on the changed files | 0 diagnostics at every severity, including hidden and info |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- version` | Exit 0: versions in `PostgreSqlMcp.csproj`, `npm/package.json` (including `optionalDependencies`) and `server.json` (top level and every `packages[].version`) agree and the major is 0 (CI job `version`) |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- workflows` | Exit 0: actionlint and zizmor (offline) find nothing in `.github/workflows/` (CI job `workflow-audit`) |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- endpoints` | Exit 0: every host in a literal URL of a tracked file, except Markdown and `LICENSES/`, or in an image reference of a Dockerfile or workflow, is in `.github/endpoint-allowlist.txt` (CI job `workflow-audit`). Add a host there only after reviewing what connects to it; hosts built at run time are not seen |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- secret-detectors` | Exit 0: the custom `.gitleaks.toml` rules fire and the exact README allowlist holds (runs in CI job `gitleaks` before the history scan) |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- integration` | Exit 0 against the disposable Docker fixture (needs Docker) |
| `dotnet publish src/PostgreSqlMcp/PostgreSqlMcp.csproj -c Release -r linux-x64 --self-contained -o artifacts/linux-x64`, then `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- integration --server artifacts/linux-x64/PostgreSqlMcp` | Exit 0: the same scenarios pass on the trimmed build users install (needs Docker); no trim warning in the publish output |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- coverage` | Exit 0 at or above the coverage gate (needs Docker) |
| `dotnet run --project tools/PostgreSqlMcp.Build -c Release -- package --output artifacts/packages`, then `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- packages --artifacts artifacts/packages` | Exit 0: every package and archive installs and runs |
| `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- package-vulnerabilities --artifacts artifacts/packages [--archives artifacts/archives]` | Exit 0: SHA-256-pinned Trivy, using the container gate's HIGH/CRITICAL and `ignore-unfixed=false` policy, finds no vulnerabilities in the bundled .NET runtime of the npm platform packages, per-RID NuGet packages or (with `--archives`) release archives; any finding, unanalyzed manifest or failed scan exits non-zero (runs in CI job `verify` before the packages artifact upload, and in the release `package` job before publication artifacts are stored) |

The unit tests (xunit.v3 on Microsoft Testing Platform, projects under `tests/`, no Docker) run in the CI job `unit-tests`. A language server such as Roslyn LSP, `csharp-ls` or C# Dev Kit opens `postgresql-sharp-mcp.slnx`; its diagnostics match the build, so a clean build with an editor diagnostic is still a failure to fix.

Scanner tools used by CI (gitleaks, Trivy, zizmor, actionlint, shellcheck) are installed with `dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- install-tool <name> --output <dir>` from SHA-256-pinned entries in `tools/PostgreSqlMcp.Verify/PinnedTools.cs`; bumping a tool means editing its row there. `ToolInstallerTests` in the unit tests prove offline that tampered or unsafe archives are rejected. When `workflows` flags a pattern that is intentional, add a per-line `# zizmor: ignore[rule]` comment that states the reason.

```bash
dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- integration
```

The .NET verifier builds the application and exercises real MCP calls against a disposable PostgreSQL Docker fixture with `pg_stat_statements` and HypoPG. It creates and removes its own container; do not substitute a production or unrelated database.

The fixture major version defaults to 17. Set `POSTGRES_FIXTURE_MAJOR` to 13, 14, 15, 16, 17, 18 or 19 to run the same scenarios on another [supported version](README.md#supported-postgresql-versions); any other value fails before Docker starts. CI runs the integration command for majors 13–19 (the main `verify` job covers 17; `Integration (PostgreSQL 19)` tests a pre-release and is not a required check, see [branch protection](docs/git-workflow.md#branch-protection-on-main)). The fixture pulls the official `postgres` bookworm image by manifest-list digest (`<major>-bookworm`, except PostgreSQL 19 while it is a pre-release: `19rc2-bookworm`) and installs the `postgresql-<major>-hypopg` package at an exact pgdg version, both held in `tools/PostgreSqlMcp.Verify/PostgresFixture.cs`; it also fails when the started server's major does not match the requested one. Dependabot does not track them. To refresh, read each tag's digest from the registry (`docker buildx imagetools inspect postgres:<tag>`, or the `Docker-Content-Digest` header of a Docker Hub registry `HEAD` on the tag's manifest), check the available hypopg versions in the pgdg `bookworm-pgdg` package index (`main` for released majors, the `19` component the image enables for the pre-release), update every entry together and rerun the matrix. When PostgreSQL 19 is released, move its entry to `19-bookworm`, check for newer 19 digests and promote the CI job's status in the README and branch-protection documentation. A withdrawn hypopg version makes fixture start fail instead of silently testing something else.

The integration scenarios also install `pg_stat_statements` at extension versions 1.8 and 1.7 (available on 13–19) to verify that `get_top_queries` omits `toplevel` consistently and explains an outdated extension.

The TLS scenarios (`TlsChecks.cs`, `TlsFixture.cs`) start a second disposable container with TLS enabled and a throwaway CA and server certificate generated in C#, and connect to the container's Docker bridge address, a non-loopback host. They prove that an omitted `SSL Mode` connects with `Prefer` (TLS to a TLS server, plaintext to a non-TLS server) and prints the non-loopback `[warning]`; that an explicit `VerifyFull` verifies the server before any credential is sent (untrusted CA, host-name mismatch and `tls_unavailable` against a non-TLS server); and that explicit modes are used unchanged. They need a Docker Engine whose container addresses are reachable from the host (Linux); Docker Desktop on Windows and macOS does not route to them, so run this scenario on Linux or in CI.

For database-discovery/setup changes, exercise one inherited connection string selecting an unregistered physical database with no targets file, live creation/grant/revoke changes, optional protected multi-profile files, the database lock in both connection modes (database, alias and `target` rejection, filtered listing, strict-switch refusal, advisory-mode startup that reports grant findings as warnings and still starts, strict-mode startup grant-check refusal/success, `POSTGRES_DATABASE_LOCK_MODE` configuration errors and `database_lock_mode` reporting), missing/denied selections without fallback, conflicting credential sources failing closed, and concurrent per-call isolation. Verify omitted-mode write commit/rollback with `read_only=false` separately from explicit restricted-mode refusal. Use disposable data; do not treat existing historical verification results as evidence that new behavior passed.

Coverage includes explicit multi-target isolation, permissions/RLS, bounded results and pagination, metadata, health/workload tools, plans, hypothetical-index cleanup, explicit writes and rollback, sanitized errors, configuration failures and log confidentiality. Subprocess and MCP-client unit tests exercise blocked stdin, inherited output pipes, failed-writer disposal and owned-child cleanup. Verification command deadlines cover stdin, exit and output drains; release capture deadlines cover exit and drains. MCP verification requests also bound semaphore wait, stdin writing and response wait with one cancellation-aware deadline. Asynchronous stdin close is bounded, and cleanup observes readers before disposal. An already-orphaned descendant is outside the exited parent's `Process.Kill` tree, so this is not an OS process-group/job-object containment guarantee. Report only the commands and scenarios actually exercised; passing one fixture does not prove every platform, PostgreSQL version or MCP client works.

The integration command also runs deterministic FsCheck SQL properties against PostgreSQL: quoted literal round trips and second-statement rejection, with shrinking and replay seeds, plus nested comments, mixed-case control statements and malformed boundaries. Failures report only synthetic generated inputs and replay information. These finite scenarios complement permission tests; they are not proof of exhaustive fuzzing or OSS-Fuzz enrollment.

On Linux x64, run the coverage-guided lexer campaign separately:

```bash
dotnet run --project tools/PostgreSqlMcp.Fuzz -c Release -p:RestoreLockedMode=true -- campaign 60
```

The C# orchestrator accepts 1–600 seconds (default 60), downloads and verifies the pinned native bridge, restores the pinned SharpFuzz tool, publishes with locked dependencies, instruments `Core.SqlGuard` in isolated output and replays every checked-in corpus seed before running libFuzzer. Downloads, instrumentation, seed replay and campaign failures fail closed. The CI workflow runs 60 seconds for pushes/PRs and 300 seconds on its daily schedule. Generated corpus/crashes stay under ignored `artifacts/fuzz`; use synthetic SQL only, never operator inputs or database results. The callback probes UTF-8 and UTF-16, normalization, input bounds and second-statement rejection; it does not connect to PostgreSQL or prove authorization. Keep seed filenames portable, avoiding Windows reserved basenames such as `NUL`. The orchestrator runs the pinned `sharpfuzz` tool (built for .NET 10) with `DOTNET_ROLL_FORWARD=Major`, so a machine or CI runner that has only the .NET 11 runtime can run it.

The maintained SARIF comparator can be exercised without a database:

```bash
dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- sarif --baseline "<baseline-report-directory>" --candidate "<candidate-report-directory>"
```

The comparator rejects new high/critical security findings (CVSS >= 7) or error-level findings, missing/malformed reports and unsuccessful scans. Matching uses tool/rule identity, stable fingerprints and multiplicity, with precise location fallback. Diagnostics omit finding messages and source snippets. Its unit tests (`SarifGate*Tests`) cover severity escalation, shifted fingerprints/locations, duplicate findings, incomplete reports and unsafe diagnostic text.

Use raw scanner artifacts containing successful invocation evidence. GitHub-normalized API exports can omit that evidence and are intentionally rejected. An `executionSuccessful` flag does not override compiler/extraction error notifications.

The unit tests need no database either. Among other things they check release re-run safety (asset and NuGet payload comparison), the required-check gate and that the Windows zip does not depend on file modification times:

```bash
dotnet test --solution postgresql-sharp-mcp.slnx -c Release
```

For a bug, reproduce the failure before changing code and exercise the same path after the fix. Major new functionality must have automated consumer-visible behavior coverage; extend the maintained verifier with relevant boundaries, transitions and errors rather than duplicating wiring assertions. Add regression coverage for plausible consumer-visible failures or uncertain boundaries; avoid source-text, wiring-only and mock-echo assertions. Documentation-only changes need link and command review rather than unrelated database runs.

### Measure test coverage

```bash
dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- coverage [--output artifacts/coverage] [--threshold 80]
```

The `coverage` command builds the solution, restores the pinned [coverlet](https://github.com/coverlet-coverage/coverlet) console tool (MIT, `.config/dotnet-tools.json`), instruments the shipped `PostgreSqlMcp`, `PostgreSqlMcp.Core` and `PostgreSqlMcp.Tools` assemblies in place and runs `integration --no-build` as the coverlet target. Every scenario launches the real server as a child `dotnet PostgreSqlMcp.dll` process, and each process writes its hits when it exits, so one report merges all of them. Coverlet restores the original assemblies afterwards, and the next build repairs them if a run is killed. The command needs the same Docker fixture as `integration`. It prints coverlet's per-assembly line, branch and method table, then the files with the most unexecuted lines and the methods no scenario ever ran, and writes `coverage.cobertura.xml` under `artifacts/coverage` (ignored by git). `--threshold` fails the command when the **total line coverage** across the three assemblies is below the given percentage (the report is still written); CI passes 80. The command also fails when an assembly has no executed line, which would mean it was not instrumented or no server process flushed its hits.

What the figures mean:

- Coverlet counts a *line* as a statement: one unit per IL sequence point with source. It also reports branch and method coverage. The figures describe the `integration` scenarios only. `packages`, the unit tests and the fuzz campaign exercise other code, and the verifier itself is not measured.
- The server exits normally when the verifier closes its stdin, on `--validate`, on a refused startup and on SIGTERM (a .NET host turns SIGTERM into a graceful exit; confirmed with an instrumented server), so those runs keep their hits. A server killed with SIGKILL, such as a verifier deadline expiring on a failing run, loses its hits, so no scenario that passes today depends on that path.
- The only exclusion is `--exclude-by-file **/obj/**`: the `[GeneratedRegex]` implementations that the compiler generates under `obj`. Nothing handwritten is excluded or annotated with `ExcludeFromCodeCoverage`.
- Coverage is measured on the default PostgreSQL major (17) in the CI `verify` job and uploaded as the `coverage` artifact. The other majors run the same scenarios without instrumentation.
- Use the report to find gaps. A new feature's scenario must assert consumer-visible behavior, not merely execute lines. Raise the gate only to a level measured on a clean run, never to a figure that a flaky scenario might miss.

## Build and install package artifacts

These commands build npm and NuGet artifacts without publishing:

```bash
dotnet run --project tools/PostgreSqlMcp.Build -c Release -- package --output artifacts/packages
dotnet run --project tools/PostgreSqlMcp.Verify -c Release -- packages --artifacts artifacts/packages
```

The package smoke installs into isolated locations with fresh caches and exercises the actual CLI and MCP entrypoints. Local npm, global npm, fresh-cache npx and the installed NuGet tool run with `dotnet` absent from PATH and deliberately invalid `DOTNET_ROOT` settings (the tool is installed with the SDK, then needs no .NET to run). By default the smoke creates and removes its own PostgreSQL Docker fixture, requiring Docker and the same network/extension prerequisites as `integration`; installed entrypoints must use an inherited connection string without a targets file, discover/select a newly created database and commit/clean up an explicitly requested write. An optional `--targets-file PATH` instead enables database calls against separately authorized disposable profiles. Package generation verifies matching versions, includes dependency licenses/notices, and checks that the NuGet pointer package lists exactly the five per-RID packages, each of which bundles the .NET runtime.

npm installs resolve by name from a loopback-only registry inside the verifier that serves exactly the built main and platform tarballs, so npm's real optional-dependency platform selection runs and nothing reaches a public registry. The smoke requires that only the main package and the matching platform package are installed, and that an install omitting optional dependencies fails instead of leaving the non-runnable seed command.

Windows/macOS CI uses `packages --artifacts artifacts/packages --installation-only` because those runners do not provide the Docker fixture. This explicit mode still installs all built packages through the loopback registry, exercises npm local/global/npx and the self-contained NuGet tool without installed .NET (CLI/MCP entrypoints), requires structured unavailable-database errors and verifies shutdown. It does not claim live discovery/query/write coverage; the Linux package job retains the full disposable-database scenarios above. Do not combine this mode with `--targets-file`, and do not use it to bypass a failed database verification run.

Package CLI checks and fresh-cache npx initialization allow up to 600 seconds: npx downloads and installs the platform package before the server starts, and Windows installation can exceed 45 seconds. Subsequent MCP calls retain their 20-second deadline. The smoke verifies stdin-EOF shutdown through the real npx wrapper and SIGTERM against that npx installation's native server: npm does not forward a signal sent only to its root process. It runs npm at `warn` log level to separate npm's command-echo notices from server diagnostics while retaining warnings/errors; production commands and logging are unchanged.

The npm distribution is one main package, `@codegiveness/postgresql-sharp-mcp`, plus five platform packages named `@codegiveness/postgresql-sharp-mcp-<os>-<cpu>` (`win32-x64`, `linux-x64`, `linux-arm64`, `darwin-x64`, `darwin-arm64`). The main package lists them as exact-version `optionalDependencies`, and npm installs only the one whose `os`/`cpu`/`libc` fields match. Each platform package holds that platform's self-contained server under `runtime/` and exposes it as the `postgresql-sharp-mcp-npm-install` bin. The main package's only script, `postinstall`, runs that bin with `--npm-postinstall`, which copies the server into the main package's `bin/` over the seed executable. Keep that script a bare command. Shell operators such as an `|| echo ...` fallback would add logic outside C# and tie every install to npm's `script-shell`: PowerShell, for example, rejects `1>&2` while parsing, so even installs with the platform package present would fail. Without the platform package the install fails with the shell's not-found message for the bin, which the README troubleshooting table explains. To inspect the npm packages manually, replace `<version>` with the version in `npm/package.json` and `<os>-<cpu>` with this machine's platform:

```bash
npm install --prefix ./artifacts/npm-client --ignore-scripts --offline --no-audit --no-fund \
  "./artifacts/packages/codegiveness-postgresql-sharp-mcp-<version>.tgz" \
  "./artifacts/packages/codegiveness-postgresql-sharp-mcp-<os>-<cpu>-<version>.tgz"
npm --prefix ./artifacts/npm-client/node_modules/@codegiveness/postgresql-sharp-mcp run postinstall
./artifacts/npm-client/node_modules/.bin/postgresql-sharp-mcp --version
```

Do not install the unbuilt `npm/` source directory: the .NET builder creates the platform packages and adds the seed executable. The builder fails when `npm/package.json` does not list exactly the five platform packages at its own version, or declares any script other than that `postinstall`. The manual commands deliberately disable dependency scripts and explicitly run this package's trusted initializer; they do not need an installed .NET runtime. Automatic registry npx/global setup on npm 12 uses `--allow-scripts=@codegiveness/postgresql-sharp-mcp`; platform packages have no install scripts. Project installs may use a matching consumer `allowScripts` entry. Never use broad all-script bypasses. On Windows use `node_modules/.bin/postgresql-sharp-mcp.cmd`. The internal binary is `bin/postgresql-sharp-mcp.exe` on every OS. No runtime or binary is fetched during installation beyond the npm packages themselves.

To inspect the .NET tool in a dedicated directory, replace `<version>` with the matching project version:

```bash
dotnet tool install --tool-path ./artifacts/tools --configfile ./artifacts/packages/NuGet.Config \
  --version "<version>" codegiveness.postgresql-sharp-mcp
./artifacts/tools/postgresql-sharp-mcp --version
```

On Windows, the tool executable ends in `.exe`. The generated `NuGet.Config` contains only the artifact directory and does not change user-level feeds. Regenerate it after moving the artifacts directory. Use a fresh tool directory or `dotnet tool update` when reinstalling. Do not point an MCP client at a `.nupkg` file. The build writes six packages: the pointer `codegiveness.postgresql-sharp-mcp.<version>.nupkg`, which only lists the platform packages, and one self-contained `codegiveness.postgresql-sharp-mcp.<rid>.<version>.nupkg` per RID (`win-x64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64`). The SDK installs the pointer and picks the matching RID package, so installing needs .NET SDK 10 or newer (RID-specific tool support) but the installed tool needs no .NET runtime. There is deliberately no framework-dependent `any` package.

Both installed entrypoints accept the inherited `POSTGRES_CONNECTION_STRING` and `--validate` used by the source entrypoint; optional `--targets-file` remains supported as an alternative, not combined with the base string. Runtime requirements remain those in [README.md](README.md).

### Install a verified release artifact

Registry publication can fail after the release's package and attestation jobs succeed. A maintainer-approved `release-artifacts` download from that main-branch run can still provide a verified local NuGet installation. This is not a published registry version; confirm the intended tag/version and successful package-verification and attestation jobs before installing. Access depends on GitHub artifact permissions and retention.

Using a recent GitHub CLI with `gh attestation` support, replace `<run-id>` and `<version>`:

```bash
gh run download "<run-id>" --repo codegiveness/postgresql-sharp-mcp \
  --name release-artifacts --dir ./release-artifacts
for package in ./release-artifacts/packages/codegiveness.postgresql-sharp-mcp*."<version>".nupkg; do
  sha256sum "$package"
  gh attestation verify "$package" \
    --repo codegiveness/postgresql-sharp-mcp \
    --signer-workflow codegiveness/postgresql-sharp-mcp/.github/workflows/release.yml
done
```

Compare each printed checksum (the pointer and the five per-RID packages) with the package's entry in `release-artifacts/SHA256SUMS`, and require successful attestation verification. A checksum by itself does not authenticate its source.

The downloaded artifact does not contain the build's generated local-feed configuration. Create `release-artifacts/NuGet.Config` with this content; `packages` is relative to that configuration file:

```xml
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="verified-release-artifact" value="packages" />
  </packageSources>
</configuration>
```

Install into a fresh dedicated tool directory using only that local source. For the final `--validate` command, first prepare the connection string with the [hidden prompt](README.md#2-prepare-the-connection-environment) in this same shell:

```bash
dotnet tool install codegiveness.postgresql-sharp-mcp --version "<version>" \
  --tool-path ./postgresql-mcp-tool --configfile ./release-artifacts/NuGet.Config
./postgresql-mcp-tool/postgresql-sharp-mcp --version
./postgresql-mcp-tool/postgresql-sharp-mcp --validate
```

`--validate` performs a read-only connectivity query and can print the PostgreSQL database identity on stderr. Keep that output private; do not paste it into public reports or CI evidence for a real database.

Use the absolute installed executable path in your MCP client's stdio entry and no .NET runtime is needed. Follow [connection environment and MCP setup](README.md#2-prepare-the-connection-environment), fully quit the client and launch it from that prepared shell, then verify live database discovery and an authorized `SELECT 1`. `/mcp reload` alone cannot give an existing client a new parent environment. To keep this installation check in restricted mode, explicitly set `POSTGRES_ACCESS_MODE=restricted` in the client environment; the README's primary example otherwise defaults to unrestricted. Do not use application data or attempt writes merely to prove installation. Protected files remain an [optional alternative](README.md#optional-protected-targets-file), including for GUI clients that cannot inherit the prepared environment.

### Self-contained executable and container

Example self-contained build:

```bash
dotnet publish src/PostgreSqlMcp/PostgreSqlMcp.csproj -c Release -r linux-x64 --self-contained -o artifacts/linux-x64
./artifacts/linux-x64/PostgreSqlMcp --version
```

Self-contained builds still require platform-native libraries. Cross-compiling does not establish runtime compatibility; exercise each platform you claim to support.

Build and run the container from a shell prepared with the README's [hidden connection-string prompt](README.md#2-prepare-the-connection-environment), with stale targets settings cleared:

```bash
docker build -t postgresql-sharp-mcp .
docker run --rm -i -e POSTGRES_CONNECTION_STRING postgresql-sharp-mcp
```

`-e POSTGRES_CONNECTION_STRING` passes the existing shell value without putting its literal contents in command history; Docker/container inspection and sufficiently privileged operators can still see the plaintext container environment. It is not a secret store. Restart the container after credential changes.

For an optional protected file instead, clear the conflicting connection-string/targets-JSON settings as described in the README, then use a read-only mount:

```bash
docker run --rm -i \
  --mount "type=bind,src=<absolute-path-to-protected-targets-file>,dst=/run/postgres.targets.json,readonly" \
  -e POSTGRES_TARGETS_FILE=/run/postgres.targets.json postgresql-sharp-mcp
```

The database hostname must be reachable from the container; `localhost` refers to the container itself. To verify a remote server's certificate, add `SSL Mode=VerifyFull` to the connection string and mount any required CA material at the connection string's container path (a `Root Certificate=` without `SSL Mode` also selects `VerifyFull`). For the optional credentials file, ensure the non-root runtime user can read it using a suitable group/UID or secret mount, not world-readable permissions. `-i` keeps stdin available for MCP stdio. Both routes use one bootstrap profile to select live physical databases without per-database JSON edits.

## Coding standards

All maintained code is C# on .NET 11 with the SDK-default language version. The style guides are Microsoft's [C# coding conventions](https://learn.microsoft.com/dotnet/csharp/fundamentals/coding-style/coding-conventions) and the [.NET naming guidelines](https://learn.microsoft.com/dotnet/standard/design-guidelines/naming-guidelines). Contributions must comply with them and with the repository rules below.

**Enforced automatically.** The CI `verify` job fails a pull request that violates any of these, and the `main` ruleset requires that job:

- The compiler: nullable reference types are on and every warning, including use of an obsolete API, is an error ([`Directory.Build.props`](Directory.Build.props)).
- The C# rules in [`.editorconfig`](.editorconfig) and the analyzer settings of the build, checked by the full `dotnet format`: no unused `using` directives, `using` directives outside the namespace, file-scoped namespaces, explicit accessibility modifiers, PascalCase types and members, and an `I` prefix on interfaces.

```bash
dotnet format postgresql-sharp-mcp.slnx --verify-no-changes --no-restore
dotnet format postgresql-sharp-mcp.slnx   # applies the fixable ones
```

The same file sets UTF-8, LF line endings, four-space indentation (two for YAML, JSON, project files and Markdown), a final newline and no trailing whitespace for editors that read EditorConfig. The repository currently satisfies those settings, but they are not part of the automated check.

**Followed in review.** Match the surrounding file for layout and brace style, which the check does not prescribe. Comments explain why, not what. Keep the `Core <- Tools <- App` dependency direction, keep MCP stdout for JSON-RPC and diagnostics on stderr, and keep maintained automation in C#. Every `.cs` file starts with the two-line header below; add it to new files.

```csharp
// SPDX-FileCopyrightText: 2026 codegiveness
// SPDX-License-Identifier: MIT
```

**Analyzer policy.** The build uses `AnalysisLevel=latest-all` and `EnforceCodeStyleInBuild=true`; `.editorconfig` sets `dotnet_analyzer_diagnostic.severity = warning` and warnings are errors, so the build fails on any analyzer diagnostic, including those that are info or hidden by default. A rule that does not fit the codebase is disabled explicitly in `.editorconfig` with a one-line reason, never silently. Roslyn LSP diagnostics on the files you changed must also be 0 at every severity.

**Exceptions** must be rare and justified. Use a narrowly scoped `#pragma warning disable` or `[SuppressMessage]`, or an `.editorconfig` severity entry, with a comment saying why; reviewers treat it like any other change. Do not weaken the compiler settings or the check to make a build pass.

## Issues, pull requests and reviews

[Git and GitHub workflow](docs/git-workflow.md) explains step by step how a change moves through this repository: branch names, worktrees, commit messages, issue and pull-request lifecycle, squash merging, Dependabot, tags and releases, and branch cleanup. The issue forms and pull-request template ask for the information below.

- **Bug reports:** search existing reports, then provide the package version, sanitized configuration, minimal reproduction, expected/actual behavior and redacted diagnostics. Use [SECURITY.md](SECURITY.md) for sensitive vulnerability reports instead of public issues.
- **Design work:** explain the user need and trade-offs before a large or hard-to-reverse change. A concise issue or PR description is enough.
- **Pull requests:** keep a coherent scope and link an existing issue when useful. Small corrections may go directly to a PR. Describe contract, compatibility and security impacts, commands/scenarios exercised, results and verification gaps. Do not approve your own PR or present a local run as proof of hosted automation or registry publication.
- **Reviews:** report actionable correctness, security or maintainability findings with reasons and reproductions where possible. Base approval on reviewed changes and relevant evidence, not a rubber stamp.
- **Support:** ask contextual questions in [Discussions Q&A](https://github.com/codegiveness/postgresql-sharp-mcp/discussions/categories/q-a). Use an issue for actionable defects. Do not publish sensitive data in support threads.
- **Conduct:** everyone taking part in issues, pull requests and discussions follows the [code of conduct](CODE_OF_CONDUCT.md).

Keep versions, affected help/docs and release notes consistent. Update [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and bundled licenses when shipped dependencies change. Contributions are under the project's [MIT license](LICENSE); dependencies retain their own terms.

### Architecture decision records

Record a decision that is hard to reverse or easy to forget as an ADR in [docs/adr/](docs/adr/README.md): copy [the template](docs/adr/template.md), take the next number, add a row to the index and cite the commits, CHANGELOG entries or measurements that support it. Never rewrite an accepted ADR to change its decision; write a new one and mark the old one `Superseded by ADR-NNNN`. Use the terms in [CONTEXT.md](CONTEXT.md), and update that glossary in the same pull request when a term's meaning changes.

### GitHub CLI recipes

Always pass `-R codegiveness/postgresql-sharp-mcp` so a command never targets a fork or the wrong repository. Anything that writes to GitHub needs the authorization described in [What agents may do](docs/git-workflow.md#what-agents-may-do); never put credentials, connection strings, customer SQL or database output in an issue, comment or pull request.

```bash
R=codegiveness/postgresql-sharp-mcp
gh issue create -R $R --title "fix: <summary>" --body-file <file>   # open an issue
gh issue list -R $R --label needs-triage                            # list issues
gh issue view <number> -R $R --comments                             # read one
gh issue comment <number> -R $R --body-file <file>                  # comment
gh pr create -R $R --draft --title "fix: <summary>" --body-file <file>
gh pr view <number> -R $R --json state,statusCheckRollup
gh pr checks <number> -R $R                                         # required and optional checks
```

### Code review standards

Every change to `main` is reviewed before it merges, whoever wrote it. The repository enforces pull requests with passing required checks and resolved conversations. It does not enforce an independent approval: GitHub does not let an author approve their own pull request, so `main` requires zero approvals and the maintainer's own pull requests are self-reviewed ([why](docs/git-workflow.md#6-review)). Anyone may review and comment on any pull request, and an independent review is welcome and recorded in the pull request.

**How review is conducted.** The reviewer reads the whole diff in **Files changed**, not only the description, and checks each claim under **Evidence** against the CI logs or by rerunning it. Pull requests written by AI agents carry the `agent-authored` label and are reviewed as a contribution from a capable stranger ([git workflow](docs/git-workflow.md#6-review)).

**What must be checked.**

- Every hunk traces to the stated problem; nothing unrequested is included.
- Behavior, compatibility and security impact are stated and match the diff, including defaults, permissions, the read-only boundary and output formats.
- Major new functionality or a bug fix has consumer-visible regression coverage in the verifier ([Verify behavior](#verify-behavior)), and the stated commands and scenarios actually ran.
- Docs, `--help`, `CHANGELOG.md` and [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) are updated where affected.
- No credentials, real connection strings, customer SQL or database results appear anywhere in the change or its description.
- Workflow changes are reviewed line by line: permissions, triggers, full-SHA action pins with version comments, and what runs with secrets or write tokens.
- Dependency updates have their release notes and advisory impact read, and locked restore still passes.
- The [coding standards](#coding-standards) hold.

**What makes a change acceptable.** All required checks pass (build and integration, installation on Linux/Windows, dependency audit, CodeQL gate, secret and container scanning, fuzzing), conversations are resolved, the title follows the [commit format](docs/git-workflow.md#commits), and the reviewer has no unanswered finding about correctness, security or maintainability. The maintainer decides when those conditions hold and merges with Squash and merge.

### Small tasks for new contributors

Issues suited to a first contribution carry the [`good first issue`](https://github.com/codegiveness/postgresql-sharp-mcp/labels/good%20first%20issue) label, and larger tasks where help is wanted carry [`help wanted`](https://github.com/codegiveness/postgresql-sharp-mcp/labels/help%20wanted). A small task can be a documentation fix, a missing verifier scenario or a contained code change. If none is open, say what you would like to work on in [Discussions Q&A](https://github.com/codegiveness/postgresql-sharp-mcp/discussions/categories/q-a) before starting.

## Automation and releases

Compatible fixes use a patch increment, such as **0.3.2 → 0.3.3**; reserve a minor increment for new or incompatible 0.x contracts. Discovery and the unrestricted-default contract remain the capability boundary introduced by **0.3.1**, the first release that contains it (source version 0.3.0 was never tagged or released). **0.3.3** removes npm's installed-.NET prerequisite without changing database-access behavior; the .NET tool still requires .NET. **0.4.0** adds the database lock and its startup PostgreSQL grant check, which can refuse startup for existing `POSTGRES_DATABASES` configurations. **0.6.0** verified TLS by default for connection strings without `SSL Mode`, which can refuse existing remote profiles. **0.7.0** loosens those two defaults so that a plain connection string works: an omitted `SSL Mode` now means `Prefer` (TLS when the server offers it, never verified) and the database lock's PostgreSQL grant check is advisory (warnings) unless `POSTGRES_DATABASE_LOCK_MODE=strict`. The 0.6.0 behavior is restored with `SSL Mode=VerifyFull` in the connection string and `POSTGRES_DATABASE_LOCK_MODE=strict`. **0.7.1** is a compatible patch release that refreshes dependencies and pinned tooling (including the bundled .NET runtime 10.0.13 security update); it changes no tool, configuration or database-access contract. **0.7.2** moves to .NET 11 and makes the NuGet .NET tool self-contained and RID-specific (one pointer package plus five platform packages), so it no longer needs an installed .NET runtime; it changes no tool, configuration or database-access contract. A version in source is not evidence of NuGet/npm/GitHub Release publication; check the corresponding registry endpoint and release jobs.

- **CI** runs database integration and package installation checks for pushes and pull requests and uploads generated packages for inspection.
- **Release workflow** is manually dispatched from `main` for an existing `v<version>` tag reachable from `origin/main`; pushing a tag does not start publication. Read-only preflight compiles trusted release tooling from the immutable main workflow revision and validates the tag's commit. Read-only packaging checks out that commit and verifies version consistency and behavior. Checkout-free attestation and publishing jobs consume immutable artifact IDs with digest mismatches rejected; they do not compile or execute tag-source release tooling. npm stages through package-specific GitHub OIDC, without `NPM_TOKEN` or token fallback, and waits for Windows 2FA approval; NuGet uses its own matching OIDC policy with `NUGET_USERNAME`. Artifact creation, staging or a successful GitHub release alone does not prove registry publication.
- **Release required-checks preflight** (`required-checks --sha <commit> [--policy-file p] [--wait-minutes 0-120]` in `tools/PostgreSqlMcp.Release`; needs `GH_TOKEN` and `GITHUB_REPOSITORY`) runs as the release job `required-checks` before packaging. [`.github/required-checks.json`](.github/required-checks.json) is the one home of the required-check list: `commit` checks must have succeeded on the tagged commit, and `pullRequest` checks are verified on the merged pull request's head only when that head's tree equals the tagged commit's tree. Anything missing, failed or pending fails closed. See [Branch protection on `main`](docs/git-workflow.md#branch-protection-on-main).
- **Release re-runs never replace published bytes.** The GitHub job uploads only assets missing from the release (no `--clobber`). An existing asset, including `SHA256SUMS` and the `provenance.sigstore.json` attestation bundle, must be completely uploaded and have the same SHA-256 as the freshly built file, using GitHub's reported asset digest or, when absent, a downloaded copy; otherwise the job fails. The NuGet job (`release-tool nuget`) publishes the five per-RID packages first, waits until nuget.org lists each, and pushes the pointer package last, so the pointer never refers to a missing platform package. For each package it asks nuget.org whether the version exists. If not, it pushes without `--skip-duplicate`, so a concurrent push also fails. If so, it downloads the registry package and compares every entry's name and SHA-256 with the built package, ignoring only nuget.org's `.signature.p7s` repository countersignature (the registry's file bytes always differ from the local file because of it); any other difference fails. A failure means different bytes already exist under that version: a maintainer must delete the specific GitHub asset deliberately, or release a new version for NuGet. The unit tests (`tests/PostgreSqlMcp.Verify.Tests`, CI job `unit-tests`) check these comparisons and the zip/tar.gz archive builders offline.
- **Reproducible and non-reproducible assets.** Built from the same source, the five archives (fixed timestamps, owners, modes and entry order; the Linux/macOS tar.gz use GNU tar format because .NET's PAX writer names extended headers after the process ID), the six npm tarballs (main and platform packages), the six `.nupkg` files and the CycloneDX SBOM are byte-identical across rebuilds, and so is `SHA256SUMS`, which lists them. `tools/PostgreSqlMcp.Build` packs the `.nupkg` files with NuGet's supported `DeterministicTimestamp` property fixed to 1980-01-01 (the earliest ZIP time; an inherited `SOURCE_DATE_EPOCH` does not override it), so no entry carries the wall clock; the entry order and the `nuget.psmdcp` name are already stable. `release-tool sbom` replaces dotnet-CycloneDX's random `serialNumber` (the generator can only omit it) and wall-clock `timestamp` (no option) with the commit time of the checked-out release commit and a version 8 UUID derived from the SHA-256 of the BOM without its serial number. The provenance bundle is not reproducible: it is signed once per workflow run. Consequently, after a partial publication, re-run the failed jobs of the same workflow run (same artifacts, same digests) instead of dispatching a new run for the same tag: a new run rebuilds identical packages, but its provenance bundle differs from the published `provenance.sigstore.json` and fails closed. The unit tests check the SBOM normalization and a double `dotnet pack` offline, and `packages --artifacts` requires the fixed timestamp on every entry of every built `.nupkg`.
- **Dependency audit** checks direct and transitive NuGet packages against known advisories. This is not proof that all vulnerabilities are absent.
- **CodeQL** scans C# and GitHub Actions with `security-extended`. C# uses real builds, including generated sources. Trusted main/scheduled runs publish code-scanning results; PRs scan both the base and candidate with read-only tokens, retain raw SARIF and run the trusted-base severity-delta gate. Extraction errors and missing reports fail closed. Review workflow changes as well as findings.
- **Scorecard** publishes repository-practice findings on main and weekly. Its score is not a vulnerability-free claim or profile achievement.
- **Supply-chain evidence** includes an application CycloneDX SBOM, SHA-256 checksums, requested GitHub build attestations and requested npm provenance. Verify the actual release evidence; NuGet OIDC is authentication, not NuGet package provenance. See [Security posture](docs/security-posture.md).
- **Dependabot** proposes dependency, action and .NET SDK (`global.json`) updates. Review advisory impact, release notes and relevant runtime behavior before merging; it does not authorize automatic publication.
- **Secret scanning** combines GitHub provider scanning/push protection with pinned, checksum-verified Gitleaks CLI over all reachable history. PostgreSQL URI/Npgsql and SQL Server credential rules use redacted logging, no uploaded secret reports, and exact fixture exceptions. Do not baseline leaks or widen exclusions to entire files/directories.
- **Container security** builds the actual image and runs pinned, checksum-verified Trivy against OS and application packages. HIGH/CRITICAL findings include unfixed vulnerabilities and fail the gate; do not suppress failures or add broad exemptions.

Use verified full action commit SHAs with version comments, least-privilege job permissions and checkout without persisted credentials. Verify action pins against the upstream action repository, following annotated tags to their commits. Never run untrusted pull-request code in a privileged `pull_request_target` or `workflow_run` context. Publishing jobs require narrowly scoped write permissions; validation jobs should remain read-only. The single exception is CodeQL's `pull-request-upload` job. It runs only for same-repository PRs and uses `security-events: write` solely to upload the candidate SARIF from the read-only scan, which gives the PR head a code-scanning check run. It never builds or executes PR code. See [GitHub's secure-use guidance](https://docs.github.com/en/actions/reference/security/secure-use).

Only authorized maintainers may push release tags, publish packages or change repository settings. Check every release/publication job and the actual registry endpoints before announcing availability. Cross-platform archives are build outputs, not proof of execution on every platform.

### Independent publisher setup

Release-tool changes do not replace immutable shipped artifacts; each release publishes a new version from its own `v<version>` tag.

Use this repository's `release` GitHub environment. Its deployment policy permits the **main branch only**, not `v*` tags; the workflow validates the supplied tag separately. The environment has no required reviewer, so a dispatched run publishes without waiting: the human gates are the dispatch itself, the `required-checks` preflight (every check in `.github/required-checks.json` green on the tagged commit) and npm's staged-package approval, a separate registry-side 2FA step. A reviewer was tried on 2026-11-19 and removed the same day because it duplicated the npm approval and left release runs waiting. Do not transfer credentials from another repository or depend on a job in one. Never put credentials in source, command history, issues or pull requests.

#### npm package trust and Windows setup

1. Sign in to npm as the package maintainer with publish access to **`@codegiveness/postgresql-sharp-mcp`** and its five platform packages (`@codegiveness/postgresql-sharp-mcp-win32-x64`, `-linux-x64`, `-linux-arm64`, `-darwin-x64`, `-darwin-arm64`), and enable account 2FA. A linked GitHub account in npm account settings establishes account identity/recovery; it does **not** authorize a GitHub Actions workflow to stage these packages.
2. npm configures trusted publishing only for a package that already exists ([npm trusted publishers](https://docs.npmjs.com/trusted-publishers/)), so the npm job fails while any platform package lacks one. For the first release that includes the platform packages, dispatch target `github` first. Then create each of the five once from Windows: verify its tarball from that release's GitHub assets as in [Approve each npm publication on Windows](#approve-each-npm-publication-on-windows), use the workstation-staged recovery command there with that platform tarball, and approve it with 2FA. These first platform versions have no CI provenance. Configure steps 3 and 4 for each platform package, then dispatch target `npm`. It skips package versions that already exist and stages the main package.
3. Open each package's **Settings → Trusted publishing** on npmjs.com and add **GitHub Actions** with organization/user **`codegiveness`**, repository **`postgresql-sharp-mcp`**, workflow filename **`release.yml`** (not a path), and environment **`release`**. Configure **stage-only** allowed actions: allow **`npm stage publish`**, leave **`Allow npm publish` disabled**, and leave **`Allow npm dist-tag` disabled**. Inspect all other package trusted publishers and remove any direct-publish route that would defeat the required human approval.
4. In each package's **Settings → Publishing access**, choose **Require two-factor authentication and disallow tokens**, then save. Do not create or use a bypass-2FA automation token. The staging workflow must use GitHub OIDC only; no `NPM_TOKEN`, `NODE_AUTH_TOKEN` or token fallback belongs in its npm job. Remove obsolete repository/environment npm publishing secrets and revoke obsolete publishing tokens through their owning account.
5. On the approving Windows workstation, install [Node.js **24.22.3**](https://nodejs.org/en/download), open a new PowerShell terminal so PATH is refreshed, and use **npm 12.2.3**, matching the release workflow's explicit versions. The general staging minimum is Node **22.14.0** and npm **11.15.0**, but npm 12.2.3 has the stricter Node engine requirement **`^22.22.2 || ^24.15.0 || >=26`**; the older staging minimum alone is not sufficient for this pinned CLI.

```powershell
node --version
npm.cmd install --global npm@12.2.3 --ignore-scripts --registry https://registry.npmjs.org/
npm.cmd --version
npm.cmd login --auth-type=web --registry https://registry.npmjs.org/
npm.cmd whoami --registry https://registry.npmjs.org/
```

Complete the login browser challenge on Windows and confirm the intended package-maintainer account (`codegiveness` for the current release). `npm.cmd` avoids PowerShell's script execution-policy issue with `npm.ps1`. Local login authenticates the human review/approval commands; it neither configures nor tests package OIDC trust, and `whoami` is not a trusted-publisher permission check.

A **newly created npm trusted publisher must complete its first successful publish within two days** or it expires. Create it when the reviewed workflow and Windows approver are ready. Staging alone is **not documented as satisfying that deadline**; complete approval and verify publication within the window, then check the configuration's status. If it expires, delete it and create a fresh matching stage-only configuration; do not enable direct publishing to avoid expiry. See [npm trust configuration and expiry](https://docs.npmjs.com/trusted-publishers) and [staged publishing](https://docs.npmjs.com/staged-publishing).

#### NuGet policy owned by this release

In the authorized NuGet account, create a **Trusted Publishing** policy matching GitHub owner **`codegiveness`**, repository **`postgresql-sharp-mcp`**, workflow filename **`release.yml`**, and environment **`release`**. Its package permission must cover exactly the six package IDs **`codegiveness.postgresql-sharp-mcp`** (the pointer) and **`codegiveness.postgresql-sharp-mcp.win-x64`**, **`.linux-x64`**, **`.linux-arm64`**, **`.osx-x64`** and **`.osx-arm64`** (the platform packages), with permission to publish their versions (and create those exact packages if needed; the five platform IDs are new in 0.7.2); do not use a broad package-prefix permission. The policy creator must have publishing authority over that package. Set **`NUGET_USERNAME`** to the **policy creator's NuGet profile username**, not the organization/policy-owner name, email or password:

```powershell
gh secret set NUGET_USERNAME --repo codegiveness/postgresql-sharp-mcp --env release
```

Enter the username at the prompt rather than copying a secret from another repository. GitHub OIDC exchanges for a short-lived NuGet key; no persistent NuGet API key is required. Reusing a username does not reuse another repository's trust policy. See [NuGet trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing).

#### Dispatch the exact existing release

Merge the reviewed release-tool/workflow changes to `main` before using them. Only dispatch after the account permissions, matching policies and the `v<version>` tag (for example `v0.7.9`) are ready. **Actions → Release → Run workflow** must select **main**. The equivalent commands below are alternatives; run only the intended target:

```powershell
# Default all: GitHub Release + npm staging + NuGet publication.
gh workflow run release.yml --repo codegiveness/postgresql-sharp-mcp --ref main -f tag=v0.7.9 -f target=all
# npm staging only; no GitHub Release or NuGet publication.
gh workflow run release.yml --repo codegiveness/postgresql-sharp-mcp --ref main -f tag=v0.7.9 -f target=npm
# NuGet publication only; no GitHub Release or npm staging.
gh workflow run release.yml --repo codegiveness/postgresql-sharp-mcp --ref main -f tag=v0.7.9 -f target=nuget
# GitHub Release only; no registry staging/publication.
gh workflow run release.yml --repo codegiveness/postgresql-sharp-mcp --ref main -f tag=v0.7.9 -f target=github
```

`target` choices are `all`, `github`, `npm` and `nuget`, defaulting to `all`. Every target retains common preflight, package/installed-distribution verification and attestation. npm-only and NuGet-only jobs tolerate an intentionally skipped GitHub Release job **only for their dedicated target**; failed/canceled prerequisites cannot reach a publisher. In `all` mode both registry jobs require successful GitHub Release publication. The npm command stages the exact attested tarball using `npm stage publish`, never approves it or calls direct `npm publish`. Its successful summary means **staged, pending Windows 2FA approval**, not published.

For a failed current main-dispatched workflow, `gh run rerun <run-id> --failed --repo codegiveness/postgresql-sharp-mcp` reuses its immutable artifacts. Expired/deleted artifacts fail closed; use a new main dispatch rather than compiling publisher tooling from tag source. Do not rerun an older token-based npm publisher as a substitute for the reviewed stage-only workflow.

#### Approve each npm publication on Windows

After the npm staging job succeeds, review each stage ID and intended `latest` tag. The job stages the five platform packages before the main package. Approve them in the same order, **platform packages first**, so the public main package never points at unpublished optional dependencies. Every public npm publication requires the maintainer's Windows 2FA approval. A successful dispatch, login, OIDC exchange or staging response is not approval.

Repeat this review for each package, setting `$Package` and its tarball name `$Tarball` in turn: `@codegiveness/postgresql-sharp-mcp-<os>-<cpu>` with `codegiveness-postgresql-sharp-mcp-<os>-<cpu>-0.7.9.tgz` for the five platforms, and finally `@codegiveness/postgresql-sharp-mcp` with `codegiveness-postgresql-sharp-mcp-0.7.9.tgz`:

```powershell
$Package = '@codegiveness/postgresql-sharp-mcp-win32-x64'
$Tarball = 'codegiveness-postgresql-sharp-mcp-win32-x64-0.7.9.tgz'
npm.cmd stage list $Package --registry https://registry.npmjs.org/
$StageId = Read-Host "Stage ID for $Package 0.7.9"
npm.cmd stage view $StageId --registry https://registry.npmjs.org/
npm.cmd stage download $StageId --registry https://registry.npmjs.org/
```

Confirm the stage is **`$Package@0.7.9`**, comes from the intended run and uses the intended dist-tag. Compare the downloaded staged tarball's SHA-256 against the attested release tarball before approval. For the 0.7.9 GitHub release:

```powershell
gh release download v0.7.9 --repo codegiveness/postgresql-sharp-mcp --pattern $Tarball --dir release-verification
gh attestation verify ./release-verification/$Tarball --repo codegiveness/postgresql-sharp-mcp --signer-workflow codegiveness/postgresql-sharp-mcp/.github/workflows/release.yml
Get-FileHash ./release-verification/$Tarball -Algorithm SHA256
$StagedTarball = Read-Host 'Path printed by npm stage download'
Get-FileHash $StagedTarball -Algorithm SHA256
```

Both hashes must match; also enforce the intended repository, `release.yml` signer, main ref and exact source commit in the attestation review. For dedicated-target artifacts, use the same-run immutable artifact and attestation verification procedure [above](#install-a-verified-release-artifact), not an unverified rebuild.

Only after that review, approve the exact stage:

```powershell
npm.cmd stage approve $StageId --registry https://registry.npmjs.org/
npm.cmd view "$Package@0.7.9" version dist.integrity dist.tarball --registry https://registry.npmjs.org/
npm.cmd view $Package dist-tags --registry https://registry.npmjs.org/
```

Before you approve the main package, check from the repository root that the public can download all five platform packages. The checkout must have the version you are releasing:

```powershell
dotnet run --project tools/PostgreSqlMcp.Release -c Release -- npm-ready
```

Approve the main package only when this command exits with code 0. npm can show a new version several minutes before its download works, so `npm view` is not enough. The command only reads the public registry: it needs no login and approves nothing.

After approving the main package last, check the public installation:

```powershell
npx.cmd --yes --allow-scripts=@codegiveness/postgresql-sharp-mcp --cache ./release-verification/npm-cache-0.7.9 '@codegiveness/postgresql-sharp-mcp@0.7.9' --version
```
Complete the command's **2FA/browser challenge on Windows** promptly; an expired or canceled challenge does not publish. npmjs.com's **Staged Packages → Approve** is an alternative with the same required 2FA, not an automated bypass. Approval cannot use workflow OIDC. Check public version, integrity/tarball equality and fresh-cache execution before announcing availability; check actual provenance evidence separately. A workstation-staged recovery must use the exact verified tarball with `npm.cmd stage publish ./release-verification/$Tarball --ignore-scripts --access public --tag latest --registry https://registry.npmjs.org/` and the same review/2FA approval; it does not gain CI provenance. Do not restage a version already pending approval or already published.

#### Recorded publication evidence

The [v0.3.3 GitHub Release](https://github.com/codegiveness/postgresql-sharp-mcp/releases/tag/v0.3.3) was published by [run 37737794459](https://github.com/codegiveness/postgresql-sharp-mcp/actions/runs/37737794459); its npm and NuGet jobs were skipped. Both downloaded package hashes matched the release manifest, and GitHub attestations passed with the exact workflow, main ref, source commit and hosted-runner identity enforced. Local npm/npx and NuGet tool installations reported **0.3.3.0** and passed help execution. The exact npm tarball was subsequently staged through the maintainer's local session and approved on Windows with 2FA. npm now reports **latest=0.3.3**; the public tarball is byte-identical to the attested GitHub asset, and fresh-cache public-registry npx version/help passed. This workstation-staged recovery has no CI npm provenance.

The independently dispatched [NuGet-only run 37742507501](https://github.com/codegiveness/postgresql-sharp-mcp/actions/runs/37742507501) passed preflight, real PostgreSQL integration, installed-package verification, packaging and attestation. Its first NuGet OIDC exchange returned HTTP 401. After the maintainer showed the active exact-package PostgreSQL policy and authorized setting `NUGET_USERNAME=codegiveness`, the failed-job rerun successfully exchanged OIDC credentials and published **0.3.3**. No job outside this repository and no persistent API key was used. The signed-in package initially showed **Validating**, and public indexing lagged upload acceptance. After registration marked the version listed, the public NuGet repository signature passed verification, all **60 non-signature payload entries** matched the attested GitHub original, and a fresh public-feed tool installation passed version/help at **0.3.3.0**. No new account was needed. npm OIDC staging remains unexercised until the reviewed workflow is deployed.

Local release-tool verification passed a locked build with zero warnings/errors, actionlint 1.7.12 and the real npm tarball staging dry-run with isolated configuration. Missing GitHub OIDC was rejected even with an inherited synthetic token. The dry-run submitted no stage and did not validate a real OIDC exchange. Registry publication and installation evidence above is separate from hosted execution of the new staging workflow.

The [0.3.1 release run](https://github.com/codegiveness/postgresql-sharp-mcp/actions/runs/37085312914) published the attested GitHub Release assets, but npm's publish endpoint returned HTTP 404 (“not found or no permission”), and NuGet's OIDC exchange returned HTTP 401 (“no matching trust policy”). These repeat the first 0.2.0 registry attempt's authorization failures; npm's response does not identify the exact permission or account mismatch. GitHub secrets were present, and neither failure establishes registry publication. These historical failures do not test the new stage-only setup; future releases require the package trust and target NuGet policy described above.

The [0.3.2 release run](https://github.com/codegiveness/postgresql-sharp-mcp/actions/runs/37571048770) passed packaging, installed-distribution verification, attestation and GitHub publication, but initially failed npm (HTTP 404) and NuGet OIDC (HTTP 401). npm publication was recovered with local browser approval; its public tarball matches the attested original and fresh-cache npx execution passed. The npm Actions job subsequently passed by skipping the existing immutable version, without adding CI provenance to the local publication.

NuGet publication was recovered through an explicitly owner-authorized isolated job outside this repository, using an existing OIDC policy. It verified the original PostgreSQL attestation before requesting credentials, ran no ordinary release jobs and pushed only the PostgreSQL 0.3.2 package. NuGet enforced the existing scope; no secret transfer or policy widening was needed. The registry signature and every package payload entry matched verification expectations; public-feed tool installation passed after indexing. That one-time recovery did not repair this repository's policy mismatch and is not the independent release procedure. Future NuGet dispatches need this repository's own matching policy; copying a username or depending on a job in another repository is not a substitute.

## GitHub profile recognition

GitHub's [contribution rules](https://docs.github.com/en/account-and-profile/reference/profile-contributions-reference) determine which activity appears on profiles. [Achievements](https://docs.github.com/en/account-and-profile/reference/profile-reference#earning-achievements) are a separate GitHub feature with criteria that may change; participation does not guarantee an award. Repository status badges are neither profile Achievements nor security certifications.

GitHub currently documents Achievements as a **public-preview** feature and explicitly says the Mars 2020 Helicopter Contributor award is no longer available. Its profile reference does not publish a complete authoritative list of current named-award thresholds; this project does not claim verified requirements for Pull Shark, Pair Extraordinaire, Galaxy Brain or other community-described awards. Qualifying contributions and earning an Achievement are different claims.

Useful issues, cohesive PRs, thoughtful reviews, genuinely helpful answers and truthful co-author attribution are welcome whether GitHub counts them or not. Do not manufacture activity, split trivial work, exchange stars/answers or bypass review to farm recognition. Displaying profile recognition is optional.
