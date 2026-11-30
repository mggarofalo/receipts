import { useState } from "react";
import { Link } from "react-router";
import { useQueryClient } from "@tanstack/react-query";
import type { components } from "@/generated/api";
import { usePageTitle } from "@/hooks/usePageTitle";
import {
  useCategoryAssistanceActivity,
  useCategoryAssistanceSettings,
  useCategoryAssistanceStatus,
  useSaveCategoryAssistanceSettings,
} from "@/hooks/useCategoryAssistance";
import { queryKeys } from "@/lib/query-invalidation";
import { extractErrorMessage } from "@/lib/problem-details";
import { PageHead } from "@/components/primitives";
import { Button } from "@/components/ui/button";
import { assistanceFailureMessage } from "@/lib/assistance-failure";

type Settings = components["schemas"]["CategoryAssistanceSettings"];
type Draft = Omit<Settings, "revision">;

/** Success is announced politely; warnings and errors interrupt. */
interface Message {
  kind: "success" | "warning" | "error";
  text: string;
}

/**
 * Saving and refreshing are mutually exclusive requests. A conflict blocks
 * saving until the newer revision has been loaded.
 */
type SaveState =
  | { kind: "editing"; message?: Message }
  | { kind: "saving" }
  | { kind: "conflict"; message?: Message }
  | { kind: "refreshing" };

function toDraft(settings: Settings): Draft {
  return {
    enabled: settings.enabled,
    provider: settings.provider,
    model: settings.model,
    dailyLimit: settings.dailyLimit,
    pendingLimit: settings.pendingLimit,
    autoApply: settings.autoApply,
  };
}

export function CategoryAssistanceSettings() {
  usePageTitle("Category Assistance Settings");
  const cache = useQueryClient();
  const [draft, setDraft] = useState<Draft>();
  const [revision, setRevision] = useState<string>();
  const [state, setState] = useState<SaveState>({ kind: "editing" });
  const [activityOpen, setActivityOpen] = useState(false);
  const status = useCategoryAssistanceStatus();
  const settings = useCategoryAssistanceSettings();
  const activity = useCategoryAssistanceActivity(activityOpen);
  const saveSettings = useSaveCategoryAssistanceSettings();
  // The initial server value seeds the form. Later query refreshes never overwrite edits.
  const values = draft ?? (settings.data ? toDraft(settings.data) : undefined);
  const expectedRevision = revision ?? settings.data?.revision;
  const capability = status.data;
  const providerReady = capability?.capability === "ready";
  const provider = providerReady ? capability.provider : undefined;
  const models = providerReady ? capability.models : [];
  const busy = state.kind === "saving" || state.kind === "refreshing";
  const conflict = state.kind === "conflict";
  const message = "message" in state ? state.message : undefined;
  const valid =
    !!values &&
    Number.isInteger(values.dailyLimit) &&
    values.dailyLimit >= 1 &&
    values.dailyLimit <= 5000 &&
    Number.isInteger(values.pendingLimit) &&
    values.pendingLimit >= 1 &&
    values.pendingLimit <= 20 &&
    (!values.enabled ||
      (providerReady &&
        values.provider === provider &&
        !!values.model &&
        models.includes(values.model)));

  function edit(patch: Partial<Draft>) {
    if (!values) return;
    setDraft({ ...values, ...patch });
    // Editing clears the last outcome, but not an unresolved conflict.
    setState((current) =>
      current.kind === "editing" || current.kind === "conflict"
        ? { kind: current.kind }
        : current,
    );
  }

  async function refreshAfterConflict() {
    if (state.kind !== "conflict") return;
    setState({ kind: "refreshing" });
    try {
      const latest = await settings.refetch();
      // A failed refetch resolves with the stale cached data; it is not a refresh.
      if (latest.isError || !latest.data)
        throw latest.error ?? new Error("Settings unavailable");
      setRevision(latest.data.revision);
      setState({
        kind: "editing",
        message: {
          kind: "warning",
          text: "Current settings loaded. Review your edits before saving again.",
        },
      });
    } catch (error) {
      setState({
        kind: "conflict",
        message: {
          kind: "error",
          text: extractErrorMessage(error) ?? "Could not refresh settings.",
        },
      });
    }
  }

  async function save() {
    if (!values || !expectedRevision || !valid || state.kind !== "editing")
      return;
    setState({ kind: "saving" });
    try {
      const result = await saveSettings.mutateAsync({
        ...values,
        expectedRevision,
      });
      if (result.response.status === 409) {
        setState({
          kind: "conflict",
          message: {
            kind: "error",
            text: "Settings changed elsewhere. Refresh the revision, review your edits, then save again.",
          },
        });
        return;
      }
      if (result.error) throw result.error;
      if (!result.data) throw new Error("Settings could not be saved");
      setDraft(toDraft(result.data));
      setRevision(result.data.revision);
      await Promise.all([
        cache.invalidateQueries({
          queryKey: queryKeys.categoryAssistanceStatus,
        }),
        cache.invalidateQueries({
          queryKey: queryKeys.categoryAssistanceSuggestionLists,
        }),
        cache.invalidateQueries({
          queryKey: queryKeys.categoryAssistanceSettings,
        }),
      ]);
      setState({
        kind: "editing",
        message: { kind: "success", text: "Assistance settings saved." },
      });
    } catch (error) {
      setState({
        kind: "editing",
        message: {
          kind: "error",
          text: extractErrorMessage(error) ?? "Settings could not be saved.",
        },
      });
    }
  }

  return (
    <div className="space-y-6">
      <PageHead title="Category Assistance Settings" />
      <p>
        Control deployment-wide category suggestion consent and limits. Strong
        matches can be applied automatically to items without a category; other
        suggestions wait for review.
      </p>
      <Link className="underline" to="/classification">
        Back to classification
      </Link>
      {status.isPending && <p role="status">Checking provider capability…</p>}
      {status.isError && (
        <div role="alert">
          Provider capability could not be loaded.{" "}
          <Button variant="outline" onClick={() => void status.refetch()}>
            Retry status
          </Button>
        </div>
      )}
      {capability && !providerReady && (
        <div role="status" className="rounded-lg border p-4 space-y-2">
          <p>
            Category suggestion provider is {capability.capability}. Suggestions
            are unavailable.
          </p>
          {capability.capability === "unknown" ? (
            <p>
              Provider status is unknown.{" "}
              <Button variant="outline" onClick={() => void status.refetch()}>
                Retry status
              </Button>
            </p>
          ) : (
            <p>
              Create a Jev API key and set <code>TYPESAFE_API_KEY</code> in the
              API server environment, then restart the API and check the
              connection. See{" "}
              <a
                className="underline"
                href="https://github.com/mggarofalo/Receipts/blob/main/docs/jev-setup.md"
              >
                Jev setup
              </a>
              .
            </p>
          )}
        </div>
      )}
      {capability && providerReady && (
        <p>
          Provider available: {capability.provider}. This capability does not
          verify a model request or guarantee suggestions.
        </p>
      )}
      {settings.isPending && <p role="status">Loading settings…</p>}
      {settings.isError && (
        <div role="alert">
          Settings could not be loaded.{" "}
          <Button variant="outline" onClick={() => void settings.refetch()}>
            Retry settings
          </Button>
        </div>
      )}
      {values && (
        <section
          aria-label="Assistance settings"
          className="max-w-xl space-y-4 rounded-lg border p-4"
        >
          <label className="flex items-start gap-2">
            <input
              type="checkbox"
              checked={values.enabled}
              disabled={busy || (!providerReady && !values.enabled)}
              onChange={(event) => edit({ enabled: event.target.checked })}
            />
            <span>
              Enable automatic category suggestion requests (explicit consent)
            </span>
          </label>
          <label className="flex items-start gap-2">
            <input
              type="checkbox"
              checked={values.autoApply}
              disabled={busy}
              onChange={(event) => edit({ autoApply: event.target.checked })}
            />
            <span>
              Apply strong matches automatically
              <span className="block text-sm text-muted-foreground">
                Only fills items that have no category. Each change appears in
                automatic classification activity, where it can be undone.
                Weaker matches stay as suggestions.
              </span>
            </span>
          </label>
          {providerReady && (
            <>
              <label className="block space-y-1">
                Provider
                <select
                  className="block w-full rounded border p-2"
                  value={values.provider ?? ""}
                  disabled={busy}
                  onChange={(event) =>
                    edit({ provider: event.target.value || null, model: null })
                  }
                >
                  <option value="">Select provider</option>
                  <option value={provider}>{provider}</option>
                </select>
              </label>
              <label className="block space-y-1">
                Model
                <select
                  className="block w-full rounded border p-2"
                  value={values.model ?? ""}
                  disabled={busy || values.provider !== provider}
                  onChange={(event) =>
                    edit({ model: event.target.value || null })
                  }
                >
                  <option value="">Select model</option>
                  {models.map((model) => (
                    <option key={model} value={model}>
                      {model}
                    </option>
                  ))}
                </select>
              </label>
            </>
          )}
          <label className="block space-y-1">
            Daily request limit (1–5,000)
            <input
              className="block w-full rounded border p-2"
              type="number"
              min={1}
              max={5000}
              step={1}
              value={values.dailyLimit}
              disabled={busy}
              onChange={(event) =>
                edit({ dailyLimit: Number(event.target.value) })
              }
            />
          </label>
          <label className="block space-y-1">
            Pending suggestion limit (1–20)
            <input
              className="block w-full rounded border p-2"
              type="number"
              min={1}
              max={20}
              step={1}
              value={values.pendingLimit}
              disabled={busy}
              onChange={(event) =>
                edit({ pendingLimit: Number(event.target.value) })
              }
            />
          </label>
          {!valid && (
            <p role="alert">
              Choose an available provider and model when enabling assistance,
              and keep both limits in range.
            </p>
          )}
          {conflict && (
            <Button
              variant="outline"
              disabled={busy}
              onClick={() => void refreshAfterConflict()}
            >
              Refresh revision
            </Button>
          )}
          <Button
            disabled={!valid || busy || conflict || !expectedRevision}
            onClick={() => void save()}
          >
            {state.kind === "saving" ? "Saving…" : "Save settings"}
          </Button>
          {message && (
            <p role={message.kind === "success" ? "status" : "alert"}>
              {message.text}
            </p>
          )}
        </section>
      )}
      <section className="space-y-3">
        <Button
          variant="outline"
          aria-expanded={activityOpen}
          onClick={() => setActivityOpen(!activityOpen)}
        >
          {activityOpen ? "Hide technical activity" : "Show technical activity"}
        </Button>
        {activityOpen && (
          <div className="rounded-lg border p-4 space-y-2">
            <h2 className="font-semibold">Technical activity</h2>
            {activity.isPending && <p role="status">Loading activity…</p>}
            {activity.isError && (
              <div role="alert">
                Activity unavailable.{" "}
                <Button
                  variant="outline"
                  onClick={() => void activity.refetch()}
                >
                  Retry activity
                </Button>
              </div>
            )}
            {activity.data && (
              <dl className="grid grid-cols-2 gap-2 text-sm">
                <dt>Today's attempts</dt>
                <dd>{activity.data.todayAttempts}</dd>
                <dt>Queued</dt>
                <dd>{activity.data.queued}</dd>
                <dt>Dispatching</dt>
                <dd>{activity.data.dispatching}</dd>
                <dt>Suggested</dt>
                <dd>{activity.data.suggested}</dd>
                <dt>Applied automatically</dt>
                <dd>{activity.data.applied}</dd>
                <dt>Abstained (no suggestion)</dt>
                <dd>{activity.data.abstained}</dd>
                <dt>Failed (request error)</dt>
                <dd>{activity.data.failed}</dd>
                <dt>Stale</dt>
                <dd>{activity.data.stale}</dd>
                <dt>Indeterminate</dt>
                <dd>{activity.data.indeterminate}</dd>
              </dl>
            )}
            {activity.data && activity.data.recentFailures.length > 0 && (
              <div className="space-y-1 text-sm">
                <h3 className="font-medium">Recent request failures</h3>
                <ul className="space-y-2">
                  {activity.data.recentFailures.map((entry) => (
                    <li key={entry.attemptId} className="rounded border p-2">
                      <p>{assistanceFailureMessage(entry.failure)}</p>
                      <p className="text-xs text-muted-foreground">
                        {new Date(entry.completedAt).toLocaleString()}
                      </p>
                    </li>
                  ))}
                </ul>
              </div>
            )}
          </div>
        )}
      </section>
    </div>
  );
}
