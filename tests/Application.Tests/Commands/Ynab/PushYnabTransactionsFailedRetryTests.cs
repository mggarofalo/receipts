using Application.Commands.Ynab.PushTransactions;
using Application.Interfaces.Services;
using Application.Models;
using Application.Models.Ynab;
using Common;
using Domain;
using Domain.Aggregates;
using FluentAssertions;
using Moq;

namespace Application.Tests.Commands.Ynab;

public class PushYnabTransactionsFailedRetryTests
{
	private readonly Mock<IReceiptService> _receiptServiceMock = new();
	private readonly Mock<IReceiptItemService> _receiptItemServiceMock = new();
	private readonly Mock<IAdjustmentService> _adjustmentServiceMock = new();
	private readonly Mock<ITransactionService> _transactionServiceMock = new();
	private readonly Mock<IYnabEnvelopeMappingService> _envelopeMappingServiceMock = new();
	private readonly Mock<IEnvelopeService> _envelopeServiceMock = new();
	private readonly Mock<IYnabAccountMappingService> _accountMappingServiceMock = new();
	private readonly Mock<IYnabBudgetSelectionService> _budgetSelectionServiceMock = new();
	private readonly Mock<IYnabSyncRecordService> _syncRecordServiceMock = new();
	private readonly Mock<IYnabApiClient> _ynabApiClientMock = new();
	private readonly Mock<IYnabSplitCalculator> _splitCalculatorMock = new();
	private readonly PushYnabTransactionsCommandHandler _handler;

	private readonly Guid _receiptId = Guid.NewGuid();
	private readonly Guid _accountId = Guid.NewGuid();
	private readonly Guid _transactionId = Guid.NewGuid();
	private readonly Guid _existingSyncRecordId = Guid.NewGuid();
	private readonly string _budgetId = "budget-123";
	private readonly string _ynabAccountId = "ynab-acc-1";

	public PushYnabTransactionsFailedRetryTests()
	{
		_syncRecordServiceMock.SetupPushOperationDefaults();
		_envelopeServiceMock.Setup(s => s.GetAllAsync(null, It.IsAny<CancellationToken>()))
			.ReturnsAsync([YnabRecordedCategoryFixture.GroceriesEnvelope]);
		_handler = new PushYnabTransactionsCommandHandler(
			_receiptServiceMock.Object,
			_receiptItemServiceMock.Object,
			_adjustmentServiceMock.Object,
			_transactionServiceMock.Object,
			_envelopeMappingServiceMock.Object,
			_envelopeServiceMock.Object,
			_accountMappingServiceMock.Object,
			_budgetSelectionServiceMock.Object,
			_syncRecordServiceMock.Object,
			_ynabApiClientMock.Object,
			_splitCalculatorMock.Object,
			Mock.Of<Application.Interfaces.Services.IYnabSyncEventService>(),
			Mock.Of<Application.Interfaces.Services.IYnabResponseContext>(),
			Mock.Of<Microsoft.Extensions.Logging.ILogger<PushYnabTransactionsCommandHandler>>());
	}

	private void SetupHappyPathPipeline()
	{
		Domain.Core.Receipt receipt = new(_receiptId, "Store", DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), new Money(1.00m));
		_receiptServiceMock.Setup(s => s.GetByIdAsync(_receiptId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(receipt);

		List<Domain.Core.ReceiptItem> items =
		[
						YnabRecordedCategoryFixture.Classified(new(Guid.NewGuid(), null, "Item1", 1, new Money(10.00m), new Money(10.00m), "Groceries", null)),
		];
		_receiptItemServiceMock.Setup(s => s.GetByReceiptIdAsync(_receiptId, 0, 10000, It.IsAny<SortParams>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<Domain.Core.ReceiptItem>(items, items.Count, 0, 10000));

		_adjustmentServiceMock.Setup(s => s.GetByReceiptIdAsync(_receiptId, 0, 10000, It.IsAny<SortParams>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new PagedResult<Domain.Core.Adjustment>([], 0, 0, 10000));

		Domain.Core.Transaction tx = new(_transactionId, Guid.NewGuid(), new Money(11.00m), DateOnly.FromDateTime(DateTime.Today.AddDays(-1)));
		tx.AccountId = _accountId;
		tx.ReceiptId = _receiptId;

		Domain.Core.Account account = new(_accountId, "Checking", true);
		_transactionServiceMock.Setup(s => s.GetTransactionAccountsByReceiptIdAsync(_receiptId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([new TransactionAccount { Transaction = tx, Account = account }]);

		_envelopeMappingServiceMock.Setup(s => s.GetByBudgetIdAsync(_budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([
								YnabRecordedCategoryFixture.Mapped("ynab-cat-1", "Groceries", "Food", _budgetId),
			]);

		_budgetSelectionServiceMock.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>()))
			.ReturnsAsync(_budgetId);

		_accountMappingServiceMock.Setup(s => s.GetByBudgetIdAsync(_budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([
				new YnabAccountMappingDto(Guid.NewGuid(), _accountId, _ynabAccountId, "Checking", _budgetId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow),
			]);

		_splitCalculatorMock.Setup(s => s.ComputeWaterfallSplits(It.IsAny<ReceiptWithItems>(), It.IsAny<List<Domain.Core.Transaction>>(), It.IsAny<Dictionary<string, string>>()))
			.Returns(new YnabSplitResult([
				new YnabTransactionSplit(_transactionId, -11000, [new YnabSubTransactionSplit("ynab-cat-1", -11000)]),
			]));
	}

	private YnabSyncRecordDto MakeExistingRecord(YnabSyncStatus status)
	{
		return new YnabSyncRecordDto(
			_existingSyncRecordId,
			_transactionId,
			null,
			_budgetId,
			null,
			YnabSyncType.TransactionPush,
			status,
			null,
			status == YnabSyncStatus.Failed ? "previous failure" : null,
			DateTimeOffset.UtcNow.AddMinutes(-5),
			DateTimeOffset.UtcNow.AddMinutes(-5));
	}

	[Fact]
	public async Task Handle_ExistingFailedSyncRecord_ReusesRowAndSucceeds()
	{
		SetupHappyPathPipeline();

		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_transactionId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MakeExistingRecord(YnabSyncStatus.Failed));

		_ynabApiClientMock.Setup(s => s.CreateTransactionAsync(_budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabCreateTransactionResponse("ynab-tx-1"));

		PushYnabTransactionsResult result = await _handler.Handle(
			new PushYnabTransactionsCommand(_receiptId), CancellationToken.None);

		result.Success.Should().BeTrue();
		result.PushedTransactions.Should().HaveCount(1);
		result.PushedTransactions[0].YnabTransactionId.Should().Be("ynab-tx-1");

		_syncRecordServiceMock.Verify(s => s.PreparePushOperationAsync(
			_transactionId, _budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<string>(),
			It.IsAny<CancellationToken>()), Times.Once);
		_syncRecordServiceMock.Verify(s => s.CompletePushOperationAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), YnabSyncStatus.Synced, "ynab-tx-1", null,
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task Handle_ExistingFailedSyncRecord_RebuildsRequestFromCurrentMappingsAndKeepsImportId()
	{
		SetupHappyPathPipeline();
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_transactionId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MakeExistingRecord(YnabSyncStatus.Failed));
		YnabCreateTransactionRequest rejected = new(
			"ynab-acc-deleted", DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), -11000,
			"memo", "Store", "ynab-cat-deleted", false, ImportId: "YNAB:saved:1");
		_syncRecordServiceMock.Setup(s => s.GetCapturedPushOperationAsync(_transactionId, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabPushOperation(_existingSyncRecordId, YnabSyncStatus.Failed, rejected, "source", "hash", 1, null, "rejected"));
		_syncRecordServiceMock.Setup(s => s.GetPushOperationIdentitiesByReceiptAsync(_receiptId, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([new YnabPushOperationIdentity(_transactionId, "YNAB:saved:1")]);
		_ynabApiClientMock.Setup(s => s.CreateTransactionAsync(_budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabCreateTransactionResponse("ynab-tx-1"));

		PushYnabTransactionsResult result = await _handler.Handle(
			new PushYnabTransactionsCommand(_receiptId), CancellationToken.None);

		result.Success.Should().BeTrue();
		_syncRecordServiceMock.Verify(s => s.PreparePushOperationAsync(
			_transactionId, _budgetId,
			It.Is<YnabCreateTransactionRequest>(r =>
				r.AccountId == _ynabAccountId && r.CategoryId == "ynab-cat-1" && r.ImportId == "YNAB:saved:1"),
			It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
		_ynabApiClientMock.Verify(s => s.CreateTransactionAsync(
			_budgetId, It.Is<YnabCreateTransactionRequest>(r => r.CategoryId == "ynab-cat-deleted"), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Handle_ExistingFailedSyncRecord_EnvelopeNoLongerMapped_SendsNothing()
	{
		SetupHappyPathPipeline();
		_envelopeMappingServiceMock.Setup(s => s.GetByBudgetIdAsync(_budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([]);
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_transactionId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MakeExistingRecord(YnabSyncStatus.Failed));
		YnabCreateTransactionRequest rejected = new(
			_ynabAccountId, DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), -11000,
			"memo", "Store", "ynab-cat-deleted", false, ImportId: "YNAB:saved:1");
		_syncRecordServiceMock.Setup(s => s.GetCapturedPushOperationAsync(_transactionId, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabPushOperation(_existingSyncRecordId, YnabSyncStatus.Failed, rejected, "source", "hash", 1, null, "rejected"));

		PushYnabTransactionsResult result = await _handler.Handle(
			new PushYnabTransactionsCommand(_receiptId), CancellationToken.None);

		result.Success.Should().BeFalse();
		result.UnmappedCategories.Should().NotBeEmpty();
		_ynabApiClientMock.Verify(s => s.CreateTransactionAsync(
			It.IsAny<string>(), It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task Handle_ExistingFailedSyncRecord_SiblingAlreadyInYnab_ResendsSavedRequest()
	{
		SetupHappyPathPipeline();
		Guid siblingId = Guid.NewGuid();
		Domain.Core.Transaction failedTx = new(_transactionId, Guid.NewGuid(), new Money(5.00m), DateOnly.FromDateTime(DateTime.Today.AddDays(-1)))
		{ AccountId = _accountId, ReceiptId = _receiptId };
		Domain.Core.Transaction siblingTx = new(siblingId, Guid.NewGuid(), new Money(6.00m), DateOnly.FromDateTime(DateTime.Today.AddDays(-1)))
		{ AccountId = _accountId, ReceiptId = _receiptId };
		Domain.Core.Account account = new(_accountId, "Checking", true);
		_transactionServiceMock.Setup(s => s.GetTransactionAccountsByReceiptIdAsync(_receiptId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([
				new TransactionAccount { Transaction = siblingTx, Account = account },
				new TransactionAccount { Transaction = failedTx, Account = account },
			]);
		_splitCalculatorMock.Setup(s => s.ComputeWaterfallSplits(It.IsAny<ReceiptWithItems>(), It.IsAny<List<Domain.Core.Transaction>>(), It.IsAny<Dictionary<string, string>>()))
			.Returns(new YnabSplitResult([
				new YnabTransactionSplit(siblingId, -6000, [new YnabSubTransactionSplit("ynab-cat-1", -6000)]),
				new YnabTransactionSplit(_transactionId, -5000, [new YnabSubTransactionSplit("ynab-cat-1", -5000)]),
			]));
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(siblingId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabSyncRecordDto(
				Guid.NewGuid(), siblingId, "ynab-sibling", _budgetId, null, YnabSyncType.TransactionPush, YnabSyncStatus.Synced,
				DateTimeOffset.UtcNow, null, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow));
		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_transactionId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MakeExistingRecord(YnabSyncStatus.Failed));
		YnabCreateTransactionRequest saved = new(
			_ynabAccountId, DateOnly.FromDateTime(DateTime.Today.AddDays(-1)), -5000,
			"memo", "Store", "ynab-cat-saved", false, ImportId: "YNAB:saved:1");
		_syncRecordServiceMock.Setup(s => s.GetCapturedPushOperationAsync(_transactionId, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabPushOperation(_existingSyncRecordId, YnabSyncStatus.Failed, saved, "source", "hash", 1, null, "rejected"));
		_ynabApiClientMock.Setup(s => s.CreateTransactionAsync(_budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabCreateTransactionResponse("ynab-tx-1"));

		await _handler.Handle(new PushYnabTransactionsCommand(_receiptId), CancellationToken.None);

		_syncRecordServiceMock.Verify(s => s.PreparePushOperationAsync(
			_transactionId, _budgetId, saved, It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task Handle_ExistingPendingSyncRecord_ReusesRowAndSucceeds()
	{
		SetupHappyPathPipeline();

		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_transactionId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MakeExistingRecord(YnabSyncStatus.Pending));

		_ynabApiClientMock.Setup(s => s.CreateTransactionAsync(_budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabCreateTransactionResponse("ynab-tx-1"));

		PushYnabTransactionsResult result = await _handler.Handle(
			new PushYnabTransactionsCommand(_receiptId), CancellationToken.None);

		result.Success.Should().BeTrue();
		result.PushedTransactions.Should().HaveCount(1);

		_syncRecordServiceMock.Verify(s => s.PreparePushOperationAsync(
			_transactionId, _budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<string>(),
			It.IsAny<CancellationToken>()), Times.Once);
		_syncRecordServiceMock.Verify(s => s.CompletePushOperationAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), YnabSyncStatus.Synced, "ynab-tx-1", null,
			It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task Handle_ExistingFailedSyncRecord_AmbiguousYnabFailure_MarksOperationUnknown()
	{
		SetupHappyPathPipeline();

		_syncRecordServiceMock.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_transactionId, YnabSyncType.TransactionPush, _budgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(MakeExistingRecord(YnabSyncStatus.Failed));

		_ynabApiClientMock.Setup(s => s.CreateTransactionAsync(_budgetId, It.IsAny<YnabCreateTransactionRequest>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new HttpRequestException("network timeout"));

		PushYnabTransactionsResult result = await _handler.Handle(
			new PushYnabTransactionsCommand(_receiptId), CancellationToken.None);

		result.Success.Should().BeFalse();
		result.Error.Should().Contain("network timeout");

		_syncRecordServiceMock.Verify(s => s.CompletePushOperationAsync(
			It.IsAny<Guid>(), It.IsAny<Guid>(), YnabSyncStatus.Unknown, null,
			It.Is<string>(message => message.Contains("network timeout") && message.Contains("may have accepted")),
			It.IsAny<CancellationToken>()), Times.Once);
	}
}
