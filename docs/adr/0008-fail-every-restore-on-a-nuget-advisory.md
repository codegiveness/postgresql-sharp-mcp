# 0008: Fail every restore on a published NuGet advisory

## Status

Accepted

## Context

NuGet checks every restored package against the known vulnerabilities published by the package source and reports a match as warning [NU1901 to NU1904](https://learn.microsoft.com/nuget/reference/errors-and-warnings/nu1901-nu1904), by severity from low to critical. For a project that targets .NET 10 or newer, [the audit covers transitive packages too](https://learn.microsoft.com/nuget/concepts/auditing-packages).

This repository treats warnings as errors. A new advisory therefore fails every restore, not only the `dependencies` job in [security.yml](../../.github/workflows/security.yml) that exists to audit packages. A commit that passed yesterday can fail today with no change in the repository.

## Decision

Keep this behavior deliberately: a published advisory of any severity, on a direct or transitive package, fails every restore. That includes local, CI, release and container builds. The build fails closed.

- `TreatWarningsAsErrors` stays on in `Directory.Build.props`, and NU1901 to NU1904 are not exempted from it.
- NuGet audit stays on, with mode `all` and level `low`.

The maintainer decided this on 2026-12-24.

## Alternatives considered

- **Only the dependency-audit job blocks**: other restores would report the advisory as a warning, so unrelated work and releases could continue. Not chosen, because a release or container build could then ship a package with a known vulnerability.

## Consequences

- No build or release passes a restore while a package it uses has a published advisory.
- A new advisory on a transitive package can block a release, and every open pull request, at any time.
- The way out is to update the package. If no fixed version can be used, add a reviewed, narrow and documented exception: a `NuGetAuditSuppress` item for that one advisory URL, with the reason beside it. Do not turn the audit off or exempt the warning codes.
- An exception must be removed when a fixed version is available.

## Evidence

- `TreatWarningsAsErrors` in [Directory.Build.props](../../Directory.Build.props). On 2026-12-24 `dotnet msbuild -getProperty` on `PostgreSqlMcp.csproj` reported `NuGetAudit=true`, `NuGetAuditMode=all`, `NuGetAuditLevel=low` and an empty `WarningsNotAsErrors`.
- Restores without audit overrides: [ci.yml](../../.github/workflows/ci.yml), [release.yml](../../.github/workflows/release.yml) and the [Dockerfile](../../Dockerfile), which copies `Directory.Build.props` before it restores.
- With SDK 11.0.101, a throwaway project with warnings as errors and a package version that has a known advisory failed `dotnet restore` with `error NU1903` and exit code 1.
- Not verified: a hosted CI, release or container run that failed because of an advisory.
