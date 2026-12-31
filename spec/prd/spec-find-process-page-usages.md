# Find the processes and cases that open a page

Jira: ENG-94586 (analysis). Task T1 of its plan; the implementation has no ticket of its own yet.

- Problem: a Classic to Freedom UI migration replaces a page, but nothing tells which business processes and cases open
  the old one. The platform keeps no index of it, and a process keeps opening the Classic page after the migration.
- Outcome: a read-only CLI verb and a long-tail MCP tool, both `find-process-page-usages`. They find every process and
  case version with a step that opens a given page or works with a given object, with the facts a later change needs.
- Input: `page-names`, `object-names`, `element-types` (at least one), `active-only`, `continue-from`; the CLI also has
  `max-seconds`. `active-only` leaves out the versions that cannot start now, and the reply says so.
- To a file: the MCP tool `find-process-page-usages-to-file` takes the same input plus `output-file` and writes the whole
  reply there, for a list of a whole site.
- Output per version: kind, code, caption, UId, version, active flag, enabled, package, writable, and the steps: name, UId, type,
  container, page, page UI type, object, record type, whether a branch depends on the step's result. For the whole
  reply: `complete`, the unreadable schemas, `continue-from`, a `summary` in words and `notices`.
- Main rule: the reply never reads as "nothing uses this page" while the scan is incomplete, a schema is unreadable, or
  a page or object name is unknown. It speaks of the schemas the user can see: rows hidden by record rights on
  `SysSchema` cannot be detected, which the help and the tool description say.
- Also: `list-entity-client-schemas` returns `typeColumnUId` for each edit page, so a caller can recreate a page setting
  of a typed object.
- Out of scope: changing any process; pages opened by scripts, formulas, email templates and custom user tasks (named
  in a notice); the Activity steps (Perform task, Send email, Call), also named in a notice.
- Acceptance:
  - each of the five element types is found in a process, an event sub-process and a case stage;
  - a version the version list has no row for is `unknown`, never inactive;
  - a stopped scan continues without a repeat or a gap;
  - an unreadable schema is counted and named; an unknown page, object or element type is refused before the scan;
  - the callers that already share the metadata scan behave as before.
