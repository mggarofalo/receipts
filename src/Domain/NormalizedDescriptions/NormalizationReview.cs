namespace Domain.NormalizedDescriptions;

/// <summary>
/// The one definition of blank review text, shared with the database: empty, or only the ASCII whitespace in
/// <see cref="Whitespace"/>. The evidence check constraint trims exactly these characters (btrim), so a row the
/// database accepts is always one these constructors accept.
/// </summary>
public static class ReviewText
{
	public const string Whitespace = " \t\n\r\v\f";

	public static bool IsBlank(string? value) => value is null || value.Trim(Whitespace.ToCharArray()).Length == 0;
}

/// <summary>
/// The evidence behind a decided review. <see cref="MappingRevision"/> names the authority: null when the user
/// decided this purchase, the deciding mapping's revision when a remembered source mapping did.
/// </summary>
public sealed record ReviewEvidence
{
	public ReviewEvidence(Guid decisionId, string sourceHash, string reviewedBy, DateTimeOffset reviewedAt, Guid? mappingRevision)
	{
		if (decisionId == Guid.Empty) { throw new ArgumentException("A review decision needs an id.", nameof(decisionId)); }
		if (ReviewText.IsBlank(sourceHash)) { throw new ArgumentException("A review decision needs the reviewed source.", nameof(sourceHash)); }
		if (ReviewText.IsBlank(reviewedBy)) { throw new ArgumentException("A review decision needs a reviewer.", nameof(reviewedBy)); }
		if (mappingRevision == Guid.Empty) { throw new ArgumentException("A mapping decision needs the mapping's revision.", nameof(mappingRevision)); }
		DecisionId = decisionId;
		SourceHash = sourceHash;
		ReviewedBy = reviewedBy;
		ReviewedAt = reviewedAt;
		MappingRevision = mappingRevision;
	}

	/// <summary>Equals the item's assignment id while the decision still describes the current assignment.</summary>
	public Guid DecisionId { get; }
	public string SourceHash { get; }
	public string ReviewedBy { get; }
	public DateTimeOffset ReviewedAt { get; }
	public Guid? MappingRevision { get; }

	/// <summary>The user decided this purchase directly, so the decision does not depend on a mapping staying current.</summary>
	public bool IsIndependent => MappingRevision is null;
}

/// <summary>
/// A purchase's normalization review: its state and exactly the evidence that state allows. Awaiting review carries
/// no evidence; Verified carries the confirmed product; Excluded carries the exclusion reason and no product.
/// The stored reason is derived, so a state can never be paired with another state's reason.
/// </summary>
public abstract record NormalizationReview
{
	private NormalizationReview() { }

	public abstract NormalizationReviewState State { get; }
	public abstract NormalizationReviewReason? Reason { get; }

	/// <summary>Awaiting review. Only pending reasons are allowed; null is the column default for never-prepared rows.</summary>
	public sealed record NeedsReview : NormalizationReview
	{
		public NeedsReview(NormalizationReviewReason? reason)
		{
			if (reason is { } value && !value.IsPending())
			{ throw new ArgumentException($"{value} decides a review; it cannot be why one is pending.", nameof(reason)); }
			Why = reason;
		}

		public NormalizationReviewReason? Why { get; }
		public override NormalizationReviewState State => NormalizationReviewState.NeedsReview;
		public override NormalizationReviewReason? Reason => Why;
	}

	public sealed record Verified(Guid TargetId, ReviewEvidence Evidence) : NormalizationReview
	{
		public Guid TargetId { get; } = TargetId != Guid.Empty ? TargetId
			: throw new ArgumentException("A verified review needs the confirmed product.", nameof(TargetId));
		public ReviewEvidence Evidence { get; } = Evidence ?? throw new ArgumentNullException(nameof(Evidence));
		public override NormalizationReviewState State => NormalizationReviewState.Verified;
		public override NormalizationReviewReason? Reason => Evidence.IsIndependent ? NormalizationReviewReason.PurchaseReview : NormalizationReviewReason.ApprovedMapping;
	}

	public sealed record Excluded(string ExclusionReason, ReviewEvidence Evidence) : NormalizationReview
	{
		public string ExclusionReason { get; } = !ReviewText.IsBlank(ExclusionReason) ? ExclusionReason
			: throw new ArgumentException("An exclusion needs a reason.", nameof(ExclusionReason));
		public ReviewEvidence Evidence { get; } = Evidence ?? throw new ArgumentNullException(nameof(Evidence));
		public override NormalizationReviewState State => NormalizationReviewState.Excluded;
		public override NormalizationReviewReason? Reason => Evidence.IsIndependent ? NormalizationReviewReason.PurchaseExclusion : NormalizationReviewReason.ApprovedMapping;
	}

	/// <summary>The decided evidence, or null while awaiting review.</summary>
	public ReviewEvidence? Decision => this switch
	{
		Verified verified => verified.Evidence,
		Excluded excluded => excluded.Evidence,
		_ => null,
	};

	/// <summary>The product a Verified review confirmed; null otherwise.</summary>
	public Guid? ConfirmedTargetId => (this as Verified)?.TargetId;

	/// <summary>The exclusion reason of an Excluded review; null otherwise.</summary>
	public string? ExclusionReasonIfExcluded => (this as Excluded)?.ExclusionReason;

	/// <summary>
	/// Reads stored columns. A NeedsReview row carries no evidence, and a decided row must be complete and agree with
	/// its reason; anything else is corrupt and fails fast.
	/// </summary>
	public static NormalizationReview FromStored(NormalizationReviewState state, NormalizationReviewReason? reason,
		string? exclusionReason, Guid? decisionId, Guid? reviewedTargetId, string? reviewedSourceHash,
		string? reviewedBy, DateTimeOffset? reviewedAt, Guid? mappingRevision)
	{
		if (state == NormalizationReviewState.NeedsReview)
		{
			if (exclusionReason is not null || decisionId is not null || reviewedTargetId is not null || reviewedSourceHash is not null
				|| reviewedBy is not null || reviewedAt is not null || mappingRevision is not null)
			{ throw new InvalidOperationException("A stored NeedsReview review carries decision evidence."); }
			return new NeedsReview(reason);
		}
		if (decisionId is not Guid decision || reviewedSourceHash is null || reviewedBy is null || reviewedAt is not DateTimeOffset at)
		{ throw new InvalidOperationException($"A stored {state} review is missing its evidence."); }
		ReviewEvidence evidence = new(decision, reviewedSourceHash, reviewedBy, at, mappingRevision);
		NormalizationReview review = state switch
		{
			NormalizationReviewState.Verified when exclusionReason is null && reviewedTargetId is Guid target => new Verified(target, evidence),
			NormalizationReviewState.Excluded when reviewedTargetId is null && exclusionReason is not null => new Excluded(exclusionReason, evidence),
			_ => throw new InvalidOperationException($"A stored {state} review has evidence that belongs to another state."),
		};
		if (review.Reason != reason)
		{ throw new InvalidOperationException($"A stored {state} review names {reason?.ToString() ?? "no"} authority, but its evidence says {review.Reason}."); }
		return review;
	}
}
