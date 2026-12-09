using Application.Normalization;
using Domain.NormalizedDescriptions;
using Infrastructure.Entities.Core;
using Infrastructure.Services;
using Infrastructure.Utilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Infrastructure;

public partial class ApplicationDbContext
{
	internal bool RestoringNormalizationEvidence { get; set; }
	internal HashSet<Guid> RestoredReviewEvidence { get; } = [];
	private readonly Dictionary<Guid, (Guid MappingId, Guid MappingRevision, Guid AssignmentId)> approvedCatalogAssignments = [];
	// A scope-reviewed historical operation may intentionally cross a mixed intermediate chunk.
	// Only its guarded member writer can register this exact assignment; ordinary entry cannot.
	internal void RecordApprovedCatalogAssignment(ReceiptItemEntity item, NormalizationSourceMappingEntity mapping)
		=> approvedCatalogAssignments[item.Id] = (mapping.Id, mapping.Revision, item.NormalizationAssignmentId!.Value);
	internal string? ReceiptWriteActor => _currentUserAccessor?.UserId;
	public DbSet<ReceiptWriteRequestEntity> ReceiptWriteRequests { get; set; } = null!;
	public DbSet<NormalizationReviewWorkEntity> NormalizationReviewWork { get; set; } = null!;

	// Called only by explicitly approved legacy review use cases after their source/target guards.
	internal async Task RecordReviewedAssignmentsAsync(IReadOnlyCollection<ReceiptItemEntity> items, string actor, CancellationToken ct)
	{
		DateTimeOffset now = _timeProvider.GetUtcNow();
		if (!await Users.AnyAsync(user => user.Id == actor && !(user.LockoutEnabled && user.LockoutEnd > now), ct))
		{ throw new NormalizationCatalogException(403, "review_actor_required", "An enabled signed-in user is required to confirm a normalization choice."); }
		Guid[] parentIds = items.Select(item => item.ReceiptId).Distinct().ToArray();
		var parents = await Receipts.IgnoreAutoIncludes().Where(parent => parentIds.Contains(parent.Id)).ToDictionaryAsync(parent => parent.Id, ct);
		foreach (var item in items)
		{
			if (item.DeletedAt is not null || !parents.TryGetValue(item.ReceiptId, out var parent))
			{ throw ReviewConflict("normalization_item_changed", "A selected purchase is no longer available."); }
			string hash = NormalizationCatalogPolicy.Hash(new(parent.Location, item.Description, item.ReceiptItemCode));
			Guid target = item.NormalizedDescriptionId ?? throw new InvalidOperationException("A reviewed assignment needs a product.");
			Guid assignment = Guid.NewGuid();
			item.NormalizationOrigin = NormalizationOrigin.Reviewed;
			item.NormalizationMappingId = null;
			item.NormalizationAssignmentId = assignment;
			item.NormalizationSourceHash = hash;
			item.RecordReview(new NormalizationReview.Verified(target, new ReviewEvidence(assignment, hash, actor, now, mappingRevision: null)));
		}
	}

	private bool HasNormalizationWrites() => ChangeTracker.Entries().Any(entry =>
		entry.Entity is ReceiptItemEntity item && (entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted || item.NormalizationIntent is not null)
		|| entry.Entity is ReceiptEntity && (entry.State is EntityState.Added or EntityState.Deleted
			|| entry.State == EntityState.Modified && (entry.Property(nameof(ReceiptEntity.Location)).IsModified || entry.Property(nameof(ReceiptEntity.DeletedAt)).IsModified))
		|| entry.Entity is NormalizationSourceMappingEntity && entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted
		|| entry.Entity is NormalizedDescriptionEntity && (entry.State is EntityState.Added or EntityState.Deleted
			|| entry.State == EntityState.Modified && entry.Property(nameof(NormalizedDescriptionEntity.Status)).IsModified));

	private async Task PrepareReceiptNormalizationAsync(CancellationToken ct)
	{
		// All application writers share this short local transaction. Never perform retrieval or inference here.
		Guid[] changedParents = ChangeTracker.Entries<ReceiptEntity>().Where(entry => entry.State == EntityState.Modified
			&& (entry.Property(value => value.Location).IsModified || entry.Property(value => value.DeletedAt).IsModified))
			.Select(entry => entry.Entity.Id).ToArray();
		if (changedParents.Length > 0)
		{
			await ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes().Where(item => changedParents.Contains(item.ReceiptId)).LoadAsync(ct).ConfigureAwait(false);
		}
		Guid[] withdrawnMappings = ChangeTracker.Entries<NormalizationSourceMappingEntity>()
			.Where(entry => entry.State == EntityState.Modified || entry.State == EntityState.Deleted).Select(entry => entry.Entity.Id).ToArray();
		Guid[] changedTargets = ChangeTracker.Entries<NormalizedDescriptionEntity>().Where(entry => entry.State == EntityState.Deleted
			|| entry.State == EntityState.Modified && entry.Property(value => value.Status).IsModified).Select(entry => entry.Entity.Id).ToArray();
		if (withdrawnMappings.Length > 0 || changedTargets.Length > 0)
		{
			await ReceiptItems.IgnoreQueryFilters().IgnoreAutoIncludes().Where(item =>
				(item.NormalizationMappingId != null && withdrawnMappings.Contains(item.NormalizationMappingId.Value))
				|| (item.NormalizedDescriptionId != null && changedTargets.Contains(item.NormalizedDescriptionId.Value))).LoadAsync(ct).ConfigureAwait(false);
		}
		EntityEntry<ReceiptItemEntity>[] entries = ChangeTracker.Entries<ReceiptItemEntity>().Where(entry =>
			entry.State is EntityState.Added or EntityState.Modified || entry.Entity.NormalizationIntent is not null || changedParents.Contains(entry.Entity.ReceiptId)
			|| entry.Entity.NormalizationMappingId is Guid mappingId && withdrawnMappings.Contains(mappingId)
			|| entry.Entity.NormalizedDescriptionId is Guid targetId && changedTargets.Contains(targetId)).ToArray();
		if (entries.Length == 0) { return; }
		Guid[] parentIds = entries.Select(entry => entry.Entity.ReceiptId).Distinct().ToArray();
		var parents = await Receipts.IgnoreQueryFilters().IgnoreAutoIncludes().AsNoTracking().Where(parent => parentIds.Contains(parent.Id))
			.Select(parent => new { parent.Id, parent.Location, parent.DeletedAt }).ToDictionaryAsync(parent => parent.Id, ct).ConfigureAwait(false);
		foreach (var entry in ChangeTracker.Entries<ReceiptEntity>().Where(entry => parentIds.Contains(entry.Entity.Id)))
		{
			parents[entry.Entity.Id] = new { entry.Entity.Id, entry.Entity.Location, entry.Entity.DeletedAt };
		}
		var sources = entries.Where(entry => parents.ContainsKey(entry.Entity.ReceiptId)).ToDictionary(entry => entry.Entity.Id,
			entry => NormalizationCatalogPolicy.Normalize(new NormalizationSourceKey(parents[entry.Entity.ReceiptId].Location, entry.Entity.Description, entry.Entity.ReceiptItemCode)));
		var hashes = sources.ToDictionary(pair => pair.Key, pair => NormalizationCatalogPolicy.Hash(pair.Value));
		string[] sourceHashes = hashes.Values.Distinct().ToArray();
		HashSet<string> sourceHashSet = sourceHashes.ToHashSet(StringComparer.Ordinal);
		var mappings = await NormalizationSourceMappings.Where(mapping => sourceHashes.Contains(mapping.SourceHash) && mapping.State == "active")
			.ToDictionaryAsync(mapping => mapping.SourceHash, ct).ConfigureAwait(false);
		foreach (var entry in ChangeTracker.Entries<NormalizationSourceMappingEntity>())
		{
			if (entry.Entity.State == "active" && sourceHashSet.Contains(entry.Entity.SourceHash)) { mappings[entry.Entity.SourceHash] = entry.Entity; }
			else { mappings.Remove(entry.Entity.SourceHash); }
		}
		Guid[] targetIds = entries.Select(entry => entry.Entity.NormalizationIntent?.TargetId ?? entry.Entity.NormalizedDescriptionId)
			.Concat(mappings.Values.Select(mapping => mapping.TargetId)).Where(id => id.HasValue).Select(id => id!.Value).Distinct().Order().ToArray();
		await NormalizationWriteGuard.LockTargetsAsync(this, targetIds, ct).ConfigureAwait(false);
		var targets = await NormalizedDescriptions.IgnoreAutoIncludes().Where(target => targetIds.Contains(target.Id)).ToDictionaryAsync(target => target.Id, ct).ConfigureAwait(false);
		foreach (var entry in ChangeTracker.Entries<NormalizedDescriptionEntity>())
		{
			if (entry.State != EntityState.Deleted) { targets[entry.Entity.Id] = entry.Entity; }
			else { targets.Remove(entry.Entity.Id); }
		}
		bool actorChecked = false;
		// Repeated explicit new-product choices within this save share the identity created here.
		// This cache never admits a pre-existing catalog collision as a reviewed choice.
		Dictionary<string, Guid> createdTargets = new(StringComparer.OrdinalIgnoreCase);
		Dictionary<string, bool> sourceAmbiguity = new(StringComparer.Ordinal);
		HashSet<string> stagedDivergentSources = entries.Where(entry => hashes.ContainsKey(entry.Entity.Id)
			&& mappings.TryGetValue(hashes[entry.Entity.Id], out var remembered)
			&& (entry.Entity.NormalizationIntent?.Kind == ReceiptNormalizationIntentKind.ConfirmNew
				|| entry.Entity.NormalizationIntent is { Kind: ReceiptNormalizationIntentKind.ConfirmExisting } choice && choice.TargetId != remembered.TargetId))
			.Select(entry => hashes[entry.Entity.Id]).ToHashSet(StringComparer.Ordinal);
		foreach (var entry in entries)
		{
			ReceiptItemEntity item = entry.Entity;
			if (!hashes.TryGetValue(item.Id, out string? hash)) { continue; }
			bool sourceChanged = item.NormalizationSourceHash != hash;
			item.NormalizationSourceHash = hash;
			if (RestoringNormalizationEvidence)
			{
				if (!RestoredReviewEvidence.Contains(item.Id))
				{
					item.RequireReview(item.NormalizedDescriptionId.HasValue ? NormalizationReviewReason.LegacyUnknown : NormalizationReviewReason.UnknownSource);
				}
				continue;
			}
			ReceiptNormalizationIntent? intent = item.NormalizationIntent;
			if (intent is not null)
			{
				ReceiptNormalizationPolicy.Validate(intent, hash);
				if (entry.State != EntityState.Added && intent.ExpectedItemRevision != item.NormalizationRevision)
				{
					throw ReviewConflict("normalization_item_changed", "This purchase changed. Reload it before confirming a normalization choice.");
				}
				if (intent.Kind is ReceiptNormalizationIntentKind.ConfirmExisting or ReceiptNormalizationIntentKind.ConfirmNew or ReceiptNormalizationIntentKind.Exclude)
				{
					if (!actorChecked)
					{
						string? actor = _currentUserAccessor?.UserId;
						DateTimeOffset now = _timeProvider.GetUtcNow();
						if (actor is null || !await Users.AnyAsync(user => user.Id == actor && !(user.LockoutEnabled && user.LockoutEnd > now), ct).ConfigureAwait(false))
						{ throw new NormalizationCatalogException(403, "review_actor_required", "An enabled signed-in user is required to confirm a normalization choice."); }
						actorChecked = true;
					}
				}
			}
			bool unavailable = item.DeletedAt is not null || parents[item.ReceiptId].DeletedAt is not null;
			NormalizationSourceMappingEntity? mapping = mappings.GetValueOrDefault(hash);
			bool mappingValid = mapping is not null && (mapping.Exclude || (mapping.TargetId is Guid mappedTarget
				&& targets.TryGetValue(mappedTarget, out var mappedIdentity) && mappedIdentity.Status == NormalizedDescriptionStatus.Active));
			bool scopedApproval = intent is null && mapping is not null
				&& approvedCatalogAssignments.TryGetValue(item.Id, out var approved)
				&& approved.MappingId == mapping.Id && approved.MappingRevision == mapping.Revision
				&& approved.AssignmentId == item.NormalizationAssignmentId && item.NormalizationMappingId == mapping.Id
				&& item.NormalizedDescriptionId == mapping.TargetId && hash == mapping.SourceHash;
			if (mappingValid && !scopedApproval)
			{
				if (!sourceAmbiguity.TryGetValue(hash, out bool ambiguous))
				{
					ambiguous = stagedDivergentSources.Contains(hash) || await NormalizationCatalogService.SourceItems(this, sources[item.Id])
						.Where(value => value.NormalizedDescriptionId != null).Select(value => value.NormalizedDescriptionId).Distinct().Take(2).CountAsync(ct) > 1;
					sourceAmbiguity.Add(hash, ambiguous);
				}
				mappingValid = !ambiguous;
			}
			if (intent?.ExpectedMappingRevision is Guid expectedMapping && (!mappingValid || mapping!.Revision != expectedMapping))
			{ throw ReviewConflict("normalization_mapping_changed", "The remembered source decision changed. Refresh or explicitly defer review."); }
			bool targetActive = item.NormalizedDescriptionId is Guid currentTarget && targets.TryGetValue(currentTarget, out var currentIdentity)
				&& currentIdentity.Status == NormalizedDescriptionStatus.Active;
			NormalizationReview stored = item.NormalizationReview;
			ReviewEvidence? storedDecision = stored.Decision;
			bool independentReview = storedDecision?.IsIndependent == true;
			bool evidenceCurrent = ReceiptNormalizationPolicy.EvidenceIsCurrent(new(
				!sourceChanged && storedDecision?.SourceHash == hash,
				storedDecision is not null && storedDecision.DecisionId == item.NormalizationAssignmentId,
				stored.ConfirmedTargetId == item.NormalizedDescriptionId, targetActive, independentReview,
				mappingValid && item.NormalizationMappingId == mapping!.Id && storedDecision?.MappingRevision == mapping.Revision,
				stored.State));
			// Guarded trash changes availability, not an unchanged independent user decision.
			// Reuse-dependent proof remains conservative; invalidated proof is never revived here.
			if (intent is null && evidenceCurrent && (!unavailable || independentReview)) { continue; }
			if (unavailable)
			{
				item.RequireReview(NormalizationReviewReason.Unavailable);
				continue;
			}
			// Price/quantity/date writes do not manufacture verification from a legacy link or origin string.
			if (intent is null && !sourceChanged && entry.State != EntityState.Added && item.NormalizationReviewState == NormalizationReviewState.NeedsReview
				&& !entry.Property(value => value.NormalizationAssignmentId).IsModified) { continue; }
			Guid? targetId = null;
			if (intent?.Kind == ReceiptNormalizationIntentKind.ConfirmExisting)
			{
				if (!targets.TryGetValue(intent.TargetId!.Value, out var target) || target.Status != NormalizedDescriptionStatus.Active || target.NormalizationRevision != intent.ExpectedTargetRevision)
				{ throw ReviewConflict("normalization_target_changed", "The selected product changed or is not active. Refresh the choice or explicitly defer review."); }
				targetId = target.Id;
			}
			else if (intent?.Kind == ReceiptNormalizationIntentKind.ConfirmNew
				&& createdTargets.TryGetValue(intent.NewName!.Trim(), out Guid createdTarget))
			{
				targetId = createdTarget;
			}
			else if (intent?.Kind == ReceiptNormalizationIntentKind.ConfirmNew)
			{
				string name = intent.NewName!.Trim();
				string lower = name.ToLowerInvariant();
				NormalizedDescriptionEntity? collision = targets.Values.FirstOrDefault(target => target.CanonicalName.Equals(name, StringComparison.OrdinalIgnoreCase)
					|| string.Equals(target.DisplayLabel, name, StringComparison.OrdinalIgnoreCase))
					?? await NormalizedDescriptions.IgnoreAutoIncludes().FirstOrDefaultAsync(target => target.CanonicalName.ToLower() == lower || (target.DisplayLabel != null && target.DisplayLabel.ToLower() == lower), ct).ConfigureAwait(false);
				if (collision is not null)
				{
					throw new NormalizationCatalogException(409, "normalization_name_exists", "A catalog identity already uses that name. Review the existing identity instead of creating a duplicate.",
						new Dictionary<string, object?> { ["normalizedDescriptionId"] = collision.Id, ["normalizedDescriptionStatus"] = collision.Status.ToString() });
				}
				NormalizedDescriptionEntity created = new() { Id = Guid.NewGuid(), CanonicalName = name, Status = NormalizedDescriptionStatus.Active, CreatedAt = _timeProvider.GetUtcNow() };
				NormalizedDescriptions.Add(created);
				targets.Add(created.Id, created);
				createdTargets.Add(name, created.Id);
				targetId = created.Id;
			}
			if (intent?.RememberSource == true)
			{
				bool exclude = intent.Kind == ReceiptNormalizationIntentKind.Exclude;
				if (mapping is not null && (mapping.TargetId != targetId || mapping.Exclude != exclude))
				{ throw ReviewConflict("normalization_mapping_conflict", "This source already has a different remembered decision. Use the scoped correction preview; this receipt cannot change history."); }
				NormalizationSourceKey key = sources[item.Id];
				bool stagedConflict = entries.Any(other => other.Entity.Id != item.Id && hashes.GetValueOrDefault(other.Entity.Id) == hash
					&& other.Entity.NormalizationIntent is { } otherIntent
					&& (otherIntent.Kind == ReceiptNormalizationIntentKind.ConfirmExisting && (exclude || otherIntent.TargetId != targetId)
						|| otherIntent.Kind == ReceiptNormalizationIntentKind.Exclude && !exclude
						|| otherIntent.Kind == ReceiptNormalizationIntentKind.ConfirmNew && (exclude || !string.Equals(otherIntent.NewName?.Trim(), targets.GetValueOrDefault(targetId ?? Guid.Empty)?.CanonicalName, StringComparison.OrdinalIgnoreCase))));
				if (stagedConflict) { throw ReviewConflict("normalization_source_ambiguous", "These draft rows assign different products to the same source. Confirm each purchase without remembering an unconditional mapping."); }
				bool mixed = await NormalizationCatalogService.SourceItems(this, key).AnyAsync(other => other.Id != item.Id && other.NormalizedDescriptionId != null
					&& other.NormalizedDescriptionId != targetId, ct).ConfigureAwait(false);
				if (mixed) { throw ReviewConflict("normalization_source_ambiguous", "This exact source has different recorded identities. Confirm this purchase only, or review the source history before remembering it."); }
				if (mapping is null)
				{
					mapping = new()
					{
						Id = Guid.NewGuid(),
						SourceHash = hash,
						Location = key.Location,
						Description = key.Description,
						ItemCode = key.ItemCode,
						TargetId = targetId,
						Exclude = exclude,
						ExclusionReason = exclude ? ExclusionReasonFor(intent, null) : intent.Reason,
						ApprovedBy = _currentUserAccessor!.UserId!,
						ApprovedAt = _timeProvider.GetUtcNow()
					};
					NormalizationSourceMappings.Add(mapping);
					mappings.Add(hash, mapping);
				}
			}
			ReceiptNormalizationDecision decision = ReceiptNormalizationPolicy.Decide(intent?.Kind, mappingValid, mapping?.Exclude == true);
			if (decision.State == NormalizationReviewState.NeedsReview)
			{
				item.RequireReview(item.NormalizedDescriptionId.HasValue && !sourceChanged && intent is null ? NormalizationReviewReason.LegacyUnknown : decision.Reason);
				continue;
			}
			bool explicitChoice = intent?.Kind is ReceiptNormalizationIntentKind.ConfirmExisting or ReceiptNormalizationIntentKind.ConfirmNew or ReceiptNormalizationIntentKind.Exclude;
			bool excluded = decision.State == NormalizationReviewState.Excluded;
			item.NormalizedDescriptionId = explicitChoice ? targetId : mapping!.TargetId;
			item.NormalizationOrigin = explicitChoice ? excluded ? NormalizationOrigin.PurchaseExcluded : NormalizationOrigin.Reviewed
				: mapping!.Exclude ? NormalizationOrigin.Excluded : NormalizationOrigin.Mapped;
			item.NormalizationMappingId = explicitChoice ? null : mapping!.Id;
			Guid assignment = explicitChoice ? Guid.NewGuid() : item.NormalizationAssignmentId ?? Guid.NewGuid();
			item.NormalizationAssignmentId = assignment;
			// The evidence names its authority (a purchase decision has no mapping revision), which fixes the stored reason.
			ReviewEvidence evidence = new(assignment, hash, explicitChoice ? _currentUserAccessor!.UserId! : mapping!.ApprovedBy,
				_timeProvider.GetUtcNow(), explicitChoice ? null : mapping!.Revision);
			NormalizationReview review = excluded
				? new NormalizationReview.Excluded(ExclusionReasonFor(intent, mapping), evidence)
				: new NormalizationReview.Verified(item.NormalizedDescriptionId ?? throw new InvalidOperationException("A verified purchase needs a product."), evidence);
			if (review.Reason != decision.Reason)
			{ throw new InvalidOperationException($"Review authority {review.Reason} disagrees with the policy decision {decision.Reason}."); }
			item.RecordReview(review);
		}
		foreach (var entry in entries.Where(entry => entry.State == EntityState.Modified))
		{
			WriteWholeReview(entry);
		}
		if (Database.IsNpgsql())
		{
			await PrepareReviewEvidenceAsync([.. entries.Select(entry => entry.Entity.Id)], ct).ConfigureAwait(false);
		}
	}

	private static readonly string[] ReviewColumns =
	[
		nameof(ReceiptItemEntity.NormalizationReviewState), nameof(ReceiptItemEntity.NormalizationReviewReason),
		nameof(ReceiptItemEntity.NormalizationExclusionReason), nameof(ReceiptItemEntity.NormalizationReviewDecisionId),
		nameof(ReceiptItemEntity.ReviewedTargetId), nameof(ReceiptItemEntity.ReviewedSourceHash), nameof(ReceiptItemEntity.ReviewedBy),
		nameof(ReceiptItemEntity.ReviewedAt), nameof(ReceiptItemEntity.ReviewMappingRevision),
	];

	/// <summary>
	/// When any review column changed, writes all nine, as <see cref="ReceiptItemEntity.RecordReview"/> set them. EF
	/// otherwise skips a column whose value matches the loaded one, and a SQL trigger earlier in the same save (a
	/// redirected mapping, say) may have downgraded the row; a partial write would then leave NeedsReview beside the new
	/// evidence, which CK_ReceiptItems_ReviewEvidence rejects.
	/// </summary>
	private static void WriteWholeReview(EntityEntry<ReceiptItemEntity> entry)
	{
		entry.DetectChanges();
		if (!ReviewColumns.Any(column => entry.Property(column).IsModified)) { return; }
		foreach (string column in ReviewColumns) { entry.Property(column).IsModified = true; }
	}

	/// <summary>
	/// Marks exactly these locally validated items for the downgrade-only SQL guards
	/// (<c>matching.review_item_prepared</c>), so their review evidence survives this transaction's writes.
	/// The ids replace the session temp table's contents, where each guard call is one primary-key probe
	/// (RECEIPTS-1112); the transaction-local flag switches the lookup on, expires on commit or rollback,
	/// and is cleared after each save, so ids left from an earlier save are never trusted.
	/// </summary>
	internal Task PrepareReviewEvidenceAsync(Guid[] ids, CancellationToken ct) =>
		Database.ExecuteSqlInterpolatedAsync($"""
			CREATE TEMP TABLE IF NOT EXISTS review_prepared ("Id" uuid PRIMARY KEY);
			TRUNCATE pg_temp.review_prepared;
			INSERT INTO pg_temp.review_prepared SELECT DISTINCT unnest({ids});
			SELECT set_config('receipts.review_prepared', 'on', true);
			""", ct);

	/// <summary>
	/// Items per review-work statement. A backup restore saves every imported item at once (about 16,500 for the owner),
	/// and one statement over all of them outran the default 30-second command timeout on a slow host (RECEIPTS-1111).
	/// Each statement acts on each item independently, so chunks give the same result, and every statement's cost is
	/// bounded by this size rather than by the size of the save.
	/// </summary>
	internal const int ReviewWorkChunkSize = 1000;

	private async Task ReconcileNormalizationReviewWorkAsync(CancellationToken ct)
	{
		if (!Database.IsNpgsql()) { return; }
		Guid[] changed = ChangeTracker.Entries<ReceiptItemEntity>().Where(entry => entry.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
			.Select(entry => entry.Entity.Id).Distinct().ToArray();
		foreach (Guid[] ids in changed.Chunk(ReviewWorkChunkSize))
		{
			await ReconcileNormalizationReviewWorkAsync(ids, ct).ConfigureAwait(false);
		}
	}

	private async Task ReconcileNormalizationReviewWorkAsync(Guid[] ids, CancellationToken ct)
	{
		await Database.ExecuteSqlInterpolatedAsync($"""
			INSERT INTO matching."NormalizationReviewWork" ("ItemId", "ReceiptId", "SourceHash", "SourceRevision", "CreatedAt", "UpdatedAt")
			SELECT i."Id", i."ReceiptId", i."NormalizationSourceHash", i."NormalizationRevision", now(), now()
			FROM receipts."ReceiptItems" i JOIN receipts."Receipts" r ON r."Id" = i."ReceiptId"
			WHERE i."Id" = ANY ({ids}) AND i."DeletedAt" IS NULL AND r."DeletedAt" IS NULL
			AND i."NormalizationReviewState" = 'NeedsReview' AND i."NormalizationSourceHash" IS NOT NULL
			ON CONFLICT ("ItemId") DO UPDATE SET "ReceiptId" = EXCLUDED."ReceiptId", "SourceHash" = EXCLUDED."SourceHash",
			"SourceRevision" = EXCLUDED."SourceRevision", "UpdatedAt" = now(),
			"CreatedAt" = CASE WHEN matching."NormalizationReviewWork"."SourceHash" = EXCLUDED."SourceHash"
			THEN matching."NormalizationReviewWork"."CreatedAt" ELSE now() END;
			""", ct).ConfigureAwait(false);
		await Database.ExecuteSqlInterpolatedAsync($"""
			DELETE FROM matching."NormalizationReviewWork" w WHERE w."ItemId" = ANY ({ids}) AND NOT EXISTS (
			SELECT 1 FROM receipts."ReceiptItems" i JOIN receipts."Receipts" r ON r."Id" = i."ReceiptId"
			WHERE i."Id" = w."ItemId" AND i."DeletedAt" IS NULL AND r."DeletedAt" IS NULL AND i."NormalizationReviewState" = 'NeedsReview');
			""", ct).ConfigureAwait(false);
	}

	/// <summary>The fallback when neither the choice nor the mapping says why a source is excluded.</summary>
	internal const string DefaultExclusionReason = "Approved source exclusion";

	/// <summary>
	/// The reason recorded when a person excludes a purchase without giving one, as the product
	/// chooser's one-click "Exclude from product grouping" does.
	/// </summary>
	internal const string PurchaseExclusionReason = "Excluded from product grouping";

	/// <summary>
	/// An exclusion's reason: the choice's own, else <see cref="PurchaseExclusionReason"/> for an explicit exclude, else
	/// the deciding mapping's, else <see cref="DefaultExclusionReason"/>.
	/// A blank reason counts as none, so a known-source choice sent with Reason "" keeps the mapping's reason instead of
	/// storing a blank one (an Excluded review must say why).
	/// </summary>
	internal static string ExclusionReasonFor(ReceiptNormalizationIntent? intent, NormalizationSourceMappingEntity? mapping)
		=> new[]
		{
			intent?.Reason,
			intent?.Kind == ReceiptNormalizationIntentKind.Exclude ? PurchaseExclusionReason : null,
			mapping?.ExclusionReason,
		}.FirstOrDefault(reason => !ReviewText.IsBlank(reason)) ?? DefaultExclusionReason;

	private static NormalizationCatalogException ReviewConflict(string code, string message) => new(409, code, message);
}
