using Application.Models.Merge;
using FluentAssertions;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Infrastructure.Services;
using Infrastructure.Tests.Helpers;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using SampleData.Entities;

namespace Infrastructure.Tests.Services;

public class AccountMergeServiceTests : IDisposable
{
	private readonly string _dbName;
	private readonly DbContextOptions<ApplicationDbContext> _options;
	private readonly MockCurrentUserAccessor _userAccessor;
	private readonly AccountMergeService _service;

	public AccountMergeServiceTests()
	{
		_dbName = Guid.NewGuid().ToString();
		_options = new DbContextOptionsBuilder<ApplicationDbContext>()
			.UseInMemoryDatabase(databaseName: _dbName)
			.ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
			.Options;

		_userAccessor = new MockCurrentUserAccessor { UserId = "test-user" };

		TestFactory factory = new(_options, _userAccessor);
		_service = new AccountMergeService(factory, TimeProvider.System);
	}

	public void Dispose()
	{
		using ApplicationDbContext context = new(_options, _userAccessor);
		context.Database.EnsureDeleted();
		GC.SuppressFinalize(this);
	}

	private ApplicationDbContext CreateContext() => new(_options, _userAccessor);

	[Fact]
	public async Task MergeCardsAsync_WithNoCards_Throws()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.Add(target);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.MergeCardsAsync(target.Id, [], null, CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage($"{AccountMergeService.AtLeastOneCardRequired}*");
	}

	[Fact]
	public async Task MergeCardsAsync_WithASingleCardFromAnotherAccount_MergesIt()
	{
		// RECEIPTS-887: this is the commonest merge there is — account B holds one card,
		// fold it into account A — and the old two-card floor made it impossible. The user
		// had to also tick unrelated cards already sitting on the target to satisfy a
		// count that never described the real requirement.
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();

		CardEntity loneCard = CardEntityGenerator.Generate();
		loneCard.AccountId = source.Id;
		TransactionEntity tx = TransactionEntityGenerator.Generate(cardId: loneCard.Id);

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(loneCard);
			seed.Transactions.Add(tx);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[loneCard.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((1, 1, 1));

		using ApplicationDbContext assert = CreateContext();
		(await assert.Cards.AsNoTracking().SingleAsync(c => c.Id == loneCard.Id))
			.AccountId.Should().Be(target.Id);
		(await assert.Accounts.AsNoTracking().ToListAsync())
			.Select(a => a.Id).Should().BeEquivalentTo([target.Id]);
	}

	[Fact]
	public async Task MergeCardsAsync_WithASingleCardAlreadyOnTheTarget_IsStillAReportedNoOp()
	{
		// Dropping the count floor must not turn a one-card no-op into an exception:
		// RECEIPTS-893 settled that a merge which changes nothing is idempotent and
		// correct, reported with zeroed counts rather than rejected.
		AccountEntity target = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = target.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.Add(target);
			seed.Cards.Add(card);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[card.Id],
			null,
			CancellationToken.None);

		result.IsNoOp.Should().BeTrue();
	}

	[Fact]
	public async Task MergeCardsAsync_WithTargetNotFound_Throws()
	{
		Func<Task> act = () => _service.MergeCardsAsync(
			Guid.NewGuid(),
			[Guid.NewGuid(), Guid.NewGuid()],
			null,
			CancellationToken.None);

		await act.Should().ThrowAsync<KeyNotFoundException>()
			.WithMessage(AccountMergeService.TargetAccountNotFound);
	}

	[Fact]
	public async Task MergeCardsAsync_WithMissingSourceCard_Throws()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.Add(target);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.MergeCardsAsync(
			target.Id,
			[Guid.NewGuid(), Guid.NewGuid()],
			null,
			CancellationToken.None);

		await act.Should().ThrowAsync<KeyNotFoundException>()
			.WithMessage(AccountMergeService.SourceCardNotFound);
	}

	[Fact]
	public async Task MergeCardsAsync_WithAllCardsAlreadyOnTarget_ReportsANoOpRatherThanAMerge()
	{
		// RECEIPTS-893: this is the branch that used to return the same value as a real
		// merge. The counts are what makes it distinguishable, so they are the assertion.
		AccountEntity target = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = target.Id;
		card2.AccountId = target.Id;
		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.Add(target);
			seed.Cards.AddRange(card1, card2);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[card1.Id, card2.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		result.IsNoOp.Should().BeTrue();
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((0, 0, 0));

		using ApplicationDbContext assert = CreateContext();
		(await assert.AuditLogs.Where(a => a.Action == AuditAction.Merge).ToListAsync())
			.Should().BeEmpty();
	}

	[Fact]
	public async Task MergeCardsAsync_HappyPath_RepointsCardsAndTransactionsAndDeletesOrphans()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();

		CardEntity cardOnSource1 = CardEntityGenerator.Generate();
		cardOnSource1.AccountId = source1.Id;
		CardEntity cardOnSource2 = CardEntityGenerator.Generate();
		cardOnSource2.AccountId = source2.Id;

		TransactionEntity txOnSource1 = TransactionEntityGenerator.Generate(cardId: cardOnSource1.Id);
		TransactionEntity txOnSource2 = TransactionEntityGenerator.Generate(cardId: cardOnSource2.Id);
		CardEntity cardOnTarget = CardEntityGenerator.Generate();
		cardOnTarget.AccountId = target.Id;
		TransactionEntity txOnTarget = TransactionEntityGenerator.Generate(cardId: cardOnTarget.Id);

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source1, source2);
			seed.Cards.AddRange(cardOnSource1, cardOnSource2, cardOnTarget);
			seed.Transactions.AddRange(txOnSource1, txOnSource2, txOnTarget);
			await seed.SaveChangesAsync();
		}

		// Pre-merge: verify transactions exist.
		using (ApplicationDbContext preAssert = CreateContext())
		{
			int preCount = await preAssert.Transactions.IgnoreQueryFilters().CountAsync();
			int preAccountCount = await preAssert.Accounts.CountAsync();
			int preCardCount = await preAssert.Cards.CountAsync();
			(preCount, preAccountCount, preCardCount).Should().Be((3, 3, 3), "initial seed state");
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[cardOnSource1.Id, cardOnSource2.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		result.IsNoOp.Should().BeFalse();
		// Two source accounts deleted, two cards moved, and only the two transactions that
		// sat on a source — txOnTarget was already home and must not inflate the count.
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((2, 2, 2));

		using ApplicationDbContext assert = CreateContext();
		List<CardEntity> cards = await assert.Cards.AsNoTracking().ToListAsync();
		cards.Should().OnlyContain(c => c.AccountId == target.Id);

		// IgnoreAutoIncludes avoids the InMemory provider filtering out rows whose
		// auto-included Receipt does not exist in the seed data.
		List<TransactionEntity> transactions = await assert.Transactions
			.IgnoreAutoIncludes().Include(t => t.Card).AsNoTracking().ToListAsync();
		transactions.Should().HaveCount(3);
		transactions.Should().OnlyContain(t => t.Card!.AccountId == target.Id);

		List<AccountEntity> remainingAccounts = await assert.Accounts.AsNoTracking().ToListAsync();
		remainingAccounts.Select(a => a.Id).Should().BeEquivalentTo([target.Id]);

		List<AuditLogEntity> auditLogs = await assert.AuditLogs.AsNoTracking()
			.Where(a => a.Action == AuditAction.Merge)
			.ToListAsync();
		auditLogs.Should().HaveCount(3); // 2 sources + 1 target
		auditLogs.Should().OnlyContain(a => a.EntityType == "Account");
		auditLogs.Should().OnlyContain(a => a.ChangedByUserId == "test-user");
	}

	[Fact]
	public async Task MergeCardsAsync_MovesSoftDeletedTransactions_AndDoesNotLoseThem()
	{
		// RECEIPTS-756: soft-deleted (trashed) transactions on a source account must be
		// repointed to the target during a merge. Before the fix the Phase-1 repoint passed
		// through the soft-delete query filter, leaving trashed rows behind for the Phase-2
		// account delete to cascade-destroy. They must survive and follow their card.
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();

		CardEntity cardOnSource = CardEntityGenerator.Generate();
		cardOnSource.AccountId = source.Id;
		CardEntity cardOnTarget = CardEntityGenerator.Generate();
		cardOnTarget.AccountId = target.Id;

		TransactionEntity activeTx = TransactionEntityGenerator.Generate(cardId: cardOnSource.Id);
		TransactionEntity softDeletedTx = TransactionEntityGenerator.Generate(cardId: cardOnSource.Id);
		softDeletedTx.DeletedAt = DateTimeOffset.UtcNow;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.AddRange(cardOnSource, cardOnTarget);
			seed.Transactions.AddRange(activeTx, softDeletedTx);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[cardOnSource.Id, cardOnTarget.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		// Only cardOnSource changed hands — cardOnTarget was listed but already home.
		// TransactionsRepointed counts the soft-deleted row too, because it moved too.
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((1, 1, 2));

		using ApplicationDbContext assert = CreateContext();

		// IgnoreQueryFilters reveals the soft-deleted row; IgnoreAutoIncludes avoids the
		// InMemory provider dropping rows whose auto-included Receipt is absent from the seed.
		List<TransactionEntity> allTransactions = await assert.Transactions
			.IgnoreQueryFilters()
			.IgnoreAutoIncludes()
			.Include(t => t.Card)
			.AsNoTracking()
			.ToListAsync();

		// Nothing was lost: both transactions still exist and both now belong to the target.
		allTransactions.Should().HaveCount(2);
		allTransactions.Should().OnlyContain(t => t.Card!.AccountId == target.Id);

		// The soft-deleted transaction is still soft-deleted — merely repointed, not resurrected.
		allTransactions.Single(t => t.Id == softDeletedTx.Id).DeletedAt.Should().NotBeNull();

		// The orphaned source account was deleted (Phase 2 succeeded).
		List<AccountEntity> remainingAccounts = await assert.Accounts.AsNoTracking().ToListAsync();
		remainingAccounts.Select(a => a.Id).Should().BeEquivalentTo([target.Id]);
	}

	[Fact]
	public async Task MergeCardsAsync_WithSingleMappingOnSource_MovesMappingToTarget()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source.Id;
		card2.AccountId = source.Id;

		YnabAccountMappingEntity sourceMapping = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source.Id,
			YnabAccountId = "ynab-1",
			YnabAccountName = "Source YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.AddRange(card1, card2);
			seed.YnabAccountMappings.Add(sourceMapping);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[card1.Id, card2.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((1, 2, 0));

		using ApplicationDbContext assert = CreateContext();
		List<YnabAccountMappingEntity> mappings = await assert.YnabAccountMappings.AsNoTracking().ToListAsync();
		mappings.Should().ContainSingle(m => m.ReceiptsAccountId == target.Id && m.YnabAccountId == "ynab-1");
	}

	[Fact]
	public async Task MergeCardsAsync_MovesMappingsIndependentlyPerBudget()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity sourceCard = CardEntityGenerator.Generate();
		sourceCard.AccountId = source.Id;
		YnabAccountMappingEntity targetBudgetA = BuildMapping(
			target.Id, "ynab-budget-A", "Target in budget A", "budget-A");
		YnabAccountMappingEntity sourceBudgetB = BuildMapping(
			source.Id, "ynab-budget-B", "Source in budget B", "budget-B");

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(sourceCard);
			seed.YnabAccountMappings.AddRange(targetBudgetA, sourceBudgetB);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[sourceCard.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		using ApplicationDbContext assert = CreateContext();
		List<YnabAccountMappingEntity> mappings = await assert.YnabAccountMappings.AsNoTracking().ToListAsync();
		mappings.Should().HaveCount(2);
		mappings.Should().OnlyContain(mapping => mapping.ReceiptsAccountId == target.Id);
		mappings.Select(mapping => (mapping.YnabBudgetId, mapping.YnabAccountId)).Should().BeEquivalentTo(
			[("budget-A", "ynab-budget-A"), ("budget-B", "ynab-budget-B")]);
	}

	[Fact]
	public async Task MergeCardsAsync_WithConflictingMappings_ReturnsConflictsWithoutMutation()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;

		YnabAccountMappingEntity mapping1 = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source1.Id,
			YnabAccountId = "ynab-1",
			YnabAccountName = "Source1 YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};
		YnabAccountMappingEntity mapping2 = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source2.Id,
			YnabAccountId = "ynab-2",
			YnabAccountName = "Source2 YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.YnabAccountMappings.AddRange(mapping1, mapping2);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[card1.Id, card2.Id],
			null,
			CancellationToken.None);

		result.Conflicts.Should().HaveCount(2);
		result.Conflicts!.Select(c => c.YnabAccountId).Should().BeEquivalentTo(["ynab-1", "ynab-2"]);
		// A refused merge wrote nothing, but it is not a no-op: the caller must prompt for a
		// winner rather than tell the user their cards were already where they wanted them.
		result.IsNoOp.Should().BeFalse();
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((0, 0, 0));

		using ApplicationDbContext assert = CreateContext();
		List<CardEntity> cards = await assert.Cards.AsNoTracking().ToListAsync();
		cards.Single(c => c.Id == card1.Id).AccountId.Should().Be(source1.Id);
		cards.Single(c => c.Id == card2.Id).AccountId.Should().Be(source2.Id);
		(await assert.Accounts.AsNoTracking().ToListAsync()).Should().HaveCount(3);
	}

	[Fact]
	public async Task MergeCardsAsync_WithResolvedConflict_KeepsWinnerMapping()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;

		YnabAccountMappingEntity winnerMapping = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source1.Id,
			YnabAccountId = "ynab-winner",
			YnabAccountName = "Winner YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};
		YnabAccountMappingEntity loserMapping = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source2.Id,
			YnabAccountId = "ynab-loser",
			YnabAccountName = "Loser YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.YnabAccountMappings.AddRange(winnerMapping, loserMapping);
			await seed.SaveChangesAsync();
		}

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id,
			[card1.Id, card2.Id],
			source1.Id,
			CancellationToken.None);

		result.Conflicts.Should().BeNull();
		(result.AccountsRemoved, result.CardsMoved, result.TransactionsRepointed)
			.Should().Be((2, 2, 0));

		using ApplicationDbContext assert = CreateContext();
		List<YnabAccountMappingEntity> mappings = await assert.YnabAccountMappings.AsNoTracking().ToListAsync();
		mappings.Should().ContainSingle();
		mappings[0].YnabAccountId.Should().Be("ynab-winner");
		mappings[0].ReceiptsAccountId.Should().Be(target.Id);
	}

	[Fact]
	public async Task MergeCardsAsync_WithConflictsInMultipleBudgets_FailsClosedWithoutMutation()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity sourceCard = CardEntityGenerator.Generate();
		sourceCard.AccountId = source.Id;
		YnabAccountMappingEntity[] mappings =
		[
			BuildMapping(target.Id, "target-A", "Target A", "budget-A"),
			BuildMapping(source.Id, "source-A", "Source A", "budget-A"),
			BuildMapping(target.Id, "target-B", "Target B", "budget-B"),
			BuildMapping(source.Id, "source-B", "Source B", "budget-B"),
		];

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(sourceCard);
			seed.YnabAccountMappings.AddRange(mappings);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.MergeCardsAsync(
			target.Id, [sourceCard.Id], source.Id, CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage(AccountMergeService.MultipleYnabBudgetConflicts + "*");
		using ApplicationDbContext assert = CreateContext();
		(await assert.Accounts.AsNoTracking().CountAsync()).Should().Be(2);
		(await assert.Cards.AsNoTracking().SingleAsync()).AccountId.Should().Be(source.Id);
		(await assert.YnabAccountMappings.AsNoTracking().ToListAsync())
			.Should().BeEquivalentTo(mappings, options => options.Excluding(mapping => mapping.Account));
	}

	[Fact]
	public async Task MergeCardsAsync_ResolvedBudgetConflict_PreservesAllOtherBudgetMappings()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity sourceCard = CardEntityGenerator.Generate();
		sourceCard.AccountId = source.Id;
		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(sourceCard);
			seed.YnabAccountMappings.AddRange(
				BuildMapping(target.Id, "target-A", "Target A", "budget-A"),
				BuildMapping(source.Id, "source-A", "Source A", "budget-A"),
				BuildMapping(source.Id, "source-B", "Source B", "budget-B"),
				BuildMapping(target.Id, "target-C", "Target C", "budget-C"));
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			target.Id, [sourceCard.Id], null, CancellationToken.None);
		preview.Conflicts.Should().HaveCount(2);
		preview.Conflicts.Should().OnlyContain(conflict => conflict.YnabBudgetId == "budget-A");

		MergeCardsResult result = await _service.MergeCardsAsync(
			target.Id, [sourceCard.Id], source.Id, CancellationToken.None);

		result.Conflicts.Should().BeNull();
		using ApplicationDbContext assert = CreateContext();
		List<YnabAccountMappingEntity> mappings = await assert.YnabAccountMappings.AsNoTracking().ToListAsync();
		mappings.Should().HaveCount(3);
		mappings.Should().OnlyContain(mapping => mapping.ReceiptsAccountId == target.Id);
		mappings.Select(mapping => (mapping.YnabBudgetId, mapping.YnabAccountId)).Should().BeEquivalentTo(
			[("budget-A", "source-A"), ("budget-B", "source-B"), ("budget-C", "target-C")]);
	}

	[Fact]
	public async Task MergeCardsAsync_RefreshesMappingsBeforeWritesAndRejectsALateTargetConflict()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity sourceCard = CardEntityGenerator.Generate();
		sourceCard.AccountId = source.Id;
		YnabAccountMappingEntity sourceMapping = BuildMapping(
			source.Id, "source-A", "Source A", "budget-A");
		YnabAccountMappingEntity lateTargetMapping = BuildMapping(
			target.Id, "target-A", "Target A", "budget-A");
		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(sourceCard);
			seed.YnabAccountMappings.Add(sourceMapping);
			await seed.SaveChangesAsync();
		}

		SnapshotMutationFactory factory = new(_options, _userAccessor, () =>
		{
			using ApplicationDbContext concurrent = CreateContext();
			concurrent.YnabAccountMappings.Add(lateTargetMapping);
			concurrent.SaveChanges();
		});
		AccountMergeService service = new(factory, TimeProvider.System);

		MergeCardsResult result = await service.MergeCardsAsync(
			target.Id, [sourceCard.Id], null, CancellationToken.None);

		result.Conflicts.Should().HaveCount(2);
		using ApplicationDbContext assert = CreateContext();
		(await assert.Cards.AsNoTracking().SingleAsync()).AccountId.Should().Be(source.Id);
		(await assert.Accounts.AsNoTracking().CountAsync()).Should().Be(2);
		(await assert.YnabAccountMappings.AsNoTracking().CountAsync()).Should().Be(2);
	}

	[Fact]
	public async Task MergeCardsAsync_WithPartialSourceAccount_Throws()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity mergedCardOnSource = CardEntityGenerator.Generate();
		CardEntity leftBehindCardOnSource = CardEntityGenerator.Generate();
		CardEntity anotherMergedCard = CardEntityGenerator.Generate();
		mergedCardOnSource.AccountId = source.Id;
		leftBehindCardOnSource.AccountId = source.Id;
		anotherMergedCard.AccountId = target.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.AddRange(mergedCardOnSource, leftBehindCardOnSource, anotherMergedCard);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.MergeCardsAsync(
			target.Id,
			[mergedCardOnSource.Id, anotherMergedCard.Id],
			null,
			CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage(AccountMergeService.PartialSourceAccountMerge + "*");

		using ApplicationDbContext assert = CreateContext();
		CardEntity reloadedCard = await assert.Cards.AsNoTracking().FirstAsync(c => c.Id == leftBehindCardOnSource.Id);
		reloadedCard.AccountId.Should().Be(source.Id);
	}

	[Fact]
	public async Task MergeCardsAsync_AuditEntries_UsePerSourceTransactionCount()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;

		List<TransactionEntity> source1Txns = TransactionEntityGenerator.GenerateList(2, cardId: card1.Id);
		List<TransactionEntity> source2Txns = TransactionEntityGenerator.GenerateList(3, cardId: card2.Id);

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.Transactions.AddRange(source1Txns);
			seed.Transactions.AddRange(source2Txns);
			await seed.SaveChangesAsync();
		}

		await _service.MergeCardsAsync(
			target.Id,
			[card1.Id, card2.Id],
			null,
			CancellationToken.None);

		using ApplicationDbContext assert = CreateContext();
		List<AuditLogEntity> mergeAudits = await assert.AuditLogs
			.AsNoTracking()
			.Where(a => a.Action == AuditAction.Merge)
			.ToListAsync();

		// Assert through GetChanges rather than on the raw JSON. These entries now carry the same
		// FieldChange shape the automatic auditor produces, because the audit page parses
		// ChangesJson as a FieldChange array and rendered nothing for the previous object payload
		// (RECEIPTS-890). Reading them the way the app does keeps this test honest about the
		// contract rather than pinning an incidental serialization detail.
		AuditLogEntity source1Audit = mergeAudits.Single(a => a.EntityId == source1.Id.ToString());
		AuditLogEntity source2Audit = mergeAudits.Single(a => a.EntityId == source2.Id.ToString());
		MovedTransactionCount(source1Audit).Should().Be("2");
		MovedTransactionCount(source2Audit).Should().Be("3");

		AuditLogEntity targetAudit = mergeAudits.Single(a => a.EntityId == target.Id.ToString());
		MovedTransactionCount(targetAudit).Should().Be("5");

		// The whole point of the shape change: the detail is readable by the page's parser.
		source1Audit.GetChanges().Should().NotBeEmpty();
		source1Audit.GetChanges().Single(c => c.FieldName == "mergedIntoAccountId").NewValue
			.Should().Be(target.Id.ToString());

		static string? MovedTransactionCount(AuditLogEntity audit) =>
			audit.GetChanges().Single(c => c.FieldName == "movedTransactionCount").NewValue;
	}

	[Fact]
	public async Task MergeCardsAsync_WithInvalidWinner_Throws()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;

		YnabAccountMappingEntity mapping1 = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source1.Id,
			YnabAccountId = "ynab-1",
			YnabAccountName = "Source1 YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};
		YnabAccountMappingEntity mapping2 = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source2.Id,
			YnabAccountId = "ynab-2",
			YnabAccountName = "Source2 YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.YnabAccountMappings.AddRange(mapping1, mapping2);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.MergeCardsAsync(
			target.Id,
			[card1.Id, card2.Id],
			Guid.NewGuid(),
			CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage(AccountMergeService.InvalidWinnerAccount + "*");
	}

	// RECEIPTS-889. Merging is irreversible and there is no undo, so the dialog needs to
	// be able to say what it would destroy before the user commits.
	[Fact]
	public async Task PreviewMergeCardsAsync_ReportsTheImpactAndWritesNothing()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();

		CardEntity cardOnSource = CardEntityGenerator.Generate();
		cardOnSource.AccountId = source.Id;
		CardEntity cardOnTarget = CardEntityGenerator.Generate();
		cardOnTarget.AccountId = target.Id;

		TransactionEntity liveTx = TransactionEntityGenerator.Generate(cardId: cardOnSource.Id);
		TransactionEntity trashedTx = TransactionEntityGenerator.Generate(cardId: cardOnSource.Id);
		trashedTx.DeletedAt = DateTimeOffset.UtcNow;
		TransactionEntity txOnTarget = TransactionEntityGenerator.Generate(cardId: cardOnTarget.Id);

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.AddRange(cardOnSource, cardOnTarget);
			seed.Transactions.AddRange(liveTx, trashedTx, txOnTarget);
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			target.Id,
			[cardOnSource.Id, cardOnTarget.Id],
			null,
			CancellationToken.None);

		preview.Conflicts.Should().BeNull();
		preview.IsNoOp.Should().BeFalse();
		// cardOnTarget is listed but already home, so only one card moves. The target's
		// own transaction stays put and must not inflate the count.
		preview.CardsToMove.Should().Be(1);
		preview.TransactionsToRepoint.Should().Be(1);
		// Counted separately: trashed transactions are invisible outside the recycle bin
		// and the merge moves them all the same.
		preview.TrashedTransactionsToRepoint.Should().Be(1);
		preview.AccountsToRemove.Should().ContainSingle()
			.Which.Should().BeEquivalentTo(new MergeCardsPreviewAccount(source.Id, source.Name));

		// Nothing was written: no repointing, no deletes, no audit trail.
		using ApplicationDbContext assert = CreateContext();
		(await assert.Accounts.AsNoTracking().CountAsync()).Should().Be(2);
		(await assert.Cards.AsNoTracking().SingleAsync(c => c.Id == cardOnSource.Id))
			.AccountId.Should().Be(source.Id);
		(await assert.Transactions.IgnoreQueryFilters().IgnoreAutoIncludes().AsNoTracking()
			.CountAsync(t => t.Card!.AccountId == source.Id)).Should().Be(2);
		(await assert.AuditLogs.AsNoTracking().CountAsync(a => a.Action == AuditAction.Merge))
			.Should().Be(0);
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_WithNothingToDo_ReportsANoOp()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = target.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.Add(target);
			seed.Cards.Add(card);
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			target.Id, [card.Id], null, CancellationToken.None);

		preview.IsNoOp.Should().BeTrue();
		preview.AccountsToRemove.Should().BeEmpty();
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_NamesTheYnabMappingThatWouldSurvive()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.AccountId = source.Id;

		YnabAccountMappingEntity sourceMapping = new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = source.Id,
			YnabAccountId = "ynab-1",
			YnabAccountName = "Source YNAB",
			YnabBudgetId = "budget-1",
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(card);
			seed.YnabAccountMappings.Add(sourceMapping);
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			target.Id, [card.Id], null, CancellationToken.None);

		// Which mapping survives was previously only ever surfaced when there was a
		// conflict, so an uncontested move happened silently.
		preview.SurvivingYnabMapping.Should().NotBeNull();
		preview.SurvivingYnabMapping!.YnabAccountName.Should().Be("Source YNAB");
		preview.SurvivingYnabMapping.FromAccountName.Should().Be(source.Name);
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_ReportsEveryDestinationScopedMappingThatWouldMove()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity sourceCard = CardEntityGenerator.Generate();
		sourceCard.AccountId = source.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.Add(sourceCard);
			seed.YnabAccountMappings.AddRange(
				BuildMapping(source.Id, "source-A", "Source A", "budget-A"),
				BuildMapping(source.Id, "source-B", "Source B", "budget-B"));
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			target.Id, [sourceCard.Id], null, CancellationToken.None);

		preview.Conflicts.Should().BeNull();
		preview.YnabMappingsToMove.Should().Be(2);
		preview.SurvivingYnabMapping.Should().BeNull("a singular survivor cannot represent two destination mappings");
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_WithConflictingMappings_ReportsTheConflictInsteadOfAnImpact()
	{
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.YnabAccountMappings.AddRange(
				BuildMapping(source1.Id, "ynab-1", "Source1 YNAB"),
				BuildMapping(source2.Id, "ynab-2", "Source2 YNAB"));
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			target.Id, [card1.Id, card2.Id], null, CancellationToken.None);

		// The merge cannot run until a winner is nominated, so promising an impact would
		// describe something that is not going to happen.
		preview.Conflicts.Should().HaveCount(2);
		preview.IsNoOp.Should().BeFalse();
		preview.CardsToMove.Should().Be(0);
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_WithPartialSourceAccount_ThrowsJustAsTheMergeWould()
	{
		// A preview that answered where the merge throws would promise an outcome that
		// cannot be delivered — worse than no preview at all.
		AccountEntity target = AccountEntityGenerator.Generate();
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity selected = CardEntityGenerator.Generate();
		CardEntity leftBehind = CardEntityGenerator.Generate();
		selected.AccountId = source.Id;
		leftBehind.AccountId = source.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(target, source);
			seed.Cards.AddRange(selected, leftBehind);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.PreviewMergeCardsAsync(
			target.Id, [selected.Id], null, CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage(AccountMergeService.PartialSourceAccountMerge + "*");
	}

	// RECEIPTS-902. The merge dialog's "New account" mode used to create the target account
	// before submitting, so a merge rejected afterwards left an account owning nothing and
	// no way to find it. Previewing against a target that does not exist yet is what lets
	// the account be created only once the selection is known to be good.
	[Fact]
	public async Task PreviewMergeCardsAsync_WithNoTargetYet_TreatsEveryCardsAccountAsASource()
	{
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;
		TransactionEntity tx = TransactionEntityGenerator.Generate(cardId: card1.Id);

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.Transactions.Add(tx);
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			targetAccountId: null,
			[card1.Id, card2.Id],
			null,
			CancellationToken.None);

		// A target that does not exist holds no cards, so nothing is already "home".
		preview.CardsToMove.Should().Be(2);
		preview.TransactionsToRepoint.Should().Be(1);
		preview.AccountsToRemove.Select(a => a.Id).Should().BeEquivalentTo([source1.Id, source2.Id]);
		preview.Conflicts.Should().BeNull();
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_WithNoTargetYet_StillRejectsAPartialSourceAccount()
	{
		// The point of previewing before creating is to catch the rejections. If the
		// hypothetical-target path skipped them, the account would still be created and
		// the merge would still fail — exactly the sequence this is meant to prevent.
		AccountEntity source = AccountEntityGenerator.Generate();
		CardEntity selected = CardEntityGenerator.Generate();
		CardEntity leftBehind = CardEntityGenerator.Generate();
		selected.AccountId = source.Id;
		leftBehind.AccountId = source.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.Add(source);
			seed.Cards.AddRange(selected, leftBehind);
			await seed.SaveChangesAsync();
		}

		Func<Task> act = () => _service.PreviewMergeCardsAsync(
			targetAccountId: null, [selected.Id], null, CancellationToken.None);

		await act.Should().ThrowAsync<ArgumentException>()
			.WithMessage(AccountMergeService.PartialSourceAccountMerge + "*");
	}

	[Fact]
	public async Task PreviewMergeCardsAsync_WithNoTargetYet_StillReportsAYnabConflict()
	{
		AccountEntity source1 = AccountEntityGenerator.Generate();
		AccountEntity source2 = AccountEntityGenerator.Generate();
		CardEntity card1 = CardEntityGenerator.Generate();
		CardEntity card2 = CardEntityGenerator.Generate();
		card1.AccountId = source1.Id;
		card2.AccountId = source2.Id;

		using (ApplicationDbContext seed = CreateContext())
		{
			seed.Accounts.AddRange(source1, source2);
			seed.Cards.AddRange(card1, card2);
			seed.YnabAccountMappings.AddRange(
				BuildMapping(source1.Id, "ynab-1", "Source1 YNAB"),
				BuildMapping(source2.Id, "ynab-2", "Source2 YNAB"));
			await seed.SaveChangesAsync();
		}

		MergeCardsPreview preview = await _service.PreviewMergeCardsAsync(
			targetAccountId: null, [card1.Id, card2.Id], null, CancellationToken.None);

		preview.Conflicts.Should().HaveCount(2);
	}

	private static YnabAccountMappingEntity BuildMapping(
		Guid accountId,
		string ynabAccountId,
		string ynabAccountName,
		string budgetId = "budget-1") =>
		new()
		{
			Id = Guid.NewGuid(),
			ReceiptsAccountId = accountId,
			YnabAccountId = ynabAccountId,
			YnabAccountName = ynabAccountName,
			YnabBudgetId = budgetId,
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

	private sealed class TestFactory(
		DbContextOptions<ApplicationDbContext> options,
		Application.Interfaces.Services.ICurrentUserAccessor accessor)
		: IDbContextFactory<ApplicationDbContext>
	{
		public ApplicationDbContext CreateDbContext() => new(options, accessor);
	}

	private sealed class SnapshotMutationFactory(
		DbContextOptions<ApplicationDbContext> options,
		Application.Interfaces.Services.ICurrentUserAccessor accessor,
		Action mutateBeforeTransactionalSnapshot)
		: IDbContextFactory<ApplicationDbContext>
	{
		private int _createCount;

		public ApplicationDbContext CreateDbContext()
		{
			_createCount++;
			if (_createCount == 2)
			{
				mutateBeforeTransactionalSnapshot();
			}

			return new ApplicationDbContext(options, accessor);
		}
	}
}
