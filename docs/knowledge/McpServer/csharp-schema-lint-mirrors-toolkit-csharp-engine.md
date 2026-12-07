---
description: The three C# source-schema lint rules are ported from the CAADT toolkit's engine/csharp.mjs under the same ids; clio detects, the toolkit decides severity; change both sides together
applies-to:
  - clio/Command/McpServer/Tools/CSharpSchemaLinter.cs
  - clio/Command/CSharpSchemaSaveLint.cs
  - clio/Command/LintPageCommand.cs
  - clio/Command/SourceCodeSchemaCreate.cs
  - clio/Command/SourceCodeSchemaUpdate.cs
ticket: ENG-108584
date: 2026-12-07
---

**What is true** — `CSharpSchemaLinter` is a port of three rules of the `classic-to-freedom-migration`
engine's `engine/csharp.mjs` in `creatio-ai-app-development-toolkit`, under the same ids:
`csharp-netframework-api`, `csharp-schema-prefix` and `csharp-in-process-counter`. It is a token pass, like
the toolkit's: comments and char literals are blanked to spaces and string literals to `""` plus spaces,
keeping every offset and line break, so the regexes read code only and a finding's line and column are the
source's. No Roslyn: the shipped tool takes no compiler dependency for a lint. Every finding is a warning
with a `data` object (`api`; `kind`/`name`/`prefix`; `advisory`/`guard`/`field`): clio detects, the
toolkit decides the severity, so the two advisory shapes of the counter rule (a guarded setting write
that steps no number; a guard and a write that never meet) are emitted with `advisory: true` rather than
dropped. The schema-name finding has line 0, as in the toolkit. The rules run on `create-schema` /
`update-schema` save (the findings come back as `warnings`, the save never fails on them) and in
`lint-page --schema`. The save reads the prefix from the environment's `SchemaNamePrefix` within 15 s;
an empty, failed or slow read skips `csharp-schema-prefix` with one warning, never a default prefix.
`csharp-guid-literal` and `csharp-duplicate-listener` stay in the toolkit only: they need the run's
other schemas. Two deliberate differences, both false positives of the toolkit's patterns: a
`using System.Web.Http.Abstractions;` is not reported here, and a static field counts as incremented
through `ref` only in `Interlocked.Increment/Decrement/Add` (the toolkit takes any `ref x`, so a flag set
with `Interlocked.Exchange` or read with `Volatile.Read` becomes a counter there).

**Why it is this way** — one detection for every flow that saves server code, not only the migration,
while the migration keeps deciding what blocks its gate.

**What breaks if you ignore it** — a pattern changed on one side only makes clio warn about code the
toolkit lets through, or the other way round, with no failing test. The conformance corpus
(`clio.tests/Command/McpServer/Fixtures/lint-conformance/csharp-*`) pins the findings; port a changed
toolkit fixture there.
