import {
  isChatGptSignInAwaitingUser,
  type ChatGptSignInState,
} from "./chatgpt-sign-in-state";

describe("isChatGptSignInAwaitingUser", () => {
  // Pins the literal ["starting", "waiting"] list useChatGptSignIn used before
  // the state table existed. A new server state is a compile error here.
  const expected: Record<ChatGptSignInState, boolean> = {
    starting: true,
    waiting: true,
    success: false,
    cancelled: false,
    expired: false,
    rejected: false,
    busy: false,
    reconnect: false,
    restart: false,
    disconnected: false,
  };

  it.each(Object.entries(expected) as [ChatGptSignInState, boolean][])(
    "%s → %s",
    (state, value) => {
      expect(isChatGptSignInAwaitingUser(state)).toBe(value);
    },
  );
});
