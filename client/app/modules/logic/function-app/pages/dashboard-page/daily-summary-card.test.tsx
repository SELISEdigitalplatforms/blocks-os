import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type { IRunDailyStats } from "@/modules/logic/function-app/types/function-app.types";

const service = vi.hoisted(() => ({ getDailyStats: vi.fn(), getStats: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/function-be.service", () => ({ functionBeService: service }));

import { DailySummaryCard } from "@/modules/logic/function-app/pages/dashboard-page/daily-summary-card";

const DAY = "2026-12-09";

const answer: IRunDailyStats = {
  runsRetentionDays: 7,
  items: [
    { day: DAY, functionId: "orders", calls: 30, errors: 2, avgMs: 20, p95Ms: 90, topErrors: [{ code: "FN_TIMEOUT", count: 2 }], triggers: { http: 30 } },
    { day: DAY, functionId: "notify", calls: 10, errors: 0, avgMs: 60, p95Ms: 70, topErrors: [], triggers: { http: 10 } },
  ],
};

describe("Daily summary card", () => {
  beforeEach(() => {
    service.getDailyStats.mockReset();
    service.getDailyStats.mockResolvedValue(answer);
    service.getStats.mockReset();
    service.getStats.mockResolvedValue([]);
  });

  it("today is shown from the minute stats before the daily summary has it (marked so far)", async () => {
    const today = new Date().toISOString().slice(0, 10);
    service.getStats.mockResolvedValue([
      { minute: `${today}T00:01:00.000Z`, count: 5, errors: 1, coldStarts: 0, avgMs: 10, maxMs: 10, p50Ms: 10, p95Ms: 20, bytesIn: 0, bytesOut: 0, logsDropped: 0 },
    ]);
    renderWithProviders(<DailySummaryCard functionIds={["orders"]} />);
    expect(await screen.findByText(today)).toBeInTheDocument();
    expect(screen.getByText("so far")).toBeInTheDocument();
    expect(screen.getByText("5")).toBeInTheDocument();
  });

  it("shows the days older runs leave behind and says how long single runs are kept", async () => {
    renderWithProviders(<DailySummaryCard functionIds={["orders", "notify"]} />);
    expect(await screen.findByText(DAY)).toBeInTheDocument();
    expect(screen.getByText("40")).toBeInTheDocument();
    expect(screen.getByText("FN_TIMEOUT")).toBeInTheDocument();
    expect(screen.getByText(/older than 7 days are removed/)).toBeInTheDocument();
    expect(service.getDailyStats).toHaveBeenCalledWith(expect.any(String), expect.any(String), null);
  });

  it("a longer range reads the summary again for 365 days", async () => {
    renderWithProviders(<DailySummaryCard functionIds={["orders"]} />);
    await screen.findByText(DAY);
    fireEvent.click(screen.getByRole("button", { name: "365 d" }));
    await waitFor(() => expect(service.getDailyStats).toHaveBeenCalledTimes(2));
    const [from, to] = service.getDailyStats.mock.calls[1] as [string, string];
    expect((Date.parse(to) - Date.parse(from)) / 86_400_000).toBe(364);
  });

  it("a failed read offers to try again", async () => {
    service.getDailyStats.mockRejectedValue(new Error("down"));
    renderWithProviders(<DailySummaryCard functionIds={[]} />);
    expect(await screen.findByRole("alert")).toBeInTheDocument();
  });
});
