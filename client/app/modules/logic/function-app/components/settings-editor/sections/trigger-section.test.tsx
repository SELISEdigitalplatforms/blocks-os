import { useState } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { fireEvent, screen, within } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { renderWithProviders } from "@/modules/logic/test-utils/test-providers/render";
import type { IFunctionSettings } from "@/modules/logic/function-app/types/settings.types";

const iam = vi.hoisted(() => ({
  roles: { data: [{ label: "Administrator", value: "admin" }], isLoading: false, isError: false },
  permissions: { data: [{ label: "Write orders", value: "orders::write" }], isLoading: false, isError: false },
}));
const actions = vi.hoisted(() => ({
  current: { data: [] as { name: string; label: string }[], isLoading: false, isError: false, refetch: vi.fn() },
}));

vi.mock("@/modules/logic/proxy/hooks/use-iam-access-options", () => ({
  useIamRoles: () => iam.roles,
  useIamPermissions: () => iam.permissions,
}));
vi.mock("@/modules/logic/actions/hooks/use-actions", () => ({ useGetFunctionActions: () => actions.current }));
vi.mock("@/modules/logic/function-app/components/detail/trigger-cards", () => ({ useCallAddress: (path: string) => `https://host/api/fn${path}` }));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useScopedPath: () => (path: string) => `/p/${path}`,
}));

import { TriggerSection } from "@/modules/logic/function-app/components/settings-editor/sections/trigger-section";

const ORDER_CREATED = "order.created";
const ROLES = "Roles";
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

const pickFromMenu = (addLabel: string, option: RegExp) => {
  fireEvent.click(screen.getByRole("button", { name: addLabel }));
  fireEvent.click(screen.getByRole("menuitem", { name: option }));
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

describe("Trigger section: who can call it", () => {
  beforeEach(() => {
    actions.current = { data: [], isLoading: false, isError: false, refetch: vi.fn() };
  });

  it("adds a role from the project list as its slug and shows its name", () => {
    renderSection({ visibility: "private" });
    pickFromMenu("Add role", /Administrator/);
    expect(saved.access?.roles).toEqual(["admin"]);
    expect(within(screen.getByRole("group", { name: ROLES })).getByText("Administrator")).toBeVisible();
    expect(screen.getByTestId("access-summary")).toHaveTextContent("Callers must hold the role Administrator.");
  });

  it("adds a typed role that is not in the list, and removing the last name drops the access key", () => {
    renderSection({ visibility: "private" });
    fireEvent.click(screen.getByRole("button", { name: "Add role" }));
    fireEvent.change(screen.getByPlaceholderText("Search or type a name…"), { target: { value: "auditor" } });
    fireEvent.click(screen.getByRole("menuitem", { name: /auditor/ }));
    expect(saved.access?.roles).toEqual(["auditor"]);
    fireEvent.click(screen.getByRole("button", { name: "Remove auditor" }));
    expect(saved.access).toBeUndefined();
  });

  it("switches OR to AND between the lists and any to all inside a list", () => {
    renderSection({
      visibility: "private",
      access: { roles: ["admin", "editor"], permissions: ["orders::write"] },
    });
    fireEvent.click(screen.getByRole("button", { name: "AND" }));
    fireEvent.click(screen.getByRole("button", { name: "Caller needs all of these" }));
    expect(saved.access).toMatchObject({ combine: "and", roleMatch: "all" });
    expect(screen.getByTestId("access-summary")).toHaveTextContent(
      "Callers must hold all of the roles Administrator, editor, and the permission Write orders.",
    );
  });

  it("removes the rules on Anyone and says they apply only to signed-in callers", () => {
    renderSection({ visibility: "private", access: { roles: ["admin"] } });
    fireEvent.change(screen.getByLabelText("Who can call it"), { target: { value: "public" } });
    expect(saved).toMatchObject({ visibility: "public" });
    expect(saved.access).toBeUndefined();
    expect(screen.queryByRole("group", { name: ROLES })).toBeNull();
    expect(screen.getByText(/apply only to signed-in callers/)).toBeVisible();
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
    actions.current = { data: [{ name: ORDER_CREATED, label: "Order created" }], isLoading: false, isError: false, refetch: vi.fn() };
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
    actions.current = { data: [{ name: ORDER_CREATED, label: "Order created" }], isLoading: false, isError: false, refetch: vi.fn() };
    renderSection({ triggers: ["action"], actions: [ORDER_CREATED, "user.deleted"] });
    const chips = within(screen.getByRole("group", { name: ACTION_NAMES }));
    expect(chips.getByText("Not found")).toBeVisible();
    expect(chips.getAllByText("Not found")).toHaveLength(1);
    fireEvent.click(chips.getByRole("button", { name: "Remove user.deleted" }));
    expect(saved.actions).toEqual([ORDER_CREATED]);
  });
});
