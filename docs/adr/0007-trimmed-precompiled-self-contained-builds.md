# 0007: Trim and precompile every self-contained build, with one program per package

## Status

Accepted

## Context

The npm platform packages, per-RID NuGet packages and standalone archives each bundle the whole .NET runtime: 35–40 MB compressed and about 86 MB unpacked on Linux x64. The npm installer also copies that runtime into the main package. Most of it is never used, and every start compiles the server's own code again.

The npm platform packages held two programs, the server and a separate installer, that shared one runtime folder. A runtime trimmed for the server lacks what the installer needs, and publishing the installer second replaces the trimmed files with full ones.

## Decision

Every build with a runtime identifier, and the .NET tool pack, sets `PublishTrimmed` with `TrimMode=partial`, `PublishReadyToRun`, and `JsonSerializerIsReflectionEnabledByDefault=true` in `PostgreSqlMcp.csproj`.

- Partial mode trims only assemblies that declare support for trimming, so this application's own assemblies stay whole.
- The npm installer is part of the server (`NpmInstaller.cs`), selected by the internal argument `--npm-postinstall`. `tools/PostgreSqlMcp.NpmInstall` is removed.
- `Directory.Build.targets` pins the trimmer version, because the per-RID and tool lock files record it and CI installs the newest 11.0.x SDK.
- CI runs the integration scenarios against the trimmed server as well as the framework-dependent build.

The framework-dependent build and the container image are unchanged.

## Alternatives considered

- **Precompile without trimming**: starts as fast, but the download grows from 37.8 MB to 40.5 MB.
- **Trim without precompiling**: smallest of the working options (11.1 MB), but startup takes about twice as long as before.
- **Native AOT**: about 10 MB, but the server did not start correctly. Tool registration and result serialization would have to stop using reflection, and .NET does not cross-compile it between operating systems, while one job builds all five platforms today.
- **A second runtime folder for the installer**: keeps two programs, but ships part of the runtime twice.

**Note, 2026-12-24: Native AOT measured again on Linux x64.** A partial spike was 9.5 MB compressed, against 18.9 MB for the trimmed build, and went from start to `tools/list` in 46 ms instead of 251 ms. Some tools still failed, probably because their results use anonymous types (not confirmed), and .NET still does not compile Native AOT across operating systems. The rejection still holds.

## Consequences

- Downloads are about half the size on every platform, and the server starts faster with less memory. Repeated queries are not faster.
- A framework member reached only through reflection can be missing at run time. Trim warnings fail the build, and the added CI step exercises the published form on Linux x64.
- Updating the trimmer means changing its pin and six lock files together.
- Not covered by the integration scenarios: Kerberos/GSS authentication. Windows and macOS run the package installation checks, not the database scenarios.

## Evidence

One Linux x64 machine with PostgreSQL 18, median of seven runs, prototype of the same settings:

| Build | Compressed | Unpacked | Startup to tool list | First query | Idle RSS | RSS after 301 queries |
| --- | --- | --- | --- | --- | --- | --- |
| Before | 37.8 MB | 86 MB | 297 ms | 189 ms | 65 MB | 97 MB |
| Trimmed and precompiled | 18.6 MB | 42 MB | 192 ms | 104 ms | 48 MB | 81 MB |

- `verify integration --server <trimmed executable>` passes the same 28 checks as the framework-dependent build.
- `verify packages` installs and runs the npm, npx and .NET tool distributions on Linux x64.
- Shipped in [CHANGELOG 0.7.8](../../CHANGELOG.md) by commit `96af611` ([#117](https://github.com/codegiveness/postgresql-sharp-mcp/pull/117)).
