---
description: a section created over an existing object gets SysModule_<Object>, SysImage_SectionIcon_<Object> and SysDetail_<Object> data bindings named after the OBJECT, not the section code; only SysModuleEntity_<Code> and SysModuleInWorkplace_<Code> carry the code, so a lookup of SysModule_<Code> misses
applies-to:
  - clio/Command/ApplicationSectionLocalization.cs
  - clio/Command/SectionLocalizationPlanner.cs
  - clio/Command/ApplicationSectionUpdateCommand.cs
  - clio/Command/ApplicationSectionCreateCommand.cs
ticket: ENG-107381
date: 2026-12-04
---

**What is true** — measured on `workenu.workbuild.14_16252382_1128` on 2026-12-04. A section `UsrEng107381Reuse`
was created over the existing object `UsrEng107381Spk`. Its package then held `SysModuleEntity_UsrEng107381Reuse`
and `SysModuleInWorkplace_UsrEng107381Reuse`. The section's `SysModule`, icon and detail bindings were saved under
the object's name: a second `SysModule_UsrEng107381Spk`, `SysImage_SectionIcon_UsrEng107381Spk` and
`SysDetail_UsrEng107381Spk`, next to the ones of the object's own section. The template created only
`<Code>_ListPage` and `<Code>_MobileListPage`; the object's existing form page was reused.

**Why it is this way** — the platform's section template (`SectionCreator`) derives these binding names from the
entity schema name. clio does not choose them.

**What breaks if you ignore it**
- `update-app-section` refreshes the package snapshot of `SysModule_<SectionCode>`. For a reused-object section
  no binding has that name, so the refresh finds nothing. The live caption changes, but the package keeps the old
  one and the next install brings it back.
- Code that finds a section's package by `SysModule_<Code>` misses the same way. Use `SysModuleEntity_<Code>`,
  which every section has.
- Two sections over one object share binding names in one package.
