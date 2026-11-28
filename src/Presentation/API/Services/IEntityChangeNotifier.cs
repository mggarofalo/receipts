using Application.Models.CommittedChanges;

namespace API.Services;

public interface IEntityChangeNotifier
{
	Task NotifyCreated(CommittedEntityType entityType, Guid id);
	Task NotifyUpdated(CommittedEntityType entityType, Guid id);
	Task NotifyDeleted(CommittedEntityType entityType, Guid id);
	Task NotifyBulkChanged(CommittedEntityType entityType, CommittedChangeType changeType, IEnumerable<Guid> ids);
	Task NotifyAllChanged(CommittedEntityType entityType, CommittedChangeType changeType);
	Task NotifyAllChanged(CommittedEntityType entityType, CommittedChangeType changeType, bool suppressToast);
}
