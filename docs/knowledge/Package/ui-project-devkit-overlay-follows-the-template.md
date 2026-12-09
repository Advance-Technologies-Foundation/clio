---
description: new-ui-project devkit 0.1001 overlay for Creatio 10.1+ must be regenerated whenever the ui-project template dependencies change
applies-to:
  - clio/tpl/ui-project-devkit-0.1001/
  - clio/tpl/ui-project/package.json
  - clio/tpl/ui-project-Empty/package.json
  - clio/tpl/ui-project/package-lock.json
  - clio/tpl/ui-project-Empty/package-lock.json
  - clio/Package/UiProjectCreator.cs
ticket: ENG-108488
date: 2026-12-08
---

**What is true** — `new-ui-project --version 10.1` (and later) copies the current template and then
overwrites its `package.json` and `package-lock.json` with `tpl/ui-project-devkit-0.1001/`. The overlay
is the template's own pair with `@creatio-devkit/common` and `@creatio/interface-designer` raised from
`^0.1000.3` to `^0.1001.0` (lockfile: those two plus `@creatio/base`). 8.3.4 and 10.0 keep the template
as it is.

**Why it is this way** — only the devkit 0.1001 line (built from the Creatio 10.1 branch) ships
`REMOTE_COMPONENT_STYLING_AI_GUIDE.md` and `DESIGN_TOKENS_AI_GUIDE.md`; the 0.1000.x line is built from
the 10.0 branch and never got them. A `0.x` caret range never crosses a minor, so `^0.1000.3` cannot
reach 0.1001.0. Whether 8.3.4 should stay on the 0.1000 line is the devkit team's call, so the 10.1+
set is an overlay instead of a template change.

To regenerate the overlay after a template dependency change: copy the template's `package.json` and
`package-lock.json` to a scratch folder, replace `<%projectName%>` with a valid npm name, raise the two
ranges, add an `.npmrc` with `registry`, `@creatio:registry` and `@creatio-devkit:registry` all set to
`https://registry.npmjs.org/`, run `npm install --package-lock-only --ignore-scripts`, and put the
placeholder back. Without that `.npmrc` a machine whose npm points the `@creatio` scope at the internal
Nexus fails with 403, or writes Nexus URLs into `resolved`.

**What breaks if you ignore it** — a dependency bump in `tpl/ui-project*/package.json`, or a
lockfile-only change in `tpl/ui-project*/package-lock.json` (for example `npm audit fix`), that skips the
overlay leaves every Creatio 10.1+ project on the old Angular/webpack set with no error at scaffold
time. `UiProjectCreatorIntegrationTests.Devkit1001Overlay_ShouldDifferFromCurrentTemplateOnlyInSdkPackages`
fails on such drift: it compares both files whole, every `packages` entry of the lockfile included, and
allows a difference only in `@creatio-devkit/common`, `@creatio/interface-designer` and `@creatio/base`.
