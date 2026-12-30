# Contributing to Blocks OS

Thanks for contributing. This guide covers the day-to-day workflow for this repository. See [README.md](README.md) for setup.

By taking part you agree to follow the [Code of Conduct](CODE_OF_CONDUCT.md).

## Branch model

- `dev`: integration branch; pull requests target `dev`
- `stg`: staging
- `main`: production, and the default branch on GitHub

Never commit directly to `dev`, `stg` or `main`. Create a branch from `dev` (`feature/…`, `fix/…`, `chore/…`) and open a pull request into `dev`. GitHub suggests `main` as the base, so change it. Contributors without write access work from a fork. Changes reach `stg` and `main` through release pull requests made by the maintainers.

Do not force-push shared branches or rewrite published history.

## Commit conventions

Match the style already in the log. Most commits use Conventional Commits (`type(scope): subject`, for example `fix(mail): …` or `test(e2e): …`); a plain imperative subject is fine for straightforward changes. Keep the subject short, and explain the what and the why in the body when it is not obvious.

Never commit secrets: `.env` files, keys, certificates, connection strings, local settings, or database seed files and exports.

## Pull requests

- Keep each pull request to one change, and link the issue it resolves.
- Say what changed, why, and how you tested it.
- Add or update tests for the behaviour you change.
- Update the README or `docs/` when setup, configuration or behaviour changes.
- A new API endpoint also needs an entry in the service's member access list document (`project-feature-guards:blocks-os-net-react` in the root key-value store): without one, a member with limited access in an environment is refused and the startup log names the missing entry.

## Reporting bugs and security issues

Open a [GitHub issue](https://github.com/SELISEdigitalplatforms/blocks-os/issues) for bugs and feature requests. Do not open a public issue for a suspected vulnerability; follow [SECURITY.md](SECURITY.md).

## Repository layout

- `server/`: .NET backend. Hosts are in `server/src/Hosts`, domain code in `server/src/DomainServices`, tests in `server/tests`.
- `client/`: React console. Tests sit next to the code they cover.
- `e2e/`: Playwright suites.
- `.github/workflows/`: CI pipelines (`ci-dev.yml`, `ci-stg.yml`, `ci_prod.yml`).

NuGet versions are central: add or change a version only in `server/Directory.Packages.props`.

## Running the tests

From the repository root, with Docker running:

```bash
dotnet test server/Blocks.slnx -c Release
npm --prefix client ci
npm --prefix client test
```

CI runs the same suites on every pull request into `dev`. Keep them green. Before pushing client changes, also run:

```bash
npm --prefix client run type-check
npm --prefix client run lint
```

## Naming conventions

`.editorconfig` holds the C# naming and style rules. They show as build warnings, not errors; do not add new ones.

- Backend (C#): interfaces start with `I`; types and public members are PascalCase; parameters and locals are camelCase; private fields are `_camelCase`; async methods end in `Async`; request and response DTOs end in `Request` and `Response`.
- Frontend (TypeScript): files and folders are kebab-case (`use-*.ts` for hooks, `*.service.ts` for services); types and React components are PascalCase; variables and functions are camelCase.

## Backward-compatible renames

Other services and clients use the public API. When you rename anything public, keep the old form working:

- C# method or type: keep the old symbol, mark it `[Obsolete("Renamed to <New>.")]` and forward to the new one.
- API route or action: add the new one and keep the old one, marked `[Obsolete]` and calling the new one. Never delete a route.
- JSON field: add the correctly named field and keep accepting the old name.
- TypeScript export: `/** @deprecated use <new> */ export const oldName = newName;`.
- Permission scopes: never silently change a scope string. Existing grants depend on it, so a change needs a planned migration for every tenant.
