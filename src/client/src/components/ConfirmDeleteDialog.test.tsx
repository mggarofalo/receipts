import { useState, type ComponentProps } from "react";
import { describe, it, expect, vi } from "vitest";
import { act, render, screen } from "@testing-library/react";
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

/** A caller like the bulk-delete cards: confirming clears the selection. */
function BulkDelete() {
  const [selected, setSelected] = useState(3);
  const [open, setOpen] = useState(true);
  return (
    <ConfirmDeleteDialog
      open={open}
      onOpenChange={setOpen}
      title="Delete Things"
      description={`Are you sure you want to delete ${selected} thing(s)?`}
      isPending={false}
      onConfirm={() => {
        setSelected(0);
        setOpen(false);
      }}
    />
  );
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

  it("keeps the confirmed count while it animates closed", async () => {
    // An exit animation keeps the content mounted after `open` turns false.
    // jsdom computes no animations, so report them for the dialog content.
    const computed = window.getComputedStyle.bind(window);
    const spy = vi
      .spyOn(window, "getComputedStyle")
      .mockImplementation((element, pseudo) => {
        const styles = computed(element, pseudo);
        if (element.getAttribute("role") !== "alertdialog") return styles;
        // Like the real enter/exit classes, the name follows data-state.
        return Object.create(styles, {
          animationName: {
            get: () =>
              element.getAttribute("data-state") === "closed" ? "exit" : "enter",
          },
        });
      });
    try {
      const user = userEvent.setup();
      render(<BulkDelete />);
      await user.click(screen.getByRole("button", { name: "Delete" }));

      const closing = screen.getByRole("alertdialog", { hidden: true });
      expect(closing).toHaveAttribute("data-state", "closed");
      expect(closing).toHaveTextContent(
        "Are you sure you want to delete 3 thing(s)?",
      );

      // jsdom has no AnimationEvent, so set the name on a plain event.
      const animationEnd = Object.assign(new Event("animationend"), {
        animationName: "exit",
      });
      act(() => {
        closing.dispatchEvent(animationEnd);
      });
      expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument();
    } finally {
      spy.mockRestore();
    }
  });
});
