---
name: clio-settings-triage
description: Diagnose clio startup warnings and explain why environment-scoped tools are unavailable.
---

Follow the server's startup instructions. Use `get-tool-contract` to confirm the
`check-settings-health` contract, then call `clio-run` with
`{"command":"check-settings-health","args":{}}`. If the tool is unavailable, report that
the server could not provide a health report. Do not request credentials or file contents.

Compare `active-environment-key` with `resolved-active-environment-key`. If they differ,
flag the mismatch before suggesting any environment operation. Report `can-execute-env-tools`,
summarize the issue codes and distinguish completed repairs from outstanding issues.

Use [the decision guide](references/decisions.md) to recommend the next step.
Keep diagnosis read-only. Omit local paths, credentials and raw configuration from the answer.
