using Application.Interfaces.Services;
using Application.Models.CommittedChanges;
using Application.Models.Ynab;
using Common;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Services;
using Moq;

namespace Infrastructure.Tests.Services;

public class YnabSyncRecordServiceTests
{
	private readonly Mock<IYnabSyncRecordRepository> _repositoryMock = new();
	private readonly Mock<ICommittedChangePublisher> _publisherMock = new();
	private readonly YnabSyncRecordService _service;

	private static readonly Guid Receipt1 = Guid.NewGuid();
	private static readonly Guid Receipt2 = Guid.NewGuid();
	private static readonly Guid Receipt3 = Guid.NewGuid();
	private const string SelectedBudgetId = "budget-1";

	public YnabSyncRecordServiceTests()
	{
		_service = new YnabSyncRecordService(_repositoryMock.Object, _publisherMock.Object, TimeProvider.System);
	}

	[Fact]
	public async Task CreateAsync_PublishesCreatedRecord()
	{
		Guid id = Guid.NewGuid();
		_repositoryMock.Setup(r => r.GetOrCreateAsync(It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordEntity row, CancellationToken _) =>
			{
				row.Id = id;
				return new PreparedYnabPushOperation(row, true);
			});

		YnabSyncRecordDto created = await _service.CreateAsync(Guid.NewGuid(), "budget", YnabSyncType.MemoUpdate, CancellationToken.None);

		created.Id.Should().Be(id);
		_repositoryMock.Verify(r => r.GetOrCreateAsync(
			It.Is<YnabSyncRecordEntity>(row => row.SyncType == YnabSyncType.MemoUpdate && row.YnabBudgetId == "budget"),
			It.IsAny<CancellationToken>()), Times.Once);
		VerifyPublished(CommittedChangeType.Created, id, Times.Once());
	}

	[Fact]
	public async Task CreateAsync_ExistingWinner_ReturnsWinnerWithoutPublishing()
	{
		// Arrange
		Guid transactionId = Guid.NewGuid();
		YnabSyncRecordEntity winner = new()
		{
			Id = Guid.NewGuid(),
			LocalTransactionId = transactionId,
			YnabBudgetId = "budget",
			YnabTransactionId = "remote-winner",
			SyncType = YnabSyncType.MemoUpdate,
			SyncStatus = YnabSyncStatus.Synced,
		};
		_repositoryMock.Setup(r => r.GetOrCreateAsync(It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PreparedYnabPushOperation(winner, false));

		// Act
		YnabSyncRecordDto result = await _service.CreateAsync(transactionId, "budget", YnabSyncType.MemoUpdate, CancellationToken.None);

		// Assert
		result.Id.Should().Be(winner.Id);
		result.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		result.YnabTransactionId.Should().Be("remote-winner");
		_publisherMock.Verify(p => p.PublishAsync(It.IsAny<CommittedEntityChange>()), Times.Never);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task CompleteMemoUpdateAsync_PublishesOnlyWhenRepositoryUpdated(bool updated)
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid claimToken = Guid.NewGuid();
		_repositoryMock.Setup(r => r.CompleteMemoUpdateAsync(
				id, claimToken, YnabSyncStatus.Synced, "remote", null,
				It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(updated);

		// Act
		bool completed = await _service.CompleteMemoUpdateAsync(
			id, claimToken, YnabSyncStatus.Synced, "remote", null, CancellationToken.None);

		// Assert
		completed.Should().Be(updated);
		VerifyPublished(CommittedChangeType.Updated, id, updated ? Times.Once() : Times.Never());
	}

	[Fact]
	public async Task CompleteMemoUpdateAsync_Pending_ThrowsWithoutWriting()
	{
		// Arrange
		Guid id = Guid.NewGuid();

		// Act
		Func<Task> act = () => _service.CompleteMemoUpdateAsync(
			id, Guid.NewGuid(), YnabSyncStatus.Pending, null, null, CancellationToken.None);

		// Assert
		await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
		_repositoryMock.Verify(r => r.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(),
			It.IsAny<string?>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
		VerifyPublished(CommittedChangeType.Updated, id, Times.Never());
	}

	[Fact]
	public async Task CompleteMemoUpdateAsync_Unknown_PassesOutcomeToRepositoryAndPublishes()
	{
		// Arrange: a memo PATCH YNAB may have applied is recorded as Unknown.
		Guid id = Guid.NewGuid();
		Guid claimToken = Guid.NewGuid();
		_repositoryMock.Setup(r => r.CompleteMemoUpdateAsync(
				id, claimToken, YnabSyncStatus.Unknown, "remote", "timed out",
				It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		bool completed = await _service.CompleteMemoUpdateAsync(
			id, claimToken, YnabSyncStatus.Unknown, "remote", "timed out", CancellationToken.None);

		// Assert
		completed.Should().BeTrue();
		VerifyPublished(CommittedChangeType.Updated, id, Times.Once());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task CompleteMemoUpdateNotFoundAsync_PassesMissingIdAndPublishesOnlyWhenUpdated(bool updated)
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid claimToken = Guid.NewGuid();
		_repositoryMock.Setup(r => r.CompleteMemoUpdateNotFoundAsync(
				id, claimToken, "remote-gone", "not found",
				It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(updated);

		// Act
		bool completed = await _service.CompleteMemoUpdateNotFoundAsync(
			id, claimToken, "remote-gone", "not found", CancellationToken.None);

		// Assert
		completed.Should().Be(updated);
		VerifyPublished(CommittedChangeType.Updated, id, updated ? Times.Once() : Times.Never());
	}

	[Fact]
	public async Task CompleteMemoUpdateAsync_Failed_PassesErrorToRepository()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid claimToken = Guid.NewGuid();
		_repositoryMock.Setup(r => r.CompleteMemoUpdateAsync(
				id, claimToken, YnabSyncStatus.Failed, null, "boom",
				It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		bool completed = await _service.CompleteMemoUpdateAsync(
			id, claimToken, YnabSyncStatus.Failed, null, "boom", CancellationToken.None);

		// Assert
		completed.Should().BeTrue();
		VerifyPublished(CommittedChangeType.Updated, id, Times.Once());
	}

	[Fact]
	public async Task TryClaimMemoUpdateAsync_Claimed_ReturnsTokenPassedToRepositoryAndPublishes()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid? repositoryToken = null;
		_repositoryMock.Setup(r => r.TryClaimMemoUpdateAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.Callback((Guid _, Guid token, DateTimeOffset now, DateTimeOffset staleBefore, CancellationToken _) =>
			{
				repositoryToken = token;
				staleBefore.Should().BeBefore(now);
			})
			.ReturnsAsync(true);

		// Act
		Guid? claim = await _service.TryClaimMemoUpdateAsync(id, CancellationToken.None);

		// Assert
		claim.Should().NotBeNull();
		claim.Should().Be(repositoryToken);
		VerifyPublished(CommittedChangeType.Updated, id, Times.Once());
	}

	[Fact]
	public async Task TryClaimMemoUpdateAsync_Held_ReturnsNullWithoutPublishing()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_repositoryMock.Setup(r => r.TryClaimMemoUpdateAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		// Act
		Guid? claim = await _service.TryClaimMemoUpdateAsync(id, CancellationToken.None);

		// Assert
		claim.Should().BeNull();
		VerifyPublished(CommittedChangeType.Updated, id, Times.Never());
	}

	[Fact]
	public async Task TryClaimMemoUpdateAsync_PublishThrowsAfterClaim_ReleasesThatClaimAndRethrows()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid? claimedToken = null;
		_repositoryMock.Setup(r => r.TryClaimMemoUpdateAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.Callback((Guid _, Guid token, DateTimeOffset _, DateTimeOffset _, CancellationToken _) => claimedToken = token)
			.ReturnsAsync(true);
		InvalidOperationException publishFailure = new("publisher unavailable");
		_publisherMock.Setup(p => p.PublishAsync(It.IsAny<CommittedEntityChange>())).ThrowsAsync(publishFailure);
		_repositoryMock.Setup(r => r.ReleaseMemoUpdateClaimAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		Func<Task> act = () => _service.TryClaimMemoUpdateAsync(id, CancellationToken.None);

		// Assert
		(await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(publishFailure);
		claimedToken.Should().NotBeNull();
		_repositoryMock.Verify(r => r.ReleaseMemoUpdateClaimAsync(
			id, claimedToken!.Value, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task TryClaimMemoUpdateAsync_PublishAndReleaseBothThrow_RethrowsPublishFailure()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_repositoryMock.Setup(r => r.TryClaimMemoUpdateAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);
		InvalidOperationException publishFailure = new("publisher unavailable");
		_publisherMock.Setup(p => p.PublishAsync(It.IsAny<CommittedEntityChange>())).ThrowsAsync(publishFailure);
		_repositoryMock.Setup(r => r.ReleaseMemoUpdateClaimAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new TimeoutException("database unavailable"));

		// Act
		Func<Task> act = () => _service.TryClaimMemoUpdateAsync(id, CancellationToken.None);

		// Assert
		(await act.Should().ThrowAsync<InvalidOperationException>()).Which.Should().BeSameAs(publishFailure);
	}

	[Fact]
	public async Task TryClaimMemoUpdateAsync_ClaimPublished_DoesNotRelease()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		_repositoryMock.Setup(r => r.TryClaimMemoUpdateAsync(
				id, It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

		// Act
		await _service.TryClaimMemoUpdateAsync(id, CancellationToken.None);

		// Assert
		_repositoryMock.Verify(r => r.ReleaseMemoUpdateClaimAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task ReleaseMemoUpdateClaimAsync_PublishesOnlyWhenRepositoryReleased(bool released)
	{
		// Arrange
		Guid id = Guid.NewGuid();
		Guid token = Guid.NewGuid();
		_repositoryMock.Setup(r => r.ReleaseMemoUpdateClaimAsync(
				id, token, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(released);

		// Act
		bool result = await _service.ReleaseMemoUpdateClaimAsync(id, token);

		// Assert
		result.Should().Be(released);
		_repositoryMock.Verify(r => r.ReleaseMemoUpdateClaimAsync(
			id, token, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);
		VerifyPublished(CommittedChangeType.Updated, id, released ? Times.Once() : Times.Never());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task PreparePushOperationAsync_LegacyRow_MarksUnknownThroughConditionalWrite(bool written)
	{
		// Arrange
		Guid id = Guid.NewGuid();
		YnabSyncRecordEntity legacy = new()
		{
			Id = id,
			LocalTransactionId = Guid.NewGuid(),
			YnabBudgetId = SelectedBudgetId,
			SyncType = YnabSyncType.TransactionPush,
			SyncStatus = YnabSyncStatus.Failed,
			AttemptCount = 3,
		};
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
				It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PreparedYnabPushOperation(legacy, false));
		_repositoryMock.Setup(r => r.MarkLegacyPushOperationUnknownAsync(
				id, It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(written);
		YnabCreateTransactionRequest request = new(
			"account", new DateOnly(2026, 9, 1), -1000, "memo", "Store", "category", false, ImportId: "YNAB:x:1");

		// Act
		YnabPushOperation operation = await _service.PreparePushOperationAsync(
			legacy.LocalTransactionId, SelectedBudgetId, request, "source", CancellationToken.None);

		// Assert
		operation.SyncStatus.Should().Be(YnabSyncStatus.Unknown);
		operation.LastError.Should().Contain("predates immutable operation tracking");
		_repositoryMock.Verify(r => r.MarkLegacyPushOperationUnknownAsync(
			id, operation.LastError!, It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Once);
		VerifyPublished(CommittedChangeType.Updated, id, written ? Times.Once() : Times.Never());
	}

	[Fact]
	public async Task PreparePushOperationAsync_LegacyRowAlreadyUnknown_DoesNotWrite()
	{
		// Arrange
		Guid id = Guid.NewGuid();
		YnabSyncRecordEntity legacy = new()
		{
			Id = id,
			LocalTransactionId = Guid.NewGuid(),
			YnabBudgetId = SelectedBudgetId,
			SyncType = YnabSyncType.TransactionPush,
			SyncStatus = YnabSyncStatus.Unknown,
			LastError = "This YNAB attempt predates immutable operation tracking and cannot be retried automatically. Review the destination transaction before resolving it.",
		};
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
				It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PreparedYnabPushOperation(legacy, false));
		YnabCreateTransactionRequest request = new(
			"account", new DateOnly(2026, 9, 1), -1000, "memo", "Store", "category", false, ImportId: "YNAB:x:1");

		// Act
		YnabPushOperation operation = await _service.PreparePushOperationAsync(
			legacy.LocalTransactionId, SelectedBudgetId, request, "source", CancellationToken.None);

		// Assert
		operation.SyncStatus.Should().Be(YnabSyncStatus.Unknown);
		_repositoryMock.Verify(r => r.MarkLegacyPushOperationUnknownAsync(
			It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	private void VerifyPublished(CommittedChangeType type, Guid id, Times times) =>
		_publisherMock.Verify(p => p.PublishAsync(It.Is<CommittedEntityChange>(change =>
			change.EntityType == CommittedEntityType.YnabSyncRecord
			&& change.ChangeType == type
			&& change.EntityId == id)), times);

	[Fact]
	public async Task GetByTransactionTypeAndBudgetAsync_UsesBudgetAsPartOfSyncIdentity()
	{
		Guid transactionId = Guid.NewGuid();
		YnabSyncRecordEntity expected = new()
		{
			Id = Guid.NewGuid(),
			LocalTransactionId = transactionId,
			SyncType = YnabSyncType.TransactionPush,
			AttemptCount = 3,
			YnabBudgetId = SelectedBudgetId,
		};
		_repositoryMock.Setup(r => r.GetByTransactionTypeAndBudgetAsync(
			transactionId, YnabSyncType.TransactionPush, SelectedBudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(expected);

		YnabSyncRecordDto? result = await _service.GetByTransactionTypeAndBudgetAsync(
			transactionId, YnabSyncType.TransactionPush, SelectedBudgetId, CancellationToken.None);

		result.Should().NotBeNull();
		result!.Id.Should().Be(expected.Id);
		result.YnabBudgetId.Should().Be(SelectedBudgetId);
		result.AttemptCount.Should().Be(3);
	}

	[Fact]
	public async Task GetLatestSuccessfulSyncTimestampAsync_QueriesSelectedBudgetOnly()
	{
		DateTimeOffset expected = DateTimeOffset.UtcNow;
		_repositoryMock.Setup(r => r.GetLatestSuccessfulSyncTimestampAsync(
			SelectedBudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(expected);

		DateTimeOffset? result = await _service.GetLatestSuccessfulSyncTimestampAsync(
			SelectedBudgetId, CancellationToken.None);

		result.Should().Be(expected);
	}

	[Fact]
	public async Task GetPushOperationIdentitiesByReceiptAsync_UsesDedicatedTombstoneAwareRepositoryQuery()
	{
		Guid transactionId = Guid.NewGuid();
		_repositoryMock.Setup(r => r.GetPushOperationIdentitiesByReceiptAsync(
				Receipt1, SelectedBudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([
				new YnabSyncRecordEntity
				{
					LocalTransactionId = transactionId,
					YnabBudgetId = SelectedBudgetId,
					SyncType = YnabSyncType.TransactionPush,
					ImportId = "reserved-tombstone",
					DeletedAt = DateTimeOffset.UtcNow,
				},
			]);

		IReadOnlyList<YnabPushOperationIdentity> result = await _service.GetPushOperationIdentitiesByReceiptAsync(
			Receipt1, SelectedBudgetId, CancellationToken.None);

		result.Should().ContainSingle().Which.Should().Be(
			new YnabPushOperationIdentity(transactionId, "reserved-tombstone"));
		_repositoryMock.Verify(r => r.GetTransactionSyncRecordsByReceiptIdsAsync(
			It.IsAny<List<Guid>>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task PreparePushOperationAsync_PersistsCompleteImmutableRequestBeforeReturningIt()
	{
		Guid transactionId = Guid.NewGuid();
		YnabCreateTransactionRequest request = new(
			"account-a",
			new DateOnly(2026, 9, 10),
			-12345,
			"original memo",
			"Original payee",
			"category-a",
			false,
			[new YnabSubTransaction(-12345, "category-a", "split memo")],
			"YNAB:original:1");
		YnabSyncRecordEntity? proposed = null;
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
				It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordEntity row, CancellationToken _) =>
			{
				proposed = row;
				row.Id = Guid.NewGuid();
				return new PreparedYnabPushOperation(row, true);
			});

		YnabPushOperation operation = await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, request, "source-v1", CancellationToken.None);

		proposed.Should().NotBeNull();
		proposed!.LocalTransactionId.Should().Be(transactionId);
		proposed.YnabBudgetId.Should().Be(SelectedBudgetId);
		proposed.YnabAccountId.Should().Be("account-a");
		proposed.ImportId.Should().Be("YNAB:original:1");
		proposed.RequestPayloadJson.Should().NotBeNullOrWhiteSpace();
		proposed.PayloadHash.Should().MatchRegex("^[0-9a-f]{64}$");
		proposed.SourceVersion.Should().Be("source-v1");
		proposed.SyncStatus.Should().Be(YnabSyncStatus.Pending);
		operation.Request.Should().BeEquivalentTo(request);
		operation.PayloadHash.Should().Be(proposed.PayloadHash);
	}

	[Fact]
	public async Task PreparePushOperationAsync_LocalEdits_ReturnsPreviouslyPersistedSnapshot()
	{
		Guid transactionId = Guid.NewGuid();
		YnabCreateTransactionRequest original = new(
			"account-original", new DateOnly(2026, 9, 1), -1000, "original", "Original store",
			"category-original", false, ImportId: "YNAB:original:1");
		YnabCreateTransactionRequest edited = original with
		{
			AccountId = "account-edited",
			Date = new DateOnly(2026, 9, 2),
			Amount = -2000,
			Memo = "edited",
			ImportId = "YNAB:edited:1",
		};
		YnabSyncRecordEntity? persisted = null;
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
				It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordEntity proposed, CancellationToken _) =>
			{
				if (persisted is null)
				{
					proposed.Id = Guid.NewGuid();
					persisted = proposed;
					return new PreparedYnabPushOperation(persisted, true);
				}


				return new PreparedYnabPushOperation(persisted, false);
			});

		YnabPushOperation first = await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, original, "source-original", CancellationToken.None);
		YnabPushOperation retry = await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, edited, "source-edited", CancellationToken.None);

		retry.SyncRecordId.Should().Be(first.SyncRecordId);
		retry.Request.Should().BeEquivalentTo(original);
		retry.SourceVersion.Should().Be("source-original");
		retry.PayloadHash.Should().Be(first.PayloadHash);
		VerifyPublished(CommittedChangeType.Created, first.SyncRecordId, Times.Once());
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public async Task PreparePushOperationAsync_FailedRecord_TakesTheRebuiltRequestWhenTheConditionalWriteSucceeds(bool written)
	{
		Guid transactionId = Guid.NewGuid();
		YnabCreateTransactionRequest rejected = new(
			"account-original", new DateOnly(2026, 9, 1), -1000, "original", "Store",
			"category-deleted", false, ImportId: "YNAB:kept:1");
		YnabCreateTransactionRequest rebuilt = rejected with { CategoryId = "category-relinked", AccountId = "account-relinked" };
		YnabSyncRecordEntity? persisted = null;
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
				It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordEntity proposed, CancellationToken _) =>
			{
				if (persisted is null)
				{
					proposed.Id = Guid.NewGuid();
					persisted = proposed;
					return new PreparedYnabPushOperation(persisted, true);
				}

				return new PreparedYnabPushOperation(persisted, false);
			});
		YnabPushOperation first = await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, rejected, "source-rejected", CancellationToken.None);
		persisted!.SyncStatus = YnabSyncStatus.Failed;
		string? savedPayload = null;
		string? savedHash = null;
		_repositoryMock.Setup(r => r.ReplaceFailedPushRequestAsync(
				first.SyncRecordId, "YNAB:kept:1", "account-relinked", It.IsAny<string>(), It.IsAny<string>(),
				"source-rebuilt", It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.Callback((Guid _, string _, string _, string payload, string hash, string _, DateTimeOffset _, CancellationToken _) =>
			{
				savedPayload = payload;
				savedHash = hash;
			})
			.ReturnsAsync(written);
		_repositoryMock.Setup(r => r.GetByIdAsync(first.SyncRecordId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(() => new YnabSyncRecordEntity
			{
				Id = persisted.Id,
				LocalTransactionId = persisted.LocalTransactionId,
				YnabBudgetId = persisted.YnabBudgetId,
				YnabAccountId = "account-relinked",
				ImportId = persisted.ImportId,
				RequestPayloadJson = savedPayload,
				PayloadHash = savedHash,
				SourceVersion = "source-rebuilt",
				SyncType = YnabSyncType.TransactionPush,
				SyncStatus = YnabSyncStatus.Failed,
			});

		YnabPushOperation retry = await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, rebuilt, "source-rebuilt", CancellationToken.None);

		retry.SyncRecordId.Should().Be(first.SyncRecordId);
		retry.Request.Should().BeEquivalentTo(written ? rebuilt : rejected);
		retry.SourceVersion.Should().Be(written ? "source-rebuilt" : "source-rejected");
		VerifyPublished(CommittedChangeType.Updated, first.SyncRecordId, written ? Times.Once() : Times.Never());
	}

	[Theory]
	[InlineData(YnabSyncStatus.Pending)]
	[InlineData(YnabSyncStatus.Unknown)]
	public async Task PreparePushOperationAsync_UncertainRecord_NeverReplacesTheSavedRequest(YnabSyncStatus status)
	{
		YnabSyncRecordEntity? persisted = null;
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
				It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordEntity proposed, CancellationToken _) =>
			{
				if (persisted is null)
				{
					proposed.Id = Guid.NewGuid();
					persisted = proposed;
					return new PreparedYnabPushOperation(persisted, true);
				}

				return new PreparedYnabPushOperation(persisted, false);
			});
		Guid transactionId = Guid.NewGuid();
		YnabCreateTransactionRequest saved = new(
			"account-original", new DateOnly(2026, 9, 1), -1000, "memo", "Store",
			"category-original", false, ImportId: "YNAB:kept:1");
		await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, saved, "source-original", CancellationToken.None);
		persisted!.SyncStatus = status;
		persisted.AttemptCount = 1;

		YnabPushOperation retry = await _service.PreparePushOperationAsync(
			transactionId, SelectedBudgetId, saved with { CategoryId = "category-relinked" }, "source-rebuilt",
			CancellationToken.None);

		retry.Request.Should().BeEquivalentTo(saved);
		_repositoryMock.Verify(r => r.ReplaceFailedPushRequestAsync(
			It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(),
			It.IsAny<string>(), It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task GetCapturedPushOperationAsync_ReadsAndValidatesSavedRequest()
	{
		Guid transactionId = Guid.NewGuid();
		YnabCreateTransactionRequest original = new(
				"saved-account", new DateOnly(2026, 9, 1), -1000, "saved memo", "Saved store",
				"saved-category", false, ImportId: "YNAB:saved:1");
		YnabSyncRecordEntity? saved = null;
		_repositoryMock.Setup(r => r.GetOrCreateAsync(
						It.IsAny<YnabSyncRecordEntity>(), It.IsAny<CancellationToken>()))
				.ReturnsAsync((YnabSyncRecordEntity proposed, CancellationToken _) =>
				{
					proposed.Id = Guid.NewGuid();
					saved = proposed;
					return new PreparedYnabPushOperation(proposed, true);
				});
		await _service.PreparePushOperationAsync(transactionId, SelectedBudgetId, original,
				"saved-source", CancellationToken.None);
		_repositoryMock.Setup(r => r.GetByTransactionTypeAndBudgetAsync(
						transactionId, YnabSyncType.TransactionPush, SelectedBudgetId,
						It.IsAny<CancellationToken>()))
				.ReturnsAsync(() => saved);

		YnabPushOperation? captured = await _service.GetCapturedPushOperationAsync(
				transactionId, SelectedBudgetId, CancellationToken.None);

		captured.Should().NotBeNull();
		captured!.Request.Should().BeEquivalentTo(original);
		captured.SourceVersion.Should().Be("saved-source");

		saved!.RequestPayloadJson = "{}";
		Func<Task> corruptRead = () => _service.GetCapturedPushOperationAsync(
				transactionId, SelectedBudgetId, CancellationToken.None);
		await corruptRead.Should().ThrowAsync<InvalidOperationException>()
				.WithMessage("*corrupt immutable push snapshot*");
	}

	[Fact]
	public async Task CompletePushOperationAsync_PublishesOnlyAfterClaimedUpdateCommits()
	{
		Guid id = Guid.NewGuid();
		Guid claimToken = Guid.NewGuid();
		_repositoryMock.SetupSequence(r => r.CompletePushOperationAsync(
			id, claimToken, YnabSyncStatus.Unknown, null, "ambiguous response",
			It.IsAny<DateTimeOffset>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(false)
			.ReturnsAsync(true);

		bool rejected = await _service.CompletePushOperationAsync(
			id, claimToken, YnabSyncStatus.Unknown, null, "ambiguous response", CancellationToken.None);
		VerifyPublished(CommittedChangeType.Updated, id, Times.Never());

		bool committed = await _service.CompletePushOperationAsync(
			id, claimToken, YnabSyncStatus.Unknown, null, "ambiguous response", CancellationToken.None);

		rejected.Should().BeFalse();
		committed.Should().BeTrue();
		VerifyPublished(CommittedChangeType.Updated, id, Times.Once());
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_NoTransactions_ReturnsNotSyncedForAll()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1, Receipt2];
		SetupTransactions(receiptIds);

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().HaveCount(2);
		result.Should().AllSatisfy(s => s.SyncStatus.Should().Be(ReceiptSyncStatusValue.NotSynced));
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_TransactionsWithoutRecords_ReturnsNotSynced()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds, Transaction(Receipt1), Transaction(Receipt1));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.NotSynced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_PartialPush_SecondTransactionWithoutRecord_ReturnsNotSynced()
	{
		// Arrange: a push synced the first transaction, then failed before the second got any record.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)),
			Transaction(Receipt1));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.NotSynced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_EveryTransactionPushSynced_ReturnsSynced()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)),
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Synced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_MemoOnlyReceipt_EveryMemoSynced_ReturnsSynced()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate)),
			Transaction(Receipt1, Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate)));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Synced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_PushSyncedAndMemoFailedOnSameTransaction_ReturnsFailed()
	{
		// Arrange: the transaction is in YNAB, but its memo write failed after the match.
		// That failure stays visible; the push it invites is safe because it skips this transaction.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1,
				Record(YnabSyncStatus.Synced),
				Record(YnabSyncStatus.Failed, YnabSyncType.MemoUpdate, "ynab-1")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Failed);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_PushSyncedOnOneTransaction_MemoFailedOnAnother_ReturnsFailed()
	{
		// Arrange: memo sync matched the second transaction to one already in YNAB, then failed
		// to write its memo. The failed memo write must not be masked by the sibling's push.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)),
			Transaction(Receipt1, Record(YnabSyncStatus.Failed, YnabSyncType.MemoUpdate, "ynab-2")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Failed);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_MemoMatchedTransactionWithSiblingWithoutRecord_ReturnsNotSynced()
	{
		// Arrange: the memo-matched transaction is in YNAB, but its sibling has not been sent.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate)),
			Transaction(Receipt1));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.NotSynced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_MemoFailedAfterMatchOnly_ReturnsFailed()
	{
		// Arrange: memo sync matched the transaction in YNAB but failed to write the memo.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Failed, YnabSyncType.MemoUpdate, "ynab-1")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Failed);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_MemoPendingWithoutMatch_ReturnsPending()
	{
		// Arrange: a memo record created before its claim was won proves nothing about YNAB.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Pending, YnabSyncType.MemoUpdate)));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Pending);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_PushUnknownWithMemoMatch_ReturnsUnknown()
	{
		// Arrange: a send YNAB may have accepted still needs reconciling; a memo match must not hide it.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1,
				Record(YnabSyncStatus.Unknown),
				Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate, "ynab-1")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Unknown);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_LegacyPendingPushWithAttemptsAndMemoMatch_ReturnsPending()
	{
		// Arrange: a push row from before saved requests that started a send. That send may
		// have reached YNAB, so the push reconciles it and a memo match must not hide it.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1,
				LegacyPendingPush(attemptCount: 1),
				Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate, "ynab-1")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Pending);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_LegacyPendingPushWithoutAttemptsAndMemoMatch_ReturnsSynced()
	{
		// Arrange: the same row with no send started; the memo match is proof the push skips it.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1,
				LegacyPendingPush(attemptCount: 0),
				Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate, "ynab-1")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Synced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_PushFailedWithMemoRecord_ReturnsSynced()
	{
		// Arrange: the memo record shows the transaction is in YNAB despite the failed push.
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1,
				Record(YnabSyncStatus.Failed),
				Record(YnabSyncStatus.Synced, YnabSyncType.MemoUpdate, "ynab-1")));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Synced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_PendingAndTransactionWithoutRecord_ReturnsPending()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Pending)),
			Transaction(Receipt1));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Pending);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_MixedStatuses_WorstStatusWins()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)),
			Transaction(Receipt1, Record(YnabSyncStatus.Pending)));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Pending);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_AnyFailed_ReturnsFailed()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)),
			Transaction(Receipt1, Record(YnabSyncStatus.Pending)),
			Transaction(Receipt1, Record(YnabSyncStatus.Failed)));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Failed);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_UnknownOutcome_IsVisible()
	{
		List<Guid> receiptIds = [Receipt1];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Unknown)),
			Transaction(Receipt1, Record(YnabSyncStatus.Failed)));

		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(
			receiptIds, SelectedBudgetId, CancellationToken.None);

		result.Should().ContainSingle().Which.SyncStatus.Should().Be(ReceiptSyncStatusValue.Unknown);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_MultipleReceipts_ReturnsCorrectStatusPerReceipt()
	{
		// Arrange
		List<Guid> receiptIds = [Receipt1, Receipt2, Receipt3];
		SetupTransactions(receiptIds,
			Transaction(Receipt1, Record(YnabSyncStatus.Synced)),
			Transaction(Receipt2, Record(YnabSyncStatus.Failed)));

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().HaveCount(3);
		result.First(r => r.ReceiptId == Receipt1).SyncStatus.Should().Be(ReceiptSyncStatusValue.Synced);
		result.First(r => r.ReceiptId == Receipt2).SyncStatus.Should().Be(ReceiptSyncStatusValue.Failed);
		result.First(r => r.ReceiptId == Receipt3).SyncStatus.Should().Be(ReceiptSyncStatusValue.NotSynced);
	}

	[Fact]
	public async Task GetSyncStatusesByReceiptIdsAsync_EmptyReceiptIds_ReturnsEmpty()
	{
		// Arrange
		List<Guid> receiptIds = [];
		SetupTransactions(receiptIds);

		// Act
		List<ReceiptYnabSyncStatusDto> result = await _service.GetSyncStatusesByReceiptIdsAndBudgetAsync(receiptIds, SelectedBudgetId, CancellationToken.None);

		// Assert
		result.Should().BeEmpty();
	}

	private void SetupTransactions(List<Guid> receiptIds, params ReceiptTransactionSyncRecords[] transactions) =>
		_repositoryMock.Setup(r => r.GetTransactionSyncRecordsByReceiptIdsAsync(receiptIds, SelectedBudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([.. transactions]);

	private static ReceiptTransactionSyncRecords Transaction(Guid receiptId, params YnabSyncRecordEntity[] records)
	{
		Guid transactionId = Guid.NewGuid();
		foreach (YnabSyncRecordEntity record in records)
		{
			record.LocalTransactionId = transactionId;
		}

		return new ReceiptTransactionSyncRecords(receiptId, transactionId, records);
	}

	private static YnabSyncRecordEntity LegacyPendingPush(int attemptCount)
	{
		YnabSyncRecordEntity record = Record(YnabSyncStatus.Pending);
		record.AttemptCount = attemptCount;
		record.RequestPayloadJson = null;
		return record;
	}

	private static YnabSyncRecordEntity Record(
		YnabSyncStatus status,
		YnabSyncType syncType = YnabSyncType.TransactionPush,
		string? ynabTransactionId = null) => new()
		{
			Id = Guid.NewGuid(),
			SyncStatus = status,
			SyncType = syncType,
			YnabBudgetId = SelectedBudgetId,
			YnabTransactionId = ynabTransactionId,
		};
}
