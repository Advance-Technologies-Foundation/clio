# Scan the metadata of every process and case, in calls that can be continued

Jira: ENG-94586. Status: accepted with the ENG-94586 plan (T1).

**Read the metadata, all of it.** No table links a process element to the page it opens, and `SysSchema.MetaData` cannot
be filtered on the server. So `ProcessMetadataScan`, already shared by `describe-web-service` and the Sub-agent callers,
reads every row in pages of 50, or of 10 when the call has a time limit. It gains a manager name (cases live under `DcmSchemaManager`), a start offset, a stop
condition and `TryFindNodes`, which tells "no match" from "cannot be parsed". The defaults keep both callers as they were.

**A step is recognised by its task UId** under `J6` or `BL7`, wherever it is in the document. The UId as text is only a
cheap filter that spares parsing. The page and object come from the parameters of that element type. A value that is a
formula or a parameter gives `match: possible`, because only a run tells the page.

**Two limits on one MCP call.** A client gives up after about 60 seconds, so the scan stops when the next page, if as slow
as the slowest one so far, would pass 45 seconds, and a request still running then is cut by a `RequestDeadline`. The reads
after the scan share 8 seconds more. When not even the first page arrives in time, a retry at once would not help, so the
error tells the caller to wait until the site is less busy, or to use the CLI. A request that fails later ends the reply at the last schema read, with a notice. The reply is also kept within the inline reply budget: past it, an agent CLI
spills the reply to a file. Both limits end the reply at a schema and return `continue-from`; nothing is dropped. The CLI
has neither limit by default.

**`continue-from` is the Id of the last schema covered, not an offset.** Every call first lists the Ids of all processes
and cases in scan order. The Id is found in that list, so a schema created or deleted between two calls does not shift
the rest, and a value that is not in the list is refused. A schema created after the listing, or before the point a call
continues from, is not part of that search. The list also shows which schemas the scan did not return; those
are reported as unreadable.

**Say what is not known.** `summary` says that nothing was found only when one call read every schema. The active flag
comes from `VwProcessLib` and `VwSysDcmLib`, because the stored flag can stay true on several versions; a version
without a row is `unknown`. A refused read after the scan (names, page types, versions, maintainer) makes its fact
unknown and adds a notice, rather than losing a scan that may have taken minutes.

**Added after the first large site (5715 schemas).** Reading all of them took about half an hour, because the metadata is
about 400 KB a schema, and an agent that wanted the whole list copied dozens of replies to files by hand, which cost more
than the search. Two additions:
- `active-only` asks the version lists first and reads the metadata only of the versions that can start, plus those the
  lists do not know. Within the same 40 seconds it covered 200 schemas instead of 50. It is not the default: an instance
  started earlier goes on with its old version, so a full answer to "what uses this page" needs every version. The
  `summary` and a notice name what was left out. The versions are asked for 50 schemas at once and the metadata of the
  ones that can start is read 10 at a time, so a busy site still gets past a page with many large processes.
- `find-process-page-usages-to-file` writes the reply to a file. It has no size limit, only the time limit. It is a tool
  of its own, because the read-only annotation of the search is static. The answer names the first 20 unreadable schemas;
  the file has all of them.

Rejected:
- a cache like the Sub-agent callers': its checksum read saves nothing on the first search, which is the usual one;
- a bare offset as `continue-from`: it skips or repeats schemas when the list changes;
- a cliogate endpoint: the default platform configuration restricts `SysSchema` and `SysPackage` for DataService writes,
  not reads, and `CanManageSolution` passes the read restriction. The endpoint would have to require that same operation,
  so it opens the search to nobody new, and it needs a new cliogate on every site. Accepted limit: rows that record
  rights on `SysSchema` hide are missing without a notice, so the texts speak of what the user can see.
- a CrtProcessBuilder endpoint: changing a found process needs that package, but the search comes first and tells whether
  anything has to change. Its install compiles on the site and restarts it, and the scan is shared with two searches
  that do not need the package.

When to look at this again: the scan is still too slow on a large site with `active-only`, or a site really hides schemas by
record rights. Then move the selection of the schemas to CrtProcessBuilder for every caller of the shared scan and keep
the DataService path for a site without the package. On the server, select the candidates by the UIds sought in the stored
metadata with a direct query, and open only those through the schema manager: it loads one schema at a time, builds its
whole object model and usually keeps it in memory, so loading every schema through it is the expensive way.
