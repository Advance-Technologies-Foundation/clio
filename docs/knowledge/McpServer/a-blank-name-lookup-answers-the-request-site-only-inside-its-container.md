---
description: ISettingsRepository.GetEnvironment with no name answers the active REGISTERED site with its stored credentials; only the repository of a credential-passthrough request's own container answers the site of the request (AnswerUnnamedLookupsWith) - a service held by the host's container or the tool class itself still gets the wrong site
applies-to:
  - clio/Environment/ConfigurationOptions.cs
  - clio/Command/McpServer/Tools/ToolCommandResolver.cs
  - clio/Command/EntitySchemaDesigner/EntitySchemaCaptionCultureResolver.cs
  - clio/Command/EntitySchemaDesigner/CaptionCultureResolver.cs
ticket: ENG-93347
date: 2026-12-31
---

**What is true** — Under credential passthrough the site and the credentials arrive with the request (the
`X-Integration-Credentials` header over `mcp-http`, `_meta` over stdio), and the command options stay empty. `ToolCommandResolver` builds a container for
them and tells its settings repository to answer every lookup without a name with that site. The same call on the
host's repository, which a tool class gets by constructor injection, answers the active registered site.

**Why it is this way** — Services deep in a call (the caption culture of `create-page` is one) ask the repository for
"the environment" by a blank name, and nothing in the tool can see it. The host's repository serves callers without
credentials as well, so its default has to stay the active environment.

**What breaks if you ignore it** — The command reads its data from the caller's site and one more value from another
site, signed in with the host's stored credentials, and nothing fails. So resolve a service that looks up a site
through `IToolCommandResolver`, never inject it into the tool, and take the injected `EnvironmentSettings` where a
command builds a second client. A unit test that substitutes `ISettingsRepository` passes either way; use
`PassthroughHost`, which has a second site listening as the active environment.
