import {
  historicalOperationPhase,
  type HistoricalOperationState,
} from "./historical-operation-state";

describe("historicalOperationPhase", () => {
  it.each<[HistoricalOperationState, "apply" | "undo" | "none", boolean]>([
    ["preview", "apply", true],
    ["applying", "apply", true],
    ["completed", "undo", false],
    ["cancelled", "undo", false],
    ["undoing", "undo", true],
    ["undone", "none", false],
  ])("%s offers %s and is active: %s", (state, next, active) => {
    expect(historicalOperationPhase(state)).toEqual({ next, active });
  });
});
