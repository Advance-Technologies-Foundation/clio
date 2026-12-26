---
description: PageSchemaUId and PreviewPageSchemaUId of the RelatedPage add-on must be the root page schema UId; with the UId of a replacing schema the save succeeds but the page never opens and GetEntityData returns nothing
applies-to:
  - clio/Command/RelatedPages/RelatedPageSchemaResolver.cs
  - clio/Command/RelatedPages/RelatedPageAddonService.cs
ticket: ENG-111264
date: 2026-12-23
---

**What is true** — Creatio resolves the pages and the preview page of the add-on with
`ClientUnitSchemaManager.FindItemByUId` (`RelatedPagesManager` in core). For a page replaced in one or more
packages the manager keeps one item, and `SchemaManager.InitializeItemCollection` gives it the UId of the schema
that does not extend a parent. The replacing schema's own UId is only its `RealUId`, which this lookup does not use.
How the mobile app looks a page of `MobileRelatedPage` up is not verified: core sends it the UId unchanged. clio
stores the root UId there too, as core itself identifies a page by it.

**Why it is this way** — `RelatedPageSchemaResolver` reads all `SysSchema` rows of the page name and takes the one
with `ExtendParent = false`, also when the caller passes the UId of a replacing schema. `IPageSchemaResolver`
(`ResolveHierarchy(...)[0]`) is the wrong tool here: it returns the effective schema, which is the replacing one in a
package that sees the replacement. The add-on used it until ENG-111264.

**What breaks if you ignore it** — the save succeeds and `get-related-page-addon` returns the page, because
core skips an unknown UId without an error. Seen on Creatio 10.2.1168: a default page replaced in another package
was saved with the UId of the replacing schema, and `GetEntityData` then returned nothing for the object, neither the
page nor the preview page.
