import { tStatic } from "@seliseblocks/genesis-os";

/** Translation module of the Guide texts (error help, ctx reference, examples, Get started steps). */
export const GUIDE_MODULE = "logic.function-app.guide";

/** Guide text in the shown language. Call it when the text is used (render time), never at import time. */
export const guideText = (key: string, values?: Readonly<Record<string, string | number>>): string => tStatic(GUIDE_MODULE, key, values);

/** `ctx.request` -> `CTX_REQUEST`: the part of a guide key that comes from an item id. */
export const guideKeyPart = (id: string): string => id.replaceAll(/[^A-Za-z0-9]+/g, "_").replaceAll(/^_|_$/g, "").toUpperCase();

/**
 * A copy of `base` whose `texts` are read from the translations each time they are used, so the data tables keep their
 * shape (`item.meaning`, `step.title`) and still follow the shown language.
 */
export const withText = <D extends object, T extends object>(base: D, texts: { readonly [K in keyof T]: () => T[K] }): D & T => {
  const copy = { ...base } as D & T;
  for (const [name, get] of Object.entries(texts) as [string, () => unknown][]) Object.defineProperty(copy, name, { get, enumerable: true });
  return copy;
};
