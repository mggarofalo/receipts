import type { components } from "@/generated/api";

/** The server's ceremony states plus the one the client adds after a local disconnect. */
export type ChatGptSignInState =
  | components["schemas"]["ChatGptSignInResponseState"]
  | "disconnected";

// `satisfies` makes this exhaustive: a new server state fails to compile here.
const awaitingUser = {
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
} satisfies Record<ChatGptSignInState, boolean>;

/** This client's ceremony is open: the server is starting it or waiting on the user. */
export function isChatGptSignInAwaitingUser(
  state: ChatGptSignInState,
): boolean {
  return awaitingUser[state];
}
