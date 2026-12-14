# Pornire și operare pe Windows

Comenzile se rulează în PowerShell din rădăcina repo-ului `IBMTools`. Versiunile fixate sunt **.NET SDK 10.0.404**, **Node.js 24.22.3** și **dotnet-ef 10.0.15**. Pentru workspace-ul de bază ai nevoie de PostgreSQL și de certificatul HTTPS local; Git, Podman și conturile externe sunt necesare doar pentru fluxurile care le folosesc.

Pentru pornirea zilnică a demo-ului cu **Prism, Penpot și DishRating**, urmează [runbook-ul demo local](08-demo-local.md).

## 1. Construiește pachetul

```powershell
dotnet dev-certs https --trust
Push-Location web
npm.cmd ci
npm.cmd run lint
npm.cmd run build
Pop-Location
dotnet restore DevPrism.slnx --locked-mode
dotnet build DevPrism.slnx -c Release --no-restore
dotnet publish src/DevPrism.Api/DevPrism.Api.csproj -c Release --no-restore -o .local/publish
```

`npm run build` verifică TypeScript și generează `web/dist`. `dotnet publish` copiază aceste fișiere în `wwwroot`; nu rulează el buildul frontend.

## 2. Configurează baza și schema

Folosește o bază dedicată Prism și furnizează `ConnectionStrings__DevPrism` dintr-un store privat în același proces PowerShell. Nu pune parola în Git sau în istoricul terminalului.

- **PostgreSQL 17 nativ:** creează o bază dedicată și un rol/owner al aplicației fără privilegii administrative la nivel de cluster. Pentru o instanță locală folosește, de exemplu, `Host=127.0.0.1;Port=5432;Database=dev_prism_ai;Username=dev_prism_ai_app;Password=<secret>`. Listenerul și accesul serverului PostgreSQL se configurează separat.
- **Compose:** [infra/compose.yaml](../infra/compose.yaml) pornește PostgreSQL 17.9 cu volum persistent, baza și loginul `devprism`, la `127.0.0.1:55432`. Furnizează `DEVPRISM_DB_PASSWORD` privat și folosește aceeași parolă în connection string. Din rădăcină: `docker compose -p devprism-local -f infra/compose.yaml up -d --wait`. Pentru un volum existent păstrează parola configurată. Vezi [runbook-ul arhivat](../Documentation%20V1.0/README.md#compose-managed-postgresql-17) pentru exemplul complet.
- **Neon dedicat:** folosește connection string-ul privat și `SSL Mode=VerifyFull`. O bază accesibilă de pe mai multe stații nu transformă Prism într-un serviciu multi-user și nu partajează credențialele locale. Lansatorul Neon din `.local` descris în V1.0 depinde de fișierele private ale stației, nu face parte din checkout.

După configurarea conexiunii, aplică migrările manual din rădăcina repo-ului:

```powershell
dotnet tool restore
dotnet tool run dotnet-ef database update --project src/DevPrism.Infrastructure --startup-project src/DevPrism.Api
```

**Upgrade la pornire, opțional:** pentru o bază dedicată deja inițializată cu EF, configurează `Database__ApplyMigrationsOnStartup=true` și setează `Database__ExpectedHost`, `Database__ExpectedPort` și `Database__ExpectedName` la valorile exacte ale țintei aprobate. Serverul verifică ținta, ownerul neprivilegiat și istoricul EF sub lock; aplică doar migrările aditive acceptate, înainte de HTTPS și workeri. Dacă verificarea sau upgrade-ul eșuează, pornirea se oprește. Nu inițializează o bază nouă și nu face reset, downgrade sau migrări distructive. Fă backup înainte de upgrade și nu rula simultan migrările manuale.

## 3. Pornește și verifică

Pentru prima pornire a buildului cu autentificare, [provisionează conturile demo](09-demo-echipa.md#1-provisionarea-conturilor) după ce schema este la zi. Dacă folosești upgrade-ul automat, aplică întâi schema prin pornirea opt-in sau rulează migrarea manual; seed-ul nu aplică migrări.

```powershell
Push-Location .local/publish
try { dotnet DevPrism.Api.dll } finally { Pop-Location }
```

Din alt terminal, `Invoke-RestMethod 'https://localhost:5081/api/v1/health'` ar trebui să returneze `database: ready`. Deschide [https://localhost:5081](https://localhost:5081). Opțional, în `web`, `npm.cmd run dev` deschide Vite la `http://127.0.0.1:5173`; acesta proxiază doar readiness. Pe Windows, `NODE_USE_SYSTEM_CA=1` permite Node să folosească certificatul de dezvoltare de încredere. Pentru workspace complet folosește pachetul HTTPS.

| Rezultat | Ce verifici |
|---|---|
| `notConfigured` (`503`) | Connection string-ul în procesul care pornește Prism. |
| `migrationRequired` (`503`) | Baza răspunde, dar lipsesc migrări din buildul pornit. |
| `unreachable` (`503`) | Serverul DB, conexiunea, rolul și TLS unde se aplică. |
| `ready` (`200`), dar AI/board/design nu răspunde | Readiness confirmă doar baza. Verifică separat profilul, contul și sursa exactă din [Connectivity](03-conectivitate.md). |
| Aplicația nu răspunde pe 5081 | Procesul publicat, certificatul HTTPS și disponibilitatea portului. |

## Runnerul și preview-ul DishRating

| Flux | Configurare privată înainte de pornirea Prism |
|---|---|
| **Delivery runner** | `Bootstrap__ProjectId`, `Bootstrap__Repository` (`owner/repo`), `Bootstrap__FeatureRepositoryPath` (clonă locală dedicată), `Bootstrap__GitPath`, `Bootstrap__PodmanPath`, `Bootstrap__NodeImage` (ID complet al imaginii locale cu dependențele React din starter). Runnerul are și imaginea .NET fixată în [DotNetReactBootstrap.cs](../src/DevPrism.Api/Ai/DotNetReactBootstrap.cs). |
| **App preview** | `AppPreview__ProjectId`, `AppPreview__PodmanPath`, `AppPreview__Checkout` (de exemplu clona locală `../DishRatingCODE`, dacă ea este ținta aprobată), `AppPreview__DotNetImage` și `AppPreview__NodeImage` (ID-uri complete). Pentru rebuild din `main`, proiectul și repo-ul trebuie să corespundă profilului `Bootstrap`. |

Ambele folosesc conexiunea rootless `podman-machine-default` și imagini locale pregătite. Verifică starea cu `podman --connection podman-machine-default info --format '{{.Host.Security.Rootless}}'`; trebuie să întoarcă `true`. În Prism, **Start Podman** este disponibil pentru mașina Windows existentă în proiectul cu preview configurat. Vezi [istoricul setup-ului preview](../Documentation%20V1.0/local-app-preview.md#workstation-setup).

## Penpot local

Cu Podman rootless pornit, rulează `.\infra\penpot-local.ps1 -Action Start`; același script acceptă `Status` și `Stop`, opțional `-PodmanPath`. Editorul Penpot este la `http://127.0.0.1:9001/` și păstrează datele separat de PostgreSQL Prism și de DishRating. Stop păstrează volumele. Prima pornire poate descărca imagini și inițializa baza Penpot. Păstrează configurația generată în `.local/penpot` privată. [Conectare din Prism](03-conectivitate.md#configurează-și-verifică).

## Demo reset

**Delivery settings → Demo reset** este operațional doar pentru proiectul indicat explicit de `DemoReset__ProjectId` și când nu rulează lucru care blochează resetul. După confirmare, șterge atomic feature-urile, user stories, deciziile și legăturile lor, planurile și conversațiile acelui proiect. Păstrează proiectul, setările, sursele, credențialele și jurnalul de sync. Nu contactează GitHub; cardurile externe pot rămâne vizibile. Nu folosi resetul ca probă de pornire.

**Cod și config:** [Program.cs](../src/DevPrism.Api/Program.cs), [StartupMigrations.cs](../src/DevPrism.Api/Local/StartupMigrations.cs), [LocalHealth.cs](../src/DevPrism.Api/Local/LocalHealth.cs), [vite.config.ts](../web/vite.config.ts), [DemoResetEndpoints.cs](../src/DevPrism.Api/Projects/DemoResetEndpoints.cs).
