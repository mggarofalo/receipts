using System.Collections.Concurrent;
using API.Authentication;
using API.Hubs;
using Application.Models.CommittedChanges;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging.Abstractions;

namespace API.Services;

public sealed class EntityChangeNotifier : IEntityChangeNotifier, IDisposable
{
	private readonly IHubContext<EntityHub, IEntityHubClient> _hubContext;
	private readonly IEntityHubAudience _audience;
	private readonly EntityHubConnections _connections;
	private readonly IHttpContextAccessor _httpContextAccessor;
	private readonly ILogger<EntityChangeNotifier> _logger;
	private readonly ConcurrentDictionary<(string EntityType, string ChangeType, string? UserId, string? AuthMethod, string? ConnectionId, bool SuppressToast), NotificationBucket> _pending = new();
	private readonly Timer _flushTimer;
	private readonly TimeSpan _flushInterval;
	// One flush at a time. Each one revalidates the audience against the database, so a slow lookup
	// must not let the next tick start a second flush that repeats the query and races the first
	// one's sends out of order (RECEIPTS-1181).
	private readonly SemaphoreSlim _flushGate = new(1, 1);
	private int _disposed;

	public EntityChangeNotifier(IHubContext<EntityHub, IEntityHubClient> hubContext, IEntityHubAudience audience, EntityHubConnections connections, IHttpContextAccessor httpContextAccessor, ILogger<EntityChangeNotifier> logger)
		: this(hubContext, audience, connections, httpContextAccessor, TimeSpan.FromSeconds(1), logger)
	{
	}

	internal EntityChangeNotifier(IHubContext<EntityHub, IEntityHubClient> hubContext, IEntityHubAudience audience, EntityHubConnections connections, IHttpContextAccessor httpContextAccessor, TimeSpan flushInterval, ILogger<EntityChangeNotifier>? logger = null)
	{
		_hubContext = hubContext;
		_audience = audience;
		_connections = connections;
		_httpContextAccessor = httpContextAccessor;
		_logger = logger ?? NullLogger<EntityChangeNotifier>.Instance;
		_flushInterval = flushInterval;
		// Route the timer through TimerFlushAsync so a throw can never fault the callback or
		// surface as an unobserved task exception — the timer must keep firing (RECEIPTS-794).
		_flushTimer = new Timer(static state => _ = ((EntityChangeNotifier)state!).TimerFlushAsync(), this, _flushInterval, _flushInterval);
	}

	public Task NotifyCreated(CommittedEntityType entityType, Guid id)
	{
		Enqueue(entityType, CommittedChangeType.Created, id);
		return Task.CompletedTask;
	}

	public Task NotifyUpdated(CommittedEntityType entityType, Guid id)
	{
		Enqueue(entityType, CommittedChangeType.Updated, id);
		return Task.CompletedTask;
	}

	public Task NotifyDeleted(CommittedEntityType entityType, Guid id)
	{
		Enqueue(entityType, CommittedChangeType.Deleted, id);
		return Task.CompletedTask;
	}

	public Task NotifyBulkChanged(CommittedEntityType entityType, CommittedChangeType changeType, IEnumerable<Guid> ids)
	{
		foreach (Guid id in ids)
		{
			Enqueue(entityType, changeType, id);
		}
		return Task.CompletedTask;
	}

	public Task NotifyAllChanged(CommittedEntityType entityType, CommittedChangeType changeType)
	{
		return NotifyAllChanged(entityType, changeType, suppressToast: false);
	}

	public Task NotifyAllChanged(CommittedEntityType entityType, CommittedChangeType changeType, bool suppressToast)
	{
		Enqueue(entityType, changeType, id: null, suppressToast);
		return Task.CompletedTask;
	}

	private void Enqueue(CommittedEntityType entityType, CommittedChangeType changeType, Guid? id, bool suppressToast = false)
	{
		var origin = CaptureOrigin();
		var key = (EntityChangeNames.Of(entityType), EntityChangeNames.Of(changeType), origin.UserId, origin.AuthMethod, origin.ConnectionId, suppressToast);
		_pending.AddOrUpdate(
			key,
			_ => new NotificationBucket(id),
			(_, bucket) =>
			{
				bucket.Add(id);
				return bucket;
			});
	}

	private NotificationOrigin CaptureOrigin()
	{
		var httpContext = _httpContextAccessor.HttpContext;
		if (httpContext is null)
		{
			return new NotificationOrigin(null, null, null);
		}

		var userId = httpContext.User.FindUserId();
		var authType = httpContext.User.Identity?.AuthenticationType;
		var authMethod = authType == ApiKeyAuthenticationDefaults.AuthenticationScheme
			? "apikey"
			: authType is not null
				? "jwt"
				: null;
		// The header is client-supplied. It is part of the batch key, so an arbitrary value would let
		// any caller open unbounded buckets between flushes. Keep it only when it names an open hub
		// connection of the same user; otherwise the change is attributed to the user alone (RECEIPTS-1192).
		var claimedConnectionId = httpContext.Request.Headers["X-SignalR-Connection-Id"].FirstOrDefault();
		var connectionId = claimedConnectionId is not null && _connections.IsOpenFor(claimedConnectionId, userId)
			? claimedConnectionId
			: null;

		return new NotificationOrigin(userId, authMethod, connectionId);
	}

	internal async Task TimerFlushAsync()
	{
		// A tick that finds a flush still running skips; the running flush or the next tick picks up
		// whatever was enqueued meanwhile.
		if (!await _flushGate.WaitAsync(0))
		{
			return;
		}

		try
		{
			await FlushCoreAsync();
		}
		catch (Exception ex)
		{
			// FlushAsync already handles per-send failures; this is a last-resort guard so an
			// unexpected throw can never fault the timer callback or become an unobserved
			// exception. The timer keeps firing on its interval regardless.
			_logger.LogError(ex, "Unexpected error in entity-change notifier flush timer.");
		}
		finally
		{
			_flushGate.Release();
		}
	}

	/// <summary>Flushes now, after any flush already running.</summary>
	internal async Task FlushAsync()
	{
		await _flushGate.WaitAsync();
		try
		{
			await FlushCoreAsync();
		}
		finally
		{
			_flushGate.Release();
		}
	}

	private async Task FlushCoreAsync()
	{
		// Snapshot and remove all pending buckets atomically per key.
		List<(string EntityType, string ChangeType, string? UserId, string? AuthMethod, string? ConnectionId, bool SuppressToast, int Count)> toSend = [];
		foreach (var key in _pending.Keys)
		{
			if (_pending.TryRemove(key, out NotificationBucket? bucket))
			{
				toSend.Add((key.EntityType, key.ChangeType, key.UserId, key.AuthMethod, key.ConnectionId, key.SuppressToast, bucket.Count));
			}
		}

		if (toSend.Count == 0)
		{
			return;
		}

		// Resolve the recipients once per flush, at send time, so a connection whose session was
		// revoked since it opened is closed and receives nothing (RECEIPTS-1181).
		IReadOnlyList<string> recipients;
		try
		{
			recipients = await _audience.AuthorizedConnectionIdsAsync();
		}
		catch (Exception ex)
		{
			foreach (var item in toSend)
			{
				Requeue(item);
			}

			_logger.LogError(
				ex,
				"Failed to resolve entity hub recipients; re-enqueued {Requeued} batch(es) for retry.",
				toSend.Count);
			return;
		}

		if (recipients.Count == 0)
		{
			// Nobody authorized is listening. Change notifications are live hints, not a backlog.
			return;
		}

		IEntityHubClient audience = _hubContext.Clients.Clients(recipients);
		for (int i = 0; i < toSend.Count; i++)
		{
			var (entityType, changeType, userId, authMethod, connectionId, suppressToast, count) = toSend[i];
			try
			{
				await audience.EntityChanged(
					new EntityChangeNotification(entityType, changeType, null, count, userId, authMethod, connectionId, suppressToast));
			}
			catch (Exception ex)
			{
				// A hub/transport failure mid-flush must not permanently drop notifications we
				// already dequeued. Re-enqueue this bucket and every one not yet sent so the
				// next timer tick (or Dispose) retries them, then log and stop (RECEIPTS-794).
				int requeued = 0;
				for (int j = i; j < toSend.Count; j++)
				{
					Requeue(toSend[j]);
					requeued++;
				}

				_logger.LogError(
					ex,
					"Failed to flush entity-change notifications; re-enqueued {Requeued} batch(es) for retry.",
					requeued);
				return;
			}
		}
	}

	private void Requeue((string EntityType, string ChangeType, string? UserId, string? AuthMethod, string? ConnectionId, bool SuppressToast, int Count) item)
	{
		var key = (item.EntityType, item.ChangeType, item.UserId, item.AuthMethod, item.ConnectionId, item.SuppressToast);
		_pending.AddOrUpdate(
			key,
			_ => new NotificationBucket(item.Count),
			(_, existing) =>
			{
				// A fresh bucket may have accumulated for this key since we dequeued; merge the
				// un-sent count into it so nothing is lost and nothing is double-counted.
				existing.Add(item.Count);
				return existing;
			});
	}

	public void Dispose()
	{
		if (Interlocked.Exchange(ref _disposed, 1) == 0)
		{
			_flushTimer.Dispose();
			// Fire one last flush synchronously to drain pending notifications. FlushAsync
			// swallows and logs its own send failures, so this cannot throw during teardown.
			FlushAsync().GetAwaiter().GetResult();
		}
	}

	private sealed record NotificationOrigin(string? UserId, string? AuthMethod, string? ConnectionId);

	private sealed class NotificationBucket
	{
		private int _count;

		public NotificationBucket(Guid? initialId)
		{
			_ = initialId; // Individual IDs not needed for aggregated notifications
			_count = 1;
		}

		public NotificationBucket(int initialCount)
		{
			_count = initialCount;
		}

		public int Count => Volatile.Read(ref _count);

		public void Add(Guid? id)
		{
			_ = id;
			Interlocked.Increment(ref _count);
		}

		public void Add(int delta) => Interlocked.Add(ref _count, delta);
	}
}
