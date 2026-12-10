# create-app-section

## Command Type

    Application management commands

## Name

create-app-section - Create a section inside an existing installed application

## Description

The create-app-section command creates a new section shell inside an
existing installed Creatio application and returns structured readback
data for the created section, resolved entity, and created pages.

Provide the target application through --application-code.

By default clio creates a section with a new object. To bind the section
to an existing entity, provide --entity-schema-name. The object must exist
(clio validates this before creating the section and returns a clear,
actionable error otherwise). Several sections may target the same object, so
reusing an object that already backs a section is allowed.

The section code is generated from the caption. Only ASCII letters and
digits contribute to the generated code: a fully non-Latin caption (for
example "Контакти") yields no code and requires an explicit --code. When a
caption mixes scripts (for example "Контакти 2024"), the ASCII fragment is
salvaged ("2024" → "Usr_2024"); pass --code when the salvaged result is
not what you want.

By default clio creates web and mobile pages. Set --with-mobile-pages false
when the new section must stay web-only.

### Target package

Creatio always creates the section, its pages and its data bindings in the
application's **current** package, which is not necessarily its primary package
(`AppManager.GetOrInitAppCurrentPackage`): for the `BaseApplication` app the
`CurrentPackageId` package; otherwise an editable package linked as current, else
the single editable primary package, else the single editable package; with no
editable package the platform creates a new one and makes it current. Editable means
the package's maintainer equals the `Maintainer` system setting and its install type
is 0. Any package id sent with the insert is ignored, so clio no longer sends one.

The output reports the landing package from the section's `SysModuleEntity_<Code>`
data binding. If the binding cannot be found, a warning accompanies the predicted
package when available. With no prediction, creation still succeeds with empty
package fields and no entity or page readback. The output also warns when Creatio
created a new package. Applications without a primary package are supported.

To require a package, pass `--package-name` (MCP `package-name`). clio predicts the
package read-only (`SysPackageInInstalledApp`, `SysPackage` and system settings; it
never calls `GetAppCurrentPackage`, which initializes the current package). When the
prediction is not the named package, or the outcome is not deterministic (several
editable candidates, or a new package would be created), the command refuses before
any change and names the package the platform would use. clio never changes the
application's current package: make the package current in the Application Hub first.
clio checks the prediction again just before submitting the insert. Creatio chooses
the package server-side, so a later switch can still result in a landing-package warning.

**Create sections in one application sequentially, not in parallel.** Each
section insert is a long (~90–100 second) backend operation, so overlapping
inserts against the same application contend server-side and abort with a
detail-less `InsertQuery failed` (classified `contention`). clio serializes
section creations per environment + application in-process and automatically
retries a detail-less rejection once after verifying the section is absent, so a
single burst usually still succeeds — but do not deliberately launch parallel
`create-app-section` calls against the same application (ENG-93089).

Clio always selects an application icon automatically. Use --icon-background
to set a specific icon background color from the Freedom UI palette, or omit
it to pick a random palette color. Values outside the palette are rejected
because the app manager UI only renders palette colors as tile gradients.

Valid palette colors (16 gradients rendered by the app manager UI):
#A6DE00, #20A959, #22AC14, #FFAC07, #FF8800, #F9307F, #FF602E, #FF4013,
#B87CCF, #7848EE, #247EE5, #0058EF, #009DE3, #4F43C2, #08857E, #00BFA5.

## Synopsis

```bash
clio create-app-section [options]
```

## Options

```bash
--application-code               Installed application code. Required.

--caption                        Section caption. Required.

--description                    Section description

--entity-schema-name             Existing entity schema name

--code                           Explicit section code (Latin identifier).
                                 Generated from the caption when omitted;
                                 required when the caption has no Latin
                                 letters or digits (for example a non-Latin
                                 caption such as "Контакти").

--icon-background                Icon background color in #RRGGBB format.
                                 Must match one of the Freedom UI palette
                                 values listed above. Defaults to a random
                                 palette color when omitted.

--with-mobile-pages              Create mobile pages in addition to web
                                 pages. Default: true

--caption-culture                Override the culture used when displaying the
                                 created section caption (e.g. en-US, uk-UA).
                                 Precedence: override > the connected user's
                                 profile culture (see get-user-culture) > en-US.
                                 The stored caption is localized server-side
                                 under the connected user's profile.

--package-name                   Package the section must land in. Refused
                                 before any change when it is not the
                                 application's current package.

--Environment            -e      Environment name. Required.
```

## Output

The command prints structured JSON that includes:

- application identity and landing package information (`PackageUId`, `PackageName`; also `Section.PackageId` when available)
- created section identity and resolved entity schema name
- resolved entity summary when available
- created page summaries when available
- `Warnings` for an unconfirmed landing package, a newly created package, a mismatch with `--package-name`, or a failed menu cache reset
- `NextStep` — how to refresh an open browser tab that still shows the old menu after a reload

## Example

```bash
clio create-app-section --application-code UsrOrdersApp --caption "Orders" -e dev
create a section with a new object inside the installed UsrOrdersApp application

clio create-app-section --application-code UsrSalesApp --caption "Accounts" --entity-schema-name Account -e dev
create a section bound to the existing Account entity in the selected application

clio create-app-section --application-code UsrSalesApp --caption "Visits" --with-mobile-pages false -e dev
create a web-only section with automatically resolved icon metadata

clio create-app-section --application-code Packages --caption "Orders" --package-name UsrOrders -e dev
create a section only if UsrOrders is the package Creatio will use; refuse otherwise
```

## Notes

- --application-code is required.
- The MCP `create-app-section` tool also accepts `resolve-only: true`. It runs the same checks and code rules as a real create (the explicit code, or one generated from the caption, and the caption's script against the profile culture), reads only the `SchemaNamePrefix` system setting and the profile culture, and returns the section code as `resolved-code`. Nothing is created. The application is not looked up, so a refusal that needs it (an unknown application, a package the platform would not use) comes only from a real create.
- When --entity-schema-name is provided, the section reuses that entity. The
  object must exist (validated before creation); several sections may target
  the same object, so reuse is allowed.
- The section code is generated automatically from the caption and prefixed
  with the active SchemaNamePrefix system setting from the target environment
  (for example caption "Orders" produces "UsrOrders" when SchemaNamePrefix is
  "Usr", or "Orders" when the setting is empty). Only ASCII letters and digits
  feed the generated code. A fully non-Latin caption (for example "Контакти")
  yields no code and must be accompanied by an explicit --code. A mixed caption
  (for example "Контакти 2024") salvages the ASCII fragment ("2024" →
  "Usr_2024"); pass --code to override.
- --code overrides the generated code. It is prefixed with the SchemaNamePrefix
  when it does not already start with it, and the prefix casing is always
  canonicalized (for example --code usrContacts with prefix Usr gives
  UsrContacts). The code must contain only Latin letters, digits, or underscore.
- After the section is created, clio calls `ConfigurationDataService/GetData` with `forceGet = true` in the same Creatio session. That clears the session's cached module structure and its workplace and section caches, so the new section appears in the menu that session reads without clearing Redis or logging anyone out. Other sessions keep the old menu: an open browser tab clears its own cache only when it receives the `ConfigurationStructureChanged` websocket message, so a tab that was not connected at that moment keeps the old menu across reloads, and other API sessions keep it until they clear it or their session ends. On success the command prints, and the MCP response carries as `next-step`, the call that fixes such a tab: run `fetch('<GetData URL>', {method:'POST', headers:{'Content-Type':'application/json', BPMCSRF:document.cookie.match(/BPMCSRF=([^;]+)/)[1]}, body:'true'})` in the developer console of that tab, then reload it; the URL is the environment's own `ConfigurationDataService/GetData` URL. Never clear Redis for this: it logs out every user. A failed clear does not fail the command: it is reported as a warning (`Warnings` in the output, `warnings` in the MCP response).

## Timeout budget and failure classification

The section insert runs under a finite budget of **90 seconds**. The default is
deliberately shorter than a typical MCP client's per-request timeout (around
180 seconds for some agent CLIs) so that, when Creatio is slow, clio returns its
structured `creatio-timeout` response *before* the client abandons the call with
an opaque transport error (ENG-91540). Set the
`CLIO_CREATE_SECTION_TIMEOUT_SECONDS` environment variable (whole seconds,
positive integer) to raise the budget for patient clients or large
environments; invalid or non-positive values fall back to the default.

On failure clio classifies the outcome (ENG-90679) and prints an actionable
next step (`Next step: ...`). The MCP tool surfaces the same classification as
structured fields: `error-class`, `section-created` (`true`/`false`/`unknown`),
and `retry-guidance`.

| `error-class` | Meaning | Retry decision |
| --- | --- | --- |
| `transport` | The request never reached the Creatio server (DNS, connect, or TLS failure). | No section was created; retrying is safe once the environment is reachable. |
| `creatio-timeout` | The request was sent but Creatio produced no response within the budget. | clio automatically re-checks whether the section appeared anyway — the section transaction can still be committing when the budget expires, so the check is **retried with backoff** (not a single immediate read) before giving up, so a section that commits just after the budget expired is reported as a success rather than a spurious failure (ENG-94419). This re-check adds ~30s of read-only polling on a responsive server, and is hard-capped so that even when the readbacks themselves stall it cannot exceed ~78s of recovery (~168s end-to-end including the 90s insert budget) — size any external client timeout above that. If the section still does not appear, do **not** retry blindly — the server may still be processing the insert. Wait a few minutes, run `clio list-app-sections`, and retry only if the section is still absent. |
| `contention` | The insert was aborted without a detailed reason (a detail-less `InsertQuery failed`). The server returns no detail, so this may be parallel creation in one application **or** a server-side rejection unrelated to concurrency. No section was created (verified). | clio serializes section creations per application and auto-retries this **once** after verifying the section is absent. Run `clio list-app-sections` to confirm it is absent; create sections one at a time if you were creating them concurrently. If a single sequential create still fails, treat it as a server-side issue — check `clio healthcheck` and the Creatio server logs rather than retrying (ENG-93089). |
| `server-error` | Creatio rejected the operation with a real reason (HTTP error, non-JSON/HTML response, or a detailed rejected insert). | Retrying the same arguments will most likely fail again; fix the inputs or the server state first. |

### MCP response deadline (`in-progress`)

Some MCP clients enforce a **hard per-request ceiling that progress notifications
do not reset** (Claude Code desktop: 60 s; GitHub Copilot CLI: ~180 s), so on a cold
or large environment the whole `create-app-section` call can exceed it and the
client abandons the request with an opaque `-32001 Request timed out` (ENG-91316,
ENG-102333). To stay under that ceiling the MCP tool bounds its **response** by a
wall-clock deadline (default **45 s**, override with `CLIO_MCP_RESPONSE_DEADLINE_SECONDS`,
whole seconds, `0 < n ≤ 600`). When the work exceeds the deadline the tool returns
`error-class: creatio-timeout` with `section-created: in-progress` **before** the
client gives up, while the section keeps being created in the background on the
long-lived clio MCP server.

`section-created: in-progress` is **not** a failure: do **not** retry
`create-app-section` (a retry would create a duplicate) and do **not** fall back
to `create-page` / `sync-pages`. Wait briefly, then poll `list-app-sections` /
`get-app-info` until the section and its generated `<Code>_ListPage` /
`<Code>_FormPage` appear. This deadline applies only to the MCP surface; the CLI
command returns synchronously.

Failures during the preparation reads (before the insert is attempted) are
classified with the same rules but are always side-effect-free and safe to
retry once the underlying issue is resolved.

## Troubleshooting

- **"Caption ... has no Latin letters or digits to generate a section code"** —
  the caption is non-Latin (for example "Контакти"), so a valid Latin section
  code cannot be generated. Pass an explicit code via `--code` (for example
  `--code Contacts`), or use a Latin caption. The caption stays as the
  localized display title. clio reports this before creating the section.
- **"caption: the '...' value ... contains non-Latin characters ..."** — the
  caption is written in a script that does not match the connected user's
  profile culture (for example Cyrillic text while the profile is the
  Latin-script `en-US`). The stored caption is localized under the profile
  language, so this would render foreign-language labels. Author the caption in
  the profile language. Note that `--caption-culture` only changes which value
  the readback surfaces, not the stored language, so it is **not** an escape
  hatch here. clio reports this before creating the section.
- **"Entity schema ... does not exist ..."** — the object passed via
  --entity-schema-name was not found in the environment. Object names are
  case-sensitive. Verify the name, or omit --entity-schema-name to create a new
  object. clio checks this before creating the section.
- **"Section code ... is invalid ..."** — the value passed via `--code` is not
  a Latin identifier. Section codes must start with a Latin letter and contain
  only Latin letters, digits, or underscore.
- **Detail-less "Failed to create section ..." (`contention`) rejection** —
  Creatio aborted the insert without details. Because the server returns no
  detail, this may be contention from creating sections in parallel **or** a
  server-side rejection unrelated to concurrency. No section was created
  (verified). clio serializes section creations per application and retries this
  once automatically. Run `clio list-app-sections` to confirm the section is
  absent; if you were creating sections concurrently, create them one at a time.
  If a single sequential create still fails, it is almost certainly a
  server-side issue — check `clio healthcheck` and the Creatio server logs
  rather than retrying. A *detailed* server rejection (a real error message) is
  classified `server-error` instead.
- When the underlying Creatio insert returns its own error text, that message
  is surfaced after `Server error:` so the root cause is visible instead of a
  generic failure.

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#create-app-section)
