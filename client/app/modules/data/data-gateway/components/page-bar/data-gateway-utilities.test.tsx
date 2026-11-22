import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { MemoryRouter } from "react-router";

const navigateMock = vi.fn();

vi.mock("react-router", async () => {
  const actual = await vi.importActual<typeof import("react-router")>("react-router");
  return { ...actual, useNavigate: () => navigateMock };
});
vi.mock("@seliseblocks/genesis-os", async () => ({
  ...(await vi.importActual<typeof import("@seliseblocks/genesis-os")>("@seliseblocks/genesis-os")),
  useProjectStore: () => ({ selectedProject: { tenantId: "t1" } }),
}));
vi.mock("@/modules/data/hooks/use-scoped-path", () => ({
  useOsSecretManagementUrl: () => "http://os/app/p-1/secret-management/data-gateway",
}));
vi.mock("@/lib/runtime-env", () => ({
  getRuntimeEnv: (key: string) =>
    key === "BLOCKS_PUBLIC_API_BASE_URL" ? "https://api.test" : "http://console",
}));
vi.mock("@/modules/data/data-gateway/components/export-schema/export-schema-modal", () => ({
  default: () => <div data-testid="export-modal" />,
}));
vi.mock("@/modules/data/data-gateway/components/import-schema-modal", () => ({
  default: () => <div data-testid="import-modal" />,
}));

import { DataGatewayUtilities } from "@/modules/data/data-gateway/components/page-bar/data-gateway-utilities";

function renderUtilities(path = "/dg") {
  render(
    <MemoryRouter initialEntries={[path]}>
      <DataGatewayUtilities />
    </MemoryRouter>,
  );
}

/** The wide-screen row and the narrow-screen menu both render; pick the buttons. */
const utilityButton = (name: RegExp) =>
  screen.getAllByRole("button", { name }).at(-1)!;

describe("DataGatewayUtilities", () => {
  beforeEach(() => navigateMock.mockReset());

  it("offers the four gateway utilities as icon buttons", () => {
    renderUtilities();

    ["API Docs", "Import", "Export", "Configure"].forEach((label) => {
      expect(screen.getByRole("button", { name: label })).toBeInTheDocument();
    });
  });

  // Playground and Analytics used to sit in this menu. They are section tabs
  // now, so a destination has exactly one home.
  it("carries no navigation to sections", () => {
    renderUtilities();

    expect(screen.queryByRole("button", { name: /Playground/ })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Analytics/ })).not.toBeInTheDocument();
  });

  it("opens the swagger UI in a new tab from API Docs", async () => {
    const user = userEvent.setup();
    const openSpy = vi.spyOn(window, "open").mockImplementation(() => null);
    renderUtilities();

    await user.click(utilityButton(/API Docs/));

    expect(openSpy).toHaveBeenCalledWith(
      "https://api.test/data/v4/swagger/index.html?urls.primaryName=data",
      "_blank",
    );
    openSpy.mockRestore();
  });

  it("opens the Blocks OS data-gateway config page in a new tab from Configure", async () => {
    const user = userEvent.setup();
    const openSpy = vi.spyOn(window, "open").mockImplementation(() => null);
    renderUtilities();

    await user.click(utilityButton(/Configure/));

    expect(openSpy).toHaveBeenCalledWith(
      "http://os/app/p-1/secret-management/data-gateway",
      "_blank",
    );
    expect(navigateMock).not.toHaveBeenCalled();
    openSpy.mockRestore();
  });

  it("opens the import modal on demand", async () => {
    const user = userEvent.setup();
    renderUtilities();

    expect(screen.queryByTestId("import-modal")).not.toBeInTheDocument();
    await user.click(utilityButton(/Import/));
    expect(await screen.findByTestId("import-modal")).toBeInTheDocument();
  });
});
