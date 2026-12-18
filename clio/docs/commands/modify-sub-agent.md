# modify-sub-agent

Change a **Workflows-mode Creatio.ai Sub-agent**: its caption, prompt, description, status, inputs
or outputs.

```sh
clio modify-sub-agent -e dev --code UsrAddressSplitter --caption "Postal address splitter"
clio modify-sub-agent -e dev --code UsrAddressSplitter --status Deactivated
clio modify-sub-agent -e dev --code SkillAddressSplitter --package-name Custom --prompt "..."
```

| Argument | Required | Meaning |
|---|---|---|
| `--code` | Yes | Code of an existing Workflows Sub-agent. |
| `--package-name` | No | Only for a Sub-agent in a read-only package (Creatio's or another vendor's): the writable package that receives its replacement. |
| `--caption` | No | New title in the culture given; at most 250 characters. |
| `--prompt` | No | New prompt; empty is refused. |
| `--description` | No | New description; empty is refused. |
| `--status` | No | `Active`, `InDevelopment` or `Deactivated`. |
| `--inputs` | No | JSON array: the complete new list of inputs. |
| `--outputs` | No | JSON array: the complete new list of outputs. |
| `--culture` | No | Culture the captions are written in: an active culture of the environment; default `en-US`. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

Pass at least one of the fields to change. `--prompt`, `--description`, `--inputs` and `--outputs`
replace the stored ones whole, so read the Sub-agent first with [`get-sub-agent`](get-sub-agent.md).

## How a change is saved

The designer's save replaces the whole Sub-agent: a field left out of it is cleared (a missing mode
silently turns the Sub-agent into a chat one, missing parameter lists remove every parameter). So the
command reads the stored Sub-agent, changes only what you pass and saves it whole; Where to use, the
LLM model, the JSON response schema and the captions of other cultures stay.

`--inputs` and `--outputs` are complete lists: a stored parameter you leave out is removed, `[]`
removes all, and an omitted option keeps them. A notice names every parameter a list removed. A listed
parameter is matched by name, ignoring case;
without `type` it keeps its stored type, including `Text`, which a new parameter cannot take. The stored
parameters and their types are read from the Sub-agent as the designer opens it, not from the
`CopilotIntentParameter` rows, which can still show an earlier save. A new
parameter needs a type from the [create-sub-agent](create-sub-agent.md#parameter-types) list, and a name
the Call Creatio.ai element uses is refused there too. A new parameter is captioned in every active
culture.

A Sub-agent that answers with a **JSON structure** (set on the Sub-agent page) has no outputs: every save
clears the outputs sent. `--outputs` with any output is therefore refused for it, and nothing is saved;
switch it to output parameters on the Sub-agent page first.

## Sub-agents in read-only packages

A Sub-agent in a read-only package (Creatio's or another vendor's), the *product Sub-agent* below, is changed as the Sub-agent page changes it: through a **replacement** in the
writable package `--package-name` names. An existing replacement in that package is updated in place.
Every process that calls the product Sub-agent then runs the replacement, and the save makes the
package depend on the package of the schema the replacement extends: the product package, or, when the
product Sub-agent already has a replacement in another package, that package. The command reads the
package's dependencies before and after the save, and `dependency` names the ones the save added (absent
when it added none or they could not be read, with a notice saying which). To return to the product
Sub-agent, delete the replacement, then remove the dependency (`remove-package-dependency`); while a
replacement in another package stays, deleting this one drops this change only, and the notice says so.
The replacement has the product Sub-agent's code, so delete it by its UId and package; the notice gives
the command:
`clio delete-schema <code> --remote --schema-uid <replacement uid> --package-name <package> -e <environment>`.

Reading a product Sub-agent through the designer writes one default rights row for a new UId each
time; this is platform behaviour, so every check of the request runs before that read. The checks that
need the stored parameters run after it: a listed parameter without `type`, a type only a stored
parameter may take (`Text`, or the UId of a type the page does not offer), and `outputs` for a Sub-agent
that answers with a JSON structure. Such a refusal of a product Sub-agent therefore leaves that rights
row behind. When that read does not open a
new replacement (it answers the UId of the product Sub-agent or of one of its replacements), nothing
is saved: saving another schema's UId under your package would move that schema.

A Sub-agent that also has a replacement in another package is reported with a notice, and that
replacement's callers are listed too: a process may run it rather than your change.

## Callers

When inputs or outputs change, the status changes or a replacement is saved, the answer lists every
process version whose Call Creatio.ai elements call the Sub-agent, in all packages: process, caption, package,
version, whether it is the active version and whether its package is writable. A process whose
metadata cannot be read, or whose element takes the Sub-agent from a parameter rather than a constant,
is listed too, and so is a process the scan could not read. When the scan itself fails, the answer
is still a success (the change is saved) and a notice says the callers are unknown, not none. Check
each caller with `describe-business-process` and re-sync the writable ones; a
deactivated Sub-agent sends its callers down their failure branch, and an In development one ends
`InactiveIntent` for a process that runs with the permissions of a user without `CanDevelopAISkills`.
Only Call Creatio.ai elements are scanned: a Freedom UI page or code (a script task, a user task, a
service) that calls the Sub-agent is not listed, and the notice says so. To see the callers before a
change, read the Sub-agent with [`get-sub-agent`](get-sub-agent.md) `--code`.

Whether inputs or outputs changed is judged against the Sub-agent as the designer opens it right before
the save, not against the `CopilotIntentParameter` rows, which can still show an earlier save.

The platform keeps no index of these calls, so the scan reads process metadata. What each process
calls is cached per environment under the clio cache folder (`sub-agent-callers`), keyed by the
process schema's checksum: the first scan reads every process, later ones only the processes changed
since.

A code of a Creatio.ai Agent is refused as an Agent; a system Creatio.ai skill or tool, which Creatio.ai
does not list as a Sub-agent, is refused as such.

The caption rule, the In development notice and the list check are those of
[`create-sub-agent`](create-sub-agent.md). The caption rule is checked only when the call sends `--caption` or
sets `--status` to `Active` or `In development`: another change does not create a clash, even where two listed
Sub-agents already share a caption.

A read of the Sub-agent tables (`CopilotIntent`) can be refused while another Sub-agent is being saved;
nothing is changed then, the refusal says so, and the call can be repeated a few seconds later.

Exit code 0 when the Sub-agent was changed; 1 otherwise. The connected user needs `CanManageSolution`. A user who may not read system settings (usually one who
is not a system administrator) cannot pass the package check, which reads the `Maintainer` system setting:
the command is refused with that cause before anything is saved.

MCP: `modify-sub-agent` (long tail: `clio-run`, contract from `get-tool-contract`).
