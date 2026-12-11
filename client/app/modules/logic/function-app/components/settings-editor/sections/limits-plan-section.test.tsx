import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen, waitFor, within } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { limitsFixture } from "@/modules/logic/function-app/test-utils/limits-fixtures";

const service = vi.hoisted(() => ({ getLimits: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/limits.service", () => ({ limitsService: service }));
const playground = vi.hoisted(() => ({ getSaved: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/playground.service", () => ({ playgroundService: playground }));

import { LimitsPlanSection } from "@/modules/logic/function-app/components/settings-editor/sections/limits-plan-section";

const section = (name: string) => screen.getByRole("region", { name });

describe("LimitsPlanSection", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    playground.getSaved.mockResolvedValue({ folders: [], requests: new Array(37).fill({}), maxRequests: 200 });
  });

  it("FreePlan_ShowsEveryGroupReadOnly_WithTheDefaults", async () => {
    service.getLimits.mockResolvedValue(limitsFixture());
    renderWithProviders(<LimitsPlanSection />);

    expect(await screen.findByText("Plan: Free")).toBeVisible();
    expect(screen.getByText("Values that apply to this project. Ask your Blocks admin to change them.")).toBeVisible();
    for (const name of ["Instances", "Storage (ctx.db)", "History", "Calls", "Database (ctx.db)", "Notifications (ctx.notify)"]) expect(section(name)).toBeVisible();
    expect(within(section("Instances")).getByText("0.25 CPU cores, 384 MB memory")).toBeVisible();
    expect(within(section("History")).getByText("7 days")).toBeVisible();
    expect(within(section("History")).getByText("Live, previous and the last 10")).toBeVisible();
    await waitFor(() => expect(within(section("History")).getByText("37 / 200")).toBeVisible());
    expect(within(section("Calls")).getByText("1 MB by default, up to 10 MB per function")).toBeVisible();
    expect(within(section("Instances")).getByText(/Refused calls \(4xx\) do not keep it awake/)).toBeVisible();
    expect(within(section("History")).getByText("Older single runs are deleted. The daily summary keeps the totals.")).toBeVisible();
    expect(within(section("Calls")).getByText(/tried again, up to 5 times/)).toBeVisible();
    expect(screen.queryByRole("textbox")).toBeNull();
    expect(screen.queryByRole("button")).toBeNull();
  });

  it("SubscribedPlan_ShowsTheInstanceRange_AndSleepOff", async () => {
    service.getLimits.mockResolvedValue(limitsFixture({ plan: "subscribed", instances: { cpuCores: 1, memoryMb: 2048, min: 2, max: 5 }, sleep: { enabled: false, idleMinutes: 30 } }));
    renderWithProviders(<LimitsPlanSection />);

    expect(await screen.findByText("Plan: Subscribed")).toBeVisible();
    expect(within(section("Instances")).getByText("2 to 5")).toBeVisible();
    expect(within(section("Instances")).getByText("1 CPU cores, 2 GB memory")).toBeVisible();
    expect(within(section("Instances")).getByText("Off: instances keep running")).toBeVisible();
    expect(within(section("Instances")).queryByText(/keep it awake/)).toBeNull();
  });

  it("OverQuota_ShowsAFullRedBarAndWhatStillWorks", async () => {
    service.getLimits.mockResolvedValue(limitsFixture({ storage: { quotaMb: 512, usedMb: 530, checkedAt: null } }));
    renderWithProviders(<LimitsPlanSection />);

    expect(await screen.findByRole("alert")).toHaveTextContent("reads and deletes still work");
    expect(screen.getByTestId("storage-meter")).toHaveAttribute("data-level", "over");
    expect(screen.getByText("530 MB of 512 MB used (100 %)")).toBeVisible();
  });

  it("NearQuota_Warns_AndBeforeTheFirstCheckSaysNotMeasured", async () => {
    service.getLimits.mockResolvedValue(limitsFixture({ storage: { quotaMb: 500, usedMb: 400, checkedAt: null } }));
    const { unmount } = renderWithProviders(<LimitsPlanSection />);
    expect(await screen.findByText("Almost full. Delete data you do not need.")).toBeVisible();
    unmount();

    service.getLimits.mockResolvedValue(limitsFixture({ storage: { quotaMb: 512, usedMb: null, checkedAt: null } }));
    renderWithProviders(<LimitsPlanSection />);
    expect(await screen.findByText(/Not measured yet/)).toBeVisible();
  });

  it("NoStorageQuota_OrNoCollectionCap_ShowsNoBarAndNoEmptyRows", async () => {
    const database = { queryTimeoutMs: 5000, maxFindLimit: 1000, maxIndexesPerCollection: 20, maxCallBytes: 1024 * 1024, maxAnswerBytes: 900 * 1024 };
    service.getLimits.mockResolvedValue(limitsFixture({ storage: null, database }));
    renderWithProviders(<LimitsPlanSection />);

    expect(await screen.findByText(/No storage quota is set up/)).toBeVisible();
    expect(screen.queryByTestId("storage-meter")).toBeNull();
    expect(within(section("Database (ctx.db)")).queryByText("Collections")).toBeNull();
  });

  it("ServiceDown_SaysSo_AndTryAgainReadsAgain", async () => {
    service.getLimits.mockRejectedValue(new Error("down"));
    renderWithProviders(<LimitsPlanSection />);

    // One retry (about a second) before the error shows.
    expect(await screen.findByText("The limits could not be loaded.", {}, { timeout: 4000 })).toBeVisible();
    service.getLimits.mockResolvedValue(limitsFixture());
    screen.getByRole("button", { name: "Try again" }).click();
    expect(await screen.findByText("Plan: Free")).toBeVisible();
  });
});
