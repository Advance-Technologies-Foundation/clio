---
description: PreviewPageSchemaUId of the RelatedPage add-on must be the root page schema UId; the UId of a replacing schema is saved but the preview card never appears
applies-to:
  - clio/Command/RelatedPages/RelatedPagePreviewResolver.cs
  - clio/Command/RelatedPages/RelatedPageAddonService.cs
ticket: ENG-111225
date: 2026-12-23
---

**What is true** — Creatio resolves the preview page with `ClientUnitSchemaManager.FindItemByUId`
(`RelatedPagesManager.SetPreviewPage` in core). For a page replaced in one or more packages the manager keeps
one item, and `SchemaManager.InitializeItemCollection` gives it the UId of the schema that does not extend a
parent. The replacing schema's own UId is only its `RealUId`, which this lookup does not use.

**Why it is this way** — `IPageSchemaResolver.ResolveHierarchy(...)[0]`, which the service uses for the page set, is
the effective schema, so in a package that replaces the page it is the replacing one. `RelatedPagePreviewResolver`
therefore reads all `SysSchema` rows of the page name and takes the one with `ExtendParent = false`, also when the
caller passes the UId of a replacing schema.

**What breaks if you ignore it** — the save succeeds, `get-related-page-addon` returns the page, and the user
sees no preview card: core skips an unknown UId without an error. The page set has the same lookup
(`FindItemByUId`), but `create-related-page-addon` still stores the effective schema UId there. Seen on Creatio
10.2.1168: a default page replaced in another package was saved with the UId of the replacing schema, and
`GetEntityData` then returned nothing for the object, neither the page nor the preview page. The same page passed
as `page-schema-uid` with the root UId worked.
