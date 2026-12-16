# Test assets

## `ClioMcpE2EFixture.gz`

A minimal, empty Creatio package used as the default install target by
`InstallApplicationToolE2ETests.InstallApplication_Should_Create_Report_File` when
`McpE2E:Sandbox:ApplicationPackagePath` is not configured (so the success path is
self-contained on any reachable sandbox).

**Provenance — regenerate with clio (no stand needed):**

```bash
clio new-pkg ClioMcpE2EFixture          # scaffolds the package folder + descriptor.json
clio compress ClioMcpE2EFixture -d ClioMcpE2EFixture.gz
```

It contains only the standard package skeleton (`descriptor.json` + empty
`Schemas/Data/Resources/...` placeholders) — no schemas, no data — so installing it is
a fast, side-effect-free smoke of the `install-application` path.

**Integrity:** `sha256 = 9a8226054b7c9f83f57af9d0249614ff0de411d7b5a9b18856de3311c5bc9627`
(verify with `shasum -a 256 ClioMcpE2EFixture.gz`).

## `PrintableProbeTemplate.docx`

The MS Word template the printable cases use (`PrintableTemplateToolE2ETests`, `BindPrintableToolE2ETests`, the
printable cases of `DataBindingDbToolE2ETests` and the binary-value case of `DataBindingToolE2ETests`). They upload it
to probe printables of `Contact`, download it back, generate a report from it and bind it. `PrintableProbeClient.WriteTemplateVariant` derives a second template from it
at run time, when a case needs another SHA-256.

**Provenance.** It is the smallest WordprocessingML package: `[Content_Types].xml`, `_rels/.rels` and a
`word/document.xml` with one paragraph, `clio MCP e2e printable probe template`, and no fields. It was written with
Python's `zipfile` (deflate, every entry dated 1980-01-01 00:00:00, mode 0644), in the order listed, from these exact
part texts:

```text
[Content_Types].xml: <?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
_rels/.rels: <?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
word/document.xml: <?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>clio MCP e2e printable probe template</w:t></w:r></w:p></w:body></w:document>
```

Another zlib build can compress the same parts to other bytes, so the hash below pins the committed file, not the
recipe.

**Integrity:** `sha256 = 927f228c4bdb2c505bbee673c649414c6ee47fe30283c993ac6a5f8afb70829d`, 924 bytes
(verify with `shasum -a 256 PrintableProbeTemplate.docx`).
