# get-sub-agent

Read a **Workflows-mode Creatio.ai Sub-agent** by code, or list Sub-agents.

```sh
clio get-sub-agent -e dev --search address
clio get-sub-agent -e dev --code UsrAddressSplitter
clio get-sub-agent -e dev --package-name Custom --status Active
```

| Argument | Required | Meaning |
|---|---|---|
| `--code` | No | Code of a Workflows Sub-agent: prints it whole. Omit it to list. Not combined with the list filters. |
| `--search` | No | List only: text the code or a caption, in any culture, contains; case ignored. |
| `--package-name` | No | List only: Sub-agents in this package or replaced in it. |
| `--status` | No | List only: `Active`, `InDevelopment` or `Deactivated`. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

## One Sub-agent

With `--code` the answer holds the Sub-agent with the values in effect: code, UId, package, `writable`,
caption, status, mode, description, prompt, and inputs and outputs with type, caption and description.
A Sub-agent in a read-only package with a replacement shows the replacement's values (caption, status,
description, prompt, inputs, outputs) while `uid` and `package` stay the original Sub-agent's; it lists its replacements
(UId and package), and a notice says whose values are shown.

The answer also lists, in `callers`, every process version whose Call Creatio.ai elements call the
Sub-agent or one of its replacements, in all packages, as [`modify-sub-agent`](modify-sub-agent.md#callers)
lists them after a change: read it before changing inputs, outputs or the status, so the user can weigh the
change first. Freedom UI pages and code are not scanned. When the scan fails, `callers` is absent and a
notice says the callers are unknown, not none. The first scan on an environment reads every process; later
scans read only the processes changed since, from a local cache. The command waits for the scan to finish.
The MCP tool waits up to 60 seconds: past that, `callers` is absent with a notice, and the scan goes on in
the MCP server and fills the cache, so a later read is fast. One scan of an environment runs at a time; a
second one waits for it.

`writable: false` means the Sub-agent is in a read-only package (Creatio's or another vendor's):
[`modify-sub-agent`](modify-sub-agent.md) changes it through a replacement in a writable `--package-name`.
It also reads `false` for every Sub-agent and caller when the package check cannot run: a user who may
read Sub-agents but not the `Maintainer` system setting (usually one who is not a system administrator)
still gets them, with a notice.

`prompt`, `description`, `inputs` and `outputs` of `modify-sub-agent` replace the stored ones whole.
Read the Sub-agent first, then send the complete text or list with your change.

A code that is not a valid Sub-agent code (a letter, then letters, digits or `_`, at most 41 characters) is
refused before anything is read. A code that belongs to another kind of schema, to a Prompt agents (chat)
Sub-agent, to a Creatio.ai Agent or to a system Creatio.ai skill or tool is refused with what it is.

## List

Without `--code` the answer lists the Workflows Sub-agents, sorted by code: code, caption, status,
package, `writable`, description, inputs and outputs (name and type) and, for a replaced product
Sub-agent, the packages that replace it. The list has no prompt and no parameter captions or descriptions;
read one Sub-agent for those. The platform serves the parameters of one Sub-agent per read, so the list
reads them once per Sub-agent, for the first 50 listed only, and a notice says so: narrow a long list
with `search`, `package-name` or `status`. A Sub-agent whose parameters cannot be read is listed without
them, and a notice names it.
The MCP tool cuts a list longer than its inline reply budget (18,000 bytes) and says in a notice how many
Sub-agents were left out; narrow it with `search`, `package-name` or `status`. The CLI prints the whole list.

## Why it never calls the designer

The Sub-agent designer's read of a product Sub-agent writes a default rights row every time, so this
command reads through DataService only (`CopilotIntent`, `CopilotIntentParameter`, `SysSchema`,
`SysLocalizableValue`, and the process schemas for the callers) and writes nothing to the environment.

A read of `CopilotIntent` can be refused while another Sub-agent is being saved; the refusal says so,
and the call can be repeated a few seconds later.

Exit code 0 when the Sub-agent or the list was read; 1 otherwise.

MCP: `get-sub-agent` (long tail: `clio-run`, contract from `get-tool-contract`).
