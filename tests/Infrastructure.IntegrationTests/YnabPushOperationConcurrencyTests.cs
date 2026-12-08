using System.Transactions;
using Common;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.IntegrationTests.Fixtures;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using SampleData.Entities;

namespace Infrastructure.IntegrationTests;

[Trait("Category", "Integration")]
[Trait("Prerequisite", "Postgres")]
public class YnabPushOperationConcurrencyTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
	[Fact]
	public async Task GetOrCreatePushOperation_ConcurrentSameRemoteIdentityForDifferentTransactions_AllowsOneWinner()
	{
		(Guid _, Guid firstTransactionId, Guid secondTransactionId) = await SeedReceiptWithTwoTransactionsAsync();
		YnabSyncRecordEntity first = Operation(firstTransactionId, "shared-import", "payload-first", "hash-first");
		YnabSyncRecordEntity second = Operation(secondTransactionId, "shared-import", "payload-second", "hash-second");

		Exception?[] errors = await Task.WhenAll(
			Record.ExceptionAsync(() => Repository().GetOrCreateAsync(first, CancellationToken.None)),
			Record.ExceptionAsync(() => Repository().GetOrCreateAsync(second, CancellationToken.None)));

		errors.Count(error => error is null).Should().Be(1);
		errors.OfType<DbUpdateException>().Should().ContainSingle();
		await using ApplicationDbContext read = fixture.CreateDbContext();
		(await read.YnabSyncRecords.IgnoreQueryFilters().CountAsync(row =>
			row.YnabBudgetId == "budget-operation-tests" &&
			row.YnabAccountId == "account-1" &&
			row.ImportId == "shared-import")).Should().Be(1);
	}

	[Fact]
	public async Task GetPushOperationIdentitiesByReceipt_IncludesTombstonedOperations()
	{
		(Guid receiptId, Guid transactionId, Guid _) = await SeedReceiptWithTwoTransactionsAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "reserved-after-delete", "payload", "hash"), CancellationToken.None);
		await using (ApplicationDbContext delete = fixture.CreateDbContext())
		{
			await delete.YnabSyncRecords.Where(row => row.Id == prepared.Record.Id)
				.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.DeletedAt, DateTimeOffset.UtcNow));
		}

		List<YnabSyncRecordEntity> identities = await repository.GetPushOperationIdentitiesByReceiptAsync(
			receiptId, "budget-operation-tests", CancellationToken.None);

		identities.Should().ContainSingle().Which.ImportId.Should().Be("reserved-after-delete");
		identities[0].DeletedAt.Should().NotBeNull();
	}

	[Fact]
	public async Task GetOrCreatePushOperation_ConcurrentDifferentPayloads_PersistsOneImmutableWinner()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository firstRepository = Repository();
		YnabSyncRecordRepository secondRepository = Repository();
		YnabSyncRecordEntity first = Operation(transactionId, "import-original", "payload-original", "hash-original");
		YnabSyncRecordEntity second = Operation(transactionId, "import-edited", "payload-edited", "hash-edited");

		PreparedYnabPushOperation[] results = await Task.WhenAll(
			firstRepository.GetOrCreateAsync(first, CancellationToken.None),
			secondRepository.GetOrCreateAsync(second, CancellationToken.None));

		results.Should().ContainSingle(result => result.Created);
		results.Select(result => result.Record.Id).Distinct().Should().ContainSingle();
		results.Select(result => result.Record.ImportId).Distinct().Should().ContainSingle();
		results.Select(result => result.Record.RequestPayloadJson).Distinct().Should().ContainSingle();
		await using ApplicationDbContext read = fixture.CreateDbContext();
		YnabSyncRecordEntity stored = await read.YnabSyncRecords
			.AsNoTracking()
			.SingleAsync(row => row.LocalTransactionId == transactionId);
		stored.ImportId.Should().Be(results[0].Record.ImportId);
		stored.RequestPayloadJson.Should().Be(results[0].Record.RequestPayloadJson);
		stored.PayloadHash.Should().Be(results[0].Record.PayloadHash);
	}

	[Fact]
	public async Task TryClaimPushOperation_ConcurrentClaims_HasOneWinnerAndTokenGuardsCompletion()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-1", "payload-1", "hash-1"), CancellationToken.None);
		Guid firstToken = Guid.NewGuid();
		Guid secondToken = Guid.NewGuid();
		DateTimeOffset now = DateTimeOffset.UtcNow;

		YnabSyncRecordEntity?[] claims = await Task.WhenAll(
			Repository().TryClaimPushOperationAsync(prepared.Record.Id, firstToken, now, now.AddMinutes(-5), CancellationToken.None),
			Repository().TryClaimPushOperationAsync(prepared.Record.Id, secondToken, now, now.AddMinutes(-5), CancellationToken.None));

		claims.Count(claim => claim is not null).Should().Be(1);
		YnabSyncRecordEntity winner = claims.Single(claim => claim is not null)!;
		Guid winningToken = winner.ClaimToken!.Value;
		Guid losingToken = winningToken == firstToken ? secondToken : firstToken;
		(await repository.CompletePushOperationAsync(
			prepared.Record.Id, losingToken, YnabSyncStatus.Synced, "wrong", null,
			now.AddSeconds(1), CancellationToken.None)).Should().BeFalse();
		(await repository.CompletePushOperationAsync(
			prepared.Record.Id, winningToken, YnabSyncStatus.Unknown, null, "response lost",
			now.AddSeconds(2), CancellationToken.None)).Should().BeTrue();

		await using ApplicationDbContext read = fixture.CreateDbContext();
		YnabSyncRecordEntity stored = await read.YnabSyncRecords.AsNoTracking()
			.SingleAsync(row => row.Id == prepared.Record.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Unknown);
		stored.LastError.Should().Be("response lost");
		stored.ClaimToken.Should().BeNull();
		stored.AttemptCount.Should().Be(1);
	}

	[Fact]
	public async Task TryClaimPushOperation_AmbientTransactionRollback_LeavesOperationUnclaimed()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-rollback", "payload-rollback", "hash-rollback"),
			CancellationToken.None);

		using (TransactionScope transaction = new(TransactionScopeAsyncFlowOption.Enabled))
		{
			YnabSyncRecordEntity? claimed = await repository.TryClaimPushOperationAsync(
				prepared.Record.Id, Guid.NewGuid(), DateTimeOffset.UtcNow,
				DateTimeOffset.UtcNow.AddMinutes(-5), CancellationToken.None);
			claimed.Should().NotBeNull();
			// Deliberately do not complete the ambient transaction.
		}

		await using ApplicationDbContext read = fixture.CreateDbContext();
		YnabSyncRecordEntity stored = await read.YnabSyncRecords.AsNoTracking()
			.SingleAsync(row => row.Id == prepared.Record.Id);
		stored.ClaimToken.Should().BeNull();
		stored.ClaimedAtUtc.Should().BeNull();
		stored.LastAttemptAtUtc.Should().BeNull();
		stored.AttemptCount.Should().Be(0);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Pending);
	}

	[Fact]
	public async Task TryClaimPushOperation_ActiveLeaseRejectsRetry_ButExpiredLeaseCanResume()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-lease", "payload-lease", "hash-lease"),
			CancellationToken.None);
		DateTimeOffset firstAttempt = DateTimeOffset.UtcNow;
		Guid firstToken = Guid.NewGuid();
		(await repository.TryClaimPushOperationAsync(
			prepared.Record.Id, firstToken, firstAttempt, firstAttempt.AddMinutes(-2),
			CancellationToken.None)).Should().NotBeNull();

		YnabSyncRecordEntity? conflicting = await Repository().TryClaimPushOperationAsync(
			prepared.Record.Id, Guid.NewGuid(), firstAttempt.AddSeconds(30), firstAttempt.AddMinutes(-1),
			CancellationToken.None);
		Guid resumedToken = Guid.NewGuid();
		YnabSyncRecordEntity? resumed = await Repository().TryClaimPushOperationAsync(
			prepared.Record.Id, resumedToken, firstAttempt.AddMinutes(3), firstAttempt.AddMinutes(1),
			CancellationToken.None);

		conflicting.Should().BeNull();
		resumed.Should().NotBeNull();
		resumed!.ClaimToken.Should().Be(resumedToken);
		resumed.AttemptCount.Should().Be(2);
	}

	[Fact]
	public async Task TryClaimPushOperation_UnknownPredecessor_KeepsUnknownAndItsEvidence()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-unknown", "payload-unknown", "hash-unknown"), CancellationToken.None);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid firstToken = Guid.NewGuid();
		(await repository.TryClaimPushOperationAsync(
			prepared.Record.Id, firstToken, now, now.AddMinutes(-2), CancellationToken.None)).Should().NotBeNull();
		(await repository.CompletePushOperationAsync(
			prepared.Record.Id, firstToken, YnabSyncStatus.Unknown, null, "response lost",
			now.AddSeconds(1), CancellationToken.None)).Should().BeTrue();

		YnabSyncRecordEntity? reclaimed = await repository.TryClaimPushOperationAsync(
			prepared.Record.Id, Guid.NewGuid(), now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None);

		reclaimed.Should().NotBeNull();
		reclaimed!.SyncStatus.Should().Be(YnabSyncStatus.Unknown);
		reclaimed.LastError.Should().Be("response lost");
		YnabSyncRecordEntity stored = await ReadAsync(prepared.Record.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Unknown);
		stored.LastError.Should().Be("response lost");
		stored.AttemptCount.Should().Be(2);
	}

	[Fact]
	public async Task TryClaimPushOperation_FailedPredecessor_ResetsToPendingAndClearsError()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-failed", "payload-failed", "hash-failed"), CancellationToken.None);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid firstToken = Guid.NewGuid();
		(await repository.TryClaimPushOperationAsync(
			prepared.Record.Id, firstToken, now, now.AddMinutes(-2), CancellationToken.None)).Should().NotBeNull();
		(await repository.CompletePushOperationAsync(
			prepared.Record.Id, firstToken, YnabSyncStatus.Failed, null, "rejected",
			now.AddSeconds(1), CancellationToken.None)).Should().BeTrue();

		YnabSyncRecordEntity? reclaimed = await repository.TryClaimPushOperationAsync(
			prepared.Record.Id, Guid.NewGuid(), now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None);

		reclaimed.Should().NotBeNull();
		reclaimed!.SyncStatus.Should().Be(YnabSyncStatus.Pending);
		reclaimed.LastError.Should().BeNull();
	}

	[Fact]
	public async Task ReplaceFailedPushRequest_FailedUnclaimed_ReplacesRequestAndKeepsImportId()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-rebuild", "payload-rejected", "hash-rejected"), CancellationToken.None);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid token = Guid.NewGuid();
		await repository.TryClaimPushOperationAsync(prepared.Record.Id, token, now, now.AddMinutes(-2), CancellationToken.None);
		await repository.CompletePushOperationAsync(
			prepared.Record.Id, token, YnabSyncStatus.Failed, null, "rejected", now.AddSeconds(1), CancellationToken.None);

		bool replaced = await repository.ReplaceFailedPushRequestAsync(
			prepared.Record.Id, "import-rebuild", "account-relinked", "payload-rebuilt", "hash-rebuilt", "source-rebuilt",
			now.AddSeconds(2), CancellationToken.None);

		replaced.Should().BeTrue();
		YnabSyncRecordEntity stored = await ReadAsync(prepared.Record.Id);
		stored.ImportId.Should().Be("import-rebuild");
		stored.YnabAccountId.Should().Be("account-relinked");
		stored.RequestPayloadJson.Should().Be("payload-rebuilt");
		stored.PayloadHash.Should().Be("hash-rebuilt");
		stored.SourceVersion.Should().Be("source-rebuilt");
		stored.SyncStatus.Should().Be(YnabSyncStatus.Failed);
		stored.AttemptCount.Should().Be(1);
	}

	[Fact]
	public async Task ReplaceFailedPushRequest_PendingClaimedOrOtherImportId_IsRefused()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, "import-guarded", "payload-original", "hash-original"), CancellationToken.None);
		DateTimeOffset now = DateTimeOffset.UtcNow;

		bool pending = await repository.ReplaceFailedPushRequestAsync(
			prepared.Record.Id, "import-guarded", "account-2", "payload-new", "hash-new", "source-new", now, CancellationToken.None);

		Guid token = Guid.NewGuid();
		await repository.TryClaimPushOperationAsync(prepared.Record.Id, token, now, now.AddMinutes(-2), CancellationToken.None);
		await repository.CompletePushOperationAsync(
			prepared.Record.Id, token, YnabSyncStatus.Failed, null, "rejected", now.AddSeconds(1), CancellationToken.None);
		bool otherImportId = await repository.ReplaceFailedPushRequestAsync(
			prepared.Record.Id, "import-other", "account-2", "payload-new", "hash-new", "source-new", now, CancellationToken.None);

		await repository.TryClaimPushOperationAsync(prepared.Record.Id, Guid.NewGuid(), now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None);
		await using (ApplicationDbContext fail = fixture.CreateDbContext())
		{
			await fail.YnabSyncRecords.Where(row => row.Id == prepared.Record.Id)
				.ExecuteUpdateAsync(setters => setters.SetProperty(row => row.SyncStatus, YnabSyncStatus.Failed));
		}
		bool claimed = await repository.ReplaceFailedPushRequestAsync(
			prepared.Record.Id, "import-guarded", "account-2", "payload-new", "hash-new", "source-new", now, CancellationToken.None);

		pending.Should().BeFalse();
		otherImportId.Should().BeFalse();
		claimed.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(prepared.Record.Id);
		stored.RequestPayloadJson.Should().Be("payload-original");
		stored.PayloadHash.Should().Be("hash-original");
	}

	private async Task<(YnabSyncRecordRepository Repository, Guid RecordId)> SeedUnknownPushAsync(Guid transactionId, string importId)
	{
		YnabSyncRecordRepository repository = Repository();
		PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
			Operation(transactionId, importId, "payload", "hash"), CancellationToken.None);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid token = Guid.NewGuid();
		await repository.TryClaimPushOperationAsync(prepared.Record.Id, token, now, now.AddMinutes(-2), CancellationToken.None);
		await repository.CompletePushOperationAsync(
			prepared.Record.Id, token, YnabSyncStatus.Unknown, null, "response lost", now, CancellationToken.None);
		return (repository, prepared.Record.Id);
	}

	[Fact]
	public async Task SettleUnknownPush_UnknownUnclaimed_BindsOnceAndThenRefuses()
	{
		Guid transactionId = await SeedTransactionAsync();
		(YnabSyncRecordRepository repository, Guid recordId) = await SeedUnknownPushAsync(transactionId, "import-settle");
		DateTimeOffset now = DateTimeOffset.UtcNow;

		bool first = await repository.SettleUnknownPushAsync(
			recordId, YnabSyncStatus.Synced, "yt-settled", null, now, now.AddMinutes(-2), CancellationToken.None);
		bool again = await repository.SettleUnknownPushAsync(
			recordId, YnabSyncStatus.Failed, null, "late", now, now.AddMinutes(-2), CancellationToken.None);

		first.Should().BeTrue();
		again.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(recordId);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		stored.YnabTransactionId.Should().Be("yt-settled");
		stored.LastError.Should().BeNull();
		stored.SyncedAtUtc.Should().NotBeNull();
	}

	[Fact]
	public async Task SettleUnknownPush_ClaimedByAPush_IsRefused()
	{
		Guid transactionId = await SeedTransactionAsync();
		(YnabSyncRecordRepository repository, Guid recordId) = await SeedUnknownPushAsync(transactionId, "import-held");
		DateTimeOffset now = DateTimeOffset.UtcNow;
		await repository.TryClaimPushOperationAsync(recordId, Guid.NewGuid(), now, now.AddMinutes(-2), CancellationToken.None);

		bool settled = await repository.SettleUnknownPushAsync(
			recordId, YnabSyncStatus.Failed, null, "not in YNAB", now, now.AddMinutes(-2), CancellationToken.None);

		settled.Should().BeFalse();
		(await ReadAsync(recordId)).SyncStatus.Should().Be(YnabSyncStatus.Unknown);
	}

	[Fact]
	public async Task RemoveUnknownLegacyPush_OnlyRemovesAnUnknownRowWithoutASavedRequest()
	{
		Guid legacyTransaction = await SeedTransactionAsync();
		YnabSyncRecordEntity legacy = await InsertAsync(Legacy(legacyTransaction, YnabSyncStatus.Unknown));
		Guid trackedTransaction = await SeedTransactionAsync();
		(YnabSyncRecordRepository repository, Guid trackedId) = await SeedUnknownPushAsync(trackedTransaction, "import-tracked");
		DateTimeOffset now = DateTimeOffset.UtcNow;

		bool legacyRemoved = await repository.RemoveUnknownLegacyPushAsync(legacy.Id, now, now.AddMinutes(-2), CancellationToken.None);
		bool trackedRemoved = await repository.RemoveUnknownLegacyPushAsync(trackedId, now, now.AddMinutes(-2), CancellationToken.None);

		legacyRemoved.Should().BeTrue();
		trackedRemoved.Should().BeFalse();
		(await ReadAsync(legacy.Id)).DeletedAt.Should().NotBeNull();
		(await ReadAsync(trackedId)).DeletedAt.Should().BeNull();
	}

	[Fact]
	public async Task GetYnabTransactionIdsBoundToOthers_ExcludesThePaymentItself()
	{
		Guid mine = await SeedTransactionAsync();
		Guid other = await SeedTransactionAsync();
		(YnabSyncRecordRepository repository, Guid mineId) = await SeedUnknownPushAsync(mine, "import-mine");
		(_, Guid otherId) = await SeedUnknownPushAsync(other, "import-other");
		DateTimeOffset now = DateTimeOffset.UtcNow;
		await repository.SettleUnknownPushAsync(mineId, YnabSyncStatus.Synced, "yt-mine", null, now, now.AddMinutes(-2), CancellationToken.None);
		await repository.SettleUnknownPushAsync(otherId, YnabSyncStatus.Synced, "yt-other", null, now, now.AddMinutes(-2), CancellationToken.None);

		List<string> bound = await repository.GetYnabTransactionIdsBoundToOthersAsync(
			"budget-operation-tests", ["yt-mine", "yt-other", "yt-free"], mine, CancellationToken.None);

		bound.Should().BeEquivalentTo(["yt-other"]);
	}

	[Fact]
	public async Task GetBindings_ReturnsEveryPaymentBoundToTheRequestedYnabTransactions()
	{
		Guid first = await SeedTransactionAsync();
		Guid second = await SeedTransactionAsync();
		YnabSyncRecordRepository repository = Repository();
		DateTimeOffset now = DateTimeOffset.UtcNow;
		foreach ((Guid transactionId, string importId, string ynabId) in new[] { (first, "import-b1", "yt-bound-1"), (second, "import-b2", "yt-bound-2") })
		{
			PreparedYnabPushOperation prepared = await repository.GetOrCreateAsync(
				Operation(transactionId, importId, "payload", "hash"), CancellationToken.None);
			Guid token = Guid.NewGuid();
			await repository.TryClaimPushOperationAsync(prepared.Record.Id, token, now, now.AddMinutes(-2), CancellationToken.None);
			await repository.CompletePushOperationAsync(prepared.Record.Id, token, YnabSyncStatus.Synced, ynabId, null, now, CancellationToken.None);
		}

		List<(string YnabTransactionId, Guid LocalTransactionId)> bindings = await repository.GetBindingsAsync(
			"budget-operation-tests", ["yt-bound-1", "yt-unbound"], CancellationToken.None);

		bindings.Should().BeEquivalentTo([("yt-bound-1", first)]);
	}

	[Fact]
	public async Task MarkLegacyPushOperationUnknown_UnclaimedLegacyRow_WritesOnceThenIsIdempotent()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity legacy = await InsertAsync(Legacy(transactionId, YnabSyncStatus.Failed));
		DateTimeOffset now = DateTimeOffset.UtcNow;

		bool first = await Repository().MarkLegacyPushOperationUnknownAsync(legacy.Id, "legacy", now, CancellationToken.None);
		bool repeat = await Repository().MarkLegacyPushOperationUnknownAsync(legacy.Id, "legacy", now, CancellationToken.None);

		first.Should().BeTrue();
		repeat.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(legacy.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Unknown);
		stored.LastError.Should().Be("legacy");
	}

	[Fact]
	public async Task MarkLegacyPushOperationUnknown_SyncedRow_IsRefused()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity row = Legacy(transactionId, YnabSyncStatus.Synced);
		row.SyncedAtUtc = DateTimeOffset.UtcNow;
		YnabSyncRecordEntity legacy = await InsertAsync(row);

		bool written = await Repository().MarkLegacyPushOperationUnknownAsync(
			legacy.Id, "legacy", DateTimeOffset.UtcNow, CancellationToken.None);

		written.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(legacy.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		stored.LastError.Should().BeNull();
	}

	[Fact]
	public async Task MarkLegacyPushOperationUnknown_ClaimedRow_IsRefused()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity row = Legacy(transactionId, YnabSyncStatus.Pending);
		row.ClaimToken = Guid.NewGuid();
		row.ClaimedAtUtc = DateTimeOffset.UtcNow;
		YnabSyncRecordEntity legacy = await InsertAsync(row);

		bool written = await Repository().MarkLegacyPushOperationUnknownAsync(
			legacy.Id, "legacy", DateTimeOffset.UtcNow, CancellationToken.None);

		written.Should().BeFalse();
		(await ReadAsync(legacy.Id)).SyncStatus.Should().Be(YnabSyncStatus.Pending);
	}

	[Fact]
	public async Task TryClaimMemoUpdate_ConcurrentClaims_HasOneWinnerAndOnlyWinnerCompletes()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity memo = await InsertAsync(Memo(transactionId));
		Guid firstToken = Guid.NewGuid();
		Guid secondToken = Guid.NewGuid();
		DateTimeOffset now = DateTimeOffset.UtcNow;

		bool[] claims = await Task.WhenAll(
			Repository().TryClaimMemoUpdateAsync(memo.Id, firstToken, now, now.AddMinutes(-2), CancellationToken.None),
			Repository().TryClaimMemoUpdateAsync(memo.Id, secondToken, now, now.AddMinutes(-2), CancellationToken.None));

		claims.Count(claimed => claimed).Should().Be(1);
		Guid winningToken = claims[0] ? firstToken : secondToken;
		Guid losingToken = claims[0] ? secondToken : firstToken;
		YnabSyncRecordEntity claimedRow = await ReadAsync(memo.Id);
		claimedRow.ClaimToken.Should().Be(winningToken);
		claimedRow.AttemptCount.Should().Be(1);
		claimedRow.SyncStatus.Should().Be(YnabSyncStatus.Pending);
		(await Repository().CompleteMemoUpdateAsync(
			memo.Id, losingToken, YnabSyncStatus.Failed, null, "loser", now.AddSeconds(1), CancellationToken.None))
			.Should().BeFalse();
		(await Repository().CompleteMemoUpdateAsync(
			memo.Id, winningToken, YnabSyncStatus.Synced, "remote-1", null, now.AddSeconds(2), CancellationToken.None))
			.Should().BeTrue();

		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		stored.YnabTransactionId.Should().Be("remote-1");
		stored.SyncedAtUtc.Should().NotBeNull();
		stored.ClaimToken.Should().BeNull();
		stored.ClaimedAtUtc.Should().BeNull();
	}

	[Fact]
	public async Task CompleteMemoUpdate_StaleTokenAfterLeaseTakeover_IsRefused()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity memo = await InsertAsync(Memo(transactionId));
		DateTimeOffset start = DateTimeOffset.UtcNow;
		Guid staleToken = Guid.NewGuid();
		Guid currentToken = Guid.NewGuid();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, staleToken, start, start.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, Guid.NewGuid(), start.AddSeconds(30), start.AddMinutes(-1), CancellationToken.None))
			.Should().BeFalse("the first lease is still active");
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, currentToken, start.AddMinutes(3), start.AddMinutes(1), CancellationToken.None))
			.Should().BeTrue("an expired lease can be taken over");

		bool staleCompleted = await Repository().CompleteMemoUpdateAsync(
			memo.Id, staleToken, YnabSyncStatus.Synced, "stale", null, start.AddMinutes(4), CancellationToken.None);

		staleCompleted.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.ClaimToken.Should().Be(currentToken);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Pending);
		stored.YnabTransactionId.Should().BeNull();
		stored.AttemptCount.Should().Be(2);
	}

	[Fact]
	public async Task CompleteMemoUpdate_FailedAfterSynced_RecordsTheFailureAndKeepsTheBinding()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity memo = await InsertAsync(Memo(transactionId));
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid firstToken = Guid.NewGuid();
		Guid secondToken = Guid.NewGuid();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, firstToken, now, now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();
		(await Repository().CompleteMemoUpdateAsync(
			memo.Id, firstToken, YnabSyncStatus.Synced, "remote-1", null, now.AddSeconds(1), CancellationToken.None))
			.Should().BeTrue();
		DateTimeOffset? syncedAt = (await ReadAsync(memo.Id)).SyncedAtUtc;
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, secondToken, now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();

		// The second claim holder read YNAB under its claim, so its failure is the true outcome.
		bool completed = await Repository().CompleteMemoUpdateAsync(
			memo.Id, secondToken, YnabSyncStatus.Failed, null, "late failure", now.AddSeconds(3), CancellationToken.None);

		completed.Should().BeTrue("a matching token always releases its claim");
		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Failed);
		stored.LastError.Should().Be("late failure");
		stored.YnabTransactionId.Should().Be("remote-1");
		stored.SyncedAtUtc.Should().Be(syncedAt);
		stored.ClaimToken.Should().BeNull();
		stored.ClaimedAtUtc.Should().BeNull();
		(await Repository().TryClaimMemoUpdateAsync(
			memo.Id, Guid.NewGuid(), now.AddSeconds(4), now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue("the released claim must not leave a stuck lease");
	}

	[Theory]
	[InlineData("remote-1", null)]
	[InlineData("remote-other", "remote-other")]
	public async Task CompleteMemoUpdateNotFound_ClearsOnlyABindingToTheMissingTransaction(string boundId, string? expectedBinding)
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity memo = await InsertAsync(Memo(transactionId));
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid firstToken = Guid.NewGuid();
		Guid secondToken = Guid.NewGuid();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, firstToken, now, now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();
		(await Repository().CompleteMemoUpdateAsync(
			memo.Id, firstToken, YnabSyncStatus.Synced, boundId, null, now.AddSeconds(1), CancellationToken.None))
			.Should().BeTrue();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, secondToken, now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();

		bool completed = await Repository().CompleteMemoUpdateNotFoundAsync(
			memo.Id, secondToken, "remote-1", "YNAB transaction not found.", now.AddSeconds(3), CancellationToken.None);

		completed.Should().BeTrue();
		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Failed);
		stored.LastError.Should().Be("YNAB transaction not found.");
		stored.YnabTransactionId.Should().Be(expectedBinding);
		stored.ClaimToken.Should().BeNull();
		stored.ClaimedAtUtc.Should().BeNull();
	}

	[Fact]
	public async Task CompleteMemoUpdateNotFound_StaleToken_ChangesNothing()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity memo = await InsertAsync(Memo(transactionId));
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid token = Guid.NewGuid();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, token, now, now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();
		(await Repository().CompleteMemoUpdateAsync(
			memo.Id, token, YnabSyncStatus.Synced, "remote-1", null, now.AddSeconds(1), CancellationToken.None))
			.Should().BeTrue();

		bool completed = await Repository().CompleteMemoUpdateNotFoundAsync(
			memo.Id, Guid.NewGuid(), "remote-1", "YNAB transaction not found.", now.AddSeconds(2), CancellationToken.None);

		completed.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		stored.YnabTransactionId.Should().Be("remote-1");
	}

	[Fact]
	public async Task ReleaseMemoUpdateClaim_MatchingToken_ClearsClaimAndKeepsRecordedOutcome()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity row = Memo(transactionId);
		row.SyncStatus = YnabSyncStatus.Failed;
		row.LastError = "earlier failure";
		row.YnabTransactionId = "remote-1";
		YnabSyncRecordEntity memo = await InsertAsync(row);
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid token = Guid.NewGuid();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, token, now, now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();

		bool released = await Repository().ReleaseMemoUpdateClaimAsync(memo.Id, token, now.AddSeconds(1), CancellationToken.None);

		released.Should().BeTrue();
		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.ClaimToken.Should().BeNull();
		stored.ClaimedAtUtc.Should().BeNull();
		stored.SyncStatus.Should().Be(YnabSyncStatus.Failed);
		stored.LastError.Should().Be("earlier failure");
		stored.YnabTransactionId.Should().Be("remote-1");
		stored.SyncedAtUtc.Should().BeNull();
		stored.AttemptCount.Should().Be(1);
		stored.UpdatedAt.Should().BeCloseTo(now.AddSeconds(1), TimeSpan.FromMilliseconds(1));
		(await Repository().TryClaimMemoUpdateAsync(
			memo.Id, Guid.NewGuid(), now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue("a released claim does not hold its lease");
	}

	[Fact]
	public async Task ReleaseMemoUpdateClaim_WrongToken_ChangesNothing()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity memo = await InsertAsync(Memo(transactionId));
		DateTimeOffset now = DateTimeOffset.UtcNow;
		Guid token = Guid.NewGuid();
		(await Repository().TryClaimMemoUpdateAsync(memo.Id, token, now, now.AddMinutes(-2), CancellationToken.None))
			.Should().BeTrue();
		YnabSyncRecordEntity claimed = await ReadAsync(memo.Id);

		bool released = await Repository().ReleaseMemoUpdateClaimAsync(memo.Id, Guid.NewGuid(), now.AddSeconds(1), CancellationToken.None);

		released.Should().BeFalse();
		YnabSyncRecordEntity stored = await ReadAsync(memo.Id);
		stored.ClaimToken.Should().Be(token);
		stored.ClaimedAtUtc.Should().Be(claimed.ClaimedAtUtc);
		stored.UpdatedAt.Should().Be(claimed.UpdatedAt);
		stored.SyncStatus.Should().Be(claimed.SyncStatus);
		(await Repository().TryClaimMemoUpdateAsync(
			memo.Id, Guid.NewGuid(), now.AddSeconds(2), now.AddMinutes(-2), CancellationToken.None))
			.Should().BeFalse("the original claim is still held");
	}

	[Fact]
	public async Task GetOrCreate_ConcurrentSameMemoIdentity_BothReturnOneRow()
	{
		Guid transactionId = await SeedTransactionAsync();

		PreparedYnabPushOperation[] results = await Task.WhenAll(
			Repository().GetOrCreateAsync(Memo(transactionId), CancellationToken.None),
			Repository().GetOrCreateAsync(Memo(transactionId), CancellationToken.None));

		results.Should().ContainSingle(result => result.Created);
		results.Select(result => result.Record.Id).Distinct().Should().ContainSingle();
		results.Should().OnlyContain(result => result.Record.SyncType == YnabSyncType.MemoUpdate);
		await using ApplicationDbContext read = fixture.CreateDbContext();
		(await read.YnabSyncRecords.IgnoreQueryFilters().CountAsync(row =>
			row.LocalTransactionId == transactionId && row.SyncType == YnabSyncType.MemoUpdate))
			.Should().Be(1);
	}

	[Fact]
	public async Task GetOrCreate_MemoAndPushForSameTransaction_AreSeparateRows()
	{
		Guid transactionId = await SeedTransactionAsync();
		PreparedYnabPushOperation push = await Repository().GetOrCreateAsync(
			Operation(transactionId, "import-separate", "payload", "hash"), CancellationToken.None);

		PreparedYnabPushOperation memo = await Repository().GetOrCreateAsync(Memo(transactionId), CancellationToken.None);

		memo.Created.Should().BeTrue();
		memo.Record.Id.Should().NotBe(push.Record.Id);
		memo.Record.SyncType.Should().Be(YnabSyncType.MemoUpdate);
	}

	[Fact]
	public async Task TryClaimMemoUpdate_PushRow_IsRefused()
	{
		Guid transactionId = await SeedTransactionAsync();
		PreparedYnabPushOperation push = await Repository().GetOrCreateAsync(
			Operation(transactionId, "import-memo-guard", "payload", "hash"), CancellationToken.None);

		bool claimed = await Repository().TryClaimMemoUpdateAsync(
			push.Record.Id, Guid.NewGuid(), DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(-2), CancellationToken.None);

		claimed.Should().BeFalse();
		(await ReadAsync(push.Record.Id)).ClaimToken.Should().BeNull();
	}

	[Fact]
	public async Task SyncedRowWithoutSyncedAt_ViolatesCheckConstraint()
	{
		Guid transactionId = await SeedTransactionAsync();
		YnabSyncRecordEntity row = Memo(transactionId);
		row.SyncStatus = YnabSyncStatus.Synced;
		row.SyncedAtUtc = null;

		Func<Task> act = () => InsertAsync(row);

		DbUpdateException exception = (await act.Should().ThrowAsync<DbUpdateException>()).Which;
		exception.InnerException.Should().BeOfType<Npgsql.PostgresException>()
			.Which.ConstraintName.Should().Be("CK_YnabSyncRecords_SyncedAt");
	}

	private async Task<YnabSyncRecordEntity> InsertAsync(YnabSyncRecordEntity row)
	{
		await using ApplicationDbContext context = fixture.CreateDbContext();
		context.YnabSyncRecords.Add(row);
		await context.SaveChangesAsync();
		return row;
	}

	private async Task<YnabSyncRecordEntity> ReadAsync(Guid id)
	{
		await using ApplicationDbContext read = fixture.CreateDbContext();
		return await read.YnabSyncRecords.IgnoreQueryFilters().AsNoTracking().SingleAsync(row => row.Id == id);
	}

	private static YnabSyncRecordEntity Memo(Guid transactionId) => new()
	{
		Id = Guid.NewGuid(),
		LocalTransactionId = transactionId,
		YnabBudgetId = "budget-operation-tests",
		SyncType = YnabSyncType.MemoUpdate,
		SyncStatus = YnabSyncStatus.Pending,
		CreatedAt = DateTimeOffset.UtcNow,
		UpdatedAt = DateTimeOffset.UtcNow,
	};

	private static YnabSyncRecordEntity Legacy(Guid transactionId, YnabSyncStatus status) => new()
	{
		Id = Guid.NewGuid(),
		LocalTransactionId = transactionId,
		YnabBudgetId = "budget-operation-tests",
		SyncType = YnabSyncType.TransactionPush,
		SyncStatus = status,
		CreatedAt = DateTimeOffset.UtcNow,
		UpdatedAt = DateTimeOffset.UtcNow,
	};

	private YnabSyncRecordRepository Repository() => new(new ContextFactory(fixture.CreateOptions()));

	private async Task<Guid> SeedTransactionAsync()
	{
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		TransactionEntity transaction = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		await using ApplicationDbContext context = fixture.CreateDbContext();
		context.Accounts.Add(account);
		context.Cards.Add(card);
		context.Receipts.Add(receipt);
		await context.SaveChangesAsync();
		context.Transactions.Add(transaction);
		await context.SaveChangesAsync();
		return transaction.Id;
	}

	private async Task<(Guid ReceiptId, Guid FirstTransactionId, Guid SecondTransactionId)> SeedReceiptWithTwoTransactionsAsync()
	{
		AccountEntity account = AccountEntityGenerator.Generate();
		CardEntity card = CardEntityGenerator.Generate();
		card.Id = account.Id;
		card.AccountId = account.Id;
		ReceiptEntity receipt = ReceiptEntityGenerator.Generate();
		TransactionEntity first = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		TransactionEntity second = TransactionEntityGenerator.Generate(receipt.Id, account.Id);
		await using ApplicationDbContext context = fixture.CreateDbContext();
		context.AddRange(account, card, receipt);
		await context.SaveChangesAsync();
		context.AddRange(first, second);
		await context.SaveChangesAsync();
		return (receipt.Id, first.Id, second.Id);
	}

	private static YnabSyncRecordEntity Operation(
		Guid transactionId,
		string importId,
		string payload,
		string hash) => new()
		{
			Id = Guid.NewGuid(),
			LocalTransactionId = transactionId,
			YnabBudgetId = "budget-operation-tests",
			YnabAccountId = "account-1",
			ImportId = importId,
			RequestPayloadJson = payload,
			PayloadHash = hash,
			SourceVersion = "source-v1",
			SyncType = YnabSyncType.TransactionPush,
			SyncStatus = YnabSyncStatus.Pending,
			CreatedAt = DateTimeOffset.UtcNow,
			UpdatedAt = DateTimeOffset.UtcNow,
		};

	private sealed class ContextFactory(DbContextOptions<ApplicationDbContext> options)
		: IDbContextFactory<ApplicationDbContext>
	{
		public ApplicationDbContext CreateDbContext() => new(options);
	}
}
