import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, screen, waitFor } from "@testing-library/react";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";

const inbox = vi.hoisted(() => ({ overview: vi.fn() }));
vi.mock("@/modules/logic/function-app/services/inbox.service", () => ({ inboxService: inbox }));

import { useEventsUi } from "@/modules/logic/function-app/components/events/events-store";
import { EventsStatusItem, signalsOf, WaitingStatusItem } from "@/modules/logic/function-app/components/inbox-signals/inbox-signals";
import { registerBuiltins } from "@/modules/logic/function-app/components/workbench/builtins/register-builtins";
import { useEditorStore } from "@/modules/logic/function-app/components/workbench/state/editor-store";
import { activeTab } from "@/modules/logic/function-app/components/workbench/state/tab-model";
import type { IInboxOverview } from "@/modules/logic/function-app/types/inbox.types";

type Name = "queued" | "retrying" | "parked" | "failed" | "deadSends" | "scheduled";

const overview = (values: Partial<Record<Name, number>>, atLeast: Name[] = []) =>
  ({
    counts: Object.fromEntries(
      (["queued", "retrying", "parked", "failed", "deadSends", "scheduled"] as Name[]).map((name) => [name, { count: values[name] ?? 0, atLeast: atLeast.includes(name) }]),
    ),
  }) as unknown as IInboxOverview;

describe("signalsOf", () => {
  it("NeedYou_IsFailedPlusParkedPlusDeadSends_NotRetryingOrScheduled", () => {
    const signals = signalsOf(overview({ failed: 1, parked: 2, deadSends: 3, retrying: 50, scheduled: 9, queued: 4 }));
    expect(signals).toMatchObject({ needYou: 6, waiting: 4, firstView: "failed", needYouAtLeast: false });
  });

  it("PointsAtTheFirstListWithItems", () => {
    expect(signalsOf(overview({ deadSends: 1 })).firstView).toBe("dead-sends");
    expect(signalsOf(overview({ parked: 1, deadSends: 1 })).firstView).toBe("parked");
  });

  it("ACappedCount_IsMarked_AndAMissingCountIsZero", () => {
    const partial = { counts: { failed: { count: 1000, atLeast: true } } } as unknown as IInboxOverview;
    expect(signalsOf(partial)).toMatchObject({ needYou: 1000, needYouAtLeast: true, waiting: 0, waitingAtLeast: false });
  });
});

describe("Events status items", () => {
  let remove: () => void = () => undefined;
  beforeEach(() => {
    inbox.overview.mockReset();
    act(() => useEditorStore.getState().reset());
    useEventsUi.setState({ view: "failed" });
    remove();
    remove = registerBuiltins();
  });

  it("NeedYou_ShowsTheCount_AndOpensTheEventsTabOnThatList", async () => {
    inbox.overview.mockResolvedValue(overview({ parked: 2, deadSends: 1 }));
    renderWithProviders(<EventsStatusItem />);
    fireEvent.click(await screen.findByRole("button", { name: "3 events need you" }));
    expect(activeTab(useEditorStore.getState().layout)?.id).toBe("events:@project");
    expect(useEventsUi.getState().view).toBe("parked");
  });

  it("NeedYou_OneEvent_UsesTheSingular_AndACappedCountShowsPlus", async () => {
    inbox.overview.mockResolvedValue(overview({ failed: 1 }));
    const { unmount } = renderWithProviders(<EventsStatusItem />);
    expect(await screen.findByRole("button", { name: "1 event needs you" })).toBeInTheDocument();
    unmount();
    inbox.overview.mockResolvedValue(overview({ failed: 1000 }, ["failed"]));
    renderWithProviders(<EventsStatusItem />);
    expect(await screen.findByRole("button", { name: "1000+ events need you" })).toBeInTheDocument();
  });

  it("Waiting_ShowsTheCount_AndOpensTheWaitingList", async () => {
    inbox.overview.mockResolvedValue(overview({ queued: 12 }));
    renderWithProviders(<WaitingStatusItem />);
    fireEvent.click(await screen.findByRole("button", { name: "12 waiting" }));
    expect(activeTab(useEditorStore.getState().layout)?.id).toBe("events:@project");
    expect(useEventsUi.getState().view).toBe("waiting");
  });

  it("NothingToShow_AtZero", async () => {
    inbox.overview.mockResolvedValue(overview({}));
    const { container } = renderWithProviders(
      <>
        <EventsStatusItem />
        <WaitingStatusItem />
      </>,
    );
    await waitFor(() => expect(inbox.overview).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });

  it("NothingToShow_WhenTheInboxCannotBeRead", async () => {
    inbox.overview.mockRejectedValue(new Error("down"));
    const { container } = renderWithProviders(
      <>
        <EventsStatusItem />
        <WaitingStatusItem />
      </>,
    );
    await waitFor(() => expect(inbox.overview).toHaveBeenCalled());
    expect(container).toBeEmptyDOMElement();
  });

  it("BothItemsAndTheBadge_ShareOneRequest", async () => {
    inbox.overview.mockResolvedValue(overview({ failed: 1, queued: 1 }));
    renderWithProviders(
      <>
        <EventsStatusItem />
        <WaitingStatusItem />
      </>,
    );
    await screen.findByRole("button", { name: "1 waiting" });
    expect(inbox.overview).toHaveBeenCalledTimes(1);
    expect(inbox.overview).toHaveBeenCalledWith("");
  });
});
