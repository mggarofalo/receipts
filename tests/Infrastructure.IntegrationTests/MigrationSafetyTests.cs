using System.Data.Common;
using Common;
using Domain.NormalizedDescriptions;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using SampleData.Entities;

namespace Infrastructure.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class MigrationSafetyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	[Fact]
	public async Task CatalogProvenanceMigration_PreservesLegacyTargetsAndFactsWithoutInventingHumanApproval()
	{
		const string priorMigration = "20261019202429_AddNormalizationAiWorkflow";
		var receipt = ReceiptEntityGenerator.Generate();
		var linked = ReceiptItemEntityGenerator.Generate(receipt.Id);
		var unresolved = ReceiptItemEntityGenerator.Generate(receipt.Id);
		var canonical = new NormalizedDescriptionEntity
		{
			Id = Guid.NewGuid(),
			CanonicalName = $"Legacy catalog {Guid.NewGuid():N}",
			Status = Domain.NormalizedDescriptions.NormalizedDescriptionStatus.Active,
			CreatedAt = DateTimeOffset.UtcNow,
		};
		linked.NormalizedDescriptionId = canonical.Id;
		unresolved.NormalizedDescriptionId = null;
		var expectedFacts = (linked.Description, linked.Quantity, linked.UnitPrice, linked.TotalAmount);
		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, priorMigration);
		await using var context = database.CreateDbContext();
		var migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();
		try
		{
			await InsertReceiptAsync(context, receipt);
			await context.Database.ExecuteSqlRawAsync(
				"""INSERT INTO matching."NormalizedDescriptions" ("Id", "CanonicalName", "Status", "CreatedAt") VALUES ({0}, {1}, {2}, {3});""",
				canonical.Id, canonical.CanonicalName, canonical.Status.ToString(), canonical.CreatedAt);
			foreach (ReceiptItemEntity item in new[] { linked, unresolved })
			{
				await context.Database.ExecuteSqlRawAsync(
					"""
					INSERT INTO receipts."ReceiptItems"
					("Id", "ReceiptId", "Description", "Quantity", "UnitPrice", "UnitPriceCurrency", "TotalAmount", "TotalAmountCurrency", "Category", "NormalizedDescriptionId")
					VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6}, {7}, {8}, {9});
					""",
					item.Id, receipt.Id, item.Description, item.Quantity, item.UnitPrice, item.UnitPriceCurrency.ToString(),
					item.TotalAmount, item.TotalAmountCurrency.ToString(), item.Category, item.NormalizedDescriptionId!);
			}
			context.ChangeTracker.Clear();
			await migrator.MigrateAsync();

			await using var verify = database.CreateDbContext();
			var persisted = await verify.ReceiptItems.SingleAsync(x => x.Id == linked.Id);
			persisted.NormalizedDescriptionId.Should().Be(canonical.Id);
			persisted.NormalizationOrigin.Should().Be(NormalizationOrigin.LegacyUnknown);
			persisted.NormalizationMappingId.Should().BeNull();
			(persisted.Description, persisted.Quantity, persisted.UnitPrice, persisted.TotalAmount).Should().Be(expectedFacts);
			(await verify.ReceiptItems.SingleAsync(x => x.Id == unresolved.Id)).NormalizationOrigin.Should().Be(NormalizationOrigin.Unassigned);
		}
		finally
		{
			await migrator.MigrateAsync();
			await using var cleanup = database.CreateDbContext();
			await cleanup.ReceiptItems.IgnoreQueryFilters().Where(x => x.ReceiptId == receipt.Id).ExecuteDeleteAsync();
			await cleanup.Receipts.IgnoreQueryFilters().Where(x => x.Id == receipt.Id).ExecuteDeleteAsync();
			await cleanup.NormalizedDescriptions.IgnoreQueryFilters().Where(x => x.Id == canonical.Id).ExecuteDeleteAsync();
		}
	}

	[Fact]
	public async Task PersistImmutablePushOperations_TombstonedLegacyAttemptsRemainUnknownAfterRestore()
	{
		const string priorMigration = "20260910081448_ScopeYnabDestinationIdentity";
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id, card.Id);
		Guid pendingRecordId = Guid.NewGuid();
		Guid failedRecordId = Guid.NewGuid();

		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, priorMigration);
		await using ApplicationDbContext context = database.CreateDbContext();
		IMigrator migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();
		try
		{
			context.AddRange(account, card);
			await context.SaveChangesAsync();
			await InsertReceiptAsync(context, receipt);
			await context.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO "Transactions" ("Id", "ReceiptId", "CardId", "Amount", "AmountCurrency", "Date")
				VALUES ({0}, {1}, {2}, {3}, {4}, {5});
				""",
				transaction.Id, receipt.Id, card.Id, transaction.Amount, transaction.AmountCurrency.ToString(), transaction.Date);
			context.ChangeTracker.Clear();
			await context.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO ynab."YnabSyncRecords"
					("Id", "LocalTransactionId", "YnabBudgetId", "SyncType", "SyncStatus",
					 "LastError", "CreatedAt", "UpdatedAt", "DeletedAt")
				VALUES
					({0}, {2}, '11111111-1111-1111-1111-111111111111', 'TransactionPush', 'Pending',
					 NULL, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP),
					({1}, {2}, '22222222-2222-2222-2222-222222222222', 'TransactionPush', 'Failed',
					 'legacy failure', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
				""",
				pendingRecordId, failedRecordId, transaction.Id);

			await migrator.MigrateAsync();

			List<string> migratedStatuses = await context.Database.SqlQueryRaw<string>(
				"""
				SELECT "SyncStatus" AS "Value"
				FROM ynab."YnabSyncRecords"
				WHERE "Id" IN ({0}, {1})
				ORDER BY "Id"
				""",
				pendingRecordId, failedRecordId).ToListAsync();
			migratedStatuses.Should().OnlyContain(status => status == YnabSyncStatus.Unknown.ToString());

			await context.Database.ExecuteSqlRawAsync(
				"""UPDATE ynab."YnabSyncRecords" SET "DeletedAt" = NULL WHERE "Id" IN ({0}, {1});""",
				pendingRecordId, failedRecordId);

			List<YnabSyncRecordEntity> restored = await context.YnabSyncRecords
				.Where(row => row.Id == pendingRecordId || row.Id == failedRecordId)
				.ToListAsync();
			restored.Should().HaveCount(2);
			restored.Should().OnlyContain(row => row.SyncStatus == YnabSyncStatus.Unknown);
			restored.Should().OnlyContain(row => row.LastError != null && row.LastError.Contains("predates immutable operation tracking"));
		}
		finally
		{
			await migrator.MigrateAsync();
			await using ApplicationDbContext cleanup = database.CreateDbContext();
			await cleanup.YnabSyncRecords.IgnoreQueryFilters()
				.Where(row => row.Id == pendingRecordId || row.Id == failedRecordId).ExecuteDeleteAsync();
			await cleanup.Transactions.IgnoreQueryFilters().Where(row => row.Id == transaction.Id).ExecuteDeleteAsync();
			await cleanup.Receipts.IgnoreQueryFilters().Where(row => row.Id == receipt.Id).ExecuteDeleteAsync();
			await cleanup.Cards.IgnoreQueryFilters().Where(row => row.Id == card.Id).ExecuteDeleteAsync();
			await cleanup.Accounts.IgnoreQueryFilters().Where(row => row.Id == account.Id).ExecuteDeleteAsync();
		}
	}

	[Fact]
	public async Task ScopeYnabDestinationIdentity_PreservesExistingRowsAndScopesUniqueIndexesByBudget()
	{
		const string priorMigration = "20260905190000_AddRefreshSessionId";
		const string budgetA = "11111111-1111-1111-1111-111111111111";
		const string budgetB = "22222222-2222-2222-2222-222222222222";
		string legacyBudgetA = budgetA.ToUpperInvariant();
		string xFormattedBudgetA = Guid.Parse(budgetA).ToString("X");
		Guid selectedBudgetRowId = Guid.NewGuid();
		string receiptsCategory = $"Groceries-{Guid.NewGuid():N}";
		Guid accountMappingAId = Guid.NewGuid();
		Guid categoryMappingAId = Guid.NewGuid();
		Guid syncRecordAId = Guid.NewGuid();
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id, card.Id);

		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, priorMigration);
		await using ApplicationDbContext migrationContext = database.CreateDbContext();
		IMigrator migrator = migrationContext.GetInfrastructure().GetRequiredService<IMigrator>();
		try
		{
			migrationContext.AddRange(account, card);
			await migrationContext.SaveChangesAsync();
			// Seed the historical receipt shape; the current EF model includes revision
			// columns introduced after this migration's predecessor.
			await migrationContext.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO "Receipts" ("Id", "Location", "Date", "TaxAmount", "TaxAmountCurrency")
				VALUES ({0}, {1}, {2}, {3}, {4});
				""",
				receipt.Id, receipt.Location, receipt.Date, receipt.TaxAmount, receipt.TaxAmountCurrency.ToString());
			await migrationContext.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO "Transactions" ("Id", "ReceiptId", "AccountId", "CardId", "Amount", "AmountCurrency", "Date")
					VALUES ({0}, {1}, {2}, {3}, {4}, {5}, {6});
				""",
				transaction.Id, receipt.Id, account.Id, card.Id, transaction.Amount,
				transaction.AmountCurrency.ToString(), transaction.Date);
			await migrationContext.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO ynab."YnabSelectedBudgets" ("Id", "BudgetId", "UpdatedAt")
					VALUES ({0}, {1}, CURRENT_TIMESTAMP);
				""",
				selectedBudgetRowId, xFormattedBudgetA);
			migrationContext.YnabAccountMappings.Add(new YnabAccountMappingEntity
			{
				Id = accountMappingAId,
				ReceiptsAccountId = account.Id,
				YnabAccountId = "account-A",
				YnabAccountName = "Account A",
				YnabBudgetId = legacyBudgetA,
			});
			await migrationContext.SaveChangesAsync();
			// Use the row shape that existed before stable category identities.
			await migrationContext.Database.ExecuteSqlRawAsync(
					"""
                                INSERT INTO ynab."YnabCategoryMappings"
                                        ("Id", "ReceiptsCategory", "YnabCategoryId", "YnabCategoryName",
                                         "YnabCategoryGroupName", "YnabBudgetId", "CreatedAt", "UpdatedAt")
                                VALUES ({0}, {1}, {2}, {3}, {4}, {5}, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
                                """,
					categoryMappingAId, receiptsCategory, "category-A", "Category A",
					"Group A", legacyBudgetA);
			// This database is deliberately at the historical predecessor. Insert the
			// historical row shape directly so later YnabSyncRecord columns from the
			// current EF model are not projected into SQL against the older schema.
			await migrationContext.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO ynab."YnabSyncRecords"
					("Id", "LocalTransactionId", "YnabTransactionId", "YnabBudgetId",
					 "SyncType", "SyncStatus", "CreatedAt", "UpdatedAt")
				VALUES ({0}, {1}, {2}, {3}, {4}, {5}, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
				""",
				syncRecordAId, transaction.Id, "transaction-A", legacyBudgetA,
				YnabSyncType.TransactionPush.ToString(), YnabSyncStatus.Synced.ToString());
			migrationContext.ChangeTracker.Clear();

			// Exercise the historical Down guard before the later taxonomy migration,
			// whose intentional rollback refusal would otherwise mask this guard.
			await migrator.MigrateAsync("20261024161720_IsolateCanonicalBusinessRevision");

			(await migrationContext.YnabAccountMappings.SingleAsync(row => row.Id == accountMappingAId))
				.YnabBudgetId.Should().Be(budgetA);
			(await migrationContext.Database.SqlQueryRaw<string>(
					"""SELECT "YnabBudgetId" AS "Value" FROM ynab."YnabCategoryMappings" WHERE "Id" = {0}""",
					categoryMappingAId).SingleAsync()).Should().Be(budgetA);
			(await migrationContext.YnabSyncRecords.SingleAsync(row => row.Id == syncRecordAId))
				.YnabBudgetId.Should().Be(budgetA);
			string normalizedSelection = await migrationContext.Database
				.SqlQueryRaw<string>(
					"""SELECT "BudgetId" AS "Value" FROM ynab."YnabSelectedBudgets" WHERE "Id" = {0}""",
					selectedBudgetRowId)
				.SingleAsync();
			normalizedSelection.Should().Be(budgetA);

			migrationContext.YnabAccountMappings.Add(new YnabAccountMappingEntity
			{
				Id = Guid.NewGuid(),
				ReceiptsAccountId = account.Id,
				YnabAccountId = "account-B",
				YnabAccountName = "Account B",
				YnabBudgetId = budgetB,
			});
			await migrationContext.Database.ExecuteSqlRawAsync(
					"""
                                INSERT INTO ynab."YnabCategoryMappings"
                                        ("Id", "ReceiptsCategory", "YnabCategoryId", "YnabCategoryName",
                                         "YnabCategoryGroupName", "YnabBudgetId", "CreatedAt", "UpdatedAt")
                                VALUES ({0}, {1}, {2}, {3}, {4}, {5}, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
                                """,
					Guid.NewGuid(), receiptsCategory, "category-B", "Category B",
					"Group B", budgetB);
			migrationContext.YnabSyncRecords.Add(new YnabSyncRecordEntity
			{
				Id = Guid.NewGuid(),
				LocalTransactionId = transaction.Id,
				YnabTransactionId = "transaction-B",
				YnabBudgetId = budgetB,
				SyncType = YnabSyncType.TransactionPush,
				SyncStatus = YnabSyncStatus.Synced,
			});
			await migrationContext.SaveChangesAsync();

			(await migrationContext.YnabAccountMappings.CountAsync(row => row.ReceiptsAccountId == account.Id)).Should().Be(2);
			(await migrationContext.Database.SqlQueryRaw<int>(
					"""SELECT COUNT(*)::int AS "Value" FROM ynab."YnabCategoryMappings" WHERE "ReceiptsCategory" = {0}""",
					receiptsCategory).SingleAsync()).Should().Be(2);
			(await migrationContext.YnabSyncRecords.CountAsync(row => row.LocalTransactionId == transaction.Id)).Should().Be(2);

			await AssertUniqueViolationAsync(database, async duplicateContext =>
			{
				duplicateContext.YnabAccountMappings.Add(new YnabAccountMappingEntity
				{
					Id = Guid.NewGuid(),
					ReceiptsAccountId = account.Id,
					YnabAccountId = "other-account-B",
					YnabAccountName = "Duplicate",
					YnabBudgetId = budgetB,
				});
				await duplicateContext.SaveChangesAsync();
			});

			Func<Task> downgrade = () => migrator.MigrateAsync(priorMigration);
			PostgresException guard = (await downgrade.Should().ThrowAsync<PostgresException>()).Which;
			guard.MessageText.Should().Be(
				"Cannot downgrade ScopeYnabDestinationIdentity while multiple YNAB budget bindings exist. " +
				"Remove the extra destination bindings explicitly before retrying.");

			(await migrationContext.Database.GetAppliedMigrationsAsync())
				.Should().Contain("20260910081448_ScopeYnabDestinationIdentity");
			(await migrationContext.YnabAccountMappings.CountAsync(row => row.ReceiptsAccountId == account.Id)).Should().Be(2);
			(await migrationContext.Database.SqlQueryRaw<int>(
					"""SELECT COUNT(*)::int AS "Value" FROM ynab."YnabCategoryMappings" WHERE "ReceiptsCategory" = {0}""",
					receiptsCategory).SingleAsync()).Should().Be(2);
			(await migrationContext.YnabSyncRecords.CountAsync(row => row.LocalTransactionId == transaction.Id)).Should().Be(2);
			int scopedIndexCount = await migrationContext.Database.SqlQueryRaw<int>(
				"""
				SELECT COUNT(*)::int AS "Value"
				FROM pg_indexes
				WHERE schemaname = 'ynab'
					AND indexname IN (
						'IX_YnabAccountMappings_ReceiptsAccountId_YnabBudgetId',
						'IX_YnabCategoryMappings_ReceiptsCategory_YnabBudgetId',
						'IX_YnabSyncRecords_LocalTransactionId_SyncType_YnabBudgetId')
				""")
				.SingleAsync();
			scopedIndexCount.Should().Be(3);
			Func<Task> duplicateCategoryInsert = () => migrationContext.Database.ExecuteSqlRawAsync(
					"""
                                INSERT INTO ynab."YnabCategoryMappings"
                                        ("Id", "ReceiptsCategory", "YnabCategoryId", "YnabCategoryName",
                                         "YnabCategoryGroupName", "YnabBudgetId", "CreatedAt", "UpdatedAt")
                                VALUES ({0}, {1}, {2}, {3}, {4}, {5}, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
                                """,
					Guid.NewGuid(), receiptsCategory, "other-category-B", "Duplicate",
					"Duplicate", budgetB);
			PostgresException duplicateCategory = (await duplicateCategoryInsert.Should().ThrowAsync<PostgresException>()).Which;
			duplicateCategory.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
			// The failed downgrade may legitimately have removed migrations newer than
			// ScopeYnabDestinationIdentity. Exercise its surviving scoped index using
			// that migration's row shape, not today's later-expanded EF entity model.
			Func<Task> duplicateSyncInsert = () => migrationContext.Database.ExecuteSqlRawAsync(
				"""
				INSERT INTO ynab."YnabSyncRecords"
					("Id", "LocalTransactionId", "YnabBudgetId", "SyncType", "SyncStatus", "CreatedAt", "UpdatedAt")
				VALUES ({0}, {1}, {2}, {3}, {4}, CURRENT_TIMESTAMP, CURRENT_TIMESTAMP);
				""",
				Guid.NewGuid(), transaction.Id, budgetB,
				YnabSyncType.TransactionPush.ToString(), YnabSyncStatus.Pending.ToString());
			PostgresException duplicateSync = (await duplicateSyncInsert.Should().ThrowAsync<PostgresException>()).Which;
			duplicateSync.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
		}
		finally
		{
			await migrator.MigrateAsync();
			await using ApplicationDbContext cleanup = database.CreateDbContext();
			await cleanup.YnabSyncRecords.IgnoreQueryFilters()
				.Where(row => row.LocalTransactionId == transaction.Id).ExecuteDeleteAsync();
			await cleanup.YnabCategoryMappings
				.Where(row => row.ReceiptsCategory == receiptsCategory).ExecuteDeleteAsync();
			await cleanup.YnabAccountMappings
				.Where(row => row.ReceiptsAccountId == account.Id).ExecuteDeleteAsync();
			await cleanup.Database.ExecuteSqlRawAsync(
				"""DELETE FROM ynab."YnabSelectedBudgets" WHERE "Id" = {0};""",
				selectedBudgetRowId);
			await cleanup.Transactions.IgnoreQueryFilters()
				.Where(row => row.Id == transaction.Id).ExecuteDeleteAsync();
			await cleanup.Cards.Where(row => row.Id == card.Id).ExecuteDeleteAsync();
			await cleanup.Receipts.IgnoreQueryFilters()
				.Where(row => row.Id == receipt.Id).ExecuteDeleteAsync();
			await cleanup.Accounts.Where(row => row.Id == account.Id).ExecuteDeleteAsync();
		}
	}

	private static Task InsertReceiptAsync(ApplicationDbContext context, ReceiptEntity receipt) =>
		context.Database.ExecuteSqlRawAsync(
			"""
			INSERT INTO "Receipts" ("Id", "Location", "Date", "TaxAmount", "TaxAmountCurrency")
			VALUES ({0}, {1}, {2}, {3}, {4});
			""",
			receipt.Id, receipt.Location, receipt.Date, receipt.TaxAmount, receipt.TaxAmountCurrency.ToString());

	private static async Task AssertUniqueViolationAsync(MigrationDatabase database, Func<ApplicationDbContext, Task> action)
	{
		await using ApplicationDbContext context = database.CreateDbContext();
		Func<Task> act = () => action(context);
		DbUpdateException exception = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
		exception.InnerException.Should().BeOfType<PostgresException>()
			.Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
	}

	// RECEIPTS-574: the PromoteTransactionCardIdNotNull migration includes a pre-check
	// guard that refuses to apply if any Transactions.CardId IS NULL rows remain.
	// This test exercises that guard on a fresh database at the prior (nullable)
	// state, inserting a row with NULL CardId, then attempting to reapply — and
	// asserts that the migration throws with the specific guard error message.
	[Fact]
	public async Task PromoteTransactionCardIdNotNull_WithNullCardIdRow_AbortsWithGuardError()
	{
		const string priorMigration = "20260419022200_AddCardIdToTransactions";

		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, priorMigration);
		await using ApplicationDbContext context = database.CreateDbContext();
		IMigrator migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();

		// The isolated database starts at the pre-574 state where CardId is nullable.

		// Insert a minimal Transaction row with NULL CardId. Use raw SQL to bypass EF's
		// non-null CardId constraint on the current entity model.
		Guid txId = Guid.NewGuid();
		Guid receiptId = Guid.NewGuid();
		Guid accountId = Guid.NewGuid();
		await context.Database.ExecuteSqlRawAsync(
			"""
			INSERT INTO "Accounts" ("Id", "Name", "IsActive") VALUES ({0}, 'Guard Test', true);
			INSERT INTO "Receipts" ("Id", "Location", "Date", "TaxAmount", "TaxAmountCurrency")
				VALUES ({1}, 'Guard Test', CURRENT_DATE, 0, 'USD');
			INSERT INTO "Transactions" ("Id", "ReceiptId", "AccountId", "CardId", "Amount", "AmountCurrency", "Date")
				VALUES ({2}, {1}, {0}, NULL, 1, 'USD', CURRENT_DATE);
			""",
			accountId, receiptId, txId);

		// Attempt to reapply all pending migrations (which includes 574). The guard
		// should raise an exception; the Npgsql provider surfaces it as PostgresException.
		Func<Task> act = () => migrator.MigrateAsync();

		PostgresException ex = (await act.Should().ThrowAsync<PostgresException>())
			.Where(e => e.MessageText.Contains("RECEIPTS-574"))
			.Subject.First();
		ex.MessageText.Should().Contain("cannot promote Transactions.CardId to NOT NULL");

		// The row should still exist in its original nullable state. Query with raw
		// SQL against the unqualified table name (resolved via search_path to public):
		// the forward migration aborted at the 574 guard, before RECEIPTS-746 re-applied,
		// so the tables are still in `public` — not the `receipts` schema the EF model
		// maps `context.Transactions` to.
		await context.Database.OpenConnectionAsync();
		try
		{
			await using DbCommand countCmd = context.Database.GetDbConnection().CreateCommand();
			countCmd.CommandText = """SELECT COUNT(*) FROM "Transactions" WHERE "Id" = @id""";
			DbParameter idParam = countCmd.CreateParameter();
			idParam.ParameterName = "id";
			idParam.Value = txId;
			countCmd.Parameters.Add(idParam);

			long nullCardIdCount = (long)(await countCmd.ExecuteScalarAsync())!;
			nullCardIdCount.Should().Be(1);
		}
		finally
		{
			await context.Database.CloseConnectionAsync();
		}

		// Remove the offending row and verify the same database can migrate forward.
		await context.Database.ExecuteSqlRawAsync("""DELETE FROM "Transactions" WHERE "Id" = {0};""", txId);
		await context.Database.ExecuteSqlRawAsync("""DELETE FROM "Receipts" WHERE "Id" = {0};""", receiptId);
		await context.Database.ExecuteSqlRawAsync("""DELETE FROM "Accounts" WHERE "Id" = {0};""", accountId);
		await migrator.MigrateAsync();
	}

	// RECEIPTS-604: RequireAccountIdOnCards self-heals orphan Cards (AccountId IS
	// NULL) by creating a 1:1 Account with the same Id — mirroring
	// IntroduceAccountAggregate's original backfill. This covers Cards that
	// slipped in between the two migrations (e.g., via backup restore or other
	// paths that bypassed the application-layer validators).
	[Fact]
	public async Task RequireAccountIdOnCards_WithOrphanCard_BackfillsMatchingAccount()
	{
		const string priorMigration = "20260419022200_AddCardIdToTransactions";

		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, priorMigration);
		await using ApplicationDbContext context = database.CreateDbContext();
		IMigrator migrator = context.GetInfrastructure().GetRequiredService<IMigrator>();

		// The isolated database starts with nullable Cards.AccountId.

		// Insert an orphan Card directly — no matching Account, AccountId NULL.
		Guid cardId = Guid.NewGuid();
		await context.Database.ExecuteSqlRawAsync(
			"""
			INSERT INTO "Cards" ("Id", "CardCode", "Name", "IsActive", "AccountId")
				VALUES ({0}, 'ORPHAN', 'Orphan Card', true, NULL);
			""",
			cardId);

		// Re-apply all migrations. The self-heal should run before the NOT NULL
		// alter, so the alter sees no NULLs and succeeds.
		await migrator.MigrateAsync();

		// Orphan Card should now point at a matching Account with its own Id.
		Guid? backfilledAccountId = await context.Cards
			.IgnoreQueryFilters()
			.Where(c => c.Id == cardId)
			.Select(c => (Guid?)c.AccountId)
			.FirstOrDefaultAsync();
		backfilledAccountId.Should().Be(cardId);

		bool accountExists = await context.Accounts
			.IgnoreQueryFilters()
			.AnyAsync(a => a.Id == cardId);
		accountExists.Should().BeTrue();

		// Clean up: Card first (FK Restrict on AccountId), then the paired Account.
		await context.Database.ExecuteSqlRawAsync("""DELETE FROM "Cards" WHERE "Id" = {0};""", cardId);
		await context.Database.ExecuteSqlRawAsync("""DELETE FROM "Accounts" WHERE "Id" = {0};""", cardId);
	}

	[Fact]
	public async Task RequireSyncedAtForSyncedYnabRecords_BackfillsSyncedRowsFromUpdatedAt()
	{
		const string priorMigration = "20261129231701_MakeNormalizationAiLifecyclesExplicit";
		DateTimeOffset updatedAt = new(2026, 11, 1, 12, 30, 0, TimeSpan.Zero);
		DateTimeOffset originalSyncedAt = new(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		YnabSyncRecordEntity missing = MemoRecord(transaction.Id, "budget-missing", YnabSyncStatus.Synced, null, updatedAt);
		YnabSyncRecordEntity tombstoned = MemoRecord(transaction.Id, "budget-tombstoned", YnabSyncStatus.Synced, null, updatedAt);
		tombstoned.DeletedAt = updatedAt;
		YnabSyncRecordEntity present = MemoRecord(transaction.Id, "budget-present", YnabSyncStatus.Synced, originalSyncedAt, updatedAt);
		YnabSyncRecordEntity failed = MemoRecord(transaction.Id, "budget-failed", YnabSyncStatus.Failed, null, updatedAt);
		// A completed push: unclaimed, with the full immutable request snapshot the
		// push-snapshot constraint requires, and a remote id from the confirmed create.
		YnabSyncRecordEntity push = MemoRecord(transaction.Id, "budget-push", YnabSyncStatus.Synced, null, updatedAt);
		push.SyncType = YnabSyncType.TransactionPush;
		push.YnabTransactionId = "remote-push";
		push.YnabAccountId = "account-push";
		push.ImportId = "YNAB:-1000:2026-11-01:1";
		push.RequestPayloadJson = "{}";
		push.PayloadHash = "hash-push";
		push.SourceVersion = "source-push";
		push.AttemptCount = 1;
		push.LastAttemptAtUtc = updatedAt;

		await using MigrationDatabase database = await MigrationDatabase.CreateAsync(fixture, priorMigration);
		await using (ApplicationDbContext seed = database.CreateDbContext())
		{
			seed.AddRange(account, card, receipt);
			await seed.SaveChangesAsync();
			seed.Transactions.Add(transaction);
			await seed.SaveChangesAsync();
			seed.YnabSyncRecords.AddRange(missing, tombstoned, present, failed, push);
			await seed.SaveChangesAsync();
		}

		await using ApplicationDbContext context = database.CreateDbContext();
		await context.GetInfrastructure().GetRequiredService<IMigrator>().MigrateAsync();

		Dictionary<Guid, DateTimeOffset?> syncedAt = await context.YnabSyncRecords
			.IgnoreQueryFilters()
			.Where(row => row.LocalTransactionId == transaction.Id)
			.ToDictionaryAsync(row => row.Id, row => row.SyncedAtUtc);
		syncedAt[missing.Id].Should().Be(updatedAt);
		syncedAt[tombstoned.Id].Should().Be(updatedAt);
		syncedAt[present.Id].Should().Be(originalSyncedAt);
		syncedAt[failed.Id].Should().BeNull();
		syncedAt[push.Id].Should().Be(updatedAt);
	}

	private static YnabSyncRecordEntity MemoRecord(
		Guid transactionId,
		string budgetId,
		YnabSyncStatus status,
		DateTimeOffset? syncedAt,
		DateTimeOffset updatedAt) => new()
		{
			Id = Guid.NewGuid(),
			LocalTransactionId = transactionId,
			YnabBudgetId = budgetId,
			SyncType = YnabSyncType.MemoUpdate,
			SyncStatus = status,
			SyncedAtUtc = syncedAt,
			CreatedAt = updatedAt,
			UpdatedAt = updatedAt,
		};
}
