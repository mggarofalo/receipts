# Design

## Decisions

- **Navigate on success (client).** With the `mustResetPassword` guard gone, nothing moved a user off the page after a forced reset; the page now navigates to `/` itself once the change succeeds. *Alternative:* keep the page in place and show an inline success message. Rejected: after a forced reset the user's next step is the app, and one behaviour for both cases is simpler.
- **Cancel only when voluntary.** A required reset must not offer a way past it (ProtectedRoute would send the user back anyway), so the Cancel link appears only when no reset is required.
