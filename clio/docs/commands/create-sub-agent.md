# create-sub-agent

Create a **Workflows-mode Creatio.ai Sub-agent**: the kind a business process calls with the
Call Creatio.ai element. Prompt agents (chat) Sub-agents are out of scope.

```sh
clio create-sub-agent -e dev --package-name Custom --code UsrAddressSplitter --caption "Address splitter" \
  --prompt "Split [#FullAddress#] into zip code and city." \
  --description "Splits a postal address into its zip code and city." \
  --inputs '[{"name":"FullAddress","type":"MaxSizeText"}]' \
  --outputs '[{"name":"Zip","type":"LongText"},{"name":"City","type":"LongText"}]'
```

| Argument | Required | Meaning |
|---|---|---|
| `--package-name` | Yes | Existing writable package, e.g. `Custom`. A read-only package (Creatio's or another vendor's) is refused. |
| `--code` | Yes | Code with the environment's schema-name prefix (case-sensitive): a letter, then letters, digits or `_`, at most 41 characters. No schema may use it, in any package and of any type. |
| `--caption` | Yes | Title in the element's Sub-agent list. |
| `--prompt` | Yes | Instructions the model follows; an input is referenced as `[#Name#]`. |
| `--description` | Yes | What the Sub-agent does; the model reads it to decide when the Sub-agent applies. |
| `--status` | No | `Active` (default), `InDevelopment` or `Deactivated`. |
| `--inputs` | No | JSON array `[{name, type, caption?, description?}]`. |
| `--outputs` | No | JSON array of outputs, as inputs. |
| `--culture` | No | Culture of the captions sent: an active culture of the environment; default `en-US`. The caption and the parameter captions are written in every active culture. |
| `-e`, `--environment` | Standard environment selection | Registered environment; standard URI/login/OAuth options also apply. |

## Parameter types

Exactly the types the Sub-agent page offers: `Date`, `Time`, `DateTime`, `Guid`, `Boolean`,
`LongText` (text up to 500 characters), `MaxSizeText` (unlimited text), `Integer`, `Float2`, `Money`,
and `CompositeObjectList` (a collection, inputs only). The page's own names (`Text (500 characters)`,
`Unlimited length text`, `Text (500)`, `Unlimited text`, `Decimal`, `Currency`, `Unique identifier`,
`Collection`) and the type UIds are accepted too. A bare `Text` is refused as ambiguous. Parameter names follow the code rule and must be
distinct among all inputs and outputs, ignoring case. A name the Call Creatio.ai element already uses, ignoring
case, is refused: `ExecutionStatus`, `ExecutionStatusId`, `ErrorMessage`, `WarningMessage`, `ResponseText`,
`IntentSchemaUId`, `CopilotSessionId`, `CopilotRootSessionId` and the files slots `Files1`, `Files2`, ...; the
process tools cannot call a Sub-agent that has such a parameter.

## What is checked before anything is written

The designer's `CreateNewSchema` already writes the Sub-agent's default rights, and a failed save
leaves them behind, so every check runs first:

- the caption fits `SysSchema.Caption`, at most 250 characters: a longer one fails the save with a
  database error after the rights are written;
- the package exists and is writable (its maintainer is the `Maintainer` system setting and it was not
  installed from an archive);
- the code carries the prefix and no schema uses it: the platform refuses only a duplicate among
  Sub-agents, but two schemas of one name in a package break the package export;
- when the status is Active or In development, the caption differs (trimmed, ignoring case) from that
  of every other Active or In development Workflows Sub-agent in each active culture, as a user of that
  culture sees it (the default culture's caption when the culture has none, the code when there is
  none). The platform saves a duplicate caption, and then the element's Sub-agent list fails for every
  user.

## Captions

The caption, and the caption of each parameter, is written in every active culture of the environment,
the `--culture` one first. The platform checks a new Sub-agent's caption in the connected user's culture
only, so a caption in a single other culture is refused as not filled in; the next save copies a caption
into every culture anyway.

## After the save

- Nothing is compiled and the site does not restart: the Sub-agent can be called at once.
- A step after the save that fails (the list read, the rights check, the read-back) is a notice: the
  answer stays a success, because the Sub-agent is saved. When the platform's answer to the save
  itself is lost, the code is looked up: a stored Sub-agent is a success with a notice, and otherwise
  the outcome is reported as unknown rather than refused.
- The element's Sub-agent list is read once; a list that now fails is reported as a notice.
- `InDevelopment` is saved with a notice when the connected user lacks `CanDevelopAISkills`, or when the
  environment has no such operation: only users who have it can select an In development Sub-agent in the
  Call Creatio.ai element. A process that already calls it still runs it, unless the process runs with the
  permissions of a user without the operation: that call ends `InactiveIntent`.
- The Sub-agent is read back and returned: code, UId, package, caption, status, mode, inputs, outputs.

A read of the Sub-agent tables (`CopilotIntent`) can be refused while another Sub-agent is being saved;
the refusal says so, and the call can be repeated a few seconds later.

Exit code 0 when the Sub-agent was created; 1 otherwise. The connected user needs `CanManageSolution`. A user who may not read system settings (usually one who
is not a system administrator) cannot pass the code-prefix and package checks, which read the `SchemaNamePrefix` and `Maintainer` system settings:
the command is refused with that cause before anything is saved.

MCP: `create-sub-agent` (long tail: `clio-run`, contract from `get-tool-contract`).
Related: [`modify-sub-agent`](modify-sub-agent.md).
