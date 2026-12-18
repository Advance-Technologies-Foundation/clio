---
description: a release-triggered workflow (.github/workflows/reliase-to-nuget.yml, note the misspelling) checks out the tag's commit, so a fix pushed to master after tagging is not picked up by re-running it
applies-to:
  - .github/workflows/reliase-to-nuget.yml
date: 2026-12-02
---

**What is true** — clio's NuGet publish runs on `release: [published]`, and such a workflow reads
its own definition and sources from the commit the tag points at. Re-running a failed release
publish therefore replays the OLD workflow file, even when master already contains the fix. If recovery
requires source or workflow changes, merge the fix to master, wait for that commit's master-push
`Build`, and publish a new version following [the release procedure](../../../RELEASE.md).
Preserve the published tag and release as the record of the original attempt.

**Why it is this way** — GitHub resolves `release: published` against the release's
`target_commitish`, not against the default branch. This is deliberate: a release must build from
the code it names.

**What breaks if you ignore it** — you re-run the failed workflow, watch it fail identically, and
conclude the fix did not work. Meanwhile the version stays absent from nuget.org although the
GitHub tag and release exist, so `dotnet tool install clio` keeps resolving the previous version.
Second trap in the same area: the workflow file name is misspelled `reliase-to-nuget.yml` — grep
the workflow directory by content, not by the name you expect.
