#!/usr/bin/env bash
# Tests the staged-path rules in .githooks/precommit-scope.sh.
#
# Usage: .githooks/precommit-scope.test.sh
set -uo pipefail

lib="$(cd "$(dirname "$0")" && pwd)/precommit-scope.sh"
failures=0

# expect "<paths, one per line>" "<spec backend frontend runner>"
expect() {
  # shellcheck source=.githooks/precommit-scope.sh
  . "$lib"
  scope_paths <<<"$1"
  local got="$SPEC $BACKEND $FRONTEND $RUNNER"
  if [ "$got" != "$2" ]; then
    echo "FAIL: $(echo "$1" | tr '\n' ' ')-> got [$got], want [$2]"
    failures=$((failures + 1))
  fi
}

#      paths                                              S B F R
expect "docs/development.md"                              "0 0 0 0"
expect "AGENTS.md"                                        "0 0 0 0"
expect "src/client/README.md"                             "0 0 0 0"
expect "openspec/changes/x/tasks.md"                      "0 0 0 0"
expect ""                                                 "0 0 0 0"
expect "src/Domain/Receipt.cs"                            "0 1 0 0"
expect "tests/Domain.Tests/ReceiptTests.cs"               "0 1 0 0"
expect "Directory.Packages.props"                         "0 1 0 0"
expect "scripts/generate-api-contract.cs"                 "0 1 0 0"
expect "scripts/offline-evaluation/CAMPAIGN-LEDGER.md"    "0 1 0 0"
expect "src/client/src/App.tsx"                           "0 0 1 0"
expect "openapi/spec.yaml"                                "1 1 1 0"
expect "scripts/check-drift.mjs"                          "1 1 0 0"
expect "runner/lifetime-lock.mjs"                         "0 1 0 1"
expect "test-data/receipt-arithmetic.json"                "0 1 1 0"
expect $'src/Domain/Receipt.cs\nsrc/client/src/App.tsx'   "0 1 1 0"
expect $'docs/a.md\nsrc/client/src/App.tsx'               "0 0 1 0"
# Unknown and infrastructure paths run everything.
expect ".githooks/pre-commit"                             "1 1 1 1"
expect ".github/workflows/github-ci.yml"                  "1 1 1 1"
expect "docker-compose.yml"                               "1 1 1 1"
expect ".editorconfig"                                    "1 1 1 1"
expect "brand-new-top-level-file"                         "1 1 1 1"

if [ "$failures" -gt 0 ]; then
  echo "$failures failure(s)"
  exit 1
fi
echo "precommit-scope: all cases passed"
