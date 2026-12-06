# Design

## Context

This change writes specs only. The specs describe how the platform behaves today. The change makes no code, OpenAPI or schema change, so there is no layer ownership to assign and no migration plan.

It covers ten capabilities: `authentication`, `api-keys`, `user-administration`, `security-audit-log`, `change-audit-log`, `realtime-updates`, `api-conventions`, `app-shell`, `database-operations` and `portable-backup`. Together they hold 200 requirements.

Each spec was drafted from the code, the tests and `openapi/spec.yaml`, with file:line evidence for every requirement. A second reader then checked the most consequential claims against the code. Of 91 claims checked, 83 held. Every correction was applied to the specs, and the ownership calls the reader raised are recorded under Decisions.

## Goals / Non-Goals

**Goals:**
- A baseline that states what the platform does now, so later changes can modify requirements instead of describing behaviour from scratch.
- One owner for each behaviour. Where two capabilities touch the same rule, one states it and the other refers to it.
- Every suspected bug, open question and doc drift found while drafting is listed here, not hidden in a spec.

**Non-Goals:**
- Fixing the suspected bugs. Each fix is a later change that modifies the relevant requirement.
- Correcting the docs or `openapi/spec.yaml`. The drift is listed below for a later change.
- Specifying implementation details, such as hashing algorithms, lock order, archive codecs or query-key lists.

## Decisions

### Capability boundaries
- **`authentication` owns the `Jwt:Key` startup check.** The API refuses to start with a key shorter than 32 bytes. `database-operations` refers to the check instead of restating it.
- **`authentication` owns the signed-in route guard and the must-reset redirect.** `app-shell` owns the route table and the Admin-route redirect. `user-administration` and `portable-backup` refer to `app-shell` instead of restating the guard.
- **`authentication` owns the refused refresh.** When a refresh fails, the client returns to `/login`. Two messages can appear: the flash "Your session expired. Please sign in again." and the toast "Session expired. Please log in again." `api-conventions` refers to this flow.
- **`authentication` keeps only its own rate limits.** It states the `auth` and `auth-sensitive` limits. The 429 body, the `Retry-After` header and the global limit belong to `api-conventions`.
- **`security-audit-log` owns the full list of security events.** `authentication` and `api-keys` keep one short pointer each. This keeps the event list in one place.
- **`user-administration` owns what disabling, re-enabling, deactivating and resetting a user does to credentials.** That covers refresh sessions, live connections and API keys. `api-keys` states only the effect on keys, and that changing your own password does not revoke them. `realtime-updates` refers to the same list for closed connections.
- **`portable-backup` owns the DbExporter command-line tool and the `backup-import` notification.** It states that an import emits the notification and what other sessions refresh. `database-operations` and `realtime-updates` refer to it.
- **`change-audit-log` states only that changes to user accounts are recorded as `ApplicationUser` entries.** It notes that sign-in and token bookkeeping also write these entries. It also notes that a role change writes no membership entry of its own; the related account update is recorded instead.
- **`database-operations` keeps the operator scripts** for backup, restore and update. They change the database outside requests. *Alternative:* a separate operations-scripts capability. Not taken now; see Open questions.

### Behaviour left to other capabilities
- Real-time hub authentication, the hub's refusal of API keys and the connection indicator's states belong to `realtime-updates`. `app-shell` only places the indicator.
- The default error toasts belong to `api-conventions`. The first 5xx navigating to `/error/500` belongs to `app-shell`.
- When each producer publishes a change notification belongs to the producing capability. `realtime-updates` states only the delivery rules and the wire names.
- Feature-specific error handling from `docs/request-errors.md` belongs to each feature's spec. `api-conventions` covers only the shared defaults.
- What a merge, split or promotion does belongs to `accounts-and-cards`, `normalized-descriptions` and `normalization-catalog`. `change-audit-log` states only that they write operation entries.
- YNAB configuration, Jev settings, embedding settings, envelope backfill rules and category assistance consent belong to their own capabilities. `database-operations` and `portable-backup` mention them only where they meet startup or restore.

## Risks / Trade-offs

- **[A baseline of current behaviour can encode a bug as a requirement.]** → Suspected bugs are listed below. A spec that states one of these behaviours is describing it, not endorsing it. A fix changes the requirement through a normal OpenSpec change.
- **[Some claims were checked by reading code, not by running it.]** → Where a claim is unproven, the notes say so, and the spec states only what can be shown. The rows below marked "unverified" need a test or a run before anyone acts on them.
- **[Pointers between specs can go stale when one spec changes.]** → Each behaviour has one owner, so a change touches one requirement and the pointers stay valid.

### Suspected bugs

| Capability | Behaviour the spec states | Why it looks wrong |
|---|---|---|
| authentication | The Change Password page redirects to `/` unless the user must reset. | The user menu and the command palette both offer "Change password". A user who wants to change their password voluntarily cannot. |
| authentication | The Sign In page shows "Invalid email or password" for every refused sign-in. | The server says the account is locked. The client hides that, so a locked user is told their password is wrong. |
| authentication | Sign-out, revoke and introspect share the strict per-IP `auth` limit with sign-in. | Several users behind one address can be throttled when they sign out. |
| api-keys | The API Keys page offers a Revoked filter and badge. | The list never returns revoked keys, so the filter and badge never show anything. |
| api-keys | An expiry date picked in the UI is sent as a bare date. | The server reads it as midnight at the start of that day, so the key expires a day early. Unverified at runtime. |
| api-keys | Re-revoking a revoked key returns 204. | It also writes another `ApiKeyRevoked` event. |
| api-keys | The server applies no rule to a key's name or expiry. | A blank name or a past expiry is accepted. Only the client requires a name. |
| api-keys | The must-reset gate reads only the access token. | A key whose owner must reset is not gated. Today the only flagging path also revokes keys, so the gap is latent. |
| user-administration | The create and reset forms require only 8 characters. | The server requires more. Users meet a 400 they could have been warned about. |
| user-administration | Editing a user replaces all roles with one. | A user with both roles loses one on any edit, even a name change. Which role survives is not defined. |
| user-administration | `GET /api/users` accepts a limit up to 500 but serves at most 100. | The Audit page asks for 200 users to show names, so users beyond the first 100 appear as raw ids. |
| user-administration | The Users page finds the signed-in Admin's own row by email. | It should compare ids. |
| user-administration | Creating a user and assigning the role are separate steps. | If the role step failed, the user would stay with no role. The validator makes this nearly unreachable. |
| user-administration | A disable or re-enable event records the email from the request. | If the same request changes the email, the event records the new one. Minor. |
| security-audit-log | Account events record the target user. | Nothing records which Admin created, disabled, re-enabled or reset a user. |
| security-audit-log | Role changes write no security event. | `docs/admin.md` says account changes are logged. |
| security-audit-log | `ApiKeyUsed` and `RateLimitExceeded` are written on every request, with no throttle. | A busy integration or a flood fills the log quickly. Only the 180-day purge limits it. |
| security-audit-log | `GET /api/auth/audit/me` checks paging before sign-in and sorting after it. | The order of errors differs from the other two routes. Harmless. |
| change-audit-log | Receipt detail shows a change history card to every user. | `/api/audit` is Admin-only. A non-Admin gets 403 and the card says "No history available for this entity.", which is false. |
| change-audit-log | The `dateTo` filter takes the UTC date of the value and adds a day. | The client sends local midnight as UTC. Outside UTC, part of the chosen day is cut off or most of it is excluded. |
| change-audit-log | An unrecognised `action` filter is ignored. | A typo returns everything instead of 400. |
| change-audit-log | Export CSV exports the current page only. | The button reads as a full export. |
| change-audit-log | A hard delete records an empty diff. | The log cannot show what was removed. |
| change-audit-log | The receipt change history shows the first 50 entries, with no paging. | Older changes are unreachable from the card. |
| change-audit-log | Field diff rows are keyed by field name. | An operation entry that repeats a field name would collide. Cosmetic. |
| realtime-updates | Every signed-in session receives every notification. | Notifications carry the acting user's id, so user ids and activity timing are visible across users. Probably intended in a one-household app. |
| realtime-updates | Emptying the trash sends no `card` notification. | The local purge refreshes card lists, but other sessions do not. Unverified whether a purge removes cards. |
| realtime-updates | Change toasts add "s" to make a plural. | Several taxonomy changes read "category hierarchys". Minor. |
| realtime-updates | Notifications always carry a null `id`. | The client type and the hub contract imply an id is meaningful. |
| api-conventions | `X-Resource-Id` is set from the result object or the route id. | Most create routes return a result the filter does not read and have no route id, so creates probably send no header. `openapi/spec.yaml` declares it. Unverified at runtime. |
| api-conventions | Any unmatched GET without a file extension returns `index.html` with 200. | In production that includes unknown `/api/...` paths, so a mistyped route gets HTML instead of 404. |
| api-conventions | The global limit keys on the client address, and forwarded headers are trusted only from one private range. | Behind a proxy outside that range, all users share one 100-per-minute bucket. Static files and hub negotiation also count. |
| api-conventions | The default 403 toast always says "You do not have permission to perform this action." | It ignores the server's `detail`, so a reasoned 403 loses its message. |
| api-conventions | `/api/metadata/enums` returns PascalCase values. | The same enums are camelCase everywhere else on the wire. |
| api-conventions | `X-Resource-Id` is also set on error responses that carry a route id. | A 404 for a missing id carries the header. Harmless but odd. |
| app-shell | Breadcrumbs build one crumb per path segment. | On `/admin/category-assistance`, "Admin" links to `/admin`, which is the not-found page. |
| app-shell | `?` opens the shortcuts help but does not close it. | Shortcuts are ignored while any dialog is open, and the help is a dialog. Ctrl+K is likewise ignored in dialogs. |
| app-shell | The route-loading bar shows while a route loads data. | No route uses loaders or lazy loading, so the bar probably never appears. |
| app-shell | Nothing links or redirects to `/unauthorized`. | The page promises to send the user back where they were going, but no return path exists. |
| app-shell | "Try again" on the server-error page goes back one step in history. | Opened directly, it leaves the app or does nothing. |
| app-shell | The sidebar shows the G chords as hints. | The chords are missing from the shortcuts help. |
| database-operations | The update script waits 60 seconds for health, then rolls back. | Migrations run before the API starts and the image allows 120 seconds. A slow migration can roll back to old code on a newer schema, and the rollback does not restore the backup. |
| database-operations | `/api/health` is healthy whenever the database accepts connections. | It stays healthy on an unmigrated database, so the update script cannot detect a missing migration. |
| database-operations | With no database configured, the API still starts. | Every database call then fails at runtime. There is no fail-fast at startup, unlike the signing key. |
| portable-backup | The import page shows fixed messages for 400 and 409. | The server sends precise reasons, such as "fresh database required". The client throws away the `detail`. |
| portable-backup | A legacy file that replays an earlier import with different evidence returns 500. | The exception escapes the controller's handling. It should be 400 or 409. Low risk, because the id comes from the file's hash. |
| portable-backup | Some invalid-data errors during import can return 500. | They are raised outside the handled block. Probably unreachable, but the error type is inconsistent. |
| portable-backup | The "restructure still being undone" rejection applies only to format 10 and later. | A legacy import skips the check. Mostly moot, because a legacy import needs an empty database. |
| (all) | — | Several security-relevant findings were reported to the owner privately. |

### Left out on purpose
- Implementation details that a caller cannot observe: token and key formats, hashing algorithms, lock order, archive codecs, payload shapes, client session counters and abort signals.
- Visual styling, icons, animation and breakpoints in the app shell.
- Exact query-key lists for each notification. They are long and change often.
- Fine-grained restore rules for older formats and YNAB category mapping bindings. The all-or-nothing and history requirements summarise them, and the details belong to `ynab-connection` and `category-taxonomy`.
- Sentry setup, request log levels, the fail2ban log line, PostgreSQL tuning flags and host setup such as the proxy and firewall.
- Developer tooling with no database behaviour of its own, such as the rollback, volume-inspect and create-migration scripts.
- The status an API client gets for an unsupported `api-version`, and the status of a backup upload over 100 MB. Neither is covered by a test, so the specs do not state them.
- Two harmless findings: a duplicated line in the restore script, and seeded roles left behind when Admin creation fails. The next seeder run repairs the second.

### Open questions
- Should the user menu's "Change password" work for users who are not forced to reset, or should the item go?
- Is one refresh session per user intended? Today, signing in on a phone ends the laptop's refresh session.
- Should the API Keys list return revoked keys, or should the Revoked filter go?
- Should an expiry date picked in the UI mean the end of that day in the user's time zone?
- Does a create-key request with no `name` return 400, or create a key with an empty name?
- Should an Admin edit keep a user's second role?
- Should the Admin reset be all or nothing, or should the server and client enforce the same password rules?
- Should the security log record the acting Admin for account events, and should Admins be able to filter it by user or event type?
- Should the receipt change history be hidden from non-Admins, or should the owner of a receipt be able to read its history?
- Should change notifications be scoped per user or role instead of sent to everyone?
- Should `/unauthorized` be removed, or should the guard use it with a return path?
- Should preferences sync across devices once server-side preferences exist? Today they are per browser.
- Should the operator scripts move to their own capability?
- Does `/api/health` return 503 or 500 when no database is configured at all?
- What status does a backup upload over 100 MB get: 400 from form reading, or 413? An HTTP test would settle it.
- Should the backup-import refresh list be owned by `realtime-updates` instead of `portable-backup`?

### Doc and OpenAPI drift
- `docs/admin.md` places the API Keys page at `/admin/api-keys`. The route is `/api-keys`, and any signed-in user can open it. The doc also does not say the list hides revoked keys.
- `docs/admin.md` places the audit log at `/admin/audit-log` and describes it as admin and sign-in actions. The security log is at `/security` for every user. The change log is at `/audit` for Admins and records business-record changes. The doc also lists account changes as audited, but role changes write neither kind of entry.
- `docs/architecture.md` says all mutations are logged. Many tables are excluded, and two bulk paths turn change logging off.
- `docs/deployment.md` says the `auth` rate limit covers sign-in only. It also covers sign-out, revoke and introspect.
- `docs/deployment.md` says the app is limited to 1 GB of memory. Compose sets 3 GB, and `docs/backup-restore.md` agrees with Compose.
- `docs/api-guidelines.md` writes the header as `X-Api-Key`. The code uses `X-API-Key`. Headers are case-insensitive, so behaviour does not differ.
- `docs/observability.md` says `SENTRY_DSN` configures the API. The code prefers `SENTRY_BACKEND_DSN` and falls back to `SENTRY_DSN`.
- The DbMigrator README lists only the `POSTGRES_*` variables. The Aspire connection string also works.
- The sample data seeder claims a rebuild is byte-identical. The data depends on the local date, so it is identical only on the same day.
- `docs/offline-backup-normalization.md` lists formats 6 and 8 to 12. The offline tool accepts 6, 8, 9 and 10 to 15. `docs/backup-restore.md` still calls format 10 current.
- `docs/legacy-taxonomy-migration.md` calls the import lock shared. It is exclusive, so the migration and imports exclude each other.
- The import response example in `docs/backup-restore.md` lacks the card and envelope fields. The Backup page's contents text omits trash, taxonomy history and envelopes.
- The export endpoint's description, in code and in `openapi/spec.yaml`, says soft-deleted records are excluded. The export includes trash with its deletion state.
- AGENTS.md says every reasoned 4xx is a problem document. Failed sign-in (401) and refused change-password (400) return an OAuth `{error, error_description}` body instead. `openapi/spec.yaml` matches the code, so the exception should be written into the contract.
- `openapi/spec.yaml` declares no 401 for refresh or change-password, no 429 on the auth routes and no 403 for the must-reset gate.
- `openapi/spec.yaml` declares the create-user and Admin reset 400s without a body. The server returns `application/problem+json`.
- `openapi/spec.yaml` declares only 200 for `/api/health`. The 503 is undocumented.
- The client's change-invalidation policy lists `envelope`, `occasion`, `item-type-envelope-default` and `trash-purge` keys that the server never sends over the hub. Local mutations use them. The spec lists only the server's wire names.
