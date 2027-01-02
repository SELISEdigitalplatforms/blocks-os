import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { NuqsTestingAdapter, type UrlUpdateEvent } from "nuqs/adapters/testing";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type {
  IAccessHistoryEntry,
  IAccessHistoryQuery,
} from "@blocks-identifier/models/project-access.model";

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

const h = vi.hoisted(() => ({
  featuresLoading: false,
  history: {
    data: undefined as unknown,
    isLoading: false,
    isError: false,
    isSuccess: true,
    refetch: vi.fn(),
  },
  queries: [] as IAccessHistoryQuery[],
  people: { data: undefined as unknown },
}));

vi.mock("@/hooks/use-project-access", () => ({
  useProjectAccessHistory: (query: IAccessHistoryQuery) => {
    h.queries.push(query);
    return h.history;
  },
  useProjectFeatures: () => ({
    isLoading: h.featuresLoading,
    data: {
      features: [
        {
          id: "email-management",
          label: "Email Management",
          rootOnly: false,
          operations: [
            { id: "view", label: "View templates" },
            { id: "mailbox", label: "Read mailbox", warn: "Opens sent and received emails" },
          ],
        },
      ],
    },
  }),
}));
vi.mock("@/hooks/use-people", () => ({
  useGetPeople: () => h.people,
}));
vi.mock("../use-project-environments", () => ({
  useProjectEnvironments: () => ({
    environments: [
      { tenantId: "t-dev", environment: "dev" },
      { tenantId: "t-stg", environment: "stg" },
    ],
  }),
}));

import { AccessHistoryTab } from "./access-history-tab";

const changed: IAccessHistoryEntry = {
  itemId: "e-1",
  kind: "AccessChanged",
  createdDate: "2026-12-28T09:42:00Z",
  person: { userId: "u-tomas", name: "Tomas Reyes", email: "tomas@example.com", inProject: true },
  changedBy: { userId: "u-mira", name: "Mira Castellan", email: "mira@example.com" },
  environments: [
    {
      tenantId: "t-stg",
      name: "stg",
      before: ["email-management::view"],
      after: ["email-management::view", "email-management::mailbox"],
    },
  ],
  project: null,
  sensitive: true,
  alreadyMember: false,
  stillMember: false,
};

const removed: IAccessHistoryEntry = {
  ...changed,
  itemId: "e-2",
  kind: "Removed",
  person: { userId: "u-leo", email: "leo@example.com", inProject: false },
  changedBy: null,
  environments: [{ tenantId: "t-dev", name: "dev", before: [], after: null }],
  sensitive: false,
};

const withEntries = (changes: IAccessHistoryEntry[], totalCount = changes.length) => {
  h.history = {
    data: { isSuccess: true, totalCount, changes },
    isLoading: false,
    isError: false,
    isSuccess: true,
    refetch: vi.fn(),
  };
};

const renderTab = (search = "", onUrlUpdate?: (event: UrlUpdateEvent) => void) =>
  render(
    <NuqsTestingAdapter searchParams={search} onUrlUpdate={onUrlUpdate}>
      <AccessHistoryTab projectGroupId="grp" />
    </NuqsTestingAdapter>,
  );

describe("AccessHistoryTab (SPEC38 §4)", () => {
  beforeEach(() => {
    h.queries = [];
    h.featuresLoading = false;
    h.people = { data: undefined };
    withEntries([changed, removed]);
  });

  it("lists the entries with their columns, badge and texts (H1)", () => {
    renderTab();
    const table = screen.getByRole("table");
    for (const column of ["When", "Person", "What changed", "Environments", "Changed by"]) {
      expect(within(table).getByRole("columnheader", { name: column })).toBeTruthy();
    }
    expect(within(table).getByText("Tomas Reyes")).toBeTruthy();
    expect(within(table).getByText("Sensitive")).toBeTruthy();
    expect(within(table).getByText("Email Management: 1 action added")).toBeTruthy();
    expect(within(table).getByText("Mira Castellan")).toBeTruthy();
    expect(within(table).getByText("leo@example.com")).toBeTruthy();
    expect(within(table).getByText("No longer in the project")).toBeTruthy();
    expect(within(table).getByText("Unknown")).toBeTruthy();
    expect(
      screen.getAllByText("Changes made before the history was added are not listed."),
    ).toHaveLength(1);
    expect(h.queries.at(-1)).toMatchObject({ projectGroupId: "grp", page: 0, pageSize: 10 });
  });

  it("Show details lists what was added and its warning (H9)", () => {
    renderTab();
    const table = screen.getByRole("table");
    const toggle = within(table).getByRole("button", { name: "Show details" });
    expect(toggle.getAttribute("aria-expanded")).toBe("false");
    fireEvent.click(toggle);
    expect(toggle.getAttribute("aria-expanded")).toBe("true");
    expect(within(table).getByText("Email Management in Staging")).toBeTruthy();
    expect(within(table).getByText("Read mailbox")).toBeTruthy();
    expect(within(table).getByText("Read mailbox: Opens sent and received emails")).toBeTruthy();
    fireEvent.click(within(table).getByRole("button", { name: "Hide details" }));
    expect(within(table).queryByText("Read mailbox")).toBeNull();
  });

  it("sends the filters of the address and ignores a search under 3 characters (H7, C8)", () => {
    renderTab(
      "?historySearch=to&historyEnvironments=t-stg&historyChanges=Invited,Removed&historyPage=2",
    );
    expect(h.queries.at(-1)).toMatchObject({
      page: 2,
      search: undefined,
      environments: ["t-stg"],
      changes: ["Invited", "Removed"],
    });
    h.queries = [];
    renderTab("?historySearch=tomas@example.com&historySearchField=email");
    expect(h.queries.at(-1)).toMatchObject({ search: "tomas@example.com", searchField: "email" });
  });

  it("one person: the chip names them, hides the search, and × shows everyone (H8)", async () => {
    withEntries([changed]);
    const onUrlUpdate = vi.fn();
    renderTab("?tab=history&person=u-tomas", onUrlUpdate);
    expect(h.queries.at(-1)).toMatchObject({ userId: "u-tomas" });
    expect(screen.getByText("Person: Tomas Reyes")).toBeTruthy();
    expect(screen.queryByPlaceholderText("Minimum 3 characters…")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Show everyone" }));
    await waitFor(() => expect(onUrlUpdate).toHaveBeenCalled());
    const last = onUrlUpdate.mock.calls.at(-1)?.[0] as UrlUpdateEvent;
    expect(last.searchParams.get("person")).toBeNull();
    expect(last.searchParams.get("tab")).toBe("history");
  });

  it("the chip falls back to the person's People row when they have no entry yet", () => {
    withEntries([]);
    h.people = {
      data: { peoples: [{ peopleDetails: { firstName: "Leo", email: "leo@example.com" } }] },
    };
    renderTab("?person=u-leo");
    expect(screen.getByText("Person: Leo")).toBeTruthy();
    expect(screen.getByText("No changes match these filters.")).toBeTruthy();
  });

  it("empty: 'No changes yet' with the explanation and the footer sentence (C10, E15)", () => {
    withEntries([]);
    renderTab();
    expect(screen.getByText("No changes yet")).toBeTruthy();
    expect(
      screen.getByText(
        "When you invite someone, remove them or change what they can do, it is listed here. Changes made before the history was added are not listed.",
      ),
    ).toBeTruthy();
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("no match: the sentence and Reset, which clears every filter (C10, H7)", async () => {
    withEntries([]);
    const onUrlUpdate = vi.fn();
    renderTab("?tab=history&historyChanges=Joined", onUrlUpdate);
    expect(screen.getByText("No changes match these filters.")).toBeTruthy();
    fireEvent.click(screen.getAllByRole("button", { name: "Reset" }).at(-1) as HTMLElement);
    await waitFor(() => expect(onUrlUpdate).toHaveBeenCalled());
    const last = onUrlUpdate.mock.calls.at(-1)?.[0] as UrlUpdateEvent;
    expect(last.searchParams.get("historyChanges")).toBeNull();
    expect(last.searchParams.get("tab")).toBe("history");
  });

  it("loading shows skeleton rows", () => {
    h.history = { ...h.history, data: undefined, isLoading: true };
    const { container } = renderTab();
    expect(container.querySelector('[aria-busy="true"]')).toBeTruthy();
    expect(screen.queryByRole("table")).toBeNull();
  });

  it("an error shows the message with Try again (C9)", () => {
    const refetch = vi.fn();
    h.history = { data: undefined, isLoading: false, isError: true, isSuccess: false, refetch };
    renderTab();
    expect(screen.getByRole("alert").textContent).toContain(
      "The access history could not be loaded.",
    );
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(refetch).toHaveBeenCalled();
  });

  it("a refused answer is shown as an error as well", () => {
    h.history = {
      data: { isSuccess: false, totalCount: 0, changes: [] },
      isLoading: false,
      isError: false,
      isSuccess: true,
      refetch: vi.fn(),
    };
    renderTab();
    expect(screen.getByRole("alert")).toBeTruthy();
  });

  it("renders each entry as a stacked block for narrow screens too", () => {
    renderTab();
    const blocks = screen
      .getAllByRole("listitem")
      .filter((item) => item.className.includes("rounded-lg"));
    expect(blocks).toHaveLength(2);
    expect(within(blocks[0]).getByText("by Mira Castellan")).toBeTruthy();
  });

  it("waits for the list of actions before showing the entries (review point 5)", () => {
    h.featuresLoading = true;
    const { container } = renderTab();
    expect(container.querySelector('[aria-busy="true"]')).toBeTruthy();
    expect(screen.queryByRole("table")).toBeNull();
  });

  // os#660 §6.5 (#586), E7: a field picked within the 2 s delay stays picked.
  it("a field picked within the delay stays picked, and nobody is searched by name (H18, H19)", () => {
    vi.useFakeTimers();
    try {
      renderTab();
      // The toolbar renders the box for wide and for narrow screens; the first is enough.
      fireEvent.change(screen.getAllByPlaceholderText("Minimum 3 characters…")[0], {
        target: { value: "ann@example.com" },
      });
      act(() => vi.advanceTimersByTime(1000));
      fireEvent.keyDown(screen.getAllByRole("combobox")[0], { key: "Enter" });
      fireEvent.click(screen.getByRole("option", { name: "Email" }));
      act(() => vi.advanceTimersByTime(3000));

      expect(h.queries.at(-1)).toMatchObject({ search: "ann@example.com", searchField: "email" });
      expect(
        h.queries.some(
          (query) => query.search === "ann@example.com" && query.searchField !== "email",
        ),
      ).toBe(false);
      expect(screen.getAllByRole("combobox")[0].textContent).toContain("Email");
    } finally {
      vi.useRealTimers();
    }
  });
});
