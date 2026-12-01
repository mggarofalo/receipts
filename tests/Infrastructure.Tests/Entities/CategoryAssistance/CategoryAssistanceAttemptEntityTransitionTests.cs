using Application.Classification;
using FluentAssertions;
using Infrastructure.Entities.CategoryAssistance;
using S = Application.Classification.CategoryAssistanceAttemptState;

namespace Infrastructure.Tests.Entities.CategoryAssistance;

public class CategoryAssistanceAttemptEntityTransitionTests
{
	private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
	private static readonly DateTimeOffset NextDay = new(2026, 11, 30, 0, 0, 0, TimeSpan.Zero);
	private const string Baseline = "{\"categoryId\":\"baseline\"}";

	private static CategoryAssistanceAttemptEntity Claimed()
	{
		CategoryAssistanceAttemptEntity attempt = new();
		attempt.ClaimQueue(Guid.NewGuid(), Now.AddMinutes(2));
		return attempt;
	}

	private static CategoryAssistanceAttemptEntity Dispatching(DateTimeOffset? at = null)
	{
		CategoryAssistanceAttemptEntity attempt = new();
		attempt.StartDispatch(Guid.NewGuid(), at ?? Now, (at ?? Now).AddMinutes(2));
		return attempt;
	}

	private static CategoryAssistanceAttemptEntity Staged()
	{
		CategoryAssistanceAttemptEntity attempt = Dispatching();
		attempt.StageSecond(Baseline, NextDay);
		return attempt;
	}

	private static CategoryAssistanceAttemptEntity In(S state)
	{
		CategoryAssistanceAttemptEntity attempt = new();
		switch (state)
		{
			case S.Queued: break;
			case S.Dispatching: attempt.StartDispatch(Guid.NewGuid(), Now, Now.AddMinutes(2)); break;
			case S.Suggested or S.Abstained or S.Failed or S.Stale:
				attempt.StartDispatch(Guid.NewGuid(), Now, Now.AddMinutes(2));
				attempt.Complete(state, "{}", Now);
				break;
			case S.Indeterminate:
				attempt.StartDispatch(Guid.NewGuid(), Now, Now.AddMinutes(2));
				attempt.ExpireDispatch(Now);
				break;
			case S.Applied:
				attempt = In(S.Suggested);
				attempt.MarkApplied();
				break;
			case S.Accepted or S.Dismissed:
				attempt = In(S.Suggested);
				attempt.Decide(state, "actor", Guid.NewGuid(), "{}");
				break;
		}
		attempt.State.Should().Be(state);
		return attempt;
	}

	private static void ShouldBeReleased(CategoryAssistanceAttemptEntity attempt, DateTimeOffset completedAt)
	{
		attempt.CompletedAt.Should().Be(completedAt);
		attempt.ClaimToken.Should().BeNull();
		attempt.LeaseExpiresAt.Should().BeNull();
		attempt.NextEligibleAt.Should().BeNull();
		attempt.StagedBaselineJson.Should().BeNull();
		attempt.IsStaged.Should().BeFalse();
	}

	[Fact]
	public void NewAttempt_IsQueuedAndNotStaged()
	{
		CategoryAssistanceAttemptEntity attempt = new();

		attempt.State.Should().Be(S.Queued);
		attempt.IsStaged.Should().BeFalse();
		attempt.IsRetirable.Should().BeTrue();
	}

	[Fact]
	public void Fail_FromQueued_StoresTheResultAndReleasesTheClaim()
	{
		CategoryAssistanceAttemptEntity attempt = Claimed();

		attempt.Fail("failure", Now);

		attempt.State.Should().Be(S.Failed);
		attempt.ResultJson.Should().Be("failure");
		ShouldBeReleased(attempt, Now);
	}

	[Fact]
	public void Fail_FromAStagedAttempt_DropsTheBaseline()
	{
		CategoryAssistanceAttemptEntity attempt = Staged();

		attempt.Fail("failure", Now);

		attempt.State.Should().Be(S.Failed);
		ShouldBeReleased(attempt, Now);
	}

	[Theory]
	[InlineData(S.Suggested)]
	[InlineData(S.Indeterminate)]
	[InlineData(S.Stale)]
	public void Fail_RefusesAStateThatCannotFail(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);

		Action fail = () => attempt.Fail("failure", Now);

		fail.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
	}

	[Fact]
	public void ClaimQueue_TakesTheClaimWithoutChangingState()
	{
		CategoryAssistanceAttemptEntity attempt = new();
		Guid claim = Guid.NewGuid();

		attempt.ClaimQueue(claim, Now.AddMinutes(2));

		attempt.State.Should().Be(S.Queued);
		attempt.ClaimToken.Should().Be(claim);
		attempt.LeaseExpiresAt.Should().Be(Now.AddMinutes(2));
		attempt.DispatchToken.Should().BeNull("a queue claim is unbilled");
	}

	[Theory]
	[InlineData(S.Dispatching)]
	[InlineData(S.Suggested)]
	public void ClaimQueue_RefusesAnAttemptThatIsNotQueued(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		Guid? before = attempt.ClaimToken;

		Action claim = () => attempt.ClaimQueue(Guid.NewGuid(), Now);

		claim.Should().Throw<InvalidOperationException>();
		attempt.ClaimToken.Should().Be(before);
	}

	[Fact]
	public void Defer_CountsADeferralBacksOffAndReleasesTheClaim()
	{
		CategoryAssistanceAttemptEntity attempt = Claimed();

		attempt.Defer(Now, current: true);

		attempt.State.Should().Be(S.Queued);
		attempt.Deferrals.Should().Be(1);
		attempt.NextEligibleAt.Should().Be(Now + CategoryAssistanceQueuePolicy.Backoff(1));
		attempt.ClaimToken.Should().BeNull();
		attempt.LeaseExpiresAt.Should().BeNull();
		attempt.CompletedAt.Should().BeNull();
	}

	[Fact]
	public void Defer_DoesNotCountADeferralForAStagedStage()
	{
		CategoryAssistanceAttemptEntity attempt = Staged();
		attempt.ClaimQueue(Guid.NewGuid(), NextDay.AddMinutes(2));

		attempt.Defer(NextDay, current: true);

		attempt.State.Should().Be(S.Queued);
		attempt.Deferrals.Should().Be(0);
		attempt.IsStaged.Should().BeTrue("the baseline waits for the next claim");
		attempt.StagedBaselineJson.Should().Be(Baseline);
		attempt.NextEligibleAt.Should().Be(NextDay + CategoryAssistanceQueuePolicy.Backoff(1));
		attempt.ClaimToken.Should().BeNull();
	}

	[Fact]
	public void Defer_RetiresAtTheDeferralCap()
	{
		CategoryAssistanceAttemptEntity attempt = Claimed();
		attempt.Deferrals = CategoryAssistanceQueuePolicy.MaximumDeferrals - 1;

		attempt.Defer(Now, current: true);

		attempt.State.Should().Be(S.Stale);
		attempt.Deferrals.Should().Be(CategoryAssistanceQueuePolicy.MaximumDeferrals);
		ShouldBeReleased(attempt, Now);
	}

	[Fact]
	public void Defer_KeepsACurrentAttemptQueuedBelowTheCap()
	{
		CategoryAssistanceAttemptEntity attempt = Claimed();
		attempt.Deferrals = CategoryAssistanceQueuePolicy.MaximumDeferrals - 2;

		attempt.Defer(Now, current: true);

		attempt.State.Should().Be(S.Queued);
	}

	[Fact]
	public void Defer_RetiresAnAttemptThatIsNoLongerCurrent()
	{
		CategoryAssistanceAttemptEntity attempt = Staged();
		attempt.ClaimQueue(Guid.NewGuid(), NextDay.AddMinutes(2));

		attempt.Defer(NextDay, current: false);

		attempt.State.Should().Be(S.Stale);
		ShouldBeReleased(attempt, NextDay);
	}

	[Fact]
	public void Defer_RefusesAnAttemptThatIsNotQueued()
	{
		CategoryAssistanceAttemptEntity attempt = In(S.Dispatching);

		Action defer = () => attempt.Defer(Now, current: true);

		defer.Should().Throw<InvalidOperationException>();
		attempt.Deferrals.Should().Be(0);
	}

	[Fact]
	public void StartDispatch_FirstStage_DebitsTheFirstStageDay()
	{
		CategoryAssistanceAttemptEntity attempt = Claimed();
		Guid token = Guid.NewGuid();

		attempt.StartDispatch(token, Now, Now.AddMinutes(2));

		attempt.State.Should().Be(S.Dispatching);
		attempt.ClaimToken.Should().Be(token);
		attempt.DispatchToken.Should().Be(token);
		attempt.LeaseExpiresAt.Should().Be(Now.AddMinutes(2));
		attempt.DebitUtcDay.Should().Be(new DateOnly(2026, 11, 29));
		attempt.SecondDebitUtcDay.Should().BeNull();
		attempt.SecondStageDecidedAt.Should().BeNull();
		attempt.SecondSendStartedAt.Should().BeNull();
	}

	[Fact]
	public void StartDispatch_StagedStage_DebitsTheSecondStageAndClearsTheBaseline()
	{
		CategoryAssistanceAttemptEntity attempt = Staged();
		DateTimeOffset resumedAt = NextDay.AddMinutes(1);
		Guid token = Guid.NewGuid();

		attempt.StartDispatch(token, resumedAt, resumedAt.AddMinutes(2));

		attempt.State.Should().Be(S.Dispatching);
		attempt.DebitUtcDay.Should().Be(new DateOnly(2026, 11, 29), "the first stage keeps the day it was debited");
		attempt.SecondDebitUtcDay.Should().Be(new DateOnly(2026, 11, 30));
		attempt.SecondStageDecidedAt.Should().Be(resumedAt);
		attempt.SecondSendStartedAt.Should().Be(resumedAt);
		attempt.DispatchToken.Should().Be(token);
		attempt.StagedBaselineJson.Should().BeNull();
		attempt.IsStaged.Should().BeFalse();
	}

	[Theory]
	[InlineData(S.Dispatching)]
	[InlineData(S.Suggested)]
	[InlineData(S.Indeterminate)]
	public void StartDispatch_RefusesAnAttemptThatIsNotQueued(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		DateOnly? debit = attempt.DebitUtcDay;

		Action start = () => attempt.StartDispatch(Guid.NewGuid(), NextDay, NextDay.AddMinutes(2));

		start.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
		attempt.DebitUtcDay.Should().Be(debit);
		attempt.SecondDebitUtcDay.Should().BeNull();
	}

	[Fact]
	public void StageSecond_ReturnsToQueuedWithTheBaselineForTheNextDay()
	{
		CategoryAssistanceAttemptEntity attempt = Dispatching();
		attempt.SecondStageDecidedAt = Now;

		attempt.StageSecond(Baseline, NextDay);

		attempt.State.Should().Be(S.Queued);
		attempt.IsStaged.Should().BeTrue();
		attempt.StagedBaselineJson.Should().Be(Baseline);
		attempt.NextEligibleAt.Should().Be(NextDay);
		attempt.ClaimToken.Should().BeNull();
		attempt.LeaseExpiresAt.Should().BeNull();
		attempt.SecondStageDecidedAt.Should().BeNull();
		attempt.CompletedAt.Should().BeNull();
		attempt.ResultJson.Should().BeNull("the baseline is never published as a result");
	}

	[Fact]
	public void StageSecond_RefusesAQueuedAttempt()
	{
		CategoryAssistanceAttemptEntity attempt = new();

		Action stage = () => attempt.StageSecond(Baseline, NextDay);

		stage.Should().Throw<InvalidOperationException>();
		attempt.StagedBaselineJson.Should().BeNull();
	}

	[Theory]
	[InlineData(S.Suggested)]
	[InlineData(S.Abstained)]
	[InlineData(S.Failed)]
	[InlineData(S.Stale)]
	[InlineData(S.Indeterminate)]
	public void Complete_FromDispatching_StoresTheOutcomeAndReleasesTheClaim(S outcome)
	{
		CategoryAssistanceAttemptEntity attempt = Dispatching();
		attempt.NextEligibleAt = Now.AddHours(1);

		attempt.Complete(outcome, "result", Now.AddMinutes(1));

		attempt.State.Should().Be(outcome);
		attempt.ResultJson.Should().Be("result");
		attempt.DispatchToken.Should().NotBeNull("the billed dispatch token is kept");
		ShouldBeReleased(attempt, Now.AddMinutes(1));
	}

	[Theory]
	[InlineData(S.Queued)]
	[InlineData(S.Dispatching)]
	[InlineData(S.Applied)]
	[InlineData(S.Accepted)]
	[InlineData(S.Dismissed)]
	public void Complete_RejectsAStateThatIsNotADispatchOutcome(S outcome)
	{
		CategoryAssistanceAttemptEntity attempt = Dispatching();

		Action complete = () => attempt.Complete(outcome, "result", Now);

		// Queued is a legal move from dispatching (a staged second stage), but never a completion.
		complete.Should().Throw<ArgumentOutOfRangeException>();
		attempt.ClaimToken.Should().NotBeNull();
		attempt.CompletedAt.Should().BeNull();
		attempt.State.Should().Be(S.Dispatching);
		attempt.ResultJson.Should().BeNull();
	}

	[Fact]
	public void Complete_RefusesAnAttemptThatIsNotDispatching()
	{
		CategoryAssistanceAttemptEntity attempt = new();

		Action complete = () => attempt.Complete(S.Suggested, "result", Now);

		complete.Should().Throw<InvalidOperationException>();
	}

	[Fact]
	public void ExpireDispatch_MakesTheCallIndeterminateAndKeepsItsDebit()
	{
		CategoryAssistanceAttemptEntity attempt = Dispatching();

		attempt.ExpireDispatch(Now.AddMinutes(3));

		attempt.State.Should().Be(S.Indeterminate);
		attempt.DebitUtcDay.Should().Be(new DateOnly(2026, 11, 29));
		ShouldBeReleased(attempt, Now.AddMinutes(3));
	}

	[Fact]
	public void ExpireDispatch_RefusesAQueuedAttempt()
	{
		CategoryAssistanceAttemptEntity attempt = Claimed();

		Action expire = () => attempt.ExpireDispatch(Now);

		expire.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(S.Queued);
	}

	[Theory]
	[InlineData(S.Queued)]
	[InlineData(S.Suggested)]
	[InlineData(S.Abstained)]
	public void Retire_MovesARetirableStateToStale(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		if (state == S.Queued) { attempt.ClaimQueue(Guid.NewGuid(), Now.AddMinutes(2)); attempt.NextEligibleAt = Now.AddHours(1); }

		attempt.Retire(Now.AddMinutes(5));

		attempt.State.Should().Be(S.Stale);
		ShouldBeReleased(attempt, Now.AddMinutes(5));
	}

	[Fact]
	public void Retire_DropsAStagedBaseline()
	{
		CategoryAssistanceAttemptEntity attempt = Staged();

		attempt.Retire(Now.AddMinutes(5));

		attempt.State.Should().Be(S.Stale);
		ShouldBeReleased(attempt, Now.AddMinutes(5));
	}

	[Theory]
	[InlineData(S.Dispatching)]
	[InlineData(S.Applied)]
	[InlineData(S.Accepted)]
	[InlineData(S.Dismissed)]
	[InlineData(S.Failed)]
	[InlineData(S.Stale)]
	[InlineData(S.Indeterminate)]
	public void Retire_RefusesAStateOutsideTheRetireSet(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		attempt.IsRetirable.Should().BeFalse();

		Action retire = () => attempt.Retire(Now);

		retire.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
	}

	[Theory]
	[InlineData(S.Queued)]
	[InlineData(S.Suggested)]
	public void RevokeForRestore_RetiresAnUndecidedAttemptAndDropsItsResult(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		attempt.ResultJson = "from the replaced deployment";

		attempt.RevokeForRestore(Now.AddMinutes(5));

		attempt.State.Should().Be(S.Stale);
		attempt.ResultJson.Should().BeNull();
		ShouldBeReleased(attempt, Now.AddMinutes(5));
	}

	[Fact]
	public void RevokeForRestore_RetiresAnAbstentionAndKeepsItsResult()
	{
		CategoryAssistanceAttemptEntity attempt = In(S.Abstained);
		attempt.ResultJson = "abstention reason";

		attempt.RevokeForRestore(Now.AddMinutes(5));

		attempt.State.Should().Be(S.Stale);
		attempt.ResultJson.Should().Be("abstention reason", "the uncategorized-items report still shows why Jev abstained");
		ShouldBeReleased(attempt, Now.AddMinutes(5));
	}

	[Fact]
	public void RevokeForRestore_DropsAStagedBaseline()
	{
		CategoryAssistanceAttemptEntity attempt = Staged();

		attempt.RevokeForRestore(Now.AddMinutes(5));

		attempt.State.Should().Be(S.Stale);
		ShouldBeReleased(attempt, Now.AddMinutes(5));
	}

	[Fact]
	public void RevokeForRestore_MakesAStartedDispatchIndeterminateAndKeepsItsDebit()
	{
		CategoryAssistanceAttemptEntity attempt = Dispatching();
		attempt.ResultJson = "from the replaced deployment";

		attempt.RevokeForRestore(Now.AddMinutes(1));

		attempt.State.Should().Be(S.Indeterminate);
		attempt.DebitUtcDay.Should().Be(new DateOnly(2026, 11, 29));
		attempt.ResultJson.Should().BeNull();
		ShouldBeReleased(attempt, Now.AddMinutes(1));
	}

	[Theory]
	[InlineData(S.Applied)]
	[InlineData(S.Accepted)]
	[InlineData(S.Indeterminate)]
	public void RevokeForRestore_RefusesADecidedOrTerminalAttempt(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		attempt.ResultJson = "kept";

		Action revoke = () => attempt.RevokeForRestore(Now);

		revoke.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
		attempt.ResultJson.Should().Be("kept");
	}

	[Theory]
	[InlineData(S.Suggested, S.Accepted)]
	[InlineData(S.Suggested, S.Dismissed)]
	[InlineData(S.Abstained, S.Accepted)]
	[InlineData(S.Abstained, S.Dismissed)]
	public void Decide_RecordsTheReviewerDecision(S from, S decision)
	{
		CategoryAssistanceAttemptEntity attempt = In(from);
		Guid operation = Guid.NewGuid();

		attempt.Decide(decision, "actor", operation, "decision");

		attempt.State.Should().Be(decision);
		attempt.DecisionActor.Should().Be("actor");
		attempt.DecisionOperationId.Should().Be(operation);
		attempt.DecisionJson.Should().Be("decision");
	}

	[Theory]
	[InlineData(S.Stale)]
	[InlineData(S.Applied)]
	[InlineData(S.Suggested)]
	[InlineData(S.Queued)]
	public void Decide_RejectsAStateThatIsNotADecision(S decision)
	{
		CategoryAssistanceAttemptEntity attempt = In(S.Suggested);

		Action decide = () => attempt.Decide(decision, "actor", Guid.NewGuid(), "decision");

		decide.Should().Throw<ArgumentOutOfRangeException>();
		attempt.State.Should().Be(S.Suggested);
		attempt.DecisionActor.Should().BeNull();
	}

	[Theory]
	[InlineData(S.Queued)]
	[InlineData(S.Applied)]
	[InlineData(S.Accepted)]
	[InlineData(S.Stale)]
	public void Decide_RefusesAnAttemptThatIsNotReviewable(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);
		Guid? operation = attempt.DecisionOperationId;

		Action decide = () => attempt.Decide(S.Accepted, "other", Guid.NewGuid(), "decision");

		decide.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
		attempt.DecisionActor.Should().NotBe("other");
		attempt.DecisionOperationId.Should().Be(operation);
	}

	[Fact]
	public void MarkApplied_MovesASuggestionOutOfReviewAndIsIdempotent()
	{
		CategoryAssistanceAttemptEntity attempt = In(S.Suggested);

		attempt.MarkApplied();
		Action again = attempt.MarkApplied;

		attempt.State.Should().Be(S.Applied);
		again.Should().NotThrow();
		attempt.State.Should().Be(S.Applied);
	}

	[Theory]
	[InlineData(S.Abstained)]
	[InlineData(S.Queued)]
	[InlineData(S.Dismissed)]
	public void MarkApplied_RefusesAnAttemptThatIsNotSuggested(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);

		Action apply = attempt.MarkApplied;

		apply.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
	}

	[Fact]
	public void ReturnToReview_MovesAnAppliedMatchBackToSuggested()
	{
		CategoryAssistanceAttemptEntity attempt = In(S.Applied);

		attempt.ReturnToReview();

		attempt.State.Should().Be(S.Suggested);
	}

	[Theory]
	[InlineData(S.Suggested)]
	[InlineData(S.Accepted)]
	[InlineData(S.Stale)]
	public void ReturnToReview_RefusesAnAttemptThatIsNotApplied(S state)
	{
		CategoryAssistanceAttemptEntity attempt = In(state);

		Action back = attempt.ReturnToReview;

		back.Should().Throw<InvalidOperationException>();
		attempt.State.Should().Be(state);
	}

	[Theory]
	[InlineData(S.Queued, true)]
	[InlineData(S.Suggested, true)]
	[InlineData(S.Abstained, true)]
	[InlineData(S.Dispatching, false)]
	[InlineData(S.Applied, false)]
	[InlineData(S.Failed, false)]
	public void IsRetirable_FollowsTheRetireSet(S state, bool retirable)
	{
		In(state).IsRetirable.Should().Be(retirable);
	}
}
