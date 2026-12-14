# DEV PRISM AI

> Documentation V1.0 archive. This is the previous repository README, retained with its historical status and evidence. For the current behavior and setup, see [Documentation V2.0](../Documentation%20V2.0/README.md).

Archive index: [initial specification pack](dev-prism-ai-specs/README.md) · [product audit](prism-mvp-audit/README.md) · [delivery POC](feature-delivery-poc/README.md) · [screens](screens/).

A local, feature-oriented workspace for Azure DevOps and Figma. The app runs on a trusted workstation and uses a dedicated PostgreSQL database. The Local MVP baseline uses local PostgreSQL; the development preview has also been verified against a dedicated Neon database. Required provider reads use remote MCP. See the [Local MVP scope](dev-prism-ai-specs/00_START_HERE.md), [G0 evidence](local-mvp-g0-evidence.md) and [remote read runbook](local-mvp-remote-read-runbook.md).

## Current increment

For the proposed DishRating feature-delivery wizard and centralized feature workspace, see the [POC design, code analysis and roadmap](feature-delivery-poc/README.md). The [earlier chat-led product direction](product-direction-and-ux.md) provides historical context.

Open [https://localhost:5081](https://localhost:5081) after starting the packaged app. When PostgreSQL is ready, the project workspace opens directly, with no local login, pairing or session. Only use this on a trusted, single-operator workstation: loopback HTTPS, Host and browser Origin restrictions do not isolate local users or processes. Provider authorization is separate.

Local projects, features, versioned decision memory, source links and scoped sync history are persisted. [MCP settings](local-mcp-settings.md) covers profiles, OAuth setup and read-only checks. A live GitHub Projects read has been verified separately from the Azure DevOps and Figma remote MCP gates. [AI settings](local-ai-settings.md) covers Ask Prism, provider previews and the separate DishRating implementation wizard. The wizard uses the dedicated .NET + React runner and requires review of the tested diff before publication. Use **Change theme** in the top bar to choose Graphite, Midnight Blue, Dark Violet, or Light. The [local OpenAPI document](https://localhost:5081/api/openapi/v1.json) describes the current endpoints.

[Feature Explorer / Board](local-project-board.md) separates the local Feature/User Story registry from the active tracker. Explorer and chat use the same paginated local search. The active GitHub board loads read-only when opened; Azure DevOps board listing and automatic import or publication are not enabled. [Shared credentials and GitHub synchronization](shared-credentials-and-github-sync.md) describes the future design, not enabled capabilities.

**Earlier Windows verification:** Release build, web lint/type/build and packaged HTTPS smoke passed. The initial four EF migrations applied on native PostgreSQL 17; rerunning the update was a no-op. Readiness returned `{"database":"ready"}` and a temporary HTTPS API project was independently located by SQL in `dev_prism_ai` on `127.0.0.1:5432` as `dev_prism_ai_app`, then removed. The packaged frontend and project API responded without a session. Foreign browser origins and writes without Origin returned `403`. The previous Podman database was not changed. See [MCP preview evidence](local-mcp-settings.md#evidence-and-limits) for the separate development migration and browser checks.

**Workspace UI verification:** On the packaged HTTPS app, a Chrome smoke walkthrough created a project and feature, searched by feature key, drafted and explicitly approved a local decision, and reopened that decision in the context rail after reload. It also checked provider and sync history empty/availability states and the responsive layout from 320 to 1440 pixels, with no browser errors or third-party requests. These are local verification results, not provider or integrated release evidence.

## Build and run on Windows

To start the local DishRating stack from Prism, see [DishRating app preview](local-app-preview.md).

Use .NET SDK 10.0.404 and Node.js 24.22.3. Install the pinned versions or prepend the corresponding toolchain directories to PATH. From the repository root in PowerShell:

```powershell
dotnet dev-certs https --trust
Push-Location web
npm.cmd ci
npm.cmd run lint
npm.cmd run build
Pop-Location
dotnet restore DevPrism.slnx --locked-mode
dotnet build DevPrism.slnx -c Release --no-restore
dotnet publish src/DevPrism.Api/DevPrism.Api.csproj -c Release -o .local/publish --no-restore
```

Configure one of the databases below in the **same PowerShell process**. Apply migrations manually or [opt in to startup upgrades](#opt-in-automatic-upgrades-for-an-existing-prism-database) for an existing Prism database, then run:

```powershell
Push-Location .local/publish
try { dotnet DevPrism.Api.dll } finally { Pop-Location; Remove-Item Env:ConnectionStrings__DevPrism -ErrorAction SilentlyContinue }
```

The packaged app listens on loopback HTTPS at `https://localhost:5081`. `/api/v1/health` reports DB readiness only: `ready` (200), or `notConfigured`, `migrationRequired` or `unreachable` (503). For frontend development, Vite at `http://127.0.0.1:5173` proxies only readiness, not workspace data. On Windows, set `NODE_USE_SYSTEM_CA=1` so Node can validate the trusted ASP.NET development certificate. Use the packaged HTTPS origin for project CRUD. Unknown API/media URLs return errors rather than the SPA fallback.

## Local PostgreSQL setup

Choose native PostgreSQL 17 **or** the Compose database. Do not share an unrelated database or use a PostgreSQL admin login for the application. Keep secrets in a private, OS-protected store where possible and inject them into process configuration; never commit them or print resolved config. Back up before applying a destructive migration. Startup does not create or reset a database; migration is manual unless explicitly enabled for an existing dedicated database.

### Native PostgreSQL 17

Provision a dedicated database (e.g. `dev_prism_ai`) and login/owner (e.g. `dev_prism_ai_app`) with a unique password. Use a non-superuser without cluster-wide `CREATEDB`, `CREATEROLE` or replication privileges, and restrict the new database to intended roles. The app connects to `127.0.0.1:5432` by default in this example; verify the server's listener, firewall and access rules separately, since a loopback connection string does not constrain where the server listens. Set `ConnectionStrings__DevPrism` in the shell using the private connection string from your credential store, in the form `Host=127.0.0.1;Port=5432;Database=dev_prism_ai;Username=dev_prism_ai_app;Password=<secret>`. Use connection-string quoting or a builder for values containing delimiters. No Docker or Podman is needed for this option.

### Compose-managed PostgreSQL 17

Use Docker Compose or a verified Compose provider backed by Podman. The database uses an independent persistent volume and publishes loopback port 55432. Generate a local password once and preserve it for the same volume:

```powershell
New-Item -ItemType Directory -Force .local | Out-Null
if (-not (Test-Path .local/db-password)) {
  $bytes = New-Object byte[] 32
  $rng = [Security.Cryptography.RandomNumberGenerator]::Create()
  try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
  [IO.File]::WriteAllText((Join-Path (Get-Location).Path '.local/db-password'), [BitConverter]::ToString($bytes).Replace('-', ''))
}
$env:DEVPRISM_DB_PASSWORD = (Get-Content .local/db-password -Raw).Trim()
$env:ConnectionStrings__DevPrism = 'Host=127.0.0.1;Port=55432;Database=devprism;Username=devprism;Password=' + $env:DEVPRISM_DB_PASSWORD
docker compose -p devprism-local -f infra/compose.yaml up -d --wait
Remove-Item Env:DEVPRISM_DB_PASSWORD
```

When using Podman, start the existing machine and use its Compose provider or a verified standalone binary targeting the Docker-compatible named pipe. Keep the ignored password file private. The Compose setup was verified with PostgreSQL 17.9 under Podman 5.4.1 and Compose 5.8.0; the initial migration was idempotent and a synthetic project survived a database restart.

### Apply migrations for either option

From the repository root in the configured shell:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef database update --project src/DevPrism.Infrastructure --startup-project src/DevPrism.Api
```

### Opt-in automatic upgrades for an existing Prism database

For a dedicated development database already initialized by EF (including a dedicated Neon database), set the following **process-scoped** values in the launcher that securely supplies the connection string. The values below are a local example; for Neon use the exact approved endpoint and database name, and keep `SSL Mode=VerifyFull` in the private connection string.

```powershell
$env:Database__ApplyMigrationsOnStartup = 'true'
$env:Database__ExpectedHost = '127.0.0.1'
$env:Database__ExpectedPort = '5432'
$env:Database__ExpectedName = 'dev_prism_ai'
```

On every opted-in launch, Prism verifies the pinned target and dedicated non-superuser owner, then locks and reads `__EFMigrationsHistory`. It only applies missing, strictly additive EF migrations packaged with that build, in a single transaction before HTTPS or background workers start. If none are missing, no DDL runs. A new table and its indexes or a nullable column without a default can be applied automatically; data rewrites, arbitrary SQL and other changes require manual review. Incompatible history, an unexpected target, or an upgrade error stops startup with a redacted log message. Back up before upgrading and do not run manual migrations concurrently. A new database still needs manual initialization. `PostgreSQL connected · Run the database migrations` means the database is reachable but the running build still needs a newer schema.
