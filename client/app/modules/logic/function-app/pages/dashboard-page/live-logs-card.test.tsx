import { beforeEach, describe, expect, it, vi } from "vitest";
import { screen } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const logs = vi.hoisted(() => ({ getLogs: vi.fn(), openLogStream: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/app-log.service", () => ({ appLogService: logs }));

import { CARD_LINES, LiveLogsCard } from "@/modules/logic/function-app/pages/dashboard-page/live-logs-card";

const render = () =>
  renderWithProviders(
    <MemoryRouter>
      <LiveLogsCard />
    </MemoryRouter>,
  );

describe("LiveLogsCard", () => {
  beforeEach(() => logs.getLogs.mockReset());

  it("ShowsTheNewestLinesOldestFirst_WithALinkToThePanel_AndNoStream", async () => {
    logs.getLogs.mockResolvedValue({
      lines: [
        { id: "2", at: "2026-12-10T10:00:02Z", kind: "log", level: "info", functionId: "orders", pod: "p", message: "second" },
        { id: "1", at: "2026-12-10T10:00:01Z", kind: "log", level: "info", functionId: "orders", pod: "p", message: "first" },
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
});
