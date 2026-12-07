## MODIFIED Requirements

### Requirement: Container start sequence
The container entry point SHALL exit with an error when any of `/secrets/pg_password`, `/secrets/jwt_key` or `/secrets/admin_password` is missing. It SHALL export them as `POSTGRES_PASSWORD`, `Jwt__Key` and `AdminSeed__Password`. It SHALL then run DbMigrator, then DbSeeder, then the API, and a failing step SHALL stop the start. When `/data/.seeded` is absent, it SHALL print the seed Admin's email and where to read the password, and then create that file. It SHALL NOT print any secret's value.

#### Scenario: Missing secret
- **WHEN** the secrets volume has no `jwt_key`
- **THEN** the container prints `ERROR: /secrets/jwt_key not found` and exits without migrating

#### Scenario: Migration fails
- **WHEN** DbMigrator exits with code 1 during start
- **THEN** neither DbSeeder nor the API runs

#### Scenario: First start
- **WHEN** the container starts with `/data/.seeded` absent
- **THEN** the log names the seed Admin's email and `/secrets/admin_password`, and does not contain the password

#### Scenario: Second start
- **WHEN** the container starts again with `/data/.seeded` present
- **THEN** it migrates, seeds and starts the API, and does not print the Admin banner

## ADDED Requirements

### Requirement: Secret file permissions
On every run, the bundled Compose file's init step SHALL set `jwt_key` and `admin_password` to owner `root:root` and mode `0600`, and `pg_password` to owner `root`, group `999` (the database's group) and mode `0640`, whether it generated the file or kept it.

#### Scenario: Upgraded installation
- **WHEN** the secrets volume holds files with mode `0644` from an earlier release and `docker compose up -d` runs
- **THEN** the files keep their contents and end with those owners and modes, and the database and app start
