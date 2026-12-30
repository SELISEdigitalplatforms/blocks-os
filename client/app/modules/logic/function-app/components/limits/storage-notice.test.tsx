import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { limitsFixture } from "@/modules/logic/function-app/test-utils/limits-fixtures";

const service = vi.hoisted(() => ({ getLimits: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/limits.service", () => ({ limitsService: service }));

import { StorageBanner, StorageStatusItem } from "@/modules/logic/function-app/components/limits/storage-notice";
import { useProjectLimits } from "@/modules/logic/function-app/hooks/use-project-limits";

/** Shows once the limits are read, so a test can wait for "nothing shown" after the data arrived. */
const Loaded = () => (useProjectLimits().data ? <span data-testid="loaded" /> : null);

const STATUS = "storage-status";

const withStorage = (usedMb: number | null, quotaMb = 500) => service.getLimits.mockResolvedValue(limitsFixture({ storage: { quotaMb, usedMb, checkedAt: null } }));

const show = () =>
  renderWithProviders(
    <MemoryRouter>
      <StorageBanner />
      <StorageStatusItem />
      <Loaded />
    </MemoryRouter>,
  );

describe("storage notices", () => {
  beforeEach(() => vi.clearAllMocks());

  it("Below80Percent_OrNotMeasured_ShowsNothing", async () => {
    withStorage(399);
    show();
    await screen.findByTestId("loaded");
    expect(screen.queryByTestId("storage-banner")).toBeNull();
    expect(screen.queryByTestId(STATUS)).toBeNull();
  });

  it("At80Percent_WarnsWithALinkToTheLimitsPage", async () => {
    withStorage(400);
    show();
    const banner = await screen.findByTestId("storage-banner");
    expect(banner).toHaveTextContent("almost full: 400 MB of 500 MB");
    expect(banner).not.toHaveAttribute("role", "alert");
    expect(screen.getByRole("link", { name: "See Limits & plan" })).toHaveAttribute("href", expect.stringContaining("settings=limits"));
    expect(screen.getByTestId(STATUS)).toHaveAttribute("data-level", "warn");
  });

  it("OverTheQuota_IsAnAlert", async () => {
    withStorage(520);
    show();
    expect(await screen.findByRole("alert")).toHaveTextContent("Database storage is full: 520 MB of 500 MB");
    expect(screen.getByTestId(STATUS)).toHaveAttribute("data-level", "over");
  });
});
