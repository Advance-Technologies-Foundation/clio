# ADR: report the owners whose saved list layout a page save leaves behind

Status: accepted for APD-21135. The platform behaviour behind it is in
[the knowledge record](../../docs/knowledge/Command/a-freedom-ui-list-keeps-saved-settings-per-owner-under-the-page-key.md).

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
- `unchecked-owners`: owners with saved settings on a site that does not return `ObjectData`;
- `note`: what this means and how a person gets the current list.

The field is absent when it would name nobody. A check that failed or covered only a part (no page before the
save, more than 2000 saved rows) says so: in `note` when somebody is named, otherwise as a warning that starts with
"Saved list settings for this page". The check never fails a save, and a dry run does not run it.

**`replaced` is separate from `broken`** because the two look different to a user. In the rehearsal the page still
declared the old column's row attribute, so the affected people saw no error at all; `broken` alone would have
named nobody.

**When in doubt, name nobody.** A column with its own path is not judged when the object's columns cannot be read,
or when its attribute is on another data source. A false name sends the agent to a person who has no problem.

**Cost.** A page nobody saved settings for costs one select. Otherwise get-page runs once before and once after the
save. One check reads at most 2000 rows.

## Out of scope

Lookup pages (`Schema__<Template>__<Entity>`) and selection windows with a key of their own (`<Page>__<Grid>`) are
not read, so a save can leave a layout there behind without clio saying so. Finding them needs a search by key
prefix and a rule for which page each key belongs to; the rehearsal did not hit either.

## Risk

The rules mirror browser code that has no contract. If a Creatio release changes how saved columns are applied, the
lists can be wrong while the save stays right. The live E2E
`PageSyncTool_Should_Name_The_Owner_Whose_Saved_Layout_The_Save_Left_Behind` saves a layout through the browser's
own endpoint and fails if the stored shape or the select changes; it does not see a change in rendering.
