namespace Application.Exceptions;

/// <summary>
/// A business rejection that names its own HTTP problem status. The API translates every
/// subtype the same way (<c>ApiProblem.ToProblemDetails</c>): the message becomes
/// <c>detail</c>, <see cref="Code"/> becomes a <c>code</c> member when present, and
/// <see cref="Extensions"/> become top-level members. Subtypes stay distinct because
/// callers catch them by concrete type.
/// </summary>
public abstract class RejectionException(int status, string detail, string? code = null,
	IReadOnlyDictionary<string, object?>? extensions = null) : Exception(detail)
{
	public int Status { get; } = status;
	public string? Code { get; } = code;
	public IReadOnlyDictionary<string, object?> Extensions { get; } = extensions ?? new Dictionary<string, object?>();
}
