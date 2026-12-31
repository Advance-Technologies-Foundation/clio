# The save of a mobile page checks its custom components

Jira: ENG-110971. Status: proposed; written after the code, during the review of the PR.

**One place decides.** The check is in `PageUpdateCommand`, not in the MCP tools, so `update-page`, `sync-pages`, the CLI
and every other caller of the command share it. The checker is an optional constructor argument, but a page with custom
components is refused when it is missing: a wiring mistake must not open the check.

**Only new types are checked.** A type is new when it is in the body to write, but neither in the stored body nor in a
layer the page is built from. A page that already has a component can be saved without asking again. When the stored body
cannot be read, a save fails, and a dry run goes on, counts every type that no layer has as new and gives the reason in a warning.

**The user agrees, and `validate=false` does not change that.** A custom component is code the customer has to build and
maintain. `validate=false` skips the check against the manifests, never the confirmation; otherwise an agent that meets the
refusal has a way around the user. clio cannot verify who agreed: `confirm-custom-components` only makes the caller state
it, per page, and the refusal text tells the agent to ask.

**An absent manifest field means "not known".** The manifests are written by the build of a module, not by clio. A
manifest without `viewElements` cannot prove that a type does not exist, so an undeclared type is then a warning. The same
holds when a part of the workspace could not be read. A manifest of another version is left out.

**Paths come from the caller, so they are limited.** Network and device paths are refused before they are normalized. A
linked packages folder is read only when its target is a full local path without another link. Over `mcp-http` no
manifest is read, because the folders there belong to the server and not to the caller.

**An argument that cannot be bound is refused.** MCP binding drops unknown fields. A dropped `workspace-path` turns the
manifest check off without a word, so the three page tools name such a field and, in `sync-pages`, the level it belongs to.
This also refuses calls that so far passed with a stray field.

Rejected:
- the check in the MCP tools: the CLI and the other callers of the command stay open;
- a warning instead of a refusal for a new type: an agent reads it after the page is saved;
- a missing declaration as a refusal without any manifest: it would block every workspace that has none yet.

Accepted limit: clio does not know whether the module is published on the site, so a declared and confirmed component can
still show nothing in the app.
