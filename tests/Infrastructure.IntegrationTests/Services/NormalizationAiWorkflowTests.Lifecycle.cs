using Application.NormalizationAi;
using FluentAssertions;
using Infrastructure.NormalizationAi;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Moq;
using Npgsql;

namespace Infrastructure.IntegrationTests.Services;

public sealed partial class NormalizationAiWorkflowTests
{
	private const string ContextChangedDetail = "Data or connection context changed; create a new run.";

	[Fact]
	public async Task Cancel_RefusesAnExpiredRunWithRunConflict()
	{
		var ids = await SeedAsync();
		Guid expired = await SeedPerPurchaseRunAsync(ids[0], "expired", "pending");
		var service = Service();

		Func<Task> cancel = () => service.CancelAsync(Owner, expired, CancellationToken.None);

		var refused = (await cancel.Should().ThrowAsync<NormalizationAiException>()).Which;
		refused.Status.Should().Be(409);
		refused.Code.Should().Be("run_conflict");
		(await service.GetRunAsync(Owner, expired, CancellationToken.None))!.State.Should().Be("expired");
	}

	[Fact]
	public async Task RunnerBusyRequeue_PersistsNotBeforeWithoutALeaseAndWaitsForIt()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);
		runner.Setup(x => x.InferAsync(It.IsAny<ChatGptInferenceRequest>(), It.IsAny<CancellationToken>()))
			.ThrowsAsync(new ChatGptRunnerException("busy", requestMayHaveStarted: false));
		DateTimeOffset before = DateTimeOffset.UtcNow;

		await service.ProcessNextAsync(CancellationToken.None);

		await using (var db = fixture.CreateDbContext())
		{
			var saved = await db.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id);
			saved.State.Should().Be(NormalizationAiRunState.Queued);
			saved.NotBefore.Should().NotBeNull().And.BeAfter(before);
			saved.LeaseExpiresAt.Should().BeNull("a queued run holds no lease");
			saved.ClaimToken.Should().BeNull();
		}
		(await Service().ProcessNextAsync(CancellationToken.None)).Should().BeFalse("the back-off has not elapsed");
		runner.Verify(x => x.InferAsync(It.IsAny<ChatGptInferenceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Theory]
	[InlineData("bogus")]
	[InlineData("Queued")]
	public async Task RunStateCheck_RejectsAStateThatIsNotAWireName(string state)
	{
		await SeedAsync();

		Func<Task> insert = () => InsertRunAsync(state, claim: false, lease: false);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task RunLeaseCheck_RejectsARunningRowWithoutBothClaimAndLease(bool claim, bool lease)
	{
		await SeedAsync();

		Func<Task> insert = () => InsertRunAsync("running", claim, lease);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	[Theory]
	[InlineData("queued")]
	[InlineData("cancelled")]
	[InlineData("ready")]
	public async Task RunLeaseCheck_RejectsAClaimAndLeaseOutsideRunning(string state)
	{
		await SeedAsync();

		Func<Task> insert = () => InsertRunAsync(state, claim: true, lease: true);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	// CK_NormalizationAiRuns_Lease compares the state with "claim AND lease", so a non-running row holding only one
	// of them satisfies it (false = false), although the documented rule is that no other state holds either.
	[Theory]
	[InlineData("queued", true, false)]
	[InlineData("ready", false, true)]
	public async Task RunLeaseCheck_RejectsALoneClaimOrLeaseOutsideRunning(string state, bool claim, bool lease)
	{
		await SeedAsync();

		Func<Task> insert = () => InsertRunAsync(state, claim, lease);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	[Fact]
	public async Task RunNotBeforeCheck_RejectsABackOffOutsideQueued()
	{
		await SeedAsync();

		Func<Task> insert = () => InsertRunAsync("failed", claim: false, lease: false, notBefore: true);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	[Fact]
	public async Task RunChecks_AcceptConsistentRows()
	{
		await SeedAsync();

		await InsertRunAsync("running", claim: true, lease: true);
		await InsertRunAsync("queued", claim: false, lease: false, notBefore: true);

		await using var db = fixture.CreateDbContext();
		(await db.NormalizationAiRuns.CountAsync()).Should().Be(2);
	}

	[Theory]
	[InlineData("pending")]
	[InlineData("paused")]
	[InlineData("admitted")]
	public async Task AttemptLeaseCheck_RejectsALeaseOutsideAdmitting(string state)
	{
		await SeedAsync();

		Func<Task> insert = () => InsertAttemptAsync(state, lease: true);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	[Fact]
	public async Task AttemptStateCheck_RejectsAStateThatIsNotAWireName()
	{
		await SeedAsync();

		Func<Task> insert = () => InsertAttemptAsync("authrequired", lease: false);

		(await insert.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.CheckViolation);
	}

	[Fact]
	public async Task NullRunnerRecovery_ClearsAStuckChangeAndCancelsInFlightRuns()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);
		await using (var db = fixture.CreateDbContext())
		{
			var connection = await db.NormalizationAiConnection.SingleAsync();
			connection.Changing = true;
			await db.SaveChangesAsync();
		}
		var unowned = new NormalizationAiService(new Factory(fixture), runner.Object,
			Options.Create(new NormalizationAiOptions { Enabled = true, OwnerUserId = Owner }), TimeProvider.System, publisher.Object);

		(await unowned.RecoverConnectionChangeAsync(CancellationToken.None)).Should().BeTrue();

		await using var check = fixture.CreateDbContext();
		(await check.NormalizationAiConnection.SingleAsync()).Changing.Should().BeFalse();
		var cancelled = await check.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id);
		cancelled.State.Should().Be(NormalizationAiRunState.Cancelled);
		cancelled.ErrorCode.Should().Be("context_changed");
		cancelled.ErrorDetail.Should().Be(ContextChangedDetail);
		(await unowned.RecoverConnectionChangeAsync(CancellationToken.None)).Should().BeTrue("a settled connection needs no recovery");
	}

	[Fact]
	public async Task ConnectionChange_KeepsTheCancelledRunsContextChangedReason()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);
		Guid change = await service.BeginConnectionChangeAsync(CancellationToken.None);

		await service.CompleteConnectionChangeAsync(change, CancellationToken.None);

		await using var db = fixture.CreateDbContext();
		var cancelled = await db.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id);
		cancelled.State.Should().Be(NormalizationAiRunState.Cancelled);
		cancelled.ErrorCode.Should().Be("context_changed");
		cancelled.ErrorDetail.Should().Be(ContextChangedDetail);
		cancelled.ClaimToken.Should().BeNull();
		cancelled.LeaseExpiresAt.Should().BeNull();
		cancelled.NotBefore.Should().BeNull();
	}

	private async Task InsertRunAsync(string state, bool claim, bool lease, bool notBefore = false)
	{
		await using var db = fixture.CreateDbContext();
		await db.Database.ExecuteSqlAsync($"""
			INSERT INTO matching."NormalizationAiRuns" ("Id", "Revision", "ClientRequestId", "OwnerUserId", "ConnectionGeneration",
				"RequestHash", "Model", "State", "PromptVersion", "CreatedAt", "ClaimToken", "LeaseExpiresAt", "NotBefore")
			VALUES ({Guid.NewGuid()}, {Guid.NewGuid()}, {Guid.NewGuid()}, {Owner}, {Guid.NewGuid()}, 'raw', 'test-model', {state},
				'raw', now(), {(claim ? Guid.NewGuid() : (Guid?)null)}, {(lease ? DateTimeOffset.UtcNow.AddMinutes(5) : (DateTimeOffset?)null)},
				{(notBefore ? DateTimeOffset.UtcNow.AddMinutes(1) : (DateTimeOffset?)null)})
			""");
	}

	private async Task InsertAttemptAsync(string state, bool lease)
	{
		await using var db = fixture.CreateDbContext();
		await db.Database.ExecuteSqlAsync($"""
			INSERT INTO matching."NormalizationAssistanceAttempts" ("Id", "OwnerUserId", "SourceHash", "Location", "Description",
				"Revision", "ClientRequestId", "PreferenceRevision", "Model", "State", "AdmissionAttempts", "CreatedAt", "NextAttemptAt", "LeaseExpiresAt")
			VALUES ({Guid.NewGuid()}, {Owner}, {Guid.NewGuid().ToString("N")}, 'Synthetic store', 'Milk', {Guid.NewGuid()}, {Guid.NewGuid()},
				{Guid.NewGuid()}, 'test-model', {state}, 0, now(), now(), {(lease ? DateTimeOffset.UtcNow.AddMinutes(5) : (DateTimeOffset?)null)})
			""");
	}
}
