# update-toolkit

## Command Type

    Skill management commands

## Name

update-toolkit - Update the Creatio toolkit skill for all detected coding agents

## Description

update-toolkit refreshes the Creatio AI App Development Toolkit skill for every
detected coding agent, using each agent's native update mechanism. No Python
runtime is required.

Every detected agent is updated, **including Claude Code** (refreshed via
`claude plugin update`). Codex, Cursor, and Copilot are refreshed against the latest
source. Use `--target` to limit to one agent.

The default source is the public toolkit marketplace. Use `--repo` to override it
(marketplace git URL for claude/codex/copilot; local path or git URL for cursor).
For cursor a git URL is cached in a folder of the clio settings folder named after the
URL's last segment (`https://host/org/repo` and `https://host/org/repo.git` both use
`repo`). A URL is refused when that segment is empty, consists only of dots and spaces,
or ends with a dot, and when a folder of that name already exists there and is not a
git clone.
A toolkit source checkout, whose `.release-manifest.json` maps installed paths to layered
sources (`sources`), is assembled into the flat plugin layout for cursor first, as the
toolkit's own installer does. A manifest that clio refuses leaves the installed cursor
plugin unchanged.

update-toolkit is idempotent and reports a per-agent outcome. A detected agent whose
CLI is not on PATH is skipped with a warning and does not fail the command.

## Synopsis

```bash
clio update-toolkit [options]
```

## Options

```bash
--target                            Optional agent to limit to: claude | codex | cursor | copilot.
                                    When omitted, all detected agents are updated.

--repo                              Optional source override. Marketplace git URL for
                                    claude/codex/copilot; local path or git URL for cursor.
                                    Defaults to the public toolkit marketplace.
```

## Examples

```bash
# Update every detected agent
clio update-toolkit

# Update only Cursor from a local checkout
clio update-toolkit --target cursor --repo C:\Repos\creatio-ai-app-development-toolkit
```

> **Breaking change:** `--scope` and `--skill` have been removed. update-toolkit operates
> on the whole toolkit bundle across agents (use `--target` to narrow).

- [Clio Command Reference](../../Commands.md#update-toolkit)
