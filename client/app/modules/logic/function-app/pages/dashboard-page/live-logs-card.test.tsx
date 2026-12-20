import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const logs = vi.hoisted(() => ({ getLogs: vi.fn(), openLogStream: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/app-log.service", () => ({ appLogService: logs }));
const service = vi.hoisted(() => ({ getPodEvents: vi.fn(), getAudit: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({ functionBeService: service }));

import { CARD_LINES, LiveLogsCard } from "@/modules/logic/function-app/pages/dashboard-page/live-logs-card";

const AFTER_WAKE = "after wake";
const SCALED_UP = "ScaledUp: replicas 0 -> 1";

/** The fixed part of an orders log line. */
const ORDERS_LINE = { kind: "log", level: "info", functionId: "orders", pod: "p" } as const;

const render = () =>
  renderWithProviders(
    <MemoryRouter>
      <LiveLogsCard />
    </MemoryRouter>,
  );

describe("LiveLogsCard", () => {
  beforeEach(() => {
    logs.getLogs.mockReset();
    service.getPodEvents.mockResolvedValue({ items: [], totalCount: 0 });
    service.getAudit.mockResolvedValue({ items: [], totalCount: 0 });
  });

  it("ShowsTheNewestLinesOldestFirst_WithALinkToThePanel_AndNoStream", async () => {
    logs.getLogs.mockResolvedValue({
      lines: [
        { id: "2", at: "2026-12-10T10:00:02Z", ...ORDERS_LINE, message: "second" },
        { id: "1", at: "2026-12-10T10:00:01Z", ...ORDERS_LINE, message: "first" },
      ],
    });
    render();
    await screen.findByText("first");
    expect(logs.getLogs).toHaveBeenCalledWith({ limit: CARD_LINES });
    expect(logs.openLogStream).not.toHaveBeenCalled();
    expect(document.body.textContent?.indexOf("first")).toBeLessThan(document.body.textContent?.indexOf("second") ?? 0);
    expect(screen.getByRole("link", { name: "Open logs" }).getAttribute("href")).toContain("?panel=logs");
  });

  it("SaysSoWhenThereAreNoLinesOrTheReadFails", async () => {
    logs.getLogs.mockResolvedValueOnce({ lines: [] });
    const first = render();
    expect(await screen.findByText(/No lines in the last hour/)).toBeTruthy();
    first.unmount();
    logs.getLogs.mockRejectedValueOnce(new Error("down"));
    render();
    expect(await screen.findByText("The log could not be loaded.")).toBeTruthy();
  });

  it("ServiceEvents_AreMergedByTime_NormalOnesMuted_AndAFailedReadLeavesThemOut", async () => {
    logs.getLogs.mockResolvedValue({
      lines: [
        { id: "2", at: "2026-12-10T10:00:05Z", ...ORDERS_LINE, message: AFTER_WAKE },
        { id: "1", at: "2026-12-10T10:00:01Z", ...ORDERS_LINE, message: "before" },
      ],
    });
    service.getPodEvents.mockResolvedValue({
      items: [
        { id: "e1", kind: "scale-up", pod: null, reason: "ScaledUp", message: "replicas 0 -> 1", count: 1, at: "2026-12-10T10:00:03Z" },
        { id: "e2", kind: "probe-failed", pod: "p", reason: "Unhealthy", message: "readiness probe failed", count: 1, at: "2026-12-10T10:00:04Z", normal: true },
        { id: "old", kind: "scale-down", pod: null, reason: "ScaledDown", message: "too old", count: 1, at: "2026-12-10T09:00:00Z" },
      ],
      totalCount: 3,
    });
    service.getAudit.mockRejectedValue(new Error("down"));
    render();
    await screen.findByText(AFTER_WAKE);
    const text = document.body.textContent ?? "";
    expect(text.indexOf("before")).toBeLessThan(text.indexOf(SCALED_UP));
    expect(text.indexOf(SCALED_UP)).toBeLessThan(text.indexOf(AFTER_WAKE));
    expect(screen.getByText(/^Unhealthy: readiness probe failed · Instance \d+$/).closest("li")?.className).toContain("opacity-60");
    expect(text).not.toContain("too old");
  });
});
