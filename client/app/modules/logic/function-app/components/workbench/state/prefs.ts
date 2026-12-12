import { DEFAULT_THEME, isThemeId, type ThemeId } from "@/modules/logic/function-app/components/workbench/state/themes";

/** What the workbench remembers per person: part sizes, what is hidden, and the color theme. */
export interface IWorkbenchPrefs {
  /** Side bar width in px. */
  sideWidth: number;
  /** Bottom panel height in px. */
  panelHeight: number;
  /** Width of the first editor group when split, as a share of the editor area (0–1). */
  splitRatio: number;
  sideCollapsed: boolean;
  panelHidden: boolean;
  theme: ThemeId;
  followSystem: boolean;
  /** Format the file before it is saved (off unless the person turns it on). */
  formatOnSave: boolean;
  /** Wrap long lines in the code editors (off unless the person turns it on). */
  wordWrap: boolean;
}

/** Smallest sizes (px), as in the design: explorer 170, an editor group 240, the panel 120. */
export const LAYOUT_MIN = { SIDE: 170, EDITOR: 240, EDITOR_HEIGHT: 120, PANEL: 120 } as const;

export const DEFAULT_PREFS: IWorkbenchPrefs = {
  sideWidth: 220,
  panelHeight: 270,
  splitRatio: 0.5,
  sideCollapsed: false,
  panelHidden: false,
  theme: DEFAULT_THEME,
  followSystem: false,
  formatOnSave: false,
  wordWrap: false,
};

const clamp = (value: number, min: number, max: number) => Math.min(Math.max(value, min), Math.max(min, max));

/** Side bar width that leaves the editor at least its minimum (`total` = width of side bar + editor area). */
export const clampSideWidth = (width: number, total: number) => clamp(width, LAYOUT_MIN.SIDE, total - LAYOUT_MIN.EDITOR);

/** A side bar dragged below half its minimum collapses, like VS Code. */
export const collapsesSide = (width: number) => width < LAYOUT_MIN.SIDE / 2;

/** Panel height that leaves the editor some room (`total` = height of editor area + panel). */
export const clampPanelHeight = (height: number, total: number) =>
  clamp(height, LAYOUT_MIN.PANEL, total - LAYOUT_MIN.EDITOR_HEIGHT);

/** Split share that keeps both editor groups at least their minimum width (`total` = editor area width). */
export const clampSplitRatio = (ratio: number, total: number) => {
  if (total < LAYOUT_MIN.EDITOR * 2) return 0.5;
  const min = LAYOUT_MIN.EDITOR / total;
  return clamp(ratio, min, 1 - min);
};

const STORAGE_PREFIX = "blocks.functions.workbench";

export const prefsKey = (userId: string | null | undefined) => `${STORAGE_PREFIX}.${userId || "anonymous"}`;

const numberOr = (value: unknown, fallback: number) => (typeof value === "number" && Number.isFinite(value) ? value : fallback);
const boolOr = (value: unknown, fallback: boolean) => (typeof value === "boolean" ? value : fallback);

/** Stored prefs with every bad or missing field replaced by its default (old or hand-edited data never breaks the page). */
export const sanitizePrefs = (raw: unknown): IWorkbenchPrefs => {
  const value = (raw && typeof raw === "object" ? raw : {}) as Record<string, unknown>;
  return {
    sideWidth: Math.max(LAYOUT_MIN.SIDE, numberOr(value.sideWidth, DEFAULT_PREFS.sideWidth)),
    panelHeight: Math.max(LAYOUT_MIN.PANEL, numberOr(value.panelHeight, DEFAULT_PREFS.panelHeight)),
    splitRatio: clamp(numberOr(value.splitRatio, DEFAULT_PREFS.splitRatio), 0.1, 0.9),
    sideCollapsed: boolOr(value.sideCollapsed, DEFAULT_PREFS.sideCollapsed),
    panelHidden: boolOr(value.panelHidden, DEFAULT_PREFS.panelHidden),
    theme: isThemeId(value.theme) ? value.theme : DEFAULT_PREFS.theme,
    followSystem: boolOr(value.followSystem, DEFAULT_PREFS.followSystem),
    formatOnSave: boolOr(value.formatOnSave, DEFAULT_PREFS.formatOnSave),
    wordWrap: boolOr(value.wordWrap, DEFAULT_PREFS.wordWrap),
  };
};

/** Reads the person's prefs. Blocked storage (private window, cleared site data) or bad JSON gives the defaults. */
export const readPrefs = (userId: string | null | undefined): IWorkbenchPrefs => {
  try {
    const text = globalThis.localStorage?.getItem(prefsKey(userId));
    return sanitizePrefs(text ? JSON.parse(text) : null);
  } catch {
    return { ...DEFAULT_PREFS };
  }
};

/** Saves the prefs; a full or blocked storage only means they are not remembered. */
export const writePrefs = (userId: string | null | undefined, prefs: IWorkbenchPrefs) => {
  try {
    globalThis.localStorage?.setItem(prefsKey(userId), JSON.stringify(prefs));
  } catch {
    // Best effort: the layout still works for this visit.
  }
};
