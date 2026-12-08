# odata-create: a client-sent Id against re-sends clio cannot see

PR: #1989. Status: accepted.

creatio.client 2.1.0 signs in again and re-sends a request after a 401, a sign-in redirect, or (cookie
sessions) a 403 while the sign-in changed. clio sees only the second answer, and the client has no
per-request opt-out, so clio's non-replayable writes do not stop it. For odata-create, a row without an
`Id` can then become two records. Facts and limits:
`docs/knowledge/Common/creatio-client-resends-after-401-out-of-sight.md`.

**Idempotency key.** With `verify` on (the default), odata-create sends its own GUID `Id` with each
non-empty row that names no `Id`, when `$metadata` declares the entity's `Id` as `Edm.Guid`. A second send
of that row is expected to be refused as a duplicate key. Once the site answers a created row with another
`Id`, it does not keep a sent one, so the later rows of the batch go without one. With `verify=false` the
requests and the response stay as they were.

**Settling an unknown row.** A row whose result is unknown is read back by the sent `Id`. Found means
created, because no other request carries that `Id`. Otherwise the row keeps its unknown result and reports
`sent-id`: read it back by that `Id` and by the values sent, and re-send it only if neither read finds it,
and only with that `Id`. A batch that has seen the site not keep a sent `Id` drops `sent-id` from every row,
because a re-send with it would not be refused.

**Key-type cache.** `IODataKeyTypeCache` is one process-wide instance registered in `BindingsModule`, keyed
by collection URL, so by site and entity. A key type is kept for the life of the process, so only the first
batch of an entity reads the multi-megabyte CSDL. A failed read is kept for five minutes. A CSDL without the
entity is not kept, because publishing the schema adds it.

**Rejected.** Reading the record back by the values sent alone cannot tell a new record from an older one
with the same values. Reading `$metadata` on every batch costs a multi-megabyte download per batch.

**Reuse.** Another tool that creates records can take the same seam: `IODataKeyTypeCache` for the key type,
its own GUID key, and the `sent-id` contract for an unknown result. A tool that writes to an existing key
needs no key of its own, but a re-send can still run that record's update-time processes twice.

**Deferred.** The root fix is a per-request opt-out of the re-send in creatio.client, followed by a version
bump in clio. It is not tracked yet. That Creatio keeps a client-sent `Id` on an OData POST and refuses a
repeated one has not been measured on a stand.
