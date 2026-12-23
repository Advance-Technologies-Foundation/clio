---
description: The process designer offers page menu items (crt.MenuItem) as completing buttons of a Pre-configured page step, but the application completes the step only from a crt.Button, so get-process-page-facts leaves menu items out on purpose
applies-to:
  - clio/Command/ProcessPageFacts.cs
  - clio/Command/ProcessPageFactsOptions.cs
  - clio/Command/ProcessModel/ProcessPageFactsChecker.cs
ticket: ENG-94586
date: 2026-12-23
---

**What is true** - at run time the application looks for the configured completing buttons among the page's
`crt.Button` elements only. A configured name that belongs to a `crt.MenuItem` is skipped without an error. The
process designer still lists the items of a menu button in the step's card (APD-3952). Known from the source of the
application, not measured on a stand.

**Why it is this way** - `ProcessPageFactsProjection` follows the designer's rules for buttons, and menu items are the
one deliberate difference. Its candidates are what an agent writes into a process, so a candidate that cannot complete
the step is worse than a missing one. Menu items are named in `warnings` instead. `ProcessPageFactsChecker` warns when a
menu item is named next to a button, because the step completes through the button, and refuses a block that names menu
items only, because nothing completes that step.

**What breaks if you ignore it** - with menu items back among the candidates, a process whose step relies on one
builds and saves without an error, and the step then waits forever after the user presses the item. When APD-3952 is
fixed in the application, delete this record and offer the items again.
