import { act, render, screen, fireEvent } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";

const h = vi.hoisted(() => ({
  setQueryParams: vi.fn(),
  queryParams: {} as Record<string, string>,
  lastRoleOptionsPayload: null as { projectKey: string; organizationIds: string[] } | null,
  lastFilters: [] as Array<{ key: string; props?: unknown }>,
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
vi.mock("@blocks-idp/iam/hooks/use-roles", () => ({
  useGetRoleFilterOptions: (payload: { projectKey: string; organizationIds: string[] }) => {
    h.lastRoleOptionsPayload = payload;
    return { data: [{ label: "Admin", value: "admin" }], isLoading: false };
  },
}));
vi.mock("@/components/filter-toolbar", () => ({
  FilterToolbar: ({
    filters,
    values,
    onChange,
    onReset,
  }: {
    filters: Array<{ key: string; props?: unknown }>;
    values: Record<string, unknown>;
    onChange: (key: string, value: unknown) => void;
    onReset: () => void;
  }) => {
    h.lastFilters = filters;
    h.lastValues = values;
    h.lastOnChange = onChange;
    return (
      <div>
        <button onClick={() => onChange("search", { selected: "name", value: "abc" })}>
          change-name
        </button>
        <button onClick={() => onChange("search", { selected: "email", value: "a@b.co" })}>
          change-email
        </button>
        <button onClick={() => onChange("roles", ["admin"])}>change-roles</button>
        <button onClick={() => onChange("other", "x")}>change-other</button>
        <button onClick={onReset}>reset</button>
      </div>
    );
  },
  useSortQueryParams: () => ({ sortQueryParams: {}, setSortQueryParams: vi.fn() }),
}));

import { DropdownSearchInput } from "@/components/filter-toolbar/dropdown-search-input/dropdown-search-input";
import { OrganizationUsersFilterToolbar } from "./organization-users-filter-toolbar";

beforeEach(() => {
  vi.clearAllMocks();
  h.queryParams = {
    "selected-filter": "name",
    name: "",
    email: "",
    roles: [],
  } as unknown as Record<string, string>;
  h.lastRoleOptionsPayload = null;
});

describe("OrganizationUsersFilterToolbar", () => {
  it("maps a name search into the name query param", () => {
    render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
    fireEvent.click(screen.getByText("change-name"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({})).toEqual({
      "selected-filter": "name",
      name: "abc",
      email: "",
      page: 0,
    });
  });

  it("maps an email search into the email query param", () => {
    render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
    fireEvent.click(screen.getByText("change-email"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({})).toEqual({
      "selected-filter": "email",
      name: "",
      email: "a@b.co",
      page: 0,
    });
  });

  it("handles non-search keys generically", () => {
    render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
    fireEvent.click(screen.getByText("change-other"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({})).toEqual({ other: "x", page: 0 });
  });

  it("resets all query params", () => {
    render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
    fireEvent.click(screen.getByText("reset"));
    expect(h.setQueryParams).toHaveBeenCalledWith(null);
  });

  it("updates selected roles", () => {
    render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
    fireEvent.click(screen.getByText("change-roles"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({})).toEqual({ roles: ["admin"], page: 0 });
  });

  it("loads role options for the selected organization only", () => {
    render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
    expect(h.lastRoleOptionsPayload).toEqual({
      projectKey: "tenant-1",
      organizationIds: ["org-1"],
    });
  });

  // os#660 H21: the real search box with this toolbar's settings (0.3 s, text cleared).
  it("a field picked within the delay stays picked and the text stays cleared (#586)", () => {
    vi.useFakeTimers();
    try {
      render(<OrganizationUsersFilterToolbar organizationId="org-1" />);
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
