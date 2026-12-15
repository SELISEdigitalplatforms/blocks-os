import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import type { IInboxOverview } from "@/modules/logic/function-app/types/inbox.types";

const workspace = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return workspace.current;
  },
}));
const events = vi.hoisted(() => ({ list: vi.fn(), get: vi.fn(), replay: vi.fn(), remove: vi.fn(), clearFailed: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/events.service", () => ({ eventsService: events }));
const inbox = vi.hoisted(() => ({ overview: vi.fn(), resumeParked: vi.fn(), deleteParked: vi.fn(), retryDeadSend: vi.fn(), deleteDeadSend: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/inbox.service", () => ({ inboxService: inbox }));
const manage = vi.hoisted(() => ({ can: true }));
vi.mock("@/modules/logic/function-app/hooks/use-manage-access", () => ({ useManageAccess: () => ({ canManage: manage.can }) }));
vi.mock("@/modules/logic/function-app/components/workbench/extensions", () => ({ runCommand: vi.fn(), WORKBENCH_COMMANDS: { SHOW_PANEL_TAB: "show-panel-tab" } }));

import { EventsPanel } from "@/modules/logic/function-app/components/events/events-panel";
import { useEventsUi } from "@/modules/logic/function-app/components/events/events-store";

const OLDEST = "Oldest waiting: 4 min";
const READ_AT = Date.parse("2026-12-11T12:00:00Z");
const minutesBefore = (minutes: number) => new Date(READ_AT - minutes * 60_000).toISOString();
const count = (value: number, atLeast = false) => ({ count: value, atLeast });
const overview = (patch: Partial<IInboxOverview> = {}): IInboxOverview => ({
  at: new Date(READ_AT).toISOString(),
  counts: { queued: count(3), retrying: count(1), parked: count(2), failed: count(4), deadSends: count(1), scheduled: count(0) },
  oldestQueuedAt: minutesBefore(4),
  windowMinutes: 30,
  maxTries: 5,
  parkedKeepHours: 24,
  waiting: [{ eventId: "w1", functionId: "send-mail", type: "queue", state: "queued", tryNumber: 1, since: new Date(Date.now() - 4 * 60_000).toISOString() }],
  retrying: [{ eventId: "r1", functionId: "send-mail", type: "action", state: "backoff", tryNumber: 3, since: new Date(Date.now() - 60_000).toISOString() }],
  parked: [{ eventId: "p1", functionId: "report", type: "queue", since: "2026-12-11T10:00:00Z", expiresAt: "2026-12-12T10:00:00Z" }],
  deadSends: [{ id: "100-0", kind: "workflow", target: "order.paid", fromFunctionId: "send-mail", failedAt: "2026-12-11T11:00:00Z", reason: "refused" }],
  ...patch,
});

const show = (answer: IInboxOverview = overview()) => {
  inbox.overview.mockResolvedValue(answer);
  events.list.mockResolvedValue({ items: [], total: 0, page: 1, size: 20, failed: 4, counts: { queued: 0, running: 0, delayed: 0, waiting: 0 }, keepDays: 7 });
  return renderWithProviders(
    <MemoryRouter>
      <EventsPanel />
    </MemoryRouter>,
  );
};
const tile = (name: RegExp) => screen.getByRole("button", { name });

describe("Events summary and lists", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    manage.can = true;
    workspace.current = createServiceMock();
    workspace.current.getWorkspace.mockResolvedValue(workspaceFixture({ files: [{ path: "functions/send-mail.ts", hash: "h", size: 1, status: "unchanged" }] }));
    useEventsUi.setState({ filter: { status: "", functionId: "" }, view: "failed", selectedEventId: null });
    for (const call of [inbox.resumeParked, inbox.deleteParked, inbox.retryDeadSend, inbox.deleteDeadSend]) call.mockResolvedValue(undefined);
  });

  it("ShowsTheFiveCounts_AndTheOldestWaitingAge_WithHelpForTheShownState", async () => {
    show();
    expect(await screen.findByText(OLDEST)).toBeTruthy();
    expect(tile(/^3 Waiting/)).toBeTruthy();
    expect(tile(/^1 Retrying/)).toBeTruthy();
    expect(tile(/^2 Parked/)).toBeTruthy();
    expect(tile(/^4 Failed/)).toBeTruthy();
    expect(tile(/^1 Dead sends/)).toBeTruthy();
    expect(screen.getByText(/These used all their tries or could not run/)).toBeTruthy();
  });

  it("ALargeCount_ShowsAPlus", async () => {
    show(overview({ counts: { ...overview().counts, queued: count(1000, true) } }));
    expect(await screen.findByRole("button", { name: /^1000\+ Waiting/ })).toBeTruthy();
  });

  it("OldestWaitingLongerThanTheWindow_ShowsAPlainNotice", async () => {
    show(overview({ oldestQueuedAt: minutesBefore(45) }));
    expect((await screen.findByText(/longer than the 30 minutes a background run may take/)).tagName).toBe("OUTPUT");
  });

  it("TheServiceIsDown_SaysSo_AndShowsNoMadeUpNumbers", async () => {
    inbox.overview.mockRejectedValue(new FnServiceError(0, null, "x"));
    events.list.mockResolvedValue({ items: [], total: 0, page: 1, size: 20, failed: 0, counts: { queued: 0, running: 0, delayed: 0, waiting: 0 }, keepDays: 7 });
    renderWithProviders(
      <MemoryRouter>
        <EventsPanel />
      </MemoryRouter>,
    );
    expect((await screen.findByRole("alert")).textContent).toMatch(/numbers could not be loaded/);
    expect(tile(/^– Waiting/)).toBeTruthy();
  });

  it("NoRightToRead_SaysSo", async () => {
    inbox.overview.mockRejectedValue(new FnServiceError(403, "FN_FORBIDDEN", "x"));
    events.list.mockResolvedValue({ items: [], total: 0, page: 1, size: 20, failed: 0, counts: { queued: 0, running: 0, delayed: 0, waiting: 0 }, keepDays: 7 });
    renderWithProviders(
      <MemoryRouter>
        <EventsPanel />
      </MemoryRouter>,
    );
    expect((await screen.findByRole("alert")).textContent).toMatch(/do not have the right to see/);
  });

  it("WaitingAndRetryingLists_AreReadOnly_WithTheTryNumber", async () => {
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^3 Waiting/));
    expect(await screen.findByText("Background job → send-mail")).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
    fireEvent.click(tile(/^1 Retrying/));
    expect(await screen.findByText("Try 3 of 5")).toBeTruthy();
  });

  it("EmptyList_SaysWhatShowsThere", async () => {
    show(overview({ parked: [], counts: { ...overview().counts, parked: count(0) } }));
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^0 Parked/));
    expect(await screen.findByText(/Nothing is parked/)).toBeTruthy();
  });

  it("Resume_CallsTheApi_AndReadsTheNumbersAgain", async () => {
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^2 Parked/));
    fireEvent.click(await screen.findByRole("button", { name: "Resume" }));
    await waitFor(() => expect(inbox.resumeParked).toHaveBeenCalledWith("p1"));
    await waitFor(() => expect(inbox.overview.mock.calls.length).toBeGreaterThan(1));
  });

  it("AnItemThatIsAlreadyGone_SaysSo_AndTheListIsReadAgain", async () => {
    inbox.resumeParked.mockRejectedValue(new FnServiceError(404, "FN_NOT_FOUND", "x"));
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^2 Parked/));
    fireEvent.click(await screen.findByRole("button", { name: "Resume" }));
    expect((await screen.findByRole("alert")).textContent).toMatch(/already gone/);
    await waitFor(() => expect(inbox.overview.mock.calls.length).toBeGreaterThan(1));
  });

  it("WithoutTheManageRight_TheActionsAreTakenAway", async () => {
    inbox.resumeParked.mockRejectedValue(new FnServiceError(403, "FN_FORBIDDEN", "x"));
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^2 Parked/));
    fireEvent.click(await screen.findByRole("button", { name: "Resume" }));
    await waitFor(() => expect(screen.queryByRole("button", { name: "Resume" })).toBeNull());
    expect(screen.getByRole("alert").textContent).toMatch(/do not have the right to change/);
  });

  it("DeadSends_ShowTargetReasonInPlainWords_AndNothingTechnical", async () => {
    const { container } = show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^1 Dead sends/));
    expect(await screen.findByText(/Start workflow order\.paid/)).toBeTruthy();
    expect(screen.getByText(/refused it for good/)).toBeTruthy();
    expect(container.textContent).not.toMatch(/100-0|fn:|redis|stream/i);
  });

  it("RetryingADeadSend_SaysItRunsWithoutTheOriginalUser_AndRunsOnlyAfterConfirm", async () => {
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^1 Dead sends/));
    fireEvent.click(await screen.findByRole("button", { name: "Retry" }));
    expect(inbox.retryDeadSend).not.toHaveBeenCalled();
    const dialog = await screen.findByRole("dialog");
    expect(dialog.textContent).toMatch(/without the original user's access/);
    fireEvent.click(within(dialog).getByRole("button", { name: "Retry" }));
    await waitFor(() => expect(inbox.retryDeadSend).toHaveBeenCalledWith("100-0"));
  });

  it("KnownReadOnlyUser_SeesNoActionButtonsAndANote_BeforeAnyServerAnswer", async () => {
    manage.can = false;
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^2 Parked/));
    expect(await screen.findByText(/do not have the right to change them/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: "Resume" })).toBeNull();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
    expect(inbox.resumeParked).not.toHaveBeenCalled();
  });

  it("DeletingADeadSend_AsksFirst", async () => {
    show();
    await screen.findByText(OLDEST);
    fireEvent.click(tile(/^1 Dead sends/));
    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));
    expect(inbox.deleteDeadSend).not.toHaveBeenCalled();
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }));
    await waitFor(() => expect(inbox.deleteDeadSend).toHaveBeenCalledWith("100-0"));
  });

  it("TheFunctionFilter_AsksForThatFunctionOnly", async () => {
    show();
    await screen.findByText(OLDEST);
    fireEvent.change(screen.getByLabelText("Function"), { target: { value: "send-mail" } });
    await waitFor(() => expect(inbox.overview).toHaveBeenLastCalledWith("send-mail"));
  });
});
