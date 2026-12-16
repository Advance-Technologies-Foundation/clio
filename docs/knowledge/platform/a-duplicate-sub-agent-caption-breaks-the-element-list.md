---
description: Two Active/In development Workflows Sub-agents with one caption break GetActiveApiCopilotIntentSchemas ("An entry with the same key already exists") for every Call Creatio.ai element
applies-to:
  - clio/Command/SubAgentDesigner/SubAgentDesigner.cs
  - clio/Command/SubAgentDesigner/SubAgentSaveFollowUp.cs
ticket: ENG-110188
date: 2026-12-15
---

**What is true** — the designer saves a Sub-agent whose caption equals another one's. After that,
`GetActiveApiCopilotIntentSchemas` (the list the Call Creatio.ai element and the process designer read) answers
`success:false` with "An entry with the same key already exists" for every user, because it builds a dictionary
keyed by the caption the user's culture shows (default-culture fallback, then the code). APD-20309, defect 1.

**Why it is this way** — the uniqueness rule lives only in the page's client-side validation, not in the service.

**What breaks if you ignore it** — one bad save silently breaks the Sub-agent picker of every Call Creatio.ai
element on the site. clio checks the visible caption in every active culture (trimmed, case-insensitive) among
Active and In development Workflows Sub-agents before saving, and reads the list once after every listed save.
