---
description: WordReportingDesignService/UploadReportTemplate answers HTTP 500 with errorInfo.errorCode 405 for ANY exception of the save, a user without the right to change printables included, so 405 names no cause
applies-to:
  - clio/Command/PrintableTemplateCommands.cs
ticket: ENG-109311
date: 2026-12-11
---

**What is true** — `WordReportingDesignService.UploadReportTemplate` (WordReporting package) wraps the upload, the
.docx validation and `ReportWorker.SaveTemplate` in one `try`. An invalid .docx surfaces as `ArgumentException` and
answers error code 406, a missing row as `ItemNotFoundException` and 404, a too large file as 411. Every other
exception falls into `catch (Exception)` and answers HTTP 500 with error code 405 (`MethodNotAllowed`). That includes
the save failing because the user has no right to change `SysModuleReport`: QA measured 405 for a non-administrator on
2026-12-10, while the same user could list, download and generate. A hand-written upload without a `Content-Range`
header also ends in 405.

**Why it is this way** — the service maps exception types to codes and has no case for a security failure, so the
code says only that the save failed. The response body carries no message.

**What breaks if you ignore it** — a message that reads 405 as "the environment rejected the template" sends the
user to change a template that is fine, when the usual fix is to upload as a user with system administrator rights.
`upload-printable-template` therefore says that 405 is answered for any failure of the save, names the missing right
as the usual cause, and points to the environment's log for the exact one.
