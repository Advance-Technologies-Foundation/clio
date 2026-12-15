# Spec: create and change a Workflows-mode Creatio.ai Sub-agent (ENG-110188)

**Jira**: ENG-110188 AI Toolkit: create and configure a Creatio.ai Sub-agent
**ADR**: [adr-eng-110188-sub-agent-authoring.md](../adr/adr-eng-110188-sub-agent-authoring.md)
**Research**: bpms-tools-research PR #20, `sub-agent-authoring/` (owner decisions Q1-Q14, 2026-12-15)

## Problem

ENG-108506 lets an agent call an existing Workflows-mode Sub-agent from a process, but not create one: when none
fits, the user builds it by hand in the Creatio.ai sub-agents section. A Sub-agent is a `CopilotIntent` schema (type
`Skill`) edited through the core `CopilotIntentSchemaDesignerService`, the service the Sub-agent page uses.

## Requirements

- R1: `create-sub-agent` creates a Workflows-mode (`mode = API`) Sub-agent in an explicit writable package with code,
  caption, prompt, description, status (default Active) and typed inputs/outputs, through the designer service only.
- R2: `modify-sub-agent` changes a Sub-agent by code: `GetSchema`, merge of the fields sent, full `SaveSchema`; every
  member not sent (mode, LLM model, JSON response schema, captions of other cultures, stored parameter types) stays.
- R3: a product Sub-agent (package not writable) is changed through a replacement in an explicit writable
  `package-name`; an existing replacement there is updated in place. The answer names the replacement, its package
  and the dependency the save adds.
- R4: every check runs before the first designer call (`CreateNewSchema` and a product `GetSchema` write rights rows):
  package exists and is writable; code carries `SchemaNamePrefix` (case-sensitive) and no schema of any manager in any
  package uses it (case-insensitive); for Active/In development, the caption is unique among Active/In development
  Workflows Sub-agents in every active culture (visible caption with default-culture fallback, empty = code, trimmed,
  case-insensitive); parameter names unique; new parameters take the page's types (collection for inputs only, bare
  `Text` refused); prompt/description present on create and never emptied on change.
- R5: every refusal names the reason and the conflicting item.
- R6: In development is saved even without `CanDevelopAISkills`, with a notice that nobody can select or run it until
  an administrator adds the operation (also when the operation is absent from the site).
- R7: after an Active or In development save, the element's Sub-agent list (`GetActiveApiCopilotIntentSchemas`) is
  read once and a break is reported.
- R8: when inputs or outputs change, the Sub-agent is deactivated, or a replacement is saved, the answer lists every
  process version that calls it, in all packages, each with version, active flag and writable flag. The scan is a
  shared paged metadata scan (also used by `describe-web-service`) with a per-environment cache keyed by
  `SysSchema.Checksum`; an unreadable process is listed (fail closed).
- R9: the answer reads the Sub-agent back (code, UId, package, caption, status, mode, inputs, outputs) with a bounded
  retry, since `GetSchema` right after a save can fail on a fresh stand.
- R12: `get-sub-agent` reads one Workflows Sub-agent by code with the values in effect (package, writable, caption,
  status, description, prompt, inputs and outputs with type, caption and description, replacements), or lists them
  filtered by search (code or a caption in any culture), package and status. It reads through DataService only:
  `prompt`, `description`, `inputs` and `outputs` of `modify-sub-agent` replace the stored ones whole, and isolated
  agent runs spent 27 of 122 calls guessing that read with ESQ (2026-12-15).
- R10: no Prompt agents mode, no Agents, no delete, no feature toggle; design follows the GenAI toggles' defaults.
- R11: CLI help, Markdown docs, `Commands.md`, WikiAnchors, MCP long-tail tools with curated contracts, facts,
  capability map, unit and MCP e2e coverage; guidance in clio-knowledge (separate PR).

## Out of scope

Prompt agents (Chat) mode, Agent membership, Actions, delete, CrtProcessBuilder changes, non-default
`DisableSkillParametersUi`.
