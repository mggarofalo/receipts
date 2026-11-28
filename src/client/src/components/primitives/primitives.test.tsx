import { describe, it, expect } from "vitest";
import { render, screen } from "@testing-library/react";
import { createRef } from "react";
import { EmptyState } from "./EmptyState";
import { Icon } from "./icons";
import { Kbd } from "./Kbd";
import { PageHead } from "./PageHead";
import { YnabChip } from "./YnabChip";

describe("Kbd", () => {
  it("renders a <kbd> with the kbd class and children", () => {
    render(<Kbd>K</Kbd>);
    const el = screen.getByText("K");
    expect(el.tagName).toBe("KBD");
    expect(el).toHaveClass("kbd");
  });

  it("forwards a ref and merges className", () => {
    const ref = createRef<HTMLElement>();
    render(
      <Kbd ref={ref} className="extra">
        ⌘
      </Kbd>,
    );
    expect(ref.current).toBeInstanceOf(HTMLElement);
    expect(ref.current).toHaveClass("kbd", "extra");
  });
});

describe("YnabChip", () => {
  it("renders the label for each status", () => {
    const { rerender } = render(<YnabChip status="synced" />);
    expect(screen.getByText("YNAB")).toBeInTheDocument();
    rerender(<YnabChip status="pending" />);
    expect(screen.getByText("Pending")).toBeInTheDocument();
    rerender(<YnabChip status="error" />);
    expect(screen.getByText("Error")).toBeInTheDocument();
    const { container } = render(<YnabChip status="none" />);
    expect(container.firstChild).toBeNull();
  });
});

describe("EmptyState", () => {
  it("renders the icon, title, body, and actions", () => {
    render(
      <EmptyState
        icon={Icon.Inbox}
        title="No receipts yet"
        body="Add your first receipt."
        actions={<button>New receipt</button>}
      />,
    );
    expect(screen.getByText("No receipts yet")).toBeInTheDocument();
    expect(screen.getByText("Add your first receipt.")).toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "New receipt" }),
    ).toBeInTheDocument();
  });
});

describe("PageHead", () => {
  it("renders the title and optional eyebrow", () => {
    render(<PageHead title="Receipts" sub="42 total" />);
    expect(
      screen.getByRole("heading", { name: "Receipts" }),
    ).toBeInTheDocument();
    expect(screen.getByText("42 total")).toBeInTheDocument();
  });
});

describe("Icon", () => {
  it("renders an svg with the design-system stroke width", () => {
    const { container } = render(<Icon.Dashboard data-testid="dash" />);
    const svg = container.querySelector("svg");
    expect(svg).not.toBeNull();
    expect(svg).toHaveAttribute("stroke-width", "1.6");
  });

  it("allows the stroke width to be overridden", () => {
    const { container } = render(<Icon.Search strokeWidth={2} />);
    expect(container.querySelector("svg")).toHaveAttribute("stroke-width", "2");
  });
});
