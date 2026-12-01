import { describe, expect, it } from "vitest";
import { decodeJwtPayload } from "./jwt";

describe("decodeJwtPayload", () => {
  it("decodes an unpadded base64url payload that uses - and _", () => {
    // {"sub":"alice","n":10,"name":"Zoë ~?>"}: its encoding contains both - and _.
    const token = "e30.eyJzdWIiOiJhbGljZSIsIm4iOjEwLCJuYW1lIjoiWm_DqyB-Pz4ifQ.sig";

    expect(decodeJwtPayload(token)).toEqual({ sub: "alice", n: 10, name: "Zoë ~?>" });
  });

  it("decodes a plain base64 payload", () => {
    expect(decodeJwtPayload(`e30.${btoa('{"sub":"bob"}')}.sig`)).toEqual({ sub: "bob" });
  });

  it.each([
    ["not a JWT", "opaque-token"],
    ["two segments", "e30.e30"],
    ["invalid base64", "e30.!!!.sig"],
    ["payload that is not JSON", `e30.${btoa("not json")}.sig`],
  ])("returns null for %s", (_case, token) => {
    expect(decodeJwtPayload(token)).toBeNull();
  });
});
