# Bundled Creatio packages — how to put a new version into clio

clio ships two Creatio packages inside its own distribution and installs them into an environment on
request. This article is the procedure for replacing one of those archives, and the platform facts you need
in order not to break it silently.

Read it before touching any of:

- `clio/CrtProcessBuilder/*.gz`, `clio/cliogate/*.gz` — the archives themselves
- `clio/Common/BundledPackages.cs` — the identity constants
- `clio/Common/BundledPackageCatalog.cs` — the reader that answers what the distribution carries
- `clio/Common/BundledPackageConvergence.cs` — the rule that decides an environment is behind
- `clio.tests/Common/BundledProcessBuilderPackageTests.cs` — the pins
- a `[RequiresPackage]` version literal

## The two packages

| | `cliogate` | `CrtProcessBuilder` |
|---|---|---|
| Ships | a **prebuilt assembly** per framework (`Files/Bin`, `Files/Bin/netstandard`) | **source only** — no assembly at all |
| Who compiles | nobody; the DLL is loaded as-is | the TARGET environment, during installation — substantially slower than a plain package install, by an amount that is a property of the target (configuration size, host, load) and not of clio. Deliberately no figure: `AGENTS.md` sends agents here, and a range on an agent surface stops being an estimate — one was read out of the MCP tool description and repeated to a user as a promise |
| Archives | one per framework, chosen by `IsNetCore` | one, for every runtime |
| Install verb | `install-gate` | `install-process-builder` |
| Source repo | in this repo (`cliogate/`), regenerable via `build.ps1` | separate `ProcessBuilder` repo, produced by hand |
| Build procedure | see the ClioGate sections in `AGENTS.md` | this article |

The asymmetry matters for review: a changed `cliogate.gz` can be checked by rebuilding it from in-repo
sources, a changed `CrtProcessBuilder.gz` cannot. That is why the latter carries pins (below).

## The third package — `CrtDashboardsMigratorApp`

Added after the two above and deliberately closer to `cliogate` than to the process builder: it ships
**prebuilt**, and the archive IS the package's SDLC (Jenkins) build — the package `.gz` inside the build zip,
carrying `Files/Bin/CrtDashboardsMigratorApp.dll` (net472) and `Files/Bin/netstandard/CrtDashboardsMigratorApp.dll`
(.NET). The target loads the assembly for its runtime instead of compiling the package; its configuration build
for the package's schemas and the restart still happen. It goes through the same install command as the
process builder (`install-dashboards-migrator`, `InstallBundledPackageCommand`), so the downgrade refusals,
the restart wait and the ungated `Ping` outcome check (`/rest/DashboardsMigratorPingService/Ping`) apply unchanged.

**Its version comes from the app, not from clio.** This package is a composable app, so it declares its
version in `Files/app-descriptor.json` — the number Marketplace and the App Hub show (1.1.3, 1.1.4). clio
reports that number and pins it, the same way it reports the version a knowledge bundle or a toolkit plugin
declares for itself. Nothing stamps `PackageVersion` into the package descriptor; the process builder, which
is a plain package and not an app, still carries one and is read from there.

**Prebuilt is a requirement here, not a preference.** The package carries an `InstallScripts.AfterInstall`
entry that seeds the `DashboardMigrationLog` column rights, and the platform resolves an install script's class
from the package's OWN assembly: `PackageInstallUtilities.ResolveInstallScriptAssemblyPath` looks for
`<package>.dll` and throws `AssemblyPathNotFound` ("Please compile package") when it is absent. Install scripts
run before the configuration build, so a source-only archive has no assembly to run them from — observed on a
stand as a failed install. An archive of this package without `Files/Bin` therefore installs without ever
applying the rights, which is why the guard fixture requires both the assemblies and the install script.

Nothing is built on the bundling machine, so the procedure below — build, tests, `git archive`, stripping
`Files/Bin` — does NOT apply to it. Its whole procedure is one script:

```powershell
pwsh ./rebundle-dashboards-migrator.ps1 -BuildZip '<SDLC build share>\ComposableApps\CrtDashboardsMigratorApp\<X.Y.Z>\CrtDashboardsMigratorApp_<X.Y.Z>.zip'
```

It unpacks the build, reads the app version from `Files/app-descriptor.json` and refuses a build whose app
version is lower than the one clio ships, packs with `--skip-pdb`, verifies the inventory (exactly the two
package assemblies, `Data/` allowed because its bound rows only register the migration page and its permission,
no `SqlScripts/`, the `DashboardsMigratorPingService` schema present),
rewrites the pins in `clio.tests/Common/BundledDashboardsMigratorPackageTests.cs` and rebuilds clio. The
provenance pin is the SHA-256 of the build zip (`ExpectedSourceBuildSha256`); the commit is on the build's page
in the SDLC app. Facts 1–3 below (UId, `ModifiedOnUtc`, installed-vs-serving) hold for it exactly as for the
process builder; the package-side contract (Ping route and answer, both assemblies) is
listed in that repository's `RELEASE.md`, step 8.

## Platform facts you must know first

Three separate decisions, often confused. Getting them mixed up is what makes a rebundle fail silently.

**1. "New package or existing?" — decided by `UId`.**
`PackageDBStorage.SavePackageDescriptor` fetches `SysPackage` by `UId`. Not found → new row. So NEVER change
a package's `UId` to force an update: you would install a second package alongside the first, and with two
assemblies declaring the same service `CustomServicesParser` silently keeps whichever it enumerates first.

**2. "Did the descriptor change?" — decided by `ModifiedOnUtc`, NOT by `PackageVersion`.**
`PackageStorageComposer.ApplySourcePackageChanges` compares the descriptor's `ModifiedOnUtc` (and the
repository revision) and sets `IsPackageDescriptorChanged`. Without that flag,
`SavePackageDescriptor` returns early at its `GetIsPackageDescriptorModified` guard and never reaches the
`SysPackage.Version` assignment. The chain on the zip-install path is:

```
PackageInstallerService.InstallPackage(zip)
  -> PackageZipInstaller.Install
      -> ISystemPackageManager.Add / .Save
          -> SystemPackageManager.ComposesPackages -> IPackageComposer (SimplePackageComposer)
              -> PackageStorageComposer.ApplySourcePackageChanges   <- the ModifiedOnUtc comparison
  -> PackageDBStorage.SavePackageDescriptor                          <- writes SysPackage.Version
```

So: **the date decides WHETHER the row is rewritten, the version decides WHAT lands in it.** A version
bumped alone installs cleanly and leaves the recorded version behind — which is the version clio compares
against, so an environment upgraded correctly still looks out of date. Verified on two stands (net472 and
.NET 8) on 2026-08-05, in both directions.

The mirror case is the one that catches people out, because nothing about it looks wrong: **date moved,
version unchanged.** The row IS rewritten — with the same version. The sources land, the target compiles
them, everything works. But clio decides whether to ask an environment to update by comparing versions, so
every environment that already has the package compares as converged and is never asked. The rebundle
reaches new installs only, silently. This is why the version must move on every rebundle, and why
`rebundle-process-builder.ps1` refuses to run without a higher one.

Re-measured on 2026-08-06 on an internal net472 stand, which added one property worth knowing: the
comparison is **"differs", not "is later"**. Installing an archive whose `ModifiedOnUtc` is EARLIER than the
recorded one still rewrites the row — the recorded version went `1.1.0.2` -> `1.1.0.1` and the install
reported success. So `SysPackage.Version` is not monotonic and carries no guarantee of being the highest
version ever installed; it is simply whatever the last descriptor with a different timestamp said. Do not
build a "has it been upgraded" check on the assumption that it only ever moves forward. The same run
re-confirmed the silent half: an archive declaring `1.1.0.3` with an unchanged timestamp installed with
exit 0 and left `1.1.0.2` recorded.

`clio set-pkg-version` writes both fields, so this cannot happen through the supported path. Only a hand
edit of `descriptor.json` can produce it.

**3. "Did it compile?" — not answerable from the database.**
For a source-only package, accepting the archive and compiling it are separate events. The recorded version
moves on ACCEPT; a failed configuration build leaves the last successfully built assembly serving. The
database therefore cannot distinguish "installed" from "working" — which is why
`install-process-builder` probes the service after installing rather than trusting the install call.

## Procedure — replacing `CrtProcessBuilder.gz`

### The version moves on every rebundle

There is no "decide whether to raise it" step any more, and no floor constant to raise. clio reads the
shipped version out of the archive itself (`IBundledPackageCatalog`) and compares it against what the
environment recorded; that comparison is the entire delivery mechanism. So:

- **raising it is the only way a change reaches an existing environment** — see fact 2 for what happens
  when it does not. This is what the rule protects, so it also bounds the rule: **before the FIRST release**,
  while the version exists only on the delivering branch and no environment carries it, there is nothing to
  propagate to and re-cutting under the same version is correct — only `ModifiedOnUtc` has to move. The
  script still refuses; do that one by hand (the manual steps below) and record why in the commit message. A
  flag for it would be a permanent hole bought for a one-off;
- **lowering it now REFUSES**, it does not merely fail to propagate: `install-process-builder` reads the
  environment's recorded version and will not move it backwards without `--force`. So a rebundle that
  lowers the version, or an older clio pointed at a stand that already carries a newer package, is turned
  away on every such environment;
- **raising it costs nothing to MAINTAIN, and that is not the same as costing nothing.** Nothing on the
  clio side has to be kept in step with it — no constant, no literal. What used to be true and is
  half-true again is the delivery cost: the version was once also the `[RequiresPackage]` floor, and the
  floor is gone, but `IBundledPackageConvergence` reintroduced the same refusal with a narrower blast
  radius. `RequiredPackageChecker` **throws** on a convergence refusal (`PackageRequirementException`),
  after the requirement gate has already passed — so an environment below the bundled version cannot run
  the affected commands until it reinstalls, and for a source-shipped package like `CrtProcessBuilder`
  that reinstall is a configuration build plus an instance restart, measured in minutes.

  The gate is **TRIGGERED requirements, not decorated commands**, and the difference is worth the clause
  because "decorated" invites a `grep` for the attribute and a wrong conclusion. `RequiredPackageChecker`
  reflects first and evaluates convergence only inside its per-requirement loop, so a command with no
  triggered requirement returns before touching the package list at all — no HTTP, no convergence. And
  `CollectTriggeredRequirements` adds a PROPERTY-level requirement only when its bool flag is `true`, so
  a conditionally-decorated command invoked without that flag is equally unaffected. Everything else
  keeps working, which is the whole of the difference from the old floor.

  **So rebundle when the archive's BEHAVIOUR changes, and once more at the end for everything else.**
  A comment, a docblock or a renamed local still moves the archive bytes (this package ships as SOURCE),
  and the provenance sentence in the commit message only has to be true at the cut — so batching those
  into the last rebundle before the pull request produces the same archive, the same true sentence, and
  one recompile instead of one per review round.

  Be precise about who pays, because it is easy to overstate. Versions cut on an unpushed branch reach no
  user: everyone jumps from what they had straight to the final one and recompiles ONCE however many times
  the branch bumped. The environment that pays per bump is the STAND the branch is being tested on —
  which is real, is where manual verification happens, and is exactly where an extra five minutes lands
  on the person doing it.

  **And it lands on whoever is VERIFYING the branch, not only on whoever cut the version.** Observed
  rather than predicted: a rebundle to `1.4.0.63` left a reviewer's clio carrying .63 against a stand
  still on .61, and convergence refused `describe-business-process` outright — *"This clio carries
  CrtProcessBuilder 1.4.0.63, but the target environment has 1.4.0.61."* They finished the check through
  OData, which carries no `[RequiresPackage]` and therefore no gate. So a rebundle mid-review breaks the
  review, and the person it breaks is not the person who chose to cut. If someone is verifying against a
  stand, either reinstall it in the same breath or tell them the version moved.

An explicit `[RequiresPackage("CrtProcessBuilder", "X.Y.Z.W")]` literal is a separate and much rarer thing:
add one in the commit where a command starts calling an operation an older server does not have. It states
what the CODE needs, not what environments should converge to. A guard test asserts the shipped archive
satisfies every such literal — class-level and property-level — so clio can never demand a version it does
not itself carry.

**A server-side change with a SECURITY character needs a literal, always.** A new permission check, a
tightened validator, a fixed authorization hole: those must be a `[RequiresPackage]` version, never left to
convergence. Convergence warns and proceeds when it cannot read the archive, and it is a delivery policy
rather than a gate — only the literal fails closed.

### Two branches, two restamps — the second merger RE-CUTS, it does not pick a version

When two branches each rebundle, each carries its own `descriptor.json` bump, and if neither branch is a
descendant of the other's restamp those bumps are independent. Merging them conflicts on that file.

**Resolve it by re-cutting from the merged tree. Never by choosing one side's version.**

This conflict is worth its own rule because of a property the others here do not have: **both resolutions
look correct.** Take the other branch's line and the archive holds one branch's bytes under a number that
promises both; take your own and you get the same thing mirrored. Nothing downstream disagrees with you —
only the SHA is computed from the archive, yet all four pins are refreshed together, so they are
self-consistent whatever is in it,
and `ExpectedProducingCommit` names a commit that genuinely was HEAD when the bytes were packed. Every
test passes, the provenance is honest about the commit, and the version is still a claim about content
that nobody made. Compare the failure modes above, where at least one resolution is visibly worse.

The rule that prevents it is the same one the whole section rests on, applied to the merge: **a version
moves because the CONTENT changed, not because circumstances did.** A stand that has moved ahead, a peer
who took the next number, a rebase that changed nothing in the sources — none of those is a reason to cut
a new number, and none is a reason to reuse one either. Re-cutting from the merged tree is what makes the
number mean "these bytes" again, and it is cheap: the script does the whole thing in one call.

A corollary, learned the expensive way: **claim the number before you cut, not after.** Two archives were
produced under `1.4.0.9` on one day by two branches that fork off each other, and the number is burned —
a gap in the sequence is always cheaper than a number that names two different sets of bytes. Others are
skipped for the same reason. **There is no curated list of burned numbers, and you should not go looking
for one** — two files have carried one, both went stale, and the test file's went stale four times. A list
of gaps is write-only knowledge: appended to by whoever burns a number, read by nobody until it is already
wrong.

Choose the next number like this instead.

1. **Go up from YOUR OWN last cut.** `ExpectedArchiveVersion` in
   `clio.tests/Common/BundledProcessBuilderPackageTests.cs` is it. That is what makes your change
   detectable to an environment that already carries your package, which is the whole purpose of the
   version moving.
2. **Check the candidate is not already taken by anyone**, in BOTH histories — a cut can exist in the
   package repository without ever reaching a clio commit (`1.4.0.4` and `1.4.0.6` are real examples):

   ```
   git -C <clio> log --all -p -- clio.tests/Common/BundledProcessBuilderPackageTests.cs      | grep -oE 'ExpectedArchiveVersion = "[0-9.]+"' | sort -u -V
   git -C <package repo> log --all -p -- packages/CrtProcessBuilder/descriptor.json      | grep -oE '"PackageVersion": "[0-9.]+"' | sort -u -V
   ```

   `sort -V`, not plain `sort`: `1.4.0.9` sorts above `1.4.0.27` lexically. If your candidate appears,
   skip to the next free one.
3. **Do NOT take one above the global maximum.** Another branch may sit far ahead — at the time of
   writing one is three minor digits up — and adopting its number buys nothing: your archive still does
   not contain its work, which is exactly the "newer stops meaning contains" trap described below. The
   collision worth preventing is two archives under the SAME number, not two branches at different
   heights.

And claim the number before you cut, not after.

And do not read a stand's installed version as the sequence's high-water mark. It records what someone
last installed, which may be a branch that never merges. The sequence is owned by the branches, not by
the environment.

### A numeric floor cannot express a CAPABILITY once two branches cut numbers

`[RequiresPackage("X", "A.B.C.D")]` says "this code needs version D or later", and the guard fixture
checks the shipped archive satisfies every such literal. Both are comparisons of NUMBERS. They express
"at least this version" and they cannot express "contains this capability" — which is the same thing only
while every version comes from ONE line of development.

Two branches cutting independently break that. A branch whose floor is `1.4.0.8` and whose feature
landed in its own `1.4.0.16` will happily ship an archive numbered `1.4.0.18` cut from the OTHER branch:
18 ≥ 8, the literal is satisfied, the guard fixture is green, and the capability is absent. The tool
description, the prompt, the capability map and the E2E all promise it; the server silently drops the
field it does not know and answers success. That is the failure the floor exists to prevent, reached
through the floor's own arithmetic.

It is the same root as the second-merger rule above, seen from the other end: **"newer" stops meaning**
**"contains" as soon as two version numbers come from trees that do not contain each other.** Nothing
in either repository detects it, for the reason the previous section gives — the fixture can compare
numbers, not ask what an archive can do.

So when a branch takes an archive cut from a branch that is not its ancestor, the floor is not evidence.
Check the CAPABILITY, in the bytes:

- decompress the committed archive and grep for something distinctive to the feature —
  `python -c "import gzip;print(gzip.open('clio/<Pkg>/<Pkg>.gz','rb').read().count(b'<probe>'))"` — and
  note that this searches the WHOLE archive, which is the wider scope the next bullet warns about;
- **a field NAME cannot be a probe at all.** One name lives in three separate contracts — create,
  describe and modify — and which of the three carries it is the only thing that distinguishes a feature
  from its ancestor. `DataMember(Name = "caption")` counts 7 across the archive that does NOT support an
  editable caption (1 in the create contract, 3 in describe, 3 in the descriptor contracts) and 0 in the
  modify contract of that same archive. Both numbers are true and they are about different things, so the
  count answers a question nobody asked. Only a FIELD ON A NAMED TYPE settles it: here
  `ProcessElementUpdateDescriptor.Caption`, 0 without the feature and 1 with it;
- a probe that agrees with what you already believe is the expensive kind, and agreeing is not evidence
  even when the conclusion turns out right. The zero above was measured by someone who grepped the modify
  contract because that is where they had added the field — not because they had reasoned that the older
  copies live in the create and describe contracts. The same command one directory wider returns 7 and
  reads as "the feature is present", which is the answer that opens a pull request. Confirm a probe can
  come back BOTH ways: run it against an archive that definitely lacks the feature and one that
  definitely has it.

### The currency gates prove the cut was current WHEN CUT, not that it still is

`rebundle-process-builder.ps1` refuses a dirty tree, a detached HEAD, and a branch behind its upstream. All
three are asserted at CUT time — and the third only when the branch HAS an upstream. With none configured
the comparison is skipped and the run still reports success, so a green run does not by itself mean
currency was asserted. The script says so on that line; the point here is that the runbook must not read
as if it always is. None of them says anything about the archive falling behind the branch
AFTERWARDS — and that is not a hole in the gates, it is their boundary, as principled as the fact that
"behind" is measured against the upstream ref as last fetched.

It has already cost a shipped fix. An archive was cut at `1.4.0.15` from a clean, current checkout; a
Blocker fix to the package landed in the next commit; and the branch then carried a bundled archive whose
sources did not contain it. The pin was not wrong — that commit really was HEAD when the bytes were
packed. Every test passed on both sides: the package's suite proved the fix, the clio guard fixture proved
the pins matched the archive, and nothing compared the two.

**No test in either repository can catch this, and that is worth understanding rather than working**
**around.** A fixture in clio has one repository open, so it cannot ask where the package repository's
branch now points. The script holds both, but it is not running at the moment that matters. The check
belongs to the MERGE, not to the cut — so until CI checks out both sides, it is a human step:

- before opening a pull request, and again before marking one ready, confirm the package repository has no
  commit touching package sources after `ExpectedProducingCommit`. One command answers it:
  `git -C <package repo> log --oneline <ExpectedProducingCommit>..HEAD -- packages/<Package>/`;
- a restamp commit is the expected exception — it is what the cut itself produced. Anything else means the
  archive is stale and the fix must be re-cut;
- treat this as part of the pre-PR gate, not as tidiness. A stale archive ships a version number that
  promises a fix the bytes do not carry, which is worse than shipping neither.

**Keep the pinned commit REACHABLE, or that one command stops working.** The check above is the only
control on an archive that is otherwise opaque to review, and it depends entirely on
`ExpectedProducingCommit` still resolving in the package repository. A squash or rebase merge creates a
new commit and does not preserve the SHA on the base branch, and deleting the source branch on merge
takes the original with it — at which point the sole prescribed provenance check for a binary installed
onto customer environments is permanently unrunnable, while
`ExpectedProducingCommit_ShouldBeAFullCommitId` keeps passing, because it only validates that the string
is forty hex characters.

So **tag the producing commit in the package repository before merging**, named for the version it
produced, and push the tag:

```bash
git -C <package repo> tag -a crtprocessbuilder-<version> <ExpectedProducingCommit> -m "<why>"
git -C <package repo> push origin crtprocessbuilder-<version>
```

A tag survives every merge mode and every branch deletion, needs no agreement about how the package PR
is merged, and costs one command. The alternative — requiring a true merge commit and re-pinning to the
resulting SHA on the default branch — also works, but it makes a review control depend on a merge-button
choice someone else makes later.

### The rebundle is tested on the process-designer lane before it merges

A pull request that changes `clio/CrtProcessBuilder/**` queues the TeamCity configuration
`TestLab_LoadTesting_ClioMcpTest_ClioMcpE2eProcessDesigner` (`.github/workflows/teamcity-mcp-e2e.yml`,
ENG-97005). It installs the archive from that branch's own build output and runs the whole
`McpE2E.ProcessDesigner` category, which makes it the only automated check of the bytes against a live Creatio:
the unit lane proves the pins match the archive, not that the archive works. Do not merge a rebundle before its
status `CLIO MCP e2e process designer (CLIO MCP ProcessDesigner)` is green. Read a red one the way
`docs/knowledge/Tests/the-atf-mcp-e2e-check-goes-green-on-its-own.md` says: take a second reading before blaming
the archive, and never lower a `[RequiresPackage]` floor to turn it green.

### One call — `rebundle-process-builder.ps1`

The whole procedure, from the repository root:

```powershell
pwsh ./rebundle-process-builder.ps1 -PackageRepoPath <ProcessBuilder checkout> -Version 1.0.1.0
```

`-Version` is required and must be HIGHER than the version currently in the descriptor. The script refuses
before touching anything otherwise — an equal version publishes to nobody, and a lower one is worse:
`SysPackage.Version` is not monotonic (fact 2), so it would pin environments below what clio ships.

**When the package branch has already committed its own stamp, cut by hand from that commit.** The script is
built for one order: the checkout sits on the PRE-stamp commit, the script stamps `descriptor.json` itself, packs
the commit with that file overlaid, and the stamp is committed afterwards. When the package branch committed and
tagged the stamp first (`set-pkg-version`, tag `crtprocessbuilder-<version>` on the stamp commit), the descriptor
already carries the target version, so the script refuses `-Version <that version>` at its version check - which
runs AFTER step 1 has built the package into `Files/Bin` and run its suite, and BEFORE step 2 writes the
descriptor. It has no same-version flag on purpose. Do not raise `-Version` to get past it: that restamps the
checkout and ships a version and stamp no package commit carries. Do not check out the pre-stamp commit either:
re-stamping writes a new `ModifiedOnUtc`, and the bytes no longer match the tagged cut.

Instead follow [Without the script](#without-the-script) from the stamp commit, with exactly these steps left out:

- **2 and 2c** - the stamp is already made and committed;
- **the `descriptor.json` overlay in 3b** - export the stamp commit with the two `-c` flags and pack the export
  as it is, so every archive entry, the descriptor included, is that commit's blob.

Everything else stays mandatory, and the script is no longer there to do it:

- **1 - build the package and run its tests.** Those tests are the only check that each operation is still bound
  to its authorization gate; clio's own pins cannot see a gate moved between handlers.
- **2b - check the schema descriptors' `ModifiedOnUtc`**, and compare the compile marker's against
  `ExpectedSchemaDescriptorModifiedOnUtc`.
- **The version must be higher than the one clio already ships**, read out of the committed
  `clio/CrtProcessBuilder/CrtProcessBuilder.gz` BEFORE step 4 overwrites it - not only higher than the
  descriptor's previous version. A stale branch can otherwise cut an archive below the shipped one, and nothing
  downstream refuses it.
- **3, 4 and 5** - remove `Files/Bin`, pack with `--skip-pdb`, and check the inventory (two DLLs, both under
  `Files/Libs`, the compile marker, no own assembly, nothing outside the allowed top-level set).
- **The pins** - the four provenance pins by hand as well as the three hand-maintained ones.
  `ExpectedProducingCommit` is then the stamp commit itself, whose `descriptor.json` carries the pinned version
  and `ModifiedOnUtc`.
- **Rebuild clio** (the script's step 7): an install resolves the archive from the build output, so until then
  every local install ships the previous one.

Add `-Configuration` / `-Framework` when more than one clio build output exists. The script refuses to
guess, because whichever it picks is the one that receives the new archive; the others keep the previous
one and an install run from them ships it. It names them all at the end.

What it does beyond running the steps below:

- refreshes all four pins in the same run, so "the pins are stale" stops being a
  reachable state — **with one deliberate exception: under `-SkipTests` the SHA pin is left alone**
  (`rebundle-process-builder.ps1:623-634`, and the run says so in yellow). Refreshing it is what makes a
  rebundle reviewable by diff, and refreshing it after a run that skipped the package's own gate tests
  would leave nothing red anywhere — so the stale pin IS the signal. Set it by hand from
  `shasum -a 256 clio/CrtProcessBuilder/CrtProcessBuilder.gz` (uppercase) once you have run those tests
  yourself, and say in the commit message what you ran;
- reads the archive back and checks the inventory — exactly two DLLs and both from `Files/Libs`, the compile
  marker present, the package's own assembly absent, and nothing outside the allowed top-level set (in
  particular no `SqlScripts/` or `Data/`, which the target EXECUTES at install time). The guard fixture now
  pins all of that too, so a bad rebundle fails CI as well; the value of having it here is that the script
  stops you BEFORE the archive and its pins are committed, and before step 6 rewrites the SHA pin from the
  very archive that is wrong;
- verifies `ModifiedOnUtc` actually MOVED, rather than merely being present;
- rebuilds clio, and reports every other build output that now holds a different archive or none.

It deliberately does NOT commit. Step 8 — committing both repositories and naming the producing commit
in the clio message — is a judgement call and stays with you.

### On macOS

Three things the script needs that a Mac does not have by default. None is a reason to fall back to the
manual steps — all three were settled on 2026-09-16 and the script then ran end to end.

- **`pwsh` installs as a .NET global tool**: `dotnet tool install --global --version 7.4.6 PowerShell`
  (the unpinned install fails with *"Settings file 'DotnetToolSettings.xml' was not found"*). So "a host
  without PowerShell" is rarely the real situation on a Mac.
- **Point PATH at an SDK that reads `.slnx`** (9.0.200+) before invoking it, or step 1 dies on
  `MSBuild4068: The element <Solution> is unrecognized` while building the package solution.
- **Step 1 builds and tests the PACKAGE**, and on a Mac that step needs the package repo's
  `.application/<tfm>/core-bin` populated — see that repository's `CLAUDE.md`, which also records that the
  suite runs under `-c dev-n8` (net8.0) and not under `-c dev-nf` (net472 → Mono → 1577 of 1729 fixtures
  die in SetUp). If you run the suite yourself in that configuration, `-SkipTests` here is honest; say so
  in the commit message along with what you ran instead.

### Without the script

The script requires `pwsh` (see above — on macOS it is one `dotnet tool install`). The steps below are
what it runs, and they are the fallback on a host without PowerShell — the same arrangement `AGENTS.md`
uses for `cliogate`'s `build.ps1`. Read them anyway: they carry the REASONS, and a script that fails is
only useful to someone who knows what each step protects.

> **`X.Y.Z.W` means four plain numbers — no `-rc`, no `-dev`, no suffix of any kind.** The script cannot emit
> one (`[version]::TryParse` rejects it); by hand you can, so the rule is enforced twice more downstream:
> `InstallProcessBuilderCommand` REFUSES to install a distribution whose bundled version carries a suffix,
> and the `ExpectedArchiveVersion` pin in `BundledProcessBuilderPackageTests` refuses to let one be
> committed. `BundledPackageConvergence` neither refuses nor compares it — it warns that the distribution
> cannot be compared and allows the call through.
>
> That split is deliberate and both halves were arrived at by getting it wrong first, so do not "simplify" it:
>
> - **The reader must not refuse.** Enforcing the rule in `IBundledPackageCatalog.TryGetVersion` was tried and
>   reverted. A refusal there comes back as `false`, which already means "I could not read it", and the install
>   command answers that by installing anyway — so the downgrade guard went blind and a suffixed distribution
>   could roll a shared environment back from any version, undetected.
> - **Convergence must not refuse either.** That was tried too. `PackageVersion` ranks an empty suffix BELOW a
>   non-empty one (GA < rc), so a bundled `1.0.1.0-rc` makes an environment recording the GA `1.0.1.0` — and
>   every lower version — read as behind. Convergence refused every gated call and named the install as the
>   remedy; the install refused the same distribution as malformed; and `--force` is unavailable over MCP. The
>   whole process-designer surface dead, with no in-band way out, over a defect in clio.
>
> A suffix on the version an ENVIRONMENT records is fine and is simply ignored.

### In the `ProcessBuilder` repository

```powershell
# 1. The target will have to compile these sources - make sure they do.
dotnet build MainSolution.slnx -c dev-nf
dotnet test tests/CrtProcessBuilder/CrtProcessBuilder.Tests.csproj -c dev-nf

# 2. Move BOTH fields - PackageVersion and ModifiedOnUtc - and move the version UP. Fact 2 is why:
#    the date is what makes the target rewrite the SysPackage row at all, and the version is what
#    clio compares to decide whether an environment needs updating. Move only the date and the
#    change reaches nobody who already has the package; move only the version and it installs
#    without being recorded.
#
#    The command is the way to do that in one step, and it is what the pins expect (it clears the
#    milliseconds, giving the `000` suffix the guard fixture uses as a provenance oracle). It is NOT
#    a technical requirement, and the earlier wording here ("never by editing descriptor.json") was
#    too strong: a hand edit that moves both fields works, because the platform's comparison is
#    "differs", not "is later" - measured, see fact 2.
dotnet <clio>/clio/bin/Debug/net8.0/clio.dll set-pkg-version ./packages/CrtProcessBuilder `
  --package-version X.Y.Z.W

# 2b. SCHEMA descriptors are NOT covered by that command - it stamps the package descriptor only. Check
#     every Schemas/*/descriptor.json for a plausible ModifiedOnUtc and correct it if not. This is not
#     hypothetical: the compile-marker schema shipped for a day carrying LOCAL time in a UTC-labelled
#     field (05:42:51Z for a file written at 08:46Z, i.e. exactly the +03:00 offset), because
#     PackageDescriptor.ClearMilliseconds dropped DateTime.Kind and ToUniversalTime then treated the
#     value as local. The producing bug is fixed, so a schema saved by a current clio is correct - but a
#     descriptor written before the fix keeps its wrong value, since nothing re-stamps it.

# 2c. COMMIT the restamped descriptor.json in THIS repository, in the same change as the rebundle. Not
#     housekeeping: the clio-side SHA-256 pin names a commit of this repo as where the archive can be
#     reproduced from, and step 2 rewrote descriptor.json in your checkout. Leave it uncommitted and the
#     named commit still carries the OLD stamp - so anyone following the reference rebuilds a different
#     archive, gets a different hash, and the guard test fails on a branch nobody touched. This has already
#     happened once: the archive shipped /Date(1786345127000)/ while the referenced commit said
#     /Date(1786075660000)/, and it was found in review rather than by any check.
git -C <ProcessBuilder> add packages/CrtProcessBuilder/descriptor.json
git -C <ProcessBuilder> commit -m "<ticket> rebundle to X.Y.Z.W"

# 3. Delete the build output. clioignore does NOT filter Files/Bin (path patterns were tried and do not
#    match), so without this the archive stops being source-only and ships a host-specific assembly -
#    which installs, satisfies the gate, and then 404s on the other runtime.
Remove-Item packages/CrtProcessBuilder/Files/Bin -Recurse -Force

# 3b. Export the sources from the PRODUCING COMMIT, and pack THAT - never the working tree.
#    This is what makes the SHA pin reproducible. Packing a working tree makes the hash depend on the line
#    endings of the machine that packed it: a file just written by a tool is LF in the tree, and the same
#    file after a clean checkout on Windows (core.autocrlf=true, or `* text=auto`) is CRLF. Same commit,
#    same content, different bytes, different SHA-256 - so a reviewer following this recipe got a hash that
#    did not match the pin, with nothing to say whether the archive had been tampered with or just repacked.
#    It happened twice: once with nine files, once with thirteen.
#
#    The two -c flags are NOT optional and are the whole point. `git archive` runs the same working-tree
#    conversion a checkout does, so without them it emits CRLF wherever core.autocrlf=true and the hash is
#    machine-dependent again. With them it hands back blob bytes - LF - on every platform and every git
#    configuration, which is what lets anyone verify the pin from the commit id alone.
git -c core.autocrlf=false -c core.eol=lf -C <ProcessBuilder> archive --format=zip `
  -o <tmp>/package.zip <ExpectedProducingCommit> -- packages/CrtProcessBuilder
Expand-Archive <tmp>/package.zip -DestinationPath <tmp>/export
#    descriptor.json is the ONE file that cannot come from the commit: the restamp is in the tree, and by
#    contract the pin names the PRE-restamp commit. Overlay it.
Copy-Item packages/CrtProcessBuilder/descriptor.json <tmp>/export/packages/CrtProcessBuilder/descriptor.json

# 4. Pack the EXPORT into the clio checkout. --skip-pdb matches what the script passes: today step 3 has
#    already removed the only .pdb there is, so the flag changes nothing about the output - but the archive
#    is pinned BYTE-FOR-BYTE by SHA-256, and the two paths have to produce the same bytes for that pin to
#    mean anything. Any .pdb that ever appears outside Files/Bin would otherwise make them diverge.
dotnet <clio>/clio/bin/Debug/net8.0/clio.dll compress <tmp>/export/packages/CrtProcessBuilder --skip-pdb `
  -d <clio>/clio/CrtProcessBuilder/CrtProcessBuilder.gz

# 5. VERIFY the archive rather than trusting step 3 - its failure is silent.
dotnet <clio>/clio/bin/Debug/net8.0/clio.dll extract-pkg-zip `
  <clio>/clio/CrtProcessBuilder/CrtProcessBuilder.gz -d <tmp>
```

Step 5 must show: exactly **2** `.dll` files, both under `Files/Libs` (`ErrorOr`, `ATF.Repository` — real
dependencies absent from the platform core; never exclude them by file name, that halves the archive and
ships source that cannot compile), **no** `CrtProcessBuilder.dll` anywhere, the
`Schemas/CrtProcessBuilderCompileMarker` folder present **and no other schema folder**, and **nothing outside
`descriptor.json` / `Files` / `Schemas` / `Resources`** — in particular no `SqlScripts/` and no `Data/`, which
the target EXECUTES at install time (this install passes no `PackageInstallOptions`, so the platform's own
defaults apply). The clio-side guard fixture pins all of that as well, so a bad archive fails CI whichever
path produced it; checking here is what stops you before the archive and its pins are committed.

That marker schema is load-bearing and fails silently: it is the only thing that puts the package into the
target's configuration build. Lose it and the package installs, the gate reports it present, and every
`/rest/ProcessDesignService/*` call fails.

### In this repository, in ONE commit

| Update | Where | Written by |
|---|---|---|
| `ExpectedArchiveSha256` | `clio.tests/Common/BundledProcessBuilderPackageTests.cs` | the script |
| `ExpectedDescriptorModifiedOnUtc` | same file | the script |
| `ExpectedArchiveVersion` | same file | the script |
| `ExpectedProducingCommit` | same file — `git rev-parse HEAD` of the PACKAGE repo, before the restamp | the script |
| `ExpectedSchemaDescriptorModifiedOnUtc` | same file — the COMPILE-MARKER schema's stamp; `set-pkg-version` does not touch schema descriptors (step 2b) | **BY HAND** |
| `ExpectedOperationContractCount` | same file — `[OperationContract]` methods the shipped service exposes | **BY HAND** |
| `ExpectedAuthorizationGateCallSites` | same file — live `_guard.EnsureCanManageProcessDesign()` call sites | **BY HAND** |

**The last three are not written by anything.** The script refreshes the four provenance pins and knows
nothing about the other three, so a rebundle that changed the service surface meets them as a red test with
no explanation attached. That is what the two security counts are for, and why they are named here rather
than only in the fixture: they are the ONLY reviewability a committed binary has on this boundary, because
`ExpectedArchiveSha256` proves the bytes changed and says nothing about what they now contain.

- `ExpectedOperationContractCount` is EXACT, not a floor: a floor cannot notice a new operation arriving
  WITHOUT a gate, since the count simply rises and still clears it. Move it together with
  `UngatedOperations`, in the same commit, or not at all.
- `ExpectedAuthorizationGateCallSites` is the number of live gate calls, which is NOT one per operation —
  `ProcessDesigner.Execute` is a shared boundary for the read operations. The constant's own remarks carry
  the arithmetic; edit them with the number, because a derivation that no longer totals the pin gives the
  next maintainer a documented reason to LOWER it, and a lowered pin accepts an archive with operations
  de-gated.
- **Which side moves first:** the package repository. Both counts are properties of the shipped sources, so
  they cannot be computed until the archive exists — add the operation and its gate there, land its
  guard-deny test there (a call-site count cannot tell a gate that MOVED from one that is present but off
  the execution path), then cut the archive and move both pins here. The ADR's pre-implementation checklist
  states the same rule: operation-contract count and authorization-gate call sites move together, on both
  sides.

**No PRODUCTION constant to update** — that is the point of the current design: clio reads the shipped
version from the archive, so nothing in the product can fall out of step with it. `ExpectedArchiveVersion`
is a test-side pin with no runtime consumer, and it exists for the same reason the SHA pin does — a `.gz`
renders in a diff as a changed byte count, so without that line a reviewer cannot see whether the version
moved. The script writes all four, but they do not come from one place, and the difference decides how a
reviewer reproduces them. Only `ExpectedArchiveSha256` is computed from the archive. `ExpectedArchiveVersion`
is the `-Version` argument, canonicalised — deliberately not read back, for the reason the script states at
that line. `ExpectedDescriptorModifiedOnUtc` is read from the package repository's `descriptor.json` AFTER
the restamp. And `ExpectedProducingCommit` is that repository's HEAD BEFORE it, so the pin names the commit
whose descriptor still carries the OLD version — by design, and unavoidably, since the script does not
commit. Reproducing the bytes is therefore: export the pinned commit with the two `-c` flags of step 3b, re-run
`set-pkg-version` with the pinned version, hand-set `ModifiedOnUtc` to the pinned value, overlay that
`descriptor.json` onto the export, then pack. The timestamp step is not optional: `set-pkg-version` writes
`DateTime.Now` and takes no timestamp argument, so re-running it stamps the present and the bytes differ
every time — which is what `ExpectedDescriptorModifiedOnUtc` is for.

Nothing in that recipe depends on the verifier's machine any more, and that is a recent change. Exporting
from the commit with `core.autocrlf=false` and `core.eol=lf` yields blob bytes on every host, so the hash no
longer varies with an editor setting or a git configuration — the property the previous wording had to admit
it lacked. What is still host-dependent is the PATH SEPARATOR the archive records per entry, so cut and
verify on Windows. Forgetting the producing-commit
pin on the manual path is worse than forgetting the others. A stale SHA turns the fixture red. A stale producing
commit stays 40 hex characters, passes every test, and points confidently at the wrong commit, which is
the failure the constant was added to remove.

The date pin must end in `000`. `PackageDescriptor.ConvertToModifiedOnUtc` truncates to whole seconds, so
milliseconds in it prove the descriptor was written by something other than `set-pkg-version` — a test
asserts this, because the archive shipped for a while with a stamp ending in `431` while every doc told the
next person to use the command.

Name the producing repository's commit in the commit message — the SHA pin is the only reviewability this
artifact has, since a `.gz` change renders in a diff as nothing but a byte count.

### Then verify

```powershell
# 6. REBUILD clio first. This is the trap: the command resolves the archive from
#    IWorkingDirectoriesProvider.ExecutingDirectory - the BUILD OUTPUT directory - while `compress -d`
#    wrote to the repo path. Skip this and you will test the previous archive and conclude the wrong thing.
#
#    RESTART any long-running `clio mcp` afterwards. It caches the archive's version for the life of the
#    process, so it keeps reporting - and comparing against - the version it read at startup.
dotnet build clio/clio.csproj -f net8.0

# 7. Tests.
dotnet test clio.tests/clio.tests.csproj --filter "TestCategory=Unit&(Module=Command|Module=McpServer|Module=Common|Module=ProcessModel)"

# 8. Live, on a stand.
dotnet clio/bin/Debug/net8.0/clio.dll install-process-builder -e <env>
dotnet clio/bin/Debug/net8.0/clio.dll list-packages -e <env>
```

`list-packages` must show the NEW version. If it still shows the old one, `ModifiedOnUtc` did not move —
step 2 was done by hand instead of with the command — and the environment will keep being told it is behind
on every gated call, because that recorded version is exactly what the convergence rule compares.

`clio info` must also show the new version on the `process-builder` line. It reads the archive through the
same catalog the install and the convergence rule use, so if it still prints the old one, the rebuild in
step 6 did not happen or landed in a different build output.

Judge the result by outcome, never by the installer's dialog: the install call returning success only proves
the archive was accepted. `install-process-builder` already probes `ProcessDesignService` for you and fails
when it does not answer.

## Invariants for any bundled package

- **Identity lives in one place, and the version lives in another.** `BundledPackages` holds the name and
  archive file name; `IBundledPackageCatalog` reads the version out of the archive. Do not add a version
  constant back — the archive is a content file that can be replaced without recompiling clio, so a
  constant describes bytes it may no longer be shipping. Three build outputs held three different archives
  under one constant while this was being built; see
  `spec/adr/adr-bundled-package-version-source-of-truth.md`. cliogate is deliberately not in the catalog
  yet; before touching any of its several version-shaped values, read the remarks on
  `clio/Common/BundledPackages.cs` — that is the single place the analysis lives, and a duplicate of it
  elsewhere had already drifted into being wrong.
- **What the code requires and what environments converge to are different statements.**
  `[RequiresPackage]` is the first: written by whoever writes the calling code, in their own commit, and it
  refuses. Convergence is the second: derived from the archive, applied to any package clio ships, and it
  also refuses — but with a different message, because the reader's reason for acting differs even though
  the remedy does not. Neither belongs inside the other.
- **The remediation command must not be gated by what it fixes.** An install verb carries neither
  `[RequiresPackage]` for its own package (it would be refused by the requirement it exists to satisfy) nor
  `[FeatureToggle]` (a gated options type is filtered out of the verb parse array, and a gated MCP primitive
  is filtered out of registration — the fix would be unreachable exactly when needed). Both absences are
  pinned by tests.
- **Never change a package `UId`.** See fact 1.
- **A restart happens, and you do not request it.** On .NET Framework the platform recycles itself once the
  workspace assembly changes; on .NET `BasePackageInstaller` issues it because the target is a .NET host.
  Either way it outlives the install call, so wait for the instance to answer its health check before
  judging anything — probing sooner can be answered by the outgoing app domain still serving the old
  assembly.

## Known gaps

- **A failed configuration build may not be reported.** Whether the platform's install response says failure
  when the build fails is UNVERIFIED: the experiment did not run because a deliberately-broken archive was
  rejected earlier, at `AppInstallInfoResolver.ValidateInstallInfos`, before compilation.
- **clio's own log check is inert.** `BasePackageInstaller` consults the installation log only under
  `GlobalContext.FailOnError`, and then matches "application installed successfully" — a phrase package
  installs do not emit. Only `assert` and `hosts` can set that flag (`--fail-on-error`), and neither installs
  anything on its own; the MCP verbs accept the flag but ignore it (ENG-102487). The one way it still turns on
  is `run-scenario`: an `assert`/`hosts` step with `fail-on-error: true` makes every `push-pkg` /
  `install-application` step of that scenario strict (steps are activated before the first one runs), and then
  a successful package install is reported as failed. Outside scenarios the check is off.
- **The outcome check is per-package, and it is LIVENESS only.** `install-process-builder` asks the package's
  own ungated `Ping` whether it is serving, and fails unless it answers. That decides "did the target build it"
  on a FIRST install — with no assembly there is no type, no route, nothing to answer. It does NOT decide an
  UPGRADE: a stale assembly still answers. Reporting the version back would need a hand-maintained copy of it
  in the shipped sources, because the assembly version belongs to the platform and `descriptor.json` never
  reaches the target's build directory (both measured — see the ADR). What the check also does not establish is
  whether the CALLER may use the package; that surfaces at the caller's next call, from the guard's own
  message. A package-agnostic
  alternative would read the installation log clio already receives plus the `ConfActivityLog` `Compilation`
  record (a normal entity schema readable through DataService, carrying `Operation`, `Status`, `PackageName`,
  `CreatedOn`) — useful for a package that exposes no service of its own, and untested so far because it is
  unknown whether the platform reports a FAILED configuration build at all.
- **This is NOT a gap in `install-gate`, and copying it there would be symmetry for its own sake.**
  `install-gate` verifies neither half — it returns success once the archive is accepted, without even waiting
  for the restart it triggers — and that has been fine for years, because cliogate ships a PREBUILT assembly:
  there is no target-side compile to fail, so the state this verification exists to catch cannot arise. The
  feedback loop that covers the remaining case already works: `Program.CheckApiVersion` runs on essentially
  every environment-touching command and tells the user to run `install-gate` when the gate is absent. Adding
  a readiness wait to a command every user runs would turn some currently-passing installs into failures for
  a hypothetical benefit.

## See also

- `AGENTS.md` — ClioGate build/deploy sections, for the other bundled package.
- Confluence, [Putting a new version of a bundled package into clio](https://creatio.atlassian.net/wiki/spaces/TER/pages/4938858553)
  — the same procedure for human readers, under the delivery decision record. Keep the two in step.
- `ProcessBuilder` repo, `docs/bundling-into-clio.md` — the package-tree half of the procedure, maintained
  next to the sources.
- `spec/adr/adr-deliver-process-builder-package.md` — why source-only delivery was chosen and what it costs.
