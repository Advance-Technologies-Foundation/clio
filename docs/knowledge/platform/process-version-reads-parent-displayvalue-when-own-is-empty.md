---
description: a process VERSION with no DisplayValue resource row of its own reads its parent schema's row, so an empty or unset display value on a version shows the parent's (old) text; only a non-empty value overrides it
applies-to:
  - clio/CrtProcessBuilder/CrtProcessBuilder.gz
  - clio/Command/ProcessModel/IProcessDescriber.cs
ticket: APD-21231
date: 2026-12-21
---

**What is true** — a parameter value's `DisplayValue` lives in the schema resources
(`SysLocalizableValue`, key `BaseElements.<Element>.Parameters.<Param>.DisplayValue`; see
`parameter-displayvalue-lives-in-the-schema-resources.md`). A process version (a schema whose `ParentId`
is the family root) that has NO row of its own for that key reads the PARENT's row. Writing an empty
display value does not create an empty row that hides the parent: it removes the version's own row,
and the parent's text shows through. Measured on a 10.3.1119 stand with CrtProcessBuilder 1.6.6.285:
the version `UsrContact_RequestJobTitleCustom1` lost its own row and `describe` went on reporting the
root `UsrContact_RequestJobTitle` row, the text of the constant a formula had replaced.

**Why it is this way** — localizable strings of a derived schema fall back to the parent's resources
for every key the derived schema does not set; an empty value is "not set" for that purpose.

**What breaks if you ignore it** — a "clear the stale display text" fix that writes `string.Empty`
passes every unit test (they model no parent) and works on a process with no versions, and still leaves
every new version showing the old text. CrtProcessBuilder 1.6.6.293 therefore stores a formula itself
as its display value; the same applies to any other path that wants to clear display text on a version.
Since 1.6.6.295 the package does this for every edit, before the save: on a version, a cleared value whose root
still has a text gets one space as its display text, the shortest text the save keeps, and `describe` reports a
blank text as absent.
