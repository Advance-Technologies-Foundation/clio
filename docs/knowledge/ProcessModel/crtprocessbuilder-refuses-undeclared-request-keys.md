---
description: From CrtProcessBuilder 1.6.6.136 the SERVER refuses a build/modify/save-as-new-version payload carrying a key its contract does not declare (read-only describe fields are ignored with a warning instead), so clio must never send an optional key "an older server simply ignores"; clio's own pre-send ProcessBlockKeyCheck stays in front of it
applies-to:
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Command/ModifyBusinessProcessCommand.cs
  - clio/Command/ModifyProcessAsNewVersionCommand.cs
  - clio/Command/ProcessModel/ProcessBlockKeyCheck.cs
  - clio/Command/ProcessModel/ProcessWriteConsent.cs
ticket: ENG-95244
date: 2026-11-13
---

**What is true** — CrtProcessBuilder 1.6.6.136+ refuses a write whose payload carries an undeclared or wrongly-cased
key at any level: nothing is saved, and the message names each such key's path with the key meant (or, with no near
match, the keys valid there). Fields copied from describe are grouped once per place instead of listed as typos:
- a field a write takes ELSEWHERE that carries a value (in a `setElement` elementUpdate an element's `filter` /
  `signal` / `timer` / `connections`; an element's `connections` on a build too; the flat approval fields; a process
  parameter's or collection item's `sourceElement` / `sourceElementParameter` / `sourceColumn`; an element's
  `parameters` with an item that carries a binding - outputs and unbound inputs are not) is REFUSED with where it is written (setFilter, setConnections,
  `approver.type`, a mapping with `targetProcessParameter` - dotted `Parameter.Item` for an item); sent as `null` or
  `[]` it is ignored with that pointer;
- a READ-ONLY field (`position`, `size`, `uid`, `buildType`, `templateDisplay`, `completionMode`...) is IGNORED, and
  the saved result carries one warning naming them once per place - so a described element with nothing written
  elsewhere still saves on the server (clio is stricter, see below).

Past the message's caps the rest is counted and the next attempt names it. clio relays that text as exit code 1
(modify also names the operation when every finding sits under one). clio's own pre-send `ProcessBlockKeyCheck`
(ENG-103085) still runs first and is STRICTER for a whole element: element-level describe fields (`uid`, `position`,
`buildType`...) in a `setElement` elementUpdate, and an element's `parameters` / `connections`, are refused before
anything is sent ("Nothing was sent"), so only a described readData-family, webService, chatMessage, creatioAi, timer or signalWait (`entitySchemaUId`,
`recordId.display`) block echoed back reaches
the server's ignore-with-warning path; an email (`templateObject`, recipients' described fields), subProcess (`process`),
openEditPage (`completionMode`) or fileProcessing (`files.sourceColumn`) block can carry describe fields clio refuses
too. Two gaps remain: a key next to the `request` wrapper passes in silence, and on a host where the check reports
itself unavailable the write goes ahead with a warning that it was not checked. Details: the package's
`.ai/specs/ENG-95244-unknown-request-keys.md`.

**Why it is this way** — in the package, every client is covered and no copy of the contract drifts; a clio-side
check (clio#1673) was built and closed for that reason and because it weakened to a warning on version skew.

**What breaks if you ignore it** — a clio change that sends a new optional key "because an older CrtProcessBuilder
just drops it" (the reasoning in the `confirmLayoutChange` comment in `ModifyBusinessProcessCommand.cs`) is REFUSED
by any current package that does not declare it: declare it in the package and rebundle first. Convergence keeps
clio off older numbers, but the two package lines stamp crossing numbers, so an environment "newer" by number can
still lack the key. The two consent members (`confirmSignalThrow`, `confirmRunningInstances`, declared from 1.6.6.279) follow from this: the create/modify floor on the three write tools (1.6.6.289 today) keeps them off an older package of the MAIN line, and stops clio before it sends anything there. It does not cover the other line: a package of it numbered above the floor can still lack both members. There, `ProcessWriteConsent` posting them only when TRUE is what keeps every unconfirmed write working; a `false` sent always would break every write on such a package, so it is not free. A `true` reaches such a package only when the user said yes, and it is then refused as an undeclared key - a question that package cannot ask anyway. The per-block read-back guards (`FlowLabelExpectation` and the others) are only partly
redundant now: their "dropped block" half still decides on the unavailable path and across lines, and their
value warnings (no record filter, `addElement` ignoring `accessRights`) never depended on keys.
