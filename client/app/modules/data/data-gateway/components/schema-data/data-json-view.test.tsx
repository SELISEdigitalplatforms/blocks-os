import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { TooltipProvider } from "@/components/ui-kits/tooltip/tooltip";
import { DataJsonView } from "@/modules/data/data-gateway/components/schema-data/data-json-view";

describe("DataJsonView", () => {
  it("renders each record with a 1-based index label", () => {
    render(
      <DataJsonView
        data={[
          { name: "Alice" },
          { name: "Bob" },
        ]}
      />,
    );
    expect(screen.getByText("#1")).toBeInTheDocument();
    expect(screen.getByText("#2")).toBeInTheDocument();
    // Plain JSON path (no PII) renders the raw values
    expect(screen.getByText(/"Alice"/)).toBeInTheDocument();
  });

  it("masks PII fields and hides their real value", () => {
    render(
      <TooltipProvider>
        <DataJsonView
          data={[{ name: "Alice", ssn: "123-45-6789" }]}
          piiFields={new Set(["ssn"])}
        />
      </TooltipProvider>,
    );
    // The real secret value must not appear anywhere
    expect(screen.queryByText(/123-45-6789/)).not.toBeInTheDocument();
    // The mask should be present
    expect(screen.getByText(/••••••••/)).toBeInTheDocument();
  });

  it("renders normally when the PII set is empty", () => {
    render(<DataJsonView data={[{ email: "x@y.z" }]} piiFields={new Set()} />);
    expect(screen.getByText(/"x@y.z"/)).toBeInTheDocument();
  });
});

// ---------------------------------------------------------------------------
// Hidden columns and no row menu (Data tab record actions)
// ---------------------------------------------------------------------------

describe("DataJsonView record actions", () => {
  it("H2: renders no row menu", () => {
    render(<DataJsonView data={[{ ItemId: "a1", name: "Alice" }]} />);
    expect(screen.queryByRole("button", { name: /Actions for row/ })).not.toBeInTheDocument();
    expect(screen.getAllByRole("button")).toHaveLength(1);
  });

  it("H12: hiddenColumns removes ItemId from the JSON keys", () => {
    const { container } = render(
      <DataJsonView data={[{ ItemId: "a1", name: "Alice" }]} hiddenColumns={new Set(["ItemId"])} />,
    );
    const text = container.querySelector("pre")!.textContent!;
    expect(JSON.parse(text)).toEqual({ name: "Alice" });
  });

  it("H12: hiddenColumns also applies on the PII-masked path", () => {
    const { container } = render(
      <TooltipProvider>
        <DataJsonView
          data={[{ ItemId: "a1", name: "Alice", ssn: "123-45-6789" }]}
          piiFields={new Set(["ssn"])}
          hiddenColumns={new Set(["ItemId"])}
        />
      </TooltipProvider>,
    );
    const text = container.querySelector("pre")!.textContent!;
    expect(text).not.toContain("ItemId");
    expect(text).not.toContain("a1");
    expect(text).toContain('"name": "Alice"');
  });

  it("keeps ItemId when hiddenColumns is empty", () => {
    const { container } = render(
      <DataJsonView data={[{ ItemId: "a1" }]} hiddenColumns={new Set()} />,
    );
    expect(JSON.parse(container.querySelector("pre")!.textContent!)).toEqual({ ItemId: "a1" });
  });
});
