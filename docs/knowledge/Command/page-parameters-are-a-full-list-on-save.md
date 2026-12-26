---
description: SaveSchema deletes every page parameter that is missing from the DTO, reads a lookup's object from its UId and not its name, and a parameter's type must not change because process steps map to it
applies-to:
  - clio/Command/PageParameterMerger.cs
  - clio/Command/PageUpdateOptions.cs
  - clio/Command/McpServer/Tools/PageDataSourceReferenceValidator.cs
ticket: ENG-94586
date: 2026-12-25
---

**What is true** — `parameters` in the `ClientUnitSchemaDesignerService.svc/SaveSchema` DTO is the whole
list, not a change set. The platform deletes a parameter that is missing from it, updates the ones whose
`parentSchemaUId` is the saved schema, and adds the rest. `lookup` (the entity schema UId) decides the object of a
Lookup parameter; the `schema` name next to it is ignored on write.

`PageParameters` is not declared by any schema. The client puts that data source into every web page's model
config (see `a-config-merge-into-a-missing-path-is-skipped.md`), so a body that binds
`PageParameters.<name>` without a `dataSources` entry is correct. What has to exist is the parameter.

**Why it matters** — a save that sends only the new parameter wipes the others. A save that sends the object's
name without its UId stores a Lookup without an object. A Pre-configured page step of a business process copies
the page's parameters by UId and type, so a changed type drops the value mapped to it.

**What to do** — change the list through `PageParameterMerger`, which starts from the stored list and refuses a
change of type, object or an inherited parameter.
