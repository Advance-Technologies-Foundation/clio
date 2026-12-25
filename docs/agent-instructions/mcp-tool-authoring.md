# Authoring a new MCP tool

How to add an MCP tool so that every fact about it has exactly ONE home. Design:
[ADR mcp-contract-single-source](../../spec/adr/adr-mcp-contract-single-source.md) (ENG-110437).
The workflow (command alignment, prompts, resources, tests) is in the `create-mcp-tool` skill; this
article is the "where does each fact go" part of it.

![Before / after](../img/mcp-contract-single-source/before-after.jpg)

## The rule

**The tool method declares; everything else projects.** A mechanical fact about a tool is written once,
as an attribute on its own method, and every reader (`McpToolFactsReader`, `_meta["clio/facts"]`, the
passthrough classification guard) derives it from there. Do not copy it anywhere else.

| Fact | Its one home | Never also in |
|---|---|---|
| Name | `const string ToolName` on the tool class | string literals in tests |
| Read-only / destructive hints | `[McpServerTool(ReadOnly, Destructive, ...)]` | — |
| Effect, environment rebuild, scope, connections | `[McpToolDeclaration]` | `Data/mcp-tool-facts.json` |
| Arguments that are files/folders on this machine | `[McpToolHostPathFact]`, one per argument | `mcp-tool-facts.json` |
| Arguments that only look like paths | `[McpToolNotHostPathFact(arg, why)]` | `mcp-tool-facts.json` |
| Argument values that narrow the facts (`action: list`, `dry-run`) | `[McpToolArgumentFact(arg, value)]`, one per value | `mcp-tool-facts.json` |
| Credential-passthrough posture | `[McpToolDeclaration(Passthrough = ...)]` | a `Classification` row in `PassthroughToolClassificationRegistry` |
| Execution location, lifetime, budget | `[McpToolExecution]` | — |
| Flows, examples, anti-patterns, per-field warnings | `ToolContractGetTool.Build*()` | — (authored prose stays curated) |

## Template

```csharp
[McpServerTool(Name = ToolName, ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
[Description("…")]
[McpToolDeclaration(
	Effect = McpToolEffect.Change,                          // Read | Change | Destroy
	RebuildsEnvironment = McpToolEnvironmentImpact.None,    // None | Rebuild
	Scope = McpToolScope.Environment,                       // Local | Environment | Machine
	Connections = McpToolConnections.None,                  // None | Read | Change
	Passthrough = McpToolPassthroughClassification.Routed)] // Routed | Guarded | NotEnvironmentSensitive | NotApplicable
[McpToolHostPathFact("source-path", Kind = McpHostPathKind.Folder, Access = McpHostPathAccess.Read)]
[McpToolNotHostPathFact("package-name", "a Creatio package name, not a path")]
[McpToolArgumentFact("dry-run", "true", Effect = McpToolEffect.Read)]   // Effect is required on every entry
[McpToolExecution(…)]
public MyResult Run(MyArgs args) { … }
```

`DownloadPackageTool` is the reference implementation.

## Checklist

1. Read every fact off what the command's CODE does, not off its name. A "get" that writes a file to
   disk has a host path with `Access = Write`.
2. Keep `ReadOnly` / `Destructive` on `[McpServerTool]` consistent with `Effect`.
3. Declare EVERY argument whose value is a file or folder on the machine running clio. A missed host
   path is a correctness and security defect, not a style issue: the host cannot resolve or sandbox it.
4. Choose `Passthrough` deliberately; the values and their meanings are the passthrough registry's own:
   `Routed` when every Creatio-reaching path goes through `IToolCommandResolver`; `Guarded` when the tool
   fails fast under authorized passthrough (`ICredentialPassthroughToolGuard`); `NotEnvironmentSensitive`
   when no Creatio credential is ever involved; `NotApplicable` for any other tool (already resolver-backed,
   or refusing passthrough up front). A `Routed` or `Guarded` tool still needs its per-path coverage:
   a `RequiredCoverage` entry and `Coverage` rows in `PassthroughToolClassificationRegistry` — the guard
   reads the declared posture and fails without them.
5. Give every `[McpToolArgumentFact]` its own `Effect`. An entry without one does not take the tool's
   effect: it reads back unspecified and `McpToolFactsCoverageTests` fails, as for a catalog entry. The
   other three fields take the tool's value when left out.
6. Do **not** add the tool to `Data/mcp-tool-facts.json`. That file is a migration shim for tools that
   have not moved to attributes yet; `McpToolFactsCoverageTests` fails on a catalog entry for a tool
   that declares in code.
7. Do **not** add a `Classification` row for the tool in `PassthroughToolClassificationRegistry`; the
   guard reads the attribute and fails on a row kept beside it.
8. Put the declaration on the `[McpServerTool(Name = ...)]` method itself, with an explicit name: the
   scanner keys declarations by that name, and `McpToolDeclarationTests` fails on a fact attribute
   without `[McpToolDeclaration]` or a declaration it would never read.
9. Write the curated contract (`ToolContractGetTool.Build*`) only for what a reflection cannot say:
   flows, examples, warnings. Do not restate effect, scope or host paths there.
10. Watch the tool-index byte budget (`ToolContractPayloadBudgetTests`). Pay it in your own tool's
   description; shortening a sibling tool's description to make room is a change to that tool and
   must be justified in the PR.
11. Add unit tests in `clio.tests/Command/McpServer` and E2E coverage in `clio.mcp.e2e` (mandatory,
   see `AGENTS.md`).

## Migrating an existing tool

Write the attributes on the method first and run `McpToolFactsCoverageTests` and
`PassthroughToolClassificationGuardTests` with the catalog entry and the registry row still present.
Both fail while a copy remains, and each failure says whether the copy AGREES with the declaration (the
move was exact) or shows both values. Then delete the catalog entry and the registry `Classification`
row in the SAME commit (keep the tool's `RequiredCoverage` and `Coverage` rows: they name tests, not the
posture). Migrate in small batches (one module per PR): the catalog and the tool files are edited by many
parallel PRs. When the last tool migrates, delete `mcp-tool-facts.json` in that PR.

![Pros and cons of the migration](../img/mcp-contract-single-source/pros-cons.jpg)
