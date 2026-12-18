# lint-page

## Command Type

Development commands

## Name

lint-page - Lint a Freedom UI page body, its client modules and C# source-code schemas offline and print every finding as JSON

## Synopsis

```bash
lint-page [--page <body.js>] [--module <module.js> ...] [--platform-version <x.y.z>] [--entity <name>] [--list-page] [--schema <Schema.cs> ...] [--prefix <prefix>]
```

## Description

Runs the page linter of validate-page, update-page and sync-pages on local
files, with no Creatio environment. Pass the page body get-page wrote
(body.js), the client module files it imports, C# source-code schema files,
or any mix of them. At least one file is required.

Every finding is printed, with no per-rule or per-page cap, each with its
stable rule id, its severity, the page section it is in (handlers,
viewConfigDiff, ... or "module" for a module file), its line and column,
a message, and a "data" object with the facts a caller can decide the
severity from (for example the delay of a fixed wait, the record id of a
pinned filter, the attributes a change handler saves on).

The modules are also used to follow the page's calls: a change handler that
calls UsrDemoModule.persist(...) is followed into the module passed with
--module whose define name is UsrDemoModule.

A file passed with --module that is not a client module (its factory returns
page sections) is linted as a page.

undocumented-platform-api compares the crt.*Request names the code sends
with the request registry of exactly --platform-version (latest when
omitted) and the requests the installed page-schema-handlers-requests guide
names. lint-page reads the registry only from the file cache of that
version: it never calls the CDN and never uses another version in its place.
The CLIO_REQUEST_REGISTRY_LOCAL_FILE override is not used here, because it
names no version. Cache a version online with
clio component-registry-refresh --version <x.y.z>. When either source is not
available the rule does not run and is listed under "skipped" with the
reason; the other rules still run.

Rules: the rules of validate-page (function-too-long, catch-log-only,
guid-literal-data-reference, handler-without-next, ...) and
fixed-wait-before-read, undocumented-platform-api, unchecked-write-result,
paged-read-loop, widget-filter-pinned-record, generated-id-not-unique,
request-without-sender, field-change-saves-record, repeated-block-in-module.
Their severity in validate-page is unchanged; the new rules are warnings.

C# source-code schemas (`--schema`) are linted with the rules create-schema and
update-schema run on save, all warnings: `csharp-netframework-api` (`System.Web`
except `System.Web.Http.Abstractions`, `HttpContext.Current`, `HttpRuntime`,
`System.Runtime.Remoting`, `System.EnterpriseServices`, `AppDomain.CreateDomain`: not
available on .NET 8), `csharp-schema-prefix` (the schema, named after its file, and
every type declared at namespace level carry `--prefix`; an interface may carry it
after its `I`; the schema-name finding is at line 0) and `csharp-in-process-counter`
(a counter in a system setting or a static field kept unique by `lock`, `Monitor`,
`Interlocked` or `MethodImplOptions.Synchronized` inside one process; `data.advisory`
is true when the guard may protect something else). Their section is `schema`.
Comments and string literals are not read. Without `--prefix`, `csharp-schema-prefix`
is listed under "skipped".

Output (stdout, JSON):

```json
{
  "findings": [ { "file", "rule", "severity", "section", "line", "column", "message", "data" } ],
  "skipped":  [ { "rule", "reason" } ]
}
```

cliogate and an environment are not required.

## Options

| Option | Description |
|---|---|
| `--page` | Path of the page body file, for example the `body.js` get-page writes. |
| `--module` | Path of a client module file. Repeat it for several modules (`--module a.js --module b.js`); several paths after one `--module` (`--module a.js b.js`) work too. |
| `--platform-version` | Platform version, for example `8.3.1`, whose request registry lists the documented requests, read from the local cache only. Latest when omitted. |
| `--entity` | Entity the page opens records of. Read from the page's primary data source when omitted. Used by `widget-filter-pinned-record`. |
| `--list-page` | The page is a list page: it opens no record, so a widget filtered to a record of its own entity is not reported as pinned. |
| `--schema` | Path of a C# source-code schema file, named after the schema (`UsrOrderService.cs`). Repeat it for several schemas (`--schema A.cs --schema B.cs`); several paths after one `--schema` work too. |
| `--prefix` | Schema-name prefix the C# schemas and their types must carry, the environment's `SchemaNamePrefix` (for example `Usr`). `csharp-schema-prefix` is skipped when omitted. |

## Exit Codes

| Code | Meaning |
|---|---|
| 0 | The files were linted; findings, if any, are in the JSON. |
| 1 | No file was given, or a file is missing or unreadable. A file that is not valid JavaScript is not a failure: it is a `syntax-error` finding (severity `error`, the parser's line and column) and the other files are still linted. |

## Examples

Lint a page get-page wrote:

```bash
clio lint-page --page .clio-pages/UsrApp_FormPage/body.js
```

Lint a page together with two of its client modules:

```bash
clio lint-page --page body.js --module UsrAppModule.js --module UsrAppHelpers.js --platform-version 8.3.1
```

Lint two C# source-code schemas against the prefix `Usr`:

```bash
clio lint-page --schema UsrOrderService.cs --schema UsrOrderNumbers.cs --prefix Usr
```

## Notes

- Aliases: none.
- The linter only reports. It changes no file and saves nothing.
