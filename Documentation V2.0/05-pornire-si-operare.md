# Pornire și operare pe Windows

Comenzile se rulează în PowerShell din rădăcina repo-ului `IBMTools`. Versiunile fixate sunt **.NET SDK 10.0.404**, **Node.js 24.22.3** și **dotnet-ef 10.0.15**. Pentru workspace-ul de bază ai nevoie de PostgreSQL și de certificatul HTTPS local; Git, Podman și conturile externe sunt necesare doar pentru fluxurile care le folosesc.

Pentru pornirea zilnică a demo-ului cu **Prism (BE + FE), Penpot, Grafana și DishRating**, urmează [runbook-ul demo local](08-demo-local.md), care include verificarea Figma Desktop când este cerută.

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

`npm run build` verifică TypeScript și generează `web/dist`. `dotnet publish` copiază aceste fișiere în `wwwroot`; nu rulează el buildul frontend. Verifică `dotnet --version` și `node --version` dacă PATH-ul poate conține versiuni mai vechi. Poți folosi executabilele portabile în sesiunea curentă fără să schimbi versiunile fixate în repo. Nu dezactiva verificarea TLS pentru descărcarea dependențelor.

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

**Upgrade la pornire, opțional:** pentru o bază dedicată deja inițializată cu EF, configurează `Database__ApplyMigrationsOnStartup=true` și setează `Database__ExpectedHost`, `Database__ExpectedPort` și `Database__ExpectedName` la valorile exacte ale țintei aprobate. Serverul verifică ținta, ownerul neprivilegiat și istoricul EF sub lock; aplică doar migrările aditive acceptate, înainte de HTTPS și workeri. Dacă verificarea sau upgrade-ul eșuează, pornirea se oprește. Nu inițializează o bază nouă și nu face reset, downgrade sau migrări distructive. Fă backup înainte de upgrade și nu rula simultan migrările manuale. Pentru un backup cu `pg_dump`, folosește un client cu versiunea majoră cel puțin egală cu cea a serverului (verifică versiunea instanței Neon, nu o deduce din Compose), păstrează verificarea certificatului și validează arhiva cu `pg_restore --list`.

Buildurile care includ **Code** și recuperarea candidatului de livrare necesită migrarea [`20261216081310_ProjectCodeAndCandidates`](../src/DevPrism.Infrastructure/Persistence/Migrations/20261216081310_ProjectCodeAndCandidates.cs), care adaugă trei coloane nullable. Fără aplicare, procesul poate asculta pe HTTPS, dar readiness rămâne `migrationRequired`.

## 3. Pornește și verifică

Pentru prima pornire a buildului cu autentificare, [provisionează conturile demo](09-demo-echipa.md#1-provisionarea-conturilor) după ce schema este la zi. Dacă folosești upgrade-ul automat, aplică întâi schema prin pornirea opt-in sau rulează migrarea manual; seed-ul nu aplică migrări.

```powershell
Push-Location .local/publish
try { dotnet DevPrism.Api.dll } finally { Pop-Location }
```

Din alt terminal, `Invoke-RestMethod 'https://localhost:5081/api/v1/health'` ar trebui să returneze `database: ready`. Deschide [https://localhost:5081](https://localhost:5081). Pentru o probă CLI a paginii React, folosește `Invoke-WebRequest 'https://localhost:5081/' -Headers @{ Accept = 'text/html' }`; fără `Accept: text/html`, ruta SPA poate răspunde `404` chiar dacă API-ul este sănătos. Opțional, în `web`, `npm.cmd run dev` deschide Vite la `http://127.0.0.1:5173`; acesta proxiază doar readiness. Pe Windows, `NODE_USE_SYSTEM_CA=1` permite Node să folosească certificatul de dezvoltare de încredere. Pentru workspace complet folosește pachetul HTTPS.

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

**Delivery settings → Demo reset** este disponibil pentru proiectul dedicat indicat prin `DemoReset__ProjectId`, când nu există operații de sync sau livrare în curs.

- **Reset Prism only** păstrează fluxul local: șterge feature-urile, user stories, deciziile, legăturile, planurile și conversațiile. Comentariile și verdictele de conflict sunt șterse odată cu feature-urile. Jurnalul de sync și GitHub nu sunt modificate.
- **Review GitHub and Prism reset** cere și `DemoReset__Repository` (`owner/repo`) și `DemoReset__Board` (URL-ul GitHub Projects v2). Configurează-le doar pentru un repo și un board dedicate, fără date comune cu alte proiecte. Ele trebuie să corespundă repo-ului din Delivery settings și trackerului activ. Managerul are nevoie de acces de scriere la repo prin credentialul clonei `Bootstrap` și de **Authorize board writing** în Connectivity.

Review-ul listează issue-urile și PR-urile deschise în repo, plus cardurile active din board, inclusiv drafturile. Resetul refuză țintele partajate cu alt proiect Prism, cardurile din alte repo-uri, inventarele incomplete și mai mult de 50 de modificări. După confirmare, Prism verifică dacă inventarul mai corespunde, închide issue-urile și PR-urile prin GitHub REST și arhivează cardurile prin GitHub GraphQL. Recitește ambele destinații înainte de ștergerea locală. Resetul complet curăță și jurnalul local de sync. Proiectul Prism, conturile, trackerul, sursele, setările și credențialele rămân. Pe GitHub rămân repo-ul, branch-urile, commiturile, înregistrările închise și arhiva boardului; un repo fără istoric cere un repo nou.

**Revenire la starterul DishRating:** setarea opțională `DemoReset__StarterCommit` indică SHA-ul complet al starterului compatibil (pentru DishRating: `0d12006331159716e2663727747230ef8fd38cf1`). Review-ul afișează `main` și starterul. La confirmare, înainte să închidă lucrul activ, Prism adaugă pe `main` un commit normal care restaurează fișierele din starter, cu homepage-ul redus la titlul „DishRating”. Push-ul este fast-forward; istoricul, celelalte branch-uri și clona de lucru rămân intacte. Dacă `main` s-a schimbat, GitHub refuză push-ul sau confirmarea nu poate fi verificată, Prism nu șterge datele locale. Dacă `main` are deja conținutul de reset, nu se mai creează un commit. După un reset confirmat, Prism încearcă să programeze rebuild-ul din `main` pentru preview-ul configurat. Verifică starea și SHA-ul rulat în **App preview**; acceptarea resetului nu confirmă terminarea rebuild-ului.

Operațiile GitHub și ștergerea locală nu formează o singură tranzacție. Un commit publicat sau o închidere deja aplicată poate rămâne în GitHub chiar dacă resetul nu s-a încheiat. Dacă lipsește o confirmare de scriere sau inventarul final nu este disponibil, Prism poate reciti inventarul de până la trei ori, fără să repete scrierile. Dacă nu confirmă aceeași destinație, inventarul gol și, când se cere restaurarea, commitul așteptat pe `main`, păstrează datele locale. **Review remaining work** citește starea rămasă pentru o nouă confirmare. Review-ul este valabil 10 minute și este legat de operatorul care l-a deschis. Rutele `GET …/demo-reset/github-review` și `POST …/demo-reset/github` sunt distincte de resetul local. Resetul nu șterge fișiere sau frame-uri din Penpot.

**Verificare cu fixture GitHub și PostgreSQL izolat:** developerul nu poate deschide review-ul, o confirmare invalidă sau depășită este respinsă, iar un eșec parțial de arhivare păstrează datele locale. Un review nou recuperează doar cardul rămas, apoi curăță feature-urile și conversațiile, păstrând trackerul, repo-ul configurat și apartenența la proiect.

**Verificare live, înainte de reset:** review-ul DishRating de pe `5081` a listat 6 issue-uri deschise, 5 PR-uri deschise și 9 carduri active. În Chrome, anularea review-ului nu a trimis cererea de reset.

**E2E cu reset real:** [demo-reset.test.mjs](../tools/e2e/demo-reset.test.mjs) este separat de testul obișnuit de autentificare (`npm.cmd --prefix tools/e2e run test:demo-reset`). Rulează-l din rădăcina `IBMTools`, după backup, cu Node.js, Chrome și certificatul local de încredere. Setează `PRISM_E2E_MANAGER_PASSWORD` din store-ul privat, `PRISM_E2E_PROJECT_ID` și `PRISM_E2E_CONFIRM_RESET` la același UUID, `PRISM_E2E_RESET_REPOSITORY` la `owner/repo` și `PRISM_E2E_RESET_BOARD` la URL-ul complet al boardului. Testul confirmă resetul în Chrome, recitește inventarul și compară setările de conectare înainte și după. Când restaurarea este configurată, verifică SHA-ul raportat și că `main` nu mai necesită restaurare. Dacă nu există date de curățat și `main` nu necesită restaurare, testul se oprește înainte de reset.

**Rezultat live — 15 decembrie 2026, curățare GitHub + Prism:** prima confirmare a închis 6 issue-uri și 5 PR-uri și a arhivat 9 carduri, dar o verificare finală neconfirmată a lăsat cele 6 feature-uri locale intacte. După remedierea recitirii, a doua rulare E2E a trecut (1/1): GitHub a rămas la zero issue-uri și PR-uri deschise și zero carduri active, iar Prism a ajuns la zero feature-uri, sesiuni și rulări de sync. O interogare PostgreSQL separată a confirmat zero decizii, comentarii, planuri, asocieri la board, mesaje și verdicte de conflict; cele 5 surse salvate, trackerul activ și cei 3 membri au rămas. Backup-ul dinaintea rulării este în `.local/prism-before-live-reset-20261215-102045.dump` pe stația demo.

**Restaurarea codului — verificare separată:** în Chrome pe proiectul real, review-ul a afișat `main` (`e760eee7caec`) și starterul (`0d1200633115`); anularea nu a trimis cererea de reset. Pe un repo Git izolat, scrierea a produs un singur commit cu fișierele starterului și homepage-ul minimal, a păstrat părintele, branch-ul suplimentar și clona de lucru și a respins o confirmare veche. Repetarea pe aceeași stare nu a mai creat un commit. Push-ul pe `main`-ul real și rebuild-ul live al homepage-ului restaurat nu au fost executate în această probă.

**Cod și config:** [Program.cs](../src/DevPrism.Api/Program.cs), [StartupMigrations.cs](../src/DevPrism.Api/Local/StartupMigrations.cs), [LocalHealth.cs](../src/DevPrism.Api/Local/LocalHealth.cs), [vite.config.ts](../web/vite.config.ts), [DemoResetEndpoints.cs](../src/DevPrism.Api/Projects/DemoResetEndpoints.cs), [DemoResetGitHubEndpoints.cs](../src/DevPrism.Api/Projects/DemoResetGitHubEndpoints.cs), [DishRatingDemoBaseline.cs](../src/DevPrism.Api/Ai/DishRatingDemoBaseline.cs).
