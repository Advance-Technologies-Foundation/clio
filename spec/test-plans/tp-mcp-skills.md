# MCP Skills verification

- TC-U-1 Check registration with the feature disabled and enabled.
- TC-U-2 Run registration as a worker whose frozen feature map enables mcp-skills. Verify that
  the frozen map carries the flag and that Skills are still not registered.
- TC-U-3 Serialize a result with a null member through the MCP serializer options. Verify that the
  null member is omitted and the member with a value is written, as before the SDK 2.4 upgrade.
- TC-I-1 Start clio with an isolated home. Verify discovery, direct lookup, manifest-verified
  reads of both files, the health call with the exact payload SKILL.md publishes and invalid URI
  handling. Repeat with the flag absent.
- TC-I-2 Start clio mcp-http with an isolated home and connect a discovery-first client. Verify the
  Skills capability, direct lookup and manifest-verified reads of both files. Repeat with the flag
  absent and verify that a read of the known skill URI is rejected.
- Regression checks include hybrid HTTP (legacy initialize sessions), ClioRing.Tests and the
  Windows NativeAOT gate.
