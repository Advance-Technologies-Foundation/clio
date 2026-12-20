---
description: a process formula can name only the types referenced into Creatio's DynamicExpresso session; any other name (TimeZoneInfo, DayOfWeek, DateTimeOffset) is refused by the platform's own pre-save gate as 'Parameter "X" not found', so clio adds a remedy after that verdict and never judges the formula itself
applies-to:
  - clio/Command/ProcessModel/ProcessFormulaRefusal.cs
  - clio/Command/CreateBusinessProcessCommand.cs
  - clio/Command/ModifyBusinessProcessCommand.cs
  - clio/Command/ModifyProcessAsNewVersionCommand.cs
ticket: APD-21134
date: 2026-12-20
---

**What is true** — CrtProcessBuilder sends every build and edit through
`ProcessSchemaManager.GetProcessValidationResult`, the gate the process designer uses. Creatio evaluates a
process formula with DynamicExpresso 2.16.1, which can name only the types referenced into its session.
The list is in `spec/eng-95891-formula-expressions/eng-95891-formula-expressions-engine-reference.md` §2.3.
Any other name fails as `Formula value error: Parameter "X" not found`, a .NET type included. The run-time
session is the same, so such a formula cannot work on the site at all. clio is not stricter than the site.

**What clio does** — `ProcessFormulaRefusal.WithRemedy` appends text to a create, modify or
modify-as-new-version refusal that carries that sentence: one remedy per unknown name, then the names a
formula can use. The remedy goes at the end of the finished message, so the operation index, the applied count
and a created version stay next to the platform's verdict.
`DayOfWeek` gets the two comparisons that work: `d.DayOfWeek.ToString() == "Monday"` and
`((int)d.DayOfWeek) == 1`, where `d` is the date, for example `[#StartDate#]`. Without the outer parentheses, `(int)d.DayOfWeek == 1` does not parse in
DynamicExpresso 2.16.1 (probed on 20 Dec 2026). The time-zone types get "convert in a script task".

**Why this way** — the decision about validity stays with the platform, as
`spec/adr/adr-collapse-formula-validation-onto-platform-rule.md` records. A message without the platform's
sentence comes back unchanged, so the remedy cannot disagree with the verdict.

**Watch for** — the list of usable names is copied from the engine reference. If a Creatio release
references more types into the session, the sentence understates what works until it is updated. The
live E2E `CreateBusinessProcess_Should_ExplainAnUnknownFormulaName_AndItsAdviceShouldBuild` proves that
the two DayOfWeek forms still pass the gate.
