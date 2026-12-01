import type { CategoryChoice } from "@/lib/category-paths";
import type { RequestFailure } from "@/lib/request-failure";
import {
  cleanupReducer,
  errorFor,
  groupId,
  initialCleanupState,
  isBusy,
  itemOffsetFor,
  MAX_SELECTED_GROUPS,
  previewChoices,
  STALE_UNDO_TAXONOMY,
  stalePreviewGroups,
  undoReasonFor,
  type CleanupAction,
  type CleanupState,
  type Disposition,
  type Group,
  type Preview,
  type UndoIntent,
} from "./historical-cleanup-state";

function from(state: CleanupState, ...actions: CleanupAction[]): CleanupState {
  return actions.reduce(cleanupReducer, state);
}

function run(...actions: CleanupAction[]): CleanupState {
  return from(initialCleanupState, ...actions);
}

const row = (name: string): Group => ({
  group: { store: "Shop", rawDescription: name, itemCode: null },
  purchaseCount: 3,
  impactAmount: 12.5,
  impactCurrency: "USD",
  conflict: false,
  migratedBroad: true,
  unresolved: false,
  unassigned: false,
  currentCategories: [
    { categoryId: "dairy", path: "Grocery / Dairy", purchaseCount: 3 },
  ],
  disposition: null,
  dispositionVersion: 0,
});

const choice = (categoryId: string): CategoryChoice => ({
  categoryId,
  taxonomyRevisionId: "rev",
  path: [],
});

const rows = (count: number, prefix = "Group") =>
  Array.from({ length: count }, (_, i) => row(`${prefix} ${i}`));

const dairy = row("Dairy");
const bread = row("Bread");
const page = [dairy, bread];
const dairyId = groupId(dairy.group);
const breadId = groupId(bread.group);

const previewIntent: Preview = {
  operationId: "op-new",
  taxonomyRevisionId: "rev",
  reason: "Refine",
  groups: [{ group: dairy.group, targetCategoryId: "milk" }],
};

const dispositionIntent: Disposition = {
  group: dairy.group,
  disposition: "later",
  expectedVersion: 0,
  operationId: "disp-1",
};

const undoIntent: UndoIntent = {
  taxonomyRevisionId: "rev",
  reason: "Frozen reason",
  limit: 100,
};

const toggled = (group: Group, visible: Group[] = page): CleanupAction => ({
  type: "groupToggled",
  group,
  visible,
});

const failed = (
  failure: RequestFailure,
  view: string | null = null,
  message = "Failed",
  code?: string,
): CleanupAction => ({ type: "requestFailed", view, message, failure, code });

const dispositionSent: CleanupAction = {
  type: "dispositionSent",
  group: dairyId,
  intent: dispositionIntent,
};

const undoSent: CleanupAction = {
  type: "stepSent",
  step: "undo",
  operationId: "op-1",
  undo: undoIntent,
};

/** A state with a preview sent but not yet confirmed. */
function previewing(): CleanupState {
  return run(toggled(dairy), { type: "previewSent", intent: previewIntent });
}

describe("browseChanged", () => {
  function withSelection(): CleanupState {
    return run(
      { type: "browseChanged", change: { offset: 25 } },
      toggled(dairy),
      { type: "targetChosen", group: dairyId, choice: choice("milk") },
      { type: "bulkTargetChosen", choice: choice("bread") },
    );
  }

  it("returns to the first page when the change does not set an offset", () => {
    const state = from(withSelection(), {
      type: "browseChanged",
      change: { sort: "largestAmount" },
    });
    expect(state.browse.offset).toBe(0);
    expect(state.browse.sort).toBe("largestAmount");
  });

  it("uses the offset the change sets", () => {
    const state = run({ type: "browseChanged", change: { offset: 50 } });
    expect(state.browse.offset).toBe(50);
  });

  it("drops the selection, per-group targets and bulk target", () => {
    const before = withSelection();
    expect(Object.keys(before.selected)).toEqual([dairyId]);
    const state = from(before, {
      type: "browseChanged",
      change: { query: "milk" },
    });
    expect(state.selected).toEqual({});
    expect(state.targets).toEqual({});
    expect(state.bulkTarget).toBeUndefined();
    expect(state.browse.query).toBe("milk");
  });

  it("is ignored while a preview is pending, keeping the frozen selection", () => {
    const state = previewing();
    const next = from(state, {
      type: "browseChanged",
      change: { offset: 25, sort: "largestAmount" },
    });
    expect(next).toBe(state);
    expect(next.selected).toEqual({ [dairyId]: dairy });
  });
});

describe("groupToggled", () => {
  it("selects an unselected group and deselects a selected one", () => {
    const selected = run(toggled(dairy));
    expect(selected.selected).toEqual({ [dairyId]: dairy });
    expect(from(selected, toggled(dairy)).selected).toEqual({});
  });

  it(`stops adding groups at ${MAX_SELECTED_GROUPS} on the visible page`, () => {
    const visible = rows(MAX_SELECTED_GROUPS + 1);
    const state = run(...visible.map((group) => toggled(group, visible)));
    expect(Object.keys(state.selected)).toHaveLength(MAX_SELECTED_GROUPS);
    expect(state.selected[groupId(visible[MAX_SELECTED_GROUPS].group)]).toBe(
      undefined,
    );
    // Deselecting still works at the cap.
    const fewer = from(state, toggled(visible[0], visible));
    expect(Object.keys(fewer.selected)).toHaveLength(MAX_SELECTED_GROUPS - 1);
  });

  it("does not count selected groups that are no longer on the page", () => {
    const before = rows(MAX_SELECTED_GROUPS, "Old");
    const full = run(...before.map((group) => toggled(group, before)));
    expect(Object.keys(full.selected)).toHaveLength(MAX_SELECTED_GROUPS);
    // A refetch replaced the page; the old selections hold no slot.
    const state = from(full, toggled(dairy, page));
    expect(state.selected[dairyId]).toBe(dairy);
  });

  it("is ignored while a preview is pending", () => {
    const state = previewing();
    expect(from(state, toggled(bread))).toBe(state);
    expect(from(state, toggled(dairy))).toBe(state);
  });
});

describe("visiblePageToggled", () => {
  it("selects every visible group when not all are selected", () => {
    const state = run(toggled(dairy), {
      type: "visiblePageToggled",
      visible: page,
    });
    expect(Object.keys(state.selected).sort()).toEqual(
      [dairyId, breadId].sort(),
    );
  });

  it("clears the visible groups when all are selected", () => {
    const state = run(toggled(dairy), toggled(bread), {
      type: "visiblePageToggled",
      visible: page,
    });
    expect(state.selected).toEqual({});
  });

  it("respects the selection cap", () => {
    const state = run({
      type: "visiblePageToggled",
      visible: rows(MAX_SELECTED_GROUPS + 5),
    });
    expect(Object.keys(state.selected)).toHaveLength(MAX_SELECTED_GROUPS);
  });

  it("does not count selected groups that are no longer on the page", () => {
    const before = rows(MAX_SELECTED_GROUPS, "Old");
    const visible = rows(MAX_SELECTED_GROUPS, "New");
    const state = run(
      { type: "visiblePageToggled", visible: before },
      { type: "visiblePageToggled", visible },
    );
    expect(visible.every((group) => state.selected[groupId(group.group)])).toBe(
      true,
    );
  });

  it("does nothing for an empty page", () => {
    const state = run(toggled(dairy));
    expect(
      from(state, { type: "visiblePageToggled", visible: [] }).selected,
    ).toEqual({ [dairyId]: dairy });
  });

  it("is ignored while a preview is pending", () => {
    const state = previewing();
    expect(from(state, { type: "visiblePageToggled", visible: page })).toBe(
      state,
    );
  });
});

describe("disposition lifecycle", () => {
  it("stores the intent, marks the request in flight and clears the error", () => {
    const state = run(failed("retryable", null, "Old failure"), dispositionSent);
    expect(state.pendingDispositions).toEqual({ [dairyId]: dispositionIntent });
    expect(state.request).toEqual({ kind: "disposition", group: dairyId });
    expect(state.error).toBeUndefined();
    expect(isBusy(state)).toBe(true);
  });

  it("forgets the intent and the group's selection once saved", () => {
    const state = run(toggled(dairy), toggled(bread), dispositionSent, {
      type: "dispositionSaved",
      group: dairyId,
    });
    expect(state.pendingDispositions).toEqual({});
    expect(state.selected).toEqual({ [breadId]: bread });
  });

  it("keeps the pending intent after a retryable failure so a retry resends it", () => {
    const state = run(
      dispositionSent,
      failed("retryable", null, "Connection lost"),
    );
    expect(state.request).toEqual({ kind: "idle" });
    expect(state.pendingDispositions[dairyId]).toBe(dispositionIntent);
    expect(state.error).toEqual({ view: null, message: "Connection lost" });
  });

  it.each<RequestFailure>(["conflict", "rejected"])(
    "releases the pending intent after a %s failure",
    (failure) => {
      const other: CleanupAction = {
        type: "dispositionSent",
        group: breadId,
        intent: { ...dispositionIntent, group: bread.group },
      };
      const state = run(
        other,
        failed("retryable"),
        dispositionSent,
        failed(failure, null, "Changed elsewhere"),
      );
      expect(state.request).toEqual({ kind: "idle" });
      expect(state.pendingDispositions[dairyId]).toBeUndefined();
      // Only the failed request's intent is released.
      expect(state.pendingDispositions[breadId]).toBeDefined();
      expect(state.error).toEqual({ view: null, message: "Changed elsewhere" });
    },
  );
});

describe("preview lifecycle", () => {
  it("freezes the intent while sent and releases it when captured", () => {
    const sent = previewing();
    expect(sent.pendingPreview).toBe(previewIntent);
    expect(sent.request).toEqual({ kind: "preview" });
    const captured = from(sent, { type: "previewCaptured" });
    expect(captured.pendingPreview).toBeUndefined();
    // Captured choices are editable again.
    expect(from(captured, toggled(bread)).selected[breadId]).toBe(bread);
  });

  it("keeps the pending preview after a retryable failure", () => {
    const state = from(previewing(), failed("retryable"));
    expect(state.pendingPreview).toBe(previewIntent);
    expect(isBusy(state)).toBe(false);
  });

  it.each<RequestFailure>(["conflict", "rejected"])(
    "releases the pending preview after a %s failure, unfreezing the choices",
    (failure) => {
      const state = from(previewing(), failed(failure));
      expect(state.pendingPreview).toBeUndefined();
      expect(isBusy(state)).toBe(false);
      // The selection survives and is editable again.
      expect(state.selected).toEqual({ [dairyId]: dairy });
      expect(from(state, toggled(bread)).selected[breadId]).toBe(bread);
    },
  );
});

describe("previewDiscarded", () => {
  const discarded: CleanupAction = { type: "previewDiscarded" };

  it("drops the pending preview between attempts and keeps the selection", () => {
    const state = from(previewing(), failed("retryable"), discarded);
    expect(state.pendingPreview).toBeUndefined();
    expect(state.selected).toEqual({ [dairyId]: dairy });
    // Choices are editable again.
    expect(from(state, toggled(bread)).selected[breadId]).toBe(bread);
  });

  it("is a no-op while the preview request is in flight", () => {
    const state = previewing();
    expect(from(state, discarded)).toBe(state);
  });

  it("is a no-op without a pending preview", () => {
    const state = run(toggled(dairy));
    expect(from(state, discarded)).toBe(state);
  });
});

describe("stalePreviewGroups", () => {
  const retrying = () => from(previewing(), failed("retryable"));

  it("is empty without a pending preview", () => {
    expect(stalePreviewGroups(run(toggled(dairy)), [bread])).toEqual([]);
  });

  it("is empty while every captured group is unchanged on the page", () => {
    expect(stalePreviewGroups(retrying(), page)).toEqual([]);
  });

  it("lists a captured group that left the page", () => {
    expect(stalePreviewGroups(retrying(), [bread])).toEqual([
      previewIntent.groups[0],
    ]);
  });

  it("lists a captured group whose disposition changed since it was selected", () => {
    const refetched = [{ ...dairy, dispositionVersion: 1 }, bread];
    expect(stalePreviewGroups(retrying(), refetched)).toEqual([
      previewIntent.groups[0],
    ]);
  });
});

describe("stepSent", () => {
  it("records the undo intent for its operation", () => {
    const state = run(undoSent);
    expect(state.undoIntents).toEqual({ "op-1": undoIntent });
    expect(state.request).toEqual({ kind: "undo", operationId: "op-1" });
  });

  it("leaves undo intents alone for a step without one", () => {
    const before = run(undoSent);
    const state = from(
      before,
      { type: "requestSettled" },
      { type: "stepSent", step: "apply", operationId: "op-2" },
    );
    expect(state.undoIntents).toBe(before.undoIntents);
    expect(state.request).toEqual({ kind: "apply", operationId: "op-2" });
  });

  it("clears a previous error", () => {
    const state = run(failed("retryable", "op-1"), {
      type: "stepSent",
      step: "cancel",
      operationId: "op-1",
    });
    expect(state.error).toBeUndefined();
  });

  // The server accepts only the frozen body once an undo has started, so a failure keeps it.
  it.each<RequestFailure>(["retryable", "conflict", "rejected"])(
    "keeps the undo intent after a %s failure without a code",
    (failure) => {
      const state = run(undoSent, failed(failure, "op-1"));
      expect(state.undoIntents["op-1"]).toBe(undoIntent);
      expect(undoReasonFor(state, "op-1")).toBe("Frozen reason");
      expect(state.request).toEqual({ kind: "idle" });
      expect(state.error).toEqual({ view: "op-1", message: "Failed" });
    },
  );

  it.each<RequestFailure>(["conflict", "rejected"])(
    "releases only that operation's undo intent after a %s failure with stale-undo-taxonomy",
    (failure) => {
      const state = run(
        { ...undoSent, operationId: "op-2" },
        { type: "requestSettled" },
        { type: "undoReasonTyped", operationId: "op-1", text: "Draft reason" },
        undoSent,
        failed(failure, "op-1", "Stale", STALE_UNDO_TAXONOMY),
      );
      expect(state.undoIntents["op-1"]).toBeUndefined();
      expect(state.undoIntents["op-2"]).toBe(undoIntent);
      // The field falls back to what was typed, so the undo can be rebuilt.
      expect(undoReasonFor(state, "op-1")).toBe("Draft reason");
      expect(state.error).toEqual({ view: "op-1", message: "Stale" });
    },
  );

  it("keeps the undo intent after a retryable failure even with stale-undo-taxonomy", () => {
    const state = run(
      undoSent,
      failed("retryable", "op-1", "Timed out", STALE_UNDO_TAXONOMY),
    );
    expect(state.undoIntents["op-1"]).toBe(undoIntent);
  });

  it("keeps the undo intent after a conflict with a different code", () => {
    const state = run(
      undoSent,
      failed("conflict", "op-1", "Moved on", "something-else"),
    );
    expect(state.undoIntents["op-1"]).toBe(undoIntent);
  });

  it("releases no other intent when a disposition conflict carries stale-undo-taxonomy", () => {
    const before = run(undoSent, { type: "requestSettled" });
    const state = from(
      before,
      dispositionSent,
      failed("conflict", null, "Odd", STALE_UNDO_TAXONOMY),
    );
    expect(state.undoIntents).toBe(before.undoIntents);
    expect(state.pendingDispositions[dairyId]).toBeUndefined();
  });

  it.each<RequestFailure>(["conflict", "rejected"])(
    "keeps every intent when an apply fails with %s",
    (failure) => {
      const before = run(undoSent, { type: "requestSettled" }, dispositionSent, {
        type: "requestSettled",
      });
      const state = from(
        before,
        { type: "stepSent", step: "apply", operationId: "op-1" },
        failed(failure, "op-1"),
      );
      expect(state.undoIntents).toBe(before.undoIntents);
      expect(state.pendingDispositions).toBe(before.pendingDispositions);
    },
  );
});

describe("operationOpened and requestSettled", () => {
  it("operationOpened clears the error", () => {
    const state = run(failed("retryable"), { type: "operationOpened" });
    expect(state.error).toBeUndefined();
  });

  it("operationOpened without an error returns the same state", () => {
    const state = run(toggled(dairy));
    expect(from(state, { type: "operationOpened" })).toBe(state);
  });

  it("requestSettled returns the request to idle", () => {
    const state = from(previewing(), { type: "requestSettled" });
    expect(state.request).toEqual({ kind: "idle" });
  });

  it("requestSettled is a no-op when already idle", () => {
    const state = run(toggled(dairy));
    expect(from(state, { type: "requestSettled" })).toBe(state);
  });
});

describe("selectors", () => {
  it("itemOffsetFor returns the page offset only for its own operation", () => {
    const state = run({
      type: "itemPageChanged",
      operationId: "op-1",
      offset: 100,
    });
    expect(itemOffsetFor(state, "op-1")).toBe(100);
    expect(itemOffsetFor(state, "op-2")).toBe(0);
    expect(itemOffsetFor(state, null)).toBe(0);
    expect(itemOffsetFor(initialCleanupState, "op-1")).toBe(0);
  });

  it("undoReasonFor shows the draft only for the operation it was typed for", () => {
    const state = run({
      type: "undoReasonTyped",
      operationId: "op-1",
      text: "Typo fix",
    });
    expect(undoReasonFor(state, "op-1")).toBe("Typo fix");
    expect(undoReasonFor(state, "op-2")).toBe("");
  });

  it("undoReasonFor prefers the frozen intent's reason over a draft", () => {
    const state = run(undoSent, { type: "requestSettled" }, {
      type: "undoReasonTyped",
      operationId: "op-1",
      text: "Something else",
    });
    expect(undoReasonFor(state, "op-1")).toBe("Frozen reason");
  });

  it("errorFor shows the error only in the view it was raised in", () => {
    const listError = run(failed("retryable", null, "List failed"));
    expect(errorFor(listError, null)).toBe("List failed");
    expect(errorFor(listError, "op-1")).toBe("");

    const opError = run(failed("retryable", "op-1", "Apply failed"));
    expect(errorFor(opError, "op-1")).toBe("Apply failed");
    expect(errorFor(opError, "op-2")).toBe("");
    expect(errorFor(opError, null)).toBe("");
    expect(errorFor(initialCleanupState, null)).toBe("");
  });

  it("previewChoices uses each group's own target, else the bulk target", () => {
    const state = run(
      { type: "targetChosen", group: dairyId, choice: choice("milk") },
      { type: "bulkTargetChosen", choice: choice("bakery") },
    );
    expect(previewChoices(state, page)).toEqual([
      { group: dairy.group, targetCategoryId: "milk" },
      { group: bread.group, targetCategoryId: "bakery" },
    ]);
  });

  it("previewChoices leaves a group without any target undefined", () => {
    expect(previewChoices(initialCleanupState, [dairy])).toEqual([
      { group: dairy.group, targetCategoryId: undefined },
    ]);
  });

  it("isBusy is true only while a request is in flight", () => {
    expect(isBusy(initialCleanupState)).toBe(false);
    expect(isBusy(previewing())).toBe(true);
    expect(isBusy(from(previewing(), { type: "requestSettled" }))).toBe(false);
  });
});
