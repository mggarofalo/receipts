using System.Net;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Utilities;
using Common;
using FluentAssertions;
using Infrastructure.Entities.Core;
using Infrastructure.Interfaces.Repositories;
using Infrastructure.Services;
using Microsoft.Extensions.Logging;
using Moq;

namespace Infrastructure.Tests.Services;

public class YnabMemoSyncServiceTests
{
	private readonly Mock<IYnabApiClient> _ynabClientMock = new();
	private readonly Mock<IYnabBudgetSelectionService> _budgetSelectionMock = new();
	private readonly Mock<IYnabAccountMappingService> _mappingServiceMock = new();
	private static readonly Guid AccountId = Guid.NewGuid();
	private readonly Mock<IYnabSyncRecordService> _syncRecordServiceMock = new();
	private readonly Mock<ITransactionRepository> _transactionRepoMock = new();
	private readonly Mock<IReceiptRepository> _receiptRepoMock = new();
	private readonly Mock<ILogger<YnabMemoSyncService>> _loggerMock = new();
	private readonly YnabMemoSyncService _service;

	private const string BudgetId = "budget-1";
	private static readonly Guid ReceiptId = Guid.NewGuid();
	private static readonly Guid TransactionId = Guid.NewGuid();
	private static readonly Guid ClaimToken = Guid.NewGuid();

	public YnabMemoSyncServiceTests()
	{
		_mappingServiceMock.Setup(service => service.GetByBudgetIdAsync(BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([new(Guid.NewGuid(), AccountId, "acc-1", "Mapped account", BudgetId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)]);
		_syncRecordServiceMock.Setup(service => service.GetYnabTransactionIdsBoundToOthersAsync(
				It.IsAny<string>(), It.IsAny<IReadOnlyCollection<string>>(), It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new HashSet<string>());

		_service = new YnabMemoSyncService(
			_ynabClientMock.Object,
			_budgetSelectionMock.Object,
			_mappingServiceMock.Object,
			_syncRecordServiceMock.Object,
			_transactionRepoMock.Object,
			_receiptRepoMock.Object,
			_loggerMock.Object)
		{
			CompletionRetryDelays = [],
		};
	}

	[Theory]
	[InlineData(YnabSyncStatus.Pending, "yt-1", null, true)]
	[InlineData(YnabSyncStatus.Failed, "yt-1", null, true)]
	[InlineData(YnabSyncStatus.Synced, "wrong-binding", null, true)]
	[InlineData(YnabSyncStatus.Synced, "yt-1", "old failure", true)]
	[InlineData(YnabSyncStatus.Synced, "yt-1", null, false)]
	public async Task ResolveMemoSync_ReceiptLinkAlreadyPresent_RepairsOnlyInconsistentRecords(
		YnabSyncStatus status, string remoteId, string? error, bool shouldRepair)
	{
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		_transactionRepoMock.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>())).ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);
		YnabTransaction remote = new("yt-1", transaction.Date, -25500, $"Receipt: /receipts/{receipt.Id}", "cleared", true, "acc-1", null, "Walmart");
		_ynabClientMock.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>())).ReturnsAsync(Found(remote));
		Guid recordId = Guid.NewGuid();
		YnabSyncRecordDto record = new(recordId, transaction.Id, remoteId, BudgetId, null, YnabSyncType.MemoUpdate, status, null, error, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>())).ReturnsAsync(record);
		SetupSyncRecordUpdate();

		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		result.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(recordId, It.IsAny<CancellationToken>()), shouldRepair ? Times.Once() : Times.Never());
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(recordId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, CancellationToken.None), shouldRepair ? Times.Once() : Times.Never());
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		_syncRecordServiceMock.Verify(s => s.CreateAsync(transaction.Id, BudgetId, YnabSyncType.MemoUpdate, It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_RequestedCancellation_DoesNotRecordDefiniteFailure()
	{
		using CancellationTokenSource cancellation = new();
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		_transactionRepoMock.Setup(r => r.GetByIdAsync(transaction.Id, cancellation.Token)).ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);
		YnabTransaction remote = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart");
		_ynabClientMock.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", cancellation.Token)).ReturnsAsync(Found(remote));
		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		SetupNoExistingSyncRecord(transaction.Id);
		_ynabClientMock.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ThrowsAsync(new OperationCanceledException(cancellation.Token));

		Func<Task> act = () => _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", cancellation.Token);

		await act.Should().ThrowAsync<OperationCanceledException>();
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Theory]
	[InlineData(20)]
	[InlineData(250)]
	public void FormatMemo_WithPushIdentity_PreservesCompleteMarkerWhenClipping(int linkLength)
	{
		const string marker = "[Receipts push:YNAB:receipt:1]";
		string link = "/receipts/" + new string('a', linkLength);

		string result = YnabMemoSyncService.FormatMemo(marker + " " + new string('x', 180), link);

		result.Should().StartWith(marker + " ");
		result.Should().Contain("Receipt: /receipts/");
		result.Length.Should().BeLessThanOrEqualTo(200);
		if (linkLength == 20)
		{
			result.Should().EndWith(link);
		}
	}

	#region FormatMemo Tests

	[Fact]
	public void FormatMemo_EmptyExisting_ReturnsReceiptTag()
	{
		string result = YnabMemoSyncService.FormatMemo(null, "/receipts/abc-123");
		result.Should().Be("Receipt: /receipts/abc-123");
	}

	[Fact]
	public void FormatMemo_WithExistingMemo_AppendsSeparatorAndTag()
	{
		string result = YnabMemoSyncService.FormatMemo("Groceries run", "/receipts/abc-123");
		result.Should().Be("Groceries run | Receipt: /receipts/abc-123");
	}

	[Fact]
	public void FormatMemo_CombinedExceedsLimit_TruncatesExisting()
	{
		string longMemo = new('A', 180);
		string result = YnabMemoSyncService.FormatMemo(longMemo, "/receipts/abc-123");
		result.Length.Should().BeLessThanOrEqualTo(200);
		result.Should().EndWith("Receipt: /receipts/abc-123");
	}

	[Fact]
	public void FormatMemo_ExactlyAtLimit_DoesNotTruncate()
	{
		string tag = "Receipt: /receipts/abc-123";
		int separator = " | ".Length;
		int available = 200 - tag.Length - separator;
		string memo = new('X', available);
		string result = YnabMemoSyncService.FormatMemo(memo, "/receipts/abc-123");
		result.Length.Should().Be(200);
		result.Should().Contain(memo);
	}

	[Fact]
	public void FormatMemo_WhitespaceOnlyExisting_TreatsAsEmpty()
	{
		string result = YnabMemoSyncService.FormatMemo("   ", "/receipts/abc-123");
		result.Should().Be("Receipt: /receipts/abc-123");
	}

	#endregion

	#region IsPayeeMatch Tests

	[Fact]
	public void IsPayeeMatch_ExactMatch_ReturnsTrue()
	{
		YnabMemoSyncService.IsPayeeMatch("Walmart", "Walmart").Should().BeTrue();
	}

	[Fact]
	public void IsPayeeMatch_CaseInsensitive_ReturnsTrue()
	{
		YnabMemoSyncService.IsPayeeMatch("WALMART", "walmart").Should().BeTrue();
	}

	[Fact]
	public void IsPayeeMatch_ContainsMatch_ReturnsTrue()
	{
		YnabMemoSyncService.IsPayeeMatch("Walmart Supercenter", "Walmart").Should().BeTrue();
	}

	[Fact]
	public void IsPayeeMatch_ReverseContains_ReturnsTrue()
	{
		YnabMemoSyncService.IsPayeeMatch("Walmart", "Walmart Supercenter #1234").Should().BeTrue();
	}

	[Fact]
	public void IsPayeeMatch_NullYnabPayee_ReturnsFalse()
	{
		YnabMemoSyncService.IsPayeeMatch("Walmart", null).Should().BeFalse();
	}

	[Fact]
	public void IsPayeeMatch_EmptyYnabPayee_ReturnsFalse()
	{
		YnabMemoSyncService.IsPayeeMatch("Walmart", "  ").Should().BeFalse();
	}

	[Fact]
	public void IsPayeeMatch_TotallyDifferent_ReturnsFalse()
	{
		YnabMemoSyncService.IsPayeeMatch("Walmart", "Starbucks Coffee").Should().BeFalse();
	}

	[Fact]
	public void IsPayeeMatch_SimilarNames_ReturnsTrue()
	{
		// "Walmart" vs "Wal-Mart" should have high trigram similarity
		YnabMemoSyncService.IsPayeeMatch("Walmart", "Wal-Mart").Should().BeTrue();
	}

	#endregion

	#region TrigramSimilarity Tests

	[Fact]
	public void TrigramSimilarity_IdenticalStrings_ReturnsOne()
	{
		YnabMemoSyncService.TrigramSimilarity("ABC", "ABC").Should().BeGreaterThanOrEqualTo(0.99);
	}

	[Fact]
	public void TrigramSimilarity_CompletelyDifferent_ReturnsLow()
	{
		double result = YnabMemoSyncService.TrigramSimilarity("ABCDEF", "XYZWVQ");
		result.Should().BeLessThan(0.3);
	}

	[Fact]
	public void TrigramSimilarity_EmptyString_ReturnsZero()
	{
		YnabMemoSyncService.TrigramSimilarity("", "ABC").Should().Be(0.0);
	}

	#endregion

	#region Sign Convention Tests

	[Fact]
	public async Task SyncMemosByReceipt_PositiveLocalAmount_NegatesForYnabMatching()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		// YNAB amount should be negated: 25.50 * 1000 = 25500, negated = -25500
		YnabTransaction ynabTx = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx], 42));
		SetupFreshRead(ynabTx);

		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		results[0].YnabTransactionId.Should().Be("yt-1");
	}

	[Fact]
	public async Task SyncMemosByReceipt_WrongSign_NoMatch()
	{
		// Arrange: local amount 25.50, YNAB amount +25500 (same sign = wrong)
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		YnabTransaction ynabTx = CreateYnabTransaction("yt-1", transaction.Date, 25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx], 42));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
	}

	#endregion

	#region Currency Guard Tests

	[Fact]
	public async Task SyncMemosByReceipt_NonUsdCurrency_ReturnsCurrencySkipped()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Store");
		TransactionEntity transaction = new()
		{
			Id = TransactionId,
			ReceiptId = receipt.Id,
			Amount = 10.00m,
			AmountCurrency = (Currency)999, // Non-USD
			Date = DateOnly.FromDateTime(DateTime.Today),
		};

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.CurrencySkipped);
	}

	#endregion

	#region Matching Algorithm Tests

	[Fact]
	public async Task SyncMemosByReceipt_AmbiguousMatch_ReturnsAmbiguousWithCandidates()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 50.00m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		// Two YNAB transactions with same date+amount and fuzzy payee match
		YnabTransaction ynabTx1 = CreateYnabTransaction("yt-1", transaction.Date, -50000, "Walmart");
		YnabTransaction ynabTx2 = CreateYnabTransaction("yt-2", transaction.Date, -50000, "Walmart Supercenter");

		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx1, ynabTx2], 42));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Ambiguous);
		results[0].AmbiguousCandidates.Should().HaveCount(2);
	}

	[Fact]
	public async Task SyncMemosByReceipt_NoMatch_ReturnsNoMatch()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		// Empty YNAB transactions
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
	}

	#endregion

	#region Idempotency Tests

	[Fact]
	public async Task SyncMemosByReceipt_AlreadySynced_ReturnsAlreadySynced()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);

		// Already synced record exists
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabSyncRecordDto(
				Guid.NewGuid(), transaction.Id, "yt-1", BudgetId, null,
				YnabSyncType.MemoUpdate, YnabSyncStatus.Synced,
				DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));

		// Pre-fetch still runs (batch optimization), so set up the mock
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart")], 42));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		// The bound transaction is in the fetched list, so it is not looked up by id.
		_ynabClientMock.Verify(c => c.LookUpTransactionAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		// Pre-fetch calls API once per unique date, but memo update should NOT be attempted
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task SyncMemosByReceipt_MemoAlreadyContainsLink_ReturnsAlreadySynced()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		string existingMemo = $"Some memo | Receipt: /receipts/{receipt.Id}";
		YnabTransaction ynabTx = new("yt-1", transaction.Date, -25500, existingMemo, "cleared", true, "acc-1", null, "Walmart");

		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx], 42));

		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		// Should NOT call UpdateTransactionMemoAsync
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	#endregion

	#region Error Handling Tests

	[Fact]
	public async Task SyncMemosByReceipt_NoBudgetSelected_ReturnsFailed()
	{
		// Arrange
		SetupBudgetSelection(null);

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(ReceiptId, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		results[0].Error.Should().Contain("No YNAB budget selected");
	}

	[Fact]
	public async Task SyncMemosByReceipt_ReceiptNotFound_ReturnsFailed()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		_receiptRepoMock
			.Setup(r => r.GetByIdAsync(ReceiptId, It.IsAny<CancellationToken>()))
			.ReturnsAsync((ReceiptEntity?)null);

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(ReceiptId, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		results[0].Error.Should().Contain("Receipt not found");
	}

	[Fact]
	public async Task SyncMemosByReceipt_YnabApiFails_ReturnsFailed()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new HttpRequestException("YNAB API error"));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		results[0].Error.Should().Contain("YNAB API error");
	}

	#endregion

	#region Bulk Sync Tests

	[Fact]
	public async Task SyncMemosBulk_MultipleReceipts_ReturnsResultsForAll()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt1 = CreateReceipt("Walmart");
		ReceiptEntity receipt2 = CreateReceipt("Target");
		TransactionEntity tx1 = CreateTransaction(receipt1.Id, 25.50m);
		TransactionEntity tx2 = CreateTransaction(receipt2.Id, 42.00m);

		_receiptRepoMock
			.Setup(r => r.GetByIdAsync(receipt1.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(receipt1);
		_receiptRepoMock
			.Setup(r => r.GetByIdAsync(receipt2.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(receipt2);

		_transactionRepoMock
			.Setup(r => r.GetWithAccountByReceiptIdAsync(receipt1.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync([tx1]);
		_transactionRepoMock
			.Setup(r => r.GetWithAccountByReceiptIdAsync(receipt2.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync([tx2]);

		SetupNoExistingSyncRecordForAny();

		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[receipt1.Id, receipt2.Id], YnabMemoBulkBudget.Unlimited, CancellationToken.None);

		// Assert
		results.Should().HaveCount(2);
	}

	private (ReceiptEntity Receipt, TransactionEntity Transaction) SetupBulkReceipt(string location, decimal amount, YnabSyncStatus? memoStatus)
	{
		ReceiptEntity receipt = CreateReceipt(location);
		TransactionEntity transaction = CreateTransaction(receipt.Id, amount);
		_receiptRepoMock.Setup(r => r.GetByIdAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync(receipt);
		_transactionRepoMock.Setup(r => r.GetWithAccountByReceiptIdAsync(receipt.Id, It.IsAny<CancellationToken>())).ReturnsAsync([transaction]);
		YnabSyncRecordDto? memo = memoStatus is YnabSyncStatus status
			? new(Guid.NewGuid(), transaction.Id, $"yt-{transaction.Id}", BudgetId, null, YnabSyncType.MemoUpdate, status, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)
			: null;
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>())).ReturnsAsync(memo);
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.TransactionPush, BudgetId, It.IsAny<CancellationToken>())).ReturnsAsync((YnabSyncRecordDto?)null);
		return (receipt, transaction);
	}

	[Fact]
	public async Task SyncMemosBulk_AlreadySyncedReceipts_AreAnsweredWithoutAnyYnabCall()
	{
		SetupBudgetSelection(BudgetId);
		var first = SetupBulkReceipt("Walmart", 25.50m, YnabSyncStatus.Synced);
		var second = SetupBulkReceipt("Target", 42.00m, YnabSyncStatus.Synced);

		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[first.Receipt.Id, second.Receipt.Id], new YnabMemoBulkBudget(_ => false, () => "rate limited"), CancellationToken.None);

		results.Should().HaveCount(2).And.AllSatisfy(r => r.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced));
		_ynabClientMock.Verify(c => c.GetTransactionsByDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
		_ynabClientMock.Verify(c => c.LookUpTransactionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	private static YnabMemoBulkBudget Calls(int allowed)
	{
		int spent = 0;
		return new YnabMemoBulkBudget(count => spent + count <= allowed && (spent += count) > 0,
			() => $"YNAB API rate limit would be exceeded. {allowed - spent}/200 requests remaining.");
	}

	[Fact]
	public async Task SyncMemosBulk_FetchesOnceFromTheEarliestDate()
	{
		SetupBudgetSelection(BudgetId);
		var later = SetupBulkReceipt("Walmart", 25.50m, null);
		var earlier = SetupBulkReceipt("Target", 42.00m, null);
		earlier.Transaction.Date = later.Transaction.Date.AddDays(-3);
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));

		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[later.Receipt.Id, earlier.Receipt.Id], Calls(1), CancellationToken.None);

		results.Should().HaveCount(2).And.AllSatisfy(r => r.Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch));
		_ynabClientMock.Verify(c => c.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Once);
		_ynabClientMock.Verify(c => c.GetTransactionsByDateAsync(BudgetId, earlier.Transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task SyncMemosBulk_UnmatchedReceiptsDoNotUseTheBudgetOfLaterMatches()
	{
		SetupBudgetSelection(BudgetId);
		var unmatched = SetupBulkReceipt("Nowhere", 99.00m, null);
		var matched = SetupBulkReceipt("Walmart", 25.50m, null);
		YnabTransaction ynabTx = CreateYnabTransaction("yt-1", matched.Transaction.Date, -25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx], 42));
		SetupFreshRead(ynabTx);
		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();

		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[unmatched.Receipt.Id, matched.Receipt.Id], Calls(2), CancellationToken.None);

		results.Single(r => r.ReceiptId == unmatched.Receipt.Id).Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
		results.Single(r => r.ReceiptId == matched.Receipt.Id).Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
	}

	[Fact]
	public async Task SyncMemosBulk_BudgetRunsOutBeforeAWrite_DefersItWithoutWriting()
	{
		SetupBudgetSelection(BudgetId);
		var first = SetupBulkReceipt("Walmart", 25.50m, null);
		var second = SetupBulkReceipt("Target", 42.00m, null);
		YnabTransaction firstTx = CreateYnabTransaction("yt-1", first.Transaction.Date, -25500, "Walmart");
		YnabTransaction secondTx = CreateYnabTransaction("yt-2", second.Transaction.Date, -42000, "Target");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([firstTx, secondTx], 42));
		SetupFreshRead(firstTx);
		SetupFreshRead(secondTx);
		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();

		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[first.Receipt.Id, second.Receipt.Id], Calls(2), CancellationToken.None);

		results.Single(r => r.ReceiptId == first.Receipt.Id).Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		YnabMemoSyncResult deferred = results.Single(r => r.ReceiptId == second.Receipt.Id);
		deferred.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		deferred.LocalTransactionId.Should().Be(second.Transaction.Id);
		deferred.Error.Should().Be("YNAB API rate limit would be exceeded. 0/200 requests remaining.");
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-2", It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task SyncMemosBulk_NoBudgetForTheFetch_DefersEveryPaymentThatNeedsYnab()
	{
		SetupBudgetSelection(BudgetId);
		var synced = SetupBulkReceipt("Costco", 10.00m, YnabSyncStatus.Synced);
		var pending = SetupBulkReceipt("Walmart", 25.50m, null);

		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[synced.Receipt.Id, pending.Receipt.Id], Calls(0), CancellationToken.None);

		results.Single(r => r.ReceiptId == synced.Receipt.Id).Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		results.Single(r => r.ReceiptId == pending.Receipt.Id).Error.Should().StartWith("YNAB API rate limit would be exceeded.");
		_ynabClientMock.Verify(c => c.GetTransactionsByDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task SyncMemos_MatchBoundToAPaymentOutsideTheRequest_IsNotTakenAgain()
	{
		SetupBudgetSelection(BudgetId);
		var receipt = SetupBulkReceipt("Walmart", 25.50m, null);
		YnabTransaction ynabTx = CreateYnabTransaction("yt-1", receipt.Transaction.Date, -25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx], 42));
		_syncRecordServiceMock
			.Setup(s => s.GetBindingsAsync(BudgetId, It.Is<IReadOnlyCollection<string>>(ids => ids.Contains("yt-1")), It.IsAny<CancellationToken>()))
			.ReturnsAsync([new YnabTransactionBinding("yt-1", Guid.NewGuid())]);

		List<YnabMemoSyncResult> results = await _service.SyncMemosBulkAsync(
			[receipt.Receipt.Id], YnabMemoBulkBudget.Unlimited, CancellationToken.None);

		results.Should().ContainSingle().Which.Outcome.Should().Be(YnabMemoSyncOutcome.Ambiguous);
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	#endregion

	#region Reconciled Skip Tests

	[Fact]
	public async Task SyncMemosByReceipt_AllCandidatesReconciled_ReturnsReconciledSkipped()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		YnabTransaction reconciledTx = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart", "reconciled");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([reconciledTx], 0));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.ReconciledSkipped);
		results[0].Error.Should().Contain("reconciled");
		// Should NOT call UpdateTransactionMemoAsync
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task SyncMemosByReceipt_MixedReconciledAndCleared_SyncsNonReconciled()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		YnabTransaction reconciledTx = CreateYnabTransaction("yt-reconciled", transaction.Date, -25500, "Walmart", "reconciled");
		YnabTransaction clearedTx = CreateYnabTransaction("yt-cleared", transaction.Date, -25500, "Walmart", "cleared");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([reconciledTx, clearedTx], 0));
		SetupFreshRead(clearedTx);

		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-cleared", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		results[0].YnabTransactionId.Should().Be("yt-cleared");
	}

	[Fact]
	public async Task SyncMemosByReceipt_UnclearedTransaction_NotSkipped()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		YnabTransaction unclearedTx = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart", "uncleared");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([unclearedTx], 0));
		SetupFreshRead(unclearedTx);

		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle();
		results[0].Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
	}

	#endregion

	#region Resolve Reconciled Skip Tests

	[Fact]
	public async Task ResolveMemoSync_ReconciledTransaction_ReturnsReconciledSkipped()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		_transactionRepoMock
			.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);

		YnabTransaction reconciledTx = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart", "reconciled");
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(Found(reconciledTx));

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(
			transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.ReconciledSkipped);
		result.YnabTransactionId.Should().Be("yt-1");
		result.Error.Should().Contain("reconciled");
		// Should NOT call UpdateTransactionMemoAsync
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	#endregion

	#region Resolve Tests

	[Fact]
	public async Task ResolveMemoSync_ValidTransaction_Syncs()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		_transactionRepoMock
			.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);

		YnabTransaction ynabTx = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(Found(ynabTx));

		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		SetupNoExistingSyncRecord(transaction.Id);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(
			transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		result.YnabTransactionId.Should().Be("yt-1");
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), ClaimToken, YnabSyncStatus.Synced, "yt-1", null, CancellationToken.None), Times.Once);
	}

	#endregion

	#region Resolve Check Tests

	[Theory]
	[InlineData("acc-other", -25500, false, YnabBindingCheck.DifferentAccount)]
	[InlineData("acc-1", -12000, false, YnabBindingCheck.DifferentAmount)]
	[InlineData("acc-1", -25500, true, YnabBindingCheck.BoundToAnotherPayment)]
	public async Task ResolveMemoSync_ChoiceFailsACheck_RefusesWithoutWriting(
		string ynabAccountId, long amount, bool boundToAnotherPayment, string expectedError)
	{
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		_transactionRepoMock.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>())).ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);
		YnabTransaction remote = new("yt-1", transaction.Date, amount, null, "cleared", true, ynabAccountId, null, "Walmart");
		_ynabClientMock.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>())).ReturnsAsync(Found(remote));
		_syncRecordServiceMock.Setup(s => s.GetYnabTransactionIdsBoundToOthersAsync(
				BudgetId, It.Is<IReadOnlyCollection<string>>(ids => ids.Contains("yt-1")), transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(boundToAnotherPayment ? new HashSet<string> { "yt-1" } : new HashSet<string>());

		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be(expectedError);
		result.YnabTransactionId.Should().BeNull();
		VerifyNothingWritten();
	}

	[Fact]
	public async Task ResolveMemoSync_UnmappedAccount_FailsWithoutCallingYnab()
	{
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		transaction.Card = new() { AccountId = Guid.NewGuid() };
		_transactionRepoMock.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>())).ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);

		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be(YnabMemoSyncService.UnmappedAccountError);
		_ynabClientMock.Verify(c => c.LookUpTransactionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		VerifyNothingWritten();
	}

	private void VerifyNothingWritten()
	{
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		_syncRecordServiceMock.Verify(s => s.CreateAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<YnabSyncType>(), It.IsAny<CancellationToken>()), Times.Never);
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	#endregion

	#region Memo Claim Tests

	[Fact]
	public async Task ResolveMemoSync_ClaimHeldElsewhere_ReturnsInProgressWithoutPatching()
	{
		// Arrange
		TransactionEntity transaction = ArrangeResolve(memoHasReceiptLink: false);
		SetupSyncRecordCreation();
		SetupNoExistingSyncRecord(transaction.Id);
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync((Guid?)null);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be(YnabMemoSyncService.MemoSyncInProgressError);
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		VerifyNoCompletion();
	}

	[Fact]
	public async Task ResolveMemoSync_NoRecord_CreatesRecordBeforeClaiming()
	{
		// Arrange
		TransactionEntity transaction = ArrangeResolve(memoHasReceiptLink: false);
		SetupNoExistingSyncRecord(transaction.Id);
		Guid createdId = Guid.NewGuid();
		_syncRecordServiceMock
			.Setup(s => s.CreateAsync(transaction.Id, BudgetId, YnabSyncType.MemoUpdate, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabSyncRecordDto(
				createdId, transaction.Id, null, BudgetId, null, YnabSyncType.MemoUpdate,
				YnabSyncStatus.Pending, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
		SetupSyncRecordUpdate();

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(createdId, It.IsAny<CancellationToken>()), Times.Once);
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			createdId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, CancellationToken.None), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_LinkPresentAndRepairClaimHeld_WritesNothingAndReturnsAlreadySynced()
	{
		// Arrange
		TransactionEntity transaction = ArrangeResolve(memoHasReceiptLink: true);
		Guid recordId = Guid.NewGuid();
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabSyncRecordDto(
				recordId, transaction.Id, null, BudgetId, null, YnabSyncType.MemoUpdate,
				YnabSyncStatus.Failed, null, "old failure", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(recordId, It.IsAny<CancellationToken>()))
			.ReturnsAsync((Guid?)null);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(recordId, It.IsAny<CancellationToken>()), Times.Once);
		VerifyNoCompletion();
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_PatchRejected_CompletesFailedBoundToMatchWithClaimToken()
	{
		// Arrange: the transaction exists in YNAB; YNAB rejected the memo write, so the record
		// keeps its binding to the matched transaction and a push never sends it again.
		TransactionEntity transaction = ArrangeResolve(memoHasReceiptLink: false);
		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		SetupNoExistingSyncRecord(transaction.Id);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(PatchRejected());

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be("patch rejected");
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), ClaimToken, YnabSyncStatus.Failed, "yt-1", "patch rejected", CancellationToken.None), Times.Once);
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), YnabSyncStatus.Synced, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_SyncedCompletionThrows_StillReturnsSynced()
	{
		// Arrange
		TransactionEntity transaction = ArrangeResolve(memoHasReceiptLink: false);
		SetupSyncRecordCreation();
		SetupNoExistingSyncRecord(transaction.Id);
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(ClaimToken);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(It.IsAny<Guid>(), ClaimToken, YnabSyncStatus.Synced, "yt-1", null, It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		result.YnabTransactionId.Should().Be("yt-1");
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), YnabSyncStatus.Failed, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_SnapshotStaleUnderClaim_PatchesMemoBuiltFromFreshCopy()
	{
		// Arrange: an earlier attempt completed and released its claim. The memo was then
		// edited in YNAB, so this attempt's pre-claim snapshot no longer matches YNAB.
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: "old memo", freshMemo: "edited in YNAB");

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		arranged.PatchedMemos.Should().ContainSingle()
			.Which.Should().Be(YnabMemoSyncService.FormatMemo("edited in YNAB", arranged.ReceiptLink));
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.Is<string>(memo => memo.Contains("old memo")), It.IsAny<CancellationToken>()), Times.Never);
		arranged.Calls.Should().Equal("get", "claim", "get", "patch", "complete");
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, CancellationToken.None), Times.Once);
		VerifyNoRelease();
	}

	[Fact]
	public async Task ResolveMemoSync_FreshCopyAlreadyLinked_CompletesSyncedWithoutPatching()
	{
		// Arrange: another attempt wrote the link after this attempt took its snapshot.
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: "groceries | Receipt: {link}");

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		result.YnabTransactionId.Should().Be("yt-1");
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, CancellationToken.None), Times.Once);
		VerifyNoRelease();
	}

	[Fact]
	public async Task ResolveMemoSync_FreshReadThrowsUnderClaim_CompletesFailedBoundToMatchWithoutPatching()
	{
		// Arrange: a read failure does not undo the match, so the record keeps its binding.
		ClaimedResolve arranged = ArrangeClaimedResolve(
			snapshotMemo: null, freshMemo: null, freshReadFailure: new HttpRequestException("read rejected"));

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be("read rejected");
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Failed, "yt-1", "read rejected", CancellationToken.None), Times.Once);
		VerifyNoRelease();
	}

	[Fact]
	public async Task ResolveMemoSync_FreshReadGoneUnderClaim_CompletesFailedKeepingBindingThenReplans()
	{
		// Arrange: the match vanished after the snapshot. The claim path never drops a
		// binding itself; the record is bound to the gone transaction, so resolve re-plans.
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null, freshMissing: true);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert: the claim path records the failure without dropping the binding; the
		// re-plan then drops it and finds no other match.
		result.Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Failed, null, "YNAB transaction not found.", CancellationToken.None), Times.Once);
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateNotFoundAsync(
			arranged.RecordId, ClaimToken, "yt-1", "YNAB transaction not found.", CancellationToken.None), Times.Once);
		VerifyNoRelease();
		_transactionRepoMock.Verify(r => r.GetWithAccountByReceiptIdAsync(arranged.Transaction.ReceiptId, It.IsAny<CancellationToken>()), Times.Once,
			"a payment bound to a gone transaction is re-planned");
	}

	[Fact]
	public async Task ResolveMemoSync_FreshReadUnconfirmedUnderClaim_CompletesFailedKeepingBindingWithoutReplan()
	{
		// Arrange: a 404 YNAB did not prove (the budget may be missing).
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null, freshUnconfirmed: true);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be(YnabMemoSyncService.YnabTransactionUnconfirmedError);
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Failed, null, YnabMemoSyncService.YnabTransactionUnconfirmedError, CancellationToken.None), Times.Once);
		VerifyNoNotFoundCompletion();
		_transactionRepoMock.Verify(r => r.GetWithAccountByReceiptIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_FreshCopyReconciled_SkipsWithoutCompletingAndReleasesClaim()
	{
		// Arrange: the transaction was reconciled in YNAB after the snapshot was taken.
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null, freshClearedStatus: "reconciled");

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.ReconciledSkipped);
		VerifyNoPatch();
		VerifyNoCompletion();
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_FailedCompletionThrowsAfterPatchFailure_ReportsPatchErrorAndReleasesClaim()
	{
		// Arrange
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(PatchRejected());
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(arranged.RecordId, ClaimToken, YnabSyncStatus.Failed, "yt-1", "patch rejected", It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));

		// Act
		YnabMemoSyncResult? result = null;
		Exception? thrown = null;
		try
		{
			result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);
		}
		catch (Exception ex)
		{
			thrown = ex;
		}

		// Assert
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
		thrown.Should().BeNull("the PATCH failure is the outcome to report, not the failed status write");
		result!.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be("patch rejected");
	}

	[Fact]
	public async Task ResolveMemoSync_SyncedCompletionThrowsUnderClaim_ReturnsSyncedAndReleasesClaim()
	{
		// Arrange
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(arranged.RecordId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		result.YnabTransactionId.Should().Be("yt-1");
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_CancelledDuringPatch_PropagatesAndReleasesClaim()
	{
		// Arrange
		using CancellationTokenSource cancellation = new();
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ThrowsAsync(new OperationCanceledException(cancellation.Token));

		// Act
		Func<Task> act = () => _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", cancellation.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>();
		VerifyNoCompletion();
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_ReleaseThrowsAfterReconciledSkip_KeepsSkipOutcome()
	{
		// Arrange
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null, freshClearedStatus: "reconciled");
		_syncRecordServiceMock
			.Setup(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.ReconciledSkipped);
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_ReleaseThrowsAfterCancellation_PropagatesCancellation()
	{
		// Arrange
		using CancellationTokenSource cancellation = new();
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), cancellation.Token))
			.Callback(() => cancellation.Cancel())
			.ThrowsAsync(new OperationCanceledException(cancellation.Token));
		_syncRecordServiceMock
			.Setup(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));

		// Act
		Func<Task> act = () => _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", cancellation.Token);

		// Assert
		await act.Should().ThrowAsync<OperationCanceledException>();
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_CompletionThrowsAfterFreshReadFailure_ReportsReadErrorAndReleasesClaim()
	{
		// Arrange
		ClaimedResolve arranged = ArrangeClaimedResolve(
			snapshotMemo: null, freshMemo: null, freshReadFailure: new HttpRequestException("read rejected"));
		SetupCompletionThrows(arranged);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be("read rejected");
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_CompletionThrowsAfterFreshReadGone_ReleasesClaimAndStillReplans()
	{
		// Arrange
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null, freshMissing: true);
		SetupCompletionThrows(arranged);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
		VerifyNoPatch();
		// Each failed recording releases its claim: the resolve's own, then the re-plan's unbind.
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Exactly(2));
	}

	[Fact]
	public async Task ResolveMemoSync_CompletionThrowsWhenFreshCopyAlreadyLinked_ReturnsAlreadySyncedAndReleasesClaim()
	{
		// Arrange
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: "Receipt: {link}");
		SetupCompletionThrows(arranged);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		result.YnabTransactionId.Should().Be("yt-1");
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	[Fact]
	public async Task ResolveMemoSync_RepairCompletionThrows_ReturnsAlreadySyncedAndReleasesClaim()
	{
		// Arrange: the pre-claim snapshot already holds the link, so the Failed record only
		// needs repairing, and the repair's status write fails.
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: "Receipt: {link}", freshMemo: null);
		SetupCompletionThrows(arranged);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		result.YnabTransactionId.Should().Be("yt-1");
		arranged.Calls.Should().Equal("get", "claim", "complete", "release");
		VerifyNoPatch();
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, CancellationToken.None), Times.Once);
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(arranged.RecordId, ClaimToken), Times.Once);
	}

	private void SetupCompletionThrows(ClaimedResolve arranged)
	{
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(arranged.RecordId, ClaimToken, It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
			.Callback(() => arranged.Calls.Add("complete"))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateNotFoundAsync(arranged.RecordId, ClaimToken, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Callback(() => arranged.Calls.Add("complete"))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));
	}

	private static HttpRequestException PatchRejected() => new("patch rejected", null, HttpStatusCode.BadRequest);

	private sealed record ClaimedResolve(
		TransactionEntity Transaction, Guid RecordId, string ReceiptLink, List<string> Calls, List<string> PatchedMemos);

	/// <summary>
	/// Arranges a resolve whose pre-claim snapshot and under-claim read differ. A "{link}"
	/// placeholder in either memo is replaced with the receipt link.
	/// </summary>
	private ClaimedResolve ArrangeClaimedResolve(
		string? snapshotMemo, string? freshMemo, string freshClearedStatus = "cleared",
		Exception? freshReadFailure = null, bool freshMissing = false, bool freshUnconfirmed = false)
	{
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		string receiptLink = $"/receipts/{receipt.Id}";
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		_transactionRepoMock
			.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);

		// A payment whose target turns out to be gone is re-planned against its receipt.
		SetupTransactionRepo(receipt.Id, [transaction]);
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));

		List<string> calls = [];
		List<string> patchedMemos = [];
		YnabTransaction snapshot = new("yt-1", transaction.Date, -25500, snapshotMemo?.Replace("{link}", receiptLink), "cleared", true, "acc-1", null, "Walmart");
		YnabTransaction fresh = new("yt-1", transaction.Date, -25500, freshMemo?.Replace("{link}", receiptLink), freshClearedStatus, true, "acc-1", null, "Walmart");
		int reads = 0;
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.Returns(() =>
			{
				calls.Add("get");
				if (reads++ == 0)
				{
					return Task.FromResult(Found(snapshot));
				}

				return freshReadFailure is not null
					? Task.FromException<YnabTransactionLookup>(freshReadFailure)
					: Task.FromResult<YnabTransactionLookup>(
						freshMissing ? new YnabTransactionLookup.Gone()
						: freshUnconfirmed ? new YnabTransactionLookup.Unconfirmed()
						: Found(fresh));
			});
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Callback((string _, string _, string memo, CancellationToken _) =>
			{
				calls.Add("patch");
				patchedMemos.Add(memo);
			})
			.Returns(Task.CompletedTask);

		Guid recordId = Guid.NewGuid();
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabSyncRecordDto(
				recordId, transaction.Id, "yt-1", BudgetId, null, YnabSyncType.MemoUpdate,
				YnabSyncStatus.Failed, null, "earlier attempt failed", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(recordId, It.IsAny<CancellationToken>()))
			.Callback(() => calls.Add("claim"))
			.ReturnsAsync(ClaimToken);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
			.Callback(() => calls.Add("complete"))
			.ReturnsAsync(true);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateNotFoundAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Callback(() => calls.Add("complete"))
			.ReturnsAsync(true);
		_syncRecordServiceMock
			.Setup(s => s.ReleaseMemoUpdateClaimAsync(It.IsAny<Guid>(), It.IsAny<Guid>()))
			.Callback(() => calls.Add("release"))
			.ReturnsAsync(true);

		return new ClaimedResolve(transaction, recordId, receiptLink, calls, patchedMemos);
	}

	private void VerifyNoPatch() =>
		_ynabClientMock.Verify(c => c.UpdateTransactionMemoAsync(
			It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

	private void VerifyNoRelease() =>
		_syncRecordServiceMock.Verify(s => s.ReleaseMemoUpdateClaimAsync(It.IsAny<Guid>(), It.IsAny<Guid>()), Times.Never);

	private TransactionEntity ArrangeResolve(bool memoHasReceiptLink)
	{
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		string? memo = memoHasReceiptLink ? $"Receipt: /receipts/{receipt.Id}" : null;
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		_transactionRepoMock
			.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);
		YnabTransaction remote = new("yt-1", transaction.Date, -25500, memo, "cleared", true, "acc-1", null, "Walmart");
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(Found(remote));
		return transaction;
	}

	private void VerifyNoCompletion() =>
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(),
			It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);

	#endregion

	#region True Outcome Tests

	public static TheoryData<Exception> IndefinitePatchFailures() => new()
	{
		new TaskCanceledException("The request was canceled due to the configured HttpClient.Timeout"),
		new HttpRequestException("server error", null, HttpStatusCode.InternalServerError),
		new HttpRequestException("connection reset"),
	};

	[Theory]
	[MemberData(nameof(IndefinitePatchFailures))]
	public async Task ResolveMemoSync_PatchOutcomeUnknown_CompletesUnknownBoundToMatch(Exception failure)
	{
		// Arrange: a timeout or server error may follow a PATCH YNAB applied, so the outcome
		// is recorded as Unknown rather than Failed. The caller did not cancel.
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(failure);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		string expected = $"YNAB may have applied the memo: {failure.Message}. Sync again to confirm.";
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be(expected);
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			arranged.RecordId, ClaimToken, YnabSyncStatus.Unknown, "yt-1", expected, CancellationToken.None), Times.Once);
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), YnabSyncStatus.Failed, It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
		VerifyNoRelease();
	}

	[Fact]
	public async Task ResolveMemoSync_SyncedRecordingFailsOnce_RetriesAndRecordsSyncedWithoutRelease()
	{
		// Arrange: YNAB accepted the PATCH; the first local write fails transiently.
		YnabMemoSyncService service = ServiceWithImmediateRetries();
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		int writes = 0;
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(arranged.RecordId, ClaimToken, YnabSyncStatus.Synced, "yt-1", null, It.IsAny<CancellationToken>()))
			.Returns(() => writes++ == 0
				? Task.FromException<bool>(new InvalidOperationException("database unavailable"))
				: Task.FromResult(true));

		// Act
		YnabMemoSyncResult result = await service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		writes.Should().Be(2);
		VerifyNoRelease();
	}

	[Fact]
	public async Task ResolveMemoSync_SyncedRecordingKeepsFailing_GivesUpAfterRetriesAndReleasesClaim()
	{
		// Arrange
		YnabMemoSyncService service = ServiceWithImmediateRetries();
		ClaimedResolve arranged = ArrangeClaimedResolve(snapshotMemo: null, freshMemo: null);
		SetupCompletionThrows(arranged);

		// Act
		YnabMemoSyncResult result = await service.ResolveMemoSyncAsync(arranged.Transaction.Id, "yt-1", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		arranged.Calls.Should().Equal("get", "claim", "get", "patch", "complete", "complete", "complete", "release");
	}

	[Fact]
	public async Task ResolveMemoSync_BoundTargetDeleted_ReplansAndBindsThePaymentToItsNewYnabTransaction()
	{
		// Arrange: YNAB deleted the bound transaction but still holds the payment under a new id.
		ReplanScenario scenario = ArrangeReplan(lookup: new YnabTransactionLookup.Gone(), pushStatus: null);
		YnabTransaction replacement = CreateYnabTransaction("yt-new", scenario.Transaction.Date, -25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, scenario.Transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([replacement], 42));
		SetupFreshRead(replacement);
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-new", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(scenario.Transaction.Id, "yt-gone", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Synced);
		result.YnabTransactionId.Should().Be("yt-new");
		scenario.Memo.Record.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		scenario.Memo.Record.YnabTransactionId.Should().Be("yt-new");
		YnabTransactionPresence.IsAlreadyInYnab(null, 0, scenario.Memo.Record.SyncStatus, scenario.Memo.Record.YnabTransactionId)
			.Should().BeTrue("the payment is in YNAB under its new id and must not be pushed");
	}

	[Theory]
	[InlineData(null, false)]
	[InlineData(YnabSyncStatus.Synced, true)]
	public async Task ResolveMemoSync_BoundTargetDeletedAndNoMatch_FreesThePaymentOnlyWithoutASyncedPush(
		YnabSyncStatus? pushStatus, bool stillInYnab)
	{
		// Arrange: YNAB deleted the bound transaction and holds nothing else for the payment.
		ReplanScenario scenario = ArrangeReplan(lookup: new YnabTransactionLookup.Gone(), pushStatus);
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, scenario.Transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(scenario.Transaction.Id, "yt-gone", CancellationToken.None);

		// Assert: the re-plan found no match, so the stale binding is gone.
		result.Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
		scenario.Memo.Record.SyncStatus.Should().Be(YnabSyncStatus.Failed);
		scenario.Memo.Record.YnabTransactionId.Should().BeNull();
		YnabTransactionPresence.IsAlreadyInYnab(pushStatus, pushStatus is null ? 0 : 1, scenario.Memo.Record.SyncStatus, scenario.Memo.Record.YnabTransactionId)
			.Should().Be(stillInYnab, "only a payment with no match and no synced push may be pushed");
		VerifyNoPatch();
	}

	[Fact]
	public async Task ResolveMemoSync_ReplanOnReceiptWithOtherPayments_LeavesThemAloneAndHonoursTheirReservations()
	{
		// Arrange: payment A is bound to a transaction YNAB deleted. Its receipt has two other
		// payments: B is bound to "yt-sib", the only candidate that would match A, and C is
		// bound to another transaction YNAB also deleted.
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity paymentA = CreateTransaction(receipt.Id, 25.50m);
		TransactionEntity paymentB = CreateTransaction(receipt.Id, 25.50m);
		TransactionEntity paymentC = CreateTransaction(receipt.Id, 10.00m);
		_transactionRepoMock
			.Setup(r => r.GetByIdAsync(paymentA.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(paymentA);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [paymentA, paymentB, paymentC]);
		Guid recordB = SetupMemoRecord(paymentB.Id, YnabSyncStatus.Synced, "yt-sib");
		Guid recordC = SetupMemoRecord(paymentC.Id, YnabSyncStatus.Synced, "yt-c-gone");
		MemoRecordState memoA = TrackMemoRecord(paymentA.Id, YnabSyncStatus.Synced, "yt-gone");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, paymentA.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([CreateYnabTransaction("yt-sib", paymentA.Date, -25500, "Walmart")], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Gone());

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(paymentA.Id, "yt-gone", CancellationToken.None);

		// Assert: A drops its stale binding but does not take B's reserved transaction.
		result.LocalTransactionId.Should().Be(paymentA.Id);
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Ambiguous);
		result.AmbiguousCandidates.Should().ContainSingle().Which.Id.Should().Be("yt-sib");
		memoA.Record.YnabTransactionId.Should().BeNull();
		VerifyNoPatch();

		// The other payments are neither repaired, claimed nor written, and C's stale binding
		// is not even looked up.
		foreach (Guid siblingRecord in new[] { recordB, recordC })
		{
			_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(siblingRecord, It.IsAny<CancellationToken>()), Times.Never);
			_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateAsync(siblingRecord, It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(),
				It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
			_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateNotFoundAsync(siblingRecord, It.IsAny<Guid>(), It.IsAny<string>(),
				It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		}
		_ynabClientMock.Verify(c => c.LookUpTransactionAsync(BudgetId, "yt-c-gone", It.IsAny<CancellationToken>()), Times.Never);
		_syncRecordServiceMock.Verify(s => s.CreateAsync(It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<YnabSyncType>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_BudgetLevelNotFound_KeepsBindingWithoutClaimOrReplan()
	{
		// Arrange: YNAB answered 404 but did not confirm the budget, so the transaction may
		// still be there.
		ReplanScenario scenario = ArrangeReplan(lookup: new YnabTransactionLookup.Unconfirmed(), pushStatus: null);

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(scenario.Transaction.Id, "yt-gone", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be(YnabMemoSyncService.YnabTransactionUnconfirmedError);
		scenario.Memo.Record.SyncStatus.Should().Be(YnabSyncStatus.Synced);
		scenario.Memo.Record.YnabTransactionId.Should().Be("yt-gone");
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
		_transactionRepoMock.Verify(r => r.GetWithAccountByReceiptIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task ResolveMemoSync_TargetGoneAndRecordBoundElsewhere_LeavesRecordAloneWithoutReplan()
	{
		// Arrange: only the requested transaction is gone; the record's own binding was
		// never observed missing, so it stays.
		ReplanScenario scenario = ArrangeReplan(lookup: new YnabTransactionLookup.Gone(), pushStatus: null, boundId: "yt-other");

		// Act
		YnabMemoSyncResult result = await _service.ResolveMemoSyncAsync(scenario.Transaction.Id, "yt-gone", CancellationToken.None);

		// Assert
		result.Outcome.Should().Be(YnabMemoSyncOutcome.Failed);
		result.Error.Should().Be("YNAB transaction not found.");
		scenario.Memo.Record.YnabTransactionId.Should().Be("yt-other");
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
		_transactionRepoMock.Verify(r => r.GetWithAccountByReceiptIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task SyncMemosByReceipt_BoundTransactionNotFoundButBudgetUnconfirmed_KeepsBinding()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupMemoRecord(transaction.Id, YnabSyncStatus.Synced, "yt-1");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Unconfirmed());

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle().Which.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
		VerifyNoNotFoundCompletion();
	}

	[Fact]
	public async Task SyncMemosByReceipt_CandidateGoneUnderClaim_KeepsBindingAndDoesNotReplanInline()
	{
		// Arrange: the candidate was in the date fetch but is gone by the time it is read
		// under the claim. Re-planning inline would skip the operation's reservations.
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		MemoRecordState memo = TrackMemoRecord(transaction.Id, YnabSyncStatus.Failed, "yt-1");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart")], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Gone());

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle().Which.Error.Should().Be("YNAB transaction not found.");
		memo.Record.YnabTransactionId.Should().Be("yt-1", "the next sync's stale-binding check drops it");
		VerifyNoNotFoundCompletion();
		_transactionRepoMock.Verify(r => r.GetWithAccountByReceiptIdAsync(receipt.Id, It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task SyncMemosByReceipt_BoundTransactionDeletedInYnab_UnbindsAndPlansAgain()
	{
		// Arrange: a Synced record is bound to a transaction later deleted in YNAB. It is
		// absent from the date fetch and the lookup by id finds nothing.
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		Guid recordId = Guid.NewGuid();
		_syncRecordServiceMock
			.SetupSequence(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MemoRecord(recordId, transaction.Id, YnabSyncStatus.Synced, "yt-gone"))
			.ReturnsAsync(MemoRecord(recordId, transaction.Id, YnabSyncStatus.Synced, "yt-gone"))
			.ReturnsAsync(MemoRecord(recordId, transaction.Id, YnabSyncStatus.Failed, null));
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-gone", It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Gone());
		SetupSyncRecordUpdate();
		SetupNotFoundCompletion();

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert: the record is unbound and the payment is planned afresh (no match today).
		results.Should().ContainSingle().Which.Outcome.Should().Be(YnabMemoSyncOutcome.NoMatch);
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateNotFoundAsync(
			recordId, ClaimToken, "yt-gone", "YNAB transaction not found.", CancellationToken.None), Times.Once);
	}

	[Fact]
	public async Task SyncMemosByReceipt_BoundTransactionMovedToAnotherDate_KeepsBinding()
	{
		// Arrange: the bound transaction is absent from the date fetch but still in YNAB.
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupMemoRecord(transaction.Id, YnabSyncStatus.Synced, "yt-moved");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-moved", It.IsAny<CancellationToken>()))
			.ReturnsAsync(Found(CreateYnabTransaction("yt-moved", transaction.Date.AddDays(-3), -25500, "Walmart")));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle().Which.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		_syncRecordServiceMock.Verify(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
		VerifyNoNotFoundCompletion();
	}

	[Fact]
	public async Task SyncMemosByReceipt_BoundTransactionLookupFails_KeepsBinding()
	{
		// Arrange: a failed lookup proves nothing about the bound transaction.
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupMemoRecord(transaction.Id, YnabSyncStatus.Synced, "yt-1");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ThrowsAsync(new HttpRequestException("server error", null, HttpStatusCode.InternalServerError));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle().Which.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		VerifyNoNotFoundCompletion();
	}

	[Fact]
	public async Task SyncMemosByReceipt_UnbindingFailsLocally_KeepsBindingAndFinishesSync()
	{
		// Arrange: the bound transaction is gone from YNAB, but claiming the record fails.
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupMemoRecord(transaction.Id, YnabSyncStatus.Synced, "yt-gone");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 42));
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-gone", It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Gone());
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("database unavailable"));

		// Act
		List<YnabMemoSyncResult> results = await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert
		results.Should().ContainSingle().Which.Outcome.Should().Be(YnabMemoSyncOutcome.AlreadySynced);
		VerifyNoNotFoundCompletion();
	}

	private YnabMemoSyncService ServiceWithImmediateRetries() => new(
		_ynabClientMock.Object,
		_budgetSelectionMock.Object,
		_mappingServiceMock.Object,
		_syncRecordServiceMock.Object,
		_transactionRepoMock.Object,
		_receiptRepoMock.Object,
		_loggerMock.Object)
	{
		CompletionRetryDelays = [TimeSpan.Zero, TimeSpan.Zero],
	};

	private static YnabTransactionLookup Found(YnabTransaction transaction) => new YnabTransactionLookup.Found(transaction);

	private sealed record ReplanScenario(TransactionEntity Transaction, MemoRecordState Memo);

	/// <summary>
	/// Arranges a resolve of "yt-gone" for a payment whose memo record is Synced and bound to
	/// <paramref name="boundId"/>, with the payment's receipt ready to be re-planned.
	/// </summary>
	private ReplanScenario ArrangeReplan(YnabTransactionLookup lookup, YnabSyncStatus? pushStatus, string boundId = "yt-gone")
	{
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);
		_transactionRepoMock
			.Setup(r => r.GetByIdAsync(transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(transaction);
		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		MemoRecordState memo = TrackMemoRecord(transaction.Id, YnabSyncStatus.Synced, boundId);
		if (pushStatus is YnabSyncStatus status)
		{
			_syncRecordServiceMock
				.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transaction.Id, YnabSyncType.TransactionPush, BudgetId, It.IsAny<CancellationToken>()))
				.ReturnsAsync(new YnabSyncRecordDto(Guid.NewGuid(), transaction.Id, "yt-pushed", BudgetId, null,
					YnabSyncType.TransactionPush, status, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1));
		}

		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, "yt-gone", It.IsAny<CancellationToken>()))
			.ReturnsAsync(lookup);
		return new ReplanScenario(transaction, memo);
	}

	private sealed class MemoRecordState(YnabSyncRecordDto record)
	{
		public YnabSyncRecordDto Record { get; set; } = record;
	}

	/// <summary>Backs the payment's memo record with state the service's writes change.</summary>
	private MemoRecordState TrackMemoRecord(Guid transactionId, YnabSyncStatus status, string? ynabTransactionId)
	{
		MemoRecordState state = new(MemoRecord(Guid.NewGuid(), transactionId, status, ynabTransactionId));
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transactionId, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(() => state.Record);
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(ClaimToken);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
			.Callback((Guid _, Guid _, YnabSyncStatus newStatus, string? boundId, string? error, CancellationToken _) =>
				state.Record = state.Record with { SyncStatus = newStatus, YnabTransactionId = boundId ?? state.Record.YnabTransactionId, LastError = error })
			.ReturnsAsync(true);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateNotFoundAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Callback((Guid _, Guid _, string missing, string error, CancellationToken _) =>
				state.Record = state.Record with
				{
					SyncStatus = YnabSyncStatus.Failed,
					YnabTransactionId = state.Record.YnabTransactionId == missing ? null : state.Record.YnabTransactionId,
					LastError = error,
				})
			.ReturnsAsync(true);
		return state;
	}

	private static YnabSyncRecordDto MemoRecord(Guid recordId, Guid transactionId, YnabSyncStatus status, string? ynabTransactionId) =>
		new(recordId, transactionId, ynabTransactionId, BudgetId, null, YnabSyncType.MemoUpdate,
			status, null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow);

	private Guid SetupMemoRecord(Guid transactionId, YnabSyncStatus status, string? ynabTransactionId)
	{
		Guid recordId = Guid.NewGuid();
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transactionId, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MemoRecord(recordId, transactionId, status, ynabTransactionId));
		return recordId;
	}

	private void SetupNotFoundCompletion() =>
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateNotFoundAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);

	private void VerifyNoNotFoundCompletion() =>
		_syncRecordServiceMock.Verify(s => s.CompleteMemoUpdateNotFoundAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);

	#endregion

	#region Server Knowledge Tests

	[Fact]
	public async Task SyncMemosByReceipt_RepeatedDateFilteredFetchesDoNotReuseReturnedCursor()
	{
		// Arrange
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		YnabTransaction ynabTx = CreateYnabTransaction("yt-1", transaction.Date, -25500, "Walmart");
		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([ynabTx], 5678));

		SetupSyncRecordCreation();
		SetupSyncRecordUpdate();
		_ynabClientMock
			.Setup(c => c.UpdateTransactionMemoAsync(BudgetId, "yt-1", It.IsAny<string>(), It.IsAny<CancellationToken>()))
			.Returns(Task.CompletedTask);

		// The returned cursor describes only this date window. A later operation must
		// fetch the full window again rather than skip transactions using that cursor.
		await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);
		await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		_ynabClientMock.Verify(
			c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, null, It.IsAny<CancellationToken>()),
			Times.Exactly(2));
		_ynabClientMock.Verify(
			c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.Is<long?>(cursor => cursor.HasValue), It.IsAny<CancellationToken>()),
			Times.Never);
	}

	[Fact]
	public async Task SyncMemosByReceipt_DoesNotPassServerKnowledgeToApiClient()
	{
		// Arrange: memo sync should do full fetches, NOT delta sync
		SetupBudgetSelection(BudgetId);
		ReceiptEntity receipt = CreateReceipt("Walmart");
		TransactionEntity transaction = CreateTransaction(receipt.Id, 25.50m);

		SetupReceiptRepo(receipt);
		SetupTransactionRepo(receipt.Id, [transaction]);
		SetupNoExistingSyncRecord(transaction.Id);

		_ynabClientMock
			.Setup(c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, It.IsAny<long?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([], 1000));

		// Act
		await _service.SyncMemosByReceiptAsync(receipt.Id, CancellationToken.None);

		// Assert: API client was called WITHOUT lastKnowledgeOfServer (null)
		_ynabClientMock.Verify(
			c => c.GetTransactionsByDateAsync(BudgetId, transaction.Date, null, It.IsAny<CancellationToken>()),
			Times.Once);
	}

	#endregion

	#region Helpers

	private void SetupBudgetSelection(string? budgetId)
	{
		_budgetSelectionMock
			.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>()))
			.ReturnsAsync(budgetId);
	}

	private ReceiptEntity CreateReceipt(string location)
	{
		return new ReceiptEntity
		{
			Id = Guid.NewGuid(),
			Location = location,
			Date = DateOnly.FromDateTime(DateTime.Today),
		};
	}

	private TransactionEntity CreateTransaction(Guid receiptId, decimal amount)
	{
		return new TransactionEntity
		{
			Id = Guid.NewGuid(),
			ReceiptId = receiptId,
			CardId = Guid.NewGuid(),
			Card = new() { AccountId = AccountId },
			Amount = amount,
			AmountCurrency = Currency.USD,
			Date = DateOnly.FromDateTime(DateTime.Today),
		};
	}

	private YnabTransaction CreateYnabTransaction(string id, DateOnly date, long amount, string? payeeName, string clearedStatus = "cleared")
	{
		return new YnabTransaction(id, date, amount, null, clearedStatus, true, "acc-1", null, payeeName);
	}

	private void SetupReceiptRepo(ReceiptEntity receipt)
	{
		_receiptRepoMock
			.Setup(r => r.GetByIdAsync(receipt.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(receipt);
	}

	private void SetupTransactionRepo(Guid receiptId, List<TransactionEntity> transactions)
	{
		_transactionRepoMock
			.Setup(r => r.GetWithAccountByReceiptIdAsync(receiptId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(transactions);
	}

	private void SetupNoExistingSyncRecord(Guid transactionId)
	{
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(transactionId, YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordDto?)null);
	}

	private void SetupNoExistingSyncRecordForAny()
	{
		_syncRecordServiceMock
			.Setup(s => s.GetByTransactionTypeAndBudgetAsync(It.IsAny<Guid>(), YnabSyncType.MemoUpdate, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync((YnabSyncRecordDto?)null);
	}

	private void SetupSyncRecordCreation()
	{
		_syncRecordServiceMock
			.Setup(s => s.CreateAsync(It.IsAny<Guid>(), It.IsAny<string>(), YnabSyncType.MemoUpdate, It.IsAny<CancellationToken>()))
			.ReturnsAsync((Guid txId, string budget, YnabSyncType type, CancellationToken _) =>
				new YnabSyncRecordDto(
					Guid.NewGuid(), txId, null, budget, null,
					type, YnabSyncStatus.Pending,
					null, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
	}

	// The memo is computed from a copy read under the claim, not from the date snapshot.
	private void SetupFreshRead(YnabTransaction current)
	{
		_ynabClientMock
			.Setup(c => c.LookUpTransactionAsync(BudgetId, current.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(Found(current));
	}

	private void SetupSyncRecordUpdate()
	{
		_syncRecordServiceMock
			.Setup(s => s.TryClaimMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(ClaimToken);
		_syncRecordServiceMock
			.Setup(s => s.CompleteMemoUpdateAsync(It.IsAny<Guid>(), It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);
	}

	#endregion
}
