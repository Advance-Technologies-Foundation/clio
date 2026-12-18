---
description: DataService returns a DateTime column such as CreatedOn in the session user's time zone with no offset marker, and OData only labels the entity layer's value as UTC, so its Z was true UTC on one stand and local time on another after a restart; convert DataService times with GetApplicationInfo's userTimezoneOffset
applies-to:
  - clio/Common/CompilationHistoryReader.cs
  - clio/Command/DataBindingSnapshotReader.cs
ticket: ENG-102333
date: 2026-10-08
---

**What is true** — measured on 2026-10-08 on two stands, session user in UTC+3 on both:
- DataService `SelectQuery` returned every `CreatedOn` in the session's zone, with no offset, every time:
  `2026-10-08T09:54:41.340` for a row stored as 06:54:41 UTC.
- `ApplicationInfoService.svc/GetApplicationInfo` returns that session's offset at
  `applicationInfo.sysValues.userTimezoneOffset` (180, as minutes), from `CurrentUser.GetTimeZoneOffset()`.
- OData 4 was not consistent. A 10.2.430 stand returned true UTC. A 10.1.37 stand returned true UTC at 10:28,
  then, after an application restart, local time with a `Z` (`09:54:41.34Z` for the same row).

- Measured again on 2026-12-10 on a .NET 10 stand (core 10.1.38), profile zone empty, clio host at UTC+2: the
  zone is applied at the session's FIRST DataService or `GetApplicationInfo` request. Before it, OData and
  DataService both return true UTC and `userTimezoneOffset` is 0; after it, both return local time (OData with a
  `Z`) and `userTimezoneOffset` is 120. The order is deterministic: OData-then-DataService gave
  `10:54:00Z`/`10:54:00.000` every time, DataService-then-OData gave `12:54:00.000`/`12:54:00Z` every time, for a
  row stored at 10:54:00 UTC.

The session's zone is its profile zone or, when that is empty, the clio host's offset sent at password login
(`password-login-timezone-follows-clio-host.md`).

**Why it is this way** — `ODataConfig.MapODataServiceRoute` calls `config.SetTimeZoneInfo(TimeZoneInfo.Utc)`,
which labels whatever the entity layer hands OData as UTC; it converts nothing. Why the entity layer started
converting after the restart was not traced.

**What breaks if you ignore it** — a session-zone time read as UTC is off by the session offset, silently. In a
zone east of UTC a row three hours old reads as fresh - an earlier compile's row passes for the one just started -
and a fresh row reads as three hours in the future. Read the time through DataService and subtract
`userTimezoneOffset` from the same session, as `CompilationHistoryReader` and `DataBindingSnapshotReader` do. The
binding reader used to read `ModifiedOn` over OData right after its DataService selects, so the `ModifiedOnUtc` it
wrote to a descriptor (`create-data-binding --from-environment`) and the times in the `bind-printable` receipt were
the session offset ahead of UTC (ENG-109311).
