# get-page

## Command Type

    Development commands

## Name

get-page - Read a Freedom UI page as a merged bundle plus raw schema body

**Aliases:** `page-get`

## Description

The get-page command resolves the requested Freedom UI page, loads its full
designer hierarchy, builds the effective merged bundle, and returns a JSON
envelope with nested page metadata, bundle data, and raw.body. Use raw.body
as the editable payload for update-page.

The command resolves the design package independently of the current hierarchy
leaf. page.packageName (also page.currentLeafPackageName) names that leaf and
may identify a read-only vendor package. page.designPackageUId and
page.designPackageName identify the default write destination, including a
virtual customer package before its first save. The name is best-effort and
may be absent if package metadata is unavailable. Read-time design resolution
can fall back to the leaf; update-page resolves its destination again and
fails closed if that resolution fails.

page.willCreateReplacingInDesignPackage means the design package has no
replacing schema yet; it does not by itself mean the package is new. raw.body
contains the design-package schema body, or an empty scaffold for its first
replacement. Normal update-page/sync-pages calls create that replacement;
there is no need to copy vendor bodies or override the target package.

page.packageChoice says whether a write must name its target package. required is
true when another unlocked package (or one whose lock state could not be read) also
holds a replacing layer of the page: the user then chooses which package to change,
and update-page needs that layer's packageUId as --target-package-uid (pass
page.designPackageUId to keep the default; for another layer update-page takes only
--mode append). defaultTargetPackageName, present only when required, names the
default target. layers, present only when required,
lists the page's replacing layers lowest first, the base page excluded: packageName,
packageUId, schemaUId, hierarchyLevel (for an element several layers change, the
highest wins at runtime), packageLocked, isDefaultTarget and changes (that layer's
own viewConfigDiff operations and handler requests, at most 10, plus moreChanges).
A page whose other layers are all in locked packages has required false. A page
customized only in the default target needs no extra request; otherwise the
lock states cost one SysPackage query.

> **CLI vs MCP envelope.** The CLI verb returns `bundle` and `raw.body` inline. The MCP
> `get-page` tool deliberately compacts its successful response to `page` and `files`,
> plus `editable` **when the checksum probe succeeded** — the body and the bundle live on
> disk instead, at the paths reported in `files.bodyFile` / `files.bundleFile`. MCP callers
> read `files.bodyFile`; there is no `raw` property in the MCP response.
>
> **`include-operations` (MCP only, default `false`).** By default the MCP response leaves
> `page.ownBodySummary.viewConfigDiffOps` out and returns `page.ownBodySummary.viewConfigDiffOpCounts`
> (number of operations per operation type) in its place; pass `true` to get the per-operation list in
> the response. `meta.json` is written first and keeps the full list either way. (The default was
> `true` before ENG-103023; a page's own body routinely names dozens of components.)
>
> **`editable` is optional.** The capture is best-effort: when the `SysSchema` checksum row
> is missing or the query fails, the successful envelope carries no `editable` key at all.
> Treat its absence as *baseline unavailable*, never as *no editable schema exists* — the
> update still works, it just runs without the conflict-detection baseline.
>
> **The paths are on the MCP server host.** They are consumable only when the client shares
> that filesystem — stdio, or `mcp-http` on loopback. A remote `mcp-http` client receives
> absolute paths it cannot open; there is no API-native body-retrieval path today.
>
> **get-page REPLACES the schema directory on every call.** `.clio-pages/{schema-name}/` is
> moved aside and the fresh `body.js` / `bundle.json` / `meta.json` take its place, so a
> second `get-page` of the same schema destroys an edit made in place to those three files.
> Send the edit through `update-page` / `sync-pages`, or copy it out first. Any other file
> kept in that directory is left in `.clio-pages/.old-{schema-name}-<id>/`.
>
> **Network shares keep the old directories (Windows).** When the output directory is on a
> network share, also one reached through a mapped drive or a link, get-page still writes the page files but does not delete the directories it
> moved aside: a link swapped in on a share could redirect the delete. Each repeated call
> leaves one more `.clio-pages/.old-{schema-name}-<id>/`, and a failed or interrupted call may
> leave `.clio-pages/.staging/{schema-name}/<id>/`. Delete them by hand when no clio command is
> running, after checking that they hold nothing you need: files you added to the page directory
> end up there too.
>
> **No links below the output directory.** get-page, update-page and sync-pages refuse a
> symbolic link, junction or other reparse point at `.clio-pages`, `.staging`, `.locks`, the
> schema directory, `.gitignore` or a page file, and name it in the error: a write through it
> would land wherever it points. A `meta.json` that is a directory, device, FIFO or empty file
> is not read. The output directory itself may be reached through a link.
>
> **`warnings` is optional.** A schema chain that the Creatio differ rejects fails get-page with
> an error naming the page. One shape is read anyway so the page can be repaired: a
> `viewConfigDiff` `insert` or `move` with a `parentName` but no `propertyName` (older clio
> versions saved it). get-page then resolves the bundle without that operation and returns a
> `warnings` entry naming the schema, the operation index and the fix; `raw.body` / `body.js`
> still contains the operation. Add the parent's slot (e.g. `"propertyName": "items"`) or remove
> the operation, then save with `update-page`.

## Conflict-Detection Baseline

The response carries an `editable` block with the editable schema state captured at
fetch time (best-effort — a failed capture never fails get-page):

```jsonc
{
  "editable": {
    "editableSchemaExists": true,
    "editableSchemaUId": "…",
    "checksum": "…",        // SysSchema.Checksum at fetch time
    "modifiedOn": "…"        // informational only
  }
}
```

Both the CLI verb and the MCP `get-page` tool write `body.js`, `bundle.json` and
`meta.json` into `.clio-pages/{schema-name}/` (anchored at the workspace root, or at
`--output-directory`). The `meta.json` persists this state as a `baseline` block
(together with the environment identity), so a later `update-page` / `sync-pages` for the
same environment (over `mcp-http` with a credential header: for the same site and person) arms the
conflict check from it automatically — no need to pass
`--expected-checksum` by hand. Pass `--expected-checksum` explicitly only to override the
on-disk baseline.

## Exact Layer Read

`--schema-uid` with `--package-name` (MCP: `schema-uid`, `package-name`) reads exactly one layer of
the page instead of the top layer resolved by name:

- `raw.body` is that layer's own stored body — `""` when it stores none, never the generated
  scaffold the default read returns for a package without a layer;
- `editable.checksum` is that layer's `SysSchema.Checksum`, and `page.schemaUId` / `page.packageName`
  identify it;
- no bundle is merged, so a merge failure in an inherited layer cannot fail the read.

A layer that does not exist, or a schema under that UId and package that is not a layer of
`--schema-name`, is an error. An exact read writes **no** `.clio-pages` files (the MCP tool returns the
body inline as `raw.body`), so the name-keyed conflict baseline of the default read is left as it was.
Use it to read back the layer a guarded `update-page` created (`savedSchemaUId`, `savedPackageName`)
and to take the `parent-checksum` for a guarded create (see `update-page`).

## Synopsis

```bash
clio get-page [options]
```

## Options

```bash
--schema-name                      Page schema name to read

--output-directory                 Directory that anchors the .clio-pages output
                                   tree (body.js / bundle.json / meta.json).
                                   Defaults to the workspace root, or the clio
                                   home root when no workspace is found

--schema-uid                       Exact layer read: UId of the page layer to
                                   read. Needs --package-name. Writes no
                                   .clio-pages files

--package-name                     Exact layer read: package that stores the
                                   layer named by --schema-uid

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio get-page --schema-name UsrTodo_FormPage -e dev
return the merged Freedom UI bundle and raw body for UsrTodo_FormPage

clio get-page --schema-name UsrTodo_FormPage -u https://my-creatio -l Supervisor -p Supervisor
read a Freedom UI page using direct connection arguments

clio get-page --schema-name Contacts_FormPage --schema-uid 2f6c0d8c-1c2b-4f43-9bb4-4c7a0b1f9e11 --package-name CrtBase -e dev
read only the CrtBase layer of Contacts_FormPage: its own body and checksum
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#get-page)
