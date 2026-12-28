---
description: pkg-to-file-system (2fs) overwrites schema resources edited on disk and removes schemas the database lacks, but skips a changed existing client or C# schema; running 2fs and then pkg-to-db therefore imports the old captions and loses new schemas unless the disk edits are restored in between
applies-to:
  - clio/tpl/workspace/AGENTS.md
  - clio/Command/LoadPackagesToFileSystemCommand.cs
ticket: ENG-111620
date: 2026-12-26
---

**What is true** — read from the platform source (trunk, December 2026), not measured on a stand. The
export behind `pkg-to-file-system` lets the database win over local changes on disk, with one exception:

| Item on disk | After `pkg-to-file-system` |
|---|---|
| Changed existing client or C# schema | kept as it is on disk |
| Schema resources (captions) edited on disk | overwritten from the database |
| Schema the database does not have, client and C# included | removed |

**Why it is this way** — the platform skips those two schema managers only when it marks a schema as
changed. The deletion pass and the resource pass have no such exception.

**What breaks if you ignore it** — "commit, `pkg-to-file-system`, `pkg-to-db`" looks safe, but the second
step reverts the edits and the third imports the reverted state. Review `git diff` after the export and
restore the committed edits before the import. The `.js` body surviving hides the loss.
