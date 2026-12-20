---
description: a business-rule batch item is unverified (the site may have kept it) only when BusinessRuleAddonService.SaveSchema threw BusinessRuleSaveNotConfirmedException; any other failure is read as "refused before the save, nothing on the site", so a new write path that skips that wrapper reports a possibly saved rule as not saved
applies-to:
  - clio/Command/BusinessRules/BusinessRuleAddonService.cs
  - clio/Command/BusinessRules/BusinessRuleSaveNotConfirmedException.cs
  - clio/Command/BusinessRules/BusinessRuleBatchSave.cs
  - clio/Command/BusinessRules/BaseBusinessRuleService.cs
  - clio/Command/McpServer/Tools/BusinessRuleBatchResponse.cs
ticket: APD-21125
date: 2026-12-20
---

**What is true** — the create, update and delete batches of business rules decide `unverified` by the
exception type alone. `BusinessRuleAddonService.SaveSchema` wraps whatever the designer client's
`SaveSchema` throws (a broken transport or the service's own `success:false`) in
`BusinessRuleSaveNotConfirmedException`. The three catch sites (`BusinessRuleBatchSave.StampOutcome`,
`BaseBusinessRuleService.UpdateBatch`, `BusinessRuleAddonService.StampPersistedOutcome`) mark the items of
that save unverified and every other failure not. The cache reset and the static-content rebuild after
the save never throw, so they cannot turn a saved rule into a failed one.

On the wire, `BusinessRuleBatchResponse.From` gives every failed item the same `diagnostic` the data-write
tools use: `write-attempted: true` and `side-effect: unknown` for a rule sent in the failed save,
`write-attempted: false` and `side-effect: not-attempted` for a rule refused before it, each with its
`item-index` in `rules`. The head's `unverified` counts the first kind.

**Why it is this way** — a host reads the head of the answer (`"failed":N,"unverified":M`) to tell an
author either "nothing was saved" or "part of it may be saved". Before APD-21125 there was no such
count, so the AI Accelerator runtime treated every failed rule as possibly saved. In the D&M rehearsal
a rule refused for its missing caption, which never reached the site, was shown as "part of it may
already be done".

**What breaks if you ignore it** — a new write to the add-on that calls the designer client directly, or
an exception thrown after a successful save (for example from an advisory check that stops failing
open), is classed as refused before the save. The answer then says nothing was saved, the author is told
so, and a retry can duplicate the rule.
