# sync-pages

Updates multiple Freedom UI page schemas in a single MCP call. For each page: validates the
body client-side (optional), saves to Creatio, and verifies the update (optional). Continues
processing remaining pages on failure.

> **MCP-only tool** — available through the clio MCP server, not as a standalone CLI command.

## When to Use

Use `sync-pages` instead of sequential calls to `update-page` when you need to save multiple
page schemas at once. A typical scenario is updating both a form page and a list page for
a single application entity.

Before editing handler or validator sections in raw page bodies, use `get-guidance` with
`name` set to `page-schema-handlers` or `page-schema-validators`.

## Validation Rules

On web pages, extra factory-body statements produce `designer-unsafe-factory-statement` warnings.
Keep only `return { ... }` in the factory body. Direct calls from preserved handlers, converters or
validators to factory declarations are rejected with `designer-unsafe-section-call`: Designer removes
those declarations on save. Move helpers, constants and caches to a client module listed in
`SCHEMA_DEPS`, with its argument in `SCHEMA_ARGS`; read the MCP `get-guidance` tool with
`name=shared-client-logic`. Callback-local declarations and dependency arguments remain valid.

When `validate` is `true` (the default), the body is checked client-side before save:

- **SCHEMA_CONVERTERS keys** (object form) must follow `VendorPrefix.ConverterName` format
  (e.g., `usr.MyConverter`). Call the MCP `get-guidance` tool with `name=page-schema-converters` for details.
- **SCHEMA_HANDLERS** must be an array of `{ request, handler }` entries. Each `request` value
  must follow `VendorPrefix.HandlerName` format (e.g., `crt.HandleViewModelInitRequest`,
  `usr.HandleSomeRequest`). Call the MCP `get-guidance` tool with `name=page-schema-handlers` for details.
- **SCHEMA_VALIDATORS keys** (object form) must follow `VendorPrefix.ValidatorName` format
  (e.g., `usr.RequiredValidator`). Call the MCP `get-guidance` tool with `name=page-schema-validators` for details.
- **Data-source bindings (web and mobile).** Applied to every body when `validate` is `true`. The first segment
  of an attribute's `modelConfig.path`, a `dataSourceName`, and the `primaryDataSourceName` must name a data source
  that the body or the page's inherited `modelConfig` declares, after the body is applied the way the page bundle is
  built (a non-empty model config diff is applied over the base; otherwise the full `modelConfig` is merged into it).
  On a web page `PageParameters` needs no declaration. Templates never declare `PDS`: a generated page holds it in its own body, so a replace write that drops it is
  rejected (ENG-102161). On web, keep the `SCHEMA_MODEL_CONFIG` section, or the `dataSources` and
  `primaryDataSourceName` operations of `SCHEMA_MODEL_CONFIG_DIFF`; on mobile, the `modelConfigDiff` operations. The
  inherited `modelConfig` is read before the per-tenant lock; when it cannot be read the check passes and the page
  result says it did not run.
- **Stored ESQ filters must be buildable** (web). A widget, funnel, `aggregationConfig` or other stored filter group
  (such as a list's `_PredefinedFilter`) the runtime cannot build, such as an in filter (4) whose `rightExpressions`
  is not a non-empty array, is rejected with the filter's path; a filter the page already stores unchanged only
  warns. See
  [`update-page`](update-page.md#validation-rules) for every rule.
- **Mobile page rules.** Applied to each mobile body when `validate` is `true`. Note this validates the
  WHOLE body, so a page that already stores a rejected shape fails until it is corrected.
  - **Rejected** — an `operation:"insert"`/`"set"` whose `values` object carries no usable `"type"` while a
    `"type"` sits on the operation object (a type in both places is fine when they agree); and a flat `insert` (a `"type"` on the operation object with no `values` object at
    all). The Creatio differ builds the element from `values` alone, so the type is discarded and the
    element never renders even though the save succeeds. A flat `set` is left to the differ, which refuses
    it for the missing required `values`.
  - **Rejected** — a `merge` whose `values` authors child elements on `Scaffold`'s `actions`, `leading` or
    `items` (an array, or a lone object, of item configs carrying a non-empty `name`). `items` is the page body,
    filled with a `MainContainer` by every non-blank template; the same slot on any other container stays
    advisory. Every shipped *form* template
    populates those slots, so the differ strips the property out of the merge and nothing is created even
    though the write succeeds. Put the child in a page container with its own `insert` plus a `layoutConfig`.
    clio validates `viewConfigDiff` against an empty base and cannot see the target, so a page built from
    `BlankMobilePageTemplate` — a bare Scaffold whose slots may be empty — is refused as well, even though the
    merge would have applied there.
  - **Rejected** — a second `crt.Scaffold`: an `insert`/`set` declaring that type anywhere in its `values`
    subtree, or an `insert` of an element named `Scaffold` whatever its type. The template already provides
    the only permitted Scaffold root, and a second one shadows it so the navigation bar and body come from
    the wrong element. A `merge` onto `Scaffold` is the supported way to patch the template's root.
  - **Warned** — the same authoring in any other slot. There the target may legitimately lack the slot, in
    which case the merge creates it and the authoring works; clio validates against an empty base and cannot
    distinguish the two. Both are `merge`-only — for `insert`/`set` the `values` object becomes the element,
    so children declared there are created.
  - **Warned** — no type anywhere while `values` carries element properties; two DIFFERENT types (the
    element still renders, as the `values` copy); and an operation whose letter case does not match the
    differ's exact-case dispatch; and a `crt.Button` inserted into `parentName: "Scaffold"`,
    `propertyName: "actions"`, which saves but does not appear on the mobile designer canvas (ENG-95429) —
    place it in a page container's `items` with a `layoutConfig` instead; and a component type in NEITHER
    the mobile nor the web registry, which is either a component of an installed app or a
    typo — confirm with `get-component-info` and `schema-type: "mobile"`.
  - **Custom components** — a new `usr.*` type is refused when no module manifest of the workspace declares it, and,
    also with `validate: false`, when the user has not agreed to it. Pass `workspace-path` for the call and
    `confirm-custom-components` for the page. See
    [`update-page`](update-page.md#custom-components-of-a-mobile-page).
  - **Not enforced** — the same type-placement and merge-slot defects break **web** pages identically and are not checked
    there, and `validate: false` skips the mobile checks above, except the confirmation of custom components,
    re-opening the silent-persist path; do not use it to get past a rejection.
  Call the MCP `get-guidance` tool with `name=mobile-page-modification` for details.
- **User-visible text must be localizable.** Any `label`, `caption`, `title`, `tooltip`, or
  `placeholder` in `viewConfigDiff` (at any nesting depth) set to an inline string literal is
  **rejected**. Bind it via `$Resources.Strings.<Key>` (or `#ResourceString(<Key>)#` for data-grid
  column captions and validator messages) and register the key's default-language value through
  `resources`. Call the MCP `get-guidance` tool with `name=page-schema-resources` for the full rule.
  A **component's own data descriptor is exempt**: a `data` object that carries the platform's
  `typeName` marker, on a node declaring a component `type`, is component metadata (uId, schemaType,
  typeName and the caption the platform stamped on it) rather than page-authored text, so a literal
  anywhere inside it is accepted — at any depth, not only at the entry root. This is what a Timeline
  composer (`crt.EmailComposer` / `crt.FeedComposer`) ships as `data.caption: "Email"` / `"Feed"`.
  Do NOT delete such a caption to satisfy the rule: the platform never restores it and the composer
  stays permanently unlabelled. An author-writable input that merely happens to be named `data`
  (e.g. `crt.FilterBuilderSource`) carries no `typeName` and stays fully validated.
- **Inserted widget/metric titles must resolve.** A `title`/`caption`/`tooltip`/`placeholder` on a
  freshly inserted (`operation:"insert"`) widget/container bound as `$Resources.Strings.<Key>` or
  `#ResourceString(<Key>)#` is **rejected** when `<Key>` will not resolve — i.e. it is not passed in
  `resources`, is not already stored on the schema or declared by a schema of its designer hierarchy,
  is not a DS-bound attribute, and is not a `Usr`-prefixed key. This guards the
  metric/chart-widget-title case (`#ResourceString(IndicatorWidget_<slug>_title)#` is registered only
  when passed in `resources`; otherwise it renders raw as `$Resources.Strings.IndicatorWidget_<slug>_title`).
- **A placement that names a parent must name its slot** (web and mobile, also with `validate: false`).
  An `insert` or `move` with a `parentName` but no `propertyName` is **rejected** before saving: the
  Creatio differ places the element into the parent's `propertyName` slot (usually `"items"`), and
  without it the platform refuses the page and `get-page` cannot resolve it.

A malformed `VendorPrefix.Name` in any of these sections causes a Creatio runtime error:
`"Error when register X. Type property should have format VendorPrefix.TypeName"`.

## Parameters

| Parameter | Required | Default | Description |
|---|---|---|---|
| `environment-name` | Yes | — | Creatio environment name |
| `pages` | Yes | — | Array of page objects to update |
| `validate` | No | `true` | Run client-side validation (markers + JS syntax) before saving |
| `verify` | No | `false` | Read back each page after saving to confirm the update |
| `workspace-path` | No | — | The clio workspace whose module manifests declare the custom (`usr.*`) mobile components. Without it the workspace is searched from the current directory upwards |

### Page Object

Each entry in the `pages` array must have:

| Field | Required | Description |
|---|---|---|
| `schema-name` | Yes | Freedom UI page schema name |
| `body` | Yes | Full JavaScript page body |
| `resources` | No | JSON object string with resource key-value pairs. Adds missing keys and updates supplied `en-US` values, preserving identity, other cultures, and omitted keys. Capture and review workspace metadata/XML before pushing. |
| `optional-properties` | No | JSON array of `{key, value}` objects merged into the schema's `optionalProperties` |
| `checksum` | No | The `editable.checksum` from the `get-page` this page's edit is based on. Becomes the authoritative conflict baseline for **this page** |
| `force` | No | Skip the external-modification (checksum) conflict check for this page and deliberately overwrite out-of-band changes. Default `false` |
| `confirm-custom-components` | No | The new custom (`usr.*`) types of a mobile page that the user explicitly agreed to. After the save the page result repeats them in `confirmed-custom-components` |
| `require-checksum` | No | Make the conflict check mandatory for this page: no baseline → `checksum-missing` conflict, blank server checksum → `checksum-unavailable` conflict, and the checksum is re-read right before the save. Not atomic. Cannot be combined with `force`. Default `false` |

## Example

```json
{
  "environment-name": "dev",
  "pages": [
    {
      "schema-name": "UsrTodoList_FormPage",
      "body": "define(\"UsrTodoList_FormPage\", ...full page body...)",
      "resources": "{\"UsrDetailsTab_caption\":\"Details\"}"
    },
    {
      "schema-name": "UsrTodoList_ListPage",
      "body": "define(\"UsrTodoList_ListPage\", ...full page body...)"
    }
  ],
  "validate": true,
  "verify": true
}
```

## Response

```json
{
  "success": true,
  "pages": [
    {
      "schema-name": "UsrTodoList_FormPage",
      "success": true,
      "body-length": 3775,
      "validation": {"markers-ok": true, "js-syntax-ok": true},
      "resources-registered": 1,
      "page": {
        "schemaName": "UsrTodoList_FormPage",
        "schemaUId": "11111111-1111-1111-1111-111111111111",
        "packageName": "UsrTodoList",
        "packageUId": "22222222-2222-2222-2222-222222222222",
        "parentSchemaName": "PageWithTabsFreedomTemplate"
      },
      "verified-body-file": ".clio-pages/UsrTodoList_FormPage/body.js"
    },
    {
      "schema-name": "UsrTodoList_ListPage",
      "success": true,
      "body-length": 2181,
      "validation": {"markers-ok": true, "js-syntax-ok": true},
      "page": {
        "schemaName": "UsrTodoList_ListPage",
        "schemaUId": "33333333-3333-3333-3333-333333333333",
        "packageName": "UsrTodoList",
        "packageUId": "22222222-2222-2222-2222-222222222222",
        "parentSchemaName": "BaseSectionTemplate"
      },
      "verified-body-file": ".clio-pages/UsrTodoList_ListPage/body.js"
    }
  ]
}
```

## Validation

When `validate` is `true` (the default), each page body is validated client-side before
being sent to Creatio:

- **Marker integrity** — checks that all required Freedom UI schema markers are present
  (`SCHEMA_DEPS`, `SCHEMA_ARGS`, `SCHEMA_VIEW_CONFIG_DIFF`, `SCHEMA_HANDLERS`,
  `SCHEMA_CONVERTERS`, `SCHEMA_VALIDATORS`, and model config markers)
- **JS syntax** — checks bracket matching and string literal balance
- **Marker content shape** — JSON-backed markers must still parse as structured data, while
  `SCHEMA_HANDLERS` must remain a JavaScript array section and `SCHEMA_CONVERTERS` /
  `SCHEMA_VALIDATORS` must remain JavaScript object sections, so function-based runtime
  handler and validator entries stay valid

Validation failures prevent the page from being saved and are reported in the response.
This replaces the need for separate dry-run calls.

Advisory findings are different: they appear in each page's `validation.warnings` and never
prevent a save. `sync-pages` forwards every warning `update-page` produces, so a page can come
back successful with a warning that one of its `viewConfigDiff` operations is silently dropped at
apply time because another operation for the same component name cancels it — the differ applies
whole operation groups in a fixed order, not in array order. See
[`update-page`](update-page.md) for the shapes and the remedies.

When a page body contains `#ResourceString(key)#` macros, `sync-pages` forwards each page's
optional `resources` JSON object string to `update-page`. The response returns
`resources-registered` for each page so callers can see how many child-schema resources
were added during save, and `resources-updated` for the existing keys whose `en-US` value
the save changed. Both are omitted when they are `0`.

`resources` supplies additions and `en-US` value updates, not the full registered set. A key registered by one save
is written into the page schema's `localizableStrings` and stays there, so it resolves at runtime
whether or not a later save repeats it — and re-sending it answers `resources-registered: 0`,
because the count covers new declarations, not value updates; a changed value is counted in
`resources-updated` instead. Other cultures and resource identities
are preserved. The validation gate honours this: a label or an inserted widget caption bound to
a key that is only persisted on the schema, or declared by a schema of its designer hierarchy, is
accepted without being repeated and is not reported as a dangling binding. The lookup costs one
extra schema read and is paid ONLY when a label-resource or widget-caption check has already flagged
the body, so a clean page pays nothing. If that read fails (an unreachable environment, a refused schema read), the
stricter verdict stands and the page result carries a warning naming the reason.

Resource saves also return a workspace-capture warning. Preserve local edits, capture the affected
package with `restore-workspace` (`pull-workspace`), and review metadata and culture XML before
`push-workspace`, which can revert uncaptured changes. Follow linked FSM workspace instructions;
the native designer may already have written the linked source files. See `update-page` for details.

Each saved page result also returns `digest` (ENG-103023): `validation` (`passed`, or
`skipped` with `validate: false`), `basis` (`body`), and `components` - one line per
`viewConfigDiff` operation of the saved body, at most 25 with the rest counted in
`componentsOmitted` - plus `otherSections` and, when the save ran with a baseline, the
post-save `checksum`, so the save can be confirmed without a `get-page`.

When `verify` is `true`, each successful page result also returns:

- `page` — the same metadata shape as `get-page.page`
- `verified-body-file` — path to the local `body.js` file written from the raw body read back from Creatio after save

## Conflict Detection (external modifications)

Pass the per-page `checksum` — the `editable.checksum` from the `get-page` that page's edit is based
on — on every save that follows a `get-page`. It becomes the authoritative baseline for that page,
so the comparison runs against the body the caller actually read.

Without it the check falls back to the baseline the MCP `get-page` tool stored in
`.clio-pages/{schema-name}/meta.json` for the **same environment**. That baseline is keyed by
(anchor directory, schema name) only, so it can be present, environment-matched, and still describe a
different body — a different working directory between the `get-page` and the save is enough to
produce a conflict nothing external caused.

Either way, a page whose schema was modified outside the current session (e.g. edited in the Creatio
designer) fails with a per-page conflict — the rest of the batch continues:

```jsonc
{
  "schema-name": "UsrTodoList_FormPage",
  "success": false,
  "conflict": true,
  "conflict-details": { "reason": "checksum-mismatch", "expectedChecksum": "…", "actualChecksum": "…" },
  "error": "Page schema '…' was modified outside this session …"
}
```

Recovery: re-run `get-page` for the conflicted schema, re-apply the change on top of the
fresh body, then retry — or set the per-page `force: true` after the user explicitly
confirms overwriting the external changes. Re-sending the conflict response's `actualChecksum`
as the page's `checksum` is **not** a recovery: it discards the external change exactly like
`force: true` and needs the same explicit confirmation.

Baseline maintenance after a successful save:

- `verify: true` — a full fresh `meta.json` (page metadata + new baseline) is written next
  to the verified `body.js`.
- `verify: false` — the existing `meta.json` baseline is updated with the post-save
  checksum; if fresh metadata could not be obtained, the baseline is removed so the next
  write skips the check instead of reporting a false conflict.

Pages with neither a `checksum` nor a baseline (no prior MCP `get-page`, legacy `meta.json`, or a
different environment) are saved without the check, and that page's warnings say the check did not run
and why, unless the page sets `force: true`. A pinned save that no local baseline corroborates still runs
the check, and says so in that page's warnings.

Each page result carries `conflict-check`: `applied` when the page was compared with a baseline (a
conflicted page included), `not-applied` when it was saved without that comparison (no baseline,
`force: true`, or no checksum on the server). It is omitted when the page failed before its target was
resolved.

A page with `require-checksum: true` is refused instead of being saved unchecked: per-page
`conflict: true` with `conflict-details.reason` `checksum-missing` (no baseline) or
`checksum-unavailable` (no checksum on the server). Neither goes away on a plain retry. Its checksum
is also read again immediately before its save request; this narrows, but does not close, the window
in which another save is overwritten, because Creatio's designer save accepts no precondition. A saved
`require-checksum` page reports `conflict-guarantee`: `recheck-before-save`, or `absence-checked` when
it created the replacing schema the baseline recorded as absent (that absence is also queried again
right before the save). See
[update-page](update-page.md#mandatory-check---require-checksum) for the full contract.

## Pages customized in more than one package

`sync-pages` cannot name a target package and always writes to the default design package.
A page that another unlocked (or lock-unknown) package also customizes is therefore refused
with `package-choice-required`, listing the page's replacing layers; the other pages of the
batch are unaffected. Ask the user which package to change and write that page through
`update-page` with `target-package-uid` (see `update-page`, "Pages customized in more than
one package").

## Error Handling

Pages are independent, so **processing continues** even if one page fails. The overall
`success` flag is `false` if any page failed, but all pages are attempted.

## See Also

- `update-page` — update a single Freedom UI page raw body
- `get-page` — read a Freedom UI page bundle plus raw body
- `list-pages` — list client-unit schemas (Freedom UI and Classic); confirm a Freedom UI page with `get-page`
