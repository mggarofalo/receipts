/** What the reviewer has picked as this source's canonical identity. */
export type TargetChoice =
  | { kind: "none" }
  /** `revision` is the one the reviewer saw; null until they review one. */
  | { kind: "existing"; id: string; revision: string | null }
  | { kind: "new"; name: string };

/** The one change a preview asks for, or null when the choice is incomplete. */
export type CatalogDecision =
  | { kind: "exclude" }
  | { kind: "existing"; id: string; revision: string }
  | { kind: "new"; name: string };

export function initialChoice(suggestion?: {
  targetId?: string | null;
  targetRevision?: string | null;
  newCanonicalName?: string | null;
}): TargetChoice {
  // A target with no recorded revision cannot be previewed until reviewed, so
  // a suggested name, when there is one, is the usable starting choice.
  if (
    suggestion?.targetId &&
    !suggestion.targetRevision &&
    suggestion.newCanonicalName
  )
    return { kind: "new", name: suggestion.newCanonicalName };
  if (suggestion?.targetId)
    return {
      kind: "existing",
      id: suggestion.targetId,
      revision: suggestion.targetRevision ?? null,
    };
  if (suggestion?.newCanonicalName)
    return { kind: "new", name: suggestion.newCanonicalName };
  return { kind: "none" };
}

export function decideCatalogChange(
  exclude: boolean,
  target: TargetChoice,
): CatalogDecision | null {
  if (exclude) return { kind: "exclude" };
  switch (target.kind) {
    case "existing":
      return target.revision
        ? { kind: "existing", id: target.id, revision: target.revision }
        : null;
    case "new": {
      const name = target.name.trim();
      return name ? { kind: "new", name } : null;
    }
    case "none":
      return null;
  }
}
