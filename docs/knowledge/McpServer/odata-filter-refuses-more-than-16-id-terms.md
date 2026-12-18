---
description: Creatio's OData refuses a $filter of more than 16 "Id eq … or …" terms (node count limit 100), and a Date column reads back as UTC midnight of the sent local date; the odata-create read-back is built around both
applies-to:
  - clio/Command/McpServer/Tools/ODataWriteVerifier.cs
  - clio/Command/McpServer/Tools/ODataStoredValueComparer.cs
  - clio/Command/McpServer/Tools/ODataCreateTool.cs
  - clio/Common/EntitySchema/RuntimeEntitySchemaReader.cs
ticket: ENG-107611
date: 2026-12-01
---

**What is true** — Creatio's OData validates a query against a node count limit of 100 by default. A
`$filter` of `Id eq <guid>` terms joined with `or` passes with 16 terms and is refused with 17: HTTP 400,
"The node count limit of '100' has been exceeded" (measured on a .NET Framework 8.x site, 2026-12-01). The
query-string length is not the binding limit here: 17 Ids are far below the 2048 characters IIS allows.
Separately, a Date column such as `Contact.BirthDate` is typed `Edm.DateTimeOffset` in `$metadata`, but
Creatio keeps only the calendar date: `1990-01-01T00:00:00+03:00` reads back as `1990-01-01T00:00:00Z`.

**Why it is this way** — the node limit is the ASP.NET OData `MaxNodeCount` validation default; each
`Id eq …` term and each `or` adds nodes. The date form comes from the column being a date, which `$metadata`
does not tell apart from a date-time. Only the entity schema does: `RuntimeEntitySchemaRequest` gives each
column's data value type, 7 for DateTime and 8 for Date.

**What breaks if you ignore it** — chunking the read-back by length alone sent 33 Ids per query, so every
batch of 17+ rows came back `verified: false`, and the summary still read `diverged: 0` as if the batch were
checked. `ODataWriteVerifier` therefore caps a chunk at `MaxIdsPerChunk` (16), splits a chunk refused over
the node limit in two and reads both halves again (a site may set a lower limit), names that refusal in the
note instead of guessing access rights, and `odata-create` counts the rows the read-back did not check in the
batch's `unchecked`. Comparing a Date column as an instant reported every non-UTC midnight as a divergence
blamed on an entity rule. `$metadata` gives a date-time column the same type, where that stored value is
another instant a rule may have set, so when a stored value is UTC midnight of the sent value's own calendar
date, `ODataWriteVerifier` reads the entity schema (once per call, only then) and passes the column kind to
`ODataStoredValueComparer`: a Date column compares the calendar date, a DateTime column the instant, so a time
a rule reset to midnight is a divergence. Without the schema (the read failed or ran out of budget) the match
stays unconfirmed: not a divergence, and not counted as compared. Treating every such midnight as unconfirmed
regardless of kind hid a real DateTime change whenever another field of the row matched (`verified: true`,
`diverged` empty); calling it the same value hides it always. A chunk refused even with one Id ends the
read-back: no further chunk is sent, and the size a refused chunk was split to caps every later chunk.
