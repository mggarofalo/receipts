namespace Application.NormalizationAi;

/// <summary>A ChatGPT normalization run. Stored and published as the snake_case wire name.</summary>
public enum NormalizationAiRunState { Queued, Running, Ready, Unknown, Failed, Cancelled, Applied, Expired }

/// <summary>One source group's suggestion inside a run.</summary>
public enum NormalizationAiProposalState
{
	Pending, Applied, Overridden, Abstained, NoChange,
	/// <summary>Written only by the retired per-purchase apply. Saved rows stay readable; nothing moves into it.</summary>
	Discarded,
}

/// <summary>Post-save admission of one pending source into a run.</summary>
public enum NormalizationAssistanceAttemptState { Pending, Admitting, Admitted, Paused, AuthRequired }

/// <summary>
/// One lifecycle's legal moves and wire names. Every state change goes through <see cref="RequireMove"/>, so a
/// move missing from the table fails fast instead of being written. Moves are whitelisted, never blacklisted.
/// </summary>
public sealed class NormalizationAiLifecycle<TState> where TState : struct, Enum
{
	private readonly IReadOnlyDictionary<TState, TState[]> moves;
	private readonly IReadOnlyDictionary<TState, string> wire;
	private readonly IReadOnlyDictionary<string, TState> parsed;

	internal NormalizationAiLifecycle(IReadOnlyDictionary<TState, TState[]> moves, IReadOnlyDictionary<TState, string> wire)
	{
		TState[] all = Enum.GetValues<TState>();
		if (all.Any(state => !moves.ContainsKey(state) || !wire.ContainsKey(state)))
		{ throw new InvalidOperationException($"Every {typeof(TState).Name} needs a move list and a wire name."); }
		this.moves = moves;
		this.wire = wire;
		parsed = wire.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);
	}

	public IReadOnlyCollection<string> WireNames => wire.Values.ToArray();

	/// <summary>A SQL check-constraint body limiting <paramref name="column"/> to this lifecycle's wire names.</summary>
	public string CheckSql(string column)
		=> $"\"{column}\" IN ({string.Join(", ", Enum.GetValues<TState>().Select(state => $"'{wire[state]}'"))})";
	public IReadOnlyList<TState> MovesFrom(TState state) => moves[state];
	public bool CanMove(TState from, TState to) => moves[from].Contains(to);

	public void RequireMove(TState from, TState to)
	{
		if (!CanMove(from, to)) { throw new InvalidOperationException($"{typeof(TState).Name} cannot move from {from} to {to}."); }
	}

	public string ToWire(TState state) => wire[state];

	public TState FromWire(string value) => parsed.TryGetValue(value, out TState state) ? state
		: throw new InvalidOperationException($"'{value}' is not a {typeof(TState).Name}.");
}

/// <summary>The three normalization-AI lifecycles. This file is the only place their legal moves are written down.</summary>
public static class NormalizationAiLifecycles
{
	public static readonly NormalizationAiLifecycle<NormalizationAiRunState> Run = new(
		new Dictionary<NormalizationAiRunState, NormalizationAiRunState[]>
		{
			// Claimed; or refused before dispatch (retired protocol, changed connection or source, cancel, fence,
			// retention sweep). A queued run holds no accepted proposals, so the sweep can only expire it.
			[NormalizationAiRunState.Queued] = [NormalizationAiRunState.Running, NormalizationAiRunState.Failed,
				NormalizationAiRunState.Cancelled, NormalizationAiRunState.Expired],
			// Published result; requeued after confirmed local contention; lease lapsed (unknown); cancelled or fenced.
			// The sweep never touches a running run, because its worker will publish.
			[NormalizationAiRunState.Running] = [NormalizationAiRunState.Ready, NormalizationAiRunState.Failed,
				NormalizationAiRunState.Unknown, NormalizationAiRunState.Queued, NormalizationAiRunState.Cancelled],
			// Every proposal decided; cancelled or fenced; swept (applied when accepted evidence survives).
			[NormalizationAiRunState.Ready] = [NormalizationAiRunState.Applied, NormalizationAiRunState.Cancelled,
				NormalizationAiRunState.Expired],
			// Unknown and failed runs hold no accepted proposals: they are cancelled (also by an explicit retry) or swept.
			[NormalizationAiRunState.Unknown] = [NormalizationAiRunState.Cancelled, NormalizationAiRunState.Expired],
			[NormalizationAiRunState.Failed] = [NormalizationAiRunState.Cancelled, NormalizationAiRunState.Expired],
			// A cancelled ready run may keep proposals accepted before the cancel, so the sweep can mark it applied.
			[NormalizationAiRunState.Cancelled] = [NormalizationAiRunState.Applied, NormalizationAiRunState.Expired],
			[NormalizationAiRunState.Applied] = [],
			[NormalizationAiRunState.Expired] = [],
		},
		new Dictionary<NormalizationAiRunState, string>
		{
			[NormalizationAiRunState.Queued] = "queued",
			[NormalizationAiRunState.Running] = "running",
			[NormalizationAiRunState.Ready] = "ready",
			[NormalizationAiRunState.Unknown] = "unknown",
			[NormalizationAiRunState.Failed] = "failed",
			[NormalizationAiRunState.Cancelled] = "cancelled",
			[NormalizationAiRunState.Applied] = "applied",
			[NormalizationAiRunState.Expired] = "expired",
		});

	public static readonly NormalizationAiLifecycle<NormalizationAiProposalState> Proposal = new(
		new Dictionary<NormalizationAiProposalState, NormalizationAiProposalState[]>
		{
			// The worker abstains or finds no label change; catalog or label approval accepts or overrides.
			[NormalizationAiProposalState.Pending] = [NormalizationAiProposalState.Applied, NormalizationAiProposalState.Overridden,
				NormalizationAiProposalState.Abstained, NormalizationAiProposalState.NoChange],
			[NormalizationAiProposalState.Applied] = [],
			[NormalizationAiProposalState.Overridden] = [],
			[NormalizationAiProposalState.Abstained] = [],
			[NormalizationAiProposalState.NoChange] = [],
			[NormalizationAiProposalState.Discarded] = [],
		},
		new Dictionary<NormalizationAiProposalState, string>
		{
			[NormalizationAiProposalState.Pending] = "pending",
			[NormalizationAiProposalState.Applied] = "applied",
			[NormalizationAiProposalState.Overridden] = "overridden",
			[NormalizationAiProposalState.Abstained] = "abstained",
			[NormalizationAiProposalState.NoChange] = "no_change",
			[NormalizationAiProposalState.Discarded] = "discarded",
		});

	public static readonly NormalizationAiLifecycle<NormalizationAssistanceAttemptState> Attempt = new(
		new Dictionary<NormalizationAssistanceAttemptState, NormalizationAssistanceAttemptState[]>
		{
			// The scheduler admits it, or pauses it at the attempt limit or after a settings change.
			[NormalizationAssistanceAttemptState.Pending] = [NormalizationAssistanceAttemptState.Admitting, NormalizationAssistanceAttemptState.Paused],
			// Hands off to a run; backs off; needs sign-in; pauses. An expired admission lease is admitted again.
			[NormalizationAssistanceAttemptState.Admitting] = [NormalizationAssistanceAttemptState.Admitted, NormalizationAssistanceAttemptState.Pending,
				NormalizationAssistanceAttemptState.AuthRequired, NormalizationAssistanceAttemptState.Paused, NormalizationAssistanceAttemptState.Admitting],
			// Terminal: from here the run's own lifecycle reports the outcome.
			[NormalizationAssistanceAttemptState.Admitted] = [],
			// Only an explicit owner retry resumes a paused or sign-in-blocked attempt.
			[NormalizationAssistanceAttemptState.Paused] = [NormalizationAssistanceAttemptState.Pending],
			[NormalizationAssistanceAttemptState.AuthRequired] = [NormalizationAssistanceAttemptState.Pending],
		},
		new Dictionary<NormalizationAssistanceAttemptState, string>
		{
			[NormalizationAssistanceAttemptState.Pending] = "pending",
			[NormalizationAssistanceAttemptState.Admitting] = "admitting",
			[NormalizationAssistanceAttemptState.Admitted] = "admitted",
			[NormalizationAssistanceAttemptState.Paused] = "paused",
			[NormalizationAssistanceAttemptState.AuthRequired] = "auth_required",
		});

	public static string ToWire(this NormalizationAiRunState state) => Run.ToWire(state);
	public static string ToWire(this NormalizationAiProposalState state) => Proposal.ToWire(state);
	public static string ToWire(this NormalizationAssistanceAttemptState state) => Attempt.ToWire(state);
}
