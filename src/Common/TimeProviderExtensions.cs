namespace Common;

public static class TimeProviderExtensions
{
	/// <summary>
	/// Today's date in the provider's local time zone — the server's zone for
	/// <see cref="TimeProvider.System"/>. Read the date here rather than from <c>DateTime.Today</c>
	/// so tests can pin the clock and the zone.
	/// </summary>
	public static DateOnly LocalToday(this TimeProvider timeProvider) =>
		DateOnly.FromDateTime(timeProvider.GetLocalNow().DateTime);
}
