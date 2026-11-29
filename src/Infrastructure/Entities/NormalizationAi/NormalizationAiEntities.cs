using Application.NormalizationAi;

namespace Infrastructure.Entities.NormalizationAi;

public sealed class NormalizationAiConnectionEntity
{
	public int Id { get; set; } = 1;
	public bool Changing { get; set; }
	public Guid Generation { get; set; } = Guid.NewGuid();
}

public sealed class NormalizationAiRunEntity
{
	public Guid Id { get; set; }
	public Guid Revision { get; set; } = Guid.NewGuid();
	public Guid ClientRequestId { get; set; }
	public string OwnerUserId { get; set; } = string.Empty;
	public Guid ConnectionGeneration { get; set; }
	public string RequestHash { get; set; } = string.Empty;
	public string Model { get; set; } = string.Empty;
	/// <summary>Changes only through the methods below, each checked against <see cref="NormalizationAiLifecycles.Run"/>.</summary>
	public NormalizationAiRunState State { get; private set; } = NormalizationAiRunState.Queued;
	public string PromptVersion { get; set; } = "receipts-normalization-v1";
	public DateTimeOffset CreatedAt { get; set; }
	public DateTimeOffset? CompletedAt { get; private set; }
	public Guid? ClaimToken { get; private set; }
	/// <summary>When the claiming worker's lease lapses. Set exactly while running, with <see cref="ClaimToken"/>.</summary>
	public DateTimeOffset? LeaseExpiresAt { get; private set; }
	/// <summary>The earliest dispatch time of a queued run that backed off after local contention. Null otherwise.</summary>
	public DateTimeOffset? NotBefore { get; private set; }
	public string? ErrorCode { get; private set; }
	public string? ErrorDetail { get; private set; }
	public string? UsageJson { get; set; }
	public List<NormalizationAiProposalEntity> Proposals { get; set; } = [];

	/// <summary>Queued → running: one worker owns the run until its lease lapses.</summary>
	public void Claim(Guid claimToken, DateTimeOffset leaseExpiresAt)
	{
		Move(NormalizationAiRunState.Running);
		ClaimToken = claimToken; LeaseExpiresAt = leaseExpiresAt; NotBefore = null; ErrorCode = null; ErrorDetail = null;
	}

	/// <summary>Running → queued after confirmed local contention. No inference started; dispatch waits until <paramref name="notBefore"/>.</summary>
	public void Requeue(DateTimeOffset notBefore, string code, string detail)
	{
		Move(NormalizationAiRunState.Queued);
		ClaimToken = null; LeaseExpiresAt = null; NotBefore = notBefore; CompletedAt = null; ErrorCode = code; ErrorDetail = detail;
	}

	/// <summary>Any move that releases the run: a published result, a refusal, a cancel or a retention sweep.</summary>
	public void Finish(NormalizationAiRunState state, DateTimeOffset now, string? code = null, string? detail = null)
	{
		if (state is NormalizationAiRunState.Running or NormalizationAiRunState.Queued)
		{ throw new InvalidOperationException($"Use {nameof(Claim)} or {nameof(Requeue)} to move a run to {state}."); }
		Move(state);
		ClaimToken = null; LeaseExpiresAt = null; NotBefore = null; CompletedAt = now; ErrorCode = code; ErrorDetail = detail;
	}

	/// <summary>Ready → applied once a reviewer has decided every proposal.</summary>
	public void CompleteWhenDecided(DateTimeOffset now)
	{
		if (Proposals.All(proposal => proposal.State != NormalizationAiProposalState.Pending)) { Finish(NormalizationAiRunState.Applied, now); }
	}

	private void Move(NormalizationAiRunState to)
	{
		NormalizationAiLifecycles.Run.RequireMove(State, to);
		State = to; Revision = Guid.NewGuid();
	}
}

public sealed class NormalizationAiProposalEntity
{
	public Guid Id { get; set; }
	public Guid RunId { get; set; }
	public Guid ReceiptItemId { get; set; }
	public Guid ReceiptId { get; set; }
	public Guid SourceRevision { get; set; }
	public string? SourceLocation { get; set; }
	public string? SourceItemCode { get; set; }
	public Guid? SourceReceiptRevision { get; set; }
	public bool IncludeLegacyUnknown { get; set; }
	public bool LabelOnly { get; set; }
	public string? SuggestedDisplayLabel { get; set; }
	public Guid? SourceCanonicalId { get; set; }
	public Guid? SourceCanonicalRevision { get; set; }
	public string Description { get; set; } = string.Empty;
	public string CandidatesJson { get; set; } = "[]";
	public string Action { get; set; } = "pending";
	public Guid? TargetId { get; set; }
	public Guid? TargetRevision { get; set; }
	public string? CanonicalName { get; set; }
	public string? DisplayLabel { get; set; }
	public string? Reason { get; set; }
	public NormalizationAiProposalState State { get; private set; } = NormalizationAiProposalState.Pending;

	public void Decide(NormalizationAiProposalState state)
	{
		NormalizationAiLifecycles.Proposal.RequireMove(State, state);
		State = state;
	}
}
