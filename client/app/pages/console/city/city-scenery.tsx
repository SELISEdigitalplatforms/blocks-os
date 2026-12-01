import { motion } from "framer-motion";
import { useId } from "react";
import type { CityTree, Point } from "./city-layout";
import { toPoints } from "./city-layout";
import { SCENE, type CityMood } from "./city-mood";

const EASE: [number, number, number, number] = [0.22, 0.61, 0.36, 1];

/**
 * A tree on the city's lawn or in a park: a two-faced pine or a round crown on a short trunk,
 * lit from the top-left like the towers. Purely scenery — it ignores the pointer, so a tree in
 * front of a tower never blocks a click on its floors.
 */
export function CityTreeShape({
  tree,
  reducedMotion,
  delay,
  mood,
}: {
  tree: CityTree;
  reducedMotion: boolean;
  delay: number;
  mood: CityMood;
}) {
  const [x, y] = tree.at;
  const k = tree.scale;
  const scene = SCENE[mood];
  return (
    <motion.g
      aria-hidden="true"
      className="pointer-events-none"
      initial={reducedMotion ? false : { opacity: 0, y: 6 }}
      animate={{ opacity: 1, y: 0 }}
      transition={{ duration: 0.4, ease: EASE, delay }}
    >
      {/* At golden hour a long shadow along the ground's axis away from the low sun, like the
          towers'; at midday a short one at the trunk. */}
      {mood === "golden" ? (
        <ellipse
          cx={x + 11 * k}
          cy={y}
          rx={13 * k}
          ry={3 * k}
          transform={`rotate(26.57 ${x} ${y})`}
          className={scene.shadow}
        />
      ) : (
        <ellipse cx={x + 3 * k} cy={y} rx={7 * k} ry={3 * k} className={scene.shadow} />
      )}
      <line
        x1={x}
        y1={y}
        x2={x}
        y2={y - 7 * k}
        className={scene.trunk}
        strokeWidth={1.6 * k}
        strokeLinecap="round"
      />
      {tree.kind === "pine" ? (
        <>
          <polygon
            points={toPoints([
              [x, y - 27 * k],
              [x - 8 * k, y - 7 * k],
              [x, y - 4 * k],
            ])}
            className={scene.pineLit}
          />
          <polygon
            points={toPoints([
              [x, y - 27 * k],
              [x, y - 4 * k],
              [x + 8 * k, y - 7 * k],
            ])}
            className={scene.pineShade}
          />
        </>
      ) : (
        <>
          <circle cx={x} cy={y - 14 * k} r={8.5 * k} className={scene.crown} />
          <circle cx={x - 2.2 * k} cy={y - 16 * k} r={6 * k} className={scene.crownLit} />
          {/* The crown's sun-side rim, caught gold. */}
          <circle cx={x - 4 * k} cy={y - 18 * k} r={3 * k} className={scene.crownRim} />
        </>
      )}
    </motion.g>
  );
}

/** A pond in an empty plot: still water with a lighter rim. */
export function CityPond({ points, mood }: { points: Point[]; mood: CityMood }) {
  return (
    <polygon
      aria-hidden="true"
      points={toPoints(points)}
      // Still water mirrors the sky: rose-gold at golden hour, blue at midday.
      className={SCENE[mood].pond}
      strokeWidth={1.5}
      strokeLinejoin="round"
    />
  );
}

/**
 * A soft cloud drifting slowly round the city; still under reduced motion (see `globals.css`).
 * Lit for golden hour: cream on top, a peach-rose underside, and a warm hairline edge.
 */
export function CityCloud({
  at,
  scale,
  index,
  mood,
}: {
  at: Point;
  scale: number;
  index: number;
  mood: CityMood;
}) {
  const scene = SCENE[mood];
  const [x, y] = at;
  const k = scale;
  return (
    <g
      aria-hidden="true"
      className="city-cloud pointer-events-none"
      style={{ animationDelay: `${index * -11}s`, animationDuration: `${38 + (index % 4) * 7}s` }}
    >
      {/* Underside, a little below and behind the puffs. */}
      <ellipse
        cx={x + 2 * k}
        cy={y + 3 * k}
        rx={24 * k}
        ry={6.5 * k}
        className={scene.cloudUnder}
      />
      <g className={scene.cloudTop} strokeWidth={0.75}>
        <ellipse cx={x} cy={y} rx={23 * k} ry={7 * k} />
        <ellipse cx={x - 9 * k} cy={y - 4 * k} rx={10 * k} ry={7.5 * k} />
        <ellipse cx={x + 6 * k} cy={y - 6.5 * k} rx={12.5 * k} ry={8.5 * k} />
      </g>
      {/* Paint the puffs' shared edges over, so the outline reads as one cloud, not three. */}
      <g className={scene.cloudPuffs}>
        <ellipse cx={x} cy={y - 1 * k} rx={21 * k} ry={5.5 * k} />
        <ellipse cx={x - 2 * k} cy={y - 4 * k} rx={14 * k} ry={5 * k} />
      </g>
    </g>
  );
}

/**
 * The low sun, back-left of the district: a soft glow and a warm disc, sitting behind
 * everything. Shadows across the city fall away from it.
 */
export function CitySun({ at, mood }: { at: Point; mood: CityMood }) {
  const scene = SCENE[mood];
  const id = `sun-${useId().replace(/[^a-zA-Z0-9-]/g, "")}`;
  const [x, y] = at;
  return (
    <g aria-hidden="true" className="pointer-events-none">
      <defs>
        <radialGradient id={`${id}-glow`}>
          <stop offset="0" className={scene.sunGlowInner} />
          <stop offset="0.35" className={scene.sunGlowMid} />
          <stop offset="1" className={scene.sunGlowOuter} />
        </radialGradient>
      </defs>
      <circle cx={x} cy={y} r={92} fill={`url(#${id}-glow)`} />
      <circle cx={x} cy={y} r={17} className={scene.sunDisk} />
    </g>
  );
}
