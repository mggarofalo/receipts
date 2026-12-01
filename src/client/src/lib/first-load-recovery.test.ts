import {
  FIRST_LOAD_RECOVERY_POLL_MS,
  firstLoadRecoveryInterval,
} from "./first-load-recovery";

type State = Parameters<typeof firstLoadRecoveryInterval>[0];

const failed = (error: unknown, errorUpdateCount = 1): State => ({
  status: "error",
  error,
  errorUpdateCount,
});

describe("firstLoadRecoveryInterval", () => {
  it("does not poll while the first read is still pending", () => {
    expect(
      firstLoadRecoveryInterval({
        status: "pending",
        error: null,
        errorUpdateCount: 0,
      }),
    ).toBe(false);
  });

  it.each<[string, unknown]>([
    ["a 503 problem", { status: 503, detail: "Unavailable" }],
    ["a 500 problem", { status: 500, detail: "Server error" }],
    ["a 408 problem", { status: 408, detail: "Timeout" }],
    ["a 429 problem", { status: 429, detail: "Too many requests" }],
    ["a problem with no status", { title: "Something went wrong" }],
    ["a thrown network error", new TypeError("Failed to fetch")],
    ["a plain Error", new Error("Operation unavailable")],
  ])("rereads after %s", (_, error) => {
    expect(firstLoadRecoveryInterval(failed(error))).toBe(
      FIRST_LOAD_RECOVERY_POLL_MS,
    );
  });

  it.each([404, 403, 400])("settles on a permanent %i", (status) => {
    expect(
      firstLoadRecoveryInterval(failed({ status, detail: "No" })),
    ).toBe(false);
  });

  it.each<[number, number | false]>([
    [1, FIRST_LOAD_RECOVERY_POLL_MS],
    [2, FIRST_LOAD_RECOVERY_POLL_MS],
    [3, FIRST_LOAD_RECOVERY_POLL_MS],
    [4, false],
    [5, false],
  ])(
    "after %i recorded failures polls at %s",
    (errorUpdateCount, interval) => {
      expect(
        firstLoadRecoveryInterval(
          failed({ status: 503, detail: "Unavailable" }, errorUpdateCount),
        ),
      ).toBe(interval);
    },
  );
});
