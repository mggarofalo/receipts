namespace Infrastructure.Extensions;

/// <summary>
/// Builds PostgreSQL LIKE/ILIKE patterns that match user input literally.
/// </summary>
/// <remarks>
/// This is the PostgreSQL search strategy. Repositories whose unit tests run on the InMemory
/// provider search with <c>ToLower().Contains()</c> instead, because <c>EF.Functions.ILike</c>
/// does not translate there.
/// </remarks>
internal static class LikePattern
{
	// MUST be passed to every EF.Functions.ILike call alongside an escaped pattern. The two-argument
	// overload makes Npgsql emit `ESCAPE ''`, which disables backslash escaping outright — the
	// backslashes Escape inserts are then ignored and a literal '%' or '_' in user input still
	// behaves as a SQL wildcard. The three-argument overload emits `ESCAPE '\'` and makes the
	// escaping actually take effect.
	public const string EscapeCharacter = "\\";

	/// <summary>Escapes the escape character and both wildcards so <paramref name="value"/> matches only itself.</summary>
	public static string Escape(string value)
		=> value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

	/// <summary>A pattern matching any text that contains <paramref name="value"/>.</summary>
	public static string Contains(string value) => "%" + Escape(value) + "%";

	/// <summary>A pattern matching any text that starts with <paramref name="value"/>.</summary>
	public static string StartsWith(string value) => Escape(value) + "%";
}
