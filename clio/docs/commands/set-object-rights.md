# set-object-rights

## Command Type

Object rights

## Name

set-object-rights - grant or revoke object operation permissions (read/create/edit/delete) for one role on one object, move or remove that role's row, or turn an object's operation permissions on or off

## Description

Grants (or, with `--revoke`, revokes) **object operation permissions** for one role on **one object** — the
`SysEntitySchemaOperationRight` / "Object permissions" layer that decides who may read/create/edit/delete ANY
record of an entity — or turns the object's "Use operation permissions" switch on or off. It works like the Object
permissions designer, one object per call, and for **any** role. It is the object-level analog of `set-record-rights`
(which is per-record).

A grant or revoke names the role in `--grantee` and the operations in `--operations`: nothing is granted by default.
A call that only turns the switch names neither. The switch and the rows change separately: a revoke never turns the
switch off, and turning it off keeps every row.

The rows of an object are a **priority list**: position 0 is the highest, and a user who is in several roles gets
the operations of the highest matching row — decided per row, so a row with no operations denies them. The command
follows that model:

- A new row goes at the lowest priority (one past the highest position), as in the designer. The result names the
  rows above the grantee's row: for a user who is also in one of those roles, that row decides first.
- A revoke clears the named operations on the role's row and **keeps the row**. For a user whose highest matching row
  it is, the cleared operations are then denied; removing the row would let a lower row decide instead. A grant or
  revoke never removes or moves a row.
- A role's row is **moved or removed only by a call of its own**, with `--grantee` and exactly one of `--position`,
  `--above` or `--remove-row` (no `--operations`, `--revoke` or switch flag). A row placed below
  `All employees` is shadowed for every internal user, so a grant to a narrower internal role takes effect only once
  its row is moved above `All employees` (`--above <All employees id>`). The result of such a grant says so when the
  `All employees` row above it grants every operation the grant names.
- `--exclusive` with a grant makes the named operations the grantee's alone in one call: its row goes to position 0
  and every other row has them cleared, kept as a deny, so only the grantee's members get them (apart from holders of
  the "…any data" system operations). With `--enable-operation-permissions` on an object that does not use operation
  permissions, the `All employees` row the enable keeps or adds loses only the named operations.
- A removal lets the role's members fall through to the next matching row, which can **widen** their access — unlike
  a revoke, which keeps the row as a deny. Like the designer, the rows left keep their relative order and are
  renumbered `0..n-1`.
- The preview and the result of a move or a removal list the rows before and after and every role whose operations
  change, for a member who is in no other role with a row: an internal role is decided by the higher of its own row
  and `All employees`, an external (portal) role by the higher of its own row and `All external users`. External
  roles are named as such, and any operation they lose (a narrowing, or the lost part of a change both ways) is stated as a revoke of external access. While operation
  permissions are OFF, a move or a removal changes nobody's access until they are turned on.

Every change that alters who can reach the object must be **named** in the arguments, or the call is refused and
nothing is written:

- A grant on an object that does not use operation permissions yet would turn them **ON** — after which its rows
  decide who can reach it. That needs `--enable-operation-permissions`. The same save keeps the `All employees` row
  the service shows for an object with no stored rows; when the object has stored rows but none for `All employees`,
  it adds one with read/create/edit/delete below them. Rows above it still decide first for their members.
- `--enable-operation-permissions` alone — with no `--grantee` and no `--operations` — turns operation permissions
  **ON** with the stored rows as they are, under the same `All employees` rule. It is refused when no row would grant
  any operation (every internal user would be cut off): grant the operations in the same call instead — for internal
  users to `All employees`, whose row decides before a new row of any other role.
- `--disable-operation-permissions` is a call of its own — no `--grantee`, `--operations` or `--revoke` — that turns
  operation permissions **OFF** and keeps every row exactly as it is, operations included, as the designer's switch
  does: the object becomes available to ALL internal users, external users have no access while it is off, and the
  rows apply again when the switch is turned back on.
- A revoke never turns operation permissions off. A revoke that would leave the object with no row granting any
  operation is refused; to turn the switch off instead, make the disable call.
- A removal that would leave an object using operation permissions with no row granting any operation is refused.

To cover an object's lookups, read them first with `get-object-rights --include-connected`, decide per object,
and run one `set-object-rights` per object. The listing leaves out security and system objects (`SysAdmin*`,
`SysSettings*`, …); a call that names one of them is applied like any other, and the object's name is in the
arguments the MCP host shows.

It is a read-modify-write over the native `RightManagementService`: the object is read, the change is planned,
the rows the plan changes or adds are saved (every other row is sent exactly as it was read), and the object is read
back and compared with the plan, row by row. A move or a removal saves the whole row list in its new order — the
service replaces the stored list, so a row left out is deleted — and any difference in the read-back fails the call.
It does **not** change column or record permissions.

**Package binding.** After every successful call — a re-run that changes no row included — the object's stored rows
are bound to a package, so they install with it on another site: the binding
`SysEntitySchemaOperationRight_<object code>` holds exactly the rows stored for the object, in priority order, keyed
on `Id`, with every other column — the object, the role, the operations and the position — force-updated on install. A row removed with `--remove-row` leaves the
binding; an object with no stored rows has its binding removed. `--package` names the package; without it, the
package of the object's base schema is used, and when that package is locked (a product object such as `Contact`)
the `CurrentPackageId` package is used instead; no other layer of the schema is tried. A product object's binding
carries every row stored for that object on this site, so check what it holds before shipping it. A named package
that does not exist or is locked, or a locked `CurrentPackageId` package in the fallback, is refused before any
write, naming a package to use (the `CurrentPackageId` package when it is editable). A package other than the one
that already holds the object's `SysEntitySchemaOperationRight_<code>` binding is refused before any write too,
naming that package. Rows bound by hand under another name are reported, and no second binding is written. The "Use operation
permissions" switch is part of the object's schema and travels with it; the result says whether the schema is in
the binding's package. Package install adds and updates rows but never deletes them, so a site that already
installed a removed row keeps it; and a row names its role by id, so it applies only where that role exists with
the same id. In file system development mode the binding reaches the
database only; `pkg-to-file-system` writes it into the package folder.

**A role that no package carries.** Creatio refuses the binding while a role that the rows name is in no package of
the site, so a role created on this site is bound first: create it with `manage-role --action create --package <app>`,
which binds it in the same call. A call that adds a row for a role the object has no row for checks that role before
its first write and refuses, writing nothing, when no package carries it: a functional role is bound first, and an
organizational role or a user, which no package carries, is replaced by a functional role. A row the object already
holds is left to the binding, so a move, a revoke or the removal of such a row is never blocked by it. When the check cannot be read the call goes on with a warning. `--preview` and the refusal name each such role with its id and `SysAdminUnitTypeValue`;
the error of a binding that fails after the write names it too:

- A functional role (6): bind it with `create-data-binding-db` on `SysAdminUnit`, naming `Id`, `Name`,
  `SysAdminUnitTypeValue`, `ParentRole`, `ConnectionType` and `Active` (the message gives the rows; an unbound
  functional parent comes first), then make the rights call. Only named columns ship, so a role bound by its name alone
  arrives without its type and parent. A row is matched by `Name` before `Id`, and users are in the same table: check
  the match first with the MCP tool's `resolve-only`.
- An organizational role (0 to 3), or a functional one under it: do not rely on a package for it. An install adds a role before it sets its parent,
  and the target's database can refuse an organizational role without one. Give the rights instead to a functional role
  under All employees, All external users or another such functional role (`manage-role --package` creates the app's
  roles).
- A user (4, 5, 7): never bind it. Give the rights instead to such a functional role.

Rights that need not travel are set by hand (Object permissions in Creatio): on the other site once they are saved here,
and on this site too when the call was refused, since this command always saves them to a package.

The roles every site has (`All employees`, `All external users`, `System administrators`) and a role that another
package carries need nothing. A role that a package installed is removed when that package is uninstalled.

**The MCP answer.** `success` is `false` when any part failed. Three more fields say which part was done:

- `site-change`: `none` (this call changed nothing on the site; after an exact repeat the rights are in place all the
  same), `applied` (the change is in place and was read back), `unknown` (the call got as far as its write step and the
  result is not established: treat it as possibly changed).
- `package-binding`: `bound` (the package holds the object's rows), `removed` (the object has no rows any more and its
  binding was removed), `nothing-to-bind` (the object has no rows and no binding), `left-to-existing` (a binding made by
  hand, under another name, holds rows of this object; this call neither updated it nor wrote a second one, so the
  package may ship the previous rights until that binding is updated or removed), `failed` (the rows are not in the
  package, or it holds the previous ones), `not-attempted` (a refusal, a preview or a failure on the site), `unknown`
  (the call still runs, or the site gave no verdict on the binding write: the rows may or may not be in the package).
- `unbound-roles`: the roles that no package carries, each with `id`, `name`, `type` and `kind` (`functional`,
  `organizational` or `user`), a parent before its children. An empty list means that none is missing. The field is
  absent when that is not known: it was not checked, or the bindings could not be read. When some role or parent could
  not be read, the list holds the roles found and the error or output says that the check was incomplete.

`success: false` with `site-change: applied` and `package-binding: failed` means that the rights work on this site and
do not travel with the app. A repeat that fails the same way answers `none` with `failed`. A call refused for a role in
no package answers `none` with `not-attempted` and names the roles in `unbound-roles`.

**Destructive.** In a non-interactive run it refuses to apply unless `--confirm` is passed; in an interactive run
it shows the planned change and asks for a `y/n` confirmation. `--preview` writes nothing and shows the planned
change. On MCP the call applies the change: the host's approval of the call is the confirmation, and the
arguments name the operations and every access-changing transition, so the approval shows everything the call can do.

The object is named by its **code** (entity schema name: letters, digits, `_`; trimmed), which the approval shows.
A title is refused, naming the code it belongs to — `'Creatio functionality' is not an object code: it is the title
of Feature` — as `run-process` refuses a process caption: a title is not unique, and the same word can be one
object's code and another object's title. The code always wins. The output shows the object's title next to its
code — `'Creatio functionality' (Feature)` — so the developer sees which object the code names.

## Synopsis

```bash
clio set-object-rights --entity-schema-name <EntitySchemaName> --grantee <SysAdminUnitId> --operations <read,create,edit,delete> [--revoke | --exclusive] [--enable-operation-permissions] [--package <name>] [--confirm | --preview] -e <environment>
clio set-object-rights --entity-schema-name <EntitySchemaName> --grantee <SysAdminUnitId> (--position <n> | --above <SysAdminUnitId> | --remove-row) [--package <name>] [--confirm | --preview] -e <environment>
clio set-object-rights --entity-schema-name <EntitySchemaName> (--enable-operation-permissions | --disable-operation-permissions) [--package <name>] [--confirm | --preview] -e <environment>
```

## Options

```bash
--entity-schema-name NAME
The one object whose operation permissions are changed, by its code (entity schema name). A title is refused,
naming the code it belongs to. Required.

--grantee GUID
SysAdminUnit id (role or user) to grant/revoke. Names are not unique — pass the id. It must exist. Required for a
grant or revoke; not given when the call only turns operation permissions on or off.

--operations LIST
Comma-separated operations to grant or revoke: read,create,edit,delete. Required for a grant or revoke: no operation
is granted by default. A value that names no operation ("", ",") is refused.

--revoke
Revoke the operations named in --operations instead of granting them. The role's row is kept, with those operations
cleared, as a deny: a revoke never removes the row (--remove-row does).

--exclusive
With a grant: make the named operations the grantee's ALONE. Its row moves to position 0 and every other row,
`All employees` included, has those operations cleared (kept as a deny). Its row then decides every operation for
its members: they get exactly that row's operations. The rows are
renumbered `0..n-1` and the preview lists them before and after and every role whose operations change. Not valid
with --revoke, a row move or --disable-operation-permissions.

--position N
Move the grantee's row to this position, 0 the highest priority. A position past the last row is refused, naming
the valid range. A call of its own, with --grantee.

--above GUID
Move the grantee's row directly above the row of this role (SysAdminUnit id). That role must have exactly one row
on the object. A call of its own, with --grantee.

--remove-row
Remove the grantee's row. Its members are then decided by the next matching row; the result names that row and the
operations it gives. A call of its own, with --grantee.

--enable-operation-permissions
Turn the object's operation permissions ON. With --grantee and --operations it lets the grant turn them on; without
it, a grant on an object that does not use operation permissions is refused (exit 1) and the refusal names the rows
that would start to decide. Alone it turns them on with the stored rows as they are. The switch is also stored in the
object's schema layer in the package the rows are bound to (it must hold that schema and be unlocked, else the call
is refused before any write), and the configuration is published, which can take minutes; no compile or restart is
needed beyond that. The call succeeds only once `get-object-rights` reads the switch back and the object runs with it.
Not valid with --revoke.

--disable-operation-permissions
Turn the object's operation permissions OFF, keeping every row as it is, operations included: the object becomes
available to ALL internal users, and the rows apply again if operation permissions are turned back on. Stored in the
schema like --enable-operation-permissions. A call of its own: not valid with --grantee, --operations, --revoke or --enable-operation-permissions.

--package NAME
Package the object's operation permission rows are bound to. Default: the package of the object's base schema, or
the `CurrentPackageId` package when that one is locked. Must exist and be editable; otherwise the call is refused before any write and names a package to use.

--confirm
Confirm the destructive change without a prompt. Required in non-interactive runs. Not valid with --preview.

--preview
Write nothing: show the planned change — which rows start or keep deciding, where the grantee's row sits, what
turns on or off; for a move or a removal, the rows before and after and every role whose access changes — or why
the call would be refused (exit 1).

-e, --environment NAME
Registered environment to change.
```

## Examples

Show what a grant would change, without writing anything:

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --operations read --preview -e production
```

Grant a role read/create/edit on an object that already uses operation permissions:

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --operations read,create,edit --confirm -e production
```

Grant read on an object that does not use operation permissions yet (turns them on, keeps All employees):

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --operations read --enable-operation-permissions --confirm -e production
```

Make an object readable and editable by one role only (an enabling grant alone keeps `All employees` with every
operation above the role's row, so it restricts nothing):

```bash
clio set-object-rights --entity-schema-name UsrHrDocument --grantee <role-id> --operations read,create,edit,delete --enable-operation-permissions --exclusive --preview -e production
clio set-object-rights --entity-schema-name UsrHrDocument --grantee <role-id> --operations read,create,edit,delete --enable-operation-permissions --exclusive --confirm -e production
clio get-object-rights --entity-schema-name UsrHrDocument -e production
```

Cover an object's lookups: list them, then grant read on each approved lookup in its own call:

```bash
clio get-object-rights --entity-schema-name UsrOrder --include-connected -e production
clio set-object-rights --entity-schema-name UsrOrderStatus --grantee <role-id> --operations read --enable-operation-permissions --confirm -e production
```

Revoke delete from a role (its row stays, now without delete):

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --operations delete --revoke --confirm -e production
```

Preview moving a role's row above All employees, so it decides first for the role's members:

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --above a29a3ba5-4b0d-de11-9a51-005056c00008 --preview -e production
```

Move a role's row to the highest priority:

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --position 0 --confirm -e production
```

Remove a role's row (its members fall through to the next matching row):

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --remove-row --confirm -e production
```

Grant and bind the rows to a package other than the object's own:

```bash
clio set-object-rights --entity-schema-name UsrOrder --grantee <role-id> --operations read --package UsrOrderRights --confirm -e production
```

Turn an object's operation permissions off — available to all internal users — keeping every row as it is:

```bash
clio set-object-rights --entity-schema-name UsrOrder --disable-operation-permissions --confirm -e production
```

Turn them back on with the rows as they are:

```bash
clio set-object-rights --entity-schema-name UsrOrder --enable-operation-permissions --confirm -e production
```

## Notes

- Right after the confirmation (never across the prompt) a write takes the object's write lease (keyed by the
  environment's resolved URL and the object's code), shared with `set-default-record-rights` and `set-column-rights`; a second write of the same object while
  one runs is refused, and nothing is changed. A preview takes none. If no lock folder can be used (the user's data
  folder, then the temp folder), the write goes on without the lease and warns: the read under it still guards.
- Under the lease the object is read again: if any of its three switches (column, operation, record permissions), its
  schema UId or an operation row changed since the plan read it, nothing is saved; otherwise the save goes out from that fresh
  read.
- The plan goes by the switches the object **runs** with. The rights service can list another value; the preview, the
  result and a refusal then name both. So a grant on an object that is listed ON but runs OFF needs
  `--enable-operation-permissions`. A save sends the running values for every switch the call does not turn. They are read
  for the plan and again right before the save: if they cannot be read, or one changed in between, nothing is saved.
  After the save they are read once more: if the object does not run with operation permissions as planned, the call
  fails; another switch that differs may have been changed by another client or by a publish of the object, and the
  command warns about it after its own result.
- Backed by `RightManagementService.svc/GetAdministratedObject` + `SaveAdministratedObject` (a
  read-modify-write). The untouched record, column and entity-operation collections are sent as null.
- The output and the exit code come from the planned change and the read-back, compared row by row (grantee,
  position, operations). If the object read back does not show a row this call writes — the grantee's row, or the
  `All employees` row an enable stores — where it was planned, or the switch is not as planned, the call fails
  (exit 1). After a grant, a revoke or a switch change, a row of another role that differs from the plan, or that the
  plan did not write, is reported as a warning; after a move or a removal, which saves the whole row list, any row
  that differs fails the call. If the read-back itself fails, the call fails too (exit 1): the change is reported as saved but NOT
  verified, with a request to check the object with `get-object-rights` before retrying.
- A save that reports an error — a timeout, for example — may still have been committed, so the object is read back:
  when it shows the planned change, the call succeeds with a warning; otherwise it fails and shows the object as read.
  A save that got no usable answer — it did not answer in time, the connection broke after the request went out, or
  an empty body or an error page came back, which a gateway can send after the service received the request — may
  even land after that read-back, so its failure says the change may still be applied: re-read the object with
  `get-object-rights` before retrying or reporting a failure.
- The save is sent exactly once, whatever the retry settings, like the other clio writes: a transport retry of a
  save the server already committed could add a new row a second time (it is sent without an id). The read-back
  after a failed save is one attempt too.
- On MCP the worker is killed at its budget (120 s by default), so every request gets one attempt of at most 25 s,
  all requests share a 100 s limit (a request gets at most what is left of it), and the save is sent only while
  50 s are left for it and the read-back. Otherwise the call fails before the save (exit 1) and nothing is changed:
  re-run it. A save that gets no answer is thus still read back and reported before the worker is killed.
- Exit code 1: invalid input (a name that is an object's title rather than its code — the refusal names the code — or
  that is neither, a grantee that is not a GUID, a missing
  `--operations` on a grant or revoke, an unknown operation, an `--operations` value that names no operation,
  `--preview` with `--confirm`, `--enable-operation-permissions` with `--revoke`,
  `--disable-operation-permissions` with `--grantee`, `--operations`, `--revoke` or `--enable-operation-permissions`,
  a call that names no change at all, more than one of `--position`, `--above` and `--remove-row`, one of
  them with `--operations`, `--revoke` or a switch flag, a negative `--position`, an `--above` that is
  not a GUID or names the grantee); a missing `--confirm` in a non-interactive run; an object that is not found or
  cannot be read; a title lookup that fails (when the name is a code no object has, the error says that too); a grantee that does not exist in `SysAdminUnit`; a refused plan (among them a move or a removal
  for a grantee with no row, a move above a role with no row or several, a position past the last row, a removal
  that would leave no granting row); a binding package that does not exist, is locked or cannot be read; rights that
  were saved but could not be bound (the error names the roles to bind first, or the call to repeat: it changes no row and binds them); external roles among the rows that cannot be looked up; a failed save whose
  read-back does not show the plan; a successful save whose read-back fails; a read-back that does not show a row
  this call writes, or the planned switch, or — after a move or a removal — any row that differs from the plan.
- A re-run that changes nothing says which row already is in the requested state, or that the grantee has no row to
  revoke from, or that the switch already is where the call puts it (exit 0): a retry after a timeout is safe. A
  disable on an object that is already off says that the object is available to all internal users.
- A disable of an administered object with no stored rows writes no row. The object read back — now off — shows the
  `All employees` row the service synthesizes for an object with no stored rows; the read-back does not count it as a
  difference.
- When the grantee is `All employees` and the object has no row for it, the new row gets exactly the operations the
  call names: an enable then adds no second `All employees` row with every operation.
- A grantee with more than one row on the object is refused: which of them decides depends on the other rows, so
  the command changes none of them. Remove the duplicates in the Object permissions designer, then re-run. The same
  holds for a move or a removal of such a grantee's row.
- A move that leaves the rows in the same order changes nothing and exits 0, even when the stored positions have
  gaps. A removal that leaves an object that is OFF with no stored rows says so: such an object reads back with the
  `All employees` row the service shows for that state, which cannot be told from a stored one.
- A revoke on an object that does not use operation permissions is refused: company employees reach it whatever its
  rows say (only technical users follow the rows while it is off). To limit access, turn operation permissions on
  first (a grant with `--enable-operation-permissions`, which keeps the object's `All employees` row as it is or adds
  one with every operation), then revoke from that row what employees must not have.
- Read-modify-write is last-writer-wins: a change another client saves between the read and the save is
  overwritten. The read-back reports any difference from the plan.
- On MCP, an unknown or misspelled argument name is refused before any read or write (the serializer would
  otherwise drop it silently — e.g. `revok` would bind as a grant).
