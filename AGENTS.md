# OpenResto agent instructions

Read `CLAUDE.md` (repo/backend rules) and `openresto-frontend/CLAUDE.md` (Expo/native rules) before
editing those areas; they are the canonical, detailed constraints. This file is the quick map and
the commands/quirks that are easiest to get wrong.

## Layout

- `OpenRestoApi/` — ASP.NET Core 10 host: controllers, DI, middleware, auto-migrates SQLite on startup.
- `OpenRestoApi.Core/` — services, interfaces, DTOs, Mapperly mappers; no Infrastructure or ASP.NET refs.
- `OpenRestoApi.Domain/` — entities and pure rules; references nothing. Entities use
  namespace `OpenRestoApi.Core.Domain`.
- `OpenRestoApi.Infrastructure/` — EF Core/SQLite, migrations, auth, holds, email, payments, wallet, plugins.
- `OpenRestoApi.Tests/` — xUnit + Moq; part of `openresto.sln`.
- `openresto-frontend/` — Expo Router app: guest site, admin (web only), native guest app.
- `openresto-cli/` — Node 24 TS CLI; API/types generated from the committed OpenAPI contract.
- `plugins/pos-sync/`, `plugins/receipt-printer/` — standalone Go 1.24 pull agents, own CI.
- `docs-site/` — Starlight docs; API reference renders `openresto-cli/openapi/v1.json`.
- `scripts/`, `nginx*/`, `tools/OpenApiExport/` — dev tooling, proxy config, OpenAPI exporter.

Node 24, .NET 10 SDK. Root `package.json` only covers dev scripts, not app suites.

## Commands

```bash
# Root
npm run dev                  # backend dotnet watch :8080 + Expo :8081 (nginx in Docker is :5062)
npm run dev:native           # LAN-addressed stack for Expo Go; OPENRESTO_DEV_HOST / OPENRESTO_API_PORT
npm test                     # node --test scripts/**/*.test.mjs — NOT backend/frontend tests
npm run check:doc-links      # fails on broken @see/<seealso> test links; run after moving tests/symbols

# Backend (from repo root)
dotnet test openresto.sln
dotnet test openresto.sln --filter "FullyQualifiedName~BookingServiceTests"
# Migrations, with dev server running, from OpenRestoApi/:
dotnet ef migrations add <Name> --project ../OpenRestoApi.Infrastructure --no-build

# Frontend
cd openresto-frontend
npm test                     # Jest, iOS platform
npm run test:android         # required: npm test never executes Android branches
npm test -- --testPathPattern=BookingForm
npm run check                # prettier + oxlint (what CI runs); also run npx tsc --noEmit
npm run routes:check         # or routes:update + commit routes.snapshot.txt for intended route changes
npm run csp:check -- --no-build   # after routes:check built dist/

# E2E (from repo root; requires Docker stack)
docker compose -f docker-compose.yml -f docker-compose.e2e.yml up -d --build
npm run test:e2e --prefix openresto-frontend
npm run test:e2e:smoke --prefix openresto-frontend   # PRs run only @smoke specs

# CLI / API contract
cd openresto-cli && npm test && npm run typecheck
# After ANY controller/API-shape change (CI openapi-drift gates this):
dotnet build && (cd tools/OpenApiExport && dotnet run --no-build -- ../../openresto-cli/openapi/v1.json)
cd openresto-cli && npm run generate:types

# Plugins
cd plugins/pos-sync && go test -race ./... && go vet ./...
cd plugins/receipt-printer && go test -race ./... && go vet ./...

# Docs
cd docs-site && npm run build
```

- `dotnet test` run inside `OpenRestoApi/` finds zero tests — always target `openresto.sln` or the tests project.
- E2E without the `docker-compose.e2e.yml` override runs in Development and hits strict rate limits (429s
  that look like selector bugs). Under podman-compose, pass both `-f` flags to `exec` too.
- Admin E2E auth state must go through `saveAdminState`, never `storageState({ path })`: outside
  Development the cookie is Secure and WebKit refuses it on `http://localhost`.
- If `dotnet ef migrations add` emits an empty `Up()`, `obj/` is stale; rewrite it by hand and recheck.
- Root/dev scripts must launch JS tooling via `process.execPath`, never `node_modules/.bin` shims
  (root-scripts CI runs on Windows).
- Husky pre-commit (`scripts/pre-commit.js`) normalizes LF, runs Prettier, `oxlint --fix` on staged
  frontend files, and `dotnet format` on staged backend `.cs` files.

## Rules easy to miss

- **Bookings/time**: store all `DateTime` UTC; use restaurant IANA `Timezone` only for display/availability.
  Status is a second axis beside `IsCancelled`; finishing/no-show shortens `EndTime` (old end in
  `OriginalEndTime`) so availability/holds/conflicts ignore status. Online-only gates never apply to
  admin create, waitlist, or `ScheduleConflictHelper`. New sittings use `BookingDuration.For(restaurant, seats)`;
  existing bookings use stored `EndTime`. Detailed scheduling/hours/pacing/table-group/walk-in rules are
  in `CLAUDE.md` — read them before touching booking logic.
- **Layering**: Domain references nothing; Core never references Infrastructure or ASP.NET. An `internal`
  Infrastructure DI type needs `[ExternalAccessAllowed]` beside `[OnlyAccessibleBy]`.
- **Migrations run against data**: SQLite rejects `ADD COLUMN` with a non-constant default on populated
  tables. Add nullable, backfill, then rebuild the table (pattern: `AddMultiUserAccounts`).
  `migration-check.yml` seeds rows and diffs fresh vs upgrade schemas.
- **Auth/audit/API keys**: use named policies (`RequireAdmin`, `RequireOwner`), never raw role strings.
  `AuditLogMiddleware` auto-audits every mutating endpoint behind those policies. Every `RequireAdmin`/
  `RequireOwner` action needs exactly one of `[RequiresScope]`, `[NoApiKeyAccess]`, `[AllowAnyApiKey]`
  (`ApiKeyScopeCoverageTests`). Never accept secrets as argv.
- **SSRF**: server-side fetches of caller-supplied URLs go through `PublicOnlyConnector`/`PublicAddress`
  and redirect-safe validation.
- **Comments**: prefer extracting a named method/constant or pinning a rule with a boundary pair of tests.
  When a test replaces a comment, link it (`@see ... — pins ...` in TS JSDoc, `<seealso>` in C#) and run
  `npm run check:doc-links`.
- **Frontend structure**: nothing but routes under `app/` (any other module silently becomes a route or
  re-parents layouts); screen styles in `styles/`, component styles beside the component as
  `<Component>.styles.ts`; locale JSON in `locales/`. Routes are public URLs — commit route snapshot
  updates only when intended.
- **Frontend UI/i18n**: reuse `components/common/Button`, `ButtonRow`, `AnchoredPanel`, `RowTextButton`;
  no `as any` (oxlint). i18n keys follow `area.screenOrComponent.concept`, all locales must match
  `en.json`, and language switches go through `LocaleContext` (calls both `changeLanguage` and
  `setActiveLocale`). Editing an existing record autosaves; there is no Save button.
- **Native**: platform splits are `.native.ts` files so native modules stay out of web; haptics only via
  `utils/haptics.ts`; CI bundles iOS/Android to catch web-only imports. Build numbers are EAS-managed,
  not in `check-release-version.sh`. Full native layout/inset/sheet rules live in
  `openresto-frontend/CLAUDE.md`.
- **Frontend tests**: Jest defaults to iOS; test per-OS behavior in the component and run
  `test:android`. Suites needing DOM declare `@jest-environment ./jest-mocks/jsdomEnvironment.js`.
  Date tests must work at month end (`date-boundary.yml` pins the runner clock) — never use
  `page.clock` to fake today in E2E; pin the runner clock instead.
- **Seed/demo**: `scripts/demo_data.py` is the single source of truth; shell scripts wrap it. `accounts`
  is separate and never takes a password from argv. A feature driven by data state needs it seeded.
- **Release**: add `## [x.y.z] - YYYY-MM-DD` to `CHANGELOG.md`, bump version in root,
  `openresto-frontend`, `openresto-cli` `package.json`s and `<Version>` in `OpenRestoApi/OpenRestoApi.csproj`,
  regenerate lockfiles with `npm install --package-lock-only` (and with `--prefix` for each package), then
  `./scripts/check-release-version.sh vX.Y.Z`. New feature = minor, fix = patch. Expo reads its version
  from `openresto-frontend/package.json`; `app.json` must not contain a `version` key.
- **CI**: PRs skip unaffected backend/frontend/docs jobs via path filters; pushes to `main` run all.
  Plugin workflows are separate path-filtered jobs. `docs-site` build fails if the committed OpenAPI
  contract stops parsing.
