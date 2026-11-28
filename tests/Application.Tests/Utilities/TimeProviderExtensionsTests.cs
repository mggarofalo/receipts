using Application.Validation;
using Common;
using FluentAssertions;

namespace Application.Tests.Utilities;

public class TimeProviderExtensionsTests
{
	private static readonly TimeZoneInfo WestOfUtc =
		TimeZoneInfo.CreateCustomTimeZone("UTC-5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5");

	private static readonly TimeZoneInfo EastOfUtc =
		TimeZoneInfo.CreateCustomTimeZone("UTC+9", TimeSpan.FromHours(9), "UTC+9", "UTC+9");

	[Fact]
	public void LocalToday_WestOfUtc_ReturnsEarlierLocalDate()
	{
		// Arrange
		ZonedClock clock = new(new DateTimeOffset(2040, 5, 6, 2, 0, 0, TimeSpan.Zero), WestOfUtc);

		// Act
		DateOnly actual = clock.LocalToday();

		// Assert
		actual.Should().Be(new DateOnly(2040, 5, 5));
	}

	[Fact]
	public void LocalToday_EastOfUtc_ReturnsLaterLocalDate()
	{
		// Arrange
		ZonedClock clock = new(new DateTimeOffset(2040, 5, 6, 20, 0, 0, TimeSpan.Zero), EastOfUtc);

		// Act
		DateOnly actual = clock.LocalToday();

		// Assert
		actual.Should().Be(new DateOnly(2040, 5, 7));
	}

	[Fact]
	public void LocalToday_Utc_ReturnsUtcDate()
	{
		// Arrange
		ZonedClock clock = new(new DateTimeOffset(2040, 5, 6, 23, 59, 59, TimeSpan.Zero), TimeZoneInfo.Utc);

		// Act
		DateOnly actual = clock.LocalToday();

		// Assert
		actual.Should().Be(new DateOnly(2040, 5, 6));
	}

	[Fact]
	public void AdmissionDatePolicyToday_MatchesLocalToday()
	{
		// Arrange
		ZonedClock clock = new(new DateTimeOffset(2040, 5, 6, 2, 0, 0, TimeSpan.Zero), WestOfUtc);
		AdmissionDatePolicy policy = new(clock);

		// Act
		DateOnly actual = policy.Today;

		// Assert
		actual.Should().Be(clock.LocalToday());
	}

	private sealed class ZonedClock(DateTimeOffset utcNow, TimeZoneInfo zone) : TimeProvider
	{
		public override DateTimeOffset GetUtcNow() => utcNow;

		public override TimeZoneInfo LocalTimeZone => zone;
	}
}
