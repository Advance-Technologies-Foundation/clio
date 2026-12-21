# Interpreting settings health

- For `settings-shape-mismatch`, avoid writes even when environment tools can run.
  If a newer clio wrote the file, recommend updating the client or restarting the stale
  server. Otherwise identify the member named in the issue for manual review.
- If `can-execute-env-tools` is false, stop before invoking environment tools.
  When the environment count is zero, explain that an environment must be registered.
  Otherwise ask the user to confirm the intended environment key.
- If the report is healthy, explain that bootstrap succeeded. This does not establish
  network reachability or authenticate the user against Creatio.
