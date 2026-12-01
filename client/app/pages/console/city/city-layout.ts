import { environmentFill, getEnvironmentRank } from "@/pages/console/folder-3d";

/** Re-exported for the city's own modules; the colours live with the folder's ramp. */
export { environmentFill };
import type { IProject, IProjectGroup } from "@/pages/console/console-models";

/**
 * The project city's geometry: an isometric district on a ground slab, a lot per project with
 * streets between, a tower per lot, a floor per environment.
 *
 * Every detail is real data the console already holds — floors are environments (dev at the
 * base, prod at the top, in the folder icon's shades), lit windows are an environment's domains,
 * a grey unlit floor is a disabled environment, a beacon marks production and a flag a shared
 * project. Pure and React-free, so it is tested directly.
 */

/** One isometric cell, in SVG units. */
export const TILE_W = 84;
export const TILE_H = 42;
/** The share of a cell a tower's footprint covers. */
const FOOTPRINT = 0.5;
export const FLOOR_H = 15;
export const FLOOR_GAP = 2;
/** The plinth every tower stands on, so a single-floor project still reads as a building. */
export const PLINTH_H = 4;
const ROOF_H = 3;
const SLAB_H = 10;
/** Window slots per visible face of a floor; two faces per floor. */
export const WINDOWS_PER_FACE = 3;

export type Point = [number, number];
type Faces = { top: Point[]; left: Point[]; right: Point[] };

export type CityWindow = { points: Point[]; lit: boolean };

export type CityFloor = Faces & {
  environment: IProject;
  disabled: boolean;
  /** Domains on this environment; one lit window each, up to the slots a floor has. */
  domains: number;
  windows: CityWindow[];
  fill: ReturnType<typeof environmentFill>;
};

export type CityTower = {
  group: IProjectGroup;
  name: string;
  column: number;
  row: number;
  /** Painter's order: towers further back are drawn first. */
  depth: number;
  lot: Point[];
  shadow: Point[];
  plinth: Faces;
  floors: CityFloor[];
  roof: Faces;
  /** The roof's centre, where a beacon stands. */
  roofCentre: Point;
  /** The roof's left corner, where a shared project's flag stands, clear of the beacon. */
  roofCorner: Point;
  /** Where the active tower's name sign floats: above the roof, clear of its beacon and flag. */
  label: Point;
  hasProduction: boolean;
  isShared: boolean;
  /** The long golden-hour shadow it casts away from the low sun, scaled to its height. */
  longShadow: Point[];
  /** The whole building's outline, plinth to roof — one hit area, so floor gaps don't drop it. */
  silhouette: Point[];
  /** Its screen-space box, for telling which buildings stand in front of which. */
  bounds: { minX: number; maxX: number; minY: number; maxY: number };
};

/** A tree standing at a ground point; `depth` sorts it among the towers. */
export type CityTree = { at: Point; depth: number; kind: "pine" | "round"; scale: number };

export type CityLayout = {
  towers: CityTower[];
  /** The ground slab, out to the lawn's edge. */
  slab: Faces;
  /** The paved district inside the lawn, where the lots and streets are. */
  pavement: Point[];
  /** Centre lines of the streets between lots. */
  streets: [Point, Point][];
  /** Scenery: trees on the lawn and in parks, ponds in empty plots, clouds overhead. */
  trees: CityTree[];
  ponds: Point[][];
  clouds: { at: Point; scale: number }[];
  /** The low sun, back-left of the district: shadows fall away from it, toward the front-right. */
  sun: Point;
  viewBox: { x: number; y: number; width: number; height: number };
};

/** A grid position (column, row), possibly fractional, on the ground plane, raised by z. */
const iso = (column: number, row: number, z = 0): Point => [
  (column - row) * (TILE_W / 2),
  (column + row) * (TILE_H / 2) - z,
];

/** The four corners of a diamond centred on (cx, cy), raised by z. */
const diamond = (cx: number, cy: number, halfW: number, halfH: number, z = 0): Point[] => [
  [cx, cy - halfH - z],
  [cx + halfW, cy - z],
  [cx, cy + halfH - z],
  [cx - halfW, cy - z],
];

/** A box's three visible faces between heights z0 and z1. */
const box = (
  cx: number,
  cy: number,
  halfW: number,
  halfH: number,
  z0: number,
  z1: number,
): Faces => {
  const [, right0, bottom0, left0] = diamond(cx, cy, halfW, halfH, z0);
  const [, right1, bottom1, left1] = diamond(cx, cy, halfW, halfH, z1);
  return {
    top: diamond(cx, cy, halfW, halfH, z1),
    left: [left0, bottom0, bottom1, left1],
    right: [bottom0, right0, right1, bottom1],
  };
};

const mix = ([ax, ay]: Point, [bx, by]: Point, t: number): Point => [
  ax + (bx - ax) * t,
  ay + (by - ay) * t,
];

/**
 * A row of windows along one face, from corner `a` to corner `b` at the floor's base, between
 * heights `z0` and `z0 + FLOOR_H`.
 */
const faceWindows = (a: Point, b: Point, z0: number): Point[][] =>
  Array.from({ length: WINDOWS_PER_FACE }, (_, index) => {
    const start = 0.14 + index * 0.26;
    const end = start + 0.18;
    const bottom = z0 + FLOOR_H * 0.28;
    const top = z0 + FLOOR_H * 0.74;
    const raise = ([x, y]: Point, z: number): Point => [x, y - z];
    return [
      raise(mix(a, b, start), bottom),
      raise(mix(a, b, end), bottom),
      raise(mix(a, b, end), top),
      raise(mix(a, b, start), top),
    ];
  });

const isProduction = (environment: string) =>
  ["prod", "production"].includes(environment.toLowerCase());

/** The convex hull of a set of points (monotone chain), for shadows swept from a footprint. */
const hull = (points: Point[]): Point[] => {
  const sorted = [...points].sort(([ax, ay], [bx, by]) => ax - bx || ay - by);
  const cross = (o: Point, a: Point, b: Point) =>
    (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
  const half = (list: Point[]) => {
    const out: Point[] = [];
    for (const point of list) {
      while (out.length >= 2 && cross(out[out.length - 2], out[out.length - 1], point) <= 0)
        out.pop();
      out.push(point);
    }
    out.pop();
    return out;
  };
  return [...half(sorted), ...half([...sorted].reverse())];
};

/** Iso direction of the ground's +column axis: away from a sun low in the back-left. */
const SHADOW_DIRECTION: Point = [
  Math.cos(Math.atan2(TILE_H, TILE_W)),
  Math.sin(Math.atan2(TILE_H, TILE_W)),
];
/** How far a shadow runs per unit of height: long, as at golden hour. */
const SHADOW_LENGTH = 1.15;

/**
 * A building's outline from its plinth's three lower corners to its roof's three upper ones,
 * and the screen box round it.
 */
const outline = (plinth: Faces, roof: Faces) => {
  const silhouette: Point[] = [
    plinth.left[0], // left corner, at the ground
    plinth.left[1], // front corner, at the ground
    plinth.right[1], // right corner, at the ground
    roof.right[2], // right corner, at the roof
    roof.top[0], // back corner, at the roof
    roof.left[3], // left corner, at the roof
  ];
  const xs = silhouette.map(([x]) => x);
  const ys = silhouette.map(([, y]) => y);
  return {
    silhouette,
    bounds: {
      minX: Math.min(...xs),
      maxX: Math.max(...xs),
      minY: Math.min(...ys),
      maxY: Math.max(...ys),
    },
  };
};

/**
 * The buildings standing in front of `tower` and overlapping it on screen — the ones that would
 * otherwise catch the pointer on its way to `tower`'s lower floors.
 */
export const occludersOf = (towers: CityTower[], tower: CityTower) =>
  towers.filter(
    (other) =>
      other !== tower &&
      other.depth > tower.depth &&
      other.bounds.minX < tower.bounds.maxX &&
      other.bounds.maxX > tower.bounds.minX &&
      other.bounds.minY < tower.bounds.maxY &&
      other.bounds.maxY > tower.bounds.minY,
  );

export const projectName = (group: IProjectGroup) =>
  group.projects[0]?.name ?? group.nonSharedProject?.[0]?.name ?? "Untitled project";

/**
 * Lays the workspace out as a near-square district, alphabetical from the back corner, so the
 * same workspace always builds the same city.
 */
export const cityLayout = (groups: IProjectGroup[]): CityLayout => {
  const sorted = [...groups]
    .filter((group) => group.projects.length > 0)
    .sort((a, b) => projectName(a).localeCompare(projectName(b)));
  const columns = Math.max(1, Math.ceil(Math.sqrt(sorted.length)));
  const rows = Math.max(1, Math.ceil(sorted.length / columns));
  const halfW = (TILE_W * FOOTPRINT) / 2;
  const halfH = (TILE_H * FOOTPRINT) / 2;

  const towers = sorted.map((group, index): CityTower => {
    const column = index % columns;
    const row = Math.floor(index / columns);
    const [cx, cy] = iso(column, row);
    const environments = [...group.projects].sort(
      (a, b) => getEnvironmentRank(a.environment) - getEnvironmentRank(b.environment),
    );

    const floors = environments.map((environment, floorIndex): CityFloor => {
      const z0 = PLINTH_H + floorIndex * (FLOOR_H + FLOOR_GAP);
      const faces = box(cx, cy, halfW, halfH, z0, z0 + FLOOR_H);
      const [, right, bottom, left] = diamond(cx, cy, halfW, halfH);
      const disabled = Boolean(environment.isDisabled);
      const domains = disabled ? 0 : (environment.applications?.length ?? 0);
      // Lit windows alternate between the two faces so a half-lit floor reads evenly.
      const slots = [...faceWindows(left, bottom, z0), ...faceWindows(bottom, right, z0)];
      const order = slots.map((_, slot) =>
        slot < WINDOWS_PER_FACE ? slot * 2 : (slot - WINDOWS_PER_FACE) * 2 + 1,
      );
      return {
        ...faces,
        environment,
        disabled,
        domains,
        windows: slots.map((points, slot) => ({ points, lit: order[slot] < domains })),
        fill: environmentFill(environment.environment, disabled),
      };
    });

    const plinth = box(cx, cy, halfW + 3, halfH + 1.5, 0, PLINTH_H);
    const roofZ = PLINTH_H + environments.length * (FLOOR_H + FLOOR_GAP) - FLOOR_GAP;
    const roof = box(cx, cy, halfW + 1.5, halfH + 0.75, roofZ, roofZ + ROOF_H);
    const roofTop = roofZ + ROOF_H;

    return {
      group,
      name: projectName(group),
      column,
      row,
      depth: column + row,
      lot: diamond(cx, cy, TILE_W / 2 - 7, TILE_H / 2 - 3.5),
      // Cast toward the front-right, the way the folder icon's ground shadow falls.
      shadow: diamond(cx + 8, cy + 4.5, halfW + 2, halfH + 1),
      plinth,
      floors,
      roof,
      roofCentre: [cx, cy - roofTop],
      roofCorner: [cx - halfW + 3, cy - roofTop],
      label: [cx, cy - roofTop - 22],
      hasProduction: environments.some((environment) => isProduction(environment.environment)),
      isShared: group.isShared,
      ...outline(plinth, roof),
      // The footprint swept away from the sun by the roof's height.
      longShadow: hull([
        ...plinth.top.map(([x, y]): Point => [x, y + PLINTH_H]),
        ...plinth.top.map(([x, y]): Point => [
          x + SHADOW_DIRECTION[0] * (roofZ + ROOF_H) * SHADOW_LENGTH,
          y + PLINTH_H + SHADOW_DIRECTION[1] * (roofZ + ROOF_H) * SHADOW_LENGTH,
        ]),
      ]),
    };
  });

  towers.sort((a, b) => a.depth - b.depth || a.column - b.column);

  // The ground slab spans every cell, with a margin for the street that runs round the edge.
  // The paved district runs half a cell past the lots; a lawn rings it out to the slab's edge.
  const edge = 0.5;
  const lawn = 1.25;
  const lower = (point: Point): Point => [point[0], point[1] + SLAB_H];
  const slabTop: Point[] = [
    iso(-lawn, -lawn),
    iso(columns - 1 + lawn, -lawn),
    iso(columns - 1 + lawn, rows - 1 + lawn),
    iso(-lawn, rows - 1 + lawn),
  ];
  const [, slabRight, slabFront, slabLeft] = slabTop;
  const slab: Faces = {
    top: slabTop,
    left: [slabLeft, slabFront, lower(slabFront), lower(slabLeft)],
    right: [slabFront, slabRight, lower(slabRight), lower(slabFront)],
  };
  const pavement: Point[] = [
    iso(-edge, -edge),
    iso(columns - edge, -edge),
    iso(columns - edge, rows - edge),
    iso(-edge, rows - edge),
  ];

  const streets: [Point, Point][] = [
    ...Array.from({ length: columns - 1 }, (_, index): [Point, Point] => [
      iso(index + 0.5, -edge),
      iso(index + 0.5, rows - edge),
    ]),
    ...Array.from({ length: rows - 1 }, (_, index): [Point, Point] => [
      iso(-edge, index + 0.5),
      iso(columns - edge, index + 0.5),
    ]),
  ];

  // Scenery is placed by a fixed hash, so the same workspace always grows the same trees.
  const hash = (seed: number) => {
    const value = Math.sin(seed * 12.9898 + 78.233) * 43758.5453;
    return value - Math.floor(value);
  };
  const trees: CityTree[] = [];
  const plant = (column: number, row: number, seed: number) =>
    trees.push({
      at: iso(column, row),
      depth: column + row,
      kind: hash(seed + 0.5) > 0.45 ? "round" : "pine",
      scale: 0.8 + hash(seed + 0.9) * 0.4,
    });

  // A row of trees along the lawn, thinner along the two front edges so they never wall off
  // the nearest towers' floors.
  const ring = 0.88;
  const step = 0.62;
  let seed = 1;
  const lawnEdge = (from: [number, number], to: [number, number], keep: number) => {
    const length = Math.hypot(to[0] - from[0], to[1] - from[1]);
    for (let t = 0; t <= length; t += step, seed++) {
      if (hash(seed) > keep) continue;
      const share = length ? t / length : 0;
      plant(from[0] + (to[0] - from[0]) * share, from[1] + (to[1] - from[1]) * share, seed);
    }
  };
  const last = [columns - 1 + ring, rows - 1 + ring];
  lawnEdge([-ring, -ring], [last[0], -ring], 0.75); // back right
  lawnEdge([-ring, -ring], [-ring, last[1]], 0.75); // back left
  lawnEdge([-ring, last[1]], [last[0], last[1]], 0.3); // front left
  lawnEdge([last[0], -ring], [last[0], last[1]], 0.3); // front right

  // Plots the grid has no project for become small parks: a pond and a few trees.
  const ponds: Point[][] = [];
  for (let index = sorted.length; index < columns * rows; index++) {
    const column = index % columns;
    const row = Math.floor(index / columns);
    const [cx, cy] = iso(column, row);
    ponds.push(diamond(cx + 4, cy + 2, TILE_W * 0.2, TILE_H * 0.2));
    plant(column - 0.28, row - 0.22, 100 + index * 3);
    plant(column + 0.22, row - 0.3, 101 + index * 3);
    plant(column - 0.3, row + 0.24, 102 + index * 3);
  }

  const points: Point[] = [
    ...slab.top,
    ...slab.left,
    ...slab.right,
    ...trees.map(({ at: [x, y] }) => [x, y - 30] as Point),
    ...towers.flatMap((tower) => [
      tower.roofCentre,
      [tower.roofCentre[0], tower.roofCentre[1] - 16] as Point,
      [tower.roofCorner[0] + 12, tower.roofCorner[1] - 18] as Point,
      [tower.label[0] - 40, tower.label[1] - 10] as Point,
      [tower.label[0] + 40, tower.label[1] - 10] as Point,
    ]),
  ];
  const xs = points.map(([x]) => x);
  const ys = points.map(([, y]) => y);
  const pad = 20;
  // Extra sky either side of the district, where the clouds drift.
  const sky = 56;
  const minX = Math.min(...xs) - pad - sky;
  const minY = Math.min(...ys) - pad;
  const width = Math.max(...xs) + pad + sky - minX;
  const height = Math.max(...ys) + pad - minY;
  const overTower = ([x, y]: Point) =>
    towers.some(
      ({ bounds }) =>
        x > bounds.minX - 40 &&
        x < bounds.maxX + 40 &&
        y > bounds.minY - 24 &&
        y < bounds.maxY + 12,
    );
  // The sun sits low in the back-left sky; clouds keep clear of it.
  const sun: Point = [minX + width * 0.17, minY + height * 0.3];
  const nearSun = ([x, y]: Point) => Math.hypot(x - sun[0], (y - sun[1]) * 1.4) < 70;
  // A few clouds, all in the upper sky — never along the bottom — with one drifting just left
  // of the sun. Any spot a tower would cover is dropped.
  const clouds = (
    [
      [0.05, 0.16, 0.95],
      [0.62, 0.07, 0.7],
      [0.84, 0.13, 0.9],
      [0.94, 0.38, 0.75],
    ] as const
  )
    .map(([x, y, scale]) => ({ at: [minX + width * x, minY + height * y] as Point, scale }))
    .filter(({ at }) => !overTower(at) && !nearSun(at));

  return {
    towers,
    slab,
    pavement,
    streets,
    trees,
    ponds,
    clouds,
    sun,
    viewBox: { x: minX, y: minY, width, height },
  };
};

export const toPoints = (points: Point[]) => points.map(([x, y]) => `${x},${y}`).join(" ");

/**
 * The frame round one tower on its own lot — for drawing a single building, as each project
 * card does, rather than the whole district.
 */
export const towerViewBox = (tower: CityTower) => {
  const points: Point[] = [
    ...tower.lot,
    ...tower.shadow,
    [tower.roofCentre[0], tower.roofCentre[1] - 16],
    [tower.roofCorner[0], tower.roofCorner[1] - 16],
    [tower.roofCorner[0] + 12, tower.roofCorner[1] - 16],
  ];
  const xs = points.map(([x]) => x);
  const ys = points.map(([, y]) => y);
  const pad = 4;
  const minX = Math.min(...xs) - pad;
  const minY = Math.min(...ys) - pad;
  return {
    x: minX,
    y: minY,
    width: Math.max(...xs) + pad - minX,
    height: Math.max(...ys) + pad - minY,
  };
};
