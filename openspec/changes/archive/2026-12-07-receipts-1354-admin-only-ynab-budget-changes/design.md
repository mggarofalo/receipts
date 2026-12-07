# Design

## Decisions

- **Policy on the two actions (Presentation).** `[Authorize(Policy = AuthPolicies.RequireAdmin)]` on `YnabController.SelectBudget` and `ClearStaleMappings`, as `TrashController.PurgeTrash` does for its one destructive action. The class keeps its bare `[Authorize]`, so every other YNAB endpoint is unchanged. `AdminAuthorizationAttributeTests` locks both in.
- **Client hides what the server refuses.** `YnabSettings` reads `usePermission().isAdmin()`. A non-Admin still sees the selected budget and the previous-budget counts, but the selector is disabled and the delete button is replaced by a note. The server check is the guard; the client only avoids offering a control that would fail.
- **No confirmation or soft delete here.** Whether the delete should confirm first or keep the rows is left for the owner.
