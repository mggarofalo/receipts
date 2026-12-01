using Application.Classification;

namespace Infrastructure.Entities.CategoryAssistance;

// Local operational state: deliberately excluded from portable backup DTOs.
public sealed class CategoryAssistanceSettingsEntity
{
	public int Id { get; set; } = 1;
	public bool Enabled { get; set; }
	public string? Provider { get; set; }
	public string? Model { get; set; }
	public int DailyLimit { get; set; } = 100;
	public int PendingLimit { get; set; } = 3;
	public Guid Revision { get; set; }
	public Guid RestoreGeneration { get; set; }
	public bool AutoApply { get; set; } = true;
}
// Deployment-local transport binding. The fingerprint is an opaque, secret-free digest
// supplied by the selected transport; neither credentials nor endpoints are stored here.
public sealed class CategoryAssistanceConnectionEntity
{
	public int Id { get; set; } = 1;
	public string Provider { get; set; } = "";
	public string Model { get; set; } = "";
	public string ConfigurationFingerprint { get; set; } = "";
	public Guid Generation { get; set; }
	public bool Changing { get; set; } = true;
}
public sealed class CategoryAssistanceSettingsAuditEntity
{
	public Guid Id { get; set; }
	public string Actor { get; set; } = "";
	public Guid PreviousRevision { get; set; }
	public Guid Revision { get; set; }
	public string Before { get; set; } = "";
	public string After { get; set; } = "";
	public DateTimeOffset RecordedAt { get; set; }
}
public sealed class CategoryAssistanceObservationEntity
{
	public Guid? AttemptId { get; set; }
	public bool DispatchSkipped { get; set; }
	public Guid SaveId { get; set; }
	public Guid ReceiptItemId { get; set; }
	public Guid ReceiptId { get; set; }
	public string Actor { get; set; } = "";
	public string Location { get; set; } = "";
	public string Description { get; set; } = "";
	public string? ItemCode { get; set; }
	public string SourceHash { get; set; } = "";
	public Guid ItemRevision { get; set; }
	public Guid ReceiptRevision { get; set; }
	public Guid? AssignmentId { get; set; }
	public Guid SettingsRevision { get; set; }
	public Guid RestoreGeneration { get; set; }
	public Guid TaxonomyRevision { get; set; }
	public string Evidence { get; set; } = "post_consent_no_choice_save";
	public DateTimeOffset RecordedAt { get; set; }
}

public sealed class CategoryAssistanceAttemptEntity
{
	public Guid Id { get; set; }
	public Guid RequestId { get; set; }
	public Guid RequestScope { get; set; }
	public Guid RestoreGeneration { get; set; }
	public string SourceHash { get; set; } = "";
	public string Location { get; set; } = "";
	public string Description { get; set; } = "";
	public string ItemCodeKey { get; set; } = "";
	public Guid SourceRevision { get; set; }
	public Guid TaxonomyRevision { get; set; }
	public string Provider { get; set; } = "";
	public string Model { get; set; } = "";
	public string QuestionPolicyVersion { get; set; } = "";
	public Guid SettingsRevision { get; set; }
	public Guid ConnectionGeneration { get; set; }
	public Guid ReceiptId { get; set; }
	public Guid ReceiptRevision { get; set; }
	public Guid ItemId { get; set; }
	public Guid ItemRevision { get; set; }
	public Guid? AssignmentId { get; set; }
	public string RequestJson { get; set; } = "";
	public string? ResultJson { get; set; }
	public Guid? DecisionOperationId { get; set; }
	public string? DecisionActor { get; set; }
	public string? DecisionJson { get; set; }
	/// <summary>Changes only through the methods below, each checked against <see cref="CategoryAssistanceAttemptLifecycle.Table"/>.</summary>
	public CategoryAssistanceAttemptState State { get; private set; } = CategoryAssistanceAttemptState.Queued;
	/// <summary>
	/// The first-stage answer a second stage that could not be afforded today was staged with. Set exactly while a
	/// staged attempt is queued for the next UTC day; its presence is what makes the queued attempt staged.
	/// </summary>
	public string? StagedBaselineJson { get; private set; }
	public Guid? ClaimToken { get; set; }
	public Guid? DispatchToken { get; set; }
	public DateTimeOffset? LeaseExpiresAt { get; set; }
	public DateTimeOffset? NextEligibleAt { get; set; }
	public int Deferrals { get; set; }
	public DateOnly? DebitUtcDay { get; set; }
	public long? FirstStageInputTokens { get; set; }
	public long? FirstStageOutputTokens { get; set; }
	public DateTimeOffset? SecondStageDecidedAt { get; set; }
	public DateTimeOffset? SecondSendStartedAt { get; set; }
	public DateOnly? SecondDebitUtcDay { get; set; }
	public long? SecondStageInputTokens { get; set; }
	public long? SecondStageOutputTokens { get; set; }
	public DateTimeOffset CreatedAt { get; set; }
	public DateTimeOffset? CompletedAt { get; set; }
	// Observations recorded after this were not yet considered for an automatic write.
	public DateTimeOffset? AutoWriteCheckedAt { get; set; }

	public bool IsStaged => StagedBaselineJson != null;

	/// <summary>Queued → failed: invalid input at creation, a rejected request, or a stage that does not verify.</summary>
	public void Fail(string resultJson, DateTimeOffset now)
	{
		Move(CategoryAssistanceAttemptState.Failed);
		ResultJson = resultJson;
		Finish(now);
	}

	/// <summary>Takes an unbilled queue claim on a queued attempt. Not a state change.</summary>
	public void ClaimQueue(Guid claimToken, DateTimeOffset leaseExpiresAt)
	{
		RequireState(CategoryAssistanceAttemptState.Queued);
		ClaimToken = claimToken; LeaseExpiresAt = leaseExpiresAt;
	}

	/// <summary>
	/// Gives a queue claim back. Counts a deferral (a staged stage is not counted) and backs off, or retires the
	/// attempt when it is no longer current or has reached the deferral cap.
	/// </summary>
	public void Defer(DateTimeOffset now, bool current)
	{
		RequireState(CategoryAssistanceAttemptState.Queued);
		if (!IsStaged) { Deferrals++; }
		if (!current || Deferrals >= CategoryAssistanceQueuePolicy.MaximumDeferrals) { Retire(now); return; }
		NextEligibleAt = now + CategoryAssistanceQueuePolicy.Backoff(Math.Max(1, Deferrals));
		ClaimToken = null; LeaseExpiresAt = null;
	}

	/// <summary>Queued → dispatching under a billed claim. A staged attempt debits its second stage, others their first.</summary>
	public void StartDispatch(Guid claimToken, DateTimeOffset now, DateTimeOffset leaseExpiresAt)
	{
		bool staged = IsStaged;
		Move(CategoryAssistanceAttemptState.Dispatching);
		DateOnly day = DateOnly.FromDateTime(now.UtcDateTime);
		ClaimToken = claimToken; DispatchToken = claimToken; LeaseExpiresAt = leaseExpiresAt;
		if (staged) { SecondStageDecidedAt = now; SecondSendStartedAt = now; SecondDebitUtcDay = day; }
		else { DebitUtcDay = day; }
		StagedBaselineJson = null;
	}

	/// <summary>Dispatching → queued: the second stage could not be afforded today, so it waits for the next UTC day.</summary>
	public void StageSecond(string baselineJson, DateTimeOffset nextEligibleAt)
	{
		Move(CategoryAssistanceAttemptState.Queued);
		StagedBaselineJson = baselineJson;
		ClaimToken = null; LeaseExpiresAt = null; NextEligibleAt = nextEligibleAt;
		SecondStageDecidedAt = null;
	}

	/// <summary>Dispatching → the outcome's state, or stale when the result is late or no longer current.</summary>
	public void Complete(CategoryAssistanceAttemptState outcome, string? resultJson, DateTimeOffset now)
	{
		if (outcome is not (CategoryAssistanceAttemptState.Suggested or CategoryAssistanceAttemptState.Abstained
			or CategoryAssistanceAttemptState.Failed or CategoryAssistanceAttemptState.Stale
			or CategoryAssistanceAttemptState.Indeterminate))
		{ throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "A completion stores a dispatch outcome."); }
		Move(outcome);
		ResultJson = resultJson;
		Finish(now);
	}

	/// <summary>Dispatching → indeterminate: the lease lapsed, so the call may have been billed and is never resent.</summary>
	public void ExpireDispatch(DateTimeOffset now)
	{
		Move(CategoryAssistanceAttemptState.Indeterminate);
		Finish(now);
	}

	public bool IsRetirable => CategoryAssistanceAttemptLifecycle.Retirable.Contains(State);

	/// <summary>A state in <see cref="CategoryAssistanceAttemptLifecycle.Retirable"/> → stale.</summary>
	public void Retire(DateTimeOffset now)
	{
		if (!IsRetirable) { throw new InvalidOperationException($"A {State.ToWire()} attempt cannot be retired."); }
		Move(CategoryAssistanceAttemptState.Stale);
		Finish(now);
	}

	/// <summary>
	/// A restore revokes local assistance: retirable attempts become stale and a started dispatch indeterminate,
	/// its debit kept. A suggestion or an in-flight result is dropped. An abstention keeps its result, as a settings
	/// save keeps it, so its reason stays in the uncategorized-items report.
	/// </summary>
	public void RevokeForRestore(DateTimeOffset now)
	{
		bool keepResult = State == CategoryAssistanceAttemptState.Abstained;
		if (State == CategoryAssistanceAttemptState.Dispatching) { ExpireDispatch(now); }
		else { Retire(now); }
		if (!keepResult) { ResultJson = null; }
	}

	/// <summary>Suggested or abstained → accepted or dismissed by a reviewer.</summary>
	public void Decide(CategoryAssistanceAttemptState decision, string actor, Guid operationId, string decisionJson)
	{
		if (decision is not (CategoryAssistanceAttemptState.Accepted or CategoryAssistanceAttemptState.Dismissed))
		{ throw new ArgumentOutOfRangeException(nameof(decision), decision, "A review decision accepts or dismisses."); }
		Move(decision);
		DecisionActor = actor; DecisionOperationId = operationId; DecisionJson = decisionJson;
	}

	/// <summary>Suggested → applied: a strong match is written automatically and leaves review. Repeating it is a no-op.</summary>
	public void MarkApplied()
	{
		if (State != CategoryAssistanceAttemptState.Applied) { Move(CategoryAssistanceAttemptState.Applied); }
	}

	/// <summary>Applied → suggested: the match is no longer written automatically, so later saves need review.</summary>
	public void ReturnToReview() => Move(CategoryAssistanceAttemptState.Suggested);

	private void RequireState(CategoryAssistanceAttemptState state)
	{
		if (State != state) { throw new InvalidOperationException($"Expected a {state.ToWire()} attempt, found {State.ToWire()}."); }
	}

	private void Move(CategoryAssistanceAttemptState to)
	{
		CategoryAssistanceAttemptLifecycle.Table.RequireMove(State, to);
		State = to;
	}

	// Leaving queued or dispatching releases every claim, lease, back-off and staged baseline.
	private void Finish(DateTimeOffset now)
	{
		CompletedAt = now; ClaimToken = null; LeaseExpiresAt = null; NextEligibleAt = null; StagedBaselineJson = null;
	}
}

public sealed class CategoryAssistanceDailyUsageEntity
{
	public DateOnly UtcDay { get; set; }
	public int DispatchAttempts { get; set; }
}
