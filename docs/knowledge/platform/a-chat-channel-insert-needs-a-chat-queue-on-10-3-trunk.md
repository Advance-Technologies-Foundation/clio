---
description: on Creatio trunk 10.3 (first seen on 10.3.1265; 10.3.1258 still accepted it) an OData insert of a Channel row without ChatQueueId is refused with HTTP 500 "An error has occurred." - only the server's ODataErrorLog.log shows the cause, ObjectBusinessRuleViolationException "Channel: 1 business rule violated. required ChatQueue (Queue): Queue is required. Rule 'Queue: Make element required'"
applies-to:
  - clio.mcp.e2e/SendChatMessageElementToolE2ETests.cs
date: 2026-11-30
---

**What is true** — the `Channel` object (OmnichannelMessaging) carries a business rule "Queue: Make element required"
on its `ChatQueue` column, and on current trunk 10.3 builds the server enforces it on an OData insert. An `odata-create`
of a Channel with only `Name`, `ProviderId`, `IsActive` and `Source` answers HTTP 500 with the generic OData message
"An error has occurred."; the cause is visible only in the server's `Log/<date>/Sync/ODataErrorLog.log` as
`Terrasoft.Core.BusinessRules.Enforcement.ObjectBusinessRuleViolationException`. Measured in the TeamCity
process-designer e2e lane: build 16373541 on 10.3.1258 created the channel and ran the chat cases green; every build
from 16375780 (10.3.1265) to 16383847 (10.3.1280) was refused, and 16383847's `ODataErrorLog.log` holds ten identical
violations. Only inserts were measured; whether an update of a Channel row without a queue is refused was not, so the
fixture also sends the queue when it re-activates its kept channel. OmnichannelMessaging seeds one `ChatQueue` row, "All agents" (seen on a 10.2.1119 Sales
Enterprise stand); a channel created in it on Studio 10.3.1280 ran the ten chat cases green (TeamCity build 16384799).

**Why it is this way** — not verified: the evidence fits both a platform change (object business rules enforced on
data-service writes) and a rule newly added to the Channel object in the package; the change was not traced to a commit.

**What breaks if you ignore it** — `SendChatMessageElementToolE2ETests` creates a channel on a fresh stand; without a
queue all ten cases fail in arrange with HTTP 500, and clio's reply carries no hint of the rule (it reports the side
effect as unknown). When a data-service write answers "An error has occurred." on 10.3, read `ODataErrorLog.log`
(the e2e build's `aplication_logs.zip` has it) for a business-rule violation before suspecting clio.
