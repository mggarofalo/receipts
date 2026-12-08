/**
 * A success message that has to outlive a session change. Storing new tokens starts a new session
 * version, which remounts the app and its toaster, so a toast raised just before that is lost.
 * The page sets the message instead, and RootLayout shows it once its new toaster has mounted.
 */
let pending: string | null = null;

export function setPendingToast(message: string): void {
  pending = message;
}

export function consumePendingToast(): string | null {
  const message = pending;
  pending = null;
  return message;
}
