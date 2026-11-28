using Microsoft.Extensions.Time.Testing;

namespace Presentation.API.Tests.Fixtures;

/// <summary>
/// A clock whose local date differs from its UTC date, so a test can tell a local-today default
/// from a UTC one: 02:00 UTC on 6 May 2040 is still 5 May five hours west of UTC.
/// </summary>
internal static class LocalDateTestClock
{
	internal static readonly DateOnly LocalToday = new(2040, 5, 5);

	internal static FakeTimeProvider Create()
	{
		FakeTimeProvider clock = new(new DateTimeOffset(2040, 5, 6, 2, 0, 0, TimeSpan.Zero));
		clock.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("UTC-5", TimeSpan.FromHours(-5), "UTC-5", "UTC-5"));
		return clock;
	}
}
