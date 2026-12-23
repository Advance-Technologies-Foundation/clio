#!/usr/bin/env bash
set -euo pipefail

cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.."
test_log=$(mktemp "${TMPDIR:-/tmp}/clio-unix-file-mode.XXXXXX")
trap 'rm -f -- "$test_log"' EXIT

# TestCategory, not the Category alias: the NUnit adapter can classify a mixed Category +
# FullyQualifiedName expression as a generic filter and replace it with an empty one (see
# docs/knowledge/Tests/nunit-adapter-drops-large-non-category-shard-filters.md).
# Keep the logger's case and count labels stable on localized developer machines.
DOTNET_CLI_UI_LANGUAGE=en-US dotnet test ./clio.tests/clio.tests.csproj \
  --framework net10.0 \
  --filter "(FullyQualifiedName~OutputPathConfinementTests|FullyQualifiedName~ConfinedFileAccessTests|FullyQualifiedName~ConfinedFolderCleanerTests|FullyQualifiedName~BoundedGetDeadlineTests|FullyQualifiedName~PipeBrowserSpawnerTests|FullyQualifiedName~HeadlessPageIntegrationTests)&TestCategory=Integration" \
  -p:RunAnalyzers=false \
  --logger "console;verbosity=normal" \
  --blame-hang-timeout 5m \
  | tee "$test_log"
# Require the pipe and folder-swap tests even when test selection or a missing browser skips them.
for name in \
  Start_Should_Hand_The_Child_Its_Pipe_On_Descriptors_3_And_4 \
  HeadlessPage_Should_Read_Click_And_Collect_On_A_Freedom_Ui_Shaped_Page \
  EmptyAndRemove_ShouldDeleteNothingOutside_WhenAFolderIsSwappedBeforeTheFileDelete; do
  if ! grep -Eq "Passed ${name}" "$test_log"; then
    echo "::error::${name} did not pass (skipped, not selected, or no Chromium found)." >&2
    exit 1
  fi
done
# Executed-count floor: a mis-selected filter that ran nothing (or a stray subset) must not pass
# silently. The floor leaves room for platform skips.
passed=$(grep -Eo 'Passed:[[:space:]]+[0-9]+' "$test_log" | tail -1 | grep -Eo '[0-9]+' || echo 0)
echo "Executed (passed) confinement cases: ${passed}"
if [ "${passed}" -lt 20 ]; then
  echo "::error::Unix file-mode leg executed only ${passed} passing cases; the filter selected too little." >&2
  exit 1
fi
