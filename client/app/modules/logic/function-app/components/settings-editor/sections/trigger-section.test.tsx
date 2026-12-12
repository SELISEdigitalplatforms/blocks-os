import { useState } from "react";
import { describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const actions = vi.hoisted(() => ({
  current: { data: [] as { name: string; label: string }[], isLoading: false, isError: false, refetch: vi.fn() },
}));

vi.mock("@/modules/logic/actions/hooks/use-actions", () => ({ useGetFunctionActions: () => actions.current }));
vi.mock("@/modules/logic/function-app/hooks/use-call-address", () => ({ useCallAddress: (path: string) => `https://host/api/fn${path}` }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/p/${path}`,
}));

import { TriggerSection } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-section";

const ORDER_CREATED = "order.created";
const ORDER_CREATED_LABEL = "Order created";
const ACTION_NAMES = "Action names";

let saved: IFunctionSettings = {};

const Harness = ({ initial }: Readonly<{ initial: IFunctionSettings }>) => {
  const [settings, setSettings] = useState(initial);
  return (
    <TriggerSection
      functionId="send-mail"
      settings={settings}
      onChange={(patch) =>
        setSettings((current) => {
          saved = { ...current, ...patch };
          return saved;
        })
      }
    />
  );
};

const renderSection = (initial: IFunctionSettings) => {
  saved = initial;
  renderWithProviders(
    <MemoryRouter>
      <Harness initial={initial} />
    </MemoryRouter>,
  );
};

describe("Trigger section: web address", () => {
  it("accepts an optional trailing parameter and explains a middle one", () => {
    renderSection({ triggers: ["http"], routes: [{ method: "POST", path: "/start" }] });
    const input = screen.getByLabelText("Web address");
    fireEvent.change(input, { target: { value: "/start/:id?" } });
    expect(saved.routes?.[0]?.path).toBe("/start/:id?");
    expect(screen.queryByRole("alert")).toBeNull();
    fireEvent.change(input, { target: { value: "/start/:id?/x" } });
    expect(screen.getByRole("alert")).toHaveTextContent("only at the end");
  });
});

describe("Trigger section: when something happens", () => {
  const eventCheckbox = () => screen.getByRole("checkbox", { name: /When something happens/ });

  it("cannot be turned on when no action has Functions on, and links to Actions", () => {
    renderSection({ triggers: ["http"] });
    expect(eventCheckbox()).toBeDisabled();
    expect(screen.getByText(/No actions yet/)).toBeVisible();
    expect(screen.getByRole("link", { name: /Open Actions/ })).toHaveAttribute("href", "/p/secret-management/actions");
  });

  it("shows the load error with a retry", () => {
    actions.current = { data: [], isLoading: false, isError: true, refetch: vi.fn().mockResolvedValue(undefined) };
    renderSection({ triggers: ["http"] });
    expect(eventCheckbox()).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(actions.current.refetch).toHaveBeenCalled();
  });

  it("picks only listed actions once some exist", () => {
    actions.current = { data: [{ name: ORDER_CREATED, label: ORDER_CREATED_LABEL }], isLoading: false, isError: false, refetch: vi.fn() };
    renderSection({ triggers: ["http"] });
    fireEvent.click(eventCheckbox());
    expect(screen.getByText(/Add at least one action/)).toBeVisible();
    fireEvent.click(screen.getByRole("button", { name: "Add an Action…" }));
    fireEvent.change(screen.getByPlaceholderText("Search…"), { target: { value: "not.listed" } });
    expect(screen.queryByRole("menuitem")).toBeNull();
    fireEvent.change(screen.getByPlaceholderText("Search…"), { target: { value: "order" } });
    fireEvent.click(screen.getByRole("menuitem", { name: /Order created/ }));
    expect(saved).toMatchObject({ triggers: ["http", "action"], actions: [ORDER_CREATED] });
    expect(screen.queryByText(/Add at least one action/)).toBeNull();
  });

  it("marks a saved action that no longer exists as Not found and lets it be removed", () => {
    actions.current = { data: [{ name: ORDER_CREATED, label: ORDER_CREATED_LABEL }], isLoading: false, isError: false, refetch: vi.fn() };
    renderSection({ triggers: ["action"], actions: [ORDER_CREATED, "user.deleted"] });
    const chips = within(screen.getByRole("group", { name: ACTION_NAMES }));
    expect(chips.getByText("Not found")).toBeVisible();
    expect(chips.getAllByText("Not found")).toHaveLength(1);
    fireEvent.click(chips.getByRole("button", { name: "Remove user.deleted" }));
    expect(saved.actions).toEqual([ORDER_CREATED]);
  });
});

describe("Trigger section: action rules and background jobs", () => {
  it("names a saved action that breaks the Action name rule, and says action input is untrusted", () => {
    actions.current = { data: [{ name: ORDER_CREATED, label: ORDER_CREATED_LABEL }], isLoading: false, isError: false, refetch: vi.fn() };
    renderSection({ triggers: ["action"], actions: [ORDER_CREATED, "user-signed-up"] });
    expect(screen.getByRole("alert")).toHaveTextContent("Not a valid Action name (save refuses it): user-signed-up.");
    expect(screen.getByText(/untrusted input/)).toBeVisible();
  });

  it("says background jobs need no setting", () => {
    renderSection({ triggers: ["http"] });
    expect(screen.getByText(/Background jobs \(ctx.queue.add, ctx.send.function\) need no setting/)).toBeVisible();
  });
});

describe("Trigger section: on a schedule (coming soon)", () => {
  const scheduleCheckbox = () => screen.getByRole("checkbox", { name: /On a schedule/ });

  it("cannot be turned on and shows the Planned badge", () => {
    renderSection({ triggers: ["http"] });
    expect(scheduleCheckbox()).toBeDisabled();
    expect(scheduleCheckbox()).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByTestId("schedule-planned")).toHaveTextContent("Planned");
    fireEvent.click(scheduleCheckbox());
    expect(saved.triggers).toEqual(["http"]);
  });

  it("keeps saved schedules and shows them read-only with the paused note", () => {
    const settings: IFunctionSettings = { triggers: ["schedule"], schedules: [{ cron: "0 2 * * *" }] };
    renderSection(settings);
    expect(within(screen.getByTestId("saved-schedules")).getByText("0 2 * * *")).toBeVisible();
    expect(screen.getByText(/Saved schedules do nothing until schedules are released/)).toBeVisible();
    expect(screen.queryByRole("button", { name: /Add/ })).toBeNull();
    expect(saved).toBe(settings);
  });

  it("removes one saved schedule; the last one also turns the trigger off", () => {
    renderSection({ triggers: ["schedule"], schedules: [{ cron: "0 2 * * *" }, { cron: "0 6 * * *" }] });
    expect(screen.queryByRole("button", { name: "Remove all" })).toBeNull();
    fireEvent.click(screen.getAllByRole("button", { name: "Remove" })[0]);
    expect(saved).toEqual({ triggers: ["schedule"], schedules: [{ cron: "0 6 * * *" }] });
    fireEvent.click(screen.getByRole("button", { name: "Remove" }));
    expect(saved).toEqual({ triggers: [], schedules: [] });
  });

  it("with the trigger off, saved schedules can be removed one by one or all at once (who-am-i deploy block)", () => {
    renderSection({ triggers: ["http"], schedules: [{ cron: "0 2 * * *" }, { cron: "0 6 * * *" }] });
    fireEvent.click(screen.getByRole("button", { name: "Remove all" }));
    expect(saved).toEqual({ triggers: ["http"], schedules: [] });
  });
});
