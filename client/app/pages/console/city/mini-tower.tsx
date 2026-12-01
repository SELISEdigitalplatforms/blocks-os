import { cn } from "@/lib/utils";
import type { IProjectGroup } from "@/pages/console/console-models";
import { useReducedMotion } from "framer-motion";
import { useMemo } from "react";
import { cityLayout, FLOOR_GAP, FLOOR_H, PLINTH_H, toPoints, type Point } from "./city-layout";
import { TowerShape } from "./tower-shape";

/**
 * Floors every mini tower is framed for, so all cards share one scale and one ground line.
 * A taller tower shrinks to fit rather than leaving its card.
 */
const FRAMED_FLOORS = 5;
/** The mini lot: just round the tower, not a whole city cell, so the building fills the frame. */
const LOT_HALF_W = 33;
const LOT_HALF_H = 16.5;
const SIDE = 37;
/** From the lot's front corner to a beacon's tip, with four floors. */
const FRAME_HEIGHT = LOT_HALF_H + PLINTH_H + FRAMED_FLOORS * (FLOOR_H + FLOOR_GAP) + 3 + 11 + 18;

/** Icon-sized: a building should sit beside the name, not tower over the card. */
const SIZES = {
  sm: "h-10 w-9",
  md: "h-14 w-12",
} as const;

/**
 * A project's own building from the console's city, standing on its lot: the same floors,
 * windows, beacon and flag, so a card and its tower read as one thing. Decorative — the card
 * names the project and lists its environments. Lifts when its card is hovered or focused, or
 * when its tower is hovered in the city (`lifted`).
 */
export function MiniTower({
  group,
  lifted = false,
  size = "md",
  className,
}: {
  group: IProjectGroup;
  lifted?: boolean;
  size?: keyof typeof SIZES;
  className?: string;
}) {
  const reducedMotion = useReducedMotion() ?? false;
  const tower = useMemo(() => cityLayout([group]).towers[0], [group]);
  if (!tower) return null;

  // The lot's top corner gives its centre's x, its right corner the centre's y.
  const cx = tower.lot[0][0];
  const cy = tower.lot[1][1];
  const lot: Point[] = [
    [cx, cy - LOT_HALF_H],
    [cx + LOT_HALF_W, cy],
    [cx, cy + LOT_HALF_H],
    [cx - LOT_HALF_W, cy],
  ];
  const bottom = cy + LOT_HALF_H + 1;
  const towerTop = Math.min(tower.roofCentre[1] - 16, tower.roofCorner[1] - 16);
  const height = Math.max(FRAME_HEIGHT, bottom - towerTop + 2);

  return (
    <svg
      viewBox={`${cx - SIDE} ${bottom - height} ${SIDE * 2} ${height}`}
      preserveAspectRatio="xMidYMax meet"
      aria-hidden="true"
      className={cn("shrink-0 overflow-visible", SIZES[size], className)}
    >
      <polygon points={toPoints(lot)} className="fill-surface-warm stroke-border" strokeWidth={1} />
      <TowerShape tower={tower} reducedMotion={reducedMotion} lifted={lifted} />
    </svg>
  );
}
