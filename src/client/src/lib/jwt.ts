/**
 * Decodes a JWT's payload without verifying it; the server stays the authority.
 * The payload is base64url (RFC 7515): `-` and `_` instead of `+` and `/`, no
 * padding, UTF-8 JSON. Returns null for anything that is not a readable JWT.
 */
export function decodeJwtPayload(token: string): unknown {
  try {
    const parts = token.split(".");
    if (parts.length !== 3) return null;
    const base64 = parts[1].replace(/-/g, "+").replace(/_/g, "/");
    const padded = base64.padEnd(Math.ceil(base64.length / 4) * 4, "=");
    const bytes = Uint8Array.from(atob(padded), (character) => character.charCodeAt(0));
    return JSON.parse(new TextDecoder().decode(bytes));
  } catch {
    return null;
  }
}
