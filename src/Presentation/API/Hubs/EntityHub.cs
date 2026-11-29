using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace API.Hubs;

[Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)]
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
