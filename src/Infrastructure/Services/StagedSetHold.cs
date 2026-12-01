namespace Infrastructure.Services;

/// <summary>How one check of a hand-staged embedding model set ended.</summary>
internal enum StagedCheck
{
	/// <summary>Every digest matched and the provenance marker was published.</summary>
	Verified,

	/// <summary>A file was missing or a digest differed.</summary>
	Rejected,

	/// <summary>The check itself errored (read, permission or marker-write failure).</summary>
	Failed,
}

/// <summary>
/// What the staged-files watch remembers about the last set it could not accept: that set's
/// fingerprint, when it may be checked again, and the wait that produced that time. A set with any
/// other fingerprint is checked at the next poll. No hold (<c>null</c>) means the watch checks
/// whatever it finds.
/// </summary>
internal sealed record StagedSetHold(string Fingerprint, DateTimeOffset RetryAt, TimeSpan Delay)
{
	/// <summary>True while <paramref name="fingerprint"/> is the held set and its retry time has not come.</summary>
	internal bool Holds(string fingerprint, DateTimeOffset now) =>
		string.Equals(fingerprint, Fingerprint, StringComparison.Ordinal) && now < RetryAt;

	/// <summary>
	/// The hold after a check of <paramref name="fingerprint"/> at <paramref name="now"/> ended in
	/// <paramref name="outcome"/>.
	/// </summary>
	/// <remarks>
	/// A rejected set waits <paramref name="maxDelay"/>. Its size and write time are unchanged, so
	/// it is almost always the same bad copy, but an in-place replacement that keeps both
	/// (<c>cp -p</c>, <c>rsync -t</c>) looks identical; .NET exposes neither inode nor ctime to tell
	/// them apart, so the set is re-verified on that slow schedule instead of never.
	/// A failed check (read, permission or marker-write error) is retried sooner, because fixing the
	/// fault changes no fingerprint. Its wait starts at <paramref name="firstDelay"/> and doubles
	/// while the same set keeps failing, up to <paramref name="maxDelay"/>, so a persistent fault
	/// does not re-hash the whole model and log an error every poll.
	/// </remarks>
	internal static StagedSetHold After(
		StagedSetHold? previous,
		string fingerprint,
		StagedCheck outcome,
		DateTimeOffset now,
		TimeSpan firstDelay,
		TimeSpan maxDelay)
	{
		TimeSpan delay = outcome switch
		{
			StagedCheck.Rejected => maxDelay,
			StagedCheck.Failed when previous is not null
				&& string.Equals(previous.Fingerprint, fingerprint, StringComparison.Ordinal) =>
				TimeSpan.FromTicks(Math.Min(previous.Delay.Ticks * 2, maxDelay.Ticks)),
			StagedCheck.Failed => firstDelay,
			_ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "A verified set needs no hold."),
		};

		return new StagedSetHold(fingerprint, now + delay, delay);
	}
}
