import type { MergeCardsConflict } from "@/hooks/useCards";
import {
  conflictResolution,
  initialMergeCardsDialogState,
  isBusy,
  isMerging,
  isTargetLocked,
  mergeCardsDialogReducer,
  type MergeCardsDialogAction,
  type MergeCardsDialogState,
} from "./merge-cards-dialog-state";

const conflict: MergeCardsConflict = {
  conflict: true,
  message: "conflict",
  conflicts: [
    { accountId: "srcA", accountName: "Src A", ynabBudgetId: "b", ynabAccountId: "y1", ynabAccountName: "YA" },
    { accountId: "srcB", accountName: "Src B", ynabBudgetId: "b", ynabAccountId: "y2", ynabAccountName: "YB" },
  ],
};

function from(state: MergeCardsDialogState, ...actions: MergeCardsDialogAction[]): MergeCardsDialogState {
  return actions.reduce(mergeCardsDialogReducer, state);
}

function run(...actions: MergeCardsDialogAction[]): MergeCardsDialogState {
  return from(initialMergeCardsDialogState, ...actions);
}

const existingTarget: MergeCardsDialogAction[] = [
  { type: "targetAccountChanged", accountId: "a1" },
];
const newTarget: MergeCardsDialogAction[] = [
  { type: "targetModeChanged", mode: "new" },
  { type: "newAccountNameChanged", name: "Fresh" },
];

/** An existing-target merge that came back with a conflict. */
function resolving(): MergeCardsDialogState {
  return run(
    ...existingTarget,
    { type: "submitStarted", createsTarget: false },
    { type: "mergeConflicted", conflict, targetAccountId: "a1" },
  );
}

/** A conflict resubmit in flight, with "srcA" chosen as the winner. */
function resubmitting(): MergeCardsDialogState {
  return from(
    resolving(),
    { type: "winnerChosen", accountId: "srcA" },
    { type: "submitStarted", createsTarget: false },
  );
}

function preparing(): MergeCardsDialogState {
  return run(...newTarget, { type: "submitStarted", createsTarget: true });
}

function merging(): MergeCardsDialogState {
  return run(...existingTarget, { type: "submitStarted", createsTarget: false });
}

describe("selectors", () => {
  it("reports nothing busy, merging or locked when idle", () => {
    const state = initialMergeCardsDialogState;
    expect(isBusy(state)).toBe(false);
    expect(isMerging(state)).toBe(false);
    expect(conflictResolution(state)).toBeNull();
    expect(isTargetLocked(state)).toBe(false);
  });

  it("is busy but not merging while the target is prepared", () => {
    const state = preparing();
    expect(isBusy(state)).toBe(true);
    expect(isMerging(state)).toBe(false);
    expect(isTargetLocked(state)).toBe(false);
  });

  it("is busy and merging, without a lock, for a first merge", () => {
    const state = merging();
    expect(isBusy(state)).toBe(true);
    expect(isMerging(state)).toBe(true);
    expect(conflictResolution(state)).toBeNull();
    expect(isTargetLocked(state)).toBe(false);
  });

  it("exposes the resolution and locks the target while resolving a conflict", () => {
    const state = resolving();
    expect(isBusy(state)).toBe(false);
    expect(isMerging(state)).toBe(false);
    expect(conflictResolution(state)).toEqual({ conflict, winnerAccountId: null });
    expect(isTargetLocked(state)).toBe(true);
  });

  it("keeps the resolution and the lock while its resubmit is in flight", () => {
    const state = resubmitting();
    expect(isBusy(state)).toBe(true);
    expect(isMerging(state)).toBe(true);
    expect(conflictResolution(state)).toEqual({ conflict, winnerAccountId: "srcA" });
    expect(isTargetLocked(state)).toBe(true);
  });
});

describe("target edits", () => {
  it("applies mode, account and name changes while idle", () => {
    const state = run(
      { type: "targetModeChanged", mode: "new" },
      { type: "targetAccountChanged", accountId: "a1" },
      { type: "newAccountNameChanged", name: "Fresh" },
    );
    expect(state).toMatchObject({ targetMode: "new", targetAccountId: "a1", newAccountName: "Fresh" });
  });

  it("applies target edits while a first merge is in flight, which is not locked", () => {
    const state = from(merging(), { type: "targetAccountChanged", accountId: "a2" });
    expect(state.targetAccountId).toBe("a2");
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["resolving a conflict", resolving],
    ["resubmitting a conflict", resubmitting],
  ])("ignores every target edit while %s", (_, build) => {
    const pinned = build();
    for (const action of [
      { type: "targetModeChanged", mode: "new" },
      { type: "targetAccountChanged", accountId: "a2" },
      { type: "newAccountNameChanged", name: "Other" },
    ] satisfies MergeCardsDialogAction[]) {
      expect(mergeCardsDialogReducer(pinned, action)).toBe(pinned);
    }
  });
});

describe("cardsIncluded", () => {
  it("adds cards without duplicates, keeping first-seen order", () => {
    const state = run(
      { type: "cardsIncluded", cardIds: ["c3", "c4"] },
      { type: "cardsIncluded", cardIds: ["c4", "c5", "c5"] },
    );
    expect(state.includedCardIds).toEqual(["c3", "c4", "c5"]);
  });

  it("is accepted while a conflict is pinned", () => {
    const state = from(resolving(), { type: "cardsIncluded", cardIds: ["c3"] });
    expect(state.includedCardIds).toEqual(["c3"]);
  });
});

describe("winnerChosen", () => {
  it("records the winner while resolving a conflict", () => {
    const state = from(resolving(), { type: "winnerChosen", accountId: "srcB" });
    expect(state.submission).toEqual({
      phase: "resolvingConflict",
      resolution: { conflict, winnerAccountId: "srcB" },
    });
  });

  it("changes the winner while its resubmit is in flight", () => {
    const state = from(resubmitting(), { type: "winnerChosen", accountId: "srcB" });
    expect(state.submission).toEqual({
      phase: "merging",
      resolution: { conflict, winnerAccountId: "srcB" },
    });
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["idle", () => initialMergeCardsDialogState],
    ["preparingTarget", preparing],
    ["merging without a resolution", merging],
  ])("is ignored when %s", (_, build) => {
    const state = build();
    expect(mergeCardsDialogReducer(state, { type: "winnerChosen", accountId: "srcA" })).toBe(state);
  });
});

describe("dialogReset", () => {
  it("returns an idle dialog to its initial state", () => {
    const state = run(
      ...newTarget,
      { type: "cardsIncluded", cardIds: ["c3"] },
      { type: "dialogReset" },
    );
    expect(state).toEqual(initialMergeCardsDialogState);
  });

  it("clears a pinned conflict back to idle and unpins the target", () => {
    const state = from(resolving(), { type: "dialogReset" });
    expect(state.submission).toEqual({ phase: "idle" });
    expect(state.targetAccountId).toBe("");
    expect(isTargetLocked(state)).toBe(false);
  });

  it("keeps the created account so the component can still release it", () => {
    const state = from(
      resolving(),
      { type: "accountCreated", account: { id: "new-1", name: "Fresh" } },
      { type: "dialogReset" },
    );
    expect(state.createdAccount).toEqual({ id: "new-1", name: "Fresh" });
  });

  it("keeps preparingTarget and the created account, but resets the inputs", () => {
    const state = from(
      preparing(),
      { type: "accountCreated", account: { id: "new-1", name: "Fresh" } },
      { type: "dialogReset" },
    );
    expect(state.submission).toEqual({ phase: "preparingTarget" });
    expect(state.createdAccount).toEqual({ id: "new-1", name: "Fresh" });
    expect(state).toMatchObject({ targetMode: "existing", newAccountName: "", includedCardIds: [] });
    expect(isBusy(state)).toBe(true);
  });

  it("keeps the identity of a dialog that is already pristine", () => {
    const state = initialMergeCardsDialogState;
    expect(mergeCardsDialogReducer(state, { type: "dialogReset" })).toBe(state);
  });

  it("keeps the identity of a reset dialog whose target is still being prepared", () => {
    const state = from(preparing(), { type: "dialogReset" });
    expect(mergeCardsDialogReducer(state, { type: "dialogReset" })).toBe(state);
  });

  it("resets the inputs of a first merge in flight, but keeps it merging", () => {
    const before = merging();
    const state = from(before, { type: "dialogReset" });
    expect(state).toMatchObject({ targetMode: "existing", targetAccountId: "", newAccountName: "", includedCardIds: [] });
    // A merge with no resolution has nothing to drop, so the attempt itself is untouched.
    expect(state.submission).toBe(before.submission);
    expect(isBusy(state)).toBe(true);
    expect(isMerging(state)).toBe(true);
  });

  it("resets the inputs of a conflict resubmit in flight and drops its resolution", () => {
    const state = from(resubmitting(), { type: "dialogReset" });
    expect(state).toMatchObject({ targetMode: "existing", targetAccountId: "", newAccountName: "", includedCardIds: [] });
    expect(state.submission).toEqual({ phase: "merging", resolution: null });
    expect(conflictResolution(state)).toBeNull();
    expect(isTargetLocked(state)).toBe(false);
    expect(isBusy(state)).toBe(true);
    expect(isMerging(state)).toBe(true);
  });

  it("lets a reset conflict resubmit end in idle, not back in the old conflict", () => {
    const state = from(resubmitting(), { type: "dialogReset" }, { type: "attemptEnded" });
    expect(state.submission).toEqual({ phase: "idle" });
    expect(isTargetLocked(state)).toBe(false);
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["a first merge", merging],
    ["a conflict resubmit", resubmitting],
  ])("keeps the created account while %s is in flight", (_, build) => {
    const state = from(
      build(),
      { type: "accountCreated", account: { id: "new-1", name: "Fresh" } },
      { type: "dialogReset" },
    );
    expect(state.createdAccount).toEqual({ id: "new-1", name: "Fresh" });
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["a first merge", merging],
    ["a conflict resubmit", resubmitting],
  ])("keeps the identity of a reset dialog while %s is in flight", (_, build) => {
    const state = from(build(), { type: "dialogReset" });
    expect(mergeCardsDialogReducer(state, { type: "dialogReset" })).toBe(state);
  });
});

describe("submitStarted", () => {
  it("goes from idle to preparingTarget when the target must be created", () => {
    expect(preparing().submission).toEqual({ phase: "preparingTarget" });
  });

  it("goes from idle straight to merging for an existing target", () => {
    expect(merging().submission).toEqual({ phase: "merging", resolution: null });
  });

  it("resubmits a conflict as a merge that carries its resolution", () => {
    expect(resubmitting().submission).toEqual({
      phase: "merging",
      resolution: { conflict, winnerAccountId: "srcA" },
    });
  });

  it("ignores a conflict resubmit that would create a target", () => {
    const state = resolving();
    expect(mergeCardsDialogReducer(state, { type: "submitStarted", createsTarget: true })).toBe(state);
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["preparingTarget", preparing],
    ["merging", merging],
    ["merging with a resolution", resubmitting],
  ])("ignores a second submit while %s", (_, build) => {
    const state = build();
    expect(mergeCardsDialogReducer(state, { type: "submitStarted", createsTarget: false })).toBe(state);
    expect(mergeCardsDialogReducer(state, { type: "submitStarted", createsTarget: true })).toBe(state);
  });
});

describe("mergeDispatched", () => {
  it("moves a prepared target into merging", () => {
    expect(from(preparing(), { type: "mergeDispatched" }).submission).toEqual({
      phase: "merging",
      resolution: null,
    });
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["idle", () => initialMergeCardsDialogState],
    ["merging", merging],
    ["merging with a resolution", resubmitting],
    ["resolvingConflict", resolving],
  ])("is ignored when %s", (_, build) => {
    const state = build();
    expect(mergeCardsDialogReducer(state, { type: "mergeDispatched" })).toBe(state);
  });
});

describe("mergeConflicted", () => {
  it("pins a new-account merge to the account it was sent to", () => {
    const state = run(
      ...newTarget,
      { type: "submitStarted", createsTarget: true },
      { type: "accountCreated", account: { id: "new-1", name: "Fresh" } },
      { type: "mergeDispatched" },
      { type: "mergeConflicted", conflict, targetAccountId: "new-1" },
    );
    expect(state.targetMode).toBe("existing");
    expect(state.targetAccountId).toBe("new-1");
    expect(state.submission).toEqual({
      phase: "resolvingConflict",
      resolution: { conflict, winnerAccountId: null },
    });
    expect(state.createdAccount).toEqual({ id: "new-1", name: "Fresh" });
  });

  it("keeps the winner a conflicted resubmit was sent with", () => {
    const again: MergeCardsConflict = { ...conflict, message: "again" };
    const state = from(resubmitting(), { type: "mergeConflicted", conflict: again, targetAccountId: "a1" });
    expect(state.submission).toEqual({
      phase: "resolvingConflict",
      resolution: { conflict: again, winnerAccountId: "srcA" },
    });
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["idle", () => initialMergeCardsDialogState],
    ["preparingTarget", preparing],
    ["resolvingConflict", resolving],
  ])("is ignored when %s", (_, build) => {
    const state = build();
    expect(
      mergeCardsDialogReducer(state, { type: "mergeConflicted", conflict, targetAccountId: "x" }),
    ).toBe(state);
  });
});

describe("mergeSucceeded", () => {
  it.each<[string, () => MergeCardsDialogState]>([
    ["a first merge", merging],
    ["a conflict resubmit", resubmitting],
  ])("returns %s to idle and drops any resolution", (_, build) => {
    const state = from(build(), { type: "mergeSucceeded" });
    expect(state.submission).toEqual({ phase: "idle" });
    expect(isTargetLocked(state)).toBe(false);
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["idle", () => initialMergeCardsDialogState],
    ["preparingTarget", preparing],
    ["resolvingConflict", resolving],
  ])("is ignored when %s", (_, build) => {
    const state = build();
    expect(mergeCardsDialogReducer(state, { type: "mergeSucceeded" })).toBe(state);
  });
});

describe("attemptEnded", () => {
  it("returns an abandoned preparation to idle", () => {
    expect(from(preparing(), { type: "attemptEnded" }).submission).toEqual({ phase: "idle" });
  });

  it("returns a failed first merge to idle", () => {
    expect(from(merging(), { type: "attemptEnded" }).submission).toEqual({ phase: "idle" });
  });

  it("returns a failed resubmit to the conflict rather than forgetting it", () => {
    expect(from(resubmitting(), { type: "attemptEnded" }).submission).toEqual({
      phase: "resolvingConflict",
      resolution: { conflict, winnerAccountId: "srcA" },
    });
  });

  it.each<[string, () => MergeCardsDialogState]>([
    ["idle", () => initialMergeCardsDialogState],
    ["resolvingConflict", resolving],
  ])("is ignored when %s", (_, build) => {
    const state = build();
    expect(mergeCardsDialogReducer(state, { type: "attemptEnded" })).toBe(state);
  });
});

describe("created account", () => {
  it("records the account the dialog created", () => {
    const state = run({ type: "accountCreated", account: { id: "new-1", name: "Fresh" } });
    expect(state.createdAccount).toEqual({ id: "new-1", name: "Fresh" });
  });

  it("tracks a rename of the created account", () => {
    const state = run(
      { type: "accountCreated", account: { id: "new-1", name: "Fresh" } },
      { type: "accountRenamed", name: "Corrected" },
    );
    expect(state.createdAccount).toEqual({ id: "new-1", name: "Corrected" });
  });

  it("ignores a rename when nothing was created", () => {
    const state = initialMergeCardsDialogState;
    expect(mergeCardsDialogReducer(state, { type: "accountRenamed", name: "X" })).toBe(state);
  });

  it("forgets the account once released", () => {
    const state = run(
      { type: "accountCreated", account: { id: "new-1", name: "Fresh" } },
      { type: "createdAccountReleased" },
    );
    expect(state.createdAccount).toBeNull();
  });

  it("ignores a release when nothing was created", () => {
    const state = initialMergeCardsDialogState;
    expect(mergeCardsDialogReducer(state, { type: "createdAccountReleased" })).toBe(state);
  });
});

it("throws on an unknown action", () => {
  expect(() =>
    mergeCardsDialogReducer(
      initialMergeCardsDialogState,
      { type: "bogus" } as unknown as MergeCardsDialogAction,
    ),
  ).toThrow(/Unknown merge dialog action/);
});
