import { useState, useEffect, ReactNode, useCallback } from "react";
import { useT } from "@seliseblocks/genesis-os";
interface InfiniteScrollProps<T> {
  initialData: T[];
  renderItem: (item: T, index: number) => React.ReactNode;
  topFn: (firstItem: T | null) => Promise<T[]>;
  pollingFn: (lastItem: T | null) => Promise<T[]>;
  pollingInterval: number;
  loadingIndicator: ReactNode;
  hasTopMore: boolean;
  bottomIndicator: (cb: () => void) => ReactNode;
  /** Identifies a row, so one that is fetched again is not shown twice. */
  getItemKey?: (item: T) => string | undefined;
  /** Shown above the rows when older data could not be loaded. */
  topErrorIndicator?: (retry: () => void) => ReactNode;
}

const withoutKnownItems = <T,>(
  incoming: T[],
  known: T[],
  getItemKey?: (item: T) => string | undefined,
) => {
  if (!getItemKey) return incoming;
  const knownKeys = new Set(known.map(getItemKey));
  return incoming.filter((item) => {
    const key = getItemKey(item);
    return key === undefined || !knownKeys.has(key);
  });
};

export const InfiniteScroll = <T,>({
  initialData,
  renderItem,
  topFn,
  pollingFn,
  pollingInterval,
  loadingIndicator,
  bottomIndicator,
  hasTopMore,
  getItemKey,
  topErrorIndicator,
}: InfiniteScrollProps<T>) => {
  const { t } = useT("os.shared");
  const [data, setData] = useState(initialData);
  const [isLoading, setIsLoading] = useState(false);
  const [hasMore, setHasMore] = useState(hasTopMore);
  const [hasTopError, setHasTopError] = useState(false);
  // Held in state (set by the callback ref below) so handlers passed to bottomIndicator never
  // read a ref while rendering.
  const [scrollContainer, setScrollContainer] = useState<HTMLDivElement | null>(null);
  const [isNewDataAvailable, setNewDataAvailable] = useState(false);
  // Fetch older data when scrolling to the top
  const handleFetchOlderData = useCallback(async () => {
    if (isLoading || !hasMore) return;
    setIsLoading(true);
    setHasTopError(false);
    try {
      const firstItem = data.length ? data[0] : null;
      const olderData = await topFn(firstItem);
      if (olderData.length > 0) {
        // Save the current scroll height
        const previousScrollHeight = scrollContainer?.scrollHeight || 0;
        // Add older data to the top
        setData((prevData) => [
          ...withoutKnownItems(olderData, prevData, getItemKey),
          ...prevData,
        ]);
        // Wait for the DOM to update, then adjust the scroll position
        requestAnimationFrame(() => {
          setTimeout(() => {
            if (scrollContainer) {
              const newScrollHeight = scrollContainer.scrollHeight;
              const heightAdded = newScrollHeight - previousScrollHeight;
              scrollContainer.scrollTop = heightAdded; // Adjust scroll position
            }
          }, 0);
        });
      } else {
        setHasMore(false); // No more older data to fetch
      }
    } catch (error) {
      console.error("Error fetching older data:", error);
      setHasTopError(true);
    } finally {
      setIsLoading(false);
    }
  }, [data, getItemKey, hasMore, isLoading, scrollContainer, topFn]);
  // Fetch newer data periodically
  const handleFetchNewerData = useCallback(async () => {
    try {
      const lastItem = data.length ? data[data.length - 1] : null;
      const newerData = withoutKnownItems(await pollingFn(lastItem), data, getItemKey);
      if (newerData.length > 0) {
        setNewDataAvailable(true);
        // Checked again against the current rows: a slow poll can overlap the next one.
        setData((prevData) => [
          ...prevData,
          ...withoutKnownItems(newerData, prevData, getItemKey),
        ]);
      }
    } catch (error) {
      console.error("Error fetching newer data:", error);
    }
  }, [data, getItemKey, pollingFn]);
  // Handle scroll to top for fetching older data
  useEffect(() => {
    const handleScroll = () => {
      if (scrollContainer && scrollContainer.scrollTop === 0 && hasMore) {
        handleFetchOlderData();
      }
      if (
        scrollContainer &&
        scrollContainer.scrollTop + scrollContainer.clientHeight >= scrollContainer?.scrollHeight
      ) {
        setNewDataAvailable(false);
      }
    };
    scrollContainer?.addEventListener("scroll", handleScroll);
    return () => scrollContainer?.removeEventListener("scroll", handleScroll);
  }, [handleFetchOlderData, hasMore, isLoading, scrollContainer]);
  // Periodically fetch newer data
  useEffect(() => {
    const interval = setInterval(() => {
      handleFetchNewerData();
    }, pollingInterval);
    return () => clearInterval(interval);
  }, [handleFetchNewerData, pollingInterval]);
  const bottomIndicatorHandler = () => {
    scrollContainer?.scrollTo({
      top: scrollContainer.scrollHeight,
      behavior: "smooth",
    });
    setNewDataAvailable(false);
  };
  // Stable, so React calls it once on mount (start at the bottom) and once on unmount.
  const attachScrollContainer = useCallback((node: HTMLDivElement | null) => {
    node?.scrollTo({ top: node.scrollHeight });
    setScrollContainer(node);
  }, []);
  return (
    <div className="relative flex h-full flex-col">
      <div
        ref={attachScrollContainer}
        data-testid="infinite-scroll-container"
        className="h-full overflow-y-auto overflow-x-hidden"
      >
        {data.length ? (
          <>
            {isLoading && loadingIndicator}
            {hasTopError && topErrorIndicator?.(handleFetchOlderData)}
            {data.map((item, index) => renderItem(item, index))}
          </>
        ) : (
          <div className="flex h-full items-center justify-center text-muted-foreground">
            {t("INFINITE_SCROLLER.NO_LOGS_FOUND")}
          </div>
        )}
      </div>
      {isNewDataAvailable && bottomIndicator(bottomIndicatorHandler)}
    </div>
  );
};
