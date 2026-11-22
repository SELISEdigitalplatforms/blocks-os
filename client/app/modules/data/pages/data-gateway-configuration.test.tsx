import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";

vi.mock("@/modules/data/data-gateway/components/page-bar", () => ({
  DataGatewayPageBar: () => <div data-testid="page-bar" />,
}));
vi.mock("@/cross-modules/data-gateway/pages/data-gateway/data-gateway-contents", () => ({
  DataGatewayContents: () => <form data-testid="configuration-form" />,
}));

import DataGatewayConfigurationPage from "@/modules/data/pages/data-gateway-configuration";

describe("/data-gateway/configuration", () => {
  it("shows the configuration form under the Data Gateway bar", () => {
    render(<DataGatewayConfigurationPage />);

    expect(screen.getByTestId("page-bar")).toBeInTheDocument();
    expect(screen.getByTestId("configuration-form")).toBeInTheDocument();
  });
});
