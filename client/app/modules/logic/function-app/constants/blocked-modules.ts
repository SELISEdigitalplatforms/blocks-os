/**
 * Node modules the build refuses in function code, and the old SDK package name. MIRRORED from blocks-functions; when
 * those lists change, change these too:
 * - lint `BLOCKED_MODULES`: `packages/lint/src/rules.ts` (every name also as `node:<name>`)
 * - bundle `BANNED_BUILTINS`: `packages/builder/src/stages/bundle.ts` (an import that survives into the bundle)
 */
const LINT_BLOCKED_MODULES = [
  "http",
  "https",
  "http2",
  "net",
  "tls",
  "dgram",
  "dns",
  "dns/promises",
  "child_process",
  "worker_threads",
  "cluster",
  "vm",
  "inspector",
  "inspector/promises",
] as const;

const BUNDLE_BANNED_BUILTINS = ["child_process", "worker_threads", "cluster", "vm", "v8", "inspector", "module", "net", "dgram", "repl", "wasi", "trace_events"] as const;

/** Every refused module name, plain and with the `node:` prefix. */
export const BLOCKED_MODULES: ReadonlySet<string> = new Set(
  [...LINT_BLOCKED_MODULES, ...BUNDLE_BANNED_BUILTINS].flatMap((name) => [name, `node:${name}`]),
);

/** True for an import specifier or a dependency name the build refuses. */
export const isBlockedModule = (name: string) => BLOCKED_MODULES.has(name);

/** The old SDK package name that no longer exists, and the one that replaces it (types: `@seliseblocks/client/functions`). */
export const OLD_SDK_PACKAGE = "@blocks/functions";
export const SDK_PACKAGE = "@seliseblocks/client";
