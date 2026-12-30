# Arhitectură, date și API

## Cum este construit

```text
Browser: React + TypeScript / React Router / TanStack Query
                   │ HTTPS, aceeași origine
                   ▼
ASP.NET Core Minimal API (.NET 10) + fișiere statice SPA
      ├─ EF Core / Npgsql → PostgreSQL
      ├─ adaptoare → GitHub, Azure DevOps, Figma, Penpot, IBM
      └─ worker Delivery și preview → Git + Podman rootless (profil dedicat)
```

În fluxul de feature-uri, `FeatureWorkspace` alege ecranul, iar `FeatureListView`, `FeatureDetail` și `FeatureOverview` compun interfața. Citirile registrului și cheile cache-ului sunt în `featureRegistryApi.ts`; designul vizual are propriile citiri și comenzi în `featureVisualApi.ts`. `useFeatureDeliveryActions.ts` anulează citirile de livrare în curs înainte de a salva în cache rezultatul confirmat al unei comenzi și recitește observațiile GitHub afectate. Confirmările din interfață rămân legate de revizia examinată; API-ul validează în continuare operația.

În **Connectivity → MCP**, [McpSettings.tsx](../web/src/McpSettings.tsx) compune cardurile și gestionează selecția furnizorului și taburile. [McpProfileForm.tsx](../web/src/McpProfileForm.tsx) editează profilul și leagă verificarea sursei de versiunea și domeniul profilului salvat. [FigmaCredentialSetup.tsx](../web/src/FigmaCredentialSetup.tsx) trimite direct schimbările de credențiale; cache-ul conține doar starea lor, nu valorile.

În backend, `FeatureWizard.cs` înregistrează rutele și pregătește planurile. Aprobarea execuției, citirea dovezilor, citirea designului și publicarea sunt în fișierele `FeatureWizardExecution.cs`, `FeatureDeliveryRead.cs`, `FeatureDeliveryDesign.cs` și `FeatureDeliveryPublication.cs`. `FeatureDeliveryRecords.cs` centralizează proiecția și etapele de livrare folosite de endpointuri, worker și lifecycle; formatul înregistrărilor rămâne același.

După aprobare, [DishRatingFeature.cs](../src/DevPrism.Api/Ai/DishRatingFeature.cs) orchestrează implementarea locală pentru DishRating și starterele gestionate: verifică baza, cere o modificare limitată, rulează verificările offline și salvează commitul testat. [DishRatingFeatureChecks.cs](../src/DevPrism.Api/Ai/DishRatingFeatureChecks.cs) păstrează verificările specifice demo-ului, iar [ManagedStarterRunner.cs](../src/DevPrism.Api/Ai/ManagedStarterRunner.cs) pe cele ale starterului generic. [OpenCodeFeatureEdits.cs](../src/DevPrism.Api/Ai/OpenCodeFeatureEdits.cs) gestionează cererea către model și reîncercările limitate. [OpenCodeFeatureEditValidation.cs](../src/DevPrism.Api/Ai/OpenCodeFeatureEditValidation.cs) interpretează modificările față de sursa exactă și respinge răspunsurile care nu respectă fișierele permise sau limitele de conținut. Modelul nu primește shell sau acces la Git; publicarea rămâne o operație separată.

[`web/src`](../web/src) conține rutele, componentele, starea server prin TanStack Query și cereri HTTP directe sau în modulele `*Api.ts`. Preferințele de navigare și draftul wizardului pot sta în browser; datele durabile și credențialele furnizorilor nu sunt păstrate acolo ca sursă de adevăr. [`DevPrism.Api`](../src/DevPrism.Api) compune endpointurile, validarea, integrările și operațiile de livrare; [`DevPrism.Infrastructure/Persistence`](../src/DevPrism.Infrastructure/Persistence) deține modelul EF și migrările. Nu există servicii separate Domain/Application, coadă externă, SignalR sau motor de graf.

`FeatureWizardWorker` deservește profilul DishRating configurat și proiectele cu workspace gestionat eligibil. Procesează câte un job aprobat, cu stări și dovezi durabile; nu reia automat publicarea la pornire. `SyncRunRecovery` marchează încercările de sync rămase `Queued`/`Running` ca `Interrupted` la pornire. Nu există worker de import generic; pagina Sync citește jurnalul. Interfața recitește starea prin HTTP, iar citirile GitHub periodice sunt legate de ecranele active.

## Persistența în PostgreSQL

| Tabele | Rol |
|---|---|
| `projects`, `connections`, `mcp_profiles`, `project_trackers` | Proiecte, setări de livrare, reguli Code și revizia lor, selecții de surse, profiluri globale/override Figma și Azure, cel mult un tracker activ per proiect. `connections` păstrează selecții și metadate, nu secrete brute. |
| `features`, `feature_board_links` | Registru Feature/User Story cu cheie unică în proiect; identitatea unui card este unică în sursa salvată. Asocierea e o observație, nu o copie a boardului. `features.design_operation_id` indică ultima iterație vizuală confirmată. |
| `decision_versions` | Conținut versionat, cu cel mult un draft și cel mult o versiune aprobată pentru aceeași cheie pe proiect. Aprobarea actualizează starea versiunii anterioare, nu textul ei. |
| `project_chat_sessions`, `project_chat_turns`, `chat_plan_receipts` | Transcriptul salvat și compatibilitate cu aprobările istorice. Prezența unui receipt vechi nu reactivează rutele de execuție din chat. |
| `feature_delivery_plans` | Drafturi și cel mult o livrare asociată per feature; snapshot, plan aprobat, candidat local pentru retestare, dovezi și confirmări ale publicării (`jsonb`). Candidatul se elimină după salvarea rezultatului verificat. Același tabel păstrează briefurile și, în rânduri separate de livrare, jurnalul iterațiilor vizuale (`VisualWriteStarted`, `VisualConfirmed`). La replanificare rezultatul precedent poate fi păstrat ca `Superseded`. |
| `team_feature_work`, `team_github_identities` | Review-ul are o înregistrare per proiect și feature, cu o versiune pentru actualizări concurente și un document `jsonb` pentru criterii, observațiile despre PR, verdicte și legături către decizii. Identitatea GitHub se asociază unui membru în cadrul proiectului. |
| `development_usage`, `development_rates` | Apelurile de model sunt înregistrate pe proiect, cu operație, rezultat și consumul disponibil. Tarifele salvate sunt separate, per proiect și model; rapoartele calculează estimări. |
| `sync_runs` | Jurnal local și recuperarea încercărilor întrerupte. |

Referințele compuse din schema EF păstrează legăturile în același proiect. Reviziile sunt reverificate înainte de operațiile care depind de o setare, sursă sau aprobare. Vezi [DevPrismDbContext.cs](../src/DevPrism.Infrastructure/Persistence/DevPrismDbContext.cs) și [migrările EF](../src/DevPrism.Infrastructure/Persistence/Migrations).

### Unde se păstrează starea și ce o poate schimba

| Context | Identitate și verificare |
|---|---|
| **Draft în browser** | Wizardul folosește `sessionStorage`, cu o cheie per cont, proiect și feature sau cerere nouă. La revenire, reia un draft salvat de cel mult două ore. Un plan salvat pe server are propria expirare; restaurarea formularului nu prelungește planul. |
| **Plan și execuție** | Serverul verifică modelul, repo-ul, SHA-ul de bază, revizia regulilor Code și contextul planului înainte de a accepta execuția. Retrimiterea aceleiași aprobări pentru un plan deja acceptat poate întoarce același `featureId`; o aprobare diferită primește conflict. Workerul procesează jobul ulterior și păstrează dovezile pe feature. |
| **Import și publicare GitHub** | Importul recitește boardul activ și verifică versiunea trackerului înainte de tranzacția locală. La publicare, review-ul leagă conținutul, repo-ul, boardul și reviziile feature-ului; o confirmare depășită primește `409`. Dacă o scriere rămâne neconfirmată, reconcilierea caută identitățile deja cunoscute înaintea unei alte încercări. |
| **Aprobare de echipă** | Verdictul manual identifică criteriul și revizia lui, reviewerul și, dacă există PR, head-ul observat. Aprobarea include și rulările CI verificate. API-ul recitește PR-ul înainte de aprobare și respinge țintele schimbate concurent. |

## Limita de acces

Kestrel ascultă pe loopback HTTPS la `localhost:5081`. Serverul verifică peer-ul local, Host, Origin și Fetch Metadata; pentru API/media, metodele altele decât GET/HEAD cer originea exactă `https://localhost:5081`. Readiness are o excepție îngustă pentru Vite. API-ul workspace-ului cere sesiune; endpointurile de proiect verifică apartenența și rolul. `workspace_users`, `project_memberships`, `feature_comments` și `rating_conflict_reviews` păstrează conturile, accesul, discuțiile și verdictele. Autorizarea la furnizori rămâne separată; această configurare este pentru stația demo, nu pentru expunere în rețea. Rutele API nemapate nu primesc fallback-ul SPA. Vezi [contractul demo de echipă](demo-echipa.md#contract-și-dovezi-ale-incrementului).

## Rute HTTP principale

Runtime: [OpenAPI v1](https://localhost:5081/api/openapi/v1.json). În tabel, `P` = `/api/v1/projects/{projectId}`, `F` = `P/features/{featureId}`. Identificatorii proiectului și ai feature-ului sunt UUID-uri.

| Zonă | Rute |
|---|---|
| Sistem și proiecte | `GET /api/v1/health`; `GET, POST /api/v1/projects`; `GET P`; `PUT P/delivery-settings` |
| Configurare proiect nou | `GET /api/v1/projects/setup` verifică destinațiile disponibile pentru Manager. Parametrul opțional `provider` (`github`, `penpot`, `grafana`) limitează verificarea la integrarea aleasă; `grafanaStatus` indică rezultatul verificării permisiunii de creare a folderelor. `POST /api/v1/projects` acceptă opțional `backendStack` și `frontendStack`, validate ca în Delivery settings, precum și `operation` și `setup` (cont GitHub pentru repo + Project v2, echipă Penpot, organizație Grafana). `POST P/setup/recheck` recitește operațiile neconfirmate fără scrieri la furnizori. `projects.provisioning` păstrează jurnalul fără credențiale. `GET P/tracker/github-access` verifică prezența locală a unui grant eligibil pentru trackerul activ. |
| Code | `GET P/code/repository/branches`; `GET P/code/repository` (branch, listă la SHA sau fișier la același SHA); `POST P/code/repository/folders` (commit confirmat de Manager, condiționat de SHA); `POST P/code/repository/branches/delete-review` și `/delete` (review al branch-urilor pentru Manager, urmat de confirmare legată de repo, selecție și SHA); `GET, PUT P/code/rules` (salvare cu revizie așteptată, doar manager) |
| Registru și decizii | `GET, POST P/features` (`status=open\|done\|archived` pentru listă); `GET, DELETE F`; `POST F/lifecycle` (arhivare, restaurare, Done sau redeschidere, cu revizie); `GET, POST F/decisions`; `POST F/decisions/{versionId}/approve` |
| Memorie și impact | `POST P/feature-memory/check`; `GET, PUT P/feature-memory/settings`; `POST P/feature-memory/semantic`; `POST F/team-delivery/semantic`; `GET F/decisions/{versionId}/impact` |
| Review și activitate | `GET P/team/{members,review-queue,activity,settings}`; `PUT P/team/target-branch`; `PUT P/team/github-identity/{userId}`; `GET F/team-delivery`; sub `F/team-delivery`: `GET, POST /memory`, `GET, POST /decision-links`, `PUT /criteria`, `POST /{pull,request,verdict,approve,semantic-review}`. |
| Surse, tracker, asocieri | `GET, POST P/source-selections`; `DELETE P/source-selections/{selectionId}`; `GET, PUT P/tracker`; `POST P/tracker/{version}/board/read`; `GET P/tracker/{version}/board/revision`; `POST P/board-links`; `GET F/board-links`; `DELETE F/board-links/{linkId}` |
| Import de pe board | `POST P/tracker/{version}/board/import` recitește trackerul GitHub Projects activ și adaugă sau asociază în PostgreSQL issue-urile observate. Răspuns: `imported`, `linked`, `skipped`, `truncated`. Nu scrie în GitHub. O versiune depășită a trackerului produce `409`. |
| Mutare card GitHub | `PUT P/tracker/{version}/board/items/{itemId}/status` primește statusul așteptat (`expectedStatus`, inclusiv `null`), statusul țintă (`status`) și, dacă este disponibil, `nodeId`. Cere Manager de proiect și grant Projects de scriere (`canWrite` în `GET P/tracker/github-access`). Verifică apartenența cardului activ, versiunea trackerului și opțiunea din câmpul Status. `409` pentru status sau tracker schimbat; un răspuns neconfirmat nu declanșează o nouă scriere. |
| Opțiuni de status GitHub | `POST P/tracker/{version}/board/status-options` primește `expectedStatuses`, lista revizuită din board. Cu aceleași permisiuni, adaugă numai opțiunile standard lipsă în câmpul Status al trackerului activ. Păstrează identitățile opțiunilor existente; `409` dacă lista revizuită diferă de cea citită din GitHub. |
| Istoric Sync | `GET P/sync-runs`; `GET P/sync-runs/{runId}` |
| Integrări | Grupurile `/api/v1/mcp`, `P/mcp`, `/api/v1/figma/rest/token`, `P/figma/rest/sources/{selectionId}/read`, `P/penpot-local`; callback-urile OAuth Figma și GitHub sunt la `/oauth/mcp/{provider}`, în afara OpenAPI. |
| Verificare conexiuni | `GET /api/v1/mcp/{github,grafana,penpot}/status` poate efectua o verificare doar în citire când observația a expirat sau când este scadentă. Statusul și `checkedAt` nu confirmă accesul la sursa proiectului. |
| Chat și AI | `/api/v1/ai/profiles`; `POST P/chat/messages`; `GET, POST P/chat/sessions`; `GET, DELETE P/chat/sessions/{sessionId}`; `POST P/chat/sessions/{sessionId}/messages`; `POST P/chat/evidence/check`. Vechiul `GET …/plans/{version}/publish-design` citește un brief acceptat anterior; POST-ul vechi nu este mapat. |
| Brief, design și plan | `POST P/feature-briefs`; `POST P/feature-briefs/generate`; `POST P/feature-briefs/penpot/destination` (descoperire), `POST P/feature-briefs/penpot` (creare aprobată sau reconciliere); `GET, POST F/brief-publication`; `GET P/feature-plans/availability` (inclusiv diagnostic local); `POST P/feature-plans/runner/podman/start` (manager de proiect, mașina locală existentă, `204` după confirmarea conexiunii rootless); `POST P/feature-plans/check`; `POST P/feature-plans`; `POST F/implementation-plan`; `POST P/feature-plans/{planId}/execute` |
| Publicare pe board | `GET F/brief-publication` pregătește review-ul și pentru un feature fără brief de livrare. `POST F/brief-publication` cere confirmarea review-ului, verifică reviziile și destinația și creează sau reutilizează issue-ul; nu publică un PR. O operație incertă se reconciliază înainte de o nouă scriere. |
| Iterații vizuale | `GET F/visual-design` (revizii și ultima iterație confirmată); `POST F/visual-design/generate` (schiță IBM cu acord explicit); `POST F/visual-design/destination` (verificare Penpot sau Figma Remote MCP); `POST F/visual-design/create` (creare aprobată sau verificarea aceleiași operații) |
| Delivery | `GET F/delivery`; `POST F/delivery/{resume,review,publish,reconcile,merge}`; `GET F/delivery/design`; `POST F/delivery/design/read` (`preview=true` pentru imagine); `POST F/delivery/{issue,pull,board}/read`; `POST P/features/open-pulls/read` |
| Ajustare după test | `POST F/delivery/adjust` primește `approved`, `base`, `head` și `feedback`; răspunde `202` dacă acceptă ajustarea locală a commitului testat. Revizia cere o aprobare separată de publicare. |
| Preview de branch | `GET F/delivery/branch-preview`; `POST F/delivery/branch-preview/{start,stop}`. Pornirea cere SHA-ul testat (`head`); `number` se trimite doar pentru un PR asociat, pe care Prism îl verifică în GitHub. Înainte de PR, Prism verifică branch-ul local din clona de livrare. Ambele folosesc podul de review, separat de preview-ul `main`. |
| Preview și reset demo | `GET P/app-preview`; `POST P/app-preview/{podman/start,start,stop,restart}`; `GET, POST P/demo-reset` (local); `GET P/demo-reset/github-review`; `POST P/demo-reset/github` |

`201` marchează crearea, `202` o operație acceptată (nu finalizată), `204` ștergerea/resetul confirmat. `400` indică input sau confirmare invalidă, `403` respingerea limitei locale, `404` o resursă absentă ori din alt proiect, `409` un conflict de stare/revizie sau o condiție neîndeplinită, `503` indisponibilitate. Multe erori individuale de furnizor sunt coduri de stare din payload, nu echivalentul unui `404` la nivel de rută. Pentru contractul exact urmărește handlerul și OpenAPI.

Rutele de canvas pentru brief, comenzile `POST F/visual-design/*` și resetul GitHub cer drepturi de administrare a stației și a proiectului. Pentru un brief nou, asocierea frame-ului se salvează prin ruta de brief, folosind ID-ul operației. Pentru un feature existent, `/visual-design/create` atașează ultima iterație confirmată numai dacă reviziile specificației, stării locale și designului anterior încă coincid. Operația este jurnalizată înainte de scriere. După jurnalizare, retrimiterea aceluiași review poate doar să confirme rezultatul anterior. Resetul GitHub folosește tokenul de review legat de operator și proiect; `200` numără lucrul curățat și poate raporta `restoredMain` și `previewQueued`. Un `409` după trimitere poate însemna curățare remote parțială; deschide un review nou înainte de reîncercare.

**Verificare istorică după `c8ad3f7`:** cele 113 căi, operațiile și schemele din OpenAPI coincideau cu versiunea de dinaintea refactorului. Tabelul de mai sus include și rutele adăugate ulterior. Pentru preview-ul local, `number` a devenit opțional; vezi [probele în Chrome](livrare.md#app-preview-rulezi-aplicația-locală).

**Puncte de intrare:** [ProjectWorkspace.tsx](../web/src/ProjectWorkspace.tsx), [Program.cs](../src/DevPrism.Api/Program.cs), [LocalWorkspace.cs](../src/DevPrism.Api/Local/LocalWorkspace.cs), [SyncRunRecovery.cs](../src/DevPrism.Api/Sync/SyncRunRecovery.cs), [FeatureWizardWorker.cs](../src/DevPrism.Api/Ai/FeatureWizardWorker.cs).
