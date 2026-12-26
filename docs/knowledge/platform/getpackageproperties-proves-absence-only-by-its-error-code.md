---
description: PackageService GetPackageProperties answers an absent package with errorCode ItemNotFoundException and the generic message "Error in the application."; any other success false answer says nothing about the package
applies-to:
  - clio/Package/RemotePackageCreator.cs
ticket: ENG-111612
date: 2026-12-25
---

**What is true** — for a UId that is not stored, `ServiceModel/PackageService.svc/GetPackageProperties` answers
HTTP 200 with
`{"package":null,"success":false,"errorInfo":{"errorCode":"ItemNotFoundException","message":"Error in the application."}}`
(measured on a 10.3.1119 .NET stand on 2026-12-25). A missing right or a database error has the same shape with
another `errorCode`. The code is the only field that tells them apart: the message is generic.

**Why it is this way** — `PackageDBRepository.GetByUId` (creatio-core) throws `ItemNotFoundException` without
arguments, and `ResponseUtils.CreateErrorInfo` sends the exception type name as `errorCode`.

**What breaks if you ignore it** — reading any `success: false` as "not there" made `create-package` report
`package-created=false` and "Nothing was created" for a package that may exist (GitHub #1731). Even the right code
is a snapshot: after a timeout or a dropped connection the server may still be saving the package, so
`create-package` then reports the outcome as unknown.
