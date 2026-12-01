using FluentAssertions;
using Infrastructure.Services;

namespace Infrastructure.Tests.Services;

public class StagedSetHoldTests
{
	private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
	private static readonly TimeSpan First = TimeSpan.FromMinutes(1);
	private static readonly TimeSpan Max = TimeSpan.FromMinutes(30);

	[Fact]
	public void After_Rejected_WaitsTheLongDelay()
	{
		StagedSetHold hold = StagedSetHold.After(null, "a", StagedCheck.Rejected, Now, First, Max);

		hold.Should().Be(new StagedSetHold("a", Now + Max, Max));
	}

	[Fact]
	public void After_FirstFailure_WaitsTheFirstDelay()
	{
		StagedSetHold hold = StagedSetHold.After(null, "a", StagedCheck.Failed, Now, First, Max);

		hold.Should().Be(new StagedSetHold("a", Now + First, First));
	}

	[Fact]
	public void After_RepeatedFailuresOfTheSameSet_DoubleUpToTheCap()
	{
		StagedSetHold? hold = null;
		List<TimeSpan> delays = [];
		for (int i = 0; i < 7; i++)
		{
			hold = StagedSetHold.After(hold, "a", StagedCheck.Failed, Now, First, Max);
			delays.Add(hold.Delay);
		}

		delays.Select(d => d.TotalMinutes).Should().Equal(1, 2, 4, 8, 16, 30, 30);
	}

	[Fact]
	public void After_FailureOfADifferentSet_StartsOver()
	{
		StagedSetHold previous = new("a", Now, TimeSpan.FromMinutes(16));

		StagedSetHold hold = StagedSetHold.After(previous, "b", StagedCheck.Failed, Now, First, Max);

		hold.Delay.Should().Be(First);
	}

	[Fact]
	public void After_Verified_Throws()
	{
		Action act = () => StagedSetHold.After(null, "a", StagedCheck.Verified, Now, First, Max);

		act.Should().Throw<ArgumentOutOfRangeException>();
	}

	[Theory]
	[InlineData("a", 0, true)]
	[InlineData("a", 5, false)]
	[InlineData("a", 6, false)]
	[InlineData("b", 0, false)]
	public void Holds_OnlyTheSameSetBeforeItsRetryTime(string fingerprint, int minutesLater, bool expected)
	{
		StagedSetHold hold = new("a", Now + TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));

		hold.Holds(fingerprint, Now + TimeSpan.FromMinutes(minutesLater)).Should().Be(expected);
	}
}
