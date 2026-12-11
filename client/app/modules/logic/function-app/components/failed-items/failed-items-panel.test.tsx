import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import type { DlqItem, DlqPage } from "@/modules/logic/function-app/types/dead-letter.types";

const service = vi.hoisted(() => ({
  list: vi.fn(),
  replay: vi.fn(),
  remove: vi.fn(),
  clear: vi.fn(),
}));
vi.mock("@/modules/logic/function-app/services/dead-letter.service", () => ({ deadLetterService: service }));

import { FailedItemsPanel } from "@/modules/logic/function-app/components/failed-items/failed-items-panel";

const item = (patch: Partial<DlqItem>): DlqItem => ({
  id: "i1",
  functionId: "send-mail",
  type: "event",
  error: "Smtp refused the message",
  failedAt: "2026-12-10T10:00:00Z",
  attempts: 5,
  size: 2048,
  replayable: true,
  ...patch,
});

const page = (items: DlqItem[]): DlqPage => ({ items, total: items.length, page: 1, size: 20, maxEntries: 1000, keepDays: 7 });

describe("FailedItemsPanel", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    service.replay.mockResolvedValue(undefined);
  });

  it("ListsTheFailedItems_WithFunctionAndReason", async () => {
    service.list.mockResolvedValue(page([item({})]));
    renderWithProviders(<FailedItemsPanel />);

    expect(await screen.findByText("send-mail")).toBeTruthy();
    expect(screen.getByText("Smtp refused the message")).toBeTruthy();
    expect(screen.getByText(/Kept 7 days, about 1000 items/)).toBeTruthy();
  });

  it("NoItems_SaysWhichItemsShowHere", async () => {
    service.list.mockResolvedValue(page([]));
    renderWithProviders(<FailedItemsPanel />);

    expect(await screen.findByText(/No failed items\./)).toBeTruthy();
  });

  it("Replay_CallsTheApi_AndReadsTheListAgain", async () => {
    service.list.mockResolvedValue(page([item({})]));
    renderWithProviders(<FailedItemsPanel />);

    fireEvent.click(await screen.findByRole("button", { name: "Replay" }));

    await waitFor(() => expect(service.replay).toHaveBeenCalledWith("i1"));
    await waitFor(() => expect(service.list).toHaveBeenCalledTimes(2));
  });

  it("AnItemWithoutItsPayload_CannotBeReplayed", async () => {
    service.list.mockResolvedValue(page([item({ replayable: false })]));
    renderWithProviders(<FailedItemsPanel />);

    const replay = (await screen.findByRole("button", { name: "Replay" })) as HTMLButtonElement;
    expect(replay.disabled).toBe(true);
    expect(replay.title).toMatch(/not kept/);
  });

  it("ARefusedReplay_ShowsWhyInPlainWords", async () => {
    service.list.mockResolvedValue(page([item({})]));
    service.replay.mockRejectedValue(new FnServiceError(409, "FN_DLQ_NOT_REPLAYABLE", "x"));
    renderWithProviders(<FailedItemsPanel />);

    fireEvent.click(await screen.findByRole("button", { name: "Replay" }));

    expect((await screen.findByRole("alert")).textContent).toMatch(/cannot be replayed/);
  });

  it("WithoutTheManageRight_TheActionsAreTakenAway", async () => {
    service.list.mockResolvedValue(page([item({})]));
    service.remove.mockRejectedValue(new FnServiceError(403, "FN_FORBIDDEN", "x"));
    renderWithProviders(<FailedItemsPanel />);

    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() => expect(screen.queryByRole("button", { name: "Delete" })).toBeNull());
    expect(screen.queryByRole("button", { name: "Replay" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Clear all" })).toBeNull();
    expect(screen.getByRole("alert").textContent).toMatch(/do not have the right/);
  });
});
