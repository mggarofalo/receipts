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
/// fingerprint and when it may be checked again. A set with any other fingerprint is checked at
/// the next poll. No hold (<c>null</c>) means the watch checks whatever it finds.
/// </summary>
internal sealed record StagedSetHold(string Fingerprint, DateTimeOffset RetryAt)
{
	/// <summary>True while <paramref name="fingerprint"/> is the held set and its retry time has not come.</summary>
	internal bool Holds(string fingerprint, DateTimeOffset now) =>
		string.Equals(fingerprint, Fingerprint, StringComparison.Ordinal) && now < RetryAt;

	/// <summary>The hold after a check of <paramref name="fingerprint"/> ended in <paramref name="outcome"/>.</summary>
	internal static StagedSetHold? After(string fingerprint, StagedCheck outcome) => outcome switch
	{
		// Only a set whose digests were checked and failed is remembered. A read, permission
		// or marker-write error is retried next poll, since fixing it changes no fingerprint.
		StagedCheck.Rejected => new StagedSetHold(fingerprint, DateTimeOffset.MaxValue),
		StagedCheck.Failed => null,
		_ => throw new ArgumentOutOfRangeException(nameof(outcome), outcome, "A verified set needs no hold."),
	};
}
