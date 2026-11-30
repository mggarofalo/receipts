using Application.NormalizationAi;

namespace Infrastructure.Entities.NormalizationAi;

/// <summary>Deployment-local consent. Restore/account change disables it; it is never portable.</summary>
public sealed class NormalizationAssistancePreferenceEntity
{
	public int Id { get; set; } = 1;
	public string OwnerUserId { get; set; } = string.Empty;
	public bool Enabled { get; set; }
	public string? Model { get; set; }
	public int DailyLimit { get; set; } = 10;
	public Guid Revision { get; set; } = Guid.NewGuid();
}

/// <summary>One automatic request per owner/source; persisted before admission and never replayed after uncertain inference.</summary>
public sealed class NormalizationAssistanceAttemptEntity
{
	public Guid Id { get; set; } = Guid.NewGuid();
	public string OwnerUserId { get; set; } = string.Empty;
	public string SourceHash { get; set; } = string.Empty;
	public string Location { get; set; } = string.Empty;
	public string Description { get; set; } = string.Empty;
	public string? ItemCode { get; set; }
	public Guid Revision { get; set; } = Guid.NewGuid();
	public Guid ClientRequestId { get; set; } = Guid.NewGuid();
	public Guid PreferenceRevision { get; set; }
	public string Model { get; set; } = string.Empty;
	/// <summary>Changes only through the methods below, each checked against <see cref="NormalizationAiLifecycles.Attempt"/>.</summary>
	public NormalizationAssistanceAttemptState State { get; private set; } = NormalizationAssistanceAttemptState.Pending;
	/// <summary>Set exactly when the attempt is admitted. A deleted run nulls it (FK set-null); the attempt stays admitted.</summary>
	public Guid? RunId { get; private set; }
	public int AdmissionAttempts { get; private set; }
	public DateTimeOffset CreatedAt { get; set; }
	public DateTimeOffset NextAttemptAt { get; set; }
	/// <summary>Held only while admitting.</summary>
	public DateTimeOffset? LeaseExpiresAt { get; private set; }
	public string? ErrorCode { get; private set; }
	public string? ErrorDetail { get; private set; }

	/// <summary>Pending, or admitting with a lapsed lease → admitting under a fresh lease.</summary>
	public void BeginAdmission(DateTimeOffset leaseExpiresAt)
	{
		Move(NormalizationAssistanceAttemptState.Admitting);
		AdmissionAttempts++; LeaseExpiresAt = leaseExpiresAt;
	}

	/// <summary>Admitting → admitted: the run now owns the outcome.</summary>
	public void HandOff(Guid runId)
	{
		Move(NormalizationAssistanceAttemptState.Admitted);
		RunId = runId; ErrorCode = null; ErrorDetail = null;
	}

	/// <summary>An explicit retry superseded the admitted run; the attempt follows the replacement.</summary>
	public void FollowRetry(Guid runId)
	{
		if (State != NormalizationAssistanceAttemptState.Admitted) { throw new InvalidOperationException("Only an admitted attempt follows a retried run."); }
		RunId = runId; Revision = Guid.NewGuid();
	}

	/// <summary>Admitting → pending (back off), paused or auth_required, after admission was refused.</summary>
	public void Refuse(NormalizationAssistanceAttemptState state, string code, string detail, DateTimeOffset nextAttemptAt)
	{
		Move(state);
		ErrorCode = code; ErrorDetail = detail; NextAttemptAt = nextAttemptAt;
	}

	/// <summary>Stops an attempt that has not reached a run. Only an explicit owner retry resumes it.</summary>
	public void Pause(string code)
	{
		Move(NormalizationAssistanceAttemptState.Paused);
		ErrorCode = code;
	}

	/// <summary>Paused or auth_required → pending under the owner's current consent.</summary>
	public void Resume(Guid preferenceRevision, string model, DateTimeOffset now)
	{
		Move(NormalizationAssistanceAttemptState.Pending);
		PreferenceRevision = preferenceRevision; Model = model; AdmissionAttempts = 0; NextAttemptAt = now;
		ErrorCode = null; ErrorDetail = null;
	}

	private void Move(NormalizationAssistanceAttemptState to)
	{
		NormalizationAiLifecycles.Attempt.RequireMove(State, to);
		State = to; Revision = Guid.NewGuid();
		if (to != NormalizationAssistanceAttemptState.Admitting) { LeaseExpiresAt = null; }
	}
}
