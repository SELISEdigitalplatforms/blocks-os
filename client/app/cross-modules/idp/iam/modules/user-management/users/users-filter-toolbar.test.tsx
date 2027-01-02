import { act, render, screen, fireEvent } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  setQueryParams: vi.fn(),
  queryParams: {} as Record<string, string>,
  organizations: [
    { itemId: "default", name: "Default" },
    { itemId: "org-1", name: "Acme" },
  ] as unknown[],
  isMultiOrgEnabled: true,
  lastFilters: [] as Array<{
    key: string;
    type: string;
    label: string;
    props?: {
      disabled?: boolean;
      numberOfMonths?: number;
      hasMore?: boolean;
      isLoadingMore?: boolean;
      onLoadMore?: () => void;
      portalled?: boolean;
    };
  }>,
  lastShowFirstFilterOnMobile: undefined as boolean | undefined,
  lastDisplayMode: undefined as "responsive" | "sheet" | undefined,
  lastSheetTriggerLabel: undefined as string | undefined,
  lastRoleOptionsPayload: null as { organizationIds: string[] } | null,
  fetchNextPage: vi.fn(),
  hasNextPage: false,
  isFetchingNextPage: false,
  lastValues: {} as Record<string, unknown>,
  lastOnChange: (() => undefined) as (key: string, value: unknown) => void,
}));

vi.mock("nuqs", () => ({
  parseAsArrayOf: () => ({ withDefault: (d: unknown) => ({ _d: d }) }),
  parseAsInteger: { withDefault: (d: unknown) => ({ _d: d }) },
  parseAsString: { withDefault: (d: unknown) => ({ _d: d }) },
  useQueryStates: () => [h.queryParams, h.setQueryParams],
}));
vi.mock("@seliseblocks/genesis-os", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@seliseblocks/genesis-os")>()),
  useProjectStore: () => ({ selectedProject: { tenantId: "tenant-1" } }),
}));
vi.mock("@blocks-idp/iam/hooks/use-organization", () => ({
  useGetEnabledOrganizationsInfinite: () => ({
    data: { pages: [{ organizations: h.organizations }] },
    isLoading: false,
    hasNextPage: h.hasNextPage,
    isFetchingNextPage: h.isFetchingNextPage,
    fetchNextPage: h.fetchNextPage,
  }),
  getEnabledOrganizationsFromPages: (pages: Array<{ organizations: unknown[] }>) =>
    pages.flatMap((page) => page.organizations),
  useGetOrganizationConfig: () => ({ data: { isMultiOrgEnabled: h.isMultiOrgEnabled } }),
}));
vi.mock("@blocks-idp/iam/hooks/use-roles", () => ({
  useGetRoleFilterOptions: (payload: { organizationIds: string[] }) => {
    h.lastRoleOptionsPayload = payload;
    return {
      data: [
        { label: "Admin", value: "admin" },
        { label: "Auditor", value: "auditor" },
      ],
      isLoading: false,
    };
  },
}));
vi.mock("@/components/filter-toolbar", () => ({
  FilterToolbar: ({
    filters,
    onChange,
    onReset,
    showFirstFilterOnMobile,
    displayMode,
    sheetTriggerLabel,
    values,
  }: {
    filters: Array<{
      key: string;
      type: string;
      label: string;
      props?: {
        disabled?: boolean;
        numberOfMonths?: number;
        hasMore?: boolean;
        isLoadingMore?: boolean;
        onLoadMore?: () => void;
        portalled?: boolean;
      };
    }>;
    onChange: (key: string, value: unknown) => void;
    onReset: () => void;
    showFirstFilterOnMobile?: boolean;
    displayMode?: "responsive" | "sheet";
    sheetTriggerLabel?: string;
    values?: Record<string, unknown>;
  }) => {
    h.lastFilters = filters;
    h.lastValues = values ?? {};
    h.lastOnChange = onChange;
    h.lastShowFirstFilterOnMobile = showFirstFilterOnMobile;
    h.lastDisplayMode = displayMode;
    h.lastSheetTriggerLabel = sheetTriggerLabel;
    return (
      <div>
        <button onClick={() => onChange("search", { selected: "email", value: "abc" })}>
          change-search
        </button>
        <button
          onClick={() => onChange("joinedOn", { from: new Date("2020-01-01"), to: undefined })}
        >
          change-date
        </button>
        <button onClick={() => onChange("organizationIds", ["org-1"])}>change-orgs</button>
        <button onClick={() => onChange("roles", ["admin"])}>change-roles</button>
        <button onClick={() => onChange("accountStates", ["Suspended", "LockedOut"])}>
          change-status
        </button>
        <button onClick={onReset}>reset</button>
      </div>
    );
  },
  useSortQueryParams: () => ({ sortQueryParams: {}, setSortQueryParams: vi.fn() }),
}));

import { DropdownSearchInput } from "@/components/filter-toolbar/dropdown-search-input/dropdown-search-input";
import {
  UsersSearchFilter,
  UsersDateFilters,
  rangeToIso,
  isoToRange,
} from "./users-filter-toolbar";

beforeEach(() => {
  vi.clearAllMocks();
  h.queryParams = {
    "selected-filter": "name",
    name: "",
    email: "",
    organizationIds: [],
    roles: [],
  } as unknown as Record<string, string>;
  h.organizations = [
    { itemId: "default", name: "Default" },
    { itemId: "org-1", name: "Acme" },
  ];
  h.isMultiOrgEnabled = true;
  h.lastFilters = [];
  h.lastShowFirstFilterOnMobile = undefined;
  h.lastDisplayMode = undefined;
  h.lastSheetTriggerLabel = undefined;
  h.lastRoleOptionsPayload = null;
  h.fetchNextPage.mockReset();
  h.hasNextPage = false;
  h.isFetchingNextPage = false;
});

describe("users-filter-toolbar helpers", () => {
  it("rangeToIso converts dates and strings to iso, undefined otherwise", () => {
    expect(rangeToIso(null)).toEqual({ from: undefined, to: undefined });
    const d = new Date("2021-05-01T00:00:00.000Z");
    expect(rangeToIso({ from: d, to: "2021-06-01" })).toEqual({
      from: d.toISOString(),
      to: "2021-06-01",
    });
  });

  it("isoToRange parses iso strings into Date objects", () => {
    const r = isoToRange("2021-05-01", "");
    expect(r.from).toBeInstanceOf(Date);
    expect(r.to).toBeUndefined();
  });
});

describe("UsersSearchFilter", () => {
  it("updates the query params when the search filter changes", () => {
    render(<UsersSearchFilter />);
    fireEvent.click(screen.getByText("change-search"));
    expect(h.setQueryParams).toHaveBeenCalled();
  });

  it("resets the query params", () => {
    render(<UsersSearchFilter />);
    fireEvent.click(screen.getByText("reset"));
    expect(h.setQueryParams).toHaveBeenCalledWith(null);
  });
  // os#660 H21: the real search box with this toolbar's settings (0.3 s, text cleared).
  it("a field picked within the delay stays picked and the text stays cleared (#586)", () => {
    vi.useFakeTimers();
    try {
      render(<UsersSearchFilter />);
      const search = h.lastFilters.find((filter) => filter.key === "search")!;
      render(
        <DropdownSearchInput
          {...(search.props as { options: { label: string; value: string }[] })}
          value={h.lastValues.search as { selected: string; value: string }}
          onChange={(value) => h.lastOnChange("search", value)}
        />,
      );
      const input = screen.getByPlaceholderText("Minimum 3 characters\u2026") as HTMLInputElement;
      fireEvent.change(input, { target: { value: "ann" } });
      act(() => vi.advanceTimersByTime(100));
      fireEvent.keyDown(screen.getByRole("combobox"), { key: "Enter" });
      // The options show icons only; Email is the first.
      fireEvent.click(screen.getAllByRole("option")[0]);
      act(() => vi.advanceTimersByTime(1000));

      expect(input.value).toBe("");
      expect(h.setQueryParams).toHaveBeenCalledTimes(1);
      const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
      expect(updater({})).toMatchObject({ "selected-filter": "email", name: "", email: "" });
    } finally {
      vi.useRealTimers();
    }
  });
});

describe("UsersDateFilters", () => {
  it("updates the range query params when a date filter changes", () => {
    render(<UsersDateFilters />);
    fireEvent.click(screen.getByText("change-date"));
    expect(h.setQueryParams).toHaveBeenCalled();
  });

  it("clears roles when the organization filter changes", () => {
    render(<UsersDateFilters />);
    fireEvent.click(screen.getByText("change-orgs"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({ roles: ["admin"], page: 2 })).toEqual({
      roles: [],
      page: 0,
      organizationIds: ["org-1"],
    });
  });

  it("offers every account state, plus Locked out, in one multi-select", () => {
    render(<UsersDateFilters />);
    const statusFilter = h.lastFilters.find((filter) => filter.key === "accountStates") as
      { type: string; label: string; props?: { options?: Array<{ value: string }> } } | undefined;
    expect(statusFilter?.type).toBe("MultiSelect");
    expect(statusFilter?.label).toBe("Status");
    expect(statusFilter?.props?.options?.map((option) => option.value)).toEqual([
      "Active",
      "PendingVerification",
      "Suspended",
      "Deactivated",
      "LockedOut",
    ]);
  });

  it("stores the chosen states and returns to the first page", () => {
    render(<UsersDateFilters />);
    fireEvent.click(screen.getByText("change-status"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({ page: 2 })).toEqual({ accountStates: ["Suspended", "LockedOut"], page: 0 });
  });

  it("updates roles without changing organizations", () => {
    render(<UsersDateFilters />);
    fireEvent.click(screen.getByText("change-roles"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({ organizationIds: ["org-1"] })).toEqual({
      organizationIds: ["org-1"],
      roles: ["admin"],
      page: 0,
    });
  });

  it("hides organization and role filters when no organizations are available", () => {
    h.organizations = [];
    render(<UsersDateFilters />);
    // Status does not depend on organizations, so it stays.
    expect(h.lastFilters.map((filter) => filter.key)).toEqual([
      "accountStates",
      "joinedOn",
      "lastLogin",
      "lastUpdatedDate",
    ]);
  });

  it("shows roles for the default organization when multi-org is disabled", () => {
    h.isMultiOrgEnabled = false;
    h.organizations = [];
    render(<UsersDateFilters />);

    expect(h.lastFilters.map((filter) => filter.key)).toContain("roles");
    expect(h.lastFilters.map((filter) => filter.key)).not.toContain("organizationIds");
    expect(h.lastRoleOptionsPayload?.organizationIds).toEqual(["default"]);
    expect(h.lastFilters.find((filter) => filter.key === "roles")?.props?.disabled).toBe(false);
  });

  it("disables roles and skips role option loading until an organization is selected", () => {
    render(<UsersDateFilters />);
    const rolesFilter = h.lastFilters.find((filter) => filter.key === "roles");
    expect(rolesFilter?.props?.disabled).toBe(true);
    expect(h.lastRoleOptionsPayload?.organizationIds).toEqual([]);
  });

  it("keeps all advanced filters inside one sheet at every breakpoint", () => {
    render(<UsersDateFilters />);
    expect(h.lastDisplayMode).toBe("sheet");
    expect(h.lastSheetTriggerLabel).toBe("Filters");
    expect(
      h.lastFilters
        .filter((filter) => filter.type === "DateRange")
        .every((filter) => filter.props?.numberOfMonths === 1),
    ).toBe(true);
  });

  it("passes organization pagination state to the multi-select", () => {
    h.hasNextPage = true;
    h.isFetchingNextPage = true;
    render(<UsersDateFilters />);

    const organizationFilter = h.lastFilters.find((filter) => filter.key === "organizationIds");
    expect(organizationFilter?.props).toMatchObject({
      hasMore: true,
      isLoadingMore: true,
      onLoadMore: h.fetchNextPage,
      portalled: false,
    });
  });

  it("loads role options for selected organizations", () => {
    h.queryParams.organizationIds = ["org-1"] as unknown as string;
    render(<UsersDateFilters />);
    const rolesFilter = h.lastFilters.find((filter) => filter.key === "roles");
    expect(rolesFilter?.props?.disabled).toBe(false);
    expect(h.lastRoleOptionsPayload?.organizationIds).toEqual(["org-1"]);
  });

  it("resets the date query params", () => {
    render(<UsersDateFilters />);
    fireEvent.click(screen.getByText("reset"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({ name: "alice", page: 3 })).toEqual({
      name: "alice",
      organizationIds: [],
      roles: [],
      accountStates: [],
      "joinedOn-start": "",
      "joinedOn-end": "",
      "lastLogin-start": "",
      "lastLogin-end": "",
      "lastUpdatedDate-start": "",
      "lastUpdatedDate-end": "",
      page: 0,
    });
  });
});
