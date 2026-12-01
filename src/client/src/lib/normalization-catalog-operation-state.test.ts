import {
  hasCatalogOperationUndoStarted,
  isCatalogOperationInProgress,
  isCatalogOperationPaused,
  isCatalogOperationStoppable,
  type CatalogOperationState,
} from "./normalization-catalog-operation-state";

// Expectations pin the literal lists the consumers used before the state table
// existed. Typing each table as a Record makes a new server state a compile error.
const cases = (table: Record<CatalogOperationState, boolean>) =>
  Object.entries(table) as [CatalogOperationState, boolean][];

describe("isCatalogOperationInProgress", () => {
  const expected: Record<CatalogOperationState, boolean> = {
    preview: false,
    applying: true,
    paused: false,
    undoing: true,
    undo_paused: false,
    completed: false,
    cancelled: false,
    undone: false,
    restored: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isCatalogOperationInProgress(state)).toBe(value);
  });

  it("treats an operation that has not loaded as not in progress", () => {
    expect(isCatalogOperationInProgress(undefined)).toBe(false);
  });
});

describe("isCatalogOperationPaused", () => {
  const expected: Record<CatalogOperationState, boolean> = {
    preview: false,
    applying: false,
    paused: true,
    undoing: false,
    undo_paused: true,
    completed: false,
    cancelled: false,
    undone: false,
    restored: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isCatalogOperationPaused(state)).toBe(value);
  });
});

describe("isCatalogOperationStoppable", () => {
  const expected: Record<CatalogOperationState, boolean> = {
    preview: true,
    applying: true,
    paused: true,
    undoing: true,
    undo_paused: true,
    completed: false,
    cancelled: false,
    undone: false,
    restored: false,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(isCatalogOperationStoppable(state)).toBe(value);
  });
});

describe("hasCatalogOperationUndoStarted", () => {
  const expected: Record<CatalogOperationState, boolean> = {
    preview: false,
    applying: false,
    paused: false,
    undoing: true,
    undo_paused: true,
    completed: false,
    cancelled: false,
    undone: true,
    restored: true,
  };

  it.each(cases(expected))("%s → %s", (state, value) => {
    expect(hasCatalogOperationUndoStarted(state)).toBe(value);
  });
});
