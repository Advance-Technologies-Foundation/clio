---
description: TeamCity's own "cancel the oldest running build per branch" limit cannot stop superseded clio e2e builds, because every build reports branch trunk; queue-teamcity-build.ps1 cancels them by the pull request and commit in the build comment
applies-to:
  - .github/scripts/queue-teamcity-build.ps1
  - .github/scripts/Select-SupersededTeamCityBuild.ps1
  - .github/workflows/teamcity-mcp-e2e.yml
ticket: ENG-111070
date: 2026-12-22
---

**What is true** - when a pull request gets a new commit, `queue-teamcity-build.ps1` queues the new
build and then stops the queued and running builds of the older commits of that pull request. It
recognises them only by the build comment it wrote itself (`clio PR #N (branch @ sha) - ...`). Only
workflows that set `CANCEL_SUPERSEDED_BUILDS` do this, and never on a re-run of a workflow run. A new
commit that queues nothing on a lane (selection mode `none`) also stops nothing there.

**Why it is this way** - TeamCity 2026.1+ can cancel an obsolete running build by itself
(`maxRunningBuildsPerBranch` with `CANCEL_OLDEST_RUNNING_BUILD`), but it groups builds by TeamCity
branch. These configurations take the branch from the `BranchNameClio` parameter, so all of their
builds are in the branch `trunk` (see `mcp-e2e-teamcity-builds-all-report-branch-trunk.md`). The
commit is fixed when a build is queued: for all 908 pull request builds of both lanes between
2026-12-10 and 2026-12-22 the clio revision was the commit named in the comment, so a build that is
still queued cannot be reused for a newer commit either.

**What breaks if you ignore it** - turning on the TeamCity limit cancels the builds of other pull
requests and the master baseline. Changing the comment text without
`Select-SupersededTeamCityBuild.ps1` silently ends the cancellation: nothing fails, and agents go
back to finishing builds of outdated commits (about a third of the pull request agent time in the
same period). Cancelling on a re-run can stop the build of the newest commit, because a re-run
replays the commit of the original event.
