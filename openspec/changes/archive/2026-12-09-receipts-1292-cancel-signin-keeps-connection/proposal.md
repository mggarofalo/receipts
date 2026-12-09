## Why
A sign-in or reconnect fenced the ChatGPT connection before the device flow began. Cancelling it, or a failed or expired attempt, still unbound the credentials, cancelled ready suggestion runs with `context_changed`, turned off post-save suggestions and fenced open catalog operations. The owner lost a working connection and its pending work by backing out of a reconnect.

## What Changes
- A sign-in pauses the connection instead of fencing it: status is busy and no queued run starts, but nothing is cancelled or unbound.
- A successful sign-in fences and binds as before.
- An attempt that ends without success lifts the pause with no fence when the saved credentials are unchanged. When they changed or cannot be read, it fences and unbinds as before.
- The cancel copy no longer says credentials may have been saved.

## Impact
- Affected specs: `chatgpt-connection`
- Affected code: `ChatGptDeviceSignIn`, `NormalizationAiService` (connection change), the normalization worker's claim, `ChatGptSignIn.tsx`
