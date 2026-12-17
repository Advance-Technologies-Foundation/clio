---
description: under HTTP credential passthrough the options name no site, so ISettingsRepository.GetEnvironment(options) answers with the default REGISTERED site and its stored credentials - a second client for the same call must be built from the container's EnvironmentSettings
applies-to:
  - clio/Command/EntitySchemaDesigner/EntitySchemaCaptionCultureResolver.cs
  - clio/Command/EntitySchemaDesigner/CaptionCultureResolver.cs
  - clio/Command/McpServer/Tools/ToolCommandResolver.cs
ticket: ENG-110362
date: 2026-12-16
---

**What is true** — Under `mcp-http` credential passthrough the site and the credentials arrive in the
`X-Integration-Credentials` header. `ToolCommandResolver` registers them as the container's `EnvironmentSettings`,
and the container's `IApplicationClient` uses them, but the command options stay empty.
`ISettingsRepository.GetEnvironment(options)` with no `Environment` and no `Uri` returns the active registered site.
`EntitySchemaCaptionCultureResolver` therefore takes the injected `EnvironmentSettings` when the options name no site.

**Why it is this way** — The repository only knows `appsettings.json`; passthrough settings are never written there.

**What breaks if you ignore it** — The command reads its data from the caller's site and one more value from another
site, signed in with the host's stored credentials, and nothing fails. Seen with two local fake sites: a schema
read for a `ru-RU` caller returned English titles, because the profile culture came from the registered default site.
On a host with no registered site the lookup throws and the caller gets the fallback. A unit test that substitutes
`ISettingsRepository` passes either way; assert which `EnvironmentSettings` the second client was built from.
