import { describe, expect, it } from "vitest";
import { classifyRequestFailure } from "./request-failure";

describe("classifyRequestFailure", () => {
  it.each([
    ["a 409 conflict", { status: 409, detail: "Changed" }, "conflict"],
    ["a 400 rejection", { status: 400, detail: "Bad" }, "rejected"],
    ["a 403 rejection", { status: 403 }, "rejected"],
    ["a 422 rejection", { status: 422, detail: "Invalid" }, "rejected"],
    ["a 408 timeout", { status: 408 }, "retryable"],
    ["a 500 server error", { status: 500 }, "retryable"],
    ["a 503 server error", { status: 503 }, "retryable"],
    ["a network Error", new TypeError("Failed to fetch"), "retryable"],
    ["a problem with no status", { title: "Oops" }, "retryable"],
    ["null", null, "retryable"],
    ["undefined", undefined, "retryable"],
  ])("classifies %s", (_label, error, expected) => {
    expect(classifyRequestFailure(error)).toBe(expected);
  });
});
