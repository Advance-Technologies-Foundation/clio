---
description: One type name a clio read surface reports resolves to a DIFFERENT type on write - Float writes Decimal2 - so echoing a read value back into create-entity-schema or modify-entity-schema-column silently creates the wrong column
applies-to:
  - clio/Command/EntitySchemaDesigner/EntitySchemaDesignerSupport.cs
  - clio/Command/McpServer/Tools/ToolContractGetTool.cs
  - clio/Command/McpServer/Tools/EntitySchemaTool.cs
  - clio/Command/McpServer/Tools/ResolveColumnTypesTool.cs
  - clio.tests/Command/EntitySchemaDesignerSupportTests.cs
ticket: ENG-93202
date: 2027-01-02
---

**What is true** — the read vocabulary and the write vocabulary share one token that means **different
data-value types**. Sending a read value straight back is therefore not universally safe:

| read reports | for code | `TryResolveDataValueType` gives | i.e. |
|---|---|---|---|
| `Float` | 5 (unbounded float) | 32 | `Decimal2`, a 0.01-scaled decimal |

The platform's own enum names code 5 `FLOAT`, but clio's write alias `["float"] = "decimal2"` claims that same
token for code 32. `Date` and `Time` were two more such tokens until they became real write types; see
[[date-and-time-columns-made-by-older-clio-are-datetime]].

`EntitySchemaDesignerSupportTests.GetNameOrOrdinal_Should_Not_Resolve_To_A_Different_Type_On_Write` pins the
set to exactly this one, so a second cannot appear unnoticed. Note the forward guard alone cannot see
them: it iterates `SupportedDataValueTypes.Values`, the *writable* codes, and 5 is read-only.

Separately, the canonical names of the read-only codes (`Enum`, `HashText`, `Collection`, `Entity`,
`StageIndicator`, `FileLocator`, `CustomObject`, `Mapping`, `MetadataText`, `ObjectList`,
`CompositeObject`, `LocalizableString`, …) are **rejected** by the write tools — clio cannot create those
columns at all.

**Why it is this way** — neither side can be changed from here. `Float` is the platform's own enum member
name for code 5 and is matched **case-sensitively** by `SimpleToFullFilterConverter`, so renaming the
canonical spelling breaks filter parameter typing. The `float`/`decimal` → `decimal2` alias is documented
in the shipped `type` contract and pinned by
`TryResolveDataValueType_Should_Resolve_Decimal_As_Decimal2`, so removing it breaks a released write
contract. Fixing it needs a deliberate contract decision, not a drive-by rename.

**What breaks if you ignore it** — an agent reads a column as `Float` and, following a contract that says
read names are accepted back, sends `Float` to `create-entity-schema`: it gets a Decimal(0.01) column, no
error, no warning. The sharper path is `schema-sync`: `AreColumnTypesEquivalent("Float", "Float")` resolves
BOTH sides to 32, so a genuine code-5-versus-32 divergence is reported as equivalent and no modify is
issued. Echoing clio's own read output of an existing code-5 column used to compare requested 32 against
existing 5 and **mutate the live column's type**; since issue #2119 the platform's own name of the existing
type counts as equal, and a create never changes a type. The exception still holds for a column that is
created. This is why the `data-type` and `type` tool descriptions must keep naming
the exception instead of promising that read output is writable.

The read names are also consumed outside this repository: `resolve-column-types` publishes them, and a host compares
its answer with a later schema read. A rename in `GetFriendlyTypeName`, or a token or alias added or removed, has to be
named in the release notes;
`GetFriendlyTypeName_ShouldKeepThePublishedNames_ForEveryWritableToken` pins the whole list.

Related: [[data-value-type-vocabularies]].
