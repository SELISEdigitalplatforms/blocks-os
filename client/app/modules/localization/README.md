# Localization module

The console of the localization area, moved from the old blocks-localization client. Routes are in `routes.tsx` (mounted under
`/app/:itemId` by `app/router.tsx`), the sidebar group in `nav.ts`. Calls go through `api.localization`
(`/api/localization/<path>`); IAM calls go through `externalClient("iam")`.

- `components/shared/` holds copies of generic components (tooltip, popover, pagination, filter-toolbar, search-input,
  confirmation-modal, file-uploader, copyable-*, stepper, alert) whose versions in `app/components` differ from the ones this
  module was written and tested against. Fold them into `app/components` when the os versions are reconciled.
- `@tanstack/react-virtual` is pinned to exactly 3.14.13 in `client/package.json` (the old localization lockfile's version).
  3.14.26 renders no rows in the language table's virtualized list under jsdom (37 tests in `language-table.all-view.test.tsx`
  failed); 3.14.13 passes all of them. Lift the pin when the table's virtualization is checked against a newer release.
- Tests load the module's English text through `test-utils/render.tsx` and `test-utils/query-wrapper.tsx`.
