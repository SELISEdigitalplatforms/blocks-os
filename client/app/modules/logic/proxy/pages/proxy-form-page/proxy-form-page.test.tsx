import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter, Route, Routes } from "react-router";
import { BREADCRUMB_CUSTOM_TITLES } from "@/constants/breadcrumb-custom-title";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

vi.mock("@/modules/logic/proxy/services", async () => ({
  proxyService: (await import("@/modules/logic/proxy/test-support/mock-proxy-service")).mockProxyService,
}));

import { proxyService } from "@/modules/logic/proxy/services";
import { ProxyFormPage } from "@/modules/logic/proxy/pages/proxy-form-page/proxy-form-page";

const mockProxyService = proxyService as unknown as { resetMockStore: () => void };

describe("ProxyFormPage", () => {
  beforeEach(() => {
    mockProxyService.resetMockStore();
  });

  it("renders create and edit modes", async () => {
    const create = renderWithProviders(
      <MemoryRouter initialEntries={["/proxy/new"]}>
        <Routes>
          <Route path="/proxy/new" element={<ProxyFormPage mode="create" />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(screen.getByRole("heading", { name: "Create Proxy" })).toBeTruthy();
    create.unmount();

    renderWithProviders(
      <MemoryRouter initialEntries={["/proxy/p1/edit"]}>
        <Routes>
          <Route path="/proxy/:proxyId/edit" element={<ProxyFormPage mode="edit" />} />
        </Routes>
      </MemoryRouter>,
    );

    expect(await screen.findByRole("heading", { name: "Edit Proxy" })).toBeTruthy();
    expect(screen.getByDisplayValue("Stripe Payments")).toBeTruthy();
  });

  it("shows the proxy's name and Edit in the breadcrumb without touching the shared title map", async () => {
    const path = "/app/env-1/proxy/p1/edit";
    renderWithProviders(
      <MemoryRouter initialEntries={[path]}>
        <Routes>
          <Route path="/app/env-1/proxy/:proxyId/edit" element={<ProxyFormPage mode="edit" />} />
        </Routes>
      </MemoryRouter>,
    );

    const nav = await screen.findByRole("navigation", { name: /breadcrumb/i });
    await waitFor(() => expect(within(nav).getByText("Stripe Payments")).toBeTruthy());
    expect(within(nav).getByText("Edit")).toBeTruthy();
    expect(BREADCRUMB_CUSTOM_TITLES[path]).toBeUndefined();
  });

  it("shows New proxy in the create breadcrumb", async () => {
    renderWithProviders(
      <MemoryRouter initialEntries={["/app/env-1/proxy/new"]}>
        <Routes>
          <Route path="/app/env-1/proxy/new" element={<ProxyFormPage mode="create" />} />
        </Routes>
      </MemoryRouter>,
    );

    const nav = await screen.findByRole("navigation", { name: /breadcrumb/i });
    expect(within(nav).getByText("New Proxy")).toBeTruthy();
  });
});
