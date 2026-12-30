/**
 * Where Monaco keeps the typed SDK, so `ctx.` completion and hover docs work in every workspace file:
 * - The function author types (`FnHandler`, `FnContext`, ...) are GLOBAL: a function file needs no import line. The
 *   files come from the Function BE (`GET /api/fn/manage/sdk-types`: the `functions.d.ts` and `globals.d.ts` its build
 *   type checks with), kept under `@seliseblocks/client/functions` so an old `import type` line and the generated
 *   action types still resolve. The console keeps no copy (see `fn-rules-store`; a loose default only while offline).
 * - `@seliseblocks/client`: the exact types of the Blocks client (`ctx.blocks`), version 0.4.0, in `client-types.ts`.
 */
/** Virtual file name Monaco keeps the function types under. */
export const SDK_LIB_URI = "file:///node_modules/@seliseblocks/client/functions.d.ts";

/** Module of the Blocks client types (`ctx.blocks`). */
export const CLIENT_MODULE_NAME = "@seliseblocks/client";

/** Virtual folder Monaco keeps the Blocks client type files under (see `CLIENT_TYPE_FILES`). */
export const CLIENT_LIB_ROOT = "file:///node_modules/@seliseblocks/client/";

/** Virtual file name Monaco keeps the global author types under. */
export const GLOBAL_LIB_URI = "file:///node_modules/@seliseblocks/client/globals.d.ts";

/** The served SDK file each virtual file holds (`globals.d.ts` imports `./functions.js`, its neighbour). */
export const SDK_LIB_FILES: Readonly<Record<string, string>> = {
  "functions.d.ts": SDK_LIB_URI,
  "globals.d.ts": GLOBAL_LIB_URI,
};

/** The old SDK package name that no longer exists, and the one that replaces it (the author types are global now). */
export const OLD_SDK_PACKAGE = "@blocks/functions";
export const SDK_PACKAGE = "@seliseblocks/client";
