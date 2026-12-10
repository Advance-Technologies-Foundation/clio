---
description: get-tool-contract lists an argument alias from the [McpArgumentAlias] mark on the record that binds it, at the scope it is bound at; a hand-written alias of the same spelling is replaced
applies-to:
  - clio/Command/McpServer/Tools/McpArgumentAliasAttribute.cs
  - clio/Command/McpServer/Tools/McpArgumentAliasCatalog.cs
  - clio/Command/McpServer/Tools/ToolContractGetTool.cs
  - clio/Command/McpServer/Tools/EntitySchemaTool.cs
date: 2026-12-10
---

**What is true** — a second spelling an MCP argument record binds (`data-value-type` for `type`, `is-required` for
`required`, `title` for `title-localizations`, `schema-name` for `page-schema-name`, ...) carries
`[McpArgumentAlias(canonical, status, message)]`. `TryResolveFullContract` merges the marks of the tool's records into
`aliases`, whatever wrote the rest of the contract. A top-level alias has the scope `parameter`; one inside an array of
objects has that array's scope, such as `columns[]`, `operations[]` or `operations[].update-operations[]`. A mark
replaces a hand-written alias with the same scope, canonical name and alias.

**Why it is this way** — the curated aliases covered top-level arguments only, and some said the opposite of the
binding: `title` on `create-entity-schema` was listed as rejected although the create path reads it as the en-US title.
A caller that had to know the column-item aliases copied them from clio's source, and that copy drifted with every
release.

**What breaks if you ignore it** — an alias property without a mark is read by the binding but missing from the
contract. `McpArgumentAliasContractTests` fails on any `*Alias` / `Legacy*` property or `Alias for ...` description
without a mark, on a mark whose canonical name its record does not bind, and on a contract that does not publish a
mark exactly. When the binding of an alias changes (a precedence, the actions it is read for), change the mark's
message with it.
