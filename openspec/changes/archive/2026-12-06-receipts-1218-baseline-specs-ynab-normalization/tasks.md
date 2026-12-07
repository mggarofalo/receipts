# Tasks

## 1. Draft and verify

- [x] 1.1 Draft each capability spec from the code, its tests and `openapi/spec.yaml`, recording file:line evidence for each requirement.
- [x] 1.2 Have a second reader check the most consequential claims in each spec against the code: status codes, roles, limits, defaults and UI routes. Correct every claim that did not hold.
- [x] 1.3 List each suspected bug in design.md instead of writing it into a spec as intended behaviour.

## 2. Validate and land

- [x] 2.1 Run `openspec validate receipts-1218-baseline-specs-ynab-normalization --strict` and confirm it passes.
- [x] 2.2 Archive the change on this branch so the specs move to `openspec/specs/`, then run `openspec validate --all --strict`.
- [x] 2.3 Open the PR against `main`. Don't merge it.
