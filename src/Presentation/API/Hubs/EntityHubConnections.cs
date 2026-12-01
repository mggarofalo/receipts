using System.Collections.Concurrent;
using API.Authentication;
using Application.Interfaces.Services;
using Common;
using Microsoft.AspNetCore.SignalR;

namespace API.Hubs;

/// <summary>
/// The open <see cref="EntityHub"/> connections, with the identity each one authenticated as.
/// The hub adds a connection when it opens and removes it when it closes; the audience reads
/// this to decide who may receive a broadcast. The account lifecycle closes a user's connections
/// through <see cref="ILiveConnectionRevoker"/> as soon as it revokes their credentials (RECEIPTS-1181).
/// </summary>
public sealed class EntityHubConnections : ILiveConnectionRevoker
{
	private readonly ConcurrentDictionary<string, EntityHubConnection> _connections = new(StringComparer.Ordinal);

	public void Add(HubCallerContext context)
	{
		_connections[context.ConnectionId] = new EntityHubConnection(
			context.ConnectionId,
			context.User.FindUserId(),
			context.User?.FindFirst(AuthClaimTypes.SecurityStamp)?.Value,
			context.Abort);
	}

	public void Remove(string connectionId) => _connections.TryRemove(connectionId, out _);

	/// <summary>
	/// Whether <paramref name="connectionId"/> is an open connection that authenticated as
	/// <paramref name="userId"/>. Requests name their own connection in a header the client controls,
	/// so the server only trusts a name it can match to a connection it holds (RECEIPTS-1192).
	/// </summary>
	public bool IsOpenFor(string connectionId, string? userId) =>
		userId is not null
		&& _connections.TryGetValue(connectionId, out EntityHubConnection? connection)
		&& string.Equals(connection.UserId, userId, StringComparison.Ordinal);

	public void RevokeUser(string userId)
	{
		foreach (EntityHubConnection connection in _connections.Values)
		{
			if (string.Equals(connection.UserId, userId, StringComparison.Ordinal)
				&& _connections.TryRemove(connection.ConnectionId, out _))
			{
				connection.Abort();
			}
		}
	}

	public IReadOnlyCollection<EntityHubConnection> Snapshot() => [.. _connections.Values];
}

/// <summary>One open hub connection: who it authenticated as, and how to close it.</summary>
public sealed record EntityHubConnection(string ConnectionId, string? UserId, string? SecurityStamp, Action Abort);
