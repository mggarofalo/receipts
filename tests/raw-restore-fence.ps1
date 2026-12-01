# Disposable PostgreSQL proof for scripts/restore.cs's reconciliation SQL.
# Run from the repository root: pwsh -File tests/raw-restore-fence.ps1
$ErrorActionPreference = 'Stop'
$container = 'receipts-restore-proof-' + [guid]::NewGuid().ToString('N').Substring(0, 12)
$ledger = [System.IO.Path]::GetTempFileName()
try {
    Set-Content -LiteralPath $ledger -Value "2026-10-25,7`n2026-10-26,3`n" -NoNewline
    docker run --name $container -e POSTGRES_PASSWORD=test -d pgvector/pgvector:0.8.7-pg17 | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'Could not start disposable PostgreSQL' }
    $ready = $false
    for ($i = 0; $i -lt 40; $i++) {
        docker exec $container pg_isready -U postgres | Out-Null
        if ($LASTEXITCODE -eq 0) { $ready = $true; break }
        Start-Sleep -Milliseconds 500
    }
    if (-not $ready) { throw 'Disposable PostgreSQL did not become ready' }
    Start-Sleep -Seconds 2
    # The first run compiles the script, and a fresh compile prints restore warnings on stdout; warm it up first.
    dotnet run scripts/restore.cs -- --test-fence-sql $ledger | Out-Null
    $sql = dotnet run scripts/restore.cs -- --test-fence-sql $ledger
    if ($LASTEXITCODE -ne 0) { throw 'Fence SQL generation failed' }

    # Old schema: a dump taken before "StagedBaselineJson" existed. New schema: the column is present and a staged
    # queued attempt holds a baseline, which the fence must clear as it retires the attempt.
    foreach ($staged in @($false, $true)) {
        $database = if ($staged) { 'staged_schema' } else { 'legacy_schema' }
        docker exec $container psql -X -v ON_ERROR_STOP=1 -U postgres -d postgres -q -c "CREATE DATABASE $database;"
        if ($LASTEXITCODE -ne 0) { throw "Could not create $database" }
        $baselineColumn = if ($staged) { ', "StagedBaselineJson" text' } else { '' }
        $stagedRow = if ($staged) { @'

INSERT INTO category_assistance."Attempts" ("Id", "State", "ResultJson", "ClaimToken", "NextEligibleAt", "StagedBaselineJson") VALUES
  (6, 'queued', NULL, NULL, now() + interval '1 day', '{"categoryId":"baseline"}');
'@ } else { '' }
        $setup = @"
CREATE SCHEMA taxonomy;
CREATE TABLE taxonomy."Head" ("Id" integer PRIMARY KEY);
INSERT INTO taxonomy."Head" VALUES (1);
CREATE SCHEMA category_assistance;
CREATE TABLE category_assistance."Settings" ("Id" integer PRIMARY KEY, "Enabled" boolean, "Provider" text, "Model" text, "DailyLimit" integer, "PendingLimit" integer, "Revision" uuid, "RestoreGeneration" uuid);
INSERT INTO category_assistance."Settings" VALUES (1, true, 'jev', 'jev-1.14.0', 10, 3, gen_random_uuid(), gen_random_uuid());
CREATE TABLE category_assistance."Connection" ("Id" integer PRIMARY KEY, "Generation" uuid, "Changing" boolean, "ConfigurationFingerprint" text);
INSERT INTO category_assistance."Connection" VALUES (1, gen_random_uuid(), false, 'bound');
CREATE TABLE category_assistance."DailyUsage" ("UtcDay" date PRIMARY KEY, "DispatchAttempts" integer NOT NULL);
INSERT INTO category_assistance."DailyUsage" VALUES ('2026-10-25', 4), ('2026-10-26', 5);
CREATE TABLE category_assistance."SettingsAudit" ("Id" uuid PRIMARY KEY, "Actor" text, "PreviousRevision" uuid, "Revision" uuid, "Before" text, "After" text, "RecordedAt" timestamptz);
CREATE TABLE category_assistance."Attempts" ("Id" integer PRIMARY KEY, "State" text, "ResultJson" text, "ClaimToken" uuid, "LeaseExpiresAt" timestamptz, "NextEligibleAt" timestamptz, "CompletedAt" timestamptz$baselineColumn);
INSERT INTO category_assistance."Attempts" ("Id", "State", "ResultJson", "ClaimToken") VALUES
  (1, 'queued', 'old', gen_random_uuid()), (2, 'dispatching', 'old', gen_random_uuid()), (3, 'suggested', 'old', gen_random_uuid()), (4, 'abstained', 'keep', NULL);
INSERT INTO category_assistance."Attempts" ("Id", "State", "ResultJson", "ClaimToken", "CompletedAt") VALUES
  (5, 'accepted', 'keep', NULL, '2026-10-01T00:00:00Z');$stagedRow
"@
        $setup | docker exec -i $container psql -X -v ON_ERROR_STOP=1 -U postgres -d $database -q
        if ($LASTEXITCODE -ne 0) { throw "Fixture setup failed ($database)" }
        $before = docker exec $container psql -X -At -U postgres -d $database -c 'SELECT "Revision" || ''|'' || "RestoreGeneration" FROM category_assistance."Settings"; SELECT "Generation" FROM category_assistance."Connection";'
        $sql | docker exec -i $container psql -X -v ON_ERROR_STOP=1 -U postgres -d $database -q
        if ($LASTEXITCODE -ne 0) { throw "Fence SQL execution failed ($database)" }
        $baselineOutput = if ($staged) { ' || ''|'' || COALESCE("StagedBaselineJson", ''null'')' } else { '' }
        $after = docker exec $container psql -X -At -U postgres -d $database -c "SELECT ""Enabled"" || '|' || ""Revision"" || '|' || ""RestoreGeneration"" FROM category_assistance.""Settings""; SELECT ""Generation"" || '|' || ""Changing"" || '|' || ""ConfigurationFingerprint"" FROM category_assistance.""Connection""; SELECT ""UtcDay"" || '|' || ""DispatchAttempts"" FROM category_assistance.""DailyUsage"" ORDER BY ""UtcDay""; SELECT ""Id"" || '|' || ""State"" || '|' || COALESCE(""ResultJson"", 'null') || '|' || COALESCE(""ClaimToken""::text, 'null')$baselineOutput FROM category_assistance.""Attempts"" ORDER BY ""Id""; SELECT ""Actor"" FROM category_assistance.""SettingsAudit"";"
        if ($LASTEXITCODE -ne 0) { throw "Fence verification query failed ($database)" }
        $rows = @($after)
        $attemptRows = if ($staged) { 6 } else { 5 }
        if ($rows.Count -ne 5 + $attemptRows) { throw "Unexpected verification rows ($database): $($rows -join ', ')" }
        if ($rows[0] -notmatch '^false\|' -or $rows[0].Contains($before[0].Split('|')[1]) -or $rows[0].Contains($before[0].Split('|')[0])) { throw "Consent or settings generations not fenced ($database)" }
        if ($rows[1] -notmatch '\|true\|$' -or $rows[1].Contains($before[1])) { throw "Connection not rotated and marked changing ($database)" }
        if ($rows[2] -ne '2026-10-25|7' -or $rows[3] -ne '2026-10-26|5') { throw "Daily usage max merge failed ($database)" }
        $suffix = if ($staged) { '|null' } else { '' }
        # The retire set (queued, suggested, abstained) becomes stale; a started dispatch becomes indeterminate.
        # Results are dropped except an abstention's, which keeps its reason in the uncategorized-items report.
        $expected = @("1|stale|null|null$suffix", "2|indeterminate|null|null$suffix", "3|stale|null|null$suffix", "4|stale|keep|null$suffix")
        for ($n = 0; $n -lt 4; $n++) {
            if ($rows[4 + $n] -ne $expected[$n]) { throw "Outstanding attempt not invalidated ($database): expected '$($expected[$n])', found '$($rows[4 + $n])'" }
        }
        if ($rows[8] -ne "5|accepted|keep|null$suffix") { throw "Completed attempt was altered ($database): $($rows[8])" }
        if ($staged -and $rows[9] -ne '6|stale|null|null|null') { throw "Staged attempt not retired with its baseline cleared: $($rows[9])" }
        if ($rows[4 + $attemptRows] -ne 'backup_restore') { throw "Restore audit actor missing ($database)" }
        $completed = docker exec $container psql -X -At -U postgres -d $database -c 'SELECT "CompletedAt" = ''2026-10-01T00:00:00Z'' FROM category_assistance."Attempts" WHERE "Id" = 5;'
        if ($LASTEXITCODE -ne 0 -or $completed -ne 't') { throw "Completed attempt completion time was altered ($database)" }
        $audits = docker exec $container psql -X -At -U postgres -d $database -c 'SELECT count(*) FROM category_assistance."SettingsAudit" WHERE "Actor" = ''backup_restore'';'
        if ($LASTEXITCODE -ne 0 -or $audits -ne '1') { throw "Restore audit missing ($database)" }
    }
    Write-Host 'Disposable PostgreSQL fence proof passed.'
}
finally {
    docker rm -f $container | Out-Null
    Remove-Item -LiteralPath $ledger -Force
}
