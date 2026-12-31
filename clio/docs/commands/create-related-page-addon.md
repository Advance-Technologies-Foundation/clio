# create-related-page-addon

## Command Type

Development commands

## Name

create-related-page-addon - Bind Freedom UI pages to an object: which page opens by default for a record and which page is used to add a record (the RelatedPage add-on)

## Description

Configures the `RelatedPage` add-on attached to an object (entity schema), controlling which Freedom UI
page opens when a record is opened (the default page) and when a record is added (the add page).
Optionally binds a separate page set per user role - internal `All employees`, portal `All external users`
or, through the MCP tool, any other role - and per record type.

The command performs the same round-trip the Interface Designer does when you save related pages: it
reads the (server auto-provisioned) `RelatedPage` add-on for the object, replaces its page list, saves
it through `AddonSchemaDesignerService`, resets the client script cache, and rebuilds static content so
the change is reflected in the UI. Existing page and object schemas are not modified - only the object's
related-page add-on metadata is written.

Page schema names are resolved to their `PageSchemaUId` automatically. An unknown object, package, or
page name fails the command with a clear message and writes nothing.

## Synopsis

```
clio create-related-page-addon -e ENVIRONMENT --entity-schema-name NAME --package-name NAME [OPTIONS]
```

## Options

| Option | Required | Default | Description |
|---|---|---|---|
| `-e, --environment` | No | | Registered Creatio environment to target. |
| `--entity-schema-name` | Yes | | Object (entity schema) the related pages belong to, e.g. `UsrDeliveryItem`. |
| `--package-name` | Yes | | Package that owns the add-on configuration, e.g. `Custom`. |
| `--default-page` | No | | Page schema name shown by default when opening a record. Always provide this so the configuration carries a base default page (the page opened for a record and the fallback when a record's type has no dedicated set). |
| `--add-page` | No | `--default-page` | Page schema name used when adding a new record. |
| `--portal-default-page` | No | | Page shown by default to portal (self-service / `All external users`) users. When any portal page is set, the `--default-page` / `--add-page` set is auto-scoped to `All employees` so the internal and portal sets stay separate. |
| `--portal-add-page` | No | `--portal-default-page` | Page portal users use when adding a record. |
| `--type-column-uid` | No | | UId of the type column that drives type-specific page sets. Omit for a single page set. |
| `--schema-type` | No | `web` | Target UI surface: `web` (the `RelatedPage` add-on) or `mobile` (the `MobileRelatedPage` add-on — the page the Creatio Mobile app opens for a record). The two add-ons are independent; writing one never affects the other. |
| `--preview-page-schema-name` | No | | Page schema name of the record preview card: the page shown when a user hovers a link to a record. Omit it to keep the current preview page. Web only. |
| `--preview-page-schema-uid` | No | | Page schema UId of the record preview card. Wins over `--preview-page-schema-name` when both are set. Web only. |
| `--clear-preview-page` | No | `false` | Removes the object's preview page. Cannot be combined with the two options above. Web only. |

## Examples

```
# Bind a default record page and a separate add page.
clio create-related-page-addon -e dev --entity-schema-name UsrDeliveryItem --package-name Custom \
    --default-page UsrDeliveryItemFormPage --add-page UsrDeliveryItemAddPage

# Bind internal and portal page sets (internal pages are auto-scoped to "All employees").
clio create-related-page-addon -e dev --entity-schema-name UsrRequest --package-name Custom \
    --default-page UsrRequestFormPage --portal-default-page UsrRequestPortalFormPage

# Bind the pages and the record preview card. Like every write, this replaces the whole page set.
clio create-related-page-addon -e dev --entity-schema-name UsrRequest --package-name Custom \
    --default-page UsrRequestFormPage --preview-page-schema-name UsrRequestPreviewPage

# Remove the record preview card and write the page set.
clio create-related-page-addon -e dev --entity-schema-name UsrRequest --package-name Custom \
    --default-page UsrRequestFormPage --clear-preview-page
```

## Notes

- Aliases: `related-page-addon`, `set-related-pages`.
- The page list **fully replaces** the object's current related-page configuration; it is not a merge. Settings of
  a page row that clio does not know are kept on the new row with the same role, record type and default flag.
- The richer per-role and per-type page matrix is available through the `create-related-page-addon` MCP
  tool's `pages` array. For the full binding flow (audiences, typed page sets, name discovery) read the
  `related-page-binding` guidance article (`get-guidance name=related-page-binding`).
- A role (via the MCP `pages` array's `role-name`, or `role` with its UId) can be any organizational or functional
  role, of employees or of external users; never a single user. When no role or several roles have the name, the
  command fails and writes nothing. Roles are for the web add-on only.
- The order of the entries is their priority. For each record type and action the first entry with a role of the
  user wins. Entries for `All employees`, for `All external users` and without a role are the fallback wherever they
  stand. The order and the UId of the entries that stay are kept.
- Roles other than `All employees` and `All external users` need a Creatio version that chooses pages by user role,
  with the feature `RelatedPagesByUserRole` turned on for `All employees` (roles of employees) or for
  `All external users` (roles of external users). Otherwise the command refuses the role, says why, and writes nothing.
- Sending an **empty** `pages` array through the MCP tool clears all page bindings (reset to inline) — the
  effective delete, since the platform has no add-on delete. The scalar CLI cannot express this: a
  no-option invocation is rejected rather than silently wiping the configuration.
- For a page replaced in another package, clio stores the UId of the original page schema, also when
  `page-schema-uid` is the UId of the replacing schema. Creatio does not find a page by the UId of its replacing
  schema. If an earlier clio version bound such a page, bind it again to repair it.
  A page whose original schema is missing is rejected and nothing is saved.
- For a safe read-modify-write, the `pages` array returned by `get-related-page-addon` can be sent as the MCP `pages`
  array without changes, also with its camelCase keys: an entry may carry both `role` and `role-name` (reconciled when they agree), and each entry's
  `page-schema-uid` is accepted. A UId that no page schema has is stored as passed — so a page whose name no longer
  reverse-resolves still round-trips instead of being silently dropped. `page-schema-uid` wins over `page-schema-name` when both
  are present. (`page-schema-uid` is an MCP-only field; the scalar CLI resolves by page name.)
- This tool manages the **web** related-page add-on (`RelatedPage`) by default. Pass `--schema-type mobile` to
  manage the **mobile** related-page add-on (`MobileRelatedPage`) instead — the page the Creatio Mobile app
  opens for a record. The two add-ons are independent: a write to one (including an empty-clear reset) is
  neither read nor written against the other, so it never affects the other surface's page configuration.

## Preview page

The preview page is separate from the page set. The MCP arguments have the same names as the CLI options.

- A write without a preview argument keeps the current preview page, also when an empty `pages` array resets
  the pages. Only `--clear-preview-page` removes it.
- To change only the preview page, read the pages with `get-related-page-addon` and send the full set back through
  the MCP tool: the pages you do not send are removed. The scalar CLI always needs a page option.
- An object without a section needs at least one bound page: while its page set is empty, Creatio does not return
  the preview page at runtime, although the binding stays stored.
- The page must exist; an unknown page fails the command and writes nothing. clio does not check that the page
  is based on `BasePreviewPageTemplate`.
- For a page replaced in a package, clio stores the UId of the original schema, because Creatio finds the
  preview page only by that UId.
- The change is read back after the save. If Creatio did not store it (a version without preview page support),
  the command fails and says that the page set was saved. If only the read-back failed, the command succeeds
  with a `warning` and does not return `previewPageSchemaUId`.
- The preview arguments are rejected with `--schema-type mobile`: the Creatio Mobile app does not read the
  preview page.

On success, `previewPageSchemaUId` in the response is the preview page bound after the write. It is absent when
there is none.

## Response identity

`entitySchemaUId` is the base/root entity schema UId resolved by Creatio for the add-on.
It is shared across replacing layers, not the UId of a particular replacing row or an
unsaved designer schema. The same entity therefore reports the same identity on repeated
reads and writes. A missing or invalid target identity fails before saving.
