---
description: every CrtProcessBuilder cut has to restamp the compile-marker schema's ModifiedOnUtc in the package repository; the rebundle script only checks that stamp and a cut that leaves it unchanged can install without being compiled
applies-to:
  - rebundle-process-builder.ps1
  - clio.tests/Common/BundledProcessBuilderPackageTests.cs
  - clio/CrtProcessBuilder/
ticket: ENG-92722
date: 2026-12-16
---

**What is true** - every cut of `CrtProcessBuilder` restamps
`packages/CrtProcessBuilder/Schemas/CrtProcessBuilderCompileMarker/descriptor.json` (its `ModifiedOnUtc`) in a
commit of its own before the cut, as 1.6.6.270, .271, .272 and .274 did (`43eaddc6`, `b68a0c9b`, `e29c12ff`,
`d2c31672`). `rebundle-process-builder.ps1` does NOT do this: `set-pkg-version` stamps the package descriptor only,
and step 2b merely compares the marker's stamp with `ExpectedSchemaDescriptorModifiedOnUtc` and aborts when they
differ. When the marker was NOT restamped, step 2b passes silently, because the old pin still matches.

**Why it is this way** - the marker schema is what puts a source-only package into the target's configuration
build, and the platform skips a schema whose `ModifiedOnUtc` it already has. The cause is not fully established,
but it was observed once: the .147 install on `eng105744-web02` carried an unchanged marker stamp, was not
compiled, and the stand kept running the older assembly (M-49 in
`spec/eng-92710-call-web-service-element/eng-92710-call-web-service-element-measurements.md`). Since then the
package side restamps on every cut.

**What breaks if you ignore it** - nothing visible. 1.6.6.273 was cut from a branch whose marker equalled
1.6.6.272's, the script passed, and every pin and guard test was green. A stand on .272 that installed it would
have recorded 1.6.6.273, passed the floor, the convergence check and the Ping probe, and kept refusing the new
element types with the old code. The cut was caught only by review and re-cut as 1.6.6.274. Before running the
script, check `git diff <previous cut>..HEAD -- packages/CrtProcessBuilder/Schemas` in the package repository is
not empty, and expect step 2b to stop and ask for the new pin.
