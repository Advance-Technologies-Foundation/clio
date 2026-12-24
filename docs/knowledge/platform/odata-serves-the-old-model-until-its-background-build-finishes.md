---
description: after a schema publish OData keeps serving the old model (400 "Could not find a property named", 500 null 'property', "is missing the property"; for a new entity a 404 with no OData body) until the RunODataBuild background build finishes; 8.3.4 has no IsODataBuildRunning (404), so only an OData read proves freshness
applies-to:
  - clio/Command/EntitySchemaDesigner/ODataModelFreshnessCheck.cs
  - clio/Command/McpServer/Tools/SchemaSyncODataModel.cs
  - clio/Common/CreatioResponseError.StructuredDetail.cs
ticket: APD-20112
date: 2026-12-24
---

**What is true** — `WorkspaceExplorerService.svc/RunODataBuild` answers `{"success":true}` as soon as the
build is queued. Until the background build finishes, a read of a column added moments ago answers 400
"Could not find a property named 'X' on type '…'", a 500 while the build runs, or a serializer error "is
missing the property 'X'". Measured on 8.3.4.2831 (.NET 8): every schema change was stale at once and
fresh within 20-35 s; the first fresh read took 10-14 s, later ones 0.1 s. The site in the report stayed
stale for more than ten minutes. 8.3.4 has no `IsODataBuildRunning` (404).

A read of an entity the publish has just **created** gets no OData error, because the entity set does not
exist yet: it answers a 404 ([what that 404 looks like](odata-answers-a-missing-entity-and-a-refused-read-with-one-body.md)).
While .NET Framework 10.2.1212 loads the new model a read can also hang for 20-30 s or answer a 500 whose JSON
has no `error` member (`"ExceptionMessage":"Collection was modified; …"`): the
[route-table reload](route-table-reload-fails-reads-with-collection-was-modified.md), which `SelectQuery`
answers with HTTP 200.

**Why it is this way** — the OData entities assembly is compiled by a background task, not by the publish.

**What breaks if you ignore it** — a tool that returns right after the publish reports success while
`odata-read`/`odata-create` of the new column fail, and the server's text reads like a typo or, for the
500, like the binary-column (Edm.Stream) case, so the agent edits a correct schema. Waiting on
`IsODataBuildRunning` alone proves nothing on 8.3.4; the `$select=Id,<columns>&$top=0` read is the signal. That read
cannot confirm a same-name type or reference change: the old model selects the column too.
