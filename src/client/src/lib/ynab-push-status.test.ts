import {
  describeYnabPush,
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

describe("describeYnabPush", () => {
  const pushed = (
    operationStatus: YnabPushAttempt["operationStatus"],
  ): YnabPushAttempt => ({ operationStatus, receivedAt: 1000 });

  it("describes the persisted status alone when there is no attempt", () => {
    expect(
      describeYnabPush(undefined, { status: "synced", updatedAt: 2000 }),
    ).toEqual({
      status: "synced",
      attemptSucceeded: false,
      attemptSuperseded: false,
    });
  });

  it("reports a current synced attempt as succeeded", () => {
    expect(describeYnabPush(pushed("synced"), {})).toEqual({
      status: "synced",
      attemptSucceeded: true,
      attemptSuperseded: false,
    });
  });

  it("keeps a synced attempt succeeded when a newer read confirms it", () => {
    expect(
      describeYnabPush(pushed("synced"), { status: "synced", updatedAt: 2000 }),
    ).toEqual({
      status: "synced",
      attemptSucceeded: true,
      attemptSuperseded: false,
    });
  });

  it("drops a synced attempt's success when a newer read contradicts it", () => {
    expect(
      describeYnabPush(pushed("synced"), { status: "failed", updatedAt: 2000 }),
    ).toEqual({
      status: "failed",
      attemptSucceeded: false,
      attemptSuperseded: false,
    });
  });

  it.each(["pending", "unknown", "failed", "notSynced"] as const)(
    "marks a %s attempt superseded once a newer read reports synced",
    (operationStatus) => {
      expect(
        describeYnabPush(pushed(operationStatus), {
          status: "synced",
          updatedAt: 2000,
        }),
      ).toEqual({
        status: "synced",
        attemptSucceeded: false,
        attemptSuperseded: true,
      });
    },
  );

  it("does not supersede an unsynced attempt while the synced read predates it", () => {
    expect(
      describeYnabPush(pushed("pending"), { status: "synced", updatedAt: 500 }),
    ).toEqual({
      status: "pending",
      attemptSucceeded: false,
      attemptSuperseded: false,
    });
  });

  it("does not supersede a failed attempt when a newer read reports notSynced", () => {
    expect(
      describeYnabPush(pushed("failed"), {
        status: "notSynced",
        updatedAt: 2000,
      }),
    ).toEqual({
      status: "notSynced",
      attemptSucceeded: false,
      attemptSuperseded: false,
    });
  });
});
