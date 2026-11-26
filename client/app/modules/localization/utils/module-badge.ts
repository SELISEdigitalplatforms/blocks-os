/*
 * Module pills: each module gets one colour from a fixed palette, chosen by hashing its id so it stays the same
 * on every page and reload.
 *
 * Why a fixed palette instead of a computed hue: equal steps around the HSL wheel do not look equally different
 * (roughly 60–180° all read as "green"), so many modules got pills that could not be told apart, and the
 * saturated mid-lightness fill sat at the 4.5:1 contrast floor with text that flipped between near-black, black
 * and white. These nine Tailwind families are spaced out in OKLab (closest pair ≈ 0.034 for fill and text, in both
 * themes), and a 200 fill with 900 text (900 fill / 200 text in dark) gives ≥ 6.9:1 everywhere.
 *
 * The class strings are written out in full so Tailwind can find them in the source.
 */
export const MODULE_BADGE_PALETTE = [
  "border-red-300 bg-red-200 text-red-900 dark:border-red-700 dark:bg-red-900 dark:text-red-200",
  "border-orange-300 bg-orange-200 text-orange-900 dark:border-orange-700 dark:bg-orange-900 dark:text-orange-200",
  "border-yellow-300 bg-yellow-200 text-yellow-900 dark:border-yellow-700 dark:bg-yellow-900 dark:text-yellow-200",
  "border-lime-300 bg-lime-200 text-lime-900 dark:border-lime-700 dark:bg-lime-900 dark:text-lime-200",
  "border-emerald-300 bg-emerald-200 text-emerald-900 dark:border-emerald-700 dark:bg-emerald-900 dark:text-emerald-200",
  "border-cyan-300 bg-cyan-200 text-cyan-900 dark:border-cyan-700 dark:bg-cyan-900 dark:text-cyan-200",
  "border-blue-300 bg-blue-200 text-blue-900 dark:border-blue-700 dark:bg-blue-900 dark:text-blue-200",
  "border-violet-300 bg-violet-200 text-violet-900 dark:border-violet-700 dark:bg-violet-900 dark:text-violet-200",
  "border-fuchsia-300 bg-fuchsia-200 text-fuchsia-900 dark:border-fuchsia-700 dark:bg-fuchsia-900 dark:text-fuchsia-200",
] as const;

export const MODULE_BADGE_BASE_CLASS =
  "inline-block max-w-full truncate rounded-full border px-2 py-0.5 text-xs font-medium";

// FNV-1a, so a module keeps its colour wherever it is shown.
const hashModuleId = (moduleId: string): number => {
  let hash = 2166136261;
  for (let index = 0; index < moduleId.length; index++) {
    hash ^= moduleId.codePointAt(index) ?? 0;
    hash = Math.imul(hash, 16777619);
  }
  return hash >>> 0;
};

export const getModuleBadgeColorClass = (moduleId: string): string =>
  MODULE_BADGE_PALETTE[hashModuleId(moduleId) % MODULE_BADGE_PALETTE.length];
