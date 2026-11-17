# Localization e2e

The Playwright specs of the old blocks-localization console (`tests/`, `support/`, `test-data/`), moved from
`blocks-localization/e2e`. Only lint and type-check run here (`npm run lint`, `npx tsc -p tsconfig.json`); there is no live run yet,
because the localization project config (base URL on the merged console, the localization session fixture) is not wired into
`playwright.config.ts` (its `testDir` is `os/tests`). Wire a `localization` project there before running.
