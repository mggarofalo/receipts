import { screen } from "@testing-library/react";
import { Route, Routes } from "react-router";
import { renderWithProviders } from "@/test/test-utils";
import { ChangePassword } from "./ChangePassword";

vi.mock("@/hooks/usePageTitle", () => ({
  usePageTitle: vi.fn(),
}));

const mockChangePassword = vi.fn();

vi.mock("@/hooks/useAuth", () => ({
  useAuth: vi.fn(() => ({
    user: { email: "test@example.com" },
    mustResetPassword: true,
    changePassword: mockChangePassword,
  })),
}));

describe("ChangePassword", () => {
  it("renders the change password heading when user must reset", () => {
    renderWithProviders(<ChangePassword />);
    expect(
      screen.getByRole("heading", { name: /change password/i }),
    ).toBeInTheDocument();
  });

  it("renders current password, new password, and confirm password fields", () => {
    renderWithProviders(<ChangePassword />);
    expect(screen.getByLabelText(/^current password/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/^new password/i)).toBeInTheDocument();
    expect(screen.getByLabelText(/^confirm new password/i)).toBeInTheDocument();
  });

  it("renders the change password submit button", () => {
    renderWithProviders(<ChangePassword />);
    expect(
      screen.getByRole("button", { name: /change password/i }),
    ).toBeInTheDocument();
  });

  it("shows description text about password requirement", () => {
    renderWithProviders(<ChangePassword />);
    expect(screen.getByText(/required before continuing/i)).toBeInTheDocument();
  });

  it("redirects to /login when user is null", async () => {
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: null,
      mustResetPassword: false,
      changePassword: vi.fn(),
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(<ChangePassword />, { route: "/change-password" });
    // Navigate replaces with /login — the component renders nothing visible
    expect(
      screen.queryByRole("heading", { name: /change password/i }),
    ).not.toBeInTheDocument();
  });

  it("shows the form to a signed-in user who does not need a reset", async () => {
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: { email: "test@example.com" } as ReturnType<typeof useAuth>["user"],
      mustResetPassword: false,
      changePassword: vi.fn(),
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(<ChangePassword />, { route: "/change-password" });
    expect(
      screen.getByRole("heading", { name: /change password/i }),
    ).toBeInTheDocument();
    expect(screen.getByText("Choose a new password")).toBeInTheDocument();
    expect(
      screen.queryByText(/required before continuing/i),
    ).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Cancel" })).toHaveAttribute(
      "href",
      "/",
    );
  });

  it("offers no Cancel link when a reset is required", async () => {
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: { email: "test@example.com" } as ReturnType<typeof useAuth>["user"],
      mustResetPassword: true,
      changePassword: vi.fn(),
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(<ChangePassword />);
    expect(screen.getByText(/required before continuing/i)).toBeInTheDocument();
    expect(
      screen.queryByRole("link", { name: "Cancel" }),
    ).not.toBeInTheDocument();
  });

  it.each([true, false])(
    "goes home and confirms after a successful change (reset required: %s)",
    async (mustResetPassword) => {
      const user = (
        await import("@testing-library/user-event")
      ).default.setup();
      const { toast } = await import("sonner");
      const success = vi.spyOn(toast, "success").mockImplementation(() => "");
      const { useAuth } = await import("@/hooks/useAuth");
      vi.mocked(useAuth).mockReturnValue({
        user: { email: "test@example.com" } as ReturnType<
          typeof useAuth
        >["user"],
        mustResetPassword,
        changePassword: vi.fn().mockResolvedValue(undefined),
        login: vi.fn(),
        logout: vi.fn(),
        isLoading: false,
      });

      renderWithProviders(
        <Routes>
          <Route path="/change-password" element={<ChangePassword />} />
          <Route path="/" element={<h1>Home page</h1>} />
        </Routes>,
        { route: "/change-password" },
      );
      await user.type(
        screen.getByLabelText(/^current password/i),
        "OldPass123",
      );
      await user.type(screen.getByLabelText(/^new password/i), "NewPass456");
      await user.type(
        screen.getByLabelText(/^confirm new password/i),
        "NewPass456",
      );
      await user.click(
        screen.getByRole("button", { name: /change password/i }),
      );

      expect(
        await screen.findByRole("heading", { name: "Home page" }),
      ).toBeInTheDocument();
      expect(success).toHaveBeenCalledWith("Password changed.");
      success.mockRestore();
    },
  );

  it("stays on the page when the change fails", async () => {
    const user = (await import("@testing-library/user-event")).default.setup();
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: { email: "test@example.com" } as ReturnType<typeof useAuth>["user"],
      mustResetPassword: false,
      changePassword: vi.fn().mockRejectedValue(new Error("fail")),
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(
      <Routes>
        <Route path="/change-password" element={<ChangePassword />} />
        <Route path="/" element={<h1>Home page</h1>} />
      </Routes>,
      { route: "/change-password" },
    );
    await user.type(screen.getByLabelText(/^current password/i), "OldPass123");
    await user.type(screen.getByLabelText(/^new password/i), "NewPass456");
    await user.type(
      screen.getByLabelText(/^confirm new password/i),
      "NewPass456",
    );
    await user.click(screen.getByRole("button", { name: /change password/i }));

    expect(
      await screen.findByText(/failed to change password/i),
    ).toBeInTheDocument();
    expect(
      screen.queryByRole("heading", { name: "Home page" }),
    ).not.toBeInTheDocument();
  });

  it("calls changePassword on successful form submission", async () => {
    const user = (await import("@testing-library/user-event")).default.setup();
    const mockChangePassword = vi.fn().mockResolvedValue(undefined);
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: { email: "test@example.com" } as ReturnType<typeof useAuth>["user"],
      mustResetPassword: true,
      changePassword: mockChangePassword,
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(<ChangePassword />);
    await user.type(screen.getByLabelText(/^current password/i), "OldPass123");
    await user.type(screen.getByLabelText(/^new password/i), "NewPass456");
    await user.type(
      screen.getByLabelText(/^confirm new password/i),
      "NewPass456",
    );
    await user.click(screen.getByRole("button", { name: /change password/i }));

    await vi.waitFor(() => {
      expect(mockChangePassword).toHaveBeenCalledWith(
        "OldPass123",
        "NewPass456",
      );
    });
  });

  it("shows error alert on failed form submission", async () => {
    const user = (await import("@testing-library/user-event")).default.setup();
    const mockChangePassword = vi.fn().mockRejectedValue(new Error("fail"));
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: { email: "test@example.com" } as ReturnType<typeof useAuth>["user"],
      mustResetPassword: true,
      changePassword: mockChangePassword,
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(<ChangePassword />);
    await user.type(screen.getByLabelText(/^current password/i), "OldPass123");
    await user.type(screen.getByLabelText(/^new password/i), "NewPass456");
    await user.type(
      screen.getByLabelText(/^confirm new password/i),
      "NewPass456",
    );
    await user.click(screen.getByRole("button", { name: /change password/i }));

    expect(
      await screen.findByText(/failed to change password/i),
    ).toBeInTheDocument();
  });

  it("shows backend error_description when available", async () => {
    const user = (await import("@testing-library/user-event")).default.setup();
    const backendError = {
      error: "invalid_request",
      error_description:
        "Passwords must have at least one uppercase ('A'-'Z').",
    };
    const mockChangePassword = vi.fn().mockRejectedValue(backendError);
    const { useAuth } = await import("@/hooks/useAuth");
    vi.mocked(useAuth).mockReturnValue({
      user: { email: "test@example.com" } as ReturnType<typeof useAuth>["user"],
      mustResetPassword: true,
      changePassword: mockChangePassword,
      login: vi.fn(),
      logout: vi.fn(),
      isLoading: false,
    });

    renderWithProviders(<ChangePassword />);
    await user.type(screen.getByLabelText(/^current password/i), "OldPass123");
    await user.type(screen.getByLabelText(/^new password/i), "weakpass");
    await user.type(
      screen.getByLabelText(/^confirm new password/i),
      "weakpass",
    );
    await user.click(screen.getByRole("button", { name: /change password/i }));

    expect(
      await screen.findByText(
        "Passwords must have at least one uppercase ('A'-'Z').",
      ),
    ).toBeInTheDocument();
  });
});
