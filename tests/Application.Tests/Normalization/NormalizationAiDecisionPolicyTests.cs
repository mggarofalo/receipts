using Application.NormalizationAi;
using Domain.NormalizedDescriptions;
using FluentAssertions;

namespace Application.Tests.Normalization;

public class NormalizationAiDecisionPolicyTests
{
	private static NormalizationAiSourceState Source() => new(Guid.NewGuid(), "Raw milk", null, null, null);

	[Theory]
	[InlineData("unresolved", true)]
	[InlineData("pending", true)]
	[InlineData("active", false)]
	[InlineData("rejected", false)]
	[InlineData("deleted-item", false)]
	[InlineData("deleted-parent", false)]
	[InlineData("template", false)]
	[InlineData("tombstone", false)]
	[InlineData("blank", false)]
	public void Eligibility_PreservesCuratedAndProtectedSources(string situation, bool eligible)
	{
		var source = Source();
		source = situation switch
		{
			"pending" => source with { CanonicalId = Guid.NewGuid(), CanonicalStatus = NormalizedDescriptionStatus.PendingReview },
			"active" => source with { CanonicalId = Guid.NewGuid(), CanonicalStatus = NormalizedDescriptionStatus.Active },
			"rejected" => source with { CanonicalId = Guid.NewGuid(), CanonicalStatus = NormalizedDescriptionStatus.Rejected },
			"deleted-item" => source with { ItemActive = false },
			"deleted-parent" => source with { ParentActive = false },
			"template" => source with { TemplateProtected = true },
			"tombstone" => source with { ExactRejected = true },
			"blank" => source with { Description = " \t " },
			_ => source,
		};
		NormalizationAiDecisionPolicy.IsEligibleSource(source).Should().Be(eligible);
	}

	[Theory]
	[InlineData("queued", false)]
	[InlineData("running", false)]
	[InlineData("ready", false)]
	[InlineData("applied", false)]
	[InlineData("cancelled", false)]
	[InlineData("failed", true)]
	[InlineData("unknown", true)]
	public void Retry_RequiresAnExplicitRecoverableTerminalState(string state, bool allowed)
	{
		Action retry = () => NormalizationAiDecisionPolicy.RequireRetryable(NormalizationAiLifecycles.Run.FromWire(state));
		if (allowed)
		{
			retry.Should().NotThrow();
		}
		else
		{
			retry.Should().Throw<NormalizationAiException>().Which.Code.Should().Be("run_conflict");
		}
	}

	[Theory]
	[InlineData("applied", false)]
	[InlineData("expired", false)]
	[InlineData("queued", true)]
	[InlineData("running", true)]
	[InlineData("ready", true)]
	[InlineData("unknown", true)]
	[InlineData("failed", true)]
	[InlineData("cancelled", true)]
	public void Cancel_RefusesOnlyFinalRunsAndRepeatsAsANoOp(string state, bool allowed)
	{
		Action cancel = () => NormalizationAiDecisionPolicy.RequireCancellable(NormalizationAiLifecycles.Run.FromWire(state));
		if (allowed)
		{
			cancel.Should().NotThrow();
		}
		else
		{
			var refused = cancel.Should().Throw<NormalizationAiException>().Which;
			refused.Code.Should().Be("run_conflict");
			refused.Status.Should().Be(409);
		}
	}

	[Theory]
	[InlineData("running", false)]
	[InlineData("applied", false)]
	[InlineData("expired", false)]
	[InlineData("queued", true)]
	[InlineData("ready", true)]
	[InlineData("unknown", true)]
	[InlineData("failed", true)]
	[InlineData("cancelled", true)]
	public void RetentionSweep_NeverFinalizesRunningOrFinalRuns(string state, bool sweepable)
	{
		NormalizationAiDecisionPolicy.RetentionSweepStates.Contains(NormalizationAiLifecycles.Run.FromWire(state)).Should().Be(sweepable);
	}

	// The worker's sweep finishes every swept run as expired when no accepted proposal survives. A table edit that
	// dropped one of these moves would make RequireMove throw inside the sweep and stall the worker on every pass.
	[Fact]
	public void RetentionSweep_EverySweptStateMayMoveToExpired()
	{
		NormalizationAiDecisionPolicy.RetentionSweepStates.Should().NotBeEmpty()
			.And.OnlyContain(state => NormalizationAiLifecycles.Run.CanMove(state, NormalizationAiRunState.Expired));
	}

	// Recovery records a running run whose lease lapsed as unknown before the sweep runs.
	[Fact]
	public void LeaseRecovery_RunningMayMoveToUnknown()
	{
		NormalizationAiLifecycles.Run.CanMove(NormalizationAiRunState.Running, NormalizationAiRunState.Unknown).Should().BeTrue();
	}
}
