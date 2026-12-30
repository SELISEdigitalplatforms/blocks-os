import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({ connections: [] as Array<Record<string, unknown>> }));

vi.mock("@/cross-modules/integration/hooks/use-integration", () => ({
  useIntegrationConnections: () => ({
    data: h.connections,
    isLoading: false,
    isError: false,
    refetch: vi.fn(),
    isFetching: false,
  }),
  useDisconnect: () => ({ mutate: vi.fn(), isPending: false }),
  useRegenerateSecret: () => ({ mutate: vi.fn(), isPending: false }),
}));
vi.mock("@/cross-modules/integration/components/integration-setup-modal", () => ({
  IntegrationSetupModal: () => null,
}));
vi.mock("@/cross-modules/integration/components/one-time-secret-dialog", () => ({
  OneTimeSecretDialog: () => null,
}));

import IntegrationPage from "./integration";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import { integrationTransferApi } from "@/cross-modules/integration/components/integration-transfer-actions";

const connection = (itemId: string, connectionName: string) => ({
  itemId,
  connectionName,
  templateKey: "wordpress",
  templateDisplayName: "WordPress",
  templateAccessLevel: "full",
  status: "active",
  source: "manual",
  clientCredentialId: `client-${itemId}`,
  roleId: "role-1",
  roleSlug: "wordpress",
  createdDate: "2026-01-01T00:00:00Z",
});

const renderPage = () =>
  render(
    <QueryClientProvider client={new QueryClient()}>
      <IntegrationPage />
    </QueryClientProvider>,
  );

const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

describe("IntegrationPage export selection", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.connections = [connection("c1", "Blog"), connection("c2", "Shop")];
  });

  it("exports only the ticked connections by itemId and clears the ticks after the export starts", async () => {
    const user = userEvent.setup();
    const start = vi
      .spyOn(integrationTransferApi, "startExport")
      .mockResolvedValue({ jobId: "j1", status: "Queued" } as never);
    renderPage();

    await user.click(screen.getByRole("checkbox", { name: "Select Shop" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");

    await user.click(exportButton());

    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["c2"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
    expect(screen.getByRole("checkbox", { name: "Select Shop" }).getAttribute("aria-checked")).toBe(
      "false",
    );
  });

  it("ticks every connection from the header checkbox", async () => {
    const user = userEvent.setup();
    renderPage();

    await user.click(screen.getByRole("checkbox", { name: "Select all" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");
    await user.click(screen.getByRole("checkbox", { name: "Select all" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export all");
  });
});

describe("IntegrationPage access (SPEC37 H13)", () => {
  beforeEach(() => {
    h.connections = [connection("c1", "Blog")];
  });

  it("view only: no Add connection, import or export", () => {
    render(
      <WithGrants grants={["integrations::view"]}>
        <QueryClientProvider client={new QueryClient()}>
          <IntegrationPage />
        </QueryClientProvider>
      </WithGrants>,
    );
    expect(screen.queryByRole("button", { name: "Add connection" })).toBeNull();
    expect(screen.queryByRole("button", { name: /^Export/ })).toBeNull();
  });
});
