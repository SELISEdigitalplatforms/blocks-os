import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { IProjectFeature } from "@blocks-identifier/models/project-access.model";
import type { SharedEnvironment } from "@/models/people";

const h = vi.hoisted(() => ({
  features: { data: undefined as unknown, isLoading: false, isError: false, refetch: vi.fn() },
  save: vi.fn(),
  isSaving: false,
}));

vi.mock("@/hooks/use-project-access", () => ({
  useProjectFeatures: () => h.features,
  useSaveProjectAccess: () => ({ mutateAsync: h.save, isPending: h.isSaving }),
}));

import { PeopleAccessTab, type PeopleAccessTabProps } from "./people-access-tab";

const FEATURES: IProjectFeature[] = [
  {
    id: "overview",
    label: "Overview",
    group: "General",
    rootOnly: false,
    operations: [{ id: "domains", label: "Set up domains" }],
  },
  {
    id: "secrets",
    label: "Secret",
    group: "Secrets & Configs",
    rootOnly: false,
    operations: [
      { id: "view", label: "View secrets" },
      { id: "reveal", label: "Reveal value", warn: "Shows the secret in plain text" },
      { id: "rotate", label: "Rotate" },
    ],
  },
  {
    id: "storage",
    label: "Storage",
    group: "Data",
    rootOnly: false,
    operations: [{ id: "view" }, { id: "edit" }],
  },
  {
    id: "brand-new",
    label: "Brand new menu",
    group: "Data",
    rootOnly: false,
    operations: [{ id: "frob", label: "Frobnicate", warn: "Server warning" }],
  },
];

const env = (
  tenantId: string,
  featureGrants: string[] | null,
  overrides: Partial<SharedEnvironment> = {},
): SharedEnvironment => ({
  itemId: `row-${tenantId}`,
  tenantId,
  isInvitationSent: true,
  isInvitationConfirmed: true,
  isCreator: false,
  enviroment: tenantId === "t-dev" ? "dev" : tenantId === "t-stg" ? "stg" : "prod",
  featureGrants,
  ...overrides,
});

const ENVIRONMENTS = [
  { tenantId: "t-dev", environment: "dev" },
  { tenantId: "t-stg", environment: "stg" },
  { tenantId: "t-prod", environment: "prod" },
];

const props = (overrides: Partial<PeopleAccessTabProps> = {}): PeopleAccessTabProps => ({
  projectGroupId: "grp",
  userId: "u-1",
  isViewerOwner: true,
  isTargetOwner: false,
  catalogMenus: [
    { menuId: "environments", actions: ["view", "migrate"] },
    { menuId: "people", actions: ["view", "invite"] },
  ],
  accessPolicies: [],
  sharedEnvironments: [env("t-dev", []), env("t-prod", [])],
  environments: ENVIRONMENTS,
  personName: "Tomas",
  isPending: false,
  ...overrides,
});

/** A row of the menu list: its text starts with the menu name, followed by its marks. */
const menuRow = (name: string) => {
  const row = screen
    .getAllByRole("button")
    .find((button) => button.querySelector("span")?.textContent === name);
  if (!row) throw new Error(`menu row ${name} not found`);
  return row;
};
const openMenu = (name: string) => fireEvent.click(menuRow(name));
const cell = (action: string, environment: string) =>
  screen.getByRole("checkbox", { name: `${action} in ${environment}` });
const clickSave = () =>
  act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
/** "Save changes" in the confirmation box (SPEC38 §4). */
const confirmInBox = () =>
  act(async () =>
    fireEvent.click(
      within(screen.getByRole("dialog")).getByRole("button", { name: "Save changes" }),
    ),
  );

describe("PeopleAccessTab, the owner's screen (SPEC37 §4)", () => {
  beforeEach(() => {
    h.features = {
      data: { features: FEATURES, isSuccess: true },
      isLoading: false,
      isError: false,
      refetch: vi.fn(),
    };
    h.save = vi.fn().mockResolvedValue({ isSuccess: true });
    h.isSaving = false;
  });

  it("is not shown to a non-owner, nor for the owner's row (C1)", () => {
    const { container, rerender } = render(
      <PeopleAccessTab {...props({ isViewerOwner: false })} />,
    );
    expect(container.firstChild).toBeNull();
    rerender(<PeopleAccessTab {...props({ isTargetOwner: true })} />);
    expect(container.firstChild).toBeNull();
  });

  it("lists project menus and console menus with one column per environment (H1)", () => {
    render(<PeopleAccessTab {...props()} />);
    expect(screen.getByRole("heading", { name: "Project access" })).toBeTruthy();
    expect(screen.getByRole("button", { name: /^Environments/ })).toBeTruthy();
    expect(screen.getByRole("button", { name: /^People/ })).toBeTruthy();
    expect(screen.getByRole("heading", { name: "All console menus" })).toBeTruthy();
    expect(menuRow("Secret")).toBeTruthy();
    expect(screen.getByRole("button", { name: /^Overview/ })).toBeTruthy();
    // Short names with the full name as tooltip.
    expect(screen.getAllByTitle("Production").length).toBeGreaterThan(0);
    expect(screen.getByText("Tomas sees no menus yet. Choose what they can do.")).toBeTruthy();
  });

  it("uses theme colours only, so the dark theme has no white cells or bars", () => {
    const { container } = render(<PeopleAccessTab {...props()} />);
    const white = () => container.querySelectorAll('[class~="bg-white"]');
    expect(white()).toHaveLength(0);
    fireEvent.click(screen.getByRole("button", { name: /^All console menus/ }));
    expect(screen.getByRole("heading", { name: "All console menus" })).toBeInTheDocument();
    expect(white()).toHaveLength(0);
  });

  it("ticking Rotate ticks View secrets, and Save sends only the changed environment (examples 1 and 2, H2, H4, C4)", async () => {
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Production"));
    expect(cell("View secrets", "Production").getAttribute("data-state")).toBe("checked");
    expect((cell("View secrets", "Production") as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByRole("status").textContent).toBe("1 change not saved");

    fireEvent.click(screen.getByRole("button", { name: "See changes" }));
    const changes = screen.getByRole("region", { name: "What will change" });
    expect(within(changes).getByText("Adds: View secrets, Rotate")).toBeTruthy();
    expect(within(changes).getByText("in Production")).toBeTruthy();

    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(h.save).toHaveBeenCalledTimes(1);
    expect(h.save).toHaveBeenCalledWith({
      projectGroupId: "grp",
      userId: "u-1",
      environments: { "t-prod": ["secrets::view", "secrets::rotate"] },
    });
    expect(screen.getByRole("status").textContent).toBe("Saved. Takes effect within 30 seconds.");
  });

  it("Cancel returns to the saved state; both buttons wait for a change", () => {
    render(<PeopleAccessTab {...props()} />);
    const cancel = screen.getByRole("button", { name: "Cancel" }) as HTMLButtonElement;
    const save = screen.getByRole("button", { name: "Save changes" }) as HTMLButtonElement;
    expect(cancel.disabled && save.disabled).toBe(true);
    openMenu("Secret");
    fireEvent.click(cell("All actions", "Development"));
    expect(screen.getByRole("status").textContent).toBe("1 change not saved");
    fireEvent.click(cancel);
    expect(screen.getByRole("status").textContent).toBe("No unsaved changes");
  });

  it("removing one action from * stores every other action (C5, example 3)", async () => {
    render(
      <PeopleAccessTab
        {...props({ sharedEnvironments: [env("t-dev", ["*"]), env("t-prod", [])] })}
      />,
    );
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Development"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(h.save.mock.calls[0][0].environments["t-dev"]).toEqual([
      "overview::domains",
      "secrets::view",
      "secrets::rotate",
      "storage::view",
      "storage::edit",
      "brand-new::frob",
    ]);
  });

  it("whole environment Full stores * and says what it means (H3, H4)", async () => {
    const user = userEvent.setup();
    render(<PeopleAccessTab {...props()} />);
    await user.click(screen.getByRole("combobox", { name: "All console menus in Development" }));
    await user.click(screen.getByRole("option", { name: "Full" }));
    fireEvent.click(screen.getByRole("button", { name: "See changes" }));
    expect(screen.getByText("Now: Full access, also to menus added later")).toBeTruthy();
    expect(screen.getByText("Includes reading secret values")).toBeTruthy();
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    // SPEC38 H10: a whole environment asks first.
    await confirmInBox();
    expect(h.save.mock.calls[0][0].environments).toEqual({ "t-dev": ["*"] });
  });

  it("a group can be set to View only; Custom shows a mixed state (H3)", async () => {
    const user = userEvent.setup();
    render(
      <PeopleAccessTab
        {...props({
          sharedEnvironments: [
            env("t-dev", ["secrets::view", "secrets::rotate"]),
            env("t-prod", []),
          ],
        })}
      />,
    );
    expect(
      screen.getByRole("combobox", { name: "Secrets & Configs in Development" }).textContent,
    ).toContain("Custom");
    await user.click(screen.getByRole("combobox", { name: "Data in Production" }));
    await user.click(screen.getByRole("option", { name: "View only" }));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(h.save.mock.calls[0][0].environments).toEqual({ "t-prod": ["storage::view"] });
  });

  it("an environment the person is not in is disabled and never sent (C2)", () => {
    render(<PeopleAccessTab {...props()} />);
    expect(screen.getAllByText("Not added").length).toBeGreaterThan(0);
    openMenu("Secret");
    expect((cell("Rotate", "Staging") as HTMLButtonElement).disabled).toBe(true);
    expect(
      screen.getByText("Tomas is not in Staging. Add it under Environment Access first."),
    ).toBeTruthy();
  });

  it("search finds menus by action name and hides All console menus (H5, example 4)", () => {
    render(<PeopleAccessTab {...props()} />);
    fireEvent.change(screen.getByRole("searchbox", { name: "Find a menu or an action" }), {
      target: { value: "rotate" },
    });
    expect(menuRow("Secret")).toBeTruthy();
    expect(() => menuRow("Storage")).toThrow();
    expect(screen.queryByRole("button", { name: "All console menus" })).toBeNull();
    fireEvent.change(screen.getByRole("searchbox", { name: "Find a menu or an action" }), {
      target: { value: "zzz" },
    });
    expect(screen.getByText("No menu or action matches your search.")).toBeTruthy();
  });

  it("closing a group shows its marks and menu count", () => {
    render(<PeopleAccessTab {...props()} />);
    fireEvent.click(screen.getByRole("button", { name: "Data" }));
    expect(
      screen.getByRole("button", { name: /Data\s*2 menus/ }).getAttribute("aria-expanded"),
    ).toBe("false");
  });

  it("more than four environments: one count per menu (H6)", () => {
    const many = ["dev", "test", "stg", "iat", "uat"].map((environment) => ({
      tenantId: `t-${environment}`,
      environment,
    }));
    render(
      <PeopleAccessTab
        {...props({
          environments: many,
          sharedEnvironments: many.map((item) =>
            env(item.tenantId, item.environment === "dev" ? ["secrets::view"] : []),
          ),
        })}
      />,
    );
    expect(screen.getByText("5 of 8 is the number of environments with access.")).toBeTruthy();
    expect(screen.getAllByText("1 of 5").length).toBeGreaterThan(0);
  });

  it("project menus have one column for the whole project and save as project (H2)", async () => {
    render(<PeopleAccessTab {...props()} />);
    openMenu("People");
    fireEvent.click(cell("Invite people", "Whole project"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(h.save).toHaveBeenCalledWith({
      projectGroupId: "grp",
      userId: "u-1",
      project: ["people::view", "people::invite"],
    });
  });

  it("Start migration says where it works (H8)", () => {
    const { rerender } = render(
      <PeopleAccessTab
        {...props({ accessPolicies: ["environments::view", "environments::migrate"] })}
      />,
    );
    openMenu("Environments");
    expect(
      screen.getByText(
        "Migration will not work yet. Tomas needs Full access in both environments and has it in none of them.",
      ),
    ).toBeTruthy();
    rerender(
      <PeopleAccessTab
        {...props({
          accessPolicies: ["environments::view", "environments::migrate"],
          sharedEnvironments: [env("t-dev", ["*"]), env("t-prod", [])],
        })}
      />,
    );
    expect(screen.getByText(/has it in only one: Development/)).toBeTruthy();
    rerender(
      <PeopleAccessTab
        {...props({
          accessPolicies: ["environments::view", "environments::migrate"],
          sharedEnvironments: [env("t-dev", ["*"]), env("t-stg", ["*"]), env("t-prod", [])],
        })}
      />,
    );
    expect(
      screen.getByText(
        "Tomas can migrate between Development, Staging. Production needs Full access first.",
      ),
    ).toBeTruthy();
  });

  it("invitation pending: says when it applies (H9)", () => {
    render(<PeopleAccessTab {...props({ personName: "Leo", isPending: true })} />);
    expect(
      screen.getByText(
        "Leo would see no menus yet. What you choose applies as soon as Leo accepts the invitation.",
      ),
    ).toBeTruthy();
  });

  it("root project: warning, marks and the Platform Admin note (H10)", () => {
    h.features = {
      data: {
        features: [
          ...FEATURES,
          { id: "tenants", group: "Platform Admin", rootOnly: true, operations: [{ id: "view" }] },
        ],
      },
      isLoading: false,
      isError: false,
      refetch: vi.fn(),
    };
    render(<PeopleAccessTab {...props()} />);
    expect(
      screen.getByText(
        "This is the root project. Secret, Users, Roles and Data Gateway here reach platform-wide data.",
      ),
    ).toBeTruthy();
    expect(screen.getAllByLabelText("Reaches platform-wide data in the root project")).toHaveLength(
      1,
    );
    expect(
      screen.getByText("Root project only. The person also needs the platform admin role."),
    ).toBeTruthy();
  });

  it("an empty feature list shows the project menus only (C6)", () => {
    h.features = { data: { features: [] }, isLoading: false, isError: false, refetch: vi.fn() };
    render(<PeopleAccessTab {...props()} />);
    expect(screen.queryByText("Console menus")).toBeNull();
    expect(screen.getByRole("heading", { name: "Environments" })).toBeTruthy();
  });

  it("a menu or action without English text shows the server's label (C7)", () => {
    render(<PeopleAccessTab {...props()} />);
    openMenu("Brand new menu");
    expect(screen.getByText("Frobnicate")).toBeTruthy();
    expect(screen.getByText("Server warning")).toBeTruthy();
  });

  it("a stored grant the list does not offer is dropped when that environment is saved (C8)", async () => {
    render(
      <PeopleAccessTab
        {...props({
          sharedEnvironments: [env("t-dev", ["gone::op", "secrets::view"]), env("t-prod", [])],
        })}
      />,
    );
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Development"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(h.save.mock.calls[0][0].environments["t-dev"]).toEqual([
      "secrets::view",
      "secrets::rotate",
    ]);
  });

  it.each([
    [
      { environment_not_shared: "x" },
      "Tomas is not in every environment you changed. Reload the page and try again.",
    ],
    [{ unknown_operation: "x" }, "The list of actions has changed. Reload the page and try again."],
    [{ other: "Server says no" }, "Server says no"],
    [{}, "The access could not be saved. Try again."],
  ])("a failed save keeps the edits and shows the reason (C3) %j", async (errors, text) => {
    h.save = vi.fn().mockResolvedValue({ isSuccess: false, errors });
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Production"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(screen.getByRole("alert").textContent).toBe(text);
    expect(screen.getByRole("status").textContent).toBe("1 change not saved");
  });

  it("a rejected save keeps the edits too (C3)", async () => {
    h.save = vi.fn().mockRejectedValue({ errors: { environment_not_shared: "x" } });
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Production"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    expect(screen.getByRole("alert").textContent).toContain("Tomas is not in every environment");
  });

  it("loading shows a skeleton; an error offers Try again", () => {
    h.features = { data: undefined, isLoading: true, isError: false, refetch: vi.fn() };
    const { rerender } = render(<PeopleAccessTab {...props()} />);
    expect(document.querySelector("[aria-busy='true']")).toBeTruthy();
    const refetch = vi.fn();
    const onRetry = vi.fn();
    h.features = { data: undefined, isLoading: false, isError: true, refetch };
    rerender(<PeopleAccessTab {...props({ onRetry })} />);
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(refetch).toHaveBeenCalled();
    expect(onRetry).toHaveBeenCalled();
  });

  it("a narrow card is two steps and keeps unsaved changes (H7)", () => {
    let callback: ResizeObserverCallback = () => undefined;
    vi.stubGlobal(
      "ResizeObserver",
      class {
        constructor(cb: ResizeObserverCallback) {
          callback = cb;
        }
        observe() {}
        disconnect() {}
      },
    );
    const onDetailStepChange = vi.fn();
    render(<PeopleAccessTab {...props({ onDetailStepChange })} />);
    act(() =>
      callback([{ contentRect: { width: 390 } } as ResizeObserverEntry], {} as ResizeObserver),
    );
    openMenu("Secret");
    expect(onDetailStepChange).toHaveBeenLastCalledWith(true);
    expect(screen.queryByRole("searchbox")).toBeNull();
    fireEvent.click(cell("Rotate", "Production"));
    fireEvent.click(screen.getByRole("button", { name: "Menus" }));
    expect(onDetailStepChange).toHaveBeenLastCalledWith(false);
    expect(screen.getByRole("searchbox", { name: "Find a menu or an action" })).toBeTruthy();
    expect(screen.getByRole("status").textContent).toBe("1 change not saved");
    vi.unstubAllGlobals();
  });

  it("inputs are disabled while saving (review of #548)", async () => {
    h.isSaving = true;
    const user = userEvent.setup();
    render(<PeopleAccessTab {...props()} />);
    expect(
      (
        screen.getByRole("combobox", {
          name: "All console menus in Development",
        }) as HTMLButtonElement
      ).disabled,
    ).toBe(true);
    await user.click(menuRow("Secret"));
    expect((cell("Rotate", "Production") as HTMLButtonElement).disabled).toBe(true);
    expect((cell("All actions", "Development") as HTMLButtonElement).disabled).toBe(true);
  });

  it("save, then tick another action: the second request contains the first change (review of #548)", async () => {
    const { rerender } = render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Production"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    // mutateAsync resolves once the people query has been refetched: the card now gets the saved rows.
    rerender(
      <PeopleAccessTab
        {...props({
          sharedEnvironments: [
            env("t-dev", []),
            env("t-prod", ["secrets::view", "secrets::rotate"]),
          ],
        })}
      />,
    );
    fireEvent.click(cell("Reveal value", "Production"));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Save changes" })));
    // SPEC38 H10: Reveal value has a warning, so the box asks first.
    await confirmInBox();
    expect(h.save.mock.calls[1][0].environments).toEqual({
      "t-prod": ["secrets::view", "secrets::reveal", "secrets::rotate"],
    });
  });
});

describe("PeopleAccessTab, confirmation before sensitive access (SPEC38 §4, §6.4)", () => {
  beforeEach(() => {
    h.features = {
      data: { features: FEATURES, isSuccess: true },
      isLoading: false,
      isError: false,
      refetch: vi.fn(),
    };
    h.save = vi.fn().mockResolvedValue({ isSuccess: true });
    h.isSaving = false;
  });

  it("lists each newly given action with its warning, and saves only after confirming (H10, E1)", async () => {
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    expect(h.save).not.toHaveBeenCalled();
    const box = screen.getByRole("dialog");
    expect(within(box).getByText("Give Tomas sensitive access?")).toBeTruthy();
    expect(
      within(box).getByText("Check these before you save. Tomas can use them within 30 seconds."),
    ).toBeTruthy();
    expect(within(box).getByText("Secret in Production")).toBeTruthy();
    expect(within(box).getByText("Reveal value")).toBeTruthy();
    expect(within(box).getByText("Shows the secret in plain text")).toBeTruthy();
    await confirmInBox();
    expect(h.save).toHaveBeenCalledTimes(1);
    expect(h.save.mock.calls[0][0].environments).toEqual({
      "t-prod": ["secrets::view", "secrets::reveal"],
    });
    expect(screen.queryByRole("dialog")).toBeNull();
  });

  it("a 61 letter name wraps at any letter in the title and the text, in full (os#640)", async () => {
    const longName = "Ada Wolfeschlegelsteinhausenbergerdorffvoralternwarengewissenhaft";
    render(<PeopleAccessTab {...props({ personName: longName })} />);
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    const box = screen.getByRole("dialog");
    const title = within(box).getByText(`Give ${longName} sensitive access?`);
    const description = within(box).getByText(
      `Check these before you save. ${longName} can use them within 30 seconds.`,
    );
    for (const element of [title, description]) {
      expect(element.className).toContain("wrap-anywhere");
      expect(element.className).not.toContain("break-words");
      expect(element.className).not.toContain("wrap-break-word");
    }
  });

  it("an action without a warning saves at once (H11, E2)", async () => {
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Production"));
    await clickSave();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(h.save).toHaveBeenCalledTimes(1);
  });

  it("removing a sensitive action never asks (E3)", async () => {
    render(
      <PeopleAccessTab
        {...props({
          sharedEnvironments: [
            env("t-dev", []),
            env("t-prod", ["secrets::view", "secrets::reveal"]),
          ],
        })}
      />,
    );
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(h.save).toHaveBeenCalledTimes(1);
  });

  it("an environment that was Full gives nothing new (E5)", async () => {
    render(
      <PeopleAccessTab
        {...props({ sharedEnvironments: [env("t-dev", []), env("t-prod", ["*"])] })}
      />,
    );
    openMenu("Secret");
    fireEvent.click(cell("Rotate", "Production"));
    await clickSave();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(h.save).toHaveBeenCalledTimes(1);
  });

  it("project menus never open the box", async () => {
    render(<PeopleAccessTab {...props()} />);
    fireEvent.click(screen.getByRole("button", { name: /^Environments/ }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Start migration in Whole project" }));
    await clickSave();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(h.save).toHaveBeenCalledTimes(1);
  });

  it("Full shows the Full block only, and a view ticked by the rule counts with its warning", async () => {
    const user = userEvent.setup();
    render(<PeopleAccessTab {...props()} />);
    await user.click(screen.getByRole("combobox", { name: "All console menus in Development" }));
    await user.click(screen.getByRole("option", { name: "Full" }));
    openMenu("Brand new menu");
    fireEvent.click(cell("Frobnicate", "Production"));
    await clickSave();
    const box = screen.getByRole("dialog");
    expect(within(box).getByText("Development, the whole environment")).toBeTruthy();
    expect(within(box).getByText("Full access, also to menus added later")).toBeTruthy();
    expect(
      within(box).getByText(
        "Includes every sensitive action, such as reading secret values, the mailbox and logs",
      ),
    ).toBeTruthy();
    expect(within(box).getByText("Brand new menu in Production")).toBeTruthy();
    expect(within(box).getByText("Server warning")).toBeTruthy();
    expect(within(box).queryByText("Secret in Development")).toBeNull();
  });

  it("says when the actions apply for a person who has not accepted yet", async () => {
    render(<PeopleAccessTab {...props({ isPending: true })} />);
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    expect(
      screen.getByText(
        "Check these before you save. Tomas can use them as soon as they accept the invitation.",
      ),
    ).toBeTruthy();
  });

  it("Cancel keeps every edit and sends no request (C13)", async () => {
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Cancel" }));
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(h.save).not.toHaveBeenCalled();
    expect(
      (cell("Reveal value", "Production") as HTMLButtonElement).getAttribute("aria-checked"),
    ).toBe("true");
    expect(screen.getByText("1 change not saved")).toBeTruthy();
  });

  it("a failed save closes the box, shows the reason and keeps the edits (C13)", async () => {
    h.save = vi.fn().mockResolvedValue({ isSuccess: false, errors: { unknown_operation: "x" } });
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    await confirmInBox();
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(
      screen.getByText("The list of actions has changed. Reload the page and try again."),
    ).toBeTruthy();
    expect(screen.getByText("1 change not saved")).toBeTruthy();
  });

  it("two clicks on Save changes in the box send one request (C14)", async () => {
    let resolve: (value: unknown) => void = () => undefined;
    h.save = vi.fn().mockImplementation(
      () =>
        new Promise((done) => {
          resolve = done;
        }),
    );
    render(<PeopleAccessTab {...props()} />);
    openMenu("Secret");
    fireEvent.click(cell("Reveal value", "Production"));
    await clickSave();
    const confirm = within(screen.getByRole("dialog")).getByRole("button", {
      name: "Save changes",
    });
    fireEvent.click(confirm);
    fireEvent.click(confirm);
    await act(async () => resolve({ isSuccess: true }));
    expect(h.save).toHaveBeenCalledTimes(1);
  });

  it.each(["Cancel", "Escape"])(
    "focus goes back to Save changes when the box closes with %s (§4 Accessibility)",
    async (how) => {
      render(<PeopleAccessTab {...props()} />);
      openMenu("Secret");
      fireEvent.click(cell("Reveal value", "Production"));
      await clickSave();
      const box = screen.getByRole("dialog");
      if (how === "Cancel") fireEvent.click(within(box).getByRole("button", { name: "Cancel" }));
      else fireEvent.keyDown(box, { key: "Escape" });
      await waitFor(() => expect(screen.queryByRole("dialog")).toBeNull());
      await waitFor(() =>
        expect(document.activeElement).toBe(screen.getByRole("button", { name: "Save changes" })),
      );
    },
  );
});
