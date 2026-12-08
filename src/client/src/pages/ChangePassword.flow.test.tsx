vi.hoisted(() =>
  vi.stubEnv("VITE_API_URL", "http://local-change-password.test"),
);
import { cleanup, render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { http, HttpResponse } from "msw";
import { setupServer } from "msw/node";
import { AuthProvider } from "@/contexts/AuthContext";
import { RootLayout } from "@/components/RootLayout";
import { AppearanceProvider } from "@/contexts/AppearanceContext";
import { createAppQueryClient } from "@/lib/query-client";
import { clearTokens, setTokens } from "@/lib/auth";
import { ChangePassword } from "./ChangePassword";

function jwt(payload: Record<string, unknown>): string {
  const body = btoa(JSON.stringify(payload))
    .replace(/\+/g, "-")
    .replace(/\//g, "_")
    .replace(/=+$/, "");
  return `header.${body}.signature`;
}

const server = setupServer(
  http.post("*/api/auth/change-password", () =>
    HttpResponse.json({
      accessToken: jwt({
        sub: "u1",
        email: "jo@example.test",
        role: "User",
        v: 2,
      }),
      refreshToken: "refresh-2",
      expiresIn: 3600,
      mustResetPassword: false,
      tokenType: "Bearer",
      scope: "",
    }),
  ),
);
const clients: ReturnType<typeof createAppQueryClient>[] = [];
beforeAll(() => server.listen({ onUnhandledRequest: "error" }));
afterAll(() => server.close());
afterEach(() => {
  cleanup();
  clients.splice(0).forEach((c) => c.clear());
  server.resetHandlers();
  clearTokens();
});

// Storing the new tokens starts a new session, which remounts the app and its toaster. The
// confirmation has to appear in the remounted toaster, not the one that was discarded.
it("shows 'Password changed.' on the home page after the session remounts", async () => {
  setTokens(
    jwt({ sub: "u1", email: "jo@example.test", role: "User" }),
    "refresh-1",
  );
  render(
    <MemoryRouter initialEntries={["/change-password"]}>
      <AppearanceProvider>
        <AuthProvider
          queryClientFactory={() => {
            const client = createAppQueryClient();
            clients.push(client);
            return client;
          }}
        >
          <Routes>
            <Route element={<RootLayout />}>
              <Route path="/change-password" element={<ChangePassword />} />
              <Route path="/" element={<h1>Home page</h1>} />
            </Route>
          </Routes>
        </AuthProvider>
      </AppearanceProvider>
    </MemoryRouter>,
  );
  const user = userEvent.setup();
  await user.type(screen.getByLabelText(/^current password/i), "OldPass123");
  await user.type(screen.getByLabelText(/^new password/i), "NewPass456");
  await user.type(
    screen.getByLabelText(/^confirm new password/i),
    "NewPass456",
  );
  await user.click(screen.getByRole("button", { name: /change password/i }));

  expect(
    await screen.findByRole("heading", { name: "Home page" }),
  ).toBeInTheDocument();
  expect(await screen.findByText("Password changed.")).toBeInTheDocument();
});
