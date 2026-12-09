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

	// The binding mismatch fences in the worker's own context, which cancels the run it has already loaded. The
	// worker must not then cancel that run a second time, or the whole fence rolls back.
	[Fact]
	public async Task Worker_BindingMismatchFencesAQueuedRunWithoutThrowing()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);
		Guid generation;
		await using (var db = fixture.CreateDbContext())
		{
			db.NormalizationAssistancePreferences.Add(new() { OwnerUserId = Owner, Enabled = true, Model = "test-model" });
			await db.SaveChangesAsync();
			generation = (await db.NormalizationAiConnection.SingleAsync()).Generation;
		}
		new ChatGptCredentialBinding(bindingOptions.Value).Publish("another-owner", generation, DateTimeOffset.UtcNow);
		runner.Invocations.Clear();

		Func<Task<bool>> process = () => Service().ProcessNextAsync(CancellationToken.None);

		(await process.Should().NotThrowAsync()).Subject.Should().BeTrue();
		await using var check = fixture.CreateDbContext();
		var fenced = await check.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id);
		fenced.State.Should().Be(NormalizationAiRunState.Cancelled);
		fenced.ErrorCode.Should().Be("context_changed");
		fenced.ErrorDetail.Should().Be(ContextChangedDetail);
		(await check.NormalizationAssistancePreferences.SingleAsync()).Enabled.Should().BeFalse();
		(await check.NormalizationAiConnection.SingleAsync()).Generation.Should().NotBe(generation);
		runner.VerifyNoOtherCalls();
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

	[Fact]
	public async Task SignInPause_KeepsQueuedRunsWaitingAndResumesWithoutAFence()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);
		Guid before;
		await using (var db = fixture.CreateDbContext())
		{ before = (await db.NormalizationAiConnection.AsNoTracking().SingleAsync()).Generation; }

		// A live sign-in holds the operator lease for its whole attempt, so status recovery leaves the pause alone.
		Guid change;
		using (ChatGptOperatorLease.Acquire(bindingOptions.Value))
		{
			change = await service.PauseForSignInAsync(CancellationToken.None);

			change.Should().Be(before, "a pause starts no new generation");
			(await service.GetConnectionAsync(Owner, CancellationToken.None)).Busy.Should().BeTrue();
			(await service.ProcessNextAsync(CancellationToken.None)).Should().BeFalse("no queued run starts while paused");
			runner.Verify(x => x.InferAsync(It.IsAny<ChatGptInferenceRequest>(), It.IsAny<CancellationToken>()), Times.Never);

			await service.ResumeAfterSignInAsync(change, CancellationToken.None);
		}

		await using var check = fixture.CreateDbContext();
		var connection = await check.NormalizationAiConnection.AsNoTracking().SingleAsync();
		connection.Changing.Should().BeFalse();
		connection.Generation.Should().Be(before);
		(await check.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id)).State.Should().Be(NormalizationAiRunState.Queued);
		// The binding survived, so the queued run now starts on the same connection.
		try { await service.ProcessNextAsync(CancellationToken.None); } catch (Exception) { }
		runner.Verify(x => x.InferAsync(It.IsAny<ChatGptInferenceRequest>(), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task SignInPause_LetsARunningInferenceFinish()
	{
		await SeedAsync();
		var service = Service();
		TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
		TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
		runner.Setup(x => x.InferAsync(It.IsAny<ChatGptInferenceRequest>(), It.IsAny<CancellationToken>()))
			.Returns(async (ChatGptInferenceRequest request, CancellationToken _) => { entered.TrySetResult(); await release.Task; return Response(request); });
		var run = await StartSourcesAsync(service);
		var processing = service.ProcessNextAsync(CancellationToken.None);
		Guid change;
		using (ChatGptOperatorLease.Acquire(bindingOptions.Value))
		{
			try
			{
				await entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
				change = await service.PauseForSignInAsync(CancellationToken.None);
				// Several polls see the pause before the provider answers.
				await Task.Delay(TimeSpan.FromMilliseconds(800));
			}
			finally { release.TrySetResult(); }
			await processing.WaitAsync(TimeSpan.FromSeconds(15));
			await service.ResumeAfterSignInAsync(change, CancellationToken.None);
		}

		var finished = (await service.GetRunAsync(Owner, run.Id, CancellationToken.None))!;
		finished.State.Should().Be("ready", "a sign-in pause stops new work but does not cancel a run already in flight");
		await using var db = fixture.CreateDbContext();
		(await db.NormalizationAiConnection.AsNoTracking().SingleAsync()).Changing.Should().BeFalse();
	}

	[Fact]
	public async Task SignInPause_EndedWithoutBinding_FencesAndUnbinds()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);

		Guid change = await service.PauseForSignInAsync(CancellationToken.None);
		await service.CompleteConnectionChangeAsync(change, CancellationToken.None);

		await using var db = fixture.CreateDbContext();
		var cancelled = await db.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id);
		cancelled.State.Should().Be(NormalizationAiRunState.Cancelled);
		cancelled.ErrorCode.Should().Be("context_changed");
		var connection = await db.NormalizationAiConnection.AsNoTracking().SingleAsync();
		connection.Changing.Should().BeFalse();
		connection.Generation.Should().NotBe(change);
		(await service.GetConnectionAsync(Owner, CancellationToken.None)).CredentialsPresent.Should().BeFalse();
	}

	[Fact]
	public async Task SignInPause_AfterAnUnfinishedChange_FencesFirst()
	{
		await SeedAsync();
		var service = Service();
		var run = await StartSourcesAsync(service);
		Guid stuck = await service.BeginConnectionChangeAsync(CancellationToken.None);

		Guid change = await service.PauseForSignInAsync(CancellationToken.None);
		await service.ResumeAfterSignInAsync(change, CancellationToken.None);

		change.Should().NotBe(stuck);
		await using var db = fixture.CreateDbContext();
		(await db.NormalizationAiRuns.AsNoTracking().SingleAsync(x => x.Id == run.Id)).ErrorCode.Should().Be("context_changed");
		(await db.NormalizationAiConnection.AsNoTracking().SingleAsync()).Changing.Should().BeFalse();
	}

	[Fact]
	public async Task SignInResume_AfterARestoreTookOver_LeavesItAlone()
	{
		await SeedAsync();
		var service = Service();
		Guid change = await service.PauseForSignInAsync(CancellationToken.None);
		Guid newer = Guid.NewGuid();
		await using (var db = fixture.CreateDbContext())
		{
			await db.NormalizationAiConnection.ExecuteUpdateAsync(x => x.SetProperty(c => c.Generation, newer));
		}

		await service.ResumeAfterSignInAsync(change, CancellationToken.None);

		await using var check = fixture.CreateDbContext();
		var connection = await check.NormalizationAiConnection.AsNoTracking().SingleAsync();
		connection.Changing.Should().BeTrue("recovery, not the stale sign-in, finishes the newer change");
		connection.Generation.Should().Be(newer);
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
