# Localization e2e

The Playwright specs of the old blocks-localization console (`tests/`, `support/`, `test-data/`), moved from
`blocks-localization/e2e`. The suite has its own `playwright.config.ts` (like `../data`), because its fixtures live in
`localization/fixtures/` and its suite setup and teardown are projects of their own.

## Run

From `e2e/`, against the merged console (`E2E_BASE_URL=https://dev-os.blocksdevelopers.com`, plus `E2E_USERNAME`/`E2E_PASSWORD` in
`e2e/.env.e2e` or a folder-local `localization/.env.e2e`):

```bash
npm run test:localization            # every project: setup (login), localization-setup, localization, localization-teardown
npm run test:localization:features   # the features.mjs list in order, --max-failures=1
npx playwright test -c localization/playwright.config.ts --list
```

`E2E_OS_BASE_URL` is optional on the merged console. The old repository's other variables (`E2E_REUSE_PROJECT_NAME`,
`E2E_PROJECT_ID`, `E2E_KEEP_PROJECT`, `E2E_RESTRICTED_*`, `E2E_READONLY_*`, `E2E_VISUAL`, `E2E_LARGE_FIXTURES`) work as before.
The import fixture the specs read is `test-data/Uilm_template.json` (committed). Local account fixtures go in
`localization/fixtures/` (gitignored, like the session and project JSON files).

## Files

- `playwright.config.ts`: the old config with the local web server removed (the suite targets a running Api, see `../README.md`).
- `global-setup.ts`: for a local Api, points the served console's `BLOCKS_LOCALIZATION_BASE_URL` at `E2E_BASE_URL`
  (`../support/area-runtime-config.ts`); a no-op against a deployed host. Teardown is the `localization-teardown` project
  (`tests/suite/suite.teardown.spec.ts`), as in the old repository.
- `features.mjs` / `run-e2e.mjs`: the old ordered feature list (without the removed WordPress Plugin Guide page) and its runner;
  `support/features.ts` mirrors the list.
- `tsconfig.json`: type-checks this folder on its own (`npx tsc -p localization/tsconfig.json`).

What changed in the move: `tests/04-glossary/glossary-spec15.spec.ts` reads the English glossary strings from
`client/app/modules/localization/i18n/` (the merged client's path).
