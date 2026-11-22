# Logic e2e

The Playwright specs of the old blocks-logic console (`tests/`, `support/`, `po/`), moved from `blocks-logic/e2e`. The suite has its
own `playwright.config.ts` (like `../data`), because its fixtures live in `logic/fixtures/` and its suite setup and teardown are
projects of their own.

## Run

From `e2e/`, against the merged console (`E2E_BASE_URL=https://dev-os.blocksdevelopers.com`, plus `E2E_USERNAME`/`E2E_PASSWORD` in
`e2e/.env.e2e` or a folder-local `logic/.env.e2e`):

```bash
npm run test:logic            # every project: setup (login), logic-setup, logic, logic-teardown
npm run test:logic:features   # the features.mjs list in order, --max-failures=1 (E2E_FEATURES=overview,schedules)
npx playwright test -c logic/playwright.config.ts --list
```

`E2E_OS_BASE_URL` is optional on the merged console (an OS host is its own OS origin). `E2E_REUSE_PROJECT_NAME`, `E2E_PROJECT_ID`,
`E2E_KEEP_PROJECT`, `E2E_WEBHOOK_OK_URL` and `E2E_WEBHOOK_FAIL_URL` work as in the old repository. The session and project fixtures
(`logic/fixtures/*.json`) are gitignored.

## Files

- `playwright.config.ts`: the old config with the local web server removed (the suite targets a running Api, see `../README.md`).
- `global-setup.ts`: for a local Api, points the served console's `BLOCKS_LOGIC_BASE_URL` at `E2E_BASE_URL`
  (`../support/area-runtime-config.ts`); a no-op against a deployed host. Teardown is the `logic-teardown` project
  (`tests/suite/suite.teardown.spec.ts`), as in the old repository.
- `features.mjs` / `run-e2e.mjs`: the ordered feature list and its runner; `support/features.ts` mirrors the list.
- `tsconfig.json`: type-checks this folder on its own (`npx tsc -p logic/tsconfig.json`).

What changed in the move:

- `features.mjs` and `support/features.ts` were stale (they named `tests/workflow/*.spec.ts` files that do not exist); they list the
  specs on disk now, with paths relative to `e2e/logic/`.
- `tests/04-functions/monaco-loader.spec.ts` became `monaco-editors.spec.ts`: the merged console bundles Monaco, so the steps that
  held or blocked the AMD loader (`/monaco/vs/loader.js`) are gone; the editor, completion, theme and no-reload checks stay, and the
  spec now fails on any request to `/monaco/vs` or a CDN.
- `tests/05-api/api-paths-without-500.spec.ts` calls the logic area at `/api/logic/...` (the old host served `/api/...`).
- Not carried: `package.json` and the lock, `.eslintrc.cjs` (the repository's `e2e/` has its own).
