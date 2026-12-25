---
description: clio lock-package / unlock-package rewrite SysPackage.InstallType directly - cliogate drops the platform's editability cache only for the calling session and the system connection, so every other session that already read the package keeps its old answer
applies-to:
  - cliogate/Files/cs/CreatioApiGateway.cs
ticket: ENG-106400
date: 2026-12-25
---

**What is true** — `lock-package` and `unlock-package` (ClioGate `LockPackages` / `UnlockPackages`) change
`SysPackage.InstallType` with a direct `Update`. The platform decides whether a package is editable from
`PackageEditabilityCache`, which lives in a session's `SessionData`: the first editability read in a session
(`PackageDBProvider.GetIsPackageForeignByUId`) is kept for that session, and a direct update does not touch it.
Since cliogate 2.0.0.56 (issue #2047) both endpoints remove that entry from the calling session and from the system
connection, whose session otherwise lasts until the site restarts. Any other session keeps its old answer in both
directions: measured on a 10.3.1119 .NET stand, a session that read the package before a lock still saved into the
locked package, and a session that first read it while locked was still refused after the unlock.

Separate clio processes can share one session. On .NET Framework, once one user has signed in
`PreventMassSessionCheckCount` times (4) within `PreventMassSessionCheckIntervalMinutes` (1) from one IP and user agent,
further sign-ins get the same session (`BaseSessionIdManager`, `PreventMassSessionStartOfOneUser`, on by default).
Measured on 10.0.0.858 .NET Framework with a login and password: with cliogate 2.0.0.55 a busy script was still refused
right after a successful `unlock-package`, and an edit passed about 100 s later in a new session; with 2.0.0.56 the edit
passed at once. A slow script never reaches the limit and does not show the problem. With an OAuth browser sign-in clio
reuses the stored access token, and .NET Framework derives the session id from that token (`OAuthSessionIdManager`);
this part is read from the platform source, not measured.

**Why it is this way** — the platform caches editability per session so that schema saves do not query
`SysPackage` each time. The cache type is internal, so cliogate addresses it by its session data key
(`"PackageEditabilityCache"`), and it has no way to reach the session data of other users' sessions.

**What breaks if you ignore it** — a new gate endpoint that writes `InstallType` or `Maintainer` without
`ResetPackageEditabilityCache()` leaves its own caller with the old answer: saves fail with "It is either created by
third-party publisher or installed from the file archive" although the row says editable, and nothing reports it. A
test that locks a package in one session and writes in another must use a new session or restart the site first. If
the platform renames the session data key, the reset silently does nothing.
