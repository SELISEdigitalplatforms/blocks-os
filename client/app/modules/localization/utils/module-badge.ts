/*
 * Module pills: every module in the tenant gets its own colour. Colours are handed out in order over the
 * tenant's module list (oldest first), so a module keeps its colour on every page because both pages build the
 * map from the same list.
 *
 * Why not hash the id: hashing into a small palette lets two modules land on the same colour (with 9 colours,
 * 4 modules already collide about half the time), which is exactly the "two modules look the same" bug.
 *
 * Every module gets its own hue, not just its own shade: two shades of one hue (red-900 next to red-800) read as
 * the same pill. So the first 17 entries are the 17 Tailwind hue families, one each, and only a tenant with
 * more than 17 modules gets a second, lighter (light mode) or darker (dark mode) round of the same hues.
 *
 * The families are not in rainbow order: each next entry is the hue farthest (in OKLab, in both themes) from
 * all the entries before it, so a tenant with few modules gets hues that are far apart (red, lime, cyan,
 * indigo, ...) and the close pairs (red/rose, orange/amber) only meet once a tenant has most of them.
 *
 * Text is the same hue as its fill (so it matches the pill instead of clashing with it) but far darker in light
 * mode and far lighter in dark mode, so it is always readable:
 *   light: 200 fill / 950 text, then 300 fill / 950 text
 *   dark:  900 fill / 100 text, then 800 fill / 50 text
 * All are at least 6.5:1, well above WCAG AA (4.5:1).
 *
 * The class strings are written out in full so Tailwind can find them in the source.
 */
export const MODULE_BADGE_HUE_COUNT = 17;

export const MODULE_BADGE_PALETTE = [
  "border-red-300 bg-red-200 text-red-950 dark:border-red-700 dark:bg-red-900 dark:text-red-100",
  "border-lime-300 bg-lime-200 text-lime-950 dark:border-lime-700 dark:bg-lime-900 dark:text-lime-100",
  "border-cyan-300 bg-cyan-200 text-cyan-950 dark:border-cyan-700 dark:bg-cyan-900 dark:text-cyan-100",
  "border-indigo-300 bg-indigo-200 text-indigo-950 dark:border-indigo-700 dark:bg-indigo-900 dark:text-indigo-100",
  "border-fuchsia-300 bg-fuchsia-200 text-fuchsia-950 dark:border-fuchsia-700 dark:bg-fuchsia-900 dark:text-fuchsia-100",
  "border-emerald-300 bg-emerald-200 text-emerald-950 dark:border-emerald-700 dark:bg-emerald-900 dark:text-emerald-100",
  "border-amber-300 bg-amber-200 text-amber-950 dark:border-amber-700 dark:bg-amber-900 dark:text-amber-100",
  "border-violet-300 bg-violet-200 text-violet-950 dark:border-violet-700 dark:bg-violet-900 dark:text-violet-100",
  "border-pink-300 bg-pink-200 text-pink-950 dark:border-pink-700 dark:bg-pink-900 dark:text-pink-100",
  "border-teal-300 bg-teal-200 text-teal-950 dark:border-teal-700 dark:bg-teal-900 dark:text-teal-100",
  "border-sky-300 bg-sky-200 text-sky-950 dark:border-sky-700 dark:bg-sky-900 dark:text-sky-100",
  "border-yellow-300 bg-yellow-200 text-yellow-950 dark:border-yellow-700 dark:bg-yellow-900 dark:text-yellow-100",
  "border-green-300 bg-green-200 text-green-950 dark:border-green-700 dark:bg-green-900 dark:text-green-100",
  "border-blue-300 bg-blue-200 text-blue-950 dark:border-blue-700 dark:bg-blue-900 dark:text-blue-100",
  "border-orange-300 bg-orange-200 text-orange-950 dark:border-orange-700 dark:bg-orange-900 dark:text-orange-100",
  "border-purple-300 bg-purple-200 text-purple-950 dark:border-purple-700 dark:bg-purple-900 dark:text-purple-100",
  "border-rose-300 bg-rose-200 text-rose-950 dark:border-rose-700 dark:bg-rose-900 dark:text-rose-100",
  // Second round, for tenants with more than 17 modules: the same hues in the next shade.
  "border-red-400 bg-red-300 text-red-950 dark:border-red-600 dark:bg-red-800 dark:text-red-50",
  "border-lime-400 bg-lime-300 text-lime-950 dark:border-lime-600 dark:bg-lime-800 dark:text-lime-50",
  "border-cyan-400 bg-cyan-300 text-cyan-950 dark:border-cyan-600 dark:bg-cyan-800 dark:text-cyan-50",
  "border-indigo-400 bg-indigo-300 text-indigo-950 dark:border-indigo-600 dark:bg-indigo-800 dark:text-indigo-50",
  "border-fuchsia-400 bg-fuchsia-300 text-fuchsia-950 dark:border-fuchsia-600 dark:bg-fuchsia-800 dark:text-fuchsia-50",
  "border-emerald-400 bg-emerald-300 text-emerald-950 dark:border-emerald-600 dark:bg-emerald-800 dark:text-emerald-50",
  "border-amber-400 bg-amber-300 text-amber-950 dark:border-amber-600 dark:bg-amber-800 dark:text-amber-50",
  "border-violet-400 bg-violet-300 text-violet-950 dark:border-violet-600 dark:bg-violet-800 dark:text-violet-50",
  "border-pink-400 bg-pink-300 text-pink-950 dark:border-pink-600 dark:bg-pink-800 dark:text-pink-50",
  "border-teal-400 bg-teal-300 text-teal-950 dark:border-teal-600 dark:bg-teal-800 dark:text-teal-50",
  "border-sky-400 bg-sky-300 text-sky-950 dark:border-sky-600 dark:bg-sky-800 dark:text-sky-50",
  "border-yellow-400 bg-yellow-300 text-yellow-950 dark:border-yellow-600 dark:bg-yellow-800 dark:text-yellow-50",
  "border-green-400 bg-green-300 text-green-950 dark:border-green-600 dark:bg-green-800 dark:text-green-50",
  "border-blue-400 bg-blue-300 text-blue-950 dark:border-blue-600 dark:bg-blue-800 dark:text-blue-50",
  "border-orange-400 bg-orange-300 text-orange-950 dark:border-orange-600 dark:bg-orange-800 dark:text-orange-50",
  "border-purple-400 bg-purple-300 text-purple-950 dark:border-purple-600 dark:bg-purple-800 dark:text-purple-50",
  "border-rose-400 bg-rose-300 text-rose-950 dark:border-rose-600 dark:bg-rose-800 dark:text-rose-50",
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
