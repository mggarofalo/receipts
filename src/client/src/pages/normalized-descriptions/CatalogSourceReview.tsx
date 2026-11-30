import { useId, useRef, useState } from "react";
import { Link } from "react-router";
import { PendingIdentityRecovery } from "./PendingIdentityRecovery";
import {
  useCatalogActions,
  useCatalogCandidates,
  useCatalogMappings,
  type CatalogSource,
  type CatalogOperation,
} from "@/hooks/useNormalizationCatalog";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Checkbox } from "@/components/ui/checkbox";
import { RequestFailure } from "@/components/RequestFailure";
import { extractErrorMessage } from "@/lib/problem-details";
import {
  decideCatalogChange,
  initialChoice,
  type TargetChoice,
} from "@/lib/catalog-target-choice";

export type CatalogSuggestion = {
  targetId?: string | null;
  targetRevision?: string | null;
  newCanonicalName?: string | null;
  includeLegacyUnknown?: boolean;
  suggestionRunId?: string;
  suggestionProposalId?: string;
  suggestionRunRevision?: string;
};

type CatalogAction = "preview" | "revoke";

/** The latest catalog request this review sent, and how it ended. */
type CatalogRequestState =
  | { kind: "idle" }
  | { kind: "pending"; action: CatalogAction }
  | { kind: "failed"; action: CatalogAction; error: Error };

interface MutationView {
  isPending: boolean;
  error: Error | null;
}

/**
 * Only the latest action speaks for the form, so an older preview failure
 * never masks a revoke outcome (or survives a successful revoke).
 */
function catalogRequest(
  latest: CatalogAction | null,
  mutations: Record<CatalogAction, MutationView>,
): CatalogRequestState {
  if (!latest) return { kind: "idle" };
  const { isPending, error } = mutations[latest];
  if (isPending) return { kind: "pending", action: latest };
  if (error) return { kind: "failed", action: latest, error };
  return { kind: "idle" };
}

const failureFallback: Record<CatalogAction, string> = {
  preview: "The preview could not be prepared. Try again.",
  revoke: "The mapping could not be revoked. Try again.",
};

export function CatalogSourceReview({
  source,
  suggestion,
  onPreview,
}: {
  source: CatalogSource;
  suggestion?: CatalogSuggestion;
  onPreview: (operation: CatalogOperation) => void;
}) {
  const [lookup, setLookup] = useState(source.description);
  const candidates = useCatalogCandidates({ ...source, description: lookup });
  const controlId = useId();
  const mappings = useCatalogMappings(source);
  const { preview, revoke } = useCatalogActions(onPreview);
  const [target, setTarget] = useState<TargetChoice>(() =>
    initialChoice(suggestion),
  );
  const [exclude, setExclude] = useState(false);
  const [includeLegacy, setIncludeLegacy] = useState(
    suggestion?.includeLegacyUnknown ?? false,
  );
  const [revokeId, setRevokeId] = useState<string | null>(null);
  const [latestAction, setLatestAction] = useState<CatalogAction | null>(null);
  const intent = useRef<{ fingerprint: string; id: string } | null>(null);
  const targetId = target.kind === "existing" ? target.id : undefined;
  const selected = candidates.data?.find(
    (candidate) => candidate.id === targetId,
  );
  // The existing choice keeps the revision the reviewer saw until they
  // explicitly review a newer one.
  const decision = decideCatalogChange(exclude, target);
  const request = catalogRequest(latestAction, { preview, revoke });
  const pending = request.kind === "pending";
  const failed = request.kind === "failed" ? request : undefined;
  return (
    <section
      className="space-y-4 rounded-lg border p-4"
      aria-label="Review source description"
    >
      <h2 className="card-title">{source.description}</h2>
      <p>
        {source.location} · Item code: {source.itemCode || "not recorded"}
      </p>
      <p className="text-sm">
        This mapping will apply only to this exact description, store, and item
        code. Review product identity, including meaningful brand, size, and
        variant differences. A shared name does not convert package units or
        prices.
      </p>
      <form
        className="flex gap-2"
        onSubmit={(event) => {
          event.preventDefault();
          const query = String(
            new FormData(event.currentTarget).get("lookup") ?? "",
          ).trim();
          setLookup(query || source.description);
          setTarget({ kind: "none" });
        }}
      >
        <Input
          name="lookup"
          aria-label="Find an existing canonical name"
          placeholder="Search existing names if the shortlist misses the right one"
          maxLength={2000}
          disabled={pending || exclude}
        />
        <Button type="submit" variant="outline" disabled={pending || exclude}>
          Find existing name
        </Button>
      </form>
      <p className="text-sm">
        Only Active identities can be selected here.{" "}
        <Link
          className="underline"
          to={`/admin/normalized-descriptions?${new URLSearchParams({ tab: "review", reviewQ: lookup, catalogSource: JSON.stringify(source) })}`}
        >
          Search pending identities for this name
        </Link>{" "}
        if it is awaiting review.
      </p>
      {candidates.isPending ? (
        <p role="status">Finding existing names...</p>
      ) : candidates.isError ? (
        <RequestFailure
          message="Existing names could not be loaded."
          retry={() => void candidates.refetch()}
          isRetrying={candidates.isFetching}
        />
      ) : (
        <fieldset disabled={pending || exclude} className="space-y-2">
          <legend className="font-medium">Existing catalog candidates</legend>
          {!candidates.data?.length && (
            <p>No candidates found. You can propose a new name.</p>
          )}
          {candidates.data?.map((candidate) => (
            <label key={candidate.id} className="block rounded border p-3">
              <input
                type="radio"
                name="catalog-target"
                value={candidate.id}
                checked={targetId === candidate.id}
                onChange={() =>
                  setTarget({
                    kind: "existing",
                    id: candidate.id,
                    revision: candidate.revision,
                  })
                }
              />{" "}
              {candidate.displayLabel ?? candidate.canonicalName}
              <span className="block text-sm text-muted-foreground">
                Found by: {candidate.channels.join(", ")}
              </span>
              {candidate.approvedExamples.length > 0 && (
                <span className="block text-sm">
                  Previously approved descriptions:{" "}
                  {candidate.approvedExamples.join("; ")}
                </span>
              )}
            </label>
          ))}
        </fieldset>
      )}
      {selected &&
        target.kind === "existing" &&
        target.revision !== selected.revision && (
          <div className="space-y-2">
            <p role="status">
              This product changed after the original selection. Review its
              current details above before continuing.
            </p>
            <Button
              variant="outline"
              disabled={pending || exclude}
              onClick={() =>
                setTarget({
                  kind: "existing",
                  id: selected.id,
                  revision: selected.revision,
                })
              }
            >
              Use current candidate details
            </Button>
          </div>
        )}
      {targetId && !selected && (
        <p role="status">
          The suggested existing name is bound to its original revision. The
          server will reject the preview if it has changed.
        </p>
      )}
      <label className="block space-y-1" htmlFor={`${controlId}-name`}>
        <span>Or propose a new canonical name</span>
        <Input
          id={`${controlId}-name`}
          value={target.kind === "new" ? target.name : ""}
          disabled={pending || exclude}
          maxLength={200}
          onChange={(event) =>
            setTarget({ kind: "new", name: event.target.value })
          }
        />
      </label>
      <label
        className="flex items-center gap-2"
        htmlFor={`${controlId}-exclude`}
      >
        <Checkbox
          id={`${controlId}-exclude`}
          checked={exclude}
          disabled={pending}
          onCheckedChange={(value) => setExclude(value === true)}
        />
        Exclude this source from normalization
      </label>
      <label
        className="flex items-center gap-2"
        htmlFor={`${controlId}-legacy`}
      >
        <Checkbox
          id={`${controlId}-legacy`}
          checked={includeLegacy}
          disabled={pending}
          onCheckedChange={(value) => setIncludeLegacy(value === true)}
        />
        Include older assignments whose review history is unknown
      </label>
      <p className="text-sm">
        Manual and template assignments remain protected. Preview shows the
        historical purchases eligible for this change before you approve it.
      </p>
      <Button
        disabled={pending || !decision}
        onClick={() => {
          if (!decision) return;
          const body = {
            source,
            includeLegacyUnknown: includeLegacy,
            exclude: decision.kind === "exclude",
            targetId: decision.kind === "existing" ? decision.id : null,
            targetRevision:
              decision.kind === "existing" ? decision.revision : null,
            newCanonicalName: decision.kind === "new" ? decision.name : null,
            suggestionRunId: suggestion?.suggestionRunId,
            suggestionProposalId: suggestion?.suggestionProposalId,
            suggestionRunRevision: suggestion?.suggestionRunRevision,
          };
          const fingerprint = JSON.stringify(body);
          if (intent.current?.fingerprint !== fingerprint)
            intent.current = { fingerprint, id: crypto.randomUUID() };
          setLatestAction("preview");
          preview.mutate({ ...body, clientRequestId: intent.current.id });
        }}
      >
        {request.kind === "pending" && request.action === "preview"
          ? "Preparing preview..."
          : "Preview historical changes"}
      </Button>
      {failed && (
        <div role="alert" className="space-y-2 text-destructive">
          <p>
            {extractErrorMessage(failed.error) ??
              failureFallback[failed.action]}
          </p>
          <PendingIdentityRecovery error={failed.error} source={source} />
        </div>
      )}
      <section className="space-y-2" aria-label="Saved source mappings">
        <h3 className="font-medium">Saved mappings</h3>
        {mappings.isPending ? (
          <p>Loading mappings...</p>
        ) : mappings.isError ? (
          <RequestFailure
            message="Saved mappings could not be loaded."
            retry={() => void mappings.refetch()}
            isRetrying={mappings.isFetching}
          />
        ) : !mappings.data?.length ? (
          <p>No approved mapping yet.</p>
        ) : (
          mappings.data.map((mapping) => (
            <div key={mapping.id} className="space-y-2">
              <p>
                {mapping.targetName ?? "Excluded"} · {mapping.state}
              </p>
              {mapping.state === "active" &&
                (revokeId === mapping.id ? (
                  <>
                    <p>
                      Stop reusing this mapping for new purchases? Existing
                      assignments remain; use the operation history to undo
                      eligible historical changes.
                    </p>
                    <Button
                      variant="destructive"
                      disabled={pending}
                      onClick={() => {
                        setLatestAction("revoke");
                        revoke.mutate(mapping, {
                          onSuccess: () => setRevokeId(null),
                        });
                      }}
                    >
                      Confirm revoke
                    </Button>
                    <Button
                      variant="ghost"
                      disabled={pending}
                      onClick={() => setRevokeId(null)}
                    >
                      Keep mapping
                    </Button>
                  </>
                ) : (
                  <Button
                    variant="outline"
                    disabled={pending}
                    onClick={() => setRevokeId(mapping.id)}
                  >
                    Revoke future reuse
                  </Button>
                ))}
            </div>
          ))
        )}
      </section>
    </section>
  );
}
