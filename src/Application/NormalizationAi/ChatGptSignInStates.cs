namespace Application.NormalizationAi;

/// <summary>
/// The wire names a <see cref="ChatGptSignInAttempt"/> state can take. The device sign-in produces only these,
/// and the API's published sign-in state enum is tested against this list, so a new state is added here.
/// </summary>
public static class ChatGptSignInStates
{
	public const string Starting = "starting";
	public const string Waiting = "waiting";
	public const string Success = "success";
	public const string Cancelled = "cancelled";
	public const string Expired = "expired";
	public const string Rejected = "rejected";
	public const string Busy = "busy";
	public const string Reconnect = "reconnect";
	public const string Restart = "restart";
}
