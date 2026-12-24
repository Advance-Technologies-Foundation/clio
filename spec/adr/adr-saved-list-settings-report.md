# ADR: report the owners whose saved list layout a page save leaves behind

Status: accepted for APD-21135. The platform behaviour behind it is in
[the knowledge record](../../docs/knowledge/Command/a-freedom-ui-list-keeps-saved-settings-per-owner-under-two-kinds-of-keys.md).

## Context

A Freedom UI user who sorts, resizes or picks a list's columns keeps a layout of their own, and it replaces the
page's columns for them. After `update-page` or `sync-pages` changes that list, they still see the old columns or
"Column not found". The save succeeds, so nobody learns about it. In a rehearsal on 20 Dec 2026 a fix that replaced
a list column did not reach the people with a saved layout, and the agent could only say that users "may" be
affected.

## Decision

**Report only.** After a save that landed, the answer names the affected owners. clio never resets or migrates a
layout: it is somebody else's data, and a reset also drops their sorting and widths. The product owner chose this
over an automatic reset on 20 Dec 2026.

**Contract.** One optional field on update-page and on each sync-pages page result, `saved-list-settings`:
- `broken`: owners whose saved column has no row attribute any more, so they see "Column not found";
- `replaced`: owners whose saved column was on the list before the save and is not after it, so they miss the change;
- `unchecked-owners`: owners whose saved settings clio could not read: everybody on a site that does not return
  `ObjectData`, otherwise the owner of a row whose data cannot be read;
- `note`: what this means and how a person gets the current list.

The field is absent when it would name nobody. A check that failed or covered only a part (no page before the
save, more than 2000 saved rows) says so: in `note` when somebody is named, otherwise as a warning that starts with
"Saved list settings for this page". The check never fails a save, and a dry run does not run it.

**`replaced` is separate from `broken`** because the two look different to a user. In the rehearsal the page still
declared the old column's row attribute, so the affected people saw no error at all; `broken` alone would have
named nobody.

**Both kinds of keys are read.** The browser saves a layout under the list's own key (`<Page>__<List>`, with a
suffix for a folder or a selection window) and still applies one that an earlier version saved under the page's key
(`Schema__<Page>`). The first version read only the page's key and named nobody on a current site; QA found it on
23 Dec 2026. The browser keeps other settings under `<Page>__` too, such as the filter panel's, so a row counts
only when its key names a list the page has.

**When in doubt, name nobody.** A column with its own path is not judged when the object's columns cannot be read,
or when its attribute is on another data source. A layout of a selection window is checked for `replaced` only: the
browser completes that page as the window opens, so the saved page does not tell what is broken there. A false name
sends the agent to a person who has no problem.

**Cost.** A page nobody saved a layout for costs one select, for all its keys together. Otherwise get-page runs once
before and once after the save; on a site that does not return `ObjectData` it runs at most once, after the save, to
match the keys with the page's lists. One check reads at most 2000 rows, and other settings under `<Page>__` count
toward them.

## Out of scope

- Which roles a user has. A layout under a list's key, the owner's or a role's, is shown instead of an older one
  under the page's key, on the page and in a selection window, so clio leaves the older one out when any role has one.
  A user outside that role still sees the older layout and is not named.
- On a site that does not return `ObjectData`, a row under the page's key can hold settings other than a list
  layout, so `unchecked-owners` can include somebody who never set up a list.

## Risk

The rules mirror browser code that has no contract. If a Creatio release changes how saved columns are applied, the
lists can be wrong while the save stays right. The live E2E
`PageSyncTool_Should_Name_The_Owner_Whose_Saved_Layout_The_Save_Left_Behind` saves a layout through the browser's
own endpoint, once under each kind of key, and fails if the select or the site's storage changes. It seeds the keys
and shapes itself, so it does not see the browser start to save another key or shape, or render one differently:
check that in a browser on a new Creatio version.
