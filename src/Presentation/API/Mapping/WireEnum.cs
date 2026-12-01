using System.Reflection;
using System.Runtime.Serialization;

namespace API.Mapping;

/// <summary>
/// Converts an application wire name into the generated DTO enum that the OpenAPI spec declares for it.
/// The generated <see cref="EnumMemberAttribute"/> values are the spec's literals, so this is the one place
/// a wire string becomes a typed response value. A name the spec does not declare fails fast instead of
/// reaching the client as a value its types say cannot exist.
/// </summary>
internal static class WireEnum
{
	public static TEnum Parse<TEnum>(string wire) where TEnum : struct, Enum
		=> Names<TEnum>.ByWire.TryGetValue(wire, out TEnum value) ? value
			: throw new InvalidOperationException($"'{wire}' is not a declared {typeof(TEnum).Name} value.");

	/// <summary>Every declared wire name, in declaration order.</summary>
	public static IReadOnlyList<string> WireNames<TEnum>() where TEnum : struct, Enum => Names<TEnum>.All;

	private static class Names<TEnum> where TEnum : struct, Enum
	{
		public static readonly IReadOnlyList<string> All = Enum.GetValues<TEnum>().Select(Wire).ToArray();
		public static readonly IReadOnlyDictionary<string, TEnum> ByWire =
			Enum.GetValues<TEnum>().ToDictionary(Wire, value => value, StringComparer.Ordinal);

		private static string Wire(TEnum value)
			=> typeof(TEnum).GetField(value.ToString())!.GetCustomAttribute<EnumMemberAttribute>()?.Value
				?? throw new InvalidOperationException($"{typeof(TEnum).Name}.{value} has no wire name.");
	}
}
