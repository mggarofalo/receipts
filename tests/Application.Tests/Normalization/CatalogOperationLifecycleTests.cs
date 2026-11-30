using System.Text.Json;
using Application.Normalization;
using FluentAssertions;
using E = Application.Normalization.CatalogOperationEvent;
using S = Application.Normalization.CatalogOperationState;

namespace Application.Tests.Normalization;

public sealed class CatalogOperationLifecycleTests
{
	/// <summary>The column order of <see cref="Table"/>. Listed by hand so the table never silently follows a reordered enum.</summary>
	private static readonly S[] Columns = [S.Preview, S.Applying, S.Paused, S.Undoing, S.UndoPaused, S.Completed, S.Cancelled, S.Undone, S.Restored];

	/// <summary>The one authoritative expectation: the next state for every (event, state) pair, null where the event is refused.</summary>
	private static readonly Dictionary<E, S?[]> Table = new()
	{
		[E.Approve] = [S.Applying, null, null, null, null, null, null, null, null],
		[E.Resume] = [null, S.Applying, S.Applying, S.Undoing, S.Undoing, null, null, null, null],
		[E.Cancel] = [S.Cancelled, S.Cancelled, S.Cancelled, S.Cancelled, S.Cancelled, null, null, null, null],
		[E.Undo] = [null, S.Undoing, S.Undoing, S.Undoing, S.Undoing, S.Undoing, S.Undoing, null, null],
		[E.ApplyProgressed] = [null, S.Applying, null, null, null, null, null, null, null],
		[E.ApplyFinished] = [null, S.Completed, null, null, null, null, null, null, null],
		[E.UndoProgressed] = [null, null, null, S.Undoing, null, null, null, null, null],
		[E.UndoFinished] = [null, null, null, S.Undone, null, null, null, null, null],
		[E.ProcessingFailed] = [null, S.Paused, null, S.UndoPaused, null, null, null, null, null],
		[E.TargetChanged] = [S.Cancelled, S.Cancelled, S.Cancelled, S.Cancelled, S.Cancelled, null, null, null, null],
		[E.RestoreFenced] = [S.Restored, S.Restored, S.Restored, S.Restored, S.Restored, null, null, null, null],
		[E.BackupImported] = [S.Restored, S.Restored, S.Restored, S.Restored, S.Restored, S.Restored, S.Restored, S.Restored, S.Restored],
	};

	private static readonly E[] UserActions = [E.Approve, E.Resume, E.Cancel, E.Undo];
	private static readonly S[] Settled = [S.Completed, S.Cancelled, S.Undone, S.Restored];

	private static S? Expected(S state, E @event) => Table[@event][Array.IndexOf(Columns, state)];

	public static TheoryData<S, E> AllPairs()
	{
		var data = new TheoryData<S, E>();
		foreach (var state in Enum.GetValues<S>())
		{
			foreach (var @event in Enum.GetValues<E>()) { data.Add(state, @event); }
		}
		return data;
	}

	public static TheoryData<S> AllStates() => new(Enum.GetValues<S>());

	[Fact]
	public void Table_CoversEveryStateAndEvent()
	{
		Columns.Should().BeEquivalentTo(Enum.GetValues<S>()).And.OnlyHaveUniqueItems();
		Table.Keys.Should().BeEquivalentTo(Enum.GetValues<E>());
		Table.Values.Should().AllSatisfy(row => row.Should().HaveCount(Columns.Length));
	}

	[Theory]
	[MemberData(nameof(AllPairs))]
	public void TryNext_FollowsTheTransitionTable(S state, E @event)
	{
		// Act
		bool allowed = CatalogOperationLifecycle.TryNext(state, @event, out var next);

		// Assert
		var expected = Expected(state, @event);
		allowed.Should().Be(expected.HasValue);
		if (expected.HasValue) { next.Should().Be(expected.Value); }
	}

	[Theory]
	[MemberData(nameof(AllPairs))]
	public void Next_ReturnsTheTableStateOrRejectsByEventKind(S state, E @event)
	{
		// Arrange
		var expected = Expected(state, @event);
		Func<S> next = () => CatalogOperationLifecycle.Next(state, @event);

		// Act / Assert
		if (expected.HasValue) { next().Should().Be(expected.Value); }
		else if (UserActions.Contains(@event))
		{
			var rejection = next.Should().Throw<NormalizationCatalogException>().Which;
			rejection.Status.Should().Be(409);
			rejection.Code.Should().Be("operation_state");
		}
		else { next.Should().Throw<InvalidOperationException>(); }
	}

	[Fact]
	public void Next_OutcomeEventFromTheWrongState_FailsFastRatherThanAsA409()
	{
		Action finish = () => CatalogOperationLifecycle.Next(S.Preview, E.ApplyFinished);

		finish.Should().Throw<InvalidOperationException>().Which.Should().NotBeOfType<NormalizationCatalogException>();
	}

	[Theory]
	[InlineData(S.Restored)]
	[InlineData(S.Undone)]
	public void RestoredAndUndone_LeaveOnlyThroughABackupImport(S state)
	{
		// Restored operations are evidence only; no user action may replay them.
		var exits = Enum.GetValues<E>().Where(@event => CatalogOperationLifecycle.TryNext(state, @event, out _));

		exits.Should().Equal(E.BackupImported);
	}

	[Theory]
	[MemberData(nameof(AllStates))]
	public void BackupImport_RestoresEveryState(S state)
		=> CatalogOperationLifecycle.Next(state, E.BackupImported).Should().Be(S.Restored);

	[Theory]
	[MemberData(nameof(AllPairs))]
	public void IsSettledReplay_IsExactlyTheActionsAlreadyAtTheirDestination(S state, E @event)
	{
		bool expected = (@event, state) is
			(E.Approve, S.Applying or S.Completed)
			or (E.Resume, S.Completed or S.Undone)
			or (E.Cancel, S.Cancelled)
			or (E.Undo, S.Undone);

		CatalogOperationLifecycle.IsSettledReplay(state, @event).Should().Be(expected);
	}

	[Theory]
	[MemberData(nameof(AllStates))]
	public void EveryState_IsEitherActiveOrSettled_NeverBoth(S state)
	{
		// A new state must be classified: restore, merge and cancel all fence the Active list (RECEIPTS-1163).
		bool active = CatalogOperationLifecycle.Active.Contains(state);
		bool settled = Settled.Contains(state);

		(active ^ settled).Should().BeTrue($"{state} must be exactly one of active or settled");
		CatalogOperationLifecycle.IsActive(state).Should().Be(active);
	}

	[Fact]
	public void Active_IsExactlyTheStatesCancelAccepts_AndContainsProcessing()
	{
		var cancellable = Enum.GetValues<S>().Where(state => CatalogOperationLifecycle.TryNext(state, E.Cancel, out _));

		CatalogOperationLifecycle.Active.Should().BeEquivalentTo([S.Preview, S.Applying, S.Paused, S.Undoing, S.UndoPaused]);
		CatalogOperationLifecycle.Active.Should().BeEquivalentTo(cancellable);
		CatalogOperationLifecycle.Processing.Should().BeEquivalentTo([S.Applying, S.Undoing]);
		CatalogOperationLifecycle.Active.Should().Contain(CatalogOperationLifecycle.Processing);
	}

	[Theory]
	[MemberData(nameof(AllStates))]
	public void WireName_RoundTrips(S state)
		=> CatalogOperationLifecycle.Parse(state.ToWire()).Should().Be(state);

	[Fact]
	public void WireNames_AreTheStoredContract()
		=> CatalogOperationLifecycle.WireNames.Should().Equal(
			"preview", "applying", "paused", "undoing", "undo_paused", "completed", "cancelled", "undone", "restored");

	[Theory]
	[InlineData("applied")]
	[InlineData("Preview")]
	[InlineData("UndoPaused")]
	[InlineData("")]
	public void Parse_UnknownWireName_Throws(string wire)
	{
		Action parse = () => CatalogOperationLifecycle.Parse(wire);

		parse.Should().Throw<FormatException>();
	}

	[Theory]
	[MemberData(nameof(AllStates))]
	public void Json_UsesTheWireName(S state)
	{
		// Backups store operation rows as JSON; the payload must carry the wire name, never the member name or number.
		string json = JsonSerializer.Serialize(state);

		json.Should().Be($"\"{state.ToWire()}\"");
		JsonSerializer.Deserialize<S>(json).Should().Be(state);
	}

	[Theory]
	[InlineData("0")]
	[InlineData("4")]
	[InlineData("\"applied\"")]
	[InlineData("\"UndoPaused\"")]
	[InlineData("null")]
	public void Json_NumberOrUnknownName_IsRejected(string json)
	{
		Action read = () => JsonSerializer.Deserialize<S>(json);

		read.Should().Throw<JsonException>();
	}
}
