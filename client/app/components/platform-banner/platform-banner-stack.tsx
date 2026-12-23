import {
  Component,
  Suspense,
  lazy,
  useCallback,
  useEffect,
  useLayoutEffect,
  useReducer,
  useRef,
  useState,
  type ComponentType,
  type ReactNode,
} from "react";
import { useT } from "@seliseblocks/genesis-os";
import { useAuthStore } from "@seliseblocks/genesis-os/store";
// The strip is imported directly (no barrel file), so the window and its Markdown view stay in their own chunk.
import { PlatformBannerStrip } from "@/components/platform-banner/platform-banner-strip";
import {
  isBannerClosed,
  msUntilBannerReopens,
  rememberBannerAutoOpened,
  rememberBannerClosed,
  wasBannerAutoOpened,
} from "@/components/platform-banner/platform-banner-storage";
import type {
  IPlatformBanner,
  IPlatformBannerDetails,
} from "@/components/platform-banner/platform-banner.types";
import { useActivePlatformBanners } from "@/components/platform-banner/use-active-platform-banners";
import "./platform-banner-stack.css";

const I18N_MODULE = "os.shared";

/** The client shows at most this many banners, even if more come back. */
export const MAX_PLATFORM_BANNERS = 3;

/** Browsers fire a timeout longer than this at once; 30 days is longer. */
const MAX_TIMEOUT_MS = 2_147_483_647;

interface IDialogProps {
  details: Pick<IPlatformBannerDetails, "title" | "content">;
  onClose: () => void;
}

/** The window's own chunk, fetched when the first window opens. */
export const platformBannerDialogChunk = {
  load: (): Promise<{ default: ComponentType<IDialogProps> }> =>
    import("@/components/platform-banner/platform-banner-dialog"),
};

/** A fresh lazy component. React keeps a failed import for good, so a failure needs a new one to try again. */
const lazyDialog = () => lazy(() => platformBannerDialogChunk.load());

/** Catches the window's chunk failing to load: nothing is shown, and the stack lets the next click try again. */
class DialogLoadBoundary extends Component<
  { children: ReactNode; onError: () => void },
  { failed: boolean }
> {
  state = { failed: false };

  static getDerivedStateFromError() {
    return { failed: true };
  }

  componentDidCatch() {
    this.props.onError();
  }

  render() {
    return this.state.failed ? null : this.props.children;
  }
}

/** The first 3 banners, without those the user closed at their current version and that are not due again. */
const shownBanners = (data: IPlatformBanner[] | undefined) =>
  (data ?? [])
    .slice(0, MAX_PLATFORM_BANNERS)
    .filter((banner) => !(banner.isClosable && isBannerClosed(banner)));

const isAlert = (banner: IPlatformBanner) =>
  banner.type === "Warning" || banner.type === "Critical";

/**
 * The live platform banners at the top of every console page, for signed-in users: up to 3 strips in the admins'
 * order, each with its details window and close button. While a strip shows, the stack's height is published as
 * `--platform-banner-height` with `html[data-platform-banners]`, which `platform-banner-stack.css` uses to move the
 * console header and the full-height layout below it.
 */
export function PlatformBannerStack() {
  const { t } = useT(I18N_MODULE);
  const isAuthenticated = useAuthStore((state) => state.isAuthenticated);
  const { data } = useActivePlatformBanners();
  // Closing writes to storage, which React cannot see; this re-renders after a close and when one is over.
  const [closeCount, recordClose] = useReducer((count: number) => count + 1, 0);
  // The open window keeps its own copy of the banner, so it stays open if the banner disappears (C7).
  const [openBanner, setOpenBanner] = useState<IPlatformBanner | null>(null);
  const [Dialog, setDialog] = useState(lazyDialog);
  const stackRef = useRef<HTMLElement>(null);
  // The link that opened the window. The ui-kit Dialog has no trigger here, so focus is returned by hand.
  const returnFocusTo = useRef<HTMLElement | null>(null);

  const banners = isAuthenticated ? shownBanners(data) : [];
  const visible = banners.length > 0;

  // A closed banner with `reopenAfterHours` comes back by itself, also in a tab that stays open.
  useEffect(() => {
    const waits = (data ?? [])
      .slice(0, MAX_PLATFORM_BANNERS)
      .filter((banner) => banner.isClosable)
      .map(msUntilBannerReopens)
      .filter((ms) => ms > 0 && Number.isFinite(ms));
    if (waits.length === 0) return;
    const timer = setTimeout(recordClose, Math.min(...waits, MAX_TIMEOUT_MS));
    return () => clearTimeout(timer);
  }, [data, closeCount]);

  // Opening by itself: one window at a time, in the stack's order, once per banner version. Closing a strip never
  // adds a candidate, so the query's data, the session and the open window are all it depends on.
  useEffect(() => {
    if (openBanner || !isAuthenticated) return;
    const next = shownBanners(data).find(
      (banner) => banner.details?.autoOpen && !wasBannerAutoOpened(banner),
    );
    if (!next) return;
    rememberBannerAutoOpened(next);
    // eslint-disable-next-line react-hooks/set-state-in-effect -- the record is stored as the window opens, once per version; that side effect cannot run during render.
    setOpenBanner(next);
  }, [openBanner, data, isAuthenticated]);

  useLayoutEffect(() => {
    const root = document.documentElement;
    const stack = stackRef.current;
    if (!visible || !stack) return;
    const update = () =>
      root.style.setProperty(
        "--platform-banner-height",
        `${stack.getBoundingClientRect().height}px`,
      );
    update();
    root.dataset.platformBanners = "";
    const observer = typeof ResizeObserver === "undefined" ? null : new ResizeObserver(update);
    observer?.observe(stack);
    return () => {
      observer?.disconnect();
      delete root.dataset.platformBanners;
      root.style.removeProperty("--platform-banner-height");
    };
  }, [visible]);

  const openFromLink = (banner: IPlatformBanner) => {
    returnFocusTo.current =
      document.activeElement instanceof HTMLElement ? document.activeElement : null;
    setOpenBanner(banner);
  };

  const closeWindow = useCallback(() => {
    const link = returnFocusTo.current;
    returnFocusTo.current = null;
    setOpenBanner(null);
    // After the Dialog's own focus handling, which runs once it has unmounted.
    if (link) setTimeout(() => link.isConnected && link.focus(), 0);
  }, []);
  const onDialogLoadError = useCallback(() => {
    returnFocusTo.current = null;
    setOpenBanner(null);
    setDialog(lazyDialog);
  }, []);

  const close = (banner: IPlatformBanner) => {
    rememberBannerClosed(banner);
    recordClose();
  };

  return (
    <>
      {visible && (
        <section
          ref={stackRef}
          aria-label={t("PLATFORM_BANNER.NOTICES")}
          className="sticky top-0 z-[45] flex flex-col"
        >
          {banners.map((banner) => (
            <div key={banner.id} role={isAlert(banner) ? "alert" : "status"}>
              <PlatformBannerStrip
                banner={banner}
                onOpenDetails={() => openFromLink(banner)}
                onClose={() => close(banner)}
              />
            </div>
          ))}
        </section>
      )}
      {isAuthenticated && openBanner?.details && (
        <DialogLoadBoundary key={openBanner.id} onError={onDialogLoadError}>
          <Suspense fallback={null}>
            <Dialog details={openBanner.details} onClose={closeWindow} />
          </Suspense>
        </DialogLoadBoundary>
      )}
    </>
  );
}
