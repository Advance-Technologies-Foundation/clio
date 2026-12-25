# Discover clio workflows over MCP (#2163)

A developer with a Skills-aware MCP host can diagnose a blocked clio configuration without
installing a toolkit. After explicit opt-in, the host can discover one read-only workflow,
resolve its URI directly and verify both its instructions and reference against a static manifest.
Existing tool clients and filesystem installations must keep working with the flag absent.
