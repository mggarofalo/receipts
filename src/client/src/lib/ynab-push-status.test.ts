import {
  isPushAttemptCurrent,
  isUnsettledYnabSyncStatus,
  resolveYnabPushStatus,
  type YnabPushAttempt,
} from "./ynab-push-status";

const attempt: YnabPushAttempt = { operationStatus: "pending", receivedAt: 1000 };

describe("resolveYnabPushStatus", () => {
  it("returns the persisted status when there is no push attempt", () => {
    expect(
      resolveYnabPushStatus(undefined, { status: "synced", updatedAt: 2000 }),
    ).toBe("synced");
    expect(isPushAttemptCurrent(undefined, { status: "synced" })).toBe(false);
  });

  it("returns undefined when there is neither an attempt nor a persisted status", () => {
    expect(resolveYnabPushStatus(undefined, {})).toBeUndefined();
  });

  it.each([
    ["no persisted read yet", {}],
    ["a persisted status without a read time", { status: "synced" as const }],
    ["an older persisted read", { status: "synced" as const, updatedAt: 500 }],
    [
      "a persisted read at the same instant",
      { status: "synced" as const, updatedAt: 1000 },
    ],
    [
      "a newer read carrying no status for this receipt",
      { status: undefined, updatedAt: 2000 },
    ],
  ])("lets the push attempt win over %s", (_label, persisted) => {
    expect(isPushAttemptCurrent(attempt, persisted)).toBe(true);
    expect(resolveYnabPushStatus(attempt, persisted)).toBe("pending");
  });

  it("lets a persisted read that landed after the push response win", () => {
    const persisted = { status: "synced" as const, updatedAt: 2000 };

    expect(isPushAttemptCurrent(attempt, persisted)).toBe(false);
    expect(resolveYnabPushStatus(attempt, persisted)).toBe("synced");
  });
});

describe("isUnsettledYnabSyncStatus", () => {
  it.each([
    ["pending", true],
    ["unknown", true],
    ["synced", false],
    ["failed", false],
    ["notSynced", false],
    [undefined, false],
  ] as const)("%s → %s", (status, expected) => {
    expect(isUnsettledYnabSyncStatus(status)).toBe(expected);
  });
});
