import type { CategoryChoice } from "@/lib/category-paths";
import {
  cleanupReducer,
  errorFor,
  groupId,
  initialCleanupState,
  isBusy,
  itemOffsetFor,
  MAX_SELECTED_GROUPS,
  previewChoices,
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

const dairy = row("Dairy");
const bread = row("Bread");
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

const toggled = (group: Group): CleanupAction => ({
  type: "groupToggled",
  group,
});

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
});

describe("groupToggled", () => {
  it("selects an unselected group and deselects a selected one", () => {
    const selected = run(toggled(dairy));
    expect(selected.selected).toEqual({ [dairyId]: dairy });
    expect(from(selected, toggled(dairy)).selected).toEqual({});
  });

  it(`stops adding groups at ${MAX_SELECTED_GROUPS}`, () => {
    const rows = Array.from({ length: MAX_SELECTED_GROUPS + 1 }, (_, i) =>
      row(`Group ${i}`),
    );
    const state = run(...rows.map(toggled));
    expect(Object.keys(state.selected)).toHaveLength(MAX_SELECTED_GROUPS);
    expect(state.selected[groupId(rows[MAX_SELECTED_GROUPS].group)]).toBe(
      undefined,
    );
    // Deselecting still works at the cap.
    const fewer = from(state, toggled(rows[0]));
    expect(Object.keys(fewer.selected)).toHaveLength(MAX_SELECTED_GROUPS - 1);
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
      visible: [dairy, bread],
    });
    expect(Object.keys(state.selected).sort()).toEqual(
      [dairyId, breadId].sort(),
    );
  });

  it("clears the visible groups when all are selected", () => {
    const state = run(toggled(dairy), toggled(bread), {
      type: "visiblePageToggled",
      visible: [dairy, bread],
    });
    expect(state.selected).toEqual({});
  });

  it("respects the selection cap", () => {
    const rows = Array.from({ length: MAX_SELECTED_GROUPS + 5 }, (_, i) =>
      row(`Group ${i}`),
    );
    const state = run({ type: "visiblePageToggled", visible: rows });
    expect(Object.keys(state.selected)).toHaveLength(MAX_SELECTED_GROUPS);
  });

  it("does nothing for an empty page", () => {
    const state = run(toggled(dairy));
    expect(
      from(state, { type: "visiblePageToggled", visible: [] }).selected,
    ).toEqual({ [dairyId]: dairy });
  });

  it("is ignored while a preview is pending", () => {
    const state = previewing();
    expect(
      from(state, { type: "visiblePageToggled", visible: [dairy, bread] }),
    ).toBe(state);
  });
});

describe("disposition lifecycle", () => {
  const sent: CleanupAction = {
    type: "dispositionSent",
    group: dairyId,
    intent: dispositionIntent,
  };

  it("stores the intent, marks the request in flight and clears the error", () => {
    const state = run(
      { type: "requestFailed", view: null, message: "Old failure" },
      sent,
    );
    expect(state.pendingDispositions).toEqual({ [dairyId]: dispositionIntent });
    expect(state.request).toEqual({ kind: "disposition", group: dairyId });
    expect(state.error).toBeUndefined();
    expect(isBusy(state)).toBe(true);
  });

  it("forgets the intent and the group's selection once saved", () => {
    const state = run(toggled(dairy), toggled(bread), sent, {
      type: "dispositionSaved",
      group: dairyId,
    });
    expect(state.pendingDispositions).toEqual({});
    expect(state.selected).toEqual({ [breadId]: bread });
  });

  it("keeps the pending intent after a failure so a retry resends it", () => {
    const state = run(sent, {
      type: "requestFailed",
      view: null,
      message: "Connection lost",
    });
    expect(state.request).toEqual({ kind: "idle" });
    expect(state.pendingDispositions[dairyId]).toBe(dispositionIntent);
    expect(state.error).toEqual({ view: null, message: "Connection lost" });
  });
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

  it("keeps the pending preview after a failure", () => {
    const state = from(previewing(), {
      type: "requestFailed",
      view: null,
      message: "Timed out",
    });
    expect(state.pendingPreview).toBe(previewIntent);
    expect(isBusy(state)).toBe(false);
  });
});

describe("stepSent", () => {
  it("records the undo intent for its operation", () => {
    const state = run({
      type: "stepSent",
      step: "undo",
      operationId: "op-1",
      undo: undoIntent,
    });
    expect(state.undoIntents).toEqual({ "op-1": undoIntent });
    expect(state.request).toEqual({ kind: "undo", operationId: "op-1" });
  });

  it("leaves undo intents alone for a step without one", () => {
    const before = run({
      type: "stepSent",
      step: "undo",
      operationId: "op-1",
      undo: undoIntent,
    });
    const state = from(
      before,
      { type: "requestSettled" },
      { type: "stepSent", step: "apply", operationId: "op-2" },
    );
    expect(state.undoIntents).toBe(before.undoIntents);
    expect(state.request).toEqual({ kind: "apply", operationId: "op-2" });
  });

  it("clears a previous error", () => {
    const state = run(
      { type: "requestFailed", view: "op-1", message: "Failed" },
      { type: "stepSent", step: "cancel", operationId: "op-1" },
    );
    expect(state.error).toBeUndefined();
  });
});

describe("operationOpened and requestSettled", () => {
  it("operationOpened clears the error", () => {
    const state = run(
      { type: "requestFailed", view: null, message: "Failed" },
      { type: "operationOpened" },
    );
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
    const state = run(
      { type: "stepSent", step: "undo", operationId: "op-1", undo: undoIntent },
      { type: "requestSettled" },
      { type: "undoReasonTyped", operationId: "op-1", text: "Something else" },
    );
    expect(undoReasonFor(state, "op-1")).toBe("Frozen reason");
  });

  it("errorFor shows the error only in the view it was raised in", () => {
    const listError = run({
      type: "requestFailed",
      view: null,
      message: "List failed",
    });
    expect(errorFor(listError, null)).toBe("List failed");
    expect(errorFor(listError, "op-1")).toBe("");

    const opError = run({
      type: "requestFailed",
      view: "op-1",
      message: "Apply failed",
    });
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
    expect(previewChoices(state, [dairy, bread])).toEqual([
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
