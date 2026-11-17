# Follow-ups

- **Sandbox VM deploy workflow not carried over.** The old logic repo deployed the sandbox runner to a VM with its own
  workflow (next to its `sandbox-ci`). Only the CI part came over (the `pr-checks` job now runs the sandbox runtime
  `node --test` tests and the Redis-backed dotnet tests). The VM deploy workflow is not in this repo and has no owner yet:
  someone has to decide whether it is ported, replaced by the image/GitOps flow, or retired.
