---
description: a tool that refuses a missing environment-name before resolving is unreachable for a call that brings its own credentials, because ToolCommandResolver rejects an explicit environment argument in that mode - ask IsTargetSiteMissing instead of string.IsNullOrWhiteSpace, in the tool and in the service behind it
applies-to:
  - clio/Command/McpServer/Tools/BaseTool.cs
  - clio/Command/McpServer/Tools/ToolCommandResolver.cs
  - clio/Command/McpServer/Tools/CredentialPassthroughToolGuard.cs
  - clio/Command/McpServer/Tools/TargetEnvironmentResolver.cs
ticket: ENG-93347
date: 2026-12-31
---

**What is true** — under credential passthrough the target environment arrives with the call, in its `_meta`
(`CallCredentials`), and
`ToolCommandResolver.Resolve` **throws** when the call also
carries an explicit `uri`/`login`/`password`/`client-id`/`client-secret`/`environment` argument
(`HasExplicitCredentialArgs`). So under passthrough a caller cannot supply `environment-name` at
all. A tool that needs an environment asks `IsTargetSiteMissing(args.EnvironmentName)`, which is false
for such a request, and passes `ICredentialPassthroughToolGuard` to `BaseTool`; without the guard it
keeps refusing. A service that takes a name and builds its own client asks `ITargetEnvironmentResolver`,
because a second name check behind the tool refuses the call just the same.

**Why it is this way** — silently ignoring a named environment would let a caller believe it took
effect, so the resolver refuses the mixed input instead. The refusal is correct; the ungated
pre-check in front of it is not.

**What breaks if you ignore it** — the tool becomes unreachable in passthrough mode and fails with
`environment-name is required and cannot be empty`, which reads as a caller mistake rather than a
tool defect: the caller did supply the environment, through the only channel that mode accepts. No
unit test on the default path catches it, because a call without credentials of its own keeps honouring the
argument. `PassthroughSiteReachTests` calls every tool both ways and catches it.
