# Design

## Context

Three containers read the `secrets` volume. The init container (Alpine, root, default capabilities) writes it. The database image runs its entry point as root, then re-executes as `postgres` (uid 999, gid 999) and reads `POSTGRES_PASSWORD_FILE` then. The app's entry point reads all three files as root with `cap_drop: ALL`, so it has no `CAP_DAC_OVERRIDE` and can only read a file through its owner or group bits.

## Decisions

- **Owner root, group 999 for the database password (infra).** `pg_password` is `root:999` `0640`: the app's root reads it as owner, the database reads it through its group. `jwt_key` and `admin_password` have no reader but the app, so they are `root:root` `0600`. *Alternative:* `0600` owned by 999 for `pg_password`. Rejected: the app's root, without `CAP_DAC_OVERRIDE`, could no longer read it.
- **Applied on every run.** Init sets owner and mode after the generate-or-skip step for each file, so an upgraded installation's existing `0644` files are fixed on the next `docker compose up`.
- **Point to the file instead of printing it.** The banner keeps the email and tells the operator how to read the password; the docs already give the same command.
