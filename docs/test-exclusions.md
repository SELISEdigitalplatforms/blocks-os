# Test exclusions

No test is excluded for reading old repo files.

Not yet moved (not excluded): the os host-level tests still in `import/blocks-os/server/XUnitTest/` (36 files: `Api/`,
`Controllers/`, `Middleware/`, `Worker/` and the files that use `BlocksOs.Api.*` or `Worker.*` types). They need the Api
and the workers, which move in Tasks 6 and 7, and go to `Api.Tests` / `Workers.Tests` then.
