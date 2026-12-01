import { useState } from "react";
import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { renderWithProviders } from "@/test/test-utils";
import "@/test/setup-combobox-polyfills";
import { ItemEnvelopeChip, OccasionChip } from "./BudgetChoices";

beforeAll(() => {
  Element.prototype.hasPointerCapture ??= () => false;
  Element.prototype.setPointerCapture ??= () => {};
  Element.prototype.releasePointerCapture ??= () => {};
});

const envelopes = [
  { id: "env-groceries", name: "Groceries", isActive: true },
  { id: "env-gifts", name: "Gifts", isActive: true },
  { id: "env-old", name: "Old budget", isActive: false },
];

const occasions = [
  { id: "occ-birthday", name: "Birthday", isActive: true },
  { id: "occ-trip", name: "Beach trip", isActive: false },
];

describe("OccasionChip", () => {
  it("is hidden when no occasion is active and none is stored", () => {
    renderWithProviders(
      <OccasionChip
        occasions={[{ id: "occ-trip", name: "Beach trip", isActive: false }]}
        value={null}
        onChange={vi.fn()}
      />,
    );
    expect(
      screen.queryByRole("button", { name: "Add occasion" }),
    ).not.toBeInTheDocument();
  });

  it("offers the active occasions and reports a choice", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <OccasionChip occasions={occasions} value={null} onChange={onChange} />,
    );
    await user.click(screen.getByRole("button", { name: "Add occasion" }));
    expect(
      screen.queryByRole("menuitemradio", { name: "Beach trip" }),
    ).not.toBeInTheDocument();
    await user.click(screen.getByRole("menuitemradio", { name: "Birthday" }));
    expect(onChange).toHaveBeenCalledWith("occ-birthday");
  });

  it("names the chosen occasion and removes it", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <OccasionChip
        occasions={occasions}
        value="occ-birthday"
        onChange={onChange}
      />,
    );
    expect(
      screen.getByRole("button", { name: "Occasion: Birthday" }),
    ).toBeVisible();
    await user.click(screen.getByRole("button", { name: "Remove occasion" }));
    expect(onChange).toHaveBeenCalledWith(null);
  });

  it("returns focus to the chip after removing the occasion", async () => {
    const user = userEvent.setup();
    function Harness() {
      const [value, setValue] = useState<string | null>("occ-birthday");
      return (
        <OccasionChip occasions={occasions} value={value} onChange={setValue} />
      );
    }
    renderWithProviders(<Harness />);

    await user.click(screen.getByRole("button", { name: "Remove occasion" }));

    expect(
      screen.queryByRole("button", { name: "Remove occasion" }),
    ).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Add occasion" })).toHaveFocus();
  });

  it("still shows a stored archived occasion", () => {
    renderWithProviders(
      <OccasionChip
        occasions={occasions}
        value="occ-trip"
        onChange={vi.fn()}
      />,
    );
    expect(
      screen.getByRole("button", { name: "Occasion: Beach trip" }),
    ).toBeVisible();
    expect(
      screen.getByRole("button", { name: "Remove occasion" }),
    ).toBeVisible();
  });
});

describe("ItemEnvelopeChip", () => {
  const chip = (name: string) =>
    screen.getByRole("button", { name: `Envelope for Milk: ${name}` });

  it("names the envelope in effect", () => {
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId="env-groceries"
        override={null}
        onChange={vi.fn()}
        itemLabel="Milk"
      />,
    );
    expect(chip("Groceries")).toHaveTextContent("Groceries");
  });

  it("says so when the item has no envelope", () => {
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId={null}
        override={null}
        onChange={vi.fn()}
        itemLabel="Milk"
      />,
    );
    expect(chip("No envelope")).toHaveTextContent("No envelope");
  });

  it("reads Automatic while the envelope is not known yet", () => {
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId={undefined}
        override={null}
        onChange={vi.fn()}
        itemLabel="Milk"
      />,
    );
    expect(chip("Automatic")).toHaveTextContent("Automatic");
  });

  it("does not invent a name for an envelope it cannot find", () => {
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId="env-missing"
        override={null}
        onChange={vi.fn()}
        itemLabel="Milk"
      />,
    );
    expect(chip("Unknown envelope")).toBeVisible();
  });

  it("offers Automatic and the active envelopes, and reports a choice", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId="env-groceries"
        override={null}
        onChange={onChange}
        itemLabel="Milk"
      />,
    );
    await user.click(chip("Groceries"));

    // The item follows its type, so Automatic is checked, not Groceries.
    expect(
      screen.getByRole("menuitemradio", { name: "Automatic (from item type)" }),
    ).toHaveAttribute("aria-checked", "true");
    expect(
      screen.getByRole("menuitemradio", { name: "Groceries" }),
    ).toHaveAttribute("aria-checked", "false");
    expect(
      screen.queryByRole("menuitemradio", { name: "Old budget" }),
    ).not.toBeInTheDocument();
    await user.click(screen.getByRole("menuitemradio", { name: "Gifts" }));

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith("env-gifts");
  });

  it("returns an overridden item to automatic", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId="env-gifts"
        override="env-gifts"
        onChange={onChange}
        itemLabel="Milk"
      />,
    );
    await user.click(chip("Gifts"));
    expect(
      screen.getByRole("menuitemradio", { name: "Gifts" }),
    ).toHaveAttribute("aria-checked", "true");
    await user.click(
      screen.getByRole("menuitemradio", { name: "Automatic (from item type)" }),
    );

    expect(onChange).toHaveBeenCalledWith(null);
  });

  it("keeps an archived override visible but not choosable", async () => {
    const user = userEvent.setup();
    const onChange = vi.fn();
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId="env-old"
        override="env-old"
        onChange={onChange}
        itemLabel="Milk"
      />,
    );
    await user.click(chip("Old budget"));

    const archived = screen.getByRole("menuitemradio", { name: "Old budget" });
    expect(archived).toHaveAttribute("aria-checked", "true");
    expect(archived).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByRole("menuitemradio", { name: "Gifts" })).toBeVisible();
  });

  it("cannot be opened while disabled", () => {
    renderWithProviders(
      <ItemEnvelopeChip
        envelopes={envelopes}
        envelopeId="env-groceries"
        override={null}
        onChange={vi.fn()}
        itemLabel="Milk"
        disabled
      />,
    );
    expect(chip("Groceries")).toBeDisabled();
  });
});
