# Custom components on mobile pages

Jira: ENG-110971.

- Problem: an agent can place a custom (`usr.*`) component on a mobile page that no module registers, or add one without
  asking the user. The app then shows nothing in its place, or the customer gets code nobody agreed to maintain.
- Outcome: clio reads the `module-manifest.json` files of the local workspace, lists the components they declare, checks
  mobile pages against them, and does not save a new custom component without the user's agreement.
- Contract: optional `workspace-path` in `validate-page`, `update-page`, `sync-pages` and `get-component-info`; optional
  `confirm-custom-components` in `update-page` and per page in `sync-pages`. The CLI commands have the same options.
- Refused, with nothing written: `custom-component-not-declared` (new type, manifests exist and none declares it),
  `custom-component-confirmation-required` (new type the caller did not list), a `workspace-path` that is no workspace.
- Warnings only: a type the page already has, no workspace, no usable manifest, a manifest that does not list its
  components, everything in `validate-page` and in a dry run.
- Manifest: version 1 with `module` and `viewElements` (`type`, `inputs`, `outputs`). Unknown fields are ignored, an absent
  field means "not known", another version is not used.
- Out of scope: web pages, handlers, requests and converters of a module, whether the module is published on the site.
- Proof: unit tests; MCP E2E without an environment for `validate-page` and `get-component-info`.
