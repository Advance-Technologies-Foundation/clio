---
description: SaveSchema succeeds with a warning in ErrorInfo.Message when a row is already bound in another package, and fails only for a row bound in another binding of the same package
applies-to:
  - clio/Command/PackageDataBindingWriter.cs
  - clio/Command/BindPrintableCommand.cs
ticket: ENG-109311
date: 2026-12-10
---

**What is true** - the binding save validates membership through `PackageValidator`:
- a row already bound in another binding of the **same** package fails the save (`RecordAlreadyLoaded`);
- a row bound in **another** package does not fail it: the response is `Success=true`, and the warning is in
  `ErrorInfo.Message`.
clio used to drop that message. `PackageDataBindingWriter` now reads it after the committed save and reports it as a
warning, never as a failure. `bind-printable` refuses before any save when the row is bound in another editable
package (ADR D6).

**Why it is this way** - two packages may legitimately carry the same row, for example a product package and a
customer package that overrides it, and the install order decides which values win.

**What breaks if you ignore it** - a caller that checks only `success` believes the row is now owned by its package.
The other package's binding stays, and on a target the two installs overwrite each other in install order. Nobody is
told, because the save succeeded.
