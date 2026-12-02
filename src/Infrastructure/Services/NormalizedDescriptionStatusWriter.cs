using Application.Normalization;
using Domain.NormalizedDescriptions;
using Infrastructure.Entities.Audit;
using Infrastructure.Entities.Core;
using Microsoft.EntityFrameworkCore;

namespace Infrastructure.Services;

/// <summary>
/// The one way the application changes a normalized description's status after creation. It checks each move
/// against <see cref="NormalizedDescriptionStatusTransitions"/> and applies that move's side effects, so no
/// caller can flip a status and forget what the flip implies.
/// </summary>
/// <remarks>
/// Callers own the transaction, the row locks (<c>NormalizationWriteGuard</c>) and SaveChanges. Rows passed in must
/// be tracked by <paramref name="context"/>.
/// </remarks>
internal static class NormalizedDescriptionStatusWriter
{
	/// <summary>What a reinstatement does with the links the rejection recorded.</summary>
	internal enum RejectedLinks
	{
		/// <summary>Leave them recorded. A template reinstating its own name links only itself, through its own save.</summary>
		Keep,

		/// <summary>Link back every recorded item and template nothing has changed since. Only an admin's explicit status change does this.</summary>
		Restore,
	}

	public static async Task ChangeStatusAsync(
		ApplicationDbContext context,
		IReadOnlyCollection<NormalizedDescriptionEntity> entities,
		NormalizedDescriptionStatus to,
		RejectedLinks rejectedLinks,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		if (entities.Count == 0)
		{
			return;
		}

		Dictionary<Guid, NormalizedDescriptionStatus> previous = entities.ToDictionary(entity => entity.Id, entity => entity.Status);
		foreach (NormalizedDescriptionEntity entity in entities)
		{
			entity.ChangeStatus(to);
		}

		if (NormalizedDescriptionStatusTransitions.RevokesSourceMappings(to))
		{
			Guid[] ids = [.. previous.Keys];
			foreach (NormalizationSourceMappingEntity mapping in await context.NormalizationSourceMappings
				.Where(mapping => mapping.TargetId != null && ids.Contains(mapping.TargetId.Value) && mapping.State == "active")
				.ToListAsync(cancellationToken))
			{
				mapping.State = "revoked";
				mapping.Revision = Guid.NewGuid();
			}
		}

		foreach (NormalizedDescriptionEntity entity in entities)
		{
			if (NormalizedDescriptionStatusTransitions.DetachesLinks(to))
			{
				await DetachForRejectionAsync(context, entity, previous[entity.Id], now, cancellationToken);
			}
			else if (rejectedLinks == RejectedLinks.Restore && NormalizedDescriptionStatusTransitions.RestoresLinks(previous[entity.Id], to))
			{
				await RestoreRejectedLinksAsync(context, entity, now, cancellationToken);
			}
		}
	}

	/// <summary>
	/// Unlinks every receipt item from a row being rejected, so the items fall back to
	/// unnormalized while the row survives as a tombstone (RECEIPTS-876). Each unlinked item and
	/// template is recorded so reinstating the row can link it back.
	/// </summary>
	/// <remarks>
	/// IgnoreQueryFilters reaches past soft-delete so trashed items are detached too. A trashed
	/// item left pointing at a tombstone would come back from the recycle bin linked to a row the
	/// reviewer rejected, and no report would ever show it again.
	/// </remarks>
	private static async Task DetachForRejectionAsync(
		ApplicationDbContext context,
		NormalizedDescriptionEntity entity,
		NormalizedDescriptionStatus previous,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		IQueryable<ReceiptItemEntity> itemQuery = context.Database.IsNpgsql()
			? context.ReceiptItems.FromSqlInterpolated($"""
				SELECT * FROM receipts."ReceiptItems" WHERE "NormalizedDescriptionId" = {entity.Id}
				ORDER BY "Id" FOR UPDATE
				""")
			: context.ReceiptItems.Where(item => item.NormalizedDescriptionId == entity.Id);
		List<ReceiptItemEntity> items = await itemQuery.IgnoreQueryFilters().IgnoreAutoIncludes().ToListAsync(cancellationToken);
		Dictionary<Guid, string> locations = await ReceiptLocationsAsync(context, items, cancellationToken);

		// Reinstatement deletes a row's records, so normally there are none. A reinstatement by a release that predates
		// them leaves them behind; this rejection's records replace them.
		Dictionary<Guid, RejectionDetachedItemEntity> staleItems = await context.RejectionDetachedItems
			.Where(detached => detached.NormalizedDescriptionId == entity.Id)
			.ToDictionaryAsync(detached => detached.ReceiptItemId, cancellationToken);
		Dictionary<Guid, RejectionDetachedTemplateEntity> staleTemplates = await context.RejectionDetachedTemplates
			.Where(detached => detached.NormalizedDescriptionId == entity.Id)
			.ToDictionaryAsync(detached => detached.ItemTemplateId, cancellationToken);

		int unlinkedItemCount = 0;
		foreach (ReceiptItemEntity item in items)
		{
			if (item.DeletedAt is null)
			{
				unlinkedItemCount++;
			}

			// Recorded so reinstating the row can link the item back (RestoreRejectedLinksAsync).
			if (!staleItems.Remove(item.Id, out RejectionDetachedItemEntity? record))
			{
				record = new RejectionDetachedItemEntity { NormalizedDescriptionId = entity.Id, ReceiptItemId = item.Id };
				context.RejectionDetachedItems.Add(record);
			}

			record.SourceHash = SourceHashOf(item, locations);
			record.Origin = item.NormalizationOrigin;
			record.AssignmentId = Guid.NewGuid();
			// The same unassigned provenance a save would stamp, written here so the record knows the assignment id.
			item.NormalizedDescriptionId = null;
			item.NormalizationOrigin = NormalizationOrigin.Unassigned;
			item.NormalizationMappingId = null;
			item.NormalizationAssignmentId = record.AssignmentId;
		}

		context.RejectionDetachedItems.RemoveRange(staleItems.Values);

		// This rejection is now the latest decision about these items and templates. A record an earlier rejection of
		// another row left for them would let reinstating that row overrule this one.
		Guid[] unlinkedItemIds = [.. items.Select(item => item.Id)];
		context.RejectionDetachedItems.RemoveRange(await context.RejectionDetachedItems
			.Where(detached => unlinkedItemIds.Contains(detached.ReceiptItemId) && detached.NormalizedDescriptionId != entity.Id)
			.ToListAsync(cancellationToken));

		// Templates declaring this text are unlinked too (RECEIPTS-881). The row survives as a
		// tombstone, so nothing in the database forces this — a template would keep pointing at a
		// Rejected entry and go on stamping new receipt items with it, which is precisely the
		// resolver bypass working against the reviewer's decision.
		//
		// The template itself is left alone. Rejecting a canonical entry is a judgement about
		// receipt text, not about the user's curated entry-time defaults, and silently deleting
		// someone's template as a side effect of an admin action on a different screen would be a
		// much bigger surprise than an unlinked one. An unlinked template simply re-links on its
		// next use — which, if the text is still tombstoned, GetOrCreateForTemplateAsync treats as
		// the user contradicting the rejection on purpose.
		IQueryable<ItemTemplateEntity> templateQuery = context.Database.IsNpgsql()
			? context.ItemTemplates.FromSqlInterpolated($"""
				SELECT * FROM library."ItemTemplates" WHERE "NormalizedDescriptionId" = {entity.Id}
				ORDER BY "Id" FOR UPDATE
				""")
			: context.ItemTemplates.Where(template => template.NormalizedDescriptionId == entity.Id);
		List<ItemTemplateEntity> templates = await templateQuery.IgnoreQueryFilters().ToListAsync(cancellationToken);

		foreach (ItemTemplateEntity template in templates)
		{
			if (!staleTemplates.Remove(template.Id, out RejectionDetachedTemplateEntity? record))
			{
				record = new RejectionDetachedTemplateEntity { NormalizedDescriptionId = entity.Id, ItemTemplateId = template.Id };
				context.RejectionDetachedTemplates.Add(record);
			}

			record.Name = template.Name;
			template.NormalizedDescriptionId = null;
		}

		context.RejectionDetachedTemplates.RemoveRange(staleTemplates.Values);
		Guid[] unlinkedTemplateIds = [.. templates.Select(template => template.Id)];
		context.RejectionDetachedTemplates.RemoveRange(await context.RejectionDetachedTemplates
			.Where(detached => unlinkedTemplateIds.Contains(detached.ItemTemplateId) && detached.NormalizedDescriptionId != entity.Id)
			.ToListAsync(cancellationToken));

		// A rejection is a reviewer's judgement, not the mechanical status flip the automatic
		// audit would record. Naming it explicitly keeps "who decided this text was garbage, and
		// how much data moved" answerable later (RECEIPTS-890).
		context.AddSemanticAuditEntry(
			NormalizedDescriptionService.NormalizedDescriptionEntityType,
			entity.Id.ToString(),
			AuditAction.Update,
			[
				new FieldChange { FieldName = "operation", OldValue = null, NewValue = "Reject" },
				new FieldChange { FieldName = "status", OldValue = previous.ToString(), NewValue = NormalizedDescriptionStatus.Rejected.ToString() },
				new FieldChange { FieldName = "canonicalName", OldValue = null, NewValue = entity.CanonicalName },
				new FieldChange { FieldName = "unlinkedItemCount", OldValue = null, NewValue = unlinkedItemCount.ToString() },
				new FieldChange { FieldName = "unlinkedTrashedItemCount", OldValue = null, NewValue = (items.Count - unlinkedItemCount).ToString() },
				new FieldChange { FieldName = "unlinkedTemplateCount", OldValue = null, NewValue = templates.Count.ToString() },
			],
			now);
	}

	/// <summary>
	/// Links a reinstated row back to the receipt items and templates its rejection unlinked, then forgets them.
	/// </summary>
	/// <remarks>
	/// Only links nothing has touched since are restored. An item that has been linked, excluded or edited since, or
	/// a template that has been linked or renamed, records a newer decision, and reinstating an old row must not
	/// overrule it. A relinked item goes through the ordinary save path, so it awaits review: the rejection cleared
	/// its review evidence, and reinstatement does not invent new evidence. Trashed items come back too, as the
	/// rejection unlinked them too.
	/// </remarks>
	private static async Task RestoreRejectedLinksAsync(
		ApplicationDbContext context,
		NormalizedDescriptionEntity entity,
		DateTimeOffset now,
		CancellationToken cancellationToken)
	{
		// Lock the items and templates before reading the records that are acted on. Deleting an item or template
		// cascades to its record, so a record read before the lock could already be gone by the time it is removed.
		Guid[] itemIds = await context.RejectionDetachedItems.AsNoTracking()
			.Where(detached => detached.NormalizedDescriptionId == entity.Id)
			.Select(detached => detached.ReceiptItemId)
			.ToArrayAsync(cancellationToken);
		Guid[] templateIds = await context.RejectionDetachedTemplates.AsNoTracking()
			.Where(detached => detached.NormalizedDescriptionId == entity.Id)
			.Select(detached => detached.ItemTemplateId)
			.ToArrayAsync(cancellationToken);
		if (itemIds.Length == 0 && templateIds.Length == 0)
		{
			return;
		}

		IQueryable<ReceiptItemEntity> itemQuery = context.Database.IsNpgsql()
			? context.ReceiptItems.FromSqlInterpolated($"""
				SELECT * FROM receipts."ReceiptItems" WHERE "Id" = ANY({itemIds})
				ORDER BY "Id" FOR UPDATE
				""")
			: context.ReceiptItems.Where(item => itemIds.Contains(item.Id));
		Dictionary<Guid, ReceiptItemEntity> items = await itemQuery.IgnoreQueryFilters().IgnoreAutoIncludes()
			.ToDictionaryAsync(item => item.Id, cancellationToken);
		Dictionary<Guid, string> locations = await ReceiptLocationsAsync(context, items.Values, cancellationToken);

		IQueryable<ItemTemplateEntity> templateQuery = context.Database.IsNpgsql()
			? context.ItemTemplates.FromSqlInterpolated($"""
				SELECT * FROM library."ItemTemplates" WHERE "Id" = ANY({templateIds})
				ORDER BY "Id" FOR UPDATE
				""")
			: context.ItemTemplates.Where(template => templateIds.Contains(template.Id));
		Dictionary<Guid, ItemTemplateEntity> templates = await templateQuery.IgnoreQueryFilters()
			.ToDictionaryAsync(template => template.Id, cancellationToken);

		List<RejectionDetachedItemEntity> detachedItems = await context.RejectionDetachedItems
			.Where(detached => detached.NormalizedDescriptionId == entity.Id)
			.ToListAsync(cancellationToken);
		List<RejectionDetachedTemplateEntity> detachedTemplates = await context.RejectionDetachedTemplates
			.Where(detached => detached.NormalizedDescriptionId == entity.Id)
			.ToListAsync(cancellationToken);

		int relinkedItemCount = 0;
		foreach (RejectionDetachedItemEntity detached in detachedItems)
		{
			if (items.TryGetValue(detached.ReceiptItemId, out ReceiptItemEntity? item) && UnchangedSinceRejection(item, detached, locations))
			{
				item.NormalizedDescriptionId = entity.Id;
				// The resolver's or a template's link was theirs before the rejection and is again. Any other origin
				// named an authority the rejection revoked, so the link is now the admin's own.
				item.NormalizationOrigin = detached.Origin is NormalizationOrigin.Automatic or NormalizationOrigin.Template
					? detached.Origin
					: NormalizationOrigin.Manual;
				item.NormalizationMappingId = null;
				item.NormalizationAssignmentId = Guid.NewGuid();
				relinkedItemCount++;
			}
		}

		int relinkedTemplateCount = 0;
		foreach (RejectionDetachedTemplateEntity detached in detachedTemplates)
		{
			if (templates.TryGetValue(detached.ItemTemplateId, out ItemTemplateEntity? template)
				&& template.NormalizedDescriptionId is null
				&& template.Name == detached.Name)
			{
				template.NormalizedDescriptionId = entity.Id;
				relinkedTemplateCount++;
			}
		}

		context.RejectionDetachedItems.RemoveRange(detachedItems);
		context.RejectionDetachedTemplates.RemoveRange(detachedTemplates);
		context.AddSemanticAuditEntry(
			NormalizedDescriptionService.NormalizedDescriptionEntityType,
			entity.Id.ToString(),
			AuditAction.Update,
			[
				new FieldChange { FieldName = "operation", OldValue = null, NewValue = "RestoreRejectedLinks" },
				new FieldChange { FieldName = "relinkedItemCount", OldValue = null, NewValue = relinkedItemCount.ToString() },
				new FieldChange { FieldName = "keptItemCount", OldValue = null, NewValue = (detachedItems.Count - relinkedItemCount).ToString() },
				new FieldChange { FieldName = "relinkedTemplateCount", OldValue = null, NewValue = relinkedTemplateCount.ToString() },
				new FieldChange { FieldName = "keptTemplateCount", OldValue = null, NewValue = (detachedTemplates.Count - relinkedTemplateCount).ToString() },
			],
			now);
	}

	/// <summary>
	/// The item is exactly as the rejection left it: unlinked, unassigned and awaiting review, under the assignment the
	/// rejection gave it, with the same source. A link, review or exclusion since gives it a new assignment or another
	/// state, and an edit of its description, item code or receipt location changes its source.
	/// </summary>
	private static bool UnchangedSinceRejection(
		ReceiptItemEntity item, RejectionDetachedItemEntity detached, IReadOnlyDictionary<Guid, string> locations) =>
		item.NormalizedDescriptionId is null
		&& item.NormalizationOrigin == NormalizationOrigin.Unassigned
		&& item.NormalizationReviewState == NormalizationReviewState.NeedsReview
		&& item.NormalizationAssignmentId == detached.AssignmentId
		&& detached.SourceHash is not null
		&& SourceHashOf(item, locations) == detached.SourceHash;

	/// <summary>The item's normalization source hash, computed as a save computes it. Null when the source is not hashable.</summary>
	private static string? SourceHashOf(ReceiptItemEntity item, IReadOnlyDictionary<Guid, string> locations)
	{
		if (!locations.TryGetValue(item.ReceiptId, out string? location))
		{
			return null;
		}

		try
		{
			return NormalizationCatalogPolicy.Hash(new NormalizationSourceKey(location, item.Description, item.ReceiptItemCode));
		}
		catch (NormalizationCatalogException)
		{
			return null;
		}
	}

	private static async Task<Dictionary<Guid, string>> ReceiptLocationsAsync(
		ApplicationDbContext context, IEnumerable<ReceiptItemEntity> items, CancellationToken cancellationToken)
	{
		Guid[] receiptIds = [.. items.Select(item => item.ReceiptId).Distinct()];
		Dictionary<Guid, string> locations = await context.Receipts.IgnoreQueryFilters().IgnoreAutoIncludes().AsNoTracking()
			.Where(receipt => receiptIds.Contains(receipt.Id))
			.ToDictionaryAsync(receipt => receipt.Id, receipt => receipt.Location, cancellationToken);
		// A receipt edited in this same save wins over its stored location, as in the save path.
		foreach (ReceiptEntity tracked in context.ChangeTracker.Entries<ReceiptEntity>().Select(entry => entry.Entity).Where(receipt => locations.ContainsKey(receipt.Id)))
		{
			locations[tracked.Id] = tracked.Location;
		}

		return locations;
	}
}
