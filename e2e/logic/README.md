# Logic e2e

The Playwright specs of the old blocks-logic console (`tests/`, `support/`, `po/`), moved from `blocks-logic/e2e`. Only lint and
type-check run here (`npm run lint`, `npx tsc -p tsconfig.json`); there is no live run yet, because the logic project config (base
URL on the merged console, the logic session fixture) is not wired into `playwright.config.ts` (its `testDir` is `os/tests`).
Wire a `logic` project there before running; `features.mjs` lists the specs in suite order.

What changed in the move:

- `features.mjs` and `support/features.ts` were stale (they named `tests/workflow/*.spec.ts` files that do not exist); they list the
  specs on disk now, with paths relative to `e2e/`.
- `tests/04-functions/monaco-loader.spec.ts` became `monaco-editors.spec.ts`: the merged console bundles Monaco, so the steps that
  held or blocked the AMD loader (`/monaco/vs/loader.js`) are gone; the editor, completion, theme and no-reload checks stay, and the
  spec now fails on any request to `/monaco/vs` or a CDN.
- `tests/05-api/api-paths-without-500.spec.ts` calls the logic area at `/api/logic/...` (the old host served `/api/...`).
- Not carried: `playwright.config.ts`, `global-setup.ts`, `run-e2e.mjs`, `package.json` and the lock, `.eslintrc.cjs`, `tsconfig.json`
  (the repository's `e2e/` has its own).
