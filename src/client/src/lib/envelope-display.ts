import type { CategoryNode } from "@/lib/category-paths";

interface EnvelopeRef {
  id: string;
  isActive: boolean;
}

interface DefaultRef {
  categoryId: string;
  envelopeId: string;
}

/**
 * Previews the envelope an unsaved item will be recorded with, following the
 * server's rule (item override ?? nearest mapped item-type default, skipping
 * archived envelopes). The server records the real value at
 * save; this only decides what the entry page shows. `undefined` means the
 * item type is not chosen yet, so the server may still fill it.
 */
export function previewItemEnvelope(
  item: { envelopeId?: string | null; typePath?: CategoryNode[] },
  defaults: DefaultRef[],
  envelopes: EnvelopeRef[],
): string | null | undefined {
  if (item.envelopeId) return item.envelopeId;
  if (!item.typePath?.length) return undefined;
  const active = new Set(envelopes.filter((e) => e.isActive).map((e) => e.id));
  const byCategory = new Map(
    defaults
      .filter((row) => active.has(row.envelopeId))
      .map((row) => [row.categoryId, row.envelopeId]),
  );
  for (const node of [...item.typePath].reverse()) {
    const envelopeId = byCategory.get(node.id);
    if (envelopeId) return envelopeId;
  }
  return null;
}
