using Application.Taxonomy;
using Application.Taxonomy.Restructure;
using Infrastructure.Entities.Taxonomy;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

/// <summary>
/// Ends restructures that would otherwise refuse category edits forever. The database refuses new taxonomy revisions
/// while a restructure is in Preview, Applying or Undoing (AddCategoryRestructure), and only an administrator's requests
/// move it on. Every caller holds the write gate, which every restructure state change also takes.
/// </summary>
internal static class RestructureAbandonment
{
	/// <summary>Cancels any apply nobody has advanced for <see cref="RestructureLease.IdleLimit"/>. Returns how many it cancelled.</summary>
	internal static async Task<int> CancelIdleAsync(ApplicationDbContext db, DateTimeOffset now, CancellationToken ct)
	{
		var running = await Applies(db).Select(x => new { x.Id, x.State, x.CapturedAt }).ToListAsync(ct);
		int cancelled = 0;
		foreach (var operation in running)
		{
			// Progress is the capture, then each purchase the apply moved. A chunk whose purchases all conflicted moves none.
			DateTimeOffset? moved = await (from item in db.HistoricalOperationItems.AsNoTracking()
										   where item.OperationId == operation.Id && item.AppliedAssignmentId != null
										   join assignment in db.Classifications.AsNoTracking() on item.AppliedAssignmentId equals assignment.Id
										   select (DateTimeOffset?)assignment.RecordedAt).MaxAsync(ct);
			DateTimeOffset lastProgress = moved is DateTimeOffset at && at > operation.CapturedAt ? at : operation.CapturedAt;
			if (!RestructureLease.IsAbandoned(operation.State, lastProgress, now)) { continue; }
			HistoricalOperationState next = HistoricalReclassificationPolicy.Cancel(operation.State);
			cancelled += await Applies(db).Where(x => x.Id == operation.Id).ExecuteUpdateAsync(x => x.SetProperty(o => o.State, next), ct);
		}
		return cancelled;
	}

	/// <summary>
	/// Restore replaces the purchases and categories a restructure captured, so an unfinished apply is cancelled, like an
	/// approved-mapping apply. An unfinished undo is refused instead: its categories are already back, and the restore's
	/// own revisions could not be written until it finishes.
	/// </summary>
	internal static async Task FenceForRestoreAsync(ApplicationDbContext db, CancellationToken ct)
	{
		if (await db.HistoricalOperations.AnyAsync(x => x.Kind == HistoricalOperationKind.RestructureV1
				&& x.State == HistoricalOperationState.Undoing, ct))
		{ throw new InvalidOperationException("A category restructure is still being undone. Finish undoing it before restoring."); }
		foreach (HistoricalOperationEntity operation in await Applies(db).ToListAsync(ct))
		{ operation.State = HistoricalReclassificationPolicy.Cancel(operation.State); }
	}

	private static IQueryable<HistoricalOperationEntity> Applies(ApplicationDbContext db) =>
		db.HistoricalOperations.Where(x => x.Kind == HistoricalOperationKind.RestructureV1
			&& (x.State == HistoricalOperationState.Preview || x.State == HistoricalOperationState.Applying));
}
