---
description: a null property of an MCP tool result is dropped from the JSON (WhenWritingNull); a null that is an answer needs JsonIgnoreCondition.Never on the property
applies-to:
  - clio/BindingsModule.cs
  - clio/Command/CreatePackageCommand.cs
ticket: ENG-111612
date: 2026-12-26
---

**What is true** — `BindingsModule.CreateMcpSerializerOptions` sets `DefaultIgnoreCondition = WhenWritingNull`, so
a tool result property that is null is missing from the JSON the agent reads. A property whose null means something
has to carry `[JsonIgnore(Condition = JsonIgnoreCondition.Never)]`.

**Why it is this way** — most null properties only say "not applicable", and dropping them keeps tool results small.

**What breaks if you ignore it** — the documented value never arrives and nothing fails. `create-package` promised
`package-created=null` for an unknown outcome, but the field was missing (GitHub #1731). A test that asserts on the
response object, or deserializes the JSON back into it, still passes: a missing property and an explicit null both
read as null. Assert on the raw JSON.
