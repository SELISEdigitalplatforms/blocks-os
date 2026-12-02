import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, settingsFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";

const service = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return service.current;
  },
}));

import { RuntimeSwitch } from "@/modules/logic/function-app/pages/runtime-switch/runtime-switch";

const OLD_PAGE = "old functions page";
const NEW_PAGE = "function app page";

const renderSwitch = () =>
  renderWithProviders(
    <MemoryRouter>
      <RuntimeSwitch old={<p>old functions page</p>} pods={<p>function app page</p>} />
    </MemoryRouter>,
  );

describe("RuntimeSwitch", () => {
  beforeEach(() => {
    service.current = createServiceMock();
  });

  it("a pods tenant gets the Function App page", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture({ runtime: "pods" }));
    renderSwitch();
    expect(await screen.findByText(NEW_PAGE)).toBeVisible();
    expect(screen.queryByText(OLD_PAGE)).not.toBeInTheDocument();
  });

  it("an old tenant keeps the old page", async () => {
    service.current.getSettings.mockResolvedValue(settingsFixture({ runtime: "old" }));
    renderSwitch();
    expect(await screen.findByText(OLD_PAGE)).toBeVisible();
  });

  it("a failed settings read keeps the old page, which works for every tenant", async () => {
    service.current.getSettings.mockRejectedValue({ status: 403, errors: {} });
    renderSwitch();
    expect(await screen.findByText(OLD_PAGE)).toBeVisible();
  });

  it("shows neither page while the runtime is not known", () => {
    service.current.getSettings.mockReturnValue(new Promise(() => undefined));
    renderSwitch();
    expect(screen.queryByText(OLD_PAGE)).not.toBeInTheDocument();
    expect(screen.queryByText(NEW_PAGE)).not.toBeInTheDocument();
  });
});
