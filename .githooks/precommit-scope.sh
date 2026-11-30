# shellcheck shell=bash disable=SC2034  # flags are read by the sourcing script
# Sourced by .githooks/pre-commit (and its test). Maps staged paths to the
# hook blocks they can affect.
#
# Each path sets one or more of SPEC, BACKEND, FRONTEND and RUNNER. A path
# that matches no rule sets every flag, so an unfamiliar file runs
# everything: add a rule only when you know what reads the path.

SPEC=0
BACKEND=0
FRONTEND=0
RUNNER=0

scope_all() { SPEC=1; BACKEND=1; FRONTEND=1; RUNNER=1; }

scope_path() {
  case "$1" in
    # Prose and agent configuration: nothing in the hook reads these.
    docs/*|openspec/*|.claude/*|.agents/*|LICENSE|AGENTS.md|CLAUDE.md|README.md|*/README.md) ;;
    # The OpenAPI spec feeds the C# DTOs, the drift check and api.d.ts.
    openapi/*|.spectral.yaml) SPEC=1; BACKEND=1; FRONTEND=1 ;;
    # Root Node tooling runs spec lint and the drift checks.
    package.json|package-lock.json|scripts/*.mjs) SPEC=1; BACKEND=1 ;;
    src/client/*) FRONTEND=1 ;;
    # .NET tests load runner/lifetime-lock.mjs, so runner changes run both.
    runner/*) RUNNER=1; BACKEND=1 ;;
    # Receipt arithmetic vectors are read by .NET and vitest tests.
    test-data/*) BACKEND=1; FRONTEND=1 ;;
    src/*|tests/*|tools/*|scripts/*|Directory.*|Receipts.slnx|BannedSymbols.txt|nswag.json|.config/*) BACKEND=1 ;;
    # Hooks, CI, editor and runtime config, Docker files, anything new.
    *) scope_all ;;
  esac
}

# Reads one path per line on stdin.
scope_paths() {
  local path
  while IFS= read -r path; do
    [ -n "$path" ] && scope_path "$path"
  done
  return 0
}
