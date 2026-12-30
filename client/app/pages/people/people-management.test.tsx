import type { ReactNode } from "react";
import { fireEvent, render, screen } from "@testing-library/react";
import { NuqsTestingAdapter } from "nuqs/adapters/testing";
import { beforeEach, describe, expect, it, vi } from "vitest";

vi.stubGlobal("matchMedia", (query: string) => ({
  matches: false,
  media: query,
  onchange: null,
  addListener: vi.fn(),
  removeListener: vi.fn(),
  addEventListener: vi.fn(),
  removeEventListener: vi.fn(),
  dispatchEvent: vi.fn(),
}));

vi.stubGlobal(
  "ResizeObserver",
  class {
    observe() {}
    unobserve() {}
    disconnect() {}
  },
);

const h = vi.hoisted(() => ({
  isOwner: true,
  people: {
    isLoading: false,
    data: undefined as
      | {
          peoples: Array<{ peopleDetails: { email?: string } }>;
          isOwner: boolean;
        }
      | undefined,
  },
}));

vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedTenantGroup: "tg-1" }),
}));
vi.mock("@/hooks/use-project-access", () => ({
  useProjectPermissions: () => ({ isOwner: h.isOwner, can: () => true, menus: [] }),
}));
vi.mock("@/hooks/use-people", () => ({
  useGetPeople: () => h.people,
}));

// Isolate the component under test from its data-fetching children.
vi.mock("./people-list", () => ({
  PeopleList: () => <div>people list</div>,
}));

// The filter toolbar hook is backed by nuqs, which needs a framework adapter.
// Stub it so the component can read stable query params without one.
vi.mock("./people-filter-toolbar", () => ({
  usePeopleFilterQueryParams: () => ({
    queryParams: { page: 0, pageSize: 10, search: "", searchField: "email" },
    setQueryParams: vi.fn(),
  }),
}));

vi.mock("./invite-people", () => ({
  InvitePeople: ({
    existingEmails,
    canInvite,
  }: {
    existingEmails: string[];
    canInvite: boolean;
  }) => (
    <div>
      <span data-testid="existing-emails">{existingEmails.join(",")}</span>
      <span data-testid="is-owner">{String(canInvite)}</span>
    </div>
  ),
}));

vi.mock("./access-history/access-history-tab", () => ({
  AccessHistoryTab: ({ projectGroupId }: { projectGroupId: string }) => (
    <div>history of {projectGroupId}</div>
  ),
}));

import { PeopleManagement } from "./people-management";

const renderAt = (search = "", node: ReactNode = <PeopleManagement />) =>
  render(<NuqsTestingAdapter searchParams={search}>{node}</NuqsTestingAdapter>);

describe("PeopleManagement", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    h.people = { isLoading: false, data: undefined };
    h.isOwner = true;
  });

  it("shows the loading skeleton and no header while fetching", () => {
    h.people = { isLoading: true, data: undefined };
    renderAt();
    expect(screen.queryByText("People")).toBeNull();
    expect(screen.queryByText("people list")).toBeNull();
  });

  it("renders the header and forwards existing emails / owner flag to InvitePeople", () => {
    h.people = {
      isLoading: false,
      data: {
        isOwner: true,
        peoples: [
          { peopleDetails: { email: "ADA@example.com" } },
          { peopleDetails: { email: "grace@example.com" } },
          { peopleDetails: { email: undefined } },
        ],
      },
    };

    renderAt();

    expect(screen.getByRole("heading", { name: "People" })).toBeTruthy();
    expect(screen.getByText("people list")).toBeTruthy();
    // Emails are lowercased and undefined entries filtered out.
    expect(screen.getByTestId("existing-emails").textContent).toBe(
      "ada@example.com,grace@example.com",
    );
    expect(screen.getByTestId("is-owner").textContent).toBe("true");
  });

  describe("Access history tab (SPEC38 §4)", () => {
    beforeEach(() => {
      h.people = { isLoading: false, data: { isOwner: true, peoples: [] } };
    });

    it("gives the owner the People and Access history tabs; History opens the tab (H1)", () => {
      renderAt();
      expect(screen.getByRole("tab", { name: "People" })).toBeTruthy();
      const history = screen.getByRole("tab", { name: "Access history" });
      expect(screen.getByText("people list")).toBeTruthy();
      fireEvent.mouseDown(history);
      fireEvent.click(history);
      expect(screen.getByText("history of tg-1")).toBeTruthy();
      expect(screen.queryByText("people list")).toBeNull();
    });

    it("opens the history tab from the address, so reload and back keep it", () => {
      renderAt("?tab=history");
      expect(screen.getByText("history of tg-1")).toBeTruthy();
      expect(
        screen.getByRole("tab", { name: "Access history" }).getAttribute("aria-selected"),
      ).toBe("true");
    });

    it("shows a member neither tabs nor the history, also for ?tab=history (C1)", () => {
      h.isOwner = false;
      renderAt("?tab=history");
      expect(screen.queryByRole("tab")).toBeNull();
      expect(screen.queryByText(/history of/)).toBeNull();
      expect(screen.getByText("people list")).toBeTruthy();
    });
  });
});
