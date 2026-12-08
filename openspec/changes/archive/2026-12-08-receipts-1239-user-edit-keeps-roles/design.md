# Design

## Decisions

- **Optional `role` on PUT (API).** Omitting `role` updates the profile only (`IRoleManagementService.UpdateProfileAsync`, same transaction, lock and self-disable rule as before). Sending it keeps the old replace behaviour. *Alternative:* remove `role` from PUT. Rejected (orchestrator's choice, user can override): it breaks the published contract and silently ignores callers that still send it.
- **Role changes through the role routes (client).** The dialog sends one `POST` or `DELETE` per changed role after the profile save, adds before removes so the user never holds no role. The steps are separate requests: if one fails, the earlier ones stay applied, the error is shown and the list is refreshed. The differences are taken against the roles the server reports at save time, not the roles the dialog opened with, so saving again after a part-way failure still reaches the checked set.
