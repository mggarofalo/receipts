namespace Application.Interfaces.Services;

/// <summary>
/// Closes a user's long-lived connections (the entity hub's WebSockets) when their credentials are
/// revoked. Those connections authenticated once, when they opened, so rotating the security stamp
/// does not reach them on its own. Call it after the change that revoked the credentials has
/// committed. A client that is still entitled reconnects and is authenticated again (RECEIPTS-1181).
/// </summary>
public interface ILiveConnectionRevoker
{
	void RevokeUser(string userId);
}
