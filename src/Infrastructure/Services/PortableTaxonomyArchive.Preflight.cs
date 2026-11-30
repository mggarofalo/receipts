using Application.Taxonomy;
using Infrastructure.Entities.Taxonomy;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

internal static partial class PortableTaxonomyArchive
{
	// Caller must hold the restore coordination lock and taxonomy head lock until commit.
	// This method is read-only: no archived row is attached to the destination context.
	internal static async Task PreflightDestinationAsync(ApplicationDbContext db, State incoming, CancellationToken ct)
				=> await PreflightDestinationCoreAsync(db, incoming, ct, candidate: false);

	// The v14 importer validates automatic history and saved review decisions together.
	internal static Task PreflightCandidateDestinationAsync(ApplicationDbContext db, State incoming, CancellationToken ct)
			=> PreflightDestinationCoreAsync(db, incoming, ct, candidate: true);

	private static async Task PreflightDestinationCoreAsync(ApplicationDbContext db, State incoming, CancellationToken ct, bool candidate)
	{
		var existing = new State(await db.TaxonomyIdentities.AsNoTracking().ToListAsync(ct),
			await db.TaxonomyHeads.AsNoTracking().ToListAsync(ct), await db.TaxonomyRevisions.AsNoTracking().ToListAsync(ct),
			await db.TaxonomyNodes.AsNoTracking().ToListAsync(ct), await db.TaxonomyOperations.AsNoTracking().ToListAsync(ct),
			await db.Classifications.AsNoTracking().ToListAsync(ct), await db.CurrentClassifications.AsNoTracking().ToListAsync(ct),
			await db.ClassificationOperations.AsNoTracking().ToListAsync(ct), await db.LegacyMigrations.AsNoTracking().ToListAsync(ct),
			await db.LegacyMigrationCrosswalks.AsNoTracking().ToListAsync(ct), await db.LegacyMigrationItems.AsNoTracking().ToListAsync(ct))
		{
			IncludesReviewPreferences = candidate,
			ReviewPreferences = candidate ? await db.CategoryAssistanceReviewPreferences.AsNoTracking().ToListAsync(ct) : [],
			ReviewOperations = candidate ? await db.CategoryAssistanceReviewOperations.AsNoTracking().ToListAsync(ct) : [],
			IncludesReviewDispositions = candidate,
			ReviewDispositions = candidate ? await db.HistoricalGroupDispositions.AsNoTracking().ToListAsync(ct) : [],
			ReviewDispositionOperations = candidate ? await db.HistoricalDispositionOperations.AsNoTracking().ToListAsync(ct) : [],
			IncludesHistorical = true,
			// Destination Jev activity is local and never archived, so it takes no part in restore validation.
			HistoricalOperations = await PortableHistoricalOperations(db).AsNoTracking().ToListAsync(ct),
			HistoricalItems = await PortableHistoricalItems(db).AsNoTracking().ToListAsync(ct),
			IncludesMappings = true,
			MappingRevisions = await db.CategoryMappingRevisions.AsNoTracking().ToListAsync(ct),
			MappingHeads = await db.CategoryMappingHeads.AsNoTracking().ToListAsync(ct)
		};
		ValidateDestination(existing, incoming, candidate);
		if (candidate && incoming.IncludesReviewPreferences)
		{
			var ids = incoming.ReviewPreferences.Select(x => x.AttemptId).Distinct().ToArray();
			var attempts = await db.CategoryAssistanceAttempts.AsNoTracking().Where(x => ids.Contains(x.Id)).ToDictionaryAsync(x => x.Id, ct);
			foreach (var row in incoming.ReviewPreferences)
			{
				if (attempts.TryGetValue(row.AttemptId, out var attempt))
				{
					Require(attempt.Location == row.Location && attempt.Description == row.Description && attempt.ItemCodeKey == row.ItemCodeKey,
						"Review preference source conflicts with destination attempt.");
				}
			}
		}
		await PreflightSourceRevisionsAsync(db, incoming, ct);
	}

	internal static void ValidateDestination(State existing, State incoming) => ValidateDestination(existing, incoming, candidate: false);

	internal static void ValidateCandidateDestination(State existing, State incoming) => ValidateDestination(existing, incoming, candidate: true);

	private static void ValidateDestination(State existing, State incoming, bool candidate)
	{
		if (candidate)
		{
			ValidateCandidate(existing); ValidateCandidate(incoming);
			ValidateReviewDispositionDestination(existing, incoming);
			ValidateReviewPreferenceDestination(existing, incoming);
			// Compare deterministic post-restore state to permit exact snapshot replay.
			AbandonPendingAutomatic(existing);
			AbandonPendingAutomatic(incoming);
		}
		else
		{
			// The source format constrains incoming evidence; the destination may
			// retain valid automatic history written by the current application.
			ValidateCandidate(existing); Validate(incoming);
			AbandonPendingAutomatic(existing);
		}
		ValidateMappingDestination(existing, incoming);
		ValidateHistoricalCandidateDestination(existing, incoming);
		// A destination is a strict prefix of the archive, including all immutable rows.
		// Reject stale backups even when their head happens to share a revision ID.
		Require(existing.Revisions.Count <= incoming.Revisions.Count, "Restore would rewind taxonomy head.");
		Prefix(existing.Identities, incoming.Identities);
		Prefix(existing.Revisions, incoming.Revisions);
		Prefix(existing.Nodes, incoming.Nodes);
		Prefix(existing.Operations, incoming.Operations);
		Prefix(existing.Assignments, incoming.Assignments);
		Prefix(existing.ClassificationOperations, incoming.ClassificationOperations);
		Prefix(existing.Migrations, incoming.Migrations);
		Prefix(existing.Crosswalks, incoming.Crosswalks);
		Prefix(existing.MigrationItems, incoming.MigrationItems);
		foreach (var revision in existing.Revisions)
		{
			var stored = existing.Nodes.Where(n => n.RevisionId == revision.Id).Select(ArchiveKey).ToHashSet(StringComparer.Ordinal);
			var restored = incoming.Nodes.Where(n => n.RevisionId == revision.Id).Select(ArchiveKey).ToHashSet(StringComparer.Ordinal);
			Require(stored.SetEquals(restored), "Existing sealed revision has a different complete snapshot.");
		}
		// Existing per-item history must also be a prefix. The archive's rebuilt projection
		// can advance it, but no later destination assignment may be overwritten by old labels.
		// Both states passed validation, so each current row names exactly one existing assignment.
		var existingAssignments = existing.Assignments.ToDictionary(a => a.Id);
		var latestIncoming = incoming.Assignments.GroupBy(a => a.ReceiptItemId).ToDictionary(g => g.Key, g => g.Max(a => a.Sequence));
		foreach (var current in existing.Current)
		{
			var old = existingAssignments[current.AssignmentId];
			Require(latestIncoming.TryGetValue(current.ReceiptItemId, out long latest) && latest >= old.Sequence,
				"Restore would overwrite a later classification.");
		}
	}

	private static void AbandonPendingAutomatic(State state)
	{
		foreach (var operation in state.HistoricalOperations.Where(h =>
			h.Kind == HistoricalOperationKind.ApprovedMappingV1 &&
			HistoricalReclassificationPolicy.IsApplyOpen(h.State)))
		{ operation.State = HistoricalReclassificationPolicy.Cancel(operation.State); }
	}

	// Only after destination preflight, under the restore write gate and transaction. Restructures are deployment-local and
	// never archived, so only the destination holds them.
	internal static async Task AbandonDestinationOperationsAsync(ApplicationDbContext db, CancellationToken ct)
	{
		await RestructureAbandonment.FenceForRestoreAsync(db, ct);
		var operations = await db.HistoricalOperations.Where(h =>
			h.Kind == HistoricalOperationKind.ApprovedMappingV1 &&
			(h.State == HistoricalOperationState.Preview || h.State == HistoricalOperationState.Applying)).ToListAsync(ct);
		foreach (var operation in operations) { operation.State = HistoricalReclassificationPolicy.Cancel(operation.State); }
	}

	private static void Prefix<T>(IEnumerable<T> existing, IEnumerable<T> incoming)
	{
		var index = incoming.ToDictionary(ArchiveKey, StringComparer.Ordinal);
		foreach (var row in existing)
		{
			Require(index.TryGetValue(ArchiveKey(row), out var archived) && Equal(row, archived),
				"Restore conflicts with immutable destination history.");
		}
	}
}
