import { useEffect, useState } from "react";

/**
 * Tracks whether the viewport is narrower than `breakpoint`.
 *
 * The 768px default matches the design's `max-width: 767px` rule, below which the
 * sidebar stops being a fixed rail and becomes a slide-over drawer.
 *
 * Copied from the vendored app-kit hook so the app-owned chrome does not reach
 * into `vendor/`; kept behaviourally identical to it.
 */
export function useIsMobile(breakpoint: number = 768): boolean {
  const [isMobile, setIsMobile] = useState(() => {
    if (typeof window === "undefined") return false;
    return window.innerWidth < breakpoint;
  });

  useEffect(() => {
    const checkIsMobile = () => {
      setIsMobile(window.innerWidth < breakpoint);
    };

    checkIsMobile();

    window.addEventListener("resize", checkIsMobile);
    return () => window.removeEventListener("resize", checkIsMobile);
  }, [breakpoint]);

  return isMobile;
}
