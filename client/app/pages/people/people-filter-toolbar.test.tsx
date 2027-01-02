import { act, render, screen, fireEvent } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { DropdownSearchInput } from "@/components/filter-toolbar/dropdown-search-input/dropdown-search-input";

const h = vi.hoisted(() => ({
  setQueryParams: vi.fn(),
  queryParams: {
    searchField: "name",
    search: "",
    page: 0,
    pageSize: 10,
    environments: [],
    status: [],
  },
  toolbar: {} as Record<string, unknown>,
}));

vi.mock("nuqs", () => {
  const parser = { withDefault: (d: unknown) => ({ defaultValue: d }) };
  return {
    parseAsInteger: parser,
    parseAsString: parser,
    parseAsArrayOf: () => parser,
    useQueryStates: () => [h.queryParams, h.setQueryParams],
  };
});

vi.mock("@/components/filter-toolbar", () => ({
  FilterToolbar: (props: Record<string, unknown>) => {
    h.toolbar = props;
    const filters = props.filters as Array<{ key: string; type: string }>;
    return (
      <div data-testid="filter-toolbar">
        <span data-testid="filter-keys">{filters.map((f) => `${f.key}:${f.type}`).join(",")}</span>
        <button
          data-testid="change-search"
          onClick={() =>
            (props.onChange as (k: string, v: unknown) => void)("search", {
              selected: "email",
              value: "term",
            })
          }
        >
          change
        </button>
        <button
          data-testid="change-other"
          onClick={() => (props.onChange as (k: string, v: unknown) => void)("other", "x")}
        >
          other
        </button>
        <button data-testid="reset" onClick={() => (props.onReset as () => void)()}>
          reset
        </button>
      </div>
    );
  },
}));

import { PeopleFilterToolbar } from "./people-filter-toolbar";

describe("PeopleFilterToolbar", () => {
  beforeEach(() => vi.clearAllMocks());

  it("renders a dropdown search input filter", () => {
    render(<PeopleFilterToolbar />);
    expect(screen.getByTestId("filter-keys").textContent).toContain("search:DropdownSearchInput");
  });

  it("maps a search change to the searchField and search params and resets the page", () => {
    render(<PeopleFilterToolbar />);
    fireEvent.click(screen.getByTestId("change-search"));
    const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
    expect(updater({ searchField: "name", search: "" })).toMatchObject({
      searchField: "email",
      search: "term",
      page: 0,
    });
  });

  it("ignores changes for keys other than search", () => {
    render(<PeopleFilterToolbar />);
    fireEvent.click(screen.getByTestId("change-other"));
    expect(h.setQueryParams).not.toHaveBeenCalled();
  });

  it("clears all params on reset", () => {
    render(<PeopleFilterToolbar />);
    fireEvent.click(screen.getByTestId("reset"));
    expect(h.setQueryParams).toHaveBeenCalledWith(null);
  });

  // os#660 H18, H19: the real search box with this toolbar's settings (2 s, text kept).
  describe("a field picked within the delay (#586)", () => {
    beforeEach(() => vi.useFakeTimers());
    afterEach(() => vi.useRealTimers());

    it("stays picked, and the address is searched once, by email", () => {
      render(<PeopleFilterToolbar />);
      const filters = h.toolbar.filters as Array<{ key: string; props: Record<string, unknown> }>;
      const values = h.toolbar.values as { search: { selected: string; value: string } };
      const onChange = h.toolbar.onChange as (key: string, value: unknown) => void;
      render(
        <DropdownSearchInput
          {...(filters.find((filter) => filter.key === "search")!.props as {
            options: { label: string; value: string }[];
          })}
          value={values.search}
          onChange={(value) => onChange("search", value)}
        />,
      );

      fireEvent.change(screen.getByPlaceholderText("Minimum 3 characters…"), {
        target: { value: "ann@example.com" },
      });
      act(() => vi.advanceTimersByTime(1000));
      fireEvent.keyDown(screen.getByRole("combobox"), { key: "Enter" });
      fireEvent.click(screen.getByRole("option", { name: "Email" }));
      act(() => vi.advanceTimersByTime(3000));

      expect(h.setQueryParams).toHaveBeenCalledTimes(1);
      const updater = h.setQueryParams.mock.calls[0][0] as (p: object) => object;
      expect(updater({ searchField: "name", search: "" })).toMatchObject({
        searchField: "email",
        search: "ann@example.com",
      });
    });
  });
});
