# Design

## Decisions

- **Show what the server says (client).** `Login.tsx` reads `error_description` from the OAuth error body of a refused sign-in. The server already chooses the wording, including the deliberately identical text for an unknown email and a wrong password, so the client reveals nothing the response does not. *Alternative:* match the lockout text in the client. Rejected: it would duplicate the server's wording in a second place.
