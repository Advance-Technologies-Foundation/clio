---
description: A column that an older clio created as Date or Time is a DateTime column on the site; clio refuses to modify DateTime into Date or Time, and Date into Time or back, because Creatio saves these changes without an error and loses stored data
applies-to:
  - clio/Command/EntitySchemaDesigner/EntitySchemaDesignerSupport.cs
  - clio/Command/EntitySchemaDesigner/RemoteEntitySchemaColumnManager.cs
  - clio/Command/McpServer/Tools/ColumnTypeCollision.cs
ticket: ENG-91847
date: 2027-01-02
---

**What is true** — `Date` (8) and `Time` (9) are real types of `EntitySchemaDesignerService.svc`: a new column is
saved with the code it was sent with and reads back with it (measured on .NET Framework, MSSQL). Older clio versions
sent 7 (`DateTime`) for both names, on the wrong belief that Creatio stores them as DateTime. Columns made that way
are still `DateTime`. A create or an `add` that names `Date` or `Time` for one is a column collision, and a `modify`
is refused. A `modify` between `Date` and `Time` is refused too. `Date` or `Time` to `DateTime` is allowed.

**Why it is this way** — the designer service accepts a change from `DateTime` to `Date` or `Time` and reports
success, but the stored values are cut. Measured on one row: `2027-01-14 15:45` became `2027-01-14 00:00` as `Date`,
and `02:00` of that day after the change back to `DateTime`; through `Time` it came back as `1900-01-01 15:45`.
A change from `Date` to `Time`, or from `Time` to `Date`, left every value of the column empty.
`Time` to `DateTime` kept the time, on the date 1900-01-01.

**What breaks if you ignore it** — treating `Date` and `DateTime` as equal again makes a repeated batch look
satisfied while the page still shows the wrong day for a user in another time zone. Sending the `modify` instead
destroys data on a batch that an older clio applied without harm.

Related: [[read-name-write-token-collisions]], [[data-value-type-vocabularies]].
