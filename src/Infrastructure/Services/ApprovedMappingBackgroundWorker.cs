using System.Text.Json;
using Application.Interfaces.Services;
using Application.Models.CommittedChanges;
using Application.Taxonomy;
using Infrastructure.Entities.Taxonomy;
using Infrastructure.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Infrastructure.Services;

// The API host registers this alongside the public activity/undo surface.
// Each pass captures/applies at most 100 purchases. No provider or consent dependency.
public sealed class ApprovedMappingBackgroundWorker(
	IDbContextFactory<ApplicationDbContext> factory, TimeProvider clock,
	IOptions<ClassificationOptions> options, ILogger<ApprovedMappingBackgroundWorker> logger,
	ICommittedChangePublisher publisher) : BackgroundService
{
	// Vary the first source across restarts; subsequent passes rotate deterministically.
	private Guid? mappingCursor = Guid.NewGuid();
	private sealed record Selection(HistoricalGroupKey Group, Guid TargetCategoryId, Guid[] ExcludedItemIds);

	protected override async Task ExecuteAsync(CancellationToken stoppingToken)
	{
		while (!stoppingToken.IsCancellationRequested)
		{
			try
			{
				using var pass = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
				pass.CancelAfter(TimeSpan.FromSeconds(15));
				await RunOnceAsync(pass.Token);
			}
			catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
			catch (Exception exception)
			{
				logger.LogWarning("Approved mapping background pass deferred ({ExceptionType})", exception.GetType().Name);
			}
			if (!await PollingDelay.WaitAsync(clock, TimeSpan.FromSeconds(5), stoppingToken)) { break; }
		}
	}

	public async Task RunOnceAsync(CancellationToken ct = default)
	{
		if (!options.Value.WritesEnabled) { return; }
		await using var db = await factory.CreateDbContextAsync(ct);
		Guid generation = await db.CategoryAssistanceSettings.AsNoTracking().Select(x => x.RestoreGeneration).SingleAsync(ct);
		await RetireStaleSweepsAsync(db, ct);
		var pendingQuery = from sweep in db.Set<HistoricalMappingSweepEntity>().AsNoTracking()
						   join operation in db.HistoricalOperations.AsNoTracking() on sweep.PendingOperationId equals operation.Id
						   where !sweep.Completed && sweep.RestoreGeneration == generation
						   select new { Sweep = sweep, Operation = operation };
		var sources = (from head in db.CategoryMappingHeads.AsNoTracking()
					   join revision in db.CategoryMappingRevisions.AsNoTracking() on head.RevisionId equals revision.Id
					   where revision.CategoryId != null
					   select revision.Id)
			.Union(pendingQuery.Select(x => x.Operation.ApprovedMappingRevisionId!.Value));
		Guid? mappingId = await sources.Where(id => !mappingCursor.HasValue || id.CompareTo(mappingCursor.Value) > 0)
			.OrderBy(id => id).Select(id => (Guid?)id).FirstOrDefaultAsync(ct);
		mappingId ??= await sources.OrderBy(id => id).Select(id => (Guid?)id).FirstOrDefaultAsync(ct);
		if (mappingId == null) { mappingCursor = null; return; }
		// Rotate before any capture/apply: even a failed or timed-out source yields its turn.
		mappingCursor = mappingId;
		var pending = await pendingQuery.Where(x => x.Operation.ApprovedMappingRevisionId == mappingId)
			.OrderBy(x => x.Operation.CapturedAt).ThenBy(x => x.Operation.Id).FirstOrDefaultAsync(ct);
		ApprovedMappingSweepRequest request;
		if (pending != null)
		{
			var operation = pending.Operation;
			HistoricalApplyPhase phase = HistoricalReclassificationPolicy.ApplyPhase(operation.State);
			if (phase == HistoricalApplyPhase.Withdrawn)
			{
				await FinishAsync(pending.Sweep.Id, generation, ct);
				return;
			}
			var selection = JsonSerializer.Deserialize<Selection[]>(operation.SelectionJson)!.Single();
			request = new(pending.Sweep.Id, operation.Actor, operation.TaxonomyRevisionId,
				operation.ApprovedMappingRevisionId!.Value, selection.Group, selection.ExcludedItemIds, pending.Sweep.RestoreGeneration);
			// Apply the frozen page before capturing another; this also resumes a crash after capture.
			if (phase == HistoricalApplyPhase.Open)
			{
				await ApplyAsync(request, operation.Id, ct);
				return;
			}
		}
		else
		{
			var mapping = await db.CategoryMappingRevisions.AsNoTracking().SingleAsync(x => x.Id == mappingId, ct);
			Guid taxonomy = await db.TaxonomyHeads.AsNoTracking().Select(x => x.RevisionId).SingleAsync(ct);
			request = new(Guid.NewGuid(), mapping.Actor, taxonomy, mapping.Id,
				new(mapping.Location, mapping.Description, mapping.ItemCode), [], generation);
		}
		ApprovedMappingSweepPage page;
		try { page = await new HistoricalApprovedMappingSweep(factory, clock).NextAsync(request, ct); }
		catch (TaxonomyException error) when (error.Status == 409)
		{
			// Revocation, taxonomy edits and deferrals retire this scan; the rotating
			// head scan can reconsider current intent without replaying stale authority.
			await FinishAsync(request.SweepId, request.ExpectedRestoreGeneration, ct);
			return;
		}
		if (page.OperationId is Guid id) { await ApplyAsync(request, id, ct); }
	}

	private async Task ApplyAsync(ApprovedMappingSweepRequest request, Guid operationId, CancellationToken ct)
	{
		var progress = await new HistoricalApprovedMappingExecutor(factory, clock, options)
			.ApplyChunkAsync(request.ExpectedRestoreGeneration, request.Actor, operationId, 100, ct);
		if (progress.Applied > 0)
		{
			await publisher.PublishAsync(new(CommittedEntityType.ReceiptItem, CommittedChangeType.Updated, SuppressToast: true));
		}
	}

	/// <summary>
	/// A restore gives the deployment a new generation, and a sweep from an older one can never continue: every step
	/// requires the current generation. Close them so no checkpoint stays open forever. One statement reads the current
	/// generation and closes in the same snapshot, so a sweep a concurrent restore's new generation started is never closed.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="FinishAsync"/>, this deliberately takes neither the write gate nor
	/// <see cref="HistoricalRestoreGeneration.RequireCurrentAsync"/>. Those fence a sweep that may still advance; this only
	/// closes sweeps that never can. A sweep's generation is fixed when it is created, and settings is a single row whose
	/// generation a restore changes inside its own transaction, holding that row FOR UPDATE until commit
	/// (<see cref="CategoryAssistanceRestoreFence"/>). So this statement sees either the old generation or the new one,
	/// never a half-finished restore, and every sweep it closes would fail the generation check on its next step anyway.
	/// </remarks>
	internal static Task<int> RetireStaleSweepsAsync(ApplicationDbContext db, CancellationToken ct) =>
		db.Set<HistoricalMappingSweepEntity>()
			.Where(sweep => !sweep.Completed && !db.CategoryAssistanceSettings.Any(x => x.RestoreGeneration == sweep.RestoreGeneration))
			.ExecuteUpdateAsync(x => x.SetProperty(sweep => sweep.Completed, true), ct);

	private async Task FinishAsync(Guid sweepId, Guid generation, CancellationToken ct)
	{
		await using var db = await factory.CreateDbContextAsync(ct);
		await using var tx = await db.Database.BeginTransactionAsync(ct);
		await NormalizationWriteGuard.AcquireWriteGateAsync(db, ct);
		await HistoricalRestoreGeneration.RequireCurrentAsync(db, generation, ct);
		var sweep = await db.Set<HistoricalMappingSweepEntity>().SingleOrDefaultAsync(x => x.Id == sweepId, ct);
		if (sweep != null) { sweep.Completed = true; await db.SaveChangesAsync(ct); }
		await tx.CommitAsync(ct);
	}
}
