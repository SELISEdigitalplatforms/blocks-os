import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import { ImportValuePair } from "@/components/import-review";

describe("ImportValuePair", () => {
  it("shows both sides under their titles", () => {
    render(<ImportValuePair mine="String" incoming="Int" />);
    expect(screen.getByText("Mine (here now)")).toBeInTheDocument();
    expect(screen.getByText("Incoming (file)")).toBeInTheDocument();
    expect(screen.getByText("String")).toBeInTheDocument();
    expect(screen.getByText("Int")).toBeInTheDocument();
  });

  it("shows not set for a missing side", () => {
    render(<ImportValuePair mine={null} incoming={undefined} />);
    expect(screen.getAllByText("not set")).toHaveLength(2);
  });
});
