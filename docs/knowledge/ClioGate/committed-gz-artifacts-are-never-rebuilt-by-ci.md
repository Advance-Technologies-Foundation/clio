---
description: clio/cliogate/*.gz are hand-committed binaries that no workflow regenerates, so a change under cliogate/Files/cs/** ships stale unless the archives are rebuilt in the same pull request - and nothing in the diff, the tests or the version files signals the drift
applies-to:
  - cliogate/Files/cs/
  - clio/cliogate/cliogate.gz
  - clio/cliogate/cliogate_netcore.gz
  - build.ps1
  - .github/workflows/build.yml
date: 2026-11-24
---

**What is true** — `clio/cliogate/cliogate.gz` and `cliogate_netcore.gz` are the artifacts a user
actually installs: `InstallGateCommand.GetPackagePath()` reads
`<ExecutingDirectory>/cliogate/<name>.gz`, and `clio.csproj` copies `cliogate\**` to output. They are
committed binaries produced by `build.ps1` (or the manual macOS steps in AGENTS.md). No workflow
rebuilds them: `cliogate/**` is compiled and tested only by the TeamCity build
`Team_Atf_ClioUnitTests` (step `ClioGate tests (net472)`, see
[clio-unit-tests-teamcity-config-is-hand-maintained](../infra/clio-unit-tests-teamcity-config-is-hand-maintained.md)),
`.github/workflows/build.yml` no longer watches those paths at all, and neither that build nor the
nuget release workflow ever runs the `compress` step.

**Why it is this way** — the gate builds for `net472` and `netstandard2.0` against a specific CreatioSDK, so the archive is
produced once on a developer machine rather than per CI run.

**What breaks if you ignore it** — every edit under `cliogate/Files/cs/**` that does not also
rebuild both archives ships source-only. The whole feedback loop reads green while it happens:
`cliogate.tests` passes against source the deployed binary does not contain, `clio/docs/commands/**`
quotes messages the installed gate never emits, and `descriptor.json` / `version.txt` are unchanged
by definition, so a site already on that `PackageVersion` reads as current. Observed on PR #1123,
where three merged fixes (an S1168 pair, the `DescribeAmbiguity` refusal rewrite, and an S3011
`BindingFlags` change) were all absent from both committed archives.

**How to check** — decompress both archives (`clio extract-pkg-zip <gz> -d <dir>`) and grep the
payload for a symbol the change introduced, using an untouched sibling symbol as the sensitivity
control. When shipping changed behavior, advance the package version and ModifiedOnUtc
in `descriptor.json`, and keep the build script's package version and InfoCommand in sync.
The assembly version in `version.txt` is independent; do not change it merely to match
the package version (see `BundledPackages.cs`).

The test targets (`net472` and `net10.0`) are test hosts. Inspect both `Files/Bin` and
`Files/Bin/netstandard` in each archive to check which assemblies actually ship.

Compare the archive's file list with the previous one as well. `build.ps1` packs with `--skip-pdb`,
because the build leaves `cliogate.pdb` and the SqlClient SNI `.pdb` files in `Files/Bin`. Without the
flag they ship in both archives: about 1.5 MB more uncompressed, and of no use on a target.
