import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import { createServiceMock, workspaceFixture } from "@/modules/logic/function-app/test-utils/function-app-fixtures";
import { FnServiceError } from "@/modules/logic/function-app/services/fn-service.client";
import type { IEventItem, IEventPage, IEventTimeline } from "@/modules/logic/function-app/types/events.types";

const workspace = vi.hoisted(() => ({ current: {} as ReturnType<typeof createServiceMock> }));
vi.mock("@/modules/logic/function-app/services/function-app.service", () => ({
  get functionAppService() {
    return workspace.current;
  },
}));
const service = vi.hoisted(() => ({ list: vi.fn(), get: vi.fn(), replay: vi.fn(), remove: vi.fn(), clearFailed: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/events.service", () => ({ eventsService: service }));
const inbox = vi.hoisted(() => ({ overview: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/inbox.service", () => ({ inboxService: inbox }));
const manage = vi.hoisted(() => ({ can: true }));
vi.mock("@/modules/logic/function-app/hooks/use-manage-access", () => ({ useManageAccess: () => ({ canManage: manage.can }) }));
const command = vi.hoisted(() => vi.fn());
vi.mock("@/modules/logic/function-app/components/workbench/extensions", () => ({
  runCommand: command,
  WORKBENCH_COMMANDS: { SHOW_PANEL_TAB: "show-panel-tab" },
}));

import { EventsPanel } from "@/modules/logic/function-app/components/events/events-panel";
import { useEventsUi } from "@/modules/logic/function-app/components/events/events-store";
import { FailedEventsNote } from "@/modules/logic/function-app/pages/dashboard-page/failed-events-note";
import { useRunsUi } from "@/modules/logic/function-app/components/runs-panel/runs-store";

const RUN_AGAIN = "Run again";
const CLEAR_FAILED = "Clear failed";
const FAILURE_TEXT = "Smtp refused the message";
const RECEIVED_AT = "2026-12-10T10:00:00Z";

const item = (patch: Partial<IEventItem> = {}): IEventItem => ({
  eventId: "e1",
  functionId: "send-mail",
  type: "queue",
  status: "failed",
  tries: 5,
  firstAt: RECEIVED_AT,
  lastAt: "2026-12-10T10:01:00Z",
  lastRequestId: "r5",
  reason: "max-tries",
  errorCode: "FN_ERROR",
  replayable: true,
  ...patch,
});

const page = (items: IEventItem[], failed = items.filter((one) => one.status === "failed").length): IEventPage => ({
  items,
  total: items.length,
  page: 1,
  size: 20,
  failed,
  counts: { queued: 0, running: 0, delayed: 0, waiting: 0 },
  keepDays: 7,
});

const timeline = (event: IEventItem): IEventTimeline => ({
  event,
  size: 120,
  steps: [
    { kind: "received", at: RECEIVED_AT },
    { kind: "try", at: "2026-12-10T10:00:01Z", attempt: 0, status: "error", durationMs: 12, errorCode: "FN_ERROR", requestId: "r1" },
    { kind: "failed", at: "2026-12-10T10:01:00Z", reason: "max-tries", errorCode: "FN_ERROR", message: FAILURE_TEXT },
  ],
});

const show = (list: IEventPage) => {
  service.list.mockResolvedValue(list);
  service.get.mockImplementation((id: string) => Promise.resolve(timeline(list.items.find((one) => one.eventId === id) ?? item())));
  return renderWithProviders(
    <MemoryRouter>
      <EventsPanel />
    </MemoryRouter>,
  );
};


describe("EventsPanel", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    manage.can = true;
    workspace.current = createServiceMock();
    workspace.current.getWorkspace.mockResolvedValue(workspaceFixture());
    useEventsUi.setState({ filter: { status: "", functionId: "" }, view: "failed", selectedEventId: null });
    inbox.overview.mockResolvedValue({
      at: "2026-12-11T12:00:00Z",
      counts: Object.fromEntries(["queued", "retrying", "parked", "failed", "deadSends", "scheduled"].map((name) => [name, { count: 0, atLeast: false }])),
      windowMinutes: 30,
      maxTries: 5,
      parkedKeepHours: 24,
      waiting: [],
      retrying: [],
      parked: [],
      deadSends: [],
    });
    service.replay.mockResolvedValue(undefined);
  });

  it("ListsEvents_WithSourceFunctionStatusAndTries_AndTheKeepNote", async () => {
    show(page([item(), item({ eventId: "e2", type: "action", action: "order.created", status: "done", tries: 1 })]));

    expect(await screen.findByText("Background job → send-mail")).toBeTruthy();
    expect(screen.getByText("order.created → send-mail")).toBeTruthy();
    expect(screen.getAllByText("Done").some((element) => element.classList.contains("wbx-pill"))).toBe(true);
    expect(screen.getByText(/Events are kept 7 days/)).toBeTruthy();
  });

  it("OpensTheFirstEvent_WithItsSteps_AndARunLinkThatShowsTheRun", async () => {
    show(page([item()]));

    expect(await screen.findByText(FAILURE_TEXT)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Open run" }));
    expect(useRunsUi.getState().selectedRequestId).toBe("r1");
    expect(command).toHaveBeenCalledWith("show-panel-tab", "runs");
  });

  it("ReplaySteps_SayYouOrATeamMember_FromTheServiceFlag_NeverAUserId", async () => {
    const event = item();
    service.list.mockResolvedValue(page([event]));
    service.get.mockResolvedValue({
      ...timeline(event),
      steps: [
        { kind: "received", at: RECEIVED_AT },
        { kind: "replayed", at: "2026-12-10T10:02:00Z", byCaller: true },
        { kind: "replayed", at: "2026-12-10T10:03:00Z", byCaller: false },
      ],
    });
    renderWithProviders(
      <MemoryRouter>
        <EventsPanel />
      </MemoryRouter>,
    );

    expect(await screen.findByText("Run again by you")).toBeTruthy();
    expect(screen.getByText("Run again by a team member")).toBeTruthy();
  });

  it("NoEvents_SaysWhatShowsHere", async () => {
    show(page([]));
    expect(await screen.findByText(/No background events in the last 7 days/)).toBeTruthy();
  });

  it("FilterByStatus_AsksTheServiceForThatStatus", async () => {
    show(page([item()]));
    await screen.findByText("Background job → send-mail");

    fireEvent.change(screen.getByLabelText("Status"), { target: { value: "failed" } });

    await waitFor(() => expect(service.list).toHaveBeenLastCalledWith({ status: "failed", functionId: "" }, 1, 20));
  });

  it("RunAgain_CallsTheApi_AndReadsTheListAgain", async () => {
    show(page([item()]));

    fireEvent.click(await screen.findByRole("button", { name: RUN_AGAIN }));

    await waitFor(() => expect(service.replay).toHaveBeenCalledWith("e1"));
    await waitFor(() => expect(service.list).toHaveBeenCalledTimes(2));
  });

  it("OnlyFailedEvents_OfferRunAgain", async () => {
    show(page([item({ status: "done" })]));
    await screen.findByText(FAILURE_TEXT);
    expect(screen.queryByRole("button", { name: RUN_AGAIN })).toBeNull();
  });

  it("AnEventWithoutItsInput_CannotRunAgain", async () => {
    show(page([item({ replayable: false })]));
    const runAgain = (await screen.findByRole("button", { name: RUN_AGAIN })) as HTMLButtonElement;
    expect(runAgain.disabled).toBe(true);
    expect(runAgain.title).toMatch(/not kept/);
  });

  it("ARefusedRunAgain_SaysWhyInPlainWords", async () => {
    service.replay.mockRejectedValue(new FnServiceError(409, "FN_EVENT_DONE", "x"));
    show(page([item()]));

    fireEvent.click(await screen.findByRole("button", { name: RUN_AGAIN }));

    expect((await screen.findByRole("alert")).textContent).toMatch(/already ran successfully/);
  });

  it("WithoutTheManageRight_TheActionsAreTakenAway", async () => {
    service.remove.mockRejectedValue(new FnServiceError(403, "FN_FORBIDDEN", "x"));
    show(page([item()]));

    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));

    await waitFor(() => expect(screen.queryByRole("button", { name: "Delete" })).toBeNull());
    expect(screen.queryByRole("button", { name: RUN_AGAIN })).toBeNull();
    expect(screen.queryByRole("button", { name: CLEAR_FAILED })).toBeNull();
    expect(screen.getByRole("alert").textContent).toMatch(/do not have the right/);
  });

  it("KnownReadOnlyUser_SeesNoRunAgainOrDelete_AndANote_BeforeAnyServerAnswer", async () => {
    manage.can = false;
    show(page([item()]));

    expect(await screen.findByText(/do not have the right to change them/)).toBeTruthy();
    expect(screen.queryByRole("button", { name: RUN_AGAIN })).toBeNull();
    expect(screen.queryByRole("button", { name: "Delete" })).toBeNull();
    expect(service.replay).not.toHaveBeenCalled();
  });

  it("ClearFailed_AsksFirst_ThenDeletesTheFailedEvents", async () => {
    service.clearFailed.mockResolvedValue(undefined);
    show(page([item()]));

    fireEvent.click(await screen.findByRole("button", { name: CLEAR_FAILED }));
    expect(service.clearFailed).not.toHaveBeenCalled();
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(Array.from(dialog.querySelectorAll("button")).find((button) => button.textContent === CLEAR_FAILED)!);

    await waitFor(() => expect(service.clearFailed).toHaveBeenCalledTimes(1));
  });
});

describe("FailedEventsNote (dashboard)", () => {
  beforeEach(() => vi.clearAllMocks());

  const note = () =>
    renderWithProviders(
      <MemoryRouter>
        <FailedEventsNote />
      </MemoryRouter>,
    );

  it("ShowsTheFailedCount_AndOpensEventsOnFailed", async () => {
    service.list.mockResolvedValue(page([], 3));
    note();

    const shown = await screen.findByTestId("failed-events-note");
    expect(shown).toHaveTextContent("Background events: 3 failed in the last 7 days.");
    expect(screen.getByRole("link", { name: "Open Events" }).getAttribute("href")).toMatch(/\?panel=events&eventStatus=failed$/);
  });

  it("NoFailedEvents_ShowsNothing", async () => {
    service.list.mockResolvedValue(page([], 0));
    note();

    await waitFor(() => expect(service.list).toHaveBeenCalled());
    expect(screen.queryByTestId("failed-events-note")).toBeNull();
  });
});
