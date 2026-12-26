import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { mockHttpClientFactory } from "@/test-utils/__mocks__";
import { createWrapper } from "@/test-utils/test-providers/query-client";
import { http } from "@/lib/http/http-client";
import { makeWebhook } from "../../test-utils/__mocks__";

const h = vi.hoisted(() => ({
  navigate: vi.fn(),
  setAddOpen: vi.fn(),
  addOpen: false,
}));

vi.mock("@/lib/http/http-client", () => mockHttpClientFactory());
vi.mock("react-router", async (importOriginal) => ({
  ...(await importOriginal<typeof import("react-router")>()),
  useNavigate: () => h.navigate,
}));
vi.mock("@seliseblocks/genesis-os/hooks", () => ({
  useScopedPath: () => (path: string) => `/app/proj/${path}`,
}));
vi.mock("nuqs", () => ({
  parseAsBoolean: { withDefault: () => ({}) },
  useQueryState: () => [h.addOpen, h.setAddOpen],
}));
vi.mock("../../components/webhook-form-dialog", () => ({
  WebhookFormDialog: ({ open }: { open: boolean }) => (open ? <div>Add webhook form</div> : null),
}));

import { WebhooksPage } from "./webhooks-page";
import { WithGrants } from "@/test-utils/test-providers/feature-access";
import {
  WebhookTransferActions,
  webhookTransferApi,
} from "../../components/webhook-transfer-actions";

/** The page with the header's Import and Export, which the Secrets & Configs layout shows above it. */
const renderWithHeader = () => {
  const Wrapper = createWrapper();
  return render(
    <Wrapper>
      <MemoryRouter>
        <WebhookTransferActions />
        <WebhooksPage />
      </MemoryRouter>
    </Wrapper>,
  );
};

const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

const renderPage = () => {
  const Wrapper = createWrapper();
  return render(
    <Wrapper>
      <MemoryRouter>
        <WebhooksPage />
      </MemoryRouter>
    </Wrapper>,
  );
};

describe("WebhooksPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.addOpen = false;
  });

  it("shows name, endpoint host and path, action count and status, never the query string", async () => {
    vi.mocked(http.get).mockResolvedValue([
      makeWebhook({ url: "https://crm.acme.com/hooks/blocks?token=abc" }),
    ]);
    renderPage();

    expect(await screen.findByText("CRM sync")).toBeTruthy();
    expect(screen.getByText("crm.acme.com/hooks/blocks")).toBeTruthy();
    expect(screen.getByText("3 actions")).toBeTruthy();
    expect(screen.getByText("iam.user.created, iam.user.updated +1")).toBeTruthy();
    expect(screen.getByText("Active")).toBeTruthy();
    expect(screen.queryByText(/token=abc/)).toBeNull();
  });

  it("filters by name, URL or action name and shows a no-match text", async () => {
    const user = userEvent.setup();
    vi.mocked(http.get).mockResolvedValue([
      makeWebhook({ id: "a", name: "CRM sync" }),
      makeWebhook({
        id: "b",
        name: "Billing",
        url: "https://pay.example.org/in",
        actions: ["billing.invoice.paid"],
      }),
    ]);
    renderPage();
    const input = await screen.findByPlaceholderText("Search webhooks");

    await user.type(input, "INVOICE");
    await waitFor(() => expect(screen.queryByText("CRM sync")).toBeNull());
    expect(screen.getByText("Billing")).toBeTruthy();

    await user.clear(input);
    await user.type(input, "acme");
    await waitFor(() => expect(screen.queryByText("Billing")).toBeNull());
    expect(screen.getByText("CRM sync")).toBeTruthy();

    await user.clear(input);
    await user.type(input, "zzz");
    expect(await screen.findByText("No webhooks match your search.")).toBeTruthy();
    expect(screen.queryByText("No webhooks yet")).toBeNull();

    await user.clear(input);
    expect(await screen.findByText("CRM sync")).toBeTruthy();
    expect(screen.getByText("Billing")).toBeTruthy();
  });

  it("keeps the empty state, without a search box, when there are no webhooks", async () => {
    vi.mocked(http.get).mockResolvedValue([]);
    renderPage();

    expect(await screen.findByText("No webhooks yet")).toBeTruthy();
    expect(screen.queryByPlaceholderText("Search webhooks")).toBeNull();
  });

  it("flags a failing webhook and one the system turned off", async () => {
    vi.mocked(http.get).mockResolvedValue([
      makeWebhook({ id: "a", name: "Failing", consecutiveFailures: 4 }),
      makeWebhook({
        id: "b",
        name: "Stopped",
        isActive: false,
        disabledReason: "too_many_failures",
      }),
    ]);
    renderPage();

    expect(await screen.findByText("4 failed")).toBeTruthy();
    expect(screen.getByText("Turned off after errors")).toBeTruthy();
    expect(screen.getByText("Off")).toBeTruthy();
  });

  it("shows the turn-off reason, not the failure count, for a webhook the system turned off", async () => {
    vi.mocked(http.get).mockResolvedValue([
      makeWebhook({
        id: "b",
        name: "Stopped",
        isActive: false,
        disabledReason: "too_many_failures",
        consecutiveFailures: 10,
      }),
    ]);
    renderPage();

    expect(await screen.findByText("Turned off after errors")).toBeTruthy();
    expect(screen.queryByText("10 failed")).toBeNull();
    expect(screen.getByText("Off")).toBeTruthy();
  });

  it("opens the details of a webhook when its row is clicked", async () => {
    vi.mocked(http.get).mockResolvedValue([makeWebhook({ id: "wh 1" })]);
    renderPage();

    await userEvent.click(await screen.findByText("3 actions"));

    expect(h.navigate).toHaveBeenCalledWith("/app/proj/secret-management/webhooks/wh%201");
  });

  it("offers adding the first webhook when there are none", async () => {
    vi.mocked(http.get).mockResolvedValue([]);
    renderPage();

    await userEvent.click(await screen.findByRole("button", { name: "Add webhook" }));

    expect(h.setAddOpen).toHaveBeenCalledWith(true);
  });

  it("shows the add form when the header button asked for it", async () => {
    h.addOpen = true;
    vi.mocked(http.get).mockResolvedValue([makeWebhook()]);
    renderPage();

    expect(await screen.findByText("Add webhook form")).toBeTruthy();
  });

  it("exports only the ticked webhooks by id and clears the ticks after the export starts", async () => {
    const user = userEvent.setup();
    const start = vi
      .spyOn(webhookTransferApi, "startExport")
      .mockResolvedValue({ jobId: "j1", status: "Queued" } as never);
    vi.mocked(http.get).mockResolvedValue([
      makeWebhook({ id: "a", name: "CRM sync" }),
      makeWebhook({ id: "b", name: "Billing" }),
    ]);
    renderWithHeader();

    await user.click(await screen.findByRole("checkbox", { name: "Select Billing" }));
    expect(h.navigate).not.toHaveBeenCalled();
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");

    await user.click(exportButton());

    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["b"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
    expect(
      screen.getByRole("checkbox", { name: "Select Billing" }).getAttribute("aria-checked"),
    ).toBe("false");
  });

  it("ticks every shown webhook from the header checkbox and keeps the ticks across a search", async () => {
    const user = userEvent.setup();
    vi.mocked(http.get).mockResolvedValue([
      makeWebhook({ id: "a", name: "CRM sync" }),
      makeWebhook({ id: "b", name: "Billing", url: "https://pay.example.org/in" }),
    ]);
    renderWithHeader();

    await user.click(await screen.findByRole("checkbox", { name: "Select all" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");

    await user.type(screen.getByPlaceholderText("Search webhooks"), "pay");
    await waitFor(() => expect(screen.queryByText("CRM sync")).toBeNull());
    await user.click(screen.getByRole("checkbox", { name: "Select all" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");
  });
});

describe("WebhooksPage access (SPEC37 H13)", () => {
  it("view only: no Add webhook in the empty state", async () => {
    vi.mocked(http.get).mockResolvedValue([]);
    const Wrapper = createWrapper();
    render(
      <WithGrants grants={["webhooks::view"]}>
        <Wrapper>
          <MemoryRouter>
            <WebhooksPage />
          </MemoryRouter>
        </Wrapper>
      </WithGrants>,
    );
    expect(await screen.findByText("No webhooks yet")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Add webhook" })).toBeNull();
  });
});
