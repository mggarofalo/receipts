using API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace API.Hubs;

// A named policy, not [Authorize(AuthenticationSchemes = ...)]: an unnamed [Authorize] is combined with
// the default JWT-or-API-key policy, which would let API-key clients connect (RECEIPTS-1181).
[Authorize(Policy = AuthPolicies.EntityHub)]
public class EntityHub(EntityHubConnections connections) : Hub<IEntityHubClient>
{
	public override Task OnConnectedAsync()
	{
		connections.Add(Context);
		return base.OnConnectedAsync();
	}

	public override Task OnDisconnectedAsync(Exception? exception)
	{
		connections.Remove(Context.ConnectionId);
		return base.OnDisconnectedAsync(exception);
	}
}
