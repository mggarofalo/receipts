import { screen } from "@testing-library/react";
import { renderWithProviders } from "@/test/test-utils";
import { YnabUnresolvedAlert } from "./YnabUnresolvedAlert";

const noEnvelope =
  /No envelope: Dish soap, Batteries\. Choose one from the envelope button under each item.s type\./;
const unmapped = /Unmapped envelopes: Household, Gifts\. Link them in/;

describe("YnabUnresolvedAlert", () => {
  it("renders nothing when everything resolved", () => {
    renderWithProviders(
      <YnabUnresolvedAlert itemsWithoutEnvelope={[]} unmappedEnvelopes={[]} />,
    );
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("renders nothing when the server reported neither list", () => {
    renderWithProviders(
      <YnabUnresolvedAlert
        itemsWithoutEnvelope={null}
        unmappedEnvelopes={undefined}
      />,
    );
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("sends items with no envelope to the item, not to YNAB Settings", () => {
    renderWithProviders(
      <YnabUnresolvedAlert
        itemsWithoutEnvelope={["Dish soap", "Batteries"]}
        unmappedEnvelopes={[]}
      />,
    );
    expect(screen.getByRole("alert")).toHaveTextContent(noEnvelope);
    expect(screen.queryByText(/Unmapped envelopes:/)).not.toBeInTheDocument();
    expect(
      screen.queryByRole("link", { name: "YNAB Settings" }),
    ).not.toBeInTheDocument();
  });

  it("sends unmapped envelopes to YNAB Settings", () => {
    renderWithProviders(
      <YnabUnresolvedAlert
        itemsWithoutEnvelope={[]}
        unmappedEnvelopes={["Household", "Gifts"]}
      />,
    );
    expect(screen.getByRole("alert")).toHaveTextContent(unmapped);
    expect(screen.queryByText(/No envelope:/)).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: "YNAB Settings" })).toHaveAttribute(
      "href",
      "/settings/ynab",
    );
  });

  it("shows both problems, each with its own fix", () => {
    renderWithProviders(
      <YnabUnresolvedAlert
        itemsWithoutEnvelope={["Dish soap", "Batteries"]}
        unmappedEnvelopes={["Household", "Gifts"]}
      />,
    );
    const alerts = screen.getAllByRole("alert");
    expect(alerts).toHaveLength(2);
    expect(alerts[0]).toHaveTextContent(noEnvelope);
    expect(alerts[1]).toHaveTextContent(unmapped);
  });
});
