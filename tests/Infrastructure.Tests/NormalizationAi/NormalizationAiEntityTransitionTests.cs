using Application.NormalizationAi;
using FluentAssertions;
using Infrastructure.Entities.NormalizationAi;

namespace Infrastructure.Tests.NormalizationAi;

public class NormalizationAiEntityTransitionTests
{
	private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

	private static NormalizationAiRunEntity Running(Guid? claim = null)
	{
		NormalizationAiRunEntity run = new();
		run.Claim(claim ?? Guid.NewGuid(), Now.AddMinutes(5));
		return run;
	}

	private static NormalizationAiRunEntity BackedOff()
	{
		NormalizationAiRunEntity run = Running();
		run.Requeue(Now.AddMinutes(1), "runner_busy", "No inference was started.");
		return run;
	}

	[Fact]
	public void Claim_TakesTheLeaseAndClearsTheBackOffAndPreviousError()
	{
		NormalizationAiRunEntity run = BackedOff();
		Guid revision = run.Revision;
		Guid claim = Guid.NewGuid();

		run.Claim(claim, Now.AddMinutes(10));

		run.State.Should().Be(NormalizationAiRunState.Running);
		run.ClaimToken.Should().Be(claim);
		run.LeaseExpiresAt.Should().Be(Now.AddMinutes(10));
		run.NotBefore.Should().BeNull();
		run.ErrorCode.Should().BeNull();
		run.ErrorDetail.Should().BeNull();
		run.Revision.Should().NotBe(revision);
	}

	[Fact]
	public void Requeue_RecordsTheBackOffInNotBeforeAndReleasesTheClaim()
	{
		NormalizationAiRunEntity run = Running();

		run.Requeue(Now.AddSeconds(30), "runner_busy", "No inference was started.");

		run.State.Should().Be(NormalizationAiRunState.Queued);
		run.NotBefore.Should().Be(Now.AddSeconds(30));
		run.ClaimToken.Should().BeNull();
		run.LeaseExpiresAt.Should().BeNull("a lease exists only while running");
		run.CompletedAt.Should().BeNull();
		run.ErrorCode.Should().Be("runner_busy");
		run.ErrorDetail.Should().Be("No inference was started.");
	}

	[Fact]
	public void Requeue_RefusesARunThatIsNotRunning()
	{
		NormalizationAiRunEntity run = new();

		Action requeue = () => run.Requeue(Now, "runner_busy", "detail");

		requeue.Should().Throw<InvalidOperationException>();
		run.State.Should().Be(NormalizationAiRunState.Queued);
		run.NotBefore.Should().BeNull();
	}

	[Theory]
	[InlineData(NormalizationAiRunState.Ready)]
	[InlineData(NormalizationAiRunState.Failed)]
	[InlineData(NormalizationAiRunState.Unknown)]
	[InlineData(NormalizationAiRunState.Cancelled)]
	public void Finish_FromRunning_ReleasesTheClaimAndStampsCompletion(NormalizationAiRunState state)
	{
		NormalizationAiRunEntity run = Running();

		run.Finish(state, Now, "code", "detail");

		run.State.Should().Be(state);
		run.ClaimToken.Should().BeNull();
		run.LeaseExpiresAt.Should().BeNull();
		run.NotBefore.Should().BeNull();
		run.CompletedAt.Should().Be(Now);
		run.ErrorCode.Should().Be("code");
		run.ErrorDetail.Should().Be("detail");
	}

	[Fact]
	public void Finish_FromABackedOffQueuedRun_ClearsNotBefore()
	{
		NormalizationAiRunEntity run = BackedOff();

		run.Finish(NormalizationAiRunState.Cancelled, Now, "cancelled", "Cancelled.");

		run.State.Should().Be(NormalizationAiRunState.Cancelled);
		run.NotBefore.Should().BeNull();
		run.CompletedAt.Should().Be(Now);
	}

	[Theory]
	[InlineData(NormalizationAiRunState.Running)]
	[InlineData(NormalizationAiRunState.Queued)]
	public void Finish_RefusesTheClaimAndRequeueStates(NormalizationAiRunState state)
	{
		NormalizationAiRunEntity run = Running();
		Guid? claim = run.ClaimToken;

		Action finish = () => run.Finish(state, Now);

		finish.Should().Throw<InvalidOperationException>();
		run.State.Should().Be(NormalizationAiRunState.Running);
		run.ClaimToken.Should().Be(claim);
	}

	[Fact]
	public void Finish_RefusesAMoveTheLifecycleForbids()
	{
		NormalizationAiRunEntity run = Running();
		run.Finish(NormalizationAiRunState.Ready, Now);
		run.Finish(NormalizationAiRunState.Expired, Now);

		Action cancel = () => run.Finish(NormalizationAiRunState.Cancelled, Now);

		cancel.Should().Throw<InvalidOperationException>();
		run.State.Should().Be(NormalizationAiRunState.Expired);
	}

	[Fact]
	public void CompleteWhenDecided_LeavesTheRunReadyWhileAProposalIsPending()
	{
		NormalizationAiRunEntity run = Running();
		NormalizationAiProposalEntity decided = new();
		decided.Decide(NormalizationAiProposalState.Applied);
		run.Proposals = [decided, new()];
		run.Finish(NormalizationAiRunState.Ready, Now);

		run.CompleteWhenDecided(Now.AddMinutes(1));

		run.State.Should().Be(NormalizationAiRunState.Ready);
		run.CompletedAt.Should().Be(Now);
	}

	[Fact]
	public void CompleteWhenDecided_AppliesTheRunOnceEveryProposalIsDecided()
	{
		NormalizationAiRunEntity run = Running();
		NormalizationAiProposalEntity applied = new();
		NormalizationAiProposalEntity overridden = new();
		run.Proposals = [applied, overridden];
		run.Finish(NormalizationAiRunState.Ready, Now);
		applied.Decide(NormalizationAiProposalState.Applied);
		overridden.Decide(NormalizationAiProposalState.Overridden);

		run.CompleteWhenDecided(Now.AddMinutes(1));

		run.State.Should().Be(NormalizationAiRunState.Applied);
		run.CompletedAt.Should().Be(Now.AddMinutes(1));
	}

	[Fact]
	public void Decide_RefusesToRedecideAProposal()
	{
		NormalizationAiProposalEntity proposal = new();
		proposal.Decide(NormalizationAiProposalState.Abstained);

		Action redecide = () => proposal.Decide(NormalizationAiProposalState.Applied);

		redecide.Should().Throw<InvalidOperationException>();
		proposal.State.Should().Be(NormalizationAiProposalState.Abstained);
	}

	[Fact]
	public void BeginAdmission_CountsTheAttemptAndTakesALease()
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		Guid revision = attempt.Revision;

		attempt.BeginAdmission(Now.AddMinutes(2));

		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Admitting);
		attempt.AdmissionAttempts.Should().Be(1);
		attempt.LeaseExpiresAt.Should().Be(Now.AddMinutes(2));
		attempt.Revision.Should().NotBe(revision);
	}

	[Fact]
	public void BeginAdmission_AgainAfterALapsedLease_CountsAgainAndRenewsTheLease()
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now);

		attempt.BeginAdmission(Now.AddMinutes(2));

		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Admitting);
		attempt.AdmissionAttempts.Should().Be(2);
		attempt.LeaseExpiresAt.Should().Be(Now.AddMinutes(2));
	}

	[Fact]
	public void HandOff_ReleasesTheLeaseAndRecordsTheRun()
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now.AddMinutes(2));
		Guid run = Guid.NewGuid();

		attempt.HandOff(run);

		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Admitted);
		attempt.RunId.Should().Be(run);
		attempt.LeaseExpiresAt.Should().BeNull();
		attempt.ErrorCode.Should().BeNull();
	}

	[Theory]
	[InlineData(NormalizationAssistanceAttemptState.Pending)]
	[InlineData(NormalizationAssistanceAttemptState.Paused)]
	[InlineData(NormalizationAssistanceAttemptState.AuthRequired)]
	public void Refuse_ReleasesTheLeaseAndRecordsWhy(NormalizationAssistanceAttemptState state)
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now.AddMinutes(2));

		attempt.Refuse(state, "auth_required", "Sign in again.", Now.AddHours(1));

		attempt.State.Should().Be(state);
		attempt.LeaseExpiresAt.Should().BeNull();
		attempt.ErrorCode.Should().Be("auth_required");
		attempt.ErrorDetail.Should().Be("Sign in again.");
		attempt.NextAttemptAt.Should().Be(Now.AddHours(1));
	}

	[Fact]
	public void Pause_WhileAdmitting_ReleasesTheLease()
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now.AddMinutes(2));

		attempt.Pause("settings_changed");

		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Paused);
		attempt.LeaseExpiresAt.Should().BeNull();
		attempt.ErrorCode.Should().Be("settings_changed");
	}

	[Fact]
	public void Pause_RefusesAnAdmittedAttempt()
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now);
		attempt.HandOff(Guid.NewGuid());

		Action pause = () => attempt.Pause("settings_changed");

		pause.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Admitted);
	}

	[Fact]
	public void FollowRetry_MovesAnAdmittedAttemptToTheReplacementRun()
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now);
		attempt.HandOff(Guid.NewGuid());
		Guid revision = attempt.Revision;
		Guid retry = Guid.NewGuid();

		attempt.FollowRetry(retry);

		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Admitted);
		attempt.RunId.Should().Be(retry);
		attempt.Revision.Should().NotBe(revision);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void FollowRetry_RefusesAnAttemptThatWasNeverAdmitted(bool admitting)
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		if (admitting) { attempt.BeginAdmission(Now); }

		Action follow = () => attempt.FollowRetry(Guid.NewGuid());

		follow.Should().Throw<InvalidOperationException>();
		attempt.RunId.Should().BeNull();
	}

	[Theory]
	[InlineData(NormalizationAssistanceAttemptState.Paused)]
	[InlineData(NormalizationAssistanceAttemptState.AuthRequired)]
	public void Resume_StartsAFreshCountUnderTheCurrentConsent(NormalizationAssistanceAttemptState blocked)
	{
		NormalizationAssistanceAttemptEntity attempt = new();
		attempt.BeginAdmission(Now);
		attempt.BeginAdmission(Now);
		attempt.Refuse(blocked, "attempt_limit", "Too many attempts.", Now.AddDays(1));
		Guid preference = Guid.NewGuid();

		attempt.Resume(preference, "newer-model", Now.AddMinutes(3));

		attempt.State.Should().Be(NormalizationAssistanceAttemptState.Pending);
		attempt.AdmissionAttempts.Should().Be(0);
		attempt.ErrorCode.Should().BeNull();
		attempt.ErrorDetail.Should().BeNull();
		attempt.PreferenceRevision.Should().Be(preference);
		attempt.Model.Should().Be("newer-model");
		attempt.NextAttemptAt.Should().Be(Now.AddMinutes(3));
	}

	[Fact]
	public void Resume_RefusesAPendingAttempt()
	{
		NormalizationAssistanceAttemptEntity attempt = new();

		Action resume = () => attempt.Resume(Guid.NewGuid(), "model", Now);

		resume.Should().Throw<InvalidOperationException>();
	}
}
