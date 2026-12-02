import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

vi.mock("@/modules/data/data-gateway/components/page-bar/data-gateway-sections", () => ({
  DataGatewaySections: () => <div data-testid="sections" />,
}));
vi.mock("@/modules/data/data-gateway/components/page-bar/data-gateway-utilities", () => ({
  DataGatewayUtilities: () => <div data-testid="utilities" />,
}));
vi.mock("@/modules/data/data-gateway/components/page-bar/endpoint-chip", () => ({
  EndpointChip: () => <div data-testid="endpoint" />,
}));
vi.mock("@/modules/data/data-gateway/components/page-bar/publish-control", () => ({
  PublishControl: () => <div data-testid="publish" />,
}));

import { DataGatewayPageBar } from "@/modules/data/data-gateway/components/page-bar/data-gateway-page-bar";

describe("DataGatewayPageBar", () => {
  it("gathers the sections, utilities and publish state", () => {
    render(<DataGatewayPageBar />);

    expect(screen.getByTestId("utilities")).toBeInTheDocument();
    expect(screen.getByTestId("publish")).toBeInTheDocument();
    expect(screen.getByTestId("sections")).toBeInTheDocument();
  });

  // The page header above names the page and carries the endpoint chip, so the bar starts with
  // the tabs: no title block reserving width in front of them.
  it("leaves the title and endpoint to the page header, with the tabs first", () => {
    const { container } = render(<DataGatewayPageBar />);

    expect(screen.queryByRole("heading", { name: "Data Gateway" })).not.toBeInTheDocument();
    expect(screen.queryByTestId("endpoint")).not.toBeInTheDocument();
    expect(container.firstElementChild?.firstElementChild).toBe(screen.getByTestId("sections"));
  });
});
