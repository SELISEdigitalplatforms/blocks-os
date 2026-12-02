import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { NuqsTestingAdapter, type UrlUpdateEvent } from "nuqs/adapters/testing";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

import { renderWithProviders } from "@/modules/localization/test-utils/render";
import { ExportHistoryFilters } from "./export-history-filters";

describe("language-module/export-history-filters", () => {
  beforeEach(() => vi.clearAllMocks());

  it("should render the filter toolbar", () => {
    renderWithProviders(<ExportHistoryFilters onChange={vi.fn()} />);
    expect(screen.getAllByText("Date").length).toBeGreaterThan(0);
  });

  it("should propagate a search change", () => {
    vi.useFakeTimers();
    const onChange = vi.fn();
    renderWithProviders(<ExportHistoryFilters onChange={onChange} />);
    // FilterToolbar renders both desktop and mobile views, so target the first.
    fireEvent.change(screen.getAllByPlaceholderText("Search...")[0], {
      target: { value: "abc" },
    });
    vi.advanceTimersByTime(300);
    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({ search: "abc" }));
    vi.useRealTimers();
  });

  it("should reset filters", () => {
    const onChange = vi.fn();
    renderWithProviders(<ExportHistoryFilters onChange={onChange} />, {
      searchParams: "?search=abc",
    });
    // Reset button appears because a value differs from defaults.
    fireEvent.click(screen.getAllByText("Reset")[0]);
    expect(onChange).toHaveBeenCalledWith({
      search: "",
      startDate: "",
      endDate: "",
    });
  });
});

// Issue 26: the real FilterToolbar, URL state that remembers its updates (as the
// app's router does), and a date range chosen after the first render. The search
// input used to call the first render's handler, which spread the first render's
// empty dates over the URL and the request filters.
describe("language-module/export-history-filters search after a date range", () => {
  const urlUpdates: UrlUpdateEvent[] = [];

  const renderFilters = (onChange = vi.fn()) => {
    const Wrapper = ({ children }: { children: ReactNode }) => (
      <NuqsTestingAdapter hasMemory onUrlUpdate={(event) => urlUpdates.push(event)}>
        {children}
      </NuqsTestingAdapter>
    );
    render(<ExportHistoryFilters onChange={onChange} />, { wrapper: Wrapper });
    return onChange;
  };

  const pickNovemberRange = (fromDay: string, toDay: string) => {
    fireEvent.click(screen.getAllByText("Date")[0]);
    const november = screen.getAllByRole("grid")[0];
    const day = (text: string) =>
      within(november)
        .getAllByRole("gridcell")
        .find((cell) => cell.textContent === text && !cell.className.includes("day-outside"))!;
    fireEvent.click(day(fromDay));
    fireEvent.click(day(toDay));
    fireEvent.click(screen.getByText("Apply"));
  };

  const typeSearch = (text: string) => {
    fireEvent.change(screen.getAllByPlaceholderText("Search...")[0], { target: { value: text } });
  };

  beforeEach(() => {
    urlUpdates.length = 0;
    vi.useFakeTimers({ toFake: ["Date", "setTimeout", "clearTimeout"] });
    vi.setSystemTime(new Date(2026, 10, 20, 12));
  });
  afterEach(() => vi.useRealTimers());

  const RANGE = { startDate: "2026-11-01T00:00:00.000Z", endDate: "2026-11-10T00:00:00.000Z" };

  it("keeps the chosen dates when a search is typed afterwards (H1, C2)", async () => {
    const onChange = renderFilters();
    pickNovemberRange("1", "10");
    expect(onChange).toHaveBeenLastCalledWith(expect.objectContaining(RANGE));
    onChange.mockClear();

    typeSearch("k");
    typeSearch("ke");
    typeSearch("keys");
    act(() => vi.advanceTimersByTime(299));
    expect(onChange).not.toHaveBeenCalled();
    act(() => vi.advanceTimersByTime(1));

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith(
      expect.objectContaining({ ...RANGE, search: "keys", pageNumber: 0 }),
    );
    // nuqs flushes URL writes asynchronously.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(100);
    });
    const url = urlUpdates.at(-1)!.searchParams;
    expect(url.get("search")).toBe("keys");
    expect(url.get("startDate")).toBe(RANGE.startDate);
    expect(url.get("endDate")).toBe(RANGE.endDate);
  });

  it("keeps the search when a date range is chosen afterwards (H2)", () => {
    const onChange = renderFilters();
    typeSearch("keys");
    act(() => vi.advanceTimersByTime(300));
    pickNovemberRange("1", "10");
    expect(onChange).toHaveBeenLastCalledWith(
      expect.objectContaining({ ...RANGE, search: "keys" }),
    );
  });

  it("keeps the dates when the search is cleared (H3)", () => {
    const onChange = renderFilters();
    pickNovemberRange("1", "10");
    typeSearch("keys");
    act(() => vi.advanceTimersByTime(300));
    onChange.mockClear();

    fireEvent.click(screen.getAllByRole("button", { name: "Clear search" })[0]);
    act(() => vi.advanceTimersByTime(300));

    expect(onChange).toHaveBeenCalledTimes(1);
    expect(onChange).toHaveBeenCalledWith(expect.objectContaining({ ...RANGE, search: "" }));
  });

  it("clears search and dates on Reset (C3)", () => {
    const onChange = renderFilters();
    pickNovemberRange("1", "10");
    typeSearch("keys");
    act(() => vi.advanceTimersByTime(300));

    fireEvent.click(screen.getAllByText("Reset")[0]);

    expect(onChange).toHaveBeenLastCalledWith({ search: "", startDate: "", endDate: "" });
  });
});
