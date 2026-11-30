using Domain.NormalizedDescriptions;

namespace Application.NormalizationAi;

/// <summary>Observed business state; storage adapters supply these facts while holding write guards.</summary>
public sealed record NormalizationAiSourceState(Guid Revision, string Description, Guid? CanonicalId,
	Guid? CanonicalRevision, NormalizedDescriptionStatus? CanonicalStatus,
	bool ItemActive = true, bool ParentActive = true, bool TemplateProtected = false, bool ExactRejected = false);

/// <summary>
/// Owns review-first normalization decisions. Infrastructure reads facts and commits an entire validated
/// selection atomically; neither provider output nor database mechanics may relax these rules.
/// </summary>
public static class NormalizationAiDecisionPolicy
{
	/// <summary>Run states whose pending proposals reserve their source items against other runs and resolution.</summary>
	public static readonly NormalizationAiRunState[] ReservingStates =
		[NormalizationAiRunState.Queued, NormalizationAiRunState.Running, NormalizationAiRunState.Ready, NormalizationAiRunState.Unknown];

	/// <summary>Run states a worker owns or will own; credential refreshes and assistance changes stop them.</summary>
	public static readonly NormalizationAiRunState[] InFlightStates = [NormalizationAiRunState.Queued, NormalizationAiRunState.Running];

	/// <summary>
	/// Run states the retention sweep may finalize. A running run is claimed by a worker that will publish its
	/// result, so the sweep never rewrites it; applied and expired runs are already final. Every other state holds
	/// no claim between store-lock sections, so its unaccepted payload must be purged on schedule. That includes
	/// queued: a queued run past the cutoff has waited out its retention, and dispatching it would spend usage on
	/// a result the next sweep deletes.
	/// </summary>
	public static readonly NormalizationAiRunState[] RetentionSweepStates = [NormalizationAiRunState.Queued, NormalizationAiRunState.Ready,
		NormalizationAiRunState.Unknown, NormalizationAiRunState.Failed, NormalizationAiRunState.Cancelled];

	public static void RequireAdmission(int pendingRuns, int configuredLimit)
	{
		if (pendingRuns >= Math.Clamp(configuredLimit, 1, 100))
		{
			throw new NormalizationAiException(409, "pending_run_limit",
				"Finish or discard existing runs before starting another normalization request.");
		}
	}

	public static DateTimeOffset UnacceptedRetentionCutoff(DateTimeOffset now, int configuredDays)
		=> now.AddDays(-Math.Clamp(configuredDays, 1, 365));

	public static bool IsEligibleSource(NormalizationAiSourceState source)
		=> source.ItemActive && source.ParentActive && !source.TemplateProtected && !source.ExactRejected
			&& !string.IsNullOrWhiteSpace(source.Description)
			&& (source.CanonicalId is null || source.CanonicalStatus == NormalizedDescriptionStatus.PendingReview);

	public static void RequireRetryable(NormalizationAiRunState state)
	{
		if (state is not (NormalizationAiRunState.Failed or NormalizationAiRunState.Unknown))
		{ throw new NormalizationAiException(409, "run_conflict", "Only a failed or unknown run can be retried explicitly."); }
	}

	/// <summary>A run the lifecycle lets move to cancelled, or one already cancelled (a repeat cancel is a no-op).</summary>
	public static void RequireCancellable(NormalizationAiRunState state)
	{
		if (state != NormalizationAiRunState.Cancelled && !NormalizationAiLifecycles.Run.CanMove(state, NormalizationAiRunState.Cancelled))
		{ throw new NormalizationAiException(409, "run_conflict", "An applied or expired run cannot be cancelled."); }
	}
}
