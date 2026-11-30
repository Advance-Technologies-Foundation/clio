# list-pages

## Command Type

    Development commands

## Name

list-pages - List client-unit schemas (Freedom UI web and mobile pages, Classic modules and details) in a Creatio environment

**Aliases:** `page-list`

## Description

The list-pages command queries SysSchema for client-unit (JavaScript) schemas
and returns a JSON envelope with the matching schema names, schema UIds,
package names, and parent schema names. Use this command to discover
candidate schema names before calling get-page.

The results are not only Freedom UI pages: a package's client-unit schemas
include Freedom UI web and mobile pages and also Classic modules and details,
and no item carries a type field. To confirm a Freedom UI page, call
`get-page` and read `page.schema-type` (web = schema type 9, mobile = 10);
`unknown` or a failed read leaves the type unconfirmed. To inspect a Classic
schema, call `get-client-unit-schema` with the item's `uId` as `--schema-uid`.

Results are capped by `--limit` (default 50). The response always reports
`count` (pages returned), `total` (known number of matching pages before the
requested limit), and `truncated` (true when the result is incomplete or
completeness cannot be proved), so a capped result is observable. Omit
`--limit` or pass `0` to use the default of 50; a negative limit is rejected
and never disables the cap.

A package-name lookup normally uses one filtered query. If Creatio returns no
rows, clio cross-checks once with a broader bounded query and matches returned
package names locally before reporting an empty package. If the broader query
reaches its safety bound, `truncated` is `true` because completeness cannot be
proven. If the broader query fails or returns an unusable response, the command
fails instead of confirming that the package has no pages.

## Synopsis

```bash
clio list-pages [options]
```

## Options

```bash
--package-name                     Optional package name filter

--search-pattern                  Optional schema name contains filter

--limit                           Maximum number of results. Default: 50 (also used for limit 0). A negative limit is rejected.

--uri                    -u       Application uri

--Password               -p       User password

--Login                  -l       User login (administrator permission required)

--Environment            -e       Environment name

--Maintainer             -m       Maintainer name
```

## Example

```bash
clio list-pages -e dev
list client-unit schemas from the registered dev environment

clio list-pages --search-pattern FormPage --limit 20 -e dev
list up to 20 client-unit schemas whose names contain FormPage

clio list-pages --package-name UsrApp -u https://my-creatio -l Supervisor -p Supervisor
list client-unit schemas from the UsrApp package using direct connection arguments
```

## Reporting Bugs

    https://github.com/Advance-Technologies-Foundation/clio

- [Clio Command Reference](../../Commands.md#list-pages)
