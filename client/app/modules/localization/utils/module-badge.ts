/*
 * Module pills: every module in the tenant gets its own colour. Colours are handed out in order over the
 * tenant's module list (oldest first), so no two modules share a fill until the palette runs out, and a module
 * keeps its colour on every page because both pages build the map from the same list.
 *
 * Why not hash the id: hashing into a small palette lets two modules land on the same colour (with 9 colours,
 * 4 modules already collide about half the time), which is exactly the "two modules look the same" bug.
 *
 * Why a fixed palette instead of a computed hue: equal steps around the HSL wheel do not look equally different
 * (roughly 60–180° all read as "green"). These nine Tailwind families are spaced out in OKLab, and each is used
 * in two shades, giving 18 pills whose fills are all ≥ 0.034 apart in both themes. A tenant with more modules
 * than that wraps around.
 *
 * Text is the same hue as its fill (so it matches the pill instead of clashing with it) but far darker in light
 * mode and far lighter in dark mode, so it always stands out:
 *   light: 200 fill / 950 text (≥ 10.3:1), then 300 fill / 950 text (≥ 8.1:1)
 *   dark:  900 fill / 100 text (≥ 8.0:1),  then 800 fill / 50 text  (≥ 6.6:1)
 * All are well above WCAG AA (4.5:1).
 *
 * The class strings are written out in full so Tailwind can find them in the source.
 */
export const MODULE_BADGE_PALETTE = [
  "border-red-300 bg-red-200 text-red-950 dark:border-red-700 dark:bg-red-900 dark:text-red-100",
  "border-orange-300 bg-orange-200 text-orange-950 dark:border-orange-700 dark:bg-orange-900 dark:text-orange-100",
  "border-yellow-300 bg-yellow-200 text-yellow-950 dark:border-yellow-700 dark:bg-yellow-900 dark:text-yellow-100",
  "border-lime-300 bg-lime-200 text-lime-950 dark:border-lime-700 dark:bg-lime-900 dark:text-lime-100",
  "border-emerald-300 bg-emerald-200 text-emerald-950 dark:border-emerald-700 dark:bg-emerald-900 dark:text-emerald-100",
  "border-cyan-300 bg-cyan-200 text-cyan-950 dark:border-cyan-700 dark:bg-cyan-900 dark:text-cyan-100",
  "border-blue-300 bg-blue-200 text-blue-950 dark:border-blue-700 dark:bg-blue-900 dark:text-blue-100",
  "border-violet-300 bg-violet-200 text-violet-950 dark:border-violet-700 dark:bg-violet-900 dark:text-violet-100",
  "border-fuchsia-300 bg-fuchsia-200 text-fuchsia-950 dark:border-fuchsia-700 dark:bg-fuchsia-900 dark:text-fuchsia-100",
  "border-red-400 bg-red-300 text-red-950 dark:border-red-600 dark:bg-red-800 dark:text-red-50",
  "border-orange-400 bg-orange-300 text-orange-950 dark:border-orange-600 dark:bg-orange-800 dark:text-orange-50",
  "border-yellow-400 bg-yellow-300 text-yellow-950 dark:border-yellow-600 dark:bg-yellow-800 dark:text-yellow-50",
  "border-lime-400 bg-lime-300 text-lime-950 dark:border-lime-600 dark:bg-lime-800 dark:text-lime-50",
  "border-emerald-400 bg-emerald-300 text-emerald-950 dark:border-emerald-600 dark:bg-emerald-800 dark:text-emerald-50",
  "border-cyan-400 bg-cyan-300 text-cyan-950 dark:border-cyan-600 dark:bg-cyan-800 dark:text-cyan-50",
  "border-blue-400 bg-blue-300 text-blue-950 dark:border-blue-600 dark:bg-blue-800 dark:text-blue-50",
  "border-violet-400 bg-violet-300 text-violet-950 dark:border-violet-600 dark:bg-violet-800 dark:text-violet-50",
  "border-fuchsia-400 bg-fuchsia-300 text-fuchsia-950 dark:border-fuchsia-600 dark:bg-fuchsia-800 dark:text-fuchsia-50",
] as const;

export const MODULE_BADGE_BASE_CLASS =
  "inline-block max-w-full truncate rounded-full border px-2 py-0.5 text-xs font-medium";

// FNV-1a: only a fallback for a module id missing from the list (e.g. while the list is loading).
const hashModuleId = (moduleId: string): number => {
  let hash = 2166136261;
  for (let index = 0; index < moduleId.length; index++) {
    hash ^= moduleId.codePointAt(index) ?? 0;
    hash = Math.imul(hash, 16777619);
  }
  return hash >>> 0;
};

type ModuleBadgeSource = { itemId: string; createDate?: string | null };

// Oldest module first (ties by id), so adding a module never changes the colour of an existing one.
const compareModules = (a: ModuleBadgeSource, b: ModuleBadgeSource): number => {
  const byDate = (a.createDate ?? "").localeCompare(b.createDate ?? "");
  if (byDate !== 0) return byDate;
  if (a.itemId < b.itemId) return -1;
  return a.itemId > b.itemId ? 1 : 0;
};

/** Module id -> pill colour classes, one palette entry per module so no two modules share a colour. */
export const buildModuleBadgeColorMap = (
  modules: readonly ModuleBadgeSource[] | null | undefined,
): ReadonlyMap<string, string> => {
  const unique = new Map<string, ModuleBadgeSource>();
  for (const module of modules ?? []) {
    if (!unique.has(module.itemId)) unique.set(module.itemId, module);
  }
  const colorMap = new Map<string, string>();
  [...unique.values()].sort(compareModules).forEach((module, index) => {
    colorMap.set(module.itemId, MODULE_BADGE_PALETTE[index % MODULE_BADGE_PALETTE.length]);
  });
  return colorMap;
};

export const getModuleBadgeColorClass = (
  moduleId: string,
  colorMap?: ReadonlyMap<string, string>,
): string =>
  colorMap?.get(moduleId) ??
  MODULE_BADGE_PALETTE[hashModuleId(moduleId) % MODULE_BADGE_PALETTE.length];
