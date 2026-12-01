import { consoleText } from "@/pages/console/console-text";
import { cn } from "@/lib/utils";
import { useReducedMotion } from "framer-motion";
import {
  useCallback,
  useEffect,
  useRef,
  useState,
  type KeyboardEvent,
  type PointerEvent,
  type RefObject,
} from "react";

const CAR_WIDTH = 26;
/** How far an arrow key drives the street, in pixels. */
const STEP = 160;

/**
 * The 2D street's scrollbar, drawn as a road with a tiny red car on it: the car's place on the
 * road is how far along the street you are, it faces the way you're going, and its wheels turn
 * while it moves. Click anywhere on the road to drive there, drag the car, or focus it and use
 * the arrow keys, Home and End — it is a real `scrollbar` for the scroller it controls.
 *
 * Renders nothing when the street fits, so there's no road to nowhere.
 */
export function RoadScrollbar({
  scrollerRef,
  controls,
}: {
  scrollerRef: RefObject<HTMLElement | null>;
  /** The scroller's id, for `aria-controls`. */
  controls: string;
}) {
  const reducedMotion = useReducedMotion() ?? false;
  const trackRef = useRef<HTMLDivElement>(null);
  const [progress, setProgress] = useState(0);
  const [overflows, setOverflows] = useState(false);
  const [facingLeft, setFacingLeft] = useState(false);
  const [moving, setMoving] = useState(false);
  const lastLeft = useRef(0);
  const stopTimer = useRef<ReturnType<typeof setTimeout> | null>(null);
  const dragging = useRef(false);

  const measure = useCallback(() => {
    const scroller = scrollerRef.current;
    if (!scroller) return;
    const range = scroller.scrollWidth - scroller.clientWidth;
    setOverflows(range > 1);
    setProgress(range > 0 ? scroller.scrollLeft / range : 0);
  }, [scrollerRef]);

  useEffect(() => {
    const scroller = scrollerRef.current;
    if (!scroller) return;
    const onScroll = () => {
      const left = scroller.scrollLeft;
      if (left !== lastLeft.current) setFacingLeft(left < lastLeft.current);
      lastLeft.current = left;
      setMoving(true);
      if (stopTimer.current) clearTimeout(stopTimer.current);
      stopTimer.current = setTimeout(() => setMoving(false), 160);
      measure();
    };
    measure();
    scroller.addEventListener("scroll", onScroll, { passive: true });
    const observer = new ResizeObserver(measure);
    observer.observe(scroller);
    if (scroller.firstElementChild) observer.observe(scroller.firstElementChild);
    return () => {
      scroller.removeEventListener("scroll", onScroll);
      observer.disconnect();
      if (stopTimer.current) clearTimeout(stopTimer.current);
    };
  }, [measure, scrollerRef]);

  /** Drives the street so the car sits under the pointer. */
  const driveTo = (clientX: number) => {
    const scroller = scrollerRef.current;
    const track = trackRef.current;
    if (!scroller || !track) return;
    const rect = track.getBoundingClientRect();
    const share = (clientX - rect.left - CAR_WIDTH / 2) / Math.max(1, rect.width - CAR_WIDTH);
    const range = scroller.scrollWidth - scroller.clientWidth;
    scroller.scrollTo({ left: Math.min(1, Math.max(0, share)) * range });
  };

  const onKeyDown = (event: KeyboardEvent<HTMLDivElement>) => {
    const scroller = scrollerRef.current;
    if (!scroller) return;
    const behavior = reducedMotion ? "auto" : "smooth";
    const moves: Record<string, () => void> = {
      ArrowRight: () => scroller.scrollBy({ left: STEP, behavior }),
      ArrowLeft: () => scroller.scrollBy({ left: -STEP, behavior }),
      Home: () => scroller.scrollTo({ left: 0, behavior }),
      End: () => scroller.scrollTo({ left: scroller.scrollWidth, behavior }),
    };
    if (!moves[event.key]) return;
    event.preventDefault();
    moves[event.key]();
  };

  if (!overflows) return null;

  return (
    <div
      ref={trackRef}
      role="scrollbar"
      aria-controls={controls}
      aria-orientation="horizontal"
      aria-label={consoleText("DRIVE_ALONG_THE_STREET")}
      aria-valuemin={0}
      aria-valuemax={100}
      aria-valuenow={Math.round(progress * 100)}
      tabIndex={0}
      onKeyDown={onKeyDown}
      onPointerDown={(event: PointerEvent<HTMLDivElement>) => {
        dragging.current = true;
        event.currentTarget.setPointerCapture?.(event.pointerId);
        driveTo(event.clientX);
      }}
      onPointerMove={(event) => {
        if (dragging.current) driveTo(event.clientX);
      }}
      onPointerUp={() => {
        dragging.current = false;
      }}
      className="relative mx-6 mb-1.5 mt-1 h-4 shrink-0 cursor-pointer touch-none rounded-full bg-[hsl(24_10%_40%/0.55)] focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring dark:bg-[hsl(24_10%_30%/0.7)]"
    >
      {/* The road's centre line. */}
      <span
        aria-hidden="true"
        className="pointer-events-none absolute inset-x-2 top-1/2 h-px -translate-y-1/2 bg-[repeating-linear-gradient(90deg,hsl(44_100%_88%)_0_8px,transparent_8px_16px)]"
      />
      <span
        aria-hidden="true"
        className="pointer-events-none absolute top-1/2 -translate-y-1/2 transition-[left] duration-75"
        style={{ left: `calc(${progress} * (100% - ${CAR_WIDTH}px))` }}
      >
        <svg
          width={CAR_WIDTH}
          height={14}
          viewBox="0 0 26 14"
          className={cn("block", facingLeft && "-scale-x-100")}
        >
          {/* Body, cabin and windows, facing right; mirrored when driving left. */}
          <path
            d="M2 9.5V7.2c0-.8.5-1.4 1.3-1.6L7 4.8l3-3c.5-.5 1.1-.8 1.8-.8h5.4c.8 0 1.5.4 1.9 1L21.5 5c2 .3 3.5 1.6 3.5 3.2v1.3c0 .6-.4 1-1 1H3c-.6 0-1-.4-1-1Z"
            className="fill-[hsl(358_78%_52%)]"
          />
          <path
            d="M8.3 4.9 11 2.4c.3-.3.6-.4 1-.4h2.2v2.9Zm7.1 0V2h1.8c.4 0 .8.2 1 .5l1.8 2.4Z"
            className="fill-[hsl(200_60%_88%)]"
          />
          <rect
            x="23.4"
            y="6.6"
            width="1.6"
            height="1.2"
            rx=".5"
            className="fill-[hsl(48_100%_75%)]"
          />
          {[7, 19.5].map((cx) => (
            <g
              key={cx}
              className={cn(moving && !reducedMotion && "road-wheel-spin")}
              style={{ transformOrigin: `${cx}px 11px` }}
            >
              <circle cx={cx} cy={11} r={2.6} className="fill-[hsl(220_14%_18%)]" />
              <rect x={cx - 0.4} y={9} width={0.8} height={4} className="fill-[hsl(220_10%_60%)]" />
            </g>
          ))}
        </svg>
      </span>
    </div>
  );
}
