using Application.Commands.Ynab.PushReviews;
using Application.Interfaces.Services;
using Application.Models.Ynab;
using Application.Queries.Core.Ynab;
using Application.Utilities;
using Common;
using Domain;
using Domain.Aggregates;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace Application.Tests.Commands.Ynab;

public class YnabPushReviewHandlerTests
{
	private const string BudgetId = "budget-1";
	private const string YnabAccountId = "ynab-acc-1";
	private static readonly DateOnly PaymentDate = new(2026, 11, 20);

	private readonly Mock<IYnabBudgetSelectionService> _budgets = new();
	private readonly Mock<ITransactionService> _transactions = new();
	private readonly Mock<IYnabSyncRecordService> _records = new();
	private readonly Mock<IYnabAccountMappingService> _accountMappings = new();
	private readonly Mock<IYnabApiClient> _ynab = new();
	private readonly Guid _receiptId = Guid.NewGuid();
	private readonly Guid _accountId = Guid.NewGuid();
	private readonly Domain.Core.Transaction _payment;
	private readonly Guid _recordId = Guid.NewGuid();

	public YnabPushReviewHandlerTests()
	{
		_payment = new Domain.Core.Transaction(Guid.NewGuid(), Guid.NewGuid(), new Money(12.00m), PaymentDate)
		{ AccountId = _accountId, ReceiptId = _receiptId };
		_budgets.Setup(s => s.GetSelectedBudgetIdAsync(It.IsAny<CancellationToken>())).ReturnsAsync(BudgetId);
		_transactions.Setup(s => s.GetByIdAsync(_payment.Id, It.IsAny<CancellationToken>())).ReturnsAsync(_payment);
		_transactions.Setup(s => s.GetTransactionAccountsByReceiptIdAsync(_receiptId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([new TransactionAccount { Transaction = _payment, Account = new Domain.Core.Account(_accountId, "Visa", true) }]);
		_accountMappings.Setup(s => s.GetByBudgetIdAsync(BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync([new YnabAccountMappingDto(Guid.NewGuid(), _accountId, YnabAccountId, "Visa", BudgetId, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow)]);
		_records.Setup(s => s.GetYnabTransactionIdsBoundToOthersAsync(
				BudgetId, It.IsAny<IReadOnlyCollection<string>>(), _payment.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new HashSet<string>());
		_records.Setup(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(true);
		_records.Setup(s => s.RemoveUnknownLegacyPushAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(true);
	}

	private void PushRecord(YnabSyncStatus status, bool savedRequest = true)
	{
		_records.Setup(s => s.GetByTransactionTypeAndBudgetAsync(_payment.Id, YnabSyncType.TransactionPush, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabSyncRecordDto(_recordId, _payment.Id, null, BudgetId, null, YnabSyncType.TransactionPush, status,
				null, "The earlier send could not be found by its saved reference.", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 2));
		YnabCreateTransactionRequest request = new(YnabAccountId, PaymentDate, -12000, "memo", "Store", "cat", false, ImportId: "YNAB:x");
		_records.Setup(s => s.GetCapturedPushOperationAsync(_payment.Id, BudgetId, It.IsAny<CancellationToken>()))
			.ReturnsAsync(savedRequest ? new YnabPushOperation(_recordId, status, request, "source", "hash", 2, null, null) : null);
	}

	private static YnabTransaction Ynab(string id, long amount = -12000, string account = YnabAccountId, int dayOffset = 0) =>
		new(id, PaymentDate.AddDays(dayOffset), amount, null, "uncleared", false, account, null, "Store");

	private void YnabHas(YnabTransaction transaction) =>
		_ynab.Setup(s => s.LookUpTransactionAsync(BudgetId, transaction.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Found(transaction));

	private MarkYnabPushInYnabCommandHandler InYnab() =>
		new(_budgets.Object, _transactions.Object, _records.Object, _accountMappings.Object, _ynab.Object);

	private MarkYnabPushNotInYnabCommandHandler NotInYnab() =>
		new(_budgets.Object, _transactions.Object, _records.Object, _accountMappings.Object, _ynab.Object);

	[Fact]
	public async Task InYnab_MatchingTransaction_SettlesTheRecordAsSynced()
	{
		PushRecord(YnabSyncStatus.Unknown);
		YnabHas(Ynab("yt-1"));

		YnabPushReviewResult result = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		result.Resolved.Should().BeTrue();
		_records.Verify(s => s.SettleUnknownPushAsync(_recordId, YnabSyncStatus.Synced, "yt-1", null, It.IsAny<CancellationToken>()), Times.Once);
	}

	[Theory]
	[InlineData(-40000, YnabAccountId, false, YnabBindingCheck.DifferentAmount)]
	[InlineData(-12000, "ynab-acc-other", false, YnabBindingCheck.DifferentAccount)]
	[InlineData(-12000, YnabAccountId, true, YnabBindingCheck.BoundToAnotherPayment)]
	public async Task InYnab_FailedCheck_RefusesAndLeavesTheRecordUnknown(long amount, string account, bool boundElsewhere, string expected)
	{
		PushRecord(YnabSyncStatus.Unknown);
		YnabHas(Ynab("yt-1", amount, account));
		if (boundElsewhere)
		{
			_records.Setup(s => s.GetYnabTransactionIdsBoundToOthersAsync(
					BudgetId, It.IsAny<IReadOnlyCollection<string>>(), _payment.Id, It.IsAny<CancellationToken>()))
				.ReturnsAsync(new HashSet<string> { "yt-1" });
		}

		YnabPushReviewResult result = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		result.Resolved.Should().BeFalse();
		result.Error.Should().Be(expected);
		_records.Verify(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task InYnab_TransactionGone_Refuses()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionLookup.Gone());

		YnabPushReviewResult result = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		result.Should().Be(new YnabPushReviewResult(_payment.Id, false, MarkYnabPushInYnabCommandHandler.NotInYnab));
	}

	[Theory]
	[InlineData(YnabSyncStatus.Synced)]
	[InlineData(YnabSyncStatus.Failed)]
	[InlineData(YnabSyncStatus.Pending)]
	public async Task BothActions_RecordNotUnknown_AreRefusedWithoutWriting(YnabSyncStatus status)
	{
		PushRecord(status);

		YnabPushReviewResult inYnab = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);
		YnabPushReviewResult notInYnab = await NotInYnab().Handle(new MarkYnabPushNotInYnabCommand(_payment.Id), CancellationToken.None);

		inYnab.Error.Should().Be(YnabPushReviewTarget.NothingToReview);
		notInYnab.Error.Should().Be(YnabPushReviewTarget.NothingToReview);
		_ynab.Verify(s => s.LookUpTransactionAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
		_records.Verify(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task InYnab_SettleLosesTheRace_ReportsNothingToReview()
	{
		PushRecord(YnabSyncStatus.Unknown);
		YnabHas(Ynab("yt-1"));
		_records.Setup(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
			.ReturnsAsync(false);

		YnabPushReviewResult result = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		result.Should().Be(new YnabPushReviewResult(_payment.Id, false, YnabPushReviewTarget.NothingToReview));
	}

	[Fact]
	public async Task NotInYnab_SavedRequest_SettlesTheRecordAsFailed()
	{
		PushRecord(YnabSyncStatus.Unknown);

		YnabPushReviewResult result = await NotInYnab().Handle(new MarkYnabPushNotInYnabCommand(_payment.Id), CancellationToken.None);

		result.Resolved.Should().BeTrue();
		_records.Verify(s => s.SettleUnknownPushAsync(_recordId, YnabSyncStatus.Failed, null,
			MarkYnabPushNotInYnabCommandHandler.MarkedNotInYnab, It.IsAny<CancellationToken>()), Times.Once);
		_records.Verify(s => s.RemoveUnknownLegacyPushAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task NotInYnab_EarlierSendFoundBySavedReference_RefusesAndKeepsTheRecordUnknown()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.FindTransactionByImportIdAsync(BudgetId, YnabAccountId, "YNAB:x", PaymentDate.AddDays(-1), It.IsAny<CancellationToken>()))
			.ReturnsAsync("yt-earlier");

		YnabPushReviewResult result = await NotInYnab().Handle(new MarkYnabPushNotInYnabCommand(_payment.Id), CancellationToken.None);

		result.Should().Be(new YnabPushReviewResult(_payment.Id, false, MarkYnabPushNotInYnabCommandHandler.FoundInYnab("yt-earlier")));
		_records.Verify(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task NotInYnab_LookupFails_RefusesWithoutSettling()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.FindTransactionByImportIdAsync(BudgetId, It.IsAny<string>(), It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("circuit open"));

		YnabPushReviewResult result = await NotInYnab().Handle(new MarkYnabPushNotInYnabCommand(_payment.Id), CancellationToken.None);

		result.Error.Should().Be(MarkYnabPushNotInYnabCommandHandler.CouldNotCheck);
		_records.Verify(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task InYnab_LookupFails_AnswersUnconfirmed()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("circuit open"));

		YnabPushReviewResult result = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		result.Error.Should().Be(MarkYnabPushInYnabCommandHandler.Unconfirmed);
	}

	[Fact]
	public async Task Actions_AuthFailure_IsNotSwallowed()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.LookUpTransactionAsync(BudgetId, "yt-1", It.IsAny<CancellationToken>()))
			.ThrowsAsync(new Application.Exceptions.YnabAuthException("expired"));

		Func<Task> act = async () => await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		await act.Should().ThrowAsync<Application.Exceptions.YnabAuthException>();
	}

	[Fact]
	public async Task NotInYnab_RecordFromBeforeTracking_RemovesIt()
	{
		PushRecord(YnabSyncStatus.Unknown, savedRequest: false);

		YnabPushReviewResult result = await NotInYnab().Handle(new MarkYnabPushNotInYnabCommand(_payment.Id), CancellationToken.None);

		result.Resolved.Should().BeTrue();
		_records.Verify(s => s.RemoveUnknownLegacyPushAsync(_recordId, It.IsAny<CancellationToken>()), Times.Once);
		_records.Verify(s => s.SettleUnknownPushAsync(It.IsAny<Guid>(), It.IsAny<YnabSyncStatus>(), It.IsAny<string?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()), Times.Never);
	}

	[Fact]
	public async Task InYnab_RecordFromBeforeTracking_ChecksAgainstThePaymentAndItsMappedAccount()
	{
		PushRecord(YnabSyncStatus.Unknown, savedRequest: false);
		YnabHas(Ynab("yt-1"));

		YnabPushReviewResult result = await InYnab().Handle(new MarkYnabPushInYnabCommand(_payment.Id, "yt-1"), CancellationToken.None);

		result.Resolved.Should().BeTrue();
	}

	private GetYnabPushReviewsQueryHandler Reviews() =>
		new(_budgets.Object, _transactions.Object, _records.Object, _accountMappings.Object, _ynab.Object,
			NullLogger<GetYnabPushReviewsQueryHandler>.Instance);

	[Fact]
	public async Task Reviews_OffersOnlyUnboundMatchesInTheSavedAccountAndDateWindow()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.GetTransactionsByDateAsync(BudgetId, PaymentDate.AddDays(-3), null, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new YnabTransactionsResult([
				Ynab("match"),
				Ynab("near", dayOffset: 3),
				Ynab("too-late", dayOffset: 4),
				Ynab("other-amount", amount: -12001),
				Ynab("other-account", account: "ynab-acc-2"),
				Ynab("bound"),
			], 1));
		_records.Setup(s => s.GetYnabTransactionIdsBoundToOthersAsync(
				BudgetId, It.IsAny<IReadOnlyCollection<string>>(), _payment.Id, It.IsAny<CancellationToken>()))
			.ReturnsAsync(new HashSet<string> { "bound" });

		List<YnabPushReview> reviews = await Reviews().Handle(new GetYnabPushReviewsQuery(_receiptId), CancellationToken.None);

		YnabPushReview review = reviews.Should().ContainSingle().Subject;
		review.LocalTransactionId.Should().Be(_payment.Id);
		review.Amount.Should().Be(-12000);
		review.YnabAccountId.Should().Be(YnabAccountId);
		review.Candidates!.Select(candidate => candidate.Id).Should().BeEquivalentTo(["match", "near"]);
	}

	[Fact]
	public async Task Reviews_YnabUnreadable_ListsThePaymentWithoutCandidates()
	{
		PushRecord(YnabSyncStatus.Unknown);
		_ynab.Setup(s => s.GetTransactionsByDateAsync(BudgetId, It.IsAny<DateOnly>(), null, It.IsAny<CancellationToken>()))
			.ThrowsAsync(new InvalidOperationException("circuit open"));

		List<YnabPushReview> reviews = await Reviews().Handle(new GetYnabPushReviewsQuery(_receiptId), CancellationToken.None);

		reviews.Should().ContainSingle().Which.Candidates.Should().BeNull();
	}

	[Fact]
	public async Task Reviews_NothingUnknown_ReadsNothingFromYnab()
	{
		PushRecord(YnabSyncStatus.Synced);

		List<YnabPushReview> reviews = await Reviews().Handle(new GetYnabPushReviewsQuery(_receiptId), CancellationToken.None);

		reviews.Should().BeEmpty();
		_ynab.Verify(s => s.GetTransactionsByDateAsync(It.IsAny<string>(), It.IsAny<DateOnly>(), It.IsAny<long?>(), It.IsAny<CancellationToken>()), Times.Never);
	}
}
