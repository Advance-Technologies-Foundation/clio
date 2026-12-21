---
description: On an SMB share NtCreateFile with OBJECT_ATTRIBUTES.RootDirectory is not bound to the folder handle - the server resolves the path again and follows a junction swapped in, so a handle-relative delete must refuse a remote volume
applies-to:
  - clio/Common/WindowsConfinedFolderCleaner.cs
ticket: ENG-110364
date: 2026-12-16
---

**What is true** — `NtCreateFile` relative to a folder handle reaches the folder that was opened only on a local
volume. On an SMB share it reaches whatever the folder's old name leads to at that moment. The same holds for a
local path that arrives at a share through a mapped drive or a link. `WindowsConfinedFolderCleaner` therefore asks
the volume of the root handle (`FileFsDeviceInformation`, `FILE_REMOTE_DEVICE`) and refuses a remote one.

**Why it is this way** — the SMB2 CREATE request carries a file name relative to the share and no parent handle.
The client rebuilds the full path and the server resolves it from the start. `FILE_OPEN_REPARSE_POINT` protects
the last component only, so a junction higher up is followed.

**Not covered** — `UnixConfinedFolderCleaner` has no such check. The protocol is the same for an SMB mount on Linux
and macOS, so a folder swapped on the server, past the local mount, may redirect a delete there too. This follows
from the protocol and was not reproduced.

**What breaks if you ignore it** — a folder moved away and replaced by a junction after it was opened sends the
delete outside the output directory, and every call reports success.
`ConfinedFolderCleanerTests.EmptyAndRemove_ShouldRefuseAndDeleteNothing_WhenTheRootIsOnANetworkShare` does this
through `\\localhost\c$`: without the refusal the file behind the junction is gone. The price of the refusal is that
staging and retired page folders stay behind when the output directory is on a share.
