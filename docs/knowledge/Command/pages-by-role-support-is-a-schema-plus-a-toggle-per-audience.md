---
description: how clio knows that an environment opens related pages by any user role; a feature row alone proves nothing, and AppFeature.State is only the default
applies-to:
  - clio/Command/RelatedPages/RelatedPageRoleSupportProbe.cs
  - clio/Command/RelatedPages/RelatedPageRoleResolver.cs
ticket: ENG-111606
date: 2026-12-26
---

**What is true** — an environment chooses the page of a record by any role only when both hold:

- `SysSchema` has the source code schema `RelatedPagesUserRoles`, the server class that reads the roles of the user;
- the feature `RelatedPagesByUserRole` is on for the audience of the role: `AdminUnitFeatureState` of "All employees",
  or of "All external users" for a role with `ConnectionType` 1. Without such a row the default of the feature decides. A state 0 of the role itself also counts as off: it wins over the
  default, and with `UseTopDownFeatureStateHierarchy` also over the audience; clio cannot see that setting.
  A state 0 of a parent role between the role and the audience is NOT checked: it matters only with that setting, and
  without it the refusal would be wrong.

`AppFeature.State` is that default. With the feature on for both audiences it still reads `false`;
`StateForCurrentUser` is the state of the connected user only. When `AppFeature.Source` is not `DbFeatureProvider`, the
state comes from the site configuration and is the same for everybody.

**Why it is this way** — `set-feature` creates a feature row for any code, so the row can exist on a version that never
reads it. The server evaluates the feature for each user, and both audiences are needed because an external user is not
in "All employees".

**What breaks if you ignore it** — clio stores a page for a role, reports success, and the users of the role keep getting
the page of all employees. If the schema is renamed, or the feature is removed after the rollout, clio refuses every
role other than the two standard ones: change the probe before that.
