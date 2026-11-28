import type { ComponentProps } from "react";
import { describe, it, expect, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { ConfirmDeleteDialog } from "./ConfirmDeleteDialog";

function renderDialog(
  overrides: Partial<ComponentProps<typeof ConfirmDeleteDialog>> = {},
) {
  const props = {
    open: true,
    onOpenChange: vi.fn(),
    title: "Delete Things",
    description: "Are you sure you want to delete 2 thing(s)?",
    isPending: false,
    onConfirm: vi.fn(),
    ...overrides,
  };
  render(<ConfirmDeleteDialog {...props} />);
  return props;
}

describe("ConfirmDeleteDialog", () => {
  it("renders an alert dialog named by its title with the description", () => {
    renderDialog();
    const dialog = screen.getByRole("alertdialog", { name: "Delete Things" });
    expect(dialog).toHaveAccessibleDescription(
      "Are you sure you want to delete 2 thing(s)?",
    );
  });

  it("renders nothing when closed", () => {
    renderDialog({ open: false });
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument();
  });

  it("calls onConfirm when Delete is clicked", async () => {
    const user = userEvent.setup();
    const props = renderDialog();
    await user.click(screen.getByRole("button", { name: "Delete" }));
    expect(props.onConfirm).toHaveBeenCalledTimes(1);
  });

  it("asks to close when Cancel is clicked, without confirming", async () => {
    const user = userEvent.setup();
    const props = renderDialog();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    expect(props.onOpenChange).toHaveBeenCalledWith(false);
    expect(props.onConfirm).not.toHaveBeenCalled();
  });

  it("disables the confirm button while the delete is pending", () => {
    renderDialog({ isPending: true });
    expect(screen.getByRole("button", { name: /deleting/i })).toBeDisabled();
  });
});
