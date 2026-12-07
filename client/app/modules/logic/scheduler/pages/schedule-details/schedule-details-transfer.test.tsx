import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { MemoryRouter, Route, Routes } from "react-router";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import {
  ISchedule,
  ScheduleKind,
  ScheduleTriggerType,
} from "@/modules/logic/scheduler/types/schedule.service.type";

vi.mock("@monaco-editor/react", () => ({ default: () => null }));

vi.mock("@seliseblocks/genesis-os", async () => {
  const actual = await vi.importActual("@seliseblocks/genesis-os");
  return { ...actual, useScopedPath: () => (path: string) => `/app/item-123/${path}` };
});

const svc = vi.hoisted(() => ({
  getSchedules: vi.fn(),
  updateSchedule: vi.fn(),
  startExport: vi.fn(),
  previewScheduleRuns: vi.fn(),
}));
vi.mock("@/modules/logic/scheduler/services/schedule.service", () => ({ scheduleService: svc }));

vi.mock("@/hooks/use-toast", () => ({
  toast: vi.fn(),
  showSuccessToast: vi.fn(),
  showErrorToast: vi.fn(),
}));

import { ScheduleDetails } from "@/modules/logic/scheduler/pages/schedule-details";

const schedule = (overrides: Partial<ISchedule> = {}): ISchedule => ({
  itemId: "sched-1",
  name: "Imported sync",
  payload: "{}",
  cronExpression: "0 9 * * *",
  timeZone: "Asia/Dhaka",
  isActive: false,
  kind: ScheduleKind.Application,
  triggerType: ScheduleTriggerType.Webhook,
  webhook: { url: "https://example.com/hook", method: "POST" },
  ...overrides,
});

const renderDetails = (item: ISchedule) => {
  svc.getSchedules.mockResolvedValue({ data: [item], totalCount: 1, errors: null });
  return renderWithProviders(
    <MemoryRouter initialEntries={["/schedule/sched-1"]}>
      <Routes>
        <Route path="/schedule/:scheduleId" element={<ScheduleDetails />} />
      </Routes>
    </MemoryRouter>,
  );
};

beforeEach(() => {
  vi.clearAllMocks();
  svc.previewScheduleRuns.mockResolvedValue({ isSuccess: true, data: { occurrencesUtc: [] } });
});

describe("ScheduleDetails transfer and activation", () => {
  it("H12: the Status switch keeps the schedule's time zone", async () => {
    svc.updateSchedule.mockResolvedValue({ isSuccess: true, itemId: "sched-1" });
    const user = userEvent.setup();
    renderDetails(schedule());

    await screen.findByRole("heading", { name: "Imported sync" });
    await user.click(screen.getByRole("switch"));

    await waitFor(() => expect(svc.updateSchedule).toHaveBeenCalledTimes(1));
    expect(svc.updateSchedule.mock.calls[0][0]).toMatchObject({
      itemId: "sched-1",
      isActive: true,
      timeZone: "Asia/Dhaka",
    });
  });

  it("H12: a UTC schedule sends a null zone, as the form does", async () => {
    svc.updateSchedule.mockResolvedValue({ isSuccess: true, itemId: "sched-1" });
    const user = userEvent.setup();
    renderDetails(schedule({ timeZone: null }));

    await screen.findByRole("heading", { name: "Imported sync" });
    await user.click(screen.getByRole("switch"));

    await waitFor(() => expect(svc.updateSchedule).toHaveBeenCalledTimes(1));
    expect(svc.updateSchedule.mock.calls[0][0]).toHaveProperty("timeZone", null);
  });

  it("H2: Export exports this schedule", async () => {
    svc.startExport.mockResolvedValue({ jobId: "e1", status: "Queued" });
    const user = userEvent.setup();
    renderDetails(schedule());

    await user.click(await screen.findByRole("button", { name: "Export" }));
    await waitFor(() =>
      expect(svc.startExport.mock.calls[0]?.[0]).toEqual({ itemIds: ["sched-1"] }),
    );
  });

  it("Export is disabled for an Internal schedule, as Edit is", async () => {
    renderDetails(schedule({ kind: ScheduleKind.Internal }));
    const exportButton = await screen.findByRole("button", { name: "Export" });
    expect(exportButton).toHaveProperty("disabled", true);
    expect(screen.getByRole("button", { name: "Edit" })).toHaveProperty("disabled", true);
  });
});
