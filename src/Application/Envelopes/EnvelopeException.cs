using Application.Exceptions;

namespace Application.Envelopes;

/// <summary>A rejected envelope or occasion choice; the status is the HTTP problem status.</summary>
public sealed class EnvelopeException(int status, string message, IReadOnlyDictionary<string, object?>? extensions = null)
	: RejectionException(status, message, extensions: extensions);
