---
description: in file system mode a client schema body edited on disk is served at once, but its script URL does not change and the response has a one-year max-age, so a normal or hard reload shows the old body; only DevTools "Disable cache" or pkg-to-db shows the edit. A designer-service save (update-page, update-client-unit-schema) writes disk and DB and changes the URL
applies-to:
  - clio/tpl/workspace/AGENTS.md
ticket: ENG-111620
date: 2026-12-26
---

**What is true** — measured on Creatio 10.3.1447 (.NET, PostgreSQL) with clio 8.1.0.180 and Chrome, one
page plus one module it requires:

| Mode | Edit | Normal reload | Hard reload | "Disable cache" |
|---|---|---|---|---|
| DB | `update-page` / `update-client-unit-schema` | new | – | – |
| FSM | the same save; the schema folder on disk is written too | new | – | – |
| FSM | `.js` edited on disk | old | old | new |
| FSM | `.js` edited on disk, then `pkg-to-db` | new | – | – |
| FSM | caption in `resource.en-US.xml` edited on disk | – | – | old until `pkg-to-db` |

"–" was not measured, and neither was .NET Framework. `update-page` with `resources` also wrote the caption to
`Resources/<name>.ClientUnit/` on disk. Leaving the page and opening it again inside the application kept the old body in
both modes, although the `ChangedSchema` message reached the browser.

A disk edit does not change `SysSchema.Checksum` either, while the designer service returns the body from disk. A save
whose body comes from a read made before the disk edit therefore passes the checksum check and overwrites the edit. This
was read from the platform and clio code, not measured.

**Why it is this way** — in FSM the schema is served from `/configuration/<hash>/<name>.js` with
`max-age=31536000`. A disk edit raises no event, so the hash stays the same. A hard reload bypasses the
cache only for the requests of the initial load; the page scripts are requested later by RequireJS.

**What breaks if you ignore it** — the workspace template used to send every disk edit through
`pkg-to-db`. Shortening that to "just hard-reload" looks right and is wrong: the developer or agent sees
the old body, concludes that the edit failed, and goes back to a push or a restart.
