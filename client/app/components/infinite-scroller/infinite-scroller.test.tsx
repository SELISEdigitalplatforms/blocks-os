import { render, screen, fireEvent, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { InfiniteScroll } from "./infinite-scroller";

// jsdom does not implement Element.scrollTo, which the mount effect calls.
Element.prototype.scrollTo = vi.fn() as unknown as typeof Element.prototype.scrollTo;

type Item = { id: number };

const renderItem = (item: Item) => <div key={item.id} data-testid="row">{item.id}</div>;

const baseProps = () => ({
  renderItem,
  topFn: vi.fn(async () => [] as Item[]),
  pollingFn: vi.fn(async () => [] as Item[]),
  pollingInterval: 1000,
  loadingIndicator: <div data-testid="loading">loading</div>,
  hasTopMore: true,
  bottomIndicator: (cb: () => void) => (
    <button data-testid="bottom" onClick={cb}>
      new
    </button>
  ),
});

describe("InfiniteScroll", () => {
  afterEach(() => {
    vi.useRealTimers();
  });

  it("renders the initial rows", () => {
    render(<InfiniteScroll<Item> {...baseProps()} initialData={[{ id: 1 }, { id: 2 }]} />);
    expect(screen.getAllByTestId("row")).toHaveLength(2);
  });

  it("shows the empty state when there is no data", () => {
    render(<InfiniteScroll<Item> {...baseProps()} initialData={[]} />);
    expect(screen.getByText("No logs found")).toBeTruthy();
  });

  it("fetches older data when scrolled to the top", async () => {
    const props = baseProps();
    props.topFn = vi.fn(async () => [{ id: 0 }]);
    const { container } = render(
      <InfiniteScroll<Item> {...props} initialData={[{ id: 1 }]} />,
    );
    const scrollContainer = container.querySelector(
      "[data-testid='infinite-scroll-container']",
    ) as HTMLElement;
    Object.defineProperty(scrollContainer, "scrollTop", { value: 0, configurable: true, writable: true });
    fireEvent.scroll(scrollContainer);
    await waitFor(() => expect(props.topFn).toHaveBeenCalled());
    await waitFor(() => expect(screen.getAllByTestId("row").length).toBe(2));
  });

  it("stops requesting older data once the top function returns nothing", async () => {
    const props = baseProps();
    props.topFn = vi.fn(async () => []);
    const { container } = render(
      <InfiniteScroll<Item> {...props} initialData={[{ id: 1 }]} />,
    );
    const scrollContainer = container.querySelector(
      "[data-testid='infinite-scroll-container']",
    ) as HTMLElement;
    Object.defineProperty(scrollContainer, "scrollTop", { value: 0, configurable: true, writable: true });
    fireEvent.scroll(scrollContainer);
    await waitFor(() => expect(props.topFn).toHaveBeenCalledTimes(1));
  });

  it("offers a retry when older data fails, and keeps older data reachable", async () => {
    vi.spyOn(console, "error").mockImplementation(() => {});
    const topFn = vi
      .fn<() => Promise<Item[]>>()
      .mockRejectedValueOnce(new Error("down"))
      .mockResolvedValueOnce([{ id: 0 }]);
    render(
      <InfiniteScroll<Item>
        {...baseProps()}
        topFn={topFn}
        topErrorIndicator={(retry) => <button onClick={retry}>retry</button>}
        initialData={[{ id: 1 }]}
      />,
    );
    fireEvent.scroll(screen.getByTestId("infinite-scroll-container"));

    fireEvent.click(await screen.findByText("retry"));

    await waitFor(() => expect(screen.getAllByTestId("row")).toHaveLength(2));
    expect(screen.queryByText("retry")).toBeNull();
  });

  it("drops polled rows it already shows, and does not announce them as new", async () => {
    const pollingFn = vi
      .fn<() => Promise<Item[]>>()
      .mockResolvedValueOnce([{ id: 1 }])
      .mockResolvedValue([{ id: 1 }, { id: 2 }]);
    render(
      <InfiniteScroll<Item>
        {...baseProps()}
        pollingInterval={30}
        pollingFn={pollingFn}
        getItemKey={(item) => String(item.id)}
        initialData={[{ id: 1 }]}
      />,
    );
    await waitFor(() => expect(pollingFn).toHaveBeenCalledTimes(1));
    expect(screen.queryByTestId("bottom")).toBeNull();

    await waitFor(() => expect(pollingFn.mock.calls.length).toBeGreaterThan(3));
    expect(screen.getAllByTestId("row").map((row) => row.textContent)).toEqual(["1", "2"]);
  });

  it("polls for newer data and surfaces the bottom indicator", async () => {
    const props = { ...baseProps(), pollingInterval: 30 };
    props.pollingFn = vi.fn(async () => [{ id: 99 }]);
    render(<InfiniteScroll<Item> {...props} initialData={[{ id: 1 }]} />);
    await waitFor(() => expect(props.pollingFn).toHaveBeenCalled());
    // once newer data arrives, the bottom indicator is shown
    expect(await screen.findByTestId("bottom")).toBeTruthy();
  });
});
