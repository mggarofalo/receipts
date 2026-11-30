using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Application.Normalization;

/// <summary>
/// The lifecycle of a historical catalog operation. Stored, serialized into backups and sent over the API
/// as the wire names in <see cref="CatalogOperationLifecycle"/>; never as the member names.
/// </summary>
[JsonConverter(typeof(CatalogOperationStateJsonConverter))]
public enum CatalogOperationState
{
	Preview,
	Applying,
	Paused,
	Undoing,
	UndoPaused,
	Completed,
	Cancelled,
	Undone,
	Restored,
}

/// <summary>Everything that can move an operation. The first four are user actions; the rest are outcomes.</summary>
public enum CatalogOperationEvent
{
	Approve,
	Resume,
	Cancel,
	Undo,
	/// <summary>An apply chunk committed and pending members remain.</summary>
	ApplyProgressed,
	/// <summary>An apply chunk committed and no pending members remain.</summary>
	ApplyFinished,
	/// <summary>An undo chunk committed and applied members remain.</summary>
	UndoProgressed,
	/// <summary>An undo chunk committed and no applied members remain.</summary>
	UndoFinished,
	/// <summary>A background chunk failed; committed progress stays and the operation waits for a deliberate resume.</summary>
	ProcessingFailed,
	/// <summary>The approved identity changed under the operation (mapping redirected, or target merged).</summary>
	TargetChanged,
	/// <summary>A backup restore began; source observations are about to change.</summary>
	RestoreFenced,
	/// <summary>The operation row was read from a backup; it is evidence only.</summary>
	BackupImported,
}

/// <summary>
/// The one owner of catalog-operation transitions. Callers never assign a state; they report an event
/// and store what <see cref="Next"/> returns.
/// </summary>
public static class CatalogOperationLifecycle
{
	private static readonly IReadOnlyDictionary<CatalogOperationState, string> Wire = new Dictionary<CatalogOperationState, string>
	{
		[CatalogOperationState.Preview] = "preview",
		[CatalogOperationState.Applying] = "applying",
		[CatalogOperationState.Paused] = "paused",
		[CatalogOperationState.Undoing] = "undoing",
		[CatalogOperationState.UndoPaused] = "undo_paused",
		[CatalogOperationState.Completed] = "completed",
		[CatalogOperationState.Cancelled] = "cancelled",
		[CatalogOperationState.Undone] = "undone",
		[CatalogOperationState.Restored] = "restored",
	};
	private static readonly IReadOnlyDictionary<string, CatalogOperationState> FromWire = Wire.ToDictionary(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal);

	/// <summary>Every wire name, in declaration order. The database check constraint is built from this list.</summary>
	public static IReadOnlyList<string> WireNames { get; } = Array.AsReadOnly(Enum.GetValues<CatalogOperationState>().Select(state => Wire[state]).ToArray());

	/// <summary>
	/// The states with work still open: the states a cancel, a backup-restore fence and a merge of the approved
	/// target all end. Completed, cancelled, undone and restored are settled.
	/// </summary>
	public static IReadOnlyList<CatalogOperationState> Active { get; } = new ReadOnlyCollection<CatalogOperationState>(
	[
		CatalogOperationState.Preview, CatalogOperationState.Applying, CatalogOperationState.Paused,
		CatalogOperationState.Undoing, CatalogOperationState.UndoPaused,
	]);

	/// <summary>The states the background worker advances without a user action.</summary>
	public static IReadOnlyList<CatalogOperationState> Processing { get; } = new ReadOnlyCollection<CatalogOperationState>(
		[CatalogOperationState.Applying, CatalogOperationState.Undoing]);

	public static bool IsActive(CatalogOperationState state) => Active.Contains(state);

	public static string ToWire(this CatalogOperationState state) => Wire[state];

	public static CatalogOperationState Parse(string wire)
		=> FromWire.TryGetValue(wire, out var state) ? state : throw new FormatException($"Unknown catalog operation state '{wire}'.");

	/// <summary>
	/// True when a user action finds the operation already where that action leads, so the request is a replay
	/// and answers the current operation without a revision check or a write.
	/// </summary>
	public static bool IsSettledReplay(CatalogOperationState state, CatalogOperationEvent action) => (action, state) switch
	{
		(CatalogOperationEvent.Approve, CatalogOperationState.Applying or CatalogOperationState.Completed) => true,
		(CatalogOperationEvent.Resume, CatalogOperationState.Completed or CatalogOperationState.Undone) => true,
		(CatalogOperationEvent.Cancel, CatalogOperationState.Cancelled) => true,
		(CatalogOperationEvent.Undo, CatalogOperationState.Undone) => true,
		_ => false,
	};

	public static bool TryNext(CatalogOperationState state, CatalogOperationEvent @event, out CatalogOperationState next)
	{
		CatalogOperationState? result = (@event, state) switch
		{
			(CatalogOperationEvent.Approve, CatalogOperationState.Preview) => CatalogOperationState.Applying,
			(CatalogOperationEvent.Resume, CatalogOperationState.Paused or CatalogOperationState.Applying) => CatalogOperationState.Applying,
			(CatalogOperationEvent.Resume, CatalogOperationState.UndoPaused or CatalogOperationState.Undoing) => CatalogOperationState.Undoing,
			(CatalogOperationEvent.Cancel, _) when IsActive(state) => CatalogOperationState.Cancelled,
			// Undo reverses what an approval applied, so it is open from every approved state that has not been undone.
			(CatalogOperationEvent.Undo, CatalogOperationState.Applying or CatalogOperationState.Paused or CatalogOperationState.Completed
				or CatalogOperationState.Cancelled or CatalogOperationState.Undoing or CatalogOperationState.UndoPaused) => CatalogOperationState.Undoing,
			(CatalogOperationEvent.ApplyProgressed, CatalogOperationState.Applying) => CatalogOperationState.Applying,
			(CatalogOperationEvent.ApplyFinished, CatalogOperationState.Applying) => CatalogOperationState.Completed,
			(CatalogOperationEvent.UndoProgressed, CatalogOperationState.Undoing) => CatalogOperationState.Undoing,
			(CatalogOperationEvent.UndoFinished, CatalogOperationState.Undoing) => CatalogOperationState.Undone,
			(CatalogOperationEvent.ProcessingFailed, CatalogOperationState.Applying) => CatalogOperationState.Paused,
			(CatalogOperationEvent.ProcessingFailed, CatalogOperationState.Undoing) => CatalogOperationState.UndoPaused,
			(CatalogOperationEvent.TargetChanged, _) when IsActive(state) => CatalogOperationState.Cancelled,
			(CatalogOperationEvent.RestoreFenced, _) when IsActive(state) => CatalogOperationState.Restored,
			(CatalogOperationEvent.BackupImported, _) => CatalogOperationState.Restored,
			_ => null,
		};
		next = result.GetValueOrDefault();
		return result.HasValue;
	}

	/// <summary>
	/// The state <paramref name="event"/> leads to. A user action the state does not allow is a 409; an outcome
	/// event from the wrong state is a bug in the caller and fails fast.
	/// </summary>
	public static CatalogOperationState Next(CatalogOperationState state, CatalogOperationEvent @event)
	{
		if (TryNext(state, @event, out var next)) { return next; }
		if (@event is CatalogOperationEvent.Approve or CatalogOperationEvent.Resume or CatalogOperationEvent.Cancel or CatalogOperationEvent.Undo)
		{
			throw new NormalizationCatalogException(409, "operation_state",
				$"The {@event.ToString().ToLowerInvariant()} action is not available for this operation state.");
		}
		throw new InvalidOperationException($"Catalog operation event {@event} cannot occur in state {state.ToWire()}.");
	}
}

/// <summary>Reads and writes the wire names, and rejects anything else (including numbers).</summary>
public sealed class CatalogOperationStateJsonConverter : JsonConverter<CatalogOperationState>
{
	public override CatalogOperationState Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
	{
		if (reader.TokenType != JsonTokenType.String) { throw new JsonException("A catalog operation state must be a string."); }
		try { return CatalogOperationLifecycle.Parse(reader.GetString()!); }
		catch (FormatException exception) { throw new JsonException(exception.Message, exception); }
	}

	public override void Write(Utf8JsonWriter writer, CatalogOperationState value, JsonSerializerOptions options)
		=> writer.WriteStringValue(value.ToWire());
}
