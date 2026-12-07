# Proposal

## Why

On first start the container printed the seed Admin's password to its log, so it stayed in `docker compose logs` and any log shipper. The bundled Compose file also wrote the three secret files readable by every user in any container that mounts the volume.

## What Changes

- The first-start banner names the seed Admin's email and says where to read the password (`/secrets/admin_password`, with the `docker compose exec` command). It no longer prints the password.
- The Compose init step sets owner and mode on every secret file on every run, including files that already exist: `jwt_key` and `admin_password` are `root:root` `0600`; `pg_password` is `root:999` `0640`, so the database (uid and gid 999 in the Postgres image) can read it.
- **Out of scope:** how secrets are generated, rotating existing secrets, and non-Compose deployments.

`openapi/spec.yaml` does not change. No EF migration or data backfill.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `database-operations`: modifies "Container start sequence"; adds "Secret file permissions".
