import { screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import {
  ISchedule,
  ScheduleKind,
  ScheduleTriggerType,
} from "@/modules/logic/scheduler/types/schedule.service.type";

vi.mock("@seliseblocks/genesis-os", async () => {
  const actual = await vi.importActual("@seliseblocks/genesis-os");
  return { ...actual, useScopedPath: () => (path: string) => `/app/item-123/${path}` };
});

const svc = vi.hoisted(() => ({ getSchedules: vi.fn(), startExport: vi.fn() }));
vi.mock("@/modules/logic/scheduler/services/schedule.service", () => ({ scheduleService: svc }));

const toast = vi.hoisted(() => vi.fn());
vi.mock("@/hooks/use-toast", () => ({ toast }));

import { Schedules } from "@/modules/logic/scheduler/pages/schedules";
import { WithGrants } from "@/test-utils/test-providers/feature-access";

const schedule = (itemId: string, name: string, kind = ScheduleKind.Application): ISchedule => ({
  itemId,
  name,
  payload: "{}",
  cronExpression: "0 9 * * *",
  isActive: true,
  kind,
  triggerType: ScheduleTriggerType.Webhook,
});

const renderPage = () =>
  renderWithProviders(
    <MemoryRouter>
      <Schedules />
    </MemoryRouter>,
  );

const exportButton = () => screen.getByRole("button", { name: /^Export (all|selected)/ });

beforeEach(() => vi.clearAllMocks());

describe("Schedules title row (H14)", () => {
  it("shows Import and Export all (disabled) in the empty state", async () => {
    svc.getSchedules.mockResolvedValue({
      data: [],
      totalCount: 0,
      errors: null,
    });
    const user = userEvent.setup();
    renderPage();

    expect(await screen.findByText("Create your first schedule")).toBeTruthy();
    expect(screen.getByRole("button", { name: "Import" })).toBeTruthy();
    expect(exportButton().getAttribute("aria-label")).toBe("Export all");
    expect(exportButton()).toHaveProperty("disabled", true);

    await user.click(screen.getByRole("button", { name: "Import" }));
    expect(await screen.findByRole("dialog", { name: "Import schedules" })).toBeTruthy();
  });

  it("H1: Export all exports every schedule", async () => {
    svc.getSchedules.mockResolvedValue({
      data: [schedule("a", "Alpha")],
      totalCount: 1,
      errors: null,
    });
    const start = svc.startExport.mockResolvedValue({ jobId: "e1", status: "Queued" });
    const user = userEvent.setup();
    renderPage();

    await screen.findByText("Alpha");
    await waitFor(() => expect(exportButton()).toHaveProperty("disabled", false));
    await user.click(exportButton());
    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ all: true }));
  });

  it("H2/H14: selecting rows reads Export selected (n), exports them and clears the selection", async () => {
    svc.getSchedules.mockResolvedValue({
      data: [
        schedule("a", "Alpha"),
        schedule("b", "Beta"),
        schedule("w", "Workflow job", ScheduleKind.Internal),
      ],
      totalCount: 3,
      errors: null,
    });
    const start = svc.startExport.mockResolvedValue({ jobId: "e1", status: "Queued" });
    const user = userEvent.setup();
    renderPage();

    await screen.findByText("Alpha");
    expect(screen.getByRole("checkbox", { name: "Select Workflow job" })).toHaveProperty(
      "disabled",
      true,
    );
    await user.click(screen.getByRole("checkbox", { name: "Select Alpha" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (1)");

    await user.click(screen.getByRole("checkbox", { name: "Select all on this page" }));
    expect(exportButton().getAttribute("aria-label")).toBe("Export selected (2)");

    await user.click(exportButton());
    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["a", "b"] }));
    await waitFor(() => expect(exportButton().getAttribute("aria-label")).toBe("Export all"));
  });

  it("the row menu exports that one schedule", async () => {
    svc.getSchedules.mockResolvedValue({
      data: [schedule("a", "Alpha")],
      totalCount: 1,
      errors: null,
    });
    const start = svc.startExport.mockResolvedValue({ jobId: "e1", status: "Queued" });
    const user = userEvent.setup();
    renderPage();

    await screen.findByText("Alpha");
    const row = screen.getAllByRole("row")[1];
    const trigger = within(row)
      .getAllByRole("button")
      .find((button) => button.getAttribute("role") !== "checkbox")!;
    await user.click(trigger);
    await user.click(await screen.findByRole("menuitem", { name: "Export" }));
    await waitFor(() => expect(start.mock.calls[0]?.[0]).toEqual({ itemIds: ["a"] }));
  });
});

describe("Schedules access (SPEC37 H13)", () => {
  const renderAs = (grants: string[]) =>
    renderWithProviders(
      <WithGrants grants={grants}>
        <MemoryRouter>
          <Schedules />
        </MemoryRouter>
      </WithGrants>,
    );

  it("view only: the list shows without Add, Import, Export or row Edit/Delete", async () => {
    svc.getSchedules.mockResolvedValue({
      data: [schedule("s1", "Nightly")],
      totalCount: 1,
      errors: null,
    });
    const user = userEvent.setup();
    renderAs(["schedules::view"]);
    expect(await screen.findByText("Nightly")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Import" })).toBeNull();
    expect(screen.queryByRole("button", { name: /Add schedule/ })).toBeNull();
    const row = screen.getByText("Nightly").closest("tr")!;
    await user.click(within(row).getAllByRole("button").at(-1)!);
    expect(screen.getAllByRole("menuitem").map((item) => item.textContent)).toEqual(["Open"]);
  });

  it("view only: the empty state does not offer creating one", async () => {
    svc.getSchedules.mockResolvedValue({ data: [], totalCount: 0, errors: null });
    renderAs(["schedules::view"]);
    expect(await screen.findByText("Create your first schedule")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Create schedule" })).toBeNull();
  });
});
