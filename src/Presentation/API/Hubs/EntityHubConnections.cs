using System.Collections.Concurrent;
using API.Authentication;
using Common;
using Microsoft.AspNetCore.SignalR;

namespace API.Hubs;

/// <summary>
/// The open <see cref="EntityHub"/> connections, with the identity each one authenticated as.
/// The hub adds a connection when it opens and removes it when it closes; the audience reads
/// this to decide who may receive a broadcast (RECEIPTS-1181).
/// </summary>
public sealed class EntityHubConnections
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

	public IReadOnlyCollection<EntityHubConnection> Snapshot() => [.. _connections.Values];
}

/// <summary>One open hub connection: who it authenticated as, and how to close it.</summary>
public sealed record EntityHubConnection(string ConnectionId, string? UserId, string? SecurityStamp, Action Abort);
