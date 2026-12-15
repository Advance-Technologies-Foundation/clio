# ADR: Sub-agent authoring through the designer service (ENG-110188)

**Spec**: [spec-eng-110188-sub-agent-authoring.md](../prd/spec-eng-110188-sub-agent-authoring.md)
**Status**: accepted (owner decisions 2026-12-15)

## D1 - The designer service, not DataService writes

All writes go through `CopilotIntentSchemaDesignerService` (`CreateNewSchema`, `GetSchema`, `SaveSchema`), registered
as `KnownRoute` 147-149, and the list check through `GetActiveApiCopilotIntentSchemas` (150). The service is core on
both runtimes, so no cliogate or CrtProcessBuilder change. Reads (packages, schemas, captions, cultures, parameters,
operations) use DataService `SelectQuery` through the shared `IDataServiceRowReader`.

## D2 - Validate first, then write

`CreateNewSchema` writes a default rights row at once and a product `GetSchema` writes one per call, so
`SubAgentDesigner` runs every check before the first designer call and refuses with the conflicting item named.

## D3 - Full replace on change

`SaveSchema` replaces the whole schema (a missing `mode` turns it into a chat Sub-agent, missing parameter lists
remove all parameters). A change therefore reads the stored DTO, overlays only the fields sent and saves it whole.
Parameters are matched by name, ignoring case; a stored parameter keeps its UId, captions and type (`Text` included)
unless a new type is sent.

## D4 - Product Sub-agents: replacement like the page

A Sub-agent whose package `IPackageEditabilityCheck` reports not writable is changed by saving the product DTO under
an explicit writable `package-name`, with the UId of an existing replacement there (an `ExtendParent = true` row) or
the new UId `GetSchema` answers. A `GetSchema` answer that is not a new UId (the product's own, or another
replacement's) is refused before the save: saving it under the target package would move that schema. The answer
reports the replacement, its package, and the dependency on the product package that the platform adds. Replacements in
other packages are named in a notice and their callers are listed too.

## D5 - Caption uniqueness across cultures

The platform saves a duplicate caption, after which every Call Creatio.ai element's Sub-agent list fails. clio reads
all Workflows Skill intents (Active/In development), their `SysLocalizableValue` captions, the active cultures
(`ICreatioCultureCatalog`) and the primary culture (`IPrimaryCultureReader`, shared with the data-binding localizer),
computes the caption each culture's user sees, and refuses a clash; after the save it reads the list
once and reports a break.

## D6 - Callers by a shared, cached metadata scan

`SysSchema.MetaData` cannot be filtered on the server, so `ProcessMetadataScan` (extracted from
`WebServiceDesigner.FindUsages`) pages process rows by `Id`. `SubAgentCallerFinder` lists process rows with their
`Checksum`, reuses a per-environment cache (`ClioRuntimePaths.CacheRoot/sub-agent-callers/<sha256(uri)>.json`) for
unchanged checksums, reads changed processes one by one, or runs the full paged scan when more than 20 changed. A
caller is a `ProcessSchemaUserTask` element of task `d5dd65c4-238a-4541-81b2-0445a1fb3f91` whose `IntentSchemaUId`
constant is the Sub-agent (product root or replacement); an element without a constant, or unreadable metadata, is
listed. Version and active flag come from `VwProcessLib`; writable from `IPackageEditabilityCheck`.

## D7 - In development without the operation: save with a notice

`CanDevelopAISkills` ships in no package and the save does not read it. A refusal would block everyone on a fresh
site, so the save proceeds and the answer carries the notice.

## D8 - The answer after a save is a success

Once `SaveSchema` returns, every later step (the element-list read, the develop-right check, the caller scan, the
read-back) turns a failure into a notice: a failed answer would make the agent repeat a save that happened, and on a
product Sub-agent each repeat writes another rights row. A failed caller scan says the callers are unknown, not none.
A save whose answer was lost (`ObjectRightsSupport.LeavesOutcomeUnknown`) is looked up on create; a stored Sub-agent
is a success with a notice, otherwise the outcome is reported as unknown, not refused.

The culture captions are written in must be an active `SysCulture`: the designer keeps a value in any culture name,
where no user sees it.

## D9 - A read goes through DataService, never the designer

`get-sub-agent` reads `SysSchema` (package, replacements), `CopilotIntent` by `Id` (caption, status, description,
prompt in effect), `CopilotIntentParameter` filtered by the Sub-agent, and `SysLocalizableValue` for a search in
every culture. The designer's `GetSchema` would give the same data in one call, but it writes a rights row for a
product Sub-agent every time, and a read is called far more often than a change. The virtual entities ignore a
`Code` filter and return no parameter rows without the Sub-agent filter, so the code is resolved to its `Id` through
`SysSchema` first, and the `CopilotIntent` row is still matched by `Id` in clio in case the filter is dropped too.
The code must pass the code rule before that read: the `SysSchema` read filters with "contains", and the platform
does not escape LIKE wildcards. The list has no prompt and no parameters: the parameter entity answers one Sub-agent
per read. The MCP tool cuts a list over `McpResultSize.InlineReplyBudgetBytes` with a notice; one Sub-agent is never
cut, since modify-sub-agent replaces its prompt whole. The DataService reads both the designer and the reader use live
in `SubAgentSchemaRows`, so the reader never depends on the designer class.

Rejected: a read in `modify-sub-agent` (a dry run) - it would still pass through `GetSchema`; and one tool per mode
(`list-sub-agents` + `get-sub-agent`) - one more line in the tool index, already at its byte budget.

## Consequences

- A change of a product Sub-agent still leaves one platform rights row per `GetSchema` (platform defect).
- The first caller scan on an environment reads every process (about 36 s / 56 MiB on the reference stand); later
  scans read only changed processes.
